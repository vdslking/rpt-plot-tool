using System;
using System.Buffers;
using System.Threading.Tasks;

namespace RptPlotterCs.Core
{
    public struct RegressionResult
    {
        public bool IsValid;
        public int Count;
        public double Slope;
        public double Intercept;
        public double R;
        public double RSquared;
        public double PValue;
    }

    public struct BoxStatsSummary
    {
        public int Count;
        public double Min;
        public double Q1;
        public double Median;
        public double Mean;
        public double Q3;
        public double Max;
        public double Std;
        public double WhiskerLow;
        public double WhiskerHigh;
    }

    public static class QuickStats
    {
        public static BoxStatsSummary ComputeBoxStats(ReadOnlySpan<double> values)
        {
            double[] rented = ArrayPool<double>.Shared.Rent(values.Length);
            try
            {
                int vc = 0;
                double sum = 0.0;
                for (int i = 0; i < values.Length; i++)
                {
                    double v = values[i];
                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                    {
                        rented[vc++] = v;
                        sum += v;
                    }
                }

                if (vc == 0)
                {
                    return new BoxStatsSummary
                    {
                        Count = 0,
                        Min = double.NaN,
                        Q1 = double.NaN,
                        Median = double.NaN,
                        Mean = double.NaN,
                        Q3 = double.NaN,
                        Max = double.NaN,
                        Std = double.NaN,
                        WhiskerLow = double.NaN,
                        WhiskerHigh = double.NaN
                    };
                }

                Span<double> sorted = rented.AsSpan(0, vc);
                sorted.Sort();

                double min = sorted[0];
                double max = sorted[vc - 1];
                double q1 = QuantileSorted(sorted, 0.25);
                double med = QuantileSorted(sorted, 0.50);
                double q3 = QuantileSorted(sorted, 0.75);
                double mean = sum / vc;

                double sq = 0.0;
                for (int i = 0; i < vc; i++)
                {
                    double d = sorted[i] - mean;
                    sq += d * d;
                }
                double std = vc > 1 ? Math.Sqrt(sq / (vc - 1)) : 0.0;

                double iqr = q3 - q1;
                double fenceLo = q1 - 1.5 * iqr;
                double fenceHi = q3 + 1.5 * iqr;
                double wLo = min;
                double wHi = max;
                for (int i = 0; i < vc; i++)
                {
                    if (sorted[i] >= fenceLo) { wLo = sorted[i]; break; }
                }
                for (int i = vc - 1; i >= 0; i--)
                {
                    if (sorted[i] <= fenceHi) { wHi = sorted[i]; break; }
                }

                return new BoxStatsSummary
                {
                    Count = vc,
                    Min = min,
                    Q1 = q1,
                    Median = med,
                    Mean = mean,
                    Q3 = q3,
                    Max = max,
                    Std = std,
                    WhiskerLow = wLo,
                    WhiskerHigh = wHi
                };
            }
            finally
            {
                ArrayPool<double>.Shared.Return(rented);
            }
        }

        public static double MedianInPlace(Span<double> span)
        {
            int n = span.Length;
            if (n == 0) return double.NaN;
            if (n == 1) return span[0];
            if (n == 2) return 0.5 * (span[0] + span[1]);

            int mid = n >> 1;
            double m1 = SelectKthInPlace(span, mid);
            if ((n & 1) == 1) return m1;

            double m2 = span[0];
            for (int i = 1; i < mid; i++)
            {
                if (span[i] > m2) m2 = span[i];
            }
            return 0.5 * (m1 + m2);
        }

        public static double SelectKthInPlace(Span<double> arr, int k)
        {
            int left = 0;
            int right = arr.Length - 1;
            while (left < right)
            {
                int pivotIdx = (left + right) >> 1;
                double pivot = arr[pivotIdx];
                (arr[pivotIdx], arr[right]) = (arr[right], arr[pivotIdx]);
                int store = left;
                for (int i = left; i < right; i++)
                {
                    if (arr[i] < pivot)
                    {
                        (arr[store], arr[i]) = (arr[i], arr[store]);
                        store++;
                    }
                }
                (arr[right], arr[store]) = (arr[store], arr[right]);
                if (k == store) return arr[k];
                if (k < store) right = store - 1;
                else left = store + 1;
            }
            return arr[left];
        }

        public static double QuantileSorted(ReadOnlySpan<double> sorted, double q)
        {
            int n = sorted.Length;
            if (n == 0) return double.NaN;
            if (n == 1) return sorted[0];
            double pos = q * (n - 1);
            int lo = (int)Math.Floor(pos);
            int hi = (int)Math.Ceiling(pos);
            if (lo == hi) return sorted[lo];
            return sorted[lo] + (pos - lo) * (sorted[hi] - sorted[lo]);
        }

