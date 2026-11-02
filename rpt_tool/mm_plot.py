# -*- coding: utf-8 -*-
from __future__ import annotations

import math
import tkinter as tk
from tkinter import ttk, filedialog, messagebox

import numpy as np
import pandas as pd

from matplotlib.figure import Figure
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)
from matplotlib.colors import to_hex

from .constants import DEFAULT_COLORS
from .clipboard import copy_fig_to_clipboard_windows
from .mm_core import (
    ITEMS,
    DEFAULT_ITEMS,
    VOLTAGE_ITEMS,
    build_mm_pairs,
    calculate_mm,
    fit_mm_coefficients,
)


class MMPlotMixin:
    def open_mm_plot_window(self):
        if (
            getattr(self, "df_output", None) is None
            or self.df_output.empty
        ):
            messagebox.showwarning(
                "MM Plot",
                "請先載入量測資料。",
                parent=self.root,
            )
            return

        try:
            window = MMPlotWindow(self)
        except Exception as exc:
            messagebox.showerror(
                "MM Plot",
                f"{type(exc).__name__}: {exc}",
                parent=self.root,
            )
            return

        # 保留視窗參考。
        if not hasattr(self, "_mm_windows"):
            self._mm_windows = []

        self._mm_windows.append(window)


class MMPlotWindow:
    def __init__(self, app):
        self.app = app
        self.pending = None
        self.closed = False
        self.ready = False
        self.valid_plot = False
        self.cache = {}
        self.data_generation = 0
        self.group_vars = {}
        self.item_vars = {}
        self.variables = {}
        self.results = pd.DataFrame()

        self.capture_data()

        if not self.pairs:
            raise ValueError(
                "df_output.columns 找不到完整 MM 配對。\n"
                "預期格式：Vtlgm_p25_p95_MVN04_1_1 / ..._1_2"
            )

        self.win = tk.Toplevel(app.root)
        self.win.title("MM Plot - Mismatch")
        self.win.geometry("1380x980")
        self.win.minsize(1000, 740)

        # 上方 Control，下方 Plot。
        control = ttk.LabelFrame(
            self.win,
            text="MM Plot Controls",
            padding=8,
        )
        control.pack(side=tk.TOP, fill=tk.X, padx=8, pady=6)

        actions = ttk.Frame(control)
        actions.pack(fill=tk.X, pady=(0, 6))

        ttk.Button(
            actions,
            text="Redraw",
            command=lambda: self.redraw(manual=True),
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="更新主資料 / Groups",
            command=self.reload_data,
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="重設 W/L 範圍",
            command=self.reset_dimension_ranges,
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="儲存圖片",
            command=self.save_figure,
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="複製圖片",
            command=self.copy_figure,
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="匯出 MM 統計 CSV",
            command=self.save_statistics,
        ).pack(side=tk.LEFT, padx=(0, 6))

        ttk.Button(
            actions,
            text="關閉",
            command=self.close,
        ).pack(side=tk.RIGHT)

        self.notebook = ttk.Notebook(control)
        self.notebook.pack(fill=tk.X)

        tabs = {}

        for name in (
            "資料 / 項目",
            "Groups",
            "標題 / 座標軸",
            "Ticks",
            "Legend / 線條",
            "排版 / 輸出",
        ):
            tab = ttk.Frame(self.notebook, padding=6)
            self.notebook.add(tab, text=name)
            tabs[name] = tab

        self.build_data_controls(tabs["資料 / 項目"])
        self.group_tab = tabs["Groups"]
        self.build_group_controls()

        self.build_fields(
            tabs["標題 / 座標軸"],
            [
                ("title_prefix", "標題前綴", "Mismatch", None),
                ("title_size", "標題字體", "14", None),
                ("title_pad", "標題間距 pt", "10", None),
                ("xlabel", "X 軸標題", "1/sqrt(W*L) (1/um)", None),
                ("label_size", "座標軸標題字體", "11", None),
                ("xlabel_angle", "X 標題角度", "0", None),
                ("ylabel_angle", "Y 標題角度", "90", None),
                ("label_pad", "座標軸標題間距", "6", None),
                ("font_family", "字型", "Arial", None),
                ("xlog", "X 使用 Log", False, None),
                ("ylog", "Y 使用 Log", False, None),
            ],
        )

        self.build_fields(
            tabs["Ticks"],
            [
                ("tick_size", "Tick 字體", "10", None),
                ("xtick_angle", "X tick 角度", "0", None),
                ("ytick_angle", "Y tick 角度", "0", None),
                ("tick_length", "Tick 長度", "4", None),
                ("tick_width", "Tick 線寬", "0.8", None),
                ("tick_pad", "Tick 文字間距", "3", None),
                ("show_ticks", "顯示 tick 文字", True, None),
                ("minor_ticks", "顯示 minor ticks", False, None),
                ("xmin", "X min：空白=自動", "", None),
                ("xmax", "X max：空白=自動", "", None),
                ("ymin", "Y min：空白=自動", "", None),
                ("ymax", "Y max：空白=自動", "", None),
            ],
        )

        self.build_fields(
            tabs["Legend / 線條"],
            [
                ("show_legend", "顯示 Legend", True, None),
                ("legend_size", "Legend 字體", "9", None),
                ("legend_ncol", "Legend 欄數", "2", None),
                (
                    "legend_loc", "Legend 位置", "best",
                    ["best", "upper right", "upper left",
                     "lower right", "lower left", "upper center",
                     "lower center", "center"],
                ),
                ("legend_frame", "Legend 外框", False, None),
                ("legend_anchor", "自訂 Legend 座標", False, None),
                ("legend_x", "Legend X", "0.5", None),
                ("legend_y", "Legend Y", "1.05", None),
                ("separate_width", "依 Width 區分 marker / Legend", False, None),
                ("connect", "同 Group/Width 連線", False, None),
                ("marker_size", "Marker 大小", "6", None),
                ("line_width", "資料線寬", "1.2", None),
                ("alpha", "透明度 0~1", "0.85", None),
                ("hollow", "空心 Marker", False, None),
                ("grid", "顯示 Grid", True, None),
                ("fit_enabled", "顯示 AVT / Abeta fitting", True, None),
                (
                    "fit_model", "Fitting 模型", "通過原點",
                    ["通過原點", "含截距"],
                ),
                ("fit_box", "顯示係數文字框", True, None),
                ("fit_size", "係數文字大小", "9", None),
                ("fit_box_x", "係數框 X：0~1", "0.02", None),
                ("fit_box_y", "係數框 Y：0~1", "0.98", None),
            ],
        )

        self.build_fields(
            tabs["排版 / 輸出"],
            [
                ("rows", "Subplot Rows", "2", None),
                ("cols", "Subplot Cols", "2", None),
                ("left", "左邊界", "0.08", None),
                ("right", "右邊界", "0.97", None),
                ("bottom", "下邊界", "0.10", None),
                ("top", "上邊界", "0.90", None),
                ("wspace", "左右子圖間距", "0.32", None),
                ("hspace", "上下子圖間距", "0.48", None),
                ("dpi", "儲存 DPI", "300", None),
            ],
        )

        self.status = tk.StringVar(master=self.win)
        ttk.Label(
            control,
            textvariable=self.status,
            wraplength=1250,
        ).pack(fill=tk.X, pady=(6, 0))

        plot_frame = ttk.Frame(self.win)
        plot_frame.pack(
            side=tk.TOP,
            fill=tk.BOTH,
            expand=True,
            padx=8,
            pady=(0, 8),
        )

        self.fig = Figure(figsize=(12, 7), dpi=100)
        self.canvas = FigureCanvasTkAgg(self.fig, master=plot_frame)

        toolbar = NavigationToolbar2Tk(
            self.canvas,
            plot_frame,
            pack_toolbar=False,
        )
        toolbar.pack(side=tk.BOTTOM, fill=tk.X)

        widget = self.canvas.get_tk_widget()
        widget.pack(side=tk.TOP, fill=tk.BOTH, expand=True)

        self.menu = tk.Menu(self.win, tearoff=False)
        self.menu.add_command(label="儲存圖片", command=self.save_figure)
        self.menu.add_command(label="複製到剪貼簿", command=self.copy_figure)
        widget.bind("<Button-3>", self.popup_menu)

        self.win.protocol("WM_DELETE_WINDOW", self.close)

        self.ready = True
        self.redraw(manual=True)

    def capture_data(self):
        """
        讀主程式 df_output，不取主圖 x_plot/y_plot。
        不沿用主圖參數專屬 IQR 或 Log 過濾。
        若主視窗 By radius 已啟用，使用相同 Radius 分組。
        """
        df = self.app.df_output.copy().reset_index(drop=True)

        if "GroupName" not in df:
            df["GroupName"] = "All"

        if hasattr(self.app, "_apply_radius_grouping"):
            df, hue_col, base_order = self.app._apply_radius_grouping(df)
        else:
            hue_col = "GroupName"
            base_order = list(pd.unique(df[hue_col].dropna()))

        ps = getattr(self.app, "plot_state", None)

        if ps is not None and getattr(ps, "hue_col", None) == hue_col:
            preferred = list(getattr(ps, "hue_order", None) or [])
        else:
            preferred = []

        order = [
            group for group in preferred if group in base_order
        ]
        order += [group for group in base_order if group not in order]

        pairs, notes = build_mm_pairs(df.columns)

        self.df = df
        self.hue_col = hue_col
        self.hue_order = order
        self.pairs = pairs
        self.notes = notes

        # 預設尺寸範圍以完整 MM 配對為準。
        # 未成功配對的欄位不會用來設定可繪製範圍。
        if pairs:
            widths = [pair.width for pair in pairs]
            lengths = [pair.length for pair in pairs]

            self.mm_dimension_limits = {
                "width_min": min(widths),
                "width_max": max(widths),
                "length_min": min(lengths),
                "length_max": max(lengths),
            }
        else:
            self.mm_dimension_limits = {}

        self.data_generation += 1
        self.cache.clear()

    def add_variable(self, key, value):
        if isinstance(value, bool):
            variable = tk.BooleanVar(master=self.win, value=value)
        else:
            variable = tk.StringVar(master=self.win, value=str(value))

        variable.trace_add("write", self.request_draw)
        self.variables[key] = variable
        return variable

    def build_fields(self, parent, fields):
        # 每列 3 組 label/control。
        for index, (key, label, default, options) in enumerate(fields):
            row = index // 3
            column = (index % 3) * 2
            variable = self.add_variable(key, default)

            ttk.Label(parent, text=label).grid(
                row=row, column=column,
                sticky="w", padx=(4, 8), pady=4,
            )

            if isinstance(default, bool):
                widget = ttk.Checkbutton(parent, variable=variable)
            elif options is not None:
                widget = ttk.Combobox(
                    parent,
                    textvariable=variable,
                    values=options,
                    state="readonly",
                    width=25,
                )
            else:
                widget = ttk.Entry(
                    parent,
                    textvariable=variable,
                    width=22,
                )

            widget.grid(
                row=row, column=column + 1,
                sticky="ew", padx=(0, 18), pady=4,
            )
            parent.columnconfigure(column + 1, weight=1)

    def build_data_controls(self, parent):
        self.build_fields(
            parent,
            [
                ("mos", "MOS", "NMOS", ["NMOS", "PMOS", "Both"]),
                (
                    "pooling", "Sigma 計算",
                    "每組配對",
                    ["每組配對", "同 W/L 合併"],
                ),
                (
                    "ratio", "百分比定義",
                    "Second/First - 1",
                    ["Second/First - 1", "對稱平均分母"],
                ),
                (
                    "voltage_factor", "電壓轉成 mV 倍率",
                    "1000", None,
                ),
                ("min_n", "最少有效 N", "2", None),
                ("iqr_enabled", "啟用 delta IQR filter", True, None),
                ("iqr_k", "IQR k", "1.5", None),
                (
                    "width_min",
                    "Width Min (um)",
                    str(self.mm_dimension_limits["width_min"]),
                    None,
                ),
                (
                    "width_max",
                    "Width Max (um)",
                    str(self.mm_dimension_limits["width_max"]),
                    None,
                ),
                (
                    "length_min",
                    "Length Min (um)",
                    str(self.mm_dimension_limits["length_min"]),
                    None,
                ),
                (
                    "length_max",
                    "Length Max (um)",
                    str(self.mm_dimension_limits["length_max"]),
                    None,
                ),
            ],
        )

        item_frame = ttk.LabelFrame(parent, text="要畫的項目")
        item_frame.grid(
            row=4, column=0, columnspan=6,
            sticky="ew", padx=4, pady=6,
        )

        for index, item in enumerate(ITEMS):
            variable = tk.BooleanVar(
                master=self.win,
                value=item in DEFAULT_ITEMS,
            )
            variable.trace_add("write", self.request_draw)
            self.item_vars[item] = variable

            ttk.Checkbutton(
                item_frame,
                text=item,
                variable=variable,
            ).grid(
                row=index // 6,
                column=index % 6,
                sticky="w",
                padx=14,
                pady=3,
            )

        ttk.Label(
            parent,
            text=(
                "Voltage: Second-First → mV；"
                "Current/Gm: percentage difference → %；"
                "Sigma 使用 ddof=1；IQR 對各配對 delta 處理；不除以 sqrt(2)。"
            ),
        ).grid(row=5, column=0, columnspan=6, sticky="w", padx=4)

    def palette(self):
        colors = [
            variable.get()
            for variable in getattr(self.app, "color_vars", [])
        ] or list(DEFAULT_COLORS)

        return {
            group: colors[index % len(colors)]
            for index, group in enumerate(self.hue_order)
        }

    def build_group_controls(self):
        previous = {
            group: variable.get()
            for group, variable in self.group_vars.items()
        }

        for widget in self.group_tab.winfo_children():
            widget.destroy()

        buttons = ttk.Frame(self.group_tab)
        buttons.pack(fill=tk.X)

        def select_all(value):
            for variable in self.group_vars.values():
                variable.set(value)

        ttk.Button(
            buttons, text="全選",
            command=lambda: select_all(True),
        ).pack(side=tk.LEFT, padx=4)

        ttk.Button(
            buttons, text="全不選",
            command=lambda: select_all(False),
        ).pack(side=tk.LEFT, padx=4)

        # Group 多時可以捲動。
        container = ttk.Frame(self.group_tab)
        container.pack(fill=tk.X, pady=5)

        canvas = tk.Canvas(container, height=110, highlightthickness=0)
        scrollbar = ttk.Scrollbar(
            container,
            orient=tk.VERTICAL,
            command=canvas.yview,
        )
        canvas.configure(yscrollcommand=scrollbar.set)

        scrollbar.pack(side=tk.RIGHT, fill=tk.Y)
        canvas.pack(side=tk.LEFT, fill=tk.X, expand=True)

        inner = ttk.Frame(canvas)
        canvas.create_window((0, 0), window=inner, anchor="nw")
        inner.bind(
            "<Configure>",
            lambda event: canvas.configure(scrollregion=canvas.bbox("all")),
        )

        colors = self.palette()
        self.group_vars = {}

        for index, group in enumerate(self.hue_order):
            variable = tk.BooleanVar(
                master=self.win,
                value=previous.get(group, True),
            )
            variable.trace_add("write", self.request_draw)
            self.group_vars[group] = variable

            tk.Checkbutton(
                inner,
                text=str(group),
                variable=variable,
                fg=to_hex(colors[group]),
                selectcolor="white",
            ).grid(
                row=index // 6,
                column=index % 6,
                sticky="w",
                padx=12,
                pady=3,
            )

    def request_draw(self, *args):
        if not self.ready or self.closed:
            return

        if self.pending is not None:
            self.win.after_cancel(self.pending)

        self.pending = self.win.after(
            180,
            lambda: self.redraw(manual=False),
        )

    def reset_dimension_ranges(self):
        """恢復目前資料完整配對的 W/L 範圍。"""
        if not self.mm_dimension_limits:
            return

        for key, value in self.mm_dimension_limits.items():
            variable = self.variables.get(key)
            if variable is not None:
                variable.set(str(value))

        # variable.set() 已會觸發重繪；
        # 此呼叫也確保方法單獨執行時會安排更新。
        self.request_draw()

    def reload_data(self):
        try:
            self.capture_data()

            if not self.pairs:
                raise ValueError("新的 df_output 沒有完整 MM 配對")

            # 換資料時，恢復新資料解析出的完整尺寸範圍。
            self.reset_dimension_ranges()
            self.build_group_controls()
            self.redraw(manual=True)

        except Exception as exc:
            self.valid_plot = False
            messagebox.showerror(
                "更新 MM 資料失敗",
                str(exc),
                parent=self.win,
            )

    def read_settings(self):
        settings = {
            key: variable.get()
            for key, variable in self.variables.items()
        }

        number_fields = [
            "voltage_factor", "title_size", "title_pad",
            "label_size", "xlabel_angle", "ylabel_angle", "label_pad",
            "tick_size", "xtick_angle", "ytick_angle",
            "tick_length", "tick_width", "tick_pad",
            "legend_size", "legend_x", "legend_y",
            "marker_size", "line_width", "alpha",
            "left", "right", "bottom", "top", "wspace", "hspace",
            "iqr_k", "fit_size", "fit_box_x", "fit_box_y",
            "width_min", "width_max",
            "length_min", "length_max",
        ]

        for key in number_fields:
            value = float(settings[key])
            if not np.isfinite(value):
                raise ValueError(f"{key} 不可為 NaN 或 inf")
            settings[key] = value

        for key in ["rows", "cols", "legend_ncol", "dpi", "min_n"]:
            value = float(settings[key])
            if not np.isfinite(value) or not value.is_integer():
                raise ValueError(f"{key} 必須是整數")
            settings[key] = int(value)

        for key in ["rows", "cols", "legend_ncol", "dpi"]:
            if settings[key] < 1:
                raise ValueError(f"{key} 必須大於 0")

        if settings["rows"] * settings["cols"] > 36:
            raise ValueError("為避免畫布過大，子圖總數上限為 36")

        if settings["min_n"] < 2:
            raise ValueError("最少有效 N 必須至少 2")

        for key in [
            "voltage_factor", "title_size", "label_size",
            "tick_size", "legend_size", "marker_size",
        ]:
            if settings[key] <= 0:
                raise ValueError(f"{key} 必須大於 0")

        for key in [
            "line_width", "tick_length", "tick_width",
            "tick_pad", "wspace", "hspace",
        ]:
            if settings[key] < 0:
                raise ValueError(f"{key} 不可小於 0")

        if not 0 <= settings["alpha"] <= 1:
            raise ValueError("透明度必須介於 0~1")

        if not 0 <= settings["left"] < settings["right"] <= 1:
            raise ValueError("需要 0 <= left < right <= 1")

        if not 0 <= settings["bottom"] < settings["top"] <= 1:
            raise ValueError("需要 0 <= bottom < top <= 1")

        for key in ["xmin", "xmax", "ymin", "ymax"]:
            text = str(settings[key]).strip()
            settings[key] = float(text) if text else None

            if settings[key] is not None and not np.isfinite(settings[key]):
                raise ValueError(f"{key} 不可為 NaN 或 inf")

        for low, high, log_key in [
            ("xmin", "xmax", "xlog"),
            ("ymin", "ymax", "ylog"),
        ]:
            a, b = settings[low], settings[high]
            if a is not None and b is not None and a >= b:
                raise ValueError(f"{low} 必須小於 {high}")

            if settings[log_key] and any(
                value is not None and value <= 0 for value in (a, b)
            ):
                raise ValueError("Log 範圍必須大於 0")

        if not str(settings["font_family"]).strip():
            raise ValueError("字型不可空白")

        if settings["iqr_k"] < 0:
            raise ValueError("IQR k 不可小於 0")

        if settings["fit_size"] <= 0:
            raise ValueError("係數文字大小必須大於 0")

        if not (
            0 <= settings["fit_box_x"] <= 1
            and 0 <= settings["fit_box_y"] <= 1
        ):
            raise ValueError("係數框 X/Y 必須介於 0~1")

        for lower_key, upper_key, label in [
            ("width_min", "width_max", "Width"),
            ("length_min", "length_max", "Length"),
        ]:
            lower = settings[lower_key]
            upper = settings[upper_key]

            if lower <= 0 or upper <= 0:
                raise ValueError(
                    f"{label} Min / Max 必須大於 0，單位為 um"
                )

            # 允許 Min == Max，方便只選單一尺寸。
            if lower > upper:
                raise ValueError(
                    f"{label} Min 不可大於 {label} Max"
                )

        return settings

    def redraw(self, manual=False):
        if self.closed:
            return False

        if self.pending is not None:
            self.win.after_cancel(self.pending)
            self.pending = None

        try:
            settings = self.read_settings()
            items = [
                item for item in ITEMS if self.item_vars[item].get()
            ]
            groups = [
                group for group in self.hue_order
                if self.group_vars[group].get()
            ]

            if not items:
                raise ValueError("請至少勾選一個 Item")

            if not groups:
                raise ValueError("請至少勾選一個 Group")

            mos_list = (
                ["NMOS", "PMOS"]
                if settings["mos"] == "Both"
                else [settings["mos"]]
            )

            plots = [(mos, item) for mos in mos_list for item in items]
            capacity = settings["rows"] * settings["cols"]

            if len(plots) > capacity:
                raise ValueError(
                    f"需要 {len(plots)} 張子圖，目前只有 {capacity} 格。"
                    "請增加 Rows / Cols；不會偷偷省略項目。"
                )

            ratio = (
                "first"
                if settings["ratio"] == "Second/First - 1"
                else "symmetric"
            )
            pooling = (
                "pair"
                if settings["pooling"] == "每組配對"
                else "geometry"
            )

            cache_key = (
                self.data_generation,
                ratio,
                pooling,
                settings["voltage_factor"],
                settings["min_n"],
                settings["iqr_enabled"],
                settings["iqr_k"],
            )

            # 修改樣式不重新計算全部 MM。
            if cache_key not in self.cache:
                result, report = calculate_mm(
                    self.df,
                    self.pairs,
                    hue_col=self.hue_col,
                    hue_order=self.hue_order,
                    ratio_mode=ratio,
                    pooling=pooling,
                    voltage_factor=settings["voltage_factor"],
                    min_n=settings["min_n"],
                    iqr_enabled=settings["iqr_enabled"],
                    iqr_k=settings["iqr_k"],
                )

                self.cache.clear()
                self.cache[cache_key] = (result, report)

            result, report = self.cache[cache_key]

            visible = result.loc[
                result["Group"].isin(groups)
                & result["Item"].isin(items)
                & result["MOS"].isin(mos_list)
                & result["Width"].ge(settings["width_min"])
                & result["Width"].le(settings["width_max"])
                & result["Length"].ge(settings["length_min"])
                & result["Length"].le(settings["length_max"])
            ].copy()

            if visible.empty:
                raise ValueError(
                    "目前條件沒有可畫的 Sigma。\n"
                    f"Width：{settings['width_min']:g} ～ "
                    f"{settings['width_max']:g} um\n"
                    f"Length：{settings['length_min']:g} ～ "
                    f"{settings['length_max']:g} um\n"
                    "請檢查尺寸範圍、MOS、Item、Group、"
                    "配對及有效 N。"
                )

            self.fig.clear()
            colors = self.palette()
            markers = ["o", "s", "^", "D", "v", "P", "X", "<", ">"]

            # Width marker 對應固定，不因取消 Group 而改變。
            widths = sorted(result["Width"].unique())
            width_markers = {
                width: markers[index % len(markers)]
                for index, width in enumerate(widths)
            }
            all_fit_records = []

            for index, (mos, item) in enumerate(plots, start=1):
                ax = self.fig.add_subplot(
                    settings["rows"],
                    settings["cols"],
                    index,
                )

                data = visible.loc[
                    visible["MOS"].eq(mos)
                    & visible["Item"].eq(item)
                ]
                coefficient_lines = []

                for group in groups:
                    subset = data.loc[data["Group"].eq(group)]

                    if settings["separate_width"]:
                        chunks = [
                            (width, subset.loc[subset["Width"].eq(width)])
                            for width in sorted(subset["Width"].unique())
                        ]
                    else:
                        chunks = [(None, subset)]

                    for width, chunk in chunks:
                        if settings["xlog"]:
                            chunk = chunk.loc[chunk["X"].gt(0)]

                        if settings["ylog"]:
                            chunk = chunk.loc[chunk["Sigma"].gt(0)]

                        if chunk.empty:
                            continue

                        chunk = chunk.sort_values("X", kind="stable")
                        color = colors[group]
                        label = str(group)

                        if width is not None:
                            label += f" | W={width:g}um"

                        ax.plot(
                            chunk["X"],
                            chunk["Sigma"],
                            color=color,
                            marker=(
                                width_markers[width]
                                if width is not None else "o"
                            ),
                            markersize=settings["marker_size"],
                            markerfacecolor=(
                                "none" if settings["hollow"] else color
                            ),
                            markeredgecolor=color,
                            linestyle="-" if settings["connect"] else "None",
                            linewidth=settings["line_width"],
                            alpha=settings["alpha"],
                            label=label,
                        )

                # 每個主 Group 各自 fit，不依 Width 拆分。
                if settings["fit_enabled"]:
                    fit_data = data.copy()

                    # 與畫面一致：Log Y 不顯示的 0 Sigma，
                    # 也不拿來計算本次顯示的 fit。
                    if settings["ylog"]:
                        fit_data = fit_data.loc[
                            fit_data["Sigma"].gt(0)
                        ]

                    fits = fit_mm_coefficients(
                        fit_data,
                        through_origin=(
                            settings["fit_model"] == "通過原點"
                        ),
                    )

                    all_fit_records.extend(
                        fits.to_dict("records")
                    )

                    for fit in fits.to_dict("records"):
                        group = fit["Group"]
                        coefficient = fit["Coefficient"]
                        intercept = fit["Intercept"]
                        name = fit["CoefficientName"]
                        unit = fit["CoefficientUnit"]

                        if not np.isfinite(coefficient):
                            coefficient_lines.append(
                                f"{group}: {name}=N/A "
                                f"({fit['FitStatus']})"
                            )
                            continue

                        group_data = fit_data.loc[
                            fit_data["Group"].eq(group)
                        ]

                        x_min = float(group_data["X"].min())
                        x_max = float(group_data["X"].max())

                        fit_x = np.linspace(x_min, x_max, 100)
                        fit_y = coefficient * fit_x + intercept

                        valid_fit = np.isfinite(fit_y)

                        if settings["ylog"]:
                            valid_fit &= fit_y > 0

                        ax.plot(
                            fit_x[valid_fit],
                            fit_y[valid_fit],
                            color=colors[group],
                            linestyle="--",
                            linewidth=max(
                                1.2,
                                settings["line_width"],
                            ),
                            alpha=0.95,
                            label="_nolegend_",
                        )

                        coefficient_lines.append(
                            f"{group}: {name}={coefficient:.3g} {unit}"
                        )

                        if settings["fit_model"] == "含截距":
                            coefficient_lines[-1] += (
                                f", b={intercept:.3g}"
                            )

                        if coefficient < 0:
                            coefficient_lines[-1] += " [負斜率]"

                    if settings["fit_box"] and coefficient_lines:
                        ax.text(
                            settings["fit_box_x"],
                            settings["fit_box_y"],
                            "\n".join(coefficient_lines),
                            transform=ax.transAxes,
                            ha="left",
                            va="top",
                            fontsize=settings["fit_size"],
                            fontfamily=settings["font_family"],
                            color="black",
                            bbox={
                                "boxstyle": "round,pad=0.35",
                                "facecolor": "white",
                                "edgecolor": "0.75",
                                "alpha": 0.88,
                            },
                            zorder=10,
                        )

                if data.empty:
                    ax.text(
                        0.5, 0.5, "No data",
                        transform=ax.transAxes,
                        ha="center", va="center",
                    )

                unit = "mV" if item in VOLTAGE_ITEMS else "%"
                family = settings["font_family"]

                ax.set_title(
                    f"{settings['title_prefix']} of {item}, {mos}",
                    fontsize=settings["title_size"],
                    fontfamily=family,
                    fontweight="bold",
                    pad=settings["title_pad"],
                )

                ax.set_xlabel(
                    settings["xlabel"],
                    fontsize=settings["label_size"],
                    fontfamily=family,
                    rotation=settings["xlabel_angle"],
                    labelpad=settings["label_pad"],
                )

                ax.set_ylabel(
                    f"Sigma(delta {item}) ({unit})",
                    fontsize=settings["label_size"],
                    fontfamily=family,
                    rotation=settings["ylabel_angle"],
                    labelpad=settings["label_pad"],
                )

                ax.set_xscale("log" if settings["xlog"] else "linear")
                ax.set_yscale("log" if settings["ylog"] else "linear")

                ax.tick_params(
                    axis="both",
                    labelsize=settings["tick_size"],
                    length=settings["tick_length"],
                    width=settings["tick_width"],
                    pad=settings["tick_pad"],
                )
                ax.tick_params(
                    axis="x",
                    labelrotation=settings["xtick_angle"],
                    labelbottom=settings["show_ticks"],
                )
                ax.tick_params(
                    axis="y",
                    labelrotation=settings["ytick_angle"],
                    labelleft=settings["show_ticks"],
                )

                for label in ax.get_xticklabels() + ax.get_yticklabels():
                    label.set_fontfamily(family)

                if settings["minor_ticks"]:
                    ax.minorticks_on()
                else:
                    ax.minorticks_off()

                if settings["xmin"] is not None or settings["xmax"] is not None:
                    ax.set_xlim(
                        left=settings["xmin"],
                        right=settings["xmax"],
                    )

                if settings["ymin"] is not None or settings["ymax"] is not None:
                    ax.set_ylim(
                        bottom=settings["ymin"],
                        top=settings["ymax"],
                    )
                elif not settings["ylog"]:
                    ax.set_ylim(bottom=0)

                handles, labels = ax.get_legend_handles_labels()

                if settings["show_legend"] and handles:
                    kwargs = {
                        "loc": settings["legend_loc"],
                        "ncol": settings["legend_ncol"],
                        "frameon": settings["legend_frame"],
                        "prop": {
                            "family": family,
                            "size": settings["legend_size"],
                        },
                    }

                    if settings["legend_anchor"]:
                        kwargs["bbox_to_anchor"] = (
                            settings["legend_x"],
                            settings["legend_y"],
                        )

                    ax.legend(**kwargs)

                ax.grid(settings["grid"], linestyle="--", alpha=0.35)
                ax.spines["top"].set_visible(False)
                ax.spines["right"].set_visible(False)

            self.fig.subplots_adjust(
                left=settings["left"],
                right=settings["right"],
                bottom=settings["bottom"],
                top=settings["top"],
                wspace=settings["wspace"],
                hspace=settings["hspace"],
            )

            # 把 fit 係數附加到各 Sigma 點，供 CSV 報告使用。
            export_data = visible.copy()

            if all_fit_records:
                fit_table = pd.DataFrame(all_fit_records)
                export_data = export_data.merge(
                    fit_table,
                    on=["Group", "MOS", "Item"],
                    how="left",
                    validate="many_to_one",
                )

            export_data["IQR_Enabled"] = settings["iqr_enabled"]
            export_data["IQR_K"] = settings["iqr_k"]
            export_data["WidthMin_um"] = settings["width_min"]
            export_data["WidthMax_um"] = settings["width_max"]
            export_data["LengthMin_um"] = settings["length_min"]
            export_data["LengthMax_um"] = settings["length_max"]
            export_data["RatioMode"] = ratio
            export_data["Pooling"] = pooling
            export_data["FitEnabled"] = settings["fit_enabled"]

            self.results = export_data
            self.valid_plot = True

            self.canvas.draw_idle()

            visible_removed = int(
                visible["NRemoved"].sum()
            )
            visible_raw = int(
                visible["NRaw"].sum()
            )

            self.status.set(
                f"完整配對={report['complete_pairs']}；"
                f"未配對={len(self.notes)}；"
                f"不足 N/無效 Sigma={report['skipped_sigma']}；"
                f"目前 Sigma 點={len(visible)}；"
                f"W={settings['width_min']:g}～"
                f"{settings['width_max']:g} um；"
                f"L={settings['length_min']:g}～"
                f"{settings['length_max']:g} um；"
                f"目前有效點所含觀測={visible_raw}；"
                f"IQR 移除={visible_removed}；"
                f"Fit={settings['fit_model'] if settings['fit_enabled'] else 'Off'}；"
                f"分組={self.hue_col}。"
                "主資料變更後請按更新。"
            )

            return True

        except Exception as exc:
            self.valid_plot = False
            self.status.set(f"設定未套用：{exc}")

            # 輸入到一半時不連續彈窗；手動 Redraw 才顯示。
            if manual:
                messagebox.showwarning(
                    "MM Plot",
                    str(exc),
                    parent=self.win,
                )

            return False

    def popup_menu(self, event):
        try:
            self.menu.tk_popup(event.x_root, event.y_root)
        finally:
            self.menu.grab_release()

        return "break"

    def save_figure(self):
        if not self.redraw(manual=True):
            return

        path = filedialog.asksaveasfilename(
            parent=self.win,
            title="儲存 MM Plot",
            initialfile="MM_Plot.png",
            defaultextension=".png",
            filetypes=[
                ("PNG", "*.png"),
                ("PDF", "*.pdf"),
                ("SVG", "*.svg"),
                ("JPEG", "*.jpg"),
            ],
        )

        if not path:
            return

        try:
            self.fig.savefig(
                path,
                dpi=int(self.variables["dpi"].get()),
                bbox_inches="tight",
                facecolor="white",
            )
            messagebox.showinfo("完成", "MM 圖片已儲存。", parent=self.win)
        except Exception as exc:
            messagebox.showerror("儲存失敗", str(exc), parent=self.win)

    def copy_figure(self):
        if not self.redraw(manual=True):
            return

        try:
            copy_fig_to_clipboard_windows(self.fig)
        except Exception as exc:
            messagebox.showerror("複製失敗", str(exc), parent=self.win)

    def save_statistics(self):
        if not self.redraw(manual=True):
            return

        path = filedialog.asksaveasfilename(
            parent=self.win,
            title="儲存 MM 統計",
            initialfile="MM_Statistics.csv",
            defaultextension=".csv",
            filetypes=[("CSV", "*.csv")],
        )

        if path:
            try:
                self.results.to_csv(
                    path,
                    index=False,
                    encoding="utf-8-sig",
                )
            except Exception as exc:
                messagebox.showerror("匯出失敗", str(exc), parent=self.win)

    def close(self):
        if self.closed:
            return

        self.closed = True

        if self.pending is not None:
            self.win.after_cancel(self.pending)
            self.pending = None

        if hasattr(self.app, "_mm_windows"):
            self.app._mm_windows = [
                window for window in self.app._mm_windows
                if window is not self
            ]

        self.cache.clear()
        self.fig.clear()
        self.win.destroy()
