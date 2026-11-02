# -*- coding: utf-8 -*-
from __future__ import annotations

import numpy as np

import pandas as pd

from .expressions import ExpressionEngine

from .utils import iqr_filter_df, parse_float_list_keep_empty


def self_test_core():
    """不開 GUI 的核心測試：expression / agg / iqr / target parsing / setting parse"""
    df = pd.DataFrame({
        "Lot": ["ABCDE1", "ABCDE2", "FGHIJ1", "FGHIJ2"],
        "Wafer": [1, 1, 2, 2],
        "GroupName": ["G1", "G1", "G2", "G2"],
        "A": [1, 2, 3, 4],
        "B": [10, 20, 30, 40],
    })
    df["corr_lot"] = df["Lot"].astype(str).str[:5]
    df["lot_wafer"] = df["Lot"].astype(str) + "_" + df["Wafer"].astype(str)

    eng = ExpressionEngine()
    s1 = eng.eval_expr(df, 1, "A*2 + B")
    assert np.allclose(s1.values, np.array([12, 24, 36, 48]), equal_nan=True)

    s2 = eng.eval_with_agg(df, 1, "mean(A)", group_cols=["GroupName", "Wafer"])
    assert np.allclose(s2.values, np.array([1.5, 1.5, 3.5, 3.5]), equal_nan=True)

    tx = parse_float_list_keep_empty("1,,3")
    assert len(tx) == 3 and np.isnan(tx[1])

    df2 = pd.DataFrame({"x": [1, 2, 3, 1000]})
    df2f = iqr_filter_df(df2, "x", k=1.5)
    assert df2f["x"].max() < 1000

    print("[self_test_core] OK")
