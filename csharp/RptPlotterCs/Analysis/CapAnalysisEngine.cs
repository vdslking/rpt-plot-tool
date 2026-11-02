using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using RptPlotterCs.Core;

namespace RptPlotterCs.Analysis
{
    public enum CapAggMode
    {
        WaferMedianThenGroupMedian,
        SiteMedian,
        SiteMean
    }

    public sealed class CapColumnRecord
    {
        public string Column = "";
        public string Item = "C0";     // C0, Cmin, Cmax, IL
        public bool IsOp;              // false = 非 OP, true = OP
        public string Device = "N";    // N or P
        public string Testkey = "1105";
        public double Nfin = 12;
        public double L = 0.07;
        public double Nf = 6;
    }

    public sealed class CapTrendPoint
    {
        public string Group = "";
        public string Item = "";
        public double X;
        public double Value;
        public string Testkey = "";
    }

    public static class CapAnalysisEngine
    {
        public static readonly string[] CapItems = { "C0", "Cmin", "Cmax", "IL" };
        public static readonly string[] CapDims = { "Nfin", "L", "Nf" };
        public static readonly string[] StatModes =
        {
            "Wafer median → Group median",
            "Site median",
            "Site mean"
        };

        // Exact 60-testkey CAP_GEOMETRY from Python cap_analysis.py
        public static readonly Dictionary<string, (int Nfin, double L, int Nf)> CapGeometry =
            new Dictionary<string, (int Nfin, double L, int Nf)>(StringComparer.OrdinalIgnoreCase)
            {
                // LV Series 11 / 12 / 13
                ["1101"] = (8, 0.07, 6),
                ["1102"] = (8, 0.12, 6),
                ["1103"] = (8, 0.18, 6),
                ["1104"] = (8, 0.25, 6),
                ["1105"] = (12, 0.07, 6),
                ["1106"] = (12, 0.12, 6),
                ["1107"] = (12, 0.18, 6),
                ["1108"] = (12, 0.25, 6),
                ["1109"] = (16, 0.07, 6),
                ["1110"] = (16, 0.12, 6),

                ["1201"] = (16, 0.18, 6),
                ["1202"] = (16, 0.25, 6),
                ["1203"] = (20, 0.07, 6),
                ["1204"] = (20, 0.12, 6),
                ["1205"] = (20, 0.18, 6),
                ["1206"] = (20, 0.25, 6),
                ["1207"] = (16, 0.18, 1),
                ["1208"] = (16, 0.18, 2),
                ["1209"] = (16, 0.18, 8),
                ["1210"] = (16, 0.18, 16),

                ["1301"] = (16, 0.18, 32),
                ["1302"] = (16, 0.18, 64),
                ["1303"] = (8, 0.07, 1),
                ["1304"] = (8, 0.07, 64),
                ["1305"] = (8, 0.25, 1),
                ["1306"] = (8, 0.25, 64),
                ["1307"] = (20, 0.07, 1),
                ["1308"] = (20, 0.07, 64),
                ["1309"] = (20, 0.25, 1),
                ["1310"] = (20, 0.25, 64),

                // IO Series 21 / 22 / 23
                ["2101"] = (8, 0.135, 8),
                ["2102"] = (8, 0.15, 8),
                ["2103"] = (8, 0.18, 8),
                ["2104"] = (8, 0.25, 8),
                ["2105"] = (12, 0.135, 8),
                ["2106"] = (12, 0.15, 8),
                ["2107"] = (12, 0.18, 8),
                ["2108"] = (12, 0.25, 8),
                ["2109"] = (16, 0.135, 8),
                ["2110"] = (16, 0.15, 8),

                ["2201"] = (16, 0.18, 8),
                ["2202"] = (16, 0.25, 8),
                ["2203"] = (20, 0.135, 8),
                ["2204"] = (20, 0.15, 8),
                ["2205"] = (20, 0.18, 8),
                ["2206"] = (20, 0.25, 8),
                ["2207"] = (16, 0.18, 1),
                ["2208"] = (16, 0.18, 2),
                ["2209"] = (16, 0.18, 6),
                ["2210"] = (16, 0.18, 16),

                ["2301"] = (16, 0.18, 32),
                ["2302"] = (16, 0.18, 64),
                ["2303"] = (8, 0.135, 1),
                ["2304"] = (8, 0.135, 64),
                ["2305"] = (8, 0.25, 1),
                ["2306"] = (8, 0.25, 64),
                ["2307"] = (20, 0.135, 1),
                ["2308"] = (20, 0.135, 64),
                ["2309"] = (20, 0.25, 1),
                ["2310"] = (20, 0.25, 64)
            };

        // Special OP 2209 override (Nf = 8 instead of 6)
        public static readonly Dictionary<string, (int Nfin, double L, int Nf)> CapOpGeometry =
            new Dictionary<string, (int Nfin, double L, int Nf)>(StringComparer.OrdinalIgnoreCase)
            {
                ["2209"] = (16, 0.18, 8)
            };

