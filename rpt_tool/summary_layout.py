# -*- coding: utf-8 -*-
from __future__ import annotations

import math
import unicodedata
from dataclasses import dataclass

import numpy as np
import pandas as pd

from pptx.util import Inches, Pt
from pptx.dml.color import RGBColor
from pptx.enum.text import (
    PP_ALIGN,
    MSO_AUTO_SIZE,
    MSO_ANCHOR,
)


@dataclass(frozen=True)
class SummaryLayout:
    # 投影片左右留白，單位：英吋
    margin_x: float = 0.45

    # 表格起點，以及下方預留區
    table_top: float = 1.05
    bottom_margin: float = 0.50

    # 字體：不為了塞一頁而低於此下限
    min_font: float = 10.0
    max_font: float = 12.0
    title_font: float = 22.0
    font_name: str = "Arial"

    # Group 欄位最小寬度
    min_group_width: float = 0.90

    # 每頁最多幾個 Group
    max_groups_per_page: int = 8

    # 標籤欄最小／最大寬度
    min_label_width: float = 0.58
    max_label_width: float = 1.80

    # 有輸出公式名稱欄時，其寬度
    expression_width: float = 1.60

    # 最小列高；實際會隨換行增加
    min_row_height: float = 0.32
    min_header_height: float = 0.42

    # 文字邊距
    cell_margin_x: float = 0.05
    cell_margin_y: float = 0.035

    # 空白標籤延續／合併的欄位數
    merge_label_columns: int = 3


def _text(value):
    if value is None:
        return ""

    try:
        if pd.isna(value):
            return ""
    except (TypeError, ValueError):
        pass

    return str(value).strip()


def _char_units(char):
    """
    字寬估算：
    中日韓寬字元約 1 字體單位，其他字元保守估計。
    不是 PowerPoint 的精確字型量測。
    """
    if unicodedata.east_asian_width(char) in ("W", "F"):
        return 1.0

    return 0.62


def _text_units(text):
    return sum(_char_units(char) for char in str(text))


def _wrap_text(text, width, font_size, config):
    """
    按估算寬度明確插入換行。
    保留完整文字，不截斷內容。
    """
    text = _text(text)

    if not text:
        return ""

    usable_width = width - 2 * config.cell_margin_x

    if usable_width <= 0:
        raise ValueError("儲存格可用寬度必須大於 0")

    capacity = usable_width * 72 / font_size
    lines = []

    for paragraph in text.split("\n"):
        current = ""
        used = 0.0

        for char in paragraph:
            units = _char_units(char)

            if current and used + units > capacity:
                lines.append(current)
                current = ""
                used = 0.0

            current += char
            used += units

        lines.append(current)

    return "\n".join(lines)


def _height_for_text(text, font_size, config, minimum):
    lines = max(1, str(text).count("\n") + 1)

    # 行距 + 上下邊距 + 額外安全空間
    height = (
        lines * font_size * 1.30 / 72
        + 2 * config.cell_margin_y
        + 0.04
    )

    return max(minimum, height)


def _header_labels(labels, count):
    """
    保留原版主要表頭規則。
    特殊分類仍可在這裡擴充。
    """
    combined = ",".join(labels)

    if count >= 7:
        headers = ["LV", "V", "ITEM", "Unit", "LSL", "TGT", "USL"]
    elif count == 6:
        headers = ["", "ITEM", "Unit", "LSL", "TGT", "USL"]
    elif count == 5:
        headers = ["LV", "V", "ITEM", "Unit", "TGT"]
    elif count == 4:
        headers = ["SRAM", "ITEM", "Unit", "TGT"]
    else:
        headers = [""] * count

    if count >= 7 and "RS_M1_.045/.045" in combined:
        headers = ["", "ITEM", "Unit", "LSL", "TGT", "USL", "Corner"]

    if count == 4 and "RthN_p043_25p65_LV_N_Sal" in combined:
        headers = ["", "ITEM", "TGT", "Corner"]

    return (headers + [""] * count)[:count]


def _normalise_labels(rows, count, merge_count):
    """
    前 merge_count 欄的空白沿用上一列。
    上層欄位開始新區塊時，清除下層舊狀態，
    避免新 Device 沿用前一個 Device 的分類。
    """
    result = []
    active = [""] * merge_count

    for original in rows:
        labels = [_text(value) for value in original]
        labels += [""] * (count - len(labels))

        for column in range(merge_count):
            if labels[column]:
                active[column] = labels[column]

                for child in range(column + 1, merge_count):
                    active[child] = ""
            else:
                labels[column] = active[column]

        result.append(labels)

    return result


