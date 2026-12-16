using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using RptPlotterCs.Core;

namespace RptPlotterCs.Analysis
{
    public sealed class MmPairSpec
    {
        public string Item = "";
        public string Mos = "NMOS";
        public double Width;
        public double Length;
        public string Testkey = "";
        public int Block;
        public int PairNumber;
        public string FirstColumn = "";
        public string SecondColumn = "";
    }

    public sealed class MmSigmaPoint
    {
        public string Group = "";
        public string Mos = "";
        public string Item = "";
        public double Width;
        public double Length;
        public double X; // 1 / sqrt(W * L)
        public double Sigma;
        public double MeanDelta;
        public int N;
        public int NRaw;
        public int NRemoved;
        public int PairsCount;
        public string Source = "";
        public string Unit = "mV";
    }

    public sealed class MmFitRecord
    {
        public string Group = "";
        public string Mos = "";
        public string Item = "";
        public string CoefficientName = "AVT";
        public double Coefficient = double.NaN;
        public string CoefficientUnit = "mV*um";
        public double Intercept = 0.0;
        public double R2 = double.NaN;
        public int FitPoints;
        public int DistinctX;
        public string FitModel = "through_origin";
        public string FitStatus = "OK";
    }

    public static class MismatchEngine
    {
        // Exact 23 ITEMS from Python mm_core.py
        public static readonly string[] AllItems = new string[]
        {
            "Vtlgm", "Gmmax", "Vtlgm2", "Gmmax2", "Vtlgm3", "Gmmax3", "Vtlgm1",
            "Vtl", "Vts", "Vtl1", "Vtl2", "Vtl3",
            "ID8", "ID1p8", "ID25", "ID25S", "ID25G", "ID25B",
            "IS", "IB", "IG", "Ifp", "ID25Fp"
        };

        public static readonly HashSet<string> DefaultItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Vtlgm", "Vtlgm2", "Vtl", "ID8"
        };

