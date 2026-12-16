using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using RptPlotterCs.Analysis;
using RptPlotterCs.Core;
using ScottPlot.WinForms;

namespace RptPlotterCs.UI
{
    public sealed class KChartWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly List<PlotSettingRow> _settings;
        private readonly Dictionary<string, SpecEntry> _specMap;
        private readonly PlotState _state;
        private readonly FormsPlot _formsPlot;

        // 6-Tab Editor Controls matching Python kchart.py
        private TextBox _txtTitle = null!;
        private TextBox _txtFontFamily = null!;
        private TextBox _txtTitleSize = null!;
        private CheckBox _chkTitleBold = null!;
        private TextBox _txtTitleColor = null!;

        private TextBox _txtXLabel = null!;
        private TextBox _txtYLabel = null!;
        private TextBox _txtXTickAngle = null!;
        private CheckBox _chkShowXTicks = null!;
        private CheckBox _chkShowYTicks = null!;

        private TextBox _txtLineWidth = null!;
        private ComboBox _cmbLineStyle = null!;
        private TextBox _txtMarkerSize = null!;
        private CheckBox _chkShowSpec = null!;
        private TextBox _txtSpecWidth = null!;
        private TextBox _txtSpecColor = null!;
        private CheckBox _chkShowZero = null!;
        private TextBox _txtZeroColor = null!;

        private ComboBox _cmbGroupColorTarget = null!;
        private Panel _pnlGroupColorPreview = null!;
        private readonly Dictionary<string, string> _groupColors = new Dictionary<string, string>(StringComparer.Ordinal);

        private CheckBox _chkShowLegend = null!;
        private CheckBox _chkLegendFrame = null!;
        private TextBox _txtLegendCols = null!;

        private TextBox _txtYMin = null!;
        private TextBox _txtYMax = null!;
        private ComboBox _cmbGridAxis = null!;
        private TextBox _txtExportDpi = null!;
        private ComboBox _cmbKIdx = null!;

        private double _autoLimit = 2.0;

        public KChartWindow(
            ColumnarDataFrame df,
            List<PlotSettingRow> settings,
            Dictionary<string, SpecEntry> specMap,
            PlotState state)
        {
            _df = df;
            _settings = settings;
            _specMap = specMap;
            _state = state;

            Text = "K-chart 1－圖表編輯器";
            Width = 1280;
            Height = 860;
            MinimumSize = new System.Drawing.Size(980, 680);
            StartPosition = FormStartPosition.CenterParent;

            _df.GetOrBuildGroupBucketIndex(out string[] groups);
            for (int i = 0; i < groups.Length; i++)
            {
                _groupColors[groups[i]] = _state.GetGroupColorHex(groups[i], i);
            }

            // Bottom Controls Panel (docked Bottom first, matching Python kchart.py)
            Panel bottomControls = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 290,
                Padding = new Padding(8)
            };

            TabControl notebook = new TabControl
            {
                Dock = DockStyle.Top,
                Height = 215
            };

            // Tab 1: 標題
            TabPage tabTitle = new TabPage("標題");
            TableLayoutPanel gTitle = CreateTwoColGrid();
            _txtTitle = AddGridTextField(gTitle, 0, "圖表標題", "K-chart 1");
            _txtFontFamily = AddGridTextField(gTitle, 1, "共用字型名稱", "Microsoft JhengHei UI");
            _txtTitleSize = AddGridTextField(gTitle, 2, "標題字體大小", "14");
            _chkTitleBold = AddGridCheckField(gTitle, 3, "標題粗體", true);
            _txtTitleColor = AddGridColorField(gTitle, 4, "標題顏色", "#000000");
            tabTitle.Controls.Add(gTitle);

            // Tab 2: 座標軸
            TabPage tabAxes = new TabPage("座標軸");
            TableLayoutPanel gAxes = CreateTwoColGrid();
            _txtXLabel = AddGridTextField(gAxes, 0, "X 軸標題", "");
            _txtYLabel = AddGridTextField(gAxes, 1, "Y 軸標題", "K-value");
            _txtXTickAngle = AddGridTextField(gAxes, 2, "X 刻度角度", "45");
            _chkShowXTicks = AddGridCheckField(gAxes, 3, "顯示 X 刻度文字", true);
            _chkShowYTicks = AddGridCheckField(gAxes, 4, "顯示 Y 刻度文字", true);
            tabAxes.Controls.Add(gAxes);

            // Tab 3: 線條
            TabPage tabLines = new TabPage("線條");
            TableLayoutPanel gLines = CreateTwoColGrid();
            _txtLineWidth = AddGridTextField(gLines, 0, "資料線條粗細", "1.8");
            _cmbLineStyle = AddGridComboField(gLines, 1, "資料線條樣式", new[] { "-", "--", ":", "None" }, "-");
            _txtMarkerSize = AddGridTextField(gLines, 2, "Marker 大小", "7");
            _chkShowSpec = AddGridCheckField(gLines, 3, "顯示 ±1 參考線", true);
            _txtSpecWidth = AddGridTextField(gLines, 4, "±1 參考線粗細", "2.0");
            _txtSpecColor = AddGridColorField(gLines, 5, "±1 參考線顏色", "#FF0000");
            _chkShowZero = AddGridCheckField(gLines, 6, "顯示零基準線", true);
            _txtZeroColor = AddGridColorField(gLines, 7, "零基準線顏色", "#808080");
            tabLines.Controls.Add(gLines);