def _format_value(value, labels):
    try:
        number = float(value)
    except (TypeError, ValueError):
        return "", False

    if not np.isfinite(number):
        return "", False

    if "Diff.%" in labels[1:5]:
        return f"{number:.2%}", True

    if "Diff." in labels[1:5]:
        return f"{number:.2g}", True

    return f"{number:.4g}", False


def _style_cell(
    cell,
    text,
    font_size,
    background,
    foreground,
    config,
    *,
    bold=False,
    align=PP_ALIGN.CENTER,
):
    cell.text = str(text)
    cell.fill.solid()
    cell.fill.fore_color.rgb = background
    cell.vertical_anchor = MSO_ANCHOR.MIDDLE

    frame = cell.text_frame
    frame.word_wrap = True

    # 不啟用無下限的自動縮字。
    frame.auto_size = MSO_AUTO_SIZE.NONE
    frame.margin_left = Inches(config.cell_margin_x)
    frame.margin_right = Inches(config.cell_margin_x)
    frame.margin_top = Inches(config.cell_margin_y)
    frame.margin_bottom = Inches(config.cell_margin_y)

    for paragraph in frame.paragraphs:
        paragraph.alignment = align
        paragraph.font.name = config.font_name
        paragraph.font.size = Pt(font_size)
        paragraph.font.bold = bold
        paragraph.font.color.rgb = foreground
        paragraph.space_before = Pt(0)
        paragraph.space_after = Pt(0)
        paragraph.line_spacing = 1.0


def _merge_labels(table, labels, wrapped_labels, merge_count, font, config):
    """
    合併同一父層區塊中的相同標籤。
    先合併較右側，再合併較左側。
    """
    blue = RGBColor(0, 102, 153)
    white = RGBColor(255, 255, 255)

    for column in reversed(range(merge_count)):
        start = 0

        while start < len(labels):
            key = tuple(labels[start][:column + 1])
            end = start + 1

            while (
                end < len(labels)
                and tuple(labels[end][:column + 1]) == key
            ):
                end += 1

            if labels[start][column] and end - start > 1:
                origin = table.cell(start + 1, column)
                origin.merge(table.cell(end, column))

                # merge 可能串接原文字；重新設定成單一標籤。
                _style_cell(
                    origin,
                    wrapped_labels[start][column],
                    font,
                    blue,
                    white,
                    config,
                    bold=(column == 0),
                )

            start = end


