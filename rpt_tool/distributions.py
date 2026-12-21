# -*- coding: utf-8 -*-
from __future__ import annotations

from typing import Any, Dict, List, Optional, Tuple

import numpy as np
import pandas as pd
import tkinter as tk
from tkinter import filedialog, ttk, messagebox, colorchooser
import matplotlib.pyplot as plt
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)
import matplotlib.patches as mpatches
from .clipboard import copy_fig_to_clipboard_windows
from .chart_settings import (
    apply_figure_style,
    default_style,
    open_chart_settings,
)
from .utils import fmt, normal_ppf


class DistributionMixin:
    def plot_boxplot_windows(self):
        import matplotlib.colors as mcolors
        import numpy as np
        import matplotlib.patches as mpatches
        import tkinter as tk
        from tkinter import messagebox, filedialog
        from matplotlib.backends.backend_tkagg import FigureCanvasTkAgg
        import pandas as pd
        from typing import Optional
        import matplotlib.pyplot as plt

        ps = self.plot_state
        if ps.df_merged is None or ps.hue_col is None:
            messagebox.showwarning("提示", "請先繪製 Scatter 主圖（需要 df_merged）。")
            return

        df_merged = ps.df_merged
        hue_col = ps.hue_col
        hue_order = ps.hue_order or list(dict.fromkeys(df_merged[hue_col].dropna().tolist()))

        color_dict = {}
        if hasattr(self, "color_vars") and self.color_vars:
            for i, group in enumerate(hue_order):
                c_idx = i % len(self.color_vars)
                color_dict[group] = self.color_vars[c_idx].get()
        else:
            color_dict = ps.color_dict or {}

        setting = ps.setting
        log_x = ps.log_x
        log_y = ps.log_y

        cols_to_plot = []
        if "x_plot" in df_merged.columns:
            cols_to_plot.append("x_plot")
        if "y_plot" in df_merged.columns:
            cols_to_plot.append("y_plot")

        xy_src = df_merged["xy_src"].dropna().astype(str)
        if xy_src.empty:
            x_src_name, y_src_name = "x_plot", "y_plot"
        else:
            parts = xy_src.iloc[0].split("/", 1)
            if len(parts) == 2:
                x_src_name = parts[0].strip()
                y_src_name = parts[1].strip()
            else:
                if "x_plot" not in cols_to_plot and "y_plot" in cols_to_plot:
                    x_src_name = "x_plot"
                    y_src_name = parts[0].strip()
                else:
                    x_src_name = parts[0].strip()
                    y_src_name = "y_plot"

        def create_boxplot_window(plot_col: str, plt_src_name: str, target_str: Optional[str]):
            win = tk.Toplevel(self.root)
            win.title(f"Boxplot - {plt_src_name}")
            win.geometry("750x700")

            ctrl_frame = tk.Frame(win)
            ctrl_frame.pack(side=tk.TOP, fill=tk.X, padx=10, pady=5)

            cb_frame = tk.Frame(ctrl_frame)
            cb_frame.pack(side=tk.TOP, fill=tk.X)
            tk.Label(cb_frame, text="勾選顯示:", font=("Arial", 10, "bold")).grid(
                row=0, column=0, sticky="nw", padx=(0, 5), pady=2
            )

            group_vars = {}
            col_idx = 1
            row_idx = 0
            max_cols = 6

            for group in hue_order:
                var = tk.BooleanVar(master=win, value=True)
                group_vars[group] = var
                group_color = color_dict.get(group, "black")
                try:
                    tk_fg_color = mcolors.to_hex(group_color)
                except Exception:
                    tk_fg_color = "black"

                cb = tk.Checkbutton(
                    cb_frame,
                    text=str(group),
                    variable=var,
                    fg=tk_fg_color,
                    selectcolor="white",
                    command=lambda: redraw(),
                )
                cb.grid(row=row_idx, column=col_idx, sticky="w", padx=2, pady=2)

                col_idx += 1
                if col_idx > max_cols:
                    col_idx = 1
                    row_idx += 1

            stat_frame = tk.Frame(ctrl_frame)
            stat_frame.pack(side=tk.TOP, fill=tk.X, pady=(5, 0))
            tk.Label(stat_frame, text="統計資訊:", font=("Arial", 10, "bold")).pack(
                side=tk.LEFT, padx=(0, 5)
            )

            var_stat_n = tk.BooleanVar(value=True)
            var_stat_avg = tk.BooleanVar(value=False)
            var_stat_med = tk.BooleanVar(value=True)
            var_stat_max = tk.BooleanVar(value=False)
            var_stat_min = tk.BooleanVar(value=False)
            var_stat_std = tk.BooleanVar(value=True)

            tk.Checkbutton(stat_frame, text="N", variable=var_stat_n, command=lambda: redraw()).pack(side=tk.LEFT)
            tk.Checkbutton(stat_frame, text="Avg", variable=var_stat_avg, command=lambda: redraw()).pack(side=tk.LEFT)
            tk.Checkbutton(stat_frame, text="Med", variable=var_stat_med, command=lambda: redraw()).pack(side=tk.LEFT)
            tk.Checkbutton(stat_frame, text="Max", variable=var_stat_max, command=lambda: redraw()).pack(side=tk.LEFT)
            tk.Checkbutton(stat_frame, text="Min", variable=var_stat_min, command=lambda: redraw()).pack(side=tk.LEFT)
            tk.Checkbutton(stat_frame, text="Std", variable=var_stat_std, command=lambda: redraw()).pack(side=tk.LEFT)

            tk.Label(stat_frame, text=" | 統計 Y 軸位置 (0~1):").pack(side=tk.LEFT, padx=(10, 2))
            var_stat_y = tk.DoubleVar(value=0.05)
            tk.Entry(stat_frame, textvariable=var_stat_y, width=5).pack(side=tk.LEFT)

            set_frame = tk.Frame(ctrl_frame)
            set_frame.pack(side=tk.TOP, fill=tk.X, pady=(5, 0))

            tk.Label(set_frame, text="Legend 欄數(ncol):").pack(side=tk.LEFT)
            var_ncol = tk.IntVar(value=4)
            tk.Entry(set_frame, textvariable=var_ncol, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(set_frame, text="字體大小:").pack(side=tk.LEFT)
            var_fsize = tk.IntVar(value=9)
            tk.Entry(set_frame, textvariable=var_fsize, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(set_frame, text="標題額外間距:").pack(side=tk.LEFT)
            var_pad = tk.IntVar(value=50)
            tk.Entry(set_frame, textvariable=var_pad, width=5).pack(side=tk.LEFT, padx=5)

            tk.Button(set_frame, text="套用並重繪", command=lambda: redraw()).pack(side=tk.LEFT, padx=10)

            btn_frame = tk.Frame(win)
            btn_frame.pack(side=tk.BOTTOM, fill=tk.X, pady=5)

            fig, ax = plt.subplots(figsize=(6.25, 5), dpi=100)
            canvas = FigureCanvasTkAgg(fig, master=win)
            canvas.get_tk_widget().pack(side=tk.TOP, fill=tk.BOTH, expand=True)

            def save_fig():
                file_path = filedialog.asksaveasfilename(
                    defaultextension=".png", filetypes=[("PNG", "*.png")]
                )
                if file_path:
                    fig.savefig(file_path, dpi=300, bbox_inches="tight")
                    messagebox.showinfo("完成", "已儲存")

            def copy_fig():
                try:
                    copy_fig_to_clipboard_windows(fig)
                except Exception as e:
                    print(f"複製失敗: {e}")

            tk.Button(btn_frame, text="儲存圖片", command=save_fig).pack(side=tk.LEFT, padx=10)
            tk.Button(btn_frame, text="複製到剪貼簿", command=copy_fig).pack(side=tk.LEFT, padx=5)

            # 右鍵圖表設定：標題/軸/LOG/格線/框線/範圍…（分頁式對話框）
            chart_style = {"style": default_style("box")}

            def open_style_dialog():
                def applied(new_style):
                    chart_style["style"] = new_style
                    redraw()

                open_chart_settings(win, "圖表設定", chart_style["style"], "box", applied)

            tk.Button(btn_frame, text="圖表設定…", command=open_style_dialog).pack(side=tk.LEFT, padx=5)

            def redraw():
                ax.clear()

                try:
                    ncol = max(1, var_ncol.get())
                except Exception:
                    ncol = 4
                try:
                    fsize = max(5, var_fsize.get())
                except Exception:
                    fsize = 9
                try:
                    pad = var_pad.get()
                except Exception:
                    pad = 35
                try:
                    stats_y = float(var_stat_y.get())
                except Exception:
                    stats_y = 0.05

                ax.set_title(f"Boxplot - {plt_src_name}", pad=pad, weight="bold")

                data_list = []
                labels = []
                colors = []

                for group in hue_order:
                    if not group_vars[group].get():
                        continue
                    group_data = df_merged.loc[df_merged[hue_col] == group, plot_col].dropna().values
                    if len(group_data) == 0:
                        continue
                    data_list.append(group_data)
                    labels.append(str(group))
                    colors.append(color_dict.get(group, None))

                if len(data_list) == 0:
                    ax.text(
                        0.5,
                        0.5,
                        "請勾選欲顯示的資料組別",
                        ha="center",
                        va="center",
                        fontsize=12,
                    )
                    ax.set_xticks([])
                    ax.set_yticks([])
                    canvas.draw()
                    return

                bp = ax.boxplot(
                    data_list,
                    patch_artist=True,
                    showmeans=True,
                    meanline=False,
                )
                # matplotlib <3.9 用 labels=、>=3.9 用 tick_labels=（3.11 起 labels 已移除），
                # 改用 set_xticklabels 相容所有版本。
                ax.set_xticks(range(1, len(labels) + 1))
                ax.set_xticklabels(labels)
                for patch, c in zip(bp["boxes"], colors):
                    if c is not None:
                        patch.set_facecolor(c)

                def fmt_v(v):
                    return f"{v:.4g}"

                for i, data in enumerate(data_list):
                    lines = []
                    if var_stat_n.get():
                        lines.append(f"N: {len(data)}")
                    if var_stat_avg.get():
                        lines.append(f"Avg: {fmt_v(np.mean(data))}")
                    if var_stat_med.get():
                        lines.append(f"Med: {fmt_v(np.median(data))}")
                    if var_stat_max.get():
                        lines.append(f"Max: {fmt_v(np.max(data))}")
                    if var_stat_min.get():
                        lines.append(f"Min: {fmt_v(np.min(data))}")
                    if var_stat_std.get():
                        lines.append(f"Std: {fmt_v(np.std(data))}")

                    if lines:
                        text_str = "\n".join(lines)
                        ax.text(
                            i + 1,
                            stats_y,
                            text_str,
                            transform=ax.get_xaxis_transform(),
                            ha="center",
                            va="bottom",
                            fontsize=fsize,
                            bbox=dict(facecolor="white", alpha=0.7, edgecolor="none", pad=2),
                        )

                if target_str and "," in target_str:
                    parts = [p.strip() for p in target_str.split(",")]
                    if len(parts) >= 3:
                        try:
                            spec_l = float(parts[0])
                            target_val = float(parts[1])
                            spec_h = float(parts[2])
                            ax.axhline(spec_l, color="red", linestyle="--", linewidth=1.5)
                            ax.axhline(target_val, color="blue", linestyle="--", linewidth=1.5)
                            ax.axhline(spec_h, color="red", linestyle="--", linewidth=1.5)
                        except Exception:
                            pass

                use_log = log_x if plot_col == "x_plot" else log_y
                if chart_style["style"].log_y is not None:
                    use_log = bool(chart_style["style"].log_y)
                if use_log:
                    all_vals = np.concatenate([np.asarray(d) for d in data_list])
                    all_vals = all_vals[np.isfinite(all_vals)]
                    if all_vals.size > 0 and np.nanmin(all_vals) > 0:
                        ax.set_yscale("log")

                handles = []
                for g, c in zip(labels, colors):
                    handles.append(
                        mpatches.Patch(facecolor=c or "lightgray", edgecolor="black", label=str(g))
                    )

                ax.legend(
                    handles=handles,
                    loc="lower center",
                    bbox_to_anchor=(0.5, 1.02),
                    ncol=ncol,
                    fontsize=fsize,
                    frameon=False,
                )

                ax.grid(True, axis="y", linestyle="--", alpha=0.5)
                fig.tight_layout()
                try:
                    apply_figure_style(
                        fig, [ax], chart_style["style"], kind="box"
                    )
                except Exception:
                    pass
                canvas.draw()

            redraw()

        row = setting.raw_row if setting is not None else {}
        for col in cols_to_plot:
            src_name = x_src_name if col == "x_plot" else y_src_name
            target_col = "Target_X" if col == "x_plot" else "Target_Y"
            target_str = None
            if (
                target_col in row
                and pd.notna(row.get(target_col))
                and str(row.get(target_col)).strip()
            ):
                target_str = str(row.get(target_col))
            create_boxplot_window(col, src_name, target_str)

    def plot_probability_chart(self):
        import matplotlib.colors as mcolors
        import numpy as np

        ps = self.plot_state
        if ps.df_merged is None or ps.hue_col is None:
            from tkinter import messagebox

            messagebox.showwarning("提示", "無繪圖資料，請先繪製主圖。")
            return

        df_merged = ps.df_merged
        hue_col = ps.hue_col
        hue_order = ps.hue_order or list(dict.fromkeys(df_merged[hue_col].dropna().tolist()))
        color_dict = {}
        if hasattr(self, "color_vars") and self.color_vars:
            for i, group in enumerate(hue_order):
                c_idx = i % len(self.color_vars)
                color_dict[group] = self.color_vars[c_idx].get()
        else:
            color_dict = ps.color_dict or {}
        log_x = ps.log_x
        log_y = ps.log_y

        xy_src = df_merged["xy_src"].dropna().astype(str)
        if xy_src.empty:
            x_src_name, y_src_name = "x_plot", "y_plot"
        else:
            parts = xy_src.iloc[0].split("/", 1)
            x_src_name = parts[0].strip()
            y_src_name = parts[1].strip() if len(parts) == 2 else "y_plot"

        def create_prob_window(plot_col: str, plt_src_name: str):
            win = tk.Toplevel(self.root)
            win.title(f"NPP - {plt_src_name}")
            win.geometry("650x650")

            ctrl_frame = tk.Frame(win)
            ctrl_frame.pack(side=tk.TOP, fill=tk.X, padx=10, pady=5)

            cb_frame = tk.Frame(ctrl_frame)
            cb_frame.pack(side=tk.TOP, fill=tk.X)
            tk.Label(cb_frame, text="勾選顯示:", font=("Arial", 10, "bold")).grid(
                row=0, column=0, sticky="nw", padx=(0, 5), pady=2
            )

            group_vars = {}
            col_idx = 1
            row_idx = 0
            max_cols = 5

            for group in hue_order:
                var = tk.BooleanVar(master=win, value=True)
                group_vars[group] = var
                group_color = color_dict.get(group, "black")
                try:
                    tk_fg_color = mcolors.to_hex(group_color)
                except Exception:
                    tk_fg_color = "black"
                cb = tk.Checkbutton(
                    cb_frame,
                    text=str(group),
                    variable=var,
                    fg=tk_fg_color,
                    selectcolor="white",
                    command=lambda: redraw(),
                )
                cb.grid(row=row_idx, column=col_idx, sticky="w", padx=2, pady=2)

                col_idx += 1
                if col_idx > max_cols:
                    col_idx = 1
                    row_idx += 1

            norm_frame = tk.Frame(ctrl_frame)
            norm_frame.pack(side=tk.TOP, fill=tk.X, pady=(5, 0))
            tk.Label(norm_frame, text="數值轉換:", font=("Arial", 10, "bold")).pack(
                side=tk.LEFT, padx=(0, 5)
            )
            var_norm = tk.StringVar(value="raw")
            for norm_val, norm_text in [
                ("raw", "原始數值"),
                ("avg", "vs Avg %"),
                ("median", "vs Median %"),
            ]:
                tk.Radiobutton(
                    norm_frame,
                    text=norm_text,
                    variable=var_norm,
                    value=norm_val,
                    command=lambda: redraw(),
                ).pack(side=tk.LEFT)

            set_frame = tk.Frame(ctrl_frame)
            set_frame.pack(side=tk.TOP, fill=tk.X, pady=(5, 0))

            tk.Label(set_frame, text="Legend 欄數(ncol):").pack(side=tk.LEFT)
            var_ncol = tk.IntVar(value=4)
            tk.Entry(set_frame, textvariable=var_ncol, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(set_frame, text="字體大小:").pack(side=tk.LEFT)
            var_fsize = tk.IntVar(value=9)
            tk.Entry(set_frame, textvariable=var_fsize, width=5).pack(side=tk.LEFT, padx=5)

            tk.Label(set_frame, text="標題額外間距:").pack(side=tk.LEFT)
            var_pad = tk.IntVar(value=50)
            tk.Entry(set_frame, textvariable=var_pad, width=5).pack(side=tk.LEFT, padx=5)

            tk.Button(set_frame, text="套用並重繪", command=lambda: redraw()).pack(
                side=tk.LEFT, padx=10
            )

            btn_frame = tk.Frame(win)
            btn_frame.pack(side=tk.BOTTOM, fill=tk.X, pady=5)

            fig, ax = plt.subplots(figsize=(6.25, 5), dpi=100)
            ax2 = ax.twinx()
            canvas = FigureCanvasTkAgg(fig, master=win)
            canvas.get_tk_widget().pack(side=tk.TOP, fill=tk.BOTH, expand=True)

            def save_fig():
                file_path = filedialog.asksaveasfilename(
                    defaultextension=".png", filetypes=[("PNG", "*.png")]
                )
                if file_path:
                    fig.savefig(file_path, dpi=300, bbox_inches="tight")
                    messagebox.showinfo("完成", "已儲存")

            def copy_fig():
                copy_fig_to_clipboard_windows(fig)

            tk.Button(btn_frame, text="儲存圖片", command=save_fig).pack(side=tk.LEFT, padx=10)
            tk.Button(btn_frame, text="複製到剪貼簿", command=copy_fig).pack(side=tk.LEFT, padx=5)

            # 右鍵圖表設定：標題/軸/LOG/格線/框線/範圍…（分頁式對話框）
            chart_style = {"style": default_style("prob")}

            def open_style_dialog():
                def applied(new_style):
                    chart_style["style"] = new_style
                    redraw()

                open_chart_settings(win, "圖表設定", chart_style["style"], "prob", applied)

            tk.Button(btn_frame, text="圖表設定…", command=open_style_dialog).pack(side=tk.LEFT, padx=5)

            def redraw():
                ax.clear()
                ax2.clear()

                try:
                    ncol = max(1, var_ncol.get())
                except Exception:
                    ncol = 4
                try:
                    fsize = max(5, var_fsize.get())
                except Exception:
                    fsize = 9
                try:
                    pad = var_pad.get()
                except Exception:
                    pad = 35

                ax.set_title(f"NPP - {plt_src_name}", pad=pad, weight="bold")
                drawn_any = False
                norm_mode = var_norm.get()
                norm_fallback = False

                for group in hue_order:
                    if not group_vars[group].get():
                        continue
                    group_data = df_merged[df_merged[hue_col] == group][plot_col].dropna().values
                    n = len(group_data)
                    if n < 2:
                        continue

                    drawn_any = True
                    plot_data = group_data.astype(float)
                    if norm_mode in ("avg", "median"):
                        ref = np.mean(plot_data) if norm_mode == "avg" else np.median(plot_data)
                        # ref 為 0 時無法算百分比，該組退回原始數值
                        if np.isfinite(ref) and ref != 0:
                            plot_data = (plot_data - ref) / ref * 100.0
                        else:
                            norm_fallback = True
                    sorted_data = np.sort(plot_data)
                    probs = (np.arange(1, n + 1) - 0.5) / n
                    probs = np.clip(probs, 1e-10, 1 - 1e-10)
                    z = normal_ppf(probs)
                    ax.plot(
                        sorted_data,
                        z,
                        marker="o",
                        linestyle="-",
                        color=color_dict.get(group, "blue"),
                        label=str(group),
                    )

                use_log = norm_mode == "raw" and (log_x if plot_col == "x_plot" else log_y)
                if chart_style["style"].log_x is not None:
                    use_log = norm_mode == "raw" and bool(chart_style["style"].log_x)
                if use_log:
                    ax.set_xscale("log", base=10)

                z_ticks = np.array([-2, -1, 0, 1, 2], dtype=float)
                pct_labels = ["2.3%", "15.9%", "50%", "84.1%", "97.7%"]
                ax2.set_ylim(ax.get_ylim())
                ax2.set_yticks(z_ticks)
                ax2.set_yticklabels(pct_labels)
                ax2.yaxis.set_label_position("right")
                ax2.set_ylabel("Cumulative Probability (%)")

                ax.set_xlabel(
                    {
                        "raw": "Observed Value",
                        "avg": "vs Avg (%)",
                        "median": "vs Median (%)",
                    }[norm_mode]
                )
                ax.set_ylabel("Normal Probability")

                if norm_fallback:
                    ax.text(
                        0.02,
                        0.02,
                        "注意: 部分組別基準值為 0 或無效，已退回原始數值顯示",
                        transform=ax.transAxes,
                        ha="left",
                        va="bottom",
                        fontsize=8,
                        color="red",
                    )

                if drawn_any:
                    ax.legend(
                        loc="lower center",
                        bbox_to_anchor=(0.5, 1.02),
                        ncol=ncol,
                        fontsize=fsize,
                        frameon=False,
                    )

                ax.grid(True, which="both", linestyle="--", alpha=0.5)
                fig.tight_layout()
                try:
                    apply_figure_style(
                        fig,
                        [ax],
                        chart_style["style"],
                        kind="prob",
                        twin_axes=[ax2],
                    )
                except Exception:
                    pass
                canvas.draw()

            redraw()

        cols_to_plot = []
        if "x_plot" in df_merged.columns:
            cols_to_plot.append("x_plot")
        if "y_plot" in df_merged.columns:
            cols_to_plot.append("y_plot")

        for col in cols_to_plot:
            src_name = x_src_name if col == "x_plot" else y_src_name
            create_prob_window(col, src_name)
