# -*- coding: utf-8 -*-
from __future__ import annotations

import os
import traceback

import pandas as pd
from tkinter import filedialog, messagebox
from tkinterdnd2 import TkinterDnD

from .app import PlotApp
from .data import load_and_group_data
from .parsers import load_spec_df


def main():
    root = TkinterDnD.Tk()
    root.withdraw()

    try:
        paths = filedialog.askopenfilenames(
            parent=root,
            title="選擇資料檔案",
            filetypes=[
                (
                    "支援的資料檔",
                    "*.csv *.parquet *.rpt *.RPT "
                    "*.long *.LONG *.ad5 *.AD5",
                ),
                ("CSV", "*.csv"),
                ("Parquet", "*.parquet"),
                ("所有檔案", "*.*"),
            ],
        )

        if not paths:
            return

        settings_path = filedialog.askopenfilename(
            parent=root,
            title="選擇 plot_settings.csv",
            filetypes=[
                ("CSV", "*.csv"),
                ("所有檔案", "*.*"),
            ],
        )

        if not settings_path:
            return

        settings_df = pd.read_csv(settings_path)

        required = {"title", "x_col", "y_col"}
        missing = required - set(settings_df.columns)

        if missing:
            raise ValueError(
                f"設定檔缺少欄位：{', '.join(sorted(missing))}"
            )

        # 保留設定檔原本的列順序與空白設定列。
        # 空白 title 是 PPT 匯出的停止標記，不能刪掉。
        settings_df = settings_df.copy()

        for column in ["title", "x_col", "y_col"]:
            settings_df[column] = (
                settings_df[column]
                .fillna("")
                .astype(str)
                .str.strip()
            )

        if settings_df.empty or not settings_df["title"].ne("").any():
            raise ValueError("設定檔沒有可用設定")

        #if settings_df["title"].duplicated().any():
        #raise ValueError("設定檔 title 不可重複")

        df_output, expanded_group_df = load_and_group_data(
            root,
            paths,
        )

        folder = os.path.dirname(paths[0])
        spec_df = load_spec_df(
            os.path.join(folder, "SPEC file.csv")
        )

        root.deiconify()

        # 保留 App 參考。
        root.plot_app = PlotApp(
            root,
            df_output=df_output,
            settings_df=settings_df,
            spec_df=spec_df,
            expanded_group_df=expanded_group_df,
        )

        root.mainloop()

    except Exception as exc:
        traceback.print_exc()
        messagebox.showerror(
            "啟動失敗",
            f"{type(exc).__name__}: {exc}",
            parent=root,
        )

    finally:
        try:
            root.destroy()
        except Exception:
            pass
