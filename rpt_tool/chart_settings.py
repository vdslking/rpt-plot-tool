# -*- coding: utf-8 -*-
"""Tabbed chart-style dialog and a small matplotlib style applicator.

The dialog is a separate Toplevel.  It never packs anything into the main
window, so the original plotting area keeps its size.  Callers pass a callback
that redraws their figure after the user presses "套用".
"""
from __future__ import annotations

import copy
import tkinter as tk
from dataclasses import dataclass, replace
from typing import Callable, Optional, Sequence

from tkinter import messagebox, colorchooser, ttk

from matplotlib.collections import PathCollection
from matplotlib.lines import Line2D


MARKERS = [
    "o", "s", "^", "v", "D", "P", "*", "h", "H", "<", ">",
    "x", "+", "|", "_", "None",
]
LINESTYLES = ["-", "--", ":", "-.", "None"]
GRID_STYLES = ["-", "--", ":", "-."]
LEGEND_LOCS = [
    "best", "upper right", "upper left", "lower right", "lower left",
    "right", "center left", "center right", "upper center",
    "lower center", "center",
]


@dataclass
class ChartStyle:
    """User-visible plot style.  Empty strings mean 'keep current text'."""

    title: str = ""
    xlabel: str = ""
    ylabel: str = ""
    title_size: int = 14
    label_size: int = 11
    tick_size: int = 9
    legend_size: int = 9
    legend_visible: bool = True
    legend_ncol: int = 0  # 0 = auto
    legend_loc: str = "best"
    legend_bbox_y: float = 1.02
    log_x: Optional[bool] = None  # None = leave current scale
    log_y: Optional[bool] = None
    xmin: Optional[float] = None
    xmax: Optional[float] = None
    ymin: Optional[float] = None
    ymax: Optional[float] = None
    grid_visible: bool = False
    grid_style: str = "--"
    grid_color: str = "#b0b0b0"
    grid_linewidth: float = 0.7
    grid_alpha: float = 0.7
    top_grid: bool = False
    right_grid: bool = False
    top_spine: bool = False
    right_spine: bool = False
    marker: str = "o"
    markersize: float = 6.0
    linestyle: str = "-"
    linewidth: float = 1.5


def default_style(kind: str = "line") -> ChartStyle:
    """Sensible defaults per chart family.

    kind: scatter | line | box | prob | radius | image
    """
    if kind == "box":
        return ChartStyle(
            title_size=14,
            label_size=11,
            tick_size=9,
            legend_visible=False,
            log_x=None,
            log_y=None,
            grid_visible=True,
            grid_style="--",
            grid_color="#b0b0b0",
            grid_linewidth=0.7,
            top_spine=False,
            right_spine=False,
        )
    if kind == "image":
        return ChartStyle(
            title_size=14,
            label_size=11,
            tick_size=9,
            legend_visible=False,
            log_x=False,
            log_y=False,
            grid_visible=False,
            top_spine=False,
            right_spine=False,
        )
    if kind == "prob":
        return ChartStyle(
            title_size=14,
            label_size=11,
            tick_size=9,
            legend_size=9,
            legend_ncol=0,
            legend_loc="best",
            log_x=None,
            log_y=False,
            grid_visible=True,
            grid_style="--",
            grid_color="#b0b0b0",
            grid_linewidth=0.7,
            marker="o",
            markersize=4.0,
            linestyle="-",
            linewidth=1.5,
        )
    if kind == "radius":
        return ChartStyle(
            title_size=14,
            label_size=11,
            tick_size=9,
            legend_size=9,
            legend_ncol=0,
            legend_loc="best",
            log_x=False,
            log_y=None,
            grid_visible=True,
            grid_style="--",
            grid_color="#b0b0b0",
            grid_linewidth=0.7,
            marker="o",
            markersize=4.0,
            linestyle="-",
            linewidth=1.5,
        )
    return ChartStyle(
        title_size=14,
        label_size=11,
        tick_size=9,
        legend_size=9,
        legend_ncol=0,
        legend_loc="best",
        log_x=None,
        log_y=None,
        grid_visible=False,
        grid_style="--",
        grid_color="#b0b0b0",
        grid_linewidth=0.7,
        marker="o",
        markersize=6.0,
        linestyle="-",
        linewidth=1.5,
    )


def _allow_logs(kind: str) -> tuple[bool, bool]:
    """Return (allow_x_log, allow_y_log) for a chart family."""
    if kind in ("scatter", "line"):
        return True, True
    if kind == "box":
        return False, True
    if kind == "prob":
        return True, False
    if kind == "radius":
        return False, True
    return False, False


