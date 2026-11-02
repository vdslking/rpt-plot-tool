# -*- coding: utf-8 -*-
"""
產生可測試各功能的完整測試資料（數量比 make_test_data.py 大很多）。

輸出到 test_data_full/：
  measurements.csv     主資料（Lot x Wafer x Site，含 GroupName）
  MAP.csv              Site -> 座標（Wafer Map / Radius 分組用）
  plot_settings.csv    複製根目錄設定檔 + 追加 K-chart / Corner 測試列
  SPEC file.csv        Box plot 的 LSL/TARGET/USL
  Summarytable.csv     Summary PPT 匯出用
  expanded_group.csv   Lot/Wafer -> GroupName 對照

涵蓋功能：
  Scatter/Box、IQR、Regression、log 軸、Wafer median、Radius center/edge、
  probability chart、Boxplot 子視窗、Wafer Map、Radius Plot、
  K-chart（追加 Category=K-chart 設定）、Corner in/out、
  MM plot（Vtlgm_p25_p95_MVN04_1_2 格式）、
  W/L Trend Fin 格式（VtlN_fp_fin20_p086_IO_UD1p2）、
  Well Isolation（IOF_TESTRULE_1p2_3 格式）、暫時刪除（框選+Del）。

用法（在專案根目錄）：
    python make_test_data_full.py
"""
from __future__ import annotations

import re
from pathlib import Path

import numpy as np
import pandas as pd

RNG = np.random.default_rng(20261101)

ROOT = Path(__file__).resolve().parent
OUT = ROOT / "test_data_full"

# ---- 資料規模：4 Lot x 8 Wafer x 25 Site = 800 列 ----
LOTS = ["AAA01", "AAA02", "BBB01", "BBB02"]
GROUP_OF_LOT = {"AAA01": "LOT-A", "AAA02": "LOT-A", "BBB01": "LOT-B", "BBB02": "LOT-C"}
WAFERS = list(range(1, 9))
SITES = [str(i) for i in range(1, 26)]  # 25 sites -> 5x5 die grid

EXPRESSION_KEYWORDS = {
    "median", "mean", "log10", "log", "abs", "sqrt", "exp",
    "min", "max", "std", "sum", "count", "true", "false",
}


def extract_columns_from_settings(settings_df: pd.DataFrame) -> set:
    """從 plot_settings.csv 的 x_col/y_col 公式解析所有資料欄位名稱。"""
    columns = set()
    pattern = re.compile(r"`([^`]+)`|[A-Za-z_][A-Za-z0-9_]*")
    for col in ("x_col", "y_col"):
        if col not in settings_df.columns:
            continue
        for text in settings_df[col].dropna().astype(str):
            for match in pattern.finditer(text):
                token = match.group(1) or match.group(0)
                if match.group(0) in EXPRESSION_KEYWORDS:
                    continue
                if token.strip():
                    columns.add(token.strip())
    return columns


def gen_values(name: str, n: int) -> np.ndarray:
    """依欄名猜分布，產生接近真實的量測值。"""
    low = name.lower()
    if "toxinv" in low:
        values = RNG.normal(14.5, 0.4, n)
    elif "cov" in low or "cginv" in low:
        values = RNG.normal(1.0, 0.12, n)
    elif "jg" in low or "igd" in low:
        values = 10 ** RNG.normal(4.2, 0.8, n)
    elif "iof" in low:
        values = 10 ** RNG.normal(2.5, 1.0, n)
    elif "ion" in low:
        values = RNG.normal(450, 60, n)
    elif "dibl" in low:
        values = RNG.normal(62, 8, n)
    elif "lpoly" in low or "leff" in low:
        values = RNG.normal(22.5, 1.5, n)
    elif "rtotal" in low:
        values = RNG.normal(550, 40, n)
    elif low.startswith("vt"):
        values = RNG.normal(0.15, 0.03, n)
    elif "gmmax" in low:
        values = RNG.normal(900, 90, n)
    elif "id8" in low or "id1p8" in low or "id25" in low:
        values = RNG.normal(1.0, 0.1, n)
    elif "ifp" in low:
        values = RNG.normal(0.5, 0.05, n)
    else:
        values = RNG.normal(10, 2, n)

    # 加入少量 NaN 與離群值，測試缺值處理與 IQR
    nan_idx = RNG.choice(n, max(1, int(n * 0.015)), replace=False)
    values[nan_idx] = np.nan
    out_idx = RNG.choice(n, max(1, int(n * 0.01)), replace=False)
    values[out_idx] *= RNG.choice([6.0, -4.0], size=len(out_idx))
    return values


