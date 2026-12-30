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
    internal static readonly string[] Columns = ["状態", "相対パス", "備考", .. Fields.Select(x => "左 " + x), .. Fields.Select(x => "右 " + x)];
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
                    var key = relative == "." ? item.Name : Path.Combine(relative,item.Name);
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
        // Each tree has its own traversal stack and metadata snapshot.
        Dictionary<string,Entry> a = null!, b = null!;
        Parallel.Invoke(new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 },
            () => a = Scan(left, token), () => b = Scan(right, token));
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
    internal static void Export(string path, List<string[]> rows, CancellationToken token)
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

}
