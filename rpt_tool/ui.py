# -*- coding: utf-8 -*-
from __future__ import annotations

import os
from typing import Any, Dict, List, Optional, Tuple

import tkinter as tk
from tkinter import filedialog, ttk, messagebox, colorchooser
from tkinterdnd2 import DND_FILES, TkinterDnD

import matplotlib.pyplot as plt
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)

from .clipboard import copy_fig_to_clipboard_windows
from .constants import DEFAULT_COLORS
from .utils import fmt, safe_filename


class UIMixin:
    def _init_vars(self):
        setting_titles = self.settings_df["title"].astype(str).tolist() if "title" in self.settings_df.columns else []
        self.selected_title = tk.StringVar(value=setting_titles[0] if setting_titles else "")
        self.plot_type_var = tk.StringVar(value="scatter")

        exclude_cols = {"Lot", "Wafer", "Site", "GroupName", "corr_lot", "lot_wafer"}
        self.all_param_cols = [c for c in self.df_output.columns if c not in exclude_cols]
        self.param_var = tk.StringVar(value=self.all_param_cols[0] if self.all_param_cols else "")

        self.k_var = tk.DoubleVar(value=5.0)
        self.scatter_s_var = tk.DoubleVar(value=60.0)
        self.reg_var = tk.BooleanVar(value=False)
        self.show_median_var = tk.BooleanVar(value=False)
        # Box 圖是否繪製 fliers（outlier 點）；資料量大時可關閉加速
        self.show_fliers_var = tk.BooleanVar(value=True)
        # Radius 分組設定
        self.by_radius_var = tk.BooleanVar(value=False)
        # 使用 StringVar，讓使用者輸入到一半時不會因為空字串發生 TclError
        self.radius_limit_var = tk.StringVar(value="100")

        self.legend_item_width_var = tk.DoubleVar(value=110.0)
        self.legend_y_var = tk.DoubleVar(value=1.15)
        self.legend_ncol_var = tk.IntVar(value=0)  # 0 = 自動
        self.legend_loc_var = tk.StringVar(value="upper center")
        self.title_size_var = tk.IntVar(value=22)
        self.label_size_var = tk.IntVar(value=16)
        self.tick_size_var = tk.IntVar(value=12)
        self.legend_size_var = tk.IntVar(value=10)

        self.x_min_var = tk.StringVar()
        self.x_max_var = tk.StringVar()
        self.y_min_var = tk.StringVar()
        self.y_max_var = tk.StringVar()

        # 暫時刪除（框選 + Del）模式開關
        self.delete_mode_var = tk.BooleanVar(value=False)

        # scatter marker 框線開關
        self.marker_edge_var = tk.BooleanVar(value=True)
        # IQR filter 開關（scatter）
        self.iqr_enabled_var = tk.BooleanVar(value=True)
        # target 點顏色
        self.target_color_var = tk.StringVar(value="lime")
        # corner 框樣式：每框可分開調整顏色與粗細
        self.corner_box_colors = [
            tk.StringVar(value=c) for c in ("red", "gray", "gray")
        ]
        self.corner_box_widths = [
            tk.DoubleVar(value=2.0) for _ in self.corner_box_colors
        ]

        # Reference group（分組呈現 + X/Y 軸減 reference median）
        self.ref_group_enabled_var = tk.BooleanVar(value=False)
        self.ref_x_enabled_var = tk.BooleanVar(value=False)
        self.ref_y_enabled_var = tk.BooleanVar(value=False)
        self.ref_x_group_var = tk.StringVar()
        self.ref_y_group_var = tk.StringVar()

        self._prev_state = {"title": None, "param": None, "plot_type": None}

    def _build_ui(self):
        self.root.title("RPT 互動繪圖工具 By Wilson（20261015）")

        # 下方統計資料區：先 pack，固定高度 220px；
        # 視窗縮小時優先壓縮上方區域，統計資料永遠保留這個高度。
        bottom_frame = tk.Frame(self.root, height=220)
        bottom_frame.pack(side=tk.BOTTOM, fill=tk.X)
        bottom_frame.pack_propagate(False)

        top_frame = tk.Frame(self.root)
        top_frame.pack(side=tk.TOP, fill=tk.BOTH, expand=True)
        self.root.minsize(900, 500)

        # 左側控制欄改用 Canvas + Scrollbar，內容過多時可滾動
        control_scroll_wrapper = tk.Frame(top_frame)
        control_scroll_wrapper.pack(side=tk.LEFT, fill=tk.Y, padx=(0, 0), pady=0)

        control_canvas = tk.Canvas(control_scroll_wrapper, highlightthickness=0, width=370)
        control_scrollbar = ttk.Scrollbar(control_scroll_wrapper, orient="vertical", command=control_canvas.yview)
        control_canvas.pack(side=tk.LEFT, fill=tk.Y)
        control_scrollbar.pack(side=tk.LEFT, fill=tk.Y)

        control_frame = tk.Frame(control_canvas)
        control_window = control_canvas.create_window((0, 0), window=control_frame, anchor="nw")

        def _on_control_configure(event):
            control_canvas.configure(scrollregion=control_canvas.bbox("all"))

        control_frame.bind("<Configure>", _on_control_configure)

        def _on_canvas_configure(event):
            # 讓控制欄內容跟著 Canvas 寬度
            control_canvas.itemconfigure(control_window, width=event.width)

        control_canvas.bind("<Configure>", _on_canvas_configure)
        control_canvas.configure(yscrollcommand=control_scrollbar.set)

        # 滑鼠滾輪滾動（Windows/Mac 用 MouseWheel，Linux 用 Button-4/5）；
        # 用 bind_all，只要滑鼠在控制欄範圍內（含子元件）都能滾動。
        def _on_mousewheel(event):
            delta = -1 if getattr(event, "num", None) == 4 or getattr(event, "delta", 0) > 0 else 1
            control_canvas.yview_scroll(delta, "units")
            return "break"

        def _bind_wheel():
            for seq in ("<MouseWheel>", "<Button-4>", "<Button-5>"):
                control_canvas.bind_all(seq, _on_mousewheel, add="+")

        def _unbind_wheel():
            for seq in ("<MouseWheel>", "<Button-4>", "<Button-5>"):
                control_canvas.unbind_all(seq)

        control_frame.bind("<Enter>", lambda e: _bind_wheel())
        control_frame.bind("<Leave>", lambda e: _unbind_wheel())

        plot_frame = tk.Frame(top_frame)
        # 固定大小：圖表是 figsize=(8.9, 6) 固定長寬（報告用），不隨視窗縮放
        plot_frame.pack(side=tk.LEFT, fill=tk.BOTH, expand=False)

        tk.Label(control_frame, text="選擇 Plot Setting for scatter plot").pack(anchor="w")
        setting_titles = self.settings_df["title"].astype(str).tolist() if "title" in self.settings_df.columns else []
        self.title_combo = ttk.Combobox(control_frame, textvariable=self.selected_title,
                                        values=setting_titles, state="readonly", width=40)
        self.title_combo.pack(anchor="w", pady=2)
        self.title_combo.bind("<<ComboboxSelected>>", lambda e: self.request_draw())

        tk.Label(control_frame, text="Parameter (Y) for Boxtrend").pack(anchor="w", pady=(10, 0))
        self.param_combo = ttk.Combobox(control_frame, textvariable=self.param_var,
                                        values=self.all_param_cols, state="normal", width=30)
        self.param_combo.pack(anchor="w", pady=2)

        def on_keyrelease(event):
            txt = self.param_combo.get().lower()
            filtered = self.all_param_cols if not txt else [c for c in self.all_param_cols if c.lower().startswith(txt)]
            self.param_combo["values"] = filtered
            if filtered:
                self.param_combo.event_generate("<Down>")
                self.param_combo.after_idle(lambda: self.param_combo.focus_set())

        self.param_combo.bind("<KeyRelease>", on_keyrelease)
        self.param_combo.bind("<<ComboboxSelected>>", lambda e: self.request_draw())

        top_btn_frame = tk.Frame(control_frame)
        top_btn_frame.pack(anchor="w", pady=(10, 5), fill=tk.X)

        left_btn_col = tk.Frame(top_btn_frame)
        left_btn_col.pack(side=tk.LEFT)

        self.btn_redraw = tk.Button(left_btn_col, text="重新繪圖", width=15, command=self.draw_plot)
        self.btn_redraw.pack(anchor="w", pady=(0, 5))

        self.btn_save = tk.Button(left_btn_col, text="儲存圖片", width=15, command=self.save_figure)
        self.btn_save.pack(anchor="w")

        # 右側：繪圖按鈕區（改用 grid，排成 2x3，包含 NDE plot 與 Thru-Vcc plot）
        right_btn_grid = tk.Frame(top_btn_frame)
        right_btn_grid.pack(side=tk.LEFT, padx=(10, 0), fill=tk.X, expand=True)

        self.btn_kchart = tk.Button(
            right_btn_grid, text="繪製\nK chart", width=12, bg="#FFE4E1",
            font=("Arial", 8, "bold"), command=self.plot_k_chart
        )
        self.btn_wl = tk.Button(
            right_btn_grid, text="繪製\nW/L Trend", width=12, bg="#E0FFFF",
            font=("Arial", 8, "bold"), command=self.plot_wl_trend_chart
        )
        self.btn_well_iso = tk.Button(
            right_btn_grid, text="繪製\nWell Isolation", width=12, bg="#F0FFF0",
            font=("Arial", 8, "bold"), command=self.open_well_isolation_window
        )
        self.btn_nde = tk.Button(
            right_btn_grid, text="繪製\nNDE plot", width=12, bg="#FFFACD",
            font=("Arial", 8, "bold"), command=self.open_nde_plot_window
        )
        # 新增：Thru-Vcc plot 按鈕
        self.btn_thru_vcc = tk.Button(
            right_btn_grid, text="繪製\nThru-Vcc", width=12, bg="#E6E6FA",
            font=("Arial", 8, "bold"), command=self.open_thru_vcc_window
        )
        self.btn_mm = tk.Button(
            right_btn_grid,
            text="繪製\nMM plot",
            width=12,
            bg="#E6F2FF",
            font=("Arial", 8, "bold"),
            command=self.open_mm_plot_window,
        )
        self.btn_cap = tk.Button(
            right_btn_grid,
            text="繪製\nCAP 分析",
            width=12,
            bg="#FFF0D9",
            font=("Arial", 8, "bold"),
            command=self.open_cap_analysis_window,
        )

        # 2x3 grid 排版
        self.btn_kchart.grid(row=0, column=0, padx=6, pady=3, sticky="ew")
        self.btn_wl.grid(row=0, column=1, padx=6, pady=3, sticky="ew")
        self.btn_well_iso.grid(row=0, column=2, padx=6, pady=3, sticky="ew")
        self.btn_nde.grid(row=1, column=0, padx=6, pady=3, sticky="ew")
        self.btn_thru_vcc.grid(row=1, column=1, padx=6, pady=3, sticky="ew")
        self.btn_mm.grid(
            row=1,
            column=2,
            padx=6,
            pady=3,
            sticky="ew",
        )
        self.btn_cap.grid(
            row=2,
            column=0,
            padx=6,
            pady=3,
            sticky="ew",
        )

        for column in range(3):
            right_btn_grid.grid_columnconfigure(
                column,
                weight=1,
            )

        reload_row = tk.Frame(control_frame)
        reload_row.pack(anchor="w", padx=5, pady=(5, 5), fill=tk.X)

        rpt_reload_btn = ttk.Button(reload_row, text="重新載入 RPT", command=self.reload_rpt)
        rpt_reload_btn.pack(side=tk.LEFT, padx=(0, 1))

        settings_reload_btn = ttk.Button(reload_row, text="重新載入設定檔", command=self.reload_settings)
        settings_reload_btn.pack(side=tk.LEFT, padx=(0, 1))

        # ====== 新增：導出現有 data 按鈕 ======
        export_data_btn = ttk.Button(reload_row, text="導出現有 data", command=self.export_current_data)
        export_data_btn.pack(side=tk.LEFT, padx=(0, 1))

        # ====== 新增：輸出 Summary 按鈕 ======
        export_summary_btn = ttk.Button(reload_row, text="輸出 Summary", command=self.export_summary_ppt)
        export_summary_btn.pack(side=tk.LEFT)
        # =======================================

        ref_btn_row = tk.Frame(control_frame)
        ref_btn_row.pack(anchor="w", padx=5, pady=(0, 5), fill=tk.X)

        ttk.Button(
            ref_btn_row, text="Reference Group",
            command=self.open_reference_group_window,
        ).pack(side=tk.LEFT)
        self.ref_summary_label = tk.Label(ref_btn_row, text="尚未設定", fg="gray")
        self.ref_summary_label.pack(side=tk.LEFT, padx=(8, 0))

        # ====== Reference group 呈現 / X、Y 軸減 median 控制 ======
        ref_frame = tk.LabelFrame(control_frame, text="Reference Group", padx=5, pady=5)
        ref_frame.pack(anchor="w", pady=(5, 0), fill=tk.X)

        tk.Checkbutton(
            ref_frame,
            text="以 reference group 分組呈現",
            variable=self.ref_group_enabled_var,
            command=self.request_draw,
        ).pack(anchor="w")

        def on_ref_axis_toggle():
            self.ref_x_combo.config(
                state="readonly" if self.ref_x_enabled_var.get() else "disabled")
            self.ref_y_combo.config(
                state="readonly" if self.ref_y_enabled_var.get() else "disabled")
            self.request_draw()

        ref_x_row = tk.Frame(ref_frame)
        ref_x_row.pack(anchor="w", fill=tk.X)
        tk.Checkbutton(
            ref_x_row, text="X 軸減 median",
            variable=self.ref_x_enabled_var, command=on_ref_axis_toggle,
        ).pack(side=tk.LEFT)
        self.ref_x_combo = ttk.Combobox(
            ref_x_row, textvariable=self.ref_x_group_var,
            values=[], state="disabled", width=18)
        self.ref_x_combo.pack(side=tk.LEFT, padx=(6, 0))
        self.ref_x_combo.bind("<<ComboboxSelected>>", lambda e: self.request_draw())

        ref_y_row = tk.Frame(ref_frame)
        ref_y_row.pack(anchor="w", fill=tk.X)
        tk.Checkbutton(
            ref_y_row, text="Y 軸減 median",
            variable=self.ref_y_enabled_var, command=on_ref_axis_toggle,
        ).pack(side=tk.LEFT)
        self.ref_y_combo = ttk.Combobox(
            ref_y_row, textvariable=self.ref_y_group_var,
            values=[], state="disabled", width=18)
        self.ref_y_combo.pack(side=tk.LEFT, padx=(6, 0))
        self.ref_y_combo.bind("<<ComboboxSelected>>", lambda e: self.request_draw())
        # ===========================================================

        tk.Label(control_frame, text="Plot Type:").pack(anchor="w", pady=(10, 0))
        rbf = tk.Frame(control_frame)
        rbf.pack(anchor="w")
        tk.Radiobutton(rbf, text="Scatter", variable=self.plot_type_var,
                       value="scatter", command=self.request_draw).pack(side="left")
        tk.Radiobutton(rbf, text="Box", variable=self.plot_type_var,
                       value="box", command=self.request_draw).pack(side="left")

        # --- 修改區塊：用一個 Frame 把兩個 checkbutton 裝起來讓它們並排 ---
        reg_frame = tk.Frame(control_frame)
        reg_frame.pack(anchor="w", pady=(10, 0))

        tk.Checkbutton(reg_frame, text="畫 regression line",
                       variable=self.reg_var, command=self.request_draw).pack(side="left")

        # 新增的「不顯示公式」Checkbutton
        tk.Checkbutton(reg_frame, text="不顯示公式",
                       variable=self.hide_formula_var, command=self.request_draw).pack(side="left", padx=(10, 0))
        # ---------------------------------------------------------------

        # Median / Radius 控制列
        median_radius_frame = tk.Frame(control_frame)
        median_radius_frame.pack(anchor="w", pady=(5, 0), fill=tk.X)

        tk.Checkbutton(
            median_radius_frame,
            text="顯示 median",
            variable=self.show_median_var,
            command=self.request_draw
        ).pack(side=tk.LEFT)

        tk.Checkbutton(
            median_radius_frame,
            text="顯示 fliers",
            variable=self.show_fliers_var,
            command=self.request_draw
        ).pack(side=tk.LEFT, padx=(12, 3))

        def on_radius_toggle():
            """勾選時啟用半徑輸入框，取消勾選時停用。"""
            if self.by_radius_var.get():
                self.radius_entry.config(state="normal")
            else:
                self.radius_entry.config(state="disabled")
            self.request_draw()

        tk.Checkbutton(
            median_radius_frame,
            text="By radius",
            variable=self.by_radius_var,
            command=on_radius_toggle
        ).pack(side=tk.LEFT, padx=(12, 3))

        tk.Label(
            median_radius_frame,
            text="Radius:"
        ).pack(side=tk.LEFT)

        self.radius_entry = tk.Entry(
            median_radius_frame,
            textvariable=self.radius_limit_var,
            width=7,
            state="disabled"
        )
        self.radius_entry.pack(side=tk.LEFT, padx=(3, 2))

        tk.Label(
            median_radius_frame,
            text="mm"
        ).pack(side=tk.LEFT)

        self.radius_entry.bind("<Return>", lambda e: self.request_draw())
        self.radius_entry.bind("<FocusOut>", lambda e: self.request_draw())

        legend_frame = tk.LabelFrame(control_frame, text="Legend 設定", padx=5, pady=5)
        legend_frame.pack(anchor="w", pady=(5, 0), fill=tk.X)
        tk.Label(legend_frame, text="item width(px):").grid(row=0, column=0, sticky="w")
        legend_item_width_entry = tk.Entry(legend_frame, textvariable=self.legend_item_width_var, width=6)
        legend_item_width_entry.grid(row=0, column=1, padx=2)

        tk.Label(legend_frame, text="bbox_y:").grid(row=1, column=0, sticky="w")
        legend_y_entry = tk.Entry(legend_frame, textvariable=self.legend_y_var, width=6)
        legend_y_entry.grid(row=1, column=1, padx=2)

        ttk.Label(legend_frame, text="legend size").grid(row=2, column=0, padx=3, pady=2, sticky="w")
        tk.Spinbox(legend_frame, from_=6, to=60, width=4, textvariable=self.legend_size_var,
                   command=self.request_draw).grid(row=2, column=1)

        for w in (legend_item_width_entry, legend_y_entry):
            w.bind("<Return>", lambda e: self.request_draw())
            w.bind("<FocusOut>", lambda e: self.request_draw())

        iqr_row = tk.Frame(control_frame)
        iqr_row.pack(anchor="w", pady=(10, 0))
        tk.Label(iqr_row, text="IQR k 值").pack(side=tk.LEFT)
        tk.Checkbutton(
            iqr_row,
            text="啟用 IQR filter",
            variable=self.iqr_enabled_var,
            command=self.request_draw,
        ).pack(side=tk.LEFT, padx=(10, 0))
        self.k_scale = tk.Scale(control_frame, from_=1, to=500.0, orient=tk.HORIZONTAL,
                                resolution=0.1, variable=self.k_var, length=300,
                                command=lambda v: self.request_draw())
        self.k_scale.pack(anchor="w")

        tk.Label(control_frame, text="Scatter size (s)").pack(anchor="w", pady=(10, 0))
        self.scatter_s_scale = tk.Scale(control_frame, from_=50, to=200, orient=tk.HORIZONTAL,
                                        resolution=5, variable=self.scatter_s_var, length=200,
                                        command=lambda v: self.request_draw())
        self.scatter_s_scale.pack(anchor="w")

        tk.Checkbutton(
            control_frame,
            text="顯示 marker 框線",
            variable=self.marker_edge_var,
            command=self.request_draw,
        ).pack(anchor="w")

        # ====== 新增：暫時刪除（框選 + Del）控制區 ======
        delete_frame = tk.LabelFrame(control_frame, text="暫時刪除資料點", padx=5, pady=5)
        delete_frame.pack(anchor="w", pady=(10, 0), fill=tk.X)

        tk.Checkbutton(
            delete_frame,
            text="框選刪除模式",
            variable=self.delete_mode_var,
            command=self._toggle_delete_mode,
        ).pack(side=tk.LEFT)

        ttk.Button(
            delete_frame, text="恢復刪除", width=8,
            command=self._restore_deleted_points,
        ).pack(side=tk.LEFT, padx=(8, 0))

        self.deleted_count_label = tk.Label(
            delete_frame, text="勾選後可用滑鼠框選，按 Del 刪除", fg="gray"
        )
        self.deleted_count_label.pack(anchor="w", pady=(2, 0))
        # ===============================================

        xlim_frame = tk.LabelFrame(control_frame, text="X range", padx=5, pady=5)
        xlim_frame.pack(anchor="w", pady=(10, 0), fill=tk.X)
        tk.Label(xlim_frame, text="min:").grid(row=0, column=0, sticky="w")
        self.x_min_entry = tk.Entry(xlim_frame, textvariable=self.x_min_var, width=8)
        self.x_min_entry.grid(row=0, column=1, padx=2)
        tk.Label(xlim_frame, text="max:").grid(row=0, column=2, sticky="w")
        self.x_max_entry = tk.Entry(xlim_frame, textvariable=self.x_max_var, width=8)
        self.x_max_entry.grid(row=0, column=3, padx=2)

        ylim_frame = tk.LabelFrame(control_frame, text="Y range", padx=5, pady=5)
        ylim_frame.pack(anchor="w", pady=(5, 0), fill=tk.X)
        tk.Label(ylim_frame, text="min:").grid(row=0, column=0, sticky="w")
        self.y_min_entry = tk.Entry(ylim_frame, textvariable=self.y_min_var, width=8)
        self.y_min_entry.grid(row=0, column=1, padx=2)
        tk.Label(ylim_frame, text="max:").grid(row=0, column=2, sticky="w")
        self.y_max_entry = tk.Entry(ylim_frame, textvariable=self.y_max_var, width=8)
        self.y_max_entry.grid(row=0, column=3, padx=2)

        for entry in (self.x_min_entry, self.x_max_entry, self.y_min_entry, self.y_max_entry):
            entry.bind("<Return>", lambda e: self.request_draw())
            entry.bind("<FocusOut>", lambda e: self.request_draw())

        # ====== Corner / Target 樣式設定 ======
        corner_frame = tk.LabelFrame(control_frame, text="Corner / Target 樣式", padx=5, pady=5)
        corner_frame.pack(anchor="w", pady=(10, 0), fill=tk.X)

        target_row = tk.Frame(corner_frame)
        target_row.pack(anchor="w", pady=(0, 3))
        tk.Label(target_row, text="Target 顏色:").pack(side=tk.LEFT)
        self.target_color_btn = tk.Button(target_row, width=8, bg=self.target_color_var.get())
        self.target_color_btn.pack(side=tk.LEFT, padx=(5, 0))
        self.target_color_btn.config(command=lambda: self._pick_color(
            self.target_color_var, self.target_color_btn))

        for i, (cvar, wvar) in enumerate(zip(self.corner_box_colors, self.corner_box_widths)):
            row = tk.Frame(corner_frame)
            row.pack(anchor="w", pady=1)
            tk.Label(row, text=f"Corner {i + 1} 顏色:").pack(side=tk.LEFT)
            btn = tk.Button(row, width=8, bg=cvar.get())
            btn.pack(side=tk.LEFT, padx=(5, 0))
            btn.config(command=lambda v=cvar, b=btn: self._pick_color(v, b))
            tk.Label(row, text="粗細:").pack(side=tk.LEFT, padx=(8, 0))
            spin = tk.Spinbox(row, from_=0.5, to=10.0, increment=0.5, width=5,
                              textvariable=wvar, command=self.request_draw)
            spin.pack(side=tk.LEFT, padx=(2, 0))
            spin.bind("<Return>", lambda e: self.request_draw())
            spin.bind("<FocusOut>", lambda e: self.request_draw())
        # =======================================

        tk.Button(control_frame, text="編輯顏色調色盤", command=self.open_palette_editor).pack(anchor="w", pady=5)

        # --------- 新增：輸出 PPT 按鈕（紅圈處） ---------
        self.btn_export_ppt = tk.Button(
            control_frame, text="輸出 PPT", width=15, bg="#FFDAB9",
            font=("Arial", 10, "bold"), command=self.export_ppt_action
        )
        self.btn_export_ppt.pack(anchor="w", pady=(30, 5))

        text_ctrl_frame = ttk.LabelFrame(bottom_frame, text="Text & Font Settings", padding=5)
        text_ctrl_frame.pack(side=tk.LEFT, fill=tk.Y, padx=5, pady=5)

        ttk.Label(text_ctrl_frame, text="Title size").grid(row=0, column=0, padx=3, pady=2, sticky="e")
        tk.Spinbox(text_ctrl_frame, from_=6, to=60, width=4, textvariable=self.title_size_var,
                   command=self.request_draw).grid(row=0, column=1)

        ttk.Label(text_ctrl_frame, text="Axis label size").grid(row=1, column=0, padx=3, pady=2, sticky="e")
        tk.Spinbox(text_ctrl_frame, from_=6, to=48, width=4, textvariable=self.label_size_var,
                   command=self.request_draw).grid(row=1, column=1)

        ttk.Label(text_ctrl_frame, text="Tick size").grid(row=2, column=0, padx=3, pady=2, sticky="e")
        tk.Spinbox(text_ctrl_frame, from_=6, to=36, width=4, textvariable=self.tick_size_var,
                   command=self.request_draw).grid(row=2, column=1)

        self.fig, self.ax = plt.subplots(figsize=(8.9, 6))
        self.canvas = FigureCanvasTkAgg(self.fig, master=plot_frame)
        self.canvas_widget = self.canvas.get_tk_widget()
        self.canvas_widget.pack(fill=tk.BOTH, expand=False)

        # 暫時刪除：Del 刪除框選點、Esc 取消框選（點一下圖面取得焦點後生效）
        self.canvas_widget.bind("<Button-1>", lambda e: self.canvas_widget.focus_set(), add="+")
        self.canvas_widget.bind("<Delete>", lambda e: self._delete_selected_points(), add="+")
        self.canvas_widget.bind("<BackSpace>", lambda e: self._delete_selected_points(), add="+")
        self.canvas_widget.bind("<Escape>", self._cancel_pending_rect, add="+")

        stats_frame = tk.Frame(bottom_frame)
        stats_frame.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)

        # 1. 先定義所有的欄位與顯示名稱 (把 col_defs 移到前面)
        col_defs = {
            "Group": "Group",
            "x_median": "x_med",
            "x_mean": "x_mean",
            "x_std": "x_std",
            "y_median": "y_med",
            "y_mean": "y_mean",
            "y_std": "y_std",
            "x_med_vs_target": "x_med - tgt",
            "y_med_vs_target": "y_med - tgt",
            "N_points": "N",
            "slope": "slope",
            "intercept": "intercept",
            "VT_at_Target_ION": "X @ Tgt_Y",
            "Target_VT": "Target_X",
            "Delta_VT": "ΔX",
            "ION_at_Target_VT": "Y @ Tgt_X",
            "Degrade_Boost_Pct": "Y Delta (%/X)"
        }

        # 2. 直接將 col_defs 的 keys 轉成 list 當作 columns
        self.stats_tree = ttk.Treeview(
            stats_frame,
            columns=list(col_defs.keys()),
            show="headings",
            height=15,
            selectmode="extended"
        )

        # 3. 設定表頭文字與寬度
        for col, text in col_defs.items():
            self.stats_tree.heading(col, text=text)
            self.stats_tree.column(col, width=80, anchor="center")

        self.stats_tree.pack(side=tk.LEFT, fill=tk.BOTH, expand=False)

        # 4. 綁定快捷鍵與右鍵選單
        self.stats_tree.bind("<Control-c>", self.copy_stats_selection)
        self.stats_tree.bind("<Control-C>", self.copy_stats_selection)

        self.tree_menu = tk.Menu(self.stats_tree, tearoff=0)
        self.tree_menu.add_command(label="複製選中行", accelerator="Ctrl+C", command=self.copy_stats_selection)
        self.stats_tree.bind("<Button-3>", self.show_tree_menu)

        self.context_menu = tk.Menu(self.root, tearoff=0)
        self.context_menu.add_command(label="圖表設定…", command=self.open_chart_settings)
        self.context_menu.add_separator()
        self.context_menu.add_command(label="儲存圖片…", command=self.save_figure)
        self.context_menu.add_command(label="複製到剪貼簿", command=lambda: copy_fig_to_clipboard_windows(self.fig))
        self.context_menu.add_separator()
        self.context_menu.add_command(label="Plot probability chart", command=self.plot_probability_chart)
        self.context_menu.add_command(label="Plot Boxplot", command=self.plot_boxplot_windows)
        self.context_menu.add_command(label="Wafer Map", command=self.plot_wafer_map)
        self.context_menu.add_command(label="Radius Plot", command=self.plot_radius_chart)
        self.canvas_widget.bind("<Button-3>", self.show_context_menu)
        self.root.drop_target_register(DND_FILES)
        self.root.dnd_bind('<<Drop>>', self._on_drop)

    def _on_drop(self, event):
        dropped_files = self.root.tk.splitlist(event.data)
        if not dropped_files:
            return

        rpt_data_files = []
        settings_file = None

        import os
        for file_path in dropped_files:
            file_name = os.path.basename(file_path).lower()
            ext = os.path.splitext(file_name)[1]

            if "setting" in file_name and ext == ".csv":
                settings_file = file_path
            elif ext in [".rpt", ".csv", ".parquet", ".long", ".ad5"]:
                rpt_data_files.append(file_path)

        if settings_file:
            print(f"偵測到設定檔拖曳: {settings_file}")
            self.reload_settings(file_path=settings_file)

        if rpt_data_files:
            print(f"偵測到資料檔拖曳: {rpt_data_files}")
            self.reload_rpt(file_paths=list(rpt_data_files))

    def _pick_color(self, var: tk.StringVar, btn: tk.Button):
        c = colorchooser.askcolor(color=var.get())
        if c[1]:
            var.set(c[1])
            btn.config(bg=c[1])
            self.request_draw()

    def _reset_palette_to_default(self):
        for var, default in zip(self.color_vars, DEFAULT_COLORS):
            var.set(default)
        self._refresh_palette_buttons()
        self.request_draw()

    @staticmethod
    def _format_index_ranges(indices: List[int]) -> str:
        """將 0-based 索引轉為易讀的 1-based 區間字串，例如 [0,1,2,4] -> '1–3, 5'。"""
        if not indices:
            return ""
        nums = sorted(set(i + 1 for i in indices))
        parts: List[str] = []
        start = prev = nums[0]
        for n in nums[1:]:
            if n == prev + 1:
                prev = n
            else:
                parts.append(f"{start}–{prev}" if start != prev else f"{start}")
                start = prev = n
        parts.append(f"{start}–{prev}" if start != prev else f"{start}")
        return ", ".join(parts)

    def open_palette_editor(self):
        existing = getattr(self, "_palette_win", None)
        if existing is not None:
            try:
                if existing.winfo_exists():
                    existing.deiconify()
                    existing.lift()
                    existing.focus_force()
                    return
            except tk.TclError:
                pass

        win = tk.Toplevel(self.root)
        win.title("編輯顏色調色盤")
        win.resizable(False, False)
        self._palette_win = win

        hint = ttk.Label(
            win,
            text="拖曳框選顏色框，再點任一已選框一次改色\nCtrl+點選多選｜Shift+點選連選｜Esc取消",
            foreground="#475569",
            justify=tk.LEFT,
            padding=(8, 4, 8, 2),
        )
        hint.pack(fill=tk.X)

        n_colors = len(self.color_vars)
        row_h = 20
        top_pad = 4
        bottom_pad = 4
        num_x = 30
        swatch_x0 = 38
        swatch_x1 = 128
        hex_x = 136
        canvas_w = 220
        canvas_h = top_pad + n_colors * row_h + bottom_pad

        canvas = tk.Canvas(
            win,
            width=canvas_w,
            height=canvas_h,
            bg="#ffffff",
            highlightthickness=1,
            highlightbackground="#cbd5e1",
        )
        canvas.pack(padx=8, pady=(0, 3))

        row_bg_ids: List[int] = []
        num_ids: List[int] = []
        swatch_ids: List[int] = []
        inner_border_ids: List[int] = []
        hex_ids: List[int] = []
        row_boxes: List[Tuple[float, float, float, float]] = []
        swatch_boxes: List[Tuple[float, float, float, float]] = []

        for i, var in enumerate(self.color_vars):
            y0 = top_pad + i * row_h
            y1 = y0 + row_h
            cy = (y0 + y1) / 2
            sy0 = y0 + 2
            sy1 = y1 - 2
            color = var.get()

            bg_id = canvas.create_rectangle(
                4, y0 + 1, canvas_w - 4, y1 - 1,
                fill="#ffffff", outline="", width=1,
            )
            num_id = canvas.create_text(
                num_x, cy, text=str(i + 1), anchor="e",
                fill="#334155", font=("Arial", 9),
            )
            swatch_id = canvas.create_rectangle(
                swatch_x0, sy0, swatch_x1, sy1,
                fill=color, outline="#64748b", width=1,
            )
            inner_id = canvas.create_rectangle(
                swatch_x0 + 2, sy0 + 2, swatch_x1 - 2, sy1 - 2,
                fill="", outline="", width=1,
            )
            hex_id = canvas.create_text(
                hex_x, cy, text=color.lower(), anchor="w",
                fill="#64748b", font=("Consolas", 8),
            )

            row_bg_ids.append(bg_id)
            num_ids.append(num_id)
            swatch_ids.append(swatch_id)
            inner_border_ids.append(inner_id)
            hex_ids.append(hex_id)
            row_boxes.append((6, y0 + 2, canvas_w - 6, y1 - 2))
            swatch_boxes.append((swatch_x0, sy0, swatch_x1, sy1))

        status_var = tk.StringVar(value="未選取（直接點選單一顏色框可單獨修改）")
        status_label = ttk.Label(
            win, textvariable=status_var, foreground="#1e40af",
            padding=(8, 0, 8, 2), wraplength=canvas_w + 16, justify=tk.LEFT,
        )
        status_label.pack(fill=tk.X)

        btn_frame = ttk.Frame(win, padding=(8, 4, 8, 8))
        btn_frame.pack(fill=tk.X)

        selected: set[int] = set()
        anchor_idx: Optional[int] = None
        hover_idx: Optional[int] = None
        press_pos: Optional[Tuple[float, float]] = None
        press_idx: Optional[int] = None
        press_ctrl = False
        press_shift = False
        is_dragging = False
        base_selection: set[int] = set()
        marquee_id: Optional[int] = None
        drag_threshold = 5

        def update_visuals():
            if not canvas.winfo_exists():
                return
            for i, var in enumerate(self.color_vars):
                color = var.get()
                is_sel = i in selected
                is_hov = i == hover_idx
                if is_sel:
                    canvas.itemconfigure(row_bg_ids[i], fill="#dbeafe", outline="#93c5fd")
                    canvas.itemconfigure(num_ids[i], fill="#1d4ed8", font=("Arial", 9, "bold"))
                    canvas.itemconfigure(swatch_ids[i], fill=color, outline="#2563eb", width=2)
                    canvas.itemconfigure(inner_border_ids[i], outline="#ffffff")
                    canvas.itemconfigure(hex_ids[i], text=color.lower(), fill="#1e40af")
                else:
                    canvas.itemconfigure(row_bg_ids[i], fill="#f1f5f9" if is_hov else "#ffffff", outline="")
                    canvas.itemconfigure(num_ids[i], fill="#334155", font=("Arial", 9))
                    canvas.itemconfigure(
                        swatch_ids[i], fill=color,
                        outline="#0f172a" if is_hov else "#64748b", width=1,
                    )
                    canvas.itemconfigure(inner_border_ids[i], outline="")
                    canvas.itemconfigure(hex_ids[i], text=color.lower(), fill="#64748b")

            if selected:
                ranges = self._format_index_ranges(sorted(selected))
                status_var.set(f"已選取 {len(selected)} 個：{ranges}")
                apply_btn.config(state=tk.NORMAL)
                clear_btn.config(state=tk.NORMAL)
            else:
                status_var.set("未選取（直接點選單一顏色框可單獨修改）")
                apply_btn.config(state=tk.DISABLED)
                clear_btn.config(state=tk.DISABLED)

        def clear_marquee():
            nonlocal marquee_id
            if marquee_id is not None:
                canvas.delete(marquee_id)
                marquee_id = None

        def swatch_at(x: float, y: float) -> Optional[int]:
            for i, (sx0, sy0, sx1, sy1) in enumerate(swatch_boxes):
                if sx0 <= x <= sx1 and sy0 <= y <= sy1:
                    return i
            return None

        def rows_intersecting(rx0: float, ry0: float, rx1: float, ry1: float) -> set[int]:
            hits: set[int] = set()
            for i, (bx0, by0, bx1, by1) in enumerate(row_boxes):
                if rx0 <= bx1 and rx1 >= bx0 and ry0 <= by1 and ry1 >= by0:
                    hits.add(i)
            return hits

        def apply_color_to_indices(indices: List[int], initial_idx: int):
            if not indices:
                return
            if len(indices) == 1:
                title = f"選擇顏色 {indices[0] + 1}"
            else:
                ranges = self._format_index_ranges(indices)
                title = f"一次設定 {len(indices)} 個顏色 ({ranges})"
            c = colorchooser.askcolor(
                color=self.color_vars[initial_idx].get(),
                title=title,
                parent=win,
            )
            if c and c[1]:
                for idx in indices:
                    self.color_vars[idx].set(c[1])
                update_visuals()
                self.request_draw()

        def apply_to_selected():
            if selected:
                targets = sorted(selected)
                apply_color_to_indices(targets, targets[0])

        def clear_selection(event=None):
            if selected:
                selected.clear()
                update_visuals()

        def select_all(event=None):
            selected.clear()
            selected.update(range(n_colors))
            update_visuals()
            return "break"

        def on_press(event):
            nonlocal press_pos, press_idx, press_ctrl, press_shift, is_dragging, base_selection
            x = canvas.canvasx(event.x)
            y = canvas.canvasy(event.y)
            press_pos = (x, y)
            press_idx = swatch_at(x, y)
            press_ctrl = bool(event.state & 0x0004)
            press_shift = bool(event.state & 0x0001)
            is_dragging = False
            base_selection = set(selected)
            clear_marquee()

        def on_motion(event):
            nonlocal is_dragging, marquee_id
            if press_pos is None:
                return
            x = canvas.canvasx(event.x)
            y = canvas.canvasy(event.y)
            x0, y0 = press_pos
            if not is_dragging:
                if abs(x - x0) < drag_threshold and abs(y - y0) < drag_threshold:
                    return
                is_dragging = True
            rx0, ry0 = min(x0, x), min(y0, y)
            rx1, ry1 = max(x0, x), max(y0, y)
            if marquee_id is None:
                marquee_id = canvas.create_rectangle(
                    rx0, ry0, rx1, ry1,
                    fill="", outline="#2563eb", width=1.5, dash=(4, 2),
                )
            else:
                canvas.coords(marquee_id, rx0, ry0, rx1, ry1)
                canvas.tag_raise(marquee_id)
            hits = rows_intersecting(rx0, ry0, rx1, ry1)
            selected.clear()
            if press_ctrl:
                selected.update(base_selection | hits)
            else:
                selected.update(hits)
            update_visuals()

        def on_release(event):
            nonlocal press_pos, press_idx, is_dragging, anchor_idx
            if press_pos is None:
                return
            was_dragging = is_dragging
            idx = press_idx
            ctrl = press_ctrl
            shift = press_shift
            press_pos = None
            press_idx = None
            is_dragging = False
            clear_marquee()

            if was_dragging:
                if selected:
                    anchor_idx = idx if (idx is not None and idx in selected) else min(selected)
                update_visuals()
                return

            if idx is None:
                if not ctrl and not shift:
                    clear_selection()
                return

            if shift and anchor_idx is not None:
                lo, hi = sorted((anchor_idx, idx))
                if not ctrl:
                    selected.clear()
                selected.update(range(lo, hi + 1))
                update_visuals()
                return

            if ctrl:
                if idx in selected:
                    selected.remove(idx)
                else:
                    selected.add(idx)
                anchor_idx = idx
                update_visuals()
                return

            if idx in selected:
                apply_color_to_indices(sorted(selected), idx)
            else:
                selected.clear()
                anchor_idx = idx
                update_visuals()
                apply_color_to_indices([idx], idx)

        def on_hover(event):
            nonlocal hover_idx
            if press_pos is not None:
                return
            x = canvas.canvasx(event.x)
            y = canvas.canvasy(event.y)
            idx = swatch_at(x, y)
            if idx != hover_idx:
                hover_idx = idx
                canvas.config(cursor="hand2" if idx is not None else "")
                update_visuals()

        def on_leave(event):
            nonlocal hover_idx
            if hover_idx is not None:
                hover_idx = None
                canvas.config(cursor="")
                update_visuals()

        canvas.bind("<ButtonPress-1>", on_press)
        canvas.bind("<B1-Motion>", on_motion)
        canvas.bind("<ButtonRelease-1>", on_release)
        canvas.bind("<Motion>", on_hover)
        canvas.bind("<Leave>", on_leave)
        win.bind("<Escape>", clear_selection)
        win.bind("<Control-a>", select_all)
        win.bind("<Control-A>", select_all)

        top_btn_row = ttk.Frame(btn_frame)
        top_btn_row.pack(fill=tk.X, pady=(0, 4))
        apply_btn = ttk.Button(
            top_btn_row, text="套用顏色到已選",
            command=apply_to_selected, state=tk.DISABLED,
        )
        apply_btn.pack(side=tk.LEFT, expand=True, fill=tk.X, padx=(0, 3))
        clear_btn = ttk.Button(
            top_btn_row, text="清除選取",
            command=clear_selection, state=tk.DISABLED,
        )
        clear_btn.pack(side=tk.LEFT)

        ttk.Button(
            btn_frame, text="還原成預設顏色",
            command=self._reset_palette_to_default,
        ).pack(fill=tk.X)

        self._palette_refresh_cb = update_visuals
        self._palette_buttons = []
        update_visuals()

    def _refresh_palette_buttons(self):
        refresh_cb = getattr(self, "_palette_refresh_cb", None)
        if callable(refresh_cb):
            try:
                refresh_cb()
            except tk.TclError:
                pass
        buttons = getattr(self, "_palette_buttons", [])
        for btn, var in zip(buttons, self.color_vars):
            try:
                btn.config(bg=var.get())
            except tk.TclError:
                pass

    def show_context_menu(self, event):
        self.context_menu.tk_popup(event.x_root, event.y_root)

    def open_chart_settings(self):
        """Open the per-chart settings dialog for the current plot."""
        from .chart_settings import (
            ChartStyle,
            default_style,
            open_chart_settings,
        )

        kind = self.plot_type_var.get()
        style = getattr(self, "plot_style", None)
        if style is None or not isinstance(style, ChartStyle):
            style = default_style(kind)
        if kind not in ("scatter", "box"):
            style = default_style("scatter")

        def applied(new_style):
            # _apply_plot_style lives on PlotApp (the concrete class).
            self._apply_plot_style(new_style)

        open_chart_settings(self.root, "圖表設定", style, kind, applied)

    def show_tree_menu(self, event):
        if self.stats_tree.identify_row(event.y):
            self.tree_menu.tk_popup(event.x_root, event.y_root)

    def copy_stats_selection(self, event=None):
        sel = self.stats_tree.selection()
        if not sel:
            return
        headers = [self.stats_tree.heading(col)["text"] for col in self.stats_tree["columns"]]
        lines = ["\t".join(headers)]
        for iid in sel:
            vals = self.stats_tree.item(iid, "values")
            lines.append("\t".join(str(v) for v in vals))
        txt = "\n".join(lines)
        try:
            self.root.clipboard_clear()
            self.root.clipboard_append(txt)
        except Exception as e:
            messagebox.showerror("複製失敗", f"无法复制到剪贴簿：{e}")

    def update_stats_tree(self, stats_rows: List[Dict[str, Any]]):
        for item in self.stats_tree.get_children():
            self.stats_tree.delete(item)
        if not stats_rows:
            return
        for row in stats_rows:
            self.stats_tree.insert("", "end", values=[
                row.get("Group", ""),
                fmt(row.get("x_median")),
                fmt(row.get("x_mean")),
                fmt(row.get("x_std")),
                fmt(row.get("y_median")),
                fmt(row.get("y_mean")),
                fmt(row.get("y_std")),
                fmt(row.get("x_med_vs_target")),
                fmt(row.get("y_med_vs_target")),
                int(row.get("N_points", 0)) if row.get("N_points") is not None else "",
                fmt(row.get("slope")),
                fmt(row.get("intercept")),
                fmt(row.get("VT_at_Target_ION")),
                fmt(row.get("Target_VT")),
                fmt(row.get("Delta_VT")),
                fmt(row.get("ION_at_Target_VT")),
                row.get("Degrade_Boost_Pct", "")
            ])

    def save_figure(self):
        title_val = str(self.selected_title.get())
        plot_type = self.plot_type_var.get()
        if plot_type == "scatter":
            raw_name = f"{title_val}_IQRk_{float(self.k_var.get()):.1f}"
        else:
            raw_name = f"Box_{self.param_var.get()}"
        safe_name = safe_filename(raw_name) + ".png"

        file_path = filedialog.asksaveasfilename(
            title="儲存圖片",
            defaultextension=".png",
            initialfile=safe_name,
            filetypes=[("PNG Image", "*.png"), ("All Files", "*.*")]
        )
        if not file_path:
            return
        self.fig.savefig(file_path, dpi=300, bbox_inches="tight")
        messagebox.showinfo("完成", f"已儲存圖片：\n{file_path}")
