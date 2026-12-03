# -*- coding: utf-8 -*-
from __future__ import annotations

import ast
import re
from collections import OrderedDict
from pathlib import Path

import numpy as np
import pandas as pd


MAP_COLUMNS = [
    "SHOT_X", "SHOT_Y",
    "X_step", "Y_step",
    "offset_X", "offset_Y",
]


def split_top_level(text):
    """只切割括號、引號、反引號外的逗號。"""
    text = str(text).strip()

    if not text:
        return []

    parts = []
    start = 0
    stack = []
    quote = None
    escaped = False
    pairs = {")": "(", "]": "[", "}": "{"}

    for index, char in enumerate(text):
        if quote is not None:
            if escaped:
                escaped = False
            elif char == "\\":
                escaped = True
            elif char == quote:
                quote = None
            continue

        if char in ("'", '"', "`"):
            quote = char
        elif char in "([{":
            stack.append(char)
        elif char in ")]}":
            if not stack or stack.pop() != pairs[char]:
                raise ValueError(f"公式括號不匹配：{text}")
        elif char == "," and not stack:
            part = text[start:index].strip()
            if not part:
                raise ValueError(f"公式有空白項目：{text}")
            parts.append(part)
            start = index + 1

    if quote is not None or stack:
        raise ValueError(f"公式括號或引號未結束：{text}")

    last = text[start:].strip()
    if not last:
        raise ValueError(f"公式尾端有空白項目：{text}")

    parts.append(last)
    return parts


def optional_float(value, default=None):
    """空白、None、NaN 使用 default；合法的 0 不會被吃掉。"""
    if value is None:
        return default

    if isinstance(value, str) and not value.strip():
        return default

    try:
        number = float(value)
    except (TypeError, ValueError):
        raise ValueError(f"不是有效數字：{value!r}") from None

    if np.isnan(number):
        return default

    if not np.isfinite(number):
        raise ValueError(f"不可使用無限大：{value!r}")

    return number


def parse_float_list_keep_empty(value):
    if value is None:
        return []

    text = str(value).strip()
    if not text or text.lower() == "nan":
        return []

    result = []
    for item in text.split(","):
        item = item.strip()
        try:
            result.append(float(item) if item else np.nan)
        except ValueError:
            result.append(np.nan)

    return result


def iqr_filter_df(df, column, k=1.5):
    """排除 NaN、inf；IQR=0 時保留其他有效數值。"""
    k = optional_float(k)

    if k is None or k < 0:
        raise ValueError("IQR k 必須是大於等於 0 的有限數字")

    if column not in df:
        raise KeyError(f"缺少欄位：{column}")

    values = pd.to_numeric(df[column], errors="coerce")
    array = values.to_numpy(dtype=float, na_value=np.nan)
    finite = np.isfinite(array)

    if not finite.any():
        return df.iloc[0:0].copy()

    q1, q3 = np.quantile(array[finite], [0.25, 0.75])
    spread = q3 - q1
    mask = finite

    if spread > 0:
        mask = (
            finite
            & (array >= q1 - k * spread)
            & (array <= q3 + k * spread)
        )

    return df.iloc[np.flatnonzero(mask)].copy()


