using System;
using System.Collections.Generic;
using System.Windows.Forms;
using RptPlotterCs.Core;

namespace RptPlotterCs.UI
{
    public sealed class PaletteEditorDialog : Form
    {
        private readonly PlotState _state;
        private readonly string[] _groupNames;
        private readonly DataGridView _grid;

        public PaletteEditorDialog(PlotState state, string[] groupNames)
        {
            _state = state;
            _groupNames = groupNames;

            Text = "調色盤設定 (Palette & Group Color Editor)";
            Width = 520;
            Height = 440;
            StartPosition = FormStartPosition.CenterParent;

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "GroupName", HeaderText = "Group Name", ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "HexColor", HeaderText = "Hex Color (#RRGGBB)", ReadOnly = false });
            var btnCol = new DataGridViewButtonColumn
            {
                Name = "PickColor",
                HeaderText = "選色器",
                Text = "選擇顏色...",
                UseColumnTextForButtonValue = true
            };
            _grid.Columns.Add(btnCol);
            _grid.CellContentClick += OnGridCellContentClick;

            Panel bottom = new Panel { Dock = DockStyle.Bottom, Height = 46 };
            Button btnReset = new Button { Text = "重設預設色", Left = 12, Top = 8, Width = 110, Height = 28 };
            btnReset.Click += (_, _) => ResetDefaults();
            Button btnOk = new Button { Text = "確定套用", Left = 280, Top = 8, Width = 100, Height = 28 };
            btnOk.Click += (_, _) => SaveAndClose();
            Button btnCancel = new Button { Text = "取消", Left = 390, Top = 8, Width = 90, Height = 28 };
            btnCancel.Click += (_, _) => Close();
            bottom.Controls.AddRange(new Control[] { btnReset, btnOk, btnCancel });

            Controls.Add(_grid);
            Controls.Add(bottom);

            PopulateRows();
        }

        private void PopulateRows()
        {
            _grid.Rows.Clear();
            for (int i = 0; i < _groupNames.Length; i++)
            {
                string g = _groupNames[i];
                if (!_state.GroupPaletteHex.TryGetValue(g, out string? hex) || string.IsNullOrEmpty(hex))
                {
                    hex = RptConstants.DefaultColors[i % RptConstants.DefaultColors.Length];
                }
                int rIdx = _grid.Rows.Add(g, hex);
                UpdateRowPreviewColor(rIdx, hex);
            }
        }

        private void OnGridCellContentClick(object? sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _grid.Columns["PickColor"]!.Index) return;
            string currentHex = Convert.ToString(_grid.Rows[e.RowIndex].Cells["HexColor"].Value) ?? "#1F77B4";
            using ColorDialog cd = new ColorDialog
            {
                FullOpen = true,
                Color = ParseHexToDrawingColor(currentHex)
            };
            if (cd.ShowDialog(this) == DialogResult.OK)
            {
                string newHex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                _grid.Rows[e.RowIndex].Cells["HexColor"].Value = newHex;
                UpdateRowPreviewColor(e.RowIndex, newHex);
            }
        }

        private void ResetDefaults()
        {
            _state.GroupPaletteHex.Clear();
            _state.ColorList = new List<string>(RptConstants.DefaultColors);
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                string defHex = RptConstants.DefaultColors[i % RptConstants.DefaultColors.Length];
                _grid.Rows[i].Cells["HexColor"].Value = defHex;
                UpdateRowPreviewColor(i, defHex);
            }
        }

        private void UpdateRowPreviewColor(int rowIndex, string hex)
        {
            System.Drawing.Color c = ParseHexToDrawingColor(hex);
            _grid.Rows[rowIndex].Cells["HexColor"].Style.BackColor = c;
            int lum = (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
            _grid.Rows[rowIndex].Cells["HexColor"].Style.ForeColor = lum < 128 ? System.Drawing.Color.White : System.Drawing.Color.Black;
        }

        private void SaveAndClose()
        {
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                string g = Convert.ToString(_grid.Rows[i].Cells["GroupName"].Value) ?? "";
                string hex = (Convert.ToString(_grid.Rows[i].Cells["HexColor"].Value) ?? "").Trim();
                if (!string.IsNullOrEmpty(g) && !string.IsNullOrEmpty(hex))
                {
                    if (!hex.StartsWith("#")) hex = "#" + hex;
                    _state.GroupPaletteHex[g] = hex;
                }
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        public static System.Drawing.Color ParseHexToDrawingColor(string hex)
        {
            try
            {
                return System.Drawing.ColorTranslator.FromHtml(hex.StartsWith("#") ? hex : ("#" + hex));
            }
            catch
            {
                return System.Drawing.Color.SteelBlue;
            }
        }
    }
}
