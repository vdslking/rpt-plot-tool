using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using RptPlotterCs.Core;
using RptPlotterCs.Parsers;

namespace RptPlotterCs.Exporters
{
    public sealed class PptSlideImageItem
    {
        public string Title = "";
        public string Category = "";
        public int LayoutType = 1; // 1=2x3, 2=2x2, 3=1x2, 4=2x4, 5=1x4, 6=3x3
        public byte[] PngBytes = Array.Empty<byte>();
    }

    public sealed class SummaryTableGroupSpec
    {
        public string TableNumber = "1";
        public string TitleText = "WAT Summary Table";
        public string MosHeader = "MOS";
        public List<string[]> RowLabels = new List<string[]>();
        public List<string> Expressions = new List<string>();
        public List<double> Factors = new List<double>();
    }

    public static class PptxExporter
    {
        // 16:9 widescreen slide dimensions in EMUs (13.333 in x 7.5 in)
        private const long SlideWidthEmu = 12192000L;
        private const long SlideHeightEmu = 6858000L;

        public static void ExportImagePptx(
            string outputPptxPath,
            string deckTitle,
            List<PptSlideImageItem> items,
            int colsPerSlide = 3,
            int rowsPerSlide = 2)
        {
            // Group into pages with fixed (rowsPerSlide, colsPerSlide)
            var pages = new List<(int rows, int cols, List<PptSlideImageItem> pageItems)>();
            int perSlide = Math.Max(1, colsPerSlide * rowsPerSlide);
            for (int i = 0; i < items.Count; i += perSlide)
            {
                int count = Math.Min(perSlide, items.Count - i);
                pages.Add((rowsPerSlide, colsPerSlide, items.GetRange(i, count)));
            }
            WriteImagePagesPptx(outputPptxPath, deckTitle, items, pages);
        }

        /// <summary>
        /// Exports images grouped by consecutive LayoutType (1=2x3, 2=2x2, 3=1x2, 4=2x4, 5=1x4, 6=3x3),
        /// matching Python exports.export_ppt_action().
        /// </summary>
        public static void ExportImagePptxByLayout(
            string outputPptxPath,
            string deckTitle,
            List<PptSlideImageItem> items)
        {
            var batches = new List<(int layoutType, List<PptSlideImageItem> batch)>();
            int? curLayout = null;
            List<PptSlideImageItem>? curBatch = null;

            foreach (var item in items)
            {
                int lt = RptConstants.LayoutGridMap.ContainsKey(item.LayoutType) ? item.LayoutType : 3;
                if (curLayout == null || curLayout.Value != lt)
                {
                    curLayout = lt;
                    curBatch = new List<PptSlideImageItem>();
                    batches.Add((lt, curBatch));
                }
                curBatch!.Add(item);
            }

            var pages = new List<(int rows, int cols, List<PptSlideImageItem> pageItems)>();
            foreach (var (lt, batch) in batches)
            {
                var (rows, cols) = RptConstants.LayoutGridMap.TryGetValue(lt, out var rc) ? rc : (1, 2);
                int perSlide = Math.Max(1, rows * cols);
                for (int i = 0; i < batch.Count; i += perSlide)
                {
                    int count = Math.Min(perSlide, batch.Count - i);
                    pages.Add((rows, cols, batch.GetRange(i, count)));
                }
            }

            WriteImagePagesPptx(outputPptxPath, deckTitle, items, pages);
        }

        private static void WriteImagePagesPptx(
            string outputPptxPath,
            string deckTitle,
            List<PptSlideImageItem> allItems,
            List<(int rows, int cols, List<PptSlideImageItem> pageItems)> pages)
        {
            if (File.Exists(outputPptxPath)) File.Delete(outputPptxPath);

            int totalSlides = 1 + Math.Max(1, pages.Count);

            using FileStream fs = new FileStream(outputPptxPath, FileMode.Create, FileAccess.Write);
            using ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create);

            WriteCommonPackageParts(zip, totalSlides);

            // Slide 1: "Fig menu" Table of Contents slide
            var tocRows = new List<string[]> { new[] { "No.", "Category", "Plot Title", "Slide #" } };
            int globalNo = 1;
            for (int p = 0; p < pages.Count; p++)
            {
                int slideNo = p + 2;
                foreach (var it in pages[p].pageItems)
                {
                    tocRows.Add(new[]
                    {
                        (globalNo++).ToString(CultureInfo.InvariantCulture),
                        it.Category,
                        it.Title,
                        $"Slide {slideNo}"
                    });
                }
            }
            if (allItems.Count == 0)
            {
                tocRows.Add(new[] { "1", "Default", "No plots generated", "Slide 2" });
            }

