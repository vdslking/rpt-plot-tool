using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using RptPlotterCs.Core;

namespace RptPlotterCs.Analysis
{
    public sealed class WellIsoItem
    {
        public string Measure = "";
        public string Rule = "";
        public string XLabel = "";
        public double[] SortNums = Array.Empty<double>();
        public string Column = "";
    }

    public sealed class NdeColumnRecord
    {
        public string Column = "";
        public string NdeMode = "MVNDE"; // MVNDE (11) or LVNDE (13)
        public string Dtype = "";
        public string W = "";
        public string L = "";
        public string FinOrCat = "";
        public string SA = "";
        public string NDEYA = "";
        public string NDEYB = "";
        public string NDEXA = "";
        public string NDEXB = "";
        public string TestkeyType = "MV";
        public string DrainPad = "STD";
        public string RawTestkey = "";
        public string OpV = "";
    }

    public sealed class ThruVccColumnRecord
    {
        public string Column = "";
        public string Mode = "NORMAL"; // "NORMAL" or "SRAM"
        public string Item = "";
        public string NpType = "";     // N/P or PG1/PG2/PD1/PD2/PL1/PL2/CELL
        public string Fin = "";        // fin count or 10-char FFC cell code
        public string Length = "";
        public string Device = "";
        public double Vcc;
        public string VccLabel = "";
    }

    public sealed class NoFinWlRecord
    {
        public string Column = "";
        public string WatItem = "";
        public string WidthToken = "";
        public string LengthToken = "";
        public double Width;
        public double Length;
        public string Testkey = "";
        public string Drain = "";
        public string Device = "";
        public string TestkeyType = "DEFAULT";
        public int FinCount;
    }

    public sealed class KChartPoint
    {
        public string KIdx = "1";
        public string ColExpr = "";
        public string Title = "";
        public string GroupName = "";
        public double GroupMedian;
        public double Target;
        public double SpecL;
        public double SpecH;
        public double Denom;
        public double KValue;
    }

