# -*- coding: utf-8 -*-
from __future__ import annotations

from copy import deepcopy
from typing import Any, Dict, List, Optional, Tuple

import pandas as pd
from pptx import Presentation
from pptx.util import Inches, Pt, Cm
from pptx.enum.text import PP_ALIGN, MSO_AUTO_SIZE, MSO_ANCHOR
from pptx.dml.color import RGBColor


def _get_first_table_from_slide(slide):
    for shape in slide.shapes:
        if shape.has_table:
            return shape.table
    return None


def _duplicate_slide(prs, slide):
    slide_layout = slide.slide_layout
    new_slide = prs.slides.add_slide(slide_layout)
    for shp in list(new_slide.shapes):
        new_slide.shapes._spTree.remove(shp._element)
    for shp in slide.shapes:
        new_el = deepcopy(shp._element)
        new_slide.shapes._spTree.insert_element_before(new_el, "p:extLst")
    return new_slide


def _get_cell_bounds(table, row_idx, col_idx):
    table_left = table._graphic_frame.left
    table_top = table._graphic_frame.top

    left = table_left
    for c in range(col_idx):
        left += table.columns[c].width

    top = table_top
    for r in range(row_idx):
        top += table.rows[r].height

    width = table.columns[col_idx].width
    height = table.rows[row_idx].height
    return left, top, width, height


def fill_images_into_table_slides(
    prs: Presentation,
    image_paths: List[Tuple[str, str]],
    template_slide_index: int,
    *,
    start_row=1,
    start_col=1,
    img_scale=0.99,
    clear_cell_text=True,
):
    template_slide = prs.slides[template_slide_index]
    template_table = _get_first_table_from_slide(template_slide)
    if template_table is None:
        raise RuntimeError("範本 slide 中找不到 table")

    rows = len(template_table.rows)
    cols = len(template_table.columns)
    usable_rows = rows - start_row
    usable_cols = cols - start_col
    per_slide = usable_rows * usable_cols
    if per_slide <= 0:
        raise RuntimeError("表格可用儲存格數為 0")

    only_img_paths = [p for _, p in image_paths]
    total_imgs = len(only_img_paths)

    img_slide_objs = []
    img_idx = 0

    while img_idx < total_imgs:
        if img_idx == 0:
            slide = template_slide
            table = template_table
        else:
            slide = _duplicate_slide(prs, template_slide)
            table = _get_first_table_from_slide(slide)
            if table is None:
                raise RuntimeError("複製後的 slide 找不到 table")
        img_slide_objs.append(slide)

        imgs_this_slide = min(per_slide, total_imgs - img_idx)
        count = 0

        for r in range(start_row, rows):
            for c in range(start_col, cols):
                if count >= imgs_this_slide:
                    break
                cell = table.cell(r, c)
                if clear_cell_text:
                    cell.text = ""

                left, top, width, height = _get_cell_bounds(table, r, c)
                img_path = only_img_paths[img_idx]
                pad = Inches(0.03)

                pic_left = left + pad
                pic_top = top + pad
                pic_width = max(1, width - 2 * pad)
                pic_height = max(1, height - 2 * pad)

                slide.shapes.add_picture(img_path, pic_left, pic_top, width=pic_width, height=pic_height)

                img_idx += 1
                count += 1
            if count >= imgs_this_slide:
                break

    return img_slide_objs, per_slide


