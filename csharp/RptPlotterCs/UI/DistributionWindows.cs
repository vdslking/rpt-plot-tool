using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using RptPlotterCs.Core;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    public sealed class BoxplotWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly FormsPlot _formsPlot;
        private readonly FlowLayoutPanel _grpFlow;
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly RadioButton _rbYPlot;
        private readonly RadioButton _rbXPlot;
        private readonly CheckBox _chkStatN;
        private readonly CheckBox _chkStatAvg;
        private readonly CheckBox _chkStatMed;
        private readonly CheckBox _chkStatMax;
        private readonly CheckBox _chkStatMin;
        private readonly CheckBox _chkStatStd;
        private readonly TextBox _txtStatY;
        private readonly TextBox _txtNcol;
        private readonly TextBox _txtFontSize;
        private readonly TextBox _txtPad;
        private readonly bool _isInitializing;

        public BoxplotWindow(ColumnarDataFrame df, PlotState state, bool startWithX = false)
        {
            _isInitializing = true;
            _df = df;
            _state = state;

            string initName = startWithX ? _state.XExpr : _state.YExpr;
            Text = $"Boxplot - {initName}";
            Width = 820;
            Height = 720;
            StartPosition = FormStartPosition.CenterParent;

            Panel topCtrl = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 6, 8, 6)
            };

            // Row 1: Group checkboxes (colored like Python distributions.py)
            _grpFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 2, 0, 2)
            };
            System.Windows.Forms.Label lblShow = new System.Windows.Forms.Label
            {
                Text = "勾選顯示:",
                Font = new System.Drawing.Font("Microsoft JhengHei UI", 9.5f, System.Drawing.FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(2, 5, 6, 2)
            };
            _grpFlow.Controls.Add(lblShow);

            _rbYPlot = new RadioButton
            {
                Text = $"Y ({_state.YExpr})",
                Checked = !startWithX,
                AutoSize = true,
                Margin = new Padding(6, 4, 4, 2)
            };
            _rbXPlot = new RadioButton
            {
                Text = $"X ({_state.XExpr})",
                Checked = startWithX,
                AutoSize = true,
                Margin = new Padding(4, 4, 10, 2)
            };
            _rbYPlot.CheckedChanged += (_, _) => { if (!_isInitializing) RenderBoxplot(); };
            _rbXPlot.CheckedChanged += (_, _) => { if (!_isInitializing) RenderBoxplot(); };
            _grpFlow.Controls.Add(_rbYPlot);
            _grpFlow.Controls.Add(_rbXPlot);

            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int i = 0; i < groups.Length; i++)
            {
                string g = groups[i];
                string hex = _state.GetGroupColorHex(g, i);
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    ForeColor = PaletteEditorDialog.ParseHexToDrawingColor(hex),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold),
                    Margin = new Padding(4, 4, 6, 2)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderBoxplot(); };
                _groupChecks[g] = cb;
                _grpFlow.Controls.Add(cb);
            }

            // Row 2: Stat checkboxes (N, Avg, Med, Max, Min, Std | 統計 Y 軸位置 (0~1))
            FlowLayoutPanel statFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 2, 0, 2)
            };
            statFlow.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "統計資訊:",
                Font = new System.Drawing.Font("Microsoft JhengHei UI", 9.5f, System.Drawing.FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(2, 5, 6, 2)
            });

            _chkStatN = CreateStatCheck("N", true);
            _chkStatAvg = CreateStatCheck("Avg", false);
            _chkStatMed = CreateStatCheck("Med", true);
            _chkStatMax = CreateStatCheck("Max", false);
            _chkStatMin = CreateStatCheck("Min", false);
            _chkStatStd = CreateStatCheck("Std", true);
            statFlow.Controls.AddRange(new Control[] { _chkStatN, _chkStatAvg, _chkStatMed, _chkStatMax, _chkStatMin, _chkStatStd });

            statFlow.Controls.Add(new System.Windows.Forms.Label
            {
                Text = " | 統計 Y 軸位置 (0~1):",
                AutoSize = true,
                Margin = new Padding(8, 5, 2, 2)
            });
            _txtStatY = new TextBox { Text = "0.05", Width = 48, Margin = new Padding(2, 2, 4, 2) };
            statFlow.Controls.Add(_txtStatY);

            // Row 3: Legend 欄數(ncol), 字體大小, 標題額外間距, 套用並重繪
            FlowLayoutPanel setFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 2, 0, 2)
            };
            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "Legend 欄數(ncol):", AutoSize = true, Margin = new Padding(2, 6, 2, 2) });
            _txtNcol = new TextBox { Text = "4", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtNcol);

            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "字體大小:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtFontSize = new TextBox { Text = "9", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtFontSize);

            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "標題額外間距:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtPad = new TextBox { Text = "50", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtPad);

            Button btnApply = new Button { Text = "套用並重繪", Width = 95, Height = 27, Margin = new Padding(8, 2, 4, 2) };
            btnApply.Click += (_, _) => RenderBoxplot();
            setFlow.Controls.Add(btnApply);

            topCtrl.Controls.Add(setFlow);
            topCtrl.Controls.Add(statFlow);
            topCtrl.Controls.Add(_grpFlow);

            // Bottom buttons matching Python: 儲存圖片 | 複製到剪貼簿
            FlowLayoutPanel bottomBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                Padding = new Padding(8, 4, 8, 4)
            };
            Button btnSave = new Button { Text = "儲存圖片", Width = 95, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnSave.Click += (_, _) => SavePlotImage(_formsPlot, "Boxplot");
            Button btnCopy = new Button { Text = "複製到剪貼簿", Width = 110, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnCopy.Click += (_, _) => CopyPlotToClipboard(_formsPlot);
            bottomBar.Controls.AddRange(new Control[] { btnSave, btnCopy });

            _formsPlot = new FormsPlot { Dock = DockStyle.Fill };

            Controls.Add(_formsPlot);
            Controls.Add(bottomBar);
            Controls.Add(topCtrl);

            _isInitializing = false;
            RenderBoxplot();
        }

        private CheckBox CreateStatCheck(string text, bool defChecked)
        {
            CheckBox cb = new CheckBox
            {
                Text = text,
                Checked = defChecked,
                AutoSize = true,
                Margin = new Padding(3, 4, 4, 2)
            };
            cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderBoxplot(); };
            return cb;
        }

        private void RenderBoxplot()
        {
            var plt = _formsPlot.Plot;
            plt.Clear();

            if (_df.RowCount == 0)
            {
                _formsPlot.Refresh();
                return;
            }

            bool useY = _rbYPlot.Checked;
            string expr = useY ? _state.YExpr : _state.XExpr;
            double factor = useY ? _state.YFactor : _state.XFactor;
            string srcName = string.IsNullOrEmpty(expr) ? (useY ? "y_plot" : "x_plot") : expr;
            Text = $"Boxplot - {srcName}";

            float fsize = float.TryParse(_txtFontSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fs) ? Math.Max(6f, fs) : 9f;
            double statYFrac = double.TryParse(_txtStatY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double sy) ? Math.Clamp(sy, 0.0, 0.95) : 0.05;
            bool useLog = useY ? _state.LogY : _state.LogX;

            // Use pre-filtered main plot column (x_plot / y_plot) if available so IQR, temp deletions, and multi-XY match Python PlotState.df_merged
            string plotColKey = useY ? "y_plot" : "x_plot";
            double[] vals = _df.HasDoubleColumn(plotColKey)
                ? _df.GetDoubleColumn(plotColKey)
                : ExpressionEngine.EvaluateExpression(_df, expr, factor, _state.UseWaferMedian);
            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            List<ScottPlot.Tick> xTicks = new List<ScottPlot.Tick>();
            List<(int pos, BoxStatsSummary st)> drawnStats = new List<(int pos, BoxStatsSummary st)>();
            double globalMin = double.PositiveInfinity;
            double globalMax = double.NegativeInfinity;
            int pos = 1;

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                if (_groupChecks.TryGetValue(gName, out CheckBox? cb) && !cb.Checked)
                    continue;

                int[] rows = groupBuckets[g];
                double[] gVals = new double[rows.Length];
                int vc = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    double v = vals[rows[i]];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (useLog && v <= 0.0) continue;
                    gVals[vc++] = v;
                }
                if (vc == 0) continue;

                BoxStatsSummary st = QuickStats.ComputeBoxStats(gVals.AsSpan(0, vc));
                double plotMin = useLog ? Math.Log10(st.Min) : st.Min;
                double plotMax = useLog ? Math.Log10(st.Max) : st.Max;
                globalMin = Math.Min(globalMin, plotMin);
                globalMax = Math.Max(globalMax, plotMax);

                string hex = _state.GetGroupColorHex(gName, g);
                ScottPlot.Color spColor = ScottPlot.Color.FromHex(hex);

                double midVal = useLog ? Math.Log10(st.Median) : st.Median;
                var box = new ScottPlot.Box
                {
                    Position = pos,
                    BoxMin = useLog ? Math.Log10(st.Q1) : st.Q1,
                    BoxMiddle = midVal,
                    BoxMax = useLog ? Math.Log10(st.Q3) : st.Q3,
                    WhiskerMin = useLog ? Math.Log10(st.WhiskerLow) : st.WhiskerLow,
                    WhiskerMax = useLog ? Math.Log10(st.WhiskerHigh) : st.WhiskerHigh
                };
                box.FillColor = spColor.WithAlpha(160);
                box.LineColor = ScottPlot.Colors.Black;
                box.LineWidth = 1.5f;
                plt.Add.Box(box);

                // Mean marker (green triangle like matplotlib showmeans=True)
                double meanPlot = useLog ? Math.Log10(Math.Max(1e-18, st.Mean)) : st.Mean;
                var meanPt = plt.Add.ScatterPoints(new double[] { pos }, new double[] { meanPlot });
                meanPt.Color = ScottPlot.Colors.Green;
                meanPt.MarkerShape = ScottPlot.MarkerShape.FilledTriangleUp;
                meanPt.MarkerSize = 8;
                if (pos == 1) meanPt.LegendText = "Mean";

                // Legend item per group
                var dummy = plt.Add.ScatterPoints(new double[] { pos }, new double[] { midVal });
                dummy.Color = spColor;
                dummy.MarkerSize = 0.1f;
                dummy.LegendText = gName;

                xTicks.Add(new ScottPlot.Tick(pos, gName));
                drawnStats.Add((pos, st));
                pos++;
            }

            if (drawnStats.Count == 0)
            {
                plt.Title("請勾選欲顯示的資料組別");
                _formsPlot.Refresh();
                return;
            }

            double ySpan = (globalMax > globalMin) ? (globalMax - globalMin) : Math.Max(1.0, Math.Abs(globalMax) * 0.2);
            double textY = globalMin + statYFrac * ySpan;

            foreach (var (p, st) in drawnStats)
            {
                List<string> lines = new List<string>();
                if (_chkStatN.Checked) lines.Add($"N: {st.Count}");
                if (_chkStatAvg.Checked) lines.Add($"Avg: {st.Mean:G4}");
                if (_chkStatMed.Checked) lines.Add($"Med: {st.Median:G4}");
                if (_chkStatMax.Checked) lines.Add($"Max: {st.Max:G4}");
                if (_chkStatMin.Checked) lines.Add($"Min: {st.Min:G4}");
                if (_chkStatStd.Checked) lines.Add($"Std: {st.Std:G4}");

                if (lines.Count > 0)
                {
                    var txt = plt.Add.Text(string.Join("\n", lines), p, textY);
                    txt.LabelFontSize = fsize;
                    txt.LabelFontColor = ScottPlot.Colors.Black;
                    txt.LabelBackgroundColor = ScottPlot.Colors.White.WithAlpha(190);
                    txt.LabelBorderColor = ScottPlot.Colors.Transparent;
                }
            }

            // Target / Spec lines (matching Python: LSL/USL red dashed, Target blue dashed)
            string targetStr = useY ? _state.TargetYRaw : _state.TargetXRaw;
            var tParts = RptConstants.ParseCommaFloatsKeepNaN(targetStr);
            double specL = tParts.Count >= 1 && !double.IsNaN(tParts[0]) ? tParts[0] : _state.LSL;
            double specT = tParts.Count >= 2 && !double.IsNaN(tParts[1]) ? tParts[1] : _state.Target;
            double specH = tParts.Count >= 3 && !double.IsNaN(tParts[2]) ? tParts[2] : _state.USL;

            if (!double.IsNaN(specL) && (!useLog || specL > 0))
            {
                var hl = plt.Add.HorizontalLine(useLog ? Math.Log10(specL) : specL);
                hl.Color = ScottPlot.Colors.Red;
                hl.LineWidth = 1.5f;
                hl.LinePattern = ScottPlot.LinePattern.Dashed;
            }
            if (!double.IsNaN(specT) && (!useLog || specT > 0))
            {
                var hl = plt.Add.HorizontalLine(useLog ? Math.Log10(specT) : specT);
                hl.Color = ScottPlot.Colors.Blue;
                hl.LineWidth = 1.5f;
                hl.LinePattern = ScottPlot.LinePattern.Dashed;
            }
            if (!double.IsNaN(specH) && (!useLog || specH > 0))
            {
                var hl = plt.Add.HorizontalLine(useLog ? Math.Log10(specH) : specH);
                hl.Color = ScottPlot.Colors.Red;
                hl.LineWidth = 1.5f;
                hl.LinePattern = ScottPlot.LinePattern.Dashed;
            }

            if (useLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(xTicks.ToArray());
            plt.Title($"Boxplot - {srcName}");
            plt.YLabel(srcName);
            plt.Legend.FontSize = fsize;
            plt.ShowLegend();
            plt.Axes.AutoScale();
            _formsPlot.Refresh();
        }

        public static void SavePlotImage(FormsPlot fp, string defaultPrefix)
        {
            string safe = string.Join("_", (defaultPrefix ?? "Plot").Split(Path.GetInvalidFileNameChars()));
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存圖片",
                Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg|SVG Vector (*.svg)|*.svg",
                FileName = $"{safe}.png"
            };
            if (sfd.ShowDialog() == DialogResult.OK)
            {
                int w = Math.Max(960, fp.Width);
                int h = Math.Max(640, fp.Height);
                string ext = Path.GetExtension(sfd.FileName).ToLowerInvariant();
                if (ext == ".svg") fp.Plot.SaveSvg(sfd.FileName, w, h);
                else if (ext == ".jpg" || ext == ".jpeg") fp.Plot.SaveJpeg(sfd.FileName, w, h);
                else fp.Plot.SavePng(sfd.FileName, w, h);
                MessageBox.Show($"已儲存圖片：\n{sfd.FileName}", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        public static void CopyPlotToClipboard(FormsPlot fp)
        {
            byte[] pngBytes = fp.Plot.GetImageBytes(Math.Max(960, fp.Width), Math.Max(640, fp.Height), ScottPlot.ImageFormat.Png);
            using MemoryStream ms = new MemoryStream(pngBytes);
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(ms);
            Clipboard.SetImage(bmp);
            MessageBox.Show("圖表已複製到 Windows 剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public sealed class ProbabilityChartWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly FormsPlot _formsPlot;
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly RadioButton _rbY;
        private readonly RadioButton _rbX;
        private readonly RadioButton _rbNormRaw;
        private readonly RadioButton _rbNormAvg;
        private readonly RadioButton _rbNormMedian;
        private readonly TextBox _txtNcol;
        private readonly TextBox _txtFontSize;
        private readonly TextBox _txtPad;
        private readonly bool _isInitializing;

        public ProbabilityChartWindow(ColumnarDataFrame df, PlotState state, bool startWithX = false)
        {
            _isInitializing = true;
            _df = df;
            _state = state;

            string initName = startWithX ? _state.XExpr : _state.YExpr;
            Text = $"NPP - {initName}";
            Width = 760;
            Height = 680;
            StartPosition = FormStartPosition.CenterParent;

            Panel topCtrl = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 6, 8, 6)
            };

            FlowLayoutPanel grpFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true
            };
            grpFlow.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "勾選顯示:",
                Font = new System.Drawing.Font("Microsoft JhengHei UI", 9.5f, System.Drawing.FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(2, 5, 6, 2)
            });

            _rbY = new RadioButton { Text = $"Y ({_state.YExpr})", Checked = !startWithX, AutoSize = true, Margin = new Padding(4, 4, 4, 2) };
            _rbX = new RadioButton { Text = $"X ({_state.XExpr})", Checked = startWithX, AutoSize = true, Margin = new Padding(4, 4, 8, 2) };
            _rbY.CheckedChanged += (_, _) => { if (!_isInitializing) RenderProbabilityChart(); };
            _rbX.CheckedChanged += (_, _) => { if (!_isInitializing) RenderProbabilityChart(); };
            grpFlow.Controls.Add(_rbY);
            grpFlow.Controls.Add(_rbX);

            // 數值轉換（歸一化）：matching Python plot_probability_chart var_norm
            FlowLayoutPanel normFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 2, 0, 2)
            };
            normFlow.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "數值轉換:",
                Font = new System.Drawing.Font("Microsoft JhengHei UI", 9.5f, System.Drawing.FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(2, 5, 6, 2)
            });
            _rbNormRaw = new RadioButton { Text = "原始數值", Checked = true, AutoSize = true, Margin = new Padding(4, 4, 6, 2) };
            _rbNormAvg = new RadioButton { Text = "vs Avg %", AutoSize = true, Margin = new Padding(4, 4, 6, 2) };
            _rbNormMedian = new RadioButton { Text = "vs Median %", AutoSize = true, Margin = new Padding(4, 4, 6, 2) };
            EventHandler normChanged = (_, _) => { if (!_isInitializing) RenderProbabilityChart(); };
            _rbNormRaw.CheckedChanged += normChanged;
            _rbNormAvg.CheckedChanged += normChanged;
            _rbNormMedian.CheckedChanged += normChanged;
            normFlow.Controls.Add(_rbNormRaw);
            normFlow.Controls.Add(_rbNormAvg);
            normFlow.Controls.Add(_rbNormMedian);

            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int i = 0; i < groups.Length; i++)
            {
                string g = groups[i];
                string hex = _state.GetGroupColorHex(g, i);
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    ForeColor = PaletteEditorDialog.ParseHexToDrawingColor(hex),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold),
                    Margin = new Padding(4, 4, 6, 2)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderProbabilityChart(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }

            FlowLayoutPanel setFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 4, 0, 2)
            };
            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "Legend 欄數(ncol):", AutoSize = true, Margin = new Padding(2, 6, 2, 2) });
            _txtNcol = new TextBox { Text = "4", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtNcol);

            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "字體大小:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtFontSize = new TextBox { Text = "9", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtFontSize);

            setFlow.Controls.Add(new System.Windows.Forms.Label { Text = "標題額外間距:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtPad = new TextBox { Text = "50", Width = 45, Margin = new Padding(2, 3, 8, 2) };
            setFlow.Controls.Add(_txtPad);

            Button btnApply = new Button { Text = "套用並重繪", Width = 95, Height = 27, Margin = new Padding(8, 2, 4, 2) };
            btnApply.Click += (_, _) => RenderProbabilityChart();
            setFlow.Controls.Add(btnApply);

            topCtrl.Controls.Add(setFlow);
            topCtrl.Controls.Add(normFlow);
            topCtrl.Controls.Add(grpFlow);

            FlowLayoutPanel bottomBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                Padding = new Padding(8, 4, 8, 4)
            };
            Button btnSave = new Button { Text = "儲存圖片", Width = 95, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnSave.Click += (_, _) => BoxplotWindow.SavePlotImage(_formsPlot, "NPP");
            Button btnCopy = new Button { Text = "複製到剪貼簿", Width = 110, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnCopy.Click += (_, _) => BoxplotWindow.CopyPlotToClipboard(_formsPlot);
            bottomBar.Controls.AddRange(new Control[] { btnSave, btnCopy });

            _formsPlot = new FormsPlot { Dock = DockStyle.Fill };
            Controls.Add(_formsPlot);
            Controls.Add(bottomBar);
            Controls.Add(topCtrl);

            _isInitializing = false;
            RenderProbabilityChart();
        }

        private void RenderProbabilityChart()
        {
            var plt = _formsPlot.Plot;
            plt.Clear();

            if (_df.RowCount == 0)
            {
                _formsPlot.Refresh();
                return;
            }

            bool useY = _rbY.Checked;
            string expr = useY ? _state.YExpr : _state.XExpr;
            double factor = useY ? _state.YFactor : _state.XFactor;
            string label = string.IsNullOrEmpty(expr) ? (useY ? "y_plot" : "x_plot") : expr;
            Text = $"NPP - {label}";

            string plotColKey = useY ? "y_plot" : "x_plot";
            double[] vals = _df.HasDoubleColumn(plotColKey)
                ? _df.GetDoubleColumn(plotColKey)
                : ExpressionEngine.EvaluateExpression(_df, expr, factor, _state.UseWaferMedian);
            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            string normMode = _rbNormAvg.Checked ? "avg" : (_rbNormMedian.Checked ? "median" : "raw");
            bool useLogX = normMode == "raw" && (useY ? _state.LogY : _state.LogX);
            float fsize = float.TryParse(_txtFontSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fs) ? Math.Max(6f, fs) : 9f;
            bool normFallback = false;

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                if (_groupChecks.TryGetValue(gName, out CheckBox? cb) && !cb.Checked)
                    continue;

                int[] rows = groupBuckets[g];
                double[] gVals = new double[rows.Length];
                int vc = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    double v = vals[rows[i]];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (useLogX && v <= 0.0) continue;
                    gVals[vc++] = v;
                }
                if (vc < 2) continue;

                // 依各組自己的 avg/median 歸一化成差異百分比；
                // 基準為 0 或無效時該組退回原始數值（與 Python 版行為一致）
                if (normMode != "raw")
                {
                    double refVal;
                    if (normMode == "avg")
                    {
                        double sum = 0.0;
                        for (int i = 0; i < vc; i++) sum += gVals[i];
                        refVal = sum / vc;
                    }
                    else
                    {
                        double[] valid = new double[vc];
                        Array.Copy(gVals, valid, vc);
                        refVal = QuickStats.MedianInPlace(valid);
                    }
                    if (!double.IsNaN(refVal) && !double.IsInfinity(refVal) && refVal != 0.0)
                    {
                        for (int i = 0; i < vc; i++)
                            gVals[i] = (gVals[i] - refVal) / refVal * 100.0;
                    }
                    else
                    {
                        normFallback = true;
                    }
                }

                Array.Sort(gVals, 0, vc);
                double[] xSorted = new double[vc];
                double[] zScores = new double[vc];
                for (int i = 0; i < vc; i++)
                {
                    xSorted[i] = useLogX ? Math.Log10(gVals[i]) : gVals[i];
                    double p = (i + 0.5) / vc;
                    zScores[i] = QuickStats.NormalPpf(p);
                }

                string hex = _state.GetGroupColorHex(gName, g);
                var sp = plt.Add.Scatter(xSorted, zScores);
                sp.Color = ScottPlot.Color.FromHex(hex);
                sp.MarkerSize = 6;
                sp.LineWidth = 1.6f;
                sp.LegendText = gName;
            }

            if (useLogX) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Bottom);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Bottom);

            // Dual Y-axis ticks: Left = Normal Probability Z (-2..2), Right = Cumulative Probability (%)
            ScottPlot.Tick[] leftTicks = new ScottPlot.Tick[]
            {
                new ScottPlot.Tick(-2.0, "-2"),
                new ScottPlot.Tick(-1.0, "-1"),
                new ScottPlot.Tick(0.0, "0"),
                new ScottPlot.Tick(1.0, "1"),
                new ScottPlot.Tick(2.0, "2")
            };
            ScottPlot.Tick[] rightTicks = new ScottPlot.Tick[]
            {
                new ScottPlot.Tick(-2.0, "2.3%"),
                new ScottPlot.Tick(-1.0, "15.9%"),
                new ScottPlot.Tick(0.0, "50%"),
                new ScottPlot.Tick(1.0, "84.1%"),
                new ScottPlot.Tick(2.0, "97.7%")
            };
            plt.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericManual(leftTicks);
            plt.Axes.Right.TickGenerator = new ScottPlot.TickGenerators.NumericManual(rightTicks);
            // Right axis shows Cumulative Probability (%) ticks

            plt.XLabel(normMode switch
            {
                "avg" => "vs Avg (%)",
                "median" => "vs Median (%)",
                _ => "Observed Value"
            });
            plt.YLabel("Normal Probability");
            plt.Title($"NPP - {label}");

            if (normFallback)
            {
                var anno = plt.Add.Annotation(
                    "注意: 部分組別基準值為 0 或無效，已退回原始數值顯示",
                    ScottPlot.Alignment.LowerLeft);
                anno.LabelStyle.ForeColor = ScottPlot.Colors.Red;
                anno.LabelStyle.FontSize = 9;
            }

            plt.ShowLegend();
            plt.Axes.AutoScale();
            _formsPlot.Refresh();
        }
    }
}
