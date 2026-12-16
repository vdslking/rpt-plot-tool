# -*- coding: utf-8 -*-
from __future__ import annotations

import os
import re
import traceback
from typing import Any, Dict, List, Optional, Tuple
import numpy as np
import pandas as pd

from tkinter import filedialog, ttk, messagebox, colorchooser

from .group_gui import open_group_gui

from .models import Setting

from .parsers import load_spec_df, parse_ad5_files, parse_long_files, parse_rpt_files

from .utils import parse_float_list_keep_empty, split_top_level
from .core_fixes import (
    split_top_level,
    optional_float,
    parse_float_list_keep_empty,
    merge_map_coordinates,
    read_data_files,
    merge_group_mapping,
    DATA_FILE_TYPE_FILTERS,
)


def load_and_group_data(parent, file_paths):
    """
    main() 和 reload_rpt() 共用：
    讀取資料、多檔合併、必要欄位檢查、分組。
    """
    file_paths = tuple(file_paths)
    if not file_paths:
        raise ValueError("沒有選擇資料檔案")

    df = read_data_files(
        file_paths,
        parsers={
            ".rpt": parse_rpt_files,
            ".long": parse_long_files,
            ".ad5": parse_ad5_files,
        },
    )

    if df.empty:
        raise ValueError("檔案解析後沒有資料")

    if not df.columns.is_unique:
        raise ValueError("資料包含重複欄位名稱")

    extensions = {
        os.path.splitext(path)[1].lower()
        for path in file_paths
    }

    if len(extensions) > 1:
        summary = ", ".join(
            f"{extension} × {sum(1 for path in file_paths if os.path.splitext(path)[1].lower() == extension)}"
            for extension in sorted(extensions)
        )
        print(f"[INFO] 混合讀取 {len(file_paths)} 個檔案：{summary}")

    # 原始機台檔（RPT/LONG/AD5）沒有 GroupName，一定要走分組 UI。
    # 混合選取時：只要有任何一個原始機台檔，就比照辦理。
    raw_table_extensions = {".rpt", ".long", ".ad5"}
    needs_regroup = bool(extensions & (raw_table_extensions | {".parquet"}))

    if extensions & raw_table_extensions:
        required = ["Lot", "Wafer", "Site"]
    else:
        required = ["Lot", "Wafer", "GroupName"]

    missing = [column for column in required if column not in df]
    if missing:
        raise ValueError(f"資料缺少必要欄位：{', '.join(missing)}")

    df = df.copy()
    df["Lot"] = df["Lot"].astype("string")
    df["corr_lot"] = df["Lot"].str[:5]

    wafer = pd.to_numeric(df["Wafer"], errors="coerce")
    if wafer.isna().any():
        raise ValueError("Wafer 包含空值或無法轉成數字的內容")

    if not np.isfinite(wafer.to_numpy(dtype=float)).all():
        raise ValueError("Wafer 不可為無限大")

    if not np.equal(wafer.to_numpy(), np.floor(wafer.to_numpy())).all():
        raise ValueError("Wafer 必須是整數")

    df["Wafer"] = wafer.astype(int)

    if "Site" not in df:
        df["Site"] = ""

    if needs_regroup:
        lot_wafer_df = (
            df[["corr_lot", "Wafer"]]
            .drop_duplicates()
            .sort_values(["corr_lot", "Wafer"])
        )

        mapping, exclude_others = open_group_gui(parent, lot_wafer_df)
        df = merge_group_mapping(df, mapping)

        if not exclude_others:
            df["GroupName"] = df["GroupName"].fillna("Others")

        order = list(pd.unique(mapping["GroupName"].dropna()))
        if not exclude_others and "Others" not in order:
            order.append("Others")

        if order:
            df["GroupName"] = pd.Categorical(
                df["GroupName"],
                categories=order,
                ordered=True,
            )
            df = df.sort_values(
                "GroupName",
                kind="stable",
            ).reset_index(drop=True)

    expanded_group_df = (
        df[["corr_lot", "Wafer", "GroupName"]]
        .drop_duplicates()
        .reset_index(drop=True)
    )

    return df, expanded_group_df


