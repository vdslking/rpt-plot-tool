# -*- coding: utf-8 -*-
from __future__ import annotations

import re
from collections import defaultdict
from dataclasses import dataclass

import numpy as np
import pandas as pd


ITEMS = (
    "Vtlgm", "Gmmax", "Vtlgm2", "Gmmax2", "Vtlgm3", "Gmmax3", "Vtlgm1",
    "Vtl", "Vts", "Vtl1", "Vtl2", "Vtl3",
    "ID8", "ID1p8", "ID25", "ID25S", "ID25G", "ID25B",
    "IS", "IB", "IG", "Ifp", "ID25Fp"
)

# 保留原本預設；新項目由使用者勾選。
DEFAULT_ITEMS = ("Vtlgm", "Vtlgm2", "Vtl", "ID8")

# 電壓類：Second - First，再轉成 mV。
VOLTAGE_ITEMS = {"Vtlgm", "Vtlgm2", "Vtlgm3", "Vtl", "Vts", "Vtl1", "Vtl2", "Vtl3", "Vtlgm1"}

# 其餘項目沿用百分比 mismatch 計算。
ITEM_LOOKUP = {item.lower(): item for item in ITEMS}

RESULT_COLUMNS = [
    "Group", "MOS", "Item", "Width", "Length", "X",
    "Sigma", "MeanDelta", "N", "NRaw", "NRemoved",
    "Pairs", "Source", "Unit",
]


def filter_mm_delta(values, enabled=False, k=1.5):
    """
    對原始 mismatch delta 做 IQR。
    回傳：
        filtered_values
        removed_count

    IQR=0 時保留原有效值，避免把退化分布全部刪掉。
    """
    values = np.asarray(values, dtype=float)
    values = values[np.isfinite(values)]

    k = float(k)

    if not np.isfinite(k) or k < 0:
        raise ValueError("IQR k 必須是大於等於 0 的有限數字")

    if not enabled or len(values) < 4:
        return values.copy(), 0

    q1, q3 = np.quantile(values, [0.25, 0.75])
    spread = q3 - q1

    if spread <= 0:
        return values.copy(), 0

    mask = (
        (values >= q1 - k * spread)
        & (values <= q3 + k * spread)
    )

    return values[mask], int((~mask).sum())


def fit_mm_coefficients(results, through_origin=True):
    """
    對每個 Group / MOS / Item 擬合原始座標：
        Sigma = A * X
    或：
        Sigma = A * X + b

    不依 Width 拆 fit，不做 log-log fit。
    所有 Sigma 點等權重。

    R2 使用 centered total sum of squares。
    通過原點時，R2 可能為負值，不截成 0。
    """
    columns = [
        "Group", "MOS", "Item",
        "CoefficientName", "Coefficient", "CoefficientUnit",
        "Intercept", "R2", "FitPoints", "DistinctX",
        "FitModel", "FitStatus",
    ]

    if results.empty:
        return pd.DataFrame(columns=columns)

    records = []

    for (group, mos, item), subset in results.groupby(
        ["Group", "MOS", "Item"],
        sort=False,
        observed=True,
        dropna=True,
    ):
        x = pd.to_numeric(subset["X"], errors="coerce").to_numpy(
            dtype=float, na_value=np.nan
        )
        y = pd.to_numeric(subset["Sigma"], errors="coerce").to_numpy(
            dtype=float, na_value=np.nan
        )

        valid = (
            np.isfinite(x)
            & np.isfinite(y)
            & (x > 0)
            & (y >= 0)
        )

        x = x[valid]
        y = y[valid]
        distinct_x = len(np.unique(x))

        name = "AVT" if item in VOLTAGE_ITEMS else "Abeta_eff"
        unit = "mV*um" if item in VOLTAGE_ITEMS else "%*um"

        record = {
            "Group": group,
            "MOS": mos,
            "Item": item,
            "CoefficientName": name,
            "Coefficient": np.nan,
            "CoefficientUnit": unit,
            "Intercept": np.nan,
            "R2": np.nan,
            "FitPoints": len(x),
            "DistinctX": distinct_x,
            "FitModel": (
                "through_origin" if through_origin else "with_intercept"
            ),
            "FitStatus": "至少需要兩個不同 X",
        }

        if len(x) < 2 or distinct_x < 2:
            records.append(record)
            continue

        if through_origin:
            design = x[:, None]
            solution, _, rank, _ = np.linalg.lstsq(
                design, y, rcond=None
            )
            slope = float(solution[0])
            intercept = 0.0
            expected_rank = 1
        else:
            design = np.column_stack([x, np.ones_like(x)])
            solution, _, rank, _ = np.linalg.lstsq(
                design, y, rcond=None
            )
            slope = float(solution[0])
            intercept = float(solution[1])
            expected_rank = 2

        if rank < expected_rank:
            record["FitStatus"] = "擬合矩陣退化"
            records.append(record)
            continue

        predicted = slope * x + intercept
        residual_ss = float(np.sum((y - predicted) ** 2))
        total_ss = float(np.sum((y - np.mean(y)) ** 2))
        r2 = 1.0 - residual_ss / total_ss if total_ss > 0 else np.nan

        record.update({
            "Coefficient": slope,
            "Intercept": intercept,
            "R2": r2,
            "FitStatus": (
                "OK" if slope >= 0
                else "負斜率：不宜解讀為有效面積係數"
            ),
        })

        records.append(record)

    return pd.DataFrame(records, columns=columns)


