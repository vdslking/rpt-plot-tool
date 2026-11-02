# -*- coding: utf-8 -*-
from __future__ import annotations

import math
import re
import traceback
import tkinter as tk
from tkinter import ttk, filedialog, messagebox

import numpy as np
import pandas as pd

from matplotlib import font_manager
from matplotlib.ft2font import FT2Font
from matplotlib.figure import Figure
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)
from matplotlib.ticker import (
    MaxNLocator,
    AutoMinorLocator,
    NullLocator,
)

from .clipboard import copy_fig_to_clipboard_windows


CAP_ITEMS = ("C0", "Cmin", "Cmax", "IL")
CAP_DIMS = ("Nfin", "L", "Nf")

CAP_GEOMETRY = {
    "1101": (8, 0.07, 6),
    "1102": (8, 0.12, 6),
    "1103": (8, 0.18, 6),
    "1104": (8, 0.25, 6),
    "1105": (12, 0.07, 6),
    "1106": (12, 0.12, 6),
    "1107": (12, 0.18, 6),
    "1108": (12, 0.25, 6),
    "1109": (16, 0.07, 6),
    "1110": (16, 0.12, 6),

    "1201": (16, 0.18, 6),
    "1202": (16, 0.25, 6),
    "1203": (20, 0.07, 6),
    "1204": (20, 0.12, 6),
    "1205": (20, 0.18, 6),
    "1206": (20, 0.25, 6),
    "1207": (16, 0.18, 1),
    "1208": (16, 0.18, 2),
    "1209": (16, 0.18, 8),
    "1210": (16, 0.18, 16),

    "1301": (16, 0.18, 32),
    "1302": (16, 0.18, 64),
    "1303": (8, 0.07, 1),
    "1304": (8, 0.07, 64),
    "1305": (8, 0.25, 1),
    "1306": (8, 0.25, 64),
    "1307": (20, 0.07, 1),
    "1308": (20, 0.07, 64),
    "1309": (20, 0.25, 1),
    "1310": (20, 0.25, 64),
}

CAP_GEOMETRY.update({
    "2101": (8, 0.135, 8),
    "2102": (8, 0.15, 8),
    "2103": (8, 0.18, 8),
    "2104": (8, 0.25, 8),
    "2105": (12, 0.135, 8),
    "2106": (12, 0.15, 8),
    "2107": (12, 0.18, 8),
    "2108": (12, 0.25, 8),
    "2109": (16, 0.135, 8),
    "2110": (16, 0.15, 8),

    "2201": (16, 0.18, 8),
    "2202": (16, 0.25, 8),
    "2203": (20, 0.135, 8),
    "2204": (20, 0.15, 8),
    "2205": (20, 0.18, 8),
    "2206": (20, 0.25, 8),
    "2207": (16, 0.18, 1),
    "2208": (16, 0.18, 2),
    "2209": (16, 0.18, 6),
    "2210": (16, 0.18, 16),

    "2301": (16, 0.18, 32),
    "2302": (16, 0.18, 64),
    "2303": (8, 0.135, 1),
    "2304": (8, 0.135, 64),
    "2305": (8, 0.25, 1),
    "2306": (8, 0.25, 64),
    "2307": (20, 0.135, 1),
    "2308": (20, 0.135, 64),
    "2309": (20, 0.25, 1),
    "2310": (20, 0.25, 64),
})

CAP_OP_GEOMETRY = {
    "2209": (16, 0.18, 8),
}

COLUMN_PATTERN = re.compile(
    r"^(C0|Cmin|Cmax|IL)_(?:(OP)_)?([NP])(\d{4})$",
    flags=re.IGNORECASE,
)

STAT_MODES = (
    "Wafer median → Group median",
    "Site median",
    "Site mean",
)


def get_cap_font(preferred=""):
    candidates = []
    if preferred and str(preferred).strip():
        candidates.append(str(preferred).strip())

    candidates.extend([
        "Microsoft JhengHei",
        "Microsoft JhengHei UI",
        "Microsoft YaHei",
        "Microsoft YaHei UI",
        "Noto Sans CJK TC",
        "Noto Sans TC",
        "Source Han Sans TW",
        "SimHei",
        "SimSun",
        "WenQuanYi Micro Hei",
        "Droid Sans Fallback",
    ])

    required_chars = "非新舊系列分析"
    font_map = {}
    for entry in font_manager.fontManager.ttflist:
        font_map.setdefault(entry.name.lower(), []).append(entry.fname)

    seen = set()
    for name in candidates:
        key = name.lower()
        if key in seen:
            continue
        seen.add(key)

        for fpath in font_map.get(key, []):
            try:
                ft = FT2Font(fpath)
                cmap = ft.get_charmap()
                if all(ord(ch) in cmap for ch in required_chars):
                    return name
            except Exception:
                continue

    return preferred.strip() if preferred and str(preferred).strip() else "Microsoft JhengHei"


