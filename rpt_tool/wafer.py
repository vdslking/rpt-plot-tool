# -*- coding: utf-8 -*-
from __future__ import annotations

import os
import numpy as np
import pandas as pd
import tkinter as tk
from tkinter import filedialog, ttk, messagebox
import matplotlib.pyplot as plt
from matplotlib.figure import Figure
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)
import matplotlib.patches as patches
from .clipboard import copy_fig_to_clipboard_windows
from .chart_settings import (
    apply_figure_style,
    default_style,
    open_chart_settings,
)


class WaferMixin:
    def plot_wafer_map(self):
        ps = self.plot_state
        if ps.df_merged is None or ps.df_merged.empty:
            messagebox.showwarning("警告", "請先載入資料並繪製主圖後，再開啟 Wafer Map。")
            return

        required_cols = ["SHOT_X", "SHOT_Y", "X_step", "Y_step", "offset_X", "offset_Y"]
        missing_cols = [c for c in required_cols if c not in ps.df_merged.columns]
        if missing_cols:
            ans = messagebox.askyesno(
                "缺少座標資訊",
                f"目前資料缺少座標欄位: {', '.join(missing_cols)}\n是否現在載入 MAP CSV 檔案？",
            )
            if not ans:
                return
            map_path = filedialog.askopenfilename(
                title="選擇 MAP CSV 檔案",
                filetypes=[("CSV files", "*.csv"), ("All files", "*.*")],
            )
            if not map_path:
                return
            try:
                map_df = pd.read_csv(map_path)
                self.import_map_dataframe(map_df)
                self.plot_from_entries()
                ps = self.plot_state
            except Exception as e:
                messagebox.showerror("錯誤", f"載入 MAP 檔案失敗：{e}")
                return

        still_missing = [c for c in required_cols if c not in ps.df_merged.columns]
        if still_missing:
            messagebox.showerror("錯誤", f"載入後仍缺少必要欄位：{', '.join(still_missing)}")
            return

        df_merged = ps.df_merged.copy()
        hue_col = ps.hue_col
        hue_order = ps.hue_order or list(dict.fromkeys(df_merged[hue_col].dropna().tolist()))

        try:
            src_str = df_merged["xy_src"].dropna().iloc[0]
            x_src_name, y_src_name = [s.strip() for s in src_str.split(",")]
        except Exception:
            x_src_name, y_src_name = "X", "Y"

        def create_wafer_map_window(plot_col, src_name):
            win = tk.Toplevel(self.root)
            win.title(f"Wafer Map - {src_name}")
            win.geometry("1100x800")

            top_ctrl = tk.Frame(win)
            top_ctrl.pack(fill=tk.X, padx=8, pady=4)

            unique_groups = [g for g in hue_order if g in df_merged[hue_col].values]
            n_groups = max(1, len(unique_groups))
            default_cols = min(3, n_groups)
            default_rows = int(np.ceil(n_groups / default_cols))

            tk.Label(top_ctrl, text="Rows:").pack(side=tk.LEFT, padx=(4, 2))
            rows_var = tk.StringVar(value=str(default_rows))
            tk.Entry(top_ctrl, textvariable=rows_var, width=4).pack(side=tk.LEFT, padx=2)

            tk.Label(top_ctrl, text="Cols:").pack(side=tk.LEFT, padx=(8, 2))
            cols_var = tk.StringVar(value=str(default_cols))
            tk.Entry(top_ctrl, textvariable=cols_var, width=4).pack(side=tk.LEFT, padx=2)

            tk.Label(top_ctrl, text="擴散權重(Power):").pack(side=tk.LEFT, padx=(8, 2))
            power_var = tk.StringVar(value="2.0")
            tk.Entry(top_ctrl, textvariable=power_var, width=5).pack(side=tk.LEFT, padx=2)

            tk.Label(top_ctrl, text="字體大小:").pack(side=tk.LEFT, padx=(8, 2))
            fs_var = tk.StringVar(value="7")
            tk.Entry(top_ctrl, textvariable=fs_var, width=4).pack(side=tk.LEFT, padx=2)

            tk.Label(top_ctrl, text="小數點位數:").pack(side=tk.LEFT, padx=(8, 2))
            dec_var = tk.StringVar(value="2")
            tk.Entry(top_ctrl, textvariable=dec_var, width=4).pack(side=tk.LEFT, padx=2)

            uni_cbar_var = tk.BooleanVar(value=True)
            tk.Checkbutton(top_ctrl, text="統一 cbar", variable=uni_cbar_var).pack(side=tk.LEFT, padx=8)

            grp_frame = tk.LabelFrame(win, text="選擇顯示群組")
            grp_frame.pack(fill=tk.X, padx=8, pady=2)
            grp_vars = {}
            for g in unique_groups:
                v = tk.BooleanVar(value=True)
                grp_vars[g] = v
                tk.Checkbutton(grp_frame, text=str(g), variable=v).pack(side=tk.LEFT, padx=4)

            paned = ttk.PanedWindow(win, orient=tk.VERTICAL)
            paned.pack(fill=tk.BOTH, expand=True, padx=8, pady=4)

            plot_frame = tk.Frame(paned)
            paned.add(plot_frame, weight=4)

            fig = Figure(figsize=(10, 6), dpi=100)
            canvas = FigureCanvasTkAgg(fig, master=plot_frame)
            canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True)
            toolbar = NavigationToolbar2Tk(canvas, plot_frame)
            toolbar.update()

            bottom_frame = tk.LabelFrame(paned, text="統計預覽表")
            paned.add(bottom_frame, weight=1)

            stats_text_widget = tk.Text(bottom_frame, height=6, font=("Consolas", 9))
            stats_text_widget.pack(side=tk.LEFT, fill=tk.BOTH, expand=True, padx=4, pady=4)

            current_summary_df = [pd.DataFrame()]

            def copy_stats_only():
                if not current_summary_df[0].empty:
                    self.root.clipboard_clear()
                    self.root.clipboard_append(current_summary_df[0].to_csv(sep="\t", index=False, header=False))

            def copy_full_table():
                if not current_summary_df[0].empty:
                    self.root.clipboard_clear()
                    self.root.clipboard_append(current_summary_df[0].to_csv(sep="\t", index=False))

            def export_csv():
                if current_summary_df[0].empty:
                    return
                p = filedialog.asksaveasfilename(defaultextension=".csv", filetypes=[("CSV", "*.csv")])
                if p:
                    current_summary_df[0].to_csv(p, index=False, encoding="utf-8-sig")

            def save_fig():
                p = filedialog.asksaveasfilename(defaultextension=".png", filetypes=[("PNG", "*.png")])
                if p:
                    fig.savefig(p, dpi=200, bbox_inches="tight")

            def copy_fig():
                copy_fig_to_clipboard_windows(fig)

            btn_col = tk.Frame(bottom_frame)
            btn_col.pack(side=tk.RIGHT, fill=tk.Y, padx=4, pady=4)
            tk.Button(btn_col, text="複製僅數據", command=copy_stats_only).pack(fill=tk.X, pady=1)
            tk.Button(btn_col, text="複製完整表格", command=copy_full_table).pack(fill=tk.X, pady=1)
            tk.Button(btn_col, text="匯出統計 CSV", command=export_csv).pack(fill=tk.X, pady=1)

            def update_plot():
                fig.clear()
                selected_groups = [g for g in unique_groups if grp_vars[g].get()]
                if not selected_groups:
                    canvas.draw_idle()
                    return

                try:
                    nrows = max(1, int(rows_var.get()))
                except Exception:
                    nrows = default_rows
                try:
                    ncols = max(1, int(cols_var.get()))
                except Exception:
                    ncols = default_cols
                try:
                    power = float(power_var.get())
                except Exception:
                    power = 2.0
                try:
                    fs = float(fs_var.get())
                except Exception:
                    fs = 7.0
                try:
                    dec = max(0, int(dec_var.get()))
                except Exception:
                    dec = 2

                sub_all = df_merged[df_merged[hue_col].isin(selected_groups)].copy()
                sub_all[plot_col] = pd.to_numeric(sub_all[plot_col], errors="coerce")
                sub_all = sub_all.dropna(subset=[plot_col, "SHOT_X", "SHOT_Y"])

                if sub_all.empty:
                    canvas.draw_idle()
                    return

                vmin_global = float(sub_all[plot_col].min())
                vmax_global = float(sub_all[plot_col].max())

                wafer_radius = 150.0
                gx, gy = np.mgrid[-150:150:200j, -150:150:200j]
                mask_outside = (gx**2 + gy**2) > (wafer_radius**2)

                stat_rows = []
                axes = fig.subplots(nrows, ncols, squeeze=False)
                last_cf = None

                for idx, g in enumerate(selected_groups):
                    if idx >= nrows * ncols:
                        break
                    r_idx, c_idx = divmod(idx, ncols)
                    ax = axes[r_idx][c_idx]
                    gdf = sub_all[sub_all[hue_col] == g]
                    if gdf.empty:
                        ax.set_visible(False)
                        continue

                    agg = (
                        gdf.groupby(["SHOT_X", "SHOT_Y"], as_index=False)
                        .agg(
                            val=(plot_col, "median"),
                            x_step=("X_step", "first"),
                            y_step=("Y_step", "first"),
                            ox=("offset_X", "first"),
                            oy=("offset_Y", "first"),
                        )
                    )
                    xs = agg["SHOT_X"].to_numpy(dtype=float) * agg["x_step"].to_numpy(dtype=float) + agg["ox"].to_numpy(dtype=float)
                    ys = agg["SHOT_Y"].to_numpy(dtype=float) * agg["y_step"].to_numpy(dtype=float) + agg["oy"].to_numpy(dtype=float)
                    vals = agg["val"].to_numpy(dtype=float)

                    if len(vals) > 0:
                        dx = gx[:, :, None] - xs[None, None, :]
                        dy = gy[:, :, None] - ys[None, None, :]
                        dist = np.hypot(dx, dy)
                        dist = np.where(dist < 1e-6, 1e-6, dist)
                        weights = 1.0 / (dist**power)
                        gz = np.sum(weights * vals[None, None, :], axis=2) / np.sum(weights, axis=2)
                        gz = np.ma.array(gz, mask=mask_outside)

                        vmin = vmin_global if uni_cbar_var.get() else float(np.nanmin(vals))
                        vmax = vmax_global if uni_cbar_var.get() else float(np.nanmax(vals))
                        if np.isclose(vmin, vmax):
                            vmin -= 0.5
                            vmax += 0.5
                        levels = np.linspace(vmin, vmax, 30)
                        cf = ax.contourf(gx, gy, gz, levels=levels, cmap="jet", alpha=0.85, extend="both")
                        last_cf = cf
                        if not uni_cbar_var.get():
                            fig.colorbar(cf, ax=ax, fraction=0.046, pad=0.04)

                        for x_c, y_c, v_c, w_s, h_s in zip(xs, ys, vals, agg["x_step"], agg["y_step"]):
                            rect = patches.Rectangle(
                                (x_c - w_s / 2.0, y_c - h_s / 2.0),
                                w_s,
                                h_s,
                                linewidth=0.5,
                                edgecolor="black",
                                facecolor="none",
                            )
                            ax.add_patch(rect)
                            ax.text(
                                x_c,
                                y_c,
                                f"{v_c:.{dec}f}",
                                ha="center",
                                va="center",
                                fontsize=fs,
                                color="black",
                            )

                        stat_rows.append(
                            {
                                "Group": str(g),
                                "Count": int(len(vals)),
                                "Mean": float(np.nanmean(vals)),
                                "Std": float(np.nanstd(vals)),
                                "Median": float(np.nanmedian(vals)),
                                "Min": float(np.nanmin(vals)),
                                "Max": float(np.nanmax(vals)),
                            }
                        )

                    circle = patches.Circle((0, 0), wafer_radius, edgecolor="black", facecolor="none", linewidth=1.5)
                    ax.add_patch(circle)
                    notch = patches.Circle((0, -wafer_radius), 4.0, edgecolor="black", facecolor="white", linewidth=1.2)
                    ax.add_patch(notch)
                    ax.set_xlim(-160, 160)
                    ax.set_ylim(-160, 160)
                    ax.set_aspect("equal")
                    ax.set_title(str(g), fontsize=10, fontweight="bold")
                    ax.axis("off")

                for idx in range(len(selected_groups), nrows * ncols):
                    r_idx, c_idx = divmod(idx, ncols)
                    axes[r_idx][c_idx].set_visible(False)

                if uni_cbar_var.get() and last_cf is not None:
                    fig.colorbar(last_cf, ax=axes.ravel().tolist(), shrink=0.8, pad=0.02)

                fig.suptitle(f"Wafer Map - {src_name}", fontsize=13, fontweight="bold")
                try:
                    apply_figure_style(
                        fig,
                        [a for a in axes.ravel().tolist() if a.get_visible()],
                        chart_style["style"],
                        kind="image",
                        title_axes=[],
                        label_axes=[],
                        suptitle=True,
                    )
                except Exception:
                    pass
                canvas.draw_idle()

                current_summary_df[0] = pd.DataFrame(stat_rows)
                stats_text_widget.delete("1.0", tk.END)
                if not current_summary_df[0].empty:
                    stats_text_widget.insert(tk.END, current_summary_df[0].to_string(index=False))

            tk.Button(top_ctrl, text="重繪", command=update_plot, bg="#e0f0ff").pack(side=tk.LEFT, padx=6)
            tk.Button(top_ctrl, text="儲存圖片", command=save_fig).pack(side=tk.LEFT, padx=4)
            tk.Button(top_ctrl, text="複製圖片", command=copy_fig).pack(side=tk.LEFT, padx=4)

            # 右鍵圖表設定：標題/格線/框線/範圍…（分頁式對話框；影像圖不適用 LOG/marker）
            chart_style = {"style": default_style("image")}

            def open_style_dialog():
                def applied(new_style):
                    chart_style["style"] = new_style
                    update_plot()

                open_chart_settings(win, "圖表設定", chart_style["style"], "image", applied)

            tk.Button(top_ctrl, text="圖表設定…", command=open_style_dialog).pack(side=tk.LEFT, padx=4)

            update_plot()

        cols_to_plot = [("x_plot", x_src_name)]
        if "y_plot" in df_merged.columns and df_merged["y_plot"].notna().any() and y_src_name != x_src_name:
            cols_to_plot.append(("y_plot", y_src_name))

        for col_key, src_name in cols_to_plot:
            create_wafer_map_window(col_key, src_name)

    def plot_radius_chart(self):
        ps = self.plot_state
        if ps.df_merged is None or ps.df_merged.empty:
            messagebox.showwarning("警告", "請先載入資料並繪製主圖後，再開啟 Radius 圖。")
            return

        required_cols = ["SHOT_X", "SHOT_Y", "X_step", "Y_step", "offset_X", "offset_Y"]
        missing_cols = [c for c in required_cols if c not in ps.df_merged.columns]
        if missing_cols:
            ans = messagebox.askyesno(
                "缺少座標資訊",
                f"目前資料缺少座標欄位: {', '.join(missing_cols)}\n是否現在載入 MAP CSV 檔案？",
            )
            if not ans:
                return
            map_path = filedialog.askopenfilename(
                title="選擇 MAP CSV 檔案",
                filetypes=[("CSV files", "*.csv"), ("All files", "*.*")],
            )
            if not map_path:
                return
            try:
                map_df = pd.read_csv(map_path)
                self.import_map_dataframe(map_df)
                self.plot_from_entries()
                ps = self.plot_state
            except Exception as e:
                messagebox.showerror("錯誤", f"載入 MAP 檔案失敗：{e}")
                return

        still_missing = [c for c in required_cols if c not in ps.df_merged.columns]
        if still_missing:
            messagebox.showerror("錯誤", f"載入後仍缺少必要欄位：{', '.join(still_missing)}")
            return

        data = ps.df_merged.copy()
        shot_x_centers = pd.to_numeric(data["SHOT_X"], errors="coerce") * pd.to_numeric(data["X_step"], errors="coerce") + pd.to_numeric(data["offset_X"], errors="coerce")
        shot_y_centers = pd.to_numeric(data["SHOT_Y"], errors="coerce") * pd.to_numeric(data["Y_step"], errors="coerce") + pd.to_numeric(data["offset_Y"], errors="coerce")
        data["radius"] = np.sqrt(shot_x_centers**2 + shot_y_centers**2)

        hue_col = ps.hue_col
        hue_order = ps.hue_order or list(dict.fromkeys(data[hue_col].dropna().tolist()))
        color_dict = ps.color_dict or {}

        try:
            src_str = data["xy_src"].dropna().iloc[0]
            x_src_name, y_src_name = [s.strip() for s in src_str.split(",")]
        except Exception:
            x_src_name, y_src_name = "X", "Y"

        def create_plot_window(plot_col, plt_src_name, plot_data, t_str):
            win = tk.Toplevel(self.root)
            win.title(f"Radius Trend - {plt_src_name}")
            win.geometry("750x650")

            ctrl = tk.Frame(win)
            ctrl.pack(fill=tk.X, padx=8, pady=4)

            init_log = bool(ps.log_x) if plot_col == "x_plot" else bool(ps.log_y)
            ylog_var = tk.BooleanVar(value=init_log)
            tk.Checkbutton(ctrl, text="Y軸 Log", variable=ylog_var).pack(side=tk.LEFT, padx=4)

            tk.Label(ctrl, text="Legend ncol:").pack(side=tk.LEFT, padx=(8, 2))
            ncol_var = tk.StringVar(value="4")
            tk.Entry(ctrl, textvariable=ncol_var, width=4).pack(side=tk.LEFT, padx=2)

            tk.Label(ctrl, text="字體大小:").pack(side=tk.LEFT, padx=(8, 2))
            fontsize_var = tk.StringVar(value="9")
            tk.Entry(ctrl, textvariable=fontsize_var, width=4).pack(side=tk.LEFT, padx=2)

            tk.Label(ctrl, text="標題間距:").pack(side=tk.LEFT, padx=(8, 2))
            pad_var = tk.StringVar(value="20")
            tk.Entry(ctrl, textvariable=pad_var, width=4).pack(side=tk.LEFT, padx=2)

            grp_frame = tk.LabelFrame(win, text="群組篩選")
            grp_frame.pack(fill=tk.X, padx=8, pady=2)
            unique_groups = [g for g in hue_order if g in plot_data[hue_col].values]
            grp_vars = {}
            for g in unique_groups:
                v = tk.BooleanVar(value=True)
                grp_vars[g] = v
                tk.Checkbutton(grp_frame, text=str(g), variable=v).pack(side=tk.LEFT, padx=4)

            fig = Figure(figsize=(7, 5), dpi=100)
            canvas = FigureCanvasTkAgg(fig, master=win)
            canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True, padx=8, pady=4)
            toolbar = NavigationToolbar2Tk(canvas, win)
            toolbar.update()

            def prep_y(arr, use_log):
                y_arr = pd.to_numeric(arr, errors="coerce").to_numpy(dtype=float)
                if use_log:
                    y_arr = np.abs(y_arr)
                    y_arr[y_arr <= 0] = np.nan
                return y_arr

            def update_plot():
                fig.clear()
                ax = fig.add_subplot(111)
                use_log = ylog_var.get()
                if chart_style["style"].log_y is not None:
                    use_log = bool(chart_style["style"].log_y)
                try:
                    ncol = max(1, int(ncol_var.get()))
                except Exception:
                    ncol = 4
                try:
                    fs = float(fontsize_var.get())
                except Exception:
                    fs = 9.0
                try:
                    pad = float(pad_var.get())
                except Exception:
                    pad = 20.0

                for g in unique_groups:
                    if not grp_vars[g].get():
                        continue
                    sub = plot_data[plot_data[hue_col] == g].copy()
                    sub["y_val"] = prep_y(sub[plot_col], use_log)
                    sub = sub.dropna(subset=["radius", "y_val"]).sort_values("radius")
                    if sub.empty:
                        continue
                    c = color_dict.get(g, None)
                    ax.scatter(sub["radius"], sub["y_val"], label=str(g), color=c, s=18, alpha=0.65)
                    med_by_r = sub.groupby("radius", as_index=False)["y_val"].median().sort_values("radius")
                    if len(med_by_r) >= 3:
                        smooth = med_by_r["y_val"].rolling(3, min_periods=1, center=True).mean().rolling(3, min_periods=1, center=True).mean()
                        ax.plot(med_by_r["radius"], smooth, color=c, linewidth=1.8)
                    elif len(med_by_r) >= 2:
                        ax.plot(med_by_r["radius"], med_by_r["y_val"], color=c, linewidth=1.5)

                if t_str and str(t_str).strip() and str(t_str).lower() != "nan":
                    parts = [p.strip() for p in str(t_str).split(",")]
                    for p_idx, p_val in enumerate(parts[:3]):
                        try:
                            fv = float(p_val)
                            if use_log:
                                fv = abs(fv)
                            ls = "-" if p_idx == 1 else "--"
                            ax.axhline(fv, color="red", linestyle=ls, linewidth=1.2, alpha=0.8)
                        except Exception:
                            pass

                if use_log:
                    ax.set_yscale("log")
                ax.set_xlabel("Radius (mm)", fontsize=10, fontweight="bold")
                ax.set_ylabel(plt_src_name, fontsize=10, fontweight="bold")
                ax.set_title(f"{plt_src_name} vs. Radius", fontsize=12, fontweight="bold", pad=pad)
                ax.grid(True, linestyle="--", alpha=0.5)
                handles, labels = ax.get_legend_handles_labels()
                if handles:
                    ax.legend(loc="lower center", bbox_to_anchor=(0.5, 1.01), ncol=ncol, fontsize=fs, frameon=False)
                fig.tight_layout()
                try:
                    apply_figure_style(
                        fig, [ax], chart_style["style"], kind="radius"
                    )
                except Exception:
                    pass
                canvas.draw_idle()

            tk.Button(ctrl, text="套用並重繪", command=update_plot, bg="#e0f0ff").pack(side=tk.LEFT, padx=6)
            tk.Button(
                ctrl,
                text="複製到剪貼簿",
                command=lambda: copy_fig_to_clipboard_windows(fig),
            ).pack(side=tk.LEFT, padx=4)

            # 右鍵圖表設定：標題/軸/LOG/格線/框線/範圍…（分頁式對話框）
            chart_style = {"style": default_style("radius")}

            def open_style_dialog():
                def applied(new_style):
                    chart_style["style"] = new_style
                    update_plot()

                open_chart_settings(win, "圖表設定", chart_style["style"], "radius", applied)

            tk.Button(ctrl, text="圖表設定…", command=open_style_dialog).pack(side=tk.LEFT, padx=4)

            update_plot()

        tx = self.target_x_var.get() if hasattr(self, "target_x_var") else ""
        ty = self.target_y_var.get() if hasattr(self, "target_y_var") else ""
        create_plot_window("x_plot", x_src_name, data, tx)
        if "y_plot" in data.columns and data["y_plot"].notna().any() and y_src_name != x_src_name:
            create_plot_window("y_plot", y_src_name, data, ty)