            string slide1Xml = BuildSimpleTableSlideXml($"Fig menu - {deckTitle}", tocRows, highlightDiffColumns: false, footerText: "");
            WriteZipText(zip, "ppt/slides/slide1.xml", slide1Xml);
            WriteZipText(zip, "ppt/slides/_rels/slide1.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));

            if (pages.Count == 0)
            {
                string emptySlideXml = BuildSimpleTableSlideXml("Plot Summary", tocRows, highlightDiffColumns: false, footerText: "");
                WriteZipText(zip, "ppt/slides/slide2.xml", emptySlideXml);
                WriteZipText(zip, "ppt/slides/_rels/slide2.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));
                return;
            }

            int globalImgIdx = 1;
            for (int p = 0; p < pages.Count; p++)
            {
                int slideNumber = p + 2;
                var (rows, cols, pageItems) = pages[p];
                var mediaFileNames = new List<string>();

                for (int k = 0; k < pageItems.Count; k++)
                {
                    string mediaName = $"image{globalImgIdx++}.png";
                    mediaFileNames.Add(mediaName);
                    WriteZipBytes(zip, $"ppt/media/{mediaName}", pageItems[k].PngBytes);
                }

                string slideTitle = $"{deckTitle} ({p + 1}/{pages.Count})";
                string slideXml = BuildImageGridSlideXml(slideTitle, pageItems, cols, rows);
                WriteZipText(zip, $"ppt/slides/slide{slideNumber}.xml", slideXml);
                WriteZipText(zip, $"ppt/slides/_rels/slide{slideNumber}.xml.rels", BuildSlideRelsXml(mediaFileNames));
            }
        }

        /// <summary>
        /// Exports Summary Table PPTX matching Python summary_layout.py:
        /// - Supports Python Summarytable.csv schema (Table Number, table name, Dataframe Column name, Device, MOS Type)
        /// - Also supports legacy 2-6 column CSV and automatic fallback
        /// - Horizontal pagination (maxGroupsPerPage) + Vertical pagination (maxRowsPerSlide)
        /// - Vertical label merging (first 3 label cols), Diff.% / Diff. yellow highlighting, page footers.
        /// </summary>
        public static void ExportSummaryTablePptx(
            string outputPptxPath,
            ColumnarDataFrame df,
            string? summaryTemplateCsvPath = null,
            bool useWaferMedian = true,
            int maxRowsPerSlide = 14,
            int maxGroupsPerPage = 8)
        {
            if (File.Exists(outputPptxPath)) File.Delete(outputPptxPath);

            List<SummaryTableGroupSpec> tableGroups = LoadOrBuildSummaryGroupSpecs(df, summaryTemplateCsvPath);
            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            if (groupNames.Length == 0)
                groupNames = new[] { "All" };

            var generatedSlideXmls = new List<string>();

            foreach (var grpSpec in tableGroups)
            {
                if (grpSpec.RowLabels.Count == 0) continue;

                int rowCount = grpSpec.RowLabels.Count;
                int labelCount = Math.Max(1, grpSpec.RowLabels.Max(r => r.Length));
                int mergeCount = Math.Min(3, labelCount);

                // Normalize labels: forward-fill blanks in first mergeCount columns, clearing children on parent change
                List<string[]> normLabels = NormaliseLabels(grpSpec.RowLabels, labelCount, mergeCount);
                string[] labelHeaders = BuildHeaderLabels(grpSpec.RowLabels[0], labelCount);

                // Compute group medians using independent ExpressionEngine
                double[,] vals = new double[rowCount, groupNames.Length];
                for (int r = 0; r < rowCount; r++)
                {
                    string expr = grpSpec.Expressions[r];
                    double factor = grpSpec.Factors[r];
                    for (int g = 0; g < groupNames.Length; g++)
                    {
                        vals[r, g] = g < groupBuckets.Length
                            ? ExpressionEngine.EvaluateSummaryMedian(df, expr, groupBuckets[g], factor)
                            : double.NaN;
                    }
                }

                // Horizontal & vertical pagination matching Python summary_layout.py
                int gPerPage = Math.Max(1, maxGroupsPerPage);
                int hPages = (int)Math.Ceiling(groupNames.Length / (double)gPerPage);
                int vPages = (int)Math.Ceiling(rowCount / (double)Math.Max(1, maxRowsPerSlide));

                for (int hIdx = 0; hIdx < hPages; hIdx++)
                {
                    int gStart = hIdx * gPerPage;
                    int gEnd = Math.Min(groupNames.Length, gStart + gPerPage);
                    int pageGCount = gEnd - gStart;

                    for (int vIdx = 0; vIdx < vPages; vIdx++)
                    {
                        int rStart = vIdx * maxRowsPerSlide;
                        int rEnd = Math.Min(rowCount, rStart + maxRowsPerSlide);

                        string footer =
                            $"Group {gStart + 1}–{gEnd}/{groupNames.Length}  " +
                            $"Rows {rStart + 1}–{rEnd}/{rowCount}  " +
                            $"Columns page {hIdx + 1}/{hPages}  " +
                            $"Rows page {vIdx + 1}/{vPages}";

                        string slideXml = BuildSummaryLayoutSlideXml(
                            grpSpec.TitleText,
                            grpSpec.MosHeader,
                            labelHeaders,
                            normLabels,
                            grpSpec.Expressions,
                            groupNames,
                            vals,
                            gStart,
                            gEnd,
                            rStart,
                            rEnd,
                            mergeCount,
                            footer);
                        generatedSlideXmls.Add(slideXml);
                    }
                }
            }

            if (generatedSlideXmls.Count == 0)
            {
                generatedSlideXmls.Add(BuildSimpleTableSlideXml(
                    "WAT Summary Table",
                    new List<string[]> { new[] { "Info" }, new[] { "No valid summary data" } },
                    highlightDiffColumns: false,
                    footerText: ""));
            }

            using FileStream fs = new FileStream(outputPptxPath, FileMode.Create, FileAccess.Write);
            using ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create);

            WriteCommonPackageParts(zip, generatedSlideXmls.Count);
            for (int s = 0; s < generatedSlideXmls.Count; s++)
            {
                int slideNo = s + 1;
                WriteZipText(zip, $"ppt/slides/slide{slideNo}.xml", generatedSlideXmls[s]);
                WriteZipText(zip, $"ppt/slides/_rels/slide{slideNo}.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));
            }
        }

        private static List<SummaryTableGroupSpec> LoadOrBuildSummaryGroupSpecs(ColumnarDataFrame df, string? csvPath)
        {
            var result = new List<SummaryTableGroupSpec>();
            if (!string.IsNullOrEmpty(csvPath) && File.Exists(csvPath))
            {
                using StreamReader sr = WatFileParsers.OpenReaderWithFallbackEncoding(csvPath);
                string? headerLine = sr.ReadLine();
                if (!string.IsNullOrWhiteSpace(headerLine))
                {
                    List<string> headers = WatFileParsers.ParseCsvRow(headerLine);
                    var hMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < headers.Count; i++)
                    {
                        string k = headers[i].Trim();
                        if (!hMap.ContainsKey(k)) hMap[k] = i;
                    }

                    bool isPythonMultiLabel = hMap.ContainsKey("table name") && hMap.ContainsKey("Dataframe Column name");
                    var byTableNum = new Dictionary<string, SummaryTableGroupSpec>(StringComparer.Ordinal);
                    var tableOrder = new List<string>();

                    string? line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        List<string> cols = WatFileParsers.ParseCsvRow(line);

                        string GetCol(string name) =>
                            hMap.TryGetValue(name, out int idx) && idx < cols.Count ? cols[idx].Trim() : "";

                        if (isPythonMultiLabel)
                        {
                            string tNum = GetCol("Table Number");
                            if (string.IsNullOrEmpty(tNum)) tNum = "1";
                            string expr = GetCol("Dataframe Column name");
                            if (string.IsNullOrEmpty(expr) || string.Equals(expr, "nan", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string rawTableName = GetCol("table name");
                            string[] lbls = rawTableName.Split(',').Select(s => s.Trim()).ToArray();
                            string dev = GetCol("Device");
                            string mos = GetCol("MOS Type");

                            if (!byTableNum.TryGetValue(tNum, out var spec))
                            {
                                spec = new SummaryTableGroupSpec
                                {
                                    TableNumber = tNum,
                                    TitleText = !string.IsNullOrEmpty(dev) ? dev : "WAT Summary Table",
                                    MosHeader = !string.IsNullOrEmpty(mos) ? mos : "MOS"
                                };
                                byTableNum[tNum] = spec;
                                tableOrder.Add(tNum);
                            }
                            else
                            {
                                if (spec.TitleText == "WAT Summary Table" && !string.IsNullOrEmpty(dev))
                                    spec.TitleText = dev;
                                if (spec.MosHeader == "MOS" && !string.IsNullOrEmpty(mos))
                                    spec.MosHeader = mos;
                            }

                            spec.RowLabels.Add(lbls);
                            spec.Expressions.Add(expr);
                            spec.Factors.Add(1.0);
                        }
                        else if (cols.Count >= 2)
                        {
                            string cat = cols[0].Trim();
                            string item = cols[1].Trim();
                            string expr = cols.Count > 2 && !string.IsNullOrWhiteSpace(cols[2]) ? cols[2].Trim() : item;
                            string unit = cols.Count > 3 ? cols[3].Trim() : "";
                            double factor = (cols.Count > 4 && double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double fv)) ? fv : 1.0;
                            string tgt = cols.Count > 5 ? cols[5].Trim() : "";

                            if (!byTableNum.TryGetValue("1", out var spec))
                            {
                                spec = new SummaryTableGroupSpec { TableNumber = "1", TitleText = "WAT Summary Table", MosHeader = "Expr" };
                                byTableNum["1"] = spec;
                                tableOrder.Add("1");
                            }
                            spec.RowLabels.Add(new[] { string.IsNullOrEmpty(cat) ? "WAT" : cat, item, unit, tgt });
                            spec.Expressions.Add(expr);
                            spec.Factors.Add(factor);
                        }
                    }

                    foreach (string tn in tableOrder)
                        result.Add(byTableNum[tn]);
                }
            }

            if (result.Count > 0) return result;

            // Auto-populate fallback from available numeric columns
            var autoSpec = new SummaryTableGroupSpec
            {
                TableNumber = "1",
                TitleText = "WAT Summary Table",
                MosHeader = "Expr"
            };
            foreach (string col in df.DoubleColumnNames)
            {
                if (col == "x_coord" || col == "y_coord" || col == "Radius (mm)" ||
                    col == "SHOT_X" || col == "SHOT_Y" || col == "X_step" || col == "Y_step" ||
                    col == "offset_X" || col == "offset_Y")
                    continue;
                string cat = col.Contains("_") ? col.Split('_')[0] : "Device";
                autoSpec.RowLabels.Add(new[] { cat, col, "", "-" });
                autoSpec.Expressions.Add(col);
                autoSpec.Factors.Add(1.0);
                if (autoSpec.RowLabels.Count >= 40) break;
            }
            result.Add(autoSpec);
            return result;
        }