@dataclass(frozen=True)
class MMPair:
    item: str
    mos: str
    width: float
    length: float
    testkey: str
    block: int
    pair_number: int
    first_column: str
    second_column: str


def dimension_to_float(token):
    """p25 -> 0.25；1p8 -> 1.8；10 -> 10。"""
    text = str(token).strip().lower()

    if not re.fullmatch(r"(?:\d+(?:p\d+)?|p\d+|\d+\.\d+)", text):
        raise ValueError(f"無法解析 W/L：{token!r}")

    if text.startswith("p"):
        text = "0." + text[1:]
    else:
        text = text.replace("p", ".")

    value = float(text)

    if not np.isfinite(value) or value <= 0:
        raise ValueError(f"W/L 必須大於 0：{token!r}")

    return value


def parse_mm_column(column):
    """
    規則：
        ITEM_WIDTH_LENGTH_TESTKEY_BLOCK_MEMBER

    例如：
        Vtlgm_p25_p95_MVN04_1_2
    """
    text = str(column).strip()
    parts = text.split("_")

    if len(parts) != 6:
        return None

    item_token, width_token, length_token, testkey, block, member = parts

    item = ITEM_LOOKUP.get(item_token.lower())

    if item is None:
        return None

    # 支援：
    # MVN04 / MVP04
    # MV33VN04 / MV33VP04
    # ION01 / IOP01
    # L17HV25SN01 / L17HV25SP01
    match = re.fullmatch(
        r"(?:MV(?:\d+V)?|IO|L\d+HV\d+S)([NP])[A-Za-z0-9]*",
        testkey,
        flags=re.IGNORECASE,
    )

    if match is None:
        return None

    if not block.isdigit() or not member.isdigit():
        return None

    block = int(block)
    member = int(member)

    if member < 1:
        return None

    try:
        width = dimension_to_float(width_token)
        length = dimension_to_float(length_token)
    except ValueError:
        return None

    return {
        # 保留原始欄名，真正索引 DataFrame 時使用。
        "column": column,
        "item": item,
        "mos": "NMOS" if match.group(1).upper() == "N" else "PMOS",
        "width": width,
        "length": length,
        "testkey": testkey.upper(),
        "block": block,
        "member": member,
        "pair_number": (member + 1) // 2,
        "side": "first" if member % 2 else "second",
    }


def build_mm_pairs(columns):
    """
    回傳：
        pairs: 完整配對
        notes: 未配對警告
    """
    buckets = defaultdict(dict)
    notes = []

    for column in columns:
        info = parse_mm_column(column)

        if info is None:
            continue

        key = (
            info["item"],
            info["mos"],
            info["width"],
            info["length"],
            info["testkey"],
            info["block"],
            info["pair_number"],
        )

        side = info["side"]

        if side in buckets[key]:
            raise ValueError(
                "同一 MM 配對側出現重複欄位："
                f"{buckets[key][side]!r} / {column!r}"
            )

        buckets[key][side] = column

    pairs = []

    for key, sides in buckets.items():
        item, mos, width, length, testkey, block, pair_number = key

        if "first" not in sides or "second" not in sides:
            notes.append(
                f"未配對：{item}, {width:g}/{length:g}, "
                f"{testkey}, block={block}, pair={pair_number}"
            )
            continue

        pairs.append(
            MMPair(
                item=item,
                mos=mos,
                width=width,
                length=length,
                testkey=testkey,
                block=block,
                pair_number=pair_number,
                first_column=sides["first"],
                second_column=sides["second"],
            )
        )

    pairs.sort(
        key=lambda pair: (
            pair.mos,
            ITEMS.index(pair.item),
            pair.width,
            pair.length,
            pair.testkey,
            pair.block,
            pair.pair_number,
        )
    )

    return pairs, notes


