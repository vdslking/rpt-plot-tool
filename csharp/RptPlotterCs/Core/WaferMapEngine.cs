using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RptPlotterCs.Core
{
    public sealed class DiePoint
    {
        public string SiteLabel = "";
        public double XCoord;
        public double YCoord;
        public double Xmm;
        public double Ymm;
        public double StepXmm = 26.0;
        public double StepYmm = 32.0;
        public double RadiusMm;
        public double Value;
    }

    public sealed class WaferMapGroupResult
    {
        public string GroupName = "";
        public List<DiePoint> Dies = new List<DiePoint>();
        public double[,] GridZ = new double[0, 0];
        public int GridSize;
        public double WaferRadiusMm = 150.0;
        public BoxStatsSummary Stats;
    }

    public static class WaferMapEngine
    {
        public static WaferMapGroupResult ComputeGroupWaferMapFromShotCoords(
            string groupName,
            ReadOnlySpan<double> shotX,
            ReadOnlySpan<double> shotY,
            ReadOnlySpan<double> stepX,
            ReadOnlySpan<double> stepY,
            ReadOnlySpan<double> offX,
            ReadOnlySpan<double> offY,
            ReadOnlySpan<double> values,
            string[]? sites = null,
            string aggMethod = "median",
            int gridResolution = 200,
            double idwPower = 2.0,
            double waferRadiusMm = 150.0)
        {
            var coordBuckets = new Dictionary<(int ix, int iy), List<double>>();
            var coordMeta = new Dictionary<(int ix, int iy), (string site, double sx, double sy, double ox, double oy)>();

            int n = Math.Min(shotX.Length, Math.Min(shotY.Length, values.Length));
            for (int i = 0; i < n; i++)
            {
                double sx = shotX[i];
                double sy = shotY[i];
                double v = values[i];
                if (double.IsNaN(sx) || double.IsNaN(sy) || double.IsNaN(v) || double.IsInfinity(v))
                    continue;

                int ix = (int)Math.Round(sx);
                int iy = (int)Math.Round(sy);
                var key = (ix, iy);
                if (!coordBuckets.TryGetValue(key, out var list))
                {
                    list = new List<double>(16);
                    coordBuckets[key] = list;
                    string siteLbl = (sites != null && i < sites.Length && !string.IsNullOrEmpty(sites[i]))
                        ? sites[i]
                        : (RptConstants.ShotToSite.TryGetValue(key, out string? ms) ? ms : $"{ix},{iy}");
                    double stx = (i < stepX.Length && !double.IsNaN(stepX[i]) && stepX[i] > 0) ? stepX[i] : 26.0;
                    double sty = (i < stepY.Length && !double.IsNaN(stepY[i]) && stepY[i] > 0) ? stepY[i] : 32.0;
                    double oxv = (i < offX.Length && !double.IsNaN(offX[i])) ? offX[i] : 0.0;
                    double oyv = (i < offY.Length && !double.IsNaN(offY[i])) ? offY[i] : 0.0;
                    coordMeta[key] = (siteLbl, stx, sty, oxv, oyv);
                }
                list.Add(v);
            }

            List<DiePoint> dies = new List<DiePoint>(coordBuckets.Count);
            double[] dieValArray = new double[coordBuckets.Count];
            int idx = 0;
            bool useMean = string.Equals(aggMethod, "mean", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(aggMethod, "avg", StringComparison.OrdinalIgnoreCase);

            foreach (var kvp in coordBuckets)
            {
                var (ix, iy) = kvp.Key;
                var meta = coordMeta[kvp.Key];
                double[] arr = kvp.Value.ToArray();
                double agg;
                if (useMean)
                {
                    double s = 0.0;
                    for (int k = 0; k < arr.Length; k++) s += arr[k];
                    agg = s / arr.Length;
                }
                else
                {
                    agg = QuickStats.MedianInPlace(arr.AsSpan());
                }

                double xmm = ix * meta.sx + meta.ox;
                double ymm = iy * meta.sy + meta.oy;
                double rmm = Math.Sqrt(xmm * xmm + ymm * ymm);

                dies.Add(new DiePoint
                {
                    SiteLabel = meta.site,
                    XCoord = ix,
                    YCoord = iy,
                    Xmm = xmm,
                    Ymm = ymm,
                    StepXmm = meta.sx,
                    StepYmm = meta.sy,
                    RadiusMm = rmm,
                    Value = agg
                });
                dieValArray[idx++] = agg;
            }

            double[,] grid = InterpolateIdwGrid(dies, gridResolution, idwPower, waferRadiusMm);
            return new WaferMapGroupResult
            {
                GroupName = groupName,
                Dies = dies,
                GridZ = grid,
                GridSize = gridResolution,
                WaferRadiusMm = waferRadiusMm,
                Stats = QuickStats.ComputeBoxStats(dieValArray)
            };
        }

        private static double[,] InterpolateIdwGrid(List<DiePoint> dies, int gridResolution, double idwPower, double waferRadiusMm)
        {
            double[,] grid = new double[gridResolution, gridResolution];
            int dCount = dies.Count;
            double[] dX = new double[dCount];
            double[] dY = new double[dCount];
            double[] dV = new double[dCount];
            for (int i = 0; i < dCount; i++)
            {
                dX[i] = dies[i].Xmm;
                dY[i] = dies[i].Ymm;
                dV[i] = dies[i].Value;
            }

            double rSqMax = waferRadiusMm * waferRadiusMm;
            double minMm = -waferRadiusMm;
            double stepMm = (2.0 * waferRadiusMm) / (gridResolution - 1);

            Parallel.For(0, gridResolution, gy =>
            {
                double py = minMm + gy * stepMm;
                for (int gx = 0; gx < gridResolution; gx++)
                {
                    double px = minMm + gx * stepMm;
                    if (px * px + py * py > rSqMax || dCount == 0)
                    {
                        grid[gy, gx] = double.NaN;
                        continue;
                    }

                    double wSum = 0.0;
                    double vwSum = 0.0;
                    bool exactHit = false;
                    double exactVal = 0.0;

                    for (int d = 0; d < dCount; d++)
                    {
                        double dx = px - dX[d];
                        double dy = py - dY[d];
                        double distSq = dx * dx + dy * dy;
                        if (distSq < 1e-6)
                        {
                            exactHit = true;
                            exactVal = dV[d];
                            break;
                        }
                        double w = (idwPower == 2.0)
                            ? (1.0 / distSq)
                            : (1.0 / Math.Pow(Math.Sqrt(distSq), idwPower));
                        wSum += w;
                        vwSum += w * dV[d];
                    }

                    grid[gy, gx] = exactHit ? exactVal : (wSum > 0.0 ? vwSum / wSum : double.NaN);
                }
            });

            return grid;
        }

        public static WaferMapGroupResult ComputeGroupWaferMap(
            string groupName,
            ReadOnlySpan<double> xCoords,
            ReadOnlySpan<double> yCoords,
            ReadOnlySpan<double> values,
            string[]? sites = null,
            string aggMethod = "median",
            int gridResolution = 200,
            double idwPower = 2.0,
            double stepXmm = 30.0,
            double stepYmm = 30.0,
            double centerX = 4.5,
            double centerY = 4.5,
            double waferRadiusMm = 150.0)
        {
            var coordBuckets = new Dictionary<(int ix, int iy), List<double>>();
            var coordSiteLabel = new Dictionary<(int ix, int iy), string>();

            int n = Math.Min(xCoords.Length, Math.Min(yCoords.Length, values.Length));
            for (int i = 0; i < n; i++)
            {
                double x = xCoords[i];
                double y = yCoords[i];
                double v = values[i];
                if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(v) || double.IsInfinity(v))
                    continue;

                int ix = (int)Math.Round(x);
                int iy = (int)Math.Round(y);
                var key = (ix, iy);
                if (!coordBuckets.TryGetValue(key, out var list))
                {
                    list = new List<double>(16);
                    coordBuckets[key] = list;
                    if (sites != null && i < sites.Length && !string.IsNullOrEmpty(sites[i]))
                    {
                        coordSiteLabel[key] = sites[i];
                    }
                    else if (RptConstants.CoordToSite.TryGetValue(key, out string? mappedSite))
                    {
                        coordSiteLabel[key] = mappedSite;
                    }
                    else
                    {
                        coordSiteLabel[key] = $"{ix},{iy}";
                    }
                }
                list.Add(v);
            }

            List<DiePoint> dies = new List<DiePoint>(coordBuckets.Count);
            double[] dieValArray = new double[coordBuckets.Count];
            int idx = 0;
            bool useMean = string.Equals(aggMethod, "mean", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(aggMethod, "avg", StringComparison.OrdinalIgnoreCase);

            foreach (var kvp in coordBuckets)
            {
                var (ix, iy) = kvp.Key;
                List<double> bucket = kvp.Value;
                double[] arr = bucket.ToArray();
                double agg;
                if (useMean)
                {
                    double s = 0.0;
                    for (int k = 0; k < arr.Length; k++) s += arr[k];
                    agg = s / arr.Length;
                }
                else
                {
                    agg = QuickStats.MedianInPlace(arr.AsSpan());
                }

                double xmm = (ix - centerX) * stepXmm;
                double ymm = (iy - centerY) * stepYmm;
                double rmm = Math.Sqrt(xmm * xmm + ymm * ymm);

                dies.Add(new DiePoint
                {
                    SiteLabel = coordSiteLabel[kvp.Key],
                    XCoord = ix,
                    YCoord = iy,
                    Xmm = xmm,
                    Ymm = ymm,
                    RadiusMm = rmm,
                    Value = agg
                });
                dieValArray[idx++] = agg;
            }

            double[,] grid = new double[gridResolution, gridResolution];
            int dCount = dies.Count;
            double[] dX = new double[dCount];
            double[] dY = new double[dCount];
            double[] dV = new double[dCount];
            for (int i = 0; i < dCount; i++)
            {
                dX[i] = dies[i].Xmm;
                dY[i] = dies[i].Ymm;
                dV[i] = dies[i].Value;
            }

            double rSqMax = waferRadiusMm * waferRadiusMm;
            double minMm = -waferRadiusMm;
            double stepMm = (2.0 * waferRadiusMm) / (gridResolution - 1);

            Parallel.For(0, gridResolution, gy =>
            {
                double py = minMm + gy * stepMm;
                for (int gx = 0; gx < gridResolution; gx++)
                {
                    double px = minMm + gx * stepMm;
                    if (px * px + py * py > rSqMax || dCount == 0)
                    {
                        grid[gy, gx] = double.NaN;
                        continue;
                    }

                    double wSum = 0.0;
                    double vwSum = 0.0;
                    bool exactHit = false;
                    double exactVal = 0.0;

                    for (int d = 0; d < dCount; d++)
                    {
                        double dx = px - dX[d];
                        double dy = py - dY[d];
                        double distSq = dx * dx + dy * dy;
                        if (distSq < 1e-6)
                        {
                            exactHit = true;
                            exactVal = dV[d];
                            break;
                        }
                        double w = (idwPower == 2.0)
                            ? (1.0 / distSq)
                            : (1.0 / Math.Pow(Math.Sqrt(distSq), idwPower));
                        wSum += w;
                        vwSum += w * dV[d];
                    }

                    grid[gy, gx] = exactHit ? exactVal : (wSum > 0.0 ? vwSum / wSum : double.NaN);
                }
            });

            return new WaferMapGroupResult
            {
                GroupName = groupName,
                Dies = dies,
                GridZ = grid,
                GridSize = gridResolution,
                WaferRadiusMm = waferRadiusMm,
                Stats = QuickStats.ComputeBoxStats(dieValArray)
            };
        }

        public static double[] DoubleRollingMean(double[] sortedRadii, double[] sortedValues, int windowSize = 5)
        {
            int n = sortedValues.Length;
            if (n == 0) return Array.Empty<double>();
            int w = Math.Max(1, Math.Min(windowSize, n));

            double[] pass1 = RollingMean1D(sortedValues, w);
            double[] pass2 = RollingMean1D(pass1, w);
            return pass2;
        }

        private static double[] RollingMean1D(double[] input, int window)
        {
            int n = input.Length;
            double[] output = new double[n];
            int half = window / 2;
            for (int i = 0; i < n; i++)
            {
                int start = Math.Max(0, i - half);
                int end = Math.Min(n - 1, i + half);
                double sum = 0.0;
                int count = 0;
                for (int j = start; j <= end; j++)
                {
                    if (!double.IsNaN(input[j]) && !double.IsInfinity(input[j]))
                    {
                        sum += input[j];
                        count++;
                    }
                }
                output[i] = count > 0 ? sum / count : double.NaN;
            }
            return output;
        }
    }
}
