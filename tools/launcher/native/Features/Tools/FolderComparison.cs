using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using static WinTools.FolderComparison;

namespace WinTools;

static class FolderComparisonView
{
    internal static Form CreateForm()
    {
        var form = new Form { Text = "フォルダ比較", Icon = Program.AppIcon.Value, StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(1120, 670), MinimumSize = new Size(580, 420) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        form.Controls.Add(grid);
        var paths = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 2 };
        paths.ColumnStyles.Add(new(SizeType.AutoSize)); paths.ColumnStyles.Add(new(SizeType.Percent, 100)); paths.ColumnStyles.Add(new(SizeType.AutoSize));
        TextBox PathRow(int row, string caption)
        {
            var field = new TextBox { Dock = DockStyle.Fill, AccessibleName = caption };
            paths.Controls.Add(NativeUi.Description(caption), 0, row); paths.Controls.Add(field, 1, row);
            paths.Controls.Add(Launcher.Button("参照", () => { using var pick = new FolderBrowserDialog(); if (pick.ShowDialog(form) == DialogResult.OK) field.Text = pick.SelectedPath; }), 2, row);
            return field;
        }
        var left = PathRow(0, "左フォルダ"); var right = PathRow(1, "右フォルダ"); grid.Controls.Add(paths, 0, 0);
        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        var hash = new CheckBox { Text = "SHA-256", AutoSize = true };
        var stamp = new CheckBox { Text = "更新日時も比較", AutoSize = true };
        var tolerance = new NumericUpDown { Minimum = 0, Maximum = 86400, Width = 75, Enabled = false, AccessibleName = "更新日時の許容差（秒）" };
        stamp.CheckedChanged += (_, _) => tolerance.Enabled = stamp.Checked;
        var equal = new CheckBox { Text = "一致も表示", AutoSize = true };
        var authors = new CheckBox { Text = "Office 文書の最終変更者を取得", AutoSize = true, Checked = true };
        options.Controls.AddRange([hash, stamp, NativeUi.Description("許容差（秒）"), tolerance, equal, authors]); grid.Controls.Add(options, 0, 1);
        List<string[]>? rows = null;
        const int PreviewLimit = 2000;
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true, FullRowSelect = true };
        foreach (var column in Columns) list.Columns.Add(column, column.Contains("パス") ? 260 : 155);
        list.RetrieveVirtualItem += (_, e) => e.Item = rows != null && e.ItemIndex < rows.Count ? new ListViewItem(rows[e.ItemIndex]) : new ListViewItem("");
        grid.Controls.Add(list, 0, 2);
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        var status = NativeUi.Description("相対パス・種類・サイズを比較します。");
        var run = Launcher.Button("比較"); var save = Launcher.Button("CSV に保存"); var cancel = Launcher.Button("中止");
        bar.Controls.AddRange([run, save, cancel, status]); grid.Controls.Add(bar, 0, 3);
        save.Enabled = cancel.Enabled = false;
        CancellationTokenSource? active = null;
        async Task Work(string working, Func<CancellationToken, Task> action)
        {
            using var cts = new CancellationTokenSource(); active = cts;
            paths.Enabled = options.Enabled = run.Enabled = save.Enabled = false; cancel.Enabled = true; status.Text = working;
            try { await action(cts.Token); }
            catch (OperationCanceledException) { status.Text = "中止しました。"; }
            catch (Exception e) { status.Text = "失敗しました: " + e.Message; }
            finally { active = null; paths.Enabled = options.Enabled = run.Enabled = true; save.Enabled = rows != null; cancel.Enabled = false; }
        }
        run.Click += async (_, _) =>
        {
            var l = left.Text.Trim(); var r = right.Text.Trim();
            if (!Path.IsPathFullyQualified(l) || !Path.IsPathFullyQualified(r)) { status.Text = "左右のフォルダを絶対パスで指定してください。"; return; }
            var settings = new Options(hash.Checked, stamp.Checked, (int)tolerance.Value, equal.Checked, authors.Checked);
            list.VirtualListSize = 0; rows = null;
            await Work("比較中…", async token =>
            {
                rows = await Task.Run(() => Compare(l, r, settings, token), token);
                list.VirtualListSize = Math.Min(PreviewLimit, rows.Count); list.Invalidate();
                status.Text = $"結果 {rows.Count:N0} 件（表示 {list.VirtualListSize:N0} 件、CSV は全件）";
            });
        };
        save.Click += async (_, _) =>
        {
            if (rows is not { } snapshot) return;
            using var pick = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"フォルダ比較-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = false };
            if (pick.ShowDialog(form) != DialogResult.OK) return;
            var output = pick.FileName;
            await Work("CSV 保存中…", async token =>
            {
                await Task.Run(() => Export(output, snapshot, token), token);
                status.Text = $"CSV を保存しました（{snapshot.Count:N0} 件）。";
            });
        };
        cancel.Click += (_, _) => { active?.Cancel(); status.Text = "中止を要求しました…"; };
        form.FormClosing += (_, e) => { if (active != null && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; cancel.PerformClick(); } };
        form.Tag=(Func<bool>)(()=>{if(active==null)return true;active.Cancel();return false;});
        form.Disposed += (_, _) => active?.Cancel();
        form.AcceptButton = run;
        return form;
    }
}