        private static List<string[]> NormaliseLabels(List<string[]> rows, int labelCount, int mergeCount)
        {
            var result = new List<string[]>(rows.Count);
            string[] active = new string[mergeCount];
            Array.Fill(active, "");

            foreach (var orig in rows)
            {
                string[] lbls = new string[labelCount];
                for (int c = 0; c < labelCount; c++)
                    lbls[c] = c < orig.Length ? (orig[c] ?? "").Trim() : "";

                for (int c = 0; c < mergeCount; c++)
                {
                    if (!string.IsNullOrEmpty(lbls[c]))
                    {
                        active[c] = lbls[c];
                        for (int child = c + 1; child < mergeCount; child++)
                            active[child] = "";
                    }
                    else
                    {
                        lbls[c] = active[c];
                    }
                }
                result.Add(lbls);
            }
            return result;
        }

        private static string[] BuildHeaderLabels(string[] firstRow, int count)
        {
            string combined = string.Join(",", firstRow);
            string[] headers;
            if (count >= 7)
                headers = new[] { "LV", "V", "ITEM", "Unit", "LSL", "TGT", "USL" };
            else if (count == 6)
                headers = new[] { "", "ITEM", "Unit", "LSL", "TGT", "USL" };
            else if (count == 5)
                headers = new[] { "LV", "V", "ITEM", "Unit", "TGT" };
            else if (count == 4)
                headers = new[] { "Category", "ITEM", "Unit", "TGT" };
            else
                headers = new string[count];

            if (count >= 7 && combined.Contains("RS_M1_.045/.045", StringComparison.Ordinal))
                headers = new[] { "", "ITEM", "Unit", "LSL", "TGT", "USL", "Corner" };
            if (count == 4 && combined.Contains("RthN_p043_25p65_LV_N_Sal", StringComparison.Ordinal))
                headers = new[] { "", "ITEM", "TGT", "Corner" };

            string[] res = new string[count];
            for (int i = 0; i < count; i++)
                res[i] = i < headers.Length ? (headers[i] ?? "") : "";
            return res;
        }

