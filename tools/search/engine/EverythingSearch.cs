using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

// voidtools Everything SDK v2 (Everything 1.4.1 or newer).
static class EverythingSearch
{
    const string Dll = "Everything64.dll";
    static readonly Lazy<nint> Module = new(LoadSdk);
    static EverythingSearch() => NativeLibrary.SetDllImportResolver(typeof(EverythingSearch).Assembly, (name, assembly, searchPath) => name == Dll ? Module.Value : IntPtr.Zero);

    // Older WinTools updaters replace only the existing executable files. Embed the
    // SDK and its license so those installations do not require a separate download.
    static nint LoadSdk()
    {
        var assembly = typeof(EverythingSearch).Assembly;
        byte[] Resource(string name)
        {
            using var source = assembly.GetManifestResourceStream(name) ?? throw new DllNotFoundException(name);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            return buffer.ToArray();
        }
        var binary = Resource(Dll);
        var digest = SHA256.HashData(binary);
        bool Valid(string path, byte[] expected)
        {
            try { using var file = File.OpenRead(path); return SHA256.HashData(file).SequenceEqual(expected); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        string alongside = Path.Combine(AppContext.BaseDirectory,Dll);
        if (Valid(alongside,digest)) return NativeLibrary.Load(alongside);
        string directory = Path.Combine(Path.GetTempPath(),"WinTools.EverythingSdk",Convert.ToHexString(digest));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory,Dll);
        void PlaceResource(string destination, byte[] resource)
        {
            byte[] expected = SHA256.HashData(resource);
            if (Valid(destination,expected)) return;
            string temporary = Path.Combine(directory,Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary,resource);
                try { File.Move(temporary,destination,true); }
                catch (IOException) when (Valid(destination,expected)) { }
            }
            finally { File.Delete(temporary); }
            if (!Valid(destination,expected)) throw new IOException("Everything SDK の検証に失敗しました。");
        }
        PlaceResource(Path.Combine(directory,"LICENSE-Everything.txt"),Resource("LICENSE-Everything.txt"));
        PlaceResource(path,binary);
        return NativeLibrary.Load(path);
    }
    [DllImport(Dll)] static extern void Everything_Reset();
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void Everything_SetSearchW(string query);
    [DllImport(Dll)] static extern void Everything_SetMatchPath(bool enabled);
    [DllImport(Dll)] static extern void Everything_SetRegex(bool enabled);
    [DllImport(Dll)] static extern void Everything_SetSort(uint sort);
    [DllImport(Dll)] static extern void Everything_SetRequestFlags(uint flags);
    [DllImport(Dll)] static extern void Everything_SetMax(uint max);
    [DllImport(Dll)] static extern void Everything_SetOffset(uint offset);
    [DllImport(Dll)] static extern bool Everything_QueryW(bool wait);
    [DllImport(Dll)] static extern uint Everything_GetLastError();
    [DllImport(Dll)] static extern uint Everything_GetNumResults();
    [DllImport(Dll)] static extern bool Everything_IsDBLoaded();
    [DllImport(Dll)] static extern bool Everything_IsFolderResult(uint index);
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern uint Everything_GetResultFullPathNameW(uint index, StringBuilder path, uint capacity);
    [DllImport(Dll)] static extern bool Everything_GetResultSize(uint index, out long size);
    [DllImport(Dll)] static extern bool Everything_GetResultDateModified(uint index, out long fileTime);

    static bool Installed()
    {
        foreach (var directory in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            if (File.Exists(Path.Combine(directory, "Everything", "Everything.exe"))) return true;
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Everything");
            if (key != null) return true;
        }
        var processes = Process.GetProcessesByName("Everything");
        try { return processes.Length > 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static object Query(SearchRequest request, int limit)
    {
        try
        {
            Everything_Reset();
            if (!Everything_IsDBLoaded())
            {
                if (Everything_GetLastError() == 2)
                    throw new InvalidOperationException(Installed() ? "Everything が起動していません。起動後に再検索してください。" : "Everything が見つかりません。公式サイトからインストールするか、ポータブル版を起動してください。https://www.voidtools.com/");
                throw new InvalidOperationException("Everything のインデックスを準備中です。少し待ってから再検索してください。");
            }
            Everything_SetSearchW(request.query ?? "");
            Everything_SetMatchPath(true);
            Everything_SetRegex(request.regex);
            uint sort = request.sort switch { "path" => 3u, "size" => 5u, "modified" => 13u, _ => 1u };
            Everything_SetSort(sort + (request.descending ? 1u : 0u));
            Everything_SetRequestFlags(0x04 | 0x10 | 0x40);
            const uint pageSize = 1024;
            Everything_SetMax(pageSize);
            var rows = new List<object>();
            var buffer = new StringBuilder(32768);
            for (uint offset = 0; rows.Count < limit; offset += pageSize)
            {
                Everything_SetOffset(offset);
                if (!Everything_QueryW(true)) throw new InvalidOperationException($"Everything 検索に失敗しました (SDK error {Everything_GetLastError()})。起動状態を確認してください。");
                uint count = Everything_GetNumResults();
                for (uint index = 0; index < count && rows.Count < limit; index++)
                {
                    buffer.Clear();
                    uint length = Everything_GetResultFullPathNameW(index, buffer, (uint)buffer.Capacity);
                    if (length == 0 || length >= buffer.Capacity) continue;
                    string path = buffer.ToString();
                    bool folder = Everything_IsFolderResult(index);
                    string extension = folder ? "" : Path.GetExtension(path).ToLowerInvariant();
                    long size = Everything_GetResultSize(index, out long bytes) && bytes >= 0 && !folder ? bytes : 0;
                    long modified = Everything_GetResultDateModified(index, out long time) && time > 0
                        ? (DateTime.FromFileTimeUtc(time).Ticks - DateTime.UnixEpoch.Ticks) * 100 : 0;
                    if (!MatchesFilters(request, path, extension, folder, size, modified)) continue;
                    string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                    rows.Add(new { path, name = string.IsNullOrEmpty(name) ? path : name, ext = extension, size, mtime = modified, is_dir = folder ? 1 : 0 });
                }
                if (count < pageSize) break;
            }
            return new { rows };
        }
        catch (DllNotFoundException) { throw new InvalidOperationException("Everything SDK (Everything64.dll) がありません。配布用 ZIP を展開してください。"); }
        finally { try { Everything_Reset(); } catch (DllNotFoundException) { } }
    }

    static bool MatchesFilters(SearchRequest request, string path, string extension, bool folder, long size, long modified)
    {
        if (!string.IsNullOrWhiteSpace(request.path) && !path.Contains(request.path, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(request.source))
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.source));
            if (!path.Equals(root, StringComparison.OrdinalIgnoreCase) && !path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (!string.IsNullOrWhiteSpace(request.extension) && !extension.Equals("." + request.extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase)) return false;
        if (request.kind == "file" && folder || request.kind == "folder" && !folder) return false;
        return !(size < request.minBytes || size > request.maxBytes || modified < request.modifiedAfter * 1_000_000_000L || modified >= request.modifiedBefore * 1_000_000_000L);
    }
}
