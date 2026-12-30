using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

using static WinTools.NativeInventory;

namespace WinTools;

static class NativeInventoryView
{
    internal static Form CreateForm(bool sheets)
    {
        string title = sheets ? "Excelシート一覧を取得" : "ファイル一覧を取得";
        var dialog = new Form { Text = title, Icon = Program.AppIcon.Value, StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(850, 590), MinimumSize = new Size(560, 400) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        panel.SuspendLayout();
        NativeUi.ResponsiveFields(panel);
        layout.Controls.Add(panel, 0, 0); dialog.Controls.Add(layout);
        panel.Controls.Add(NativeUi.Heading("1. 対象を選ぶ"));
        var path = new TextBox { PlaceholderText = "対象の絶対パス" }; panel.Controls.Add(path);
        var pick = NativeUi.ActionRow(panel);
        pick.Controls.Add(Launcher.Button("フォルダを選択", () => { using var d = new FolderBrowserDialog(); if (d.ShowDialog(dialog) == DialogResult.OK) path.Text = d.SelectedPath; }));
        if (sheets) pick.Controls.Add(Launcher.Button("Excel ファイルを選択", () => {
            using var d = new OpenFileDialog { Filter = "Excel ブック|" + string.Join(";", PackageExtensions.Concat(LegacyExtensions).Select(e => "*" + e)) };
            if (d.ShowDialog(dialog) == DialogResult.OK) path.Text = d.FileName;
        }));
        panel.Controls.Add(NativeUi.Heading("2. 絞り込み（任意・正規表現）"));
        TextBox Field(string caption, string example) { panel.Controls.Add(NativeUi.Description(caption)); var t = new TextBox { PlaceholderText = example }; panel.Controls.Add(t); return t; }
        var name = Field(sheets ? "ブック名" : "ファイル名", "例: ^売上");
        var extra = Field(sheets ? "シート名" : "拡張子（ドットなし）", sheets ? "例: ^集計" : "例: ^(xlsx|csv)$");
        var folder = Field("相対フォルダ（対象ルートは .）", "例: 請求");
        var exclude = Field("探索しないフォルダ", "例: node_modules");
        var legacy = new CheckBox { Text = "旧形式をデスクトップ版 Excel で読み取る（信頼できるブックのみ）", AutoSize = true };
        if (sheets) panel.Controls.Add(legacy);
        var status = NativeUi.Description("空欄は全件です。条件は AND で、大文字小文字は区別しません。");
        layout.Controls.Add(status, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(actions, 0, 2);
        CancellationTokenSource? active = null;
        var close = Launcher.Button("閉じる", () => { if (active == null) dialog.Close(); else active.Cancel(); });
        Button run = null!;
        run = Launcher.Button("実行", async () => {
            string? stage = null;
            try
            {
                var target = path.Text.Trim();
                if (!Path.IsPathFullyQualified(target) || !(Directory.Exists(target) || (sheets && File.Exists(target))))
                    throw new ArgumentException("対象フォルダまたは Excel ファイルを指定してください。");
                target = Path.GetFullPath(target);
                bool includeLegacy = legacy.Checked;
                if (File.Exists(target) && !PackageExtensions.Contains(Path.GetExtension(target), CI) &&
                    !(includeLegacy && LegacyExtensions.Contains(Path.GetExtension(target), CI)))
                    throw new ArgumentException("対応する Excel ファイルを選択してください。旧形式はチェックをオンにしてください。");
                var filters = new Filters(Pattern(name.Text), Pattern(folder.Text), Pattern(exclude.Text), Pattern(extra.Text));
                using var cts = new CancellationTokenSource(); active = cts;
                panel.Enabled = run.Enabled = false; close.Text = "中止";
                var progress = new Progress<string>(message => { if (!dialog.IsDisposed && active == cts) status.Text = message; });
                stage = Path.Combine(Program.UserDir, ".wintools-" + Guid.NewGuid().ToString("N") + ".tmp");
                Directory.CreateDirectory(Program.UserDir);
                var preview = new PreviewData();
                var result = await OnSta(() => Build(target, stage!, sheets, includeLegacy, filters, progress, cts.Token, preview));
                cts.Token.ThrowIfCancellationRequested();
                status.Text = $"探索完了：{result.Rows:N0} 行 / エラー {result.Errors:N0} 件";
                if (dialog.IsDisposed) return;
                var destination = ShowPreview(dialog, title, target, sheets, result, preview);
                if (destination == null) { status.Text = "保存しませんでした。"; return; }
                var (output, overwrite) = destination.Value;
                status.Text = "Excel を保存中…";
                await Task.Run(() => Publish(stage!, output, overwrite, cts.Token));
                status.Text = $"保存しました：{result.Rows:N0} 行 / エラー {result.Errors:N0} 件";
            }
            catch (OperationCanceledException) { status.Text = "中止しました。出力ファイルは変更していません。"; }
            catch (Exception e) { if (!dialog.IsDisposed) { status.Text = "一覧を作成できませんでした。"; MessageBox.Show(dialog, e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning); } }
            finally
            {
                active = null; panel.Enabled = run.Enabled = true; close.Text = "閉じる";
                if (stage != null) DeleteStage(stage);
            }
        });
        dialog.FormClosing += (_, e) => { if (active != null) { e.Cancel = true; active.Cancel(); } };
        dialog.Tag=(Func<bool>)(()=>{if(active==null)return true;active.Cancel();return false;});
        dialog.Disposed += (_, _) => active?.Cancel();
        actions.Controls.Add(close); actions.Controls.Add(run);
        dialog.AcceptButton = run; dialog.CancelButton = close;
        panel.ResumeLayout(true);
        return dialog;
    }

    static (string Path, bool Overwrite)? ShowPreview(Form parent, string title, string target, bool sheets, Result result, PreviewData data)
    {
        using var form = new Form { Text = title + "：保存前の確認", Font = parent.Font,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(1160, 680), MinimumSize = new Size(600, 360) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(NativeUi.Description($"結果 {result.Rows:N0} 行 / 探索エラー {result.Errors:N0} 件。各タブは先頭 {PreviewLimit:N0} 件まで表示。Excel には取得済みの全結果を保存します。"), 0, 0);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        void AddTab(string name, string[] headers, List<object[]> rows)
        {
            var page = new TabPage(name);
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true };
            foreach (var header in headers) list.Columns.Add(header, header.Contains("パス") || header == "内容" ? 330 : header == "No" ? 70 : 150);
            list.BeginUpdate();
            foreach (var row in rows)
            {
                var values = row.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").ToArray();
                list.Items.Add(new ListViewItem(values) { ToolTipText = string.Join(Environment.NewLine, values) });
            }
            list.EndUpdate(); page.Controls.Add(list); tabs.TabPages.Add(page);
        }
        AddTab("結果", Headers(sheets), data.Rows);
        AddTab("探索エラー", ["対象パス", "内容"], data.Errors);
        layout.Controls.Add(tabs, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = Launcher.Button("保存せず閉じる", () => form.DialogResult = DialogResult.Cancel);
        (string Path, bool Overwrite)? destination = null;
        var save = Launcher.Button("Excel に保存", () => {
            using var picker = new SaveFileDialog { Filter = "Excel ブック|*.xlsx", FileName = sheets ? "シート一覧.xlsx" : "ファイル一覧.xlsx", OverwritePrompt = false };
            if (picker.ShowDialog(form) != DialogResult.OK) return;
            var output = Path.GetFullPath(picker.FileName);
            bool overwrite = File.Exists(output);
            if (CI.Equals(target, output) || (overwrite && Directory.Exists(target) && IsInside(target, output)))
            {
                MessageBox.Show(form, "入力ファイルの上書きを避けるため、別の保存先を指定してください。", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (overwrite && MessageBox.Show(form, "既存のファイルを上書きしますか？\n" + output, title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            destination = (output, overwrite);
            form.DialogResult = DialogResult.OK;
        });
        actions.Controls.Add(cancel); actions.Controls.Add(save); layout.Controls.Add(actions, 0, 2);
        form.Controls.Add(layout); form.CancelButton = cancel; NativeUi.Apply(form, NativeUi.ActiveTheme?.Dark ?? false);
        NativeUi.FitToScreen(form, parent);
        return form.ShowDialog(parent) == DialogResult.OK ? destination : null;
    }
}