        private static (string text, bool highlight) FormatSummaryValue(double val, string[] labels)
        {
            if (double.IsNaN(val) || double.IsInfinity(val))
                return ("", false);

            bool hasDiffPct = false;
            bool hasDiff = false;
            for (int i = 1; i < Math.Min(5, labels.Length); i++)
            {
                if (string.Equals(labels[i], "Diff.%", StringComparison.OrdinalIgnoreCase)) hasDiffPct = true;
                else if (string.Equals(labels[i], "Diff.", StringComparison.OrdinalIgnoreCase)) hasDiff = true;
            }
            if (hasDiffPct)
                return ((val * 100.0).ToString("F2", CultureInfo.InvariantCulture) + "%", true);
            if (hasDiff)
                return (val.ToString("G2", CultureInfo.InvariantCulture), true);
            return (val.ToString("G4", CultureInfo.InvariantCulture), false);
        }

        private static string BuildSummaryLayoutSlideXml(
            string titleText,
            string mosHeader,
            string[] labelHeaders,
            List<string[]> normLabels,
            List<string> expressions,
            string[] groupNames,
            double[,] values,
            int gStart,
            int gEnd,
            int rStart,
            int rEnd,
            int mergeCount,
            string footerText)
        {
            int labelCount = labelHeaders.Length;
            int pageGCount = gEnd - gStart;
            int pageRows = rEnd - rStart;
            int totalCols = labelCount + pageGCount + 1; // +1 for expr column matching Python summary_layout.py

            // Compute vertical merge spans for [0..mergeCount-1] within this page
            int[,] rowSpans = new int[pageRows, mergeCount]; // >1 = merge origin, 0 = merged continuation, 1 = normal
            for (int r = 0; r < pageRows; r++)
                for (int c = 0; c < mergeCount; c++)
                    rowSpans[r, c] = 1;

            for (int c = 0; c < mergeCount; c++)
            {
                int start = 0;
                while (start < pageRows)
                {
                    int end = start + 1;
                    while (end < pageRows && SamePrefix(normLabels[rStart + start], normLabels[rStart + end], c + 1))
                    {
                        end++;
                    }
                    if (!string.IsNullOrEmpty(normLabels[rStart + start][c]) && end - start > 1)
                    {
                        rowSpans[start, c] = end - start;
                        for (int k = start + 1; k < end; k++)
                            rowSpans[k, c] = 0;
                    }
                    start = end;
                }
            }

            long marginX = 411480L; // 0.45 in
            long tableY = 960120L;  // 1.05 in
            long tableW = SlideWidthEmu - 2 * marginX;
            long availH = SlideHeightEmu - tableY - 457200L; // 0.50 in bottom
            long rowH = Math.Min(360000L, availH / Math.Max(1, pageRows + 1));
            long tableH = rowH * (pageRows + 1);

            // Column widths
            long exprW = 1463040L; // 1.60 in
            long labelTotalW = Math.Min((long)(tableW * 0.42), labelCount * 820000L);
            long singleLabelW = labelTotalW / Math.Max(1, labelCount);
            long groupAreaW = Math.Max(914400L, tableW - labelTotalW - exprW);
            long singleGroupW = groupAreaW / Math.Max(1, pageGCount);

            StringBuilder sb = new StringBuilder(16384);
            sb.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            sb.Append(@"<p:sld xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"">");
            sb.Append(@"<p:cSld><p:spTree>");
            sb.Append(@"<p:nvGrpSpPr><p:cNvPr id=""1"" name=""""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>");
            sb.Append(@"<p:grpSpPr><a:xfrm><a:off x=""0"" y=""0""/><a:ext cx=""0"" cy=""0""/><a:chOff x=""0"" y=""0""/><a:chExt cx=""0"" cy=""0""/></a:xfrm></p:grpSpPr>");

            AppendTextShapeXml(sb, 2, "TitleBox", marginX, 164592L, tableW, 621792L, titleText, 2200, true, "006699");

            sb.Append(@"<p:graphicFrame>");
            sb.Append(@"<p:nvGraphicFramePr><p:cNvPr id=""3"" name=""SummaryTable""/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp=""1""/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>");
            sb.Append($@"<p:xfrm><a:off x=""{marginX}"" y=""{tableY}""/><a:ext cx=""{tableW}"" cy=""{tableH}""/></p:xfrm>");
            sb.Append(@"<a:graphic><a:graphicData uri=""http://schemas.openxmlformats.org/drawingml/2006/table"">");
            sb.Append(@"<a:tbl><a:tblPr firstRow=""1"" bandRow=""1""/><a:tblGrid>");
            for (int c = 0; c < labelCount; c++) sb.Append($@"<a:gridCol w=""{singleLabelW}""/>");
            for (int c = 0; c < pageGCount; c++) sb.Append($@"<a:gridCol w=""{singleGroupW}""/>");
            sb.Append($@"<a:gridCol w=""{exprW}""/>");
            sb.Append(@"</a:tblGrid>");

            int fontPt100 = pageRows <= 12 ? 1100 : 1000;

            // Header row
            sb.Append($@"<a:tr h=""{rowH}"">");
            for (int c = 0; c < labelCount; c++)
                AppendTableCellXml(sb, labelHeaders[c], fontPt100, true, "006699", "FFFFFF", "ctr", 1, false);
            for (int g = gStart; g < gEnd; g++)
                AppendTableCellXml(sb, groupNames[g], fontPt100, true, "006699", "FFFFFF", "ctr", 1, false);
            AppendTableCellXml(sb, mosHeader, fontPt100, true, "006699", "FFFFFF", "ctr", 1, false);
            sb.Append(@"</a:tr>");

            // Data rows
            for (int localR = 0; localR < pageRows; localR++)
            {
                int srcR = rStart + localR;
                sb.Append($@"<a:tr h=""{rowH}"">");
                for (int c = 0; c < labelCount; c++)
                {
                    int span = c < mergeCount ? rowSpans[localR, c] : 1;
                    bool isVMerge = span == 0;
                    string txt = isVMerge ? "" : normLabels[srcR][c];
                    AppendTableCellXml(sb, txt, fontPt100, c == 0, "006699", "FFFFFF", "ctr", span > 1 ? span : 1, isVMerge);
                }

                for (int g = gStart; g < gEnd; g++)
                {
                    var (valText, highlight) = FormatSummaryValue(values[srcR, g], normLabels[srcR]);
                    string bg = highlight ? "FFFFCC" : (srcR % 2 == 0 ? "FFFFFF" : "F2F6FA");
                    AppendTableCellXml(sb, valText, fontPt100, false, bg, "000000", "ctr", 1, false);
                }

                AppendTableCellXml(sb, $"{expressions[srcR]} 運算結果", fontPt100, false, "FFFFFF", "000000", "l", 1, false);
                sb.Append(@"</a:tr>");
            }

            sb.Append(@"</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");

            if (!string.IsNullOrEmpty(footerText))
            {
                AppendTextShapeXml(sb, 4, "FooterBox", marginX, SlideHeightEmu - 320040L, tableW, 201168L, footerText, 900, false, "646464", align: "r");
            }

            sb.Append(@"</p:spTree></p:cSld>");
            sb.Append(@"<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>");
            return sb.ToString();
        }

        private static bool SamePrefix(string[] a, string[] b, int len)
        {
            for (int i = 0; i < len; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static void AppendTableCellXml(
            StringBuilder sb,
            string text,
            int fontSize,
            bool bold,
            string bgHex,
            string fgHex,
            string align,
            int rowSpan,
            bool vMerge)
        {
            sb.Append("<a:tc");
            if (rowSpan > 1) sb.Append($@" rowSpan=""{rowSpan}""");
            if (vMerge) sb.Append(@" vMerge=""1""");
            sb.Append(">");
            sb.Append(@"<a:txBody><a:bodyPr/><a:lstStyle/>");
            sb.Append($@"<a:p><a:pPr algn=""{align}""/>");
            sb.Append($@"<a:r><a:rPr lang=""en-US"" sz=""{fontSize}"" b=""{(bold ? 1 : 0)}""><a:solidFill><a:srgbClr val=""{fgHex}""/></a:solidFill></a:rPr>");
            sb.Append($@"<a:t>{SecurityElement.Escape(text)}</a:t></a:r></a:p></a:txBody>");
            sb.Append($@"<a:tcPr marL=""45720"" marR=""45720"" marT=""22860"" marB=""22860"" anchor=""ctr""><a:solidFill><a:srgbClr val=""{bgHex}""/></a:solidFill></a:tcPr>");
            sb.Append(@"</a:tc>");
        }

