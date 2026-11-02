# -*- coding: utf-8 -*-
from __future__ import annotations

from dataclasses import dataclass
from typing import Any, Dict, List, Optional, Tuple

import pandas as pd


@dataclass(frozen=True)
class Setting:
    title: str
    x_exprs: Tuple[str, ...]
    y_exprs: Tuple[str, ...]
    xlabel: str
    ylabel: str
    x_factor: float
    y_factor: float
    log_x: bool
    log_y: bool
    do_corner: bool
    target_x: Tuple[float, ...]
    target_y: Tuple[float, ...]
    corner_x: Tuple[float, ...]
    corner_y: Tuple[float, ...]
    raw_row: pd.Series  # 保留原 row，右鍵功能仍可用 Target_X / Target_Y 字串等


@dataclass
class PlotState:
    df_merged: Optional[pd.DataFrame] = None
    hue_col: Optional[str] = None
    hue_order: Optional[List[Any]] = None
    color_dict: Optional[Dict[Any, Any]] = None
    setting: Optional[Setting] = None
    log_x: bool = False
    log_y: bool = False