def parse_cap_columns(columns):
    records = []
    unknown = []
    canonical = {
        name.lower(): name
        for name in CAP_ITEMS
    }

    for column in columns:
        match = COLUMN_PATTERN.fullmatch(
            str(column).strip()
        )
        if match is None:
            continue

        item, op_token, device, number = match.groups()
        is_op = op_token is not None

        geometry = CAP_GEOMETRY.get(number)
        if is_op:
            geometry = CAP_OP_GEOMETRY.get(
                number,
                geometry,
            )

        if geometry is None:
            unknown.append(str(column))
            continue

        nfin, length, nf = geometry
        records.append({
            "column": column,
            "item": canonical[item.lower()],
            "op": is_op,
            "device": device.upper(),
            "testkey": number,
            "Nfin": float(nfin),
            "L": float(length),
            "Nf": float(nf),
        })

    metadata = pd.DataFrame(
        records,
        columns=[
            "column",
            "item",
            "op",
            "device",
            "testkey",
            "Nfin",
            "L",
            "Nf",
        ],
    )
    return metadata, unknown


class CAPAnalysisMixin:
    def open_cap_analysis_window(self):
        existing = getattr(self, "_cap_analysis_window", None)
        if existing is not None and existing.win.winfo_exists():
            existing.win.deiconify()
            existing.win.lift()
            existing.win.focus_set()
            existing.request_draw()
            return

        window = None
        try:
            metadata, unknown = parse_cap_columns(self.df_output.columns)
            if metadata.empty:
                messagebox.showwarning(
                    "CAP 分析",
                    "找不到可用 CAP 欄位。\n\n"
                    "例如：C0_N1101、Cmin_OP_P1105、IL_N1301",
                    parent=self.root,
                )
                return

            window = _CAPAnalysisWindow(self, metadata, unknown)
            self._cap_analysis_window = window
        except Exception as exc:
            traceback.print_exc()
            if window is not None:
                window.close()
            messagebox.showerror(
                "CAP 分析",
                f"建立 CAP 視窗失敗：\n{exc}",
                parent=self.root,
            )


