# -*- coding: utf-8 -*-
from __future__ import annotations

import os
import re
from collections import defaultdict
from typing import Any, Dict, List, Optional, Tuple

import pandas as pd

from .constants import RPT_MAPPING


def load_spec_df(spec_path: str) -> pd.DataFrame:
    try:
        spec_df = pd.read_csv(spec_path, skipinitialspace=True)
        for c in ["FAC", "SPEC Lo", "TARGET", "SPEC Hi"]:
            if c in spec_df.columns:
                spec_df[c] = pd.to_numeric(spec_df[c], errors="coerce")
        return spec_df
    except Exception:
        return pd.DataFrame()


def parse_rpt_files(file_paths: Tuple[str, ...]) -> pd.DataFrame:
    """
    解析多個 RPT，輸出 DataFrame：
    Lot, Wafer, Site, <params...>
    """
    rows: List[Dict[str, Any]] = []

    for file_path in file_paths:
        filename = os.path.basename(file_path)
        print(f"[INFO] Parsing RPT: {filename}")

        with open(file_path, encoding="utf-8") as f:
            lines = f.readlines()

        lot: Optional[str] = None
        i = 0
        while i < len(lines):
            line = lines[i]

            if "LOT=" in line:
                lot_match = re.search(r"LOT=\s*(\S+)", line)
                if lot_match:
                    lot = lot_match.group(1).strip()

            if line.strip().startswith("*** WAFER"):
                wafer_match = re.search(r"WAFER\s+(\d+)", line)
                wafer = wafer_match.group(1).strip() if wafer_match else ""

                parts = [p.strip() for p in line.strip().split("\t") if p.strip()]
                site_names = parts[1:]
                site_names = [s for s in site_names if s]

                # gather param lines
                param_lines = []
                j = i + 1
                while j < len(lines):
                    l = lines[j]
                    if l.strip() == "" or l.strip().startswith("*** WAFER"):
                        break
                    param_lines.append(l)
                    j += 1

                param_dict: Dict[str, List[Any]] = {}
                for pl in param_lines:
                    pl_cleaned = re.sub(r"\t\s\t", "\t\t", pl.strip())
                    parts2 = [p for p in re.split(r"\t+", pl_cleaned) if p]
                    if len(parts2) < 3:
                        continue
                    param_name = parts2[1].strip()
                    values = parts2[2:]
                    param_dict[param_name] = values

                for idx, site in enumerate(site_names):
                    row = {"Lot": lot, "Wafer": wafer, "Site": site}
                    for param, vals in param_dict.items():
                        v = vals[idx] if idx < len(vals) else ""
                        row[param] = v
                    rows.append(row)

                i = j
            else:
                i += 1

    df = pd.DataFrame(rows).dropna(how="all")
    if df.empty:
        return df
    df = df[df["Site"].astype(str).str.strip() != ""]
    return df


