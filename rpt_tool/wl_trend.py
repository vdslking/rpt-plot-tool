# -*- coding: utf-8 -*-
from __future__ import annotations

import re

import math

import numpy as np

import pandas as pd

import matplotlib

import tkinter as tk

from tkinter import filedialog, ttk, messagebox, colorchooser

import matplotlib.pyplot as plt
from matplotlib.ticker import FixedLocator, NullLocator

from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)

from matplotlib.ticker import (
    NullFormatter,
    LogLocator,
    LogFormatterMathtext,
)

from .clipboard import copy_fig_to_clipboard_windows


# =====================================================================
# 模組層級常數與快取
#
# W/L Trend 的效能熱點幾乎都來自「每次重繪都把同一件事再做一次」：
#   1. 欄位名稱正規表示式（原本在 for 迴圈內 repeated compile）
#   2. 數值欄位字串 -> float（pd.to_numeric，每欄都要處理整段字串）
#   3. 依 GroupName 逐群做一次全欄布林遮罩
#   4. 每個 (WAT item, X 點, 群組) 都做 2D 進階索引 + ravel + 多次整塊複製
# 下面把這些都改成「同一份 df 只做一次，之後直接重用」。
# =====================================================================
WL_METADATA_COLUMNS = [
    "column",
    "wat_item",
    "width_token",
    "length_token",
    "width",
    "length",
    "testkey",
    "drain",
    "device",
    "testkey_type",
    "process_tag",
    "fin_count",
    "io_tag",
]

# 新 Fin 格式：WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY[_DEVICE]
_WL_FIN_TOKEN_RE = re.compile(
    r"fin(?P<fin_count>\d+)",
    flags=re.IGNORECASE,
)

_WL_LENGTH_TOKEN_RE = re.compile(
    r"(?:p\d+|\d+(?:[p.]\d+)?)",
    flags=re.IGNORECASE,
)

# 原本的 W/L 格式（原本每根欄位都在迴圈內 re.compile 一次）
_WL_LEGACY_RE = re.compile(
    r"^(?P<wat_item>.+)_"
    r"(?P<width>(?:\d+(?:[p.]\d+)?|p\d+))_"
    r"(?P<length>(?:\d+(?:[p.]\d+)?|p\d+))_"
    r"(?P<testkey>[A-Za-z][A-Za-z0-9]*)_"
    r"(?P<drain>D\d+)_"
    r"(?P<device>[^_]+)"
    r"(?:_(?P<testkey_type>[^_]+))?$",
    flags=re.IGNORECASE,
)

_WL_TOKEN_FLOAT_CACHE = {}
_WL_FIN_WIDTH_CACHE = {}

_WL_SPEC_CATEGORY_VALUES = (
    "Thru-W/L",
    "Thru-W/L_NoFin",
    "Thru-WL",
)


def _wl_token_to_float_core(token):
    """欄位名稱裡的數值 token -> float（不做快取）。"""
    text = str(token).strip().lower()

    if not text:
        return np.nan

    try:
        if text.startswith("p"):
            text = "0." + text[1:]
        else:
            text = text.replace("p", ".")

        return float(text)

    except (TypeError, ValueError):
        return np.nan


def wl_token_to_float_cached(token):
    """
    同一個 length/width token 會在成百上千根欄位裡重複出現，
    用 dict 快取避免重複字串處理。
    """
    if token is None:
        return np.nan

    if not isinstance(token, str):
        return _wl_token_to_float_core(token)

    cached = _WL_TOKEN_FLOAT_CACHE.get(token)

    if cached is not None:
        return cached

    value = _wl_token_to_float_core(token)

    if len(_WL_TOKEN_FLOAT_CACHE) > 50000:
        _WL_TOKEN_FLOAT_CACHE.clear()

    _WL_TOKEN_FLOAT_CACHE[token] = value
    return value


def fin_width_um(fin_count):
    """
    Nfin -> Width (um)：W = (10 + 48 * (Nfin - 1)) / 1000
    """
    width = _WL_FIN_WIDTH_CACHE.get(fin_count)

    if width is None:
        width = (10 + 48 * (fin_count - 1)) / 1000.0
        _WL_FIN_WIDTH_CACHE[fin_count] = width

    return width


def parse_no_fin_wl_columns(columns):
    """
    解析欄位名稱，回傳 W/L metadata DataFrame。

    支援新 Fin 格式：
        WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY
        WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY_DEVICE
    例如：
        VtlN_fp_fin20_p086_IO_UD1p2
        VtlP_fp_fin4_p15_IO

    也支援原本格式：
        WAT_ITEM_WIDTH_LENGTH_TESTKEY_DRAIN_DEVICE
        WAT_ITEM_WIDTH_LENGTH_TESTKEY_DRAIN_DEVICE_TESTKEYTYPE
    """
    records = []

    add_record = records.append

    for col in columns:
        col_text = str(col).strip()
        parts = col_text.split("_")

        # -------------------------------------------------
        # 新 Fin 格式：4 或 5 個底線，分別是 5 或 6 個 token
        # WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY[_DEVICE]
        # -------------------------------------------------
        if len(parts) in (5, 6):
            wat_item, process_tag, fin_token, length_token, io_tag = parts[:5]

            # 最後一段是 Testkey；沒有時使用 DEFAULT
            testkey = parts[5] if len(parts) == 6 else "DEFAULT"

            # Device 由 WAT Item 結尾判斷，而不是取欄位尾段
            wat_item_upper = wat_item.strip().upper()
            if wat_item_upper.endswith("N"):
                device = "N"
            elif wat_item_upper.endswith("P"):
                device = "P"
            else:
                device = "DEFAULT"

            fin_match = _WL_FIN_TOKEN_RE.fullmatch(fin_token)
            length_match = _WL_LENGTH_TOKEN_RE.fullmatch(length_token)

            if fin_match and length_match:
                fin_count = int(fin_match.group("fin_count"))
                length_value = wl_token_to_float_cached(length_token)

                if fin_count > 0 and not pd.isna(length_value):
                    add_record({
                        "column": col,
                        "wat_item": wat_item,
                        "width_token": fin_token,
                        "length_token": length_token,
                        "width": fin_width_um(fin_count),
                        "length": length_value,

                        # UD1p2 等才是 Testkey；缺少時為 DEFAULT
                        "testkey": testkey,
                        "testkey_type": testkey,

                        "drain": None,
                        "device": device,
                        "process_tag": process_tag,
                        "fin_count": fin_count,
                        "io_tag": io_tag,
                    })
                    continue

        # -------------------------------------------------
        # 原本的 W/L 格式
        # -------------------------------------------------
        match = _WL_LEGACY_RE.fullmatch(col_text)
        if not match:
            continue

        info = match.groupdict()
        width_value = wl_token_to_float_cached(info["width"])
        length_value = wl_token_to_float_cached(info["length"])

        if pd.isna(width_value) or pd.isna(length_value):
            continue

        add_record({
            "column": col,
            "wat_item": info["wat_item"],
            "width_token": info["width"],
            "length_token": info["length"],
            "width": width_value,
            "length": length_value,
            "testkey": info["testkey"],
            "drain": info["drain"],
            "device": info["device"],
            "testkey_type": info["testkey_type"] or "DEFAULT",
            "process_tag": None,
            "fin_count": np.nan,
            "io_tag": None,
        })

    return pd.DataFrame(records, columns=WL_METADATA_COLUMNS)


def normalize_wat_current(values, wat_item, width):
    """
    根據 WAT item 做 Width normalization（與舊版行為、計算順序完全相同）。

    ID*： A / um -> uA/um ： value / width * 1e6
    IOF*：A / um -> pA/um ： value / width * 1e12
    其他：不做 normalization
    """
    item_upper = str(wat_item).strip().upper()

    try:
        width = float(width)
    except (TypeError, ValueError):
        return values

    if not np.isfinite(width) or width <= 0:
        return values

    # IOF 必須在 ID 前面判斷
    if item_upper.startswith("IOF"):
        return values / width * 1e12

    if item_upper.startswith("ID"):
        return values / width * 1e6

    return values


def prepare_no_fin_metadata_view(metadata_df):
    """
    預先算好之後每次篩選都要用的欄位。

    舊版在每次 refresh / redraw / subplot 都重做
    `.astype(str)`、`.astype(float)`、`np.isclose(...)`，
    這裡一次算好，之後只是純比較。
    """
    view = metadata_df.copy()

    view["_key_device"] = view["device"].astype(str)
    view["_key_type"] = view["testkey_type"].astype(str)
    view["_key_item"] = view["wat_item"].astype(str).str.strip()
    view["_num_width"] = pd.to_numeric(view["width"], errors="coerce")
    view["_num_length"] = pd.to_numeric(view["length"], errors="coerce")

    return view


def _empty_positions():
    return np.empty(0, dtype=np.intp)


def group_row_positions(hue_series, hue_order):
    """
    一次 factorize 取得所有群組的列位置。

    舊版是「每個群組做一次整欄布林遮罩」-> O(列數 x 群組數)，
    群組多時（幾十個 GroupName）這一段會變成明顯的固定開銷。
    行為與舊版一致：NaN 列不屬於任何群組，
    hue_order 裡不存在/為 NaN 的項目得到空集合。
    """
    positions = {}

    try:
        codes, uniques = pd.factorize(hue_series, sort=False)
        label_to_code = {}

        for index, label in enumerate(uniques):
            label_to_code.setdefault(label, index)

        valid_mask = codes >= 0
        valid_codes = codes[valid_mask]
        valid_positions = np.flatnonzero(valid_mask)[np.argsort(valid_codes, kind="stable")]

        starts = np.searchsorted(valid_codes, np.arange(len(uniques)), side="left")
        ends = np.searchsorted(valid_codes, np.arange(len(uniques)), side="right")

        for hue_value in hue_order:
            code = None

            try:
                code = label_to_code.get(hue_value)
            except TypeError:
                code = None

            if code is None:
                positions[hue_value] = _empty_positions()
            else:
                positions[hue_value] = valid_positions[starts[code]:ends[code]]

        return positions

    except (TypeError, ValueError):
        # 極端情況（例如欄位內容不可 hash）退回舊版逐群遮罩
        for hue_value in hue_order:
            mask = hue_series.eq(hue_value).fillna(False).to_numpy(dtype=bool)
            positions[hue_value] = np.flatnonzero(mask)

        return positions


