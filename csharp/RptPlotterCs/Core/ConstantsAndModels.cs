using System;
using System.Collections.Generic;
using System.Globalization;

namespace RptPlotterCs.Core
{
    public static class RptConstants
    {
        public static readonly string[] DefaultColors = new string[]
        {
            "#b8b6b6", "#1c32d6", "#2ca02c", "#eb6f02", "#d62728",
            "#9467bd", "#8c564b", "#e377c2", "#bcbd22", "#17becf",
            "#393b79", "#637939", "#8c6d31", "#843c39", "#7b4173",
            "#3182bd", "#31a354", "#e6550d", "#756bb1", "#636363",
            "#9ecae1", "#a1d99b", "#fdae6b", "#fdd0a2", "#cbc9e2"
        };

        public static readonly IReadOnlyDictionary<int, (int Rows, int Cols)> LayoutGridMap =
            new Dictionary<int, (int Rows, int Cols)>
            {
                [1] = (2, 3),
                [2] = (2, 2),
                [3] = (1, 2),
                [4] = (2, 4),
                [5] = (1, 4),
                [6] = (3, 3)
            };

        private static readonly string[] CoordRawEntries = new string[]
        {
            "N800 -3 4", "N801 -2 4", "N802 -1 4", "N803 0 4", "N804 1 4", "N805 2 4", "N806 3 4",
            "N807 -4 3", "N808 -3 3", "1 -2 3", "2 -1 3", "3 0 3", "4 1 3", "5 2 3", "N809 3 3", "N810 4 3",
            "N811 -5 2", "N812 -4 2", "6 -3 2", "7 -2 2", "8 -1 2", "9 0 2", "10 1 2", "11 2 2", "12 3 2", "N813 4 2", "N814 5 2",
            "N815 -6 1", "N816 -5 1", "13 -4 1", "14 -3 1", "15 -2 1", "16 -1 1", "17 0 1", "18 1 1", "19 2 1", "20 3 1", "21 4 1", "N817 5 1", "N818 6 1",
            "N819 -6 0", "22 -5 0", "23 -4 0", "24 -3 0", "25 -2 0", "26 -1 0", "27 0 0", "28 1 0", "29 2 0", "30 3 0", "31 4 0", "32 5 0", "N820 6 0",
            "N821 -6 -1", "33 -5 -1", "34 -4 -1", "35 -3 -1", "36 -2 -1", "37 -1 -1", "38 0 -1", "39 1 -1", "40 2 -1", "41 3 -1", "42 4 -1", "43 5 -1", "N822 6 -1",
            "N823 -6 -2", "N824 -5 -2", "44 -4 -2", "45 -3 -2", "46 -2 -2", "47 -1 -2", "48 0 -2", "49 1 -2", "50 2 -2", "51 3 -2", "52 4 -2", "N825 5 -2", "N826 6 -2",
            "N827 -5 -3", "N828 -4 -3", "53 -3 -3", "54 -2 -3", "55 -1 -3", "56 0 -3", "57 1 -3", "58 2 -3", "59 3 -3", "N829 4 -3", "N830 5 -3",
            "N831 -4 -4", "N832 -3 -4", "60 -2 -4", "61 -1 -4", "62 0 -4", "63 1 -4", "64 2 -4", "N833 3 -4", "N834 4 -4",
            "N835 -3 -5", "N836 -2 -5", "N837 -1 -5", "N838 0 -5", "N839 1 -5", "N840 2 -5", "N841 3 -5"
        };

        // Direct SHOT_X, SHOT_Y (-6..6, -5..4)
        public static readonly Dictionary<(int x, int y), string> ShotToSite = new Dictionary<(int x, int y), string>();
        public static readonly Dictionary<string, (int x, int y)> SiteToShot = new Dictionary<string, (int x, int y)>(StringComparer.OrdinalIgnoreCase);

        // Shifted positive coordinates (for legacy compatibility)
        public static readonly Dictionary<(int x, int y), string> CoordToSite = new Dictionary<(int x, int y), string>();
        public static readonly Dictionary<string, (int x, int y)> SiteToCoord = new Dictionary<string, (int x, int y)>(StringComparer.OrdinalIgnoreCase);