def parse_long_files(file_paths: Tuple[str, ...]) -> pd.DataFrame:
    """
    解析多個 .long 檔案，自動轉換機台座標至實體 RPT Site，輸出 DataFrame。

    座標轉換：
    - AHC1Y:
        shot_x = 6 - ad5_y
        shot_y = ad5_x - 5

    - AHC1X:
        shot_x = ad5_x - 7
        shot_y = ad5_y - 5
    """
    rows: List[Dict[str, Any]] = []
    from collections import defaultdict

    for file_path in file_paths:
        filename = os.path.basename(file_path)
        print(f"[INFO] Parsing LONG: {filename}")

        # 從檔名判斷 X 軸或 Y 軸量測
        # 例如：
        # L5509720C_AHC1Y_AQ57_234_CORE_M3_07212026_141633.long
        # L5509720C_AHC1X_AQ57_261_SRIO_M3_07212026_163421.long
        axis_match = re.search(
            r"(?:^|_)([A-Z]{3}\d)([XY])(?:_|$)",
            filename,
            flags=re.IGNORECASE
        )

        if axis_match:
            machine_model = axis_match.group(1).upper()
            measure_axis = axis_match.group(2).upper()

            print(
                f"[INFO] Machine Model: {machine_model}, "
                f"Measurement Axis: {measure_axis}"
            )
        else:
            raise ValueError(
                f"無法從檔名判斷機台型號與 X/Y 軸：{filename}"
            )

        print(f"[INFO] Measurement Axis: {measure_axis}")

        with open(file_path, encoding="utf-8", errors="replace") as f:
            lines = f.readlines()

        lot: Optional[str] = None
        file_data = defaultdict(dict)
        current_site_info = []

        for line in lines:
            line_strip = line.strip()

            if not line_strip:
                continue

            # 1. 解析 Lot ID
            if "<Lot_ID>" in line:
                lot_match = re.search(r"<Lot_ID>\s*:\s*(\S+)", line)
                if lot_match:
                    lot = lot_match.group(1).strip()
                continue

            # 2. 偵測表頭列，擷取 Wafer 與 XY 座標並進行轉換
            if "No./DataType" in line_strip:
                headers = re.split(r"\s+", line_strip)
                current_site_info = []

                for idx, h in enumerate(headers):
                    # 擷取 <940-1>(2,6)
                    # wafer = 940
                    # ad5_x = 2
                    # ad5_y = 6
                    m = re.search(
                        r"<([^->]+)-\d+>\(([-]?\d+),([-]?\d+)\)",
                        h
                    )

                    if not m:
                        continue

                    wafer = m.group(1).strip()
                    ad5_x = int(m.group(2))
                    ad5_y = int(m.group(3))

                    # 根據檔名中的量測軸向，使用不同座標轉換公式
                    if measure_axis == "X":
                        shot_x = ad5_x - 6
                        shot_y = ad5_y - 5
                    else:
                        # Y 軸使用原本的轉換公式
                        shot_x = 6 - ad5_y
                        shot_y = ad5_x - 5

                    # 查表取得真實 Site
                    real_site = RPT_MAPPING.get(
                        (shot_x, shot_y),
                        f"Unknown({ad5_x},{ad5_y})"
                    )
                    print(
                        f"[LONG PARSE DEBUG] "
                        f"File={filename}, "
                        f"Axis={measure_axis}, "
                        f"Header={h}, "
                        f"AD5=({ad5_x},{ad5_y}), "
                        f"SHOT=({shot_x},{shot_y}), "
                        f"Site={real_site}"
                    )
                    current_site_info.append(
                        (idx, wafer, real_site)
                    )

                continue

            # 3. 偵測資料列並填入對應數值
            if current_site_info and re.match(r"^\d+", line_strip):
                parts = re.split(r"\s+", line_strip)

                if len(parts) >= 3:
                    param_name = parts[1]

                    for col_idx, wafer, site in current_site_info:
                        if col_idx >= len(parts):
                            continue

                        val_str = parts[col_idx]

                        # 嘗試轉為浮點數
                        try:
                            val = float(val_str)
                        except ValueError:
                            val = val_str

                        file_data[(wafer, site)][param_name] = val

        # 將收集到的資料轉成 DataFrame rows
        for (wafer, site), params in file_data.items():
            row = {
                "Lot": lot,
                "Wafer": wafer,
                "Site": site
            }
            row.update(params)
            rows.append(row)

    df = pd.DataFrame(rows).dropna(how="all")

    if not df.empty:
        # 清除 Site 為空的異常行
        df = df[
            df["Site"].astype(str).str.strip() != ""
        ]

        # 進行排序
        df["Wafer"] = df["Wafer"].astype(str)

        df["_Site_Sort"] = pd.to_numeric(
            df["Site"],
            errors="coerce"
        )

        df = (
            df.sort_values(
                by=["Lot", "Wafer", "_Site_Sort"]
            )
            .reset_index(drop=True)
        )

        df = df.drop(columns=["_Site_Sort"])

    return df