class ExpressionEngine:
    """
    支援一般欄位公式與最外層 median / mean / sum / std。

    注意：
    1. 不支援巢狀聚合 median(mean(A))。
    2. 同一 DataFrame 原地修改後，必須增加版本或清快取。
    3. 此引擎不是不可信公式的安全沙箱。
    """

    _agg_funcs = ("median", "mean", "sum", "std")
    _agg_pattern = re.compile(
        r"^(median|mean|sum|std)\s*\((.*)\)$",
        re.IGNORECASE | re.DOTALL,
    )

    def __init__(self, max_cache_entries=128):
        self.max_cache_entries = max(1, int(max_cache_entries))
        self._cache = OrderedDict()

    def clear_cache(self):
        self._cache.clear()

    @classmethod
    def is_agg_expr(cls, expr):
        return cls._agg_pattern.fullmatch(str(expr).strip()) is not None

    @staticmethod
    def extract_columns(expr):
        aliases = {}

        def replace_backtick(match):
            alias = f"__rpt_column_{len(aliases)}"
            while alias in str(expr):
                alias += "_"
            aliases[alias] = match.group(1)
            return alias

        text = re.sub(r"`([^`]+)`", replace_backtick, str(expr))
        tree = ast.parse(text, mode="eval")

        function_nodes = {
            id(node.func)
            for node in ast.walk(tree)
            if isinstance(node, ast.Call)
            and isinstance(node.func, ast.Name)
        }

        columns = []
        for node in ast.walk(tree):
            if not isinstance(node, ast.Name):
                continue
            if id(node) in function_nodes:
                continue
            name = aliases.get(node.id, node.id)
            if name not in columns:
                columns.append(name)

        return columns

    @classmethod
    def get_missing_columns(cls, expressions, df):
        missing = set()

        for expr in expressions:
            text = str(expr).strip()
            if text in df.columns:
                continue
            for part in split_top_level(text):
                for column in cls.extract_columns(part):
                    if column not in df.columns:
                        missing.add(column)

        return sorted(missing)

    def _key(self, df, version, expr, groups, kind):
        return (
            id(df),
            version,
            str(expr).strip(),
            tuple(groups) if groups else None,
            kind,
        )

    def _get(self, key, df):
        cached = self._cache.get(key)
        if cached is None:
            return None

        source_df, series = cached
        if source_df is not df:
            return None

        self._cache.move_to_end(key)
        return series.copy()

    def _put(self, key, df, series):
        # 保存來源參考，避免 DataFrame id 被其他物件重用。
        self._cache[key] = (df, series.copy())
        self._cache.move_to_end(key)

        while len(self._cache) > self.max_cache_entries:
            self._cache.popitem(last=False)

        return series

    @staticmethod
    def _as_series(value, df):
        if np.isscalar(value):
            value = pd.Series(value, index=df.index)
        elif not isinstance(value, pd.Series):
            value = pd.Series(value, index=df.index)

        if len(value) != len(df):
            raise ValueError("公式結果長度與資料列數不一致")

        if not value.index.equals(df.index):
            raise ValueError("公式結果 index 與資料不一致")

        return pd.to_numeric(value, errors="coerce")

    def eval_expr(self, df, df_version, expr):
        expr = str(expr).strip()
        if not expr:
            raise ValueError("公式不可為空白")

        key = self._key(df, df_version, expr, None, "plain")
        cached = self._get(key, df)
        if cached is not None:
            return cached

        if expr in df.columns:
            series = pd.to_numeric(df[expr], errors="coerce")
            return self._put(key, df, series)

        missing = self.get_missing_columns([expr], df)
        if missing:
            raise KeyError(f"缺少欄位：{', '.join(missing)}")

        columns = self.extract_columns(expr)
        numeric = df.loc[:, columns].apply(
            pd.to_numeric,
            errors="coerce",
        )

        try:
            value = numeric.eval(expr, engine="numexpr")
        except Exception:
            value = numeric.eval(expr, engine="python")

        series = self._as_series(value, df)
        return self._put(key, df, series)

    def eval_with_agg(self, df, df_version, expr, group_cols=None):
        expr = str(expr).strip()
        key = self._key(df, df_version, expr, group_cols, "aggregate")
        cached = self._get(key, df)
        if cached is not None:
            return cached

        parts = split_top_level(expr)
        if len(parts) > 1:
            result = pd.concat(
                [
                    self.eval_with_agg(
                        df, df_version, part, group_cols
                    )
                    for part in parts
                ],
                ignore_index=True,
            )
            return self._put(key, df, result)

        match = self._agg_pattern.fullmatch(expr)
        if match is None:
            result = self.eval_expr(df, df_version, expr)
            return self._put(key, df, result)

        function = match.group(1).lower()
        inner = split_top_level(match.group(2))
        if not inner:
            raise ValueError("聚合函數至少需要一個公式或欄位")

        bases = []
        for part in inner:
            if self.is_agg_expr(part):
                raise ValueError("目前不支援巢狀聚合")
            bases.append(self.eval_expr(df, df_version, part))

        valid_mask = np.column_stack(
            [series.notna().to_numpy() for series in bases]
        ).any(axis=1)

        if group_cols:
            missing = [
                column for column in group_cols
                if column not in df
            ]
            if missing:
                raise KeyError(f"缺少分組欄位：{missing}")

            work = pd.concat(
                [df.loc[:, group_cols]] * len(bases),
                ignore_index=True,
            )
            value_column = "__rpt_agg_value__"
            while value_column in work:
                value_column += "_"

            work[value_column] = np.concatenate(
                [
                    series.to_numpy(dtype=float, na_value=np.nan)
                    for series in bases
                ]
            )

            transformed = (
                work.groupby(
                    group_cols,
                    sort=False,
                    observed=True,
                    dropna=True,
                )[value_column]
                .transform(function)
            )

            result = pd.Series(
                transformed.iloc[:len(df)].to_numpy(),
                index=df.index,
                dtype=float,
            )
        else:
            values = pd.Series(
                np.concatenate(
                    [
                        series.to_numpy(dtype=float, na_value=np.nan)
                        for series in bases
                    ]
                )
            )
            result = pd.Series(
                values.agg(function),
                index=df.index,
                dtype=float,
            )

        result = result.where(valid_mask)
        return self._put(key, df, result)


