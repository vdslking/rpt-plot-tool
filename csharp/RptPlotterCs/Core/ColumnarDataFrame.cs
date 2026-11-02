using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RptPlotterCs.Core
{
    public sealed class ColumnarDataFrame
    {
        public int RowCount { get; }
        private readonly Dictionary<string, double[]> _doubleCols = new Dictionary<string, double[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _stringCols = new Dictionary<string, string[]>(StringComparer.Ordinal);

        private int[][]? _cachedWaferBuckets;
        private int[][]? _cachedGroupBuckets;
        private string[]? _cachedGroupNames;

        public ColumnarDataFrame(int rowCount)
        {
            RowCount = rowCount;
        }

        public IReadOnlyCollection<string> DoubleColumnNames => _doubleCols.Keys;
        public IReadOnlyCollection<string> StringColumnNames => _stringCols.Keys;

        public bool HasDoubleColumn(string name) => _doubleCols.ContainsKey(name);
        public bool HasStringColumn(string name) => _stringCols.ContainsKey(name);

        public double[] GetDoubleColumn(string name) => _doubleCols[name];
        public string[] GetStringColumn(string name) => _stringCols[name];

        public void SetDoubleColumn(string name, double[] values)
        {
            if (values.Length != RowCount)
                throw new ArgumentException($"Column '{name}' length ({values.Length}) != RowCount ({RowCount}).");
            _doubleCols[name] = values;
        }

        public void SetStringColumn(string name, string[] values)
        {
            if (values.Length != RowCount)
                throw new ArgumentException($"Column '{name}' length ({values.Length}) != RowCount ({RowCount}).");
            _stringCols[name] = values;
            InvalidateIndexCaches();
        }

        public void InvalidateIndexCaches()
        {
            _cachedWaferBuckets = null;
            _cachedGroupBuckets = null;
            _cachedGroupNames = null;
        }

        public ColumnarDataFrame Clone()
        {
            ColumnarDataFrame copy = new ColumnarDataFrame(RowCount);
            foreach (var kv in _stringCols)
            {
                copy.SetStringColumn(kv.Key, (string[])kv.Value.Clone());
            }
            foreach (var kv in _doubleCols)
            {
                copy.SetDoubleColumn(kv.Key, (double[])kv.Value.Clone());
            }
            return copy;
        }

        public ColumnarDataFrame FilterRows(bool[] keepMask)
        {
            int count = 0;
            for (int i = 0; i < RowCount; i++)
            {
                if (keepMask[i]) count++;
            }

            ColumnarDataFrame res = new ColumnarDataFrame(count);
            foreach (var kv in _stringCols)
            {
                string[] dst = new string[count];
                int idx = 0;
                for (int i = 0; i < RowCount; i++)
                {
                    if (keepMask[i]) dst[idx++] = kv.Value[i];
                }
                res.SetStringColumn(kv.Key, dst);
            }
            foreach (var kv in _doubleCols)
            {
                double[] dst = new double[count];
                int idx = 0;
                for (int i = 0; i < RowCount; i++)
                {
                    if (keepMask[i]) dst[idx++] = kv.Value[i];
                }
                res.SetDoubleColumn(kv.Key, dst);
            }
            return res;
        }

        public static ColumnarDataFrame Concat(IReadOnlyList<ColumnarDataFrame> frames)
        {
            if (frames.Count == 0) return new ColumnarDataFrame(0);
            if (frames.Count == 1) return frames[0];

            int totalRows = frames.Sum(f => f.RowCount);
            ColumnarDataFrame merged = new ColumnarDataFrame(totalRows);

            var strCols = frames.SelectMany(f => f.StringColumnNames).Distinct(StringComparer.Ordinal).ToList();
            var dblCols = frames.SelectMany(f => f.DoubleColumnNames).Distinct(StringComparer.Ordinal).Except(strCols, StringComparer.Ordinal).ToList();

            foreach (string sCol in strCols)
            {
                string[] dst = new string[totalRows];
                int offset = 0;
                foreach (var f in frames)
                {
                    if (f.HasStringColumn(sCol))
                    {
                        Array.Copy(f.GetStringColumn(sCol), 0, dst, offset, f.RowCount);
                    }
                    else
                    {
                        for (int i = 0; i < f.RowCount; i++) dst[offset + i] = "";
                    }
                    offset += f.RowCount;
                }
                merged.SetStringColumn(sCol, dst);
            }

            foreach (string dCol in dblCols)
            {
                double[] dst = new double[totalRows];
                int offset = 0;
                foreach (var f in frames)
                {
                    if (f.HasDoubleColumn(dCol))
                    {
                        Array.Copy(f.GetDoubleColumn(dCol), 0, dst, offset, f.RowCount);
                    }
                    else
                    {
                        for (int i = 0; i < f.RowCount; i++) dst[offset + i] = double.NaN;
                    }
                    offset += f.RowCount;
                }
                merged.SetDoubleColumn(dCol, dst);
            }

            return merged;
        }

        public void EnsureMetadataColumns(string defaultGroup = "G1", string filename = "")
        {
            if (!HasStringColumn("Lot"))
            {
                string[] lots = new string[RowCount];
                Array.Fill(lots, string.IsNullOrEmpty(defaultGroup) ? "LOT01" : defaultGroup);
                SetStringColumn("Lot", lots);
            }

            string[] lotCol = GetStringColumn("Lot");
            if (!HasStringColumn("corr_lot"))
            {
                string[] corr = new string[RowCount];
                for (int i = 0; i < RowCount; i++)
                {
                    string l = lotCol[i] ?? "LOT01";
                    int dot = l.IndexOf('.');
                    if (dot > 0) l = l.Substring(0, dot);
                    corr[i] = l.Length >= 5 ? l.Substring(0, 5) : l;
                }
                SetStringColumn("corr_lot", corr);
            }

            if (!HasStringColumn("Wafer"))
            {
                if (HasDoubleColumn("Wafer"))
                {
                    double[] wDbl = GetDoubleColumn("Wafer");
                    string[] wStr = new string[RowCount];
                    for (int i = 0; i < RowCount; i++)
                    {
                        wStr[i] = double.IsNaN(wDbl[i]) ? "1" : ((int)Math.Round(wDbl[i])).ToString(CultureInfo.InvariantCulture);
                    }
                    SetStringColumn("Wafer", wStr);
                }
                else
                {
                    string[] wStr = new string[RowCount];
                    Array.Fill(wStr, "1");
                    SetStringColumn("Wafer", wStr);
                }
            }

            string[] waferCol = GetStringColumn("Wafer");
            if (!HasStringColumn("lot_wafer"))
            {
                string[] lw = new string[RowCount];
                for (int i = 0; i < RowCount; i++)
                {
                    lw[i] = $"{lotCol[i]}_{waferCol[i]}";
                }
                SetStringColumn("lot_wafer", lw);
            }

            if (!HasStringColumn("Site"))
            {
                if (HasDoubleColumn("Site"))
                {
                    double[] sDbl = GetDoubleColumn("Site");
                    string[] sStr = new string[RowCount];
                    for (int i = 0; i < RowCount; i++)
                    {
                        sStr[i] = double.IsNaN(sDbl[i]) ? "1" : ((int)Math.Round(sDbl[i])).ToString(CultureInfo.InvariantCulture);
                    }
                    SetStringColumn("Site", sStr);
                }
                else
                {
                    string[] sStr = new string[RowCount];
                    for (int i = 0; i < RowCount; i++)
                    {
                        sStr[i] = ((i % 64) + 1).ToString(CultureInfo.InvariantCulture);
                    }
                    SetStringColumn("Site", sStr);
                }
            }

            if (!HasStringColumn("GroupName"))
            {
                string[] gStr = new string[RowCount];
                string[] corr = GetStringColumn("corr_lot");
                for (int i = 0; i < RowCount; i++)
                {
                    gStr[i] = !string.IsNullOrEmpty(corr[i]) ? corr[i] : defaultGroup;
                }
                SetStringColumn("GroupName", gStr);
            }
        }

        public void EnsureDefaultMapCoordinates()
        {
            string[] sites = GetStringColumn("Site");
            if (!HasDoubleColumn("SHOT_X") || !HasDoubleColumn("SHOT_Y"))
            {
                double[] shotX = new double[RowCount];
                double[] shotY = new double[RowCount];
                double[] stepX = new double[RowCount];
                double[] stepY = new double[RowCount];
                double[] offX = new double[RowCount];
                double[] offY = new double[RowCount];

                for (int i = 0; i < RowCount; i++)
                {
                    string s = sites[i] ?? "1";
                    if (RptConstants.SiteToShot.TryGetValue(s, out var xy))
                    {
                        shotX[i] = xy.x;
                        shotY[i] = xy.y;
                    }
                    else
                    {
                        int idx = i % 64;
                        shotX[i] = (idx % 8) - 3.5;
                        shotY[i] = (idx / 8) - 3.5;
                    }
                    stepX[i] = 26.0;
                    stepY[i] = 32.0;
                    offX[i] = 0.0;
                    offY[i] = 0.0;
                }

                if (!HasDoubleColumn("SHOT_X")) SetDoubleColumn("SHOT_X", shotX);
                if (!HasDoubleColumn("SHOT_Y")) SetDoubleColumn("SHOT_Y", shotY);
                if (!HasDoubleColumn("X_step")) SetDoubleColumn("X_step", stepX);
                if (!HasDoubleColumn("Y_step")) SetDoubleColumn("Y_step", stepY);
                if (!HasDoubleColumn("offset_X")) SetDoubleColumn("offset_X", offX);
                if (!HasDoubleColumn("offset_Y")) SetDoubleColumn("offset_Y", offY);
            }

            if (!HasDoubleColumn("x_coord") || !HasDoubleColumn("y_coord"))
            {
                double[] xs = new double[RowCount];
                double[] ys = new double[RowCount];
                for (int i = 0; i < RowCount; i++)
                {
                    string s = sites[i] ?? "1";
                    if (RptConstants.SiteToCoord.TryGetValue(s, out var xy))
                    {
                        xs[i] = xy.x;
                        ys[i] = xy.y;
                    }
                    else
                    {
                        int idx = i % 64;
                        xs[i] = (idx % 8) + 1;
                        ys[i] = (idx / 8) + 1;
                    }
                }
                SetDoubleColumn("x_coord", xs);
                SetDoubleColumn("y_coord", ys);
            }
            ComputeRadiusColumn();
        }

        public void MergeMapDataFrame(ColumnarDataFrame mapDf)
        {
            if (mapDf.RowCount == 0) return;

            string? siteColName = null;
            foreach (string sc in mapDf.StringColumnNames)
            {
                if (string.Equals(sc, "SITE_NAME", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sc, "Site", StringComparison.OrdinalIgnoreCase))
                {
                    siteColName = sc;
                    break;
                }
            }
            string[] mapSites;
            if (siteColName != null)
            {
                mapSites = mapDf.GetStringColumn(siteColName);
            }
            else if (mapDf.HasDoubleColumn("SITE_NAME"))
            {
                double[] dSites = mapDf.GetDoubleColumn("SITE_NAME");
                mapSites = dSites.Select(v => double.IsNaN(v) ? "" : ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture)).ToArray();
            }
            else
            {
                return;
            }

            double[]? mShotX = mapDf.HasDoubleColumn("SHOT_X") ? mapDf.GetDoubleColumn("SHOT_X")
                : (mapDf.HasDoubleColumn("x_coord") ? mapDf.GetDoubleColumn("x_coord") : null);
            double[]? mShotY = mapDf.HasDoubleColumn("SHOT_Y") ? mapDf.GetDoubleColumn("SHOT_Y")
                : (mapDf.HasDoubleColumn("y_coord") ? mapDf.GetDoubleColumn("y_coord") : null);
            if (mShotX == null || mShotY == null) return;

            double[]? mStepX = mapDf.HasDoubleColumn("X_step") ? mapDf.GetDoubleColumn("X_step") : null;
            double[]? mStepY = mapDf.HasDoubleColumn("Y_step") ? mapDf.GetDoubleColumn("Y_step") : null;
            double[]? mOffX = mapDf.HasDoubleColumn("offset_X") ? mapDf.GetDoubleColumn("offset_X") : null;
            double[]? mOffY = mapDf.HasDoubleColumn("offset_Y") ? mapDf.GetDoubleColumn("offset_Y") : null;

            var lookup = new Dictionary<string, (double sx, double sy, double stx, double sty, double ox, double oy)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < mapDf.RowCount; i++)
            {
                string s = mapSites[i]?.Trim() ?? "";
                if (!string.IsNullOrEmpty(s))
                {
                    lookup[s] = (
                        mShotX[i],
                        mShotY[i],
                        mStepX != null ? mStepX[i] : 26.0,
                        mStepY != null ? mStepY[i] : 32.0,
                        mOffX != null ? mOffX[i] : 0.0,
                        mOffY != null ? mOffY[i] : 0.0
                    );
                }
            }

            string[] sites = GetStringColumn("Site");
            EnsureDefaultMapCoordinates();
            double[] shotX = GetDoubleColumn("SHOT_X");
            double[] shotY = GetDoubleColumn("SHOT_Y");
            double[] stepX = GetDoubleColumn("X_step");
            double[] stepY = GetDoubleColumn("Y_step");
            double[] offX = GetDoubleColumn("offset_X");
            double[] offY = GetDoubleColumn("offset_Y");
            double[] xs = GetDoubleColumn("x_coord");
            double[] ys = GetDoubleColumn("y_coord");

            for (int i = 0; i < RowCount; i++)
            {
                if (lookup.TryGetValue(sites[i] ?? "", out var info))
                {
                    shotX[i] = info.sx;
                    shotY[i] = info.sy;
                    stepX[i] = info.stx;
                    stepY[i] = info.sty;
                    offX[i] = info.ox;
                    offY[i] = info.oy;
                    xs[i] = info.sx + 5.0;
                    ys[i] = info.sy + 5.0;
                }
            }
            ComputeRadiusColumn();
        }

        public double[] ComputeRadiusColumn(double centerX = 4.5, double centerY = 4.5, double stepXmm = 30.0, double stepYmm = 30.0)
        {
            double[] rad = new double[RowCount];
            if (HasDoubleColumn("SHOT_X") && HasDoubleColumn("SHOT_Y") &&
                HasDoubleColumn("X_step") && HasDoubleColumn("Y_step"))
            {
                double[] sx = GetDoubleColumn("SHOT_X");
                double[] sy = GetDoubleColumn("SHOT_Y");
                double[] stx = GetDoubleColumn("X_step");
                double[] sty = GetDoubleColumn("Y_step");
                double[] ox = HasDoubleColumn("offset_X") ? GetDoubleColumn("offset_X") : new double[RowCount];
                double[] oy = HasDoubleColumn("offset_Y") ? GetDoubleColumn("offset_Y") : new double[RowCount];
                for (int i = 0; i < RowCount; i++)
                {
                    double xmm = sx[i] * stx[i] + ox[i];
                    double ymm = sy[i] * sty[i] + oy[i];
                    rad[i] = Math.Sqrt(xmm * xmm + ymm * ymm);
                }
            }
            else
            {
                double[] xs = HasDoubleColumn("x_coord") ? GetDoubleColumn("x_coord") : new double[RowCount];
                double[] ys = HasDoubleColumn("y_coord") ? GetDoubleColumn("y_coord") : new double[RowCount];
                for (int i = 0; i < RowCount; i++)
                {
                    double dx = (xs[i] - centerX) * stepXmm;
                    double dy = (ys[i] - centerY) * stepYmm;
                    rad[i] = Math.Sqrt(dx * dx + dy * dy);
                }
            }
            SetDoubleColumn("Radius (mm)", rad);
            return rad;
        }

        public void ApplyRadiusGrouping(double radiusThresholdMm)
        {
            double[] rad = HasDoubleColumn("Radius (mm)") ? GetDoubleColumn("Radius (mm)") : ComputeRadiusColumn();
            string[] groups = GetStringColumn("GroupName");
            string[] splitGroups = new string[RowCount];
            for (int i = 0; i < RowCount; i++)
            {
                string baseGrp = groups[i] ?? "G1";
                if (baseGrp.EndsWith("-center", StringComparison.OrdinalIgnoreCase) ||
                    baseGrp.EndsWith("_Center", StringComparison.OrdinalIgnoreCase))
                    baseGrp = baseGrp.Substring(0, baseGrp.Length - 7);
                else if (baseGrp.EndsWith("-edge", StringComparison.OrdinalIgnoreCase) ||
                         baseGrp.EndsWith("_Edge", StringComparison.OrdinalIgnoreCase))
                    baseGrp = baseGrp.Substring(0, baseGrp.Length - 5);

                splitGroups[i] = (rad[i] <= radiusThresholdMm) ? (baseGrp + "-center") : (baseGrp + "-edge");
            }
            SetStringColumn("GroupName", splitGroups);
        }

        public int[][] GetOrBuildWaferBucketIndex()
        {
            if (_cachedWaferBuckets != null) return _cachedWaferBuckets;

            string[] groups = GetStringColumn("GroupName");
            string[] lots = GetStringColumn("Lot");
            string[] wafers = GetStringColumn("Wafer");

            var map = new Dictionary<(string g, string l, string w), List<int>>(256);
            for (int i = 0; i < RowCount; i++)
            {
                var key = (groups[i] ?? "", lots[i] ?? "", wafers[i] ?? "");
                if (!map.TryGetValue(key, out var list))
                {
                    list = new List<int>(64);
                    map[key] = list;
                }
                list.Add(i);
            }

            int[][] buckets = new int[map.Count][];
            int idx = 0;
            foreach (var kv in map)
            {
                buckets[idx++] = kv.Value.ToArray();
            }
            _cachedWaferBuckets = buckets;
            return buckets;
        }

        public int[][] GetOrBuildGroupBucketIndex(out string[] groupNames)
        {
            if (_cachedGroupBuckets != null && _cachedGroupNames != null)
            {
                groupNames = _cachedGroupNames;
                return _cachedGroupBuckets;
            }

            string[] groups = GetStringColumn("GroupName");
            var map = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var order = new List<string>();

            for (int i = 0; i < RowCount; i++)
            {
                string g = groups[i] ?? "G1";
                if (!map.TryGetValue(g, out var list))
                {
                    list = new List<int>(1024);
                    map[g] = list;
                    order.Add(g);
                }
                list.Add(i);
            }

            int[][] buckets = new int[order.Count][];
            for (int i = 0; i < order.Count; i++)
            {
                buckets[i] = map[order[i]].ToArray();
            }

            _cachedGroupNames = order.ToArray();
            _cachedGroupBuckets = buckets;
            groupNames = _cachedGroupNames;
            return buckets;
        }
    }
}
