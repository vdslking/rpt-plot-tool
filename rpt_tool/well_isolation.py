# -*- coding: utf-8 -*-
from __future__ import annotations

import re

import math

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

from matplotlib.collections import (
   LineCollection,
   PolyCollection,
)

from matplotlib.transforms import blended_transform_factory
from matplotlib.transforms import ScaledTranslation
from matplotlib.transforms import Affine2D, Bbox

import matplotlib.ticker as mticker

from matplotlib.artist import Artist
from matplotlib import cbook
from matplotlib.text import Text
from matplotlib.font_manager import FontProperties
from matplotlib.backends.backend_agg import RendererAgg, get_hinting_flag

from .clipboard import copy_fig_to_clipboard_windows

# Empty cell 時 share one empty ndarray（只 read，never modified）
_EMPTY_VALUES = np.array([], dtype=float)

# ------------------------------------------------------------
# Batched text rendering
# 大量同風格文字（stats / x tick labels，可達數萬個 Text artist）
# 改用「每個唯一文字列只 rasterize 一次成 alpha bitmap，之後 blit」，
# 輸出與逐個 matplotlib Text 逐像素相同（Agg renderer 下）。
# 非 Agg renderer（存 PDF/SVG 等）自動退回逐個 Text 繪製。
# ------------------------------------------------------------
_TEXT_BLIT_CACHE: Dict[tuple, Optional[tuple]] = {}


def _text_bitmap(prop, line, angle, dpi, antialiased):
   """Rasterize *line* once (already rotated by *angle*) into an alpha bitmap.

   Blit rule（與 RendererAgg.draw_text 完全一致）：
   agg.draw_text_image(alpha, x_r + off_col, y_r + 1 + off_row + H, 0, gc)
   其中 x_r / y_r 是 draw_text 取整後的座標（+1 之前）。
   回傳 None 表示該文字列不產生任何像素。
   """
   key = (line, angle, float(dpi), float(prop.get_size()),
          tuple(prop.get_family()), antialiased)
   ent = _TEXT_BLIT_CACHE.get(key)
   if ent is not None:
      return ent

   margin = 32
   ent = None
   for _attempt in range(4):
      # buffer 依文字實際寬高（含旋轉）決定，避免長文字被裁切。
      # 旋轉後墨跡相對 anchor 的延伸方向隨角度改變，
      # 以四角變換求 col/row offset 範圍後再定位 anchor。
      meas = RendererAgg(64, 64, dpi)
      w_px, h_px, _ = meas.get_text_width_height_descent(line, prop, False)
      rad = math.radians(angle)
      cos_t, sin_t = math.cos(rad), math.sin(rad)
      col_offs = [0.0, w_px * cos_t, -h_px * sin_t,
                  w_px * cos_t - h_px * sin_t]
      row_offs = [0.0, -w_px * sin_t, -h_px * cos_t,
                  -w_px * sin_t - h_px * cos_t]
      cmin, cmax = min(col_offs), max(col_offs)
      rmin, rmax = min(row_offs), max(row_offs)
      buf_w = int(math.ceil(cmax - cmin)) + 4 * margin
      buf_h = int(math.ceil(rmax - rmin)) + 4 * margin
      cap = RendererAgg(buf_w, buf_h, dpi)
      font = cap._prepare_font(prop)
      font.set_text(line, 0.0, flags=get_hinting_flag())
      font.draw_glyphs_to_bitmap(antialiased=antialiased)
      d = font.get_descent() / 64.0
      xo, yo = font.get_bitmap_offset()
      xo /= 64.0
      yo /= 64.0
      xd = d * sin_t
      yd = d * cos_t
      ox = 2 * margin - cmin
      oy = buf_h - 2 * margin - rmax
      x_cap = round(ox + xo + xd)
      y_cap = round(oy + yo + yd) + 1
      gc = cap.new_gc()
      gc.set_foreground((0.0, 0.0, 0.0, 1.0))
      gc.set_alpha(None)
      gc.set_clip_rectangle(None)
      gc.set_antialiased(antialiased)
      cap._renderer.draw_text_image(font, x_cap, y_cap, angle, gc)
      arr = np.asarray(cap.buffer_rgba())[..., 3]
      ys, xs = np.where(arr > 0)
      if len(ys) == 0:
         ent = None
         break
      r0, r1 = int(ys.min()), int(ys.max())
      c0, c1 = int(xs.min()), int(xs.max())
      # bitmap 被 buffer 邊緣裁到 → 放大 margin 重捕
      if r0 == 0 or c0 == 0 or r1 >= arr.shape[0] - 1 or c1 >= arr.shape[1] - 1:
         margin *= 2
         continue
      alpha = np.ascontiguousarray(arr[r0:r1 + 1, c0:c1 + 1])
      H = r1 - r0 + 1
      ent = (alpha, H, c0 - x_cap, r0 - y_cap, d, xo, yo)
      break

   if len(_TEXT_BLIT_CACHE) > 200000:
      _TEXT_BLIT_CACHE.clear()
   _TEXT_BLIT_CACHE[key] = ent
   return ent


class BatchedTextArtist(Artist):
   """大量同風格文字以快取 alpha bitmap blit 繪製的 Artist。

   與逐個 ax.text(...) 的差異只在繪製方式；座標、對齊、旋轉、
   bbox（供 bbox_inches="tight" 使用）皆複刻 matplotlib Text 行為。
   """

   def __init__(self, xs, ys, labels, font_size, ha="left", va="baseline",
                rotation=0.0, color="black", antialiased=True):
      super().__init__()
      self._xs = np.asarray(xs, dtype=float)
      self._ys = np.asarray(ys, dtype=float)
      self._labels = list(labels)
      self._prop = FontProperties(size=font_size)
      self._ha = ha
      self._va = va
      self._rotation = float(rotation)
      self._color = color
      self._antialiased = antialiased
      self._layout_cache: Dict[tuple, tuple] = {}
      self.set_clip_on(False)

   def _layout(self, renderer, label):
      """複刻 Text._get_layout（固定 ha/va/rotation，無 anchor 模式）。"""
      key = (label, renderer.dpi)
      ent = self._layout_cache.get(key)
      if ent is not None:
         return ent
      prop = self._prop
      lines = label.split("\n")
      _, lp_h, lp_d = renderer.get_text_width_height_descent(
         "lp", prop, ismath=False)
      linespacing = 1.2
      min_dy = (lp_h - lp_d) * linespacing
      ws, ys_ = [], []
      thisy = 0.0
      baseline = 0.0
      d = 0.0
      for i, line in enumerate(lines):
         if line:
            w, h, d = renderer.get_text_width_height_descent(
               line, prop, ismath=False)
         else:
            w = h = d = 0
         h = max(h, lp_h)
         d = max(d, lp_d)
         ws.append(w)
         baseline = (h - d) - thisy
         if i == 0:
            thisy = -(h - d)
         else:
            thisy -= max(min_dy, (h - d) * linespacing)
         ys_.append(thisy)
         thisy -= d
      descent = d
      width = max(ws)
      ymin = ys_[-1] - descent
      M = Affine2D().rotate_deg(self._rotation)
      corners = M.transform(np.array([(0.0, ymin), (0.0, 0.0),
                                      (width, 0.0), (width, ymin)]))
      rxmin, rxmax = corners[:, 0].min(), corners[:, 0].max()
      rymin, rymax = corners[:, 1].min(), corners[:, 1].max()
      halign, valign = self._ha, self._va
      if halign == "center":
         offsetx = (rxmin + rxmax) / 2
      elif halign == "right":
         offsetx = rxmax
      else:
         offsetx = rxmin
      if valign == "center":
         offsety = (rymin + rymax) / 2
      elif valign == "top":
         offsety = rymax
      elif valign == "baseline":
         offsety = ymin + descent
      elif valign == "center_baseline":
         height = rymax - rymin
         offsety = ymin + height - baseline / 2.0
      else:
         offsety = rymin
      # multi-alignment 未指定時跟隨 ha（Text._get_multialignment）
      if halign == "center":
         offset_layout = [(width / 2 - w / 2, y) for w, y in zip(ws, ys_)]
      elif halign == "right":
         offset_layout = [(width - w, y) for w, y in zip(ws, ys_)]
      else:
         offset_layout = [(0.0, y) for y in ys_]
      xys = M.transform(np.array(offset_layout)) - (offsetx, offsety)
      bbox = Bbox.from_bounds(rxmin - offsetx, rymin - offsety,
                              rxmax - rxmin, rymax - rymin)
      ent = (tuple((lines[i], float(xys[i, 0]), float(xys[i, 1]))
                   for i in range(len(lines))), bbox)
      self._layout_cache[key] = ent
      return ent

   def get_window_extent(self, renderer=None, dpi=None):
      fig = self.get_figure(root=True)
      if renderer is None:
         renderer = fig._get_renderer()
      if dpi is None:
         dpi = fig.dpi
      trans = self.get_transform()
      boxes = []
      for i, label in enumerate(self._labels):
         if not label:
            continue
         x, y = trans.transform((self._xs[i], self._ys[i]))
         if not (np.isfinite(x) and np.isfinite(y)):
            continue
         _, bbox = self._layout(renderer, label)
         boxes.append(bbox.translated(x, y))
      if not boxes:
         return Bbox.unit()
      return Bbox.union(boxes)

   def get_tightbbox(self, renderer=None):
      # ax.text 預設 clip_on=False → tight bbox 即 window extent
      return self.get_window_extent(renderer)

   def draw(self, renderer):
      if not self._labels:
         return
      if type(renderer).__name__ != "RendererAgg":
         self._draw_fallback(renderer)
         return
      trans = self.get_transform()
      canvasw, canvash = renderer.get_canvas_width_height()
      pts = trans.transform(np.column_stack([self._xs, self._ys]))
      gc = renderer.new_gc()
      gc.set_foreground(self._color)
      gc.set_alpha(None)
      gc.set_clip_rectangle(None)
      gc.set_antialiased(self._antialiased)
      angle = self._rotation
      sin_ = math.sin(math.radians(angle))
      cos_ = math.cos(math.radians(angle))
      flip = renderer.flipy()
      agg = renderer._renderer
      for i in range(len(self._labels)):
         px, py = pts[i]
         if not (np.isfinite(px) and np.isfinite(py)):
            continue
         label = self._labels[i]
         if not label:
            continue
         layout, _ = self._layout(renderer, label)
         if any(cbook.is_math_text(line) for line, _, _ in layout):
            self._fallback_text(i, label).draw(renderer)
            continue
         for line, ox, oy in layout:
            if not line:
               continue
            ent = _text_bitmap(self._prop, line, angle,
                               renderer.dpi, self._antialiased)
            if ent is None:
               continue
            alpha, H, off_col, off_row, d, xo, yo = ent
            x = round(px + ox + xo + d * sin_)
            y = py + oy
            if flip:
               y = canvash - y
            y = round(y + yo + d * cos_)
            agg.draw_text_image(alpha, x + off_col,
                                y + 1 + off_row + H, 0, gc)
      gc.restore()
      self.stale = False

   def _fallback_text(self, index, label):
      t = Text(
         self._xs[index], self._ys[index], label,
         figure=self.get_figure(root=True),
         fontproperties=FontProperties(size=self._prop.get_size()),
         ha=self._ha, va=self._va, rotation=self._rotation)
      t.set_transform(self.get_transform())
      t.set_clip_on(False)
      t.set_zorder(self.get_zorder())
      return t

   def _draw_fallback(self, renderer):
      for i, label in enumerate(self._labels):
         if label:
            self._fallback_text(i, label).draw(renderer)
      self.stale = False


