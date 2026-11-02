# -*- coding: utf-8 -*-
from __future__ import annotations

import os
import re
import tempfile
import numpy as np
import pandas as pd
import tkinter as tk
from tkinter import filedialog, messagebox
from pptx import Presentation
from pptx.util import Inches, Pt
from pptx.enum.text import PP_ALIGN

from .constants import LAYOUT_TEMPLATE_INDEX, RPT_MAPPING
from .expressions import ExpressionEngine
from .ppt_helpers import (
    _duplicate_slide,
    fill_images_into_table_slides,
    add_summary_table_slide_multi_label,
)
from .summary_layout import add_summary_table_slides


class ExportMixin:
    def export_summary_ppt(self):
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "請先載入資料後再匯出 Summary PPT。")
            return

        summary_csv = filedialog.askopenfilename(
            title="選擇 Summarytable CSV 設定檔",
            filetypes=[("CSV files", "*.csv"), ("All files", "*.*")],
        )
        if not summary_csv:
            return

        save_ppt = filedialog.asksaveasfilename(
            title="儲存 Summary PPT",
            defaultextension=".pptx",
            initialfile="Summary_Report.pptx",
            filetypes=[("PowerPoint", "*.pptx")],
        )
        if not save_ppt:
            return

        try:
            cfg_df = pd.read_csv(summary_csv)
            hue_col = (
                self.plot_state.hue_col
                if self.plot_state.hue_col in self.df_output.columns
                else ("GroupName" if "GroupName" in self.df_output.columns else None)
            )
            if not hue_col:
                messagebox.showerror("錯誤", "找不到群組分類欄位 (如 GroupName)。")
                return

            hue_order = self.plot_state.hue_order or list(dict.fromkeys(self.df_output[hue_col].dropna().tolist()))
            summary_engine = ExpressionEngine()

            prs = Presentation()
            prs.slide_width = Inches(13.333)
            prs.slide_height = Inches(7.5)

            if "Table Number" in cfg_df.columns and "table name" in cfg_df.columns:
                table_groups = cfg_df.groupby("Table Number", sort=False)
            else:
                table_groups = [(1, cfg_df)]

            for t_idx, t_df in table_groups:
                row_label_cols = []
                values = []
                expr_names = []

                title_text = "WAT Summary Table"
                if "Device" in t_df.columns and t_df["Device"].dropna().astype(str).str.strip().any():
                    title_text = str(t_df["Device"].dropna().iloc[0]).strip()
                mos_header = "MOS"
                if "MOS Type" in t_df.columns and t_df["MOS Type"].dropna().astype(str).str.strip().any():
                    mos_header = str(t_df["MOS Type"].dropna().iloc[0]).strip()

                for r_i, r in t_df.iterrows():
                    if "table name" in t_df.columns and "Dataframe Column name" in t_df.columns:
                        lbls = [x.strip() for x in str(r.get("table name", "")).split(",")]
                        expr = str(r.get("Dataframe Column name", "")).strip()
                    else:
                        item_label = str(r.get("Item", r.get(t_df.columns[0], ""))).strip()
                        expr = str(r.get("Expression", r.get("Formula", item_label))).strip()
                        lbls = [
                            str(r.get("Device", "")).strip(),
                            item_label,
                            str(r.get("Unit", "")).strip(),
                            str(r.get("SPEC Lo", "")).strip(),
                            str(r.get("TARGET", "")).strip(),
                            str(r.get("SPEC Hi", "")).strip(),
                        ]
                        lbls = ["" if x.lower() == "nan" else x for x in lbls]

                    if not expr or expr.lower() == "nan":
                        continue

                    row_label_cols.append(lbls)
                    expr_names.append(expr)

                    row_vals = []
                    for g_i, g in enumerate(hue_order):
                        gdf = self.df_output[self.df_output[hue_col] == g]
                        if gdf.empty:
                            row_vals.append(np.nan)
                            continue
                        try:
                            val_s = summary_engine.eval_with_agg(gdf, int(r_i) + g_i + 1, expr, group_cols=None)
                            s_num = pd.to_numeric(val_s, errors="coerce").dropna()
                            row_vals.append(float(s_num.median()) if not s_num.empty else np.nan)
                        except Exception:
                            row_vals.append(np.nan)
                    values.append(row_vals)

                if row_label_cols:
                    add_summary_table_slides(
                        prs=prs,
                        title_text=title_text,
                        mos_header=mos_header,
                        row_label_cols=row_label_cols,
                        col_groups=[str(g) for g in hue_order],
                        values=values,
                        expr_names=expr_names,
                    )

            prs.save(save_ppt)
            messagebox.showinfo("完成", f"Summary PPT 已匯出至：\n{save_ppt}")
        except Exception as e:
            messagebox.showerror("錯誤", f"匯出 Summary PPT 失敗：\n{e}")

    def export_current_data(self):
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "目前沒有可匯出的資料。")
            return

        save_path = filedialog.asksaveasfilename(
            title="匯出目前資料",
            defaultextension=".csv",
            filetypes=[
                ("CSV 檔案", "*.csv"),
                ("Parquet 檔案", "*.parquet"),
                ("RPT 檔案", "*.rpt"),
                ("LONG 檔案", "*.long"),
            ],
        )
        if not save_path:
            return

        ext = os.path.splitext(save_path)[1].lower()
        try:
            df_exp = self.df_output.copy()
            if ext == ".parquet":
                df_exp.to_parquet(save_path, index=False)
            elif ext in (".rpt", ".long"):
                rev_map = {v: k for k, v in RPT_MAPPING.items()}
                df_exp = df_exp.rename(columns=rev_map)
                df_exp.to_csv(save_path, sep="\t", index=False)
            else:
                df_exp.to_csv(save_path, index=False, encoding="utf-8-sig")
            messagebox.showinfo("完成", f"資料已成功匯出至：\n{save_path}")
        except Exception as e:
            messagebox.showerror("錯誤", f"匯出資料失敗：\n{e}")

    def export_ppt_action(self):
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "請先載入資料後再匯出 PPT。")
            return
        if self.settings_df is None or self.settings_df.empty:
            messagebox.showwarning("警告", "請先載入 plot_settings.csv 設定檔。")
            return

        template_path = os.path.join(os.getcwd(), "2026_TD3_SD_Template_Internal.pptx")
        if not os.path.exists(template_path):
            template_path = filedialog.askopenfilename(
                title="選擇 PPT 範本檔 (2026_TD3_SD_Template_Internal.pptx)",
                filetypes=[("PowerPoint", "*.pptx")],
            )
            if not template_path:
                return

        save_path = filedialog.asksaveasfilename(
            title="儲存報告 PPT",
            defaultextension=".pptx",
            initialfile="WAT_Scatter_Report.pptx",
            filetypes=[("PowerPoint", "*.pptx")],
        )
        if not save_path:
            return

        try:
            prs = Presentation(template_path)
            if len(prs.slides) < 11:
                messagebox.showerror("錯誤", "PPT 範本投影片數量不足 (需至少包含對應版面之表格範本頁)。")
                return

            valid_rows = []
            for idx, row in self.settings_df.iterrows():
                title_val = str(row.get("title", "")).strip()
                x_col = str(row.get("x_col", "")).strip()
                y_col = str(row.get("y_col", "")).strip()
                if not title_val or title_val.lower() == "nan" or not x_col or not y_col:
                    break
                valid_rows.append((idx, row))

            if not valid_rows:
                messagebox.showinfo("提示", "設定檔中無有效繪圖列。")
                return

            with tempfile.TemporaryDirectory() as tmpdir:
                grouped_images = []
                cur_layout = None
                cur_batch = []

                for idx, row in valid_rows:
                    self._apply_setting_row(row)
                    self.plot_from_entries()
                    img_path = os.path.join(tmpdir, f"plot_{idx:03d}.png")
                    self.fig.savefig(img_path, dpi=200, bbox_inches="tight", facecolor="white")

                    try:
                        l_type = int(float(row.get("layout_type", 3)))
                    except Exception:
                        l_type = 3
                    if l_type not in LAYOUT_TEMPLATE_INDEX:
                        l_type = 3
                    title_str = str(row.get("title", f"Plot {idx+1}")).strip()

                    if cur_layout is None:
                        cur_layout = l_type
                    if l_type != cur_layout:
                        grouped_images.append((cur_layout, cur_batch))
                        cur_layout = l_type
                        cur_batch = []
                    cur_batch.append((title_str, img_path))

                if cur_batch:
                    grouped_images.append((cur_layout, cur_batch))

                toc_layout = prs.slide_layouts[3] if len(prs.slide_layouts) > 3 else prs.slide_layouts[0]
                toc_slide = prs.slides.add_slide(toc_layout)
                if toc_slide.shapes.title:
                    toc_slide.shapes.title.text = "Fig menu"

                created_slides = []
                for l_type, batch in grouped_images:
                    tmpl_idx = LAYOUT_TEMPLATE_INDEX.get(l_type, 7)
                    new_slides, _ = fill_images_into_table_slides(
                        prs=prs,
                        image_paths=batch,
                        template_slide_index=tmpl_idx,
                    )
                    for sl in new_slides:
                        created_slides.append((batch[0][0] if batch else "Slide", sl))

                tx_box = toc_slide.shapes.add_textbox(Inches(0.8), Inches(1.3), Inches(11.5), Inches(5.5))
                tf = tx_box.text_frame
                tf.word_wrap = True
                for i, (t_str, _target_sl) in enumerate(created_slides):
                    p = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
                    p.text = f"{i+1}. {t_str}"
                    p.font.size = Pt(12)

            prs.save(save_path)
            messagebox.showinfo("完成", f"PPT 報告已成功匯出至：\n{save_path}")
        except Exception as e:
            messagebox.showerror("錯誤", f"匯出 PPT 失敗：\n{e}")
