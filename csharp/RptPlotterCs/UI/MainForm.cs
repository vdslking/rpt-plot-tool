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
    public static class ScottPlotHelpers
    {
        /// <summary>
        /// Configures a ScottPlot numeric axis to display clean base-10 log labels
        /// (when data has been plotted as Math.Log10(value)), with optional LogMinorTickGenerator.
        /// </summary>
        public static void ApplyLog10TickFormatter(ScottPlot.IAxis axis)
        {
            var tickGen = new ScottPlot.TickGenerators.NumericAutomatic
            {
                LabelFormatter = exp =>
                {
                    if (double.IsNaN(exp) || double.IsInfinity(exp)) return "";
                    double val = Math.Pow(10.0, exp);
                    if (Math.Abs(exp - Math.Round(exp)) < 1e-6)
                    {
                        int p = (int)Math.Round(exp);
                        if (p >= -3 && p <= 4)
                            return val.ToString("G6", CultureInfo.InvariantCulture);
                        return $"1e{p}";
                    }
                    return val.ToString("G3", CultureInfo.InvariantCulture);
                },
                IntegerTicksOnly = true
            };
            tickGen.MinorTickGenerator = new ScottPlot.TickGenerators.LogMinorTickGenerator();
            axis.TickGenerator = tickGen;
        }

        public static void ApplyLinearTickFormatter(ScottPlot.IAxis axis)
        {
            axis.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
        }
    }

    public sealed class MainForm : Form
    {
        private ColumnarDataFrame _dfRaw = new ColumnarDataFrame(0);
        private ColumnarDataFrame _dfActive = new ColumnarDataFrame(0);
        private List<PlotSettingRow> _settings = new List<PlotSettingRow>();
        private Dictionary<string, SpecEntry> _specMap = new Dictionary<string, SpecEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly PlotState _state = new PlotState();
        private List<string> _allParamCols = new List<string>();
        private List<string>? _customGroupOrder;

        // Left sidebar controls (matching Wilson's Python ui.py)
        private ComboBox _cmbTitle = null!;
        private ComboBox _cmbBoxParam = null!;
        private RadioButton _rbScatter = null!;
        private RadioButton _rbBox = null!;
        private CheckBox _chkRegression = null!;
        private CheckBox _chkHideFormula = null!;
        private CheckBox _chkShowMedian = null!;
        private CheckBox _chkShowFliers = null!;
        private CheckBox _chkByRadius = null!;
        private TextBox _txtRadiusLimit = null!;

        private TextBox _txtLegendItemWidth = null!;
        private TextBox _txtLegendBboxY = null!;
        private NumericUpDown _numLegendSize = null!;

        private CheckBox _chkIqrEnabled = null!;
        private System.Windows.Forms.Label _lblIqrKVal = null!;
        private TrackBar _trkIqrK = null!;
        private System.Windows.Forms.Label _lblScatterSizeVal = null!;
        private TrackBar _trkScatterSize = null!;
        private CheckBox _chkMarkerEdge = null!;

        // Temporary point deletion controls (框選 + Del)
        private CheckBox _chkDeleteMode = null!;
        private System.Windows.Forms.Label _lblDeletedStatus = null!;
        private readonly HashSet<string> _deletedKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(double x, double y)> _deletedPoints = new List<(double x, double y)>();
        private string _deletedTitle = "";
        private int _dfVersion = 1;
        private int _deletedDfVersion = 1;
        private bool _isDraggingRect;
        private (double x, double y) _dragStartCoord;
        private (double x0, double x1, double y0, double y1)? _pendingRect;
        private ScottPlot.Plottables.Rectangle? _selectionRectPlottable;

        // Corner / Target style controls
        private Button _btnTargetColor = null!;
        private readonly Button[] _cornerColorBtns = new Button[3];
        private readonly NumericUpDown[] _cornerWidthNuds = new NumericUpDown[3];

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
            Text = "RPT 互動繪圖工具 By Wilson（20261124）[C# .NET 8 完整版]";
            Width = 1480;
            Height = 940;
            MinimumSize = new System.Drawing.Size(1100, 740);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;
            DragEnter += OnFormDragEnter;
            DragDrop += OnFormDragDrop;
            KeyDown += OnFormKeyDown;

            BuildPythonStyleUserInterface();
            AutoLoadWorkspaceDefaults();
        }

        private void BuildPythonStyleUserInterface()
        {
            StatusStrip statusStrip = new StatusStrip();
            _statusLabel = new ToolStripStatusLabel("就緒 - 支援直接拖曳 RPT / CSV / Parquet / LONG / AD5 / plot_settings.csv 進入視窗，或於圖表按右鍵開啟子圖");
            statusStrip.Items.Add(_statusLabel);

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

            Panel topFrame = new Panel { Dock = DockStyle.Fill };

            Panel controlFrame = new Panel
            {
                Dock = DockStyle.Left,
                Width = 380,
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

            // 1. Plot Setting for scatter plot
            AddSectionLabel("選擇 Plot Setting for scatter plot", 0);
            _cmbTitle = new ComboBox
            {
                Left = 6,
                Top = y,
                Width = 342,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbTitle.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressUiEvents) DrawPlot();
            };
            controlFrame.Controls.Add(_cmbTitle);
            y += 28;

            // 2. Parameter (Y) for Boxtrend (with live prefix filtering matching Python ui.py)
            AddSectionLabel("Parameter (Y) for Boxtrend", 4);
            _cmbBoxParam = new ComboBox
            {
                Left = 6,
                Top = y,
                Width = 290,
                DropDownStyle = ComboBoxStyle.DropDown
            };
            _cmbBoxParam.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressUiEvents) DrawPlot();
            };
            _cmbBoxParam.TextUpdate += (_, _) => FilterBoxParamCombo();
            _cmbBoxParam.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter && !_suppressUiEvents) DrawPlot();
            };
            controlFrame.Controls.Add(_cmbBoxParam);
            y += 30;

            // 3. Top Button Frame
            Panel topBtnFrame = new Panel
            {
                Left = 6,
                Top = y,
                Width = 346,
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
                Width = 252,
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
            AddGridFeatureButton(0, 1, "繪製\nW/L Trend", "#E0FFFF", (_, _) => new WlTrendWindow(_dfActive, _state, _specMap).Show(this));
            AddGridFeatureButton(0, 2, "繪製\nWell Isolation", "#F0FFF0", (_, _) => new WellIsolationWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 0, "繪製\nNDE plot", "#FFFACD", (_, _) => new NdePlotWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 1, "繪製\nThru-Vcc", "#E6E6FA", (_, _) => new ThruVccWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(1, 2, "繪製\nMM plot", "#E6F2FF", (_, _) => new MmPlotWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(2, 0, "繪製\nCAP 分析", "#FFF0D9", (_, _) => new CapAnalysisWindow(_dfActive, _state).Show(this));
            AddGridFeatureButton(2, 1, "繪製\nWafer Map", "#E8F8F5", (_, _) => new WaferMapWindow(GetSubWindowDf(), _state).Show(this));
            AddGridFeatureButton(2, 2, "繪製\nBoxplot/NPP", "#F5EEF8", (_, _) => OpenBoxplotAndNppSubWindows());

            topBtnFrame.Controls.Add(rightBtnGrid);
            controlFrame.Controls.Add(topBtnFrame);
            y += 122;

            // 4. Reload / Export 4-button row
            FlowLayoutPanel reloadRow = new FlowLayoutPanel
            {
                Left = 4,
                Top = y,
                Width = 350,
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
            Panel regFrame = new Panel { Left = 6, Top = y, Width = 342, Height = 24 };
            _chkRegression = new CheckBox { Text = "畫 regression line", Checked = false, Left = 2, Top = 2, Width = 135 };
            _chkHideFormula = new CheckBox { Text = "不顯示公式", Checked = false, Left = 145, Top = 2, Width = 110 };
            _chkRegression.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            _chkHideFormula.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            regFrame.Controls.Add(_chkRegression);
            regFrame.Controls.Add(_chkHideFormula);
            controlFrame.Controls.Add(regFrame);
            y += 26;

            // 7. 顯示 median & 顯示 fliers & By radius + Radius: [100] mm
            Panel medFliersFrame = new Panel { Left = 6, Top = y, Width = 346, Height = 24 };
            _chkShowMedian = new CheckBox { Text = "顯示 median", Checked = false, Left = 2, Top = 2, Width = 98 };
            _chkShowFliers = new CheckBox { Text = "顯示 fliers", Checked = true, Left = 108, Top = 2, Width = 92 };
            _chkShowMedian.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            _chkShowFliers.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            medFliersFrame.Controls.AddRange(new Control[] { _chkShowMedian, _chkShowFliers });
            controlFrame.Controls.Add(medFliersFrame);
            y += 25;

            Panel radFrame = new Panel { Left = 6, Top = y, Width = 346, Height = 26 };
            _chkByRadius = new CheckBox { Text = "By radius", Checked = false, Left = 2, Top = 3, Width = 84 };
            var lblRad = new System.Windows.Forms.Label { Text = "Radius:", Left = 92, Top = 6, AutoSize = true };
            _txtRadiusLimit = new TextBox { Text = "100", Left = 142, Top = 2, Width = 52, Enabled = false };
            var lblMm = new System.Windows.Forms.Label { Text = "mm", Left = 198, Top = 6, AutoSize = true };
            _chkByRadius.CheckedChanged += (_, _) =>
            {
                _txtRadiusLimit.Enabled = _chkByRadius.Checked;
                if (!_suppressUiEvents) RebuildActiveDataFrameAndPlot();
            };
            _txtRadiusLimit.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) RebuildActiveDataFrameAndPlot(); };
            _txtRadiusLimit.Leave += (_, _) => { if (_chkByRadius.Checked) RebuildActiveDataFrameAndPlot(); };
            radFrame.Controls.AddRange(new Control[] { _chkByRadius, lblRad, _txtRadiusLimit, lblMm });
            controlFrame.Controls.Add(radFrame);
            y += 28;

            // 8. Legend 設定 GroupBox
            GroupBox legendFrame = new GroupBox
            {
                Text = "Legend 設定",
                Left = 6,
                Top = y,
                Width = 342,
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

            // 9. IQR k 值 + 啟用 IQR filter Checkbox
            Panel iqrHeaderRow = new Panel { Left = 6, Top = y, Width = 342, Height = 22 };
            iqrHeaderRow.Controls.Add(new System.Windows.Forms.Label { Text = "IQR k 值:", Left = 0, Top = 3, AutoSize = true });
            _lblIqrKVal = new System.Windows.Forms.Label { Text = "5.0", Left = 62, Top = 3, Width = 40 };
            _chkIqrEnabled = new CheckBox { Text = "啟用 IQR filter", Checked = true, Left = 115, Top = 1, AutoSize = true };
            _chkIqrEnabled.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            iqrHeaderRow.Controls.AddRange(new Control[] { _lblIqrKVal, _chkIqrEnabled });
            controlFrame.Controls.Add(iqrHeaderRow);
            y += 22;

            _trkIqrK = new TrackBar
            {
                Left = 6,
                Top = y,
                Width = 300,
                Height = 26,
                AutoSize = false,
                Minimum = 1,
                Maximum = 500,
                Value = 50,
                TickStyle = TickStyle.None
            };
            _trkIqrK.Scroll += (_, _) =>
            {
                double kv = _trkIqrK.Value / 10.0;
                _lblIqrKVal.Text = kv.ToString("0.0", CultureInfo.InvariantCulture);
            };
            _trkIqrK.MouseUp += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            controlFrame.Controls.Add(_trkIqrK);
            y += 28;

            // 10. Scatter size (s) Slider + 顯示 marker 框線
            Panel scatterSizeRow = new Panel { Left = 6, Top = y, Width = 342, Height = 22 };
            scatterSizeRow.Controls.Add(new System.Windows.Forms.Label { Text = "Scatter size (s):", Left = 0, Top = 3, AutoSize = true });
            _lblScatterSizeVal = new System.Windows.Forms.Label { Text = "60", Left = 102, Top = 3, Width = 35 };
            _chkMarkerEdge = new CheckBox { Text = "顯示 marker 框線", Checked = true, Left = 148, Top = 1, AutoSize = true };
            _chkMarkerEdge.CheckedChanged += (_, _) => { if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true); };
            scatterSizeRow.Controls.AddRange(new Control[] { _lblScatterSizeVal, _chkMarkerEdge });
            controlFrame.Controls.Add(scatterSizeRow);
            y += 22;

            _trkScatterSize = new TrackBar
            {
                Left = 6,
                Top = y,
                Width = 240,
                Height = 26,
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
            y += 28;

            // 11. 暫時刪除資料點 GroupBox (matching Python ui.py:374-394)
            GroupBox deleteFrame = new GroupBox
            {
                Text = "暫時刪除資料點",
                Left = 6,
                Top = y,
                Width = 342,
                Height = 68
            };
            _chkDeleteMode = new CheckBox { Text = "框選刪除模式", Checked = false, Left = 8, Top = 19, AutoSize = true };
            _chkDeleteMode.CheckedChanged += (_, _) => ToggleDeleteMode();
            Button btnRestore = new Button { Text = "恢復刪除", Left = 128, Top = 16, Width = 78, Height = 24, BackColor = System.Drawing.Color.White };
            btnRestore.Click += (_, _) => RestoreDeletedPoints();
            _lblDeletedStatus = new System.Windows.Forms.Label
            {
                Text = "勾選後可用滑鼠框選，按 Del 刪除",
                Left = 8,
                Top = 44,
                Width = 326,
                ForeColor = System.Drawing.Color.Gray
            };
            deleteFrame.Controls.AddRange(new Control[] { _chkDeleteMode, btnRestore, _lblDeletedStatus });
            controlFrame.Controls.Add(deleteFrame);
            y += 74;

            // 12. X range GroupBox
            GroupBox xlimFrame = new GroupBox { Text = "X range", Left = 6, Top = y, Width = 342, Height = 46 };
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

            // 13. Y range GroupBox
            GroupBox ylimFrame = new GroupBox { Text = "Y range", Left = 6, Top = y, Width = 342, Height = 46 };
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

            // 14. Corner / Target 樣式 GroupBox (matching Python ui.py:418-443)
            GroupBox cornerFrame = new GroupBox
            {
                Text = "Corner / Target 樣式",
                Left = 6,
                Top = y,
                Width = 342,
                Height = 128
            };
            cornerFrame.Controls.Add(new System.Windows.Forms.Label { Text = "Target 顏色:", Left = 8, Top = 21, AutoSize = true });
            _btnTargetColor = new Button
            {
                Left = 92,
                Top = 17,
                Width = 62,
                Height = 22,
                BackColor = PaletteEditorDialog.ParseHexToDrawingColor(_state.TargetColorHex),
                UseVisualStyleBackColor = false
            };
            _btnTargetColor.Click += (_, _) =>
            {
                using ColorDialog cd = new ColorDialog { FullOpen = true, Color = _btnTargetColor.BackColor };
                if (cd.ShowDialog(this) == DialogResult.OK)
                {
                    _state.TargetColorHex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                    _btnTargetColor.BackColor = cd.Color;
                    DrawPlot(forceKeepRanges: true);
                }
            };
            cornerFrame.Controls.Add(_btnTargetColor);

            for (int ci = 0; ci < 3; ci++)
            {
                int rowTop = 44 + ci * 26;
                int capturedIdx = ci;
                cornerFrame.Controls.Add(new System.Windows.Forms.Label { Text = $"Corner {ci + 1} 顏色:", Left = 8, Top = rowTop + 3, AutoSize = true });
                Button cBtn = new Button
                {
                    Left = 92,
                    Top = rowTop,
                    Width = 62,
                    Height = 22,
                    BackColor = PaletteEditorDialog.ParseHexToDrawingColor(_state.CornerBoxColors[ci]),
                    UseVisualStyleBackColor = false
                };
                cBtn.Click += (_, _) =>
                {
                    using ColorDialog cd = new ColorDialog { FullOpen = true, Color = cBtn.BackColor };
                    if (cd.ShowDialog(this) == DialogResult.OK)
                    {
                        _state.CornerBoxColors[capturedIdx] = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        cBtn.BackColor = cd.Color;
                        DrawPlot(forceKeepRanges: true);
                    }
                };
                _cornerColorBtns[ci] = cBtn;
                cornerFrame.Controls.Add(cBtn);

                cornerFrame.Controls.Add(new System.Windows.Forms.Label { Text = "粗細:", Left = 166, Top = rowTop + 3, AutoSize = true });
                NumericUpDown nudW = new NumericUpDown
                {
                    Left = 204,
                    Top = rowTop,
                    Width = 54,
                    DecimalPlaces = 1,
                    Increment = 0.5m,
                    Minimum = 0.5m,
                    Maximum = 10.0m,
                    Value = (decimal)_state.CornerBoxWidths[ci]
                };
                nudW.ValueChanged += (_, _) =>
                {
                    _state.CornerBoxWidths[capturedIdx] = (double)nudW.Value;
                    if (!_suppressUiEvents) DrawPlot(forceKeepRanges: true);
                };
                _cornerWidthNuds[ci] = nudW;
                cornerFrame.Controls.Add(nudW);
            }
            controlFrame.Controls.Add(cornerFrame);
            y += 134;

            // 15. 編輯顏色調色盤 + 載入 SPEC/MAP + 100萬筆測試
            FlowLayoutPanel utilRow = new FlowLayoutPanel { Left = 4, Top = y, Width = 350, Height = 32, WrapContents = false };
            Button btnPalette = new Button { Text = "編輯顏色調色盤", Width = 108, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.White };
            btnPalette.Click += (_, _) => OpenPaletteEditorDialog();
            Button btnSpecMap = new Button { Text = "載入 SPEC/MAP", Width = 105, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.White };
            btnSpecMap.Click += (_, _) => BrowseAndLoadSpecOrMap();
            Button btnBench1M = new Button { Text = "產生 100萬筆", Width = 98, Height = 26, Margin = new Padding(2), BackColor = System.Drawing.Color.FromArgb(255, 242, 204) };
            btnBench1M.Click += (_, _) => GenerateSyntheticDataOnTheFly(1_000_000);
            utilRow.Controls.AddRange(new Control[] { btnPalette, btnSpecMap, btnBench1M });
            controlFrame.Controls.Add(utilRow);
            y += 38;

            // 16. 輸出 PPT Peach Button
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

            // Right Plot Frame
            Panel plotFrame = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(4)
            };

            _mainPlot = new FormsPlot { Dock = DockStyle.Fill };
            _mainPlot.MouseDown += OnMainPlotMouseDown;
            _mainPlot.MouseMove += OnMainPlotMouseMove;
            _mainPlot.MouseUp += OnMainPlotMouseUp;

            ContextMenuStrip plotMenu = new ContextMenuStrip();
            plotMenu.Items.Add("儲存圖片…", null, (_, _) => SaveCurrentFigure());
            plotMenu.Items.Add("複製到剪貼簿", null, (_, _) => BoxplotWindow.CopyPlotToClipboard(_mainPlot));
            plotMenu.Items.Add(new ToolStripSeparator());
            plotMenu.Items.Add("Plot probability chart", null, (_, _) => new ProbabilityChartWindow(GetSubWindowDf(), _state).Show(this));
            plotMenu.Items.Add("Plot Boxplot", null, (_, _) => OpenBoxplotSubWindows());
            plotMenu.Items.Add("Wafer Map", null, (_, _) => new WaferMapWindow(GetSubWindowDf(), _state).Show(this));
            plotMenu.Items.Add("Radius Plot", null, (_, _) => new RadiusPlotWindow(GetSubWindowDf(), _state).Show(this));
            _mainPlot.ContextMenuStrip = plotMenu;

            plotFrame.Controls.Add(_mainPlot);

            topFrame.Controls.Add(plotFrame);
            topFrame.Controls.Add(controlFrame);

            Controls.Add(topFrame);
            Controls.Add(bottomFrame);
            Controls.Add(statusStrip);
        }

        private ColumnarDataFrame GetSubWindowDf()
        {
            if (_state.LastPlottedDf != null && _state.LastPlottedDf.RowCount > 0)
                return _state.LastPlottedDf;
            return _dfActive;
        }

        private void FilterBoxParamCombo()
        {
            if (_suppressUiEvents) return;
            string txt = _cmbBoxParam.Text;
            int selStart = _cmbBoxParam.SelectionStart;
            List<string> matches = string.IsNullOrWhiteSpace(txt)
                ? _allParamCols
                : _allParamCols.Where(c => c.StartsWith(txt, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = _allParamCols.Where(c => c.Contains(txt, StringComparison.OrdinalIgnoreCase)).ToList();

            _suppressUiEvents = true;
            try
            {
                _cmbBoxParam.Items.Clear();
                foreach (string m in matches) _cmbBoxParam.Items.Add(m);
                _cmbBoxParam.Text = txt;
                _cmbBoxParam.SelectionStart = Math.Min(selStart, txt.Length);
                _cmbBoxParam.SelectionLength = 0;
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        // ================= Temporary Point Deletion (框選 + Del / Esc) =================
        private void ToggleDeleteMode()
        {
            bool on = _chkDeleteMode.Checked && !_rbBox.Checked;
            if (on)
            {
                _mainPlot.Interaction.Disable();
            }
            else
            {
                _mainPlot.Interaction.Enable();
                ClearPendingRect();
            }
            UpdateDeletedStatusLabel();
        }

        private void ResetTempDeletionsIfNeeded(string currentTitle)
        {
            if (_deletedDfVersion != _dfVersion)
            {
                _deletedKeys.Clear();
                _deletedPoints.Clear();
                _deletedDfVersion = _dfVersion;
                _deletedTitle = currentTitle;
                ClearPendingRect();
            }
            else if (_deletedTitle != currentTitle)
            {
                _deletedKeys.Clear();
                _deletedPoints.Clear();
                _deletedTitle = currentTitle;
                ClearPendingRect();
            }
        }

        private void OnMainPlotMouseDown(object? sender, MouseEventArgs e)
        {
            if (!_chkDeleteMode.Checked || _rbBox.Checked || e.Button != MouseButtons.Left) return;
            _mainPlot.Focus();
            var coord = _mainPlot.Plot.GetCoordinates(e.X, e.Y);
            _dragStartCoord = (coord.X, coord.Y);
            _isDraggingRect = true;
            _pendingRect = (coord.X, coord.X, coord.Y, coord.Y);
            UpdateSelectionRectOverlay();
        }

        private void OnMainPlotMouseMove(object? sender, MouseEventArgs e)
        {
            if (!_isDraggingRect || !_chkDeleteMode.Checked || _rbBox.Checked) return;
            var coord = _mainPlot.Plot.GetCoordinates(e.X, e.Y);
            double x0 = Math.Min(_dragStartCoord.x, coord.X);
            double x1 = Math.Max(_dragStartCoord.x, coord.X);
            double y0 = Math.Min(_dragStartCoord.y, coord.Y);
            double y1 = Math.Max(_dragStartCoord.y, coord.Y);
            _pendingRect = (x0, x1, y0, y1);
            UpdateSelectionRectOverlay();
        }

        private void OnMainPlotMouseUp(object? sender, MouseEventArgs e)
        {
            if (!_isDraggingRect || e.Button != MouseButtons.Left) return;
            _isDraggingRect = false;
            var coord = _mainPlot.Plot.GetCoordinates(e.X, e.Y);
            double x0 = Math.Min(_dragStartCoord.x, coord.X);
            double x1 = Math.Max(_dragStartCoord.x, coord.X);
            double y0 = Math.Min(_dragStartCoord.y, coord.Y);
            double y1 = Math.Max(_dragStartCoord.y, coord.Y);
            if (Math.Abs(x1 - x0) < 1e-12 && Math.Abs(y1 - y0) < 1e-12)
            {
                ClearPendingRect();
            }
            else
            {
                _pendingRect = (x0, x1, y0, y1);
                UpdateSelectionRectOverlay();
            }
            UpdateDeletedStatusLabel();
        }

        private void UpdateSelectionRectOverlay()
        {
            if (_selectionRectPlottable != null)
            {
                _mainPlot.Plot.Remove(_selectionRectPlottable);
                _selectionRectPlottable = null;
            }
            if (_pendingRect.HasValue)
            {
                var r = _pendingRect.Value;
                _selectionRectPlottable = _mainPlot.Plot.Add.Rectangle(r.x0, r.x1, r.y0, r.y1);
                _selectionRectPlottable.FillColor = ScottPlot.Colors.Red.WithAlpha(35);
                _selectionRectPlottable.LineColor = ScottPlot.Colors.Red;
                _selectionRectPlottable.LineWidth = 1.5f;
                _selectionRectPlottable.LinePattern = ScottPlot.LinePattern.Dashed;
            }
            _mainPlot.Refresh();
        }

        private void ClearPendingRect()
        {
            _isDraggingRect = false;
            _pendingRect = null;
            if (_selectionRectPlottable != null)
            {
                _mainPlot.Plot.Remove(_selectionRectPlottable);
                _selectionRectPlottable = null;
            }
        }

        private void OnFormKeyDown(object? sender, KeyEventArgs e)
        {
            if (!_chkDeleteMode.Checked || _rbBox.Checked) return;
            if (ActiveControl is TextBox || ActiveControl is ComboBox || ActiveControl is NumericUpDown) return;

            if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)
            {
                DeleteSelectedPoints();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                ClearPendingRect();
                UpdateDeletedStatusLabel();
                _mainPlot.Refresh();
                e.Handled = true;
            }
        }

        private void DeleteSelectedPoints()
        {
            if (!_pendingRect.HasValue || _state.LastPlottedDf == null || _state.LastPlottedDf.RowCount == 0)
                return;

            var df = _state.LastPlottedDf;
            if (!df.HasDoubleColumn("x_plot") || !df.HasDoubleColumn("y_plot") || !df.HasStringColumn("_src_key"))
                return;

            var (x0, x1, y0, y1) = _pendingRect.Value;
            double[] xs = df.GetDoubleColumn("x_plot");
            double[] ys = df.GetDoubleColumn("y_plot");
            string[] keys = df.GetStringColumn("_src_key");

            int added = 0;
            for (int i = 0; i < df.RowCount; i++)
            {
                double px = _state.LogX ? (xs[i] > 0 ? Math.Log10(xs[i]) : double.NaN) : xs[i];
                double py = _state.LogY ? (ys[i] > 0 ? Math.Log10(ys[i]) : double.NaN) : ys[i];
                if (px >= x0 && px <= x1 && py >= y0 && py <= y1)
                {
                    if (_deletedKeys.Add(keys[i]))
                    {
                        _deletedPoints.Add((xs[i], ys[i]));
                        added++;
                    }
                }
            }

            ClearPendingRect();
            if (added > 0)
            {
                DrawPlot(forceKeepRanges: true);
            }
            else
            {
                UpdateDeletedStatusLabel();
                _mainPlot.Refresh();
            }
        }

        private void RestoreDeletedPoints()
        {
            _deletedKeys.Clear();
            _deletedPoints.Clear();
            ClearPendingRect();
            DrawPlot(forceKeepRanges: true);
        }

        private void UpdateDeletedStatusLabel()
        {
            if (_pendingRect.HasValue)
            {
                _lblDeletedStatus.Text = "框選完成：按 Del 刪除，Esc 取消";
                _lblDeletedStatus.ForeColor = System.Drawing.Color.Red;
            }
            else if (_deletedKeys.Count > 0)
            {
                _lblDeletedStatus.Text = $"已暫時刪除 {_deletedKeys.Count} 點（變更 title 自動恢復）";
                _lblDeletedStatus.ForeColor = System.Drawing.Color.Firebrick;
            }
            else
            {
                _lblDeletedStatus.Text = "勾選後可用滑鼠框選，按 Del 刪除";
                _lblDeletedStatus.ForeColor = System.Drawing.Color.Gray;
            }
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
            _dfVersion++;
            _customGroupOrder = null;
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
                    if (!s.IsBlankRow && !string.IsNullOrWhiteSpace(s.Title))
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
                    CornerXRaw = "-7,7,7,-7",
                    CornerYRaw = "-2.85,-2.85,2.60,2.60",
                    LayoutType = 3
                },
                new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = "02 Mixed Aggregate (A,mean(A) vs B,mean(B))",
                    XPlot = "A,mean(A)",
                    YPlot = "B,mean(B)",
                    XTitle = "A / mean(A)",
                    YTitle = "B / mean(B)",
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

            ColumnarDataFrame filtered = anyFiltered ? _dfRaw.FilterRows(keep) : _dfRaw.Clone();

            // Reorder rows according to user-specified GroupOrder from WaferGroupingDialog if present
            if (_customGroupOrder != null && _customGroupOrder.Count > 0 && filtered.RowCount > 0)
            {
                var rank = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < _customGroupOrder.Count; i++) rank[_customGroupOrder[i]] = i;
                string[] gCol = filtered.GetStringColumn("GroupName");
                int[] order = Enumerable.Range(0, filtered.RowCount)
                    .OrderBy(i => rank.TryGetValue(gCol[i] ?? "", out int rk) ? rk : int.MaxValue)
                    .ToArray();
                ColumnarDataFrame reordered = new ColumnarDataFrame(filtered.RowCount);
                foreach (string sc in filtered.StringColumnNames)
                {
                    string[] src = filtered.GetStringColumn(sc);
                    string[] dst = new string[filtered.RowCount];
                    for (int i = 0; i < order.Length; i++) dst[i] = src[order[i]];
                    reordered.SetStringColumn(sc, dst);
                }
                foreach (string dc in filtered.DoubleColumnNames)
                {
                    double[] src = filtered.GetDoubleColumn(dc);
                    double[] dst = new double[filtered.RowCount];
                    for (int i = 0; i < order.Length; i++) dst[i] = src[order[i]];
                    reordered.SetDoubleColumn(dc, dst);
                }
                filtered = reordered;
            }

            _dfActive = filtered;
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
            _state.FilterIqr = _chkIqrEnabled.Checked;
            _state.IqrK = _trkIqrK.Value / 10.0;
            _state.ScatterSize = _trkScatterSize.Value;
            _state.ShowMarkerEdge = _chkMarkerEdge.Checked;
            _state.ShowFliers = _chkShowFliers.Checked;
            _state.ShowRegression = _chkRegression.Checked;
            _state.HideFormula = _chkHideFormula.Checked;
            _state.UseWaferMedian = _chkShowMedian.Checked;
            _state.RadiusGroupEnabled = _chkByRadius.Checked;
            _state.RadiusThresholdMm = double.TryParse(_txtRadiusLimit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double rl) ? rl : 100.0;
            _state.TitleFontSize = (int)_numTitleSize.Value;
            _state.LabelFontSize = (int)_numLabelSize.Value;
            _state.TickFontSize = (int)_numTickSize.Value;
            _state.LegendFontSize = (int)_numLegendSize.Value;

            if (activeSetting != null && _state.PlotType == "scatter")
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
                _state.LogX = false;
                _state.LogY = _state.BoxParam.Contains("br", StringComparison.OrdinalIgnoreCase) ||
                              _state.BoxParam.Contains("iof", StringComparison.OrdinalIgnoreCase);
            }
        }

        public void DrawPlot(bool forceKeepRanges = false)
        {
            if (_dfActive.RowCount == 0)
            {
                _mainPlot.Plot.Clear();
                _state.LastPlottedDf = null;
                _mainPlot.Refresh();
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            string curTitle = _cmbTitle.Text;
            string curParam = _cmbBoxParam.Text;
            string curPlotType = _rbBox.Checked ? "box" : "scatter";
            bool isNewSelection = !forceKeepRanges && (curTitle != _prevTitle || curParam != _prevBoxParam || curPlotType != _prevPlotType);

            ResetTempDeletionsIfNeeded(curTitle);

            try
            {
                PlotSettingRow? setting = _settings.FirstOrDefault(s => !s.IsBlankRow && s.Title == curTitle)
                    ?? _settings.FirstOrDefault(s => !s.IsBlankRow);
                SyncStateFromUi(setting);

                if (curPlotType == "scatter")
                {
                    _txtXMin.Enabled = true;
                    _txtXMax.Enabled = true;
                    RenderStateOntoPlot(
                        _mainPlot.Plot,
                        _dfActive,
                        _state,
                        _statsGrid,
                        isNewSelection,
                        _txtXMin,
                        _txtXMax,
                        _txtYMin,
                        _txtYMax,
                        _deletedKeys,
                        _deletedPoints);
                    if (_chkDeleteMode.Checked)
                        _mainPlot.Interaction.Disable();
                }
                else
                {
                    _txtXMin.Enabled = false;
                    _txtXMax.Enabled = false;
                    ClearPendingRect();
                    _mainPlot.Interaction.Enable();
                    RenderBoxModeOntoPlot(
                        _mainPlot.Plot,
                        _dfActive,
                        _state,
                        _specMap,
                        _statsGrid,
                        isNewSelection,
                        _txtXMin,
                        _txtXMax,
                        _txtYMin,
                        _txtYMax);
                }

                _prevTitle = curTitle;
                _prevBoxParam = curParam;
                _prevPlotType = curPlotType;
                UpdateDeletedStatusLabel();

                _mainPlot.Refresh();
                sw.Stop();
                _statusLabel.Text = $"繪圖完成 ({curPlotType.ToUpperInvariant()}): {(_rbBox.Checked ? curParam : curTitle)} | 資料筆數: {_dfActive.RowCount:N0} | 耗時: {sw.Elapsed.TotalMilliseconds:F1} ms";
            }
            catch (Exception ex)
            {
                // FIX-15: On plot failure, clear stale PlotState, stats table, and canvas
                _state.LastPlottedDf = null;
                _statsGrid.Rows.Clear();
                _mainPlot.Plot.Clear();
                var errTxt = _mainPlot.Plot.Add.Text($"Plot failed: {ex.Message}", 0, 0);
                errTxt.LabelFontColor = ScottPlot.Colors.Red;
                _mainPlot.Refresh();
                MessageBox.Show(this, $"{ex.GetType().Name}: {ex.Message}", "繪圖失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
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
            TextBox? txtYMax = null,
            HashSet<string>? deletedKeys = null,
            List<(double x, double y)>? deletedPoints = null)
        {
            plt.Clear();
            statsGrid?.Rows.Clear();
            state.LastPlottedDf = null;
            if (df.RowCount == 0) return;

            // 1. Evaluate single or multi-pair comma-separated X/Y expressions (FIX-02 & FIX-04)
            ColumnarDataFrame scatterDf = ExpressionEngine.EvaluateMultiPairScatter(
                df, state.XExpr, state.YExpr, state.XFactor, state.YFactor);

            if (scatterDf.RowCount == 0)
            {
                plt.Title("No data after expression evaluation");
                return;
            }

            double[] xAll = scatterDf.GetDoubleColumn("x_plot");
            double[] yAll = scatterDf.GetDoubleColumn("y_plot");
            string[] srcKeys = scatterDf.GetStringColumn("_src_key");

            // 2. Overall sequential X -> Y IQR filter (matching Python app.py:210-214)
            bool[] validMask = (state.FilterIqr && state.IqrK >= 0)
                ? QuickStats.FilterIqrSequentialXY(xAll, yAll, state.IqrK)
                : BuildAllTrueMask(scatterDf.RowCount);

            // 3. Apply temporary deletions & log positive filters
            for (int i = 0; i < scatterDf.RowCount; i++)
            {
                if (!validMask[i]) continue;
                if (deletedKeys != null && deletedKeys.Count > 0 && deletedKeys.Contains(srcKeys[i]))
                {
                    validMask[i] = false;
                    continue;
                }
                if (state.LogX && xAll[i] <= 0.0) { validMask[i] = false; continue; }
                if (state.LogY && yAll[i] <= 0.0) { validMask[i] = false; continue; }
            }

            ColumnarDataFrame filteredDf = scatterDf.FilterRows(validMask);
            state.LastPlottedDf = filteredDf;
            state.LastXSrcName = state.XExpr;
            state.LastYSrcName = state.YExpr;

            if (filteredDf.RowCount == 0)
            {
                plt.Title("No data after filtering");
                return;
            }

            double[] fxAll = filteredDf.GetDoubleColumn("x_plot");
            double[] fyAll = filteredDf.GetDoubleColumn("y_plot");
            int[][] groupBuckets = filteredDf.GetOrBuildGroupBucketIndex(out string[] groupNames);

            List<double> targetXList = RptConstants.ParseCommaFloatsKeepNaN(state.TargetXRaw);
            List<double> targetYList = RptConstants.ParseCommaFloatsKeepNaN(state.TargetYRaw);
            int targetIdx = state.DoCorner ? 0 : 1;
            double tgtX = targetIdx < targetXList.Count ? targetXList[targetIdx] : double.NaN;
            double tgtY = targetIdx < targetYList.Count ? targetYList[targetIdx] : state.Target;

            string[] lotWaferCol = filteredDf.HasStringColumn("lot_wafer")
                ? filteredDf.GetStringColumn("lot_wafer")
                : filteredDf.GetStringColumn("Wafer");
            float markerSize = (float)Math.Clamp(Math.Sqrt(state.ScatterSize), 3.0, 16.0);

            double globalXMin = double.PositiveInfinity, globalXMax = double.NegativeInfinity;
            double globalYMin = double.PositiveInfinity, globalYMax = double.NegativeInfinity;
            List<string> formulaLines = new List<string>();

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];

                double[] xArr = new double[rows.Length];
                double[] yArr = new double[rows.Length];
                var waferBuckets = new Dictionary<string, (List<double> xs, List<double> ys)>(StringComparer.Ordinal);

                for (int i = 0; i < rows.Length; i++)
                {
                    int r = rows[i];
                    xArr[i] = fxAll[r];
                    yArr[i] = fyAll[r];

                    if (state.UseWaferMedian)
                    {
                        string lw = lotWaferCol[r] ?? "";
                        if (!waferBuckets.TryGetValue(lw, out var pair))
                        {
                            pair = (new List<double>(), new List<double>());
                            waferBuckets[lw] = pair;
                        }
                        pair.xs.Add(fxAll[r]);
                        pair.ys.Add(fyAll[r]);
                    }
                }

                BoxStatsSummary xSt = QuickStats.ComputeBoxStats(xArr);
                BoxStatsSummary ySt = QuickStats.ComputeBoxStats(yArr);

                double[] plotXRaw;
                double[] plotYRaw;
                if (state.UseWaferMedian && waferBuckets.Count > 0)
                {
                    plotXRaw = new double[waferBuckets.Count];
                    plotYRaw = new double[waferBuckets.Count];
                    int k = 0;
                    foreach (var kv in waferBuckets)
                    {
                        plotXRaw[k] = QuickStats.MedianInPlace(kv.Value.xs.ToArray().AsSpan());
                        plotYRaw[k] = QuickStats.MedianInPlace(kv.Value.ys.ToArray().AsSpan());
                        k++;
                    }
                }
                else
                {
                    plotXRaw = xArr;
                    plotYRaw = yArr;
                }

                // Transform to log10 space if LogX / LogY enabled
                double[] plotX = new double[plotXRaw.Length];
                double[] plotY = new double[plotYRaw.Length];
                for (int i = 0; i < plotXRaw.Length; i++)
                {
                    plotX[i] = state.LogX ? Math.Log10(plotXRaw[i]) : plotXRaw[i];
                    plotY[i] = state.LogY ? Math.Log10(plotYRaw[i]) : plotYRaw[i];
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
                sp.MarkerShape = ScottPlot.MarkerShape.FilledCircle;
                sp.MarkerStyle.FillColor = spColor.WithAlpha(230);
                sp.MarkerStyle.OutlineColor = state.ShowMarkerEdge ? ScottPlot.Colors.Black : ScottPlot.Colors.Transparent;
                sp.MarkerStyle.OutlineWidth = state.ShowMarkerEdge ? 0.8f : 0f;
                sp.LegendText = gName;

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

                        double fx0 = state.LogX ? Math.Log10(Math.Max(1e-18, xSt.Min)) : xSt.Min;
                        double fx1 = state.LogX ? Math.Log10(Math.Max(1e-18, xSt.Max)) : xSt.Max;
                        double fy0 = a * fx0 + b;
                        double fy1 = a * fx1 + b;

                        var regLine = plt.Add.Line(fx0, fy0, fx1, fy1);
                        regLine.Color = spColor;
                        regLine.LineWidth = 2.0f;

                        if (!double.IsNaN(tgtY) && (!state.LogY || tgtY > 0) && Math.Abs(a) > 1e-18)
                        {
                            double tyFit = state.LogY ? Math.Log10(tgtY) : tgtY;
                            double solvedX = (tyFit - b) / a;
                            double vtAtTgt = state.LogX ? Math.Pow(10.0, solvedX) : solvedX;
                            xAtTgtYStr = FmtNum(vtAtTgt);
                            if (!double.IsNaN(tgtX))
                                deltaXStr = FmtNum(vtAtTgt - tgtX);
                        }

                        if (!double.IsNaN(tgtX) && (!state.LogX || tgtX > 0))
                        {
                            double txFit = state.LogX ? Math.Log10(tgtX) : tgtX;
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

            // Draw temporarily deleted points as red X markers (matching Python app.py:235-246)
            if (deletedPoints != null && deletedPoints.Count > 0)
            {
                List<double> dx = new List<double>();
                List<double> dy = new List<double>();
                foreach (var (rx, ry) in deletedPoints)
                {
                    if (state.LogX && rx <= 0) continue;
                    if (state.LogY && ry <= 0) continue;
                    dx.Add(state.LogX ? Math.Log10(rx) : rx);
                    dy.Add(state.LogY ? Math.Log10(ry) : ry);
                }
                if (dx.Count > 0)
                {
                    var delSp = plt.Add.ScatterPoints(dx.ToArray(), dy.ToArray());
                    delSp.Color = ScottPlot.Colors.Red;
                    delSp.MarkerShape = ScottPlot.MarkerShape.Eks;
                    delSp.MarkerSize = markerSize;
                    delSp.MarkerStyle.OutlineWidth = 1.5f;
                    delSp.LegendText = "Deleted (temp)";
                }
            }

            // Draw Target_X / Target_Y groups (with custom TargetColorHex + triangle markers)
            DrawTargetGroups(plt, state, targetXList, targetYList);

            // Draw multi-box Corner polygons (4 points per box, per-box color & width)
            DrawCornerPolygonsIfPresent(plt, state, fxAll, fyAll, globalXMin, globalYMax);

            // Draw Regression formula box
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

            // Configure Log10 or Linear tick formatters
            if (state.LogX) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Bottom);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Bottom);

            if (state.LogY) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

            plt.Title(state.Title);
            plt.XLabel(state.XTitle);
            plt.YLabel(state.YTitle);
            plt.Axes.Title.Label.FontSize = state.TitleFontSize;
            plt.Axes.Bottom.Label.FontSize = state.LabelFontSize;
            plt.Axes.Left.Label.FontSize = state.LabelFontSize;
            plt.Axes.Bottom.TickLabelStyle.FontSize = state.TickFontSize;
            plt.Axes.Left.TickLabelStyle.FontSize = state.TickFontSize;
            plt.Legend.FontSize = state.LegendFontSize;

            plt.ShowLegend();
            plt.Axes.AutoScale();

            ApplyOrSyncAxisRanges(plt, isNewSelection, isBoxMode: false, state.LogX, state.LogY, txtXMin, txtXMax, txtYMin, txtYMax);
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
            state.LastPlottedDf = null;

            string param = state.BoxParam;
            if (!df.HasDoubleColumn(param))
            {
                throw new KeyNotFoundException($"找不到參數：{param}");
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
            state.LogY = useLog;
            state.LogX = false;

            double[] rawCol = df.GetDoubleColumn(param);
            int[][] groupBuckets = df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            List<ScottPlot.Tick> xTicks = new List<ScottPlot.Tick>();

            // Collect filtered rows to populate LastPlottedDf for right-click sub-charts (FIX-11)
            bool[] boxKeepMask = new bool[df.RowCount];
            double[] scaledY = new double[df.RowCount];
            Array.Fill(scaledY, double.NaN);

            int pos = 1;
            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];
                List<(int rowIdx, double val)> gItems = new List<(int, double)>(rows.Length);

                for (int i = 0; i < rows.Length; i++)
                {
                    int r = rows[i];
                    double v = rawCol[r] * factor;
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (useLog)
                    {
                        v = Math.Abs(v);
                        if (v <= 0) continue;
                    }
                    gItems.Add((r, v));
                }

                // Per-group IQR filtering matching prepare_box_data in Python core_fixes.py
                if (state.IqrK >= 0 && gItems.Count >= 4)
                {
                    double[] tmp = gItems.Select(t => t.val).ToArray();
                    Array.Sort(tmp);
                    double q1 = QuickStats.QuantileSorted(tmp, 0.25);
                    double q3 = QuickStats.QuantileSorted(tmp, 0.75);
                    double iqr = q3 - q1;
                    if (iqr > 0)
                    {
                        double lo = q1 - state.IqrK * iqr;
                        double hi = q3 + state.IqrK * iqr;
                        gItems = gItems.Where(t => t.val >= lo && t.val <= hi).ToList();
                    }
                }

                if (gItems.Count == 0) continue;

                double[] gArr = new double[gItems.Count];
                for (int i = 0; i < gItems.Count; i++)
                {
                    gArr[i] = gItems[i].val;
                    boxKeepMask[gItems[i].rowIdx] = true;
                    scaledY[gItems[i].rowIdx] = gItems[i].val;
                }

                BoxStatsSummary st = QuickStats.ComputeBoxStats(gArr);

                // Transform box coordinates to log10 if useLog
                double q1Plot = useLog ? Math.Log10(st.Q1) : st.Q1;
                double medPlot = useLog ? Math.Log10(st.Median) : st.Median;
                double q3Plot = useLog ? Math.Log10(st.Q3) : st.Q3;
                double wLoPlot = useLog ? Math.Log10(st.WhiskerLow) : st.WhiskerLow;
                double wHiPlot = useLog ? Math.Log10(st.WhiskerHigh) : st.WhiskerHigh;

                var box = new ScottPlot.Box
                {
                    Position = pos,
                    BoxMin = q1Plot,
                    BoxMiddle = medPlot,
                    BoxMax = q3Plot,
                    WhiskerMin = wLoPlot,
                    WhiskerMax = wHiPlot
                };
                box.FillColor = ScottPlot.Colors.White;
                box.LineColor = ScottPlot.Colors.Black;
                box.LineWidth = 1.3f;
                plt.Add.Box(box);

                // Red median line overlay
                var medLine = plt.Add.Line(pos - 0.35, medPlot, pos + 0.35, medPlot);
                medLine.Color = ScottPlot.Colors.Red;
                medLine.LineWidth = 1.8f;

                // Draw fliers (outliers beyond whiskers) when ShowFliers is enabled (matching Python show_fliers_var)
                if (state.ShowFliers)
                {
                    List<double> fx = new List<double>();
                    List<double> fy = new List<double>();
                    for (int i = 0; i < gArr.Length; i++)
                    {
                        if (gArr[i] < st.WhiskerLow || gArr[i] > st.WhiskerHigh)
                        {
                            fx.Add(pos);
                            fy.Add(useLog ? Math.Log10(gArr[i]) : gArr[i]);
                        }
                    }
                    if (fx.Count > 0)
                    {
                        var flierSp = plt.Add.ScatterPoints(fx.ToArray(), fy.ToArray());
                        flierSp.Color = ScottPlot.Colors.Black;
                        flierSp.MarkerShape = ScottPlot.MarkerShape.OpenCircle;
                        flierSp.MarkerSize = 5;
                    }
                }

                // Vertical dashed separator line at pos + 0.5
                if (g < groupNames.Length - 1)
                {
                    var vSep = plt.Add.VerticalLine(pos + 0.5);
                    vSep.Color = ScottPlot.Colors.Gray.WithAlpha(140);
                    vSep.LineWidth = 0.8f;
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
                pos++;
            }

            // Store filtered df for right-click sub-windows
            ColumnarDataFrame boxDf = df.FilterRows(boxKeepMask);
            if (boxDf.RowCount > 0)
            {
                double[] filteredY = new double[boxDf.RowCount];
                int fi = 0;
                for (int i = 0; i < df.RowCount; i++)
                    if (boxKeepMask[i]) filteredY[fi++] = scaledY[i];
                boxDf.SetDoubleColumn("y_plot", filteredY);
                state.LastPlottedDf = boxDf;
                state.LastXSrcName = param;
                state.LastYSrcName = param;
            }

            // Draw LSL / TARGET / USL royalblue dashed lines
            foreach (var (val, lbl) in new[] { (lsl, "LSL"), (target, "TARGET"), (usl, "USL") })
            {
                if (double.IsNaN(val)) continue;
                if (useLog && val <= 0) continue;
                double lineY = useLog ? Math.Log10(val) : val;
                var hl = plt.Add.HorizontalLine(lineY);
                hl.Color = ScottPlot.Colors.RoyalBlue;
                hl.LineWidth = 2.0f;
                hl.LinePattern = ScottPlot.LinePattern.Dashed;
                hl.LegendText = lbl;
            }

            if (useLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(xTicks.ToArray());
            plt.Title($"{param} BoxPlot");
            plt.XLabel("Lot Group");
            plt.YLabel(param);
            plt.Axes.Title.Label.FontSize = state.TitleFontSize;
            plt.Axes.Bottom.Label.FontSize = state.LabelFontSize;
            plt.Axes.Left.Label.FontSize = state.LabelFontSize;
            plt.Axes.Bottom.TickLabelStyle.FontSize = state.TickFontSize;
            plt.Axes.Left.TickLabelStyle.FontSize = state.TickFontSize;

            plt.Axes.AutoScale();
            plt.Axes.SetLimitsX(0.25, Math.Max(2.25, pos - 0.25));

            ApplyOrSyncAxisRanges(plt, isNewSelection, isBoxMode: true, logX: false, logY: useLog, txtXMin, txtXMax, txtYMin, txtYMax);
        }

        private static void ApplyOrSyncAxisRanges(
            ScottPlot.Plot plt,
            bool isNewSelection,
            bool isBoxMode,
            bool logX,
            bool logY,
            TextBox? txtXMin,
            TextBox? txtXMax,
            TextBox? txtYMin,
            TextBox? txtYMax)
        {
            if (txtXMin == null || txtXMax == null || txtYMin == null || txtYMax == null)
                return;

            var limits = plt.Axes.GetLimits();
            if (isNewSelection)
            {
                double curY0 = logY ? Math.Pow(10.0, limits.Bottom) : limits.Bottom;
                double curY1 = logY ? Math.Pow(10.0, limits.Top) : limits.Top;
                txtYMin.Text = curY0.ToString("G6", CultureInfo.InvariantCulture);
                txtYMax.Text = curY1.ToString("G6", CultureInfo.InvariantCulture);
                if (!isBoxMode)
                {
                    double curX0 = logX ? Math.Pow(10.0, limits.Left) : limits.Left;
                    double curX1 = logX ? Math.Pow(10.0, limits.Right) : limits.Right;
                    txtXMin.Text = curX0.ToString("G6", CultureInfo.InvariantCulture);
                    txtXMax.Text = curX1.ToString("G6", CultureInfo.InvariantCulture);
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(txtYMin.Text) && !string.IsNullOrWhiteSpace(txtYMax.Text) &&
                    double.TryParse(txtYMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double y0) &&
                    double.TryParse(txtYMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double y1))
                {
                    if (y0 >= y1) throw new ArgumentException("Y 軸下限必須小於上限");
                    if (logY && y0 <= 0) throw new ArgumentException("Log Y 軸下限必須大於 0");
                    plt.Axes.SetLimitsY(logY ? Math.Log10(y0) : y0, logY ? Math.Log10(y1) : y1);
                }
                if (!isBoxMode &&
                    !string.IsNullOrWhiteSpace(txtXMin.Text) && !string.IsNullOrWhiteSpace(txtXMax.Text) &&
                    double.TryParse(txtXMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x0) &&
                    double.TryParse(txtXMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double x1))
                {
                    if (x0 >= x1) throw new ArgumentException("X 軸下限必須小於上限");
                    if (logX && x0 <= 0) throw new ArgumentException("Log X 軸下限必須大於 0");
                    plt.Axes.SetLimitsX(logX ? Math.Log10(x0) : x0, logX ? Math.Log10(x1) : x1);
                }
            }
        }

        private static void DrawTargetGroups(ScottPlot.Plot plt, PlotState state, List<double> targetX, List<double> targetY)
        {
            int n = Math.Min(targetX.Count, targetY.Count);
            if (n == 0) return;

            int groupSize = (n == 4 || n == 8 || n == 12) ? 4 : 3;
            ScottPlot.Color customTargetColor = ScottPlot.Color.FromHex(state.TargetColorHex);

            for (int start = 0, gi = 0; start < n; start += groupSize, gi++)
            {
                int end = Math.Min(n, start + groupSize);
                List<double> gx = new List<double>();
                List<double> gy = new List<double>();
                for (int i = start; i < end; i++)
                {
                    double xv = targetX[i], yv = targetY[i];
                    if (double.IsNaN(xv) || double.IsNaN(yv)) continue;
                    if (state.LogX && xv <= 0) continue;
                    if (state.LogY && yv <= 0) continue;
                    gx.Add(state.LogX ? Math.Log10(xv) : xv);
                    gy.Add(state.LogY ? Math.Log10(yv) : yv);
                }
                if (gx.Count == 0) continue;

                ScottPlot.Color lineColor = gi == 0 ? ScottPlot.Colors.Gray : (gi == 1 ? ScottPlot.Colors.DimGray : ScottPlot.Colors.Orange);
                if (gx.Count >= 2)
                {
                    var line = plt.Add.ScatterLine(gx.ToArray(), gy.ToArray());
                    line.Color = lineColor;
                    line.LineWidth = gi == 0 ? 2.0f : (gi == 1 ? 2.5f : 3.0f);
                    if (gi == 0) line.LinePattern = ScottPlot.LinePattern.Dashed;
                    else if (gi == 2) line.LinePattern = ScottPlot.LinePattern.Dotted;
                }
                if (gi == 0 || gi == 2)
                {
                    var mk = plt.Add.ScatterPoints(gx.ToArray(), gy.ToArray());
                    ScottPlot.Color mkColor = state.DoCorner ? customTargetColor : lineColor;
                    mk.Color = mkColor;
                    mk.MarkerShape = ScottPlot.MarkerShape.FilledTriangleUp;
                    mk.MarkerSize = 11;
                    mk.MarkerStyle.FillColor = mkColor;
                    mk.MarkerStyle.OutlineColor = ScottPlot.Colors.Black;
                    mk.MarkerStyle.OutlineWidth = 1.0f;
                    mk.LegendText = gi == 0 ? "Target" : "TV2 long term";
                }
            }
        }

        private static void DrawCornerPolygonsIfPresent(
            ScottPlot.Plot plt,
            PlotState state,
            double[] xAll,
            double[] yAll,
            double labelX,
            double labelY)
        {
            if (!state.DoCorner || string.IsNullOrWhiteSpace(state.CornerX) || string.IsNullOrWhiteSpace(state.CornerY))
                return;

            string[] xParts = state.CornerX.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] yParts = state.CornerY.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int n = Math.Min(xParts.Length, yParts.Length);
            if (n < 3) return;

            List<double> allX = new List<double>(n);
            List<double> allY = new List<double>(n);
            for (int i = 0; i < n; i++)
            {
                if (double.TryParse(xParts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double xv) &&
                    double.TryParse(yParts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double yv))
                {
                    allX.Add(xv);
                    allY.Add(yv);
                }
            }
            if (allX.Count < 3) return;

            // Match Python scatter.py: every 4 points forms a corner box (or 1 polygon if < 4)
            int nBoxes = allX.Count >= 4 ? allX.Count / 4 : 1;
            int ptsPerBox = allX.Count >= 4 ? 4 : allX.Count;

            for (int boxIdx = 0; boxIdx < nBoxes; boxIdx++)
            {
                int start = boxIdx * ptsPerBox;
                int count = Math.Min(ptsPerBox, allX.Count - start);
                if (count < 3) continue;

                List<double> rawPx = allX.GetRange(start, count);
                List<double> rawPy = allY.GetRange(start, count);

                string cHex = boxIdx < state.CornerBoxColors.Length
                    ? state.CornerBoxColors[boxIdx]
                    : (boxIdx == 0 ? "#FF0000" : "#808080");
                float lineW = boxIdx < state.CornerBoxWidths.Length
                    ? (float)Math.Max(0.1, state.CornerBoxWidths[boxIdx])
                    : 2.0f;
                ScottPlot.Color boxColor = ScottPlot.Color.FromHex(cHex);

                List<double> drawPx = new List<double>(count + 1);
                List<double> drawPy = new List<double>(count + 1);
                bool validLogBox = true;
                for (int k = 0; k < count; k++)
                {
                    if ((state.LogX && rawPx[k] <= 0) || (state.LogY && rawPy[k] <= 0))
                    {
                        validLogBox = false;
                        break;
                    }
                    drawPx.Add(state.LogX ? Math.Log10(rawPx[k]) : rawPx[k]);
                    drawPy.Add(state.LogY ? Math.Log10(rawPy[k]) : rawPy[k]);
                }
                if (!validLogBox) continue;
                drawPx.Add(drawPx[0]);
                drawPy.Add(drawPy[0]);

                var polyLine = plt.Add.ScatterLine(drawPx.ToArray(), drawPy.ToArray());
                polyLine.Color = boxColor;
                polyLine.LineWidth = lineW;
                if (boxIdx == 0) polyLine.LegendText = "Corner";

                if (boxIdx == 0 && xAll.Length > 0 && !double.IsInfinity(labelX) && !double.IsInfinity(labelY))
                {
                    int nIn = 0;
                    for (int i = 0; i < xAll.Length; i++)
                    {
                        if (IsPointInPolygon(xAll[i], yAll[i], rawPx, rawPy)) nIn++;
                    }
                    int nOut = xAll.Length - nIn;
                    double pct = (nIn * 100.0) / xAll.Length;
                    var txt = plt.Add.Text($"In: {nIn} Out: {nOut} = {pct:F2}%", labelX, labelY);
                    txt.LabelFontColor = boxColor;
                    txt.LabelFontSize = 11;
                }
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
            ColumnarDataFrame subDf = GetSubWindowDf();
            var winX = new BoxplotWindow(subDf, _state, startWithX: true);
            winX.Show(this);
            if (!string.IsNullOrEmpty(_state.YExpr) && _state.YExpr != _state.XExpr)
            {
                var winY = new BoxplotWindow(subDf, _state, startWithX: false);
                winY.Left = winX.Left + 40;
                winY.Top = winX.Top + 40;
                winY.Show(this);
            }
        }

        private void OpenBoxplotAndNppSubWindows()
        {
            ColumnarDataFrame subDf = GetSubWindowDf();
            new BoxplotWindow(subDf, _state, startWithX: false).Show(this);
            new ProbabilityChartWindow(subDf, _state, startWithX: false).Show(this);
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
                    _dfVersion++;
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
            List<string> pathList = paths.ToList();
            if (pathList.Count == 0) return;

            Stopwatch sw = Stopwatch.StartNew();
            _dfRaw = WatFileParsers.LoadMultipleFiles(pathList);
            _dfVersion++;
            _customGroupOrder = null;

            // Auto-load SPEC file.csv from same folder if present (matching Python data.py:292-295)
            string? folder = Path.GetDirectoryName(pathList[0]);
            if (!string.IsNullOrEmpty(folder))
            {
                string specPath = Path.Combine(folder, "SPEC file.csv");
                if (File.Exists(specPath))
                    _specMap = WatFileParsers.LoadSpecCsv(specPath);
            }

            sw.Stop();

            // Auto-open Wafer Grouping dialog for .rpt / .long / .ad5 / .parquet (matching Python data.py:55, 86-93)
            string ext = Path.GetExtension(pathList[0]).ToLowerInvariant();
            if (ext == ".rpt" || ext == ".long" || ext == ".ad5" || ext == ".parquet")
            {
                using WaferGroupingDialog dlg = new WaferGroupingDialog(_dfRaw);
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.GroupingChanged)
                {
                    _customGroupOrder = new List<string>(dlg.GroupOrder);
                }
            }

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
            _statusLabel.Text = $"已載入設定檔 ({_settings.Count(s => !s.IsBlankRow)} 組有效設定)";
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
                _dfVersion++;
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
                _customGroupOrder = new List<string>(dlg.GroupOrder);
                _dfVersion++;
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
                Title = "導出現有 data (CSV / Apache Parquet / RPT / LONG)",
                Filter = "CSV File (*.csv)|*.csv|Apache Parquet (*.parquet)|*.parquet|RPT Tab-Delimited (*.rpt)|*.rpt|LONG Format (*.long)|*.long",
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
                Title = "輸出 PPT (含 Fig menu 目錄頁，依 layout_type 分頁)",
                Filter = "PowerPoint Presentation (*.pptx)|*.pptx",
                FileName = $"WAT_Plots_Report_{DateTime.Now:yyyyMMdd_HHmmss}.pptx"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            List<PptSlideImageItem> slideItems = new List<PptSlideImageItem>();
            List<PlotSettingRow> rowsToExport = _settings.Count > 0 ? _settings : BuildDefaultPlotSettings();

            foreach (PlotSettingRow row in rowsToExport)
            {
                // FIX-19: Stop at first blank title / x / y row
                if (row.IsBlankRow || string.IsNullOrWhiteSpace(row.Title) ||
                    string.IsNullOrWhiteSpace(row.XPlot) || string.IsNullOrWhiteSpace(row.YPlot))
                    break;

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
                    FilterIqr = _state.FilterIqr,
                    ShowRegression = _state.ShowRegression,
                    HideFormula = _state.HideFormula,
                    IqrK = _state.IqrK,
                    ScatterSize = _state.ScatterSize,
                    ShowMarkerEdge = _state.ShowMarkerEdge,
                    ShowFliers = _state.ShowFliers,
                    UseWaferMedian = _state.UseWaferMedian,
                    Target = row.Target,
                    USL = row.USL,
                    LSL = row.LSL,
                    TargetXRaw = row.TargetXRaw,
                    TargetYRaw = row.TargetYRaw,
                    TargetColorHex = _state.TargetColorHex,
                    DoCorner = row.DoCorner,
                    CornerX = row.CornerXRaw,
                    CornerY = row.CornerYRaw,
                    CornerBoxColors = (string[])_state.CornerBoxColors.Clone(),
                    CornerBoxWidths = (double[])_state.CornerBoxWidths.Clone(),
                    TitleFontSize = _state.TitleFontSize,
                    LabelFontSize = _state.LabelFontSize,
                    TickFontSize = _state.TickFontSize,
                    LegendFontSize = _state.LegendFontSize,
                    GroupPaletteHex = new Dictionary<string, string>(_state.GroupPaletteHex),
                    ColorList = new List<string>(_state.ColorList)
                };

                using ScottPlot.Plot offscreenPlot = new ScottPlot.Plot();
                RenderStateOntoPlot(offscreenPlot, _dfActive, tempState, null);
                byte[] png = offscreenPlot.GetImageBytes(900, 600, ScottPlot.ImageFormat.Png);
                slideItems.Add(new PptSlideImageItem
                {
                    Category = row.Category,
                    Title = row.Title,
                    LayoutType = row.LayoutType,
                    PngBytes = png
                });
            }

            PptxExporter.ExportImagePptxByLayout(sfd.FileName, "WAT Plot Report", slideItems);
            MessageBox.Show(this, $"已成功匯出 {slideItems.Count} 張圖表至 PowerPoint (含 Fig menu 目錄頁):\n{sfd.FileName}", "PPTX 匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExportSummaryTableToPptx()
        {
            string? templatePath = null;
            DialogResult askTemplate = MessageBox.Show(
                this,
                "是否要指定自訂的 Summarytable.csv 範本檔？\n(選「否」將自動使用目前的 WAT 參數產生各 Group 中位數比較表)",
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
            MessageBox.Show(this, $"已成功匯出 Summary 表格 PPTX (含多層標籤合併、Diff.% 黃底標示與自動橫/縱分頁):\n{sfd.FileName}", "Summary PPTX 匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