        public static bool[] FilterIqr1D(ReadOnlySpan<double> values, bool[]? existingMask, double k = 1.5)
        {
            int n = values.Length;
            bool[] keep = new bool[n];
            if (n == 0) return keep;

            double[] buf = ArrayPool<double>.Shared.Rent(n);
            try
            {
                int vc = 0;
                for (int i = 0; i < n; i++)
                {
                    if (existingMask != null && !existingMask[i]) continue;
                    double v = values[i];
                    if (!double.IsNaN(v) && !double.IsInfinity(v))
                        buf[vc++] = v;
                }

                if (vc == 0) return keep;

                Span<double> sorted = buf.AsSpan(0, vc);
                sorted.Sort();
                double q1 = QuantileSorted(sorted, 0.25);
                double q3 = QuantileSorted(sorted, 0.75);
                double spread = q3 - q1;

                if (spread > 0.0)
                {
                    double lo = q1 - k * spread;
                    double hi = q3 + k * spread;
                    for (int i = 0; i < n; i++)
                    {
                        if (existingMask != null && !existingMask[i]) continue;
                        double v = values[i];
                        if (!double.IsNaN(v) && !double.IsInfinity(v) && v >= lo && v <= hi)
                            keep[i] = true;
                    }
                }
                else
                {
                    // Match Python core_fixes.iqr_filter_df: when IQR == 0, keep all finite values
                    for (int i = 0; i < n; i++)
                    {
                        if (existingMask != null && !existingMask[i]) continue;
                        double v = values[i];
                        if (!double.IsNaN(v) && !double.IsInfinity(v))
                            keep[i] = true;
                    }
                }
                return keep;
            }
            finally
            {
                ArrayPool<double>.Shared.Return(buf);
            }
        }

        public static bool[] FilterIqrSequentialXY(double[] x, double[] y, double k = 1.5)
        {
            int n = Math.Min(x.Length, y.Length);
            bool[] finiteBoth = new bool[n];
            for (int i = 0; i < n; i++)
            {
                finiteBoth[i] = !double.IsNaN(x[i]) && !double.IsInfinity(x[i]) &&
                                !double.IsNaN(y[i]) && !double.IsInfinity(y[i]);
            }
            bool[] afterX = FilterIqr1D(x.AsSpan(0, n), finiteBoth, k);
            return FilterIqr1D(y.AsSpan(0, n), afterX, k);
        }

        public static bool[] FilterIqr2DByGroup(double[] x, double[] y, int[][] groupBuckets, double k = 1.5)
        {
            int n = Math.Min(x.Length, y.Length);
            bool[] keep = new bool[n];
            Array.Fill(keep, true);

            Parallel.For(0, groupBuckets.Length, g =>
            {
                int[] rows = groupBuckets[g];
                if (rows.Length < 4) return;

                double[] bufX = ArrayPool<double>.Shared.Rent(rows.Length);
                double[] bufY = ArrayPool<double>.Shared.Rent(rows.Length);
                try
                {
                    int vx = 0, vy = 0;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        int r = rows[i];
                        double xv = x[r];
                        double yv = y[r];
                        if (!double.IsNaN(xv) && !double.IsInfinity(xv)) bufX[vx++] = xv;
                        if (!double.IsNaN(yv) && !double.IsInfinity(yv)) bufY[vy++] = yv;
                    }

                    double loX = double.NegativeInfinity, hiX = double.PositiveInfinity;
                    double loY = double.NegativeInfinity, hiY = double.PositiveInfinity;

                    if (vx >= 4)
                    {
                        Span<double> sx = bufX.AsSpan(0, vx);
                        sx.Sort();
                        double q1 = QuantileSorted(sx, 0.25);
                        double q3 = QuantileSorted(sx, 0.75);
                        double iqr = q3 - q1;
                        loX = q1 - k * iqr;
                        hiX = q3 + k * iqr;
                    }

                    if (vy >= 4)
                    {
                        Span<double> sy = bufY.AsSpan(0, vy);
                        sy.Sort();
                        double q1 = QuantileSorted(sy, 0.25);
                        double q3 = QuantileSorted(sy, 0.75);
                        double iqr = q3 - q1;
                        loY = q1 - k * iqr;
                        hiY = q3 + k * iqr;
                    }

                    for (int i = 0; i < rows.Length; i++)
                    {
                        int r = rows[i];
                        double xv = x[r];
                        double yv = y[r];
                        if (xv < loX || xv > hiX || yv < loY || yv > hiY)
                        {
                            keep[r] = false;
                        }
                    }
                }
                finally
                {
                    ArrayPool<double>.Shared.Return(bufX);
                    ArrayPool<double>.Shared.Return(bufY);
                }
            });