            // Tab 4: 配色
            TabPage tabColor = new TabPage("配色");
            FlowLayoutPanel colorFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(12)
            };
            colorFlow.Controls.Add(new System.Windows.Forms.Label { Text = "單一群組:", AutoSize = true, Margin = new Padding(4, 8, 4, 4) });
            _cmbGroupColorTarget = new ComboBox { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4, 4, 8, 4) };
            foreach (string g in groups) _cmbGroupColorTarget.Items.Add(g);
            if (_cmbGroupColorTarget.Items.Count > 0) _cmbGroupColorTarget.SelectedIndex = 0;

            _pnlGroupColorPreview = new Panel
            {
                Width = 80,
                Height = 26,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(4, 4, 8, 4)
            };
            UpdateGroupColorPreview();
            _cmbGroupColorTarget.SelectedIndexChanged += (_, _) => UpdateGroupColorPreview();

            Button btnPickGrpColor = new Button { Text = "設定此群組顏色", Width = 130, Height = 28, Margin = new Padding(4, 3, 8, 4) };
            btnPickGrpColor.Click += (_, _) => PickSingleGroupColor();

            Button btnRestoreColors = new Button { Text = "恢復原始群組顏色", Width = 140, Height = 28, Margin = new Padding(4, 3, 8, 4) };
            btnRestoreColors.Click += (_, _) =>
            {
                for (int i = 0; i < groups.Length; i++)
                    _groupColors[groups[i]] = _state.GetGroupColorHex(groups[i], i);
                UpdateGroupColorPreview();
                RenderKChart();
            };
            colorFlow.Controls.AddRange(new Control[] { _cmbGroupColorTarget, _pnlGroupColorPreview, btnPickGrpColor, btnRestoreColors });
            tabColor.Controls.Add(colorFlow);

            // Tab 5: 圖例
            TabPage tabLegend = new TabPage("圖例");
            TableLayoutPanel gLegend = CreateTwoColGrid();
            _chkShowLegend = AddGridCheckField(gLegend, 0, "顯示圖例", true);
            _chkLegendFrame = AddGridCheckField(gLegend, 1, "顯示圖例外框", true);
            _txtLegendCols = AddGridTextField(gLegend, 2, "圖例欄數", Math.Min(4, Math.Max(1, groups.Length)).ToString());
            tabLegend.Controls.Add(gLegend);

            // Tab 6: 排版／輸出
            TabPage tabLayout = new TabPage("排版／輸出");
            TableLayoutPanel gLayout = CreateTwoColGrid();
            _txtYMin = AddGridTextField(gLayout, 0, "Y 軸下限", "-2.0");
            _txtYMax = AddGridTextField(gLayout, 1, "Y 軸上限", "2.0");
            _cmbGridAxis = AddGridComboField(gLayout, 2, "格線方向", new[] { "both", "x", "y", "none" }, "both");
            _txtExportDpi = AddGridTextField(gLayout, 3, "輸出 DPI", "300");
            tabLayout.Controls.Add(gLayout);

            notebook.TabPages.AddRange(new[] { tabTitle, tabAxes, tabLines, tabColor, tabLegend, tabLayout });

            // Action Buttons Row at bottom of controls
            FlowLayoutPanel actionFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                Padding = new Padding(4, 6, 4, 4)
            };

            actionFlow.Controls.Add(new System.Windows.Forms.Label { Text = "K-chart:", AutoSize = true, Margin = new Padding(2, 7, 2, 0) });
            _cmbKIdx = new ComboBox { Width = 78, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 3, 8, 0) };
            var allKPointsInit = DeviceAndWellEngine.ComputeKChartPoints(_df, _settings, _specMap, _state.UseWaferMedian);
            var kIndices = allKPointsInit.Select(p => p.KIdx).Distinct().OrderBy(s => s).ToArray();
            if (kIndices.Length == 0) kIndices = new[] { "1" };
            _cmbKIdx.Items.AddRange(kIndices);
            _cmbKIdx.SelectedIndex = 0;
            _cmbKIdx.SelectedIndexChanged += (_, _) =>
            {
                string ki = _cmbKIdx.SelectedItem?.ToString() ?? "1";
                Text = $"K-chart {ki}－圖表編輯器";
                _txtTitle.Text = $"K-chart {ki}";
                RenderKChart(initialAutoY: true);
            };
            actionFlow.Controls.Add(_cmbKIdx);

            Button AddActionBtn(string text, EventHandler onClick)
            {
                Button b = new Button { Text = text, Width = 110, Height = 30, Margin = new Padding(0, 0, 8, 0) };
                b.Click += onClick;
                actionFlow.Controls.Add(b);
                return b;
            }

            AddActionBtn("套用設定", (_, _) => RenderKChart());
            AddActionBtn("恢復預設", (_, _) => ResetDefaults());
            AddActionBtn("自動 Y 軸", (_, _) =>
            {
                _txtYMin.Text = (-_autoLimit).ToString("F2", CultureInfo.InvariantCulture);
                _txtYMax.Text = _autoLimit.ToString("F2", CultureInfo.InvariantCulture);
                RenderKChart();
            });
            AddActionBtn("儲存圖片", (_, _) => SaveKChartImage());
            AddActionBtn("複製到剪貼簿", (_, _) => BoxplotWindow.CopyPlotToClipboard(_formsPlot));
            AddActionBtn("關閉", (_, _) => Close());

            bottomControls.Controls.Add(notebook);
            bottomControls.Controls.Add(actionFlow);

            _formsPlot = new FormsPlot { Dock = DockStyle.Fill };

            Controls.Add(_formsPlot);
            Controls.Add(bottomControls);

            RenderKChart(initialAutoY: true);
        }

        private static TableLayoutPanel CreateTwoColGrid()
        {
            TableLayoutPanel tlp = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 4,
                Padding = new Padding(8),
                AutoScroll = true
            };
            tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145f));
            tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145f));
            tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            return tlp;
        }

        private static TextBox AddGridTextField(TableLayoutPanel tlp, int index, string label, string defaultVal)
        {
            int row = index / 2;
            int col = (index % 2) * 2;
            tlp.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            }, col, row);

            TextBox tb = new TextBox
            {
                Text = defaultVal,
                Width = 180,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(4)
            };
            tlp.Controls.Add(tb, col + 1, row);
            return tb;
        }

        private static CheckBox AddGridCheckField(TableLayoutPanel tlp, int index, string label, bool defaultVal)
        {
            int row = index / 2;
            int col = (index % 2) * 2;
            tlp.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            }, col, row);

            CheckBox cb = new CheckBox
            {
                Checked = defaultVal,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            };
            tlp.Controls.Add(cb, col + 1, row);
            return cb;
        }

        private static ComboBox AddGridComboField(TableLayoutPanel tlp, int index, string label, string[] items, string defaultVal)
        {
            int row = index / 2;
            int col = (index % 2) * 2;
            tlp.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            }, col, row);

            ComboBox cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 160,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            };
            cb.Items.AddRange(items);
            cb.SelectedItem = defaultVal;
            tlp.Controls.Add(cb, col + 1, row);
            return cb;
        }

        private TextBox AddGridColorField(TableLayoutPanel tlp, int index, string label, string defaultHex)
        {
            int row = index / 2;
            int col = (index % 2) * 2;
            tlp.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(4)
            }, col, row);

            FlowLayoutPanel fp = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(2) };
            TextBox tb = new TextBox { Text = defaultHex, Width = 100, Margin = new Padding(2, 3, 4, 2) };
            Button btn = new Button { Text = "選色", Width = 52, Height = 25, Margin = new Padding(2) };
            btn.Click += (_, _) =>
            {
                using ColorDialog cd = new ColorDialog { Color = PaletteEditorDialog.ParseHexToDrawingColor(tb.Text) };
                if (cd.ShowDialog(this) == DialogResult.OK)
                    tb.Text = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
            };
            fp.Controls.Add(tb);
            fp.Controls.Add(btn);
            tlp.Controls.Add(fp, col + 1, row);
            return tb;
        }

        private void UpdateGroupColorPreview()
        {
            string? g = _cmbGroupColorTarget.SelectedItem?.ToString();
            if (g != null && _groupColors.TryGetValue(g, out string? hex))
            {
                _pnlGroupColorPreview.BackColor = PaletteEditorDialog.ParseHexToDrawingColor(hex);
            }
        }

        private void PickSingleGroupColor()
        {
            string? g = _cmbGroupColorTarget.SelectedItem?.ToString();
            if (string.IsNullOrEmpty(g)) return;
            using ColorDialog cd = new ColorDialog
            {
                Color = PaletteEditorDialog.ParseHexToDrawingColor(_groupColors.TryGetValue(g, out string? h) ? h : "#1c32d6")
            };
            if (cd.ShowDialog(this) == DialogResult.OK)
            {
                _groupColors[g] = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                UpdateGroupColorPreview();
                RenderKChart();
            }
        }

        private void ResetDefaults()
        {
            _txtTitle.Text = "K-chart 1";
            _txtYLabel.Text = "K-value";
            _txtLineWidth.Text = "1.8";
            _txtMarkerSize.Text = "7";
            _chkShowSpec.Checked = true;
            _chkShowZero.Checked = true;
            _txtYMin.Text = (-_autoLimit).ToString("F2", CultureInfo.InvariantCulture);
            _txtYMax.Text = _autoLimit.ToString("F2", CultureInfo.InvariantCulture);
            RenderKChart();
        }

        private void SaveKChartImage()
        {
            double dpi = double.TryParse(_txtExportDpi.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? Math.Clamp(d, 72.0, 600.0) : 300.0;
            double scale = dpi / 96.0;
            int w = (int)Math.Clamp(_formsPlot.Width * scale, 960, 4800);
            int h = (int)Math.Clamp(_formsPlot.Height * scale, 640, 3200);
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 K-chart 圖片",
                Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg|SVG Vector (*.svg)|*.svg",
                FileName = $"KChart_{_cmbKIdx.SelectedItem ?? "1"}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            string ext = System.IO.Path.GetExtension(sfd.FileName).ToLowerInvariant();
            if (ext == ".svg") _formsPlot.Plot.SaveSvg(sfd.FileName, w, h);
            else if (ext == ".jpg" || ext == ".jpeg") _formsPlot.Plot.SaveJpeg(sfd.FileName, w, h);
            else _formsPlot.Plot.SavePng(sfd.FileName, w, h);
            MessageBox.Show(this, $"已儲存圖片 ({dpi:F0} DPI)：\n{sfd.FileName}", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void RenderKChart(bool initialAutoY = false)
        {
            var plt = _formsPlot.Plot;
            plt.Clear();

            string selectedKIdx = _cmbKIdx.SelectedItem?.ToString() ?? "1";
            List<PlotSettingRow> effectiveSettings = _settings.Count > 0 ? _settings : BuildDefaultKChartSettings();
            List<KChartPoint> allKPoints = DeviceAndWellEngine.ComputeKChartPoints(_df, effectiveSettings, _specMap, _state.UseWaferMedian);
            if (allKPoints.Count == 0)
            {
                effectiveSettings = BuildDefaultKChartSettings();
                allKPoints = DeviceAndWellEngine.ComputeKChartPoints(_df, effectiveSettings, _specMap, _state.UseWaferMedian);
            }

            List<KChartPoint> kPoints = allKPoints.Where(p => p.KIdx == selectedKIdx).ToList();
            if (kPoints.Count == 0) kPoints = allKPoints;

            if (kPoints.Count == 0)
            {
                plt.Title("設定檔中沒有包含 K-chart 的有效項目");
                _formsPlot.Refresh();
                return;
            }

            List<string> xLabels = new List<string>();
            double maxAbs = 0.0;
            foreach (var kp in kPoints)
            {
                if (!xLabels.Contains(kp.ColExpr)) xLabels.Add(kp.ColExpr);
                if (!double.IsNaN(kp.KValue) && !double.IsInfinity(kp.KValue))
                    maxAbs = Math.Max(maxAbs, Math.Abs(kp.KValue));
            }
            _autoLimit = Math.Max(1.5, maxAbs * 1.15);
            if (initialAutoY)
            {
                _txtYMin.Text = (-_autoLimit).ToString("F2", CultureInfo.InvariantCulture);
                _txtYMax.Text = _autoLimit.ToString("F2", CultureInfo.InvariantCulture);
            }

            float lw = float.TryParse(_txtLineWidth.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float lwf) ? Math.Max(0f, lwf) : 1.8f;
            float ms = float.TryParse(_txtMarkerSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float msf) ? Math.Max(0f, msf) : 7f;
            string lineStyle = _cmbLineStyle.SelectedItem?.ToString() ?? "-";

            _df.GetOrBuildGroupBucketIndex(out string[] groupNames);
            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                List<double> xs = new List<double>();
                List<double> ys = new List<double>();

                for (int idx = 0; idx < xLabels.Count; idx++)
                {
                    string colExpr = xLabels[idx];
                    KChartPoint? match = kPoints.Find(p => p.GroupName == gName && p.ColExpr == colExpr);
                    if (match != null && !double.IsNaN(match.KValue) && !double.IsInfinity(match.KValue))
                    {
                        xs.Add(idx);
                        ys.Add(match.KValue);
                    }
                }
                if (xs.Count == 0) continue;

                string hex = _groupColors.TryGetValue(gName, out string? h) ? h : _state.GetGroupColorHex(gName, g);
                var sp = plt.Add.Scatter(xs.ToArray(), ys.ToArray());
                sp.Color = ScottPlot.Color.FromHex(hex);
                sp.LineWidth = lineStyle == "None" ? 0f : lw;
                sp.MarkerSize = ms;
                if (lineStyle == "--") sp.LinePattern = ScottPlot.LinePattern.Dashed;
                else if (lineStyle == ":") sp.LinePattern = ScottPlot.LinePattern.Dotted;
                sp.LegendText = gName;
            }

            if (_chkShowSpec.Checked)
            {
                float specW = float.TryParse(_txtSpecWidth.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sw) ? sw : 2.0f;
                ScottPlot.Color specC = ScottPlot.Color.FromHex(_txtSpecColor.Text);
                var hPos = plt.Add.HorizontalLine(1.0);
                hPos.Color = specC;
                hPos.LineWidth = specW;
                var hNeg = plt.Add.HorizontalLine(-1.0);
                hNeg.Color = specC;
                hNeg.LineWidth = specW;
            }

            if (_chkShowZero.Checked)
            {
                var hZero = plt.Add.HorizontalLine(0.0);
                hZero.Color = ScottPlot.Color.FromHex(_txtZeroColor.Text);
                hZero.LineWidth = 1.2f;
                hZero.LinePattern = ScottPlot.LinePattern.Dashed;
            }

            if (_chkShowXTicks.Checked)
            {
                ScottPlot.Tick[] ticks = new ScottPlot.Tick[xLabels.Count];
                for (int i = 0; i < xLabels.Count; i++)
                    ticks[i] = new ScottPlot.Tick(i, xLabels[i]);
                plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);
                float rot = float.TryParse(_txtXTickAngle.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float ra) ? ra : 45f;
                plt.Axes.Bottom.TickLabelStyle.Rotation = rot;
                plt.Axes.Bottom.TickLabelStyle.IsVisible = true;
            }
            else
            {
                plt.Axes.Bottom.TickLabelStyle.IsVisible = false;
            }
            plt.Axes.Left.TickLabelStyle.IsVisible = _chkShowYTicks.Checked;

            float titleSize = float.TryParse(_txtTitleSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float tsz) ? Math.Max(6f, tsz) : 14f;
            plt.Title(_txtTitle.Text);
            plt.Axes.Title.Label.FontSize = titleSize;
            plt.Axes.Title.Label.Bold = _chkTitleBold.Checked;
            plt.Axes.Title.Label.ForeColor = ScottPlot.Color.FromHex(_txtTitleColor.Text);
            if (!string.IsNullOrWhiteSpace(_txtFontFamily.Text))
                plt.Axes.Title.Label.FontName = _txtFontFamily.Text.Trim();

            plt.XLabel(_txtXLabel.Text);
            plt.YLabel(_txtYLabel.Text);

            string gridAxis = _cmbGridAxis.SelectedItem?.ToString() ?? "both";
            plt.Grid.IsVisible = gridAxis != "none";
            plt.Grid.XAxisStyle.IsVisible = gridAxis == "both" || gridAxis == "x";
            plt.Grid.YAxisStyle.IsVisible = gridAxis == "both" || gridAxis == "y";

            if (_chkShowLegend.Checked)
            {
                plt.ShowLegend();
                plt.Legend.OutlineColor = _chkLegendFrame.Checked ? ScottPlot.Colors.Gray : ScottPlot.Colors.Transparent;
            }
            else
            {
                plt.HideLegend();
            }

            double yMin = double.TryParse(_txtYMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double ym0) ? ym0 : -_autoLimit;
            double yMax = double.TryParse(_txtYMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double ym1) ? ym1 : _autoLimit;
            plt.Axes.AutoScaleX();
            if (yMax > yMin) plt.Axes.SetLimitsY(yMin, yMax);
            _formsPlot.Refresh();
        }

        private List<PlotSettingRow> BuildDefaultKChartSettings()
        {
            var list = new List<PlotSettingRow>();
            foreach (string col in _df.DoubleColumnNames)
            {
                if (col == "x_coord" || col == "y_coord" || col == "Radius (mm)" ||
                    col == "SHOT_X" || col == "SHOT_Y" || col == "X_step" || col == "Y_step" ||
                    col == "offset_X" || col == "offset_Y")
                    continue;

                double[] vals = _df.GetDoubleColumn(col);
                BoxStatsSummary st = QuickStats.ComputeBoxStats(vals);
                if (st.Count == 0) continue;
                double span = st.Std > 1e-12 ? 2.5 * st.Std : Math.Max(1e-6, Math.Abs(st.Median) * 0.1);
                list.Add(new PlotSettingRow
                {
                    Category = "K-chart 1",
                    Title = col,
                    XPlot = col,
                    Target = st.Median,
                    LSL = st.Median - span,
                    USL = st.Median + span
                });
                if (list.Count >= 12) break;
            }
            return list;
        }
    }

    public sealed class WlTrendWindow : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly PlotState _state;
        private readonly Dictionary<string, SpecEntry> _specMap;
        private readonly RadioButton _rbFinMode;
        private readonly RadioButton _rbNoFinMode;
        private readonly ComboBox _cmbFinDevice;
        private readonly ComboBox _cmbNoFinDevice;
        private readonly ComboBox _cmbNoFinTestkey;
        private readonly ComboBox _cmbNoFinSweepMode;
        private readonly ComboBox _cmbNoFinFixedVal;
        private readonly TextBox _txtNcol;
        private readonly TextBox _txtFontSize;
        private readonly TextBox _txtMarkerSize;
        private readonly CheckBox _chkForceLine;
        private readonly CheckBox _chkLeakageLog;
        private readonly CheckBox _chkXLog;
        private readonly FlowLayoutPanel _noFinItemFlow;
        private readonly Dictionary<string, CheckBox> _noFinItemChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private readonly TableLayoutPanel _plotGrid;
        private readonly List<FormsPlot> _subplots = new List<FormsPlot>();
        private List<NoFinWlRecord> _noFinRecords = new List<NoFinWlRecord>();
        private bool _isInitializing;

        public WlTrendWindow(ColumnarDataFrame df, PlotState state, Dictionary<string, SpecEntry>? specMap = null)
        {
            _isInitializing = true;
            _df = df;
            _state = state;
            _specMap = specMap ?? new Dictionary<string, SpecEntry>(StringComparer.OrdinalIgnoreCase);
            Text = "Thru-W/L Trend Charts (Fin 2x3 & No-Fin W/L Sweep)";
            Width = 1300;
            Height = 860;
            StartPosition = FormStartPosition.CenterParent;

            _noFinRecords = DeviceAndWellEngine.ParseNoFinWlColumns(_df);

            FlowLayoutPanel topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 4),
                BackColor = System.Drawing.Color.FromArgb(245, 247, 250)
            };

            _rbFinMode = new RadioButton { Text = "Fin 模式 (2x3: Ldes & Nfin)", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
            _rbNoFinMode = new RadioButton { Text = "No-Fin 模式 (W/L Sweep)", Checked = false, AutoSize = true, Margin = new Padding(4, 5, 10, 2) };
            _rbFinMode.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            _rbNoFinMode.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_rbFinMode);
            topBar.Controls.Add(_rbNoFinMode);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Fin Device:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbFinDevice = new ComboBox { Width = 115, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 8, 2) };
            _cmbFinDevice.Items.AddRange(new object[] { "NMOS_uLVT", "PMOS_uLVT", "NMOS_RVT", "PMOS_RVT" });
            _cmbFinDevice.SelectedIndex = 0;
            _cmbFinDevice.SelectedIndexChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_cmbFinDevice);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "No-Fin Dev:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbNoFinDevice = new ComboBox { Width = 80, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            var devs = _noFinRecords.Select(r => r.Device).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToArray();
            if (devs.Length == 0) devs = new[] { "N", "P" };
            _cmbNoFinDevice.Items.AddRange(devs);
            _cmbNoFinDevice.SelectedIndex = 0;
            _cmbNoFinDevice.SelectedIndexChanged += (_, _) => { if (!_isInitializing) { RefreshNoFinSelectors(); RenderWlTrend(); } };
            topBar.Controls.Add(_cmbNoFinDevice);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Type:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbNoFinTestkey = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            var tks = _noFinRecords.Select(r => r.TestkeyType).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToArray();
            if (tks.Length == 0) tks = new[] { "DEFAULT" };
            _cmbNoFinTestkey.Items.AddRange(tks);
            _cmbNoFinTestkey.SelectedIndex = 0;
            _cmbNoFinTestkey.SelectedIndexChanged += (_, _) => { if (!_isInitializing) { RefreshNoFinSelectors(); RenderWlTrend(); } };
            topBar.Controls.Add(_cmbNoFinTestkey);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "No-Fin X軸:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbNoFinSweepMode = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 6, 2) };
            _cmbNoFinSweepMode.Items.AddRange(new object[] { "固定Width → 畫Length", "固定Length → 畫Width" });
            _cmbNoFinSweepMode.SelectedIndex = 0;
            _cmbNoFinSweepMode.SelectedIndexChanged += (_, _) => { if (!_isInitializing) { RefreshNoFinSelectors(); RenderWlTrend(); } };
            topBar.Controls.Add(_cmbNoFinSweepMode);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "固定尺寸(um):", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _cmbNoFinFixedVal = new ComboBox { Width = 78, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 2, 8, 2) };
            _cmbNoFinFixedVal.SelectedIndexChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_cmbNoFinFixedVal);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "Legend 欄數:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtNcol = new TextBox { Text = "7", Width = 38, Margin = new Padding(2, 3, 6, 2) };
            topBar.Controls.Add(_txtNcol);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "字體:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtFontSize = new TextBox { Text = "8", Width = 38, Margin = new Padding(2, 3, 6, 2) };
            topBar.Controls.Add(_txtFontSize);

            topBar.Controls.Add(new System.Windows.Forms.Label { Text = "點大小:", AutoSize = true, Margin = new Padding(4, 6, 2, 2) });
            _txtMarkerSize = new TextBox { Text = "6", Width = 38, Margin = new Padding(2, 3, 6, 2) };
            topBar.Controls.Add(_txtMarkerSize);

            _chkForceLine = new CheckBox { Text = "強制連線", Checked = true, AutoSize = true, Margin = new Padding(6, 5, 6, 2) };
            _chkForceLine.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_chkForceLine);

            _chkLeakageLog = new CheckBox { Text = "IOF 使用 Log Y", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
            _chkLeakageLog.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_chkLeakageLog);

            _chkXLog = new CheckBox { Text = "No-Fin X軸 Log", Checked = true, AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
            _chkXLog.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
            topBar.Controls.Add(_chkXLog);

            Button btnApply = new Button
            {
                Text = "套用並重繪",
                Width = 90,
                Height = 27,
                BackColor = System.Drawing.Color.FromArgb(224, 240, 255),
                Margin = new Padding(6, 2, 4, 2)
            };
            btnApply.Click += (_, _) => RenderWlTrend();
            topBar.Controls.Add(btnApply);

            // Second bar: No-Fin WAT Item multi-select
            GroupBox itemBox = new GroupBox
            {
                Text = "No-Fin WAT Items 勾選",
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(6, 2, 6, 2)
            };
            _noFinItemFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
            itemBox.Controls.Add(_noFinItemFlow);

            // Bottom bar
            FlowLayoutPanel bottomBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 42,
                Padding = new Padding(10, 5, 10, 5)
            };
            Button btnSave = new Button { Text = "儲存圖片", Width = 100, Height = 28, Margin = new Padding(4, 2, 8, 2) };
            btnSave.Click += (_, _) => SaveGridPng();
            Button btnCopy = new Button { Text = "複製到剪貼簿", Width = 115, Height = 28, Margin = new Padding(4, 2, 8, 2) };
            btnCopy.Click += (_, _) => CopyGridToClipboard();
            Button btnClose = new Button { Text = "關閉視窗", Width = 95, Height = 28, Margin = new Padding(20, 2, 4, 2) };
            btnClose.Click += (_, _) => Close();
            bottomBar.Controls.AddRange(new Control[] { btnSave, btnCopy, btnClose });

            _plotGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 2,
                BackColor = System.Drawing.Color.White
            };

            Controls.Add(_plotGrid);
            Controls.Add(bottomBar);
            Controls.Add(itemBox);
            Controls.Add(topBar);

            RefreshNoFinSelectors();
            _isInitializing = false;
            RenderWlTrend();
        }

        private void RefreshNoFinSelectors()
        {
            bool prevInit = _isInitializing;
            _isInitializing = true;
            try
            {
                string dev = _cmbNoFinDevice.SelectedItem?.ToString() ?? "N";
                string tk = _cmbNoFinTestkey.SelectedItem?.ToString() ?? "DEFAULT";
                bool sweepLength = _cmbNoFinSweepMode.SelectedIndex == 0;

                var filtered = _noFinRecords.Where(r =>
                    string.Equals(r.Device, dev, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.TestkeyType, tk, StringComparison.OrdinalIgnoreCase)).ToList();

                // Populate fixed dimension values (sorted descending so largest is default like Python)
                var fixedVals = filtered
                    .Select(r => sweepLength ? r.Width : r.Length)
                    .Distinct()
                    .OrderByDescending(v => v)
                    .ToList();
                string prevFixed = _cmbNoFinFixedVal.Text;
                _cmbNoFinFixedVal.Items.Clear();
                foreach (double fv in fixedVals)
                    _cmbNoFinFixedVal.Items.Add(fv.ToString("G", CultureInfo.InvariantCulture));
                if (_cmbNoFinFixedVal.Items.Contains(prevFixed))
                    _cmbNoFinFixedVal.SelectedItem = prevFixed;
                else if (_cmbNoFinFixedVal.Items.Count > 0)
                    _cmbNoFinFixedVal.SelectedIndex = 0;

                // Populate WAT Item checkboxes
                var items = filtered.Select(r => r.WatItem).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
                _noFinItemFlow.Controls.Clear();
                _noFinItemChecks.Clear();

                Button btnAll = new Button { Text = "全選", Width = 48, Height = 22, Margin = new Padding(2) };
                btnAll.Click += (_, _) => { foreach (var cb in _noFinItemChecks.Values) cb.Checked = true; RenderWlTrend(); };
                Button btnClr = new Button { Text = "清除", Width = 48, Height = 22, Margin = new Padding(2, 2, 8, 2) };
                btnClr.Click += (_, _) => { foreach (var cb in _noFinItemChecks.Values) cb.Checked = false; RenderWlTrend(); };
                _noFinItemFlow.Controls.Add(btnAll);
                _noFinItemFlow.Controls.Add(btnClr);

                foreach (string it in items)
                {
                    CheckBox cb = new CheckBox { Text = it, Checked = true, AutoSize = true, Margin = new Padding(4, 3, 6, 2) };
                    cb.CheckedChanged += (_, _) => { if (!_isInitializing) RenderWlTrend(); };
                    _noFinItemChecks[it] = cb;
                    _noFinItemFlow.Controls.Add(cb);
                }
            }
            finally
            {
                _isInitializing = prevInit;
            }
        }

        private void EnsureGridSubplots(int count, int cols)
        {
            int c = Math.Max(1, cols);
            int r = Math.Max(1, (int)Math.Ceiling(count / (double)c));
            _plotGrid.SuspendLayout();
            _plotGrid.Controls.Clear();
            _subplots.Clear();
            _plotGrid.ColumnCount = c;
            _plotGrid.RowCount = r;
            _plotGrid.ColumnStyles.Clear();
            _plotGrid.RowStyles.Clear();
            for (int ci = 0; ci < c; ci++) _plotGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / c));
            for (int ri = 0; ri < r; ri++) _plotGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / r));
            for (int i = 0; i < count; i++)
            {
                var fp = new FormsPlot { Dock = DockStyle.Fill };
                _subplots.Add(fp);
                _plotGrid.Controls.Add(fp, i % c, i / c);
            }
            _plotGrid.ResumeLayout();
        }

        private void RenderWlTrend()
        {
            float ms = float.TryParse(_txtMarkerSize.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float mVal) ? Math.Max(2f, mVal) : 6f;
            bool forceLine = _chkForceLine.Checked;
            bool logIof = _chkLeakageLog.Checked;

            int[][] groupBuckets = _df.GetOrBuildGroupBucketIndex(out string[] groupNames);

            if (_rbFinMode.Checked)
            {
                RenderFinMode(groupNames, groupBuckets, ms, forceLine, logIof);
            }
            else
            {
                RenderNoFinMode(groupNames, groupBuckets, ms, forceLine, logIof);
            }
        }

        private void RenderFinMode(string[] groupNames, int[][] groupBuckets, float markerSize, bool forceLine, bool logIof)
        {
            EnsureGridSubplots(6, 3);
            string devType = _cmbFinDevice.SelectedItem?.ToString() ?? "NMOS_uLVT";
            Text = $"{devType} Thru-W/L Trend Charts";

            (string prefix, string vts, string ids, string iof, string suffix, string label) cfg = devType switch
            {
                "PMOS_uLVT" => ("Pfet", "VtsP", "IONDP", "IOFDP", "p7V_uL", "uLVT"),
                "NMOS_RVT" => ("Nfet", "VtsN", "IONDN", "IOFDN", "p7V_R", "RVT"),
                "PMOS_RVT" => ("Pfet", "VtsP", "IONDP", "IOFDP", "p7V_R", "RVT"),
                _ => ("Nfet", "VtsN", "IONDN", "IOFDN", "p7V_uL", "uLVT")
            };

            double[] lValues = { 0.016, 0.02, 0.036, 0.072, 0.25 };
            string[] lStrs = { "p016", "p02", "p036", "p072", "p25" };
            double[] finValues = { 1, 2, 3, 4, 20 };
            string[] finStrs = { "fin1", "fin2", "fin3", "fin4", "fin20" };

            DrawFinSubplot(_subplots[0], lValues, lStrs, cfg.vts, cfg.suffix, isLMode: true, $"{cfg.prefix} {cfg.label} Vts-Ldes", groupNames, groupBuckets, markerSize, forceLine, logIof);
            DrawFinSubplot(_subplots[1], lValues, lStrs, cfg.ids, cfg.suffix, isLMode: true, $"{cfg.prefix} {cfg.label} IDS-Ldes", groupNames, groupBuckets, markerSize, forceLine, logIof);
            DrawFinSubplot(_subplots[2], lValues, lStrs, cfg.iof, cfg.suffix, isLMode: true, $"{cfg.prefix} {cfg.label} IOF-Ldes", groupNames, groupBuckets, markerSize, forceLine, logIof);

            DrawFinSubplot(_subplots[3], finValues, finStrs, cfg.vts, cfg.suffix, isLMode: false, $"{cfg.prefix} {cfg.label} Vts-Nfin", groupNames, groupBuckets, markerSize, forceLine, logIof);
            DrawFinSubplot(_subplots[4], finValues, finStrs, cfg.ids, cfg.suffix, isLMode: false, $"{cfg.prefix} {cfg.label} IDS-Nfin", groupNames, groupBuckets, markerSize, forceLine, logIof);
            DrawFinSubplot(_subplots[5], finValues, finStrs, cfg.iof, cfg.suffix, isLMode: false, $"{cfg.prefix} {cfg.label} IOF-Nfin", groupNames, groupBuckets, markerSize, forceLine, logIof);
        }

        private void DrawFinSubplot(
            FormsPlot fp,
            double[] xValues,
            string[] xStrs,
            string paramPrefix,
            string suffix,
            bool isLMode,
            string titleName,
            string[] groupNames,
            int[][] groupBuckets,
            float markerSize,
            bool forceLine,
            bool logIof)
        {
            var plt = fp.Plot;
            plt.Clear();

            bool isIof = paramPrefix.Contains("IOF", StringComparison.OrdinalIgnoreCase);
            bool isIon = paramPrefix.Contains("ION", StringComparison.OrdinalIgnoreCase);

            for (int g = 0; g < groupNames.Length; g++)
            {
                string gName = groupNames[g];
                int[] rows = groupBuckets[g];
                List<double> xs = new List<double>();
                List<double> ys = new List<double>();

                for (int idx = 0; idx < xStrs.Length; idx++)
                {
                    string xStr = xStrs[idx];
                    string col = isLMode
                        ? $"{paramPrefix}_fin4_{xStr}_{suffix}"
                        : $"{paramPrefix}_{xStr}_p016_{suffix}";

                    if (!_df.HasDoubleColumn(col)) continue;
                    double[] colData = _df.GetDoubleColumn(col);

                    double normFactor = 1.0;
                    if (!isLMode && (isIon || isIof))
                    {
                        double finNum = xValues[idx];
                        normFactor = ((10.0 + 48.0 * (finNum - 1.0)) / 1000.0) / finNum;
                    }

                    double[] valid = new double[rows.Length];
                    int vc = 0;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        double v = colData[rows[i]];
                        if (!double.IsNaN(v) && !double.IsInfinity(v))
                            valid[vc++] = v * normFactor;
                    }
                    if (vc == 0) continue;

                    double med = QuickStats.MedianInPlace(valid.AsSpan(0, vc));
                    if (isIof && logIof)
                    {
                        med = Math.Abs(med);
                        if (med <= 0) continue;
                        med = Math.Log10(med);
                    }
                    xs.Add(Math.Log10(xValues[idx]));
                    ys.Add(med);
                }

                if (xs.Count == 0) continue;
                string hex = _state.GetGroupColorHex(gName, g);
                var sp = plt.Add.Scatter(xs.ToArray(), ys.ToArray());
                sp.Color = ScottPlot.Color.FromHex(hex);
                sp.MarkerSize = markerSize;
                sp.LineWidth = forceLine ? 1.6f : 1.0f;
                sp.LegendText = gName;
            }

            if (isLMode)
            {
                ScottPlot.Tick[] lTicks =
                {
                    new ScottPlot.Tick(-2.0, "0.01"),
                    new ScottPlot.Tick(-1.0, "0.1"),
                    new ScottPlot.Tick(0.0, "1")
                };
                plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(lTicks);
                plt.XLabel("Ldes (um)");
            }
            else
            {
                ScottPlot.Tick[] fTicks =
                {
                    new ScottPlot.Tick(0.0, "1"),
                    new ScottPlot.Tick(1.0, "10"),
                    new ScottPlot.Tick(2.0, "100")
                };
                plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(fTicks);
                plt.XLabel("Nfin");
            }

            string yLabel = paramPrefix.Contains("Vts", StringComparison.OrdinalIgnoreCase)
                ? "Vts"
                : (isIon ? "IDS" : "IOF");
            if (!isLMode && (isIon || isIof)) yLabel += " (Norm per Fin)";
            if (isIof && logIof) yLabel = $"Log10({yLabel})";

            if (isIof && logIof) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
            else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

            plt.Title(titleName);
            plt.YLabel(yLabel);
            plt.ShowLegend();
            plt.Axes.AutoScale();
            fp.Refresh();
        }

        private void RenderNoFinMode(string[] groupNames, int[][] groupBuckets, float markerSize, bool forceLine, bool logIof)
        {
            string dev = _cmbNoFinDevice.SelectedItem?.ToString() ?? "N";
            string tk = _cmbNoFinTestkey.SelectedItem?.ToString() ?? "DEFAULT";
            bool sweepLength = _cmbNoFinSweepMode.SelectedIndex == 0;
            bool xLog = _chkXLog.Checked;
            Text = $"No-Fin Thru W/L Trend Charts | Device={dev} | Type={tk}";

            var filtered = _noFinRecords.Where(r =>
                string.Equals(r.Device, dev, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.TestkeyType, tk, StringComparison.OrdinalIgnoreCase)).ToList();

            var items = _noFinItemChecks.Where(kv => kv.Value.Checked).Select(kv => kv.Key).ToList();
            if (items.Count == 0)
            {
                EnsureGridSubplots(1, 1);
                _subplots[0].Plot.Title("請勾選至少一個 WAT Item");
                _subplots[0].Refresh();
                return;
            }

            int cols = Math.Min(3, items.Count);
            EnsureGridSubplots(items.Count, cols);

            double selectedFixed = double.TryParse(_cmbNoFinFixedVal.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double sfv)
                ? sfv
                : double.NaN;

            for (int i = 0; i < items.Count; i++)
            {
                var plt = _subplots[i].Plot;
                plt.Clear();

                string item = items[i];
                var itemRecs = filtered.Where(r => string.Equals(r.WatItem, item, StringComparison.OrdinalIgnoreCase)).ToList();
                if (itemRecs.Count == 0)
                {
                    _subplots[i].Refresh();
                    continue;
                }

                double fixedVal = !double.IsNaN(selectedFixed)
                    ? selectedFixed
                    : (sweepLength ? itemRecs.Max(r => r.Width) : itemRecs.Max(r => r.Length));

                var geomRecs = itemRecs.Where(r =>
                    Math.Abs((sweepLength ? r.Width : r.Length) - fixedVal) < 1e-6).ToList();

                bool isIof = item.StartsWith("IOF", StringComparison.OrdinalIgnoreCase);
                bool isId = item.StartsWith("ID", StringComparison.OrdinalIgnoreCase) || item.StartsWith("ION", StringComparison.OrdinalIgnoreCase);

                for (int g = 0; g < groupNames.Length; g++)
                {
                    string gName = groupNames[g];
                    int[] rows = groupBuckets[g];
                    var pts = new List<(double x, double y)>();

                    foreach (var rec in geomRecs)
                    {
                        if (!_df.HasDoubleColumn(rec.Column)) continue;
                        double[] col = _df.GetDoubleColumn(rec.Column);
                        double[] valid = new double[rows.Length];
                        int vc = 0;
                        for (int r = 0; r < rows.Length; r++)
                        {
                            double v = col[rows[r]];
                            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                            if (isIof && logIof)
                            {
                                v = Math.Abs(v);
                                if (v <= 0) continue;
                            }
                            if (rec.Width > 0)
                            {
                                if (isIof) v = v / rec.Width * 1e12;
                                else if (isId) v = v / rec.Width * 1e6;
                            }
                            valid[vc++] = v;
                        }
                        if (vc == 0) continue;
                        double med = QuickStats.MedianInPlace(valid.AsSpan(0, vc));
                        if (isIof && logIof) med = Math.Log10(Math.Max(1e-18, med));
                        double xVal = sweepLength ? rec.Length : rec.Width;
                        if (xLog && xVal <= 0) continue;
                        pts.Add((xLog ? Math.Log10(xVal) : xVal, med));
                    }

                    if (pts.Count == 0) continue;
                    pts.Sort((a, b) => a.x.CompareTo(b.x));
                    double[] xs = pts.Select(p => p.x).ToArray();
                    double[] ys = pts.Select(p => p.y).ToArray();

                    string hex = _state.GetGroupColorHex(gName, g);
                    var sp = plt.Add.Scatter(xs, ys);
                    sp.Color = ScottPlot.Color.FromHex(hex);
                    sp.MarkerSize = markerSize;
                    sp.LineWidth = forceLine ? 1.6f : 1.0f;
                    sp.LegendText = gName;
                }

                // Draw SPEC Target points/lines from specMap if available for this geometry
                List<double> specXs = new List<double>();
                List<double> specTs = new List<double>();
                foreach (var rec in geomRecs.OrderBy(r => sweepLength ? r.Length : r.Width))
                {
                    if (_specMap.TryGetValue(rec.Column, out SpecEntry? spec) && !double.IsNaN(spec.Target))
                    {
                        double xv = sweepLength ? rec.Length : rec.Width;
                        double tv = spec.Target;
                        if (isIof && logIof) { tv = Math.Abs(tv); if (tv <= 0) continue; tv = Math.Log10(tv); }
                        if (xLog && xv <= 0) continue;
                        specXs.Add(xLog ? Math.Log10(xv) : xv);
                        specTs.Add(tv);
                    }
                }
                if (specXs.Count > 0)
                {
                    var spT = plt.Add.Scatter(specXs.ToArray(), specTs.ToArray());
                    spT.Color = ScottPlot.Colors.Black;
                    spT.MarkerShape = ScottPlot.MarkerShape.FilledTriangleUp;
                    spT.MarkerSize = 8;
                    spT.LinePattern = ScottPlot.LinePattern.Dashed;
                    spT.LegendText = "SPEC Target";
                }

                if (xLog) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Bottom);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Bottom);
                if (isIof && logIof) ScottPlotHelpers.ApplyLog10TickFormatter(plt.Axes.Left);
                else ScottPlotHelpers.ApplyLinearTickFormatter(plt.Axes.Left);

                string fixedDesc = sweepLength ? $"Width={fixedVal:G}um" : $"Length={fixedVal:G}um";
                plt.Title($"{item} ({fixedDesc})");
                plt.XLabel(sweepLength ? "Length (um)" : "Width (um)");
                plt.YLabel(isIof ? $"{item} (pA/um)" : (isId ? $"{item} (uA/um)" : item));
                plt.ShowLegend();
                plt.Axes.AutoScale();
                _subplots[i].Refresh();
            }
        }

        private void SaveGridPng()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 W/L Trend 圖片",
                Filter = "PNG Image (*.png)|*.png",
                FileName = $"WLTrend_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _plotGrid.Width), Math.Max(1, _plotGrid.Height));
            _plotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(sfd.FileName, System.Drawing.Imaging.ImageFormat.Png);
            MessageBox.Show(this, "圖片已儲存。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void CopyGridToClipboard()
        {
            using System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Math.Max(1, _plotGrid.Width), Math.Max(1, _plotGrid.Height));
            _plotGrid.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            Clipboard.SetImage(bmp);
            MessageBox.Show(this, "W/L Trend 圖表已複製到剪貼簿！", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