def regression_result(
    x, y, log_x=False, log_y=False,
    target_x=np.nan, target_y=np.nan,
):
    x = np.asarray(x, dtype=float)
    y = np.asarray(y, dtype=float)

    if x.shape != y.shape:
        raise ValueError("X/Y 長度不一致")

    mask = np.isfinite(x) & np.isfinite(y)
    if log_x:
        mask &= x > 0
    if log_y:
        mask &= y > 0

    x = x[mask]
    y = y[mask]

    if len(x) < 2:
        raise ValueError("回歸至少需要兩個有效點")

    fit_x = np.log10(x) if log_x else x
    fit_y = np.log10(y) if log_y else y

    if np.ptp(fit_x) == 0:
        raise ValueError("X 完全相同，無法計算回歸")

    slope, intercept = np.polyfit(fit_x, fit_y, 1)

    x_at_target_y = np.nan
    y_at_target_x = np.nan

    if np.isfinite(target_y) and (not log_y or target_y > 0):
        target_fit_y = np.log10(target_y) if log_y else target_y
        if slope != 0:
            solved_x = (target_fit_y - intercept) / slope
            x_at_target_y = 10 ** solved_x if log_x else solved_x

    if np.isfinite(target_x) and (not log_x or target_x > 0):
        target_fit_x = np.log10(target_x) if log_x else target_x
        solved_y = slope * target_fit_x + intercept
        y_at_target_x = 10 ** solved_y if log_y else solved_y

    return {
        "slope": float(slope),
        "intercept": float(intercept),
        "x_at_target_y": float(x_at_target_y),
        "y_at_target_x": float(y_at_target_x),
    }


def merge_map_coordinates(df, map_df):
    needed = ["SITE_NAME"] + MAP_COLUMNS
    missing = [column for column in needed if column not in map_df]
    if missing:
        raise KeyError(f"MAP 缺少欄位：{missing}")

    if "Site" not in df:
        raise KeyError("資料缺少 Site")

    mapping = map_df.loc[:, needed].copy()
    mapping["SITE_NAME"] = (
        mapping["SITE_NAME"].astype("string").str.strip()
    )

    if mapping["SITE_NAME"].isna().any():
        raise ValueError("MAP 的 SITE_NAME 不可為空值")

    if mapping["SITE_NAME"].eq("").any():
        raise ValueError("MAP 的 SITE_NAME 不可為空字串")

    if mapping["SITE_NAME"].duplicated().any():
        raise ValueError("MAP 的 SITE_NAME 重複，請先確認設定")

    mapping = mapping.set_index("SITE_NAME")
    output = df.copy()
    site_keys = output["Site"].astype("string").str.strip()

    for column in MAP_COLUMNS:
        incoming = pd.to_numeric(
            site_keys.map(mapping[column]),
            errors="coerce",
        ).replace([np.inf, -np.inf], np.nan)

        if column in output:
            existing = pd.to_numeric(output[column], errors="coerce")
            output[column] = incoming.combine_first(existing)
        else:
            output[column] = incoming

    return output


