using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RptPlotterCs.Core;

namespace RptPlotterCs.Parsers
{
    public static class WatFileParsers
    {
        private static readonly HashSet<string> KnownStringMetaColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GroupName", "Lot", "corr_lot", "lot_wafer", "Wafer", "Site", "SITE_NAME", "Product", "Filename", "Date", "Category"
        };

        public static ColumnarDataFrame LoadDataFile(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".rpt")
                return LoadRptFile(filePath);
            if (ext == ".long")
                return LoadLongFile(filePath);
            if (ext == ".ad5")
                return LoadAd5File(filePath);
            if (ext == ".parquet")
                return LoadBinaryColumnarOrCsv(filePath);
            return LoadCsvFile(filePath);
        }

        public static ColumnarDataFrame LoadMultipleFiles(IEnumerable<string> filePaths)
        {
            List<ColumnarDataFrame> frames = new List<ColumnarDataFrame>();
            foreach (string path in filePaths)
            {
                if (!File.Exists(path)) continue;
                ColumnarDataFrame df = LoadDataFile(path);
                if (df.RowCount > 0)
                {
                    frames.Add(df);
                }
            }
            if (frames.Count == 0) return new ColumnarDataFrame(0);
            if (frames.Count == 1) return frames[0];
            return ColumnarDataFrame.Concat(frames);
        }

        public static ColumnarDataFrame LoadCsvFile(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string? headerLine = sr.ReadLine();
            if (string.IsNullOrWhiteSpace(headerLine))
                return new ColumnarDataFrame(0);

            List<string> headers = ParseCsvRow(headerLine);
            int colCount = headers.Count;
            List<string[]> rows = new List<string[]>(4096);

            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                List<string> tokens = ParseCsvRow(line);
                string[] rowArr = new string[colCount];
                int lim = Math.Min(colCount, tokens.Count);
                for (int i = 0; i < lim; i++) rowArr[i] = tokens[i];
                for (int i = lim; i < colCount; i++) rowArr[i] = "";
                rows.Add(rowArr);
            }

            int rowCount = rows.Count;
            ColumnarDataFrame df = new ColumnarDataFrame(rowCount);
            string defaultGroup = Path.GetFileNameWithoutExtension(filePath);

            for (int c = 0; c < colCount; c++)
            {
                string colName = headers[c].Trim();
                if (string.IsNullOrEmpty(colName)) colName = $"Col_{c}";

                if (KnownStringMetaColumns.Contains(colName))
                {
                    string[] sCol = new string[rowCount];
                    for (int r = 0; r < rowCount; r++) sCol[r] = rows[r][c].Trim();
                    df.SetStringColumn(CanonicalMetaName(colName), sCol);
                    continue;
                }

                double[] dCol = new double[rowCount];
                int numValid = 0;
                int nonEmpty = 0;
                for (int r = 0; r < rowCount; r++)
                {
                    string cell = rows[r][c].Trim();
                    if (string.IsNullOrEmpty(cell) ||
                        string.Equals(cell, "NaN", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cell, "null", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cell, "N/A", StringComparison.OrdinalIgnoreCase))
                    {
                        dCol[r] = double.NaN;
                    }
                    else
                    {
                        nonEmpty++;
                        if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        {
                            dCol[r] = v;
                            numValid++;
                        }
                        else
                        {
                            dCol[r] = double.NaN;
                        }
                    }
                }

                if (numValid > 0 || nonEmpty == 0)
                {
                    df.SetDoubleColumn(colName, dCol);
                }
                else
                {
                    string[] sCol = new string[rowCount];
                    for (int r = 0; r < rowCount; r++) sCol[r] = rows[r][c].Trim();
                    df.SetStringColumn(colName, sCol);
                }
            }

            df.EnsureMetadataColumns(defaultGroup, Path.GetFileName(filePath));
            df.EnsureDefaultMapCoordinates();
            return df;
        }

        public static ColumnarDataFrame LoadRptFile(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string[] allLines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            int tableStartIdx = -1;
            for (int i = 0; i < Math.Min(allLines.Length, 100); i++)
            {
                string l = allLines[i].Trim();
                if (l.StartsWith("Lot", StringComparison.OrdinalIgnoreCase) ||
                    l.StartsWith("Wafer", StringComparison.OrdinalIgnoreCase) ||
                    (l.Contains("Site", StringComparison.OrdinalIgnoreCase) && (l.Contains(",") || l.Contains("\t"))))
                {
                    tableStartIdx = i;
                    break;
                }
            }

            if (tableStartIdx >= 0 && allLines[tableStartIdx].Contains(","))
            {
                return LoadCsvFile(filePath);
            }

            List<string> paramNames = new List<string>();
            List<Dictionary<string, double>> rowValues = new List<Dictionary<string, double>>();
            List<(string lot, string wafer, string site)> rowMeta = new List<(string, string, string)>();

            string currentLot = Path.GetFileNameWithoutExtension(filePath);
            string currentWafer = "1";
            string[]? activeHeaders = null;

            for (int i = 0; i < allLines.Length; i++)
            {
                string line = allLines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("---"))
                    continue;

                if (line.StartsWith("LOT", StringComparison.OrdinalIgnoreCase) && line.Contains(":"))
                {
                    int idx = line.IndexOf(':');
                    currentLot = line.Substring(idx + 1).Trim().Split(' ', '\t', ',')[0];
                    continue;
                }
                if (line.StartsWith("WAFER", StringComparison.OrdinalIgnoreCase) && line.Contains(":"))
                {
                    int idx = line.IndexOf(':');
                    currentWafer = line.Substring(idx + 1).Trim().Split(' ', '\t', ',')[0];
                    continue;
                }

                string[] parts = line.Split(new[] { '\t', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                if (string.Equals(parts[0], "Site", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parts[0], "Wafer", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parts[0], "Lot", StringComparison.OrdinalIgnoreCase))
                {
                    activeHeaders = parts;
                    for (int p = 1; p < parts.Length; p++)
                    {
                        string h = parts[p];
                        if (!KnownStringMetaColumns.Contains(h) && !paramNames.Contains(h))
                            paramNames.Add(h);
                    }
                    continue;
                }

                if (activeHeaders != null && parts.Length >= 2)
                {
                    string lot = currentLot;
                    string wafer = currentWafer;
                    string site = "1";
                    var dict = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                    int limit = Math.Min(activeHeaders.Length, parts.Length);
                    for (int c = 0; c < limit; c++)
                    {
                        string h = activeHeaders[c];
                        string valStr = parts[c];
                        if (string.Equals(h, "Lot", StringComparison.OrdinalIgnoreCase)) lot = valStr;
                        else if (string.Equals(h, "Wafer", StringComparison.OrdinalIgnoreCase)) wafer = valStr;
                        else if (string.Equals(h, "Site", StringComparison.OrdinalIgnoreCase)) site = valStr;
                        else if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                        {
                            dict[h] = dv;
                        }
                    }

                    if (dict.Count > 0)
                    {
                        rowMeta.Add((lot, wafer, site));
                        rowValues.Add(dict);
                    }
                }
            }

            return BuildDataFrameFromParsedRecords(filePath, paramNames, rowMeta, rowValues);
        }

        public static ColumnarDataFrame LoadLongFile(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            List<string> paramNames = new List<string>();
            HashSet<string> paramSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keyToIndex = new Dictionary<(string lot, string wafer, string site), int>();
            List<(string lot, string wafer, string site)> rowMeta = new List<(string, string, string)>();
            List<Dictionary<string, double>> rowValues = new List<Dictionary<string, double>>();

            string defaultLot = Path.GetFileNameWithoutExtension(filePath);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                string[] parts = line.Contains(",")
                    ? line.Split(',')
                    : line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 3) continue;
                if (string.Equals(parts[0].Trim(), "Lot", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parts[0].Trim(), "Param", StringComparison.OrdinalIgnoreCase))
                    continue;

                string lot = defaultLot;
                string wafer = "1";
                string site = "1";
                string param;
                string valStr;

                if (parts.Length >= 5)
                {
                    lot = parts[0].Trim();
                    wafer = parts[1].Trim();
                    site = parts[2].Trim();
                    param = parts[3].Trim();
                    valStr = parts[4].Trim();
                }
                else if (parts.Length == 4)
                {
                    wafer = parts[0].Trim();
                    site = parts[1].Trim();
                    param = parts[2].Trim();
                    valStr = parts[3].Trim();
                }
                else
                {
                    site = parts[0].Trim();
                    param = parts[1].Trim();
                    valStr = parts[2].Trim();
                }

                if (!double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                    continue;

                if (paramSet.Add(param)) paramNames.Add(param);

                var key = (lot, wafer, site);
                if (!keyToIndex.TryGetValue(key, out int rIdx))
                {
                    rIdx = rowMeta.Count;
                    keyToIndex[key] = rIdx;
                    rowMeta.Add(key);
                    rowValues.Add(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
                }
                rowValues[rIdx][param] = dv;
            }

            return BuildDataFrameFromParsedRecords(filePath, paramNames, rowMeta, rowValues);
        }

        public static ColumnarDataFrame LoadAd5File(string filePath)
        {
            ColumnarDataFrame df = LoadRptFile(filePath);
            if (df.RowCount == 0)
                df = LoadLongFile(filePath);
            if (df.RowCount == 0)
                df = LoadCsvFile(filePath);
            return df;
        }

        public static ColumnarDataFrame LoadBinaryColumnarOrCsv(string filePath)
        {
            using FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] magic = new byte[4];
            if (fs.Read(magic, 0, 4) == 4 && magic[0] == (byte)'R' && magic[1] == (byte)'P' && magic[2] == (byte)'T' && magic[3] == (byte)'B')
            {
                using BinaryReader br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
                int rowCount = br.ReadInt32();
                int sColCount = br.ReadInt32();
                int dColCount = br.ReadInt32();
                ColumnarDataFrame df = new ColumnarDataFrame(rowCount);
                for (int sc = 0; sc < sColCount; sc++)
                {
                    string name = br.ReadString();
                    string[] arr = new string[rowCount];
                    for (int r = 0; r < rowCount; r++) arr[r] = br.ReadString();
                    df.SetStringColumn(name, arr);
                }
                for (int dc = 0; dc < dColCount; dc++)
                {
                    string name = br.ReadString();
                    double[] arr = new double[rowCount];
                    for (int r = 0; r < rowCount; r++) arr[r] = br.ReadDouble();
                    df.SetDoubleColumn(name, arr);
                }
                df.EnsureMetadataColumns(Path.GetFileNameWithoutExtension(filePath), Path.GetFileName(filePath));
                df.EnsureDefaultMapCoordinates();
                return df;
            }
            fs.Close();
            return LoadCsvFile(filePath);
        }

        public static void ExportDataFrame(ColumnarDataFrame df, string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".parquet")
            {
                using FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
                using BinaryWriter bw = new BinaryWriter(fs, Encoding.UTF8);
                bw.Write(new byte[] { (byte)'R', (byte)'P', (byte)'T', (byte)'B' });
                bw.Write(df.RowCount);
                var sNames = new List<string>(df.StringColumnNames);
                var dNames = new List<string>(df.DoubleColumnNames);
                bw.Write(sNames.Count);
                bw.Write(dNames.Count);
                foreach (string sName in sNames)
                {
                    bw.Write(sName);
                    string[] col = df.GetStringColumn(sName);
                    for (int r = 0; r < df.RowCount; r++) bw.Write(col[r] ?? "");
                }
                foreach (string dName in dNames)
                {
                    bw.Write(dName);
                    double[] col = df.GetDoubleColumn(dName);
                    for (int r = 0; r < df.RowCount; r++) bw.Write(col[r]);
                }
                return;
            }

            if (ext == ".long")
            {
                using StreamWriter sw = new StreamWriter(filePath, false, new UTF8Encoding(true));
                sw.WriteLine("Lot,Wafer,Site,Parameter,Value");
                string[] lots = df.GetStringColumn("Lot");
                string[] wafers = df.GetStringColumn("Wafer");
                string[] sites = df.GetStringColumn("Site");
                foreach (string dName in df.DoubleColumnNames)
                {
                    if (dName == "x_coord" || dName == "y_coord" || dName == "Radius (mm)") continue;
                    double[] vals = df.GetDoubleColumn(dName);
                    for (int r = 0; r < df.RowCount; r++)
                    {
                        double v = vals[r];
                        if (double.IsNaN(v)) continue;
                        sw.WriteLine($"{EscapeCsv(lots[r])},{EscapeCsv(wafers[r])},{EscapeCsv(sites[r])},{EscapeCsv(dName)},{v.ToString("G7", CultureInfo.InvariantCulture)}");
                    }
                }
                return;
            }

            char sep = (ext == ".rpt") ? '\t' : ',';
            using StreamWriter writer = new StreamWriter(filePath, false, new UTF8Encoding(true));
            List<string> allCols = new List<string>();
            List<bool> isStringCol = new List<bool>();

            string[] priorityMeta = { "GroupName", "corr_lot", "Lot", "Wafer", "Site", "SHOT_X", "SHOT_Y", "X_step", "Y_step", "offset_X", "offset_Y", "Radius (mm)" };
            foreach (string pm in priorityMeta)
            {
                if (df.HasStringColumn(pm))
                {
                    allCols.Add(pm);
                    isStringCol.Add(true);
                }
                else if (df.HasDoubleColumn(pm))
                {
                    allCols.Add(pm);
                    isStringCol.Add(false);
                }
            }

            foreach (string sName in df.StringColumnNames)
            {
                if (!allCols.Contains(sName))
                {
                    allCols.Add(sName);
                    isStringCol.Add(true);
                }
            }
            foreach (string dName in df.DoubleColumnNames)
            {
                if (!allCols.Contains(dName))
                {
                    allCols.Add(dName);
                    isStringCol.Add(false);
                }
            }

            writer.WriteLine(string.Join(sep, allCols));
            StringBuilder sb = new StringBuilder(512);
            for (int r = 0; r < df.RowCount; r++)
            {
                sb.Clear();
                for (int c = 0; c < allCols.Count; c++)
                {
                    if (c > 0) sb.Append(sep);
                    string colName = allCols[c];
                    if (isStringCol[c])
                    {
                        string val = df.GetStringColumn(colName)[r] ?? "";
                        sb.Append(sep == ',' ? EscapeCsv(val) : val);
                    }
                    else
                    {
                        double dv = df.GetDoubleColumn(colName)[r];
                        if (!double.IsNaN(dv) && !double.IsInfinity(dv))
                        {
                            sb.Append(dv.ToString("G7", CultureInfo.InvariantCulture));
                        }
                    }
                }
                writer.WriteLine(sb.ToString());
            }
        }

        public static List<PlotSettingRow> LoadSettingsCsv(string filePath)
        {
            var result = new List<PlotSettingRow>();
            if (!File.Exists(filePath)) return result;

            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string? headerLine = sr.ReadLine();
            if (string.IsNullOrWhiteSpace(headerLine)) return result;

            List<string> headers = ParseCsvRow(headerLine);
            var hMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Count; i++)
            {
                string key = headers[i].Trim();
                if (!hMap.ContainsKey(key)) hMap[key] = i;
            }

            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                List<string> row = ParseCsvRow(line);

                string GetVal(params string[] names)
                {
                    foreach (string n in names)
                    {
                        if (hMap.TryGetValue(n, out int idx) && idx < row.Count)
                            return row[idx].Trim();
                    }
                    return "";
                }

                string title = GetVal("title", "Title", "PlotTitle", "Item");
                string xExpr = GetVal("x_col", "x_plot", "X", "x_expr", "X_Plot");
                string yExpr = GetVal("y_col", "y_plot", "Y", "y_expr", "Y_Plot");
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(xExpr) && string.IsNullOrEmpty(yExpr))
                    continue;

                string targetXRaw = GetVal("Target_X", "target_x");
                string targetYRaw = GetVal("Target_Y", "target_y");
                double lsl = ParseDoubleOrDefault(GetVal("LSL", "lsl", "SpecLow"), double.NaN);
                double target = ParseDoubleOrDefault(GetVal("Target", "target"), double.NaN);
                double usl = ParseDoubleOrDefault(GetVal("USL", "usl", "SpecHigh"), double.NaN);

                // If Target_X or Target_Y has LSL,Target,USL (like Python plot_settings.csv)
                if (double.IsNaN(target) && !string.IsNullOrEmpty(targetXRaw))
                {
                    var txList = RptConstants.ParseCommaFloatsKeepNaN(targetXRaw);
                    if (txList.Count >= 3)
                    {
                        if (double.IsNaN(lsl)) lsl = txList[0];
                        if (double.IsNaN(target)) target = txList[1];
                        if (double.IsNaN(usl)) usl = txList[2];
                    }
                    else if (txList.Count >= 2 && !double.IsNaN(txList[1]))
                    {
                        target = txList[1];
                    }
                }

                var item = new PlotSettingRow
                {
                    Category = GetVal("Category", "category", "Group", "Type"),
                    Title = string.IsNullOrEmpty(title) ? $"{yExpr} vs {xExpr}" : title,
                    XPlot = xExpr,
                    YPlot = yExpr,
                    XTitle = GetVal("xlabel", "x_title", "XTitle", "x_label"),
                    YTitle = GetVal("ylabel", "y_title", "YTitle", "y_label"),
                    XFactor = ParseDoubleOrDefault(GetVal("x-factor", "x_factor", "XFactor"), 1.0),
                    YFactor = ParseDoubleOrDefault(GetVal("y-factor", "y_factor", "YFactor"), 1.0),
                    XLim = GetVal("xlim", "XLim", "x_lim"),
                    YLim = GetVal("ylim", "YLim", "y_lim"),
                    LogX = ParseBool(GetVal("log_x", "LogX")),
                    LogY = ParseBool(GetVal("log_y", "LogY")),
                    Box = ParseBool(GetVal("box", "Box", "Boxplot")),
                    Reg = ParseBool(GetVal("reg", "Reg", "Regression")),
                    Target = target,
                    USL = usl,
                    LSL = lsl,
                    TargetXRaw = targetXRaw,
                    TargetYRaw = targetYRaw,
                    DoCorner = ParseBool(GetVal("Corner", "corner", "do_corner")),
                    CornerXRaw = GetVal("Corner_X", "corner_x"),
                    CornerYRaw = GetVal("Corner_Y", "corner_y"),
                    LayoutType = (int)ParseDoubleOrDefault(GetVal("layout_type", "LayoutType"), 3.0)
                };

                if (string.IsNullOrEmpty(item.Category))
                    item.Category = "Default";

                result.Add(item);
            }

            return result;
        }

        public static Dictionary<string, SpecEntry> LoadSpecCsv(string filePath)
        {
            var dict = new Dictionary<string, SpecEntry>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(filePath)) return dict;

            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string? headerLine = sr.ReadLine();
            if (string.IsNullOrWhiteSpace(headerLine)) return dict;

            List<string> headers = ParseCsvRow(headerLine);
            var hMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < headers.Count; i++)
            {
                string k = headers[i].Trim();
                if (!hMap.ContainsKey(k)) hMap[k] = i;
            }

            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                List<string> row = ParseCsvRow(line);

                string GetVal(params string[] names)
                {
                    foreach (string n in names)
                    {
                        if (hMap.TryGetValue(n, out int idx) && idx < row.Count)
                            return row[idx].Trim();
                    }
                    return "";
                }

                string itemKey = GetVal("Item", "title", "Title", "Parameter", "Name");
                string deviceKey = GetVal("Device", "device");
                string primaryKey = !string.IsNullOrEmpty(itemKey) ? itemKey : deviceKey;
                if (string.IsNullOrEmpty(primaryKey)) continue;

                var spec = new SpecEntry
                {
                    Title = primaryKey,
                    Device = deviceKey,
                    Fac = ParseDoubleOrDefault(GetVal("FAC", "fac", "Factor"), 1.0),
                    Unit = GetVal("Unit", "unit"),
                    Target = ParseDoubleOrDefault(GetVal("TARGET", "Target", "target", "Typ"), double.NaN),
                    USL = ParseDoubleOrDefault(GetVal("SPEC Hi", "USL", "usl", "Upper", "Max"), double.NaN),
                    LSL = ParseDoubleOrDefault(GetVal("SPEC Lo", "LSL", "lsl", "Lower", "Min"), double.NaN),
                    CornerX = GetVal("corner_x", "CornerX", "PolygonX"),
                    CornerY = GetVal("corner_y", "CornerY", "PolygonY"),
                    CornerName = GetVal("corner_name", "CornerName")
                };
                dict[primaryKey] = spec;
                if (!string.IsNullOrEmpty(deviceKey) && !dict.ContainsKey(deviceKey))
                {
                    dict[deviceKey] = spec;
                }
            }

            return dict;
        }

        private static ColumnarDataFrame BuildDataFrameFromParsedRecords(
            string filePath,
            List<string> paramNames,
            List<(string lot, string wafer, string site)> rowMeta,
            List<Dictionary<string, double>> rowValues)
        {
            int n = rowMeta.Count;
            ColumnarDataFrame df = new ColumnarDataFrame(n);
            string[] lots = new string[n];
            string[] wafers = new string[n];
            string[] sites = new string[n];
            for (int i = 0; i < n; i++)
            {
                lots[i] = rowMeta[i].lot;
                wafers[i] = rowMeta[i].wafer;
                sites[i] = rowMeta[i].site;
            }
            df.SetStringColumn("Lot", lots);
            df.SetStringColumn("Wafer", wafers);
            df.SetStringColumn("Site", sites);

            foreach (string p in paramNames)
            {
                double[] col = new double[n];
                for (int i = 0; i < n; i++)
                {
                    col[i] = rowValues[i].TryGetValue(p, out double v) ? v : double.NaN;
                }
                df.SetDoubleColumn(p, col);
            }

            df.EnsureMetadataColumns(Path.GetFileNameWithoutExtension(filePath), Path.GetFileName(filePath));
            df.EnsureDefaultMapCoordinates();
            return df;
        }

        private static string CanonicalMetaName(string input)
        {
            if (string.Equals(input, "groupname", StringComparison.OrdinalIgnoreCase)) return "GroupName";
            if (string.Equals(input, "lot", StringComparison.OrdinalIgnoreCase)) return "Lot";
            if (string.Equals(input, "corr_lot", StringComparison.OrdinalIgnoreCase)) return "corr_lot";
            if (string.Equals(input, "lot_wafer", StringComparison.OrdinalIgnoreCase)) return "lot_wafer";
            if (string.Equals(input, "wafer", StringComparison.OrdinalIgnoreCase)) return "Wafer";
            if (string.Equals(input, "site", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(input, "site_name", StringComparison.OrdinalIgnoreCase)) return "Site";
            return input;
        }

        private static double ParseDoubleOrDefault(string s, double defVal)
        {
            if (string.IsNullOrWhiteSpace(s)) return defVal;
            if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;
            return defVal;
        }

        private static bool ParseBool(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            string t = s.Trim().ToLowerInvariant();
            return t == "1" || t == "true" || t == "yes" || t == "y" || t == "on";
        }

        private static string EscapeCsv(string val)
        {
            if (string.IsNullOrEmpty(val)) return "";
            if (val.Contains(",") || val.Contains("\"") || val.Contains("\n"))
                return "\"" + val.Replace("\"", "\"\"") + "\"";
            return val;
        }

        public static List<string> ParseCsvRow(string line)
        {
            List<string> result = new List<string>(32);
            StringBuilder cur = new StringBuilder(64);
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            cur.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
                else
                {
                    if (c == '"')
                    {
                        inQuotes = true;
                    }
                    else if (c == ',')
                    {
                        result.Add(cur.ToString());
                        cur.Clear();
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }
            result.Add(cur.ToString());
            return result;
        }

        public static StreamReader OpenReaderWithFallbackEncoding(string filePath)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            byte[] bytes = File.ReadAllBytes(filePath);
            try
            {
                UTF8Encoding utf8Throw = new UTF8Encoding(false, true);
                string text = utf8Throw.GetString(bytes);
                return new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text)), Encoding.UTF8);
            }
            catch
            {
                Encoding big5 = Encoding.GetEncoding(950);
                string text = big5.GetString(bytes);
                return new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(text)), Encoding.UTF8);
            }
        }
    }
}