def build_measurements(columns: set) -> pd.DataFrame:
    rows = []
    for lot in LOTS:
        for wafer in WAFERS:
            for site in SITES:
                rows.append((lot, wafer, site))

    n = len(rows)
    df = pd.DataFrame(rows, columns=["Lot", "Wafer", "Site"])
    df["GroupName"] = df["Lot"].map(GROUP_OF_LOT)
    df["corr_lot"] = df["Lot"].str[:5]
    df["lot_wafer"] = df["corr_lot"] + "-" + df["Wafer"].astype(str)

    # 每個 lot 加一個 group offset，讓 group 之間有可視差異
    group_shift = df["GroupName"].map(
        {"LOT-A": 0.0, "LOT-B": 0.05, "LOT-C": -0.04}
    ).to_numpy()

    for column in sorted(columns):
        if column in df.columns:
            continue
        values = gen_values(column, n)
        if column.lower().startswith("vt"):
            values = values + group_shift
        df[column] = values

    # 保留原本小測試資料的特殊欄位（含空白欄名、log 測試欄）
    df["欄位 含空白"] = RNG.normal(5, 1, n)
    df["PositiveX"] = 10 ** RNG.normal(0.5, 0.5, n)
    return df


def build_mm_columns(n: int) -> dict:
    """MM plot：ITEM_WIDTH_LENGTH_TESTKEY_BLOCK_MEMBER（6 token）。"""
    data = {}
    for item in ("Vtlgm", "Vtl", "ID8"):
        for width in ("p25", "p95"):
            for testkey in ("MVN04", "MVP04"):
                for member in (1, 2, 3, 4):
                    name = f"{item}_{width}_p95_{testkey}_1_{member}"
                    base = 1.0 if item != "Vtlgm" else 0.3
                    data[name] = base + RNG.normal(0, 0.02, n)
    return data


def build_wl_columns(n: int) -> dict:
    """W/L Trend Fin 格式：ITEM_fp_finN_LENGTH_IO_TESTKEY。"""
    data = {}
    for device in ("VtlN", "VtlP"):
        for fin in (4, 8, 20):
            for length in ("p016", "p032", "p086", "p150"):
                for testkey in ("UD1p2", "UD0p9"):
                    name = f"{device}_fp_fin{fin}_{length}_IO_{testkey}"
                    data[name] = 0.15 + 0.001 * fin + RNG.normal(0, 0.01, n)
    return data


def build_well_iso_columns(n: int) -> dict:
    """Well Isolation：MEASURE_RULE_X（X token 含 p 小數點）。"""
    data = {}
    for measure in ("IOF", "IOFS", "BVD"):
        for x_token in ("1p0", "1p2", "1p5", "2p0"):
            name = f"{measure}_TESTRULE_{x_token}_3"
            data[name] = np.abs(RNG.normal(10, 2, n))
    return data


def build_map_csv() -> pd.DataFrame:
    """5x5 die grid，中心 (0,0)，step 50 -> radius 最大約 141mm。"""
    rows = []
    for site, (sx, sy) in zip(
        SITES, [(x, y) for y in range(-2, 3) for x in range(-2, 3)]
    ):
        rows.append(
            {
                "SITE_NAME": site,
                "SHOT_X": sx,
                "SHOT_Y": sy,
                "X_step": 50,
                "Y_step": 50,
                "offset_X": 0,
                "offset_Y": 0,
            }
        )
    return pd.DataFrame(rows)


