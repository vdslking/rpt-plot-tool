# -*- coding: utf-8 -*-
from __future__ import annotations

import numpy as np

import pandas as pd

import tkinter as tk

from tkinter import filedialog, ttk, messagebox, colorchooser

from matplotlib.figure import Figure

import matplotlib

import matplotlib.pyplot as plt

from matplotlib.colors import to_hex, is_color_like

from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)

from .clipboard import copy_fig_to_clipboard_windows

class KChartMixin:
    def plot_k_chart(self):
        # 1. 基礎防呆檢查 (保持不變)
        if self.settings_df is None or self.settings_df.empty:
            messagebox.showwarning("警告", "尚未載入設定檔，或設定檔為空。")
            return
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "尚未載入原始資料 (df_output)。")
            return
        if "Category" not in self.settings_df.columns:
            messagebox.showwarning("警告", "設定檔中找不到 'Category' 欄位，無法判別 K-chart。")
            return

        k_settings = self.settings_df[self.settings_df["Category"].fillna("").str.contains("K-chart", case=False)].copy()
        if k_settings.empty:
            messagebox.showinfo("提示", "設定檔中沒有包含 K-chart 的項目。")
            return
        k_settings["k_idx"] = k_settings["Category"].str.extract(r"(?i)k-chart\s*(\d+)")[0].fillna("1")

        hue_col = self.plot_state.hue_col if self.plot_state.hue_col in self.df_output.columns else ("GroupName" if "GroupName" in self.df_output.columns else None)
        if not hue_col:
            messagebox.showerror("錯誤", "資料中找不到可用於分類的群組欄位 (如 GroupName)。")
            return

        hue_order = self.plot_state.hue_order or list(dict.fromkeys(self.df_output[hue_col].dropna().tolist()))
        color_dict = self.plot_state.color_dict or {}

        # 修正：使用較新的 Matplotlib API 獲取 colormap，避免 future warning
        try:
            cmap = matplotlib.colormaps.get_cmap("tab10").colors
        except AttributeError:
            cmap = plt.cm.get_cmap("tab10").colors

        for i, val in enumerate(hue_order):
            if val not in color_dict:
                color_dict[val] = cmap[i % len(cmap)]

        for k_idx, group_settings in k_settings.groupby("k_idx"):
            self._draw_single_k_chart(k_idx, group_settings, hue_col, hue_order, color_dict)

    def _draw_single_k_chart(self, k_idx, group_settings, hue_col, hue_order, color_dict):
        # ==========================================
        # 效能優化區塊 1: 解析設定檔，濾出合法欄位
        # ==========================================
        valid_settings = []
        for _, row in group_settings.iterrows():
            col = str(row.get("x_col")).strip()
            target_str = str(row.get("Target_X")).strip()

            # 高效解析字串並轉為浮點數
            raw_parts = [p.strip() for p in target_str.split(",")]
            vals = [(float(p) if p.replace('.','',1).lstrip('-').isdigit() else None) for p in raw_parts]
            vals += [None] * (3 - len(vals)) # 補齊長度到 3

            spec_l, target, spec_h = vals[0], vals[1], vals[2]
            if target is None:
                continue

            # 計算分母 (denom)
            if spec_l is not None and spec_h is not None:
                denom = abs(spec_h - spec_l) / 2.0
            elif spec_l is not None and spec_h is None:
                denom = abs(target - spec_l)
            elif spec_h is not None and spec_l is None:
                denom = abs(spec_h - target)
            else:
                continue

            if denom > 0:
                valid_settings.append({"col": col, "target": target, "denom": denom})

        if not valid_settings:
            return

        # ==========================================
        # 效能優化區塊 2: 建立輕量運算子資料表並處理 eval
        # ==========================================
        cols_needed = list(set([vs["col"] for vs in valid_settings]))

        # 只取需要的欄位建立 temp dataframe，節省記憶體
        df_temp = pd.DataFrame()
        df_temp[hue_col] = self.df_output[hue_col]

        for c in cols_needed:
            if c in self.df_output.columns:
                df_temp[c] = pd.to_numeric(self.df_output[c], errors="coerce")
            else:
                # 只需針對整個 df eval "一次"，而不是每個群組 eval 多次
                try:
                    eval_res = self.df_output.eval(c, engine="python")
                    df_temp[c] = pd.to_numeric(eval_res, errors="coerce")
                except Exception:
                    df_temp[c] = np.nan

        # ==========================================
        # 效能優化區塊 3: 向量化一次性計算所有群組中位數
        # ==========================================
        # grouped_medians 會是一個 DataFrame：index 是 hue_col 群組，columns 是各特徵，值為中位數
        grouped_medians = df_temp.groupby(hue_col).median()

        # ==========================================
        # 效能優化區塊 4: 計算 K-value (無迴圈 DataFrame 查找)
        # ==========================================
        x_labels = []
        plot_data = {g: [] for g in hue_order}

        for vs in valid_settings:
            col = vs["col"]
            if col not in grouped_medians.columns:
                continue

            # 計算公式
            k_vals_series = (grouped_medians[col] - vs["target"]) / vs["denom"]

            x_labels.append(col)
            for g in hue_order:
                # 如果該群組在原始資料不存在，get 會回傳 np.nan
                k_val = k_vals_series.get(g, np.nan)
                plot_data[g].append(k_val)

        if not x_labels:
            return

        self._show_k_chart_editor(
            k_idx=k_idx,
            x_labels=x_labels,
            plot_data=plot_data,
            hue_order=hue_order,
            color_dict=color_dict,
        )

    def _show_k_chart_editor(
        self,
        k_idx,
        x_labels,
        plot_data,
        hue_order,
        color_dict,
    ):
        """
        K-chart GUI 編輯器。

        不改變 K-value 計算：
        僅使用已算好的 x_labels / plot_data 調整顯示樣式。

        一般設定修改後按「套用設定」。
        調色盤與群組選色按鈕會立即套用。
        """

        groups = list(hue_order)
        if not groups or not x_labels:
            return

        # --------------------------------------
        # 資料準備：無限大也視為缺值，避免 Y 軸出錯
        # --------------------------------------
        x_pos = np.arange(len(x_labels))
        y_data = {}

        for group in groups:
            values = np.asarray(plot_data[group], dtype=float).copy()
            values[~np.isfinite(values)] = np.nan
            y_data[group] = values

        finite_values = [
            values[np.isfinite(values)]
            for values in y_data.values()
        ]
        finite_values = [
            values for values in finite_values if values.size
        ]

        max_abs = (
            max(float(np.max(np.abs(values))) for values in finite_values)
            if finite_values else 0.0
        )
        auto_limit = max(1.5, max_abs * 1.1)

        # 使用副本，避免修改原本共用的 color_dict
        fallback_cmap = matplotlib.colormaps["tab10"]
        original_colors = {
            group: to_hex(
                color_dict.get(group, fallback_cmap(i % 10))
            )
            for i, group in enumerate(groups)
        }
        group_colors = original_colors.copy()

        # --------------------------------------
        # 視窗
        # --------------------------------------
        win = tk.Toplevel(self.root)
        win.title(f"K-chart {k_idx}－圖表編輯器")
        win.geometry("1380x950")
        win.minsize(1050, 750)

        # 控制區先 pack，確保縮小視窗時控制按鈕仍可見
        controls = ttk.Frame(win, padding=8)
        controls.pack(side=tk.BOTTOM, fill=tk.X)

        plot_frame = ttk.Frame(win)
        plot_frame.pack(side=tk.TOP, fill=tk.BOTH, expand=True)

        fig = Figure(figsize=(12, 5.5), dpi=100)
        ax = fig.add_subplot(111)

        canvas = FigureCanvasTkAgg(fig, master=plot_frame)

        toolbar = NavigationToolbar2Tk(
            canvas,
            plot_frame,
            pack_toolbar=False,
        )
        toolbar.update()
        toolbar.pack(side=tk.BOTTOM, fill=tk.X)

        canvas.get_tk_widget().pack(
            side=tk.TOP,
            fill=tk.BOTH,
            expand=True,
        )

        notebook = ttk.Notebook(controls)
        notebook.pack(fill=tk.X)

        # --------------------------------------
        # 欄位定義
        #
        # 格式：
        # (key, 顯示名稱, 預設值, 下拉選項或 None)
        #
        # bool       -> Checkbutton
        # 有 options -> Combobox
        # 其他       -> Entry
        # 顏色欄位   -> Entry + 選色按鈕
        # --------------------------------------
        line_styles = ["-", "--", "-.", ":", "None"]
        marker_styles = [
            "o", "s", "^", "v", "<", ">",
            "D", "d", "p", "h", "*", "+", "x",
            ".", "None",
        ]

        legend_locations = [
            "best",
            "upper right",
            "upper left",
            "lower left",
            "lower right",
            "right",
            "center left",
            "center right",
            "lower center",
            "upper center",
            "center",
        ]

        sections = [
            (
                "標題",
                [
                    ("title", "圖表標題", f"K-chart {k_idx}", None),
                    (
                        "font_family",
                        "共用字型名稱",
                        matplotlib.rcParams["font.family"][0],
                        None,
                    ),
                    ("title_size", "標題字體大小", 14.0, None),
                    ("title_bold", "標題粗體", True, None),
                    ("title_pad", "標題間距（pt）", 30.0, None),
                    ("title_x", "標題水平位置", 0.5, None),
                    ("title_y", "標題垂直位置", 1.0, None),
                    ("title_color", "標題顏色", "#000000", None),
                ],
            ),
            (
                "座標軸",
                [
                    ("xlabel", "X 軸標題", "", None),
                    ("ylabel", "Y 軸標題", "K-value", None),
                    ("xlabel_size", "X 標題字體大小", 12.0, None),
                    ("ylabel_size", "Y 標題字體大小", 12.0, None),
                    ("xlabel_angle", "X 標題角度", 0.0, None),
                    ("ylabel_angle", "Y 標題角度", 90.0, None),
                    ("xlabel_pad", "X 標題間距（pt）", 8.0, None),
                    ("ylabel_pad", "Y 標題間距（pt）", 8.0, None),
                    ("xtick_size", "X 刻度字體大小", 9.0, None),
                    ("ytick_size", "Y 刻度字體大小", 10.0, None),
                    ("xtick_angle", "X 刻度角度", 90.0, None),
                    ("ytick_angle", "Y 刻度角度", 0.0, None),
                    ("show_xticks", "顯示 X 刻度文字", True, None),
                    ("show_yticks", "顯示 Y 刻度文字", True, None),
                    (
                        "xtick_align",
                        "X 刻度水平對齊",
                        "center",
                        ["left", "center", "right"],
                    ),
                    ("axis_bold", "座標軸標題粗體", True, None),
                ],
            ),
            (
                "線條",
                [
                    ("line_width", "資料線條粗細", 1.5, None),
                    ("line_style", "資料線條樣式", "-", line_styles),
                    ("marker_size", "Marker 大小", 6.0, None),
                    ("marker", "Marker 樣式", "o", marker_styles),
                    ("alpha", "透明度（0～1）", 0.8, None),
                    ("marker_hollow", "空心 Marker", False, None),
                    ("marker_edge_width", "Marker 邊框粗細", 1.0, None),
                    ("show_spec", "顯示 ±1 參考線", True, None),
                    ("spec_width", "±1 參考線粗細", 2.0, None),
                    ("spec_style", "±1 參考線樣式", "-", line_styles),
                    ("spec_color", "±1 參考線顏色", "#ff0000", None),
                    ("show_zero", "顯示零基準線", True, None),
                    ("zero_width", "零基準線粗細", 1.0, None),
                    ("zero_style", "零基準線樣式", "--", line_styles),
                    ("zero_color", "零基準線顏色", "#808080", None),
                ],
            ),
            (
                "配色",
                [
                    (
                        "palette",
                        "調色盤",
                        "tab10",
                        [
                            "tab10", "tab20", "Set1", "Set2",
                            "Set3", "Dark2", "Paired",
                            "viridis", "plasma", "cividis", "turbo",
                        ],
                    ),
                    ("figure_bg", "整張圖片背景", "#ffffff", None),
                    ("axes_bg", "繪圖區背景", "#ffffff", None),
                ],
            ),
            (
                "圖例",
                [
                    ("show_legend", "顯示圖例", True, None),
                    ("legend_frame", "顯示圖例外框", False, None),
                    ("legend_size", "圖例字體大小", 10.0, None),
                    (
                        "legend_columns",
                        "圖例欄數",
                        min(4, len(groups)),
                        None,
                    ),
                    (
                        "legend_loc",
                        "圖例對齊位置",
                        "best",
                        legend_locations,
                    ),
                    ("legend_anchor", "使用自訂圖例座標", False, None),
                    ("legend_x", "圖例 X 座標", 0.5, None),
                    ("legend_y", "圖例 Y 座標", 1.15, None),
                ],
            ),
            (
                "排版／輸出",
                [
                    ("ymin", "Y 軸下限", -auto_limit, None),
                    ("ymax", "Y 軸上限", auto_limit, None),
                    ("left", "左側邊界（0～1）", 0.08, None),
                    ("right", "右側邊界（0～1）", 0.97, None),
                    ("bottom", "下側邊界（0～1）", 0.28, None),
                    ("top", "上側邊界（0～1）", 0.85, None),
                    (
                        "grid_axis",
                        "格線方向",
                        "x",
                        ["none", "x", "y", "both"],
                    ),
                    ("grid_style", "格線樣式", ":", line_styles),
                    ("grid_width", "格線粗細", 0.8, None),
                    ("grid_alpha", "格線透明度", 0.6, None),
                    ("grid_color", "格線顏色", "#808080", None),
                    ("export_dpi", "輸出 DPI", 300, None),
                ],
            ),
        ]

        variables = {}
        defaults = {}
        field_labels = {}
        choices = {}
        tabs = {}

        def choose_field_color(key):
            selected = colorchooser.askcolor(
                color=(
                    variables[key].get()
                    if is_color_like(variables[key].get())
                    else "#ffffff"
                ),
                title=field_labels[key],
                parent=win,
            )[1]

            if selected:
                variables[key].set(selected)

        def add_field(parent, index, key, label, default, options):
            row = index // 2
            column = (index % 2) * 2

            defaults[key] = default
            field_labels[key] = label

            if options is not None:
                choices[key] = options

            if isinstance(default, bool):
                variable = tk.BooleanVar(master=win, value=default)
            else:
                variable = tk.StringVar(master=win, value=str(default))

            variables[key] = variable

            ttk.Label(parent, text=label).grid(
                row=row,
                column=column,
                sticky="w",
                padx=(6, 8),
                pady=4,
            )

            cell = ttk.Frame(parent)
            cell.grid(
                row=row,
                column=column + 1,
                sticky="ew",
                padx=(0, 18),
                pady=4,
            )

            if isinstance(default, bool):
                ttk.Checkbutton(
                    cell,
                    variable=variable,
                ).pack(side=tk.LEFT)

            elif options is not None:
                ttk.Combobox(
                    cell,
                    textvariable=variable,
                    values=options,
                    state="readonly",
                    width=20,
                ).pack(fill=tk.X)

            else:
                entry = ttk.Entry(
                    cell,
                    textvariable=variable,
                    width=20,
                )
                entry.pack(side=tk.LEFT, fill=tk.X, expand=True)

                if key.endswith("_color") or key.endswith("_bg"):
                    ttk.Button(
                        cell,
                        text="選色",
                        width=5,
                        command=lambda k=key: choose_field_color(k),
                    ).pack(side=tk.LEFT, padx=(5, 0))

        for tab_name, fields in sections:
            tab = ttk.Frame(notebook, padding=6)
            notebook.add(tab, text=tab_name)
            tabs[tab_name] = tab

            tab.columnconfigure(1, weight=1)
            tab.columnconfigure(3, weight=1)

            for index, field in enumerate(fields):
                add_field(tab, index, *field)

        # --------------------------------------
        # 配色分頁：單一群組顏色
        # --------------------------------------
        color_tab = tabs["配色"]

        ttk.Label(
            color_tab,
            text="單一群組",
        ).grid(row=2, column=0, sticky="w", padx=6, pady=6)

        # 用 index 而不是文字作 key，避免群組名稱轉成字串後重複
        group_combo = ttk.Combobox(
            color_tab,
            values=[str(group) for group in groups],
            state="readonly",
        )
        group_combo.grid(
            row=2, column=1, sticky="ew", padx=(0, 18), pady=6
        )
        group_combo.current(0)

        color_preview = tk.Label(
            color_tab,
            text="目前顏色",
            bg=group_colors[groups[0]],
            width=12,
            relief="groove",
        )
        color_preview.grid(
            row=2, column=2, sticky="w", padx=6, pady=6
        )

        def update_color_preview(event=None):
            index = group_combo.current()
            if index >= 0:
                color_preview.configure(bg=group_colors[groups[index]])

        group_combo.bind("<<ComboboxSelected>>", update_color_preview)

        # --------------------------------------
        # 驗證設定
        # 先全部驗證成功，再重新繪圖
        # --------------------------------------
        def read_settings():
            settings = {}

            for key, default in defaults.items():
                value = variables[key].get()

                if isinstance(default, bool):
                    settings[key] = bool(value)

                elif isinstance(default, (int, float)):
                    try:
                        number = float(value)
                    except (TypeError, ValueError):
                        raise ValueError(
                            f"「{field_labels[key]}」請輸入有效數字。"
                        )

                    if not np.isfinite(number):
                        raise ValueError(
                            f"「{field_labels[key]}」不可為 NaN 或無限大。"
                        )

                    if isinstance(default, int):
                        if not number.is_integer():
                            raise ValueError(
                                f"「{field_labels[key]}」必須是整數。"
                            )
                        number = int(number)

                    settings[key] = number

                else:
                    settings[key] = str(value).strip()

            for key, options in choices.items():
                if settings[key] not in options:
                    raise ValueError(
                        f"「{field_labels[key]}」的選項無效。"
                    )

            positive_keys = [
                "title_size",
                "xlabel_size", "ylabel_size",
                "xtick_size", "ytick_size",
                "legend_size", "export_dpi",
            ]
            for key in positive_keys:
                if settings[key] <= 0:
                    raise ValueError(
                        f"「{field_labels[key]}」必須大於 0。"
                    )

            nonnegative_keys = [
                "line_width", "marker_size", "marker_edge_width",
                "spec_width", "zero_width", "grid_width",
            ]
            for key in nonnegative_keys:
                if settings[key] < 0:
                    raise ValueError(
                        f"「{field_labels[key]}」不可小於 0。"
                    )

            for key in ["alpha", "grid_alpha"]:
                if not 0 <= settings[key] <= 1:
                    raise ValueError(
                        f"「{field_labels[key]}」必須介於 0～1。"
                    )

            if settings["legend_columns"] < 1:
                raise ValueError("圖例欄數必須至少為 1。")

            if settings["ymin"] >= settings["ymax"]:
                raise ValueError("Y 軸下限必須小於上限。")

            if not 0 <= settings["left"] < settings["right"] <= 1:
                raise ValueError(
                    "左右邊界必須符合：0 ≤ 左側 < 右側 ≤ 1。"
                )

            if not 0 <= settings["bottom"] < settings["top"] <= 1:
                raise ValueError(
                    "上下邊界必須符合：0 ≤ 下側 < 上側 ≤ 1。"
                )

            for key in defaults:
                if key.endswith("_color") or key.endswith("_bg"):
                    if not is_color_like(settings[key]):
                        raise ValueError(
                            f"「{field_labels[key]}」不是有效顏色。"
                        )

            if not settings["font_family"]:
                raise ValueError("共用字型名稱不可空白。")

            return settings

        # --------------------------------------
        # 繪圖
        # --------------------------------------
        def render(settings):
            ax.clear()

            family = settings["font_family"]
            title_weight = (
                "bold" if settings["title_bold"] else "normal"
            )
            axis_weight = (
                "bold" if settings["axis_bold"] else "normal"
            )

            fig.set_facecolor(settings["figure_bg"])
            ax.set_facecolor(settings["axes_bg"])

            for group in groups:
                color = group_colors[group]

                ax.plot(
                    x_pos,
                    y_data[group],
                    label=str(group),
                    color=color,
                    linewidth=settings["line_width"],
                    linestyle=settings["line_style"],
                    marker=settings["marker"],
                    markersize=settings["marker_size"],
                    markeredgecolor=color,
                    markeredgewidth=settings["marker_edge_width"],
                    markerfacecolor=(
                        "none" if settings["marker_hollow"] else color
                    ),
                    alpha=settings["alpha"],
                    zorder=3,
                )

            if settings["show_spec"]:
                for level in (-1, 1):
                    ax.axhline(
                        level,
                        color=settings["spec_color"],
                        linewidth=settings["spec_width"],
                        linestyle=settings["spec_style"],
                        zorder=2,
                    )

            if settings["show_zero"]:
                ax.axhline(
                    0,
                    color=settings["zero_color"],
                    linewidth=settings["zero_width"],
                    linestyle=settings["zero_style"],
                    zorder=2,
                )

            title = ax.set_title(
                settings["title"],
                fontsize=settings["title_size"],
                fontfamily=family,
                fontweight=title_weight,
                color=settings["title_color"],
                pad=settings["title_pad"],
                y=settings["title_y"],
            )
            title.set_x(settings["title_x"])

            ax.set_xlabel(
                settings["xlabel"],
                fontsize=settings["xlabel_size"],
                fontfamily=family,
                fontweight=axis_weight,
                rotation=settings["xlabel_angle"],
                labelpad=settings["xlabel_pad"],
            )

            ax.set_ylabel(
                settings["ylabel"],
                fontsize=settings["ylabel_size"],
                fontfamily=family,
                fontweight=axis_weight,
                rotation=settings["ylabel_angle"],
                labelpad=settings["ylabel_pad"],
            )

            ax.set_xticks(x_pos)
            ax.set_xticklabels([str(label) for label in x_labels])

            ax.tick_params(
                axis="x",
                labelsize=settings["xtick_size"],
                labelrotation=settings["xtick_angle"],
                labelbottom=settings["show_xticks"],
            )

            ax.tick_params(
                axis="y",
                labelsize=settings["ytick_size"],
                labelrotation=settings["ytick_angle"],
                labelleft=settings["show_yticks"],
            )

            for label in ax.get_xticklabels():
                label.set_fontfamily(family)
                label.set_horizontalalignment(settings["xtick_align"])

            for label in ax.get_yticklabels():
                label.set_fontfamily(family)

            ax.set_ylim(settings["ymin"], settings["ymax"])
            ax.margins(x=0.01)
            ax.set_axisbelow(True)

            if settings["grid_axis"] != "none":
                ax.grid(
                    True,
                    axis=settings["grid_axis"],
                    linestyle=settings["grid_style"],
                    linewidth=settings["grid_width"],
                    alpha=settings["grid_alpha"],
                    color=settings["grid_color"],
                )

            if settings["show_legend"]:
                legend_kwargs = {
                    "loc": settings["legend_loc"],
                    "ncol": settings["legend_columns"],
                    "frameon": settings["legend_frame"],
                    "prop": {
                        "family": family,
                        "size": settings["legend_size"],
                    },
                }

                if settings["legend_anchor"]:
                    legend_kwargs["bbox_to_anchor"] = (
                        settings["legend_x"],
                        settings["legend_y"],
                    )

                ax.legend(**legend_kwargs)

            # 使用手動邊界，避免 tight_layout 覆蓋使用者設定
            fig.subplots_adjust(
                left=settings["left"],
                right=settings["right"],
                bottom=settings["bottom"],
                top=settings["top"],
            )

            canvas.draw_idle()

        def apply_settings():
            try:
                settings = read_settings()
            except ValueError as exc:
                messagebox.showwarning(
                    "設定錯誤", str(exc), parent=win
                )
                return False

            try:
                render(settings)
            except Exception as exc:
                messagebox.showerror(
                    "繪圖失敗", str(exc), parent=win
                )
                return False

            return True

        # --------------------------------------
        # 配色操作
        # --------------------------------------
        def apply_palette():
            try:
                settings = read_settings()
            except ValueError as exc:
                messagebox.showwarning(
                    "設定錯誤", str(exc), parent=win
                )
                return

            cmap = matplotlib.colormaps[settings["palette"]]

            # 少量離散色盤循環使用；連續色盤均勻取樣
            categorical = {
                "tab10", "tab20", "Set1", "Set2",
                "Set3", "Dark2", "Paired",
            }

            for index, group in enumerate(groups):
                if settings["palette"] in categorical:
                    color = cmap(index % cmap.N)
                else:
                    position = (
                        index / (len(groups) - 1)
                        if len(groups) > 1 else 0.5
                    )
                    color = cmap(position)

                group_colors[group] = to_hex(color)

            update_color_preview()
            render(settings)

        def choose_group_color():
            index = group_combo.current()
            if index < 0:
                return

            group = groups[index]

            selected = colorchooser.askcolor(
                color=group_colors[group],
                title=f"選擇群組顏色：{group}",
                parent=win,
            )[1]

            if selected:
                group_colors[group] = selected
                update_color_preview()
                apply_settings()

        def restore_group_colors():
            group_colors.clear()
            group_colors.update(original_colors)
            update_color_preview()
            apply_settings()

        ttk.Button(
            color_tab,
            text="設定此群組顏色",
            command=choose_group_color,
        ).grid(row=2, column=3, sticky="w", pady=6)

        palette_buttons = ttk.Frame(color_tab)
        palette_buttons.grid(
            row=3,
            column=0,
            columnspan=4,
            sticky="w",
            padx=6,
            pady=6,
        )

        ttk.Button(
            palette_buttons,
            text="套用調色盤",
            command=apply_palette,
        ).pack(side=tk.LEFT, padx=(0, 8))

        ttk.Button(
            palette_buttons,
            text="恢復原始群組顏色",
            command=restore_group_colors,
        ).pack(side=tk.LEFT)

        ttk.Label(
            color_tab,
            text="注意：套用調色盤會覆蓋所有群組目前的自訂顏色。",
        ).grid(
            row=4,
            column=0,
            columnspan=4,
            sticky="w",
            padx=6,
            pady=6,
        )

        # --------------------------------------
        # 共用操作
        # --------------------------------------
        def reset_settings():
            for key, default in defaults.items():
                variables[key].set(default)

            group_colors.clear()
            group_colors.update(original_colors)
            update_color_preview()
            apply_settings()

        def auto_y_axis():
            variables["ymin"].set(-auto_limit)
            variables["ymax"].set(auto_limit)
            apply_settings()

        def save_fig():
            # 匯出前先套用 GUI 中最新設定
            if not apply_settings():
                return

            settings = read_settings()

            path = filedialog.asksaveasfilename(
                parent=win,
                title="儲存 K-chart",
                defaultextension=".png",
                filetypes=[
                    ("PNG 圖片", "*.png"),
                    ("PDF 文件", "*.pdf"),
                    ("SVG 向量圖", "*.svg"),
                    ("JPEG 圖片", "*.jpg"),
                ],
            )

            if not path:
                return

            try:
                fig.savefig(
                    path,
                    dpi=settings["export_dpi"],
                    bbox_inches="tight",
                    facecolor=fig.get_facecolor(),
                )
            except Exception as exc:
                messagebox.showerror(
                    "儲存失敗", str(exc), parent=win
                )
            else:
                messagebox.showinfo(
                    "完成", "圖片已儲存。", parent=win
                )

        def copy_fig():
            if not apply_settings():
                return

            # 沿用你原本的 Windows 剪貼簿函式
            copy_func = globals().get("copy_fig_to_clipboard_windows")

            if not callable(copy_func):
                messagebox.showwarning(
                    "提示",
                    "找不到 copy_fig_to_clipboard_windows 函式。",
                    parent=win,
                )
                return

            try:
                copy_func(fig)
            except Exception as exc:
                messagebox.showerror(
                    "複製失敗", str(exc), parent=win
                )

        def close_window():
            plt.close(fig)
            win.destroy()

        action_frame = ttk.Frame(controls)
        action_frame.pack(fill=tk.X, pady=(8, 0))

        buttons = [
            ("套用設定", apply_settings),
            ("恢復預設", reset_settings),
            ("自動 Y 軸", auto_y_axis),
            ("儲存圖片", save_fig),
            ("複製到剪貼簿", copy_fig),
        ]

        for text, command in buttons:
            ttk.Button(
                action_frame,
                text=text,
                command=command,
            ).pack(side=tk.LEFT, padx=(0, 8))

        ttk.Button(
            action_frame,
            text="關閉",
            command=close_window,
        ).pack(side=tk.RIGHT)

        ttk.Label(
            controls,
            text=(
                "修改後按「套用設定」。"
                "標題／圖例座標通常以繪圖區 0～1 為基準；"
                "角度單位為度，字體與間距單位為 pt。"
            ),
        ).pack(anchor="w", pady=(6, 0))

        win.protocol("WM_DELETE_WINDOW", close_window)

        # 初始繪圖
        apply_settings()