class WLPlotCache:
    """
    綁定單一 df_output 的繪圖資料快取。

    - column_array()    ：欄位字串 -> float64 只做一次
    - group_positions() ：依 hue_col / hue_order 的列位置只做一次
    - element_values()  ：某群組、某欄位「已过滤 + 未 normalization」的數值只做一次
    - group_median()    ：一個 geometry 點在該群組的 median

    median 的數值內容與舊版逐點 2D 進階索引算法完全相同：
      1) 先丟掉非有限值
      2) leakage log 模式下取 abs 並丢弃 <=0
      3) normalization（/width * 1e12 或 1e6，順序不變）
      4) 再丢一次非有限值
      5) np.median
    """

    MAX_NUMERIC_COLUMNS = 4000
    MAX_ELEMENT_KEYS = 120000

    def __init__(self, df, hue_col, hue_order):
        self.df = df
        self.hue_col = hue_col
        self.hue_order = hue_order

        self._column_arrays = {}
        self._group_positions = None
        self._elements = {}

    def column_array(self, name):
        cached = self._column_arrays.get(name)

        if cached is not None:
            return cached

        if name not in self.df.columns:
            return None

        series = self.df[name]

        # 重複欄名會讓「名稱 -> 位置」不明確，明確提示（與舊版一致）
        if isinstance(series, pd.DataFrame):
            raise ValueError(
                "本次繪圖欄位包含重複名稱，請先確認 df_output 的重複欄位。"
            )

        array = pd.to_numeric(
            series,
            errors="coerce",
        ).to_numpy(dtype=float, na_value=np.nan)

        if len(self._column_arrays) > self.MAX_NUMERIC_COLUMNS:
            self._column_arrays.clear()

        self._column_arrays[name] = array
        return array

    def group_positions(self):
        if self._group_positions is None:
            self._group_positions = group_row_positions(
                self.df[self.hue_col],
                self.hue_order,
            )

        return self._group_positions

    @staticmethod
    def _element_key(column, hue_value, use_leakage_log, wat_item):
        leak_mode = 1 if (
            use_leakage_log
            and str(wat_item).strip().upper().startswith("IOF")
        ) else 0

        return (column, hue_value, leak_mode)

    def element_values(self, column, hue_value, wat_item, use_leakage_log):
        key = self._element_key(column, hue_value, use_leakage_log, wat_item)

        cached = self._elements.get(key)

        if cached is not None:
            return cached

        row_positions = self.group_positions().get(hue_value)
        column_array = self.column_array(column)

        if (
            row_positions is None
            or row_positions.size == 0
            or column_array is None
        ):
            values = np.empty(0, dtype=float)
        else:
            # 步驟 1：只取目前群組的列，並丢掉非有限值
            values = column_array[row_positions]
            values = values[np.isfinite(values)]

            # 步驟 2：Log Y 無法繪製 0 與負值
            if key[2]:
                values = np.abs(values)
                values = values[values > 0]

        if len(self._elements) > self.MAX_ELEMENT_KEYS:
            self._elements.clear()

        self._elements[key] = values
        return values

    def group_median(self, column_names, hue_value, wat_item, width, use_leakage_log=False):
        parts = [
            self.element_values(column, hue_value, wat_item, use_leakage_log)
            for column in column_names
        ]
        parts = [part for part in parts if part.size]

        if not parts:
            return np.nan

        if len(parts) == 1:
            values = parts[0]
        else:
            values = np.concatenate(parts)

        # 步驟 3 + 4：normalization 後再过滤一次（順序與舊版相同）
        values = normalize_wat_current(
            values=values,
            wat_item=wat_item,
            width=width,
        )
        values = np.asarray(values, dtype=float)
        values = values[np.isfinite(values)]

        if values.size == 0:
            return np.nan

        return float(np.median(values))


def parse_target_x(value, allow_sequence=True):
    """Target_X 字串 -> [low, target, high]（與舊版行為相同）。"""
    if pd.isna(value):
        return [np.nan, np.nan, np.nan]

    if allow_sequence and isinstance(value, (list, tuple, np.ndarray)):
        if len(value) >= 3:
            try:
                return [float(value[0]), float(value[1]), float(value[2])]
            except (TypeError, ValueError):
                return [np.nan, np.nan, np.nan]

    text = str(value)

    for ch in ["[", "]", "(", ")", "{", "}"]:
        text = text.replace(ch, "")

    parts = text.split(",")

    if len(parts) < 3:
        return [np.nan, np.nan, np.nan]

    try:
        return [
            float(parts[0].strip()),
            float(parts[1].strip()),
            float(parts[2].strip()),
        ]
    except (TypeError, ValueError):
        return [np.nan, np.nan, np.nan]


def build_spec_lookup(settings_df):
    """
    把 settings_df 整理成「x_col -> 列位置」與必要欄位，
    後續查 Spec 不再每點都做布林遮罩。
    """
    if settings_df is None or settings_df.empty:
        return None, {}

    if not {"x_col", "Target_X"}.issubset(settings_df.columns):
        return None, {}

    columns = ["x_col", "Target_X"]

    if "Category" in settings_df.columns:
        columns.append("Category")

    spec_table = settings_df.loc[:, columns].copy()
    spec_table["x_col"] = spec_table["x_col"].astype(str)

    spec_positions = spec_table.groupby("x_col", sort=False).indices

    return spec_table, spec_positions


