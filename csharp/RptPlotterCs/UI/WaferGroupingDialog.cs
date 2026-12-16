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
        private readonly CheckBox _chkExcludeOthers;
        public bool GroupingChanged { get; private set; }
        public List<string> GroupOrder { get; } = new List<string>();

        public WaferGroupingDialog(ColumnarDataFrame df)
        {
            _df = df;
            Text = "Wafer 分組設定 (Wafer Grouping & expanded_group.csv)";
            Width = 860;
            Height = 600;
            StartPosition = FormStartPosition.CenterParent;

            FlowLayoutPanel topPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 4)
            };
            System.Windows.Forms.Label lblBatch = new System.Windows.Forms.Label
            {
                Text = "選取列批次設定 Group:",
                AutoSize = true,
                Margin = new Padding(2, 6, 4, 2)
            };
            _txtBatchGroup = new TextBox { Width = 120, Text = "G1", Margin = new Padding(2, 3, 4, 2) };
            Button btnApplySelected = new Button { Text = "套用至選取列", Width = 105, Height = 27, Margin = new Padding(2, 2, 6, 2) };
            btnApplySelected.Click += (_, _) => ApplyBatchGroupToSelected();

            Button btnUngroupAll = new Button { Text = "每片 wafer 獨立成 Group", Width = 165, Height = 27, Margin = new Padding(2, 2, 6, 2) };
            btnUngroupAll.Click += (_, _) => UngroupSelectedOrAll();

            Button btnMoveUp = new Button { Text = "▲ 上移", Width = 68, Height = 27, Margin = new Padding(2, 2, 2, 2) };
            btnMoveUp.Click += (_, _) => MoveSelectedRows(-1);

            Button btnMoveDown = new Button { Text = "▼ 下移", Width = 68, Height = 27, Margin = new Padding(2, 2, 6, 2) };
            btnMoveDown.Click += (_, _) => MoveSelectedRows(1);

            Button btnImportCsv = new Button { Text = "匯入分組 CSV", Width = 105, Height = 27, Margin = new Padding(2, 2, 4, 2) };
            btnImportCsv.Click += (_, _) => ImportExpandedGroupCsv();

            Button btnExportCsv = new Button { Text = "匯出 expanded_group.csv", Width = 170, Height = 27, Margin = new Padding(2, 2, 4, 2) };
            btnExportCsv.Click += (_, _) => ExportExpandedGroupCsv();

            topPanel.Controls.AddRange(new Control[]
            {
                lblBatch, _txtBatchGroup, btnApplySelected, btnUngroupAll,
                btnMoveUp, btnMoveDown, btnImportCsv, btnExportCsv
            });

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
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "GroupName", HeaderText = "GroupName (可編輯 / 設為刪除或留空排除)", ReadOnly = false });

            Panel bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(8) };
            _chkExcludeOthers = new CheckBox
            {
                Text = "畫圖不畫 Others (排除未指定/空白 GroupName 的 Wafer)",
                Checked = true,
                AutoSize = true,
                Left = 12,
                Top = 16
            };
            Button btnOk = new Button { Text = "套用並關閉 (Apply)", Width = 155, Height = 30, Left = 560, Top = 10 };
            btnOk.Click += (_, _) => ApplyToDataFrameAndClose();
            Button btnCancel = new Button { Text = "取消", Width = 100, Height = 30, Left = 725, Top = 10 };
            btnCancel.Click += (_, _) => Close();
            bottomPanel.Controls.AddRange(new Control[] { _chkExcludeOthers, btnOk, btnCancel });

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
            foreach (DataGridViewRow row in _grid.SelectedRows)
            {
                row.Cells["GroupName"].Value = targetGroup;
            }
        }

        private void UngroupSelectedOrAll()
        {
            IEnumerable<DataGridViewRow> targets = _grid.SelectedRows.Count > 0
                ? System.Linq.Enumerable.Cast<DataGridViewRow>(_grid.SelectedRows)
                : System.Linq.Enumerable.Cast<DataGridViewRow>(_grid.Rows);

            foreach (DataGridViewRow row in targets)
            {
                string w = Convert.ToString(row.Cells["Wafer"].Value) ?? "";
                if (!string.IsNullOrEmpty(w))
                    row.Cells["GroupName"].Value = w;
            }
        }

        private void MoveSelectedRows(int delta)
        {
            if (_grid.SelectedRows.Count == 0) return;
            var indices = new List<int>();
            foreach (DataGridViewRow r in _grid.SelectedRows) indices.Add(r.Index);
            indices.Sort();
            if (delta > 0) indices.Reverse();

            var newSelection = new List<int>();
            foreach (int idx in indices)
            {
                int targetIdx = idx + delta;
                if (targetIdx < 0 || targetIdx >= _grid.Rows.Count)
                {
                    newSelection.Add(idx);
                    continue;
                }
                object?[] vals = new object?[_grid.Columns.Count];
                for (int c = 0; c < _grid.Columns.Count; c++)
                    vals[c] = _grid.Rows[idx].Cells[c].Value;
                _grid.Rows.RemoveAt(idx);
                _grid.Rows.Insert(targetIdx, vals);
                newSelection.Add(targetIdx);
            }

            _grid.ClearSelection();
            foreach (int idx in newSelection)
            {
                if (idx >= 0 && idx < _grid.Rows.Count)
                    _grid.Rows[idx].Selected = true;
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
            GroupOrder.Clear();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                string l = Convert.ToString(row.Cells["Lot"].Value) ?? "";
                string w = Convert.ToString(row.Cells["Wafer"].Value) ?? "";
                string g = (Convert.ToString(row.Cells["GroupName"].Value) ?? "").Trim();
                if (string.IsNullOrEmpty(g))
                {
                    g = _chkExcludeOthers.Checked ? "刪除" : "Others";
                }
                map[(l, w)] = g;
                if (g != "刪除" && !string.Equals(g, "DELETE", StringComparison.OrdinalIgnoreCase) && !GroupOrder.Contains(g))
                    GroupOrder.Add(g);
            }

            string[] lots = _df.GetStringColumn("Lot");
            string[] wafers = _df.GetStringColumn("Wafer");
            string[] groups = _df.GetStringColumn("GroupName");

            for (int i = 0; i < _df.RowCount; i++)
            {
                if (map.TryGetValue((lots[i] ?? "", wafers[i] ?? ""), out string? gName))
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
