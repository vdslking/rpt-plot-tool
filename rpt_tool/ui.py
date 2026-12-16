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

    def open_palette_editor(self):
        win = tk.Toplevel(self.root)
        win.title("編輯顏色調色盤")

        palette_buttons = []

        def pick_color(var: tk.StringVar, btn: tk.Button):
            c = colorchooser.askcolor(color=var.get())
            if c[1]:
                var.set(c[1])
                btn.config(bg=c[1])
                self.request_draw()

        for i, var in enumerate(self.color_vars):
            ttk.Label(win, text=f"{i + 1}").grid(row=i, column=0, padx=3, pady=1, sticky="e")
            btn = tk.Button(win, width=8, bg=var.get())
            btn.grid(row=i, column=1, padx=3, pady=1)
            btn.config(command=lambda v=var, b=btn: pick_color(v, b))
            palette_buttons.append(btn)

        self._palette_buttons = palette_buttons

        ttk.Button(
            win, text="還原成預設顏色",
            command=self._reset_palette_to_default,
        ).grid(row=len(self.color_vars), column=0, columnspan=2, pady=(6, 2))

    def _refresh_palette_buttons(self):
        buttons = getattr(self, "_palette_buttons", [])
        for btn, var in zip(buttons, self.color_vars):
            try:
                btn.config(bg=var.get())
            except tk.TclError:
                pass

    def show_context_menu(self, event):
        self.context_menu.tk_popup(event.x_root, event.y_root)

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