class WLTrendMixin:
    def _wl_token_to_float(self, token):
        """
        將欄位名稱裡的數值轉成 float。

        範例：
            10   -> 10.0
            p25  -> 0.25
            7p2  -> 7.2
            0p25 -> 0.25
        """
        if token is None:
            return np.nan

        return wl_token_to_float_cached(token)

    def _parse_no_fin_wl_columns(self):
        """
        支援新 Fin 格式：
            WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY
            WAT_ITEM_PROCESS_FIN_LENGTH_TESTKEY_DEVICE

        例如：
            VtlN_fp_fin20_p086_IO_UD1p2
            VtlP_fp_fin4_p15_IO

        也支援原本格式：
            WAT_ITEM_WIDTH_LENGTH_TESTKEY_DRAIN_DEVICE
            WAT_ITEM_WIDTH_LENGTH_TESTKEY_DRAIN_DEVICE_TESTKEYTYPE
        """
        if self.df_output is None or self.df_output.empty:
            return pd.DataFrame(columns=WL_METADATA_COLUMNS)

        return parse_no_fin_wl_columns(self.df_output.columns)

    def _plot_no_fin_wl_window(
        self,
        metadata_df,
        hue_col,
        hue_order,
        color_dict
    ):
        """
        畫出無 Fin 格式的 W/L Trend Chart。

        使用者可以選：
            1. Device name
            2. Testkey type
            3. 多個 WAT item

        每一個選擇的 WAT item 會建立一張 subplot。
        """

        if metadata_df is None or metadata_df.empty:
            messagebox.showerror("錯誤", "找不到可用的無 Fin W/L 欄位。")
            return

        # -------------------------------------------------
        # 預先準備 metadata 檢視欄位
        #
        # 舊版在每次 refresh / redraw / subplot 都會重做
        # `.astype(str)`、`.astype(float)`、`np.isclose(...)`；
        # 這裡一次算好，之後只剩純比較。
        # -------------------------------------------------
        metadata_view = prepare_no_fin_metadata_view(metadata_df)

        # 同一個視窗期間可重用的快取
        item_frame_cache = {}
        geometry_cache = {}
        median_cache = {}
        plot_cache = None

        def get_filtered_metadata(selected_device, selected_type):
            return metadata_view[
                (metadata_view["_key_device"] == selected_device)
                & (metadata_view["_key_type"] == selected_type)
            ]

        def get_plot_cache():
            """
            df 換掉（reload 資料）時自動重建快取。
            """
            nonlocal plot_cache

            if plot_cache is None or plot_cache.df is not self.df_output:
                plot_cache = WLPlotCache(
                    self.df_output,
                    hue_col,
                    hue_order,
                )

            return plot_cache

        def get_default_items(device_name, available_items=None):
            device_text = str(device_name).strip().upper()

            if device_text.endswith("P"):
                io_defaults = ["VtlP", "VtsP", "IONDP", "IOFDP"]
                legacy_defaults = [
                    "VTSP", "VTOP", "VTLP", "IDSP", "IDLP", "IOF1P",
                ]
            else:
                io_defaults = ["VtlN", "VtsN", "IONDN", "IOFDN"]
                legacy_defaults = [
                    "VTSN", "VTON", "VTLN", "IDSN", "IDLN", "IOF1N",
                ]

            if available_items is None:
                return io_defaults

            available_by_upper = {
                str(item).strip().upper(): item
                for item in available_items
            }

            # 新 IO 資料存在時，只選這組新預設項目
            io_items = [
                available_by_upper[name.upper()]
                for name in io_defaults
                if name.upper() in available_by_upper
            ]
            if io_items:
                return io_items

            # 否則使用舊資料的預設項目
            return [
                available_by_upper[name.upper()]
                for name in legacy_defaults
                if name.upper() in available_by_upper
            ]

        # -------------------------------------------------
        # Target_X 解析：改用模組層的 parse_target_x()
        # -------------------------------------------------
        spec_table = None
        spec_positions = {}
        spec_result_cache = {}

        def prepare_spec_lookup():
            nonlocal spec_table
            nonlocal spec_positions
            nonlocal spec_result_cache

            spec_result_cache = {}

            # 只保留 Spec 查詢所需欄位 + x_col -> 列位置對應
            spec_table, spec_positions = build_spec_lookup(self.settings_df)

        # -------------------------------------------------
        # 根據原始欄位名稱取得 Spec
        # -------------------------------------------------
        def get_spec_values(column_names):
            if spec_table is None:
                return [np.nan, np.nan, np.nan]

            key = tuple(sorted(set(str(c) for c in column_names)))

            if key in spec_result_cache:
                return spec_result_cache[key]

            positions = []

            for column in key:
                positions.extend(spec_positions.get(column, ()))

            if not positions:
                result = [np.nan, np.nan, np.nan]
                spec_result_cache[key] = result
                return result

            # 排序以保留設定檔原本的列順序
            spec_rows = spec_table.iloc[sorted(positions)]

            # 保留你原本「有 W/L 類別就優先取 W/L」的行為
            if "Category" in spec_rows.columns:
                wl_rows = spec_rows.loc[
                    spec_rows["Category"].astype(str).isin([
                        "Thru-W/L",
                        "Thru-W/L_NoFin",
                        "Thru-WL",
                    ])
                ]

                if not wl_rows.empty:
                    spec_rows = wl_rows

            spec_array = np.asarray(
                [
                    parse_target_x(value)
                    for value in spec_rows["Target_X"]
                ],
                dtype=float,
            )

            result = []

            for index in range(3):
                values = spec_array[:, index]
                values = values[~np.isnan(values)]

                result.append(
                    float(np.median(values))
                    if values.size
                    else np.nan
                )

            spec_result_cache[key] = result
            return result

        # -------------------------------------------------
        # 建立視窗
        # -------------------------------------------------
        top_win = tk.Toplevel(self.root)
        top_win.title("No-Fin Thru W/L Trend Charts")
        top_win.geometry("1250x850")

        # -------------------------------------------------
        # 控制區域
        # -------------------------------------------------
        ctrl_frame = tk.Frame(top_win)
        ctrl_frame.pack(
            side=tk.TOP,
            fill=tk.X,
            padx=10,
            pady=5
        )

        device_values = sorted(
            metadata_view["device"]
            .dropna()
            .astype(str)
            .unique()
            .tolist()
        )

        if not device_values:
            messagebox.showerror("錯誤", "找不到 Device Name。")
            top_win.destroy()
            return

        device_var = tk.StringVar(value=device_values[0])
        testkey_type_var = tk.StringVar()

        tk.Label(
            ctrl_frame,
            text="Device:"
        ).grid(row=0, column=0, padx=3, pady=3, sticky="w")

        device_combo = ttk.Combobox(
            ctrl_frame,
            textvariable=device_var,
            values=device_values,
            state="readonly",
            width=12
        )
        device_combo.grid(row=0, column=1, padx=3, pady=3)

        tk.Label(
            ctrl_frame,
            text="Testkey Type:"
        ).grid(row=0, column=2, padx=(12, 3), pady=3)

        type_combo = ttk.Combobox(
            ctrl_frame,
            textvariable=testkey_type_var,
            state="readonly",
            width=12
        )
        type_combo.grid(row=0, column=3, padx=3, pady=3)

        ncol_var = tk.IntVar(value=7)
        fontsize_var = tk.IntVar(value=6)
        pad_var = tk.IntVar(value=10)
        marker_size_var = tk.IntVar(value=4)
        force_line_var = tk.BooleanVar(value=False)
        leakage_log_var = tk.BooleanVar(value=True)
        xmin_var = tk.StringVar(value="")
        xmax_var = tk.StringVar(value="")

        tk.Label(
            ctrl_frame,
            text="Legend 欄數:"
        ).grid(row=0, column=4, padx=(12, 3), pady=3)

        tk.Entry(
            ctrl_frame,
            textvariable=ncol_var,
            width=5
        ).grid(row=0, column=5, padx=3, pady=3)

        tk.Label(
            ctrl_frame,
            text="字體:"
        ).grid(row=0, column=6, padx=(12, 3), pady=3)

        tk.Entry(
            ctrl_frame,
            textvariable=fontsize_var,
            width=5
        ).grid(row=0, column=7, padx=3, pady=3)

        tk.Label(
            ctrl_frame,
            text="標題間距:"
        ).grid(row=0, column=8, padx=(12, 3), pady=3)

        tk.Entry(
            ctrl_frame,
            textvariable=pad_var,
            width=5
        ).grid(row=0, column=9, padx=3, pady=3)

        tk.Label(
            ctrl_frame,
            text="點大小:"
        ).grid(row=0, column=10, padx=(12, 3), pady=3)

        tk.Entry(
            ctrl_frame,
            textvariable=marker_size_var,
            width=5
        ).grid(row=0, column=11, padx=3, pady=3)

        tk.Checkbutton(
            ctrl_frame,
            text="強制連線",
            variable=force_line_var
        ).grid(row=0, column=12, padx=8, pady=3)

        tk.Checkbutton(
            ctrl_frame,
            text="IOF 使用 Log Y",
            variable=leakage_log_var
        ).grid(row=0, column=13, padx=8, pady=3)
        tk.Label(
            ctrl_frame,
            text="Xmin（空白=自動）:"
        ).grid(row=1, column=0, padx=3, pady=3, sticky="w")

        tk.Entry(
            ctrl_frame,
            textvariable=xmin_var,
            width=8
        ).grid(row=1, column=1, padx=3, pady=3)

        tk.Label(
            ctrl_frame,
            text="Xmax（空白=自動）:"
        ).grid(row=1, column=2, padx=(12, 3), pady=3, sticky="w")

        tk.Entry(
            ctrl_frame,
            textvariable=xmax_var,
            width=8
        ).grid(row=1, column=3, padx=3, pady=3)

        # -------------------------------------------------
        # WAT item 選擇區
        # -------------------------------------------------
        item_frame = tk.LabelFrame(
            top_win,
            text="選擇要畫的 WAT Item，可複選"
        )
        item_frame.pack(
            side=tk.TOP,
            fill=tk.X,
            padx=10,
            pady=5
        )

        wat_listbox = tk.Listbox(
            item_frame,
            selectmode=tk.MULTIPLE,
            exportselection=False,
            height=3
        )
        wat_listbox.pack(
            side=tk.LEFT,
            fill=tk.X,
            expand=True,
            padx=5,
            pady=5
        )

        item_scrollbar = tk.Scrollbar(
            item_frame,
            orient=tk.VERTICAL,
            command=wat_listbox.yview
        )
        item_scrollbar.pack(
            side=tk.LEFT,
            fill=tk.Y,
            pady=5
        )

        wat_listbox.config(yscrollcommand=item_scrollbar.set)

        item_btn_frame = tk.Frame(item_frame)
        item_btn_frame.pack(side=tk.LEFT, padx=8, pady=5)
        # -------------------------------------------------
        # Width / Length 篩選區
        # -------------------------------------------------
        geometry_frame = tk.LabelFrame(
            top_win,
            text="固定 Width 或 Length（兩者擇一）"
        )
        geometry_frame.pack(
            side=tk.TOP,
            fill=tk.X,
            padx=10,
            pady=5
        )

        # 選 Width 代表固定 Width，X 軸改為 Length
        width_select_frame = tk.Frame(geometry_frame)
        width_select_frame.pack(
            side=tk.LEFT,
            fill=tk.BOTH,
            expand=True,
            padx=10,
            pady=5
        )

        tk.Label(
            width_select_frame,
            text="固定 Width\n（X 軸為 Length）"
        ).pack(side=tk.TOP)

        width_listbox = tk.Listbox(
            width_select_frame,
            selectmode=tk.SINGLE,
            exportselection=False,
            height=3
        )
        width_listbox.pack(
            side=tk.TOP,
            fill=tk.X,
            expand=True
        )

        # 選 Length 代表固定 Length，X 軸改為 Width
        length_select_frame = tk.Frame(geometry_frame)
        length_select_frame.pack(
            side=tk.LEFT,
            fill=tk.BOTH,
            expand=True,
            padx=10,
            pady=5
        )

        tk.Label(
            length_select_frame,
            text="固定 Length\n（X 軸為 Width）"
        ).pack(side=tk.TOP)

        length_listbox = tk.Listbox(
            length_select_frame,
            selectmode=tk.SINGLE,
            exportselection=False,
            height=3
        )
        length_listbox.pack(
            side=tk.TOP,
            fill=tk.X,
            expand=True
        )

        geometry_hint_label = tk.Label(
            geometry_frame,
            text=(
                "操作說明：\n"
                "選 Width → 固定 Width、X 軸畫 Length\n"
                "選 Length → 固定 Length、X 軸畫 Width"
            ),
            justify=tk.LEFT,
            fg="navy"
        )
        geometry_hint_label.pack(
            side=tk.LEFT,
            padx=15,
            pady=5
        )

        # -------------------------------------------------
        # Figure
        # -------------------------------------------------
        fig = plt.figure(figsize=(12, 8))

        canvas = FigureCanvasTkAgg(
            fig,
            master=top_win
        )
        canvas.get_tk_widget().pack(
            side=tk.TOP,
            fill=tk.BOTH,
            expand=True
        )

        # -------------------------------------------------
        # 依照 Device 更新 Testkey Type
        # -------------------------------------------------
        def refresh_testkey_types(event=None):
            selected_device = device_var.get()

            filtered = metadata_view[
                metadata_view["_key_device"] == selected_device
            ]

            type_values = sorted(
                filtered["testkey_type"]
                .dropna()
                .astype(str)
                .unique()
                .tolist()
            )

            type_combo["values"] = type_values

            current_type = testkey_type_var.get()

            if current_type not in type_values:
                if type_values:
                    testkey_type_var.set(type_values[0])
                else:
                    testkey_type_var.set("")

            refresh_wat_items()
            refresh_geometry_lists()

        def on_testkey_type_changed(event=None):
            refresh_wat_items()
            refresh_geometry_lists()

        geometry_event_lock = False

        def get_selected_listbox_float(listbox):
            selection = listbox.curselection()

            if not selection:
                return None

            try:
                return float(listbox.get(selection[0]))
            except (TypeError, ValueError):
                return None

        def find_and_select_value(listbox, target_value):
            """
            在 Listbox 中找出接近 target_value 的值並選取。
            """
            if target_value is None:
                return False

            for index in range(listbox.size()):
                try:
                    value = float(listbox.get(index))
                except (TypeError, ValueError):
                    continue

                if np.isclose(value, target_value):
                    listbox.selection_set(index)
                    listbox.see(index)
                    return True

            return False

        def refresh_geometry_lists(event=None):
            """
            根據目前選擇的 Device 和 Testkey Type，
            更新可選擇的 Width / Length。
            """
            nonlocal geometry_event_lock

            selected_device = device_var.get()
            selected_type = testkey_type_var.get()

            filtered = get_filtered_metadata(selected_device, selected_type)

            widths = sorted(
                filtered["_num_width"]
                .dropna()
                .unique()
                .tolist(),
                reverse=True
            )

            lengths = sorted(
                filtered["_num_length"]
                .dropna()
                .unique()
                .tolist(),
                reverse=True
            )

            # 記住更新前選了什麼
            previous_width = get_selected_listbox_float(width_listbox)
            previous_length = get_selected_listbox_float(length_listbox)

            if previous_width is not None:
                previous_mode = "fixed_width"
            elif previous_length is not None:
                previous_mode = "fixed_length"
            else:
                previous_mode = None

            geometry_event_lock = True

            try:
                width_listbox.delete(0, tk.END)
                length_listbox.delete(0, tk.END)

                for width in widths:
                    width_listbox.insert(tk.END, f"{width:g}")

                for length in lengths:
                    length_listbox.insert(tk.END, f"{length:g}")

                restored = False

                # 優先恢復使用者上一次的選擇
                if previous_mode == "fixed_width":
                    restored = find_and_select_value(
                        width_listbox,
                        previous_width
                    )

                elif previous_mode == "fixed_length":
                    restored = find_and_select_value(
                        length_listbox,
                        previous_length
                    )

                # 初次載入時，預設固定最大的 Length
                # 例如 7.2，X 軸顯示 Width
                if not restored and length_listbox.size() > 0:
                    length_listbox.selection_set(0)

            finally:
                geometry_event_lock = False

        def on_width_selected(event=None):
            """
            選擇固定 Width 時，取消 Length 選擇。
            """
            nonlocal geometry_event_lock

            if geometry_event_lock:
                return

            if not width_listbox.curselection():
                return

            geometry_event_lock = True

            try:
                length_listbox.selection_clear(0, tk.END)
            finally:
                geometry_event_lock = False

        def on_length_selected(event=None):
            """
            選擇固定 Length 時，取消 Width 選擇。
            """
            nonlocal geometry_event_lock

            if geometry_event_lock:
                return

            if not length_listbox.curselection():
                return

            geometry_event_lock = True

            try:
                width_listbox.selection_clear(0, tk.END)
            finally:
                geometry_event_lock = False

        width_listbox.bind(
            "<<ListboxSelect>>",
            on_width_selected
        )

        length_listbox.bind(
            "<<ListboxSelect>>",
            on_length_selected
        )

        # -------------------------------------------------
        # 依照 Device、Type 更新 WAT item
        # -------------------------------------------------
        def refresh_wat_items(event=None, use_default=True):
            selected_device = device_var.get()
            selected_type = testkey_type_var.get()

            # 記住目前已經選擇的項目
            old_selected = {
                wat_listbox.get(index)
                for index in wat_listbox.curselection()
            }

            filtered = get_filtered_metadata(selected_device, selected_type)

            items = sorted(
                filtered["_key_item"]
                .dropna()
                .unique()
                .tolist(),
                key=str.upper
            )

            wat_listbox.delete(0, tk.END)

            for item in items:
                wat_listbox.insert(tk.END, item)

            available_item_set = set(items)

            # 只保留目前 Device 中確實存在的舊選擇
            valid_old_selected = (
                old_selected & available_item_set
            )

            if valid_old_selected:
                select_items = valid_old_selected

            elif use_default:
                device_defaults = set(
                    get_default_items(selected_device, items)
                )

                select_items = (
                    device_defaults & available_item_set
                )

                # 如果標準預設項目不存在，使用候選項目
                if not select_items:
                    if str(selected_device).upper().endswith("P"):
                        fallback_candidates = [
                            "VTSP",
                            "VTOP",
                            "VTLP",
                            "IDSP",
                            "IDLP",
                            "IOF1P",
                            "VtsP",
                            "VtlP",
                            "IONDP",
                            "IOFDP",
                        ]
                    else:
                        fallback_candidates = [
                            "VTSN",
                            "VTON",
                            "VTLN",
                            "IDSN",
                            "IDLN",
                            "IOF1N",
                            "VtsN",
                            "VtlN",
                            "IONDN",
                            "IOFDN",
                        ]

                    select_items = {
                        item
                        for item in fallback_candidates
                        if item in available_item_set
                    }

                # 如果候選項目也沒有，至少自動選前四個
                if not select_items:
                    select_items = set(items[:4])

            else:
                select_items = set()

            # 套用選擇
            for index, item in enumerate(items):
                if item in select_items:
                    wat_listbox.selection_set(index)

        def select_default_items():
            wat_listbox.selection_clear(0, tk.END)

            selected_device = device_var.get()

            all_items = [
                wat_listbox.get(index)
                for index in range(wat_listbox.size())
            ]

            default_items = set(
                get_default_items(selected_device, all_items)
            )

            selected_count = 0

            for index, item in enumerate(all_items):
                if item in default_items:
                    wat_listbox.selection_set(index)
                    selected_count += 1

            # 如果標準預設不存在，選擇適合該 polarity 的候選項目
            if selected_count == 0:
                is_pmos = (
                    str(selected_device)
                    .strip()
                    .upper()
                    .endswith("P")
                )

                if is_pmos:
                    fallback_candidates = [
                            "VTSP",
                            "VTOP",
                            "VTLP",
                            "IDSP",
                            "IDLP",
                            "IOF1P",
                            "VtsP",
                            "VtlP",
                            "IONDP",
                            "IOFDP",
                        ]
                else:
                    fallback_candidates = [
                            "VTSN",
                            "VTON",
                            "VTLN",
                            "IDSN",
                            "IDLN",
                            "IOF1N",
                            "VtsN",
                            "VtlN",
                            "IONDN",
                            "IOFDN",
                    ]

                for candidate in fallback_candidates:
                    if candidate not in all_items:
                        continue

                    index = all_items.index(candidate)
                    wat_listbox.selection_set(index)
                    selected_count += 1

                    if selected_count >= 4:
                        break

            # 還是沒選到時，至少選前四個
            if selected_count == 0:
                end_index = min(4, wat_listbox.size())

                for index in range(end_index):
                    wat_listbox.selection_set(index)

        def select_all_items():
            wat_listbox.selection_set(0, tk.END)

        def clear_all_items():
            wat_listbox.selection_clear(0, tk.END)

        tk.Button(
            item_btn_frame,
            text="選擇預設",
            width=10,
            command=select_default_items
        ).pack(pady=2)

        tk.Button(
            item_btn_frame,
            text="全部選擇",
            width=10,
            command=select_all_items
        ).pack(pady=2)

        tk.Button(
            item_btn_frame,
            text="全部取消",
            width=10,
            command=clear_all_items
        ).pack(pady=2)

        # normalize_wat_current 已移到模組層（WLPlotCache.group_median 使用），
        # 這裡不再重複定義。

        # -------------------------------------------------
        # 本次要用的欄位（只做元数据处理，數值轉換交給 WLPlotCache）
        # -------------------------------------------------
        def prepare_plot_data(
            filtered_metadata,
            selected_items,
            fixed_field,
            fixed_value,
        ):
            selected_metadata = filtered_metadata.loc[
                filtered_metadata["_key_item"].isin(list(selected_items))
                & np.isclose(
                    filtered_metadata[
                        "_num_length" if fixed_field == "length" else "_num_width"
                    ].to_numpy(dtype=float),
                    float(fixed_value),
                )
            ]

            columns = list(dict.fromkeys(
                column
                for column in selected_metadata["column"]
                if column in self.df_output.columns
            ))

            print(
                f"[No-Fin] 本次數值資料："
                f"{len(self.df_output)} 列 × "
                f"{len(columns)} 欄"
            )

            return columns

        # -------------------------------------------------
        # geometry 分組
        #
        # 同一組 (Device, Type, WAT item, 固定條件, X 軸) 只算一次，
        # 之後每次重繪直接重用，不再做 astype / isclose / copy。
        # -------------------------------------------------
        def get_geometry_groups(
            filtered_metadata,
            selected_device,
            selected_type,
            wat_item,
            x_axis_field,
            fixed_field,
            fixed_value,
        ):
            """
            回傳 (status, x_values, groups, specs)

            status:
                "ok"         -> 有資料
                "no_item"    -> 這個 Device 沒有這個 WAT item
                "no_geometry"-> 固定 Width/Length 沒有符合的列
                "no_x"       -> X 軸數值全部無效
            """
            key = (
                selected_device,
                selected_type,
                wat_item,
                x_axis_field,
                fixed_field,
                float(fixed_value),
            )

            cached = geometry_cache.get(key)

            if cached is not None:
                return cached

            item_key = str(wat_item).strip()
            item_cache_key = (selected_device, selected_type, item_key)
            item_frame = item_frame_cache.get(item_cache_key)

            if item_frame is None:
                item_frame = filtered_metadata[
                    filtered_metadata["_key_item"] == item_key
                ]
                item_frame_cache[item_cache_key] = item_frame

            if item_frame.empty:
                result = ("no_item", [], [], [])
                geometry_cache[key] = result
                return result

            fixed_name = (
                "_num_length" if fixed_field == "length" else "_num_width"
            )
            fixed_array = item_frame[fixed_name].to_numpy(dtype=float)

            selected_frame = item_frame[
                np.isclose(fixed_array, float(fixed_value))
            ]

            if selected_frame.empty:
                result = ("no_geometry", [], [], [])
                geometry_cache[key] = result
                return result

            x_name = "_num_length" if x_axis_field == "length" else "_num_width"
            x_array = selected_frame[x_name].to_numpy(dtype=float)
            width_array = selected_frame["width"].to_numpy(dtype=float)
            column_values = selected_frame["column"].tolist()

            finite_mask = np.isfinite(x_array)

            if not finite_mask.any():
                result = ("no_x", [], [], [])
                geometry_cache[key] = result
                return result

            # X 座標分組：原本每個 X 點都要對整批欄位做一次 np.isclose，
            # 這裡改成先對 unique 值排序，再把「is_close 視為同一點」的值合併。
            unique_sorted = np.unique(x_array[finite_mask])
            clusters = []

            for x_value in unique_sorted:
                if clusters and np.isclose(x_value, clusters[-1][0]):
                    clusters[-1][1].append(float(x_value))
                else:
                    clusters.append((float(x_value), [float(x_value)]))

            value_to_cluster = {}

            for cluster_index, (_, members) in enumerate(clusters):
                for value in members:
                    value_to_cluster[value] = cluster_index

            group_columns = [[] for _ in clusters]
            group_widths = [np.nan] * len(clusters)

            for row_index in range(len(column_values)):
                x_value = x_array[row_index]

                if not np.isfinite(x_value):
                    continue

                cluster_index = value_to_cluster.get(float(x_value))

                if cluster_index is None:
                    continue

                # 第一筆列的 width 作為該 geometry 的 normalization 用 Width
                # （與舊版 x_rows.iloc[0]["width"] 相同）
                if not group_columns[cluster_index]:
                    group_widths[cluster_index] = float(width_array[row_index])

                group_columns[cluster_index].append(column_values[row_index])

            x_values = [cluster[0] for cluster in clusters]
            groups = []
            specs = []

            for cluster_index, x_value in enumerate(x_values):
                columns = tuple(group_columns[cluster_index])

                groups.append({
                    "x_value": x_value,
                    "width": group_widths[cluster_index],
                    "columns": columns,
                })

                # Model Target 已經是 uA/um 或 pA/um，
                # 所以 Target_X 不需要再做 normalization
                specs.append(get_spec_values(columns))

            result = ("ok", x_values, groups, specs)
            geometry_cache[key] = result
            return result

        # -------------------------------------------------
        # 某一群組、某一組欄位的 median（結果會快取）
        # -------------------------------------------------
        def get_group_medians(
            groups,
            selected_device,
            selected_type,
            wat_item,
            x_axis_field,
            fixed_field,
            fixed_value,
            use_leakage_log,
        ):
            key = (
                selected_device,
                selected_type,
                wat_item,
                x_axis_field,
                fixed_field,
                float(fixed_value),
                bool(use_leakage_log),
            )

            cached = median_cache.get(key)

            if cached is not None:
                return cached

            plot_data = get_plot_cache()
            medians = {}

            for hue_value in hue_order:
                values = []

                for geometry_info in groups:
                    values.append(
                        plot_data.group_median(
                            column_names=geometry_info["columns"],
                            hue_value=hue_value,
                            wat_item=wat_item,
                            width=geometry_info["width"],
                            use_leakage_log=use_leakage_log,
                        )
                    )

                medians[hue_value] = values

            median_cache[key] = medians
            return medians

        # -------------------------------------------------
        # subplot / artist 重用
        #
        # 舊版每次重繪都 fig.clear() + fig.subplots()，
        # 等於把所有 Axes、刻度、Legend 的 artist 全部重建。
        # grid 形狀沒變時，我們沿用同一組 Axes 與 Line2D，
        # 只更新資料與必要的樣式。
        # -------------------------------------------------
        grid_state = {"shape": None, "axes": [], "slots": []}

        def new_slot(ax):
            return {
                "ax": ax,
                "spec_lines": None,
                "hue_lines": None,
                "legend": None,
                "legend_key": None,
                "content_key": None,
            }

        def reset_axis_for_message(ax, slot):
            """
            提示文字用的 Axes 需要跟「全新 Axes」一樣：
            linear scale、沒有線段/Legend、標籤與刻度回到預設。
            """
            ax.clear()
            clear_slot_artists(ax, slot)

        def clear_slot_artists(ax, slot):
            for line in list(ax.lines):
                line.remove()

            if ax.get_legend() is not None:
                ax.legend_.remove()

            slot["spec_lines"] = None
            slot["hue_lines"] = None
            slot["legend"] = None
            slot["legend_key"] = None
            slot["content_key"] = None

        def ensure_grid(rows, cols):
            shape = (rows, cols)

            if grid_state["shape"] == shape:
                return grid_state["axes"], grid_state["slots"], True

            fig.clear()

            axes_grid = fig.subplots(
                rows,
                cols,
                squeeze=False,
            )
            axes_list = list(axes_grid.ravel())

            grid_state["shape"] = shape
            grid_state["axes"] = axes_list
            grid_state["slots"] = [new_slot(ax) for ax in axes_list]

            return axes_list, grid_state["slots"], False

        # -------------------------------------------------
        # 畫單一 WAT item
        # -------------------------------------------------
        def draw_item_subplot(
            ax,
            slot,
            filtered_metadata,
            selected_device,
            selected_type,
            wat_item,
            x_axis_field,
            fixed_field,
            fixed_value,
            legend_fontsize,
            legend_ncol,
            title_pad,
            marker_size,
            force_line,
            use_leakage_log,
            x_min=None,
            x_max=None,
        ):
            """
            x_axis_field:
                "width"  -> 固定 Length，X 軸為 Width
                "length" -> 固定 Width，X 軸為 Length

            fixed_field:
                "length" 或 "width"
            """
            status, x_values, x_geometry_groups, specs = get_geometry_groups(
                filtered_metadata=filtered_metadata,
                selected_device=selected_device,
                selected_type=selected_type,
                wat_item=wat_item,
                x_axis_field=x_axis_field,
                fixed_field=fixed_field,
                fixed_value=fixed_value,
            )

            # -------------------------------------------------
            # 這個 Device 沒有這個 WAT item / X 軸數值無效
            # -------------------------------------------------
            if status == "no_item" or status == "no_x":
                if not ax.get_visible():
                    return

                clear_slot_artists(ax, slot)
                ax.set_visible(False)
                return

            # -------------------------------------------------
            # 固定 Width / Length 沒有資料：顯示提示文字
            # -------------------------------------------------
            if status == "no_geometry":
                reset_axis_for_message(ax, slot)
                ax.text(
                    0.5,
                    0.5,
                    (
                        f"{wat_item}\n"
                        f"找不到 {fixed_field}={fixed_value:g} 的資料"
                    ),
                    transform=ax.transAxes,
                    ha="center",
                    va="center"
                )
                ax.set_title(wat_item)

                # 舊版在 redraw 結尾的 for 迴圈也會把這顆 Axes 設成 log X
                # （空軸範圍 (0, 1) 時不會改 locator），這裡維持同樣結果
                if ax.get_xscale() != "log":
                    ax.set_xscale("log")

                return

            ax.set_visible(True)

            spec_low = [spec[0] for spec in specs]
            spec_target = [spec[1] for spec in specs]
            spec_high = [spec[2] for spec in specs]

            # -------------------------------------------------
            # 畫 Spec
            #
            # 同一張 subplot 的 Line2D 會重複使用，
            # 之後的重繪只有 set_data，不再重新建立 artist。
            # -------------------------------------------------
            show_low = not all(pd.isna(value) for value in spec_low)
            show_target = not all(pd.isna(value) for value in spec_target)
            show_high = not all(pd.isna(value) for value in spec_high)

            medians_by_hue = get_group_medians(
                groups=x_geometry_groups,
                selected_device=selected_device,
                selected_type=selected_type,
                wat_item=wat_item,
                x_axis_field=x_axis_field,
                fixed_field=fixed_field,
                fixed_value=fixed_value,
                use_leakage_log=use_leakage_log,
            )

            # artist 結構（Spec 線的存在與群組順序）沒有變化時才重用
            content_key = (
                show_low,
                show_target,
                show_high,
                tuple(hue_order),
            )

            if slot["content_key"] != content_key:
                clear_slot_artists(ax, slot)

            spec_definitions = (
                (show_low, spec_low, 1.2),
                (show_target, spec_target, 1.5),
                (show_high, spec_high, 1.2),
            )

            spec_lines = slot["spec_lines"]

            if spec_lines is None:
                spec_lines = [None, None, None]

                for index, (visible, spec_values, line_width) in enumerate(spec_definitions):
                    if not visible:
                        continue

                    line, = ax.plot(
                        x_values,
                        spec_values,
                        color="black",
                        linestyle="-",
                        linewidth=line_width,
                        alpha=0.8,
                        zorder=1
                    )
                    spec_lines[index] = line

                slot["spec_lines"] = spec_lines

            else:
                for index, (_, spec_values, _) in enumerate(spec_definitions):
                    line = spec_lines[index]

                    if line is not None:
                        line.set_data(x_values, spec_values)

            # -------------------------------------------------
            # 畫各 GroupName
            # -------------------------------------------------
            plot_payload = {}

            for hue_value in hue_order:
                medians = medians_by_hue[hue_value]

                if force_line:
                    valid_indexes = [
                        index
                        for index, value in enumerate(medians)
                        if not pd.isna(value)
                    ]

                    plot_x = [
                        x_values[index]
                        for index in valid_indexes
                    ]

                    plot_y = [
                        medians[index]
                        for index in valid_indexes
                    ]

                else:
                    plot_x = x_values
                    plot_y = medians

                plot_payload[hue_value] = (
                    plot_x,
                    plot_y,
                    color_dict.get(
                        hue_value,
                        "tab:blue"
                    ),
                )

            hue_lines = slot["hue_lines"]

            if hue_lines is None:
                hue_lines = {}

                for hue_value in hue_order:
                    plot_x, plot_y, color = plot_payload[hue_value]

                    line, = ax.plot(
                        plot_x,
                        plot_y,
                        marker="o",
                        color=color,
                        linewidth=1,
                        markersize=marker_size,
                        label=str(hue_value),
                        zorder=5
                    )
                    hue_lines[hue_value] = line

                slot["hue_lines"] = hue_lines

            else:
                for hue_value in hue_order:
                    plot_x, plot_y, color = plot_payload[hue_value]
                    line = hue_lines[hue_value]

                    line.set_data(plot_x, plot_y)
                    line.set_color(color)
                    line.set_markersize(marker_size)

            slot["content_key"] = content_key

            # -------------------------------------------------
            # X 軸標題及刻度
            # -------------------------------------------------
            if x_axis_field == "width":
                x_axis_title = "Width (um)"
                fixed_title = f"Length = {fixed_value:g} um"
            else:
                x_axis_title = "Length (um)"
                fixed_title = f"Width = {fixed_value:g} um"

            ax.set_xlabel(
                x_axis_title,
                fontsize=8,
                labelpad=2
            )

            item_upper = str(wat_item).strip().upper()

            if item_upper.startswith("IOF"):
                ylabel = f"{wat_item} (pA/um)"

            elif item_upper.startswith("ID"):
                ylabel = f"{wat_item} (uA/um)"

            else:
                ylabel = wat_item

            ax.set_ylabel(
                ylabel,
                fontsize=8,
                labelpad=2
            )

            # -------------------------------------------------
            # X 軸固定使用 Log Scale
            # 範圍固定為 0.1 ～ 10
            # 主要刻度只顯示 0.1、1、10
            #
            # 舊版這裡把 set_xscale 叫了 3 次（其中兩次在 redraw 尾巴的
            # for 迴圈），每次都會重建 scale / locator / formatter；
            # 現在只設定一次，並直接放上位在最後才會生效的 decade 刻度。
            # -------------------------------------------------
            if ax.get_xscale() != "log":
                ax.set_xscale("log")

            positive_x = [
                float(value)
                for value in x_values
                if np.isfinite(value) and float(value) > 0
            ]

            xlim_positive = False

            if positive_x:
                data_min = min(positive_x)
                data_max = max(positive_x)

                # Xmin / Xmax 空白時，自動使用目前資料範圍
                lower = x_min if x_min is not None else data_min * 0.9
                upper = x_max if x_max is not None else data_max * 1.1

                if lower >= upper:
                    raise ValueError(
                        f"{wat_item} 的 X 軸範圍錯誤：Xmin 必須小於 Xmax。"
                    )

                ax.set_xlim(lower, upper)
                xlim_positive = True

            # 主要刻度只使用 10 的整數次方；次要刻度不顯示文字
            if xlim_positive:
                xmin, xmax = ax.get_xlim()

                first_exp = math.ceil(math.log10(xmin))
                last_exp = math.floor(math.log10(xmax))

                decade_ticks = [
                    10.0 ** exponent
                    for exponent in range(first_exp, last_exp + 1)
                ]

                ax.xaxis.set_major_locator(FixedLocator(decade_ticks))

            else:
                ax.xaxis.set_major_locator(
                    LogLocator(base=10.0, subs=(1.0,))
                )

            ax.xaxis.set_major_formatter(
                LogFormatterMathtext(base=10.0, labelOnlyBase=True)
            )
            ax.xaxis.set_minor_locator(NullLocator())
            ax.xaxis.set_minor_formatter(NullFormatter())

            ax.tick_params(
                axis="x",
                which="major",
                labelsize=7,
                pad=2,
                length=4
            )

            ax.tick_params(
                axis="x",
                which="minor",
                length=2
            )

            ax.tick_params(
                axis="y",
                which="both",
                labelsize=7,
                pad=2
            )

            # -------------------------------------------------
            # Leakage 類型使用 Log Y
            # -------------------------------------------------
            upper_item = wat_item.upper()

            want_log_y = bool(use_leakage_log and upper_item.startswith("IOF"))

            if want_log_y:
                if ax.get_yscale() != "log":
                    ax.set_yscale("log")

            elif ax.get_yscale() != "linear":
                # 重繪沿用同一個 Axes 時，要還原成與舊版「全新 Axes」一樣的線性軸
                ax.set_yscale("linear")

            # 線段資料更新過，Y 軸範圍要在正確的 scale 下重算
            # （X 軸範圍已經明確設定，scalex=False 不會動它）
            ax.relim(visible_only=True)
            ax.autoscale_view(scalex=False)

            ax.grid(
                True,
                linestyle="--",
                alpha=0.6
            )

            # -------------------------------------------------
            # Legend 和標題
            # -------------------------------------------------
            group_count = len(hue_order)

            ncols = legend_ncol if legend_ncol > 0 else 7

            if group_count > 0:
                ncols = min(ncols, group_count)

            ncols = max(1, ncols)

            legend_rows = (
                math.ceil(group_count / ncols)
                if group_count > 0
                else 0
            )

            # 標題和 Legend 採用固定且較小的間距
            compact_title_pad = max(
                title_pad,
                legend_rows * legend_fontsize + 10
            )

            ax.set_title(
                f"{wat_item} ({fixed_title})",
                fontsize=9,
                pad=compact_title_pad
            )

            if group_count > 0:
                # Legend 的 handle 是建立當下複製線段樣式的，
                # 所以只有在群組順序/顏色/點大小/字體/欄數改變時才重建。
                legend_key = (
                    tuple(str(value) for value in hue_order),
                    tuple(
                        str(color_dict.get(value, "tab:blue"))
                        for value in hue_order
                    ),
                    int(marker_size),
                    int(max(5, legend_fontsize)),
                    int(ncols),
                )

                if slot["legend_key"] != legend_key or ax.get_legend() is None:
                    if ax.get_legend() is not None:
                        ax.legend_.remove()

                    ax.legend(
                        fontsize=max(5, legend_fontsize),
                        loc="lower center",
                        bbox_to_anchor=(0.5, 1.005),
                        ncol=ncols,

                        # 縮小 Legend 內外留白
                        borderaxespad=0.0,
                        borderpad=0.15,
                        labelspacing=0.15,
                        columnspacing=0.6,
                        handlelength=1.2,
                        handletextpad=0.25,

                        # 不顯示 Legend 外框，可節省視覺空間
                        frameon=False
                    )

                    slot["legend"] = ax.get_legend()
                    slot["legend_key"] = legend_key

        # -------------------------------------------------
        # 重繪
        # -------------------------------------------------
        def redraw():
            selected_indexes = wat_listbox.curselection()

            selected_items = [
                wat_listbox.get(index)
                for index in selected_indexes
            ]

            if not selected_items:
                messagebox.showwarning(
                    "警告",
                    "請至少選擇一個 WAT Item。"
                )
                return

            selected_width = get_selected_listbox_float(
                width_listbox
            )

            selected_length = get_selected_listbox_float(
                length_listbox
            )

            # Width、Length 只能擇一
            if (
                selected_width is not None and
                selected_length is not None
            ):
                messagebox.showwarning(
                    "警告",
                    "Width 和 Length 只能選擇一個固定條件。"
                )
                return

            if (
                selected_width is None and
                selected_length is None
            ):
                messagebox.showwarning(
                    "警告",
                    (
                        "請選擇固定 Width 或固定 Length。\n\n"
                        "固定 Width：X 軸為 Length\n"
                        "固定 Length：X 軸為 Width"
                    )
                )
                return

            # -------------------------------------------------
            # 判斷 X 軸
            # -------------------------------------------------
            if selected_length is not None:
                # 固定 Length，X 軸為 Width
                x_axis_field = "width"
                fixed_field = "length"
                fixed_value = selected_length

                sweep_description = (
                    f"Fixed Length = {fixed_value:g} um, "
                    f"X-axis = Width"
                )

            else:
                # 固定 Width，X 軸為 Length
                x_axis_field = "length"
                fixed_field = "width"
                fixed_value = selected_width

                sweep_description = (
                    f"Fixed Width = {fixed_value:g} um, "
                    f"X-axis = Length"
                )

            selected_device = device_var.get()
            selected_type = testkey_type_var.get()

            filtered_metadata = get_filtered_metadata(
                selected_device,
                selected_type,
            )

            def parse_optional_x_limit(var, label):
                text = var.get().strip()

                if not text:
                    return None

                try:
                    value = float(text)
                except ValueError:
                    raise ValueError(f"{label} 必須是數字，或留白使用自動範圍。")

                if not np.isfinite(value) or value <= 0:
                    raise ValueError(f"{label} 必須大於 0。")

                return value

            try:
                x_min = parse_optional_x_limit(xmin_var, "Xmin")
                x_max = parse_optional_x_limit(xmax_var, "Xmax")

                if x_min is not None and x_max is not None and x_min >= x_max:
                    raise ValueError("Xmin 必須小於 Xmax。")

            except ValueError as exc:
                messagebox.showwarning("X 軸設定錯誤", str(exc))
                return

            prepare_plot_data(
                filtered_metadata=filtered_metadata,
                selected_items=selected_items,
                fixed_field=fixed_field,
                fixed_value=fixed_value,
            )

            try:
                legend_ncol = max(1, ncol_var.get())
            except Exception:
                legend_ncol = 7

            try:
                legend_fontsize = max(1, fontsize_var.get())
            except Exception:
                legend_fontsize = 6

            try:
                title_pad = max(0, pad_var.get())
            except Exception:
                title_pad = 10

            try:
                marker_size = max(1, marker_size_var.get())
            except Exception:
                marker_size = 4

            try:
                force_line = bool(force_line_var.get())
            except Exception:
                force_line = False

            try:
                use_leakage_log = bool(leakage_log_var.get())
            except Exception:
                use_leakage_log = True

            plot_count = len(selected_items)
            subplot_columns = min(3, plot_count)
            subplot_rows = math.ceil(
                plot_count / subplot_columns
            )

            # grid 形狀沒變就沿用同一組 Axes / Line2D / Legend
            flat_axes, slots, reused = ensure_grid(
                subplot_rows,
                subplot_columns,
            )

            fig.suptitle(
                (
                    f"No-Fin Thru W/L Trend Charts  |  "
                    f"Device={selected_device}  |  "
                    f"Type={selected_type}  |  "
                    f"{sweep_description}"
                ),
                fontsize=12,
                fontweight="bold",
                y=0.975
            )

            for index, wat_item in enumerate(selected_items):
                draw_item_subplot(
                    ax=flat_axes[index],
                    slot=slots[index],
                    filtered_metadata=filtered_metadata,
                    selected_device=selected_device,
                    selected_type=selected_type,
                    wat_item=wat_item,

                    # 新增的 Width / Length 參數
                    x_axis_field=x_axis_field,
                    fixed_field=fixed_field,
                    fixed_value=fixed_value,

                    legend_fontsize=legend_fontsize,
                    legend_ncol=legend_ncol,
                    title_pad=title_pad,
                    marker_size=marker_size,
                    force_line=force_line,
                    use_leakage_log=use_leakage_log,
                    x_min=x_min,
                    x_max=x_max,
                )

            # 隱藏多餘 subplot
            for index in range(plot_count, len(flat_axes)):
                if flat_axes[index].get_visible():
                    clear_slot_artists(flat_axes[index], slots[index])
                    flat_axes[index].set_visible(False)

            # 不使用 tight_layout，因為 tight_layout 會把放在座標軸上方的
            # Legend 一併計算，容易在 subplot 之間產生大量留白
            fig.subplots_adjust(
                left=0.055,
                right=0.985,
                bottom=0.075,
                top=0.86,

                # subplot 左右間距
                wspace=0.28,

                # subplot 上下間距
                hspace=0.42
            )

            canvas.draw_idle()

        # -------------------------------------------------
        # Event binding
        # -------------------------------------------------
        device_combo.bind(
            "<<ComboboxSelected>>",
            refresh_testkey_types
        )

        type_combo.bind(
            "<<ComboboxSelected>>",
            on_testkey_type_changed
        )

        tk.Button(
            ctrl_frame,
            text="套用並重繪",
            command=redraw
        ).grid(
            row=0,
            column=14,
            padx=15,
            pady=3
        )

        # -------------------------------------------------
        # 底部按鈕
        # -------------------------------------------------
        btn_frame = tk.Frame(top_win)
        btn_frame.pack(
            side=tk.BOTTOM,
            fill=tk.X,
            pady=8
        )

        def save_fig():
            path = filedialog.asksaveasfilename(
                defaultextension=".png",
                filetypes=[
                    ("PNG", "*.png"),
                    ("PDF", "*.pdf"),
                    ("SVG", "*.svg"),
                ]
            )

            if not path:
                return

            fig.savefig(
                path,
                dpi=300,
                bbox_inches="tight"
            )

            messagebox.showinfo(
                "完成",
                "圖片已儲存。"
            )

        def on_close():
            plt.close(fig)
            top_win.destroy()

        top_win.protocol(
            "WM_DELETE_WINDOW",
            on_close
        )

        tk.Button(
            btn_frame,
            text="儲存圖片",
            width=12,
            command=save_fig
        ).pack(
            side=tk.LEFT,
            padx=(20, 5)
        )

        tk.Button(
            btn_frame,
            text="複製到剪貼簿",
            width=15,
            command=lambda: copy_fig_to_clipboard_windows(fig)
        ).pack(
            side=tk.LEFT,
            padx=5
        )

        tk.Button(
            btn_frame,
            text="關閉視窗",
            width=12,
            command=on_close
        ).pack(
            side=tk.RIGHT,
            padx=(0, 20)
        )

        # -------------------------------------------------
        # 初始化選項及第一次畫圖
        # -------------------------------------------------
        refresh_testkey_types()
        select_default_items()

        if wat_listbox.curselection():
            redraw()

    def plot_wl_trend_chart(self):
        if self.settings_df is None or self.settings_df.empty:
            messagebox.showwarning("警告", "尚未載入設定檔，或設定檔為空。")
            return
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "尚未載入原始資料 (df_output)。")
            return

        hue_col = self.plot_state.hue_col
        if not hue_col or hue_col not in self.df_output.columns:
            hue_col = "GroupName" if "GroupName" in self.df_output.columns else None
        if not hue_col:
            messagebox.showerror("錯誤", "資料中找不到可用於分類的群組欄位 (如 GroupName)。")
            return

        hue_order = self.plot_state.hue_order or list(dict.fromkeys(self.df_output[hue_col].dropna().tolist()))
        color_dict = self.plot_state.color_dict or {}

        try:
            # matplotlib 3.7+ 建議用 colormaps；舊版仍保留 get_cmap 備援
            cmap = matplotlib.colormaps["tab10"].colors
        except Exception:
            cmap = plt.cm.get_cmap("tab10").colors

        for i, val in enumerate(hue_order):
            if val not in color_dict:
                color_dict[val] = cmap[i % len(cmap)]
        # -------------------------------------------------
        # 自動判斷是否為無 Fin 的新 W/L 格式
        # -------------------------------------------------
        no_fin_metadata = self._parse_no_fin_wl_columns()

        print(f"[No-Fin] 解析到的欄位數：{len(no_fin_metadata)}")

        if not no_fin_metadata.empty:
            geometry_df = no_fin_metadata[
                ["device", "testkey_type", "width", "length"]
            ].drop_duplicates()

            geometry_count = len(geometry_df)

            print(f"[No-Fin] geometry 數量：{geometry_count}")
            print(geometry_df.head(10).to_string(index=False))

            if geometry_count >= 2:
                print("[No-Fin] 進入 No-Fin 繪圖分支")

                self._plot_no_fin_wl_window(
                    metadata_df=no_fin_metadata,
                    hue_col=hue_col,
                    hue_order=hue_order,
                    color_dict=color_dict,
                )
                return

            print("[No-Fin] geometry 少於 2，改走 Fin 分支")

        else:
            print("[No-Fin] 沒有符合格式的欄位，改走 Fin 分支")
            print("[No-Fin] 原始欄位範例：")

            for col in list(self.df_output.columns)[:20]:
                print(repr(col))

        L_values = [0.016, 0.02, 0.036, 0.072, 0.25]
        L_strs = ["p016", "p02", "p036", "p072", "p25"]
        Fin_values = [1, 2, 3, 4, 20]
        Fin_strs = ["fin1", "fin2", "fin3", "fin4", "fin20"]

        devices = {
            "NMOS_uLVT": {"prefix": "Nfet", "Vts": "VtsN", "IDS": "IONDN", "IOF": "IOFDN", "suffix": "p7V_uL", "label": "uLVT"},
            "PMOS_uLVT": {"prefix": "Pfet", "Vts": "VtsP", "IDS": "IONDP", "IOF": "IOFDP", "suffix": "p7V_uL", "label": "uLVT"},
            "NMOS_RVT":  {"prefix": "Nfet", "Vts": "VtsN", "IDS": "IONDN", "IOF": "IOFDN", "suffix": "p7V_R",  "label": "RVT"},
            "PMOS_RVT":  {"prefix": "Pfet", "Vts": "VtsP", "IDS": "IONDP", "IOF": "IOFDP", "suffix": "p7V_R",  "label": "RVT"},
        }

        # -------------------------------------------------
        # 舊版 Fin 分支的加速準備
        #
        # 舊版每個 X 點、每個群組都做
        #     self.df_output[self.df_output[hue_col] == hue_val]
        # 這是「整張表布林遮罩 + 整張表 copy」，
        # 欄位多時（幾千欄 WAT）一次就是幾十 MB，
        # 24 個點 x 群組數次下来會變成最主要的成本。
        # 這裡改成：群組列位置算一次、欄位數值轉換一次、median 直接走 numpy。
        # -------------------------------------------------
        settings_for_spec = self.settings_df
        spec_first_target = {}

        if {"Category", "x_col", "Target_X"}.issubset(settings_for_spec.columns):
            for category_value, x_value, target_value in zip(
                settings_for_spec["Category"],
                settings_for_spec["x_col"],
                settings_for_spec["Target_X"],
            ):
                key = (category_value, x_value)

                # 與舊版相同：取設定檔裡第一筆符合 Category + x_col 的 Target_X
                if key not in spec_first_target:
                    spec_first_target[key] = target_value

        fin_cache = WLPlotCache(self.df_output, hue_col, hue_order)
        fin_group_positions = fin_cache.group_positions()
        fin_median_cache = {}
        output_columns = self.df_output.columns

        def fin_column_median(column, hue_value, norm_factor):
            """與舊版 (pd.to_numeric(gdf[col], errors="coerce") * norm_factor).median() 相同。"""
            cache_key = (column, hue_value, norm_factor)
            cached = fin_median_cache.get(cache_key)

            if cached is not None:
                return cached

            row_positions = fin_group_positions.get(hue_value)
            values = fin_cache.column_array(column)

            if values is None or row_positions is None or row_positions.size == 0:
                result = np.nan

            else:
                values = values[row_positions] * norm_factor

                # pandas 的 median 會跳過 NaN（含 0 * inf 產生的 NaN），
                # 但不會跳過 inf，所以這裡只滤掉 NaN。
                values = values[~np.isnan(values)]
                result = float(np.median(values)) if values.size else np.nan

            fin_median_cache[cache_key] = result
            return result

        # 加入 scatter_size (點大小) 與 force_line (強制連線) 參數
        def draw_subplot(ax, x_values, x_strs, param_prefix, suffix, mode, title_name, leg_fs, leg_ncol, title_pad, scatter_size, force_line):
            spec_L, spec_T, spec_H = [], [], []
            target_category = "Thru-W/L_Fin" if mode == "Fin" else "Thru-W/L"

            # 每個 X 點的欄位名稱與 normalization 只由幾何決定，先算一次
            point_columns = []
            point_factors = []

            for idx, x_str in enumerate(x_strs):
                if mode == "L":
                    col = f"{param_prefix}_fin4_{x_str}_{suffix}"
                    norm_factor = 1.0
                else:
                    col = f"{param_prefix}_{x_str}_p016_{suffix}"
                    fin_num = x_values[idx]
                    if "ION" in param_prefix or "IOF" in param_prefix:
                        norm_factor = ((10 + 48 * (fin_num - 1)) / 1000.0) / fin_num
                    else:
                        norm_factor = 1.0

                point_columns.append(col)
                point_factors.append(norm_factor)

                spec_vals = parse_target_x(
                    spec_first_target.get((target_category, col)),
                    allow_sequence=False,
                )
                spec_L.append(spec_vals[0]); spec_T.append(spec_vals[1]); spec_H.append(spec_vals[2])

            ax.plot(x_values, spec_L, color="black", linestyle="-", linewidth=1.2, alpha=0.8, zorder=1)
            ax.plot(x_values, spec_T, color="black", linestyle="-", linewidth=1.5, alpha=0.8, zorder=1)
            ax.plot(x_values, spec_H, color="black", linestyle="-", linewidth=1.2, alpha=0.8, zorder=1)

            for hue_val in hue_order:
                medians = []

                for column, norm_factor in zip(point_columns, point_factors):
                    if column in output_columns:
                        medians.append(fin_column_median(column, hue_val, norm_factor))
                    else:
                        medians.append(np.nan)

                color = color_dict.get(hue_val, "tab:blue")

                # ===== 根據是否強制連線，來決定如何繪製 =====
                if force_line:
                    # 濾除 NaN，使得剩下的點能接起來形成連線
                    valid_idx = [i for i, m in enumerate(medians) if not pd.isna(m)]
                    valid_x = [x_values[i] for i in valid_idx]
                    valid_y = [medians[i] for i in valid_idx]

                    if valid_x:
                        ax.plot(valid_x, valid_y, marker="o", color=color, linewidth=1,
                                markersize=scatter_size, label=f"{hue_val}", zorder=5)
                    else:
                        # 全空的話隨便畫個空的，確保有 legend
                        ax.plot([], [], marker="o", color=color, linewidth=1,
                                markersize=scatter_size, label=f"{hue_val}", zorder=5)
                else:
                    # 原本的畫法，包含 NaN 時 Matplotlib 預設會中斷線條
                    ax.plot(x_values, medians, marker="o", color=color, linewidth=1,
                            markersize=scatter_size, label=f"{hue_val}", zorder=5)

            ax.set_xscale("log")
            if mode == "L":
                ticks = [0.01, 0.1, 1]
                ax.set_xticks(ticks); ax.set_xticklabels([str(t) for t in ticks])
                ax.set_xlabel("Ldes (um)"); ax.set_xlim(0.01, 1)
            else:
                ticks = [1, 10, 100]
                ax.set_xticks(ticks); ax.set_xticklabels([str(t) for t in ticks])
                ax.set_xlabel("Nfin"); ax.set_xlim(0.9, 100)

            ylabel = "Vts" if "Vts" in param_prefix else ("IDS" if "ION" in param_prefix else "IOF")
            if mode == "Fin" and ("ION" in param_prefix or "IOF" in param_prefix):
                ylabel += " (Norm per Fin)"
            ax.set_ylabel(ylabel)
            if "IOF" in param_prefix:
                ax.set_yscale("log")

            ax.grid(True, linestyle="--", alpha=0.6)

            # --- 計算動態間距與 Legend 配置 ---
            n_items = len(hue_order)
            ncols = leg_ncol if leg_ncol > 0 else 7
            if n_items > 0 and ncols > n_items:
                ncols = n_items
            if ncols < 1:
                ncols = 1
            rows = (n_items - 1) // ncols + 1 if n_items > 0 else 0

            # Title 留白隨字體與行數動態變化，避免與圖重疊
            title_padding = title_pad + (rows * (leg_fs * 2.0))
            ax.set_title(title_name, pad=title_padding)

            if n_items > 0:
                ax.legend(fontsize=leg_fs, loc="lower center", bbox_to_anchor=(0.5, 1.0),
                          ncol=ncols, borderaxespad=0.5)

        for dev_type, params in devices.items():
            top_win = tk.Toplevel(self.root)
            top_win.title(f"{dev_type} Thru-W/L Trend Charts")

            # --- Control Frame ---
            ctrl_frame = tk.Frame(top_win)
            ctrl_frame.pack(side=tk.TOP, fill=tk.X, pady=5, padx=10)

            tk.Label(ctrl_frame, text="Legend 欄數:").pack(side=tk.LEFT)
            ncol_var = tk.IntVar(value=7)
            tk.Entry(ctrl_frame, textvariable=ncol_var, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(ctrl_frame, text="字體大小:").pack(side=tk.LEFT, padx=(10, 0))
            fontsize_var = tk.IntVar(value=6)
            tk.Entry(ctrl_frame, textvariable=fontsize_var, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(ctrl_frame, text="標題間距:").pack(side=tk.LEFT, padx=(10, 0))
            pad_var = tk.IntVar(value=10)
            tk.Entry(ctrl_frame, textvariable=pad_var, width=5).pack(side=tk.LEFT, padx=5)

            # ====== 新增：點大小 與 強制連線 ======
            tk.Label(ctrl_frame, text="點大小:").pack(side=tk.LEFT, padx=(10, 0))
            scatter_size_var = tk.IntVar(value=3)
            tk.Entry(ctrl_frame, textvariable=scatter_size_var, width=5).pack(side=tk.LEFT, padx=5)

            force_line_var = tk.BooleanVar(value=False)
            tk.Checkbutton(ctrl_frame, text="強制連線", variable=force_line_var).pack(side=tk.LEFT, padx=(10, 0))
            # ====================================

            # 使用獨立的 Figure，不綁定在 pyplot 的狀態機
            fig = plt.figure(figsize=(10.8, 6.6))
            canvas = FigureCanvasTkAgg(fig, master=top_win)
            canvas.get_tk_widget().pack(side=tk.TOP, fill=tk.BOTH, expand=1)

            # 將繪圖的邏輯抽成一個獨立函式，加入新參數並傳遞給 draw_subplot
            def redraw(f=fig, c=canvas, dt=dev_type, p=params, nv=ncol_var, fsv=fontsize_var,
                       pv=pad_var, ssv=scatter_size_var, flv=force_line_var):
                f.clear() # 清空當前 Figure 重畫
                axes = f.subplots(2, 3)

                f.suptitle(f"{dt} Thru-W/L Trend Charts (Grouped by {hue_col})",
                           fontsize=16, fontweight="bold")

                prefix = p["prefix"]
                suffix = p["suffix"]
                label = p["label"]

                # 取得參數，並做防呆容錯處理
                try: nc = nv.get()
                except Exception: nc = 7
                try: fs = fsv.get()
                except Exception: fs = 6
                try: pad = pv.get()
                except Exception: pad = 10
                try: ss = ssv.get()         # 取得點大小
                except Exception: ss = 3
                try: fl = flv.get()         # 取得強制連線狀態
                except Exception: fl = False

                draw_subplot(axes[0, 0], L_values, L_strs, p["Vts"], suffix, "L", f"{prefix} {label} Vts-Ldes", fs, nc, pad, ss, fl)
                draw_subplot(axes[0, 1], L_values, L_strs, p["IDS"], suffix, "L", f"{prefix} {label} IDS-Ldes", fs, nc, pad, ss, fl)
                draw_subplot(axes[0, 2], L_values, L_strs, p["IOF"], suffix, "L", f"{prefix} {label} IOF-Ldes", fs, nc, pad, ss, fl)

                draw_subplot(axes[1, 0], Fin_values, Fin_strs, p["Vts"], suffix, "Fin", f"{prefix} {label} Vts-Nfin", fs, nc, pad, ss, fl)
                draw_subplot(axes[1, 1], Fin_values, Fin_strs, p["IDS"], suffix, "Fin", f"{prefix} {label} IDS-Nfin", fs, nc, pad, ss, fl)
                draw_subplot(axes[1, 2], Fin_values, Fin_strs, p["IOF"], suffix, "Fin", f"{prefix} {label} IOF-Nfin", fs, nc, pad, ss, fl)

                f.tight_layout(rect=[0, 0, 1, 0.98], h_pad=1.5, w_pad=2.0)
                c.draw()

            # 重繪按鈕
            tk.Button(ctrl_frame, text="套用並重繪", command=redraw).pack(side=tk.LEFT, padx=15)

            # 初次繪圖
            redraw()

            btn_frame = tk.Frame(top_win)
            btn_frame.pack(side=tk.BOTTOM, fill=tk.X, pady=10)

            def save_fig(f=fig):
                path = filedialog.asksaveasfilename(defaultextension=".png", filetypes=[("PNG", "*.png")])
                if path:
                    f.savefig(path, dpi=300, bbox_inches="tight")
                    messagebox.showinfo("完成", "已儲存")

            # 確保視窗關閉時順便關掉 Figure，防止記憶體外洩
            def on_close(w=top_win, f=fig):
                plt.close(f)
                w.destroy()

            top_win.protocol("WM_DELETE_WINDOW", on_close)

            tk.Button(btn_frame, text="儲存圖片", width=12, command=save_fig).pack(side=tk.LEFT, padx=(20, 5))
            tk.Button(btn_frame, text="複製到剪貼簿", width=15,
                      command=lambda f=fig: copy_fig_to_clipboard_windows(f)).pack(side=tk.LEFT, padx=5)
            tk.Button(btn_frame, text="關閉視窗", width=12, command=on_close).pack(side=tk.RIGHT, padx=(0, 20))

