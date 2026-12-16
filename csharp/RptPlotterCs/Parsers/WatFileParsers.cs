using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Parquet;
using Parquet.Data;
using Parquet.Schema;
using RptPlotterCs.Core;

namespace RptPlotterCs.Parsers
{
    public static class WatFileParsers
    {
        private static readonly HashSet<string> KnownStringMetaColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GroupName", "Lot", "corr_lot", "lot_wafer", "Wafer", "Site", "SITE_NAME", "Product", "Filename", "Date", "Category"
        };

        private static readonly Regex MachineAxisRegex = new Regex(
            @"(?:^|_)([A-Z]{3}\d)([XY])(?:_|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex LongSiteHeaderRegex = new Regex(
            @"<([^->]+)-\d+>\(([-]?\d+),([-]?\d+)\)",
            RegexOptions.Compiled);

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
                return LoadParquetOrBinary(filePath);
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

        /// <summary>
        /// Parses company RPT format (LOT= ..., *** WAFER &lt;num&gt;\t&lt;site1&gt;...) matching Python parsers.parse_rpt_files(),
        /// with graceful fallback to generic tab/space/CSV tables.
        /// </summary>
        public static ColumnarDataFrame LoadRptFile(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string[] allLines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            // 1. Check for standard company RPT format: lines containing "*** WAFER"
            bool hasStarWafer = false;
            for (int i = 0; i < allLines.Length; i++)
            {
                if (allLines[i].TrimStart().StartsWith("*** WAFER", StringComparison.OrdinalIgnoreCase))
                {
                    hasStarWafer = true;
                    break;
                }
            }

            if (hasStarWafer)
            {
                List<string> paramNames = new List<string>();
                HashSet<string> paramSet = new HashSet<string>(StringComparer.Ordinal);
                List<(string lot, string wafer, string site)> rowMeta = new List<(string, string, string)>();
                List<Dictionary<string, double>> rowValues = new List<Dictionary<string, double>>();

                string lot = Path.GetFileNameWithoutExtension(filePath);
                int i = 0;
                while (i < allLines.Length)
                {
                    string line = allLines[i];
                    if (line.Contains("LOT=", StringComparison.OrdinalIgnoreCase))
                    {
                        Match lm = Regex.Match(line, @"LOT=\s*(\S+)", RegexOptions.IgnoreCase);
                        if (lm.Success) lot = lm.Groups[1].Value.Trim();
                    }

                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("*** WAFER", StringComparison.OrdinalIgnoreCase))
                    {
                        Match wm = Regex.Match(trimmed, @"WAFER\s+(\d+)", RegexOptions.IgnoreCase);
                        string wafer = wm.Success ? wm.Groups[1].Value.Trim() : "1";

                        string[] parts = trimmed.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                        List<string> siteNames = new List<string>();
                        for (int p = 1; p < parts.Length; p++)
                        {
                            string s = parts[p].Trim();
                            if (!string.IsNullOrEmpty(s)) siteNames.Add(s);
                        }

                        var paramDict = new Dictionary<string, string[]>(StringComparer.Ordinal);
                        int j = i + 1;
                        while (j < allLines.Length)
                        {
                            string pl = allLines[j].Trim();
                            if (string.IsNullOrEmpty(pl) || pl.StartsWith("*** WAFER", StringComparison.OrdinalIgnoreCase))
                                break;
                            string cleaned = Regex.Replace(pl, @"\t\s\t", "\t\t");
                            string[] p2 = Regex.Split(cleaned, @"\t+").Where(x => !string.IsNullOrEmpty(x)).ToArray();
                            if (p2.Length >= 3)
                            {
                                string pName = p2[1].Trim();
                                string[] vals = new string[p2.Length - 2];
                                Array.Copy(p2, 2, vals, 0, vals.Length);
                                paramDict[pName] = vals;
                                if (paramSet.Add(pName)) paramNames.Add(pName);
                            }
                            j++;
                        }

                        for (int sIdx = 0; sIdx < siteNames.Count; sIdx++)
                        {
                            string site = siteNames[sIdx];
                            if (string.IsNullOrWhiteSpace(site)) continue;
                            var dict = new Dictionary<string, double>(StringComparer.Ordinal);
                            foreach (var kv in paramDict)
                            {
                                if (sIdx < kv.Value.Length &&
                                    double.TryParse(kv.Value[sIdx].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                                {
                                    dict[kv.Key] = dv;
                                }
                            }
                            rowMeta.Add((lot, wafer, site));
                            rowValues.Add(dict);
                        }

                        i = j;
                    }
                    else
                    {
                        i++;
                    }
                }

                return BuildDataFrameFromParsedRecords(filePath, paramNames, rowMeta, rowValues);
            }

            // 2. Fallback: CSV or generic whitespace-delimited RPT table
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

            List<string> fbParams = new List<string>();
            List<Dictionary<string, double>> fbValues = new List<Dictionary<string, double>>();
            List<(string lot, string wafer, string site)> fbMeta = new List<(string, string, string)>();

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
                        if (!KnownStringMetaColumns.Contains(h) && !fbParams.Contains(h))
                            fbParams.Add(h);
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
                        fbMeta.Add((lot, wafer, site));
                        fbValues.Add(dict);
                    }
                }
            }

            return BuildDataFrameFromParsedRecords(filePath, fbParams, fbMeta, fbValues);
        }

        private static string ConvertAd5ToSite(int ad5X, int ad5Y, string measureAxis)
        {
            int shotX, shotY;
            if (string.Equals(measureAxis, "X", StringComparison.OrdinalIgnoreCase))
            {
                shotX = ad5X - 6;
                shotY = ad5Y - 5;
            }
            else
            {
                shotX = 6 - ad5Y;
                shotY = ad5X - 5;
            }
            return RptConstants.ShotToSite.TryGetValue((shotX, shotY), out string? realSite)
                ? realSite
                : $"Unknown({ad5X},{ad5Y})";
        }

        /// <summary>
        /// Parses company .long files (&lt;Lot_ID&gt;, No./DataType header with &lt;wafer-idx&gt;(ad5_x,ad5_y),
        /// machine X/Y axis coordinate conversion) matching Python parsers.parse_long_files(),
        /// with fallback to generic 3-5 column long tables.
        /// </summary>
        public static ColumnarDataFrame LoadLongFile(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string[] allLines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            // 1. Check for company .long format ("No./DataType" or "<Lot_ID>")
            bool isCompanyLong = false;
            for (int i = 0; i < Math.Min(allLines.Length, 200); i++)
            {
                if (allLines[i].Contains("No./DataType", StringComparison.Ordinal) ||
                    allLines[i].Contains("<Lot_ID>", StringComparison.Ordinal))
                {
                    isCompanyLong = true;
                    break;
                }
            }

            if (isCompanyLong)
            {
                string filename = Path.GetFileName(filePath);
                Match axisMatch = MachineAxisRegex.Match(filename);
                string measureAxis = axisMatch.Success ? axisMatch.Groups[2].Value.ToUpperInvariant() : "Y";

                string lot = Path.GetFileNameWithoutExtension(filePath);
                var paramNames = new List<string>();
                var paramSet = new HashSet<string>(StringComparer.Ordinal);
                var fileData = new Dictionary<(string wafer, string site), Dictionary<string, double>>();
                var currentSiteInfo = new List<(int colIdx, string wafer, string site)>();

                foreach (string rawLine in allLines)
                {
                    string lineStrip = rawLine.Trim();
                    if (string.IsNullOrEmpty(lineStrip)) continue;

                    if (rawLine.Contains("<Lot_ID>", StringComparison.Ordinal))
                    {
                        Match lm = Regex.Match(rawLine, @"<Lot_ID>\s*:\s*(\S+)");
                        if (lm.Success) lot = lm.Groups[1].Value.Trim();
                        continue;
                    }

                    if (lineStrip.Contains("No./DataType", StringComparison.Ordinal))
                    {
                        string[] headers = Regex.Split(lineStrip, @"\s+");
                        currentSiteInfo.Clear();
                        for (int idx = 0; idx < headers.Length; idx++)
                        {
                            Match m = LongSiteHeaderRegex.Match(headers[idx]);
                            if (!m.Success) continue;
                            string wafer = m.Groups[1].Value.Trim();
                            int ad5X = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                            int ad5Y = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                            string realSite = ConvertAd5ToSite(ad5X, ad5Y, measureAxis);
                            currentSiteInfo.Add((idx, wafer, realSite));
                        }
                        continue;
                    }

                    if (currentSiteInfo.Count > 0 && char.IsDigit(lineStrip[0]))
                    {
                        string[] parts = Regex.Split(lineStrip, @"\s+");
                        if (parts.Length >= 3)
                        {
                            string paramName = parts[1];
                            if (paramSet.Add(paramName)) paramNames.Add(paramName);
                            foreach (var (colIdx, wafer, site) in currentSiteInfo)
                            {
                                if (colIdx >= parts.Length) continue;
                                if (double.TryParse(parts[colIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                                {
                                    var key = (wafer, site);
                                    if (!fileData.TryGetValue(key, out var pDict))
                                    {
                                        pDict = new Dictionary<string, double>(StringComparer.Ordinal);
                                        fileData[key] = pDict;
                                    }
                                    pDict[paramName] = dv;
                                }
                            }
                        }
                    }
                }

                var sortedKeys = fileData.Keys
                    .Where(k => !string.IsNullOrWhiteSpace(k.site))
                    .OrderBy(k => k.wafer, StringComparer.Ordinal)
                    .ThenBy(k => int.TryParse(k.site, out int sn) ? sn : int.MaxValue)
                    .ThenBy(k => k.site, StringComparer.Ordinal)
                    .ToList();

                var rowMeta = new List<(string lot, string wafer, string site)>(sortedKeys.Count);
                var rowValues = new List<Dictionary<string, double>>(sortedKeys.Count);
                foreach (var k in sortedKeys)
                {
                    rowMeta.Add((lot, k.wafer, k.site));
                    rowValues.Add(fileData[k]);
                }
                return BuildDataFrameFromParsedRecords(filePath, paramNames, rowMeta, rowValues);
            }

            // 2. Fallback: generic 3-5 column long CSV/TSV
            List<string> fbParams = new List<string>();
            HashSet<string> fbParamSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keyToIndex = new Dictionary<(string lot, string wafer, string site), int>();
            List<(string lot, string wafer, string site)> fbMeta = new List<(string, string, string)>();
            List<Dictionary<string, double>> fbValues = new List<Dictionary<string, double>>();

            string defaultLot = Path.GetFileNameWithoutExtension(filePath);
            foreach (string rawLine in allLines)
            {
                string line = rawLine.Trim();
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

                if (fbParamSet.Add(param)) fbParams.Add(param);

                var key = (lot, wafer, site);
                if (!keyToIndex.TryGetValue(key, out int rIdx))
                {
                    rIdx = fbMeta.Count;
                    keyToIndex[key] = rIdx;
                    fbMeta.Add(key);
                    fbValues.Add(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
                }
                fbValues[rIdx][param] = dv;
            }

            return BuildDataFrameFromParsedRecords(filePath, fbParams, fbMeta, fbValues);
        }

        /// <summary>
        /// Parses company .ad5 files (#HS / #SN / #SV blocks with machine X/Y axis coordinate conversion)
        /// matching Python parsers.parse_ad5_files(), with fallback to RPT/LONG/CSV.
        /// </summary>
        public static ColumnarDataFrame LoadAd5File(string filePath)
        {
            using StreamReader sr = OpenReaderWithFallbackEncoding(filePath);
            string[] lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            bool hasAd5Markers = false;
            for (int i = 0; i < Math.Min(lines.Length, 200); i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith("#HS", StringComparison.Ordinal) ||
                    t.StartsWith("#SN", StringComparison.Ordinal) ||
                    t.StartsWith("#SV", StringComparison.Ordinal))
                {
                    hasAd5Markers = true;
                    break;
                }
            }

            if (hasAd5Markers)
            {
                string filename = Path.GetFileName(filePath);
                Match axisMatch = MachineAxisRegex.Match(filename);
                string measureAxis = axisMatch.Success ? axisMatch.Groups[2].Value.ToUpperInvariant() : "Y";

                string lotId = "UNKNOWN";
                string currentWafer = "";
                string currentParam = "";

                var paramNames = new List<string>();
                var paramSet = new HashSet<string>(StringComparer.Ordinal);
                var siteData = new Dictionary<(string lot, string wafer, string site), Dictionary<string, double>>();

                int idx = 0;
                while (idx < lines.Length)
                {
                    string line = lines[idx].Trim();
                    if (line.StartsWith("#HS", StringComparison.Ordinal))
                    {
                        if (idx + 4 < lines.Length) lotId = lines[idx + 4].Trim();
                        idx++;
                        continue;
                    }
                    if (line.StartsWith("#SN", StringComparison.Ordinal))
                    {
                        if (idx + 2 < lines.Length)
                        {
                            currentWafer = lines[idx + 1].Trim();
                            currentParam = lines[idx + 2].Trim();
                            if (!string.IsNullOrEmpty(currentParam) && paramSet.Add(currentParam))
                                paramNames.Add(currentParam);
                            idx += 3;
                        }
                        else
                        {
                            idx++;
                        }
                        continue;
                    }
                    if (line.StartsWith("#SV", StringComparison.Ordinal))
                    {
                        string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                        {
                            idx++;
                            continue;
                        }

                        int svStart = idx + 1;
                        int svEnd = Math.Min(lines.Length, svStart + count);
                        for (int j = svStart; j + 2 < svEnd; j += 3)
                        {
                            if (!int.TryParse(lines[j].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ad5X) ||
                                !int.TryParse(lines[j + 1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ad5Y))
                                continue;

                            string realSite = ConvertAd5ToSite(ad5X, ad5Y, measureAxis);
                            if (double.TryParse(lines[j + 2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dv))
                            {
                                var key = (lotId, currentWafer, realSite);
                                if (!siteData.TryGetValue(key, out var pDict))
                                {
                                    pDict = new Dictionary<string, double>(StringComparer.Ordinal);
                                    siteData[key] = pDict;
                                }
                                pDict[currentParam] = dv;
                            }
                        }

                        idx += count + 1;
                        continue;
                    }
                    idx++;
                }

                var sortedKeys = siteData.Keys
                    .OrderBy(k => k.lot, StringComparer.Ordinal)
                    .ThenBy(k => k.wafer, StringComparer.Ordinal)
                    .ThenBy(k => int.TryParse(k.site, out int sn) ? sn : int.MaxValue)
                    .ThenBy(k => k.site, StringComparer.Ordinal)
                    .ToList();

                var rowMeta = new List<(string lot, string wafer, string site)>(sortedKeys.Count);
                var rowValues = new List<Dictionary<string, double>>(sortedKeys.Count);
                foreach (var k in sortedKeys)
                {
                    rowMeta.Add(k);
                    rowValues.Add(siteData[k]);
                }
                return BuildDataFrameFromParsedRecords(filePath, paramNames, rowMeta, rowValues);
            }

            ColumnarDataFrame df = LoadRptFile(filePath);
            if (df.RowCount == 0)
                df = LoadLongFile(filePath);
            if (df.RowCount == 0)
                df = LoadCsvFile(filePath);
            return df;
        }

        /// <summary>
        /// Reads standard Apache Parquet files (PAR1 magic via Parquet.Net),
        /// with backwards compatibility for legacy RPTB binary files and CSV fallback.
        /// </summary>
        public static ColumnarDataFrame LoadParquetOrBinary(string filePath)
        {
            byte[] magic = new byte[4];
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Read(magic, 0, 4) < 4)
                    return LoadCsvFile(filePath);

                // 1. Standard Apache Parquet ("PAR1")
                if (magic[0] == (byte)'P' && magic[1] == (byte)'A' && magic[2] == (byte)'R' && magic[3] == (byte)'1')
                {
                    fs.Position = 0;
                    return ReadApacheParquet(fs, filePath);
                }

                // 2. Legacy custom RPTB binary format
                if (magic[0] == (byte)'R' && magic[1] == (byte)'P' && magic[2] == (byte)'T' && magic[3] == (byte)'B')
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
            }
            return LoadCsvFile(filePath);
        }

        private static ColumnarDataFrame ReadApacheParquet(Stream stream, string filePath)
        {
            return ReadApacheParquetAsync(stream, filePath).GetAwaiter().GetResult();
        }

        private static async System.Threading.Tasks.Task<ColumnarDataFrame> ReadApacheParquetAsync(Stream stream, string filePath)
        {
            await using ParquetReader reader = await ParquetReader.CreateAsync(stream);
            DataField[] fields = reader.Schema.GetDataFields();
            int totalRows = 0;
            int[] rgRowCounts = new int[reader.RowGroupCount];
            for (int rg = 0; rg < reader.RowGroupCount; rg++)
            {
                using ParquetRowGroupReader rgr = reader.OpenRowGroupReader(rg);
                rgRowCounts[rg] = (int)rgr.RowCount;
                totalRows += rgRowCounts[rg];
            }

            ColumnarDataFrame df = new ColumnarDataFrame(totalRows);
            foreach (DataField field in fields)
            {
                string colName = field.Name.Trim();
                bool isStringOrBytes = field.ClrType == typeof(string)
                    || field.ClrType == typeof(ReadOnlyMemory<char>)
                    || field.ClrType == typeof(ReadOnlyMemory<byte>)
                    || field.ClrType == typeof(byte[]);
                bool forceString = KnownStringMetaColumns.Contains(colName) || isStringOrBytes;
                if (forceString)
                {
                    string[] sCol = new string[totalRows];
                    int offset = 0;
                    for (int rg = 0; rg < reader.RowGroupCount; rg++)
                    {
                        int rgRows = rgRowCounts[rg];
                        if (rgRows <= 0) continue;
                        using ParquetRowGroupReader rgr = reader.OpenRowGroupReader(rg);
                        await ReadParquetColumnToStringAsync(rgr, field, rgRows, sCol, offset);
                        offset += rgRows;
                    }
                    df.SetStringColumn(CanonicalMetaName(colName), sCol);
                }
                else
                {
                    double[] dCol = new double[totalRows];
                    Array.Fill(dCol, double.NaN);
                    int offset = 0;
                    for (int rg = 0; rg < reader.RowGroupCount; rg++)
                    {
                        int rgRows = rgRowCounts[rg];
                        if (rgRows <= 0) continue;
                        using ParquetRowGroupReader rgr = reader.OpenRowGroupReader(rg);
                        await ReadParquetColumnToDoubleAsync(rgr, field, rgRows, dCol, offset);
                        offset += rgRows;
                    }
                    df.SetDoubleColumn(colName, dCol);
                }
            }

            df.EnsureMetadataColumns(Path.GetFileNameWithoutExtension(filePath), Path.GetFileName(filePath));
            df.EnsureDefaultMapCoordinates();
            return df;
        }

        private static async System.Threading.Tasks.Task ReadParquetColumnToStringAsync(
            ParquetRowGroupReader rgr, DataField field, int rgRows, string[] dest, int offset)
        {
            Type clr = field.ClrType;
            if (clr == typeof(string)
                || clr == typeof(ReadOnlyMemory<char>)
                || clr == typeof(ReadOnlyMemory<byte>)
                || clr == typeof(byte[]))
            {
                try
                {
                    string?[] buf = new string?[rgRows];
                    await rgr.ReadAsync(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] ?? "";
                    return;
                }
                catch
                {
                    byte[]?[] buf = new byte[]?[rgRows];
                    await rgr.ReadAsync(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++)
                        dest[offset + i] = buf[i] != null ? Encoding.UTF8.GetString(buf[i]!) : "";
                    return;
                }
            }
            // Numeric metadata column (e.g. pandas stored Wafer/Site as int64/double)
            double[] tmp = new double[rgRows];
            Array.Fill(tmp, double.NaN);
            await ReadParquetColumnToDoubleAsync(rgr, field, rgRows, tmp, 0);
            for (int i = 0; i < rgRows; i++)
            {
                double v = tmp[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) dest[offset + i] = "";
                else if (Math.Abs(v - Math.Round(v)) < 1e-9) dest[offset + i] = ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
                else dest[offset + i] = v.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static async System.Threading.Tasks.Task ReadParquetColumnToDoubleAsync(
            ParquetRowGroupReader rgr, DataField field, int rgRows, double[] dest, int offset)
        {
            Type clr = field.ClrType;
            bool nullable = field.IsNullable;

            if (clr == typeof(double))
            {
                if (nullable)
                {
                    double?[] buf = new double?[rgRows];
                    await rgr.ReadAsync<double>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] ?? double.NaN;
                }
                else
                {
                    await rgr.ReadAsync<double>(field, dest.AsMemory(offset, rgRows));
                }
                return;
            }
            if (clr == typeof(float))
            {
                if (nullable)
                {
                    float?[] buf = new float?[rgRows];
                    await rgr.ReadAsync<float>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is float v ? v : double.NaN;
                }
                else
                {
                    float[] buf = new float[rgRows];
                    await rgr.ReadAsync<float>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i];
                }
                return;
            }
            if (clr == typeof(long))
            {
                if (nullable)
                {
                    long?[] buf = new long?[rgRows];
                    await rgr.ReadAsync<long>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is long v ? v : double.NaN;
                }
                else
                {
                    long[] buf = new long[rgRows];
                    await rgr.ReadAsync<long>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i];
                }
                return;
            }
            if (clr == typeof(int))
            {
                if (nullable)
                {
                    int?[] buf = new int?[rgRows];
                    await rgr.ReadAsync<int>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is int v ? v : double.NaN;
                }
                else
                {
                    int[] buf = new int[rgRows];
                    await rgr.ReadAsync<int>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i];
                }
                return;
            }
            if (clr == typeof(short))
            {
                if (nullable)
                {
                    short?[] buf = new short?[rgRows];
                    await rgr.ReadAsync<short>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is short v ? v : double.NaN;
                }
                else
                {
                    short[] buf = new short[rgRows];
                    await rgr.ReadAsync<short>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i];
                }
                return;
            }
            if (clr == typeof(decimal))
            {
                if (nullable)
                {
                    decimal?[] buf = new decimal?[rgRows];
                    await rgr.ReadAsync<decimal>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is decimal v ? (double)v : double.NaN;
                }
                else
                {
                    decimal[] buf = new decimal[rgRows];
                    await rgr.ReadAsync<decimal>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = (double)buf[i];
                }
                return;
            }
            if (clr == typeof(bool))
            {
                if (nullable)
                {
                    bool?[] buf = new bool?[rgRows];
                    await rgr.ReadAsync<bool>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] is bool v ? (v ? 1.0 : 0.0) : double.NaN;
                }
                else
                {
                    bool[] buf = new bool[rgRows];
                    await rgr.ReadAsync<bool>(field, buf.AsMemory());
                    for (int i = 0; i < rgRows; i++) dest[offset + i] = buf[i] ? 1.0 : 0.0;
                }
                return;
            }
            if (clr == typeof(string) || clr == typeof(ReadOnlyMemory<char>))
            {
                string?[] buf = new string?[rgRows];
                await rgr.ReadAsync(field, buf.AsMemory());
                for (int i = 0; i < rgRows; i++)
                {
                    dest[offset + i] = double.TryParse(buf[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
                }
            }
        }

        private static void WriteApacheParquet(ColumnarDataFrame df, string filePath)
        {
            WriteApacheParquetAsync(df, filePath).GetAwaiter().GetResult();
        }

        private static async System.Threading.Tasks.Task WriteApacheParquetAsync(ColumnarDataFrame df, string filePath)
        {
            var sNames = new List<string>(df.StringColumnNames);
            var dNames = new List<string>(df.DoubleColumnNames);
            var fields = new List<Field>(sNames.Count + dNames.Count);
            foreach (string s in sNames) fields.Add(new DataField<string>(s));
            foreach (string d in dNames) fields.Add(new DataField<double>(d));

            ParquetSchema schema = new ParquetSchema(fields);
            await using FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
            await using ParquetWriter writer = await ParquetWriter.CreateAsync(schema, fs);
            using ParquetRowGroupWriter rgw = writer.CreateRowGroup();

            int fIdx = 0;
            foreach (string s in sNames)
            {
                string[] src = df.GetStringColumn(s);
                string[] clean = new string[df.RowCount];
                for (int r = 0; r < df.RowCount; r++) clean[r] = src[r] ?? "";
                await rgw.WriteAsync((DataField)fields[fIdx++], clean);
            }
            foreach (string d in dNames)
            {
                double[] src = df.GetDoubleColumn(d);
                await rgw.WriteAsync<double>((DataField)fields[fIdx++], src.AsMemory());
            }
        }

        public static void ExportDataFrame(ColumnarDataFrame df, string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".parquet")
            {
                WriteApacheParquet(df, filePath);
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
                // FIX-19: Preserve blank / empty-title rows in order so batch PPT export stops at first blank row
                if (string.IsNullOrWhiteSpace(line))
                {
                    result.Add(new PlotSettingRow { Title = "", IsBlankRow = true });
                    continue;
                }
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
                if (string.IsNullOrEmpty(title) || string.Equals(title, "nan", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(xExpr) || string.IsNullOrEmpty(yExpr))
                {
                    result.Add(new PlotSettingRow
                    {
                        Title = string.Equals(title, "nan", StringComparison.OrdinalIgnoreCase) ? "" : title,
                        XPlot = xExpr,
                        YPlot = yExpr,
                        IsBlankRow = true
                    });
                    continue;
                }

                string targetXRaw = GetVal("Target_X", "target_x");
                string targetYRaw = GetVal("Target_Y", "target_y");
                double lsl = ParseDoubleOrDefault(GetVal("LSL", "lsl", "SpecLow"), double.NaN);
                double target = ParseDoubleOrDefault(GetVal("Target", "target"), double.NaN);
                double usl = ParseDoubleOrDefault(GetVal("USL", "usl", "SpecHigh"), double.NaN);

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
                    Title = title,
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
                    LayoutType = (int)ParseDoubleOrDefault(GetVal("layout_type", "LayoutType"), 3.0),
                    IsBlankRow = false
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