def add_summary_table_slide_multi_label(
    prs,
    title_text,
    mos_header,
    row_label_cols,
    col_groups,
    values,
    expr_names=None,
):
    """
    row_label_cols: list of list, 每一列的多欄 label
    col_groups    : group 名稱 (右側幾欄)
    values        : list of list, shape=(len(row_label_cols), len(col_groups))
    expr_names    : list of str, 長度同 row_label_cols；
                    若給，就在最右欄顯示「xxx 運算結果」
    """
    n_rows_data = len(row_label_cols)
    n_groups = len(col_groups)

    assert len(values) == n_rows_data
    for row in values:
        assert len(row) == n_groups

    max_label_cols = max(len(r) for r in row_label_cols) if row_label_cols else 1

    has_expr_col = expr_names is not None
    if has_expr_col:
        assert len(expr_names) == n_rows_data

    rows = 1 + n_rows_data
    cols = max_label_cols + n_groups + (1 if has_expr_col else 0)

    slide_layout = prs.slide_layouts[3]
    slide = prs.slides.add_slide(slide_layout)

    title_shape = slide.shapes.title
    title_shape.text = title_text
    title_shape.left = Inches(0.5)
    title_shape.width = prs.slide_width - Inches(1.0)
    title_shape.height = Inches(1.0)

    p = title_shape.text_frame.paragraphs[0]
    p.font.size = Pt(28)
    p.font.bold = True
    p.font.name = "Arial"

    table_left = Inches(0.67)
    table_top = Inches(1.0)
    table_width = prs.slide_width - Inches(1.34)
    table_height = prs.slide_height - Inches(1.8)

    table = slide.shapes.add_table(rows, cols, table_left, table_top, table_width, table_height).table

    total_width_emu = int(table_width)
    fixed_widths = {}

    if max_label_cols > 3:
        fixed_widths[0] = Inches(1.5)
        fixed_widths[1] = Inches(1.1)
        fixed_widths[2] = Inches(0.9)
        fixed_widths[3] = Inches(0.9)
    elif max_label_cols == 3:
        fixed_widths[0] = Inches(1.5)
        fixed_widths[1] = Inches(1.1)
        fixed_widths[2] = Inches(0.9)
    elif max_label_cols == 2:
        fixed_widths[0] = Inches(1.5)
        fixed_widths[1] = Inches(1.1)
    elif max_label_cols == 1:
        fixed_widths[0] = Inches(1.5)

    if has_expr_col:
        expr_col_idx = cols - 1
        fixed_widths[expr_col_idx] = Inches(1.5)

    fixed_total_width = sum(fixed_widths.values())
    remaining_width = total_width_emu - fixed_total_width

    unfixed_cols = [c for c in range(cols) if c not in fixed_widths]

    if unfixed_cols and remaining_width > 0:
        per_col_width = remaining_width // len(unfixed_cols)
    else:
        per_col_width = Inches(0.8)

    for c in range(cols):
        if c in fixed_widths:
            table.columns[c].width = fixed_widths[c]
        else:
            table.columns[c].width = per_col_width

    header_bg = RGBColor(0, 102, 153)
    header_font = RGBColor(255, 255, 255)
    body_font = RGBColor(0, 0, 0)
    diff_bg = RGBColor(255, 255, 204)

    first_labels = row_label_cols[0] if row_label_cols else []
    n = len(first_labels)
    header_labels = [""]
    first_labels_str = ",".join(str(x) for x in first_labels if x is not None)

    has_corner = "RS_M1_.045/.045" in first_labels_str
    has_corner2 = "RthN_p043_25p65_LV_N_Sal" in first_labels_str

    if n > 6:
        header_labels = ["LV", "V", "ITEM", "Unit", "LSL", "TGT", "USL"]
    elif n > 5:
        header_labels = ["", "ITEM", "Unit", "LSL", "TGT", "USL"]
    elif n > 4:
        header_labels = ["LV", "V", "ITEM", "Unit", "TGT"]
    elif n > 3:
        header_labels = ["SRAM", "ITEM", "Unit", "TGT"]
    else:
        header_labels = [""]

    if n > 6 and has_corner:
        header_labels = ["", "ITEM", "Unit", "LSL", "TGT", "USL", "Corner"]
    if n > 3 and has_corner2:
        header_labels = ["", "ITEM", "TGT", "Corner"]

    for r in range(rows):
        for c in range(cols):
            cell = table.cell(r, c)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            tf = cell.text_frame
            tf.word_wrap = True
            tf.auto_size = MSO_AUTO_SIZE.NONE

    for c in range(cols):
        cell = table.cell(0, c)
        cell.text = ""
        cell.fill.solid()
        cell.fill.fore_color.rgb = header_bg
        tf = cell.text_frame
        if not tf.paragraphs:
            tf.add_paragraph()
        for par in cell.text_frame.paragraphs:
            par.font.bold = True
            par.font.color.rgb = header_font
            par.font.size = Pt(12)
            par.alignment = PP_ALIGN.CENTER
            par.font.name = "Arial"

    for c, text in enumerate(header_labels):
        cell = table.cell(0, c)
        cell.text = text
        tf = cell.text_frame
        for par in tf.paragraphs:
            par.font.bold = True
            par.font.color.rgb = header_font
            par.font.size = Pt(12)
            par.alignment = PP_ALIGN.CENTER
            par.font.name = "Arial"

    for idx, gname in enumerate(col_groups):
        col_idx = max_label_cols + idx
        cell = table.cell(0, col_idx)
        cell.text = str(gname)
        tf = cell.text_frame
        if not tf.paragraphs:
            tf.add_paragraph()
        for par in tf.paragraphs:
            par.font.bold = True
            par.font.color.rgb = header_font
            par.font.size = Pt(12)
            par.alignment = PP_ALIGN.CENTER
            par.font.name = "Arial"

    if has_expr_col:
        mos_col_idx = max_label_cols + n_groups
        if mos_col_idx < cols:
            cell = table.cell(0, mos_col_idx)
            cell.text = mos_header

    for i, labels in enumerate(row_label_cols, start=1):
        for j in range(max_label_cols):
            cell = table.cell(i, j)
            text = labels[j] if j < len(labels) else ""
            cell.text = str(text)
            cell.fill.solid()
            cell.fill.fore_color.rgb = header_bg
            for par in cell.text_frame.paragraphs:
                par.font.bold = (j == 0)
                par.font.color.rgb = header_font
                par.font.size = Pt(10.5)
                par.alignment = PP_ALIGN.CENTER
                par.font.name = "Arial"
                par.line_spacing = 0.8

        for k, val in enumerate(values[i - 1]):
            col_idx = max_label_cols + k
            cell = table.cell(i, col_idx)
            if pd.isna(val):
                txt = ""
            else:
                txt = f"{val:.4g}"
            cell.text = txt
            cell.fill.solid()
            cell.fill.fore_color.rgb = header_font
            if len(labels) > 2 and ("Diff.%" in labels[1:5]):
                cell.fill.solid()
                cell.fill.fore_color.rgb = diff_bg
                txt = f"{val:.2%}"
                cell.text = txt
            for par in cell.text_frame.paragraphs:
                par.font.bold = False
                par.font.color.rgb = body_font
                par.font.size = Pt(10.5)
                par.alignment = PP_ALIGN.CENTER
                par.font.name = "Arial"
                par.line_spacing = 0.8
            if len(labels) > 2 and ("Diff." in labels[1:5]):
                cell.fill.solid()
                cell.fill.fore_color.rgb = diff_bg
                txt = f"{val:.2g}"
                cell.text = txt
            for par in cell.text_frame.paragraphs:
                par.font.bold = False
                par.font.color.rgb = body_font
                par.font.size = Pt(10.5)
                par.alignment = PP_ALIGN.CENTER
                par.font.name = "Arial"
                par.line_spacing = 0.8
            if len(labels) > 2 and ("Tox" in labels[0:5]):
                txt = f"{val:.4g}"
                cell.text = txt
            for par in cell.text_frame.paragraphs:
                par.font.bold = False
                par.font.color.rgb = body_font
                par.font.size = Pt(10.5)
                par.alignment = PP_ALIGN.CENTER
                par.font.name = "Arial"
                par.line_spacing = 0.8

        if has_expr_col:
            col_idx = max_label_cols + n_groups
            cell = table.cell(i, col_idx)
            cell.text = f"{expr_names[i - 1]} 運算結果"
            for par in cell.text_frame.paragraphs:
                par.font.bold = False
                par.font.color.rgb = body_font
                par.font.size = Pt(12)
                par.alignment = PP_ALIGN.LEFT
                par.font.name = "Arial"

    def merge_down_empty_block(col_idx):
        start_row = None
        for r in range(1, rows):
            cell = table.cell(r, col_idx)
            txt = cell.text.strip()
            if txt:
                if start_row is not None and start_row < r - 1:
                    top = table.cell(start_row, col_idx)
                    bottom = table.cell(r - 1, col_idx)
                    top.merge(bottom)
                start_row = r
        if start_row is not None and start_row < rows - 1:
            top = table.cell(start_row, col_idx)
            bottom = table.cell(rows - 1, col_idx)
            top.merge(bottom)

    merge_down_empty_block(0)
    merge_down_empty_block(1)
    merge_down_empty_block(2)

    group_ranges = []
    start = None
    prev_key = None

    for i, labels in enumerate(row_label_cols, start=1):
        key = labels[0] if len(labels) > 0 else ""
        if key != "" and key != prev_key:
            if start is not None:
                group_ranges.append((start, i - 1))
            start = i
            prev_key = key

    if start is not None:
        group_ranges.append((start, rows - 1))

    print(group_ranges)
    return slide