def parse_ad5_files(file_paths: Tuple[str, ...]) -> pd.DataFrame:
    """
    解析多個 .ad5 檔案，自動判斷 X/Y 軸，
    並將機台座標轉換成實體 RPT Site，輸出 DataFrame。

    X 軸轉換：
        shot_x = ad5_x - 6
        shot_y = ad5_y - 5

    Y 軸轉換：
        shot_x = 6 - ad5_y
        shot_y = ad5_x - 5
    """
    site_data = {}

    for file_path in file_paths:
        filename = os.path.basename(file_path)
        print(f"[INFO] Parsing AD5: {filename}")

        # ==================================================
        # 從檔名取得機台型號與量測方向
        #
        # 支援：
        # AHC1X、AHC1Y
        # AJF0X、AJF0Y
        # AGJ7X、AGJ7Y
        # ==================================================
        axis_match = re.search(
            r"(?:^|_)([A-Z]{3}\d)([XY])(?:_|$)",
            filename,
            flags=re.IGNORECASE
        )

        if not axis_match:
            raise ValueError(
                f"無法從 AD5 檔名判斷機台型號與 X/Y 軸：{filename}"
            )

        machine_model = axis_match.group(1).upper()
        measure_axis = axis_match.group(2).upper()

        print(
            f"[INFO] Machine Model: {machine_model}, "
            f"Measurement Axis: {measure_axis}"
        )

        with open(
            file_path,
            "r",
            encoding="utf-8",
            errors="replace"
        ) as f:
            lines = f.read().splitlines()

        lot_id = "UNKNOWN"
        current_wafer = ""
        current_param = ""

        idx = 0

        while idx < len(lines):
            line = lines[idx].strip()

            # 1. 擷取 Lot ID
            if line.startswith("#HS"):
                try:
                    lot_id = lines[idx + 4].strip()
                except IndexError:
                    pass
                idx += 1
                continue

            # 2. 擷取 Wafer ID 與測項名稱
            if line.startswith("#SN"):
                try:
                    current_wafer = lines[idx + 1].strip()
                    current_param = lines[idx + 2].strip()
                    idx += 3
                except IndexError:
                    idx += 1
                continue

            # 3. 擷取 Die 數值並進行座標轉換
            if line.startswith("#SV"):
                try:
                    count = int(line.split()[1])
                except (IndexError, ValueError):
                    idx += 1
                    continue

                sv_lines = lines[
                    idx + 1:
                    idx + 1 + count
                ]

                # 數據每 3 行一組：
                # X 座標、Y 座標、測量值
                for j in range(0, len(sv_lines), 3):
                    if j + 2 >= len(sv_lines):
                        continue

                    try:
                        ad5_x = int(sv_lines[j].strip())
                        ad5_y = int(sv_lines[j + 1].strip())
                    except ValueError:
                        print(
                            f"[WARNING] 無法解析 AD5 座標："
                            f"File={filename}, "
                            f"X={sv_lines[j]!r}, "
                            f"Y={sv_lines[j + 1]!r}"
                        )
                        continue

                    val_str = sv_lines[j + 2].strip()

                    # =========================================
                    # 根據檔名中的 X/Y 軸使用不同轉換公式
                    # =========================================
                    if measure_axis == "X":
                        # X 軸中心為 AD5=(6,5)
                        shot_x = ad5_x - 6
                        shot_y = ad5_y - 5
                    else:
                        # Y 軸中心為 AD5=(5,6)
                        shot_x = 6 - ad5_y
                        shot_y = ad5_x - 5

                    # 查表取得實際 Site
                    real_site = RPT_MAPPING.get(
                        (shot_x, shot_y),
                        f"Unknown({ad5_x},{ad5_y})"
                    )

                    # 座標轉換 Debug
                    print(
                        f"[AD5 PARSE DEBUG] "
                        f"File={filename}, "
                        f"Model={machine_model}, "
                        f"Axis={measure_axis}, "
                        f"Wafer={current_wafer}, "
                        f"AD5=({ad5_x},{ad5_y}), "
                        f"SHOT=({shot_x},{shot_y}), "
                        f"Site={real_site}"
                    )

                    try:
                        val = float(val_str)
                    except ValueError:
                        val = val_str

                    key = (
                        lot_id,
                        current_wafer,
                        real_site
                    )

                    if key not in site_data:
                        site_data[key] = {}

                    site_data[key][current_param] = val

                idx += count + 1
                continue

            idx += 1

    # 4. 將字典轉為 DataFrame
    rows = []

    for (
        lot,
        wafer,
        site_id
    ), params_dict in site_data.items():

        row_dict = {
            "Lot": lot,
            "Wafer": wafer,
            "Site": site_id
        }

        row_dict.update(params_dict)
        rows.append(row_dict)

    df = pd.DataFrame(rows)

    # 5. 清理與排序
    if not df.empty:
        df["Wafer"] = df["Wafer"].astype(str)

        # 建立 Site 排序輔助欄位
        df["_Site_Sort"] = pd.to_numeric(
            df["Site"],
            errors="coerce"
        )

        df = (
            df.sort_values(
                by=["Lot", "Wafer", "_Site_Sort"]
            )
            .reset_index(drop=True)
        )

        df = df.drop(columns=["_Site_Sort"])

    print(
        f"[INFO] 轉換完成！總共 {len(df)} 行 (Die)，"
        f"{len(df.columns)} 個欄位。"
    )

    return df