def apply_radius_grouping(df, enabled=False, limit=100, copy=True):
    if "GroupName" not in df:
        raise KeyError("資料缺少 GroupName")

    # copy=False 且未啟用 radius 分組時直接沿用原 DataFrame，
    # 呼叫端必須只讀不寫（Box 快取路徑用）。
    if copy or enabled:
        output = df.copy()
    else:
        output = df
    base_order = list(pd.unique(output["GroupName"].dropna()))

    if not enabled:
        return output, "GroupName", base_order

    limit = optional_float(limit)
    if limit is None or limit < 0:
        raise ValueError("Radius 必須是大於等於 0 的有限數字")

    missing = [column for column in MAP_COLUMNS if column not in output]
    if missing:
        raise KeyError(f"缺少 Radius 座標：{missing}")

    for column in MAP_COLUMNS:
        output[column] = pd.to_numeric(
            output[column],
            errors="coerce",
        ).replace([np.inf, -np.inf], np.nan)

    x = output["SHOT_X"] * output["X_step"] + output["offset_X"]
    y = output["SHOT_Y"] * output["Y_step"] + output["offset_Y"]
    output["radius"] = np.hypot(x, y)

    zone = pd.Series(
        "unknown",
        index=output.index,
        dtype="string",
    )
    zone.loc[output["radius"].le(limit)] = "center"
    zone.loc[output["radius"].gt(limit)] = "edge"

    hue_column = "_Radius_Hue"
    output[hue_column] = (
        output["GroupName"].astype("string") + "-" + zone
    )

    present = set(output[hue_column].dropna())
    order = [
        f"{group}-{area}"
        for group in base_order
        for area in ("center", "edge", "unknown")
        if f"{group}-{area}" in present
    ]

    return output, hue_column, order


def prepare_box_data(
    df, parameter, factor=1.0, k=1.5,
    use_log=False, hue_col="GroupName", hue_order=None,
):
    if parameter not in df or hue_col not in df:
        raise KeyError("Box 資料缺少參數或分組欄位")

    factor = optional_float(factor, 1.0)
    y_plot = pd.to_numeric(df[parameter], errors="coerce") * factor

    # 先算 mask 再複製，避免整表多一次全量 copy
    mask = np.isfinite(
        y_plot.to_numpy(dtype=float, na_value=np.nan)
    ) & df[hue_col].notna().to_numpy()
    if use_log:
        mask = mask & (y_plot > 0).to_numpy()

    output = df.loc[mask].copy()
    output["y_plot"] = y_plot.loc[mask]

    order = (
        list(hue_order)
        if hue_order is not None
        else list(pd.unique(output[hue_col]))
    )

    # groupby 一次分組，取代每組一次全表掃描
    groups = dict(tuple(output.groupby(hue_col, sort=False)))

    pieces = []
    names = []
    arrays = []
    stats = []

    for group in order:
        subset = groups.get(group)
        if subset is None:
            continue
        subset = iqr_filter_df(subset, "y_plot", k)
        if subset is None or subset.empty:
            continue

        values = subset["y_plot"].to_numpy(dtype=float)
        pieces.append(subset)
        names.append(group)
        arrays.append(values)

        stats.append({
            "Group": group,
            "N_points": len(values),
            "y_median": float(np.median(values)),
            "y_mean": float(np.mean(values)),
            "y_std": (
                float(np.std(values, ddof=1))
                if len(values) > 1 else 0.0
            ),
        })

    final_df = (
        pd.concat(pieces, ignore_index=True)
        if pieces else output.iloc[0:0].copy()
    )
    final_df["xy_src"] = f" /{parameter}"
    return final_df, names, arrays, stats