class DataMixin:
    def _prepare_df_output(self, df):
        output = df.copy()

        if not output.columns.is_unique:
            raise ValueError("資料包含重複欄位名稱")

        if "Lot" not in output:
            output["Lot"] = ""

        output["Lot"] = output["Lot"].astype("string")
        output["corr_lot"] = output["Lot"].str[:5]

        if "Wafer" not in output:
            output["Wafer"] = 0

        wafer = pd.to_numeric(output["Wafer"], errors="coerce")
        if wafer.isna().any():
            raise ValueError("Wafer 包含空值或非數字")

        wafer_array = wafer.to_numpy(dtype=float)
        if not np.isfinite(wafer_array).all():
            raise ValueError("Wafer 不可為 NaN 或無限大")

        if not np.equal(wafer_array, np.floor(wafer_array)).all():
            raise ValueError("Wafer 必須是整數")

        output["Wafer"] = wafer.astype(int)

        if "Site" not in output:
            output["Site"] = ""

        output["Site"] = output["Site"].astype("string").str.strip()

        if "GroupName" not in output:
            output["GroupName"] = "All"

        output["lot_wafer"] = (
            output["Lot"].astype("string")
            + "_"
            + output["Wafer"].astype("string")
        )

        return output

    @staticmethod
    def _to_bool(v: Any) -> bool:
        return str(v).strip().lower() in ["true", "1", "yes", "y"]

    def _parse_setting(self, row):
        def text_value(key, default=""):
            value = row.get(key, default)
            if value is None or pd.isna(value):
                return default
            return str(value).strip()

        title = text_value("title")
        x_raw = text_value("x_col")
        y_raw = text_value("y_col")

        x_exprs = tuple(split_top_level(x_raw))
        y_exprs = tuple(split_top_level(y_raw))

        if not x_exprs or not y_exprs:
            raise ValueError(f"設定 {title!r} 的 x_col / y_col 不可為空白")

        if len(x_exprs) != len(y_exprs):
            raise ValueError(
                f"設定 {title!r} 的 X/Y 公式數量不同："
                f"X={len(x_exprs)}，Y={len(y_exprs)}"
            )

        x_factor = optional_float(row.get("x-factor"), 1.0)
        y_factor = optional_float(row.get("y-factor"), 1.0)

        log_x = self._to_bool(row.get("log_x", False))
        log_y = self._to_bool(row.get("log_y", False))
        do_corner = self._to_bool(row.get("Corner", False))

        target_x = tuple(
            parse_float_list_keep_empty(row.get("Target_X"))
        )
        target_y = tuple(
            parse_float_list_keep_empty(row.get("Target_Y"))
        )

        corner_x = ()
        corner_y = ()

        if do_corner:
            xs = parse_float_list_keep_empty(row.get("Corner_X"))
            ys = parse_float_list_keep_empty(row.get("Corner_Y"))

            valid_corner = (
                len(xs) >= 4
                and len(xs) == len(ys)
                and len(xs) % 4 == 0
                and np.isfinite(np.asarray(xs, dtype=float)).all()
                and np.isfinite(np.asarray(ys, dtype=float)).all()
            )

            if not valid_corner:
                raise ValueError(
                    f"設定 {title!r} 的 Corner 座標必須："
                    "X/Y 數量相同、每組 4 點、不能含空值"
                )

            corner_x = tuple(xs)
            corner_y = tuple(ys)

        return Setting(
            title=title,
            x_exprs=x_exprs,
            y_exprs=y_exprs,
            xlabel=text_value("xlabel"),
            ylabel=text_value("ylabel"),
            x_factor=x_factor,
            y_factor=y_factor,
            log_x=log_x,
            log_y=log_y,
            do_corner=do_corner,
            target_x=target_x,
            target_y=target_y,
            corner_x=corner_x,
            corner_y=corner_y,
            raw_row=row.copy(),
        )

    def get_setting_by_title(self, title: str) -> Optional[Setting]:
        if not title:
            return None
        if title in self._setting_cache:
            return self._setting_cache[title]
        if "title" not in self.settings_df.columns:
            return None
        rows = self.settings_df.loc[self.settings_df["title"].astype(str) == str(title)]
        if rows.empty:
            return None
        s = self._parse_setting(rows.iloc[0])
        self._setting_cache[title] = s
        return s

    def reload_rpt(self, file_paths=None):
        if file_paths is None:
            file_paths = filedialog.askopenfilenames(
                parent=self.root,
                title="重新選擇資料",
                filetypes=DATA_FILE_TYPE_FILTERS,
            )

        if not file_paths:
            return

        try:
            new_df, expanded = load_and_group_data(
                self.root,
                file_paths,
            )
            prepared = self._prepare_df_output(new_df)

            folder = os.path.dirname(file_paths[0])
            new_spec = load_spec_df(
                os.path.join(folder, "SPEC file.csv")
            )
        except Exception as exc:
            traceback.print_exc()
            messagebox.showerror(
                "讀取失敗",
                f"{type(exc).__name__}: {exc}",
                parent=self.root,
            )
            return

        self.df_output_raw = new_df
        self.df_output = prepared
        self.expanded_group_df = expanded
        self.spec_df = new_spec

        self._df_version += 1
        self.expr.clear_cache()
        self._scatter_cache.clear()
        self._box_cache.clear()
        self._well_iso_index = None

        # 資料重載後，清除已不存在的 reference group 成員
        if hasattr(self, "_ref_prune_after_reload"):
            self._ref_prune_after_reload()

        exclude = {
            "Lot", "Wafer", "Site",
            "GroupName", "corr_lot", "lot_wafer",
            "_Site_Sort",
            "SHOT_X", "SHOT_Y",
            "X_step", "Y_step", "offset_X", "offset_Y",
        }

        self.all_param_cols = [
            column for column in self.df_output
            if column not in exclude
        ]

        self.param_combo["values"] = self.all_param_cols

        if self.param_var.get() not in self.all_param_cols:
            self.param_var.set(
                self.all_param_cols[0] if self.all_param_cols else ""
            )

        # 重新載入資料時也重新採用自動座標範圍。
        self._prev_state = {
            "title": None,
            "param": None,
            "plot_type": None,
        }

        self.draw_plot()

    def reload_settings(self, file_path=None):
        if file_path is None:
            file_path = filedialog.askopenfilename(
                parent=self.root,
                title="選擇 plot_settings.csv",
                filetypes=[
                    ("CSV", "*.csv"),
                    ("所有檔案", "*.*"),
                ],
            )

        if not file_path:
            return

        try:
            new_df = pd.read_csv(file_path)

            required = {"title", "x_col", "y_col"}
            missing = required - set(new_df.columns)
            if missing:
                raise ValueError(
                    f"設定檔缺少欄位：{', '.join(sorted(missing))}"
                )

            # 保留空白 title，供 PPT 匯出判斷停止位置。
            new_df = new_df.copy()

            for column in ["title", "x_col", "y_col"]:
                new_df[column] = (
                    new_df[column]
                    .fillna("")
                    .astype(str)
                    .str.strip()
                )

            if new_df.empty or not new_df["title"].ne("").any():
                raise ValueError("設定檔沒有可用設定")

            # 先驗證所有設定，成功才更新 App。
            parsed = {}

            for _, row in new_df.iterrows():
                # 空白列保留在 settings_df，
                # 但不建立 Setting 物件，避免解析空白公式。
                if (
                    row["title"] == ""
                    or row["x_col"] == ""
                    or row["y_col"] == ""
                ):
                    continue

                setting = self._parse_setting(row)

                # 允許同名 title，快取使用第一筆。
                parsed.setdefault(setting.title, setting)

        except Exception as exc:
            traceback.print_exc()
            messagebox.showerror(
                "設定檔錯誤",
                f"{type(exc).__name__}: {exc}",
                parent=self.root,
            )
            return

        self.settings_df = new_df
        self._setting_cache = parsed
        self.expr.clear_cache()
        self._scatter_cache.clear()
        self._box_cache.clear()

        titles = new_df["title"].tolist()
        self.title_combo["values"] = titles
        self.selected_title.set(titles[0])
        self.title_combo.current(0)

        self._prev_state = {
            "title": None,
            "param": None,
            "plot_type": None,
        }

        self.draw_plot()

    def import_map_dataframe(self, map_df):
        """
        統一更新 MAP：
        df_output、df_output_raw、plot_state、版本、快取。
        """
        new_output = merge_map_coordinates(
            self.df_output,
            map_df,
        )
        new_raw = merge_map_coordinates(
            self.df_output_raw,
            map_df,
        )

        new_plot_data = None
        if self.plot_state.df_merged is not None:
            new_plot_data = merge_map_coordinates(
                self.plot_state.df_merged,
                map_df,
            )

        self.df_output = new_output
        self.df_output_raw = new_raw

        if new_plot_data is not None:
            self.plot_state.df_merged = new_plot_data

        self._df_version += 1
        self.expr.clear_cache()
        self._scatter_cache.clear()
        self._box_cache.clear()
        self._well_iso_index = None

        # 讓主圖稍後重新用最新資料計算。
        self.request_draw()