        public static readonly HashSet<string> VoltageItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Vtlgm", "Vtlgm2", "Vtlgm3", "Vtl", "Vts", "Vtl1", "Vtl2", "Vtl3", "Vtlgm1"
        };

        private static readonly Dictionary<string, string> ItemLookup;
        private static readonly Regex TestkeyRegex = new Regex(
            @"^(?:MV(?:\d+V)?|IO|L\d+HV\d+S)([NP])[A-Za-z0-9]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static MismatchEngine()
        {
            ItemLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string it in AllItems)
                ItemLookup[it] = it;
        }

        public static double DimensionToFloat(string token)
        {
            string text = (token ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(text)) return double.NaN;
            if (text.StartsWith("p"))
                text = "0." + text.Substring(1);
            else
                text = text.Replace("p", ".");
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0)
                return v;
            return double.NaN;
        }

        public static List<MmPairSpec> BuildMmPairs(ColumnarDataFrame df, out List<string> notes)
        {
            notes = new List<string>();
            var buckets = new Dictionary<(string item, string mos, double w, double l, string tk, int blk, int pairNo), (string? first, string? second)>();

            foreach (string col in df.DoubleColumnNames)
            {
                string[] parts = col.Trim().Split('_');
                if (parts.Length != 6) continue;

                string itemTok = parts[0];
                string wTok = parts[1];
                string lTok = parts[2];
                string tk = parts[3];
                string blkTok = parts[4];
                string memTok = parts[5];

                if (!ItemLookup.TryGetValue(itemTok, out string? canonicalItem))
                    continue;

                Match mTk = TestkeyRegex.Match(tk);
                if (!mTk.Success) continue;

                if (!int.TryParse(blkTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int blk) ||
                    !int.TryParse(memTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mem) ||
                    mem < 1)
                    continue;

                double w = DimensionToFloat(wTok);
                double l = DimensionToFloat(lTok);
                if (double.IsNaN(w) || double.IsNaN(l)) continue;

                string mos = string.Equals(mTk.Groups[1].Value, "N", StringComparison.OrdinalIgnoreCase) ? "NMOS" : "PMOS";
                int pairNo = (mem + 1) / 2;
                bool isFirst = (mem % 2) == 1;

                var key = (canonicalItem, mos, w, l, tk.ToUpperInvariant(), blk, pairNo);
                buckets.TryGetValue(key, out var sides);
                if (isFirst) sides.first = col;
                else sides.second = col;
                buckets[key] = sides;
            }

            var pairs = new List<MmPairSpec>();
            foreach (var kv in buckets)
            {
                var k = kv.Key;
                var sides = kv.Value;
                if (string.IsNullOrEmpty(sides.first) || string.IsNullOrEmpty(sides.second))
                {
                    notes.Add($"未配對：{k.item}, {k.w:G}/{k.l:G}, {k.tk}, block={k.blk}, pair={k.pairNo}");
                    continue;
                }
                pairs.Add(new MmPairSpec
                {
                    Item = k.item,
                    Mos = k.mos,
                    Width = k.w,
                    Length = k.l,
                    Testkey = k.tk,
                    Block = k.blk,
                    PairNumber = k.pairNo,
                    FirstColumn = sides.first!,
                    SecondColumn = sides.second!
                });
            }

            return pairs;
        }

        public static List<MmSigmaPoint> CalculateMm(
            ColumnarDataFrame df,
            List<MmPairSpec> pairs,
            string ratioMode = "first",
            string pooling = "pair",
            double voltageFactor = 1000.0,
            int minN = 2,
            bool iqrEnabled = true,
            double iqrK = 1.5)
        {
            var results = new List<MmSigmaPoint>();
            if (df.RowCount == 0 || pairs.Count == 0) return results;

            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            var pooledDeltas = new Dictionary<(string grp, string mos, string item, double w, double l), List<double>>();
            var pooledRawN = new Dictionary<(string grp, string mos, string item, double w, double l), int>();
            var pooledCount = new Dictionary<(string grp, string mos, string item, double w, double l), int>();
            var pooledSource = new Dictionary<(string grp, string mos, string item, double w, double l), List<string>>();

            foreach (var pair in pairs)
            {
                if (!df.HasDoubleColumn(pair.FirstColumn) || !df.HasDoubleColumn(pair.SecondColumn))
                    continue;

                double[] first = df.GetDoubleColumn(pair.FirstColumn);
                double[] second = df.GetDoubleColumn(pair.SecondColumn);
                bool isVoltage = VoltageItems.Contains(pair.Item);
                string source = $"{pair.Testkey}_{pair.Block}_{2 * pair.PairNumber - 1}/{2 * pair.PairNumber}";

                for (int g = 0; g < groupNames.Length; g++)
                {
                    string gName = groupNames[g];
                    int[] rows = groupBuckets[g];
                    List<double> rawDeltas = new List<double>(rows.Length);

                    for (int i = 0; i < rows.Length; i++)
                    {
                        int r = rows[i];
                        double f = first[r];
                        double s = second[r];
                        if (double.IsNaN(f) || double.IsInfinity(f) || double.IsNaN(s) || double.IsInfinity(s))
                            continue;

                        double d;
                        if (isVoltage)
                        {
                            d = (s - f) * voltageFactor;
                        }
                        else if (ratioMode == "first")
                        {
                            d = Math.Abs(f) > 1e-18 ? ((s / f) - 1.0) * 100.0 : double.NaN;
                        }
                        else
                        {
                            double denom = 0.5 * (s + f);
                            d = Math.Abs(denom) > 1e-18 ? ((s - f) / denom) * 100.0 : double.NaN;
                        }

                        if (!double.IsNaN(d) && !double.IsInfinity(d))
                            rawDeltas.Add(d);
                    }

                    int rawCount = rawDeltas.Count;
                    double[] filtered = FilterMmDelta(rawDeltas, iqrEnabled, iqrK, out int removed);

                    if (pooling == "pair")
                    {
                        if (filtered.Length >= minN)
                        {
                            BoxStatsSummary st = QuickStats.ComputeBoxStats(filtered);
                            results.Add(new MmSigmaPoint
                            {
                                Group = gName,
                                Mos = pair.Mos,
                                Item = pair.Item,
                                Width = pair.Width,
                                Length = pair.Length,
                                X = 1.0 / Math.Sqrt(pair.Width * pair.Length),
                                Sigma = st.Std,
                                MeanDelta = st.Mean,
                                N = filtered.Length,
                                NRaw = rawCount,
                                NRemoved = removed,
                                PairsCount = 1,
                                Source = source,
                                Unit = isVoltage ? "mV" : "%"
                            });
                        }
                    }
                    else
                    {
                        var pKey = (gName, pair.Mos, pair.Item, pair.Width, pair.Length);
                        if (!pooledDeltas.TryGetValue(pKey, out var list))
                        {
                            list = new List<double>();
                            pooledDeltas[pKey] = list;
                            pooledRawN[pKey] = 0;
                            pooledCount[pKey] = 0;
                            pooledSource[pKey] = new List<string>();
                        }
                        list.AddRange(filtered);
                        pooledRawN[pKey] += rawCount;
                        pooledCount[pKey] += 1;
                        pooledSource[pKey].Add(source);
                    }
                }
            }

            if (pooling != "pair")
            {
                foreach (var kv in pooledDeltas)
                {
                    var k = kv.Key;
                    double[] arr = kv.Value.ToArray();
                    if (arr.Length < minN) continue;
                    BoxStatsSummary st = QuickStats.ComputeBoxStats(arr);
                    int rawN = pooledRawN[k];
                    results.Add(new MmSigmaPoint
                    {
                        Group = k.grp,
                        Mos = k.mos,
                        Item = k.item,
                        Width = k.w,
                        Length = k.l,
                        X = 1.0 / Math.Sqrt(k.w * k.l),
                        Sigma = st.Std,
                        MeanDelta = st.Mean,
                        N = arr.Length,
                        NRaw = rawN,
                        NRemoved = rawN - arr.Length,
                        PairsCount = pooledCount[k],
                        Source = string.Join("; ", pooledSource[k]),
                        Unit = VoltageItems.Contains(k.item) ? "mV" : "%"
                    });
                }
            }

            return results;
        }

        public static MmFitRecord FitMmCoefficient(
            string group,
            string mos,
            string item,
            List<MmSigmaPoint> points,
            bool throughOrigin = true)
        {
            bool isVolt = VoltageItems.Contains(item);
            var rec = new MmFitRecord
            {
                Group = group,
                Mos = mos,
                Item = item,
                CoefficientName = isVolt ? "AVT" : "Abeta_eff",
                CoefficientUnit = isVolt ? "mV*um" : "%*um"
            };

            List<double> xs = new List<double>();
            List<double> ys = new List<double>();
            HashSet<double> distinctX = new HashSet<double>();

            foreach (var p in points)
            {
                if (p.X > 0 && p.Sigma >= 0 && !double.IsNaN(p.X) && !double.IsNaN(p.Sigma))
                {
                    xs.Add(p.X);
                    ys.Add(p.Sigma);
                    distinctX.Add(Math.Round(p.X, 6));
                }
            }

            rec.FitPoints = xs.Count;
            rec.DistinctX = distinctX.Count;
            rec.FitModel = throughOrigin ? "through_origin" : "with_intercept";

            if (xs.Count < 2 || distinctX.Count < 2)
            {
                rec.FitStatus = "至少需要兩個不同 X";
                return rec;
            }

            if (throughOrigin)
            {
                double sumXX = 0.0, sumXY = 0.0;
                for (int i = 0; i < xs.Count; i++)
                {
                    sumXX += xs[i] * xs[i];
                    sumXY += xs[i] * ys[i];
                }
                if (sumXX <= 1e-18)
                {
                    rec.FitStatus = "擬合矩陣退化";
                    return rec;
                }
                rec.Coefficient = sumXY / sumXX;
                rec.Intercept = 0.0;
            }
            else
            {
                RegressionResult reg = QuickStats.ComputeLinearRegression(xs.ToArray(), ys.ToArray(), false, false);
                if (!reg.IsValid)
                {
                    rec.FitStatus = "擬合矩陣退化";
                    return rec;
                }
                rec.Coefficient = reg.Slope;
                rec.Intercept = reg.Intercept;
            }

            // Compute centered R^2 for both models (matching Python mm_core.py:164-167; can be negative for through_origin)
            double yMean = 0.0;
            for (int i = 0; i < ys.Count; i++) yMean += ys[i];
            yMean /= ys.Count;
            double resSs = 0.0, totSs = 0.0;
            for (int i = 0; i < xs.Count; i++)
            {
                double pred = rec.Coefficient * xs[i] + rec.Intercept;
                double err = ys[i] - pred;
                double dev = ys[i] - yMean;
                resSs += err * err;
                totSs += dev * dev;
            }
            rec.R2 = totSs > 0.0 ? (1.0 - resSs / totSs) : double.NaN;
            rec.FitStatus = rec.Coefficient >= 0 ? "OK" : "負斜率：不宜解讀為有效面積係數";
            return rec;
        }

        private static double[] FilterMmDelta(List<double> raw, bool enabled, double k, out int removed)
        {
            removed = 0;
            double[] arr = raw.ToArray();
            if (!enabled || arr.Length < 4) return arr;

            double[] sorted = (double[])arr.Clone();
            Array.Sort(sorted);
            double q1 = QuickStats.QuantileSorted(sorted, 0.25);
            double q3 = QuickStats.QuantileSorted(sorted, 0.75);
            double spread = q3 - q1;
            if (spread <= 0) return arr;

            double lo = q1 - k * spread;
            double hi = q3 + k * spread;
            List<double> kept = new List<double>(arr.Length);
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] >= lo && arr[i] <= hi) kept.Add(arr[i]);
                else removed++;
            }
            return kept.ToArray();
        }
    }
}
