using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using RptPlotterCs.Analysis;
using RptPlotterCs.Core;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    public sealed class MmPlotWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private List<MmPairSpec> _pairs = new List<MmPairSpec>();
        private List<string> _notes = new List<string>();
        private List<MmSigmaPoint> _lastResults = new List<MmSigmaPoint>();

        private ComboBox _cmbMos = null!;
        private ComboBox _cmbPooling = null!;
        private ComboBox _cmbRatio = null!;
        private TextBox _txtVoltageFactor = null!;
        private TextBox _txtMinN = null!;
        private CheckBox _chkIqrEnabled = null!;
        private TextBox _txtIqrK = null!;
        private TextBox _txtWMin = null!;
        private TextBox _txtWMax = null!;
        private TextBox _txtLMin = null!;
        private TextBox _txtLMax = null!;

        private readonly Dictionary<string, CheckBox> _itemChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);

        private TextBox _txtTitlePrefix = null!;
        private TextBox _txtXLabel = null!;
        private CheckBox _chkXLog = null!;
        private CheckBox _chkYLog = null!;
        private CheckBox _chkFitEnabled = null!;
        private ComboBox _cmbFitModel = null!;
        private CheckBox _chkFitBox = null!;
        private CheckBox _chkConnect = null!;
        private TextBox _txtRows = null!;
        private TextBox _txtCols = null!;

        private System.Windows.Forms.Label _lblStatus = null!;
        private TableLayoutPanel _subplotGrid = null!;
        private bool _isInitializing;

        public MmPlotWindow(ColumnarDataFrame df, PlotState state)
        {
            _isInitializing = true;
            _df = df;
            _state = state;
            _pairs = MismatchEngine.BuildMmPairs(_df, out _notes);

            Text = "MM Plot - Mismatch";
            Width = 1360;
            Height = 920;
            MinimumSize = new System.Drawing.Size(1000, 720);
            StartPosition = FormStartPosition.CenterParent;

            double wMin = _pairs.Count > 0 ? _pairs.Min(p => p.Width) : 0.05;
            double wMax = _pairs.Count > 0 ? _pairs.Max(p => p.Width) : 10.0;
            double lMin = _pairs.Count > 0 ? _pairs.Min(p => p.Length) : 0.01;
            double lMax = _pairs.Count > 0 ? _pairs.Max(p => p.Length) : 10.0;

            GroupBox controlBox = new GroupBox
            {
                Text = "MM Plot Controls",
                Dock = DockStyle.Top,
                Height = 315,
                Padding = new Padding(8)
            };

            FlowLayoutPanel actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(2)
            };
            void AddBtn(string text, int w, EventHandler onClick)
            {
                Button b = new Button { Text = text, Width = w, Height = 27, Margin = new Padding(0, 0, 6, 0) };
                b.Click += onClick;
                actions.Controls.Add(b);
            }
            AddBtn("Redraw", 80, (_, _) => Redraw());
            AddBtn("重設 W/L 範圍", 110, (_, _) =>
            {
                _txtWMin.Text = wMin.ToString("G", CultureInfo.InvariantCulture);
                _txtWMax.Text = wMax.ToString("G", CultureInfo.InvariantCulture);
                _txtLMin.Text = lMin.ToString("G", CultureInfo.InvariantCulture);
                _txtLMax.Text = lMax.ToString("G", CultureInfo.InvariantCulture);
                Redraw();
            });
            AddBtn("儲存圖片", 90, (_, _) => SaveGridPng());
            AddBtn("複製圖片", 90, (_, _) => CopyGridToClipboard());
            AddBtn("匯出 MM 統計 CSV", 130, (_, _) => ExportStatisticsCsv());
            AddBtn("關閉", 75, (_, _) => Close());

            TabControl notebook = new TabControl
            {
                Dock = DockStyle.Top,
                Height = 225
            };

            // Tab 1: 資料 / 項目
            TabPage tabData = new TabPage("資料 / 項目");
            Panel pData = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            FlowLayoutPanel row1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };

            _cmbMos = AddLabeledCombo(row1, "MOS:", new[] { "NMOS", "PMOS", "Both" }, "NMOS", 80);
            _cmbPooling = AddLabeledCombo(row1, "Sigma 計算:", new[] { "每組配對", "同 W/L 合併" }, "每組配對", 105);
            _cmbRatio = AddLabeledCombo(row1, "百分比定義:", new[] { "Second/First - 1", "對稱平均分母" }, "Second/First - 1", 125);
            _txtVoltageFactor = AddLabeledText(row1, "電壓倍率(mV):", "1000", 55);
            _txtMinN = AddLabeledText(row1, "最少N:", "2", 40);
            _chkIqrEnabled = new CheckBox { Text = "啟用 delta IQR", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 4, 2) };
            _chkIqrEnabled.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            row1.Controls.Add(_chkIqrEnabled);
            _txtIqrK = AddLabeledText(row1, "IQR k:", "1.5", 45);

            FlowLayoutPanel row2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4, 0, 4, 2) };
            _txtWMin = AddLabeledText(row2, "Width Min(um):", wMin.ToString("G", CultureInfo.InvariantCulture), 60);
            _txtWMax = AddLabeledText(row2, "Width Max(um):", wMax.ToString("G", CultureInfo.InvariantCulture), 60);
            _txtLMin = AddLabeledText(row2, "Length Min(um):", lMin.ToString("G", CultureInfo.InvariantCulture), 60);
            _txtLMax = AddLabeledText(row2, "Length Max(um):", lMax.ToString("G", CultureInfo.InvariantCulture), 60);

            GroupBox itemFrame = new GroupBox
            {
                Text = "要畫的項目 (23 ITEMS)",
                Dock = DockStyle.Top,
                Height = 108,
                Padding = new Padding(6, 2, 6, 2)
            };
            FlowLayoutPanel itemFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            foreach (string item in MismatchEngine.AllItems)
            {
                CheckBox cb = new CheckBox
                {
                    Text = item,
                    Checked = MismatchEngine.DefaultItems.Contains(item),
                    Width = 88,
                    Margin = new Padding(4, 2, 4, 2)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
                _itemChecks[item] = cb;
                itemFlow.Controls.Add(cb);
            }
            itemFrame.Controls.Add(itemFlow);

            pData.Controls.Add(itemFrame);
            pData.Controls.Add(row2);
            pData.Controls.Add(row1);
            tabData.Controls.Add(pData);

            // Tab 2: Groups
            TabPage tabGroups = new TabPage("Groups");
            Panel pGrp = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
            FlowLayoutPanel grpBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
            Button btnAllGrp = new Button { Text = "全選", Width = 65, Height = 25 };
            btnAllGrp.Click += (_, _) => SetAllGroups(true);
            Button btnNoGrp = new Button { Text = "全不選", Width = 65, Height = 25 };
            btnNoGrp.Click += (_, _) => SetAllGroups(false);
            grpBtns.Controls.AddRange(new Control[] { btnAllGrp, btnNoGrp });

            FlowLayoutPanel grpFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int i = 0; i < groups.Length; i++)
            {
                string g = groups[i];
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    ForeColor = PaletteEditorDialog.ParseHexToDrawingColor(_state.GetGroupColorHex(g, i)),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold),
                    Margin = new Padding(8, 4, 8, 4)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }
            pGrp.Controls.Add(grpFlow);
            pGrp.Controls.Add(grpBtns);
            tabGroups.Controls.Add(pGrp);

            // Tab 3: 標題 / 座標軸 & Fitting & 排版
            TabPage tabStyle = new TabPage("標題 / 座標軸 / Fitting / 排版");
            FlowLayoutPanel styleFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(10) };
            _txtTitlePrefix = AddLabeledText(styleFlow, "標題前綴:", "Mismatch", 95);
            _txtXLabel = AddLabeledText(styleFlow, "X 軸標題:", "1/sqrt(W*L) (1/um)", 135);
            _chkXLog = new CheckBox { Text = "X 使用 Log", Checked = false, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkYLog = new CheckBox { Text = "Y 使用 Log", Checked = false, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkFitEnabled = new CheckBox { Text = "顯示 AVT / Abeta fitting", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _cmbFitModel = AddLabeledCombo(styleFlow, "Fitting 模型:", new[] { "通過原點", "含截距" }, "通過原點", 95);
            _chkFitBox = new CheckBox { Text = "顯示係數文字框", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkConnect = new CheckBox { Text = "同 Group 連線", Checked = false, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkXLog.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            _chkYLog.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            _chkFitEnabled.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            _chkFitBox.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            _chkConnect.CheckedChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            _txtRows = AddLabeledText(styleFlow, "Subplot Rows:", "2", 45);
            _txtCols = AddLabeledText(styleFlow, "Subplot Cols:", "2", 45);
            styleFlow.Controls.AddRange(new Control[] { _chkXLog, _chkYLog, _chkFitEnabled, _chkFitBox, _chkConnect });
            tabStyle.Controls.Add(styleFlow);

            notebook.TabPages.AddRange(new[] { tabData, tabGroups, tabStyle });

            _lblStatus = new System.Windows.Forms.Label
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                Text = "就緒",
                ForeColor = System.Drawing.Color.DarkSlateBlue
            };

            controlBox.Controls.Add(_lblStatus);
            controlBox.Controls.Add(notebook);
            controlBox.Controls.Add(actions);

            _subplotGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(6)
            };

            Controls.Add(_subplotGrid);
            Controls.Add(controlBox);

            _isInitializing = false;
            Redraw();
        }

        private ComboBox AddLabeledCombo(FlowLayoutPanel parent, string label, string[] items, string defVal, int width)
        {
            parent.Controls.Add(new System.Windows.Forms.Label { Text = label, AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            ComboBox cb = new ComboBox { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            cb.Items.AddRange(items);
            cb.SelectedItem = defVal;
            cb.SelectedIndexChanged += (_, _) => { if (!_isInitializing) Redraw(); };
            parent.Controls.Add(cb);
            return cb;
        }

        private static TextBox AddLabeledText(FlowLayoutPanel parent, string label, string defVal, int width)
        {
            parent.Controls.Add(new System.Windows.Forms.Label { Text = label, AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            TextBox tb = new TextBox { Text = defVal, Width = width, Margin = new Padding(2, 3, 6, 2) };
            parent.Controls.Add(tb);
            return tb;
        }

        private void SetAllGroups(bool check)
        {
            _isInitializing = true;
            foreach (var cb in _groupChecks.Values) cb.Checked = check;
            _isInitializing = false;
            Redraw();
        }

        private void Redraw()
        {
            _subplotGrid.SuspendLayout();
            _subplotGrid.Controls.Clear();

            List<string> items = MismatchEngine.AllItems.Where(it => _itemChecks.TryGetValue(it, out var cb) && cb.Checked).ToList();
            List<string> activeGroups = _groupChecks.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();

            if (items.Count == 0 || activeGroups.Count == 0 || _pairs.Count == 0)
            {
                _lblStatus.Text = _pairs.Count == 0
                    ? "目前資料未偵測到 ITEM_W_L_TESTKEY_BLOCK_MEMBER 6段式 MM 配對欄位。"
                    : "請至少勾選一個 Item 與一個 Group。";
                _subplotGrid.ResumeLayout();
                return;
            }

            string mosSel = _cmbMos.SelectedItem?.ToString() ?? "NMOS";
            string[] mosList = mosSel == "Both" ? new[] { "NMOS", "PMOS" } : new[] { mosSel };
            var plots = (from m in mosList from it in items select (mos: m, item: it)).ToList();

            int rows = int.TryParse(_txtRows.Text, out int rVal) ? Math.Max(1, rVal) : 2;
            int cols = int.TryParse(_txtCols.Text, out int cVal) ? Math.Max(1, cVal) : 2;
            if (rows * cols < plots.Count)
            {
                rows = (int)Math.Ceiling(plots.Count / (double)cols);
                _txtRows.Text = rows.ToString();
            }

            string ratio = _cmbRatio.SelectedItem?.ToString() == "對稱平均分母" ? "symmetric" : "first";
            string pooling = _cmbPooling.SelectedItem?.ToString() == "同 W/L 合併" ? "geometry" : "pair";
            double vFactor = double.TryParse(_txtVoltageFactor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double vf) ? vf : 1000.0;
            int minN = int.TryParse(_txtMinN.Text, out int mn) ? Math.Max(2, mn) : 2;
            double iqrK = double.TryParse(_txtIqrK.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double ik) ? ik : 1.5;
            double wMin = double.TryParse(_txtWMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double w0) ? w0 : 0.0;
            double wMax = double.TryParse(_txtWMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double w1) ? w1 : 1000.0;
            double lMin = double.TryParse(_txtLMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double l0) ? l0 : 0.0;
            double lMax = double.TryParse(_txtLMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double l1) ? l1 : 1000.0;

            var allPoints = MismatchEngine.CalculateMm(_df, _pairs, ratio, pooling, vFactor, minN, _chkIqrEnabled.Checked, iqrK);
            _lastResults = allPoints.Where(p =>
                activeGroups.Contains(p.Group) &&
                items.Contains(p.Item) &&
                mosList.Contains(p.Mos) &&
                p.Width >= wMin - 1e-9 && p.Width <= wMax + 1e-9 &&
                p.Length >= lMin - 1e-9 && p.Length <= lMax + 1e-9).ToList();

            _subplotGrid.ColumnCount = cols;
            _subplotGrid.RowCount = rows;
            _subplotGrid.ColumnStyles.Clear();
            _subplotGrid.RowStyles.Clear();
            for (int c = 0; c < cols; c++) _subplotGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int r = 0; r < rows; r++) _subplotGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));

            _df.GetOrBuildGroupBucketIndex(out string[] allGroups);
            bool throughOrigin = _cmbFitModel.SelectedItem?.ToString() == "通過原點";

            for (int idx = 0; idx < plots.Count; idx++)
            {
                var (mos, item) = plots[idx];
                FormsPlot fp = new FormsPlot { Dock = DockStyle.Fill };
                var plt = fp.Plot;

                var sub = _lastResults.Where(p => p.Mos == mos && p.Item == item).ToList();
                List<string> coeffLines = new List<string>();
                bool xLog = _chkXLog.Checked;
                bool yLog = _chkYLog.Checked;
                double yTop = double.NegativeInfinity;
                double xLeft = double.PositiveInfinity;

                for (int g = 0; g < allGroups.Length; g++)
                {
                    string gName = allGroups[g];
                    if (!activeGroups.Contains(gName)) continue;

                    var gPts = sub.Where(p => p.Group == gName).OrderBy(p => p.X).ToList();
                    if (gPts.Count == 0) continue;

                    var plotXs = new List<double>();
                    var plotYs = new List<double>();
                    foreach (var pt in gPts)
                    {
                        if (xLog && pt.X <= 0) continue;
                        if (yLog && pt.Sigma <= 0) continue;
                        double px = xLog ? Math.Log10(pt.X) : pt.X;
                        double py = yLog ? Math.Log10(pt.Sigma) : pt.Sigma;
                        plotXs.Add(px);
                        plotYs.Add(py);
                    }
                    if (plotXs.Count == 0) continue;

                    double[] xs = plotXs.ToArray();
                    double[] ys = plotYs.ToArray();
                    xLeft = Math.Min(xLeft, xs.Min());
                    yTop = Math.Max(yTop, ys.Max());

                    string hex = _state.GetGroupColorHex(gName, g);
                    ScottPlot.Color spColor = ScottPlot.Color.FromHex(hex);

                    var sp = plt.Add.Scatter(xs, ys);
                    sp.Color = spColor;
                    sp.MarkerSize = 6;
                    sp.LineWidth = _chkConnect.Checked ? 1.5f : 0f;
                    sp.LegendText = gName;

                    if (_chkFitEnabled.Checked)
                    {
                        MmFitRecord fit = MismatchEngine.FitMmCoefficient(gName, mos, item, gPts, throughOrigin);
                        if (!double.IsNaN(fit.Coefficient))
                        {
                            double rawX0 = gPts.Min(p => p.X);
                            double rawX1 = gPts.Max(p => p.X);
                            const int samples = 30;
                            var lx = new List<double>();
                            var ly = new List<double>();
                            for (int si = 0; si <= samples; si++)
                            {
                                double rx = rawX0 + (rawX1 - rawX0) * si / samples;
                                double ry = fit.Coefficient * rx + fit.Intercept;
                                if (xLog && rx <= 0) continue;
                                if (yLog && ry <= 0) continue;
                                lx.Add(xLog ? Math.Log10(rx) : rx);
                                ly.Add(yLog ? Math.Log10(ry) : ry);
                            }
                            if (lx.Count >= 2)
                            {
                                var line = plt.Add.ScatterLine(lx.ToArray(), ly.ToArray());
                                line.Color = spColor;
                                line.LineWidth = 1.6f;
                                line.LinePattern = ScottPlot.LinePattern.Dashed;
                            }

                            string lineStr = $"{gName}: {fit.CoefficientName}={fit.Coefficient:G3} {fit.CoefficientUnit}";
                            if (!throughOrigin) lineStr += $", b={fit.Intercept:G3}";
                            if (!double.IsNaN(fit.R2)) lineStr += $", R²={fit.R2:F3}";
                            coeffLines.Add(lineStr);
                        }
                    }
                }

                if (_chkFitBox.Checked && coeffLines.Count > 0 && !double.IsInfinity(xLeft) && !double.IsInfinity(yTop))
                {
                    var txt = plt.Add.Text(string.Join("\n", coeffLines), xLeft, yTop);
                    txt.LabelFontSize = 9;
                    txt.LabelFontColor = ScottPlot.Colors.Black;
                    txt.LabelBackgroundColor = ScottPlot.Colors.White.WithAlpha(220);
                    txt.LabelBorderColor = ScottPlot.Colors.Gray;
                }

                if (xLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Bottom);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Bottom);
                if (yLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

                string unit = MismatchEngine.VoltageItems.Contains(item) ? "mV" : "%";
                plt.Title($"{_txtTitlePrefix.Text} of {item}, {mos}");
                plt.XLabel(_txtXLabel.Text);
                plt.YLabel($"Sigma(delta {item}) ({unit})");
                plt.ShowLegend();
                plt.Axes.AutoScale();
                fp.Refresh();

                _subplotGrid.Controls.Add(fp, idx % cols, idx / cols);
            }

            _lblStatus.Text = $"完整配對={_pairs.Count}；未配對={_notes.Count}；目前 Sigma 點={_lastResults.Count}；W={wMin:G}～{wMax:G} um；L={lMin:G}～{lMax:G} um；Fit={(_chkFitEnabled.Checked ? _cmbFitModel.Text : "Off")}";
            _subplotGrid.ResumeLayout();
        }

        private void SaveGridPng()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 MM Plot",
                Filter = "PNG Image (*.png)|*.png",
                FileName = "MM_Plot.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            MessageBox.Show(this, "MM 圖片已儲存。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyGridToClipboard()
        {
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            Clipboard.SetImage(bmp);
            MessageBox.Show(this, "MM 圖表已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExportStatisticsCsv()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 MM 統計",
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = "MM_Statistics.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            using StreamWriter sw = new StreamWriter(sfd.FileName, false, new UTF8Encoding(true));
            sw.WriteLine("Group,MOS,Item,Width,Length,X,Sigma,MeanDelta,N,NRaw,NRemoved,Pairs,Source,Unit");
            foreach (var r in _lastResults)
            {
                sw.WriteLine($"{r.Group},{r.Mos},{r.Item},{r.Width:G},{r.Length:G},{r.X:F4},{r.Sigma:G5},{r.MeanDelta:G5},{r.N},{r.NRaw},{r.NRemoved},{r.PairsCount},{r.Source},{r.Unit}");
            }
            MessageBox.Show(this, $"已匯出 MM 統計至:\n{sfd.FileName}", "匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public sealed class CapAnalysisWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly List<CapColumnRecord> _metadata;
        private readonly List<string> _unknownCols;

        // Tab 1: 資料／測試項
        private ComboBox _cmbDevice = null!;
        private ComboBox _cmbOp = null!;
        private ComboBox _cmbXDim = null!;
        private ComboBox _cmbSeries = null!;
        private readonly System.Windows.Forms.Label[] _fixedLabels = new System.Windows.Forms.Label[2];
        private readonly ComboBox[] _fixedCombos = new ComboBox[2];
        private ComboBox _cmbStat = null!;
        private readonly Dictionary<string, CheckBox> _itemChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

        // Tab 2: Group
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);

        // Tab 3: 排版／文字／Tick
        private TextBox _txtRows = null!;
        private TextBox _txtCols = null!;
        private TextBox _txtTitleSize = null!;
        private TextBox _txtLabelSize = null!;
        private TextBox _txtSuptitle = null!;
        private CheckBox _chkGrid = null!;
        private CheckBox _chkXLog = null!;
        private CheckBox _chkExactXTicks = null!;

        // Tab 4: 各項 Y 軸
        private readonly Dictionary<string, (TextBox factor, CheckBox log, CheckBox abs, TextBox min, TextBox max, TextBox label)> _yVars =
            new Dictionary<string, (TextBox, CheckBox, CheckBox, TextBox, TextBox, TextBox)>(StringComparer.OrdinalIgnoreCase);

        // Tab 5: 圖例／線條
        private CheckBox _chkLegend = null!;
        private TextBox _txtLineWidth = null!;
        private TextBox _txtMarkerSize = null!;
        private ComboBox _cmbLineStyle = null!;

        private System.Windows.Forms.Label _lblStatus = null!;
        private TableLayoutPanel _subplotGrid = null!;
        private bool _isUpdating;

        public CapAnalysisWindow(ColumnarDataFrame df, PlotState state)
        {
            _isUpdating = true;
            _df = df;
            _state = state;
            _metadata = CapAnalysisEngine.ParseCapColumns(_df, out _unknownCols);

            Text = "CAP 分析";
            Width = 1280;
            Height = 880;
            MinimumSize = new System.Drawing.Size(960, 650);
            StartPosition = FormStartPosition.CenterParent;

            Panel topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 255,
                Padding = new Padding(6)
            };

            TabControl notebook = new TabControl
            {
                Dock = DockStyle.Top,
                Height = 205
            };

            // Tab 1: 資料／測試項 (matching cap_analysis.py)
            TabPage tabData = new TabPage("資料／測試項");
            TableLayoutPanel gData = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 8,
                RowCount = 4,
                Padding = new Padding(6)
            };
            for (int c = 0; c < 8; c++) gData.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            gData.Controls.Add(new System.Windows.Forms.Label { Text = "MOS:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) }, 0, 0);
            _cmbDevice = new ComboBox { Width = 75, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
            _cmbDevice.Items.AddRange(new object[] { "N", "P" });
            _cmbDevice.SelectedIndex = 0;
            _cmbDevice.SelectedIndexChanged += (_, _) => OnDimensionChanged();
            gData.Controls.Add(_cmbDevice, 1, 0);

            gData.Controls.Add(new System.Windows.Forms.Label { Text = "測試鍵:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) }, 2, 0);
            _cmbOp = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
            _cmbOp.Items.AddRange(new object[] { "非 OP", "OP" });
            _cmbOp.SelectedIndex = 0;
            _cmbOp.SelectedIndexChanged += (_, _) => OnDimensionChanged();
            gData.Controls.Add(_cmbOp, 3, 0);

            gData.Controls.Add(new System.Windows.Forms.Label { Text = "X 軸:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) }, 4, 0);
            _cmbXDim = new ComboBox { Width = 85, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
            _cmbXDim.Items.AddRange(CapAnalysisEngine.CapDims);
            _cmbXDim.SelectedItem = "L";
            _cmbXDim.SelectedIndexChanged += (_, _) => OnDimensionChanged();
            gData.Controls.Add(_cmbXDim, 5, 0);

            gData.Controls.Add(new System.Windows.Forms.Label { Text = "尺寸系列:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) }, 6, 0);
            _cmbSeries = new ComboBox { Width = 155, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
            _cmbSeries.Items.AddRange(new object[] { "LV系列 11/12/13", "IO系列 21/22/23" });
            _cmbSeries.SelectedIndex = 0;
            _cmbSeries.SelectedIndexChanged += (_, _) => OnDimensionChanged();
            gData.Controls.Add(_cmbSeries, 7, 0);

            // Row 1: 固定 dim 0, 固定 dim 1, 統計 mode
            for (int i = 0; i < 2; i++)
            {
                _fixedLabels[i] = new System.Windows.Forms.Label { Text = $"固定 Dim{i}:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) };
                _fixedCombos[i] = new ComboBox { Width = 100, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
                int capturedIdx = i;
                _fixedCombos[i].SelectedIndexChanged += (_, _) =>
                {
                    if (_isUpdating) return;
                    if (capturedIdx == 0) RefreshFixedDimensions();
                    Redraw();
                };
                gData.Controls.Add(_fixedLabels[i], i * 2, 1);
                gData.Controls.Add(_fixedCombos[i], i * 2 + 1, 1);
            }

            gData.Controls.Add(new System.Windows.Forms.Label { Text = "統計:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) }, 4, 1);
            _cmbStat = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4) };
            _cmbStat.Items.AddRange(CapAnalysisEngine.StatModes);
            _cmbStat.SelectedIndex = 0;
            _cmbStat.SelectedIndexChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            gData.Controls.Add(_cmbStat, 5, 1);
            gData.SetColumnSpan(_cmbStat, 3);

            // Row 2: 要畫的項目 (C0, Cmin, Cmax, IL)
            FlowLayoutPanel itemFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(2) };
            itemFlow.Controls.Add(new System.Windows.Forms.Label { Text = "要畫的項目：", AutoSize = true, Margin = new Padding(2, 5, 6, 2) });
            foreach (string it in CapAnalysisEngine.CapItems)
            {
                CheckBox cb = new CheckBox { Text = it, Checked = true, AutoSize = true, Margin = new Padding(6, 3, 8, 2) };
                cb.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
                _itemChecks[it] = cb;
                itemFlow.Controls.Add(cb);
            }
            gData.Controls.Add(itemFlow, 0, 2);
            gData.SetColumnSpan(itemFlow, 8);

            gData.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "N/P 共用尺寸表；非 OP/OP 不自動相減（2209 非OP Nf=6, OP Nf=8）。本視窗不繼承主圖公式、IQR 或 Log 過濾。",
                AutoSize = true,
                ForeColor = System.Drawing.Color.DimGray,
                Margin = new Padding(4)
            }, 0, 3);
            tabData.Controls.Add(gData);

            // Tab 2: Group
            TabPage tabGroup = new TabPage("Group");
            Panel pGrp = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
            FlowLayoutPanel grpBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32 };
            Button btnAllG = new Button { Text = "全選", Width = 65, Height = 25 };
            btnAllG.Click += (_, _) => SetAllGroups(true);
            Button btnNoG = new Button { Text = "全取消", Width = 65, Height = 25 };
            btnNoG.Click += (_, _) => SetAllGroups(false);
            grpBtns.Controls.AddRange(new Control[] { btnAllG, btnNoG });

            FlowLayoutPanel grpFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int i = 0; i < groups.Length; i++)
            {
                string g = groups[i];
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    ForeColor = PaletteEditorDialog.ParseHexToDrawingColor(_state.GetGroupColorHex(g, i)),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold),
                    Margin = new Padding(8, 4, 8, 4)
                };
                cb.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }
            pGrp.Controls.Add(grpFlow);
            pGrp.Controls.Add(grpBtns);
            tabGroup.Controls.Add(pGrp);

            // Tab 3: 排版／文字／Tick
            TabPage tabStyle = new TabPage("排版／文字／Tick");
            FlowLayoutPanel styleFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(10) };
            _txtRows = AddLabeledText(styleFlow, "Rows:", "2", 45);
            _txtCols = AddLabeledText(styleFlow, "Columns:", "2", 45);
            _txtTitleSize = AddLabeledText(styleFlow, "標題字體:", "14", 45);
            _txtLabelSize = AddLabeledText(styleFlow, "軸標籤字體:", "12", 45);
            _txtSuptitle = AddLabeledText(styleFlow, "總標題(空白=自動):", "", 180);
            _chkGrid = new CheckBox { Text = "主要格線", Checked = true, AutoSize = true, Margin = new Padding(8, 5, 6, 2) };
            _chkXLog = new CheckBox { Text = "Log X", Checked = false, AutoSize = true, Margin = new Padding(8, 5, 6, 2) };
            _chkExactXTicks = new CheckBox { Text = "X 刻度使用實際尺寸", Checked = true, AutoSize = true, Margin = new Padding(8, 5, 6, 2) };
            _chkGrid.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            _chkXLog.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            _chkExactXTicks.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            styleFlow.Controls.AddRange(new Control[] { _chkGrid, _chkXLog, _chkExactXTicks });
            tabStyle.Controls.Add(styleFlow);

            // Tab 4: 各項 Y 軸
            TabPage tabAxis = new TabPage("各項 Y 軸");
            TableLayoutPanel axisGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 7,
                RowCount = 5,
                Padding = new Padding(8)
            };
            string[] headers = { "項目", "倍率", "Log Y", "絕對值", "Y 下限", "Y 上限", "Y 標籤（空白=項目）" };
            for (int c = 0; c < headers.Length; c++)
            {
                axisGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                axisGrid.Controls.Add(new System.Windows.Forms.Label { Text = headers[c], AutoSize = true, Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold), Margin = new Padding(6, 2, 6, 4) }, c, 0);
            }
            for (int r = 0; r < CapAnalysisEngine.CapItems.Length; r++)
            {
                string item = CapAnalysisEngine.CapItems[r];
                axisGrid.Controls.Add(new System.Windows.Forms.Label { Text = item, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 4, 6, 2) }, 0, r + 1);
                TextBox tbFac = new TextBox { Text = "1", Width = 70, Margin = new Padding(4, 2, 4, 2) };
                CheckBox cbLog = new CheckBox { Checked = (item == "IL"), AutoSize = true, Margin = new Padding(12, 4, 4, 2) };
                CheckBox cbAbs = new CheckBox { Checked = (item == "IL"), AutoSize = true, Margin = new Padding(12, 4, 4, 2) };
                TextBox tbMin = new TextBox { Text = "", Width = 75, Margin = new Padding(4, 2, 4, 2) };
                TextBox tbMax = new TextBox { Text = "", Width = 75, Margin = new Padding(4, 2, 4, 2) };
                TextBox tbLbl = new TextBox { Text = "", Width = 160, Margin = new Padding(4, 2, 4, 2) };
                cbLog.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
                cbAbs.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
                _yVars[item] = (tbFac, cbLog, cbAbs, tbMin, tbMax, tbLbl);

                axisGrid.Controls.Add(tbFac, 1, r + 1);
                axisGrid.Controls.Add(cbLog, 2, r + 1);
                axisGrid.Controls.Add(cbAbs, 3, r + 1);
                axisGrid.Controls.Add(tbMin, 4, r + 1);
                axisGrid.Controls.Add(tbMax, 5, r + 1);
                axisGrid.Controls.Add(tbLbl, 6, r + 1);
            }
            tabAxis.Controls.Add(axisGrid);

            // Tab 5: 圖例／線條
            TabPage tabLegend = new TabPage("圖例／線條");
            FlowLayoutPanel legFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(10) };
            _chkLegend = new CheckBox { Text = "顯示圖例", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 10, 2) };
            _chkLegend.CheckedChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            legFlow.Controls.Add(_chkLegend);
            _txtLineWidth = AddLabeledText(legFlow, "線寬:", "1.8", 55);
            _txtMarkerSize = AddLabeledText(legFlow, "Marker 大小:", "6", 55);
            legFlow.Controls.Add(new System.Windows.Forms.Label { Text = "線型:", AutoSize = true, Margin = new Padding(6, 6, 2, 2) });
            _cmbLineStyle = new ComboBox { Width = 80, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbLineStyle.Items.AddRange(new object[] { "-", "--", ":", "None" });
            _cmbLineStyle.SelectedIndex = 0;
            _cmbLineStyle.SelectedIndexChanged += (_, _) => { if (!_isUpdating) Redraw(); };
            legFlow.Controls.Add(_cmbLineStyle);
            tabLegend.Controls.Add(legFlow);

            notebook.TabPages.AddRange(new[] { tabData, tabGroup, tabStyle, tabAxis, tabLegend });

            // Actions bar below tabs: [Redraw] [儲存圖片] [複製圖片] StatusLabel
            FlowLayoutPanel actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 38,
                Padding = new Padding(4)
            };
            Button btnRedraw = new Button { Text = "Redraw", Width = 85, Height = 27, Margin = new Padding(2, 0, 6, 0) };
            btnRedraw.Click += (_, _) => Redraw();
            Button btnSave = new Button { Text = "儲存圖片", Width = 90, Height = 27, Margin = new Padding(2, 0, 6, 0) };
            btnSave.Click += (_, _) => SaveGridPng();
            Button btnCopy = new Button { Text = "複製圖片", Width = 90, Height = 27, Margin = new Padding(2, 0, 12, 0) };
            btnCopy.Click += (_, _) => CopyGridToClipboard();
            _lblStatus = new System.Windows.Forms.Label { Text = "正在建立 CAP 圖表...", AutoSize = true, Margin = new Padding(6, 6, 4, 2), ForeColor = System.Drawing.Color.DarkSlateBlue };
            actions.Controls.AddRange(new Control[] { btnRedraw, btnSave, btnCopy, _lblStatus });

            topPanel.Controls.Add(actions);
            topPanel.Controls.Add(notebook);

            _subplotGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(6)
            };

            Controls.Add(_subplotGrid);
            Controls.Add(topPanel);

            RefreshFixedDimensions();
            _isUpdating = false;
            Redraw();
        }

        private static TextBox AddLabeledText(FlowLayoutPanel parent, string label, string defVal, int width)
        {
            parent.Controls.Add(new System.Windows.Forms.Label { Text = label, AutoSize = true, Margin = new Padding(6, 6, 2, 2) });
            TextBox tb = new TextBox { Text = defVal, Width = width, Margin = new Padding(2, 3, 8, 2) };
            parent.Controls.Add(tb);
            return tb;
        }

        private void SetAllGroups(bool check)
        {
            _isUpdating = true;
            foreach (var cb in _groupChecks.Values) cb.Checked = check;
            _isUpdating = false;
            Redraw();
        }

        private void OnDimensionChanged()
        {
            if (_isUpdating) return;
            RefreshFixedDimensions();
            Redraw();
        }

        private List<CapColumnRecord> GetSeriesMetadata()
        {
            string series = _cmbSeries.SelectedItem?.ToString() ?? "LV系列 11/12/13";
            string prefix = series.Contains("21/22/23") ? "2" : "1";
            return _metadata.Where(m => m.Testkey.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        }

        private void RefreshFixedDimensions()
        {
            _isUpdating = true;
            try
            {
                string xdim = _cmbXDim.SelectedItem?.ToString() ?? "L";
                string[] fixedDims = CapAnalysisEngine.CapDims.Where(d => d != xdim).ToArray();
                string dev = _cmbDevice.SelectedItem?.ToString() ?? "N";
                bool isOp = (_cmbOp.SelectedItem?.ToString() == "OP");

                var meta = GetSeriesMetadata().Where(m => m.Device == dev && m.IsOp == isOp).ToList();

                for (int i = 0; i < 2; i++)
                {
                    string dim = fixedDims[i];
                    _fixedLabels[i].Text = $"固定 {dim}:";
                    var vals = meta.Select(m => CapAnalysisEngine.GetDimensionValue(m, dim)).Distinct().OrderBy(v => v).ToArray();
                    string[] texts = vals.Select(v => v.ToString("G12", CultureInfo.InvariantCulture)).ToArray();

                    string prev = _fixedCombos[i].Text;
                    _fixedCombos[i].Items.Clear();
                    _fixedCombos[i].Items.AddRange(texts);

                    string preferred = dim == "Nfin" ? "12" : (dim == "Nf" ? ( _cmbSeries.Text.Contains("21/22/23") ? "8" : "6") : "0.18");
                    if (texts.Contains(prev))
                        _fixedCombos[i].SelectedItem = prev;
                    else if (texts.Contains(preferred))
                        _fixedCombos[i].SelectedItem = preferred;
                    else if (texts.Length > 0)
                        _fixedCombos[i].SelectedIndex = 0;

                    if (double.TryParse(_fixedCombos[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double chosen))
                    {
                        meta = meta.Where(m => Math.Abs(CapAnalysisEngine.GetDimensionValue(m, dim) - chosen) < 1e-6).ToList();
                    }
                }
            }
            finally
            {
                _isUpdating = false;
            }
        }

        private void Redraw()
        {
            _subplotGrid.SuspendLayout();
            _subplotGrid.Controls.Clear();

            List<string> items = CapAnalysisEngine.CapItems.Where(it => _itemChecks.TryGetValue(it, out var cb) && cb.Checked).ToList();
            List<string> activeGroups = _groupChecks.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();

            if (items.Count == 0 || activeGroups.Count == 0)
            {
                _lblStatus.Text = "請至少勾選一個測試項目與一個 Group。";
                _subplotGrid.ResumeLayout();
                return;
            }

            int rows = int.TryParse(_txtRows.Text, out int rVal) ? Math.Clamp(rVal, 1, 8) : 2;
            int cols = int.TryParse(_txtCols.Text, out int cVal) ? Math.Clamp(cVal, 1, 8) : 2;
            if (rows * cols < items.Count)
            {
                rows = (int)Math.Ceiling(items.Count / (double)cols);
                _txtRows.Text = rows.ToString();
            }

            string xdim = _cmbXDim.SelectedItem?.ToString() ?? "L";
            string[] fixedDims = CapAnalysisEngine.CapDims.Where(d => d != xdim).ToArray();
            string dev = _cmbDevice.SelectedItem?.ToString() ?? "N";
            bool isOp = (_cmbOp.SelectedItem?.ToString() == "OP");

            var meta = GetSeriesMetadata().Where(m => m.Device == dev && m.IsOp == isOp && items.Contains(m.Item)).ToList();
            List<string> fixedTexts = new List<string>();
            for (int i = 0; i < 2; i++)
            {
                string dim = fixedDims[i];
                if (double.TryParse(_fixedCombos[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fv))
                {
                    fixedTexts.Add($"{dim}={fv:G}");
                    meta = meta.Where(m => Math.Abs(CapAnalysisEngine.GetDimensionValue(m, dim) - fv) < 1e-6).ToList();
                }
            }

            // Check duplicate (item, xdim) — e.g. OP 2201 and OP 2209 both having (16, 0.18, 8)
            var dupCheck = meta.GroupBy(m => (m.Item, X: CapAnalysisEngine.GetDimensionValue(m, xdim))).FirstOrDefault(g => g.Count() > 1);
            if (dupCheck != null)
            {
                string dupKeys = string.Join(", ", dupCheck.Select(m => m.Testkey).Distinct());
                _lblStatus.Text = $"未完成繪圖：同一項目 ({dupCheck.Key.Item})、同一 X 尺寸 ({dupCheck.Key.X:G}) 對應多個欄位 (Testkey: {dupKeys})；不自動合併。";
                _subplotGrid.ResumeLayout();
                return;
            }

            if (meta.Count == 0)
            {
                _lblStatus.Text = "目前條件沒有對應的 CAP 欄位。";
                _subplotGrid.ResumeLayout();
                return;
            }

            CapAggMode aggMode = _cmbStat.SelectedIndex switch
            {
                1 => CapAggMode.SiteMedian,
                2 => CapAggMode.SiteMean,
                _ => CapAggMode.WaferMedianThenGroupMedian
            };

            List<CapTrendPoint> trends = CapAnalysisEngine.ComputeCapTrends(_df, meta, xdim, aggMode);
            double[] xValues = meta.Select(m => CapAnalysisEngine.GetDimensionValue(m, xdim)).Distinct().OrderBy(x => x).ToArray();

            _subplotGrid.ColumnCount = cols;
            _subplotGrid.RowCount = rows;
            _subplotGrid.ColumnStyles.Clear();
            _subplotGrid.RowStyles.Clear();
            for (int c = 0; c < cols; c++) _subplotGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cols));
            for (int r = 0; r < rows; r++) _subplotGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / nrows_safe(rows)));

            _df.GetOrBuildGroupBucketIndex(out string[] allGroups);
            float lw = float.TryParse(_txtLineWidth.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float lwf) ? lwf : 1.8f;
            float ms = float.TryParse(_txtMarkerSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float msf) ? msf : 6f;
            string lineStyle = _cmbLineStyle.SelectedItem?.ToString() ?? "-";
            int plottedPoints = 0;

            for (int idx = 0; idx < items.Count; idx++)
            {
                string item = items[idx];
                var yCfg = _yVars[item];
                double factor = double.TryParse(yCfg.factor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fv) ? fv : 1.0;
                bool useLog = yCfg.log.Checked;
                bool useAbs = yCfg.abs.Checked;

                FormsPlot fp = new FormsPlot { Dock = DockStyle.Fill };
                var plt = fp.Plot;

                for (int g = 0; g < allGroups.Length; g++)
                {
                    string gName = allGroups[g];
                    if (!activeGroups.Contains(gName)) continue;

                    List<double> xs = new List<double>();
                    List<double> ys = new List<double>();

                    foreach (double xv in xValues)
                    {
                        CapTrendPoint? pt = trends.Find(t => t.Item == item && t.Group == gName && Math.Abs(t.X - xv) < 1e-6);
                        if (pt == null || double.IsNaN(pt.Value) || double.IsInfinity(pt.Value))
                            continue;

                        double yVal = pt.Value * factor;
                        if (useAbs) yVal = Math.Abs(yVal);
                        if (useLog)
                        {
                            if (yVal <= 0) continue;
                            yVal = Math.Log10(yVal);
                        }
                        double plotX = _chkXLog.Checked && xv > 0 ? Math.Log10(xv) : xv;
                        xs.Add(plotX);
                        ys.Add(yVal);
                        plottedPoints++;
                    }

                    if (xs.Count == 0) continue;
                    string hex = _state.GetGroupColorHex(gName, g);
                    var sp = plt.Add.Scatter(xs.ToArray(), ys.ToArray());
                    sp.Color = ScottPlot.Color.FromHex(hex);
                    sp.LineWidth = lineStyle == "None" ? 0f : lw;
                    sp.MarkerSize = ms;
                    if (lineStyle == "--") sp.LinePattern = ScottPlot.LinePattern.Dashed;
                    else if (lineStyle == ":") sp.LinePattern = ScottPlot.LinePattern.Dotted;
                    sp.LegendText = gName;
                }

                if (_chkXLog.Checked)
                {
                    ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Bottom);
                }
                else if (_chkExactXTicks.Checked && xValues.Length > 0)
                {
                    ScottPlot.Tick[] ticks = xValues.Select(v => new ScottPlot.Tick(v, v.ToString("G", CultureInfo.InvariantCulture))).ToArray();
                    plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);
                }

                if (useLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

                float titleFs = float.TryParse(_txtTitleSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float tfs) ? Math.Max(6f, tfs) : 14f;
                float labelFs = float.TryParse(_txtLabelSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float lfs) ? Math.Max(6f, lfs) : 12f;
                string sup = _txtSuptitle.Text.Trim();
                string titleStr = string.IsNullOrEmpty(sup)
                    ? $"{item} ({string.Join(", ", fixedTexts)})"
                    : $"{sup} - {item} ({string.Join(", ", fixedTexts)})";

                string yLabel = string.IsNullOrWhiteSpace(yCfg.label.Text) ? item : yCfg.label.Text.Trim();
                plt.Title(titleStr);
                plt.XLabel(xdim);
                plt.YLabel(yLabel);
                plt.Axes.Title.Label.FontSize = titleFs;
                plt.Axes.Bottom.Label.FontSize = labelFs;
                plt.Axes.Left.Label.FontSize = labelFs;
                plt.Grid.IsVisible = _chkGrid.Checked;
                if (_chkLegend.Checked) plt.ShowLegend();
                plt.Axes.AutoScale();

                if (double.TryParse(yCfg.min.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double yMinVal) &&
                    double.TryParse(yCfg.max.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double yMaxVal) &&
                    yMaxVal > yMinVal)
                {
                    if (!useLog || (yMinVal > 0 && yMaxVal > 0))
                    {
                        plt.Axes.SetLimitsY(useLog ? Math.Log10(yMinVal) : yMinVal, useLog ? Math.Log10(yMaxVal) : yMaxVal);
                    }
                }

                fp.Refresh();
                _subplotGrid.Controls.Add(fp, idx % cols, idx / cols);
            }

            _lblStatus.Text = $"{_cmbStat.Text}｜{activeGroups.Count} Groups｜{plottedPoints} 個統計點｜{_cmbSeries.Text}｜{(_cmbDevice.Text == "N" ? "NMOS" : "PMOS")}｜{_cmbOp.Text}";
            _subplotGrid.ResumeLayout();
        }

        private static int nrows_safe(int r) => Math.Max(1, r);

        private void SaveGridPng()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 CAP 圖片",
                Filter = "PNG Image (*.png)|*.png",
                FileName = "CAP_Trend.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            _lblStatus.Text = $"已儲存：{sfd.FileName}";
        }

        private void CopyGridToClipboard()
        {
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            Clipboard.SetImage(bmp);
            MessageBox.Show(this, "CAP 圖表已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
