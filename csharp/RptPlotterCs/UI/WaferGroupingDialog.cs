using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using RptPlotterCs.Core;
using RptPlotterCs.Parsers;

namespace RptPlotterCs.UI
{
    public sealed class WaferGroupingDialog : Form
    {
        private readonly ColumnarDataFrame _df;
        private readonly DataGridView _grid;
        private readonly TextBox _txtBatchGroup;
        public bool GroupingChanged { get; private set; }

        public WaferGroupingDialog(ColumnarDataFrame df)
        {
            _df = df;
            Text = "Wafer 分組設定 (Wafer Grouping & expanded_group.csv)";
            Width = 760;
            Height = 560;
            StartPosition = FormStartPosition.CenterParent;

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8) };
            System.Windows.Forms.Label lblBatch = new System.Windows.Forms.Label
            {
                Text = "選取列批次設定 Group:",
                AutoSize = true,
                Left = 10,
                Top = 14
            };
            _txtBatchGroup = new TextBox { Left = 155, Top = 10, Width = 140, Text = "G1" };
            Button btnApplySelected = new Button { Text = "套用至選取列", Left = 305, Top = 9, Width = 110, Height = 28 };
            btnApplySelected.Click += (_, _) => ApplyBatchGroupToSelected();

            Button btnImportCsv = new Button { Text = "匯入分組 CSV", Left = 430, Top = 9, Width = 110, Height = 28 };
            btnImportCsv.Click += (_, _) => ImportExpandedGroupCsv();

            Button btnExportCsv = new Button { Text = "匯出 expanded_group.csv", Left = 550, Top = 9, Width = 180, Height = 28 };
            btnExportCsv.Click += (_, _) => ExportExpandedGroupCsv();

            topPanel.Controls.AddRange(new Control[] { lblBatch, _txtBatchGroup, btnApplySelected, btnImportCsv, btnExportCsv });

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "corr_lot", HeaderText = "corr_lot", ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Lot", HeaderText = "Lot", ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Wafer", HeaderText = "Wafer", ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "RowCount", HeaderText = "筆數 (Rows)", ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "GroupName", HeaderText = "GroupName (可編輯 / 設為刪除即移除)", ReadOnly = false });

            Panel bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8) };
            Button btnOk = new Button { Text = "套用並關閉 (Apply)", Width = 150, Height = 30, Left = 430, Top = 9 };
            btnOk.Click += (_, _) => ApplyToDataFrameAndClose();
            Button btnCancel = new Button { Text = "取消", Width = 100, Height = 30, Left = 595, Top = 9 };
            btnCancel.Click += (_, _) => Close();
            bottomPanel.Controls.AddRange(new Control[] { btnOk, btnCancel });

            Controls.Add(_grid);
            Controls.Add(topPanel);
            Controls.Add(bottomPanel);

            PopulateGrid();
        }

        private void PopulateGrid()
        {
            _grid.Rows.Clear();
            if (_df.RowCount == 0) return;

            string[] corrLots = _df.GetStringColumn("corr_lot");
            string[] lots = _df.GetStringColumn("Lot");
            string[] wafers = _df.GetStringColumn("Wafer");
            string[] groups = _df.GetStringColumn("GroupName");

            var map = new Dictionary<(string cl, string l, string w), (string grp, int cnt)>();
            var order = new List<(string cl, string l, string w)>();

            for (int i = 0; i < _df.RowCount; i++)
            {
                var key = (corrLots[i] ?? "", lots[i] ?? "", wafers[i] ?? "");
                if (!map.TryGetValue(key, out var val))
                {
                    map[key] = (groups[i] ?? "G1", 1);
                    order.Add(key);
                }
                else
                {
                    map[key] = (val.grp, val.cnt + 1);
                }
            }

            foreach (var key in order)
            {
                var info = map[key];
                _grid.Rows.Add(key.cl, key.l, key.w, info.cnt.ToString(), info.grp);
            }
        }

        private void ApplyBatchGroupToSelected()
        {
            string targetGroup = _txtBatchGroup.Text.Trim();
            if (string.IsNullOrEmpty(targetGroup)) return;
            foreach (DataGridViewRow row in _grid.SelectedRows)
            {
                row.Cells["GroupName"].Value = targetGroup;
            }
        }

        private void ImportExpandedGroupCsv()
        {
            using OpenFileDialog ofd = new OpenFileDialog
            {
                Title = "載入分組 CSV (expanded_group.csv)",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;

            using StreamReader sr = WatFileParsers.OpenReaderWithFallbackEncoding(ofd.FileName);
            string? header = sr.ReadLine();
            if (string.IsNullOrWhiteSpace(header)) return;

            var lookup = new Dictionary<(string l, string w), string>();
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                List<string> cols = WatFileParsers.ParseCsvRow(line);
                if (cols.Count >= 3)
                {
                    string lot = cols[cols.Count - 3].Trim();
                    string wafer = cols[cols.Count - 2].Trim();
                    string grp = cols[cols.Count - 1].Trim();
                    lookup[(lot, wafer)] = grp;
                }
            }

            foreach (DataGridViewRow row in _grid.Rows)
            {
                string lot = Convert.ToString(row.Cells["Lot"].Value) ?? "";
                string wafer = Convert.ToString(row.Cells["Wafer"].Value) ?? "";
                if (lookup.TryGetValue((lot, wafer), out string? newGrp))
                {
                    row.Cells["GroupName"].Value = newGrp;
                }
            }
        }

        private void ExportExpandedGroupCsv()
        {
            using SaveFileDialog sfd = new SaveFileDialog
            {
                Title = "儲存 expanded_group.csv",
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = "expanded_group.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            using StreamWriter sw = new StreamWriter(sfd.FileName, false, new UTF8Encoding(true));
            sw.WriteLine("corr_lot,Lot,Wafer,GroupName");
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string cl = Convert.ToString(row.Cells["corr_lot"].Value) ?? "";
                string l = Convert.ToString(row.Cells["Lot"].Value) ?? "";
                string w = Convert.ToString(row.Cells["Wafer"].Value) ?? "";
                string g = Convert.ToString(row.Cells["GroupName"].Value) ?? "";
                sw.WriteLine($"{cl},{l},{w},{g}");
            }
            MessageBox.Show(this, $"已匯出分組設定至:\n{sfd.FileName}", "匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ApplyToDataFrameAndClose()
        {
            var map = new Dictionary<(string l, string w), string>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string l = Convert.ToString(row.Cells["Lot"].Value) ?? "";
                string w = Convert.ToString(row.Cells["Wafer"].Value) ?? "";
                string g = (Convert.ToString(row.Cells["GroupName"].Value) ?? "").Trim();
                map[(l, w)] = g;
            }

            string[] lots = _df.GetStringColumn("Lot");
            string[] wafers = _df.GetStringColumn("Wafer");
            string[] groups = _df.GetStringColumn("GroupName");

            for (int i = 0; i < _df.RowCount; i++)
            {
                if (map.TryGetValue((lots[i] ?? "", wafers[i] ?? ""), out string? gName) && !string.IsNullOrEmpty(gName))
                {
                    groups[i] = gName;
                }
            }
            _df.InvalidateIndexCaches();
            GroupingChanged = true;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
