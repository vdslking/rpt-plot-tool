using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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
        public byte[] PngBytes = Array.Empty<byte>();
    }

    public sealed class SummaryTableRowSpec
    {
        public string Category = "";
        public string SubItem = "";
        public string Unit = "";
        public string Expression = "";
        public double Factor = 1.0;
        public double Target = double.NaN;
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
            if (File.Exists(outputPptxPath)) File.Delete(outputPptxPath);

            int perSlide = Math.Max(1, colsPerSlide * rowsPerSlide);
            List<List<PptSlideImageItem>> pages = new List<List<PptSlideImageItem>>();
            for (int i = 0; i < items.Count; i += perSlide)
            {
                int count = Math.Min(perSlide, items.Count - i);
                pages.Add(items.GetRange(i, count));
            }

            // Slide 1 is always "Fig menu" TOC slide, followed by image grid slides
            int totalSlides = 1 + Math.Max(1, pages.Count);

            using FileStream fs = new FileStream(outputPptxPath, FileMode.Create, FileAccess.Write);
            using ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create);

            WriteCommonPackageParts(zip, totalSlides);

            // Slide 1: "Fig menu" Table of Contents slide
            List<string[]> tocRows = new List<string[]>();
            tocRows.Add(new[] { "No.", "Category", "Plot Title", "Slide #" });
            for (int i = 0; i < items.Count; i++)
            {
                int slideNo = 2 + (i / perSlide);
                tocRows.Add(new[]
                {
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    items[i].Category,
                    items[i].Title,
                    $"Slide {slideNo}"
                });
            }
            if (items.Count == 0)
            {
                tocRows.Add(new[] { "1", "Default", "No plots generated", "Slide 2" });
            }

            string slide1Xml = BuildTableSlideXml($"Fig menu - {deckTitle}", tocRows, highlightDiffColumns: false);
            WriteZipText(zip, "ppt/slides/slide1.xml", slide1Xml);
            WriteZipText(zip, "ppt/slides/_rels/slide1.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));

            if (pages.Count == 0)
            {
                string emptySlideXml = BuildTableSlideXml("Plot Summary", tocRows, highlightDiffColumns: false);
                WriteZipText(zip, "ppt/slides/slide2.xml", emptySlideXml);
                WriteZipText(zip, "ppt/slides/_rels/slide2.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));
                return;
            }

            int globalImgIdx = 1;
            for (int p = 0; p < pages.Count; p++)
            {
                int slideNumber = p + 2;
                List<PptSlideImageItem> pageItems = pages[p];
                List<string> mediaFileNames = new List<string>();

                for (int k = 0; k < pageItems.Count; k++)
                {
                    string mediaName = $"image{globalImgIdx++}.png";
                    mediaFileNames.Add(mediaName);
                    WriteZipBytes(zip, $"ppt/media/{mediaName}", pageItems[k].PngBytes);
                }

                string slideTitle = $"{deckTitle} ({p + 1}/{pages.Count})";
                string slideXml = BuildImageGridSlideXml(slideTitle, pageItems, colsPerSlide, rowsPerSlide);
                WriteZipText(zip, $"ppt/slides/slide{slideNumber}.xml", slideXml);
                WriteZipText(zip, $"ppt/slides/_rels/slide{slideNumber}.xml.rels", BuildSlideRelsXml(mediaFileNames));
            }
        }

        public static void ExportSummaryTablePptx(
            string outputPptxPath,
            ColumnarDataFrame df,
            string? summaryTemplateCsvPath = null,
            bool useWaferMedian = true,
            int maxRowsPerSlide = 14)
        {
            if (File.Exists(outputPptxPath)) File.Delete(outputPptxPath);

            List<SummaryTableRowSpec> rowSpecs = LoadOrBuildSummarySpecs(df, summaryTemplateCsvPath);
            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            // Build header row: Category | Item | Unit | Target | Group0 | Group1 | Diff.% (G1 vs G0) ...
            List<string> header = new List<string> { "Category", "Parameter", "Unit", "Target" };
            for (int g = 0; g < groupNames.Length; g++)
            {
                header.Add(groupNames[g]);
                if (g > 0)
                {
                    header.Add($"Diff.% ({groupNames[g]})");
                }
            }

            List<string[]> allDataRows = new List<string[]>();
            foreach (SummaryTableRowSpec spec in rowSpecs)
            {
                double[] eval = ExpressionEngine.EvaluateExpression(df, spec.Expression, spec.Factor, useWaferMedian);
                double[] grpMedians = new double[groupNames.Length];

                for (int g = 0; g < groupNames.Length; g++)
                {
                    int[] rIdx = groupBuckets[g];
                    double[] valid = new double[rIdx.Length];
                    int vc = 0;
                    for (int i = 0; i < rIdx.Length; i++)
                    {
                        double v = eval[rIdx[i]];
                        if (!double.IsNaN(v) && !double.IsInfinity(v)) valid[vc++] = v;
                    }
                    grpMedians[g] = vc > 0 ? QuickStats.MedianInPlace(valid.AsSpan(0, vc)) : double.NaN;
                }

                List<string> rowCells = new List<string>
                {
                    spec.Category,
                    spec.SubItem,
                    spec.Unit,
                    double.IsNaN(spec.Target) ? "-" : spec.Target.ToString("G5", CultureInfo.InvariantCulture)
                };

                double refVal = grpMedians.Length > 0 ? grpMedians[0] : double.NaN;
                for (int g = 0; g < groupNames.Length; g++)
                {
                    double m = grpMedians[g];
                    rowCells.Add(double.IsNaN(m) ? "N/A" : m.ToString("G5", CultureInfo.InvariantCulture));
                    if (g > 0)
                    {
                        if (!double.IsNaN(m) && !double.IsNaN(refVal) && Math.Abs(refVal) > 1e-15)
                        {
                            double diffPct = ((m - refVal) / Math.Abs(refVal)) * 100.0;
                            rowCells.Add(diffPct.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%");
                        }
                        else
                        {
                            rowCells.Add("-");
                        }
                    }
                }
                allDataRows.Add(rowCells.ToArray());
            }

            // Paginate vertically
            List<List<string[]>> slideTables = new List<List<string[]>>();
            for (int i = 0; i < allDataRows.Count; i += maxRowsPerSlide)
            {
                var page = new List<string[]> { header.ToArray() };
                int count = Math.Min(maxRowsPerSlide, allDataRows.Count - i);
                for (int k = 0; k < count; k++) page.Add(allDataRows[i + k]);
                slideTables.Add(page);
            }
            if (slideTables.Count == 0)
            {
                slideTables.Add(new List<string[]> { header.ToArray() });
            }

            using FileStream fs = new FileStream(outputPptxPath, FileMode.Create, FileAccess.Write);
            using ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create);

            WriteCommonPackageParts(zip, slideTables.Count);

            for (int s = 0; s < slideTables.Count; s++)
            {
                int slideNo = s + 1;
                string title = $"WAT Summary Table ({slideNo}/{slideTables.Count})";
                string slideXml = BuildTableSlideXml(title, slideTables[s], highlightDiffColumns: true);
                WriteZipText(zip, $"ppt/slides/slide{slideNo}.xml", slideXml);
                WriteZipText(zip, $"ppt/slides/_rels/slide{slideNo}.xml.rels", BuildSlideRelsXml(Array.Empty<string>()));
            }
        }

        private static List<SummaryTableRowSpec> LoadOrBuildSummarySpecs(ColumnarDataFrame df, string? csvPath)
        {
            var list = new List<SummaryTableRowSpec>();
            if (!string.IsNullOrEmpty(csvPath) && File.Exists(csvPath))
            {
                using StreamReader sr = WatFileParsers.OpenReaderWithFallbackEncoding(csvPath);
                string? headerLine = sr.ReadLine();
                if (!string.IsNullOrWhiteSpace(headerLine))
                {
                    List<string> headers = WatFileParsers.ParseCsvRow(headerLine);
                    string? line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        List<string> cols = WatFileParsers.ParseCsvRow(line);
                        if (cols.Count < 2) continue;
                        string cat = cols[0].Trim();
                        string item = cols.Count > 1 ? cols[1].Trim() : cat;
                        string expr = cols.Count > 2 && !string.IsNullOrWhiteSpace(cols[2]) ? cols[2].Trim() : item;
                        string unit = cols.Count > 3 ? cols[3].Trim() : "";
                        double factor = (cols.Count > 4 && double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double fv)) ? fv : 1.0;
                        double target = (cols.Count > 5 && double.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double tv)) ? tv : double.NaN;
                        list.Add(new SummaryTableRowSpec
                        {
                            Category = string.IsNullOrEmpty(cat) ? "WAT" : cat,
                            SubItem = item,
                            Expression = expr,
                            Unit = unit,
                            Factor = factor,
                            Target = target
                        });
                    }
                }
            }

            if (list.Count > 0) return list;

            // Auto-populate from available numeric columns
            foreach (string col in df.DoubleColumnNames)
            {
                if (col == "x_coord" || col == "y_coord" || col == "Radius (mm)") continue;
                string cat = col.Contains("_") ? col.Split('_')[0] : "Device";
                list.Add(new SummaryTableRowSpec
                {
                    Category = cat,
                    SubItem = col,
                    Expression = col,
                    Unit = "",
                    Factor = 1.0,
                    Target = double.NaN
                });
                if (list.Count >= 40) break;
            }
            return list;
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

            // Slide Title Banner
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

        private static string BuildTableSlideXml(
            string slideTitle,
            List<string[]> rows,
            bool highlightDiffColumns)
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
            sb.Append(@"<a:tbl><a:tblPr firstRow=""1"" bandRow=""1""/>");
            sb.Append(@"<a:tblGrid>");
            for (int c = 0; c < colCount; c++)
            {
                sb.Append($@"<a:gridCol w=""{colW}""/>");
            }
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

                    sb.Append(@"<a:tc>");
                    sb.Append(@"<a:txBody><a:bodyPr/><a:lstStyle/>");
                    sb.Append(@"<a:p><a:pPr algn=""ctr""/>");
                    sb.Append($@"<a:r><a:rPr lang=""en-US"" sz=""{fontSize}"" b=""{(isHeader ? 1 : 0)}""><a:solidFill><a:srgbClr val=""{fgHex}""/></a:solidFill></a:rPr>");
                    sb.Append($@"<a:t>{SecurityElement.Escape(cellText)}</a:t></a:r></a:p></a:txBody>");
                    sb.Append($@"<a:tcPr marL=""45720"" marR=""45720"" marT=""22860"" marB=""22860"" anchor=""ctr""><a:solidFill><a:srgbClr val=""{bgHex}""/></a:solidFill></a:tcPr>");
                    sb.Append(@"</a:tc>");
                }
                sb.Append(@"</a:tr>");
            }

            sb.Append(@"</a:tbl></a:graphicData></a:graphic></p:graphicFrame>");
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
            string hexColor)
        {
            sb.Append($@"<p:sp>");
            sb.Append($@"<p:nvSpPr><p:cNvPr id=""{id}"" name=""{SecurityElement.Escape(name)}""/><p:cNvSpPr txBox=""1""/><p:nvPr/></p:nvSpPr>");
            sb.Append($@"<p:spPr><a:xfrm><a:off x=""{x}"" y=""{y}""/><a:ext cx=""{w}"" cy=""{h}""/></a:xfrm><a:prstGeom prst=""rect""><a:avLst/></a:prstGeom><a:noFill/></p:spPr>");
            sb.Append(@"<p:txBody><a:bodyPr wrap=""square""/><a:lstStyle/><a:p>");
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
            // [Content_Types].xml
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

            // _rels/.rels
            string rootRels = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>" +
                              @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">" +
                              @"<Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"" Target=""ppt/presentation.xml""/>" +
                              @"</Relationships>";
            WriteZipText(zip, "_rels/.rels", rootRels);

            // ppt/_rels/presentation.xml.rels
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

            // ppt/presentation.xml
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

            // ppt/slideLayouts/slideLayout1.xml & rels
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

            // ppt/slideMasters/slideMaster1.xml & rels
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

            // ppt/theme/theme1.xml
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