def add_summary_table_slides(
    prs,
    title_text,
    mos_header,
    row_label_cols,
    col_groups,
    values,
    expr_names=None,
    *,
    config=None,
):
    """
    回傳 list[Slide]，可能產生多張投影片。

    - Group 太多：橫向分頁
    - 資料列太多：縱向分頁
    - 字體有最低限制
    - 表格幾何尺寸限制於投影片內
    """
    config = config or SummaryLayout()

    row_label_cols = [list(row) for row in row_label_cols]
    groups = list(col_groups)
    values = [list(row) for row in values]

    if not row_label_cols:
        return []

    if not groups:
        raise ValueError("沒有可輸出的 Group")

    if len(values) != len(row_label_cols):
        raise ValueError("標籤列數與數值列數不一致")

    if any(len(row) != len(groups) for row in values):
        raise ValueError("數值欄數與 Group 數量不一致")

    if expr_names is not None:
        expr_names = list(expr_names)

        if len(expr_names) != len(row_label_cols):
            raise ValueError("公式名稱列數不一致")

    if not 0 < config.min_font <= config.max_font:
        raise ValueError("字體上下限設定不正確")

    if config.max_groups_per_page < 1:
        raise ValueError("每頁 Group 上限至少為 1")

    slide_width = prs.slide_width / Inches(1)
    slide_height = prs.slide_height / Inches(1)

    table_width = slide_width - 2 * config.margin_x
    available_height = (
        slide_height
        - config.table_top
        - config.bottom_margin
    )

    if table_width <= 0 or available_height <= 0:
        raise ValueError("投影片可用表格區域不足")

    label_count = max(1, max(len(row) for row in row_label_cols))
    merge_count = min(config.merge_label_columns, label_count)

    labels = _normalise_labels(
        row_label_cols,
        label_count,
        merge_count,
    )

    headers = _header_labels(
        [_text(value) for value in row_label_cols[0]],
        label_count,
    )

    # 依內容估計標籤欄寬，再限制在合理範圍。
    label_widths = []

    for column in range(label_count):
        texts = [headers[column]] + [
            row[column] for row in labels
        ]

        longest = max(
            _text_units(text)
            for text in texts
        )

        desired = (
            longest * config.min_font / 72
            + 2 * config.cell_margin_x
        )

        label_widths.append(
            min(
                config.max_label_width,
                max(config.min_label_width, desired),
            )
        )

    expression_width = (
        config.expression_width
        if expr_names is not None else 0.0
    )

    # 數值欄不拆開數字，依最長數字確保最低字體可容納。
    number_units = max(
        _text_units(_format_value(value, labels[row_index])[0])
        for row_index, row in enumerate(values)
        for value in row
    )

    minimum_group_width = max(
        config.min_group_width,
        number_units * config.min_font / 72
        + 2 * config.cell_margin_x
        + 0.03,
    )

    label_budget = (
        table_width
        - expression_width
        - minimum_group_width
    )

    minimum_labels = config.min_label_width * label_count

    if label_budget < minimum_labels:
        raise ValueError(
            "標籤欄太多，無法保留最低欄寬與字體。"
            "請減少標籤欄數，或使用更寬的投影片。"
        )

    # 必要時縮減標籤欄寬，但不低於下限。
    if sum(label_widths) > label_budget:
        extras = [
            width - config.min_label_width
            for width in label_widths
        ]
        extra_total = sum(extras)
        remaining = label_budget - minimum_labels

        label_widths = [
            config.min_label_width
            + extra * remaining / extra_total
            for extra in extras
        ]

    group_area = (
        table_width - sum(label_widths) - expression_width
    )

    groups_per_page = min(
        config.max_groups_per_page,
        max(1, math.floor(group_area / minimum_group_width)),
    )

    horizontal_pages = math.ceil(len(groups) / groups_per_page)

    blue = RGBColor(0, 102, 153)
    white = RGBColor(255, 255, 255)
    black = RGBColor(0, 0, 0)
    alternate = RGBColor(242, 246, 250)
    yellow = RGBColor(255, 255, 204)

    created = []

    for group_start in range(0, len(groups), groups_per_page):
        group_end = min(
            group_start + groups_per_page,
            len(groups),
        )
        page_groups = groups[group_start:group_end]
        group_width = group_area / len(page_groups)

        # 依數值寬度決定字體，但不低於最低設定。
        width_font_limit = (
            (group_width - 2 * config.cell_margin_x - 0.03)
            * 72 / max(number_units, 1.0)
        )

        preferred_font = (
            config.max_font if len(labels) <= 12
            else min(config.max_font, 11.0)
        )

        font = max(
            config.min_font,
            min(preferred_font, width_font_limit),
        )

        widths = label_widths + [group_width] * len(page_groups)

        if expr_names is not None:
            widths.append(expression_width)

        header_texts = headers + [str(group) for group in page_groups]

        if expr_names is not None:
            header_texts.append(_text(mos_header))

        wrapped_headers = [
            _wrap_text(text, width, font, config)
            for text, width in zip(header_texts, widths)
        ]

        header_height = max(
            _height_for_text(
                text,
                font,
                config,
                config.min_header_height,
            )
            for text in wrapped_headers
        )

        wrapped_labels = [
            [
                _wrap_text(text, width, font, config)
                for text, width in zip(row, label_widths)
            ]
            for row in labels
        ]

        wrapped_exprs = (
            [
                _wrap_text(
                    f"{_text(expr)} 運算結果",
                    expression_width,
                    font,
                    config,
                )
                for expr in expr_names
            ]
            if expr_names is not None else None
        )

        heights = []

        for row_index, texts in enumerate(wrapped_labels):
            cell_texts = list(texts)

            if wrapped_exprs is not None:
                cell_texts.append(wrapped_exprs[row_index])

            heights.append(
                max(
                    _height_for_text(
                        text,
                        font,
                        config,
                        config.min_row_height,
                    )
                    for text in cell_texts
                )
            )

        # 根據實際估算列高縱向分頁。
        row_pages = []
        row_start = 0

        while row_start < len(labels):
            used_height = header_height
            row_end = row_start

            while (
                row_end < len(labels)
                and used_height + heights[row_end]
                <= available_height + 1e-9
            ):
                used_height += heights[row_end]
                row_end += 1

            if row_end == row_start:
                raise ValueError(
                    f"第 {row_start + 1} 列或表頭文字太長，"
                    "即使單獨一頁也放不下。"
                    "請加寬相應欄位，或縮短文字。"
                )

            row_pages.append((row_start, row_end))
            row_start = row_end

        horizontal_index = group_start // groups_per_page + 1

        for vertical_index, (row_start, row_end) in enumerate(
            row_pages,
            start=1,
        ):
            # 新建空白頁，不依賴原模板的標題 placeholder。
            slide = prs.slides.add_slide(prs.slide_layouts[6])

            title_box = slide.shapes.add_textbox(
                Inches(config.margin_x),
                Inches(0.18),
                Inches(table_width),
                Inches(0.68),
            )

            title_frame = title_box.text_frame
            title_frame.word_wrap = True
            title_frame.margin_top = 0
            title_frame.margin_bottom = 0

            paragraph = title_frame.paragraphs[0]
            paragraph.text = str(title_text)
            paragraph.font.name = config.font_name
            paragraph.font.size = Pt(config.title_font)
            paragraph.font.bold = True
            paragraph.font.color.rgb = blue

            table_height = (
                header_height + sum(heights[row_start:row_end])
            )

            shape = slide.shapes.add_table(
                row_end - row_start + 1,
                len(widths),
                Inches(config.margin_x),
                Inches(config.table_top),
                Inches(table_width),
                Inches(table_height),
            )

            table = shape.table

            # 整數 EMU 分配，確保欄寬總和不超過可用寬度。
            emu_widths = [int(Inches(width)) for width in widths]
            emu_widths[-1] += (
                int(Inches(table_width)) - sum(emu_widths)
            )

            for column, width in enumerate(emu_widths):
                table.columns[column].width = width

            table.rows[0].height = Inches(header_height)

            for column, text in enumerate(wrapped_headers):
                _style_cell(
                    table.cell(0, column),
                    text,
                    font,
                    blue,
                    white,
                    config,
                    bold=True,
                )

            for local_row, source_row in enumerate(
                range(row_start, row_end),
                start=1,
            ):
                table.rows[local_row].height = Inches(
                    heights[source_row]
                )

                for column in range(label_count):
                    _style_cell(
                        table.cell(local_row, column),
                        wrapped_labels[source_row][column],
                        font,
                        blue,
                        white,
                        config,
                        bold=(column == 0),
                    )

                for local_group, source_group in enumerate(
                    range(group_start, group_end)
                ):
                    text, highlighted = _format_value(
                        values[source_row][source_group],
                        labels[source_row],
                    )

                    background = (
                        yellow if highlighted
                        else white if source_row % 2 == 0
                        else alternate
                    )

                    _style_cell(
                        table.cell(
                            local_row,
                            label_count + local_group,
                        ),
                        text,
                        font,
                        background,
                        black,
                        config,
                    )

                if wrapped_exprs is not None:
                    _style_cell(
                        table.cell(local_row, len(widths) - 1),
                        wrapped_exprs[source_row],
                        font,
                        white,
                        black,
                        config,
                        align=PP_ALIGN.LEFT,
                    )

            _merge_labels(
                table,
                labels[row_start:row_end],
                wrapped_labels[row_start:row_end],
                merge_count,
                font,
                config,
            )

            footer = slide.shapes.add_textbox(
                Inches(config.margin_x),
                Inches(slide_height - 0.35),
                Inches(table_width),
                Inches(0.22),
            )

            paragraph = footer.text_frame.paragraphs[0]
            paragraph.text = (
                f"Group {group_start + 1}–{group_end}/{len(groups)}"
                f"  Rows {row_start + 1}–{row_end}/{len(labels)}"
                f"  Columns page {horizontal_index}/{horizontal_pages}"
                f"  Rows page {vertical_index}/{len(row_pages)}"
            )
            paragraph.font.name = config.font_name
            paragraph.font.size = Pt(9)
            paragraph.font.color.rgb = RGBColor(100, 100, 100)
            paragraph.alignment = PP_ALIGN.RIGHT

            created.append(slide)

    return created