class _CAPAnalysisWindow:
    def __init__(self, app, metadata, unknown):
        self.app = app
        self.metadata = metadata
        self.unknown = unknown

        self.win = tk.Toplevel(app.root)
        self.win.title("CAP 分析")
        self.win.geometry("1280x900")
        self.win.minsize(950, 650)
        self.win.protocol("WM_DELETE_WINDOW", self.close)

        self.closed = False
        self.updating = False
        self.pending = None
        self.poll_id = None
        self.source_signature = None
        self.source = None
        self.hue_col = None
        self.hue_order = []
        self.colors = {}
        self.group_vars = {}
        self.trend_cache = {}
        self.valid_plot = False

        self.vars = {}
        self.item_vars = {}
        self.yvars = {}

        self.status = tk.StringVar(
            master=self.win, value="正在建立 CAP 圖表..."
        )

        self._build_ui()
        self._load_source(force=True)
        self._refresh_dimensions()
        self._install_traces()
        self.request_draw()
        self.poll_id = self.win.after(600, self._poll_main)

    def _string(self, name, default):
        variable = tk.StringVar(master=self.win, value=str(default))
        self.vars[name] = variable
        return variable

    def _boolean(self, name, default):
        variable = tk.BooleanVar(master=self.win, value=default)
        self.vars[name] = variable
        return variable

    @staticmethod
    def _text_number(value):
        return f"{float(value):.12g}"

    def _field(self, parent, row, column, label, variable,
               choices=None, width=13):
        ttk.Label(parent, text=label).grid(
            row=row, column=column,
            sticky="w", padx=5, pady=4,
        )
        if choices is None:
            widget = ttk.Entry(
                parent, textvariable=variable, width=width
            )
        else:
            widget = ttk.Combobox(
                parent, textvariable=variable,
                values=choices, state="readonly", width=width,
            )
        widget.grid(
            row=row, column=column + 1,
            sticky="w", padx=5, pady=4,
        )
        return widget

    def _build_ui(self):
        top = ttk.Frame(self.win, padding=5)
        top.pack(side=tk.TOP, fill=tk.X)

        self.notebook = ttk.Notebook(top)
        self.notebook.pack(fill=tk.X)

        data_tab = ttk.Frame(self.notebook, padding=5)
        group_tab = ttk.Frame(self.notebook, padding=5)
        style_tab = ttk.Frame(self.notebook, padding=5)
        axis_tab = ttk.Frame(self.notebook, padding=5)
        legend_tab = ttk.Frame(self.notebook, padding=5)

        for frame, title in (
            (data_tab, "資料／測試項"),
            (group_tab, "Group"),
            (style_tab, "排版／文字／Tick"),
            (axis_tab, "各項 Y 軸"),
            (legend_tab, "圖例／線條"),
        ):
            self.notebook.add(frame, text=title)

        self._field(
            data_tab, 0, 0, "MOS",
            self._string("device", "N"), ("N", "P"),
        )
        self._field(
            data_tab, 0, 2, "測試鍵",
            self._string("op", "非 OP"), ("非 OP", "OP"),
        )
        self._field(
            data_tab, 0, 4, "X 軸",
            self._string("xdim", "L"), CAP_DIMS,
        )
        self._field(
            data_tab, 0, 6, "尺寸系列",
            self._string("series", "LV系列 11/12/13"),
            (
                "LV系列 11/12/13",
                "IO系列 21/22/23",
            ),
            width=20,
        )

        self.fixed_labels = [
            ttk.Label(data_tab),
            ttk.Label(data_tab),
        ]
        self.fixed_combos = []

        for index, column in enumerate((0, 2)):
            self.fixed_labels[index].grid(
                row=1, column=column,
                sticky="w", padx=5, pady=4,
            )
            variable = self._string(f"fixed{index}", "")
            combo = ttk.Combobox(
                data_tab, textvariable=variable,
                state="readonly", width=13,
            )
            combo.grid(
                row=1, column=column + 1,
                sticky="w", padx=5, pady=4,
            )
            self.fixed_combos.append(combo)

        self._field(
            data_tab, 1, 4, "統計",
            self._string("stat", STAT_MODES[0]),
            STAT_MODES, width=29,
        )

        item_frame = ttk.Frame(data_tab)
        item_frame.grid(
            row=2, column=0, columnspan=6,
            sticky="w", padx=5, pady=5,
        )
        ttk.Label(item_frame, text="要畫的項目：").pack(side=tk.LEFT)

        for item in CAP_ITEMS:
            variable = tk.BooleanVar(master=self.win, value=True)
            self.item_vars[item] = variable
            ttk.Checkbutton(
                item_frame, text=item, variable=variable,
                command=self.request_draw,
            ).pack(side=tk.LEFT, padx=8)

        ttk.Label(
            data_tab,
            text=(
                "N/P 共用尺寸表；非 OP/OP 不自動相減。"
                "本視窗不繼承主圖公式、IQR 或 Log 過濾。"
            ),
        ).grid(
            row=3, column=0, columnspan=6,
            sticky="w", padx=5, pady=4,
        )

        group_buttons = ttk.Frame(group_tab)
        group_buttons.pack(fill=tk.X)

        ttk.Button(
            group_buttons, text="全選",
            command=lambda: self._select_groups(True),
        ).pack(side=tk.LEFT, padx=3)

        ttk.Button(
            group_buttons, text="全取消",
            command=lambda: self._select_groups(False),
        ).pack(side=tk.LEFT, padx=3)

        ttk.Label(
            group_buttons,
            text="順序與色盤共用主視窗；Radius 模式也跟隨主視窗。",
        ).pack(side=tk.LEFT, padx=12)

        group_scroll_frame = ttk.Frame(group_tab)
        group_scroll_frame.pack(fill=tk.X, pady=5)

        self.group_canvas = tk.Canvas(
            group_scroll_frame, height=110, highlightthickness=0
        )
        group_scroll = ttk.Scrollbar(
            group_scroll_frame, orient=tk.VERTICAL,
            command=self.group_canvas.yview,
        )
        self.group_canvas.configure(yscrollcommand=group_scroll.set)
        group_scroll.pack(side=tk.RIGHT, fill=tk.Y)
        self.group_canvas.pack(side=tk.LEFT, fill=tk.X, expand=True)

        self.group_frame = ttk.Frame(self.group_canvas)
        self.group_canvas.create_window(
            (0, 0), window=self.group_frame, anchor="nw"
        )
        self.group_frame.bind(
            "<Configure>",
            lambda event: self.group_canvas.configure(
                scrollregion=self.group_canvas.bbox("all")
            ),
        )

        definitions = [
            ("Rows", "rows", 2, "Columns", "cols", 2),
            ("標題字體", "title_size", 14, "軸標籤字體", "label_size", 12),
            ("Tick 字體", "tick_size", 10, "字型", "font", get_cap_font()),
            ("X Tick 角度", "xrotation", 0, "Y Tick 角度", "yrotation", 0),
            ("X 標籤角度", "xlabel_rotation", 0,
             "Y 標籤角度", "ylabel_rotation", 90),
            ("X 主刻度數", "xticks", 6, "Y 主刻度數", "yticks", 6),
            ("水平間距", "wspace", 0.35, "垂直間距", "hspace", 0.55),
        ]

        for row, definition in enumerate(definitions):
            label1, key1, default1, label2, key2, default2 = definition
            self._field(
                style_tab, row, 0, label1,
                self._string(key1, default1),
            )
            self._field(
                style_tab, row, 2, label2,
                self._string(key2, default2),
            )

        self._field(
            style_tab, 0, 4, "X 標籤（空白=自動）",
            self._string("xlabel", ""), width=24,
        )
        self._field(
            style_tab, 1, 4, "總標題（空白=自動）",
            self._string("suptitle", ""), width=24,
        )
        self._field(
            style_tab, 2, 4, "主刻度方向",
            self._string("tick_direction", "out"),
            ("out", "in", "inout"),
        )
        self._field(
            style_tab, 3, 4, "圖片儲存 DPI",
            self._string("dpi", 200),
        )

        checks = ttk.Frame(style_tab)
        checks.grid(row=4, column=4, rowspan=3, columnspan=2, sticky="nw")

        for name, label, default in (
            ("grid", "主要格線", True),
            ("minor", "次要刻度", False),
            ("minor_grid", "次要格線", False),
            ("xlog", "Log X", False),
            ("exact_xticks", "X 刻度使用實際尺寸", True),
        ):
            ttk.Checkbutton(
                checks, text=label,
                variable=self._boolean(name, default),
            ).pack(anchor="w")

        headers = [
            "項目", "倍率", "Log Y", "絕對值",
            "Y 下限", "Y 上限", "Y 標籤（空白=項目）",
        ]
        for column, label in enumerate(headers):
            ttk.Label(axis_tab, text=label).grid(
                row=0, column=column, padx=6, pady=5, sticky="w"
            )

        for row, item in enumerate(CAP_ITEMS, start=1):
            ttk.Label(axis_tab, text=item).grid(
                row=row, column=0, padx=6, pady=5, sticky="w"
            )
            variables = {
                "factor": tk.StringVar(master=self.win, value="1"),
                "log": tk.BooleanVar(master=self.win, value=False),
                "abs": tk.BooleanVar(master=self.win, value=False),
                "min": tk.StringVar(master=self.win, value=""),
                "max": tk.StringVar(master=self.win, value=""),
                "label": tk.StringVar(master=self.win, value=""),
            }
            self.yvars[item] = variables

            ttk.Entry(
                axis_tab, textvariable=variables["factor"], width=12
            ).grid(row=row, column=1, padx=6)

            for column, key in ((2, "log"), (3, "abs")):
                ttk.Checkbutton(
                    axis_tab, variable=variables[key]
                ).grid(row=row, column=column, padx=6)

            for column, key, width in (
                (4, "min", 12), (5, "max", 12), (6, "label", 26)
            ):
                ttk.Entry(
                    axis_tab, textvariable=variables[key], width=width
                ).grid(row=row, column=column, padx=6)

        ttk.Label(
            axis_tab,
            text=(
                "倍率／絕對值套用於統計結果之後。"
                "Log 不自動取絕對值；上下限空白表示自動。"
            ),
        ).grid(
            row=5, column=0, columnspan=7,
            sticky="w", padx=6, pady=10,
        )

        ttk.Checkbutton(
            legend_tab, text="顯示圖例",
            variable=self._boolean("legend", True),
        ).grid(row=0, column=0, sticky="w", padx=5, pady=5)

        ttk.Checkbutton(
            legend_tab, text="圖例外框",
            variable=self._boolean("legend_frame", False),
        ).grid(row=0, column=2, sticky="w", padx=5, pady=5)

        self._field(
            legend_tab, 1, 0, "圖例位置",
            self._string("legend_loc", "best"),
            (
                "best", "upper right", "upper left", "lower left",
                "lower right", "right", "center left", "center right",
                "lower center", "upper center", "center",
            ),
            width=17,
        )
        self._field(
            legend_tab, 1, 2, "圖例字體",
            self._string("legend_size", 10),
        )
        self._field(
            legend_tab, 2, 0, "圖例欄數",
            self._string("legend_cols", 1),
        )
        self._field(
            legend_tab, 2, 2, "圖例標題",
            self._string("legend_title", ""), width=20,
        )
        self._field(
            legend_tab, 3, 0, "Anchor X（空白=預設）",
            self._string("anchor_x", ""),
        )
        self._field(
            legend_tab, 3, 2, "Anchor Y（空白=預設）",
            self._string("anchor_y", ""),
        )
        self._field(
            legend_tab, 4, 0, "線寬",
            self._string("linewidth", 1.6),
        )
        self._field(
            legend_tab, 4, 2, "Marker 大小",
            self._string("markersize", 5),
        )
        self._field(
            legend_tab, 5, 0, "線型",
            self._string("linestyle", "-"),
            ("-", "--", "-.", ":", "None"),
        )
        self._field(
            legend_tab, 5, 2, "Marker",
            self._string("marker", "o"),
            ("o", "s", "^", "v", "D", "x", "+", ".", "None"),
        )

        actions = ttk.Frame(top)
        actions.pack(fill=tk.X, pady=(5, 0))

        ttk.Button(
            actions, text="Redraw", command=self.redraw
        ).pack(side=tk.LEFT, padx=3)
        ttk.Button(
            actions, text="儲存圖片", command=self.save_image
        ).pack(side=tk.LEFT, padx=3)
        ttk.Button(
            actions, text="複製圖片", command=self.copy_image
        ).pack(side=tk.LEFT, padx=3)

        ttk.Label(
            actions, textvariable=self.status,
            wraplength=900,
        ).pack(side=tk.LEFT, padx=12)

        plot_frame = ttk.Frame(self.win)
        plot_frame.pack(side=tk.TOP, fill=tk.BOTH, expand=True)

        self.fig = Figure(figsize=(11, 6), dpi=100)
        self.canvas = FigureCanvasTkAgg(self.fig, master=plot_frame)

        toolbar_frame = ttk.Frame(plot_frame)
        toolbar_frame.pack(side=tk.BOTTOM, fill=tk.X)

        self.toolbar = NavigationToolbar2Tk(self.canvas, toolbar_frame)
        self.toolbar.update()

        widget = self.canvas.get_tk_widget()
        widget.pack(side=tk.TOP, fill=tk.BOTH, expand=True)

        self.menu = tk.Menu(self.win, tearoff=False)
        self.menu.add_command(
            label="複製整張圖片到剪貼簿", command=self.copy_image
        )
        self.menu.add_command(
            label="儲存整張圖片", command=self.save_image
        )
        self.menu.add_separator()
        self.menu.add_command(label="Redraw", command=self.redraw)

        widget.bind("<Button-3>", self._popup_menu)

    def _install_traces(self):
        for name, variable in self.vars.items():
            if name in ("device", "op", "xdim", "fixed0", "series"):
                variable.trace_add("write", self._dimension_changed)
            else:
                variable.trace_add("write", self._setting_changed)

        for variables in self.yvars.values():
            for variable in variables.values():
                variable.trace_add("write", self._setting_changed)

    def _setting_changed(self, *_):
        if not self.updating:
            self.request_draw()

    def _dimension_changed(self, *_):
        if self.updating:
            return
        self._refresh_dimensions()
        self.request_draw()

    def _main_signature(self):
        ps = getattr(self.app, "plot_state", None)
        return (
            id(self.app.df_output),
            getattr(self.app, "_df_version", None),
            tuple(v.get() for v in self.app.color_vars),
            repr(getattr(ps, "hue_col", None)),
            repr(getattr(ps, "hue_order", None)),
            repr(getattr(ps, "color_dict", None)),
            bool(self.app.by_radius_var.get()),
            str(self.app.radius_limit_var.get()),
        )

    def _load_source(self, force=False):
        signature = self._main_signature()
        if not force and signature == self.source_signature:
            return

        source, hue_col, base_order = self.app._apply_radius_grouping(
            self.app.df_output.copy(),
            base_hue_col="GroupName",
        )
        if hue_col not in source.columns:
            raise ValueError(f"CAP 分組欄位不存在：{hue_col}")

        metadata, unknown = parse_cap_columns(source.columns)
        self.metadata = metadata
        self.unknown = unknown

        ps = getattr(self.app, "plot_state", None)
        shared_order = []
        shared_colors = {}

        if getattr(ps, "hue_col", None) == hue_col:
            shared_order = list(getattr(ps, "hue_order", None) or [])
            shared_colors = dict(getattr(ps, "color_dict", None) or {})

        order = []
        for group in shared_order + list(base_order):
            if group not in order and pd.notna(group):
                order.append(group)

        palette = [variable.get() for variable in self.app.color_vars]
        if not palette:
            palette = ["gray"]

        base_colors = {
            group: palette[index % len(palette)]
            for index, group in enumerate(base_order)
        }
        colors = {
            group: shared_colors.get(
                group, base_colors.get(group, "gray")
            )
            for group in order
        }

        self.source = source
        self.hue_col = hue_col
        self.hue_order = order
        self.colors = colors
        self.source_signature = signature
        self.trend_cache.clear()

        old_values = {
            group: variable.get()
            for group, variable in self.group_vars.items()
        }

        for child in self.group_frame.winfo_children():
            child.destroy()

        self.group_vars = {}
        for index, group in enumerate(order):
            variable = tk.BooleanVar(
                master=self.win, value=old_values.get(group, True)
            )
            self.group_vars[group] = variable
            ttk.Checkbutton(
                self.group_frame, text=str(group),
                variable=variable, command=self.request_draw,
            ).grid(
                row=index // 5, column=index % 5,
                sticky="w", padx=12, pady=4,
            )

    def _poll_main(self):
        if self.closed:
            return
        try:
            if self._main_signature() != self.source_signature:
                self.request_draw()
        except Exception:
            pass
        self.poll_id = self.win.after(600, self._poll_main)

    def _series_metadata(self):
        """只取使用者選擇的尺寸系列，避免新舊 testkey 混算。"""
        series_val = str(self.vars["series"].get()).strip()
        prefix = (
            "2"
            if series_val in ("IO系列 21/22/23", "新系列 21/22/23") or "21/22/23" in series_val
            else "1"
        )
        return self.metadata.loc[
            self.metadata["testkey"].astype(str).str.startswith(prefix)
        ].copy()

    def _refresh_dimensions(self):
        self.updating = True
        try:
            xdim = self.vars["xdim"].get()
            fixed_dims = [dim for dim in CAP_DIMS if dim != xdim]

            metadata = self._series_metadata()
            metadata = metadata.loc[
                metadata["device"].eq(self.vars["device"].get())
                & metadata["op"].eq(self.vars["op"].get() == "OP")
            ]

            for index, dimension in enumerate(fixed_dims):
                self.fixed_labels[index].configure(
                    text=f"固定 {dimension}"
                )
                values = sorted(metadata[dimension].dropna().unique())
                texts = [self._text_number(value) for value in values]

                combo = self.fixed_combos[index]
                combo["values"] = texts
                variable = self.vars[f"fixed{index}"]

                if variable.get() not in texts:
                    preferred = "12" if dimension == "Nfin" else "6"
                    variable.set(
                        preferred if preferred in texts
                        else (texts[0] if texts else "")
                    )

                if variable.get():
                    metadata = metadata.loc[
                        np.isclose(
                            metadata[dimension].to_numpy(dtype=float),
                            float(variable.get()),
                        )
                    ]
        finally:
            self.updating = False

    def _select_groups(self, selected):
        for variable in self.group_vars.values():
            variable.set(selected)
        self.request_draw()

    def request_draw(self):
        if self.closed or self.updating:
            return
        if self.pending is not None:
            try:
                self.win.after_cancel(self.pending)
            except tk.TclError:
                pass
        self.pending = self.win.after(250, self.redraw)

    @staticmethod
    def _number(variable, label, minimum=None,
                integer=False, optional=False):
        text = variable.get().strip()
        if optional and not text:
            return None

        try:
            value = float(text)
        except (TypeError, ValueError):
            raise ValueError(f"{label} 必須是有效數字")

        if not math.isfinite(value):
            raise ValueError(f"{label} 不可為 NaN 或無限大")

        if minimum is not None and value < minimum:
            raise ValueError(f"{label} 必須 ≥ {minimum}")

        if integer:
            if value != int(value):
                raise ValueError(f"{label} 必須是整數")
            return int(value)

        return value

    def _settings(self, items):
        result = {}
        for name in (
            "rows", "cols", "xticks", "yticks", "legend_cols", "dpi"
        ):
            result[name] = self._number(
                self.vars[name], name, minimum=1, integer=True
            )

        if result["rows"] > 8 or result["cols"] > 8:
            raise ValueError("Rows 與 Columns 最大為 8")

        if result["rows"] * result["cols"] < len(items):
            raise ValueError(
                f"排版只有 {result['rows'] * result['cols']} 格，"
                f"但勾選了 {len(items)} 個項目；請增加 Rows/Columns"
            )

        for name in (
            "title_size", "label_size", "tick_size", "legend_size",
        ):
            result[name] = self._number(
                self.vars[name], name, minimum=1
            )

        for name in (
            "wspace", "hspace", "linewidth", "markersize",
        ):
            result[name] = self._number(
                self.vars[name], name, minimum=0
            )

        for name in (
            "xrotation", "yrotation",
            "xlabel_rotation", "ylabel_rotation",
        ):
            result[name] = self._number(self.vars[name], name)

        anchor_x = self._number(
            self.vars["anchor_x"], "Anchor X", optional=True
        )
        anchor_y = self._number(
            self.vars["anchor_y"], "Anchor Y", optional=True
        )
        if (anchor_x is None) != (anchor_y is None):
            raise ValueError("Anchor X/Y 請同時填寫，或同時留白")

        result["anchor"] = (
            None if anchor_x is None else (anchor_x, anchor_y)
        )
        result["y"] = {}

        for item in items:
            variables = self.yvars[item]
            factor = self._number(variables["factor"], f"{item} 倍率")
            lower = self._number(
                variables["min"], f"{item} Y 下限", optional=True
            )
            upper = self._number(
                variables["max"], f"{item} Y 上限", optional=True
            )
            use_log = variables["log"].get()

            if lower is not None and upper is not None and lower >= upper:
                raise ValueError(f"{item} Y 下限必須小於上限")

            if use_log and any(
                value is not None and value <= 0
                for value in (lower, upper)
            ):
                raise ValueError(f"{item} Log Y 上下限必須大於 0")

            result["y"][item] = (
                factor, variables["abs"].get(), use_log, lower, upper
            )

        return result

    def _filtered_metadata(self, items):
        xdim = self.vars["xdim"].get()
        fixed_dims = [dim for dim in CAP_DIMS if dim != xdim]

        metadata = self._series_metadata()
        metadata = metadata.loc[
            metadata["device"].eq(self.vars["device"].get())
            & metadata["op"].eq(self.vars["op"].get() == "OP")
            & metadata["item"].isin(items)
        ].copy()

        fixed = {}
        for index, dimension in enumerate(fixed_dims):
            value = self._number(
                self.vars[f"fixed{index}"], f"固定 {dimension}"
            )
            fixed[dimension] = value
            metadata = metadata.loc[
                np.isclose(
                    metadata[dimension].to_numpy(dtype=float), value
                )
            ]

        if metadata.duplicated(["item", xdim]).any():
            raise ValueError(
                "同一項目、同一 X 尺寸對應多個欄位；"
                "請檢查重複欄位或尺寸表，不自動合併"
            )

        return metadata, fixed

    def _compute_trends(self, metadata, xdim):
        mode = self.vars["stat"].get()
        key = (tuple(metadata["column"]), xdim, mode)
        if key in self.trend_cache:
            return self.trend_cache[key]

        if mode == STAT_MODES[0]:
            required = ["Lot", "Wafer"]
            missing = [
                column for column in required
                if column not in self.source.columns
            ]
            if missing:
                raise ValueError(
                    f"Wafer median 統計缺少欄位：{missing}"
                )

        records = []
        for info in metadata.to_dict("records"):
            values = pd.to_numeric(
                self.source[info["column"]], errors="coerce"
            )
            data = pd.DataFrame({
                "_group": self.source[self.hue_col],
                "_value": values,
            })
            valid = (
                np.isfinite(values.to_numpy(dtype=float))
                & data["_group"].isin(self.hue_order).to_numpy()
            )
            data = data.loc[valid].copy()

            if mode == STAT_MODES[0]:
                data["_lot"] = self.source.loc[data.index, "Lot"]
                data["_wafer"] = self.source.loc[data.index, "Wafer"]
                if data[["_lot", "_wafer"]].isna().any().any():
                    raise ValueError(
                        "Lot/Wafer 有缺值，無法可靠計算 Wafer median；"
                        "請修正資料或改選 Site 統計"
                    )
                wafer_values = data.groupby(
                    ["_group", "_lot", "_wafer"],
                    sort=False, observed=True, dropna=False,
                )["_value"].median()
                trend = wafer_values.groupby(
                    level=0, sort=False, observed=True
                ).median()
            elif mode == "Site median":
                trend = data.groupby(
                    "_group", sort=False, observed=True
                )["_value"].median()
            else:
                trend = data.groupby(
                    "_group", sort=False, observed=True
                )["_value"].mean()

            for group, value in trend.items():
                records.append({
                    "group": group,
                    "item": info["item"],
                    "x": float(info[xdim]),
                    "value": float(value),
                    "testkey": info["testkey"],
                })

        result = pd.DataFrame(
            records, columns=["group", "item", "x", "value", "testkey"]
        )
        if len(self.trend_cache) >= 12:
            self.trend_cache.clear()
        self.trend_cache[key] = result
        return result

    def redraw(self):
        if self.closed:
            return
        if self.pending is not None:
            try:
                self.win.after_cancel(self.pending)
            except tk.TclError:
                pass
        self.pending = None
        self.valid_plot = False

        try:
            previous_signature = self.source_signature
            self._load_source()
            if previous_signature != self.source_signature:
                self._refresh_dimensions()

            items = [
                item for item in CAP_ITEMS if self.item_vars[item].get()
            ]
            groups = [
                group for group in self.hue_order
                if self.group_vars[group].get()
            ]

            if not items:
                raise ValueError("請至少勾選一個測試項目")
            if not groups:
                raise ValueError("請至少勾選一個 Group")

            settings = self._settings(items)
            metadata, fixed = self._filtered_metadata(items)
            xdim = self.vars["xdim"].get()

            if metadata.empty:
                raise ValueError("目前條件沒有對應的 CAP 欄位")

            trends = self._compute_trends(metadata, xdim)
            xvalues = sorted(metadata[xdim].unique())

            if self.vars["xlog"].get() and any(
                value <= 0 for value in xvalues
            ):
                raise ValueError("Log X 的尺寸必須全部大於 0")

            self.fig.clear()
            axes = self.fig.subplots(
                settings["rows"], settings["cols"], squeeze=False
            ).ravel()

            fixed_text = ", ".join(
                f"{name}={self._text_number(value)}"
                for name, value in fixed.items()
            )
            device_text = (
                "NMOS" if self.vars["device"].get() == "N" else "PMOS"
            )
            title = self.vars["suptitle"].get().strip() or (
                f"CAP | {device_text} | {self.vars['op'].get()} | "
                f"{fixed_text}"
            )
            font = get_cap_font(self.vars["font"].get())

            self.fig.suptitle(
                title, fontsize=settings["title_size"] + 2,
                fontfamily=font,
            )

            messages = []
            plotted_points = 0

            for index, item in enumerate(items):
                ax = axes[index]
                factor, use_abs, use_log, lower, upper = settings["y"][item]

                if self.vars["xlog"].get():
                    ax.set_xscale("log")
                if use_log:
                    ax.set_yscale("log")

                nonpositive = 0
                item_points = 0

                for group in groups:
                    sub = trends.loc[
                        trends["item"].eq(item)
                        & trends["group"].eq(group)
                    ]
                    series = sub.set_index("x")["value"].reindex(xvalues)
                    y = series.to_numpy(dtype=float) * factor

                    if use_abs:
                        y = np.abs(y)

                    if use_log:
                        invalid = np.isfinite(y) & (y <= 0)
                        nonpositive += int(invalid.sum())
                        y[invalid] = np.nan

                    count = int(np.isfinite(y).sum())
                    if count == 0:
                        continue

                    item_points += count
                    plotted_points += count

                    ax.plot(
                        xvalues, y,
                        color=self.colors.get(group, "gray"),
                        label=str(group),
                        linewidth=settings["linewidth"],
                        markersize=settings["markersize"],
                        marker=self.vars["marker"].get(),
                        linestyle=self.vars["linestyle"].get(),
                    )

                if item_points == 0:
                    ax.text(
                        0.5, 0.5, "No valid data",
                        transform=ax.transAxes, ha="center", va="center",
                    )
                    messages.append(f"{item} 無有效資料")

                if nonpositive:
                    messages.append(
                        f"{item} Log 排除 {nonpositive} 個非正統計點"
                    )

                ax.set_title(
                    item, fontsize=settings["title_size"],
                    fontfamily=font, fontweight="bold",
                )
                ax.set_xlabel(
                    self.vars["xlabel"].get().strip() or xdim,
                    fontsize=settings["label_size"], fontfamily=font,
                    rotation=settings["xlabel_rotation"],
                )
                ax.set_ylabel(
                    self.yvars[item]["label"].get().strip() or item,
                    fontsize=settings["label_size"], fontfamily=font,
                    rotation=settings["ylabel_rotation"],
                )

                if self.vars["exact_xticks"].get():
                    ax.set_xticks(xvalues)
                    ax.set_xticklabels([
                        self._text_number(value) for value in xvalues
                    ])
                elif ax.get_xscale() == "linear":
                    ax.xaxis.set_major_locator(
                        MaxNLocator(nbins=settings["xticks"])
                    )

                if ax.get_yscale() == "linear":
                    ax.yaxis.set_major_locator(
                        MaxNLocator(nbins=settings["yticks"])
                    )

                if self.vars["minor"].get():
                    ax.minorticks_on()
                    if ax.get_xscale() == "linear":
                        ax.xaxis.set_minor_locator(AutoMinorLocator(2))
                    if ax.get_yscale() == "linear":
                        ax.yaxis.set_minor_locator(AutoMinorLocator(2))
                else:
                    ax.xaxis.set_minor_locator(NullLocator())
                    ax.yaxis.set_minor_locator(NullLocator())

                ax.tick_params(
                    axis="both", which="both",
                    direction=self.vars["tick_direction"].get(),
                    labelsize=settings["tick_size"],
                )
                ax.tick_params(
                    axis="x", labelrotation=settings["xrotation"]
                )
                ax.tick_params(
                    axis="y", labelrotation=settings["yrotation"]
                )

                for label in ax.get_xticklabels() + ax.get_yticklabels():
                    label.set_fontfamily(font)

                ax.grid(
                    self.vars["grid"].get(),
                    which="major", linestyle="--", alpha=0.35,
                )
                ax.grid(
                    self.vars["minor_grid"].get()
                    and self.vars["minor"].get(),
                    which="minor", linestyle=":", alpha=0.2,
                )
                ax.set_axisbelow(True)
                ax.spines["top"].set_visible(False)
                ax.spines["right"].set_visible(False)

                if lower is not None or upper is not None:
                    auto_lower, auto_upper = ax.get_ylim()
                    final_lower = (
                        auto_lower if lower is None else lower
                    )
                    final_upper = (
                        auto_upper if upper is None else upper
                    )
                    if final_lower >= final_upper:
                        raise ValueError(
                            f"{item} 的手動／自動 Y 範圍衝突；"
                            "請同時設定上下限或調整數值"
                        )
                    ax.set_ylim(final_lower, final_upper)

                handles, labels = ax.get_legend_handles_labels()
                if self.vars["legend"].get() and handles:
                    legend_kwargs = {
                        "loc": self.vars["legend_loc"].get(),
                        "ncol": settings["legend_cols"],
                        "frameon": self.vars["legend_frame"].get(),
                        "prop": {
                            "family": font,
                            "size": settings["legend_size"],
                        },
                        "title": self.vars["legend_title"].get(),
                    }
                    if settings["anchor"] is not None:
                        legend_kwargs["bbox_to_anchor"] = settings["anchor"]

                    legend = ax.legend(**legend_kwargs)
                    legend.get_title().set_fontsize(settings["legend_size"])
                    legend.get_title().set_fontfamily(font)

            for ax in axes[len(items):]:
                ax.set_visible(False)

            self.fig.tight_layout(rect=(0, 0, 1, 0.94))
            self.fig.subplots_adjust(
                wspace=settings["wspace"],
                hspace=settings["hspace"],
            )
            self.toolbar.update()
            self.canvas.draw_idle()

            if self.unknown:
                messages.append(
                    f"略過 {len(self.unknown)} 個未知尺寸編號欄位"
                )

            summary = (
                f"{self.vars['stat'].get()}｜"
                f"{len(groups)} Groups｜{plotted_points} 個統計點"
            )
            if messages:
                summary += "｜" + "；".join(messages)

            self.status.set(summary)
            self.valid_plot = plotted_points > 0

        except Exception as exc:
            self.fig.clear()
            ax = self.fig.add_subplot(111)
            ax.set_axis_off()
            ax.text(
                0.5, 0.5, "Please check CAP settings",
                transform=ax.transAxes, ha="center", va="center",
            )
            self.canvas.draw_idle()
            self.status.set(f"未完成繪圖：{exc}")

    def _popup_menu(self, event):
        try:
            self.menu.tk_popup(event.x_root, event.y_root)
        finally:
            self.menu.grab_release()

    def save_image(self):
        self.redraw()
        if not self.valid_plot:
            messagebox.showwarning(
                "CAP 分析", "目前沒有可儲存的有效圖表。",
                parent=self.win,
            )
            return

        path = filedialog.asksaveasfilename(
            parent=self.win,
            title="儲存 CAP 圖片",
            defaultextension=".png",
            initialfile="CAP_Trend.png",
            filetypes=[
                ("PNG", "*.png"),
                ("JPEG", "*.jpg"),
                ("PDF", "*.pdf"),
                ("SVG", "*.svg"),
            ],
        )
        if not path:
            return

        try:
            dpi = self._number(
                self.vars["dpi"], "儲存 DPI",
                minimum=1, integer=True,
            )
            self.canvas.draw()
            self.fig.savefig(
                path, dpi=dpi, bbox_inches="tight", facecolor="white"
            )
            self.status.set(f"已儲存：{path}")
        except Exception as exc:
            messagebox.showerror(
                "CAP 分析", f"儲存失敗：\n{exc}", parent=self.win
            )

    def copy_image(self):
        self.redraw()
        if not self.valid_plot:
            messagebox.showwarning(
                "CAP 分析", "目前沒有可複製的有效圖表。",
                parent=self.win,
            )
            return

        try:
            dpi = self._number(
                self.vars["dpi"], "複製 DPI",
                minimum=1, integer=True,
            )
            self.canvas.draw()
            copy_fig_to_clipboard_windows(self.fig, dpi=dpi)
        except Exception as exc:
            messagebox.showerror(
                "CAP 分析", f"複製失敗：\n{exc}", parent=self.win
            )

    def close(self):
        if self.closed:
            return
        self.closed = True

        for callback_id in (self.pending, self.poll_id):
            if callback_id is not None:
                try:
                    self.win.after_cancel(callback_id)
                except tk.TclError:
                    pass

        self.trend_cache.clear()
        self.source = None
        self.fig.clear()

        if getattr(self.app, "_cap_analysis_window", None) is self:
            self.app._cap_analysis_window = None

        self.win.destroy()