        private static string BuildImageGridSlideXml(
            string slideTitle,
            List<PptSlideImageItem> items,
            int cols,
            int rows)
        {
            StringBuilder sb = new StringBuilder(8192);
            sb.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            sb.Append(@"<p:sld xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"">");
            sb.Append(@"<p:cSld><p:spTree>");
            sb.Append(@"<p:nvGrpSpPr><p:cNvPr id=""1"" name=""""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>");
            sb.Append(@"<p:grpSpPr><a:xfrm><a:off x=""0"" y=""0""/><a:ext cx=""0"" cy=""0""/><a:chOff x=""0"" y=""0""/><a:chExt cx=""0"" cy=""0""/></a:xfrm></p:grpSpPr>");

            AppendTextShapeXml(sb, 2, "TitleBox", 457200L, 180000L, 11277600L, 480000L, slideTitle, 2200, true, "1B365D");

            long marginX = 400000L;
            long topY = 740000L;
            long usableW = SlideWidthEmu - 2 * marginX;
            long usableH = SlideHeightEmu - topY - 250000L;
            long cellW = usableW / Math.Max(1, cols);
            long cellH = usableH / Math.Max(1, rows);
            long pad = 80000L;

            int shapeId = 10;
            for (int i = 0; i < items.Count; i++)
            {
                int r = i / cols;
                int c = i % cols;
                long x = marginX + c * cellW + pad;
                long y = topY + r * cellH + pad;
                long w = cellW - 2 * pad;
                long h = cellH - 2 * pad;

                string relId = $"rId{i + 1}";
                sb.Append($@"<p:pic>");
                sb.Append($@"<p:nvPicPr><p:cNvPr id=""{shapeId++}"" name=""PlotPic_{i + 1}""/><p:cNvPicPr><a:picLocks noChangeAspect=""0""/></p:cNvPicPr><p:nvPr/></p:nvPicPr>");
                sb.Append($@"<p:blipFill><a:blip r:embed=""{relId}""/><a:stretch><a:fillRect/></a:stretch></p:blipFill>");
                sb.Append($@"<p:spPr><a:xfrm><a:off x=""{x}"" y=""{y}""/><a:ext cx=""{w}"" cy=""{h}""/></a:xfrm><a:prstGeom prst=""rect""><a:avLst/></a:prstGeom></p:spPr>");
                sb.Append(@"</p:pic>");
            }

            sb.Append(@"</p:spTree></p:cSld>");
            sb.Append(@"<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>");
            return sb.ToString();
        }

        private static string BuildSimpleTableSlideXml(
            string slideTitle,
            List<string[]> rows,
            bool highlightDiffColumns,
            string footerText)
        {
            StringBuilder sb = new StringBuilder(16384);
            sb.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            sb.Append(@"<p:sld xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"">");
            sb.Append(@"<p:cSld><p:spTree>");
            sb.Append(@"<p:nvGrpSpPr><p:cNvPr id=""1"" name=""""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>");
            sb.Append(@"<p:grpSpPr><a:xfrm><a:off x=""0"" y=""0""/><a:ext cx=""0"" cy=""0""/><a:chOff x=""0"" y=""0""/><a:chExt cx=""0"" cy=""0""/></a:xfrm></p:grpSpPr>");

            AppendTextShapeXml(sb, 2, "TitleBox", 457200L, 180000L, 11277600L, 480000L, slideTitle, 2200, true, "1B365D");

            int rowCount = rows.Count;
            int colCount = rowCount > 0 ? rows[0].Length : 1;
            long tableX = 457200L;
            long tableY = 780000L;
            long tableW = SlideWidthEmu - 2 * tableX;
            long tableH = Math.Min(5600000L, rowCount * 360000L);
            long colW = tableW / Math.Max(1, colCount);
            long rowH = tableH / Math.Max(1, rowCount);

            sb.Append(@"<p:graphicFrame>");
            sb.Append(@"<p:nvGraphicFramePr><p:cNvPr id=""3"" name=""SummaryTable""/><p:cNvGraphicFramePr><a:graphicFrameLocks noGrp=""1""/></p:cNvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr>");
            sb.Append($@"<p:xfrm><a:off x=""{tableX}"" y=""{tableY}""/><a:ext cx=""{tableW}"" cy=""{tableH}""/></p:xfrm>");
            sb.Append(@"<a:graphic><a:graphicData uri=""http://schemas.openxmlformats.org/drawingml/2006/table"">");
            sb.Append(@"<a:tbl><a:tblPr firstRow=""1"" bandRow=""1""/><a:tblGrid>");
            for (int c = 0; c < colCount; c++) sb.Append($@"<a:gridCol w=""{colW}""/>");
            sb.Append(@"</a:tblGrid>");

            string[] headerRow = rows[0];
            for (int r = 0; r < rowCount; r++)
            {
                string[] row = rows[r];
                sb.Append($@"<a:tr h=""{rowH}"">");
                for (int c = 0; c < colCount; c++)
                {
                    string cellText = c < row.Length ? (row[c] ?? "") : "";
                    bool isHeader = (r == 0);
                    bool isDiffCol = highlightDiffColumns && c < headerRow.Length &&
                                     headerRow[c].StartsWith("Diff.%", StringComparison.OrdinalIgnoreCase);

                    string bgHex = isHeader ? "1F4E79" : (isDiffCol ? "FFF2CC" : (r % 2 == 1 ? "F2F4F8" : "FFFFFF"));
                    string fgHex = isHeader ? "FFFFFF" : "111111";
                    int fontSize = isHeader ? 1200 : 1100;
                    AppendTableCellXml(sb, cellText, fontSize, isHeader, bgHex, fgHex, "ctr", 1, false);
                }
                sb.Append(@"</a:tr>");
            }

            sb.Append(@"</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
            if (!string.IsNullOrEmpty(footerText))
                AppendTextShapeXml(sb, 4, "FooterBox", tableX, SlideHeightEmu - 320040L, tableW, 201168L, footerText, 900, false, "646464", align: "r");

            sb.Append(@"</p:spTree></p:cSld>");
            sb.Append(@"<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>");
            return sb.ToString();
        }

        private static void AppendTextShapeXml(
            StringBuilder sb,
            int id,
            string name,
            long x,
            long y,
            long w,
            long h,
            string text,
            int fontSizeHundredthsPt,
            bool bold,
            string hexColor,
            string align = "l")
        {
            sb.Append($@"<p:sp>");
            sb.Append($@"<p:nvSpPr><p:cNvPr id=""{id}"" name=""{SecurityElement.Escape(name)}""/><p:cNvSpPr txBox=""1""/><p:nvPr/></p:nvSpPr>");
            sb.Append($@"<p:spPr><a:xfrm><a:off x=""{x}"" y=""{y}""/><a:ext cx=""{w}"" cy=""{h}""/></a:xfrm><a:prstGeom prst=""rect""><a:avLst/></a:prstGeom><a:noFill/></p:spPr>");
            sb.Append($@"<p:txBody><a:bodyPr wrap=""square""/><a:lstStyle/><a:p><a:pPr algn=""{align}""/>");
            sb.Append($@"<a:r><a:rPr lang=""zh-TW"" altLang=""en-US"" sz=""{fontSizeHundredthsPt}"" b=""{(bold ? 1 : 0)}""><a:solidFill><a:srgbClr val=""{hexColor}""/></a:solidFill></a:rPr>");
            sb.Append($@"<a:t>{SecurityElement.Escape(text)}</a:t></a:r></a:p></p:txBody></p:sp>");
        }

        private static string BuildSlideRelsXml(IReadOnlyList<string> mediaFileNames)
        {
            StringBuilder sb = new StringBuilder(1024);
            sb.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            sb.Append(@"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">");
            sb.Append(@"<Relationship Id=""rIdLayout"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout"" Target=""../slideLayouts/slideLayout1.xml""/>");
            for (int i = 0; i < mediaFileNames.Count; i++)
            {
                sb.Append($@"<Relationship Id=""rId{i + 1}"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"" Target=""../media/{mediaFileNames[i]}""/>");
            }
            sb.Append(@"</Relationships>");
            return sb.ToString();
        }

        private static void WriteCommonPackageParts(ZipArchive zip, int slideCount)
        {
            StringBuilder ct = new StringBuilder(2048);
            ct.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            ct.Append(@"<Types xmlns=""http://schemas.openxmlformats.org/package/2006/content-types"">");
            ct.Append(@"<Default Extension=""rels"" ContentType=""application/vnd.openxmlformats-package.relationships+xml""/>");
            ct.Append(@"<Default Extension=""xml"" ContentType=""application/xml""/>");
            ct.Append(@"<Default Extension=""png"" ContentType=""image/png""/>");
            ct.Append(@"<Override PartName=""/ppt/presentation.xml"" ContentType=""application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml""/>");
            ct.Append(@"<Override PartName=""/ppt/slideMasters/slideMaster1.xml"" ContentType=""application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml""/>");
            ct.Append(@"<Override PartName=""/ppt/slideLayouts/slideLayout1.xml"" ContentType=""application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml""/>");
            ct.Append(@"<Override PartName=""/ppt/theme/theme1.xml"" ContentType=""application/vnd.openxmlformats-officedocument.theme+xml""/>");
            for (int i = 1; i <= slideCount; i++)
            {
                ct.Append($@"<Override PartName=""/ppt/slides/slide{i}.xml"" ContentType=""application/vnd.openxmlformats-officedocument.presentationml.slide+xml""/>");
            }
            ct.Append(@"</Types>");
            WriteZipText(zip, "[Content_Types].xml", ct.ToString());

            string rootRels = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                              @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">" +
                              @"<Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"" Target=""ppt/presentation.xml""/>" +
                              @"</Relationships>";
            WriteZipText(zip, "_rels/.rels", rootRels);

            StringBuilder presRels = new StringBuilder(2048);
            presRels.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            presRels.Append(@"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">");
            presRels.Append(@"<Relationship Id=""rIdMaster"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"" Target=""slideMasters/slideMaster1.xml""/>");
            presRels.Append(@"<Relationship Id=""rIdTheme"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme"" Target=""theme/theme1.xml""/>");
            for (int i = 1; i <= slideCount; i++)
            {
                presRels.Append($@"<Relationship Id=""rIdSlide{i}"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide"" Target=""slides/slide{i}.xml""/>");
            }
            presRels.Append(@"</Relationships>");
            WriteZipText(zip, "ppt/_rels/presentation.xml.rels", presRels.ToString());

            StringBuilder pres = new StringBuilder(2048);
            pres.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>");
            pres.Append(@"<p:presentation xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"">");
            pres.Append(@"<p:sldMasterIdLst><p:sldMasterId id=""2147483648"" r:id=""rIdMaster""/></p:sldMasterIdLst>");
            pres.Append(@"<p:sldIdLst>");
            for (int i = 1; i <= slideCount; i++)
            {
                int sId = 255 + i;
                pres.Append($@"<p:sldId id=""{sId}"" r:id=""rIdSlide{i}""/>");
            }
            pres.Append(@"</p:sldIdLst>");
            pres.Append($@"<p:sldSz cx=""{SlideWidthEmu}"" cy=""{SlideHeightEmu}"" type=""screen16x9""/>");
            pres.Append(@"<p:notesSz cx=""6858000"" cy=""9144000""/>");
            pres.Append(@"</p:presentation>");
            WriteZipText(zip, "ppt/presentation.xml", pres.ToString());

            string layoutXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                               @"<p:sldLayout xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"" type=""blank"" preserve=""1"">" +
                               @"<p:cSld name=""Blank""><p:spTree><p:nvGrpSpPr><p:cNvPr id=""1"" name=""""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=""0"" y=""0""/><a:ext cx=""0"" cy=""0""/><a:chOff x=""0"" y=""0""/><a:chExt cx=""0"" cy=""0""/></a:xfrm></p:grpSpPr></p:spTree></p:cSld>" +
                               @"<p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>";
            WriteZipText(zip, "ppt/slideLayouts/slideLayout1.xml", layoutXml);

            string layoutRels = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                                @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">" +
                                @"<Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster"" Target=""../slideMasters/slideMaster1.xml""/>" +
                                @"</Relationships>";
            WriteZipText(zip, "ppt/slideLayouts/_rels/slideLayout1.xml.rels", layoutRels);

            string masterXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                               @"<p:sldMaster xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships"" xmlns:p=""http://schemas.openxmlformats.org/presentationml/2006/main"">" +
                               @"<p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val=""FFFFFF""/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree><p:nvGrpSpPr><p:cNvPr id=""1"" name=""""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=""0"" y=""0""/><a:ext cx=""0"" cy=""0""/><a:chOff x=""0"" y=""0""/><a:chExt cx=""0"" cy=""0""/></a:xfrm></p:grpSpPr></p:spTree></p:cSld>" +
                               @"<p:clrMap bg1=""lt1"" tx1=""dk1"" bg2=""lt2"" tx2=""dk2"" accent1=""accent1"" accent2=""accent2"" accent3=""accent3"" accent4=""accent4"" accent5=""accent5"" accent6=""accent6"" hlink=""hlink"" folHlink=""folHlink""/>" +
                               @"<p:sldLayoutIdLst><p:sldLayoutId id=""2147483649"" r:id=""rId1""/></p:sldLayoutIdLst></p:sldMaster>";
            WriteZipText(zip, "ppt/slideMasters/slideMaster1.xml", masterXml);

            string masterRels = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                                @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">" +
                                @"<Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout"" Target=""../slideLayouts/slideLayout1.xml""/>" +
                                @"<Relationship Id=""rId2"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme"" Target=""../theme/theme1.xml""/>" +
                                @"</Relationships>";
            WriteZipText(zip, "ppt/slideMasters/_rels/slideMaster1.xml.rels", masterRels);

            string themeXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                              @"<a:theme xmlns:a=""http://schemas.openxmlformats.org/drawingml/2006/main"" name=""Office Theme"">" +
                              @"<a:themeElements>" +
                              @"<a:clrScheme name=""Office""><a:dk1><a:sysClr val=""windowText"" lastClr=""000000""/></a:dk1><a:lt1><a:sysClr val=""window"" lastClr=""FFFFFF""/></a:lt1><a:dk2><a:srgbClr val=""1F497D""/></a:dk2><a:lt2><a:srgbClr val=""EEECE1""/></a:lt2><a:accent1><a:srgbClr val=""4F81BD""/></a:accent1><a:accent2><a:srgbClr val=""C0504D""/></a:accent2><a:accent3><a:srgbClr val=""9BBB59""/></a:accent3><a:accent4><a:srgbClr val=""8064A2""/></a:accent4><a:accent5><a:srgbClr val=""4BACC6""/></a:accent5><a:accent6><a:srgbClr val=""F79646""/></a:accent6><a:hlink><a:srgbClr val=""0000FF""/></a:hlink><a:folHlink><a:srgbClr val=""800080""/></a:folHlink></a:clrScheme>" +
                              @"<a:fontScheme name=""Office""><a:majorFont><a:latin typeface=""Calibri""/><a:ea typeface=""Microsoft JhengHei""/><a:cs typeface=""Arial""/></a:majorFont><a:minorFont><a:latin typeface=""Calibri""/><a:ea typeface=""Microsoft JhengHei""/><a:cs typeface=""Arial""/></a:minorFont></a:fontScheme>" +
                              @"<a:fmtScheme name=""Office""><a:fillStyleLst><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill></a:fillStyleLst><a:lnStyleLst><a:ln w=""9525""><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill></a:ln><a:ln w=""25400""><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill></a:ln><a:ln w=""38100""><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill></a:ln></a:lnStyleLst><a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst><a:bgFillStyleLst><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill><a:solidFill><a:schemeClr val=""phClr""/></a:solidFill></a:bgFillStyleLst></a:fmtScheme>" +
                              @"</a:themeElements></a:theme>";
            WriteZipText(zip, "ppt/theme/theme1.xml", themeXml);
        }

        private static void WriteZipText(ZipArchive zip, string entryPath, string content)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
            using Stream s = entry.Open();
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            s.Write(bytes, 0, bytes.Length);
        }

        private static void WriteZipBytes(ZipArchive zip, string entryPath, byte[] bytes)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
            using Stream s = entry.Open();
            s.Write(bytes, 0, bytes.Length);
        }
    }
}
