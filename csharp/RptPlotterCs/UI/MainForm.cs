using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using RptPlotterCs.Core;
using RptPlotterCs.Exporters;
using RptPlotterCs.Parsers;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    public sealed class MainForm : Form
    {
        private ColumnarDataFrame _dfRaw = new ColumnarDataFrame(0);
        private ColumnarDataFrame _dfActive = new ColumnarDataFrame(0);
        private List<PlotSettingRow> _settings = new List<PlotSettingRow>();
        private Dictionary<string, SpecEntry> _specMap = new Dictionary<string, SpecEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly PlotState _state = new PlotState();
        private List<string> _allParamCols = new List<string>();

        // Left sidebar controls (matching Wilson's Python ui.py)
        private ComboBox _cmbTitle = null!;
        private ComboBox _cmbBoxParam = null!;
        private RadioButton _rbScatter = null!;
        private RadioButton _rbBox = null!;
        private CheckBox _chkRegression = null!;
        private CheckBox _chkHideFormula = null!;
        private CheckBox _chkShowMedian = null!;
        private CheckBox _chkByRadius = null!;
        private TextBox _txtRadiusLimit = null!;

        private TextBox _txtLegendItemWidth = null!;
        private TextBox _txtLegendBboxY = null!;
        private NumericUpDown _numLegendSize = null!;

        private System.Windows.Forms.Label _lblIqrKVal = null!;
        private TrackBar _trkIqrK = null!;
        private System.Windows.Forms.Label _lblScatterSizeVal = null!;
        private TrackBar _trkScatterSize = null!;

        private TextBox _txtXMin = null!;
        private TextBox _txtXMax = null!;
        private TextBox _txtYMin = null!;
        private TextBox _txtYMax = null!;

        // Bottom Text & Font Settings + 17-column Stats Table
        private NumericUpDown _numTitleSize = null!;
        private NumericUpDown _numLabelSize = null!;
        private NumericUpDown _numTickSize = null!;
        private DataGridView _statsGrid = null!;

        // Center Plot Canvas
        private FormsPlot _mainPlot = null!;
        private ToolStripStatusLabel _statusLabel = null!;

        private bool _suppressUiEvents;
        private string _prevTitle = "";
        private string _prevBoxParam = "";
        private string _prevPlotType = "";

        public MainForm()
        {
            Text = "RPT 互動繪圖工具 By Wilson（20261015）[C# .NET 8 加速版]";
            Width = 1460;
            Height = 920;
            MinimumSize = new System.Drawing.Size(1100, 740);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            DragEnter += OnFormDragEnter;
            DragDrop += OnFormDragDrop;

            BuildPythonStyleUserInterface();
            AutoLoadWorkspaceDefaults();
        }

        private void BuildPythonStyleUserInterface()
        {
            // Status strip at very bottom
            StatusStrip statusStrip = new StatusStrip();
            _statusLabel = new ToolStripStatusLabel("就緒 - 支援直接拖曳 RPT / CSV / Parquet / LONG / AD5 / plot_settings.csv 進入視窗，或於圖表按右鍵開啟子圖");
            statusStrip.Items.Add(_statusLabel);

            // Bottom Frame (Height = 205, docked Bottom just like Python bottom_frame)
            Panel bottomFrame = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 205,
                Padding = new Padding(4)
            };

            GroupBox textCtrlFrame = new GroupBox
            {
                Text = "Text & Font Settings",
                Dock = DockStyle.Left,
                Width = 175,
                Padding = new Padding(6)
            };

            TableLayoutPanel fontGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 3
            };
            fontGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            fontGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));

            _numTitleSize = AddFontSpinner(fontGrid, 0, "Title size", 22, 6, 60);
            _numLabelSize = AddFontSpinner(fontGrid, 1, "Axis label size", 16, 6, 48);
            _numTickSize = AddFontSpinner(fontGrid, 2, "Tick size", 12, 6, 36);
            textCtrlFrame.Controls.Add(fontGrid);

            // 17-Column Stats Tree / Grid matching Python ui.py col_defs
            _statsGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
                BackgroundColor = System.Drawing.Color.White
            };

            (string key, string header)[] colDefs = new[]
            {
                ("Group", "Group"),
                ("x_median", "x_med"),
                ("x_mean", "x_mean"),
                ("x_std", "x_std"),
                ("y_median", "y_med"),
                ("y_mean", "y_mean"),
                ("y_std", "y_std"),
                ("x_med_vs_target", "x_med - tgt"),
                ("y_med_vs_target", "y_med - tgt"),
                ("N_points", "N"),
                ("slope", "slope"),
                ("intercept", "intercept"),
                ("VT_at_Target_ION", "X @ Tgt_Y"),
                ("Target_VT", "Target_X"),
                ("Delta_VT", "ΔX"),
                ("ION_at_Target_VT", "Y @ Tgt_X"),
                ("Degrade_Boost_Pct", "Y Delta (%/X)")
            };
            foreach (var (key, header) in colDefs)
            {
                int colIdx = _statsGrid.Columns.Add(key, header);
                _statsGrid.Columns[colIdx].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                _statsGrid.Columns[colIdx].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }

            ContextMenuStrip treeMenu = new ContextMenuStrip();
            treeMenu.Items.Add("複製選中行 (Ctrl+C)", null, (_, _) => CopyStatsSelection());
            treeMenu.Items.Add("複製全部統計表", null, (_, _) => CopyStatsSelection(allRows: true));
            _statsGrid.ContextMenuStrip = treeMenu;
            _statsGrid.KeyDown += (_, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C)
                {
                    CopyStatsSelection();
                    e.Handled = true;
                }
            };

            bottomFrame.Controls.Add(_statsGrid);
            bottomFrame.Controls.Add(textCtrlFrame);

            // Top Frame (contains Left Fixed-Width Control Panel + Right Fill Plot Frame)
            Panel topFrame = new Panel { Dock = DockStyle.Fill };

            // Left Control Frame (Fixed Width = 370px, DockStyle.Left -> NEVER squeezes the plot!)
            Panel controlFrame = new Panel
            {
                Dock = DockStyle.Left,
                Width = 370,
                AutoScroll = true,
                Padding = new Padding(8, 6, 8, 6),
                BackColor = System.Drawing.SystemColors.Control
            };

            int y = 6;
            System.Windows.Forms.Label AddSectionLabel(string text, int topPad = 4)
            {
                y += topPad;
                var lbl = new System.Windows.Forms.Label
                {
                    Text = text,
                    Left = 6,
                    Top = y,
                    AutoSize = true
                };
                controlFrame.Controls.Add(lbl);
                y += 19;
                return lbl;
            }

            // 1. 選擇 Plot Setting for scatter plot
            AddSectionLabel("選擇 Plot Setting for scatter plot", 0);
            _cmbTitle = new ComboBox
            {
                Left = 6,
                Top = y,
                Width = 340,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbTitle.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressUiEvents) DrawPlot();
            };
            controlFrame.Controls.Add(_cmbTitle);
            y += 28;

            // 2. Parameter (Y) for Boxtrend
            AddSectionLabel("Parameter (Y) for Boxtrend", 4);
            _cmbBoxParam = new ComboBox
            {
                Left = 6,
                Top = y,
                Width = 280,
                DropDownStyle = ComboBoxStyle.DropDown
            };
            _cmbBoxParam.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressUiEvents) DrawPlot();
            };
            _cmbBoxParam.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter && !_suppressUiEvents) DrawPlot();
            };
            controlFrame.Controls.Add(_cmbBoxParam);
            y += 30;

            // 3. Top Button Frame: Left column (重新繪圖 / 儲存圖片 / Wafer 分組) + Right 3x3 colorful grid
            Panel topBtnFrame = new Panel
            {
                Left = 6,
                Top = y,
                Width = 344,
                Height = 116
            };

            Button btnRedraw = new Button { Text = "重新繪圖", Left = 0, Top = 4, Width = 88, Height = 30, BackColor = System.Drawing.Color.White };
            btnRedraw.Click += (_, _) => DrawPlot(forceKeepRanges: true);

            Button btnSaveImg = new Button { Text = "儲存圖片", Left = 0, Top = 40, Width = 88, Height = 30, BackColor = System.Drawing.Color.White };
            btnSaveImg.Click += (_, _) => SaveCurrentFigure();

            Button btnWaferGrp = new Button { Text = "Wafer 分組", Left = 0, Top = 76, Width = 88, Height = 30, BackColor = System.Drawing.Color.White };
            btnWaferGrp.Click += (_, _) => OpenWaferGroupingDialog();

            topBtnFrame.Controls.AddRange(new Control[] { btnRedraw, btnSaveImg, btnWaferGrp });

            TableLayoutPanel rightBtnGrid = new TableLayoutPanel
            {
                Left = 94,
                Top = 0,
                Width = 250,
                Height = 114,
                ColumnCount = 3,
                RowCount = 3
            };
            for (int c = 0; c < 3; c++) rightBtnGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            for (int r = 0; r < 3; r++) rightBtnGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

            void AddGridFeatureButton(int row, int col, string text, string hexBg, EventHandler onClick)
            {
                Button b = new Button
                {
                    Text = text,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(3, 2, 3, 2),
                    BackColor = PaletteEditorDialog.ParseHexToDrawingColor(hexBg),
                    Font = new System.Drawing.Font("Microsoft JhengHei UI", 8.25f, System.Drawing.FontStyle.Bold),
                    UseVisualStyleBackColor = false
                };
                b.Click += onClick;
                rightBtnGrid.Controls.Add(b, col, row);
            }

            AddGridFeatureButton(0, 0, "繪製\nK chart", "#FFE4E1", (_, _) => new KChartWindow(_dfActive, _settings, _specMap, _state).Show(this));
            AddGridFeatureButton(0, 1, "繪製\nW/L Trend", "#E0FFFF", (_, _) => new WlTrendWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(0, 2, "繪製\nWell Isolation", "#F0FFF0", (_, _) => new WellIsolationWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 0, "繪製\nNDE plot", "#FFFACD", (_, _) => new NdePlotWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 1, "繪製\nThru-Vcc", "#E6E6FA", (_, _) => new ThruVccWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 2, "繪製\nMM plot", "#E6F2FF", (_, _) => new MmPlotWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(2, 0, "繪製\nCAP 分析", "#FFF0D9", (_, _) => new CapAnalysisWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(2, 1, "繪製\nWafer Map", "#E8F8F5", (_, _) => new WaferMapWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(2, 2, "繪製\nBoxplot/NPP", "#F5EEF8", (_, _) => OpenBoxplotAndNppSubWindows());

            topBtnFrame.Controls.Add(rightBtnGrid);
            controlFrame.Controls.Add(topBtnFrame);
            y += 122;

            // 4. Reload / Export 4-button row matching Python reload_row
            FlowLayoutPanel reloadRow = new FlowLayoutPanel
            {
                Left = 4,
                Top = y,
                Width = 348,
                Height = 32,
                WrapContents = false
            };
            Button AddSmallRowBtn(string text, int w, EventHandler onClick)
            {
                Button b = new Button { Text = text, Width = w, Height = 26, Margin = new Padding(1, 2, 2, 2), BackColor = System.Drawing.Color.White };
                b.Click += onClick;
                reloadRow.Controls.Add(b);
                return b;
            }
            AddSmallRowBtn("重新載入 RPT", 86, (_, _) => BrowseAndLoadDataFiles());
            AddSmallRowBtn("重新載入設定檔", 92, (_, _) => BrowseAndLoadSettingsCsv());
            AddSmallRowBtn("導出現有 data", 86, (_, _) => ExportCurrentDataDialog());
            AddSmallRowBtn("輸出 Summary", 80, (_, _) => ExportSummaryTableToPptx());
            controlFrame.Controls.Add(reloadRow);
            y += 34;

            // 5. Plot Type: Scatter / Box
            AddSectionLabel("Plot Type:", 2);
            Panel rbf = new Panel { Left = 6, Top = y, Width = 260, Height = 24 };
            _rbScatter = new RadioButton { Text = "Scatter", Checked = true, Left = 2, Top = 2, Width = 75 };
            _rbBox = new RadioButton { Text = "Box", Checked = false, Left = 82, Top = 2, Width = 65 };
            _rbScatter.CheckedChanged += (_, _) => { if (!_suppressUiEvents && _rbScatter.Checked) DrawPlot(); };
            _rbBox.CheckedChanged += (_, _) => { if (!_suppressUiEvents && _rbBox.Checked) DrawPlot(); };
            rbf.Controls.Add(_rbScatter);
            rbf.Controls.Add(_rbBox);
            controlFrame.Controls.Add(rbf);
            y += 26;

            // 6. 畫 regression line & 不顯示公式
            Panel regFrame = new Panel { Left = 6, Top = y, Width = 340, Height = 24 };
            _chkRegression = new CheckBox { Text = "畫 regression line", Checked = true, Left = 2, Top = 2, Width = 135 };
            _chkHideFormula = new CheckBox { Text = "不顯示公式", Checked = false, Left = 145, Top = 2, Width = 110 };
            _chkRegression.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            _chkHideFormula.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            regFrame.Controls.Add(_chkRegression);
            regFrame.Controls.Add(_chkHideFormula);
            controlFrame.Controls.Add(regFrame);
            y += 26;

            // 7. 顯示 median & By radius + Radius: [ 100 ] mm
            Panel medRadFrame = new Panel { Left = 6, Top = y, Width = 344, Height = 26 };
            _chkShowMedian = new CheckBox { Text = "顯示 median", Checked = false, Left = 2, Top = 3, Width = 95 };
            _chkByRadius = new CheckBox { Text = "By radius", Checked = false, Left = 102, Top = 3, Width = 80 };
            var lblRad = new System.Windows.Forms.Label { Text = "Radius:", Left = 184, Top = 6, AutoSize = true };
            _txtRadiusLimit = new TextBox { Text = "100", Left = 232, Top = 2, Width = 46, Enabled = false };
            var lblMm = new System.Windows.Forms.Label { Text = "mm", Left = 282, Top = 6, AutoSize = true };

            _chkShowMedian.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            _chkByRadius.CheckedChanged += (_, _) =>
            {
                _txtRadiusLimit.Enabled = _chkByRadius.Checked;
                if (!_suppressUiEvents) RebuildActiveDataFrameAndPlot();
            };
            _txtRadiusLimit.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) RebuildActiveDataFrameAndPlot(); };
            _txtRadiusLimit.Leave += (_, _) => { if (_chkByRadius.Checked) RebuildActiveDataFrameAndPlot(); };

            medRadFrame.Controls.AddRange(new Control[] { _chkShowMedian, _chkByRadius, lblRad, _txtRadiusLimit, lblMm });
            controlFrame.Controls.Add(medRadFrame);
            y += 30;

            // 8. Legend 設定 GroupBox
            GroupBox legendFrame = new GroupBox
            {
                Text = "Legend 設定",
                Left = 6,
                Top = y,
                Width = 340,
                Height = 88
            };
            legendFrame.Controls.Add(new System.Windows.Forms.Label { Text = "item width(px):", Left = 8, Top = 20, AutoSize = true });
            _txtLegendItemWidth = new TextBox { Text = "110.0", Left = 100, Top = 17, Width = 55 };
            legendFrame.Controls.Add(_txtLegendItemWidth);

            legendFrame.Controls.Add(new System.Windows.Forms.Label { Text = "bbox_y:", Left = 8, Top = 44, AutoSize = true });
            _txtLegendBboxY = new TextBox { Text = "1.15", Left = 100, Top = 41, Width = 55 };
            legendFrame.Controls.Add(_txtLegendBboxY);

            legendFrame.Controls.Add(new System.Windows.Forms.Label { Text = "legend size", Left = 8, Top = 66, AutoSize = true });
            _numLegendSize = new NumericUpDown { Left = 100, Top = 63, Width = 55, Minimum = 6, Maximum = 60, Value = 10 };
            _numLegendSize.ValueChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            legendFrame.Controls.Add(_numLegendSize);
            controlFrame.Controls.Add(legendFrame);
            y += 94;

            // 9. IQR k 值 Slider
            AddSectionLabel("IQR k 值", 2);
            _lblIqrKVal = new System.Windows.Forms.Label { Text = "5.0", Left = 16, Top = y, AutoSize = true };
            controlFrame.Controls.Add(_lblIqrKVal);
            y += 16;
            _trkIqrK = new TrackBar
            {
                Left = 6,
                Top = y,
                Width = 280,
                Height = 28,
                AutoSize = false,
                Minimum = 1,
                Maximum = 500,
                Value = 50, // 5.0
                TickStyle = TickStyle.None
            };
            _trkIqrK.Scroll += (_, _) =>
            {
                double kv = _trkIqrK.Value / 10.0;
                _lblIqrKVal.Text = kv.ToString("0.0", CultureInfo.InvariantCulture);
            };
            _trkIqrK.MouseUp += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            controlFrame.Controls.Add(_trkIqrK);
            y += 30;

            // 10. Scatter size (s) Slider
            AddSectionLabel("Scatter size (s)", 2);
            _lblScatterSizeVal = new System.Windows.Forms.Label { Text = "60", Left = 16, Top = y, AutoSize = true };
            controlFrame.Controls.Add(_lblScatterSizeVal);
            y += 16;
            _trkScatterSize = new TrackBar
            {
                Left = 6,
                Top = y,
                Width = 220,
                Height = 28,
                AutoSize = false,
                Minimum = 10,
                Maximum = 200,
                Value = 60,
                TickStyle = TickStyle.None
            };
            _trkScatterSize.Scroll += (_, _) =>
            {
                _lblScatterSizeVal.Text = _trkScatterSize.Value.ToString(CultureInfo.InvariantCulture);
            };
            _trkScatterSize.MouseUp += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            controlFrame.Controls.Add(_trkScatterSize);
            y += 32;

            // 11. X range GroupBox
            GroupBox xlimFrame = new GroupBox { Text = "X range", Left = 6, Top = y, Width = 340, Height = 46 };
            xlimFrame.Controls.Add(new System.Windows.Forms.Label { Text = "min:", Left = 8, Top = 20, AutoSize = true });
            _txtXMin = new TextBox { Left = 38, Top = 17, Width = 75 };
            xlimFrame.Controls.Add(_txtXMin);
            xlimFrame.Controls.Add(new System.Windows.Forms.Label { Text = "max:", Left = 122, Top = 20, AutoSize = true });
            _txtXMax = new TextBox { Left = 154, Top = 17, Width = 75 };
            xlimFrame.Controls.Add(_txtXMax);
            _txtXMin.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) DrawPlot(forceKeepRanges: true); };
            _txtXMax.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) DrawPlot(forceKeepRanges: true); };
            controlFrame.Controls.Add(xlimFrame);
            y += 50;

            // 12. Y range GroupBox
            GroupBox ylimFrame = new GroupBox { Text = "Y range", Left = 6, Top = y, Width = 340, Height = 46 };
            ylimFrame.Controls.Add(new System.Windows.Forms.Label { Text = "min:", Left = 8, Top = 20, AutoSize = true });
            _txtYMin = new TextBox { Left = 38, Top = 17, Width = 75 };
            ylimFrame.Controls.Add(_txtYMin);
            ylimFrame.Controls.Add(new System.Windows.Forms.Label { Text = "max:", Left = 122, Top = 20, AutoSize = true });
            _txtYMax = new TextBox { Left = 154, Top = 17, Width = 75 };
            ylimFrame.Controls.Add(_txtYMax);
            _txtYMin.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) DrawPlot(forceKeepRanges: true); };
            _txtYMax.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) DrawPlot(forceKeepRanges: true); };
            controlFrame.Controls.Add(ylimFrame);
            y += 52;

            // 13. 編輯顏色調色盤 + 載入 SPEC/MAP + 100萬筆測試
            FlowLayoutPanel utilRow = new FlowLayoutPanel { Left = 4, Top = y, Width = 348, Height = 32, WrapContents = false };
            Button btnPalette = new Button { Text = "編輯顏色調色盤", Width = 108, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.White };
            btnPalette.Click += (_, _) => OpenPaletteEditorDialog();
            Button btnSpecMap = new Button { Text = "載入 SPEC/MAP", Width = 105, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.White };
            btnSpecMap.Click += (_, _) => BrowseAndLoadSpecOrMap();
            Button btnBench1M = new Button { Text = "產生 100萬筆", Width = 98, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.FromArgb(255, 242, 204) };
            btnBench1M.Click += (_, _) => GenerateSyntheticDataOnTheFly(1_000_000);
            utilRow.Controls.AddRange(new Control[] { btnPalette, btnSpecMap, btnBench1M });
            controlFrame.Controls.Add(utilRow);
            y += 38;

            // 14. 輸出 PPT Peach Button
            Button btnExportPpt = new Button
            {
                Text = "輸出 PPT",
                Left = 6,
                Top = y,
                Width = 115,
                Height = 32,
                BackColor = PaletteEditorDialog.ParseHexToDrawingColor("#FFDAB9"),
                Font = new System.Drawing.Font("Microsoft JhengHei UI", 9.5f, System.Drawing.FontStyle.Bold),
                UseVisualStyleBackColor = false
            };
            btnExportPpt.Click += (_, _) => ExportBatchImagesToPptx();
            controlFrame.Controls.Add(btnExportPpt);

            // Right Plot Frame (DockStyle.Fill -> occupies the full remaining width!)
            Panel plotFrame = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(4)
            };

            _mainPlot = new FormsPlot { Dock = DockStyle.Fill };

            // Right-click Context Menu on Plot Canvas matching Python ui.py lines 318-326
            ContextMenuStrip plotMenu = new ContextMenuStrip();
            plotMenu.Items.Add("儲存圖片…", null, (_, _) => SaveCurrentFigure());
            plotMenu.Items.Add("複製到剪貼簿", null, (_, _) => BoxplotWindow.CopyPlotToClipboard(_mainPlot));
            plotMenu.Items.Add(new ToolStripSeparator());
            plotMenu.Items.Add("Plot probability chart", null, (_, _) => new ProbabilityChartWindow(_dfActive, _state).Show(this));
            plotMenu.Items.Add("Plot Boxplot", null, (_, _) => OpenBoxplotSubWindows());
            plotMenu.Items.Add("Wafer Map", null, (_, _) => new WaferMapWindow(_dfActive, _state).Show(this));
            plotMenu.Items.Add("Radius Plot", null, (_, _) => new RadiusPlotWindow(_dfActive, _state).Show(this));
            _mainPlot.ContextMenuStrip = plotMenu;

            plotFrame.Controls.Add(_mainPlot);

            // Important WinForms Dock Order: Add Fill control first, then Left control, so Fill occupies remaining space
            topFrame.Controls.Add(plotFrame);
            topFrame.Controls.Add(controlFrame);

            Controls.Add(topFrame);
            Controls.Add(bottomFrame);
            Controls.Add(statusStrip);
        }

        private NumericUpDown AddFontSpinner(TableLayoutPanel grid, int row, string label, int defVal, int min, int max)
        {
            grid.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(2, 6, 4, 2)
            }, 0, row);

            NumericUpDown nud = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = defVal,
                Width = 52,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(2, 3, 2, 2)
            };
            nud.ValueChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            grid.Controls.Add(nud, 1, row);
            return nud;
        }

        private void AutoLoadWorkspaceDefaults()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] searchDirs = { Directory.GetCurrentDirectory(), baseDir, Path.Combine(baseDir, "..", "..", "..") };

            foreach (string dir in searchDirs)
            {
                string settingsPath = Path.Combine(dir, "plot_settings.csv");
                if (_settings.Count == 0 && File.Exists(settingsPath))
                {
                    _settings = WatFileParsers.LoadSettingsCsv(settingsPath);
                }

                string specPath = Path.Combine(dir, "SPEC file.csv");
                if (_specMap.Count == 0 && File.Exists(specPath))
                {
                    _specMap = WatFileParsers.LoadSpecCsv(specPath);
                }
            }

            GenerateSyntheticDataOnTheFly(10_000);
        }

        private void GenerateSyntheticDataOnTheFly(int rowCount)
        {
            Stopwatch sw = Stopwatch.StartNew();
            _dfRaw = Program.GenerateComprehensiveDataset(rowCount);
            sw.Stop();
            PopulateCombosAfterDataLoad();
            RebuildActiveDataFrameAndPlot();
            _statusLabel.Text = $"已載入 {rowCount:N0} 筆完整半導體資料（含 Scatter/Box/Wafer/K-chart/W-L/Well/NDE/Thru-Vcc/SRAM/MM/CAP 全部欄位），耗時 {sw.Elapsed.TotalMilliseconds:F1} ms";
        }

        private void PopulateCombosAfterDataLoad()
        {
            _suppressUiEvents = true;
            try
            {
                HashSet<string> exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Lot", "Wafer", "Site", "GroupName", "corr_lot", "lot_wafer",
                    "x_coord", "y_coord", "SHOT_X", "SHOT_Y", "X_step", "Y_step", "offset_X", "offset_Y", "Radius (mm)"
                };

                _allParamCols = _dfRaw.DoubleColumnNames.Where(c => !exclude.Contains(c)).ToList();
                _cmbBoxParam.Items.Clear();
                foreach (string c in _allParamCols) _cmbBoxParam.Items.Add(c);
                if (_cmbBoxParam.Items.Count > 0) _cmbBoxParam.SelectedIndex = 0;

                if (_settings.Count == 0)
                {
                    _settings = BuildDefaultPlotSettings();
                }

                _cmbTitle.Items.Clear();
                foreach (var s in _settings)
                {
                    if (!string.IsNullOrWhiteSpace(s.Title))
                        _cmbTitle.Items.Add(s.Title);
                }
                if (_cmbTitle.Items.Count > 0) _cmbTitle.SelectedIndex = 0;
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private List<PlotSettingRow> BuildDefaultPlotSettings()
        {
            return new List<PlotSettingRow>
            {
                new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = "01 Linear (X vs Y)",
                    XPlot = "X",
                    YPlot = "Y",
                    XTitle = "X",
                    YTitle = "Y",
                    TargetXRaw = "-1,1,3",
                    TargetYRaw = "2,6,10",
                    Target = 6.0,
                    LSL = 2.0,
                    USL = 10.0,
                    LayoutType = 1
                },
                new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = "Nfet uLVT Ion-Ioff % vs. Cov % (Nfin=4, L=16nm)",
                    XPlot = "median((IOND_VN_fin4_p016_p7V_uL/1524)-1)",
                    YPlot = "median((((Cov_fp_fin4_p016_p7V_NCAPL_uL_B_0_cal*0.998)-0.048)/0.81)-1)",
                    XFactor = 100.0,
                    YFactor = 100.0,
                    XTitle = "Ion - Ioff (%)",
                    YTitle = "Cov %",
                    TargetXRaw = ",0,,-7.0,0,7.0",
                    TargetYRaw = ",0,,-2.85,-0.1214,2.6072",
                    Target = 0.0,
                    LSL = -7.0,
                    USL = 7.0,
                    DoCorner = true,
                    CornerXRaw = "-7;7;7;-7",
                    CornerYRaw = "-2.85;-2.85;2.60;2.60",
                    LayoutType = 3
                },
                new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = "Pfet uLVT Ion-Ioff % vs. Cov % (Nfin=4, L=16nm)",
                    XPlot = "median((IOND_VP_fin4_p016_p7V_uL/1487)-1)",
                    YPlot = "median((((Cov_fp_fin4_p016_p7V_PCAPL_uL_B_0_cal*1.014)-0.022)/0.933)-1)",
                    XFactor = 100.0,
                    YFactor = 100.0,
                    XTitle = "Ion - Ioff (%)",
                    YTitle = "Cov %",
                    TargetXRaw = ",0,,-6.0,0,6.0",
                    TargetYRaw = ",0,,-3.235,-0.268,2.699",
                    Target = 0.0,
                    LSL = -6.0,
                    USL = 6.0,
                    LayoutType = 3
                },
                new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = "02 Mixed Aggregate (A vs B)",
                    XPlot = "A",
                    YPlot = "B",
                    XTitle = "A",
                    YTitle = "B",
                    TargetXRaw = "2,8,16",
                    TargetYRaw = "20,80,160",
                    Target = 8.0,
                    LSL = 2.0,
                    USL = 16.0,
                    LayoutType = 1
                },
                new PlotSettingRow
                {
                    Category = "Formula",
                    Title = "03 Multi-column Median (median(A,B) vs mean(A,B))",
                    XPlot = "median(A,B)",
                    YPlot = "mean(A,B)",
                    XTitle = "median(A,B)",
                    YTitle = "mean(A,B)",
                    LayoutType = 1
                }
            };
        }

        private void RebuildActiveDataFrameAndPlot()
        {
            if (_dfRaw.RowCount == 0)
            {
                _dfActive = new ColumnarDataFrame(0);
                DrawPlot();
                return;
            }

            string[] rawGroups = _dfRaw.GetStringColumn("GroupName");
            bool[] keep = new bool[_dfRaw.RowCount];
            bool anyFiltered = false;
            for (int i = 0; i < _dfRaw.RowCount; i++)
            {
                string g = rawGroups[i] ?? "";
                if (g == "刪除" || string.Equals(g, "DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    keep[i] = false;
                    anyFiltered = true;
                }
                else
                {
                    keep[i] = true;
                }
            }

            _dfActive = anyFiltered ? _dfRaw.FilterRows(keep) : _dfRaw.Clone();
            if (_chkByRadius.Checked)
            {
                double radLimit = double.TryParse(_txtRadiusLimit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double rv) ? rv : 100.0;
                _dfActive.ApplyRadiusGrouping(radLimit);
            }
            DrawPlot();
        }

        private void SyncStateFromUi(PlotSettingRow? activeSetting)
        {
            _state.PlotType = _rbBox.Checked ? "box" : "scatter";
            _state.BoxParam = _cmbBoxParam.Text.Trim();
            _state.Title = _cmbTitle.Text.Trim();
            _state.IqrK = _trkIqrK.Value / 10.0;
            _state.ScatterSize = _trkScatterSize.Value;
            _state.ShowRegression = _chkRegression.Checked;
            _state.HideFormula = _chkHideFormula.Checked;
            _state.UseWaferMedian = _chkShowMedian.Checked;
            _state.RadiusGroupEnabled = _chkByRadius.Checked;
            _state.RadiusThresholdMm = double.TryParse(_txtRadiusLimit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double rl) ? rl : 100.0;
            _state.TitleFontSize = (int)_numTitleSize.Value;
            _state.LabelFontSize = (int)_numLabelSize.Value;
            _state.TickFontSize = (int)_numTickSize.Value;
            _state.LegendFontSize = (int)_numLegendSize.Value;

            if (activeSetting != null)
            {
                _state.Category = activeSetting.Category;
                _state.XExpr = activeSetting.XPlot;
                _state.YExpr = activeSetting.YPlot;
                _state.XTitle = string.IsNullOrEmpty(activeSetting.XTitle) ? activeSetting.XPlot : activeSetting.XTitle;
                _state.YTitle = string.IsNullOrEmpty(activeSetting.YTitle) ? activeSetting.YPlot : activeSetting.YTitle;
                _state.XFactor = activeSetting.XFactor;
                _state.YFactor = activeSetting.YFactor;
                _state.LogX = activeSetting.LogX;
                _state.LogY = activeSetting.LogY;
                _state.Target = activeSetting.Target;
                _state.LSL = activeSetting.LSL;
                _state.USL = activeSetting.USL;
                _state.TargetXRaw = activeSetting.TargetXRaw;
                _state.TargetYRaw = activeSetting.TargetYRaw;
                _state.DoCorner = activeSetting.DoCorner;
                _state.CornerX = activeSetting.CornerXRaw;
                _state.CornerY = activeSetting.CornerYRaw;
            }
            else if (_state.PlotType == "box")
            {
                _state.XExpr = _state.BoxParam;
                _state.YExpr = _state.BoxParam;
                _state.XTitle = "Lot Group";
                _state.YTitle = _state.BoxParam;
            }
        }

        public void DrawPlot(bool forceKeepRanges = false)
        {
            if (_dfActive.RowCount == 0)
            {
                _mainPlot.Plot.Clear();
                _mainPlot.Refresh();
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            string curTitle = _cmbTitle.Text;
            string curParam = _cmbBoxParam.Text;
            string curPlotType = _rbBox.Checked ? "box" : "scatter";
            bool isNewSelection = !forceKeepRanges && (curTitle != _prevTitle || curParam != _prevBoxParam || curPlotType != _prevPlotType);

            PlotSettingRow? setting = _settings.FirstOrDefault(s => s.Title == curTitle) ?? (_settings.Count > 0 ? _settings[0] : null);
            SyncStateFromUi(setting);

            if (curPlotType == "scatter")
            {
                _txtXMin.Enabled = true;
                _txtXMax.Enabled = true;
                RenderStateOntoPlot(_mainPlot.Plot, _dfActive, _state, _statsGrid, isNewSelection, _txtXMin, _txtXMax, _txtYMin, _txtYMax);
            }
            else
            {
                _txtXMin.Enabled = false;
                _txtXMax.Enabled = false;
                RenderBoxModeOntoPlot(_mainPlot.Plot, _dfActive, _state, _specMap, _statsGrid, isNewSelection, _txtXMin, _txtXMax, _txtYMin, _txtYMax);
            }

            _prevTitle = curTitle;
            _prevBoxParam = curParam;
            _prevPlotType = curPlotType;

            _mainPlot.Refresh();
            sw.Stop();
            _statusLabel.Text = $"繪圖完成 ({curPlotType.ToUpperInvariant()}): {(_rbBox.Checked ? curParam : curTitle)} | 資料筆數: {_dfActive.RowCount:N0} | 耗時: {sw.Elapsed.TotalMilliseconds:F1} ms";
        }

        public static void RenderStateOntoPlot(
            ScottPlot.Plot plt,
            ColumnarDataFrame df,
            PlotState state,
            DataGridView? statsGrid = null,
            bool isNewSelection = true,
            TextBox? txtXMin = null,
            TextBox? txtXMax = null,
            TextBox? txtYMin = null,
            TextBox? txtYMax = null)
        {
            plt.Clear();
            statsGrid?.Rows.Clear();
            if (df.RowCount == 0) return;

            double[] xAll = ExpressionEngine.EvaluateExpression(df, state.XExpr, state.XFactor, false);
            double[] yAll = ExpressionEngine.EvaluateExpression(df, state.YExpr, state.YFactor, false);

            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            bool[] validMask = state.IqrK > 0
                ? QuickStats.FilterIqr2DByGroup(xAll, yAll, groupBuckets, state.IqrK)
                : BuildAllTrueMask(df.RowCount);

            // Parse Target_X and Target_Y lists
            List<double> targetXList = RptConstants.ParseCommaFloatsKeepNaN(state.TargetXRaw);
            List<double> targetYList = RptConstants.ParseCommaFloatsKeepNaN(state.TargetYRaw);
            int targetIdx = state.DoCorner ? 0 : 1;
            double tgtX = targetIdx < targetXList.Count ? targetXList[targetIdx] : double.NaN;
            double tgtY = targetIdx < targetYList.Count ? targetYList[targetIdx] : state.Target;

            string[] lotWaferCol = df.HasStringColumn("lot_wafer") ? df.GetStringColumn("lot_wafer") : df.GetStringColumn("Wafer");
            float markerSize = (float)Math.Clamp(Math.Sqrt(state.ScatterSize), 3.0, 16.0);

            double globalXMin = double.PositiveInfinity, globalXMax = double.NegativeInfinity;
            double globalYMin = double.PositiveInfinity, globalYMax = double.NegativeInfinity;
            List<string> formulaLines = new List<string>();

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];

                List<double> rawGx = new List<double>(rows.Length);
                List<double> rawGy = new List<double>(rows.Length);
                var waferBuckets = new Dictionary<string, (List<double> xs, List<double> ys)>(StringComparer.Ordinal);

                for (int i = 0; i < rows.Length; i++)
                {
                    int r = rows[i];
                    if (!validMask[r]) continue;
                    double xv = xAll[r];
                    double yv = yAll[r];
                    if (double.IsNaN(xv) || double.IsInfinity(xv) || double.IsNaN(yv) || double.IsInfinity(yv))
                        continue;
                    if (state.LogX && xv <= 0) continue;
                    if (state.LogY && yv <= 0) continue;

                    rawGx.Add(xv);
                    rawGy.Add(yv);

                    if (state.UseWaferMedian)
                    {
                        string lw = lotWaferCol[r] ?? "";
                        if (!waferBuckets.TryGetValue(lw, out var pair))
                        {
                            pair = (new List<double>(), new List<double>());
                            waferBuckets[lw] = pair;
                        }
                        pair.xs.Add(xv);
                        pair.ys.Add(yv);
                    }
                }

                if (rawGx.Count == 0) continue;

                double[] xArr = rawGx.ToArray();
                double[] yArr = rawGy.ToArray();
                BoxStatsSummary xSt = QuickStats.ComputeBoxStats(xArr);
                BoxStatsSummary ySt = QuickStats.ComputeBoxStats(yArr);

                // Determine points to plot on scatter canvas (raw points vs wafer medians)
                double[] plotX;
                double[] plotY;
                if (state.UseWaferMedian && waferBuckets.Count > 0)
                {
                    plotX = new double[waferBuckets.Count];
                    plotY = new double[waferBuckets.Count];
                    int k = 0;
                    foreach (var kv in waferBuckets)
                    {
                        double[] wx = kv.Value.xs.ToArray();
                        double[] wy = kv.Value.ys.ToArray();
                        plotX[k] = QuickStats.MedianInPlace(wx.AsSpan());
                        plotY[k] = QuickStats.MedianInPlace(wy.AsSpan());
                        k++;
                    }
                }
                else
                {
                    plotX = (double[])xArr.Clone();
                    plotY = (double[])yArr.Clone();
                }

                for (int i = 0; i < plotX.Length; i++)
                {
                    globalXMin = Math.Min(globalXMin, plotX[i]);
                    globalXMax = Math.Max(globalXMax, plotX[i]);
                    globalYMin = Math.Min(globalYMin, plotY[i]);
                    globalYMax = Math.Max(globalYMax, plotY[i]);
                }

                string hex = state.GetGroupColorHex(gName, g);
                ScottPlot.Color spColor = ScottPlot.Color.FromHex(hex);

                var sp = plt.Add.ScatterPoints(plotX, plotY);
                sp.Color = spColor;
                sp.MarkerSize = markerSize;
                sp.LegendText = gName;

                // Regression & Target Interpolation matching Python scatter.py
                string slopeStr = "";
                string interceptStr = "";
                string xAtTgtYStr = "";
                string tgtXStr = !double.IsNaN(tgtX) ? FmtNum(tgtX) : "";
                string deltaXStr = "";
                string yAtTgtXStr = "";
                string yDeltaPctStr = "";

                if (state.ShowRegression && xArr.Length >= 2)
                {
                    RegressionResult reg = QuickStats.ComputeLinearRegression(xArr, yArr, state.LogX, state.LogY);
                    if (reg.IsValid)
                    {
                        double a = reg.Slope;
                        double b = reg.Intercept;
                        slopeStr = FmtNum(a);
                        interceptStr = FmtNum(b);

                        double x0 = xSt.Min;
                        double x1 = xSt.Max;
                        double fx0 = state.LogX ? Math.Log10(Math.Max(1e-18, x0)) : x0;
                        double fx1 = state.LogX ? Math.Log10(Math.Max(1e-18, x1)) : x1;
                        double fy0 = a * fx0 + b;
                        double fy1 = a * fx1 + b;
                        double y0 = state.LogY ? Math.Pow(10.0, fy0) : fy0;
                        double y1 = state.LogY ? Math.Pow(10.0, fy1) : fy1;

                        var regLine = plt.Add.Line(x0, y0, x1, y1);
                        regLine.Color = spColor;
                        regLine.LineWidth = 2.0f;

                        if (!double.IsNaN(tgtY) && Math.Abs(a) > 1e-18)
                        {
                            double tyFit = state.LogY && tgtY > 0 ? Math.Log10(tgtY) : tgtY;
                            double solvedX = (tyFit - b) / a;
                            double vtAtTgt = state.LogX ? Math.Pow(10.0, solvedX) : solvedX;
                            xAtTgtYStr = FmtNum(vtAtTgt);
                            if (!double.IsNaN(tgtX))
                                deltaXStr = FmtNum(vtAtTgt - tgtX);
                        }

                        if (!double.IsNaN(tgtX))
                        {
                            double txFit = state.LogX && tgtX > 0 ? Math.Log10(tgtX) : tgtX;
                            double solvedY = a * txFit + b;
                            double ionAtTgt = state.LogY ? Math.Pow(10.0, solvedY) : solvedY;
                            yAtTgtXStr = FmtNum(ionAtTgt);
                            if (!double.IsNaN(tgtY) && Math.Abs(tgtY) > 1e-18)
                            {
                                if (state.LogY)
                                {
                                    yDeltaPctStr = $"{(ionAtTgt / tgtY):F2} X";
                                }
                                else
                                {
                                    double pct = ((ionAtTgt - tgtY) / tgtY) * 100.0;
                                    yDeltaPctStr = pct > 0 ? $"+{pct:F2} %" : $"{pct:F2} %";
                                }
                            }
                        }

                        if (!state.HideFormula)
                        {
                            string xFn = state.LogX ? "log10(x)" : "x";
                            string yFn = state.LogY ? "log10(y)" : "y";
                            formulaLines.Add($"{gName}: {yFn} = {a:F3}*{xFn} + {b:G3}");
                        }
                    }
                }

                string xMedDiff = !double.IsNaN(tgtX) ? FmtNum(xSt.Median - tgtX) : "";
                string yMedDiff = !double.IsNaN(tgtY) ? FmtNum(ySt.Median - tgtY) : "";

                statsGrid?.Rows.Add(
                    gName,
                    FmtNum(xSt.Median),
                    FmtNum(xSt.Mean),
                    FmtNum(xSt.Std),
                    FmtNum(ySt.Median),
                    FmtNum(ySt.Mean),
                    FmtNum(ySt.Std),
                    xMedDiff,
                    yMedDiff,
                    xSt.Count.ToString(),
                    slopeStr,
                    interceptStr,
                    xAtTgtYStr,
                    tgtXStr,
                    deltaXStr,
                    yAtTgtXStr,
                    yDeltaPctStr);
            }

            // Draw Target_X / Target_Y chunks matching Python scatter.py
            DrawTargetGroups(plt, targetXList, targetYList);

            // Draw Corner Polygon if present
            DrawCornerPolygonIfPresent(plt, state, xAll, yAll, validMask, globalXMin, globalYMax);

            // Draw Regression formula box on top-right if not hidden
            if (!state.HideFormula && formulaLines.Count > 0 && !double.IsInfinity(globalXMax) && !double.IsInfinity(globalYMax))
            {
                double fx = globalXMin + 0.65 * (globalXMax - globalXMin);
                double fy = globalYMin + 0.92 * (globalYMax - globalYMin);
                var fTxt = plt.Add.Text(string.Join("\n", formulaLines), fx, fy);
                fTxt.LabelFontSize = 10;
                fTxt.LabelFontColor = ScottPlot.Colors.Black;
                fTxt.LabelBackgroundColor = ScottPlot.Colors.White.WithAlpha(210);
                fTxt.LabelBorderColor = ScottPlot.Colors.LightGray;
            }

            plt.Title(state.Title);
            plt.XLabel(state.XTitle);
            plt.YLabel(state.YTitle);


            plt.ShowLegend();
            plt.Axes.AutoScale();

            ApplyOrSyncAxisRanges(plt, isNewSelection, isBoxMode: false, txtXMin, txtXMax, txtYMin, txtYMax);
        }

        private static void RenderBoxModeOntoPlot(
            ScottPlot.Plot plt,
            ColumnarDataFrame df,
            PlotState state,
            Dictionary<string, SpecEntry> specMap,
            DataGridView statsGrid,
            bool isNewSelection,
            TextBox txtXMin,
            TextBox txtXMax,
            TextBox txtYMin,
            TextBox txtYMax)
        {
            plt.Clear();
            statsGrid.Rows.Clear();

            string param = state.BoxParam;
            if (!df.HasDoubleColumn(param))
            {
                plt.Title($"找不到參數：{param}");
                return;
            }

            double factor = 1.0;
            double lsl = double.NaN, target = double.NaN, usl = double.NaN;
            if (specMap.TryGetValue(param, out SpecEntry? spec))
            {
                factor = spec.Fac != 0 ? spec.Fac : 1.0;
                lsl = spec.LSL;
                target = spec.Target;
                usl = spec.USL;
            }

            bool useLog = param.Contains("br", StringComparison.OrdinalIgnoreCase) ||
                          param.Contains("iof", StringComparison.OrdinalIgnoreCase);

            double[] rawCol = df.GetDoubleColumn(param);
            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            List<ScottPlot.Tick> xTicks = new List<ScottPlot.Tick>();

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];
                List<double> gList = new List<double>(rows.Length);

                for (int i = 0; i < rows.Length; i++)
                {
                    double v = rawCol[rows[i]] * factor;
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (useLog)
                    {
                        v = Math.Abs(v);
                        if (v <= 0) continue;
                    }
                    gList.Add(v);
                }

                // Per-group IQR filtering matching prepare_box_data in Python app.py
                double[] gArr = gList.ToArray();
                if (state.IqrK > 0 && gArr.Length >= 4)
                {
                    Array.Sort(gArr);
                    double q1 = QuickStats.QuantileSorted(gArr, 0.25);
                    double q3 = QuickStats.QuantileSorted(gArr, 0.75);
                    double iqr = q3 - q1;
                    double lo = q1 - state.IqrK * iqr;
                    double hi = q3 + state.IqrK * iqr;
                    gArr = gArr.Where(v => v >= lo && v <= hi).ToArray();
                }

                if (gArr.Length == 0) continue;
                BoxStatsSummary st = QuickStats.ComputeBoxStats(gArr);

                int pos = g + 1;
                // White box with black outline and red median line (exact match to image_305684.png!)
                var box = new ScottPlot.Box
                {
                    Position = pos,
                    BoxMin = st.Q1,
                    BoxMiddle = st.Median,
                    BoxMax = st.Q3,
                    WhiskerMin = st.WhiskerLow,
                    WhiskerMax = st.WhiskerHigh
                };
                box.FillColor = ScottPlot.Colors.White;
                box.LineColor = ScottPlot.Colors.Black;
                box.LineWidth = 1.3f;
                plt.Add.Box(box);

                // Red median line overlay across the box width
                var medLine = plt.Add.Line(pos - 0.38, st.Median, pos + 0.38, st.Median);
                medLine.Color = ScottPlot.Colors.Red;
                medLine.LineWidth = 1.8f;

                // Vertical dashed separator line at pos + 0.5 between groups (exact match to image_305684.png!)
                if (g < groupNames.Length - 1)
                {
                    var vSep = plt.Add.Line(pos + 0.5, st.Min - Math.Abs(st.Min) * 0.5, pos + 0.5, st.Max + Math.Abs(st.Max) * 0.5);
                    vSep.Color = ScottPlot.Colors.Gray.WithAlpha(150);
                    vSep.LineWidth = 1.0f;
                    vSep.LinePattern = ScottPlot.LinePattern.Dashed;
                }

                xTicks.Add(new ScottPlot.Tick(pos, gName));

                string yMedDiff = !double.IsNaN(target) ? FmtNum(st.Median - target) : "";
                statsGrid.Rows.Add(
                    gName,
                    "", "", "",
                    FmtNum(st.Median),
                    FmtNum(st.Mean),
                    FmtNum(st.Std),
                    "",
                    yMedDiff,
                    st.Count.ToString(),
                    "", "", "", "", "", "", "");
            }

            // Draw LSL / TARGET / USL royalblue dashed lines matching app.py
            foreach (var (val, lbl) in new[] { (lsl, "LSL"), (target, "TARGET"), (usl, "USL") })
            {
                if (double.IsNaN(val)) continue;
                if (useLog && val <= 0) continue;
                var hl = plt.Add.HorizontalLine(val);
                hl.Color = ScottPlot.Colors.RoyalBlue;
                hl.LineWidth = 2.0f;
                hl.LinePattern = ScottPlot.LinePattern.Dashed;
                hl.LegendText = lbl;
            }

            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(xTicks.ToArray());
            plt.Title($"{param} BoxPlot");
            plt.XLabel("Lot Group");
            plt.YLabel(param);

            plt.Axes.AutoScale();
            plt.Axes.SetLimitsX(0.25, Math.Max(2.25, groupNames.Length + 0.75));

            ApplyOrSyncAxisRanges(plt, isNewSelection, isBoxMode: true, txtXMin, txtXMax, txtYMin, txtYMax);
        }

        private static void ApplyOrSyncAxisRanges(
            ScottPlot.Plot plt,
            bool isNewSelection,
            bool isBoxMode,
            TextBox? txtXMin,
            TextBox? txtXMax,
            TextBox? txtYMin,
            TextBox? txtYMax)
        {
            if (txtXMin == null || txtXMax == null || txtYMin == null || txtYMax == null)
                return;

            if (isNewSelection)
            {
                txtYMin.Text = "";
                txtYMax.Text = "";
                if (!isBoxMode)
                {
                    txtXMin.Text = "";
                    txtXMax.Text = "";
                }
            }
            else
            {
                if (double.TryParse(txtYMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double y0) &&
                    double.TryParse(txtYMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double y1) &&
                    y1 > y0)
                {
                    plt.Axes.SetLimitsY(y0, y1);
                }
                if (!isBoxMode &&
                    double.TryParse(txtXMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x0) &&
                    double.TryParse(txtXMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x1) &&
                    x1 > x0)
                {
                    plt.Axes.SetLimitsX(x0, x1);
                }
            }
        }

        private static void DrawTargetGroups(ScottPlot.Plot plt, List<double> targetX, List<double> targetY)
        {
            int n = Math.Min(targetX.Count, targetY.Count);
            if (n == 0) return;

            int groupSize = (n == 4 || n == 8 || n == 12) ? 4 : 3;
            for (int start = 0, gi = 0; start < n; start += groupSize, gi++)
            {
                int end = Math.Min(n, start + groupSize);
                List<double> gx = new List<double>();
                List<double> gy = new List<double>();
                for (int i = start; i < end; i++)
                {
                    if (!double.IsNaN(targetX[i]) && !double.IsNaN(targetY[i]))
                    {
                        gx.Add(targetX[i]);
                        gy.Add(targetY[i]);
                    }
                }
                if (gx.Count == 0) continue;

                ScottPlot.Color c = gi == 0 ? ScottPlot.Colors.Gray : (gi == 1 ? ScottPlot.Colors.DimGray : ScottPlot.Colors.Orange);
                if (gx.Count >= 2)
                {
                    var line = plt.Add.ScatterLine(gx.ToArray(), gy.ToArray());
                    line.Color = c;
                    line.LineWidth = 2.2f;
                    if (gi == 0) line.LinePattern = ScottPlot.LinePattern.Dashed;
                    else if (gi == 2) line.LinePattern = ScottPlot.LinePattern.Dotted;
                }
                if (gi == 0 || gi == 2)
                {
                    var mk = plt.Add.ScatterPoints(gx.ToArray(), gy.ToArray());
                    mk.Color = c;
                    mk.MarkerSize = 10;
                    mk.LegendText = gi == 0 ? "Target" : "TV2 long term";
                }
            }
        }

        private static void DrawCornerPolygonIfPresent(
            ScottPlot.Plot plt,
            PlotState state,
            double[] xAll,
            double[] yAll,
            bool[] validMask,
            double labelX,
            double labelY)
        {
            if (string.IsNullOrWhiteSpace(state.CornerX) || string.IsNullOrWhiteSpace(state.CornerY))
                return;

            string[] xParts = state.CornerX.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] yParts = state.CornerY.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int n = Math.Min(xParts.Length, yParts.Length);
            if (n < 3) return;

            List<double> px = new List<double>(n + 1);
            List<double> py = new List<double>(n + 1);
            for (int i = 0; i < n; i++)
            {
                if (double.TryParse(xParts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double xv) &&
                    double.TryParse(yParts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double yv))
                {
                    px.Add(xv);
                    py.Add(yv);
                }
            }
            if (px.Count < 3) return;

            // Compute In / Out percentage inside polygon
            int nTotal = 0, nIn = 0;
            for (int i = 0; i < xAll.Length; i++)
            {
                if (!validMask[i]) continue;
                double x = xAll[i], y = yAll[i];
                if (double.IsNaN(x) || double.IsNaN(y)) continue;
                nTotal++;
                if (IsPointInPolygon(x, y, px, py)) nIn++;
            }

            px.Add(px[0]);
            py.Add(py[0]);
            var polyLine = plt.Add.ScatterLine(px.ToArray(), py.ToArray());
            polyLine.Color = ScottPlot.Colors.Red;
            polyLine.LineWidth = 2.2f;
            polyLine.LegendText = "Corner";

            if (nTotal > 0 && !double.IsInfinity(labelX) && !double.IsInfinity(labelY))
            {
                int nOut = nTotal - nIn;
                double pct = (nIn * 100.0) / nTotal;
                var txt = plt.Add.Text($"In: {nIn} Out: {nOut} = {pct:F2}%", labelX, labelY);
                txt.LabelFontColor = ScottPlot.Colors.Red;
                txt.LabelFontSize = 11;
            }
        }

        private static bool IsPointInPolygon(double x, double y, List<double> polyX, List<double> polyY)
        {
            bool inside = false;
            int count = polyX.Count;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                if (((polyY[i] > y) != (polyY[j] > y)) &&
                    (x < (polyX[j] - polyX[i]) * (y - polyY[i]) / (polyY[j] - polyY[i] + 1e-18) + polyX[i]))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private void OpenBoxplotSubWindows()
        {
            var winX = new BoxplotWindow(_dfActive, _state, startWithX: true);
            winX.Show(this);
            if (!string.IsNullOrEmpty(_state.YExpr) && _state.YExpr != _state.XExpr)
            {
                var winY = new BoxplotWindow(_dfActive, _state, startWithX: false);
                winY.Left = winX.Left + 40;
                winY.Top = winX.Top + 40;
                winY.Show(this);
            }
        }

        private void OpenBoxplotAndNppSubWindows()
        {
            new BoxplotWindow(_dfActive, _state, startWithX: false).Show(this);
            new ProbabilityChartWindow(_dfActive, _state, startWithX: false).Show(this);
        }

        private void CopyStatsSelection(bool allRows = false)
        {
            if (_statsGrid.Rows.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            List<string> headers = new List<string>();
            foreach (DataGridViewColumn col in _statsGrid.Columns) headers.Add(col.HeaderText);
            sb.AppendLine(string.Join("\t", headers));

            var rows = (!allRows && _statsGrid.SelectedRows.Count > 0)
                ? _statsGrid.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index)
                : _statsGrid.Rows.Cast<DataGridViewRow>();

            foreach (DataGridViewRow r in rows)
            {
                List<string> vals = new List<string>();
                foreach (DataGridViewCell c in r.Cells) vals.Add(Convert.ToString(c.Value) ?? "");
                sb.AppendLine(string.Join("\t", vals));
            }
            Clipboard.SetText(sb.ToString());
        }

        private void SaveCurrentFigure()
        {
            string prefix = _rbBox.Checked
                ? $"Box_{_cmbBoxParam.Text}"
                : $"{_cmbTitle.Text}_IQRk_{(_trkIqrK.Value / 10.0):F1}";
            BoxplotWindow.SavePlotImage(_mainPlot, prefix);
        }

        private void OnFormDragEnter(object? sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
            else
                e.Effect = DragDropEffects.None;
        }

        private void OnFormDragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
                return;

            List<string> dataFiles = new List<string>();
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (name.IndexOf("setting", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _settings = WatFileParsers.LoadSettingsCsv(file);
                    PopulateCombosAfterDataLoad();
                }
                else if (name.IndexOf("SPEC", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _specMap = WatFileParsers.LoadSpecCsv(file);
                }
                else if (name.Equals("MAP.csv", StringComparison.OrdinalIgnoreCase) || name.IndexOf("_map", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ColumnarDataFrame mapDf = WatFileParsers.LoadCsvFile(file);
                    _dfRaw.MergeMapDataFrame(mapDf);
                }
                else
                {
                    dataFiles.Add(file);
                }
            }

            if (dataFiles.Count > 0)
            {
                LoadDataFilesInternal(dataFiles);
            }
            else
            {
                RebuildActiveDataFrameAndPlot();
            }
        }

        private void BrowseAndLoadDataFiles()
        {
            using OpenFileDialog ofd = new OpenFileDialog
            {
                Title = "重新載入 RPT / 資料檔 (支援多選 CSV / Parquet / RPT / LONG / AD5)",
                Filter = "WAT Data Files (*.rpt;*.csv;*.parquet;*.long;*.ad5)|*.rpt;*.csv;*.parquet;*.long;*.ad5|All Files (*.*)|*.*",
                Multiselect = true
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            LoadDataFilesInternal(ofd.FileNames);
        }

        private void LoadDataFilesInternal(IEnumerable<string> paths)
        {
            Stopwatch sw = Stopwatch.StartNew();
            _dfRaw = WatFileParsers.LoadMultipleFiles(paths);
            sw.Stop();
            PopulateCombosAfterDataLoad();
            RebuildActiveDataFrameAndPlot();
            _statusLabel.Text = $"已載入 {_dfRaw.RowCount:N0} 筆資料 ({_dfRaw.DoubleColumnNames.Count} 個數值欄位)，耗時 {sw.Elapsed.TotalMilliseconds:F1} ms";
        }

        private void BrowseAndLoadSettingsCsv()
        {
            using OpenFileDialog ofd = new OpenFileDialog
            {
                Title = "重新載入設定檔 (plot_settings.csv)",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            _settings = WatFileParsers.LoadSettingsCsv(ofd.FileName);
            PopulateCombosAfterDataLoad();
            DrawPlot();
            _statusLabel.Text = $"已載入設定檔 ({_settings.Count} 組設定)";
        }

        private void BrowseAndLoadSpecOrMap()
        {
            using OpenFileDialog ofd = new OpenFileDialog
            {
                Title = "選擇 SPEC file.csv 或 MAP.csv",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            string name = Path.GetFileName(ofd.FileName);
            if (name.IndexOf("MAP", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ColumnarDataFrame mapDf = WatFileParsers.LoadCsvFile(ofd.FileName);
                _dfRaw.MergeMapDataFrame(mapDf);
                RebuildActiveDataFrameAndPlot();
                _statusLabel.Text = "已更新 MAP 座標資訊";
            }
            else
            {
                _specMap = WatFileParsers.LoadSpecCsv(ofd.FileName);
                DrawPlot();
                _statusLabel.Text = $"已載入 SPEC 規格檔 ({_specMap.Count} 筆)";
            }
        }

        private void OpenWaferGroupingDialog()
        {
            using WaferGroupingDialog dlg = new WaferGroupingDialog(_dfRaw);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.GroupingChanged)
            {
                RebuildActiveDataFrameAndPlot();
            }
        }

        private void OpenPaletteEditorDialog()
        {
            _dfActive.GetOrBuildGroupBucketIndex(out string[] groups);
            using PaletteEditorDialog dlg = new PaletteEditorDialog(_state, groups);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                DrawPlot(forceKeepRanges: true);
            }
        }

        private void ExportCurrentDataDialog()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "導出現有 data (CSV / Parquet / RPT / LONG)",
                Filter = "CSV File (*.csv)|*.csv|Parquet Columnar (*.parquet)|*.parquet|RPT Tab-Delimited (*.rpt)|*.rpt|LONG Format (*.long)|*.long",
                FileName = $"Exported_WAT_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            WatFileParsers.ExportDataFrame(_dfActive, sfd.FileName);
            MessageBox.Show(this, $"已匯出 {_dfActive.RowCount:N0} 筆資料至:\n{sfd.FileName}", "匯出成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExportBatchImagesToPptx()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "輸出 PPT (含 Fig menu 目錄頁)",
                Filter = "PowerPoint Presentation (*.pptx)|*.pptx",
                FileName = $"WAT_Plots_Report_{DateTime.Now:yyyyMMdd_HHmmss}.pptx"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            List<PptSlideImageItem> slideItems = new List<PptSlideImageItem>();
            List<PlotSettingRow> rowsToExport = _settings.Count > 0 ? _settings : BuildDefaultPlotSettings();

            foreach (PlotSettingRow row in rowsToExport)
            {
                if (string.IsNullOrWhiteSpace(row.Title)) break;

                PlotState tempState = new PlotState
                {
                    Category = row.Category,
                    Title = row.Title,
                    XExpr = row.XPlot,
                    YExpr = row.YPlot,
                    XTitle = string.IsNullOrEmpty(row.XTitle) ? row.XPlot : row.XTitle,
                    YTitle = string.IsNullOrEmpty(row.YTitle) ? row.YPlot : row.YTitle,
                    XFactor = row.XFactor,
                    YFactor = row.YFactor,
                    LogX = row.LogX,
                    LogY = row.LogY,
                    ShowBox = row.Box,
                    ShowRegression = _state.ShowRegression,
                    HideFormula = _state.HideFormula,
                    IqrK = _state.IqrK,
                    ScatterSize = _state.ScatterSize,
                    UseWaferMedian = _state.UseWaferMedian,
                    Target = row.Target,
                    USL = row.USL,
                    LSL = row.LSL,
                    TargetXRaw = row.TargetXRaw,
                    TargetYRaw = row.TargetYRaw,
                    DoCorner = row.DoCorner,
                    CornerX = row.CornerXRaw,
                    CornerY = row.CornerYRaw,
                    GroupPaletteHex = new Dictionary<string, string>(_state.GroupPaletteHex)
                };

                using ScottPlot.Plot offscreenPlot = new ScottPlot.Plot();
                RenderStateOntoPlot(offscreenPlot, _dfActive, tempState, null);
                byte[] png = offscreenPlot.GetImageBytes(900, 600, ScottPlot.ImageFormat.Png);
                slideItems.Add(new PptSlideImageItem
                {
                    Category = row.Category,
                    Title = row.Title,
                    PngBytes = png
                });
            }

            PptxExporter.ExportImagePptx(sfd.FileName, "WAT Plot Report", slideItems, colsPerSlide: 3, rowsPerSlide: 2);
            MessageBox.Show(this, $"已成功匯出 {slideItems.Count} 張圖表至 PowerPoint (含 Fig menu 目錄頁):\n{sfd.FileName}", "PPTX 匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExportSummaryTableToPptx()
        {
            string? templatePath = null;
            DialogResult askTemplate = MessageBox.Show(
                this,
                "是否要指定自訂的 Summarytable.csv 範本檔？\n(選「否」將自動使用目前的 WAT 參數產生各 Group 中位數與 Diff.% 比較表)",
                "輸出 Summary 表格 PPTX",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (askTemplate == DialogResult.Cancel) return;
            if (askTemplate == DialogResult.Yes)
            {
                using OpenFileDialog ofd = new OpenFileDialog
                {
                    Title = "選擇 Summarytable.csv",
                    Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
                };
                if (ofd.ShowDialog(this) == DialogResult.OK)
                    templatePath = ofd.FileName;
            }

            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 Summary 表格 PPTX",
                Filter = "PowerPoint Presentation (*.pptx)|*.pptx",
                FileName = $"WAT_SummaryTable_{DateTime.Now:yyyyMMdd_HHmmss}.pptx"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            PptxExporter.ExportSummaryTablePptx(sfd.FileName, _dfActive, templatePath, _state.UseWaferMedian);
            MessageBox.Show(this, $"已成功匯出 Summary 表格 PPTX (含 Diff.% 自動計算與黃底標示):\n{sfd.FileName}", "Summary PPTX 匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string FmtNum(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "";
            double av = Math.Abs(v);
            if (av > 0 && (av < 1e-3 || av >= 1e5))
                return v.ToString("G4", CultureInfo.InvariantCulture);
            return v.ToString("G4", CultureInfo.InvariantCulture);
        }

        private static bool[] BuildAllTrueMask(int n)
        {
            bool[] m = new bool[n];
            Array.Fill(m, true);
            return m;
        }
    }
}
