# -*- coding: utf-8 -*-
from __future__ import annotations

from typing import Any, Dict, List, Optional, Tuple

import numpy as np
import traceback
import pandas as pd

import tkinter as tk

from tkinter import filedialog, ttk, messagebox, colorchooser

from matplotlib.ticker import FixedLocator

from .constants import DEFAULT_COLORS
from .data import DataMixin
from .device_charts import DeviceChartMixin
from .distributions import DistributionMixin
from .exports import ExportMixin
from .expressions import ExpressionEngine
from .kchart import KChartMixin
from .models import PlotState, Setting
from .scatter import ScatterMixin
from .ui import UIMixin
from .utils import iqr_filter_df
from .wafer import WaferMixin
from .well_isolation import WellIsolationMixin
from .wl_trend import WLTrendMixin
from .core_fixes import (
    optional_float,
    iqr_filter_df,
    prepare_box_data,
)
from .mm_plot import MMPlotMixin
from .cap_analysis import CAPAnalysisMixin
from .reference_group import ReferenceMixin


class PlotApp(UIMixin, DataMixin, ScatterMixin, DistributionMixin, WaferMixin, KChartMixin,
              WLTrendMixin, DeviceChartMixin, ExportMixin,
              WellIsolationMixin, MMPlotMixin, CAPAnalysisMixin, ReferenceMixin):
    def __init__(self, root: tk.Tk, df_output: pd.DataFrame, settings_df: pd.DataFrame,
                 spec_df: pd.DataFrame, expanded_group_df: pd.DataFrame):
        self.root = root
        self.df_output_raw = df_output
        self.settings_df = settings_df
        self.spec_df = spec_df
        self.expanded_group_df = expanded_group_df
        self.hide_formula_var = tk.BooleanVar(value=False)

        # df version：reload 後 +1，用來讓 cache 自動失效
        self._df_version = 1

        # 前處理後資料（一次做完）
        self.df_output = self._prepare_df_output(self.df_output_raw)

        # Expression Engine（含 cache）
        self.expr = ExpressionEngine()

        # 設定解析快取
        self._setting_cache: Dict[str, Setting] = {}

        # scatter base cache（不含 IQR）
        self._scatter_cache: Dict[Tuple, Tuple[pd.DataFrame, bool, bool]] = {}

        # box（Boxtrend）資料快取：參數/k/radius 不變時免重算
        self._box_cache: Dict[Tuple, Tuple] = {}

        # 顏色盤
        self.color_vars = [tk.StringVar(value=c) for c in DEFAULT_COLORS]

        # plot state（右鍵功能會用到）
        self.plot_state = PlotState()

        # Debounce
        self._draw_after_id: Optional[str] = None
        self._debounce_ms = 150

        # UI variables
        self._init_vars()

        # UI widgets
        self._build_ui()

        # 初次繪圖
        self.draw_plot()

    def _compute_box_data_cached(self, parameter, factor, k, use_log):
        """Boxtrend 資料快取：同一資料版本下，參數/k/radius 不變時直接回傳。

        回傳 (df_merged, hue_col, hue_order, arrays, stats_rows)。
        注意：快取內容為唯讀，呼叫端不得修改。
        """
        try:
            radius_limit = float(self.radius_limit_var.get())
        except (TypeError, ValueError):
            radius_limit = None
        cache_key = (
            self._df_version,
            parameter,
            float(factor) if factor is not None else 1.0,
            float(k),
            bool(use_log),
            bool(self.by_radius_var.get()),
            radius_limit,
        )

        cached = self._box_cache.get(cache_key)
        if cached is not None:
            return cached

        grouped_df, hue_col, base_order = self._apply_radius_grouping(
            self.df_output,
            base_hue_col="GroupName",
            copy=False,
        )

        (
            df_merged,
            hue_order,
            arrays,
            stats_rows,
        ) = prepare_box_data(
            grouped_df,
            parameter=parameter,
            factor=factor,
            k=k,
            use_log=use_log,
            hue_col=hue_col,
            hue_order=base_order,
        )

        result = (df_merged, hue_col, hue_order, arrays, stats_rows)
        # 快取有上限，避免長時間切換大量參數造成記憶體成長
        if len(self._box_cache) >= 32:
            self._box_cache.clear()
        self._box_cache[cache_key] = result
        return result

    def request_draw(self):
        if self._draw_after_id is not None:
            try:
                self.root.after_cancel(self._draw_after_id)
            except Exception:
                pass
        self._draw_after_id = self.root.after(self._debounce_ms, self.draw_plot)

    def draw_plot(self):
        # 無論是立即重繪或 after callback，都取消既有排程。
        pending = self._draw_after_id
        self._draw_after_id = None

        if pending is not None:
            try:
                self.root.after_cancel(pending)
            except Exception:
                pass

        title = self.selected_title.get()
        parameter = self.param_var.get()
        plot_type = self.plot_type_var.get()

        current_state = {
            "title": title,
            "param": parameter,
            "plot_type": plot_type,
        }

        is_new = any(
            current_state[key] != self._prev_state.get(key)
            for key in current_state
        )

        self.ax.clear()

        # 暫時刪除：title 變更或資料重載時自動恢復
        self._reset_temp_deletions_if_needed(title)

        stats_rows = []
        df_merged = None
        hue_col = None
        hue_order = []
        color_dict = {}
        setting = None

        try:
            k = optional_float(self.k_var.get())

            if k is None or k < 0:
                raise ValueError("IQR k 必須大於或等於 0")

            if plot_type == "scatter":
                if not title:
                    raise ValueError("請先選擇 Scatter 設定")

                self.x_min_entry.config(state="normal")
                self.x_max_entry.config(state="normal")

                setting = self.get_setting_by_title(title)
                if setting is None:
                    raise ValueError(f"找不到設定：{title}")

                base_df, _, _ = self._compute_scatter_data_cached(
                    setting
                )

                # 保留原程式：Scatter 使用整體、依序 X/Y IQR。
                # 可用 GUI 開關關閉 IQR filter。
                _iqr_var = getattr(self, "iqr_enabled_var", None)
                if _iqr_var is None or bool(_iqr_var.get()):
                    filtered = iqr_filter_df(base_df, "x_plot", k)
                    filtered = iqr_filter_df(filtered, "y_plot", k)
                else:
                    filtered = base_df

                # 套用暫時刪除（框選 + Del）
                filtered = self._apply_temp_deletions(filtered, title)

                # 套用 reference group：分組呈現 + X/Y 軸減 reference median
                filtered, ref_hue_col = self._apply_reference_group(filtered)

                (
                    stats_rows,
                    hue_col,
                    hue_order,
                    color_dict,
                    df_merged,
                ) = self._scatter_stats_and_plot(
                    self.ax,
                    filtered,
                    setting,
                    hue_col_override=ref_hue_col,
                )

                # 記錄目前畫面上的 scatter 資料，供框選刪除判斷使用
                self._scatter_plot_df = df_merged

                # 畫出被暫時刪除的點（紅色空心叉），讓使用者知道刪了哪些
                deleted_rows = self._deleted_rows.get(title)
                if deleted_rows is not None and not deleted_rows.empty:
                    self.ax.scatter(
                        deleted_rows["x_plot"],
                        deleted_rows["y_plot"],
                        s=float(self.scatter_s_var.get()),
                        facecolors="none",
                        edgecolors="red",
                        linewidths=1.2,
                        marker="x",
                        label="Deleted (temp)",
                    )

                # ax.clear() 會移除 selector 的 artist，重新建立
                if self.delete_mode_var.get():
                    self._create_selector()
                self._update_deleted_label()

            elif plot_type == "box":
                self.x_min_entry.config(state="disabled")
                self.x_max_entry.config(state="disabled")

                if parameter not in self.df_output:
                    raise ValueError(f"找不到參數：{parameter}")

                factor = 1.0
                lsl = None
                target = None
                usl = None

                if (
                    self.spec_df is not None
                    and not self.spec_df.empty
                    and "Item" in self.spec_df
                ):
                    spec_rows = self.spec_df.loc[
                        self.spec_df["Item"].astype(str).eq(parameter)
                    ]

                    if not spec_rows.empty:
                        spec = spec_rows.iloc[0]
                        factor = optional_float(
                            spec.get("FAC"), 1.0
                        )
                        lsl = optional_float(spec.get("SPEC Lo"))
                        target = optional_float(spec.get("TARGET"))
                        usl = optional_float(spec.get("SPEC Hi"))

                use_log = (
                    "br" in parameter.lower()
                    or "iof" in parameter.lower()
                )

                (
                    df_merged,
                    hue_col,
                    hue_order,
                    arrays,
                    stats_rows,
                ) = self._compute_box_data_cached(
                    parameter=parameter,
                    factor=factor,
                    k=k,
                    use_log=use_log,
                )
                # stats_rows 會就地加入 y_med_vs_target，快取副本先複製，
                # 避免多個 target 情境互相污染。
                stats_rows = [dict(row) for row in stats_rows]

                for row in stats_rows:
                    row["y_med_vs_target"] = (
                        row["y_median"] - target
                        if target is not None else None
                    )

                positions = list(range(1, len(arrays) + 1))

                if arrays:
                    boxplot = self.ax.boxplot(
                        arrays,
                        positions=positions,
                        widths=0.6,
                        patch_artist=True,
                        showfliers=bool(self.show_fliers_var.get()),
                    )

                    for box in boxplot["boxes"]:
                        box.set(
                            facecolor="white",
                            edgecolor="black",
                        )

                    for median in boxplot["medians"]:
                        median.set(
                            color="red",
                            linewidth=1.2,
                        )
                else:
                    self.ax.text(
                        0.5,
                        0.5,
                        "No valid boxplot data",
                        transform=self.ax.transAxes,
                        ha="center",
                        va="center",
                    )

                if use_log:
                    self.ax.set_yscale("log")

                for value, label in (
                    (lsl, "LSL"),
                    (target, "TARGET"),
                    (usl, "USL"),
                ):
                    if value is None:
                        continue

                    # Log 軸不繪製 0 或負數 SPEC。
                    if use_log and value <= 0:
                        continue

                    self.ax.axhline(
                        value,
                        color="royalblue",
                        linestyle="--",
                        linewidth=2,
                    )

                    self.ax.text(
                        0.01,
                        value,
                        label,
                        color="royalblue",
                        fontsize=12,
                        va="bottom",
                        transform=self.ax.get_yaxis_transform(),
                    )

                self.ax.set_xticks(positions)
                self.ax.set_xticklabels(
                    [str(group) for group in hue_order],
                    rotation=0,
                )

                self.ax.set_title(
                    f"{parameter} BoxPlot",
                    fontsize=self.title_size_var.get(),
                    fontfamily="Calibri",
                    fontweight="bold",
                )

                self.ax.set_xlabel(
                    "Lot Group",
                    fontsize=self.label_size_var.get(),
                    fontfamily="Calibri",
                )

                self.ax.set_ylabel(
                    parameter,
                    fontsize=self.label_size_var.get(),
                    fontfamily="Calibri",
                )

                self.ax.tick_params(
                    axis="both",
                    labelsize=self.tick_size_var.get(),
                )

                self.ax.spines["top"].set_visible(False)
                self.ax.spines["right"].set_visible(False)

                minor_positions = [
                    position + 0.5
                    for position in positions[:-1]
                ]
                self.ax.xaxis.set_minor_locator(
                    FixedLocator(minor_positions)
                )
                self.ax.grid(
                    which="minor",
                    axis="x",
                    linestyle="--",
                    color="gray",
                    linewidth=0.7,
                    alpha=0.7,
                )
                self.ax.set_axisbelow(True)

                colors = [
                    variable.get()
                    for variable in self.color_vars
                ] or ["gray"]

                color_dict = {
                    group: colors[index % len(colors)]
                    for index, group in enumerate(hue_order)
                }

                self.fig.tight_layout()
                self.fig.subplots_adjust(bottom=0.12)

            else:
                raise ValueError(f"不支援的 Plot Type：{plot_type}")

            # Box 模式沒有 scatter 資料可刪
            if plot_type != "scatter":
                self._scatter_plot_df = None
                self._destroy_selector()

            cur_xmin, cur_xmax = self.ax.get_xlim()
            cur_ymin, cur_ymax = self.ax.get_ylim()

            if is_new:
                self.y_min_var.set(f"{cur_ymin:.6g}")
                self.y_max_var.set(f"{cur_ymax:.6g}")

                if plot_type == "scatter":
                    self.x_min_var.set(f"{cur_xmin:.6g}")
                    self.x_max_var.set(f"{cur_xmax:.6g}")
            else:
                y0 = optional_float(
                    self.y_min_var.get(), cur_ymin
                )
                y1 = optional_float(
                    self.y_max_var.get(), cur_ymax
                )

                if y0 >= y1:
                    raise ValueError("Y 軸下限必須小於上限")

                if self.ax.get_yscale() == "log" and y0 <= 0:
                    raise ValueError("Log Y 軸下限必須大於 0")

                self.ax.set_ylim(y0, y1)

                if plot_type == "scatter":
                    x0 = optional_float(
                        self.x_min_var.get(), cur_xmin
                    )
                    x1 = optional_float(
                        self.x_max_var.get(), cur_xmax
                    )

                    if x0 >= x1:
                        raise ValueError("X 軸下限必須小於上限")

                    if self.ax.get_xscale() == "log" and x0 <= 0:
                        raise ValueError("Log X 軸下限必須大於 0")

                    self.ax.set_xlim(x0, x1)

            self.plot_state = PlotState(
                df_merged=df_merged,
                hue_col=hue_col,
                hue_order=hue_order,
                color_dict=color_dict,
                setting=setting,
                log_x=self.ax.get_xscale() == "log",
                log_y=self.ax.get_yscale() == "log",
            )

            self._prev_state.update(current_state)
            self.update_stats_tree(stats_rows)
            self.canvas.draw_idle()

        except Exception as exc:
            traceback.print_exc()

            # 清除舊狀態，避免失敗後右鍵還使用上一次資料。
            self.plot_state = PlotState()
            self.update_stats_tree([])

            self.ax.clear()
            self.ax.text(
                0.5,
                0.5,
                "Plot failed",
                transform=self.ax.transAxes,
                ha="center",
                va="center",
            )
            self.canvas.draw_idle()

            messagebox.showerror(
                "繪圖失敗",
                f"{type(exc).__name__}: {exc}",
                parent=self.root,
            )