def _allow_marker_line(kind: str) -> bool:
    return kind in ("scatter", "line", "prob", "radius")


class ChartSettingsDialog(tk.Toplevel):
    def __init__(
        self,
        parent: tk.Misc,
        title: str = "圖表設定",
        style: Optional[ChartStyle] = None,
        kind: str = "scatter",
        on_apply: Optional[Callable[[ChartStyle], None]] = None,
        on_cancel: Optional[Callable[[], None]] = None,
    ):
        super().__init__(parent)
        self.title(title)
        self.kind = kind
        self.on_apply = on_apply
        self.on_cancel = on_cancel
        self.initial_style = copy.deepcopy(style or default_style(kind))
        self.style = copy.deepcopy(self.initial_style)
        self.allow_x_log, self.allow_y_log = _allow_logs(kind)
        self.allow_marker_line = _allow_marker_line(kind)
        self.vars: dict[str, tk.Variable] = {}
        self._build_ui()
        self._center(parent)
        self.transient(parent)
        self.grab_set()
        self.protocol("WM_DELETE_WINDOW", self._cancel)
        self.minsize(760, 600)

    # ------------------------------------------------------------------
    # UI construction
    # ------------------------------------------------------------------
    def _build_ui(self) -> None:
        outer = ttk.Frame(self, padding=10)
        outer.pack(fill=tk.BOTH, expand=True)

        ttk.Label(
            outer,
            text="變更後按「套用」重新繪圖。原視窗大小與圖表面積不會改變。",
            foreground="#555555",
        ).pack(anchor="w", pady=(0, 6))

        nb = ttk.Notebook(outer)
        nb.pack(fill=tk.BOTH, expand=True)

        tab_title = ttk.Frame(nb, padding=10)
        tab_style = ttk.Frame(nb, padding=10)
        tab_marker = ttk.Frame(nb, padding=10)
        tab_legend = ttk.Frame(nb, padding=10)
        nb.add(tab_title, text="標題 / 軸")
        nb.add(tab_style, text="格線 / 框線")
        nb.add(tab_marker, text="標記 / 線條")
        nb.add(tab_legend, text="圖例")

        self._build_title_tab(tab_title)
        self._build_style_tab(tab_style)
        self._build_marker_tab(tab_marker)
        self._build_legend_tab(tab_legend)

        btns = ttk.Frame(outer)
        btns.pack(fill=tk.X, pady=(8, 0))
        ttk.Button(btns, text="預設", command=self._reset_default).pack(side=tk.LEFT)
        ttk.Button(btns, text="復原", command=self._reset_initial).pack(side=tk.LEFT, padx=(6, 0))
        ttk.Button(btns, text="關閉", command=self._cancel).pack(side=tk.RIGHT)
        ttk.Button(
            btns, text="套用", command=self._apply, style="Accent.TButton"
        ).pack(side=tk.RIGHT, padx=(0, 6))

    def _var(self, name: str, value) -> tk.Variable:
        if isinstance(value, bool):
            var: tk.Variable = tk.BooleanVar(master=self, value=value)
        elif isinstance(value, int):
            var = tk.IntVar(master=self, value=value)
        elif isinstance(value, float):
            var = tk.DoubleVar(master=self, value=value)
        else:
            var = tk.StringVar(master=self, value=str(value))
        self.vars[name] = var
        return var

    def _row(self, parent: tk.Misc, row: int, label: str, widget: tk.Misc,
            column: int = 1, sticky: str = "w") -> None:
        ttk.Label(parent, text=label).grid(
            row=row, column=0, sticky="e", padx=(0, 6), pady=2
        )
        widget.grid(row=row, column=column, sticky=sticky, padx=(0, 6), pady=2)

    def _entry(self, name: str, value: str, width: int = 18) -> tk.Entry:
        var = self._var(name, value)
        return tk.Entry(self, textvariable=var, width=width)

    def _spin(self, name: str, value, minimum: int, maximum: int,
             increment: float = 1, width: int = 5) -> tk.Spinbox:
        var = self._var(name, value)
        return tk.Spinbox(
            self, from_=minimum, to=maximum, increment=increment,
            textvariable=var, width=width,
        )

    def _combo(self, name: str, value: str, values: Sequence[str],
              width: int = 14, parent: tk.Misc = None) -> ttk.Combobox:
        var = self._var(name, value)
        return ttk.Combobox(
            parent or self, values=list(values), textvariable=var,
            state="readonly", width=width,
        )

    def _check(self, name: str, value: bool, text: str) -> tk.Checkbutton:
        var = self._var(name, value)
        return tk.Checkbutton(self, text=text, variable=var, anchor="w")

    def _check_existing(self, name: str, text: str, parent: tk.Misc = None) -> tk.Checkbutton:
        parent = parent or self
        return tk.Checkbutton(
            parent, text=text, variable=self.vars[name], anchor="w"
        )

    def _labeled(self, parent: tk.Misc, row: int, label_col: int, label: str,
                 widget: tk.Misc, widget_col: int) -> None:
        ttk.Label(parent, text=label).grid(
            row=row, column=label_col, sticky="e", padx=(0, 6), pady=2
        )
        widget.grid(row=row, column=widget_col, sticky="w", padx=(0, 6), pady=2)

    def _build_title_tab(self, parent: tk.Misc) -> None:
        text_frame = ttk.LabelFrame(parent, text="文字", padding=8)
        text_frame.pack(fill=tk.X)

        self._var("title", self.style.title)
        title_entry = tk.Entry(text_frame, textvariable=self.vars["title"], width=44)
        title_entry.grid(row=0, column=0, columnspan=3, sticky="we", pady=2)
        # spread the three size pairs evenly instead of letting col0 absorb all extra width
        for c in (1, 3, 5):
            text_frame.columnconfigure(c, weight=1)

        self._var("xlabel", self.style.xlabel)
        self._var("ylabel", self.style.ylabel)
        xlabel_entry = tk.Entry(text_frame, textvariable=self.vars["xlabel"], width=24)
        ylabel_entry = tk.Entry(text_frame, textvariable=self.vars["ylabel"], width=24)
        self._labeled(text_frame, 1, 0, "X 軸標籤", xlabel_entry, 1)
        self._labeled(text_frame, 1, 2, "Y 軸標籤", ylabel_entry, 3)

        self._var("title_size", self.style.title_size)
        self._var("label_size", self.style.label_size)
        self._var("tick_size", self.style.tick_size)
        title_spin = tk.Spinbox(text_frame, from_=6, to=60, width=4,
                               textvariable=self.vars["title_size"])
        label_spin = tk.Spinbox(text_frame, from_=6, to=48, width=4,
                               textvariable=self.vars["label_size"])
        tick_spin = tk.Spinbox(text_frame, from_=6, to=36, width=4,
                              textvariable=self.vars["tick_size"])
        self._labeled(text_frame, 2, 0, "標題大小", title_spin, 1)
        self._labeled(text_frame, 2, 2, "軸標籤大小", label_spin, 3)
        self._labeled(text_frame, 2, 4, "Tick 字大小", tick_spin, 5)

        log_frame = ttk.LabelFrame(parent, text="LOG 座標軸", padding=8)
        log_frame.pack(fill=tk.X, pady=(8, 0))
        self._var("log_x", bool(self.style.log_x) if self.style.log_x is not None else False)
        self._var("log_y", bool(self.style.log_y) if self.style.log_y is not None else False)
        self._check_existing("log_x", "X 軸 LOG", parent=log_frame).pack(side=tk.LEFT, padx=(0, 18))
        self._check_existing("log_y", "Y 軸 LOG", parent=log_frame).pack(side=tk.LEFT)
        if not self.allow_x_log:
            for w in log_frame.winfo_children():
                if isinstance(w, tk.Checkbutton) and w.cget("text") == "X 軸 LOG":
                    w.config(state="disabled")
        if not self.allow_y_log:
            for w in log_frame.winfo_children():
                if isinstance(w, tk.Checkbutton) and w.cget("text") == "Y 軸 LOG":
                    w.config(state="disabled")

        limit_frame = ttk.LabelFrame(parent, text="座標範圍（留空＝自動）", padding=8)
        limit_frame.pack(fill=tk.X, pady=(8, 0))
        for i, (axis, lo, hi) in enumerate(
            (("X", "xmin", "xmax"), ("Y", "ymin", "ymax"))
        ):
            r = i * 2
            ttk.Label(limit_frame, text=f"{axis} min").grid(
                row=r, column=0, sticky="e", padx=(0, 6), pady=2
            )
            self._var(lo, "" if getattr(self.style, lo) is None else f"{getattr(self.style, lo):g}")
            lo_entry = tk.Entry(limit_frame, textvariable=self.vars[lo], width=10)
            lo_entry.grid(row=r, column=1, sticky="w", padx=(0, 4), pady=2)
            ttk.Button(
                limit_frame, text="自動", width=6,
                command=lambda a=lo: self.vars[a].set(""),
            ).grid(row=r, column=2, padx=(0, 12), pady=2)

            ttk.Label(limit_frame, text=f"{axis} max").grid(
                row=r + 1, column=0, sticky="e", padx=(0, 6), pady=2
            )
            self._var(hi, "" if getattr(self.style, hi) is None else f"{getattr(self.style, hi):g}")
            hi_entry = tk.Entry(limit_frame, textvariable=self.vars[hi], width=10)
            hi_entry.grid(row=r + 1, column=1, sticky="w", padx=(0, 4), pady=2)
            ttk.Button(
                limit_frame, text="自動", width=6,
                command=lambda a=hi: self.vars[a].set(""),
            ).grid(row=r + 1, column=2, padx=(0, 12), pady=2)

        ttk.Button(
            limit_frame, text="全部恢復自動", command=self._clear_limits
        ).grid(row=4, column=0, columnspan=3, sticky="w", pady=(6, 0))

    def _build_style_tab(self, parent: tk.Misc) -> None:
        grid_frame = ttk.LabelFrame(parent, text="格線", padding=8)
        grid_frame.pack(fill=tk.X)
        grid_frame.columnconfigure(1, weight=1)
        grid_frame.columnconfigure(3, weight=1)

        self._var("grid_visible", self.style.grid_visible)
        self._check_existing("grid_visible", "顯示格線", parent=grid_frame).grid(
            row=0, column=0, sticky="w", padx=(0, 12), pady=2
        )
        self._var("grid_style", self.style.grid_style)
        self._combo("grid_style", self.style.grid_style, GRID_STYLES, width=8, parent=grid_frame).grid(
            row=0, column=2, sticky="w", padx=(0, 12), pady=2
        )
        self._var("grid_color", self.style.grid_color)
        color_entry = tk.Entry(grid_frame, textvariable=self.vars["grid_color"], width=12)
        color_entry.grid(row=0, column=4, sticky="w", padx=(0, 4), pady=2)
        ttk.Button(
            grid_frame, text="選色", command=self._pick_grid_color
        ).grid(row=0, column=5, sticky="w", padx=(0, 12), pady=2)

        self._var("grid_linewidth", self.style.grid_linewidth)
        self._var("grid_alpha", self.style.grid_alpha)
        linewidth_spin = tk.Spinbox(grid_frame, from_=0.1, to=5.0, increment=0.1, width=5,
                                   textvariable=self.vars["grid_linewidth"])
        self._labeled(grid_frame, 1, 0, "格線粗細", linewidth_spin, 1)
        ttk.Label(grid_frame, text="透明度").grid(
            row=1, column=3, sticky="e", padx=(12, 6), pady=2
        )
        tk.Scale(
            grid_frame, from_=0.0, to=1.0, resolution=0.05, orient=tk.HORIZONTAL,
            variable=self.vars["grid_alpha"], length=140,
        ).grid(row=1, column=4, sticky="w")

        spine_frame = ttk.LabelFrame(parent, text="框線 / 格線延伸到上方、右側", padding=8)
        spine_frame.pack(fill=tk.X, pady=(8, 0))
        self._var("top_grid", self.style.top_grid)
        self._var("right_grid", self.style.right_grid)
        self._var("top_spine", self.style.top_spine)
        self._var("right_spine", self.style.right_spine)
        self._check_existing("top_grid", "上方格線", parent=spine_frame).pack(side=tk.LEFT, padx=(0, 14))
        self._check_existing("right_grid", "右側格線", parent=spine_frame).pack(side=tk.LEFT, padx=(0, 14))
        self._check_existing("top_spine", "上方框線", parent=spine_frame).pack(side=tk.LEFT, padx=(0, 14))
        self._check_existing("right_spine", "右側框線", parent=spine_frame).pack(side=tk.LEFT)
        ttk.Label(
            spine_frame,
            text="預設不顯示上方／右側格線與框線。",
            foreground="#666666",
        ).pack(fill=tk.X, pady=(6, 0))

    def _build_marker_tab(self, parent: tk.Misc) -> None:
        if not self.allow_marker_line:
            ttk.Label(
                parent,
                text="此圖型不使用 Marker / 線條樣式（box / image）。",
                foreground="#666666", padding=12,
            ).pack(anchor="w")
            return

        marker_frame = ttk.LabelFrame(parent, text="Marker（散點）", padding=8)
        marker_frame.pack(fill=tk.X)
        self._var("marker", self.style.marker)
        self._combo("marker", self.style.marker, MARKERS, width=10, parent=marker_frame).grid(
            row=0, column=0, sticky="w", padx=(0, 12), pady=2
        )
        self._var("markersize", self.style.markersize)
        marker_spin = tk.Spinbox(marker_frame, from_=1, to=30, increment=0.5, width=6,
                                textvariable=self.vars["markersize"])
        self._labeled(marker_frame, 0, 2, "Marker 尺寸", marker_spin, 3)

        line_frame = ttk.LabelFrame(parent, text="線條", padding=8)
        line_frame.pack(fill=tk.X, pady=(8, 0))
        self._var("linestyle", self.style.linestyle)
        self._combo("linestyle", self.style.linestyle, LINESTYLES, width=10, parent=line_frame).grid(
            row=0, column=0, sticky="w", padx=(0, 12), pady=2
        )
        self._var("linewidth", self.style.linewidth)
        linewidth_spin = tk.Spinbox(line_frame, from_=0.1, to=10.0, increment=0.1, width=6,
                                   textvariable=self.vars["linewidth"])
        self._labeled(line_frame, 0, 2, "線條寬度", linewidth_spin, 3)

    def _build_legend_tab(self, parent: tk.Misc) -> None:
        frame = ttk.LabelFrame(parent, text="圖例", padding=8)
        frame.pack(fill=tk.X)
        frame.columnconfigure(1, weight=1)
        frame.columnconfigure(3, weight=1)
        self._var("legend_visible", self.style.legend_visible)
        self._check_existing("legend_visible", "顯示圖例", parent=frame).grid(
            row=0, column=0, sticky="w", padx=(0, 14), pady=2
        )
        self._var("legend_size", self.style.legend_size)
        size_spin = tk.Spinbox(frame, from_=5, to=40, width=5,
                              textvariable=self.vars["legend_size"])
        self._labeled(frame, 0, 2, "圖例字體大小", size_spin, 3)
        self._var("legend_ncol", self.style.legend_ncol)
        ncol_spin = tk.Spinbox(frame, from_=0, to=12, width=5,
                              textvariable=self.vars["legend_ncol"])
        self._labeled(frame, 1, 0, "圖例欄數（0=自動）", ncol_spin, 1)
        self._var("legend_loc", self.style.legend_loc)
        self._combo("legend_loc", self.style.legend_loc, LEGEND_LOCS, width=14, parent=frame).grid(
            row=1, column=3, sticky="w", padx=(0, 12), pady=2
        )
        self._var("legend_bbox_y", self.style.legend_bbox_y)
        bbox_spin = tk.Spinbox(frame, from_=0.0, to=3.0, increment=0.05, width=6,
                              textvariable=self.vars["legend_bbox_y"])
        self._labeled(frame, 2, 0, "圖例垂直位置 (bbox_y)", bbox_spin, 1)

    # ------------------------------------------------------------------
    # Actions
    # ------------------------------------------------------------------
    def _pick_grid_color(self) -> None:
        color = colorchooser.askcolor(color=self.vars["grid_color"].get(), parent=self)
        if color and color[1]:
            self.vars["grid_color"].set(color[1])

    def _clear_limits(self) -> None:
        for name in ("xmin", "xmax", "ymin", "ymax"):
            self.vars[name].set("")

    def _opt_float(self, name: str, label: str) -> Optional[float]:
        raw = str(self.vars[name].get()).strip()
        if not raw:
            return None
        try:
            return float(raw)
        except ValueError:
            raise ValueError(f"{label} 不是有效數字：{raw!r}")

    def _collect(self) -> Optional[ChartStyle]:
        try:
            style = replace(self.style)
            style.title = str(self.vars["title"].get()).strip()
            style.xlabel = str(self.vars["xlabel"].get()).strip()
            style.ylabel = str(self.vars["ylabel"].get()).strip()
            style.title_size = max(1, int(float(self.vars["title_size"].get())))
            style.label_size = max(1, int(float(self.vars["label_size"].get())))
            style.tick_size = max(1, int(float(self.vars["tick_size"].get())))
            style.legend_size = max(1, int(float(self.vars["legend_size"].get())))
            style.legend_visible = bool(self.vars["legend_visible"].get())
            style.legend_ncol = max(0, int(float(self.vars["legend_ncol"].get())))
            style.legend_loc = str(self.vars["legend_loc"].get())
            style.legend_bbox_y = float(self.vars["legend_bbox_y"].get())
            style.grid_visible = bool(self.vars["grid_visible"].get())
            style.grid_style = str(self.vars["grid_style"].get())
            style.grid_color = str(self.vars["grid_color"].get()).strip() or "#b0b0b0"
            style.grid_linewidth = max(0.0, float(self.vars["grid_linewidth"].get()))
            style.grid_alpha = min(1.0, max(0.0, float(self.vars["grid_alpha"].get())))
            style.top_grid = bool(self.vars["top_grid"].get())
            style.right_grid = bool(self.vars["right_grid"].get())
            style.top_spine = bool(self.vars["top_spine"].get())
            style.right_spine = bool(self.vars["right_spine"].get())

            if self.allow_marker_line:
                style.marker = str(self.vars["marker"].get()).strip() or "o"
                if style.marker.lower() == "none":
                    style.marker = "None"
                style.markersize = max(1.0, float(self.vars["markersize"].get()))
                style.linestyle = str(self.vars["linestyle"].get()).strip() or "-"
                if style.linestyle.lower() == "none":
                    style.linestyle = "None"
                style.linewidth = max(0.1, float(self.vars["linewidth"].get()))
            else:
                style.marker = "None"
                style.markersize = 1.0
                style.linestyle = "None"
                style.linewidth = 1.0

            style.log_x = None
            style.log_y = None
            if self.allow_x_log:
                style.log_x = bool(self.vars["log_x"].get())
            if self.allow_y_log:
                style.log_y = bool(self.vars["log_y"].get())

            style.xmin = self._opt_float("xmin", "Xmin")
            style.xmax = self._opt_float("xmax", "Xmax")
            style.ymin = self._opt_float("ymin", "Ymin")
            style.ymax = self._opt_float("ymax", "Ymax")

            if style.log_x and style.xmin is not None and style.xmin <= 0:
                raise ValueError("LOG X 的 Xmin 必須大於 0")
            if style.log_y and style.ymin is not None and style.ymin <= 0:
                raise ValueError("LOG Y 的 Ymin 必須大於 0")
            if style.xmin is not None and style.xmax is not None and style.xmin >= style.xmax:
                raise ValueError("Xmin 必須小於 Xmax")
            if style.ymin is not None and style.ymax is not None and style.ymin >= style.ymax:
                raise ValueError("Ymin 必須小於 Ymax")
            return style
        except Exception as exc:
            messagebox.showerror("輸入無效", str(exc), parent=self)
            return None

    def _apply(self) -> None:
        style = self._collect()
        if style is None:
            return
        try:
            if self.on_apply is not None:
                self.on_apply(style)
        except Exception as exc:
            messagebox.showerror("套用失敗", str(exc), parent=self)
            return
        self.destroy()

    def _reset_default(self) -> None:
        default = default_style(self.kind)
        self._set_vars(default)

    def _reset_initial(self) -> None:
        self._set_vars(self.initial_style)

    def _set_vars(self, style: ChartStyle) -> None:
        mapping = {
            "title": style.title,
            "xlabel": style.xlabel,
            "ylabel": style.ylabel,
            "title_size": style.title_size,
            "label_size": style.label_size,
            "tick_size": style.tick_size,
            "legend_size": style.legend_size,
            "legend_visible": style.legend_visible,
            "legend_ncol": style.legend_ncol,
            "legend_loc": style.legend_loc,
            "legend_bbox_y": style.legend_bbox_y,
            "grid_visible": style.grid_visible,
            "grid_style": style.grid_style,
            "grid_color": style.grid_color,
            "grid_linewidth": style.grid_linewidth,
            "grid_alpha": style.grid_alpha,
            "top_grid": style.top_grid,
            "right_grid": style.right_grid,
            "top_spine": style.top_spine,
            "right_spine": style.right_spine,
            "marker": style.marker,
            "markersize": style.markersize,
            "linestyle": style.linestyle,
            "linewidth": style.linewidth,
            "xmin": "" if style.xmin is None else f"{style.xmin:g}",
            "xmax": "" if style.xmax is None else f"{style.xmax:g}",
            "ymin": "" if style.ymin is None else f"{style.ymin:g}",
            "ymax": "" if style.ymax is None else f"{style.ymax:g}",
        }
        for name, value in mapping.items():
            if name not in self.vars:
                continue
            var = self.vars[name]
            if isinstance(var, tk.BooleanVar):
                var.set(bool(value))
            elif isinstance(var, tk.IntVar):
                var.set(int(value))
            elif isinstance(var, tk.DoubleVar):
                var.set(float(value))
            else:
                var.set(str(value))
        # LOG checkboxes are only meaningful when enabled for this chart family.
        if "log_x" in self.vars:
            self.vars["log_x"].set(bool(style.log_x) if style.log_x is not None else False)
        if "log_y" in self.vars:
            self.vars["log_y"].set(bool(style.log_y) if style.log_y is not None else False)

    def _center(self, parent: tk.Misc) -> None:
        self.update_idletasks()
        width = max(self.winfo_width(), 820)
        height = max(self.winfo_height(), 620)
        x = parent.winfo_rootx() + max(0, (parent.winfo_width() - width) // 2)
        y = parent.winfo_rooty() + max(0, (parent.winfo_height() - height) // 3)
        self.geometry(f"{width}x{height}+{max(x, 0)}+{max(y, 0)}")

    def _cancel(self) -> None:
        if self.on_cancel is not None:
            try:
                self.on_cancel()
            except Exception:
                pass
        self.destroy()


def open_chart_settings(
    parent: tk.Misc,
    title: str,
    style: ChartStyle,
    kind: str,
    on_apply: Callable[[ChartStyle], None],
    on_cancel: Optional[Callable[[], None]] = None,
) -> None:
    """Show the modal dialog and wait until it closes."""
    dialog = ChartSettingsDialog(
        parent, title=title, style=style, kind=kind,
        on_apply=on_apply, on_cancel=on_cancel,
    )
    parent.wait_window(dialog)


# ---------------------------------------------------------------------------
# Applying styles to matplotlib figures
# ---------------------------------------------------------------------------
def _normalize_marker(value: str) -> Optional[str]:
    value = str(value)
    if value.lower() in ("none", "null", ""):
        return None
    return value


def _normalize_linestyle(value: str) -> str:
    value = str(value)
    return "None" if value.lower() in ("none", "null", "") else value


def _is_annotation_collection(coll: PathCollection) -> bool:
    """Skip target/deleted-marker collections that should keep their own style."""
    try:
        sizes = coll.get_sizes()
        if sizes is not None and len(sizes) and max(float(s) for s in sizes) > 100:
            return True
    except Exception:
        pass
    try:
        facecolors = coll.get_facecolor()
        if facecolors is not None and len(facecolors):
            last = facecolors[-1]
            if len(last) >= 4 and float(last[3]) == 0.0:
                return True
    except Exception:
        pass
    return False


def _restyle_artists(ax, style: ChartStyle, kind: str) -> None:
    marker = _normalize_marker(style.marker)
    linestyle = _normalize_linestyle(style.linestyle)

    if kind in ("scatter", "line"):
        for coll in ax.collections:
            if not isinstance(coll, PathCollection) or _is_annotation_collection(coll):
                continue
            if marker is None:
                continue
            try:
                coll.set_marker(marker)
                sizes = coll.get_sizes()
                if sizes is not None and len(sizes):
                    coll.set_sizes([max(1.0, float(style.markersize) ** 2)] * len(sizes))
            except Exception:
                pass

    for line in ax.lines:
        try:
            line.set_linestyle(linestyle)
            line.set_linewidth(float(style.linewidth))
            if kind == "line" and marker is not None:
                line.set_marker(marker)
                line.set_markersize(float(style.markersize))
            elif kind == "scatter":
                # Scatter data are collections; keep lines (trend/target) marker-free.
                line.set_marker("None")
        except Exception:
            pass


def _restyle_legend(ax, style: ChartStyle, kind: str) -> None:
    if kind not in ("scatter", "line", "prob", "radius"):
        return
    legend = ax.get_legend()
    if legend is None:
        return
    marker = _normalize_marker(style.marker)
    linestyle = _normalize_linestyle(style.linestyle)

    for handle in getattr(legend, "legend_handles", []):
        if isinstance(handle, PathCollection):
            if _is_annotation_collection(handle) or marker is None:
                continue
            try:
                handle.set_marker(marker)
                sizes = handle.get_sizes()
                if sizes is not None and len(sizes):
                    handle.set_sizes([max(1.0, float(style.markersize) ** 2)] * len(sizes))
            except Exception:
                pass
        elif isinstance(handle, Line2D):
            try:
                if kind in ("line", "prob", "radius") and marker is not None:
                    handle.set_marker(marker)
                    handle.set_markersize(float(style.markersize))
                else:
                    handle.set_marker("None")
                handle.set_linestyle(linestyle if kind != "scatter" else "None")
                handle.set_linewidth(float(style.linewidth))
            except Exception:
                pass


def _apply_legend(ax, style: ChartStyle) -> None:
    legend = ax.get_legend()
    if legend is None:
        return
    if not style.legend_visible:
        try:
            legend.remove()
        except Exception:
            pass
        return
    try:
        legend.set_fontsize(int(style.legend_size))
    except Exception:
        pass
    if style.legend_ncol and style.legend_ncol > 0:
        try:
            legend.set_ncol(int(style.legend_ncol))
        except Exception:
            pass
    try:
        legend.set_loc(style.legend_loc)
    except Exception:
        pass
    if style.legend_loc == "upper center":
        try:
            legend.set_bbox_to_anchor((0.5, float(style.legend_bbox_y)))
        except Exception:
            pass
    else:
        # Clear a stale top anchor so the new loc is not offset outside the axes.
        try:
            legend.set_bbox_to_anchor(None)
        except Exception:
            pass


def _apply_title(ax, style: ChartStyle) -> None:
    if style.title:
        ax.title.set_text(style.title)
    ax.title.set_fontsize(int(style.title_size))
    ax.title.set_fontweight("bold")


def _apply_labels(ax, style: ChartStyle) -> None:
    if style.xlabel:
        ax.xaxis.label.set_text(style.xlabel)
    if style.ylabel:
        ax.yaxis.label.set_text(style.ylabel)
    ax.xaxis.label.set_fontsize(int(style.label_size))
    ax.yaxis.label.set_fontsize(int(style.label_size))


def _apply_axes_style(ax, style: ChartStyle, kind: str) -> None:
    ax.tick_params(axis="both", labelsize=int(style.tick_size))

    if style.log_x is not None:
        try:
            ax.set_xscale("log" if style.log_x else "linear")
        except Exception:
            pass
    if style.log_y is not None:
        try:
            ax.set_yscale("log" if style.log_y else "linear")
        except Exception:
            pass

    if style.xmin is not None or style.xmax is not None:
        try:
            x0, x1 = ax.get_xlim()
            nx0 = float(style.xmin) if style.xmin is not None else x0
            nx1 = float(style.xmax) if style.xmax is not None else x1
            if nx0 < nx1:
                ax.set_xlim(nx0, nx1)
        except Exception:
            pass
    if style.ymin is not None or style.ymax is not None:
        try:
            y0, y1 = ax.get_ylim()
            ny0 = float(style.ymin) if style.ymin is not None else y0
            ny1 = float(style.ymax) if style.ymax is not None else y1
            if ny0 < ny1:
                ax.set_ylim(ny0, ny1)
        except Exception:
            pass

    ax.grid(False)
    if style.grid_visible:
        ax.grid(
            True,
            which="both",
            axis="both",
            linestyle=style.grid_style,
            color=style.grid_color,
            linewidth=float(style.grid_linewidth),
            alpha=float(style.grid_alpha),
        )

    # Ticks/grid only on the edges the user asked for; default bottom/left.
    ax.tick_params(
        axis="x",
        top=bool(style.top_grid), right=bool(style.right_grid),
        labeltop=False, labelright=False,
    )
    ax.tick_params(
        axis="y",
        right=bool(style.right_grid), top=bool(style.top_grid),
        labelright=False, labeltop=False,
    )
    ax.spines["top"].set_visible(bool(style.top_spine))
    ax.spines["right"].set_visible(bool(style.right_spine))

    if kind in ("scatter", "line", "prob", "radius"):
        _restyle_artists(ax, style, kind)


def apply_figure_style(
    fig,
    axes: Sequence,
    style: ChartStyle,
    kind: str = "line",
    title_axes: Optional[Sequence] = None,
    label_axes: Optional[Sequence] = None,
    suptitle: bool = False,
    twin_axes: Optional[Sequence] = None,
) -> None:
    """Apply a ChartStyle to a matplotlib figure.

    Parameters
    ----------
    axes:
        Primary axes to restyle.
    title_axes / label_axes:
        Axes that receive the title/axis text.  Defaults to the first axis / all axes.
    suptitle:
        Put the title on ``fig.suptitle`` instead of individual axes (CAP/MM).
    twin_axes:
        Axes (e.g. twinx) that share limits with their primary axis but must not
        get a second y-label or log scale.
    """
    axes = list(axes)
    if not axes:
        return
    if title_axes is None:
        title_axes = axes[:1]
    if label_axes is None:
        label_axes = axes
    if twin_axes is None:
        twin_axes = []

    for ax in axes:
        _apply_axes_style(ax, style, kind)
    for ax in list(title_axes):
        _apply_title(ax, style)
    for ax in list(label_axes):
        _apply_labels(ax, style)
    for ax in axes:
        _apply_legend(ax, style)
        _restyle_legend(ax, style, kind)

    if suptitle and style.title:
        try:
            fig.suptitle(style.title, fontsize=int(style.title_size) + 2, fontweight="bold")
        except Exception:
            pass

    for ax in axes:
        for twin in twin_axes:
            if twin is ax:
                continue
            try:
                twin.set_xlim(ax.get_xlim())
                twin.set_ylim(ax.get_ylim())
                twin.tick_params(axis="both", labelsize=int(style.tick_size))
            except Exception:
                pass