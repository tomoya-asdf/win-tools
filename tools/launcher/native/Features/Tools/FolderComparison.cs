using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WinTools;

static class FolderComparison
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Fields = ["パス", "種類", "サイズ (byte)", "最終更新 (UTC)", "作成 (UTC)", "属性", "文書の最終変更者"];
    static readonly string[] Columns = ["状態", "相対パス", "備考", .. Fields.Select(x => "左 " + x), .. Fields.Select(x => "右 " + x)];
    sealed record Entry(string Path, string Kind, long? Size, DateTime? Modified, DateTime? Created, FileAttributes? Attributes, string? Error = null);
    internal sealed record Options(bool Hash, bool Timestamp, int ToleranceSeconds, bool IncludeEqual, bool Authors);

    static Dictionary<string, Entry> Scan(string root, CancellationToken token)
    {
        var entries = new Dictionary<string, Entry>(CI);
        var pending = new Stack<string>(); pending.Push(".");
        while (pending.TryPop(out var relative))
        {
            token.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(Path.Combine(root, relative));
            try
            {
                // Reject a reparse point even when it is an ancestor of the selected root.
                if (relative == ".")
                    for (var parent = new DirectoryInfo(path).Parent; parent != null; parent = parent.Parent)
                        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("リンクを経由する比較元は走査しません。");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("リンクは走査しません。");
                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    var key = Path.GetRelativePath(root, item.FullName);
                    try
                    {
                        var attrs = item.Attributes;
                        bool link = (attrs & FileAttributes.ReparsePoint) != 0;
                        var entry = new Entry(item.FullName, link ? "Link" : item is DirectoryInfo ? "Directory" : "File",
                            !link && item is FileInfo file ? file.Length : null,
                            link ? null : item.LastWriteTimeUtc, link ? null : item.CreationTimeUtc, attrs);
                        if (!entries.TryAdd(key, entry))
                            entries[key] = entry with { Error = "大文字・小文字だけが異なる項目は比較できません。" };
                        else if (entry.Kind == "Directory") pending.Push(key);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { entries[key] = new(item.FullName, "Unknown", null, null, null, null, e.Message); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { entries[relative] = new(path, "Directory", null, null, null, null, e.Message); }
        }
        return entries;
    }

    static bool Blocked(Dictionary<string, Entry> entries, string key)
    {
        if (key == ".") return false;
        for (var parent = Path.GetDirectoryName(key); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            if (entries.TryGetValue(parent, out var item) && (item.Error != null || item.Kind == "Link")) return true;
        return entries.TryGetValue(".", out var root) && root.Error != null;
    }

    static FileStream OpenSnapshot(Entry entry)
    {
        for (var dir = new FileInfo(entry.Path).Directory; dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("リンクを経由するファイルは読み取りません。");
        if ((File.GetAttributes(entry.Path) & FileAttributes.ReparsePoint) != 0) throw new IOException("リンクは読み取りません。");
        var stream = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { Verify(entry, stream); return stream; }
        catch { stream.Dispose(); throw; }
    }
    static void Verify(Entry entry, FileStream stream)
    {
        var file = new FileInfo(entry.Path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || stream.Length != entry.Size || file.LastWriteTimeUtc != entry.Modified)
            throw new IOException("列挙後にファイルが変更されました。");
    }
    static byte[] Hash(Entry entry, CancellationToken token)
    {
        using var stream = OpenSnapshot(entry);
        var digest = SHA256.HashDataAsync(stream, token).AsTask().GetAwaiter().GetResult();
        Verify(entry, stream);
        return digest;
    }
    static string Author(Entry? entry, bool enabled)
    {
        if (!enabled || entry is not { Kind: "File", Error: null }) return "";
        if (Path.GetExtension(entry.Path).ToLowerInvariant() is not
            (".docx" or ".docm" or ".dotx" or ".dotm" or ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".pptx" or ".pptm" or ".potx" or ".potm")) return "";
        try
        {
            using var stream = OpenSnapshot(entry);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            if (zip.GetEntry("docProps/core.xml") is not { Length: <= 262144 } part) return "";
            using var data = part.Open();
            using var reader = XmlReader.Create(data, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144 });
            XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
            var value = XDocument.Load(reader).Root?.Element(cp + "lastModifiedBy")?.Value.Trim() ?? "";
            Verify(entry, stream);
            return value.Length > 1024 ? value[..1024] : value;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or NotSupportedException)
        { return "取得不可"; }
    }
    static string[] Metadata(Entry? e, bool authors) => e == null ? Enumerable.Repeat("", Fields.Length).ToArray() :
        [e.Path, e.Kind, e.Size?.ToString(CultureInfo.InvariantCulture) ?? "", e.Modified?.ToString("O", CultureInfo.InvariantCulture) ?? "",
         e.Created?.ToString("O", CultureInfo.InvariantCulture) ?? "", e.Attributes?.ToString() ?? "", Author(e, authors)];

    internal static List<string[]> Compare(string left, string right, Options options, CancellationToken token)
    {
        left = Path.GetFullPath(left); right = Path.GetFullPath(right);
        var a = Scan(left, token); var b = Scan(right, token);
        var rows = new List<string[]>();
        foreach (var key in a.Keys.Union(b.Keys, CI).Order(CI))
        {
            token.ThrowIfCancellationRequested();
            a.TryGetValue(key, out var x); b.TryGetValue(key, out var y);
            var states = new List<string>();
            string note = "";
            if (x?.Error != null || y?.Error != null)
            { states.Add("ReadError"); note = string.Join(" / ", new[] { x?.Error, y?.Error }.OfType<string>()); }
            else if (Blocked(a, key) || Blocked(b, key)) states.Add("NotCompared");
            else if (x?.Kind == "Link" || y?.Kind == "Link") states.Add("SkippedLink");
            else if (x == null) states.Add("OnlyRight");
            else if (y == null) states.Add("OnlyLeft");
            else if (x.Kind != y.Kind) states.Add("TypeMismatch");
            else if (x.Kind == "File")
            {
                if (x.Size != y.Size) states.Add("DifferentSize");
                if (options.Timestamp && x.Modified is DateTime xm && y.Modified is DateTime ym &&
                    (xm - ym).Duration() > TimeSpan.FromSeconds(options.ToleranceSeconds)) states.Add("DifferentTimestamp");
                if (options.Hash && x.Size == y.Size)
                {
                    try { if (!Hash(x, token).SequenceEqual(Hash(y, token))) states.Add("DifferentContent"); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { states.Add("ReadError"); note = e.Message; }
                }
            }
            if (states.Count == 0 && !options.IncludeEqual) continue;
            bool authors = options.Authors && !states.Contains("NotCompared") && !states.Contains("ReadError");
            rows.Add([states.Count == 0 ? "Match" : string.Join("; ", states), key, note, .. Metadata(x, authors), .. Metadata(y, authors)]);
        }
        return rows;
    }

    internal static string CsvCell(string value)
    {
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' || value.FirstOrDefault() is '\t' or '\r' or '\n') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
    static void Export(string path, List<string[]> rows, CancellationToken token)
    {
        var stage = Path.Combine(Path.GetDirectoryName(path)!, ".wintools-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true)) { NewLine = "\r\n" })
            {
                writer.WriteLine(string.Join(",", Columns.Select(CsvCell)));
                foreach (var row in rows) { token.ThrowIfCancellationRequested(); writer.WriteLine(string.Join(",", row.Select(CsvCell))); }
            }
            token.ThrowIfCancellationRequested();
            File.Move(stage, path, overwrite: false); // Never overwrite an input or a pre-existing report.
        }
        finally { File.Delete(stage); }
    }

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