SUPPORTED_DATA_EXTENSIONS = (".csv", ".parquet", ".rpt", ".long", ".ad5")

# 開檔對話框共用的過濾清單：
# 第一項是「所有支援的資料檔」混在一起，可以直接混合選取不同附檔名。
DATA_FILE_TYPE_FILTERS = [
    (
        "支援的資料檔（可混合選取）",
        "*.csv *.parquet *.rpt *.RPT *.long *.LONG *.ad5 *.AD5",
    ),
    ("CSV", "*.csv"),
    ("Parquet", "*.parquet"),
    ("RPT", "*.rpt *.RPT"),
    ("LONG", "*.long *.LONG"),
    ("AD5", "*.ad5 *.AD5"),
    ("所有檔案", "*.*"),
]


def read_parquet_file(path):
    """
    讀單個 parquet。

    原本寫死 engine="fastparquet"，但只有 pyarrow 的環境會直接 ImportError，
    所以改成 fastparquet 可用就用它，否則退回 pyarrow。
    """
    try:
        import fastparquet  # noqa: F401
        engine = "fastparquet"
    except ImportError:
        engine = "pyarrow"

    return pd.read_parquet(path, engine=engine)


def read_data_files(paths, parsers=None):
    """
    讀取並合併資料檔。

    支援「混合選取」：一次可以同時選 .rpt / .long / .ad5 / .csv / .parquet，
    每個檔案依自己的副檔名走對應解析器，最後再把各組結果 concat 起來。
    檔案順序保留使用者選取的先后順序（同副檔名相鄰處理）。
    """
    paths = [Path(path) for path in paths]
    if not paths:
        raise ValueError("未提供檔案")

    parsers = parsers or {}

    # 依副檔名分組（大小寫不拘），保留選取順序
    groups = OrderedDict()
    for path in paths:
        groups.setdefault(path.suffix.lower(), []).append(path)

    unsupported = sorted(
        extension
        for extension in groups
        if extension not in parsers
        and extension not in SUPPORTED_DATA_EXTENSIONS
    )
    if unsupported:
        raise ValueError(
            "不支援的格式：" + ", ".join(unsupported)
            + "（可用：" + ", ".join(SUPPORTED_DATA_EXTENSIONS) + "）"
        )

    frames = []

    for extension, group in groups.items():
        if extension in parsers:
            frame = parsers[extension](tuple(str(path) for path in group))
        elif extension == ".csv":
            frame = pd.concat(
                [
                    pd.read_csv(
                        path,
                        dtype={
                            "Lot": str,
                            "Site": str,
                            "GroupName": str,
                        },
                    )
                    for path in group
                ],
                ignore_index=True,
                sort=False,
            )
        elif extension == ".parquet":
            frame = pd.concat(
                [
                    read_parquet_file(path)
                    for path in group
                ],
                ignore_index=True,
                sort=False,
            )
        else:  # pragma: no cover - 已被 unsupported 檢查擋掉
            raise ValueError(f"不支援的格式：{extension}")

        if frame is not None and not frame.empty:
            frames.append(frame)

    if not frames:
        return pd.DataFrame()

    if len(frames) == 1:
        return frames[0]

    return pd.concat(frames, ignore_index=True, sort=False)


def merge_group_mapping(df, mapping):
    keys = ["corr_lot", "Wafer"]
    needed = keys + ["GroupName"]

    if not set(needed).issubset(mapping.columns):
        raise KeyError(f"分組表必須包含：{needed}")

    left = df.drop(columns=["GroupName"], errors="ignore").copy()
    right = mapping.loc[:, needed].copy()

    for frame in (left, right):
        frame["corr_lot"] = frame["corr_lot"].astype("string")
        frame["Wafer"] = pd.to_numeric(frame["Wafer"], errors="raise")

        if frame[keys].isna().any().any():
            raise ValueError("corr_lot / Wafer 不可為空值")

    return left.merge(
        right,
        on=keys,
        how="left",
        validate="many_to_one",
    )
