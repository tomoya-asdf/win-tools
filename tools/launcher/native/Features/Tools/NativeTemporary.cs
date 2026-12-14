using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace WinTools;

static class NativeTemporary
{
    internal const int DefaultRetentionDays = 7;
    internal const int MaxRetentionDays = 365;
    static readonly string Store = Path.Combine(Program.UserDir, "TemporaryCopies.db");
    static readonly JsonSerializerOptions ManifestOptions = new() { MaxDepth = 1024 };
    sealed record Entry(string Identity, Dictionary<string, Entry>? Children);

    internal static string ValidateFolder(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("絶対パスを指定してください。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase) || File.Exists(full))
            throw new ArgumentException("無効な保存先です。");
        return full;
    }

    static void CheckAncestors(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("リンクを経由する保存先は処理できません: " + dir.FullName);
    }

    static string Name(string original, bool directory, int sequence)
    {
        var prefix = "【一時保存】＜" + DateTime.Now.ToString("yyyyMMddHHmmss") + "＞" + (sequence == 0 ? "" : $"({sequence})");
        if (prefix.Length + original.Length <= 255) return prefix + original;
        var ext = directory ? "" : Path.GetExtension(original);
        if (ext.Length >= 255 - prefix.Length) ext = "";
        int length = 255 - prefix.Length - ext.Length;
        if (char.IsHighSurrogate(original[length - 1])) length--;
        return prefix + original[..length] + ext;
    }

    static Entry CopyEntry(FileSystemInfo source, string target)
    {
        if ((source.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("リンクはコピーできません: " + source.FullName);
        var directory = source as DirectoryInfo;
        if (directory != null) Directory.CreateDirectory(target);
        else File.Copy(source.FullName, target, false);

        Entry entry;
        using (var handle = OpenEntry(target, false))
        {
            var identity = Identity(handle) ?? throw new IOException("コピーの識別情報を取得できません: " + target);
            entry = new Entry(identity, directory == null ? null : new());
        }
        if (directory == null) return entry;
        try
        {
            foreach (var item in directory.EnumerateFileSystemInfos())
                entry.Children!.Add(item.Name, CopyEntry(item, Path.Combine(target, item.Name)));
            return entry;
        }
        catch
        {
            RollbackCopy(target, entry);
            throw;
        }
    }

    static void RollbackCopy(string path, Entry entry)
    {
        try { RemoveEntry(path, entry); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        { System.Diagnostics.Trace.WriteLine(e.Message); }
    }

    internal static string Copy(string source, string? folder = null, string? store = null)
    {
        store ??= Store;
        var dest = ValidateFolder(folder ?? NativeSetup.CopyFolder());
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        bool directory = Directory.Exists(source);
        FileSystemInfo info = directory ? new DirectoryInfo(source) : new FileInfo(source);
        if (!info.Exists) throw new FileNotFoundException(source);
        var relative = Path.GetRelativePath(source, dest);
        if (directory && !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new IOException("コピー元の配下に保存できません。");
        // Check existing ancestors before creating anything through a junction.
        var ancestor = new DirectoryInfo(dest);
        while (!ancestor.Exists && ancestor.Parent is { } parent) ancestor = parent;
        CheckAncestors(ancestor.FullName);
        Directory.CreateDirectory(dest);
        CheckAncestors(dest);
        var stage = Path.Combine(dest, ".wintools-copy-" + Guid.NewGuid().ToString("N"));
        bool journaled = false;
        Entry? entry = null;
        try
        {
            entry = CopyEntry(info, stage);
            return WithJournal(store, db =>
            {
                int sequence = 0;
                string path;
                do { path = Path.Combine(dest, Name(info.Name, directory, sequence++)); }
                while (Path.Exists(path));
                using var insert = Command(db, """
                    INSERT INTO copies(folder, source, target, stage, copied_at, entries) VALUES ($0, $1, $2, $3, $4, $5)
                    """, dest, source, path, stage, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    JsonSerializer.Serialize(entry, ManifestOptions));
                insert.ExecuteNonQuery();
                journaled = true;
                if (directory) Directory.Move(stage, path); else File.Move(stage, path);
                return path;
            });
        }
        finally
        {
            if (!journaled && entry != null) RollbackCopy(stage, entry);
        }
    }

    static T WithJournal<T>(string store, Func<SqliteConnection, T> work)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(store.ToUpperInvariant())));
        using var gate = new Mutex(false, @"Global\WinTools.Temporary." + key);
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("一時保存の管理処理が使用中です。"); }
        catch (AbandonedMutexException) { }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store, Pooling = false }.ToString());
            db.Open();
            using var init = Command(db, """
                CREATE TABLE IF NOT EXISTS copies (
                    id INTEGER PRIMARY KEY, folder TEXT COLLATE NOCASE, source TEXT, target TEXT,
                    stage TEXT, copied_at INTEGER, entries TEXT
                );
                CREATE INDEX IF NOT EXISTS copies_expiry ON copies(copied_at);
                """);
            init.ExecuteNonQuery();
            return work(db);
        }
        finally { gate.ReleaseMutex(); }
    }

    static SqliteCommand Command(SqliteConnection db, string sql, params object[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < parameters.Length; i++) command.Parameters.AddWithValue("$" + i, parameters[i]);
        return command;
    }

    internal static string[] DeleteCopies(string? folder, DateTimeOffset through, string? store = null)
    {
        store ??= Store;
        if (!File.Exists(store)) return [];
        return WithJournal(store, db =>
        {
            var copies = new List<(long Id, string Folder, string Target, string Stage, string Entries)>();
            using (var query = Command(db, "SELECT id, folder, target, stage, entries FROM copies WHERE copied_at <= $0"
                + (folder == null ? "" : " AND folder = $1"),
                folder == null ? [through.ToUnixTimeSeconds()] : [through.ToUnixTimeSeconds(), folder]))
            using (var rows = query.ExecuteReader())
                while (rows.Read()) copies.Add((rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4)));
            var failures = new List<string>();
            foreach (var copy in copies)
            {
                try
                {
                    CheckAncestors(Path.GetDirectoryName(copy.Folder)!);
                    using var parent = OpenEntry(copy.Folder, false);
                    if (Identity(parent) != null)
                    {
                        var entry = JsonSerializer.Deserialize<Entry>(copy.Entries, ManifestOptions)!;
                        RemoveEntry(copy.Target, entry);
                        RemoveEntry(copy.Stage, entry);
                    }
                    using var remove = Command(db, "DELETE FROM copies WHERE id = $0", copy.Id);
                    remove.ExecuteNonQuery();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
                { failures.Add(Path.GetFileName(copy.Target) + " " + e.Message); }
            }
            return failures.ToArray();
        });
    }

    internal static bool Clear(string folder, IWin32Window? owner = null)
    {
        folder = ValidateFolder(folder);
        if (MessageBox.Show(owner, $"{folder}\n\nWin Tools が記録した一時保存のコピーを削除します。削除しますか？",
            "一時保存フォルダを空にする", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        var errors = DeleteCopies(folder, DateTimeOffset.MaxValue);
        if (errors.Length != 0) throw new IOException($"{errors.Length} 件を削除できませんでした。\n" + string.Join("\n", errors.Take(10)));
        return true;
    }

    internal static void ShowManager(Launcher owner)
    {
        var folder = ValidateFolder(NativeSetup.CopyFolder());
        using var dialog = new Form { Text = "一時保存の管理", Font = owner.Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(820, 520), MinimumSize = new Size(600, 360) };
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
        RefreshItems(); owner.Theme(dialog); NativeUi.FitToScreen(dialog, owner); dialog.ShowDialog(owner);

    }

    static void RemoveEntry(string path, Entry entry)
    {
        using var handle = OpenEntry(path, true);
        if (Identity(handle) != entry.Identity) return;
        if (entry.Children is { } children)
        {
            foreach (var (name, child) in children) RemoveEntry(Path.Combine(path, name), child);
            // Keep directories that now contain untracked items.
            if (Directory.EnumerateFileSystemEntries(path).Any()) return;
        }
        int disposition = 0x11; // Delete even when the source's read-only attribute was copied.
        if (!SetFileInformationByHandle(handle, 21, ref disposition, sizeof(int)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static SafeFileHandle OpenEntry(string path, bool delete)
    {
        // Do not follow the final reparse point or let another process swap the entry while the handle is open.
        var handle = CreateFile(path, 0x80u | (delete ? 0x10000u : 0u), 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        if (error is 2 or 3) return handle;
        handle.Dispose();
        throw new Win32Exception(error);
    }

    static string? Identity(SafeFileHandle handle)
    {
        if (handle.IsInvalid) return null;
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || (info.IndexHigh == 0 && info.IndexLow == 0)) return null;
        return $"{info.Volume:X8}{info.IndexHigh:X8}{info.IndexLow:X8}{info.CreatedHigh:X8}{info.CreatedLow:X8}";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        internal FileAttributes Attributes;
        internal uint CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, ModifiedLow, ModifiedHigh,
            Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref int info, int size);
}