        private static readonly Regex ColumnRegex = new Regex(
            @"^(C0|Cmin|Cmax|IL)_(?:(OP)_)?([NP])(\d{4})$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static List<CapColumnRecord> ParseCapColumns(ColumnarDataFrame df, out List<string> unknownCols)
        {
            var records = new List<CapColumnRecord>();
            unknownCols = new List<string>();

            var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["c0"] = "C0",
                ["cmin"] = "Cmin",
                ["cmax"] = "Cmax",
                ["il"] = "IL"
            };

            foreach (string col in df.DoubleColumnNames)
            {
                Match m = ColumnRegex.Match(col.Trim());
                if (!m.Success) continue;

                string rawItem = m.Groups[1].Value;
                bool isOp = m.Groups[2].Success && !string.IsNullOrEmpty(m.Groups[2].Value);
                string dev = m.Groups[3].Value.ToUpperInvariant();
                string num = m.Groups[4].Value;

                (int Nfin, double L, int Nf) geom;
                bool found;
                if (isOp && CapOpGeometry.TryGetValue(num, out geom))
                {
                    found = true;
                }
                else
                {
                    found = CapGeometry.TryGetValue(num, out geom);
                }

                if (!found)
                {
                    unknownCols.Add(col);
                    continue;
                }

                records.Add(new CapColumnRecord
                {
                    Column = col,
                    Item = canonical[rawItem],
                    IsOp = isOp,
                    Device = dev,
                    Testkey = num,
                    Nfin = geom.Nfin,
                    L = geom.L,
                    Nf = geom.Nf
                });
            }

            return records;
        }

        public static double GetDimensionValue(CapColumnRecord rec, string dimName)
        {
            return dimName switch
            {
                "Nfin" => rec.Nfin,
                "L" => rec.L,
                "Nf" => rec.Nf,
                _ => rec.L
            };
        }

        public static List<CapTrendPoint> ComputeCapTrends(
            ColumnarDataFrame df,
            List<CapColumnRecord> filteredMeta,
            string xDim,
            CapAggMode mode)
        {
            var results = new List<CapTrendPoint>();
            if (df.RowCount == 0 || filteredMeta.Count == 0) return results;

            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            string[] lots = df.GetStringColumn("Lot");
            string[] wafers = df.GetStringColumn("Wafer");

            foreach (var rec in filteredMeta)
            {
                if (!df.HasDoubleColumn(rec.Column)) continue;
                double[] col = df.GetDoubleColumn(rec.Column);
                double xVal = GetDimensionValue(rec, xDim);

                for (int g = 0; g < groupNames.Length; g++)
                {
                    int[] rows = groupBuckets[g];
                    double val = AggregateGroup(col, lots, wafers, rows, mode);
                    if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                    results.Add(new CapTrendPoint
                    {
                        Group = groupNames[g],
                        Item = rec.Item,
                        X = xVal,
                        Value = val,
                        Testkey = rec.Testkey
                    });
                }
            }

            return results;
        }

        private static double AggregateGroup(
            double[] col,
            string[] lots,
            string[] wafers,
            int[] groupRows,
            CapAggMode mode)
        {
            if (mode == CapAggMode.WaferMedianThenGroupMedian)
            {
                var waferMap = new Dictionary<string, List<double>>(StringComparer.Ordinal);
                for (int i = 0; i < groupRows.Length; i++)
                {
                    int r = groupRows[i];
                    double v = col[r];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    string key = (lots[r] ?? "") + "|" + (wafers[r] ?? "");
                    if (!waferMap.TryGetValue(key, out var list))
                    {
                        list = new List<double>(32);
                        waferMap[key] = list;
                    }
                    list.Add(v);
                }
                if (waferMap.Count == 0) return double.NaN;
                double[] wMeds = new double[waferMap.Count];
                int idx = 0;
                foreach (var kv in waferMap)
                {
                    double[] arr = kv.Value.ToArray();
                    wMeds[idx++] = QuickStats.MedianInPlace(arr.AsSpan());
                }
                return QuickStats.MedianInPlace(wMeds.AsSpan());
            }
            else
            {
                double[] valid = new double[groupRows.Length];
                int vc = 0;
                for (int i = 0; i < groupRows.Length; i++)
                {
                    double v = col[groupRows[i]];
                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                        valid[vc++] = v;
                }
                if (vc == 0) return double.NaN;
                if (mode == CapAggMode.SiteMean)
                {
                    double sum = 0.0;
                    for (int i = 0; i < vc; i++) sum += valid[i];
                    return sum / vc;
                }
                return QuickStats.MedianInPlace(valid.AsSpan(0, vc));
            }
        }
    }
}
