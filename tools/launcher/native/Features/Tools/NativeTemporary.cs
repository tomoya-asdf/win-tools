using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

using static WinTools.NativeTemporary;

namespace WinTools;

static class NativeTemporaryView
{
    internal static bool Clear(string folder, IWin32Window? owner = null)
    {
        folder = ValidateFolder(folder);
        if (MessageBox.Show(owner, $"{folder}\n\nWin Tools が記録した一時保存のコピーを削除します。削除しますか？",
            "一時保存フォルダを空にする", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        var errors = DeleteCopies(folder, DateTimeOffset.MaxValue);
        if (errors.Length != 0) throw new IOException($"{errors.Length} 件を削除できませんでした。\n" + string.Join("\n", errors.Take(10)));
        return true;
    }

    internal static Form CreateManager(Launcher owner)
    {
        var folder = ValidateFolder(NativeSetup.CopyFolder());
        var dialog = new Form { Text = "一時保存の管理", Font = owner.Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(820, 520), MinimumSize = new Size(600, 360) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(NativeUi.Description($"保存先: {folder}"), 0, 0);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        list.Columns.Add("名前", 310); list.Columns.Add("種類", 100); list.Columns.Add("更新日時", 160); list.Columns.Add("サイズ", 120);
        layout.Controls.Add(list, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        var status = new Label { AutoSize = true, Padding = new Padding(6, 9, 0, 0) };
        void RefreshItems()
        {
            list.Items.Clear();
            if (!Directory.Exists(folder)) { status.Text = "保存フォルダーはまだありません。"; return; }
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderByDescending(x => x.LastWriteTimeUtc))
            {
                try
                {
                    bool directory = item is DirectoryInfo;
                    long size = 0;
                    if (!directory) size = ((FileInfo)item).Length;
                    var row = new ListViewItem(item.Name) { Tag = item.FullName };
                    row.SubItems.Add(directory ? "フォルダー" : "ファイル");
                    row.SubItems.Add(item.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
                    row.SubItems.Add(directory ? "—" : $"{size:N0} bytes");
                    list.Items.Add(row);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            status.Text = $"{list.Items.Count:N0} 件";
        }
        void Action(string label, Action action) => actions.Controls.Add(Launcher.Button(label, () =>
        {
            try { action(); RefreshItems(); }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }));
        Action("選択項目を開く", () => { if (list.SelectedItems.Count > 0) Program.Open((string)list.SelectedItems[0].Tag!); });
        Action("ファイルを一時保存へコピー", () =>
        {
            using var picker = new OpenFileDialog { CheckFileExists = true, Title = "一時保存へコピーするファイルを選択" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) { Copy(picker.FileName, folder); status.Text = "コピーしました。"; }
        });
        Action("フォルダーを一時保存へコピー", () =>
        {
            using var picker = new FolderBrowserDialog { Description = "一時保存へコピーするフォルダーを選択" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) { Copy(picker.SelectedPath, folder); status.Text = "コピーしました。"; }
        });
        Action("一時保存フォルダーを空にする", () => { if (Directory.Exists(folder)) Clear(folder, dialog); });
        actions.Controls.Add(status);
        layout.Controls.Add(actions, 0, 2);
        dialog.Controls.Add(layout);
        RefreshItems(); dialog.VisibleChanged += (_,_)=>{if(dialog.Visible)RefreshItems();}; return dialog;

    }

}