def calculate_mm(
    df,
    pairs,
    hue_col="GroupName",
    hue_order=None,
    *,
    ratio_mode="first",
    pooling="pair",
    voltage_factor=1000.0,
    min_n=2,
    iqr_enabled=False,
    iqr_k=1.5,
):
    """
    IQR 對每個 Group / 配對的原始 delta 處理，
    不對跨尺寸 Sigma 點做整體 IQR。

    geometry 模式：
        各配對先 IQR，再合併保留的 delta。
    """
    if not df.columns.is_unique:
        raise ValueError("df_output 含重複欄名，MM 無法安全配對")

    if hue_col not in df:
        raise KeyError(f"缺少 Group 欄位：{hue_col}")

    if ratio_mode not in {"first", "symmetric"}:
        raise ValueError("百分比模式不正確")

    if pooling not in {"pair", "geometry"}:
        raise ValueError("Sigma 合併模式不正確")

    voltage_factor = float(voltage_factor)
    iqr_k = float(iqr_k)
    min_n = int(min_n)

    if not np.isfinite(voltage_factor) or voltage_factor <= 0:
        raise ValueError("電壓轉換倍率必須大於 0")

    if not np.isfinite(iqr_k) or iqr_k < 0:
        raise ValueError("IQR k 必須大於等於 0")

    if min_n < 2:
        raise ValueError("Sigma 最少需要 2 個觀測")

    order = (
        list(hue_order)
        if hue_order is not None
        else list(pd.unique(df[hue_col].dropna()))
    )

    positions = {
        group: np.flatnonzero(
            df[hue_col].eq(group)
            .fillna(False)
            .to_numpy(dtype=bool)
        )
        for group in order
    }

    columns = list(dict.fromkeys(
        column
        for pair in pairs
        for column in (pair.first_column, pair.second_column)
    ))

    missing = [column for column in columns if column not in df]

    if missing:
        raise KeyError(f"MM 缺少配對欄位：{missing}")

    numeric = {
        column: pd.to_numeric(df[column], errors="coerce")
        .to_numpy(dtype=float, na_value=np.nan)
        for column in columns
    }

    pooled = defaultdict(list)
    sources = defaultdict(list)
    raw_counts = defaultdict(int)
    representative = {}

    records = []
    skipped = 0
    total_raw = 0
    total_removed = 0

    def make_record(group, pair, delta, source, pair_count, raw_n):
        nonlocal skipped

        if len(delta) < min_n:
            skipped += 1
            return None

        sigma = float(np.std(delta, ddof=1))
        mean = float(np.mean(delta))

        if not np.isfinite(sigma) or not np.isfinite(mean):
            skipped += 1
            return None

        return {
            "Group": group,
            "MOS": pair.mos,
            "Item": pair.item,
            "Width": pair.width,
            "Length": pair.length,
            "X": 1.0 / np.sqrt(pair.width * pair.length),
            "Sigma": sigma,
            "MeanDelta": mean,
            "N": len(delta),
            "NRaw": raw_n,
            "NRemoved": raw_n - len(delta),
            "Pairs": pair_count,
            "Source": source,
            "Unit": "mV" if pair.item in VOLTAGE_ITEMS else "%",
        }

    for pair in pairs:
        first = numeric[pair.first_column]
        second = numeric[pair.second_column]

        with np.errstate(divide="ignore", invalid="ignore", over="ignore"):
            if pair.item in VOLTAGE_ITEMS:
                delta_all = (second - first) * voltage_factor
            elif ratio_mode == "first":
                delta_all = (second / first - 1.0) * 100.0
            else:
                denominator = (second + first) / 2.0
                delta_all = (second - first) / denominator * 100.0

        valid_all = (
            np.isfinite(first)
            & np.isfinite(second)
            & np.isfinite(delta_all)
        )

        source = (
            f"{pair.testkey}_{pair.block}_"
            f"{2 * pair.pair_number - 1}/{2 * pair.pair_number}"
        )

        for group in order:
            idx = positions[group]
            delta = delta_all[idx]
            delta = delta[valid_all[idx]]
            raw_n = len(delta)

            delta, removed = filter_mm_delta(
                delta,
                enabled=iqr_enabled,
                k=iqr_k,
            )

            total_raw += raw_n
            total_removed += removed

            if pooling == "pair":
                record = make_record(
                    group, pair, delta, source, 1, raw_n
                )

                if record is not None:
                    records.append(record)
            else:
                key = (
                    group, pair.mos, pair.item,
                    pair.width, pair.length,
                )

                # 即使某配對被全數排除，也保留原始計數。
                pooled[key].append(delta)
                sources[key].append(source)
                raw_counts[key] += raw_n
                representative[key] = pair

    if pooling == "geometry":
        for key, chunks in pooled.items():
            delta = np.concatenate(chunks)
            record = make_record(
                key[0],
                representative[key],
                delta,
                "; ".join(sources[key]),
                len(chunks),
                raw_counts[key],
            )

            if record is not None:
                records.append(record)

    result = pd.DataFrame(records, columns=RESULT_COLUMNS)

    return result, {
        "complete_pairs": len(pairs),
        "skipped_sigma": skipped,
        "points": len(result),
        "raw_observations": total_raw,
        "iqr_removed": total_removed,
    }
