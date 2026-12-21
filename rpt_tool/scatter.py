# -*- coding: utf-8 -*-
from __future__ import annotations

from typing import Any, Dict, List, Optional, Tuple

import numpy as np
import pandas as pd

import matplotlib.pyplot as plt
from matplotlib.path import Path
import matplotlib.lines as mlines

from .constants import DEFAULT_COLORS
from .expressions import ExpressionEngine
from .models import Setting
from .utils import chunk_points
from .core_fixes import (
    apply_radius_grouping,
    regression_result,
)


class ScatterMixin:
    def _apply_radius_grouping(self, df, base_hue_col="GroupName", copy=True):
        if base_hue_col != "GroupName":
            raise ValueError(
                "目前 Radius 分組以 GroupName 為基準"
            )

        return apply_radius_grouping(
            df,
            enabled=bool(self.by_radius_var.get()),
            limit=self.radius_limit_var.get(),
            copy=copy,
        )

    def _compute_scatter_data_cached(self, setting):
        cache_key = (
            self._df_version,
            setting.title,
            setting.x_exprs,
            setting.y_exprs,
            setting.x_factor,
            setting.y_factor,
            setting.log_x,
            setting.log_y,
        )

        if cache_key in self._scatter_cache:
            return self._scatter_cache[cache_key]

        df = self.df_output

        required = [
            "Lot", "Wafer", "Site",
            "lot_wafer", "corr_lot", "GroupName",
        ]

        missing = [column for column in required if column not in df]
        if missing:
            raise KeyError(f"Scatter 缺少欄位：{missing}")

        expressions = list(setting.x_exprs) + list(setting.y_exprs)
        missing = self.expr.get_missing_columns(expressions, df)
        if missing:
            raise KeyError(
                f"設定 {setting.title!r} 缺少欄位：{missing}"
            )

        map_columns = [
            "SHOT_X", "SHOT_Y",
            "X_step", "Y_step",
            "offset_X", "offset_Y",
        ]

        base_columns = required + [
            column for column in map_columns if column in df
        ]

        base = df.loc[:, base_columns].copy()
        # 穩定 key：用來追蹤暫時刪除的資料點（reload 前有效）
        base["_src_index"] = np.asarray(df.index)
        pieces = []

        # 每個完整 Lot/Wafer 分開聚合。
        aggregate_groups = ["GroupName", "lot_wafer"]

        for x_expression, y_expression in zip(
            setting.x_exprs,
            setting.y_exprs,
        ):
            x = self.expr.eval_with_agg(
                df,
                self._df_version,
                x_expression,
                group_cols=aggregate_groups,
            )

            y = self.expr.eval_with_agg(
                df,
                self._df_version,
                y_expression,
                group_cols=aggregate_groups,
            )

            if len(x) != len(df) or len(y) != len(df):
                raise ValueError(
                    "Scatter 公式不可改變資料長度；"
                    "請把最外層多個公式拆成不同 XY 配對"
                )

            if (
                not x.index.equals(df.index)
                or not y.index.equals(df.index)
            ):
                raise ValueError("Scatter 公式結果 index 不一致")

            piece = base.copy()
            piece["x_plot"] = x * setting.x_factor
            piece["y_plot"] = y * setting.y_factor
            piece["xy_src"] = f"{x_expression}/{y_expression}"
            pieces.append(piece)

        if not pieces:
            raise ValueError(
                f"設定 {setting.title!r} 沒有可用 XY 配對"
            )

        output = pd.concat(pieces, ignore_index=True)

        valid = (
            np.isfinite(output["x_plot"].to_numpy(dtype=float))
            & np.isfinite(output["y_plot"].to_numpy(dtype=float))
        )

        output = output.loc[valid].copy()

        result = output, setting.log_x, setting.log_y
        self._scatter_cache[cache_key] = result
        return result

    # ================= 暫時刪除（框選 + Del） =================
    def _ensure_delete_state(self):
        """初始化暫時刪除相關狀態（冪等）。"""
        if not hasattr(self, "_deleted_keys"):
            self._deleted_keys = set()          # 已刪除點的稳定 key
            self._deleted_rows = {}             # title -> 被刪掉的列（畫紅色標記用）
            self._deleted_title = None          # 刪除集合所屬的 title
            self._deleted_df_version = getattr(self, "_df_version", 0)
            self._pending_rect = None           # 目前框選矩形 (x0, x1, y0, y1)
            self._selector = None               # RectangleSelector
            self._scatter_plot_df = None        # 目前畫面上的 scatter 資料

    @staticmethod
    def _point_keys(df):
        return df["_src_index"].astype(str) + "|" + df["xy_src"].astype(str)

    def _reset_temp_deletions_if_needed(self, title):
        """title 變更或資料重新載入時，自動恢復先前刪除的點。"""
        self._ensure_delete_state()
        if self._deleted_df_version != self._df_version:
            self._deleted_keys.clear()
            self._deleted_rows.clear()
            self._deleted_df_version = self._df_version
            self._deleted_title = None
        if self._deleted_title != title:
            self._deleted_keys.clear()
            self._deleted_rows.clear()
            self._deleted_title = title
        self._pending_rect = None

    def _apply_temp_deletions(self, df, title):
        """從待繪資料中移除暫時刪除的點。"""
        self._ensure_delete_state()
        if not self._deleted_keys or "_src_index" not in df.columns:
            return df
        mask = self._point_keys(df).isin(self._deleted_keys)
        if not mask.any():
            return df
        return df.loc[~mask].copy()

    def _create_selector(self):
        """在 ax.clear() 之後重建 RectangleSelector（clear 會移除其 artist）。"""
        from matplotlib.widgets import RectangleSelector

        self._destroy_selector()
        self._selector = RectangleSelector(
            self.ax,
            self._on_select_rect,
            useblit=False,
            button=[1],
            minspanx=5,
            minspany=5,
            spancoords="pixels",
            interactive=True,
        )
        self._selector.set_active(bool(self.delete_mode_var.get()))

    def _destroy_selector(self):
        if getattr(self, "_selector", None) is not None:
            try:
                self._selector.set_active(False)
                self._selector.set_visible(False)
            except Exception:
                pass
            self._selector = None

    def _toggle_delete_mode(self):
        self._ensure_delete_state()
        on = bool(self.delete_mode_var.get())
        if on:
            self._create_selector()
        else:
            self._destroy_selector()
            self._pending_rect = None
        self._update_deleted_label()
        self.canvas.draw_idle()

    def _on_select_rect(self, eclick, erelease):
        if None in (eclick.xdata, eclick.ydata, erelease.xdata, erelease.ydata):
            return
        x0, x1 = sorted((float(eclick.xdata), float(erelease.xdata)))
        y0, y1 = sorted((float(eclick.ydata), float(erelease.ydata)))
        self._pending_rect = (x0, x1, y0, y1)
        self._update_deleted_label()

    def _on_scatter_key_press(self, event):
        if event.key in ("delete", "del"):
            self._delete_selected_points()
        elif event.key == "escape":
            self._cancel_pending_rect()

    def _delete_selected_points(self, event=None):
        """把目前框選矩形內的點加入暫時刪除集合並重繪。"""
        self._ensure_delete_state()
        if not self.delete_mode_var.get():
            return
        df = self._scatter_plot_df
        if self._pending_rect is None or df is None or df.empty:
            return

        x0, x1, y0, y1 = self._pending_rect
        mask = (
            (df["x_plot"] >= x0) & (df["x_plot"] <= x1)
            & (df["y_plot"] >= y0) & (df["y_plot"] <= y1)
        )
        removed = df.loc[mask]
        self._pending_rect = None
        if self._selector is not None:
            self._selector.set_visible(False)

        if removed.empty:
            self._update_deleted_label()
            self.canvas.draw_idle()
            return

        title = self.selected_title.get()
        self._deleted_keys.update(self._point_keys(removed).tolist())
        prev = self._deleted_rows.get(title)
        self._deleted_rows[title] = removed if prev is None else pd.concat([prev, removed], ignore_index=True)
        self.request_draw()

    def _cancel_pending_rect(self, event=None):
        self._ensure_delete_state()
        self._pending_rect = None
        if self._selector is not None:
            self._selector.set_visible(False)
        self._update_deleted_label()
        self.canvas.draw_idle()

    def _restore_deleted_points(self):
        """「恢復刪除」按鈕：清空暫時刪除集合。"""
        self._ensure_delete_state()
        self._deleted_keys.clear()
        self._deleted_rows.clear()
        self._pending_rect = None
        if self._selector is not None:
            self._selector.set_visible(False)
        self.request_draw()

    def _update_deleted_label(self):
        if not hasattr(self, "deleted_count_label"):
            return
        self._ensure_delete_state()
        n = len(self._deleted_keys)
        if self._pending_rect is not None:
            text = "框選完成：按 Del 刪除，Esc 取消"
            color = "red"
        elif n:
            text = f"已暫時刪除 {n} 點（變更 title 自動恢復）"
            color = "firebrick"
        else:
            text = "勾選後可用滑鼠框選，按 Del 刪除"
            color = "gray"
        self.deleted_count_label.config(text=text, fg=color)

    def _scatter_stats_and_plot(
        self, ax: plt.Axes, df_merged: pd.DataFrame, setting: Setting,
        hue_col_override: Optional[str] = None,
    ) -> Tuple[List[Dict[str, Any]], str, List[Any], Dict[Any, Any], pd.DataFrame]:
        title = setting.title
        xlabel = setting.xlabel
        ylabel = setting.ylabel

        do_corner = setting.do_corner
        target_x = list(setting.target_x)
        target_y = list(setting.target_y)

        # log filter
        dfp = df_merged
        if setting.log_x:
            dfp = dfp[dfp["x_plot"] > 0]
        if setting.log_y:
            dfp = dfp[dfp["y_plot"] > 0]
        if dfp.empty:
            ax.clear()
            ax.text(0.5, 0.5, "No data after filtering", ha="center", va="center")
            return [], "GroupName", [], {}, dfp.copy()

        # 根據 GUI 設定決定使用原本 GroupName，
        # 或使用 GroupName-center / GroupName-edge
        if hue_col_override and hue_col_override in dfp.columns:
            # reference group 分組呈現：直接用指定欄位
            hue_col = hue_col_override
            hue_order = sorted(dfp[hue_col].astype(str).unique().tolist())
            dfp = dfp[dfp[hue_col].isin(hue_order)].copy()
        else:
            dfp, hue_col, hue_order = self._apply_radius_grouping(
                dfp,
                base_hue_col="GroupName"
            )

            dfp = dfp[dfp[hue_col].isin(hue_order)].copy()

        # palette
        num_items = len(hue_order)

        if self.color_vars:
            base_colors = [v.get() for v in self.color_vars]
        else:
            base_colors = list(DEFAULT_COLORS)

        if not base_colors:
            base_colors = ["gray"]

        # 顏色不足時循環使用
        palette_colors = [
            base_colors[i % len(base_colors)]
            for i in range(num_items)
        ]

        color_dict = dict(zip(hue_order, palette_colors))

        # ---- stats：groupby 一次算完（快） ----
        gb = dfp.groupby(hue_col, dropna=False)
        stat_df = gb.agg(
            x_median=("x_plot", "median"),
            x_mean=("x_plot", "mean"),
            x_std=("x_plot", lambda s: float(np.std(s.to_numpy(dtype=float), ddof=1)) if s.notna().sum() > 1 else 0.0),
            y_median=("y_plot", "median"),
            y_mean=("y_plot", "mean"),
            y_std=("y_plot", lambda s: float(np.std(s.to_numpy(dtype=float), ddof=1)) if s.notna().sum() > 1 else 0.0),
            N_points=("x_plot", "count"),
        ).reset_index().rename(columns={hue_col: "Group"})

        # target index 你原本用 corner -> 0 else 1
        target_index = 0 if do_corner else 1
        tgt_x = target_x[target_index] if target_index < len(target_x) else np.nan
        tgt_y = target_y[target_index] if target_index < len(target_y) else np.nan

        stat_df["x_med_vs_target"] = stat_df["x_median"] - tgt_x if not pd.isna(tgt_x) else np.nan
        stat_df["y_med_vs_target"] = stat_df["y_median"] - tgt_y if not pd.isna(tgt_y) else np.nan

        stats_rows: List[Dict[str, Any]] = stat_df.to_dict(orient="records")

        # ---- plot scatter（matplotlib 原生，通常更快）----
        ax.clear()
        s_value = float(self.scatter_s_var.get())
        show_median = bool(self.show_median_var.get())
        _edge_var = getattr(self, "marker_edge_var", None)
        show_marker_edge = True if _edge_var is None else bool(_edge_var.get())
        marker_edge_kwargs = (
            {"edgecolors": "black", "linewidths": 0.6}
            if show_marker_edge
            else {"edgecolors": "none", "linewidths": 0.0}
        )

        handles: List[Any] = []
        labels: List[str] = []

        if show_median:
            # 以 wafer median 繪點，但 legend 仍只顯示 group
            # 必須同時依 lot_wafer 和目前 hue 分組，
            # 否則 center / edge 會重新混合
            wafer_med = (
                dfp.groupby(
                    ["lot_wafer", hue_col],
                    dropna=False,
                    observed=False
                )
                .agg(
                    x_plot=("x_plot", "median"),
                    y_plot=("y_plot", "median"),
                )
                .reset_index()
            )

            for g in hue_order:
                sub = wafer_med[wafer_med[hue_col] == g]
                if sub.empty:
                    continue

                ax.scatter(
                    sub["x_plot"],
                    sub["y_plot"],
                    s=s_value,
                    c=color_dict.get(g, "gray"),
                    alpha=0.9,
                    **marker_edge_kwargs,
                )

                handles.append(
                    mlines.Line2D(
                        [],
                        [],
                        color=color_dict.get(g, "gray"),
                        marker="o",
                        linestyle="None",
                        markersize=(s_value ** 0.5),
                        label=str(g)
                    )
                )
                labels.append(str(g))
        else:
            for g in hue_order:
                sub = dfp[dfp[hue_col] == g]
                if sub.empty:
                    continue
                ax.scatter(sub["x_plot"], sub["y_plot"], s=s_value,
                           c=color_dict.get(g, "gray"), alpha=0.9,
                           **marker_edge_kwargs)
                handles.append(mlines.Line2D([], [], color=color_dict.get(g, "gray"), marker="o",
                                             linestyle="None", markersize=(s_value ** 0.5), label=str(g)))
                labels.append(str(g))

        # ---- target drawing（加入 4 個點的例外自動判斷）----
        sc0 = None
        sc2 = None
        _tgt_var = getattr(self, "target_color_var", None)
        target_color = _tgt_var.get() if _tgt_var is not None else "lime"
        target_line_styles = [
            {"color": "gray", "linestyle": "--", "linewidth": 2},
            {"color": "DimGray", "linestyle": "-", "linewidth": 2.5},
            {"color": "Orange", "linestyle": ":", "linewidth": 3},
        ]
        group_markers = ["^", None, "^"]

        # 新增：動態判斷 group_size
        total_pts = len(target_x)
        if total_pts in [4, 8, 12]:
            current_group_size = 4
        else:
            current_group_size = 3

        groups = chunk_points(target_x, target_y, group_size=current_group_size, drop_incomplete=False)

        for gi, (gx, gy) in enumerate(groups):
            style = target_line_styles[gi] if gi < len(target_line_styles) else target_line_styles[-1]
            m = group_markers[gi] if gi < len(group_markers) else None
            gx = np.asarray(gx, float)
            gy = np.asarray(gy, float)
            mask = (~np.isnan(gx)) & (~np.isnan(gy))
            gx2, gy2 = gx[mask], gy[mask]
            if gx2.size == 0:
                continue

            if m:
                label = "Target" if gi == 0 else ("TV2 long term" if gi == 2 else None)
                sc_i = ax.scatter(
                    gx2, gy2,
                    color=(target_color if do_corner else style.get("color", "gray")),
                    s=150, edgecolor="black", marker=m,
                    label=label, zorder=10
                )
                if gi == 0:
                    sc0 = sc_i
                elif gi == 2:
                    sc2 = sc_i

            if gx2.size >= 2:
                ax.plot(gx2, gy2, zorder=9, **style)

        if sc0 is not None:
            handles.append(sc0)
            labels.append("Target")
        if sc2 is not None:
            handles.append(sc2)
            labels.append("TV2 long term")

        # ---- corner drawing + in/out ----
        if do_corner and setting.corner_x and setting.corner_y:
            corner_colors = [v.get() for v in getattr(self, "corner_box_colors", [])]
            corner_widths = []
            for w in getattr(self, "corner_box_widths", []):
                try:
                    corner_widths.append(max(0.1, float(w.get())))
                except (TypeError, ValueError):
                    corner_widths.append(2.0)

            def _box_style(idx):
                color = corner_colors[idx] if idx < len(corner_colors) else (
                    "red" if idx == 0 else "gray")
                width = corner_widths[idx] if idx < len(corner_widths) else 2.0
                return color, width

            first_color, first_width = _box_style(0)
            corner_handle = mlines.Line2D([], [], color=first_color,
                                          linestyle="-", linewidth=first_width,
                                          label="Corner")
            handles.append(corner_handle)
            labels.append("Corner")

            corner_x = list(setting.corner_x)
            corner_y = list(setting.corner_y)

            n_pts = len(corner_x)
            n_boxes = n_pts // 4
            pts = dfp[["x_plot", "y_plot"]].to_numpy()
            n_total = len(dfp)

            for box_idx in range(n_boxes):
                start = box_idx * 4
                end = start + 4
                box_x = corner_x[start:end]
                box_y = corner_y[start:end]
                if len(box_x) < 3 or len(box_y) < 3:
                    continue
                color, linewidth = _box_style(box_idx)
                box_points = np.column_stack([box_x, box_y])
                box_closed = np.vstack([box_points, box_points[0]])
                ax.plot(box_closed[:, 0], box_closed[:, 1], color=color, linewidth=linewidth)
                if box_idx == 0 and n_total > 0:
                    box_path = Path(box_points)
                    inside_mask = box_path.contains_points(pts, radius=-1e-3)
                    n_in = int(inside_mask.sum())
                    n_out = n_total - n_in
                    pct_in = n_in / n_total * 100 if n_total else 0.0
                    ax.text(0.02, 0.98, f"In: {n_in} Out: {n_out} = {pct_in:.2f}%",
                            transform=ax.transAxes, fontsize=12, color=color, va="top", ha="left")

        # ---- labels / scales / legend ----
        ax.set_xlabel(xlabel, fontsize=self.label_size_var.get(), fontfamily="Calibri")
        ax.set_ylabel(ylabel, fontsize=self.label_size_var.get(), fontfamily="Calibri")
        ax.tick_params(axis="x", labelsize=self.tick_size_var.get())
        ax.tick_params(axis="y", labelsize=self.tick_size_var.get())
        if setting.log_x:
            ax.set_xscale("log")
        if setting.log_y:
            ax.set_yscale("log")

        if handles:
                    fig = ax.figure
                    fig_width = fig.get_size_inches()[0]
                    dpi = fig.dpi
                    item_width = float(self.legend_item_width_var.get())
                    max_ncol = max(1, int(fig_width * dpi / item_width))
                    ncol_setting = int(self.legend_ncol_var.get())
                    ncol = min(len(handles), max_ncol) if ncol_setting <= 0 else min(len(handles), ncol_setting)
                    legend_loc = str(self.legend_loc_var.get())

                    legend_kwargs = dict(
                        handles=handles,
                        labels=labels,
                        title="",
                        loc=legend_loc,
                        ncol=ncol,
                        frameon=False,
                        fontsize=self.legend_size_var.get(),
                    )
                    if legend_loc == "upper center":
                        legend_kwargs["bbox_to_anchor"] = (
                            0.5,
                            float(self.legend_y_var.get()),
                        )
                    ax.legend(**legend_kwargs)

        ax.set_title(f"{title}", y=float(self.legend_y_var.get()),
                     fontsize=self.title_size_var.get(), fontfamily="Calibri", fontweight="bold",
                     color="black")

        # ---- regression（保留原邏輯：逐 group polyfit）----
        regression_results = []
        if bool(self.reg_var.get()):
            target_index = 0 if do_corner else 1
            gb_key = hue_col
            for i, (gname, group) in enumerate(dfp.groupby(gb_key)):
                if len(group) < 2:
                    continue
                x = group["x_plot"].astype(float)
                y = group["y_plot"].astype(float)
                if x.isnull().any() or y.isnull().any():
                    continue
                x_vals = np.array([x.min(), x.max()])
                color = color_dict.get(gname, "black")

                try:
                    target_y_val = target_y[target_index] if target_index < len(target_y) else np.nan
                    target_x_val = target_x[target_index] if target_index < len(target_x) else np.nan

                    result = regression_result(
                        x,
                        y,
                        log_x=setting.log_x,
                        log_y=setting.log_y,
                        target_x=target_x_val,
                        target_y=target_y_val,
                    )

                    a = result["slope"]
                    b = result["intercept"]

                    vt_at_target = result["x_at_target_y"]
                    ion_at_target = result["y_at_target_x"]

                    x_vals = np.array(
                        [x.min(), x.max()],
                        dtype=float,
                    )

                    fit_x_vals = (
                        np.log10(x_vals)
                        if setting.log_x else x_vals
                    )
                    fit_y_vals = a * fit_x_vals + b

                    y_vals = (
                        10 ** fit_y_vals
                        if setting.log_y else fit_y_vals
                    )

                    x_formula_name = (
                        "log₁₀(x)" if setting.log_x else "x"
                    )
                    y_formula_name = (
                        "log₁₀(y)" if setting.log_y else "y"
                    )

                    formula = (
                        f"{gname}\n"
                        f"{y_formula_name} = "
                        f"{a:.3f}·{x_formula_name} + {b:.3g}"
                    )

                    delta_vt = vt_at_target - target_x_val if (pd.notna(vt_at_target) and pd.notna(target_x_val)) else np.nan

                    degrade_boost_str = ""
                    if pd.notna(ion_at_target) and pd.notna(target_y_val) and target_y_val != 0:
                        if setting.log_y:
                            ratio = ion_at_target / target_y_val
                            degrade_boost_str = f"{ratio:.2f} X"
                        else:
                            pct = ((ion_at_target - target_y_val) / target_y_val) * 100.0
                            if pct > 0:
                                degrade_boost_str = f"+{pct:.2f} %"
                            else:
                                degrade_boost_str = f"{pct:.2f} %"
                    else:
                        degrade_boost_str = "NaN"

                    regression_results.append({
                        "Title": title, "Group": gname,
                        "slope": a, "intercept": b,
                        "VT_at_Target_ION": vt_at_target,
                        "Target_VT": target_x_val,
                        "Delta_VT": delta_vt,
                        "ION_at_Target_VT": ion_at_target,
                        "Degrade_Boost_Pct": degrade_boost_str
                    })

                    ax.plot(x_vals, y_vals, color=color, linewidth=2, label=f"Trend ({gname})")
                    if not self.hide_formula_var.get():
                        x_text = 0.98
                        y_text_ax = max(0.05, 0.96 - i * 0.1)
                        ax.text(x_text, y_text_ax, formula, color=color, fontsize=10,
                                va="top", ha="right", transform=ax.transAxes)
                except Exception:
                    continue

        if regression_results:
            reg_map = {(r["Title"], r["Group"]): r for r in regression_results}
            for row in stats_rows:
                key = (title, row.get("Group"))
                reg = reg_map.get(key)
                if reg:
                    row.update(reg)
                else:
                    row.update({"slope": None, "intercept": None, "VT_at_Target_ION": None,
                                "Target_VT": None, "Delta_VT": None,
                                "ION_at_Target_VT": None, "Degrade_Boost_Pct": None})
        else:
            for row in stats_rows:
                row.update({"slope": None, "intercept": None, "VT_at_Target_ION": None,
                            "Target_VT": None, "Delta_VT": None,
                            "ION_at_Target_VT": None, "Degrade_Boost_Pct": None})

        ax.grid(False)
        ax.spines["right"].set_visible(False)
        ax.spines["top"].set_visible(False)

        top_for_axes = min(1.0, float(self.legend_y_var.get()) + 0.15)
        ax.figure.tight_layout(rect=[0, 0, 1, top_for_axes])

        return stats_rows, hue_col, hue_order, color_dict, dfp.copy()
