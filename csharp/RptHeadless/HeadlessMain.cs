using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using RptPlotterCs.Analysis;
using RptPlotterCs.Core;
using RptPlotterCs.Exporters;
using RptPlotterCs.Parsers;

namespace RptPlotterCs
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                string cmd = args[0].Trim().ToLowerInvariant();
                if (cmd == "--self-test")
                {
                    return RunComprehensiveSelfTest();
                }
                if (cmd == "--benchmark")
                {
                    int n = 1_000_000;
                    if (args.Length > 1 && int.TryParse(args[1].Replace("_", "").Replace(",", ""), out int parsedN) && parsedN > 0)
                    {
                        n = parsedN;
                    }
                    return RunMillionRowBenchmark(n);
                }
            }

            Console.Error.WriteLine("RptHeadless: GUI 需要 Windows/WinForms。請用 --self-test 或 --benchmark。");
            return 2;
        }

        public static ColumnarDataFrame GenerateComprehensiveDataset(int rowCount)
        {
            ColumnarDataFrame df = new ColumnarDataFrame(rowCount);
            string[] groups = new string[rowCount];
            string[] corrLots = new string[rowCount];
            string[] lots = new string[rowCount];
            string[] wafers = new string[rowCount];
            string[] lotWafers = new string[rowCount];
            string[] sites = new string[rowCount];

            // Basic test_data columns (A, B, X, Y, Outlier, IOF_TEST)
            double[] colA = new double[rowCount];
            double[] colB = new double[rowCount];
            double[] colX = new double[rowCount];
            double[] colY = new double[rowCount];
            double[] colOutlier = new double[rowCount];
            double[] colIofTest = new double[rowCount];

            // Root plot_settings.csv columns
            double[] iondVn = new double[rowCount];
            double[] covN = new double[rowCount];
            double[] iondVp = new double[rowCount];
            double[] covP = new double[rowCount];
            double[] toxN = new double[rowCount];
            double[] jgdN = new double[rowCount];

            // Fin W/L Trend columns (L_strs = p016, p02, p036, p072, p25; Fin_strs = fin1, fin2, fin3, fin4, fin20)
            string[] lStrs = { "p016", "p02", "p036", "p072", "p25" };
            double[] lNums = { 0.016, 0.02, 0.036, 0.072, 0.25 };
            string[] finStrs = { "fin1", "fin2", "fin3", "fin4", "fin20" };
            double[] finNums = { 1, 2, 3, 4, 20 };

            var finCols = new Dictionary<string, double[]>();
            foreach (string pfx in new[] { "VtsN", "IONDN", "IOFDN", "VtsP", "IONDP", "IOFDP" })
            {
                foreach (string sfx in new[] { "p7V_uL", "p7V_R" })
                {
                    foreach (string ls in lStrs) finCols[$"{pfx}_fin4_{ls}_{sfx}"] = new double[rowCount];
                    foreach (string fs in finStrs) finCols[$"{pfx}_{fs}_p016_{sfx}"] = new double[rowCount];
                }
            }

            // No-Fin W/L Trend columns
            double[] noFinVtsW10L025 = new double[rowCount];
            double[] noFinVtsW10L100 = new double[rowCount];
            double[] noFinIdsW10L025 = new double[rowCount];
            double[] noFinIdsW10L100 = new double[rowCount];
            double[] noFinIofW10L025 = new double[rowCount];
            double[] noFinIofW10L100 = new double[rowCount];

            // Well Isolation columns (<MEASURE>_<RULE>_<X> matching well_isolation.py)
            var wellCols = new Dictionary<string, double[]>();
            foreach (string m in DeviceAndWellEngine.WellMeasures)
            {
                foreach (string rule in new[] { "NW_n2n", "PW_p2p", "ISO_n2pw", "ISO_p2nw" })
                {
                    foreach (string sp in new[] { "0p5", "1p0", "2p0" })
                    {
                        wellCols[$"{m}_{rule}_{sp}"] = new double[rowCount];
                    }
                }
            }

            // NDE columns (11-token MVNDE & 13-token LVNDE matching device_charts.py)
            double[] ndeMv05 = new double[rowCount];
            double[] ndeMv10 = new double[rowCount];
            double[] ndeMv20 = new double[rowCount];
            double[] ndeLv05 = new double[rowCount];
            double[] ndeLv10 = new double[rowCount];
            double[] ndeLv20 = new double[rowCount];

            // Thru-Vcc & SRAM columns matching device_charts.py
            double[] tvVtsP6 = new double[rowCount];
            double[] tvVtsP8 = new double[rowCount];
            double[] tvVts1P0 = new double[rowCount];
            double[] tvIonP6 = new double[rowCount];
            double[] tvIonP8 = new double[rowCount];
            double[] tvIon1P0 = new double[rowCount];
            double[] sramPg1P6 = new double[rowCount];
            double[] sramPg1P8 = new double[rowCount];
            double[] sramPg11P0 = new double[rowCount];
            double[] sramPd1P6 = new double[rowCount];
            double[] sramPd1P8 = new double[rowCount];

            // MM Plot 6-token paired columns (ITEM_W_L_TESTKEY_BLOCK_MEMBER matching mm_core.py)
            var mmCols = new Dictionary<string, double[]>();
            string[] mmSampleItems = { "Vtlgm", "Vtlgm2", "Vtl", "ID8", "ID25B", "IS" };
            (string wTok, string lTok, double area)[] mmGeoms =
            {
                ("p25", "p25", 0.0625),
                ("p5", "p5", 0.25),
                ("1p0", "1p0", 1.0),
                ("2p0", "1p0", 2.0)
            };
            foreach (string it in mmSampleItems)
            {
                foreach (string tk in new[] { "MVN04", "MVP04" })
                {
                    foreach (var g in mmGeoms)
                    {
                        mmCols[$"{it}_{g.wTok}_{g.lTok}_{tk}_1_1"] = new double[rowCount];
                        mmCols[$"{it}_{g.wTok}_{g.lTok}_{tk}_1_2"] = new double[rowCount];
                    }
                }
            }

            // CAP Analysis columns matching cap_analysis.py: ^(C0|Cmin|Cmax|IL)_(?:(OP)_)?([NP])(\d{4})$
            var capCols = new Dictionary<string, double[]>();
            string[] capTestkeys = { "1105", "1106", "1107", "1108", "2105", "2106", "2107", "2108", "2209" };
            foreach (string item in CapAnalysisEngine.CapItems)
            {
                foreach (string dev in new[] { "N", "P" })
                {
                    foreach (string tk in capTestkeys)
                    {
                        capCols[$"{item}_{dev}{tk}"] = new double[rowCount];
                        capCols[$"{item}_OP_{dev}{tk}"] = new double[rowCount];
                    }
                }
            }

            string[] grpChoices = { "G1", "G2", "G3", "G4" };
            string[] lotPrefixes = { "AAAAA", "BBBBB", "CCCCC", "DDDDD" };
            var shotList = new List<(string site, int sx, int sy)>();
            foreach (var kv in RptConstants.SiteToShot)
            {
                if (!kv.Key.StartsWith("N"))
                    shotList.Add((kv.Key, kv.Value.x, kv.Value.y));
            }

            Random rng = new Random(42);
            for (int i = 0; i < rowCount; i++)
            {
                int gIdx = i % grpChoices.Length;
                int waferNo = (i / 64) % 12 + 1;
                var sInfo = shotList[i % shotList.Count];

                groups[i] = grpChoices[gIdx];
                corrLots[i] = lotPrefixes[gIdx];
                lots[i] = $"{lotPrefixes[gIdx]}{(i / 256) % 3 + 1}";
                wafers[i] = waferNo.ToString();
                lotWafers[i] = $"{lots[i]}_{wafers[i]}";
                sites[i] = sInfo.site;

                double rMm = Math.Sqrt((sInfo.sx * 26.0) * (sInfo.sx * 26.0) + (sInfo.sy * 32.0) * (sInfo.sy * 32.0));
                double rNorm = rMm / 150.0;
                double noise = (rng.NextDouble() - 0.5) * 0.4;

                colA[i] = 4.0 + gIdx * 2.5 + rNorm * 3.0 + noise * 4.0;
                colB[i] = colA[i] * 10.0 + noise * 15.0;
                colX[i] = -1.0 + gIdx * 1.2 + rNorm * 2.5 + noise;
                colY[i] = 2.0 * colX[i] + 4.0 + gIdx * 0.8 + noise;
                colOutlier[i] = (i % 97 == 0) ? 250.0 : (2.0 + gIdx * 0.5 + noise);
                colIofTest[i] = Math.Pow(10.0, -9.0 + gIdx * 0.3 + noise * 0.2);

                double vtsBase = 0.30 + gIdx * 0.015 + 0.02 * rNorm + noise * 0.01;
                iondVn[i] = 1524.0 * (1.0 - (vtsBase - 0.32) * 1.2 + noise * 0.02);
                covN[i] = 0.85 * (1.0 + (vtsBase - 0.32) * 0.5 + noise * 0.01);
                iondVp[i] = 1487.0 * (1.0 - (vtsBase - 0.32) * 1.1 + noise * 0.02);
                covP[i] = 0.94 * (1.0 + (vtsBase - 0.32) * 0.4 + noise * 0.01);
                toxN[i] = 7.45 + gIdx * 0.1 + noise * 0.05;
                jgdN[i] = -0.016 * Math.Exp(-(toxN[i] - 7.45) * 2.5);

                for (int li = 0; li < lStrs.Length; li++)
                {
                    double l = lNums[li];
                    double vtsL = vtsBase + 0.04 * Math.Log10(l / 0.016);
                    double idsL = 650.0 / (1.0 + 1.8 * l);
                    double iofL = Math.Pow(10.0, -9.0 - 1.5 * l + gIdx * 0.15);
                    foreach (string sfx in new[] { "p7V_uL", "p7V_R" })
                    {
                        double rShift = sfx == "p7V_R" ? 0.06 : 0.0;
                        finCols[$"VtsN_fin4_{lStrs[li]}_{sfx}"][i] = vtsL + rShift;
                        finCols[$"IONDN_fin4_{lStrs[li]}_{sfx}"][i] = idsL * (1.0 - rShift * 2.0);
                        finCols[$"IOFDN_fin4_{lStrs[li]}_{sfx}"][i] = iofL;
                        finCols[$"VtsP_fin4_{lStrs[li]}_{sfx}"][i] = -(vtsL + rShift);
                        finCols[$"IONDP_fin4_{lStrs[li]}_{sfx}"][i] = idsL * 0.82;
                        finCols[$"IOFDP_fin4_{lStrs[li]}_{sfx}"][i] = iofL * 0.9;
                    }
                }

                for (int fi = 0; fi < finStrs.Length; fi++)
                {
                    double fn = finNums[fi];
                    foreach (string sfx in new[] { "p7V_uL", "p7V_R" })
                    {
                        finCols[$"VtsN_{finStrs[fi]}_p016_{sfx}"][i] = vtsBase + 0.002 * fn;
                        finCols[$"IONDN_{finStrs[fi]}_p016_{sfx}"][i] = 160.0 * fn * (1.0 + 0.02 * gIdx);
                        finCols[$"IOFDN_{finStrs[fi]}_p016_{sfx}"][i] = 1e-9 * fn * (1.0 + 0.1 * gIdx);
                        finCols[$"VtsP_{finStrs[fi]}_p016_{sfx}"][i] = -(vtsBase + 0.002 * fn);
                        finCols[$"IONDP_{finStrs[fi]}_p016_{sfx}"][i] = 135.0 * fn * (1.0 + 0.02 * gIdx);
                        finCols[$"IOFDP_{finStrs[fi]}_p016_{sfx}"][i] = 0.8e-9 * fn * (1.0 + 0.1 * gIdx);
                    }
                }

                noFinVtsW10L025[i] = vtsBase;
                noFinVtsW10L100[i] = vtsBase + 0.035;
                noFinIdsW10L025[i] = 5.2e-3 * (1.0 - 0.03 * gIdx);
                noFinIdsW10L100[i] = 2.1e-3 * (1.0 - 0.03 * gIdx);
                noFinIofW10L025[i] = 4.5e-11 * (1.0 + 0.15 * gIdx);
                noFinIofW10L100[i] = 1.2e-11 * (1.0 + 0.15 * gIdx);

                foreach (var kv in wellCols)
                {
                    bool isBvd = kv.Key.StartsWith("BVD");
                    double spFactor = kv.Key.EndsWith("2p0") ? 0.3 : (kv.Key.EndsWith("1p0") ? 0.6 : 1.0);
                    kv.Value[i] = isBvd
                        ? (9.5 + 1.5 / spFactor + gIdx * 0.25 + noise * 0.2)
                        : (1.5e-11 * spFactor * (1.0 + gIdx * 0.2 + Math.Abs(noise) * 0.3));
                }

                ndeMv05[i] = vtsBase + 0.028;
                ndeMv10[i] = vtsBase + 0.012;
                ndeMv20[i] = vtsBase;
                ndeLv05[i] = vtsBase + 0.024;
                ndeLv10[i] = vtsBase + 0.010;
                ndeLv20[i] = vtsBase - 0.002;

                tvVtsP6[i] = vtsBase + 0.025;
                tvVtsP8[i] = vtsBase;
                tvVts1P0[i] = vtsBase - 0.018;
                tvIonP6[i] = 420.0 + gIdx * 15.0 + noise * 10.0;
                tvIonP8[i] = 650.0 + gIdx * 22.0 + noise * 12.0;
                tvIon1P0[i] = 890.0 + gIdx * 28.0 + noise * 15.0;

                sramPg1P6[i] = 28.0 + gIdx * 1.4 + noise * 1.5;
                sramPg1P8[i] = 46.0 + gIdx * 2.1 + noise * 2.0;
                sramPg11P0[i] = 64.0 + gIdx * 2.8 + noise * 2.5;
                sramPd1P6[i] = 42.0 + gIdx * 1.8 + noise * 1.8;
                sramPd1P8[i] = 68.0 + gIdx * 2.5 + noise * 2.2;

                // Box-Muller normal sample for MM pairs
                double u1 = Math.Max(1e-7, rng.NextDouble());
                double u2 = rng.NextDouble();
                double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);

                foreach (string it in mmSampleItems)
                {
                    bool isVolt = MismatchEngine.VoltageItems.Contains(it);
                    foreach (string tk in new[] { "MVN04", "MVP04" })
                    {
                        foreach (var g in mmGeoms)
                        {
                            double invSqrtArea = 1.0 / Math.Sqrt(g.area);
                            double baseVal = isVolt ? 0.35 : 100.0;
                            double sigma = (isVolt ? 0.0022 : 1.4) * invSqrtArea * (1.0 + 0.08 * gIdx);
                            mmCols[$"{it}_{g.wTok}_{g.lTok}_{tk}_1_1"][i] = baseVal;
                            mmCols[$"{it}_{g.wTok}_{g.lTok}_{tk}_1_2"][i] = baseVal + (isVolt ? (z * sigma) : (baseVal * z * sigma / 100.0));
                        }
                    }
                }

                // CAP columns
                foreach (string tk in capTestkeys)
                {
                    var geom = CapAnalysisEngine.CapGeometry[tk];
                    double areaFactor = geom.Nfin * geom.L * geom.Nf;
                    foreach (string dev in new[] { "N", "P" })
                    {
                        double polScale = dev == "N" ? 1.0 : 0.94;
                        double c0Val = 0.012 * areaFactor * polScale * (1.0 + 0.03 * gIdx + noise * 0.02);
                        capCols[$"C0_{dev}{tk}"][i] = c0Val;
                        capCols[$"Cmin_{dev}{tk}"][i] = c0Val * 0.35;
                        capCols[$"Cmax_{dev}{tk}"][i] = c0Val * 1.42;
                        capCols[$"IL_{dev}{tk}"][i] = 1.5e-10 * areaFactor * (1.0 + 0.15 * gIdx);

                        double opScale = tk == "2209" ? (8.0 / 6.0) : 1.05;
                        capCols[$"C0_OP_{dev}{tk}"][i] = c0Val * opScale;
                        capCols[$"Cmin_OP_{dev}{tk}"][i] = c0Val * 0.35 * opScale;
                        capCols[$"Cmax_OP_{dev}{tk}"][i] = c0Val * 1.42 * opScale;
                        capCols[$"IL_OP_{dev}{tk}"][i] = 1.5e-10 * areaFactor * opScale * (1.0 + 0.15 * gIdx);
                    }
                }
            }

            df.SetStringColumn("GroupName", groups);
            df.SetStringColumn("corr_lot", corrLots);
            df.SetStringColumn("Lot", lots);
            df.SetStringColumn("Wafer", wafers);
            df.SetStringColumn("lot_wafer", lotWafers);
            df.SetStringColumn("Site", sites);

            df.SetDoubleColumn("A", colA);
            df.SetDoubleColumn("B", colB);
            df.SetDoubleColumn("X", colX);
            df.SetDoubleColumn("Y", colY);
            df.SetDoubleColumn("Outlier", colOutlier);
            df.SetDoubleColumn("IOF_TEST", colIofTest);

            df.SetDoubleColumn("IOND_VN_fin4_p016_p7V_uL", iondVn);
            df.SetDoubleColumn("Cov_fp_fin4_p016_p7V_NCAPL_uL_B_0_cal", covN);
            df.SetDoubleColumn("IOND_VP_fin4_p016_p7V_uL", iondVp);
            df.SetDoubleColumn("Cov_fp_fin4_p016_p7V_PCAPL_uL_B_0_cal", covP);
            df.SetDoubleColumn("Toxinv_fp_fin20_p25_p7V_NCAPL_uL_B_ko_Vcc_cal", toxN);
            df.SetDoubleColumn("JgD_fp_fin20_p25_p7V_NCAPL_uL_B", jgdN);

            foreach (var kv in finCols) df.SetDoubleColumn(kv.Key, kv.Value);

            df.SetDoubleColumn("VTSN_10_p25_TK1_D1_N_DEFAULT", noFinVtsW10L025);
            df.SetDoubleColumn("VTSN_10_1p0_TK1_D1_N_DEFAULT", noFinVtsW10L100);
            df.SetDoubleColumn("IDSN_10_p25_TK1_D1_N_DEFAULT", noFinIdsW10L025);
            df.SetDoubleColumn("IDSN_10_1p0_TK1_D1_N_DEFAULT", noFinIdsW10L100);
            df.SetDoubleColumn("IOF1N_10_p25_TK1_D1_N_DEFAULT", noFinIofW10L025);
            df.SetDoubleColumn("IOF1N_10_1p0_TK1_D1_N_DEFAULT", noFinIofW10L100);

            foreach (var kv in wellCols) df.SetDoubleColumn(kv.Key, kv.Value);

            df.SetDoubleColumn("VtsN_10_p25_fin4_0p5_0_0_0_0_TK1_0p8", ndeMv05);
            df.SetDoubleColumn("VtsN_10_p25_fin4_1p0_0_0_0_0_TK1_0p8", ndeMv10);
            df.SetDoubleColumn("VtsN_10_p25_fin4_2p0_0_0_0_0_TK1_0p8", ndeMv20);
            df.SetDoubleColumn("VtsN_10_p25_fin4_0p5_0_0_0_0_LV_STD_TK1_0p8", ndeLv05);
            df.SetDoubleColumn("VtsN_10_p25_fin4_1p0_0_0_0_0_LV_STD_TK1_0p8", ndeLv10);
            df.SetDoubleColumn("VtsN_10_p25_fin4_2p0_0_0_0_0_LV_STD_TK1_0p8", ndeLv20);

            df.SetDoubleColumn("VtsN_fp_fin4_p016_p6V_uL", tvVtsP6);
            df.SetDoubleColumn("VtsN_fp_fin4_p016_p8V_uL", tvVtsP8);
            df.SetDoubleColumn("VtsN_fp_fin4_p016_1p0V_uL", tvVts1P0);
            df.SetDoubleColumn("IONDN_fp_fin4_p016_p6V_uL", tvIonP6);
            df.SetDoubleColumn("IONDN_fp_fin4_p016_p8V_uL", tvIonP8);
            df.SetDoubleColumn("IONDN_fp_fin4_p016_1p0V_uL", tvIon1P0);

            df.SetDoubleColumn("Vts_PG1_FFC01SRAM9_p6V", sramPg1P6);
            df.SetDoubleColumn("Vts_PG1_FFC01SRAM9_p8V", sramPg1P8);
            df.SetDoubleColumn("Vts_PG1_FFC01SRAM9_1p0V", sramPg11P0);
            df.SetDoubleColumn("Ids_PD1_FFC01SRAM9_p6V", sramPd1P6);
            df.SetDoubleColumn("Ids_PD1_FFC01SRAM9_p8V", sramPd1P8);

            foreach (var kv in mmCols) df.SetDoubleColumn(kv.Key, kv.Value);
            foreach (var kv in capCols) df.SetDoubleColumn(kv.Key, kv.Value);

            df.EnsureDefaultMapCoordinates();
            return df;
        }

        private static int RunComprehensiveSelfTest()
        {
            Console.WriteLine("=================================================================");
            Console.WriteLine(" RPT Plotter C# (.NET 8) - Full Parity Self-Test Suite");
            Console.WriteLine("=================================================================");

            ColumnarDataFrame df = GenerateComprehensiveDataset(5_000);
            Console.WriteLine($"[PASS] 1. Generated 5,000-row dataset with {df.DoubleColumnNames.Count} numeric columns.");

            // 2. ExpressionEngine: SplitTopLevel, backtick columns, sci-notation, FIX-05 NaN masking, multi-pair scatter
            var split1 = ExpressionEngine.SplitTopLevel("A, mean(A, B), `Space Col`*2");
            if (split1.Count != 3 || split1[0] != "A" || split1[1] != "mean(A, B)" || split1[2] != "`Space Col`*2")
                throw new InvalidOperationException($"SplitTopLevel mismatch: {string.Join(" | ", split1)}");

            ColumnarDataFrame dfExpr = new ColumnarDataFrame(6);
            dfExpr.SetStringColumn("GroupName", new[] { "G1", "G1", "G1", "G2", "G2", "G2" });
            dfExpr.SetStringColumn("Lot", new[] { "L1", "L1", "L1", "L2", "L2", "L2" });
            dfExpr.SetStringColumn("Wafer", new[] { "1", "1", "1", "2", "2", "2" });
            dfExpr.SetStringColumn("lot_wafer", new[] { "L1_1", "L1_1", "L1_1", "L2_2", "L2_2", "L2_2" });
            dfExpr.SetStringColumn("Site", new[] { "1", "2", "3", "1", "2", "3" });
            dfExpr.SetDoubleColumn("Space Col", new[] { 10.0, 20.0, 30.0, double.NaN, double.NaN, double.NaN });
            dfExpr.SetDoubleColumn("B", new[] { 1.0, double.NaN, 3.0, double.NaN, double.NaN, double.NaN });

            double[] btRes = ExpressionEngine.EvaluateExpression(dfExpr, "`Space Col`*1e-1 + 2", 1.0, false);
            if (Math.Abs(btRes[0] - 3.0) > 1e-9 || !double.IsNaN(btRes[3]))
                throw new InvalidOperationException("Backtick / sci-notation evaluation failed.");

            double[] nanMaskRes = ExpressionEngine.EvaluateExpression(dfExpr, "mean(`Space Col`)", 1.0, false);
            if (Math.Abs(nanMaskRes[0] - 20.0) > 1e-9 || !double.IsNaN(nanMaskRes[3]))
                throw new InvalidOperationException("FIX-05 all-NaN wafer broadcast masking failed.");

            double[] multiNanRes = ExpressionEngine.EvaluateExpression(dfExpr, "median(`Space Col`, B)", 1.0, false);
            if (double.IsNaN(multiNanRes[0]) || !double.IsNaN(multiNanRes[3]))
                throw new InvalidOperationException("FIX-05 multi-column all-NaN masking failed.");

            ColumnarDataFrame mpDf = ExpressionEngine.EvaluateMultiPairScatter(df, "A,mean(A)", "B,mean(B)", 1.0, 1.0);
            if (mpDf.RowCount != df.RowCount * 2 || !mpDf.HasDoubleColumn("x_plot") || !mpDf.HasStringColumn("xy_src"))
                throw new InvalidOperationException("EvaluateMultiPairScatter failed on A,mean(A).");

            ColumnarDataFrame bjtPairDf = ExpressionEngine.EvaluateMultiPairScatter(df, "0.001,0.01,0.1", "A,B,X", 1.0, 1.0);
            if (bjtPairDf.RowCount != df.RowCount * 3)
                throw new InvalidOperationException("EvaluateMultiPairScatter failed on BJT literal-X multi-pair.");

            double[] eval1 = ExpressionEngine.EvaluateExpression(df, "median(A,B)", 1.0, useWaferMedian: true);
            if (eval1.Length != df.RowCount || double.IsNaN(eval1[0]))
                throw new InvalidOperationException("Expression evaluation failed.");
            Console.WriteLine($"[PASS] 2. ExpressionEngine (SplitTopLevel, Backticks, FIX-05 NaN, Multi-XY={mpDf.RowCount} rows, BJT-XY={bjtPairDf.RowCount} rows): sample={eval1[0]:F4}");

            // 3. Sequential XY IQR + Group IQR + OLS Regression
            int[][] gBuckets = df.GetOrBuildGroupBucketIndex(out string[] gNames);
            double[] xCol = df.GetDoubleColumn("X");
            double[] yCol = df.GetDoubleColumn("Y");
            bool[] seqIqr = QuickStats.FilterIqrSequentialXY(xCol, yCol, 3.0);
            bool[] constIqr = QuickStats.FilterIqr1D(new[] { 5.0, 5.0, 5.0, double.NaN }, null, 1.5);
            if (!constIqr[0] || !constIqr[2] || constIqr[3])
                throw new InvalidOperationException("IQR spread==0 retention failed.");
            bool[] iqrMask = QuickStats.FilterIqr2DByGroup(xCol, yCol, gBuckets, 5.0);
            RegressionResult reg = QuickStats.ComputeLinearRegression(xCol, yCol, false, false);
            Console.WriteLine($"[PASS] 3. Sequential XY IQR ({seqIqr.Count(v => v)}/{seqIqr.Length}) & Group IQR ({iqrMask.Count(v => v)}) & OLS: Slope={reg.Slope:F2}, R={reg.R:F4}");

            // 4. BoxStats & NPP Quantile
            BoxStatsSummary bStats = QuickStats.ComputeBoxStats(yCol);
            double z977 = QuickStats.NormalPpf(0.97725);
            Console.WriteLine($"[PASS] 4. BoxStats & NPP Quantile: Med={bStats.Median:F2}, Z(97.7%)={z977:F2}");

            // 5. WaferMap IDW + ShotCoord WaferMap
            WaferMapGroupResult wm = WaferMapEngine.ComputeGroupWaferMap(
                gNames[0],
                df.GetDoubleColumn("x_coord"),
                df.GetDoubleColumn("y_coord"),
                yCol,
                df.GetStringColumn("Site"),
                gridResolution: 150);
            WaferMapGroupResult wmShot = WaferMapEngine.ComputeGroupWaferMapFromShotCoords(
                "G1",
                new[] { 0.0, 1.0, -1.0 },
                new[] { 0.0, 1.0, 0.0 },
                new[] { 26.0, 26.0, 26.0 },
                new[] { 32.0, 32.0, 32.0 },
                new[] { 2.0, 2.0, 2.0 },
                new[] { -3.0, -3.0, -3.0 },
                new[] { 10.0, 12.0, 8.0 },
                new[] { "1", "2", "3" },
                aggMethod: "median",
                gridResolution: 80);
            DiePoint die1 = wmShot.Dies.First(d => d.SiteLabel == "2");
            if (wmShot.Dies.Count != 3 || Math.Abs(die1.Xmm - 28.0) > 1e-6 || Math.Abs(die1.Ymm - 29.0) > 1e-6 || Math.Abs(die1.StepXmm - 26.0) > 1e-6)
                throw new InvalidOperationException("ShotCoord WaferMap coordinate transform mismatch.");
            Console.WriteLine($"[PASS] 5. WaferMap IDW (Dies={wm.Dies.Count}, Grid={wm.GridSize}) & ShotCoord Map (Die2=({die1.Xmm:F0},{die1.Ymm:F0}), Step={die1.StepXmm}x{die1.StepYmm})");

            // 6. Radius Center/Edge Grouping
            ColumnarDataFrame dfClone = df.Clone();
            dfClone.ApplyRadiusGrouping(100.0);
            dfClone.GetOrBuildGroupBucketIndex(out string[] splitGroups);
            Console.WriteLine($"[PASS] 6. Radius Center/Edge Grouping: Groups expanded from {gNames.Length} to {splitGroups.Length}");

            // 7. Domain Engines + Centered R^2 MM Fitting
            var wellIndex = DeviceAndWellEngine.BuildWellIsoIndex(df);
            var ndeRecs = DeviceAndWellEngine.ParseNdeColumns(df);
            var vccRecs = DeviceAndWellEngine.ParseThruVccAndSramColumns(df);
            var wlRecs = DeviceAndWellEngine.ParseNoFinWlColumns(df);
            var mmPairs = MismatchEngine.BuildMmPairs(df, out _);
            var mmPts = MismatchEngine.CalculateMm(df, mmPairs);
            var fitPts = mmPts.Where(p => p.Group == "G1" && p.Item == "Vtlgm" && p.Mos == "NMOS").ToList();
            MmFitRecord mmFitOrigin = MismatchEngine.FitMmCoefficient("G1", "NMOS", "Vtlgm", fitPts, throughOrigin: true);
            MmFitRecord mmFitFree = MismatchEngine.FitMmCoefficient("G1", "NMOS", "Vtlgm", fitPts, throughOrigin: false);
            if (double.IsNaN(mmFitOrigin.R2) || double.IsNaN(mmFitFree.R2) || mmFitOrigin.FitPoints < 2)
                throw new InvalidOperationException("MismatchEngine centered R^2 fit failed.");
            var capSpecs = CapAnalysisEngine.ParseCapColumns(df, out _);
            var capRows = CapAnalysisEngine.ComputeCapTrends(df, capSpecs, "L", CapAggMode.WaferMedianThenGroupMedian);
            Console.WriteLine($"[PASS] 7. Domain Engines: WellRules={wellIndex.Count}, NDE={ndeRecs.Count}, ThruVcc/SRAM={vccRecs.Count}, W/L={wlRecs.Count}, MMPairs={mmPairs.Count} (R²_orig={mmFitOrigin.R2:F3}, R²_free={mmFitFree.R2:F3}), CAP={capSpecs.Count}");

            string tempDir = Path.Combine(Path.GetTempPath(), "RptPlotterCs_SelfTest");
            Directory.CreateDirectory(tempDir);

            // 8. Apache Parquet (PAR1) Round-Trip
            string pqPath = Path.Combine(tempDir, "roundtrip.parquet");
            WatFileParsers.ExportDataFrame(dfExpr, pqPath);
            byte[] magic = new byte[4];
            using (FileStream fs = File.OpenRead(pqPath)) fs.Read(magic, 0, 4);
            if (Encoding.ASCII.GetString(magic) != "PAR1")
                throw new InvalidOperationException("Exported .parquet does not have PAR1 Apache Parquet header.");
            ColumnarDataFrame pqLoaded = WatFileParsers.LoadDataFile(pqPath);
            double pqVal1 = pqLoaded.HasDoubleColumn("Space Col") ? pqLoaded.GetDoubleColumn("Space Col")[1] : -999;
            double pqVal3 = pqLoaded.HasDoubleColumn("Space Col") ? pqLoaded.GetDoubleColumn("Space Col")[3] : -999;
            string pqGrp4 = pqLoaded.HasStringColumn("GroupName") ? pqLoaded.GetStringColumn("GroupName")[4] : "<missing>";
            if (pqLoaded.RowCount != dfExpr.RowCount
                || Math.Abs(pqVal1 - 20.0) > 1e-9
                || !double.IsNaN(pqVal3)
                || pqGrp4 != "G2")
                throw new InvalidOperationException($"Apache Parquet round-trip mismatch: rows={pqLoaded.RowCount}, val1={pqVal1}, val3={pqVal3}, grp4='{pqGrp4}', sCols=[{string.Join(",", pqLoaded.StringColumnNames)}], dCols=[{string.Join(",", pqLoaded.DoubleColumnNames)}].");
            Console.WriteLine($"[PASS] 8. Apache Parquet (PAR1) round-trip verified ({new FileInfo(pqPath).Length:N0} bytes, {pqLoaded.RowCount} rows).");

            // 9. Company RPT / LONG / AD5 Parsers
            string rptPath = Path.Combine(tempDir, "sample_company.rpt");
            File.WriteAllText(rptPath,
                "LOT=L99999.1\n" +
                "*** WAFER 05\t1\t2\n" +
                "1\tVTSN\t0.312\t0.325\n" +
                "2\tIONDN\t615.2\t604.8\n",
                Encoding.UTF8);
            ColumnarDataFrame rptDf = WatFileParsers.LoadDataFile(rptPath);
            if (rptDf.RowCount != 2 || rptDf.GetStringColumn("Lot")[0] != "L99999.1" || Math.Abs(rptDf.GetDoubleColumn("VTSN")[1] - 0.325) > 1e-9)
                throw new InvalidOperationException($"Company RPT parser failed: rows={rptDf.RowCount}");

            string longPath = Path.Combine(tempDir, "AHC1Y_sample.long");
            File.WriteAllText(longPath,
                "<Lot_ID> : L88888.2\n" +
                "No./DataType Parameter <1-1>(5,6) <1-2>(6,6)\n" +
                "1 VTSN 0.41 0.42\n" +
                "2 IONDN 520.5 518.0\n",
                Encoding.UTF8);
            ColumnarDataFrame longDf = WatFileParsers.LoadDataFile(longPath);
            double[] longIond = longDf.GetDoubleColumn("IONDN");
            if (longDf.RowCount != 2 || longDf.GetStringColumn("Lot")[0] != "L88888.2"
                || !longIond.Any(v => Math.Abs(v - 520.5) < 1e-9)
                || !longIond.Any(v => Math.Abs(v - 518.0) < 1e-9))
                throw new InvalidOperationException($"Company LONG parser failed: rows={longDf.RowCount}");

            string ad5Path = Path.Combine(tempDir, "AHC1Y_sample.ad5");
            File.WriteAllText(ad5Path,
                "#HS\nline1\nline2\nline3\nL77777.3\n" +
                "#SN\n03\nVTSN\n" +
                "#SV 6\n" +
                "5\n6\n0.35\n" +
                "6\n6\n0.36\n" +
                "#SN\n03\nIONDN\n" +
                "#SV 6\n" +
                "5\n6\n610.0\n" +
                "6\n6\n605.0\n",
                Encoding.UTF8);
            ColumnarDataFrame ad5Df = WatFileParsers.LoadDataFile(ad5Path);
            double[] ad5Vts = ad5Df.GetDoubleColumn("VTSN");
            if (ad5Df.RowCount != 2 || ad5Df.GetStringColumn("Lot")[0] != "L77777.3"
                || !ad5Vts.Any(v => Math.Abs(v - 0.35) < 1e-9)
                || !ad5Vts.Any(v => Math.Abs(v - 0.36) < 1e-9))
                throw new InvalidOperationException($"Company AD5 parser failed: rows={ad5Df.RowCount}");
            Console.WriteLine($"[PASS] 9. Company RPT ({rptDf.RowCount}r), LONG ({longDf.RowCount}r), AD5 ({ad5Df.RowCount}r) parsers verified.");

            // 10. Settings CSV blank-title preservation (FIX-19) & BJT multi-XY settings
            string blankSetPath = Path.Combine(tempDir, "settings_blank.csv");
            File.WriteAllText(blankSetPath,
                "x_col,y_col,title,layout_type\n" +
                "A,B,First Plot,1\n" +
                ",,,\n" +
                "X,Y,After Blank,2\n",
                Encoding.UTF8);
            var blankRows = WatFileParsers.LoadSettingsCsv(blankSetPath);
            if (blankRows.Count != 3 || blankRows[0].IsBlankRow || !blankRows[1].IsBlankRow || blankRows[2].LayoutType != 2)
                throw new InvalidOperationException("LoadSettingsCsv FIX-19 blank-row preservation failed.");

            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string bjtSettingsPath = Path.Combine(repoRoot, "plot_settings_bjt.csv");
            int bjtRowCount = 0;
            if (File.Exists(bjtSettingsPath))
            {
                var bjtRows = WatFileParsers.LoadSettingsCsv(bjtSettingsPath);
                bjtRowCount = bjtRows.Count;
                if (bjtRowCount == 0) throw new InvalidOperationException("plot_settings_bjt.csv loaded 0 rows.");
            }
            Console.WriteLine($"[PASS] 10. Settings CSV FIX-19 blank-row check passed (real plot_settings_bjt.csv rows={bjtRowCount}).");

            // 11. Summary Table PPTX (default + real Summarytable.csv if available) & Layout-grouped Image PPTX
            string summaryPptx = Path.Combine(tempDir, "Test_Summary.pptx");
            PptxExporter.ExportSummaryTablePptx(summaryPptx, df);
            string realSummaryCsv = Path.Combine(repoRoot, "test_data", "Summarytable.csv");
            string realDataCsv = Path.Combine(repoRoot, "test_data", "measurements.csv");
            if (File.Exists(realSummaryCsv) && File.Exists(realDataCsv))
            {
                ColumnarDataFrame realDf = WatFileParsers.LoadDataFile(realDataCsv);
                string realSumPptx = Path.Combine(tempDir, "Test_RealSummary.pptx");
                PptxExporter.ExportSummaryTablePptx(realSumPptx, realDf, realSummaryCsv);
                using ZipArchive zSum = ZipFile.OpenRead(realSumPptx);
                if (zSum.Entries.Count(e => e.FullName.StartsWith("ppt/slides/slide") && e.FullName.EndsWith(".xml")) < 1)
                    throw new InvalidOperationException("Real Summarytable.csv PPTX produced 0 slides.");
            }

            // Minimal valid 1x1 PNG for Layout-grouped Image PPTX test
            byte[] png1x1 = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            string imgPptx = Path.Combine(tempDir, "Test_LayoutImages.pptx");
            var imgItems = new List<PptSlideImageItem>
            {
                new PptSlideImageItem { Title = "Plot 1", PngBytes = png1x1, LayoutType = 1 },
                new PptSlideImageItem { Title = "Plot 2", PngBytes = png1x1, LayoutType = 1 },
                new PptSlideImageItem { Title = "Plot 3", PngBytes = png1x1, LayoutType = 2 },
                new PptSlideImageItem { Title = "Plot 4", PngBytes = png1x1, LayoutType = 4 }
            };
            PptxExporter.ExportImagePptxByLayout(imgPptx, "Test Deck", imgItems);
            int imgSlideCount;
            using (ZipArchive zImg = ZipFile.OpenRead(imgPptx))
            {
                imgSlideCount = zImg.Entries.Count(e => e.FullName.StartsWith("ppt/slides/slide") && e.FullName.EndsWith(".xml"));
            }
            // Expected: 1 TOC slide + 1 slide for layout "1" (2 images) + 1 slide for layout "2" + 1 slide for layout "4" = 4 slides
            if (imgSlideCount != 4)
                throw new InvalidOperationException($"ExportImagePptxByLayout expected 4 slides (TOC + 3 layout runs), got {imgSlideCount}.");
            Console.WriteLine($"[PASS] 11. OpenXML PPTX Exporters verified: Summary ({new FileInfo(summaryPptx).Length:N0}B) & Layout-Grouped Image PPTX ({imgSlideCount} slides, {new FileInfo(imgPptx).Length:N0}B).");

            Console.WriteLine("=================================================================");
            Console.WriteLine(" ALL 11 PARITY SELF-TEST SUITES PASSED SUCCESSFULLY!");
            Console.WriteLine("=================================================================");
            return 0;
        }

        private static int RunMillionRowBenchmark(int rowCount)
        {
            Console.WriteLine("=================================================================");
            Console.WriteLine($" RPT Plotter C# (.NET 8) - {rowCount:N0} Rows Benchmark");
            Console.WriteLine("=================================================================");

            Stopwatch swTotal = Stopwatch.StartNew();

            Stopwatch sw = Stopwatch.StartNew();
            ColumnarDataFrame df = new ColumnarDataFrame(rowCount);
            string[] groups = new string[rowCount];
            string[] lots = new string[rowCount];
            string[] wafers = new string[rowCount];
            string[] sites = new string[rowCount];
            double[] xCol = new double[rowCount];
            double[] yCol = new double[rowCount];

            string[] gChoices = { "G1", "G2", "G3", "G4" };
            for (int i = 0; i < rowCount; i++)
            {
                groups[i] = gChoices[i & 3];
                lots[i] = $"LOT{(i >> 8) & 15:D2}";
                wafers[i] = ((i >> 6) % 25 + 1).ToString();
                sites[i] = ((i & 63) + 1).ToString();
                xCol[i] = 0.30 + (i & 3) * 0.02 + (i % 64) * 0.001;
                yCol[i] = 650.0 - xCol[i] * 800.0 + (i % 17) * 0.5;
            }
            df.SetStringColumn("GroupName", groups);
            df.SetStringColumn("Lot", lots);
            df.SetStringColumn("Wafer", wafers);
            df.SetStringColumn("Site", sites);
            df.SetDoubleColumn("X", xCol);
            df.SetDoubleColumn("Y", yCol);
            df.EnsureMetadataColumns();
            df.EnsureDefaultMapCoordinates();
            sw.Stop();
            Console.WriteLine($"[1] Dataset Generation & Radius Calc ({rowCount:N0} rows): {sw.Elapsed.TotalMilliseconds:F1} ms");

            sw.Restart();
            double[] exprRes = ExpressionEngine.EvaluateExpression(df, "Y / X", 1.0, useWaferMedian: true);
            sw.Stop();
            Console.WriteLine($"[2] AST Formula + Wafer Median Broadcast ({rowCount:N0} rows): {sw.Elapsed.TotalMilliseconds:F1} ms");

            sw.Restart();
            int[][] gBuckets = df.GetOrBuildGroupBucketIndex(out string[] gNames);
            bool[] mask = QuickStats.FilterIqr2DByGroup(xCol, yCol, gBuckets, 5.0);
            RegressionResult reg = QuickStats.ComputeLinearRegression(xCol, yCol, false, false);
            sw.Stop();
            Console.WriteLine($"[3] Group IQR Filter + OLS Regression (R²={reg.RSquared:F3}): {sw.Elapsed.TotalMilliseconds:F1} ms");

            sw.Restart();
            WaferMapGroupResult wm = WaferMapEngine.ComputeGroupWaferMap(
                gNames[0],
                df.GetDoubleColumn("x_coord"),
                df.GetDoubleColumn("y_coord"),
                yCol,
                df.GetStringColumn("Site"),
                gridResolution: 200);
            sw.Stop();
            Console.WriteLine($"[4] 200x200 Wafer Map IDW Interpolation ({wm.Dies.Count} dies): {sw.Elapsed.TotalMilliseconds:F1} ms");

            swTotal.Stop();
            Console.WriteLine("-----------------------------------------------------------------");
            Console.WriteLine($"TOTAL END-TO-END TIME ({rowCount:N0} ROWS): {swTotal.Elapsed.TotalMilliseconds:F1} ms");
            Console.WriteLine("=================================================================");
            return 0;
        }
    }
}
