# -*- coding: utf-8 -*-
from __future__ import annotations

import re
from typing import Any, Dict, List, Optional, Tuple
from .core_fixes import (
    split_top_level,
    parse_float_list_keep_empty,
    iqr_filter_df,
)

import numpy as np
import pandas as pd


def safe_filename(s: Any) -> str:
    return re.sub(r'[\\/*?:"<>|]', "_", str(s))


def fmt(val: Any, digits: int = 3) -> str:
    try:
        if val is None:
            return ""
        if isinstance(val, (float, int, np.floating, np.integer)):
            if pd.isna(val):
                return ""
            return f"{float(val):.{digits}g}"
        if pd.isna(val):
            return ""
        return str(val)
    except Exception:
        return ""


def chunk_points(xs: List[float], ys: List[float], group_size: int = 3, drop_incomplete: bool = False):
    n = min(len(xs), len(ys))
    if drop_incomplete:
        n = (n // group_size) * group_size
    return [(xs[i:i + group_size], ys[i:i + group_size]) for i in range(0, n, group_size)]


def normal_ppf(p: np.ndarray) -> np.ndarray:
    """Acklam approximation"""
    p = np.asarray(p, dtype=float)
    eps = 1e-12
    p = np.clip(p, eps, 1 - eps)

    a = [-3.969683028665376e+01, 2.209460984245205e+02,
         -2.759285104469687e+02, 1.383577518672690e+02,
         -3.066479806614716e+01, 2.506628277459239e+00]
    b = [-5.447609879822406e+01, 1.615858368580409e+02,
         -1.556989798598866e+02, 6.680131188771972e+01,
         -1.328068155288572e+01]
    c = [-7.784894002430293e-03, -3.223964580411365e-01,
         -2.400758277161838e+00, -2.549732539343734e+00,
         4.374664141464968e+00, 2.938163982698783e+00]
    d = [7.784695709041462e-03, 3.224671290700398e-01,
         2.445134137142996e+00, 3.754408661907416e+00]

    plow = 0.02425
    phigh = 1 - plow
    x = np.zeros_like(p)

    m = p < plow
    if np.any(m):
        q = np.sqrt(-2 * np.log(p[m]))
        x[m] = (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / \
               ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1)

    m = (p >= plow) & (p <= phigh)
    if np.any(m):
        q = p[m] - 0.5
        r = q * q
        x[m] = (((((a[0] * r + a[1]) * r + a[2]) * r + a[3]) * r + a[4]) * r + a[5]) * q / \
               (((((b[0] * r + b[1]) * r + b[2]) * r + b[3]) * r + b[4]) * r + 1)

    m = p > phigh
    if np.any(m):
        q = np.sqrt(-2 * np.log(1 - p[m]))
        x[m] = -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / \
                ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1)
    return x
