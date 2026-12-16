using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using RptPlotterCs.Analysis;
using RptPlotterCs.Core;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    public sealed class WellIsolationWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly Dictionary<string, Dictionary<string, List<WellIsoItem>>> _index;
        private readonly ComboBox _cmbRule;
        private readonly TabControl _nb;
        private readonly TabPage _tabChart;
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly ComboBox _cmbStatMode;
        private readonly CheckBox _chkAbs;
        private readonly CheckBox _chkSplitByHue;
        private readonly CheckBox _chkConnectMedian;
        private readonly CheckBox _chkShowBoxes;
        private readonly CheckBox _chkStatN;
        private readonly CheckBox _chkStatMed;
        private readonly CheckBox _chkStatStd;
        private readonly NumericUpDown _numStatYPct;
        private readonly NumericUpDown _numStatFont;
        private readonly NumericUpDown _numXRot;
        private readonly CheckBox _chkWrapXLabel;
        private readonly Dictionary<string, CheckBox> _measureChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> _logChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TextBox> _specBoxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        private readonly TableLayoutPanel _subplotGrid;
        private readonly DataGridView _statGrid;
        private bool _isInitializing;

        public WellIsolationWindow(ColumnarDataFrame df, PlotState state)
        {
            _isInitializing = true;
            _df = df;
            _state = state;
            _index = DeviceAndWellEngine.BuildWellIsoIndex(_df);

            Text = "Well Isolation 分析";
            Width = 1320;
            Height = 890;
            StartPosition = FormStartPosition.CenterParent;

            FlowLayoutPanel topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(8, 6, 8, 4),
                BackColor = System.Drawing.Color.FromArgb(245, 247, 250)
            };
            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "選擇 Rule:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbRule = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 8, 2) };
            foreach (string r in _index.Keys.OrderBy(k => k))
                _cmbRule.Items.Add(r);
            if (_cmbRule.Items.Count > 0) _cmbRule.SelectedIndex = 0;
            _cmbRule.SelectedIndexChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            topBar.Controls.Add(_cmbRule);

            Button btnRedraw = new Button
            {
                Text = "套用並查看圖表",
                Width = 115,
                Height = 27,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 2, 4, 2)
            };
            btnRedraw.Click += (_, _) => { _nb.SelectedTab = _tabChart; RefreshAll(); };
            topBar.Controls.Add(btnRedraw);

            Button btnSaveImg = new Button { Text = "儲存圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnSaveImg.Click += (_, _) => SaveSubplotGridPng();
            topBar.Controls.Add(btnSaveImg);

            Button btnCopyImg = new Button { Text = "複製圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnCopyImg.Click += (_, _) => CopySubplotGridToClipboard();
            topBar.Controls.Add(btnCopyImg);

            Button btnCopyTable = new Button { Text = "複製統計表", Width = 95, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnCopyTable.Click += (_, _) => CopyStatsTable();
            topBar.Controls.Add(btnCopyTable);

            _nb = new TabControl { Dock = DockStyle.Fill };
            _tabChart = new TabPage("圖表");
            TabPage tabGroups = new TabPage("Group 選擇");
            TabPage tabSettings = new TabPage("繪圖設定");
            TabPage tabSpec = new TabPage("SPEC 設定");

            // Tab 1: 圖表 (Multi-subplot grid + bottom 統計摘要表)
            GroupBox tableFrame = new GroupBox
            {
                Text = "統計摘要表",
                Dock = DockStyle.Bottom,
                Height = 190,
                Padding = new Padding(6)
            };
            _statGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
            string[] cols = { "Rule", "Measure", "Group", "X", "N", "Mean", "Median", "Std", "Min", "Max" };
            foreach (string c in cols) _statGrid.Columns.Add(c, c);
            tableFrame.Controls.Add(_statGrid);

            _subplotGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(4)
            };
            _tabChart.Controls.Add(_subplotGrid);
            _tabChart.Controls.Add(tableFrame);

            // Tab 2: Group 選擇 (with 全選 / 全不選 + colored labels matching well_isolation.py)
            Panel grpContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
            FlowLayoutPanel grpBtnBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
            Button btnSelAll = new Button { Text = "全選", Width = 72, Height = 26 };
            btnSelAll.Click += (_, _) => SetAllGroups(true);
            Button btnSelNone = new Button { Text = "全不選", Width = 72, Height = 26 };
            btnSelNone.Click += (_, _) => SetAllGroups(false);
            grpBtnBar.Controls.AddRange(new Control[] { btnSelAll, btnSelNone });

            FlowLayoutPanel grpFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = true,
                Padding = new Padding(6),
                AutoScroll = true
            };
            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int gi = 0; gi < groups.Length; gi++)
            {
                string g = groups[gi];
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    ForeColor = PaletteEditorDialog.ParseHexToDrawingColor(_state.GetGroupColorHex(g, gi)),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 9f, System.Drawing.FontStyle.Bold),
                    Margin = new Padding(6)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }
            grpContainer.Controls.Add(grpFlow);
            grpContainer.Controls.Add(grpBtnBar);
            tabGroups.Controls.Add(grpContainer);

            // Tab 3: 繪圖設定 (matching well_isolation.py: Boxplot, split_by_hue, connect_median, stats text, X label rot/wrap)
            FlowLayoutPanel setOuter = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(12)
            };

            FlowLayoutPanel rowMode = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            rowMode.Controls.Add(new System.Windows.Forms.Label { Text = "統計方式:", AutoSize = true, Margin = new Padding(2, 6, 4, 2) });
            _cmbStatMode = new ComboBox { Width = 100, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 10, 2) };
            _cmbStatMode.Items.AddRange(new object[] { "median", "mean" });
            _cmbStatMode.SelectedIndex = 0;
            _cmbStatMode.SelectedIndexChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowMode.Controls.Add(_cmbStatMode);

            _chkAbs = new CheckBox { Text = "取絕對值 (|Y|)", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _chkShowBoxes = new CheckBox { Text = "繪製 Boxplot", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _chkSplitByHue = new CheckBox { Text = "依 Group 分區顯示", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _chkConnectMedian = new CheckBox { Text = "Median 連線", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _chkAbs.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkShowBoxes.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkSplitByHue.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkConnectMedian.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowMode.Controls.AddRange(new Control[] { _chkAbs, _chkShowBoxes, _chkSplitByHue, _chkConnectMedian });
            setOuter.Controls.Add(rowMode);

            FlowLayoutPanel rowXOpt = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 2) };
            rowXOpt.Controls.Add(new System.Windows.Forms.Label { Text = "X 軸 Label 旋轉角度:", AutoSize = true, Margin = new Padding(2, 6, 4, 2) });
            _numXRot = new NumericUpDown { Minimum = 0, Maximum = 90, Increment = 5, Value = 45, Width = 55, Margin = new Padding(2, 3, 10, 2) };
            _numXRot.ValueChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkWrapXLabel = new CheckBox { Text = "X Label 換行顯示", Checked = false, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _chkWrapXLabel.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowXOpt.Controls.AddRange(new Control[] { _numXRot, _chkWrapXLabel });
            setOuter.Controls.Add(rowXOpt);

            FlowLayoutPanel rowStats = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 2) };
            rowStats.Controls.Add(new System.Windows.Forms.Label { Text = "圖上統計資訊:", AutoSize = true, Margin = new Padding(2, 6, 6, 2) });
            _chkStatN = new CheckBox { Text = "N", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
            _chkStatMed = new CheckBox { Text = "Med", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
            _chkStatStd = new CheckBox { Text = "Std", Checked = false, AutoSize = true, Margin = new Padding(4, 5, 12, 2) };
            _chkStatN.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkStatMed.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            _chkStatStd.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowStats.Controls.AddRange(new Control[] { _chkStatN, _chkStatMed, _chkStatStd });

            rowStats.Controls.Add(new System.Windows.Forms.Label { Text = "Y 位置(%):", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _numStatYPct = new NumericUpDown { Minimum = 0, Maximum = 100, Value = 3, Width = 52, Margin = new Padding(2, 3, 10, 2) };
            _numStatYPct.ValueChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowStats.Controls.Add(_numStatYPct);

            rowStats.Controls.Add(new System.Windows.Forms.Label { Text = "字體(pt):", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _numStatFont = new NumericUpDown { Minimum = 6, Maximum = 20, Value = 8, Width = 50, Margin = new Padding(2, 3, 6, 2) };
            _numStatFont.ValueChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
            rowStats.Controls.Add(_numStatFont);
            setOuter.Controls.Add(rowStats);

            TableLayoutPanel measGrid = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = DeviceAndWellEngine.WellMeasures.Length,
                AutoSize = true,
                Margin = new Padding(0, 8, 0, 4)
            };
            for (int i = 0; i < DeviceAndWellEngine.WellMeasures.Length; i++)
            {
                string m = DeviceAndWellEngine.WellMeasures[i];
                CheckBox cbShow = new CheckBox { Text = $"顯示 {m}", Checked = true, AutoSize = true, Margin = new Padding(4, 3, 16, 3) };
                CheckBox cbLog = new CheckBox { Text = $"{m} Log 軸", Checked = (m != "BVD"), AutoSize = true, Margin = new Padding(4, 3, 8, 3) };
                cbShow.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
                cbLog.CheckedChanged += (_, _) => { if (!_isInitializing) RefreshAll(); };
                _measureChecks[m] = cbShow;
                _logChecks[m] = cbLog;
                measGrid.Controls.Add(cbShow, 0, i);
                measGrid.Controls.Add(cbLog, 1, i);
            }
            setOuter.Controls.Add(measGrid);
            tabSettings.Controls.Add(setOuter);

            // Tab 4: SPEC 設定
            TableLayoutPanel specGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 7,
                Padding = new Padding(12)
            };
            specGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));
            specGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260f));
            for (int i = 0; i < DeviceAndWellEngine.WellMeasures.Length; i++)
            {
                string m = DeviceAndWellEngine.WellMeasures[i];
                specGrid.Controls.Add(new System.Windows.Forms.Label { Text = $"{m} SPEC (L,T,H):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
                TextBox tb = new TextBox { Width = 220 };
                _specBoxes[m] = tb;
                specGrid.Controls.Add(tb, 1, i);
            }
            tabSpec.Controls.Add(specGrid);

            _nb.TabPages.AddRange(new[] { _tabChart, tabGroups, tabSettings, tabSpec });
            Controls.Add(_nb);
            Controls.Add(topBar);

            _isInitializing = false;
            RefreshAll();
        }

        private void SetAllGroups(bool selected)
        {
            _isInitializing = true;
            foreach (var cb in _groupChecks.Values) cb.Checked = selected;
            _isInitializing = false;
            RefreshAll();
        }

        private void RefreshAll()
        {
            _subplotGrid.SuspendLayout();
            _subplotGrid.Controls.Clear();
            _statGrid.Rows.Clear();

            string rule = _cmbRule.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(rule) || !_index.TryGetValue(rule, out var ruleData))
            {
                _subplotGrid.ResumeLayout();
                return;
            }

            List<string> activeMeasures = DeviceAndWellEngine.WellMeasures
                .Where(m => _measureChecks.TryGetValue(m, out var cb) && cb.Checked && ruleData.ContainsKey(m))
                .ToList();

            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            List<int> activeGroupIdx = new List<int>();
            for (int g = 0; g < groupNames.Length; g++)
            {
                if (!_groupChecks.TryGetValue(groupNames[g], out var cb) || cb.Checked)
                    activeGroupIdx.Add(g);
            }

            if (activeMeasures.Count == 0 || activeGroupIdx.Count == 0)
            {
                _subplotGrid.ResumeLayout();
                return;
            }

            int nPlots = activeMeasures.Count;
            int ncols = Math.Max(1, Math.Min(3, nPlots));
            int nrows = (int)Math.Ceiling(nPlots / (double)ncols);

            _subplotGrid.ColumnCount = ncols;
            _subplotGrid.RowCount = nrows;
            _subplotGrid.ColumnStyles.Clear();
            _subplotGrid.RowStyles.Clear();
            for (int c = 0; c < ncols; c++) _subplotGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ncols));
            for (int r = 0; r < nrows; r++) _subplotGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / nrows));

            bool useMean = _cmbStatMode.SelectedItem?.ToString() == "mean";
            bool useAbs = _chkAbs.Checked;
            bool showBoxes = _chkShowBoxes.Checked;
            bool splitByHue = _chkSplitByHue.Checked;
            bool connectMedian = _chkConnectMedian.Checked;
            bool showN = _chkStatN.Checked;
            bool showMed = _chkStatMed.Checked;
            bool showStd = _chkStatStd.Checked;
            double statYFrac = (double)_numStatYPct.Value / 100.0;
            float statFont = (float)_numStatFont.Value;
            float xRot = (float)_numXRot.Value;
            bool wrapX = _chkWrapXLabel.Checked;

            for (int idx = 0; idx < activeMeasures.Count; idx++)
            {
                string measure = activeMeasures[idx];
                List<WellIsoItem> items = ruleData[measure];
                bool isLog = _logChecks.TryGetValue(measure, out var lcb) && lcb.Checked;

                FormsPlot fp = new FormsPlot { Dock = DockStyle.Fill };
                var plt = fp.Plot;

                var xTicks = new List<ScottPlot.Tick>();
                var statAnnotations = new List<(double xPos, BoxStatsSummary st)>();
                double yMinPlot = double.PositiveInfinity;
                double yMaxPlot = double.NegativeInfinity;

                int nG = activeGroupIdx.Count;
                int nX = items.Count;

                for (int gi = 0; gi < nG; gi++)
                {
                    int g = activeGroupIdx[gi];
                    string gName = groupNames[g];
                    int[] rows = groupBuckets[g];
                    string hex = _state.GetGroupColorHex(gName, g);
                    ScottPlot.Color spColor = ScottPlot.Color.FromHex(hex);

                    List<double> medXs = new List<double>();
                    List<double> medYs = new List<double>();

                    for (int xIdx = 0; xIdx < nX; xIdx++)
                    {
                        WellIsoItem it = items[xIdx];
                        double xPos = splitByHue
                            ? (gi * (nX + 1) + xIdx)
                            : (xIdx + (gi - (nG - 1) / 2.0) * (0.75 / Math.Max(1, nG)));

                        if (splitByHue)
                        {
                            string xLbl = wrapX ? it.XLabel.Replace("/", "\n") : it.XLabel;
                            xTicks.Add(new ScottPlot.Tick(xPos, $"{gName}\n{xLbl}"));
                        }

                        if (!_df.HasDoubleColumn(it.Column)) continue;
                        double[] col = _df.GetDoubleColumn(it.Column);

                        double[] valid = new double[rows.Length];
                        int vc = 0;
                        for (int i = 0; i < rows.Length; i++)
                        {
                            double v = col[rows[i]];
                            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                            if (useAbs) v = Math.Abs(v);
                            if (isLog && v <= 0) continue;
                            valid[vc++] = v;
                        }
                        if (vc == 0) continue;

                        BoxStatsSummary st = QuickStats.ComputeBoxStats(valid.AsSpan(0, vc));
                        double statV = useMean ? st.Mean : st.Median;
                        double plotY = isLog ? Math.Log10(Math.Max(1e-18, statV)) : statV;
                        medXs.Add(xPos);
                        medYs.Add(plotY);

                        double pMin = isLog ? Math.Log10(Math.Max(1e-18, st.WhiskerLow)) : st.WhiskerLow;
                        double pMax = isLog ? Math.Log10(Math.Max(1e-18, st.WhiskerHigh)) : st.WhiskerHigh;
                        yMinPlot = Math.Min(yMinPlot, pMin);
                        yMaxPlot = Math.Max(yMaxPlot, pMax);

                        if (showBoxes)
                        {
                            var box = new ScottPlot.Box
                            {
                                Position = xPos,
                                BoxMin = isLog ? Math.Log10(Math.Max(1e-18, st.Q1)) : st.Q1,
                                BoxMiddle = isLog ? Math.Log10(Math.Max(1e-18, st.Median)) : st.Median,
                                BoxMax = isLog ? Math.Log10(Math.Max(1e-18, st.Q3)) : st.Q3,
                                WhiskerMin = pMin,
                                WhiskerMax = pMax,
                                Width = splitByHue ? 0.55 : Math.Min(0.5, 0.65 / Math.Max(1, nG))
                            };
                            box.FillColor = spColor.WithAlpha(155);
                            box.LineColor = ScottPlot.Colors.Black;
                            box.LineWidth = 1.0f;
                            plt.Add.Box(box);
                        }

                        statAnnotations.Add((xPos, st));

                        _statGrid.Rows.Add(
                            rule,
                            measure,
                            gName,
                            it.XLabel,
                            st.Count.ToString(),
                            FormatStatValue(st.Mean),
                            FormatStatValue(st.Median),
                            FormatStatValue(st.Std),
                            FormatStatValue(st.Min),
                            FormatStatValue(st.Max));
                    }

                    if (medXs.Count > 0)
                    {
                        var sp = plt.Add.Scatter(medXs.ToArray(), medYs.ToArray());
                        sp.Color = spColor;
                        sp.MarkerSize = showBoxes ? 4.5f : 6.0f;
                        sp.LineWidth = connectMedian ? 1.6f : 0f;
                        sp.LegendText = gName;
                    }

                    // Group separator line when split_by_hue is enabled
                    if (splitByHue && gi < nG - 1)
                    {
                        double sepX = gi * (nX + 1) + nX;
                        var vSep = plt.Add.VerticalLine(sepX);
                        vSep.Color = ScottPlot.Colors.Gray.WithAlpha(150);
                        vSep.LineWidth = 1.0f;
                        vSep.LinePattern = ScottPlot.LinePattern.Dashed;
                    }
                }

                if (!splitByHue)
                {
                    for (int i = 0; i < nX; i++)
                    {
                        string xLbl = wrapX ? items[i].XLabel.Replace("/", "\n") : items[i].XLabel;
                        xTicks.Add(new ScottPlot.Tick(i, xLbl));
                    }
                }

                // On-chart stat annotations (N / Med / Std)
                if ((showN || showMed || showStd) && !double.IsInfinity(yMinPlot) && !double.IsInfinity(yMaxPlot))
                {
                    double span = Math.Max(1e-6, yMaxPlot - yMinPlot);
                    double txtY = yMinPlot + statYFrac * span;
                    foreach (var (xp, st) in statAnnotations)
                    {
                        var lines = new List<string>();
                        if (showN) lines.Add($"N={st.Count}");
                        if (showMed) lines.Add($"M={FormatStatValue(st.Median)}");
                        if (showStd) lines.Add($"S={FormatStatValue(st.Std)}");
                        if (lines.Count > 0)
                        {
                            var t = plt.Add.Text(string.Join("\n", lines), xp, txtY);
                            t.LabelFontSize = statFont;
                            t.LabelFontColor = ScottPlot.Colors.Black;
                            t.LabelBackgroundColor = ScottPlot.Colors.White.WithAlpha(180);
                        }
                    }
                }

                // SPEC lines if entered
                if (_specBoxes.TryGetValue(measure, out TextBox? specTb) && !string.IsNullOrWhiteSpace(specTb.Text))
                {
                    var spVals = RptConstants.ParseCommaFloatsKeepNaN(specTb.Text);
                    for (int p = 0; p < Math.Min(3, spVals.Count); p++)
                    {
                        double fv = spVals[p];
                        if (double.IsNaN(fv)) continue;
                        if (useAbs) fv = Math.Abs(fv);
                        if (isLog)
                        {
                            if (fv <= 0) continue;
                            fv = Math.Log10(fv);
                        }
                        var hl = plt.Add.HorizontalLine(fv);
                        hl.Color = ScottPlot.Colors.Red;
                        hl.LineWidth = 1.2f;
                        if (p != 1) hl.LinePattern = ScottPlot.LinePattern.Dashed;
                    }
                }

                if (isLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

                plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(xTicks.ToArray());
                plt.Axes.Bottom.TickLabelStyle.Rotation = xRot;
                plt.Title($"{rule} - {measure}");
                plt.YLabel(measure);
                plt.ShowLegend();
                plt.Axes.AutoScale();
                fp.Refresh();

                _subplotGrid.Controls.Add(fp, idx % ncols, idx / ncols);
            }

            _subplotGrid.ResumeLayout();
        }

        private void SaveSubplotGridPng()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 Well Isolation 圖片",
                Filter = "PNG Image (*.png)|*.png",
                FileName = $"WellIsolation_{_cmbRule.SelectedItem ?? "Rule"}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            MessageBox.Show(this, $"圖片已儲存至：\n{sfd.FileName}", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string FormatStatValue(double val)
        {
            if (double.IsNaN(val) || double.IsInfinity(val)) return "NaN";
            double av = Math.Abs(val);
            if (av > 0 && (av < 1e-3 || av >= 1e5))
                return val.ToString("E3", CultureInfo.InvariantCulture);
            return val.ToString("G4", CultureInfo.InvariantCulture);
        }

        private void CopySubplotGridToClipboard()
        {
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
            _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            Clipboard.SetImage(bmp);
            MessageBox.Show(this, "Well Isolation 圖表已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyStatsTable()
        {
            if (_statGrid.Rows.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            List<string> headers = new List<string>();
            foreach (DataGridViewColumn col in _statGrid.Columns) headers.Add(col.HeaderText);
            sb.AppendLine(string.Join("\t", headers));
            foreach (DataGridViewRow row in _statGrid.Rows)
            {
                List<string> cells = new List<string>();
                foreach (DataGridViewCell cell in row.Cells) cells.Add(Convert.ToString(cell.Value) ?? "");
                sb.AppendLine(string.Join("\t", cells));
            }
            Clipboard.SetText(sb.ToString());
            MessageBox.Show(this, "統計摘要表已複製到剪貼簿！", "複製完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public sealed class NdePlotWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly List<NdeColumnRecord> _records;
        private readonly string[] _fixedKeys = { "nde_mode", "dtype", "W", "L", "Fin_or_Cat" };
        private readonly string[] _sweepKeys = { "SA", "NDEYA", "NDEYB", "NDEXA", "NDEXB", "opV" };
        private readonly Dictionary<string, ComboBox> _combos = new Dictionary<string, ComboBox>(StringComparer.Ordinal);
        private readonly FormsPlot _formsPlot;

        public NdePlotWindow(ColumnarDataFrame df, PlotState state)
        {
            _df = df;
            _state = state;
            _records = DeviceAndWellEngine.ParseNdeColumns(_df);

            Text = "NDE 分析 (留空 1 個參數作為 X 軸)";
            Width = 1160;
            Height = 760;
            StartPosition = FormStartPosition.CenterParent;

            GroupBox ctrl = new GroupBox
            {
                Text = "篩選條件 (SA / NDEYA / NDEYB / NDEXA / NDEXB / opV 請留空其中 1 個作為 X 軸)",
                Dock = DockStyle.Top,
                Height = 98,
                Padding = new Padding(8)
            };

            TableLayoutPanel grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 13,
                RowCount = 2
            };
            for (int c = 0; c < 12; c++)
            {
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            }
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120f));

            // Row 0: Fixed keys
            for (int idx = 0; idx < _fixedKeys.Length; idx++)
            {
                string k = _fixedKeys[idx];
                grid.Controls.Add(new System.Windows.Forms.Label { Text = $"{k}:", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(4, 6, 2, 2) }, idx * 2, 0);
                var vals = _records.Select(r => GetField(r, k)).Distinct(StringComparer.Ordinal).OrderBy(s => s).ToArray();
                ComboBox cb = new ComboBox { Width = 88, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 3, 6, 2) };
                cb.Items.AddRange(vals);
                if (cb.Items.Count > 0) cb.SelectedIndex = 0;
                _combos[k] = cb;
                grid.Controls.Add(cb, idx * 2 + 1, 0);
            }

            // Row 1: Sweep keys (first one defaults to blank "" as X-axis)
            for (int idx = 0; idx < _sweepKeys.Length; idx++)
            {
                string k = _sweepKeys[idx];
                grid.Controls.Add(new System.Windows.Forms.Label { Text = $"{k}:", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(4, 6, 2, 2) }, idx * 2, 1);
                var vals = _records.Select(r => GetField(r, k)).Distinct(StringComparer.Ordinal).OrderBy(s => s).ToList();
                vals.Insert(0, "");
                ComboBox cb = new ComboBox { Width = 88, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(2, 3, 6, 2) };
                cb.Items.AddRange(vals.ToArray());
                cb.SelectedIndex = (idx == 0) ? 0 : (vals.Count > 1 ? 1 : 0);
                _combos[k] = cb;
                grid.Controls.Add(cb, idx * 2 + 1, 1);
            }

            Button btnDraw = new Button
            {
                Text = "繪製 NDE 圖",
                Width = 105,
                Height = 52,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 4, 4, 4)
            };
            btnDraw.Click += (_, _) => DrawNde();
            grid.Controls.Add(btnDraw, 12, 0);
            grid.SetRowSpan(btnDraw, 2);

            ctrl.Controls.Add(grid);

            FlowLayoutPanel bottomBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                Padding = new Padding(8, 4, 8, 4)
            };
            Button btnSave = new Button { Text = "儲存圖片", Width = 95, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnSave.Click += (_, _) => BoxplotWindow.SavePlotImage(_formsPlot, "NDE_Plot");
            Button btnCopy = new Button { Text = "複製到剪貼簿", Width = 110, Height = 28, Margin = new Padding(4, 2, 6, 2) };
            btnCopy.Click += (_, _) => BoxplotWindow.CopyPlotToClipboard(_formsPlot);
            bottomBar.Controls.AddRange(new Control[] { btnSave, btnCopy });

            _formsPlot = new FormsPlot { Dock = DockStyle.Fill };

            Controls.Add(_formsPlot);
            Controls.Add(bottomBar);
            Controls.Add(ctrl);

            DrawNde(silentWarning: true);
        }

        private static string GetField(NdeColumnRecord r, string key)
        {
            return key switch
            {
                "nde_mode" => r.NdeMode,
                "dtype" => r.Dtype,
                "W" => r.W,
                "L" => r.L,
                "Fin_or_Cat" => r.FinOrCat,
                "SA" => r.SA,
                "NDEYA" => r.NDEYA,
                "NDEYB" => r.NDEYB,
                "NDEXA" => r.NDEXA,
                "NDEXB" => r.NDEXB,
                "opV" => r.OpV,
                _ => ""
            };
        }

        private void DrawNde(bool silentWarning = false)
        {
            var plt = _formsPlot.Plot;
            plt.Clear();

            List<string> blankKeys = _sweepKeys.Where(k => string.IsNullOrWhiteSpace(_combos[k].Text)).ToList();
            if (blankKeys.Count != 1)
            {
                if (!silentWarning)
                {
                    MessageBox.Show(this, "請在 SA, NDEYA, NDEYB, NDEXA, NDEXB, opV 中「剛好留空 1 個」作為 X 軸！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                _formsPlot.Refresh();
                return;
            }

            string xKey = blankKeys[0];
            List<NdeColumnRecord> sub = _records.Where(r =>
            {
                foreach (string fk in _fixedKeys)
                {
                    string val = _combos[fk].Text.Trim();
                    if (!string.IsNullOrEmpty(val) && !string.Equals(GetField(r, fk), val, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                foreach (string sk in _sweepKeys)
                {
                    if (sk == xKey) continue;
                    string val = _combos[sk].Text.Trim();
                    if (!string.IsNullOrEmpty(val) && !string.Equals(GetField(r, sk), val, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            }).ToList();

            // If strict fixed+sweep filter yielded 0 because user's dataset has different fixed values for other sweep points, relax non-matching sweep filters
            if (sub.Count == 0)
            {
                sub = _records.Where(r =>
                    string.Equals(r.NdeMode, _combos["nde_mode"].Text.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.Dtype, _combos["dtype"].Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (sub.Count == 0)
            {
                plt.Title("無符合條件的 NDE 欄位");
                _formsPlot.Refresh();
                return;
            }

            sub.Sort((a, b) =>
            {
                double xa = DeviceAndWellEngine.PnumToFloat(GetField(a, xKey));
                double xb = DeviceAndWellEngine.PnumToFloat(GetField(b, xKey));
                return xa.CompareTo(xb);
            });

            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];
                List<double> xs = new List<double>();
                List<double> ys = new List<double>();

                for (int idx = 0; idx < sub.Count; idx++)
                {
                    var rec = sub[idx];
                    if (!_df.HasDoubleColumn(rec.Column)) continue;
                    double[] col = _df.GetDoubleColumn(rec.Column);
                    double[] valid = new double[rows.Length];
                    int vc = 0;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        double v = col[rows[i]];
                        if (!double.IsNaN(v) && !double.IsInfinity(v)) valid[vc++] = v;
                    }
                    if (vc == 0) continue;

                    double med = QuickStats.MedianInPlace(valid.AsSpan(0, vc));
                    double xNum = DeviceAndWellEngine.PnumToFloat(GetField(rec, xKey));
                    xs.Add(double.IsNaN(xNum) ? idx : xNum);
                    ys.Add(med);
                }

                if (xs.Count == 0) continue;
                string hex = _state.GetGroupColorHex(gName, g);
                var sp = plt.Add.Scatter(xs.ToArray(), ys.ToArray());
                sp.Color = ScottPlot.Color.FromHex(hex);
                sp.MarkerSize = 6;
                sp.LineWidth = 1.6f;
                sp.LegendText = gName;
            }

            string dtype = _combos["dtype"].Text;
            plt.Title($"NDE Trend vs. {xKey}");
            plt.XLabel(xKey);
            plt.YLabel(dtype);
            plt.ShowLegend();
            plt.Axes.AutoScale();
            _formsPlot.Refresh();
        }
    }

    public sealed class ThruVccWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly List<ThruVccColumnRecord> _allRecords;
        private readonly CheckBox _chkSramMode;
        private readonly ComboBox _cmbNp;
        private readonly ComboBox _cmbFin;
        private readonly ComboBox _cmbLen;
        private readonly ComboBox _cmbDev;
        private readonly FlowLayoutPanel _itemFlow;
        private readonly Dictionary<string, CheckBox> _itemChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private readonly TableLayoutPanel _subplotGrid;
        private readonly DataGridView _statGrid;
        private bool _isUpdatingCascading;

        public ThruVccWindow(ColumnarDataFrame df, PlotState state)
        {
            _isUpdatingCascading = true;
            _df = df;
            _state = state;
            _allRecords = DeviceAndWellEngine.ParseThruVccAndSramColumns(_df);

            Text = "Thru Vcc 分析";
            Width = 1280;
            Height = 880;
            StartPosition = FormStartPosition.CenterParent;

            FlowLayoutPanel topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 4),
                BackColor = System.Drawing.Color.FromArgb(245, 247, 250)
            };

            bool hasSram = _allRecords.Any(r => r.Mode == "SRAM");
            bool hasNormal = _allRecords.Any(r => r.Mode == "NORMAL");
            _chkSramMode = new CheckBox
            {
                Text = "SRAM Mode",
                Checked = hasSram && !hasNormal,
                AutoSize = true,
                Margin = new Padding(4, 5, 8, 2)
            };
            _chkSramMode.CheckedChanged += (_, _) => { if (!_isUpdatingCascading) RefreshCascading(); };
            topBar.Controls.Add(_chkSramMode);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "N/P / Node:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbNp = new ComboBox { Width = 95, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbNp.SelectedIndexChanged += (_, _) => { if (!_isUpdatingCascading) RefreshCascading(); };
            topBar.Controls.Add(_cmbNp);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Fin / Cell:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbFin = new ComboBox { Width = 115, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbFin.SelectedIndexChanged += (_, _) => { if (!_isUpdatingCascading) RefreshCascading(); };
            topBar.Controls.Add(_cmbFin);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Length:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbLen = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbLen.SelectedIndexChanged += (_, _) => { if (!_isUpdatingCascading) RefreshCascading(); };
            topBar.Controls.Add(_cmbLen);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Device:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbDev = new ComboBox { Width = 105, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbDev.SelectedIndexChanged += (_, _) => { if (!_isUpdatingCascading) RefreshCascading(); };
            topBar.Controls.Add(_cmbDev);

            Button btnRedraw = new Button
            {
                Text = "重繪",
                Width = 75,
                Height = 27,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 2, 4, 2)
            };
            btnRedraw.Click += (_, _) => DrawPlots();
            topBar.Controls.Add(btnRedraw);

            Button btnCopy = new Button { Text = "複製圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnCopy.Click += (_, _) =>
            {
                using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _subplotGrid.Width), Math.Max(1, _subplotGrid.Height));
                _subplotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
                Clipboard.SetImage(bmp);
                MessageBox.Show(this, "Thru Vcc 圖表已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            topBar.Controls.Add(btnCopy);

            // Second bar: 勾選項目
            GroupBox itemBox = new GroupBox
            {
                Text = "勾選項目",
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(6, 2, 6, 2)
            };
            _itemFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            itemBox.Controls.Add(_itemFlow);

            // Bottom table: 統計摘要 (Item, Group, Vcc, N, Median, Mean, Std)
            GroupBox tblBox = new GroupBox
            {
                Text = "統計摘要",
                Dock = DockStyle.Bottom,
                Height = 185,
                Padding = new Padding(6)
            };
            _statGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
            foreach (string c in new[] { "Item", "Group", "Vcc", "N", "Median", "Mean", "Std" })
                _statGrid.Columns.Add(c, c);
            tblBox.Controls.Add(_statGrid);

            _subplotGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(4)
            };

            Controls.Add(_subplotGrid);
            Controls.Add(tblBox);
            Controls.Add(itemBox);
            Controls.Add(topBar);

            _isUpdatingCascading = false;
            RefreshCascading();
        }

        private void RefreshCascading()
        {
            _isUpdatingCascading = true;
            try
            {
                string modeStr = _chkSramMode.Checked ? "SRAM" : "NORMAL";
                var sub = _allRecords.Where(r => r.Mode == modeStr).ToList();
                if (sub.Count == 0) sub = _allRecords.ToList();

                UpdateComboChoices(_cmbNp, sub.Select(r => r.NpType).Distinct().OrderBy(s => s).ToArray());
                sub = sub.Where(r => r.NpType == _cmbNp.Text).ToList();

                UpdateComboChoices(_cmbFin, sub.Select(r => r.Fin).Distinct().OrderBy(s => s).ToArray());
                sub = sub.Where(r => r.Fin == _cmbFin.Text).ToList();

                UpdateComboChoices(_cmbLen, sub.Select(r => r.Length).Distinct().OrderBy(s => s).ToArray());
                sub = sub.Where(r => r.Length == _cmbLen.Text).ToList();

                UpdateComboChoices(_cmbDev, sub.Select(r => r.Device).Distinct().OrderBy(s => s).ToArray());
                sub = sub.Where(r => r.Device == _cmbDev.Text).ToList();

                _itemFlow.Controls.Clear();
                _itemChecks.Clear();
                foreach (string it in sub.Select(r => r.Item).Distinct().OrderBy(s => s))
                {
                    CheckBox cb = new CheckBox
                    {
                        Text = it,
                        Checked = true,
                        AutoSize = true,
                        Margin = new Padding(6, 2, 8, 2)
                    };
                    cb.CheckedChanged += (_, _) => { if (!_isUpdatingCascading) DrawPlots(); };
                    _itemChecks[it] = cb;
                    _itemFlow.Controls.Add(cb);
                }
            }
            finally
            {
                _isUpdatingCascading = false;
            }
            DrawPlots();
        }

        private static void UpdateComboChoices(ComboBox cb, string[] choices)
        {
            string prev = cb.Text;
            cb.Items.Clear();
            cb.Items.AddRange(choices);
            int idx = Array.IndexOf(choices, prev);
            if (idx >= 0) cb.SelectedIndex = idx;
            else if (choices.Length > 0) cb.SelectedIndex = 0;
        }

        private void DrawPlots()
        {
            _subplotGrid.SuspendLayout();
            _subplotGrid.Controls.Clear();
            _statGrid.Rows.Clear();

            string modeStr = _chkSramMode.Checked ? "SRAM" : "NORMAL";
            var sub = _allRecords.Where(r =>
                r.Mode == modeStr &&
                r.NpType == _cmbNp.Text &&
                r.Fin == _cmbFin.Text &&
                r.Length == _cmbLen.Text &&
                r.Device == _cmbDev.Text).ToList();

            if (sub.Count == 0)
            {
                sub = _allRecords.Where(r => r.NpType == _cmbNp.Text && r.Fin == _cmbFin.Text).ToList();
            }

            List<string> activeItems = _itemChecks.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();
            if (activeItems.Count == 0)
            {
                _subplotGrid.ResumeLayout();
                return;
            }

            int nPlots = activeItems.Count;
            int ncols = Math.Min(3, nPlots);
            int nrows = (int)Math.Ceiling(nPlots / (double)ncols);

            _subplotGrid.ColumnCount = ncols;
            _subplotGrid.RowCount = nrows;
            _subplotGrid.ColumnStyles.Clear();
            _subplotGrid.RowStyles.Clear();
            for (int c = 0; c < ncols; c++) _subplotGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ncols));
            for (int r = 0; r < nrows; r++) _subplotGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / nrows));

            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            for (int idx = 0; idx < activeItems.Count; idx++)
            {
                string itName = activeItems[idx];
                var itSub = sub.Where(r => string.Equals(r.Item, itName, StringComparison.OrdinalIgnoreCase))
                               .OrderBy(r => r.Vcc)
                               .ToList();

                FormsPlot fp = new FormsPlot { Dock = DockStyle.Fill };
                var plt = fp.Plot;

                for (int g = 0; g < groupNames.Length; g++)
                {
                    string gName = groupNames[g];
                    int[] rows = groupBuckets[g];
                    List<double> xs = new List<double>();
                    List<double> ys = new List<double>();

                    foreach (var mrow in itSub)
                    {
                        if (!_df.HasDoubleColumn(mrow.Column)) continue;
                        double[] col = _df.GetDoubleColumn(mrow.Column);
                        double[] valid = new double[rows.Length];
                        int vc = 0;
                        for (int i = 0; i < rows.Length; i++)
                        {
                            double v = col[rows[i]];
                            if (!double.IsNaN(v) && !double.IsInfinity(v)) valid[vc++] = v;
                        }
                        if (vc == 0) continue;

                        BoxStatsSummary st = QuickStats.ComputeBoxStats(valid.AsSpan(0, vc));
                        xs.Add(mrow.Vcc);
                        ys.Add(st.Median);

                        _statGrid.Rows.Add(
                            itName,
                            gName,
                            mrow.Vcc.ToString("G4", CultureInfo.InvariantCulture),
                            st.Count.ToString(),
                            st.Median.ToString("G4", CultureInfo.InvariantCulture),
                            st.Mean.ToString("G4", CultureInfo.InvariantCulture),
                            st.Std.ToString("G4", CultureInfo.InvariantCulture));
                    }

                    if (xs.Count == 0) continue;
                    string hex = _state.GetGroupColorHex(gName, g);
                    var sp = plt.Add.Scatter(xs.ToArray(), ys.ToArray());
                    sp.Color = ScottPlot.Color.FromHex(hex);
                    sp.MarkerSize = 6;
                    sp.LineWidth = 1.6f;
                    sp.LegendText = gName;
                }

                plt.Title(itName);
                plt.XLabel("Vcc (V)");
                plt.YLabel(itName);
                plt.ShowLegend();
                plt.Axes.AutoScale();
                fp.Refresh();

                _subplotGrid.Controls.Add(fp, idx % ncols, idx / ncols);
            }

            _subplotGrid.ResumeLayout();
        }
    }
}