    public static class DeviceAndWellEngine
    {
        public static readonly string[] WellMeasures = { "IOF", "IOFS", "IOFB", "IOFG", "IOFP", "BVD" };
        public static readonly HashSet<string> NonPointTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "p2p", "n2n", "n2pw", "p2nw"
        };
        private static readonly Regex PointRegex = new Regex(
            @"^(?<neg>n|-)?(?<int>\d*)p(?<frac>\d+)(?!p)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ThruVccItemRegex = new Regex(
            @"^(Cinv|Cginv|Vtl|Vts|IOND|ION|IOFD|IOF|ILD|IgD|JgD)([NP])?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoFinPattern = new Regex(
            @"^(?<wat_item>.+)_(?<width>(?:\d+(?:[p.]\d+)?|p\d+))_(?<length>(?:\d+(?:[p.]\d+)?|p\d+))_(?<testkey>[A-Za-z][A-Za-z0-9]*)_(?<drain>D\d+)_(?<device>[^_]+)(?:_(?<testkey_type>[^_]+))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static double? TokenToFloatNullable(string tok)
        {
            string t = (tok ?? "").Trim();
            if (string.IsNullOrEmpty(t) || NonPointTokens.Contains(t))
                return null;
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                return dv;
            Match m = PointRegex.Match(t);
            if (m.Success)
            {
                double sign = m.Groups["neg"].Success && !string.IsNullOrEmpty(m.Groups["neg"].Value) ? -1.0 : 1.0;
                string iPart = string.IsNullOrEmpty(m.Groups["int"].Value) ? "0" : m.Groups["int"].Value;
                string fPart = m.Groups["frac"].Value;
                if (double.TryParse($"{iPart}.{fPart}", NumberStyles.Float, CultureInfo.InvariantCulture, out double pv))
                    return sign * pv;
            }
            return null;
        }

        public static double PnumToFloat(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return double.NaN;
            string t = s.Trim().ToLowerInvariant();
            if (t.EndsWith("v")) t = t.Substring(0, t.Length - 1);
            if (t.StartsWith("p")) t = "0." + t.Substring(1);
            else if (t.Contains("p")) t = t.Replace("p", ".");
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;
            return double.NaN;
        }

        // Exact Well Isolation index builder matching well_isolation.py
        public static Dictionary<string, Dictionary<string, List<WellIsoItem>>> BuildWellIsoIndex(ColumnarDataFrame df)
        {
            var index = new Dictionary<string, Dictionary<string, List<WellIsoItem>>>(StringComparer.OrdinalIgnoreCase);
            if (df.RowCount == 0) return index;

            foreach (string col in df.DoubleColumnNames)
            {
                WellIsoItem? parsed = ParseWellIsoColumn(col);
                if (parsed == null) continue;

                if (!index.TryGetValue(parsed.Rule, out var mDict))
                {
                    mDict = new Dictionary<string, List<WellIsoItem>>(StringComparer.OrdinalIgnoreCase);
                    index[parsed.Rule] = mDict;
                }
                if (!mDict.TryGetValue(parsed.Measure, out var list))
                {
                    list = new List<WellIsoItem>();
                    mDict[parsed.Measure] = list;
                }
                list.Add(parsed);
            }

            foreach (var rKv in index)
            {
                foreach (var mKv in rKv.Value)
                {
                    mKv.Value.Sort(CompareWellIsoItems);
                }
            }
            return index;
        }

        public static WellIsoItem? ParseWellIsoColumn(string col)
        {
            if (string.IsNullOrWhiteSpace(col)) return null;
            string[] parts = col.Trim().Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;

            string measure = parts[0].ToUpperInvariant();
            if (!WellMeasures.Contains(measure))
                return null;

            List<string> xTokens = new List<string>();
            List<double> xNums = new List<double>();
            for (int i = parts.Length - 1; i >= 1; i--)
            {
                double? val = TokenToFloatNullable(parts[i]);
                if (val.HasValue)
                {
                    xTokens.Add(parts[i]);
                    xNums.Add(val.Value);
                }
                else
                {
                    break;
                }
            }

            if (xTokens.Count == 0) return null;
            xTokens.Reverse();
            xNums.Reverse();

            int ruleTokenCount = (parts.Length - 1) - xTokens.Count;
            if (ruleTokenCount <= 0) return null;

            string[] ruleTokens = new string[ruleTokenCount];
            Array.Copy(parts, 1, ruleTokens, 0, ruleTokenCount);
            string rule = string.Join("_", ruleTokens);

            List<string> formatted = new List<string>(xNums.Count);
            foreach (double num in xNums)
            {
                if (Math.Abs(num - Math.Round(num)) < 1e-9)
                    formatted.Add(((int)Math.Round(num)).ToString(CultureInfo.InvariantCulture));
                else
                    formatted.Add(num.ToString("G", CultureInfo.InvariantCulture));
            }
            string xLabel = string.Join("/", formatted);

            return new WellIsoItem
            {
                Measure = measure,
                Rule = rule,
                XLabel = xLabel,
                SortNums = xNums.ToArray(),
                Column = col
            };
        }

        private static int CompareWellIsoItems(WellIsoItem a, WellIsoItem b)
        {
            int lim = Math.Min(a.SortNums.Length, b.SortNums.Length);
            for (int i = 0; i < lim; i++)
            {
                int cmp = a.SortNums[i].CompareTo(b.SortNums[i]);
                if (cmp != 0) return cmp;
            }
            int lenCmp = a.SortNums.Length.CompareTo(b.SortNums.Length);
            if (lenCmp != 0) return lenCmp;
            return string.Compare(a.XLabel, b.XLabel, StringComparison.Ordinal);
        }

        // Exact NDE column parser matching device_charts.py (11 tokens MVNDE & 13 tokens LVNDE)
        public static List<NdeColumnRecord> ParseNdeColumns(ColumnarDataFrame df)
        {
            var list = new List<NdeColumnRecord>();
            foreach (string col in df.DoubleColumnNames)
            {
                string[] parts = col.Trim().Split('_', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 11)
                {
                    list.Add(new NdeColumnRecord
                    {
                        Column = col,
                        NdeMode = "MVNDE",
                        Dtype = parts[0],
                        W = parts[1],
                        L = parts[2],
                        FinOrCat = parts[3],
                        SA = parts[4],
                        NDEYA = parts[5],
                        NDEYB = parts[6],
                        NDEXA = parts[7],
                        NDEXB = parts[8],
                        TestkeyType = "MV",
                        DrainPad = "STD",
                        RawTestkey = parts[9],
                        OpV = parts[10]
                    });
                }
                else if (parts.Length == 13)
                {
                    list.Add(new NdeColumnRecord
                    {
                        Column = col,
                        NdeMode = "LVNDE",
                        Dtype = parts[0],
                        W = parts[1],
                        L = parts[2],
                        FinOrCat = parts[3],
                        SA = parts[4],
                        NDEYA = parts[5],
                        NDEYB = parts[6],
                        NDEXA = parts[7],
                        NDEXB = parts[8],
                        TestkeyType = parts[9],
                        DrainPad = parts[10],
                        RawTestkey = parts[11],
                        OpV = parts[12]
                    });
                }
            }
            return list;
        }

        // Exact Thru-Vcc & SRAM parser matching device_charts.py
        public static List<ThruVccColumnRecord> ParseThruVccAndSramColumns(ColumnarDataFrame df)
        {
            var list = new List<ThruVccColumnRecord>();
            HashSet<string> sramNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "PG1", "PG2", "PD1", "PD2", "PL1", "PL2"
            };

            foreach (string col in df.DoubleColumnNames)
            {
                string[] parts = col.Trim().Split('_', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;

                // 1. Check SRAM column: 10-char alphanumeric token starting with FFC
                int cellIdx = -1;
                for (int i = 0; i < parts.Length; i++)
                {
                    string tok = parts[i];
                    if (tok.Length == 10 && tok.StartsWith("FFC", StringComparison.OrdinalIgnoreCase))
                    {
                        cellIdx = i;
                        break;
                    }
                }

                if (cellIdx > 0 && cellIdx + 1 < parts.Length)
                {
                    string cellCode = parts[cellIdx];
                    double vVal = PnumToFloat(parts[cellIdx + 1]);
                    if (!double.IsNaN(vVal))
                    {
                        string transistor = "CELL";
                        List<string> itemTokens = new List<string>();
                        for (int i = 0; i < cellIdx; i++)
                        {
                            if (sramNodes.Contains(parts[i])) transistor = parts[i].ToUpperInvariant();
                            else itemTokens.Add(parts[i]);
                        }
                        for (int i = cellIdx + 2; i < parts.Length; i++)
                        {
                            if (sramNodes.Contains(parts[i]) && transistor == "CELL")
                                transistor = parts[i].ToUpperInvariant();
                            else
                                itemTokens.Add(parts[i]);
                        }
                        string itemName = itemTokens.Count > 0 ? string.Join("_", itemTokens) : parts[0];
                        list.Add(new ThruVccColumnRecord
                        {
                            Column = col,
                            Mode = "SRAM",
                            Item = itemName,
                            NpType = transistor,
                            Fin = cellCode,
                            Length = "SRAM",
                            Device = cellCode,
                            Vcc = vVal,
                            VccLabel = $"{vVal:G}V"
                        });
                        continue;
                    }
                }

                // 2. Normal Thru-Vcc column
                Match mItem = ThruVccItemRegex.Match(parts[0]);
                if (!mItem.Success) continue;

                string baseItem = mItem.Groups[1].Value;
                string npType = mItem.Groups[2].Success ? mItem.Groups[2].Value.ToUpperInvariant() : "";
                string finVal = "";
                string lenVal = "";
                double vccVal = double.NaN;
                string deviceVal = "";

                for (int i = 1; i < parts.Length; i++)
                {
                    string tok = parts[i];
                    string tl = tok.ToLowerInvariant();
                    if (tl == "fp") continue;
                    if (tl.StartsWith("fin") && tl.Length > 3 && int.TryParse(tl.Substring(3), out _))
                    {
                        finVal = tl.Substring(3);
                        continue;
                    }
                    if (tl.EndsWith("v") && tl.Contains("p"))
                    {
                        vccVal = PnumToFloat(tl.Substring(0, tl.Length - 1));
                        continue;
                    }
                    if ((tl == "ud" || tl == "od") && double.IsNaN(vccVal))
                    {
                        vccVal = tl == "ud" ? -0.1 : 0.1;
                        continue;
                    }
                    if (tl.StartsWith("ncap") || tl.StartsWith("pcap"))
                    {
                        if (string.IsNullOrEmpty(npType))
                            npType = tl.StartsWith("ncap") ? "N" : "P";
                        if (tok.Length > 4) deviceVal = tok.Substring(4);
                        continue;
                    }
                    if (tok == "uL" || tok == "L" || tok == "R" || tok == "H" || tok == "IO" ||
                        tok == "uLVT" || tok == "LVT" || tok == "RVT" || tok == "HVT")
                    {
                        deviceVal = tok;
                        if (string.Equals(tok, "IO", StringComparison.OrdinalIgnoreCase) && double.IsNaN(vccVal))
                            vccVal = 1.8;
                        continue;
                    }
                    if (tl.Contains("p") && string.IsNullOrEmpty(lenVal))
                    {
                        double fv = PnumToFloat(tl);
                        if (!double.IsNaN(fv)) lenVal = fv.ToString("G", CultureInfo.InvariantCulture);
                    }
                }

                if (!double.IsNaN(vccVal) && !string.IsNullOrEmpty(finVal))
                {
                    list.Add(new ThruVccColumnRecord
                    {
                        Column = col,
                        Mode = "NORMAL",
                        Item = baseItem,
                        NpType = string.IsNullOrEmpty(npType) ? "ALL" : npType,
                        Fin = finVal,
                        Length = string.IsNullOrEmpty(lenVal) ? "ALL" : lenVal,
                        Device = string.IsNullOrEmpty(deviceVal) ? "STD" : deviceVal,
                        Vcc = vccVal,
                        VccLabel = $"{vccVal:G}V"
                    });
                }
            }

            return list;
        }

        // Exact W/L Trend No-Fin parser matching wl_trend.py
        public static List<NoFinWlRecord> ParseNoFinWlColumns(ColumnarDataFrame df)
        {
            var records = new List<NoFinWlRecord>();
            foreach (string col in df.DoubleColumnNames)
            {
                string colText = col.Trim();
                string[] parts = colText.Split('_');

                if (parts.Length == 5 || parts.Length == 6)
                {
                    string watItem = parts[0];
                    string finTok = parts[2];
                    string lenTok = parts[3];
                    string testkey = parts.Length == 6 ? parts[5] : "DEFAULT";

                    if (finTok.StartsWith("fin", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(finTok.Substring(3), out int finCount) && finCount > 0)
                    {
                        double lenVal = PnumToFloat(lenTok);
                        if (!double.IsNaN(lenVal))
                        {
                            string dev = watItem.EndsWith("N", StringComparison.OrdinalIgnoreCase) ? "N"
                                : (watItem.EndsWith("P", StringComparison.OrdinalIgnoreCase) ? "P" : "DEFAULT");
                            double widthVal = (10.0 + 48.0 * (finCount - 1)) / 1000.0;
                            records.Add(new NoFinWlRecord
                            {
                                Column = col,
                                WatItem = watItem,
                                WidthToken = finTok,
                                LengthToken = lenTok,
                                Width = widthVal,
                                Length = lenVal,
                                Testkey = testkey,
                                TestkeyType = testkey,
                                Device = dev,
                                FinCount = finCount
                            });
                            continue;
                        }
                    }
                }

                Match m = NoFinPattern.Match(colText);
                if (!m.Success) continue;

                double w = PnumToFloat(m.Groups["width"].Value);
                double l = PnumToFloat(m.Groups["length"].Value);
                if (double.IsNaN(w) || double.IsNaN(l)) continue;

                records.Add(new NoFinWlRecord
                {
                    Column = col,
                    WatItem = m.Groups["wat_item"].Value,
                    WidthToken = m.Groups["width"].Value,
                    LengthToken = m.Groups["length"].Value,
                    Width = w,
                    Length = l,
                    Testkey = m.Groups["testkey"].Value,
                    Drain = m.Groups["drain"].Value,
                    Device = m.Groups["device"].Value,
                    TestkeyType = m.Groups["testkey_type"].Success && !string.IsNullOrEmpty(m.Groups["testkey_type"].Value)
                        ? m.Groups["testkey_type"].Value
                        : "DEFAULT"
                });
            }
            return records;
        }

        // Exact K-chart calculation matching kchart.py
        public static List<KChartPoint> ComputeKChartPoints(
            ColumnarDataFrame df,
            IEnumerable<PlotSettingRow> settings,
            Dictionary<string, SpecEntry> specMap,
            bool useWaferMedian = false)
        {
            var points = new List<KChartPoint>();
            if (df.RowCount == 0) return points;

            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            foreach (PlotSettingRow row in settings)
            {
                bool isKChart = row.Category.IndexOf("K-chart", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                row.Category.IndexOf("Kchart", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isKChart) continue;

                string colExpr = !string.IsNullOrEmpty(row.XPlot) ? row.XPlot : row.YPlot;
                if (string.IsNullOrEmpty(colExpr)) continue;

                double specL = row.LSL;
                double target = row.Target;
                double specH = row.USL;

                if (!string.IsNullOrEmpty(row.TargetXRaw))
                {
                    var parts = RptConstants.ParseCommaFloatsKeepNaN(row.TargetXRaw);
                    if (parts.Count >= 1 && double.IsNaN(specL)) specL = parts[0];
                    if (parts.Count >= 2 && double.IsNaN(target)) target = parts[1];
                    if (parts.Count >= 3 && double.IsNaN(specH)) specH = parts[2];
                }

                if (double.IsNaN(target)) continue;

                double denom;
                if (!double.IsNaN(specL) && !double.IsNaN(specH))
                    denom = Math.Abs(specH - specL) / 2.0;
                else if (!double.IsNaN(specL))
                    denom = Math.Abs(target - specL);
                else if (!double.IsNaN(specH))
                    denom = Math.Abs(specH - target);
                else
                    continue;

                if (denom <= 0) continue;

                double[] eval = ExpressionEngine.EvaluateExpression(df, colExpr, 1.0, useWaferMedian);
                string kIdx = "1";
                Match mIdx = Regex.Match(row.Category, @"k-?chart\s*(\d+)", RegexOptions.IgnoreCase);
                if (mIdx.Success) kIdx = mIdx.Groups[1].Value;

                for (int g = 0; g < groupNames.Length; g++)
                {
                    int[] gRows = groupBuckets[g];
                    double[] gVals = new double[gRows.Length];
                    int vc = 0;
                    for (int i = 0; i < gRows.Length; i++)
                    {
                        double v = eval[gRows[i]];
                        if (!double.IsNaN(v) && !double.IsInfinity(v)) gVals[vc++] = v;
                    }
                    double gMed = vc > 0 ? QuickStats.MedianInPlace(gVals.AsSpan(0, vc)) : double.NaN;
                    double kVal = !double.IsNaN(gMed) ? (gMed - target) / denom : double.NaN;

                    points.Add(new KChartPoint
                    {
                        KIdx = kIdx,
                        ColExpr = colExpr,
                        Title = string.IsNullOrEmpty(row.Title) ? colExpr : row.Title,
                        GroupName = groupNames[g],
                        GroupMedian = gMed,
                        Target = target,
                        SpecL = specL,
                        SpecH = specH,
                        Denom = denom,
                        KValue = kVal
                    });
                }
            }

            return points;
        }
    }
}
