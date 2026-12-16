using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using RptPlotterCs.Core;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    /// <summary>
    /// Host panel that keeps its child FormsPlot strictly 1:1 square and centered,
    /// ensuring Wafer Maps remain true circles regardless of window resizing.
    /// </summary>
    public sealed class SquarePlotContainer : Panel
    {
        public FormsPlot PlotControl { get; }

        public SquarePlotContainer()
        {
            BackColor = System.Drawing.Color.White;
            PlotControl = new FormsPlot();
            Controls.Add(PlotControl);
            Resize += (_, _) => LayoutSquareChild();
        }

        public void LayoutSquareChild()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int side = Math.Max(80, Math.Min(w, h) - 6);
            PlotControl.SetBounds((w - side) / 2, (h - side) / 2, side, side);
        }
    }

    public sealed class WaferMapWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly TableLayoutPanel _gridPanel;
        private readonly ComboBox _cmbAxis;
        private readonly TextBox _txtRows;
        private readonly TextBox _txtCols;
        private readonly TextBox _txtPower;
        private readonly TextBox _txtFontSize;
        private readonly TextBox _txtDecimals;
        private readonly CheckBox _chkUniCbar;
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly DataGridView _statGrid;
        private readonly List<WaferMapGroupResult> _lastResults = new List<WaferMapGroupResult>();
        private readonly bool _isInitializing;

        public WaferMapWindow(ColumnarDataFrame df, PlotState state)
        {
            _isInitializing = true;
            _df = df;
            _state = state;
            Text = $"Wafer Map - {_state.YExpr}";
            Width = 1180;
            Height = 820;
            StartPosition = FormStartPosition.CenterParent;

            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            int nGroups = Math.Max(1, groups.Length);
            int defaultCols = Math.Min(3, nGroups);
            int defaultRows = (int)Math.Ceiling(nGroups / (double)defaultCols);

            // Top Control Bar using FlowLayoutPanel (prevents any DPI text overlap)
            FlowLayoutPanel topCtrl = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 4),
                BackColor = System.Drawing.Color.FromArgb(245, 247, 250)
            };

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "參數:", AutoSize = true, Margin = new Padding(2, 6, 2, 2) });
            _cmbAxis = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 8, 2) };
            _cmbAxis.Items.Add($"Y: {_state.YExpr}");
            _cmbAxis.Items.Add($"X: {_state.XExpr}");
            _cmbAxis.SelectedIndex = 0;
            _cmbAxis.SelectedIndexChanged += (_, _) => { if (!_isInitializing) RenderWaferMaps(); };
            topCtrl.Controls.Add(_cmbAxis);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "Rows:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtRows = new TextBox { Text = defaultRows.ToString(), Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtRows);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "Cols:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtCols = new TextBox { Text = defaultCols.ToString(), Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtCols);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "擴散權重(Power):", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtPower = new TextBox { Text = "2.0", Width = 48, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtPower);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "字體大小:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtFontSize = new TextBox { Text = "8", Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtFontSize);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "小數點位數:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtDecimals = new TextBox { Text = "2", Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtDecimals);

            _chkUniCbar = new CheckBox { Text = "統一 cbar", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkUniCbar.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWaferMaps(); };
            topCtrl.Controls.Add(_chkUniCbar);

            Button btnRedraw = new Button
            {
                Text = "重繪",
                Width = 68,
                Height = 27,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 2, 4, 2)
            };
            btnRedraw.Click += (_, _) => RenderWaferMaps();
            topCtrl.Controls.Add(btnRedraw);

            Button btnSave = new Button { Text = "儲存圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnSave.Click += (_, _) => SaveGridBitmap();
            topCtrl.Controls.Add(btnSave);

            Button btnCopy = new Button { Text = "複製圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnCopy.Click += (_, _) => CopyWindowToClipboard();
            topCtrl.Controls.Add(btnCopy);

            // Second bar: 選擇顯示群組 (matching Python wafer.py)
            GroupBox grpBox = new GroupBox
            {
                Text = "選擇顯示群組",
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(6, 2, 6, 2)
            };
            FlowLayoutPanel grpFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true
            };
            foreach (string g in groups)
            {
                CheckBox cb = new CheckBox
                {
                    Text = g,
                    Checked = true,
                    AutoSize = true,
                    Margin = new Padding(6, 2, 8, 2)
                };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWaferMaps(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }
            grpBox.Controls.Add(grpFlow);

            // Bottom panel: 統計預覽表 + 3 buttons (複製僅數據 / 複製完整表格 / 匯出統計 CSV)
            GroupBox bottomBox = new GroupBox
            {
                Text = "統計預覽表",
                Dock = DockStyle.Bottom,
                Height = 165,
                Padding = new Padding(6)
            };

            FlowLayoutPanel rightBtnCol = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 125,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false
            };
            Button btnCopyDataOnly = new Button { Text = "複製僅數據", Width = 112, Height = 28, Margin = new Padding(2) };
            btnCopyDataOnly.Click += (_, _) => CopyStatsTable(includeHeader: false);
            Button btnCopyFullTable = new Button { Text = "複製完整表格", Width = 112, Height = 28, Margin = new Padding(2) };
            btnCopyFullTable.Click += (_, _) => CopyStatsTable(includeHeader: true);
            Button btnExportCsv = new Button { Text = "匯出統計 CSV", Width = 112, Height = 28, Margin = new Padding(2) };
            btnExportCsv.Click += (_, _) => ExportWaferStatsCsv();
            rightBtnCol.Controls.AddRange(new Control[] { btnCopyDataOnly, btnCopyFullTable, btnExportCsv });

            _statGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
            _statGrid.Columns.Add("Group", "Group");
            _statGrid.Columns.Add("Count", "Count");
            _statGrid.Columns.Add("Mean", "Mean");
            _statGrid.Columns.Add("Std", "Std");
            _statGrid.Columns.Add("Median", "Median");
            _statGrid.Columns.Add("Min", "Min");
            _statGrid.Columns.Add("Max", "Max");

            bottomBox.Controls.Add(_statGrid);
            bottomBox.Controls.Add(rightBtnCol);

            // Center Wafer Grid
            _gridPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = System.Drawing.Color.White,
                Padding = new Padding(6)
            };

            Controls.Add(_gridPanel);
            Controls.Add(bottomBox);
            Controls.Add(grpBox);
            Controls.Add(topCtrl);

            _isInitializing = false;
            RenderWaferMaps();
        }

        private void RenderWaferMaps()
        {
            _gridPanel.SuspendLayout();
            _gridPanel.Controls.Clear();
            _statGrid.Rows.Clear();
            _lastResults.Clear();

            if (_df.RowCount == 0)
            {
                _gridPanel.ResumeLayout();
                return;
            }

            bool useY = _cmbAxis.SelectedIndex == 0;
            string expr = useY ? _state.YExpr : _state.XExpr;
            double factor = useY ? _state.YFactor : _state.XFactor;
            Text = $"Wafer Map - {expr}";

            int ncols = int.TryParse(_txtCols.Text, out int cVal) ? Math.Max(1, cVal) : 3;
            int nrows = int.TryParse(_txtRows.Text, out int rVal) ? Math.Max(1, rVal) : 2;
            double power = double.TryParse(_txtPower.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double pVal) ? Math.Max(0.5, pVal) : 2.0;
            float fontSize = float.TryParse(_txtFontSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fVal) ? Math.Clamp(fVal, 5f, 18f) : 8f;
            int dec = int.TryParse(_txtDecimals.Text, out int dVal) ? Math.Clamp(dVal, 0, 6) : 2;

            string plotColKey = useY ? "y_plot" : "x_plot";
            double[] vals = _df.HasDoubleColumn(plotColKey)
                ? _df.GetDoubleColumn(plotColKey)
                : ExpressionEngine.EvaluateExpression(_df, expr, factor, false);
            bool hasShotCols = _df.HasDoubleColumn("SHOT_X") && _df.HasDoubleColumn("SHOT_Y") &&
                               _df.HasDoubleColumn("X_step") && _df.HasDoubleColumn("Y_step");
            double[]? shotX = hasShotCols ? _df.GetDoubleColumn("SHOT_X") : null;
            double[]? shotY = hasShotCols ? _df.GetDoubleColumn("SHOT_Y") : null;
            double[]? stepX = hasShotCols ? _df.GetDoubleColumn("X_step") : null;
            double[]? stepY = hasShotCols ? _df.GetDoubleColumn("Y_step") : null;
            double[]? offX = _df.HasDoubleColumn("offset_X") ? _df.GetDoubleColumn("offset_X") : null;
            double[]? offY = _df.HasDoubleColumn("offset_Y") ? _df.GetDoubleColumn("offset_Y") : null;
            double[] xCoords = _df.HasDoubleColumn("x_coord") ? _df.GetDoubleColumn("x_coord") : new double[_df.RowCount];
            double[] yCoords = _df.HasDoubleColumn("y_coord") ? _df.GetDoubleColumn("y_coord") : new double[_df.RowCount];
            string[] sites = _df.GetStringColumn("Site");
            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            List<int> selectedGroupIndices = new List<int>();
            for (int g = 0; g < groupNames.Length; g++)
            {
                if (!_groupChecks.TryGetValue(groupNames[g], out CheckBox? cb) || cb.Checked)
                    selectedGroupIndices.Add(g);
            }

            if (nrows * ncols < selectedGroupIndices.Count)
            {
                nrows = (int)Math.Ceiling(selectedGroupIndices.Count / (double)ncols);
            }

            _gridPanel.ColumnCount = ncols;
            _gridPanel.RowCount = nrows;
            _gridPanel.ColumnStyles.Clear();
            _gridPanel.RowStyles.Clear();
            for (int c = 0; c < ncols; c++)
                _gridPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ncols));
            for (int r = 0; r < nrows; r++)
                _gridPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / nrows));

            double globalMin = double.PositiveInfinity;
            double globalMax = double.NegativeInfinity;

            foreach (int g in selectedGroupIndices)
            {
                string gName = groupNames[g];
                int[] rIdx = groupBuckets[g];
                double[] gv = new double[rIdx.Length];
                string[] gs = new string[rIdx.Length];

                WaferMapGroupResult res;
                if (hasShotCols && shotX != null && shotY != null && stepX != null && stepY != null)
                {
                    double[] gsx = new double[rIdx.Length];
                    double[] gsy = new double[rIdx.Length];
                    double[] gstx = new double[rIdx.Length];
                    double[] gsty = new double[rIdx.Length];
                    double[] gox = new double[rIdx.Length];
                    double[] goy = new double[rIdx.Length];
                    for (int i = 0; i < rIdx.Length; i++)
                    {
                        int row = rIdx[i];
                        gsx[i] = shotX[row];
                        gsy[i] = shotY[row];
                        gstx[i] = stepX[row];
                        gsty[i] = stepY[row];
                        gox[i] = offX != null ? offX[row] : 0.0;
                        goy[i] = offY != null ? offY[row] : 0.0;
                        gv[i] = vals[row];
                        gs[i] = sites[row];
                    }
                    res = WaferMapEngine.ComputeGroupWaferMapFromShotCoords(
                        gName, gsx, gsy, gstx, gsty, gox, goy, gv, gs, aggMethod: "median", gridResolution: 150, idwPower: power);
                }
                else
                {
                    double[] gx = new double[rIdx.Length];
                    double[] gy = new double[rIdx.Length];
                    for (int i = 0; i < rIdx.Length; i++)
                    {
                        int row = rIdx[i];
                        gx[i] = xCoords[row];
                        gy[i] = yCoords[row];
                        gv[i] = vals[row];
                        gs[i] = sites[row];
                    }
                    res = WaferMapEngine.ComputeGroupWaferMap(
                        gName, gx, gy, gv, gs, aggMethod: "median", gridResolution: 150, idwPower: power);
                }
                _lastResults.Add(res);
                if (res.Stats.Count > 0)
                {
                    globalMin = Math.Min(globalMin, res.Stats.Min);
                    globalMax = Math.Max(globalMax, res.Stats.Max);
                }
            }

            for (int idx = 0; idx < _lastResults.Count; idx++)
            {
                WaferMapGroupResult res = _lastResults[idx];
                SquarePlotContainer sq = new SquarePlotContainer { Dock = DockStyle.Fill };
                DrawSingleWaferPlot(sq.PlotControl, res, fontSize, dec, _chkUniCbar.Checked, globalMin, globalMax);
                _gridPanel.Controls.Add(sq, idx % ncols, idx / ncols);
                sq.LayoutSquareChild();

                var st = res.Stats;
                _statGrid.Rows.Add(
                    res.GroupName,
                    st.Count.ToString(),
                    st.Mean.ToString("G5", CultureInfo.InvariantCulture),
                    st.Std.ToString("G5", CultureInfo.InvariantCulture),
                    st.Median.ToString("G5", CultureInfo.InvariantCulture),
                    st.Min.ToString("G5", CultureInfo.InvariantCulture),
                    st.Max.ToString("G5", CultureInfo.InvariantCulture));
            }

            _gridPanel.ResumeLayout();
        }

        private static void DrawSingleWaferPlot(
            FormsPlot fp,
            WaferMapGroupResult res,
            float fontSize,
            int decimals,
            bool unifiedCbar,
            double globalMin,
            double globalMax)
        {
            var plt = fp.Plot;
            plt.Clear();

            var hm = plt.Add.Heatmap(res.GridZ);
            hm.Extent = new ScottPlot.CoordinateRect(-res.WaferRadiusMm, res.WaferRadiusMm, -res.WaferRadiusMm, res.WaferRadiusMm);
            if (unifiedCbar && globalMax > globalMin && !double.IsInfinity(globalMin) && res.GridSize >= 2)
            {
                res.GridZ[0, 0] = globalMin;
                res.GridZ[0, res.GridSize - 1] = globalMax;
            }
            plt.Add.ColorBar(hm);

            // 150mm Wafer circle
            var circle = plt.Add.Circle(0, 0, res.WaferRadiusMm);
            circle.LineColor = ScottPlot.Colors.Black;
            circle.LineWidth = 2.0f;
            circle.FillColor = ScottPlot.Colors.Transparent;

            // Notch circle at bottom (0, -150) matching Python patches.Circle((0, -wafer_radius), 4.0)
            var notch = plt.Add.Circle(0, -res.WaferRadiusMm, 4.5);
            notch.LineColor = ScottPlot.Colors.Black;
            notch.LineWidth = 1.5f;
            notch.FillColor = ScottPlot.Colors.White;

            string fmt = $"F{decimals}";
            foreach (DiePoint die in res.Dies)
            {
                double halfW = Math.Max(4.0, die.StepXmm / 2.0);
                double halfH = Math.Max(4.0, die.StepYmm / 2.0);
                var rect = plt.Add.Rectangle(die.Xmm - halfW, die.Xmm + halfW, die.Ymm - halfH, die.Ymm + halfH);
                rect.LineColor = ScottPlot.Colors.Black.WithAlpha(160);
                rect.LineWidth = 0.8f;
                rect.FillColor = ScottPlot.Colors.Transparent;

                var txt = plt.Add.Text(die.Value.ToString(fmt, CultureInfo.InvariantCulture), die.Xmm, die.Ymm);
                txt.LabelFontColor = ScottPlot.Colors.Black;
                txt.LabelFontSize = fontSize;
            }

            // Lock 1:1 equal aspect ratio so wafer circle never stretches
                        plt.Axes.SetLimits(-162, 162, -162, 162);
            plt.Title(res.GroupName);
                        fp.Refresh();
        }

        private void CopyStatsTable(bool includeHeader)
        {
            if (_statGrid.Rows.Count == 0) return;
            StringBuilder sb = new StringBuilder();
            if (includeHeader)
            {
                List<string> headers = new List<string>();
                foreach (DataGridViewColumn col in _statGrid.Columns)
                    headers.Add(col.HeaderText);
                sb.AppendLine(string.Join("\t", headers));
            }
            foreach (DataGridViewRow row in _statGrid.Rows)
            {
                List<string> cells = new List<string>();
                foreach (DataGridViewCell cell in row.Cells)
                    cells.Add(Convert.ToString(cell.Value) ?? "");
                sb.AppendLine(string.Join("\t", cells));
            }
            Clipboard.SetText(sb.ToString());
            MessageBox.Show(this, "統計表已複製到剪貼簿！", "複製完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ExportWaferStatsCsv()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "匯出晶圓統計 CSV",
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = $"WaferMap_Stats_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            using StreamWriter sw = new StreamWriter(sfd.FileName, false, new UTF8Encoding(true));
            sw.WriteLine("Group,Count,Mean,Std,Median,Min,Max");
            foreach (DataGridViewRow row in _statGrid.Rows)
            {
                List<string> cells = new List<string>();
                foreach (DataGridViewCell cell in row.Cells)
                    cells.Add(Convert.ToString(cell.Value) ?? "");
                sw.WriteLine(string.Join(",", cells));
            }
            MessageBox.Show(this, $"已匯出統計 CSV 至:\n{sfd.FileName}", "匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void SaveGridBitmap()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 Wafer Map 圖片",
                Filter = "PNG Image (*.png)|*.png",
                FileName = $"WaferMap_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _gridPanel.Width), Math.Max(1, _gridPanel.Height));
            _gridPanel.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            MessageBox.Show(this, $"已儲存圖片至:\n{sfd.FileName}", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyWindowToClipboard()
        {
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _gridPanel.Width), Math.Max(1, _gridPanel.Height));
            _gridPanel.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            Clipboard.SetImage(bmp);
            MessageBox.Show(this, "晶圓圖已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public sealed class RadiusPlotWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly FormsPlot _formsPlot;
        private readonly RadioButton _rbY;
        private readonly RadioButton _rbX;
        private readonly CheckBox _chkLogY;
        private readonly TextBox _txtNcol;
        private readonly TextBox _txtFontSize;
        private readonly TextBox _txtPad;
        private readonly Dictionary<string, CheckBox> _groupChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly bool _isInitializing;

        public RadiusPlotWindow(ColumnarDataFrame df, PlotState state, bool startWithX = false)
        {
            _isInitializing = true;
            _df = df;
            _state = state;
            string initName = startWithX ? _state.XExpr : _state.YExpr;
            Text = $"Radius Trend - {initName}";
            Width = 820;
            Height = 680;
            StartPosition = FormStartPosition.CenterParent;

            FlowLayoutPanel topCtrl = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 4)
            };

            _rbY = new RadioButton { Text = $"Y ({_state.YExpr})", Checked = !startWithX, AutoSize = true, Margin = new Padding(4, 5, 4, 2) };
            _rbX = new RadioButton { Text = $"X ({_state.XExpr})", Checked = startWithX, AutoSize = true, Margin = new Padding(4, 5, 8, 2) };
            _rbY.CheckedChanged += (_, _) => { if (!_isInitializing) RenderRadiusPlot(); };
            _rbX.CheckedChanged += (_, _) => { if (!_isInitializing) RenderRadiusPlot(); };
            topCtrl.Controls.Add(_rbY);
            topCtrl.Controls.Add(_rbX);

            _chkLogY = new CheckBox
            {
                Text = "Y軸 Log",
                Checked = startWithX ? _state.LogX : _state.LogY,
                AutoSize = true,
                Margin = new Padding(4, 5, 8, 2)
            };
            _chkLogY.CheckedChanged += (_, _) => { if (!_isInitializing) RenderRadiusPlot(); };
            topCtrl.Controls.Add(_chkLogY);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "Legend ncol:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtNcol = new TextBox { Text = "4", Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtNcol);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "字體大小:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtFontSize = new TextBox { Text = "9", Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtFontSize);

            topCtrl.Controls.Add(new System.Windows.Forms.Label { Text = "標題間距:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtPad = new TextBox { Text = "20", Width = 42, Margin = new Padding(2, 3, 6, 2) };
            topCtrl.Controls.Add(_txtPad);

            Button btnApply = new Button
            {
                Text = "套用並重繪",
                Width = 95,
                Height = 27,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 2, 4, 2)
            };
            btnApply.Click += (_, _) => RenderRadiusPlot();
            topCtrl.Controls.Add(btnApply);

            Button btnCopy = new Button { Text = "複製到剪貼簿", Width = 105, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnCopy.Click += (_, _) => BoxplotWindow.CopyPlotToClipboard(_formsPlot);
            topCtrl.Controls.Add(btnCopy);

            Button btnSave = new Button { Text = "儲存圖片", Width = 85, Height = 27, Margin = new Padding(4, 2, 4, 2) };
            btnSave.Click += (_, _) => BoxplotWindow.SavePlotImage(_formsPlot, "RadiusPlot");
            topCtrl.Controls.Add(btnSave);

            GroupBox grpBox = new GroupBox
            {
                Text = "群組篩選",
                Dock = DockStyle.Top,
                Height = 50,
                Padding = new Padding(6, 2, 6, 2)
            };
            FlowLayoutPanel grpFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            foreach (string g in groups)
            {
                CheckBox cb = new CheckBox { Text = g, Checked = true, AutoSize = true, Margin = new Padding(6, 2, 8, 2) };
                cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderRadiusPlot(); };
                _groupChecks[g] = cb;
                grpFlow.Controls.Add(cb);
            }
            grpBox.Controls.Add(grpFlow);

            _formsPlot = new FormsPlot { Dock = DockStyle.Fill };
            Controls.Add(_formsPlot);
            Controls.Add(grpBox);
            Controls.Add(topCtrl);

            _isInitializing = false;
            RenderRadiusPlot();
        }

        private void RenderRadiusPlot()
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
            Text = $"Radius Trend - {label}";
            bool useLog = _chkLogY.Checked;

            string plotColKey = useY ? "y_plot" : "x_plot";
            double[] vals = _df.HasDoubleColumn(plotColKey)
                ? _df.GetDoubleColumn(plotColKey)
                : ExpressionEngine.EvaluateExpression(_df, expr, factor, false);
            double[] radii = _df.ComputeRadiusColumn();
            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            float fsize = float.TryParse(_txtFontSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fs) ? Math.Max(6f, fs) : 9f;

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                if (_groupChecks.TryGetValue(gName, out CheckBox? cb) && !cb.Checked)
                    continue;

                int[] rows = groupBuckets[g];
                List<(double r, double v)> pairs = new List<(double r, double v)>(rows.Length);
                var radiusBucket = new SortedDictionary<double, List<double>>();

                for (int i = 0; i < rows.Length; i++)
                {
                    int idx = rows[i];
                    double r = radii[idx];
                    double v = vals[idx];
                    if (double.IsNaN(r) || double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (useLog)
                    {
                        v = Math.Abs(v);
                        if (v <= 0) continue;
                        v = Math.Log10(v);
                    }
                    pairs.Add((r, v));
                    double rKey = Math.Round(r, 2);
                    if (!radiusBucket.TryGetValue(rKey, out var rList))
                    {
                        rList = new List<double>();
                        radiusBucket[rKey] = rList;
                    }
                    rList.Add(v);
                }
                if (pairs.Count == 0) continue;

                double[] rx = new double[pairs.Count];
                double[] ry = new double[pairs.Count];
                for (int i = 0; i < pairs.Count; i++)
                {
                    rx[i] = pairs[i].r;
                    ry[i] = pairs[i].v;
                }

                string hex = _state.GetGroupColorHex(gName, g);
                ScottPlot.Color spColor = ScottPlot.Color.FromHex(hex);

                var pts = plt.Add.ScatterPoints(rx, ry);
                pts.Color = spColor.WithAlpha(165);
                pts.MarkerSize = 5;
                pts.LegendText = gName;

                // Median by radius + double rolling(3) mean matching Python wafer.py
                if (radiusBucket.Count >= 2)
                {
                    double[] medR = new double[radiusBucket.Count];
                    double[] medV = new double[radiusBucket.Count];
                    int k = 0;
                    foreach (var kv in radiusBucket)
                    {
                        medR[k] = kv.Key;
                        double[] arr = kv.Value.ToArray();
                        medV[k] = QuickStats.MedianInPlace(arr.AsSpan());
                        k++;
                    }
                    double[] smooth = medV.Length >= 3 ? WaferMapEngine.DoubleRollingMean(medR, medV, 3) : medV;
                    var line = plt.Add.ScatterLine(medR, smooth);
                    line.Color = spColor;
                    line.LineWidth = 2.0f;
                }
            }

            // Draw Target / SPEC horizontal reference lines matching Python wafer.py:451-461
            string targetStr = useY ? _state.TargetYRaw : _state.TargetXRaw;
            var tVals = RptConstants.ParseCommaFloatsKeepNaN(targetStr);
            for (int pIdx = 0; pIdx < Math.Min(3, tVals.Count); pIdx++)
            {
                double fv = tVals[pIdx];
                if (double.IsNaN(fv)) continue;
                if (useLog)
                {
                    fv = Math.Abs(fv);
                    if (fv <= 0) continue;
                    fv = Math.Log10(fv);
                }
                var hl = plt.Add.HorizontalLine(fv);
                hl.Color = ScottPlot.Colors.Red.WithAlpha(200);
                hl.LineWidth = 1.2f;
                if (pIdx != 1) hl.LinePattern = ScottPlot.LinePattern.Dashed;
            }

            if (useLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

            plt.Title($"{label} vs. Radius");
            plt.XLabel("Radius (mm)");
            plt.YLabel(label);
            plt.Legend.FontSize = fsize;
            plt.ShowLegend();
            plt.Axes.AutoScale();
            _formsPlot.Refresh();
        }
    }
}