class WellIsolationMixin:
   def _parse_well_iso_column(self, col: str):
       """
       通用解析：
         <MEASURE>_<RULE TOKENS...>_<X TOKENS...>
       RULE = 第一個包含 point( like p105/2p565/n0p016/ACTWx0p641/Pp618 ) token 之前
       X = 從第一個包含 point token 開始到結尾（做 categorical X 軸）
       """
       if "_" not in col:
           return None

       measure, rest = col.split("_", 1)
       measure = measure.strip()
       if not measure or not rest:
           return None

       tokens = rest.split("_")
       if len(tokens) < 1:
           return None

       # 解析 token 內的 point（支援 n0p016、2p565、p105、以及嵌在字串內 ACTWx0p641 / Pp618）
       # 回傳： (has_point, replaced_token, numeric_values_in_token)
       def normalize_token(tok: str):
           numeric_vals = []
           # === 例外：這些是命名縮寫，不是小數點 ===
           # MVintra 的 p2p = plus-to-plus（不要被 parse 成 0.2）
           NON_POINT_TOKENS = {
               "p2p",   # plus-to-plus
               # 下面這些你清單裡也常出現，通常是拓樸縮寫，也建議一起保護
               "n2n",
               "n2pw",
               "p2nw",
           }
           if tok.lower() in NON_POINT_TOKENS:
               return (False, tok, [])
           def repl(m):
               # n 或 - 代表負
               neg = m.group("neg")
               int_part = m.group("int") or "0"
               frac_part = m.group("frac")

               ip = int(int_part) if int_part != "" else 0
               fp = int(frac_part)
               denom = 10 ** len(frac_part)
               val = ip + fp / denom
               if neg and neg.lower() in ("n", "-"):
                   val = -val

               numeric_vals.append(val)

               # 保留原本小數位數
               s = f"{abs(val):.{len(frac_part)}f}"
               return f"-{s}" if val < 0 else s

           pattern = re.compile(r"(?P<neg>n|-)?(?P<int>\d*)p(?P<frac>\d+)(?!p)", re.IGNORECASE)
           new_tok, n = pattern.subn(repl, tok)
           return (n > 0), new_tok, numeric_vals

       # 找第一個「包含 point」的 token index
       first_idx = None
       norm_cache = []
       for i, t in enumerate(tokens):
           has_p, new_t, nums = normalize_token(t)
           norm_cache.append((has_p, new_t, nums))
           if first_idx is None and has_p:
               first_idx = i

       if first_idx is None:
           # 沒有任何 point，先略過（或你要納入也可以再加規則）
           return None

       rule = "_".join(tokens[:first_idx]).strip()
       if not rule:
           return None

       x_tokens_norm = [norm_cache[i][1] for i in range(first_idx, len(tokens))]
       x_label = "_".join(x_tokens_norm)

       # sort_key：把 x_tokens 裡所有數字依序串起來，再加上 x_label 做 tie-break
       nums_all = []
       for i in range(first_idx, len(tokens)):
           nums_all.extend(norm_cache[i][2])

       MAX_NUM = 4  # 你可視情況加大，例如 6；通常 4 已夠用
       pad = [float("inf")] * MAX_NUM
       for k, v in enumerate(nums_all[:MAX_NUM]):
           pad[k] = float(v)

       sort_key = (len(nums_all), pad[0], pad[1], pad[2], pad[3], x_label)

       return {
           "measure": measure,
           "rule": rule,
           "x_label": x_label,
           "sort_key": sort_key,
           "col": col,
       }

   def _build_well_iso_index(self):
       """
       index:
         rule -> measure -> list of dict(x_label, sort_key, col)
       """
       index = {}
       for col in self.df_output.columns:
           info = self._parse_well_iso_column(str(col))
           if not info:
               continue
           rule = info["rule"]
           meas = info["measure"]
           index.setdefault(rule, {}).setdefault(meas, []).append(
               {"x_label": info["x_label"], "sort_key": info["sort_key"], "col": info["col"]}
           )

       # measure 內依 sort_key 排序
       for rule, m_map in index.items():
           for meas, lst in m_map.items():
               lst.sort(key=lambda d: d["sort_key"])
       return index

   def _well_iso_numeric_array(self, col: str) -> np.ndarray:
       """
       欄位後 float ndarray 快取。
       key = (_df_version, col)，reload / import MAP 後自动失效。
       避免每 Group × Measure × X label 再呼叫 pd.to_numeric。
       """
       version = getattr(self, "_df_version", 0)

       cache = getattr(self, "_well_iso_numeric_cache", None)

       if not isinstance(cache, dict) or cache.get("version") != version:
           cache = {"version": version, "arrays": {}}
           self._well_iso_numeric_cache = cache

       arrays = cache["arrays"]
       array = arrays.get(col)

       if array is not None:
           return array

       series = self.df_output[col]

       # 已 numeric dtype 時只 take ndarray，no Python-level conversion
       if pd.api.types.is_numeric_dtype(series.dtype):
           array = np.asarray(series, dtype=float)
       else:
           array = pd.to_numeric(
               series,
               errors="coerce",
           ).to_numpy(dtype=float)

       arrays[col] = array
       return array

   def _well_iso_group_rows(self, hue_col: str):
       """
       groupby 後只算一次：
         order:     Group 依首次出现顺序（same as groupby(sort=False)）
         index_map: Group -> row position ndarray
       """
       version = getattr(self, "_df_version", 0)

       cache = getattr(self, "_well_iso_group_cache", None)

       if (
           not isinstance(cache, dict)
           or cache.get("version") != version
           or cache.get("hue_col") != hue_col
       ):
           grouped = self.df_output.groupby(
               hue_col,
               sort=False,
               dropna=True,
           )

           cache = {
               "version": version,
               "hue_col": hue_col,
               "order": list(grouped.groups.keys()),
               "index_map": dict(grouped.indices),
           }
           self._well_iso_group_cache = cache

       return cache["order"], cache["index_map"]

   def _well_iso_cells(
       self,
       rule: str,
       hue_col: str,
       measures: List[str],
       selected_groups=None,
   ) -> Dict[str, Any]:
       """
       建立 Well Isolation 資料快取，圖表後统计 table 共用同一计算：

         groups:           raw data 有之的 Group（依出现顺序）
         x_labels:         X label 依 sort_key 排序
         measure_columns:  measure -> {x_label: column}
         values:           (group, measure, x_label) -> filtered ndarray

       IOF 系列：absolute value，0 或 negative 後 drop。
       Empty cell 時 share one empty ndarray（只 read，never modified）。
       """
       version = getattr(self, "_df_version", 0)

       selected_key = (
           None
           if selected_groups is None
           else tuple(
               sorted(str(group) for group in selected_groups)
           )
       )

       cache_key = (
           version,
           str(rule),
           str(hue_col),
           tuple(measures),
           selected_key,
       )

       cached = getattr(self, "_well_iso_cell_cache", None)

       if isinstance(cached, dict) and cached.get("key") == cache_key:
           return cached["result"]

       empty_result = {
           "groups": [],
           "x_labels": [],
           "measure_columns": {},
           "values": {},
       }

       if (
           self.df_output is None
           or self.df_output.empty
           or hue_col not in self.df_output.columns
       ):
           return empty_result

       if not hasattr(self, "_well_iso_index") or self._well_iso_index is None:
           self._well_iso_index = self._build_well_iso_index()

       rule_map = self._well_iso_index.get(rule, {})

       if not rule_map:
           return empty_result

       # ------------------------------------------------------------
       # X label 顺序（依 sort_key）
       # ------------------------------------------------------------
       x_label_to_sort = {}

       for meas in measures:
           for item in rule_map.get(meas, []):
               x_label = item.get("x_label")
               sort_key = item.get("sort_key")

               if x_label is None:
                   continue

               if x_label not in x_label_to_sort:
                   x_label_to_sort[x_label] = sort_key
               else:
                   # 避免 sort_key 為 None 時出錯
                   old_key = x_label_to_sort[x_label]

                   if old_key is None:
                       x_label_to_sort[x_label] = sort_key
                   elif sort_key is not None and sort_key < old_key:
                       x_label_to_sort[x_label] = sort_key

       x_labels_sorted = sorted(
           x_label_to_sort.keys(),
           key=lambda x: (
               x_label_to_sort[x] is None,
               x_label_to_sort[x],
           ),
       )

       # ------------------------------------------------------------
       # 建立每个 measure 的 x_label -> column
       # ------------------------------------------------------------
       measure_columns = {}

       for meas in measures:
           x_to_col = {}

           for item in rule_map.get(meas, []):
               x_label = item.get("x_label")
               col = item.get("col")

               if (
                   x_label is not None
                   and col in self.df_output.columns
               ):
                   x_to_col[x_label] = col

           measure_columns[meas] = x_to_col

       # ------------------------------------------------------------
       # 建立 cell values（cached ndarray + row index）
       # ------------------------------------------------------------
       group_order, group_index_map = self._well_iso_group_rows(hue_col)

       selected_group_set = (
           None
           if selected_groups is None
           else set(selected_groups)
       )

       values: Dict[Tuple[Any, str, str], np.ndarray] = {}

       # (q1, med, q3, whislo, whishi, std) per non-empty cell
       box_stats: Dict[Tuple[Any, str, str], Tuple[float, ...]] = {}

       groups_with_data = []

       for group_value in group_order:
           # 没有勾选的 Group，不参与后续绘图
           if (
               selected_group_set is not None
               and group_value not in selected_group_set
           ):
               continue

           row_index = group_index_map.get(group_value)

           if row_index is None or len(row_index) == 0:
               continue

           has_raw_data = False

           for meas in measures:
               use_log = meas.upper().startswith("IOF")
               x_to_col = measure_columns.get(meas, {})

               for x_label in x_labels_sorted:
                   col = x_to_col.get(x_label)

                   if not col:
                       values[(group_value, meas, x_label)] = _EMPTY_VALUES
                       continue

                   raw_values = (
                       self._well_iso_numeric_array(col)[row_index]
                   )
                   finite_values = raw_values[np.isfinite(raw_values)]

                   # has_data 依 raw finite value 有之（与原程式一致）
                   if finite_values.size > 0:
                       has_raw_data = True

                   if use_log:
                       filtered_values = np.abs(finite_values)
                       filtered_values = (
                           filtered_values[filtered_values > 0]
                       )
                   else:
                       filtered_values = finite_values

                   values[(group_value, meas, x_label)] = filtered_values

                   # box statistics cached too，repeated redraw pays no percentile cost
                   if filtered_values.size > 0:
                       q1, med, q3 = np.percentile(
                           filtered_values,
                           [25.0, 50.0, 75.0]
                       )

                       iqr = q3 - q1

                       upper_candidates = (
                           filtered_values[filtered_values <= q3 + 1.5 * iqr]
                       )

                       if (
                           len(upper_candidates) == 0
                           or np.max(upper_candidates) < q3
                       ):
                           whishi = q3
                       else:
                           whishi = float(np.max(upper_candidates))

                       lower_candidates = (
                           filtered_values[filtered_values >= q1 - 1.5 * iqr]
                       )

                       if (
                           len(lower_candidates) == 0
                           or np.min(lower_candidates) > q1
                       ):
                           whislo = q1
                       else:
                           whislo = float(np.min(lower_candidates))

                       std_value = (
                           float(np.std(filtered_values, ddof=1))
                           if filtered_values.size > 1 else 0.0
                       )

                       box_stats[(group_value, meas, x_label)] = (
                           q1, med, q3, whislo, whishi, std_value
                       )

           if has_raw_data:
               groups_with_data.append(group_value)

       result = {
           "groups": groups_with_data,
           "x_labels": x_labels_sorted,
           "measure_columns": measure_columns,
           "values": values,
           "box_stats": box_stats,
       }


       self._well_iso_cell_cache = {
           "key": cache_key,
           "result": result,
       }

       return result

   def open_well_isolation_window(self):
       """
       主介面按鈕入口：開啟 Well Isolation 視窗
       """
       # hue_col：優先沿用主 plot_state 的 hue_col，否則用 GroupName
       hue_col = self.plot_state.hue_col if (self.plot_state and self.plot_state.hue_col in self.df_output.columns) else None
       if not hue_col:
           hue_col = "GroupName" if "GroupName" in self.df_output.columns else None
       if not hue_col:
           messagebox.showerror("錯誤", "資料中找不到可用於分類的群組欄位 (如 GroupName)。")
           return

       # 建 index（快取）
       if not hasattr(self, "_well_iso_index") or self._well_iso_index is None:
           self._well_iso_index = self._build_well_iso_index()

       if not self._well_iso_index:
           messagebox.showwarning("提示", "df_output 欄位中找不到 Well Isolation 格式欄名（例如 IOF_xxx_p105）。")
           return

       rule_list = sorted(self._well_iso_index.keys())

       win = tk.Toplevel(self.root)
       win.title("Well Isolation")
       win.geometry("1300x900")

       top = tk.Frame(win)
       top.pack(side=tk.TOP, fill=tk.X, padx=10, pady=8)

       tk.Label(top, text=f"hue_col: {hue_col}", font=("Arial", 10, "bold")).pack(side=tk.LEFT, padx=(0, 20))

       tk.Label(top, text="Well isolation rule:", font=("Arial", 10, "bold")).pack(side=tk.LEFT, padx=(0, 5))
       rule_var = tk.StringVar(value=rule_list[0] if rule_list else "")
       rule_combo = ttk.Combobox(top, textvariable=rule_var, values=rule_list, state="readonly", width=45)
       rule_combo.pack(side=tk.LEFT, padx=(0, 10))
       # ==========================================================
       # 主分頁：圖表 / Group / 繪圖設定 / SPEC
       # ==========================================================
       main_notebook = ttk.Notebook(win)
       main_notebook.pack(
           side=tk.TOP,
           fill=tk.BOTH,
           expand=True,
           padx=10,
           pady=(0, 8)
       )

       plot_tab = ttk.Frame(main_notebook)
       group_tab = ttk.Frame(main_notebook)
       plot_setting_tab = ttk.Frame(main_notebook)
       spec_tab = ttk.Frame(main_notebook)

       main_notebook.add(
           plot_tab,
           text="  圖表  "
       )
       main_notebook.add(
           group_tab,
           text="  Group 選擇  "
       )
       main_notebook.add(
           plot_setting_tab,
           text="  繪圖設定  "
       )
       main_notebook.add(
           spec_tab,
           text="  SPEC 設定  "
       )

       # 預設顯示圖表
       main_notebook.select(plot_tab)

       def show_plot():
           """切換到圖表頁，再套用目前設定重畫。"""
           main_notebook.select(plot_tab)
           do_plot()

       # ==========================================================
       # Group 勾選區
       # ==========================================================
       import matplotlib.colors as mcolors

       # 保留原始 Group 值作為 key，不要轉成字串，
       # 避免數字群組與文字群組混淆。
       all_groups = list(
           pd.unique(self.df_output[hue_col].dropna())
       )

       # 建立固定顏色，避免取消某些 Group 後顏色重新分配
       ps = getattr(self, "plot_state", None)
       source_colors = (
           getattr(ps, "color_dict", {}) or {}
       )

       group_color_dict = dict(source_colors)
       fallback_colors = plt.get_cmap("tab10").colors

       for index, group in enumerate(all_groups):
           if group not in group_color_dict:
               group_color_dict[group] = fallback_colors[
                   index % len(fallback_colors)
               ]

       group_frame = tk.LabelFrame(
           group_tab,
           text="Group 顯示設定",
           padx=8,
           pady=6
       )
       group_frame.pack(
           side=tk.TOP,
           fill=tk.X,
           padx=10,
           pady=10
       )


       group_control_row = tk.Frame(group_frame)
       group_control_row.pack(
           side=tk.TOP,
           fill=tk.X
       )

       tk.Label(
           group_control_row,
           text="勾選顯示：",
           font=("Arial", 9, "bold")
       ).pack(side=tk.LEFT, padx=(0, 8))

       group_vars = {}
       tk.Button(
           group_control_row,
           text="套用並查看圖表",
           command=show_plot
       ).pack(
           side=tk.RIGHT,
           padx=(10, 0)
       )

       def get_selected_groups():
           return [
               group
               for group, var in group_vars.items()
               if var.get()
           ]

       def set_all_groups(selected):
           for var in group_vars.values():
               var.set(selected)

           # 全部設定完成後，只重畫一次
           do_plot()

       tk.Button(
           group_control_row,
           text="全選",
           width=8,
           command=lambda: set_all_groups(True)
       ).pack(side=tk.LEFT, padx=(0, 5))

       tk.Button(
           group_control_row,
           text="全不選",
           width=8,
           command=lambda: set_all_groups(False)
       ).pack(side=tk.LEFT)

       group_check_frame = tk.Frame(group_frame)
       group_check_frame.pack(
           side=tk.TOP,
           fill=tk.X,
           pady=(4, 0)
       )

       # 每列最多顯示 6 個 Group
       max_group_columns = 10

       for index, group in enumerate(all_groups):
           var = tk.BooleanVar(
               master=win,
               value=True
           )
           group_vars[group] = var

           try:
               text_color = mcolors.to_hex(
                   group_color_dict[group]
               )
           except (TypeError, ValueError):
               text_color = "black"

           tk.Checkbutton(
               group_check_frame,
               text=str(group),
               variable=var,
               fg=text_color,
               selectcolor="white",
               command=lambda: do_plot()
           ).grid(
               row=index // max_group_columns,
               column=index % max_group_columns,
               sticky="w",
               padx=(0, 12),
               pady=2
           )

       # ==========================================================
       # Well Isolation 繪圖設定
       # ==========================================================
       setting_frame = tk.LabelFrame(
           plot_setting_tab,
           text="繪圖設定",
           padx=8,
           pady=6
       )
       setting_frame.pack(
           side=tk.TOP,
           fill=tk.X,
           padx=10,
           pady=10
       )

       tk.Button(
           plot_setting_tab,
           text="套用並查看圖表",
           width=18,
           command=show_plot
       ).pack(
           side=tk.TOP,
           anchor="w",
           padx=10,
           pady=(0, 10)
       )


       # 讓內部欄位可以隨視窗寬度延伸
       setting_frame.columnconfigure(1, weight=1)

       # ==========================================================
       # Row 0：Measures
       # ==========================================================
       measure_row = tk.Frame(setting_frame)
       measure_row.grid(
           row=0,
           column=0,
           columnspan=2,
           sticky="w",
           pady=(0, 5)
       )

       tk.Label(
           measure_row,
           text="Measures:",
           font=("Arial", 9, "bold")
       ).pack(
           side=tk.LEFT,
           padx=(0, 8)
       )

       all_measures = [
           "IOF",
           "IOFS",
           "IOFB",
           "IOFG",
           "IOFP",
           "BVD"
       ]

       meas_vars = {}

       for m in all_measures:
           v = tk.BooleanVar(
               master=win,
               value=True
           )

           meas_vars[m] = v

           tk.Checkbutton(
               measure_row,
               text=m,
               variable=v
           ).pack(
               side=tk.LEFT,
               padx=6
           )

       def get_selected_measures():
           return [
               m
               for m, v in meas_vars.items()
               if v.get()
           ]

       # ==========================================================
       # Row 1：X 軸 Label
       # ==========================================================
       xopt_row = tk.Frame(setting_frame)
       xopt_row.grid(
           row=1,
           column=0,
           columnspan=2,
           sticky="w",
           pady=(0, 5)
       )

       tk.Label(
           xopt_row,
           text="X 軸 Label:",
           font=("Arial", 9, "bold")
       ).pack(
           side=tk.LEFT,
           padx=(0, 8)
       )

       x_label_mode_var = tk.StringVar(
           master=win,
           value="raw"
       )

       x_label_rot_var = tk.IntVar(
           master=win,
           value=90
       )

       tk.Radiobutton(
           xopt_row,
           text="原始 _ 串",
           variable=x_label_mode_var,
           value="raw"
       ).pack(
           side=tk.LEFT,
           padx=5
       )

       tk.Radiobutton(
           xopt_row,
           text="換行顯示",
           variable=x_label_mode_var,
           value="wrap"
       ).pack(
           side=tk.LEFT,
           padx=5
       )

       tk.Label(
           xopt_row,
           text="旋轉角度:"
       ).pack(
           side=tk.LEFT,
           padx=(20, 4)
       )
       rot_spin = tk.Spinbox(
           xopt_row,
           from_=0,
           to=90,
           increment=5,
           width=4,
           textvariable=x_label_rot_var
       )
       rot_spin.pack(
           side=tk.LEFT,
           padx=(0, 5)
       )

       tk.Label(
           xopt_row,
           text="度"
       ).pack(
           side=tk.LEFT
       )
       # X 軸 Label 字體大小
       tk.Label(
           xopt_row,
           text="字體:"
       ).pack(
           side=tk.LEFT,
           padx=(18, 4)
       )

       x_label_font_size_var = tk.IntVar(
           master=win,
           value=8
       )

       x_label_font_spin = tk.Spinbox(
           xopt_row,
           from_=6,
           to=24,
           increment=1,
           width=4,
           textvariable=x_label_font_size_var
       )

       x_label_font_spin.pack(
           side=tk.LEFT,
           padx=(0, 3)
       )

       tk.Label(
           xopt_row,
           text="pt"
       ).pack(
           side=tk.LEFT
       )

       # ==========================================================
       # Row 2：Split / Median
       # ==========================================================
       layout_row = tk.Frame(setting_frame)
       layout_row.grid(
           row=2,
           column=0,
           columnspan=2,
           sticky="w",
           pady=(0, 5)
       )

       tk.Label(
           layout_row,
           text="圖表配置:",
           font=("Arial", 9, "bold")
       ).pack(
           side=tk.LEFT,
           padx=(0, 8)
       )

       split_by_hue_var = tk.BooleanVar(
           master=win,
           value=True
       )

       tk.Checkbutton(
           layout_row,
           text="依 Group 分區顯示",
           variable=split_by_hue_var
       ).pack(
           side=tk.LEFT,
           padx=6
       )

       connect_median_var = tk.BooleanVar(
           master=win,
           value=True
       )

       tk.Checkbutton(
           layout_row,
           text="Median 連線",
           variable=connect_median_var
       ).pack(
           side=tk.LEFT,
           padx=6
       )

       # ==========================================================
       # Row 3：統計資訊
       # ==========================================================
       stat_row = tk.Frame(setting_frame)
       stat_row.grid(
           row=3,
           column=0,
           columnspan=2,
           sticky="w"
       )

       tk.Label(
           stat_row,
           text="統計資訊:",
           font=("Arial", 9, "bold")
       ).pack(
           side=tk.LEFT,
           padx=(0, 8)
       )

       stat_vars = {}

       # 預設勾選 N、Med
       stat_options = [
           ("N", True),
           ("Med", True),
           ("Std", False),
       ]

       for stat_name, default_value in stat_options:
           v = tk.BooleanVar(
               master=win,
               value=default_value
           )

           stat_vars[stat_name] = v

           tk.Checkbutton(
               stat_row,
               text=stat_name,
               variable=v
           ).pack(
               side=tk.LEFT,
               padx=5
           )

       def get_selected_stats():
           return [
               stat_name
               for stat_name, var in stat_vars.items()
               if var.get()
           ]

       # 統計文字 Y 位置
       tk.Label(
           stat_row,
           text="Y 位置(%):"
       ).pack(
           side=tk.LEFT,
           padx=(20, 4)
       )

       stat_y_var = tk.DoubleVar(
           master=win,
           value=3.0
       )

       stat_y_spin = tk.Spinbox(
           stat_row,
           from_=0,
           to=100,
           increment=1,
           width=5,
           textvariable=stat_y_var
       )
       stat_y_spin.pack(
           side=tk.LEFT,
           padx=(0, 4)
       )

       # 統計文字大小
       tk.Label(
           stat_row,
           text="字體:"
       ).pack(
           side=tk.LEFT,
           padx=(15, 4)
       )

       stat_font_size_var = tk.IntVar(
           master=win,
           value=8
       )

       stat_font_spin = tk.Spinbox(
           stat_row,
           from_=6,
           to=24,
           increment=1,
           width=4,
           textvariable=stat_font_size_var
       )
       stat_font_spin.pack(
           side=tk.LEFT,
           padx=(0, 3)
       )

       tk.Label(
           stat_row,
           text="pt"
       ).pack(
           side=tk.LEFT
       )

       # 統計文字左右展開
       tk.Label(
           stat_row,
           text="左右展開:"
       ).pack(
           side=tk.LEFT,
           padx=(15, 4)
       )

       stat_x_spread_var = tk.DoubleVar(
           master=win,
           value=25.0
       )

       stat_x_spread_spin = tk.Spinbox(
           stat_row,
           from_=0,
           to=100,
           increment=5,
           width=5,
           textvariable=stat_x_spread_var
       )
       stat_x_spread_spin.pack(
           side=tk.LEFT,
           padx=(0, 3)
       )

       tk.Label(
           stat_row,
           text="%"
       ).pack(
           side=tk.LEFT
       )
       # ==========================================================
       # Row 4：SPEC Line 設定
       # ==========================================================
       spec_frame = tk.LabelFrame(
           spec_tab,
           text="SPEC Line",
           padx=8,
           pady=6
       )
       spec_frame.pack(
           side=tk.TOP,
           fill=tk.X,
           padx=10,
           pady=10
       )


       # ----------------------------------------------------------
       # 每個 Measure 的 SPEC 值
       # ----------------------------------------------------------
       spec_value_row = tk.Frame(spec_frame)
       spec_value_row.pack(
           side=tk.TOP,
           fill=tk.X
       )

       spec_enabled_vars = {}
       spec_value_vars = {}

       # 每列 3 個 Measure
       for index, measure in enumerate(all_measures):
           item_frame = tk.Frame(spec_value_row)
           item_frame.grid(
               row=index // 6,
               column=index % 6,
               sticky="w",
               padx=(0, 18),
               pady=2
           )

           enabled_var = tk.BooleanVar(
               master=win,
               value=False
           )
           value_var = tk.StringVar(
               master=win,
               value=""
           )

           spec_enabled_vars[measure] = enabled_var
           spec_value_vars[measure] = value_var

           tk.Checkbutton(
               item_frame,
               text=measure,
               variable=enabled_var,
               width=6,
               anchor="w"
           ).pack(side=tk.LEFT)

           entry = tk.Entry(
               item_frame,
               textvariable=value_var,
               width=13
           )
           entry.pack(side=tk.LEFT, padx=(4, 0))

           # 輸入完成後按 Enter 也可以重畫
           entry.bind(
               "<Return>",
               lambda event: do_plot()
           )

       # ----------------------------------------------------------
       # 共用線條與文字設定
       # ----------------------------------------------------------
       spec_style_row = tk.Frame(spec_frame)
       spec_style_row.pack(
           side=tk.TOP,
           fill=tk.X,
           pady=(6, 0)
       )

       spec_linewidth_var = tk.DoubleVar(
           master=win,
           value=1.5
       )

       spec_linestyle_var = tk.StringVar(
           master=win,
           value="--"
       )

       spec_fontsize_var = tk.IntVar(
           master=win,
           value=9
       )

       spec_number_format_var = tk.StringVar(
           master=win,
           value=".4g"
       )

       tk.Label(
           spec_style_row,
           text="線寬:"
       ).pack(side=tk.LEFT)

       tk.Spinbox(
           spec_style_row,
           from_=0.5,
           to=10,
           increment=0.5,
           width=5,
           textvariable=spec_linewidth_var
       ).pack(side=tk.LEFT, padx=(4, 12))

       tk.Label(
           spec_style_row,
           text="線型:"
       ).pack(side=tk.LEFT)

       ttk.Combobox(
           spec_style_row,
           textvariable=spec_linestyle_var,
           values=["--", "-", "-.", ":"],
           state="readonly",
           width=5
       ).pack(side=tk.LEFT, padx=(4, 12))

       tk.Label(
           spec_style_row,
           text="標示字體:"
       ).pack(side=tk.LEFT)

       tk.Spinbox(
           spec_style_row,
           from_=6,
           to=24,
           increment=1,
           width=4,
           textvariable=spec_fontsize_var
       ).pack(side=tk.LEFT, padx=(4, 12))

       tk.Label(
           spec_style_row,
           text="數值格式:"
       ).pack(side=tk.LEFT)

       ttk.Combobox(
           spec_style_row,
           textvariable=spec_number_format_var,
           values=[
               ".4g",
               ".2e",
               ".3e",
               ".2f",
               ".3f",
           ],
           state="readonly",
           width=6
       ).pack(side=tk.LEFT, padx=(4, 12))

       tk.Button(
           spec_style_row,
           text="套用並查看圖表",
           command=show_plot
       ).pack(side=tk.LEFT)


       tk.Label(
           spec_frame,
           text=(
               "輸入例：1e-9、0.001、12.5；"
               "勾選後按「套用 SPEC」或 Enter。"
           ),
           fg="#666666"
       ).pack(
           side=tk.TOP,
           anchor="w",
           pady=(4, 0)
       )


       # 畫圖區
       # ==========================================================
       # 圖表分頁：上方圖表、下方統計表
       # ==========================================================
       content_pane = tk.PanedWindow(
           plot_tab,
           orient=tk.VERTICAL,
           sashrelief=tk.RAISED,
           sashwidth=6,
           opaqueresize=True
       )

       content_pane.pack(
           side=tk.TOP,
           fill=tk.BOTH,
           expand=True,
           padx=4,
           pady=4
       )


       # ----------------------------------------------------------
       # 上方繪圖區
       # ----------------------------------------------------------
       plot_frame = tk.Frame(content_pane)

       # ----------------------------------------------------------
       # 下方統計資訊區
       # ----------------------------------------------------------
       stats_frame = ttk.LabelFrame(
           content_pane,
           text="統計資訊",
           padding=5
       )

       content_pane.add(
           plot_frame,
           stretch="always",
           minsize=350
       )

       content_pane.add(
           stats_frame,
           minsize=170
       )
       # ==========================================================
       # 統計表控制列
       # ==========================================================
       stats_control_frame = tk.Frame(stats_frame)
       stats_control_frame.pack(
           side=tk.TOP,
           fill=tk.X,
           pady=(0, 5)
       )

       tk.Label(
           stats_control_frame,
           text="統計 Measure:",
           font=("Arial", 9, "bold")
       ).pack(
           side=tk.LEFT,
           padx=(0, 5)
       )

       stats_measure_var = tk.StringVar(
           master=win,
           value=""
       )

       stats_measure_combo = ttk.Combobox(
           stats_control_frame,
           textvariable=stats_measure_var,
           state="readonly",
           width=15
       )

       stats_measure_combo.pack(
           side=tk.LEFT,
           padx=(0, 15)
       )

       # bind once here，avoid adding one handler every table refresh
       stats_measure_combo.bind(
           "<<ComboboxSelected>>",
           lambda event: update_stats_table(
               stats_measure_var.get()
           )
       )

       tk.Label(
           stats_control_frame,
           text="格式：N / Med / Std",
           foreground="#555555"
       ).pack(side=tk.LEFT)

       # ==========================================================
       # Treeview + Scrollbar
       # ==========================================================
       stats_table_frame = tk.Frame(stats_frame)
       stats_table_frame.pack(
           side=tk.TOP,
           fill=tk.BOTH,
           expand=True
       )

       stats_tree = None
       stats_x_scrollbar = None
       stats_y_scrollbar = None


       fig = None
       canvas = None
       def copy_treeview_rows(tree):
           """
           複製 Treeview 中目前選取的資料列。
           使用 Tab 分隔，貼到 Excel 時會自動分欄。
           """

           selected_items = tree.selection()

           if not selected_items:
               messagebox.showwarning(
                   "提示",
                   "請先選取要複製的資料列。"
               )
               return "break"

           # 使用目前顯示中的欄位順序
           display_columns = tree["displaycolumns"]

           if display_columns == ("#all",) or display_columns == "#all":
               columns = tree["columns"]
           else:
               columns = display_columns

           # 標題列
           headers = [
               str(tree.heading(col, "text"))
               for col in columns
           ]

           output_lines = [
               "\t".join(headers)
           ]

           # 資料列
           for item_id in selected_items:
               row_values = tree.item(
                   item_id,
                   "values"
               )

               # row_values 的順序與 tree["columns"] 一致
               output_values = []

               for value in row_values:
                   value = "" if value is None else str(value)

                   # 避免儲存格內換行破壞 Excel 表格結構
                   value = value.replace("\r\n", " / ")
                   value = value.replace("\n", " / ")
                   value = value.replace("\t", " ")

                   output_values.append(value)

               output_lines.append(
                   "\t".join(output_values)
               )

           text = "\n".join(output_lines)

           try:
               self.root.clipboard_clear()
               self.root.clipboard_append(text)

               # 保持 clipboard 內容，尤其是 Windows
               self.root.update()

               messagebox.showinfo(
                   "完成",
                   f"已複製 {len(selected_items)} 筆資料。"
               )

           except Exception as exc:
               messagebox.showerror(
                   "複製錯誤",
                   f"{type(exc).__name__}: {exc}"
               )

           return "break"
       def setup_treeview_copy_menu(tree):
           """
           設定 Treeview 的：
           1. 滑鼠右鍵選單
           2. Ctrl+C
           3. Command+C，支援 macOS
           """

           context_menu = tk.Menu(
               tree,
               tearoff=False
           )

           context_menu.add_command(
               label="複製資料",
               command=lambda: copy_treeview_rows(tree)
           )

           def show_context_menu(event):
               # 找出滑鼠目前所在的資料列
               item_id = tree.identify_row(event.y)

               if item_id:
                   # 如果該列尚未被選取，右鍵時自動選取它
                   if item_id not in tree.selection():
                       tree.selection_set(item_id)

                   tree.focus(item_id)

                   try:
                       context_menu.tk_popup(
                           event.x_root,
                           event.y_root
                       )
                   finally:
                       context_menu.grab_release()

               return "break"

           def copy_by_keyboard(event=None):
               return copy_treeview_rows(tree)

           # Windows / Linux
           tree.bind(
               "<Button-3>",
               show_context_menu
           )

           tree.bind(
               "<Control-c>",
               copy_by_keyboard
           )

           tree.bind(
               "<Control-C>",
               copy_by_keyboard
           )

           # macOS
           tree.bind(
               "<Command-c>",
               copy_by_keyboard
           )

           # 右鍵選單也可以綁定鍵盤快捷鍵
           context_menu.bind(
               "<Control-c>",
               copy_by_keyboard
           )

           return context_menu

       def update_stats_table(measure=None):
           """
           更新下方統計資訊表。

           表格格式：
               Group | X Label 1 | X Label 2 | X Label 3 | ...

           每個儲存格顯示：
               N=21
               Med=7.35
               Std=0.82
           """
           nonlocal stats_tree
           nonlocal stats_x_scrollbar
           nonlocal stats_y_scrollbar
           # 先清空舊資料：
           # 避免全部取消勾選或目前 Measure 無資料時，
           # 統計表仍保留上一次的結果。
           if stats_tree is not None:
               old_items = stats_tree.get_children()
               if old_items:
                   stats_tree.delete(*old_items)

           selected_group_set = set(get_selected_groups())

           if not selected_group_set:
               return

           if measure is None:
               measure = stats_measure_var.get().strip()

           if not measure:
               return

           rule = rule_var.get().strip()

           # reuse the same cache as the figure，no re-conversion here
           cells = self._well_iso_cells(
               rule=rule,
               hue_col=hue_col,
               measures=get_selected_measures(),
               selected_groups=list(selected_group_set)
           )

           x_to_col = cells["measure_columns"].get(measure, {})

           if not x_to_col:
               return

           # keep the figure X label order，only this measure columns
           x_labels = [
               x_label
               for x_label in cells["x_labels"]
               if x_label in x_to_col
           ]

           if not x_labels:
               return

           # ------------------------------------------------------
           # 重新建立 Treeview
           # ------------------------------------------------------
           for widget in stats_table_frame.winfo_children():
               widget.destroy()

           columns = ["__group__"] + x_labels

           stats_tree = ttk.Treeview(
               stats_table_frame,
               columns=columns,
               show="headings",
               height=5
           )
           setup_treeview_copy_menu(stats_tree)
           # 垂直 Scrollbar
           stats_y_scrollbar = ttk.Scrollbar(
               stats_table_frame,
               orient=tk.VERTICAL,
               command=stats_tree.yview
           )

           # 水平 Scrollbar
           stats_x_scrollbar = ttk.Scrollbar(
               stats_table_frame,
               orient=tk.HORIZONTAL,
               command=stats_tree.xview
           )

           stats_tree.configure(
               yscrollcommand=stats_y_scrollbar.set,
               xscrollcommand=stats_x_scrollbar.set
           )

           # ------------------------------------------------------
           # 設定第一欄：Group
           # ------------------------------------------------------
           stats_tree.heading(
               "__group__",
               text="Group"
           )

           stats_tree.column(
               "__group__",
               width=130,
               minwidth=100,
               anchor="center",
               stretch=False
           )

           # ------------------------------------------------------
           # 設定 X 軸欄位
           # ------------------------------------------------------
           for x_label in x_labels:
               display_label = self._format_well_iso_x_label(
                   x_label,
                   x_label_mode_var.get()
               )

               stats_tree.heading(
                   x_label,
                   text=display_label
               )

               stats_tree.column(
                   x_label,
                   width=125,
                   minwidth=100,
                   anchor="center",
                   stretch=False
               )

           # ------------------------------------------------------
           # only keep Groups with data under current Rule
           # ------------------------------------------------------
           cell_values = cells["values"]

           group_rows = []

           for group_value in cells["groups"]:
               if not any(
                   len(
                       cell_values.get(
                           (group_value, measure, x_label),
                           _EMPTY_VALUES
                       )
                   ) > 0
                   for x_label in x_labels
               ):
                   continue

               group_rows.append(group_value)

           # ------------------------------------------------------
           # fill data（values already IOF filtered）
           # ------------------------------------------------------
           for group_value in group_rows:
               row_values = [str(group_value)]

               for x_label in x_labels:
                   values = cell_values.get(
                       (group_value, measure, x_label),
                       _EMPTY_VALUES
                   )

                   n_value = len(values)

                   if n_value == 0:
                       cell_text = "-"
                   else:
                       # median / std reuse the same cache as the figure
                       cached_stats = cells["box_stats"].get(
                           (group_value, measure, x_label)
                       )

                       med_value = float(cached_stats[1])
                       std_value = float(cached_stats[5])

                       cell_text = (
                           f"N={n_value}\n"
                           f"Med={self._format_stat_value(med_value, measure)}\n"
                           f"Std={self._format_stat_value(std_value, measure)}"
                       )

                   row_values.append(cell_text)

               stats_tree.insert(
                   "",
                   tk.END,
                   values=row_values
               )

           # ------------------------------------------------------
           # Treeview 版面配置
           # ------------------------------------------------------
           stats_tree.grid(
               row=0,
               column=0,
               sticky="nsew"
           )

           stats_y_scrollbar.grid(
               row=0,
               column=1,
               sticky="ns"
           )

           stats_x_scrollbar.grid(
               row=1,
               column=0,
               sticky="ew"
           )

           stats_table_frame.rowconfigure(
               0,
               weight=1
           )

           stats_table_frame.columnconfigure(
               0,
               weight=1
           )

           # Treeview 多行文字的列高
           try:
               style = ttk.Style(win)
               style.configure(
                   "WellIsolation.Treeview",
                   rowheight=52,
                   font=("Arial", 9)
               )

               stats_tree.configure(
                   style="WellIsolation.Treeview"
               )
           except Exception:
               pass

       def do_plot():
           nonlocal fig, canvas

           rule = rule_var.get().strip()
           if not rule:
               messagebox.showwarning("提示", "請選擇 Well Isolation rule。")
               return

           measures = get_selected_measures()
           if not measures:
               messagebox.showwarning("提示", "請至少勾選一個 measure。")
               return

           selected_stats = get_selected_stats()
           # ======================================================
           # 讀取 SPEC 設定
           # ======================================================
           try:
               spec_values = {}

               # 只處理目前有勾選繪圖的 Measure
               for measure in measures:
                   if not spec_enabled_vars[measure].get():
                       continue

                   raw_value = spec_value_vars[measure].get().strip()

                   if not raw_value:
                       raise ValueError(
                           f"{measure} 已啟用 SPEC，請輸入數值。"
                       )

                   try:
                       spec_value = float(raw_value)
                   except ValueError:
                       raise ValueError(
                           f"{measure} 的 SPEC 必須是數字，"
                           "例如 1e-9 或 12.5。"
                       ) from None

                   if not np.isfinite(spec_value):
                       raise ValueError(
                           f"{measure} 的 SPEC 不可為 NaN 或無限大。"
                       )

                   # 目前 IOF 系列使用 Log Y 軸；
                   # 不自動對 SPEC 取絕對值，避免改變使用者輸入意義。
                   if (
                       measure.upper().startswith("IOF")
                       and spec_value <= 0
                   ):
                       raise ValueError(
                           f"{measure} 使用 Log Y 軸，"
                           "SPEC 必須大於 0。"
                       )

                   spec_values[measure] = spec_value

               # 沒有啟用任何 SPEC 時，不檢查線條設定
               spec_config = None

               if spec_values:
                   spec_linewidth = float(spec_linewidth_var.get())
                   spec_fontsize = int(spec_fontsize_var.get())
                   spec_linestyle = spec_linestyle_var.get()
                   spec_number_format = spec_number_format_var.get()

                   if (
                       not np.isfinite(spec_linewidth)
                       or not 0 < spec_linewidth <= 10
                   ):
                       raise ValueError(
                           "SPEC 線寬必須大於 0 且不超過 10。"
                       )

                   if not 6 <= spec_fontsize <= 24:
                       raise ValueError(
                           "SPEC 字體大小必須介於 6～24。"
                       )

                   if spec_linestyle not in ("--", "-", "-.", ":"):
                       raise ValueError("SPEC 線型不正確。")

                   if spec_number_format not in (
                       ".4g", ".2e", ".3e", ".2f", ".3f"
                   ):
                       raise ValueError("SPEC 數值格式不正確。")

                   spec_config = {
                       "values": spec_values,
                       "linewidth": spec_linewidth,
                       "linestyle": spec_linestyle,
                       "fontsize": spec_fontsize,
                       "number_format": spec_number_format,
                   }

           except (ValueError, TypeError, tk.TclError) as exc:
               messagebox.showerror(
                   "SPEC 設定錯誤",
                   str(exc),
                   parent=win
               )
               return

           try:
               stat_y_position = float(stat_y_var.get()) / 100.0
           except (ValueError, tk.TclError):
               stat_y_position = 0.03

           stat_y_position = np.clip(stat_y_position, 0.0, 1.0)

           try:
               stat_font_size = int(stat_font_size_var.get())
           except (ValueError, tk.TclError):
               stat_font_size = 9

           stat_font_size = int(np.clip(stat_font_size, 6, 24))

           try:
               stat_x_spread = float(stat_x_spread_var.get()) / 100.0
           except (ValueError, tk.TclError):
               stat_x_spread = 0.0

           stat_x_spread = float(np.clip(stat_x_spread, -1.0, 1.0))

           try:
               x_rotation = int(x_label_rot_var.get())
           except (ValueError, tk.TclError):
               x_rotation = 90

           x_rotation = int(np.clip(x_rotation, 0, 90))
           try:
               x_label_font_size = int(
                   x_label_font_size_var.get()
               )
           except (ValueError, tk.TclError):
               x_label_font_size = 8

           x_label_font_size = int(
               np.clip(x_label_font_size, 6, 24)
           )    	
           # 移除舊 Canvas
           if canvas is not None:
               try:
                   canvas.get_tk_widget().destroy()
               except tk.TclError:
                   pass
               canvas = None

           # 關閉舊 Figure，避免重複畫圖造成記憶體累積
           if fig is not None:
               plt.close(fig)
               fig = None

           try:
               fig = self._draw_well_isolation_fig(
                   rule=rule,
                   hue_col=hue_col,
                   measures=measures,
                   x_label_mode=x_label_mode_var.get(),
                   x_label_rotation=x_rotation,
                   x_label_font_size=x_label_font_size,
                   stats=selected_stats,
                   stats_y_position=stat_y_position,
                   stats_font_size=stat_font_size,
                   stats_x_spread=stat_x_spread,
                   split_by_hue=split_by_hue_var.get(),
                   connect_median=connect_median_var.get(),
                   selected_groups=get_selected_groups(),
                   group_colors=group_color_dict,
                   spec_config=spec_config
               )


               canvas = FigureCanvasTkAgg(fig, master=plot_frame)
               canvas.draw()

               widget = canvas.get_tk_widget()
               widget.pack(fill=tk.BOTH, expand=True)
               # 更新統計 Measure 下拉選單
               selected_measures = get_selected_measures()

               stats_measure_combo["values"] = selected_measures

               if selected_measures:
                   current_measure = stats_measure_var.get()

                   if current_measure not in selected_measures:
                       stats_measure_var.set(selected_measures[0])

                   update_stats_table(stats_measure_var.get())
               else:
                   stats_measure_combo["values"] = []
                   stats_measure_var.set("")

           except Exception as exc:
               if fig is not None:
                   plt.close(fig)
                   fig = None

               messagebox.showerror(
                   "繪圖錯誤",
                   f"{type(exc).__name__}: {exc}"
               )

       def save_fig():
           nonlocal fig

           if fig is None:
               messagebox.showwarning("提示", "目前沒有可儲存的圖形。")
               return

           path = filedialog.asksaveasfilename(
               defaultextension=".png",
               filetypes=[
                   ("PNG", "*.png"),
                   ("PDF", "*.pdf"),
                   ("SVG", "*.svg"),
               ]
           )

           if not path:
               return

           try:
               fig.savefig(
                   path,
                   dpi=300,
                   bbox_inches="tight",
                   facecolor="white"
               )
               messagebox.showinfo("完成", f"圖片已儲存：\n{path}")

           except Exception as exc:
               messagebox.showerror(
                   "儲存錯誤",
                   f"{type(exc).__name__}: {exc}"
               )

       tk.Button(
           top,
           text="畫圖",
           width=10,
           bg="#e0e0e0",
           command=show_plot
       ).pack(
           side=tk.LEFT,
           padx=(0, 10)
       )

       tk.Button(top, text="儲存圖片", command=save_fig).pack(side=tk.LEFT, padx=(0, 5))
       tk.Button(top, text="複製到剪貼簿", command=lambda: fig and copy_fig_to_clipboard_windows(fig)).pack(side=tk.LEFT, padx=(0, 5))

       # 預設先畫一次
       do_plot()

   def _draw_well_isolation_fig(
       self,
       rule: str,
       hue_col: str,
       measures: List[str],
       x_label_mode: str = "raw",
       x_label_rotation: int = 0,
       x_label_font_size: int = 8,
       stats=None,
       stats_y_position: float = 0.03,
       stats_font_size: int = 8,
       stats_x_spread: float = 0.0,
       split_by_hue: bool = True,
       connect_median: bool = True,
       selected_groups=None,
       group_colors=None,
       spec_config=None
   ) -> plt.Figure:



       if stats is None:
           stats = ["N", "Med"]

       if self.df_output is None or self.df_output.empty:
           return self._empty_well_iso_figure("df_output 沒有資料")

       if hue_col not in self.df_output.columns:
           return self._empty_well_iso_figure(
               f"找不到群組欄位：{hue_col}"
           )

       if not hasattr(self, "_well_iso_index") or self._well_iso_index is None:
           self._well_iso_index = self._build_well_iso_index()

       rule_map = self._well_iso_index.get(rule, {})

       if not rule_map:
           return self._empty_well_iso_figure(
               f"No data for rule: {rule}"
           )

       # ------------------------------------------------------------
       # 參數限制
       # ------------------------------------------------------------
       stats_y_position = float(np.clip(float(stats_y_position), 0.0, 1.0))
       stats_font_size = int(np.clip(int(stats_font_size), 6, 24))
       stats_x_spread = float(np.clip(float(stats_x_spread), -1.0, 1.0))
       x_label_rotation = int(np.clip(int(x_label_rotation), 0, 90))
       x_label_font_size = int(np.clip(int(x_label_font_size), 6, 24))

       # ------------------------------------------------------------
       # 建立資料快取（圖表後统计 table 共用同一计算）
       # ------------------------------------------------------------
       selected_group_set = (
           None
           if selected_groups is None
           else set(selected_groups)
       )

       # 全部取消勾選時，顯示空白提示圖
       if selected_group_set is not None and not selected_group_set:
           return self._empty_well_iso_figure(
               "請勾選欲顯示的 Group"
           )

       cells = self._well_iso_cells(
           rule=rule,
           hue_col=hue_col,
           measures=measures,
           selected_groups=selected_group_set
       )

       hue_order = cells["groups"]
       x_labels_sorted = cells["x_labels"]
       measure_columns = cells["measure_columns"]
       value_cache = cells["values"]
       box_stats = cells["box_stats"]

       if not hue_order:
           return self._empty_well_iso_figure(
               f"Rule {rule} 找不到有效的 Group 資料"
           )

       if not x_labels_sorted:
           return self._empty_well_iso_figure(
               f"Rule {rule} 找不到 X 軸欄位"
           )

       # ------------------------------------------------------------
       # 建立顏色
       # 不直接修改 self.plot_state.color_dict
       # ------------------------------------------------------------
       source_color_dict = {}

       if getattr(self, "plot_state", None) is not None:
           source_color_dict = getattr(
               self.plot_state,
               "color_dict",
               {}
           ) or {}

       color_dict = dict(source_color_dict)

       # 優先使用視窗建立的固定 Group 顏色
       if group_colors is not None:
           color_dict.update(group_colors)

       cmap_colors = plt.get_cmap("tab10").colors


       for index, group_value in enumerate(hue_order):
           if group_value not in color_dict:
               color_dict[group_value] = cmap_colors[
                   index % len(cmap_colors)
               ]

       # ------------------------------------------------------------
       # 建立 X 軸位置
       # ------------------------------------------------------------
       n_groups = len(hue_order)
       n_x = len(x_labels_sorted)

       if split_by_hue:
           # 每個 Group 有完整的一段 X 軸
           gap = 1.2
           group_width = n_x + gap

           positions = {
               (group_index, x_index):
                   group_index * group_width + x_index
               for group_index in range(n_groups)
               for x_index in range(n_x)
           }

           all_positions = [
               positions[(gi, xi)]
               for gi in range(n_groups)
               for xi in range(n_x)
           ]

           x_tick_positions = all_positions
           x_tick_labels = (
               [
                   self._format_well_iso_x_label(
                       label,
                       x_label_mode
                   )
                   for group_value in hue_order
                   for label in x_labels_sorted
               ]
           )

           group_centers = [
               gi * group_width + (n_x - 1) / 2.0
               for gi in range(n_groups)
           ]

           separator_positions = [
               gi * group_width - gap / 2.0
               for gi in range(1, n_groups)
           ]

           box_width = 0.65

       else:
           # 原本 grouped layout
           base = np.arange(n_x, dtype=float)

           group_width = 0.75 / max(n_groups, 1)

           offsets = (
               np.arange(n_groups)
               - (n_groups - 1) / 2.0
           ) * group_width

           positions = {
               (group_index, x_index):
                   base[x_index] + offsets[group_index]
               for group_index in range(n_groups)
               for x_index in range(n_x)
           }

           x_tick_positions = base
           x_tick_labels = [
               self._format_well_iso_x_label(
                   label,
                   x_label_mode
               )
               for label in x_labels_sorted
           ]

           group_centers = []
           separator_positions = []
           box_width = group_width * 0.9

       # ------------------------------------------------------------
       # 建立 Figure
       # ------------------------------------------------------------
       n_measures = len(measures)
       ncols = 1 if n_measures == 1 else 2
       nrows = int(math.ceil(n_measures / ncols))

       fig, axes = plt.subplots(
           nrows=nrows,
           ncols=ncols,
           figsize=(14.5, 3.8 * nrows),
           dpi=100,
           squeeze=False
       )

       axes = axes.ravel()

       # Layout fixed before drawing：X tick mark length needs final axes height
       fig.subplots_adjust(
           left=0.06,
           right=0.985,
           bottom=0.1,
           top=0.86,
           wspace=0.20,
           hspace=0.35
       )

       # rcParams read once，avoid per artist re-read
       tick_size_pt = float(plt.rcParams["xtick.major.size"])
       tick_pad_pt = float(plt.rcParams["xtick.major.pad"])
       tick_color = plt.rcParams["xtick.color"]
       text_color = plt.rcParams["text.color"]

       # stats 文字先累積，每個 measure 結束後一次成批繪製
       # （key: (id(ax), stat_ha) → [(x, y, text)]）
       stat_batches: Dict[Tuple[int, str], List[Tuple[float, float, str]]] = {}
       stat_axes: Dict[int, Any] = {}
       stat_transforms: Dict[int, Any] = {}
       stat_font_sizes: Dict[int, float] = {}

       def draw_stats_text(
           ax,
           x,
           transform,
           count,
           median_value,
           std_value,
           use_log=False,
           stat_ha="center",
           stats=None,
           y_position=0.03,
           font_size=8
       ):
           if stats is None:
               stats = ["N", "Med"]

           # values already filtered (finite / IOF positive) by _well_iso_cells
           if count == 0:
               return

           text_lines = []

           if "N" in stats:
               text_lines.append(f"N  {count}")

           if "Med" in stats:
               if use_log:
                   med_text = f"{median_value:.1e}"
               else:
                   med_text = f"{median_value:.4g}"

               text_lines.append(f"Med {med_text}")

           if "Std" in stats:
               if use_log:
                   std_text = f"{std_value:.1e}"
               else:
                   std_text = f"{std_value:.4g}"

               text_lines.append(f"Std {std_text}")

           if not text_lines:
               return

           # 累積到批次，稍後以 BatchedTextArtist 一次繪製
           key = (id(ax), stat_ha)
           stat_batches.setdefault(key, []).append(
               (x, y_position, "\n".join(text_lines)))
           stat_axes[id(ax)] = ax
           stat_transforms[id(ax)] = transform
           stat_font_sizes[id(ax)] = font_size
       # ------------------------------------------------------------
       # 畫每个 Measure
       # Box / whisker / cap / median batched by Collection：
       # one artist per component type，instead of ~6 artists per box
       # ------------------------------------------------------------
       for measure_index, meas in enumerate(measures):
           ax = axes[measure_index]
           use_log = meas.upper().startswith("IOF")

           ax.set_title(
               f"{meas}  (rule: {rule})",
               fontsize=12,
               fontweight="bold",
               pad=10
           )

           half_box_width = box_width / 2.0
           half_cap_width = 0.5 * box_width / 2.0

           # one shared transform，avoid per text composite transform build
           stat_transform = blended_transform_factory(
               ax.transData,
               ax.transAxes
           )

           box_polygons = []
           box_facecolors = []
           whisker_segments = []
           whisker_colors = []
           median_segments = []

           for group_index, group_value in enumerate(hue_order):
               color = color_dict.get(group_value, "gray")

               median_x = []
               median_y = []

               for x_index, x_label in enumerate(x_labels_sorted):
                   current_x = positions[(group_index, x_index)]

                   values = value_cache[
                       (group_value, meas, x_label)
                   ]

                   if len(values) == 0:
                       continue

                   # statistics come from _well_iso_cells cache（Tukey rule）
                   q1, med, q3, whislo, whishi, std_value = box_stats[
                       (group_value, meas, x_label)
                   ]

                   box_polygons.append(
                       [
                           (current_x - half_box_width, q1),
                           (current_x + half_box_width, q1),
                           (current_x + half_box_width, q3),
                           (current_x - half_box_width, q3),
                       ]
                   )
                   box_facecolors.append(color)

                   # whiskers：box edge -> cap
                   whisker_segments.append(
                       [(current_x, whislo), (current_x, q1)]
                   )
                   whisker_segments.append(
                       [(current_x, q3), (current_x, whishi)]
                   )

                   # caps at both whisker ends
                   whisker_segments.append(
                       [
                           (current_x - half_cap_width, whislo),
                           (current_x + half_cap_width, whislo),
                       ]
                   )
                   whisker_segments.append(
                       [
                           (current_x - half_cap_width, whishi),
                           (current_x + half_cap_width, whishi),
                       ]
                   )
                   whisker_colors.extend([color, color, color, color])

                   median_segments.append(
                       [
                           (current_x - half_box_width, med),
                           (current_x + half_box_width, med),
                       ]
                   )

                   median_x.append(current_x)
                   median_y.append(float(med))

                   if split_by_hue:
                       stat_x = current_x
                       stat_ha = "center"
                   else:
                       if n_groups == 1:
                           stat_x = current_x
                           stat_ha = "center"
                       elif group_index < (n_groups - 1) / 2:
                           stat_x = current_x - box_width * stats_x_spread
                           stat_ha = "right"
                       elif group_index > (n_groups - 1) / 2:
                           stat_x = current_x + box_width * stats_x_spread
                           stat_ha = "left"
                       else:
                           stat_x = current_x
                           stat_ha = "center"

                   draw_stats_text(
                       ax=ax,
                       x=stat_x,
                       transform=stat_transform,
                       count=len(values),
                       median_value=float(med),
                       std_value=std_value,
                       use_log=use_log,
                       stat_ha=stat_ha,
                       stats=stats,
                       y_position=stats_y_position,
                       font_size=stats_font_size
                   )

               # Median only connected inside the same Group
               if connect_median and len(median_x) >= 2:
                   ax.plot(
                       median_x,
                       median_y,
                       color="black",
                       linewidth=1.8,
                       marker="o",
                       markersize=3.5,
                       markerfacecolor=color,
                       markeredgecolor="black",
                       zorder=20
                   )

           # 本 measure 的 stats 文字一次成批加入
           # （同 ha 共用一個 BatchedTextArtist，rasterize 快取共用）
           for (ax_id, ha_key), entries in stat_batches.items():
               if ax_id != id(ax) or not entries:
                   continue
               batch_ax = stat_axes[ax_id]
               xs_s = [e[0] for e in entries]
               ys_s = [e[1] for e in entries]
               labels_s = [e[2] for e in entries]
               stat_artist = BatchedTextArtist(
                   xs_s,
                   ys_s,
                   labels_s,
                   stat_font_sizes[ax_id],
                   ha=ha_key,
                   va="bottom",
                   rotation=0.0,
                   color=text_color,
                   antialiased=True
               )
               stat_artist.set_transform(stat_transforms[ax_id])
               stat_artist.set_zorder(30)
               batch_ax.add_artist(stat_artist)
           stat_batches.clear()

           # all cells empty时 nothing drawn for this measure
           if box_polygons:
               boxes = PolyCollection(
                   box_polygons,
                   closed=True,
                   edgecolor="black",
                   linewidths=1.0,
                   zorder=2
               )
               boxes.set_facecolor(box_facecolors)
               boxes.set_alpha(0.65)
               ax.add_collection(boxes)

               whiskers = LineCollection(
                   whisker_segments,
                   linewidths=1.0,
                   # boxplot whisker / cap lines use projecting caps
                   capstyle="projecting",
                   zorder=2
               )

               whiskers.set_colors(whisker_colors)
               ax.add_collection(whiskers)

               medians = LineCollection(
                   median_segments,
                   colors="black",
                   linewidths=1.2,
                   capstyle="butt",
                   zorder=2.1
               )
               ax.add_collection(medians)

           if use_log:
               ax.set_yscale("log")
           # ======================================================
           # SPEC Line
           # 每個 Measure 畫一條，不依 Group 重複繪製
           # ======================================================
           if spec_config is not None:
               spec_value = spec_config.get(
                   "values", {}
               ).get(meas)

               # 使用 is not None，讓線性軸允許 SPEC = 0
               if spec_value is not None:
                   spec_value = float(spec_value)

                   if not np.isfinite(spec_value):
                       raise ValueError(
                           f"{meas} 的 SPEC 必須是有限數值。"
                       )

                   if use_log and spec_value <= 0:
                       raise ValueError(
                           f"{meas} 使用 Log Y 軸，SPEC 必須大於 0。"
                       )

                   # 紅色 SPEC 線
                   ax.axhline(
                       y=spec_value,
                       color="red",
                       linestyle=spec_config.get(
                           "linestyle", "--"
                       ),
                       linewidth=spec_config.get(
                           "linewidth", 1.5
                       ),
                       zorder=25
                   )

                   spec_text = format(
                       spec_value,
                       spec_config.get("number_format", ".4g")
                   )

                   # x=0：固定在繪圖區左側的 Y 軸位置
                   # y=spec_value：跟隨實際 SPEC 數值
                   # 文字向右 5 pt、向上 3 pt，避免與線重疊
                   ax.annotate(
                       text=f"SPEC = {spec_text}",
                       xy=(0.0, spec_value),
                       xycoords=ax.get_yaxis_transform(),
                       xytext=(5, 3),
                       textcoords="offset points",
                       ha="left",
                       va="bottom",
                       color="red",
                       fontsize=spec_config.get(
                           "fontsize", 9
                       ),
                       fontweight="bold",
                       bbox={
                           "facecolor": "white",
                           "edgecolor": "none",
                           "alpha": 0.8,
                           "pad": 1.0
                       },
                       annotation_clip=False,
                       zorder=40
                   )

           ax.set_ylabel(meas)
           ax.grid(
               True,
               axis="y",
               linestyle="--",
               alpha=0.35
           )

           ax.spines["right"].set_visible(False)
           ax.spines["top"].set_visible(False)

           # X axis tick marks + labels
           # NullLocator：no Tick artist per position（Tick build was the slow part）
           ax.xaxis.set_major_locator(mticker.NullLocator())
           ax.xaxis.set_minor_locator(mticker.NullLocator())

           axes_height_pt = (
               ax.get_position().height
               * fig.get_size_inches()[1]
               * 72.0
           )

           if len(x_tick_positions) > 0:
               mark_segments = [

                   [
                       (x_position, 0.0),
                       (
                           x_position,
                           -tick_size_pt / axes_height_pt
                       ),
                   ]
                   for x_position in x_tick_positions
               ]

               ax.add_collection(
                   LineCollection(
                       mark_segments,
                       transform=blended_transform_factory(
                           ax.transData,
                           ax.transAxes
                       ),
                       colors=tick_color,
                       # matplotlib Tick lines render at Line2D default width, projecting caps
                       linewidths=1.5,
                       capstyle="projecting",
                       zorder=2.01
                   ),
                   # marks use axes-fraction y，must not pollute data limits
                   autolim=False
               )


           # label sits 7 pt below the axis line，same offset as matplotlib tick label
           label_transform = blended_transform_factory(
               ax.transData,
               ax.transAxes + ScaledTranslation(
                   0.0,
                   -(tick_size_pt + tick_pad_pt) / 72.0,
                   fig.dpi_scale_trans
               )
           )

           # tick labels 一次成批繪製（同風格，rasterize 快取共用）
           if len(x_tick_labels) > 0:
               tick_artist = BatchedTextArtist(
                   x_tick_positions,
                   [0.0] * len(x_tick_labels),
                   x_tick_labels,
                   x_label_font_size,
                   ha="center",
                   va="top",
                   rotation=x_label_rotation,
                   color=text_color,
                   antialiased=True
               )
               tick_artist.set_transform(label_transform)
               tick_artist.set_zorder(2.01)
               ax.add_artist(tick_artist)
           # Group 分隔線
           if split_by_hue:
               for separator_x in separator_positions:
                   ax.axvline(
                       separator_x,
                       color="gray",
                       linewidth=1.0,
                       linestyle="--",
                       alpha=0.5
                   )

           # Collection artists do not request autoscale themselves，
           # so limits are applied here（after log scale switch）
           ax.autoscale_view()




       # 隱藏多餘 axes
       for extra_ax in axes[n_measures:]:
           extra_ax.axis("off")

       # ------------------------------------------------------------
       # Legend
       # ------------------------------------------------------------
       legend_handles = [
           mpatches.Patch(
               facecolor=color_dict.get(group_value, "gray"),
               edgecolor="black",
               label=str(group_value),
               alpha=0.65
           )
           for group_value in hue_order
       ]

       fig.legend(
           handles=legend_handles,
           loc="upper center",
           bbox_to_anchor=(0.5, 0.96),
           ncol=min(len(legend_handles), 6),
           frameon=False,
           fontsize=9
       )

       fig.suptitle(
           f"Well Isolation - {rule}",
           fontsize=14,
           fontweight="bold",
           y=0.995
       )

       fig.supxlabel(
           "TLR",
           y=0.025
       )

       return fig

   def _format_stat_value(
       self,
       value,
       measure=None
   ):
       """
       統計數值格式化。

       IOF 使用科學記號。
       其他 Measure 使用最多 4 位有效數字。
       """
       if value is None:
           return "-"

       try:
           value = float(value)
       except (TypeError, ValueError):
           return "-"

       if not np.isfinite(value):
           return "-"

       if measure and str(measure).upper().startswith("IOF"):
           return f"{value:.3e}"

       return f"{value:.4g}"

   def _empty_well_iso_figure(self, message: str) -> plt.Figure:
       fig, ax = plt.subplots(
           figsize=(10, 4),
           dpi=100
       )

       ax.text(
           0.5,
           0.5,
           message,
           ha="center",
           va="center",
           fontsize=12
       )

       ax.axis("off")
       fig.tight_layout()

       return fig

   def _format_well_iso_x_label(
       self,
       label,
       mode: str = "raw",
       max_chars: int = 10
   ) -> str:

       label = str(label)

       if mode == "raw":
           return label

       if mode == "wrap":
           # 優先依底線換行
           if "_" in label:
               parts = label.split("_")
               return "\n".join(parts)

           # 沒有底線時，依字數切割
           return "\n".join(
               label[i:i + max_chars]
               for i in range(0, len(label), max_chars)
           )

       return label
