# -*- coding: utf-8 -*-
from pathlib import Path
import numpy as np
import pandas as pd


def main():
    folder = Path("test_data")
    folder.mkdir(exist_ok=True)

    # G1 有兩個不同 Lot，但 Wafer 都是 1。
    # 用來驗證是否錯誤跨 Lot 聚合。
    df = pd.DataFrame({
        "Lot": [
            "AAAAA1", "AAAAA1", "AAAAA2", "AAAAA2",
            "BBBBB1", "BBBBB1", "BBBBB1", "BBBBB1",
        ],
        "Wafer": [1] * 8,
        "Site": ["1", "2", "3", "4"] * 2,
        "GroupName": ["G1"] * 4 + ["G2"] * 4,
        "A": [1, 2, 10, 20, 3, 4, 5, 6],
        "B": [10, 20, 100, 200, 30, 40, 50, 60],
        "X": [-1, 0, 1, 2, 1, 2, 3, 4],
        "Y": [2, 4, 6, 8, 12, 14, 16, 18],
        "PositiveX": [1, 2, 4, 8] * 2,
        "Outlier": [1, 2, 3, 1000] * 2,
        "IOF_TEST": [-1e-9, 0, 1e-9, 1e-6] * 2,
        "欄位 含空白": [1, 2, 3, 4, 5, 6, 7, 8],
    })

    df["LogY"] = 10 ** (0.2 * df["PositiveX"] + 1)
    df["LogXY"] = 3 * df["PositiveX"] ** 2

    mapping = pd.DataFrame({
        "SITE_NAME": ["1", "2", "3", "4"],
        "SHOT_X": [0, 1, 2, 3],
        "SHOT_Y": [0, 0, 0, 0],
        "X_step": [50] * 4,
        "Y_step": [50] * 4,
        "offset_X": [0] * 4,
        "offset_Y": [0] * 4,
    })

    settings = pd.DataFrame([
        {
            "title": "01 Linear",
            "x_col": "X",
            "y_col": "Y",
            "Target_X": "-1,1,3",
            "Target_Y": "2,6,10",
        },
        {
            "title": "02 Mixed Aggregate",
            "x_col": "A,mean(A)",
            "y_col": "B,mean(B)",
        },
        {
            "title": "03 Multi-column Median",
            "x_col": "median(A,B)",
            "y_col": "mean(A,B)",
        },
        {
            "title": "04 Scientific",
            "x_col": "1e-6*A",
            "y_col": "`欄位 含空白`*2",
        },
        {
            "title": "05 Log X",
            "x_col": "PositiveX",
            "y_col": "2*log10(PositiveX)+1",
            "log_x": True,
            "Target_X": "1,4,8",
            "Target_Y": f"1,{2*np.log10(4)+1},3",
        },
        {
            "title": "06 Log Y",
            "x_col": "PositiveX",
            "y_col": "LogY",
            "log_y": True,
            "Target_X": "1,4,8",
            "Target_Y": f"10,{10**1.8},1000",
        },
        {
            "title": "07 Log XY",
            "x_col": "PositiveX",
            "y_col": "LogXY",
            "log_x": True,
            "log_y": True,
            "Target_X": "1,4,8",
            "Target_Y": "3,48,192",
        },
    ])

    defaults = {
        "xlabel": "X",
        "ylabel": "Y",
        "x-factor": 1.0,
        "y-factor": 1.0,
        "log_x": False,
        "log_y": False,
        "Corner": False,
        "Corner_X": "",
        "Corner_Y": "",
        "Target_X": "",
        "Target_Y": "",
        "Category": "",
        "layout_type": 1,
    }

    for column, default in defaults.items():
        if column not in settings:
            settings[column] = default
        else:
            settings[column] = settings[column].fillna(default)

    expanded = pd.DataFrame({
        "corr_lot": ["AAAAA", "BBBBB"],
        "Wafer": [1, 1],
        "GroupName": ["G1", "G2"],
    })

    spec = pd.DataFrame({
        "Item": ["Outlier", "IOF_TEST"],
        "FAC": [1.0, 1.0],
        "SPEC Lo": [0.0, 1e-10],
        "TARGET": [2.0, 1e-9],
        "SPEC Hi": [10.0, 1e-5],
    })

    summary = pd.DataFrame({
        "Table Number": [1, 1, 1],
        "table name": [
            "Device,TEST,A,unit,0,0,0",
            ",TEST,B,unit,0,0,0",
            ",TEST,A+B,unit,0,0,0",
        ],
        "Dataframe Column name": [
            "median(A)",
            "mean(B)",
            "median(A,B)",
        ],
        "Device": ["Synthetic"] * 3,
        "MOS Type": ["N"] * 3,
    })

    def save(frame, name):
        frame.to_csv(
            folder / name,
            index=False,
            encoding="utf-8-sig",
        )

    save(df, "measurements.csv")
    save(df.iloc[:4], "measurements_part1.csv")
    save(df.iloc[4:], "measurements_part2.csv")
    save(mapping, "MAP.csv")
    save(settings, "plot_settings.csv")
    save(expanded, "expanded_group.csv")
    save(spec, "SPEC file.csv")
    save(summary, "Summarytable.csv")

    with_map = df.merge(
        mapping,
        left_on="Site",
        right_on="SITE_NAME",
        validate="many_to_one",
    ).drop(columns="SITE_NAME")

    save(with_map, "measurements_with_map.csv")

    print(f"測試資料已建立：{folder.resolve()}")


if __name__ == "__main__":
    main()