        static RptConstants()
        {
            foreach (string entry in CoordRawEntries)
            {
                string[] parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 &&
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sx) &&
                    int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sy))
                {
                    string site = parts[0].Trim();
                    ShotToSite[(sx, sy)] = site;
                    SiteToShot[site] = (sx, sy);

                    int gx = sx + 5;
                    int gy = sy + 5;
                    CoordToSite[(gx, gy)] = site;
                    SiteToCoord[site] = (gx, gy);
                }
            }
        }

        public static List<double> ParseCommaFloatsKeepNaN(string? text)
        {
            var list = new List<double>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            string cleaned = text.Trim();
            foreach (string part in cleaned.Split(','))
            {
                string p = part.Trim();
                if (double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    list.Add(v);
                else
                    list.Add(double.NaN);
            }
            return list;
        }
    }

    public sealed class PlotSettingRow
    {
        public string Category { get; set; } = "Default";
        public string Title { get; set; } = "";
        public string XPlot { get; set; } = "";
        public string YPlot { get; set; } = "";
        public string XTitle { get; set; } = "";
        public string YTitle { get; set; } = "";
        public double XFactor { get; set; } = 1.0;
        public double YFactor { get; set; } = 1.0;
        public string XLim { get; set; } = "";
        public string YLim { get; set; } = "";
        public bool LogX { get; set; }
        public bool LogY { get; set; }
        public bool Box { get; set; }
        public bool Reg { get; set; }
        public double Target { get; set; } = double.NaN;
        public double USL { get; set; } = double.NaN;
        public double LSL { get; set; } = double.NaN;
        public string TargetXRaw { get; set; } = "";
        public string TargetYRaw { get; set; } = "";
        public bool DoCorner { get; set; }
        public string CornerXRaw { get; set; } = "";
        public string CornerYRaw { get; set; } = "";
        public int LayoutType { get; set; } = 3;
        public bool IsBlankRow { get; set; }
    }

    public sealed class SpecEntry
    {
        public string Title { get; set; } = "";
        public string Device { get; set; } = "";
        public double Fac { get; set; } = 1.0;
        public string Unit { get; set; } = "";
        public double Target { get; set; } = double.NaN;
        public double USL { get; set; } = double.NaN;
        public double LSL { get; set; } = double.NaN;
        public string CornerX { get; set; } = "";
        public string CornerY { get; set; } = "";
        public string CornerName { get; set; } = "";
    }

    public sealed class PlotState
    {
        public string Category { get; set; } = "Default";
        public string Title { get; set; } = "01 Linear";
        public string PlotType { get; set; } = "scatter"; // "scatter" or "box"
        public string BoxParam { get; set; } = "A";
        public string XExpr { get; set; } = "X";
        public string YExpr { get; set; } = "Y";
        public string XTitle { get; set; } = "X";
        public string YTitle { get; set; } = "Y";
        public double XFactor { get; set; } = 1.0;
        public double YFactor { get; set; } = 1.0;
        public double XMin { get; set; } = double.NaN;
        public double XMax { get; set; } = double.NaN;
        public double YMin { get; set; } = double.NaN;
        public double YMax { get; set; } = double.NaN;
        public bool LogX { get; set; }
        public bool LogY { get; set; }
        public bool ShowBox { get; set; }
        public bool FilterIqr { get; set; } = true;
        public double IqrK { get; set; } = 5.0;
        public double ScatterSize { get; set; } = 60.0;
        public bool ShowMarkerEdge { get; set; } = true;
        public bool ShowFliers { get; set; } = true;
        public bool ShowRegression { get; set; } = false;
        public bool HideFormula { get; set; }
        public bool UseWaferMedian { get; set; }
        public bool RadiusGroupEnabled { get; set; }
        public double RadiusThresholdMm { get; set; } = 100.0;
        public double LegendItemWidthPx { get; set; } = 110.0;
        public double LegendBboxY { get; set; } = 1.15;
        public int LegendFontSize { get; set; } = 10;
        public int TitleFontSize { get; set; } = 22;
        public int LabelFontSize { get; set; } = 16;
        public int TickFontSize { get; set; } = 12;
        public double Target { get; set; } = double.NaN;
        public double USL { get; set; } = double.NaN;
        public double LSL { get; set; } = double.NaN;
        public string TargetXRaw { get; set; } = "";
        public string TargetYRaw { get; set; } = "";
        public string TargetColorHex { get; set; } = "#00FF00"; // lime
        public bool DoCorner { get; set; }
        public string CornerX { get; set; } = "";
        public string CornerY { get; set; } = "";
        public string CornerName { get; set; } = "";
        public string[] CornerBoxColors { get; set; } = new[] { "#FF0000", "#808080", "#808080" };
        public double[] CornerBoxWidths { get; set; } = new[] { 2.0, 2.0, 2.0 };
        public Dictionary<string, string> GroupPaletteHex { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<string> ColorList { get; set; } = new List<string>(RptConstants.DefaultColors);

        // Last plotted filtered DataFrame (matching Python PlotState.df_merged for right-click sub-charts)
        public ColumnarDataFrame? LastPlottedDf { get; set; }
        public string LastXSrcName { get; set; } = "";
        public string LastYSrcName { get; set; } = "";

        public string GetGroupColorHex(string groupName, int groupIndex)
        {
            if (GroupPaletteHex.TryGetValue(groupName, out string? hex) && !string.IsNullOrEmpty(hex))
                return hex;
            if (ColorList.Count > 0)
                return ColorList[Math.Abs(groupIndex) % ColorList.Count];
            return RptConstants.DefaultColors[Math.Abs(groupIndex) % RptConstants.DefaultColors.Length];
        }
    }
}