def augment_settings(settings_df: pd.DataFrame) -> pd.DataFrame:
    """追加 K-chart 與 Corner 測試設定列。"""
    extra = []
    base = {
        "x-factor": 1.0, "y-factor": 1.0, "log_x": False, "log_y": False,
        "Corner": False, "Corner_X": "", "Corner_Y": "",
        "Target_X": "", "Target_Y": "", "layout_type": 1,
    }

    k_rows = [
        ("VtsN_fin4_p25_p7V_uL", "0.10,0.15,0.20", "K-chart1"),
        ("IONDN_fin4_p25_p7V_uL", "300,450,600", "K-chart1"),
        ("DIBLN_fin4_p016_p7V_uL", "45,62,80", "K-chart2"),
    ]
    for col, target, category in k_rows:
        row = dict(base)
        row.update({"title": f"KC {col}", "x_col": col, "y_col": "",
                    "xlabel": col, "ylabel": "", "Target_X": target,
                    "Category": category})
        extra.append(row)

    corner_row = dict(base)
    corner_row.update({
        "title": "90 Corner Test (Vts vs Ion)",
        "x_col": "VtsN_fin4_p25_p7V_uL",
        "y_col": "IONDN_fin4_p25_p7V_uL",
        "xlabel": "Vts (V)", "ylabel": "Ion (uA/um)",
        "Corner": True,
        "Corner_X": "0.10,0.10,0.20,0.20",
        "Corner_Y": "330,570,570,330",
        "Target_X": ",0.15,", "Target_Y": ",450,",
        "Category": "",
    })
    extra.append(corner_row)

    extra_df = pd.DataFrame(extra)
    for column in settings_df.columns:
        if column not in extra_df.columns:
            extra_df[column] = ""
    extra_df = extra_df[settings_df.columns]
    return pd.concat([settings_df, extra_df], ignore_index=True)


def main():
    OUT.mkdir(exist_ok=True)

    settings_path = ROOT / "plot_settings.csv"
    if settings_path.exists():
        settings_df = pd.read_csv(settings_path)
    else:
        raise SystemExit(f"找不到 {settings_path}，請先確認根目錄有 plot_settings.csv")

    columns = extract_columns_from_settings(settings_df)
    print(f"從 plot_settings.csv 解析出 {len(columns)} 個欄位")

    df = build_measurements(columns)
    df.update(pd.DataFrame(build_mm_columns(len(df)), index=df.index))
    df.update(pd.DataFrame(build_wl_columns(len(df)), index=df.index))
    df.update(pd.DataFrame(build_well_iso_columns(len(df)), index=df.index))

    print(f"資料列數：{len(df)}，欄位數：{len(df.columns)}")

    # 檢查設定檔引用的欄位是否都產生到了
    missing = sorted(c for c in columns if c not in df.columns)
    if missing:
        print(f"警告：以下欄位無法自動產生（請手動補）：{missing}")

    map_df = build_map_csv()

    # SPEC：挑幾個 box plot 常用欄位
    spec_items = [c for c in ("VtsN_fin4_p25_p7V_uL", "IONDN_fin4_p25_p7V_uL",
                              "IOFDN_fin4_p25_p7V_uL", "DIBLN_fin4_p016_p7V_uL")
                  if c in df.columns]
    spec = pd.DataFrame({
        "Item": spec_items,
        "FAC": [1.0] * len(spec_items),
        "SPEC Lo": [0.10, 300.0, 10.0, 45.0][: len(spec_items)],
        "TARGET": [0.15, 450.0, 190.0, 62.0][: len(spec_items)],
        "SPEC Hi": [0.20, 600.0, 3000.0, 80.0][: len(spec_items)],
    })

    summary = pd.DataFrame({
        "Table Number": [1, 1, 2, 2],
        "table name": [
            "NFET,TEST,Vts, V,0,0,0",
            "NFET,TEST,Ion,uA/um,0,0,0",
            "PFET,TEST,Vts, V,0,0,0",
            "PFET,TEST,Ioff,pA/um,0,0,0",
        ],
        "Dataframe Column name": [
            "median(VtsN_fin4_p25_p7V_uL)",
            "median(IONDN_fin4_p25_p7V_uL)",
            "median(VtsP_fin4_p25_p7V_uL)",
            "median(IOFDP_fin4_p25_p7V_uL)",
        ],
        "Device": ["NFET", "NFET", "PFET", "PFET"],
        "MOS Type": ["N", "N", "P", "P"],
    })

    expanded = (
        df[["corr_lot", "Wafer", "GroupName"]]
        .drop_duplicates()
        .sort_values(["corr_lot", "Wafer"])
        .reset_index(drop=True)
    )

    def save(frame, name):
        frame.to_csv(OUT / name, index=False, encoding="utf-8-sig")
        print(f"  寫入 {name}")

    print("輸出檔案：")
    save(df, "measurements.csv")
    save(map_df, "MAP.csv")
    save(augment_settings(settings_df), "plot_settings.csv")
    save(spec, "SPEC file.csv")
    save(summary, "Summarytable.csv")
    save(expanded, "expanded_group.csv")

    print(f"\n完成：{OUT}")
    print("載入方式：主程式選 measurements.csv，設定檔選 test_data_full/plot_settings.csv")


if __name__ == "__main__":
    main()