            return keep;
        }

        public static RegressionResult ComputeLinearRegression(
            ReadOnlySpan<double> rawX,
            ReadOnlySpan<double> rawY,
            bool logX,
            bool logY)
        {
            int len = Math.Min(rawX.Length, rawY.Length);
            int n = 0;
            double sumX = 0.0, sumY = 0.0, sumXX = 0.0, sumYY = 0.0, sumXY = 0.0;

            for (int i = 0; i < len; i++)
            {
                double x = rawX[i];
                double y = rawY[i];
                if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                    continue;

                // Python spec: when LogX or LogY is active, filter out <= 0 points for regression
                if (logX)
                {
                    if (x <= 0.0) continue;
                    x = Math.Log10(x);
                }
                if (logY)
                {
                    if (y <= 0.0) continue;
                    y = Math.Log10(y);
                }

                n++;
                sumX += x;
                sumY += y;
                sumXX += x * x;
                sumYY += y * y;
                sumXY += x * y;
            }

            if (n < 2)
            {
                return new RegressionResult { IsValid = false };
            }

            double sxx = sumXX - (sumX * sumX) / n;
            double syy = sumYY - (sumY * sumY) / n;
            double sxy = sumXY - (sumX * sumY) / n;

            if (Math.Abs(sxx) < 1e-18 || Math.Abs(syy) < 1e-18)
            {
                return new RegressionResult { IsValid = false };
            }

            double slope = sxy / sxx;
            double intercept = (sumY - slope * sumX) / n;
            double r = Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1.0, 1.0);
            double r2 = r * r;

            double pVal = 1.0;
            if (n > 2)
            {
                double df = n - 2;
                double tStat = Math.Abs(r) * Math.Sqrt(df / Math.Max(1e-15, 1.0 - r2));
                // Normal/Student-t tail approximation for two-sided p-value
                double z = tStat * (1.0 - 1.0 / (4.0 * df));
                pVal = 2.0 * (1.0 - NormalCdf(z));
            }

            return new RegressionResult
            {
                IsValid = true,
                Count = n,
                Slope = slope,
                Intercept = intercept,
                R = r,
                RSquared = r2,
                PValue = Math.Max(0.0, pVal)
            };
        }

        public static double NormalCdf(double z)
        {
            // Abramowitz & Stegun 7.1.26 rational approximation
            double sign = z < 0 ? -1.0 : 1.0;
            double x = Math.Abs(z) / Math.Sqrt(2.0);
            double t = 1.0 / (1.0 + 0.3275911 * x);
            double y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
            return 0.5 * (1.0 + sign * y);
        }

        public static double NormalPpf(double p)
        {
            // Acklam's inverse normal CDF approximation
            p = Math.Clamp(p, 1e-9, 1.0 - 1e-9);
            const double a1 = -3.969683028665376e+01;
            const double a2 = 2.209460984245205e+02;
            const double a3 = -2.759285104469687e+02;
            const double a4 = 1.383577518672690e+02;
            const double a5 = -3.066479806614716e+01;
            const double a6 = 2.506628277459239e+00;

            const double b1 = -5.447609879822406e+01;
            const double b2 = 1.615858368580409e+02;
            const double b3 = -1.556989798598866e+02;
            const double b4 = 6.680131188771972e+01;
            const double b5 = -1.328068155288572e+01;

            const double c1 = -7.784894002430293e-03;
            const double c2 = -3.223964580411365e-01;
            const double c3 = -2.400758277161838e+00;
            const double c4 = -2.549732539343734e+00;
            const double c5 = 4.374664141464968e+00;
            const double c6 = 2.938163982698783e+00;

            const double d1 = 7.784695709041462e-03;
            const double d2 = 3.224671290700398e-01;
            const double d3 = 2.445134137142996e+00;
            const double d4 = 3.754408661907416e+00;

            const double pLow = 0.02425;
            const double pHigh = 1.0 - pLow;

            if (p < pLow)
            {
                double q = Math.Sqrt(-2.0 * Math.Log(p));
                return (((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6) /
                       ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
            }
            if (p <= pHigh)
            {
                double q = p - 0.5;
                double r = q * q;
                return (((((a1 * r + a2) * r + a3) * r + a4) * r + a5) * r + a6) * q /
                       (((((b1 * r + b2) * r + b3) * r + b4) * r + b5) * r + 1.0);
            }
            else
            {
                double q = Math.Sqrt(-2.0 * Math.Log(1.0 - p));
                return -(((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6) /
                        ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
            }
        }
    }
}
