using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WinTools;

internal sealed record CommandSpec(string Id, string Usage, string Description, string? GuiKind, bool Mcp, bool Writes = false);
internal sealed record CommandArgs(string[] Values, string? Path = null, int Limit = 100, int Offset = 0, bool Hash = false, bool Regex = false, string? Backend = null);
internal static class CommandRegistry
{
    internal static readonly CommandSpec[] All =
    [
        new("search", "search <query> [--path <folder>] [--regex] [--backend local|everything]", "Search indexed file names", "FilesSearch", true),
        new("grep", "grep <query> [--path <folder>] [--regex]", "Search indexed document excerpts", "GrepSearch", true),
        new("folder compare", "folder compare <left> <right> [--hash]", "Compare folders", "FolderCompare", true),
        new("file list", "file list <folder>", "List files and folders recursively", "FileInventory", true),
        new("sheet list", "sheet list <workbook>", "List Open XML Excel sheets", "SheetInventory", true),
        new("temporary copy", "temporary copy <source> [--path <destination>]", "Create a managed temporary copy", "TemporaryCopy", true, true),
        new("ocr", "ocr <file>", "Extract text through the existing OCR engine", "Ocr", false),
        new("logs get", "logs get [category] [hours]", "Read Windows event logs", "WorkLogs", false),
        new("workspace list", "workspace list", "List workspace names and IDs", null, true),
        new("workspace start", "workspace start <name-or-id>", "Request workspace launch through existing host", "Workspace", false, true),
        new("tool list", "tool list", "List registered tools", null, true),
        new("tool run", "tool run <name-or-id>", "Launch a registered tool", null, true, true)
    ];
    internal static CommandSpec Get(string id) => All.SingleOrDefault(x => x.Id == id) ?? throw new ArgumentException("Unknown command.");
    internal static string Aliases(Tool t) => string.Join(" ", All.Where(x => x.GuiKind == t.Kind).Select(x => x.Id));
    internal static object Page<T>(IEnumerable<T> source, CommandArgs a, bool capped = false)
    {
        var page = source.Skip(a.Offset).Take(a.Limit + 1).ToArray();
        bool more = page.Length > a.Limit;
        return new { rows = page.Take(a.Limit).ToArray(), offset = a.Offset, limit = a.Limit,
            nextOffset = more ? (int?)(a.Offset + a.Limit) : null, sourceMayBeCapped = capped };
    }
    internal static T Resolve<T>(IEnumerable<T> items, string key, Func<T,string> name, Func<T,string?> id)
    {
        var matches = items.Where(x => string.Equals(id(x),key,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name(x),key,StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0] : throw new ArgumentException(matches.Length == 0 ? "Not found." : "Ambiguous name; use ID.");
    }
    internal static bool Registered(Tool t) => t.Kind is "UserApp" or "ExcelMacro" or "CustomTool";
    internal static string RunRegistered(Tool t)
    {
        if (!Registered(t)) throw new ArgumentException("Not a registered external tool.");
        if(t.Kind=="CustomTool"&&Uri.TryCreate(t.Path,UriKind.Absolute,out var uri)&&(uri.Scheme is "http" or "https")){Program.Open(t.Path);return "Launched";}
        if(!Path.IsPathFullyQualified(t.Path)||(!File.Exists(t.Path)&&!Directory.Exists(t.Path)))throw new FileNotFoundException(t.Path);
        if(Path.GetExtension(t.Path).Equals(".ps1",StringComparison.OrdinalIgnoreCase))throw new NotSupportedException("PowerShell scripts are not supported.");
        var launch=new ProcessStartInfo(t.Path){UseShellExecute=true,WorkingDirectory=Directory.Exists(t.Path)?t.Path:Path.GetDirectoryName(t.Path)!};
        if(t.Kind=="ExcelMacro"&&Path.GetExtension(t.Path).Equals(".xltm",StringComparison.OrdinalIgnoreCase))launch.Verb="New";
        using var p=Process.Start(launch); return "Launched";
    }
    internal static Process StartSearch()
    {
        if (!File.Exists(Program.SearchEngine)) throw new FileNotFoundException("Search engine missing.");
        var start = new ProcessStartInfo(Program.SearchEngine)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "serve", "--base", Path.Combine(Program.UserDir,"search") }) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("Cannot start search engine.");
    }
    static async Task<JsonElement[]> Search(string id, string query, string? path, bool regex, string? backend, CancellationToken token)
    {
        using var worker = StartSearch();
        try
        {
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { mode = id == "search" ? "files" : "grep", query, path, sort="path", descending=false, regex, backend=backend??"local" }));
            worker.StandardInput.Close();
            var output = await worker.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(60), token);
            using var doc = JsonDocument.Parse(output ?? throw new IOException("Search engine stopped."));
            if (doc.RootElement.TryGetProperty("error",out var error)) throw new IOException(error.GetString());
            return doc.RootElement.GetProperty("rows").EnumerateArray().Select(x=>x.Clone()).ToArray();
        }
        finally { if (!worker.HasExited) worker.Kill(); }
    }
    static IEnumerable<object> Files(string folder, CancellationToken token, McpPolicy? policy)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | (policy==null? (FileAttributes)0:FileAttributes.System) };
        var pending=new Stack<DirectoryInfo>();pending.Push(new(folder));
        while(pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if(policy!=null && !policy.CanRead(dir.FullName))continue;
            var items=dir.EnumerateFileSystemInfos("*",opts).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Name,StringComparer.Ordinal).ToArray();
            foreach(var item in items)
            {
                token.ThrowIfCancellationRequested();
                if(policy!=null && !policy.CanRead(item.FullName))continue;
                yield return new { path=item.FullName, name=item.Name, directory=item is DirectoryInfo, size=item is FileInfo f ? (long?)f.Length : null, modified=item.LastWriteTimeUtc };
            }
            foreach(var child in items.OfType<DirectoryInfo>().Reverse())pending.Push(child);
        }
    }

    internal static async Task<object> Execute(string id, CommandArgs a, bool mcp, CancellationToken token)
    {
        var spec = Get(id);
        if(a.Limit is <1 or >1000 || a.Offset is <0 or >100000) throw new ArgumentException("Invalid limit or offset.");
        int min = id switch { "workspace list" or "tool list" or "logs get" => 0, "folder compare" => 2, _=>1 };
        int max = id=="logs get" ? 2 : min;
        if(a.Values.Length<min||a.Values.Length>max||a.Values.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException(spec.Usage);
        if(a.Path!=null && id is not ("search" or "grep" or "temporary copy")) throw new ArgumentException("--path is not supported for this command.");
        if(a.Regex && id is not ("search" or "grep"))throw new ArgumentException("--regex is not supported for this command.");
        if(a.Backend!=null && (id!="search" || a.Backend is not ("local" or "everything")))throw new ArgumentException("Invalid --backend.");
        if(a.Hash && id!="folder compare") throw new ArgumentException("--hash is not supported for this command.");
        var policy = mcp ? McpPolicy.Load() : null;
        if(policy!=null)
        {
            policy.Authorize(spec);
            if(a.Regex || a.Backend!=null)throw new UnauthorizedAccessException("MCP uses local literal search only.");
        }
        string PathArg(string p) => policy==null ? System.IO.Path.GetFullPath(p) : policy.CheckPath(p);
        string DirectoryArg(string p) { var full=PathArg(p); if(!Directory.Exists(full))throw new DirectoryNotFoundException(full);return full; }
        switch(id)
        {
            case "search": case "grep":
            {
                if(policy!=null && (a.Path==null || a.Values[0].Length>512))throw new ArgumentException("An allowed folder and a short query are required.");
                var path=a.Path==null ? null : DirectoryArg(a.Path);
                var rows=await Search(id,a.Values[0],path,a.Regex,a.Backend,token);
                if(path!=null) rows=rows.Where(r=>McpPolicy.IsWithin(r.GetProperty("path").GetString()!,path)).ToArray();
                if(policy!=null) rows=rows.Where(r=>
                {
                    string file=r.GetProperty("path").GetString()!;
                    if(!policy.CanRead(file))return false;
                    if(id!="grep")return true;
                    try
                    {
                        var f=new FileInfo(file);
                        return f.Exists && f.Length==r.GetProperty("size").GetInt64() &&
                            (f.LastWriteTimeUtc.Ticks-DateTime.UnixEpoch.Ticks)*100==r.GetProperty("mtime").GetInt64();
                    }
                    catch(IOException){return false;}
                }).ToArray();
                return Page(rows,a,true);
            }
            case "folder compare":
                if(policy!=null && a.Hash)throw new UnauthorizedAccessException("MCP hash comparison is disabled.");
                return Page(FolderComparison.Compare(DirectoryArg(a.Values[0]),DirectoryArg(a.Values[1]),new(a.Hash,true,0,false,false),token),a);
            case "file list":
                return Page(Files(DirectoryArg(a.Values[0]),token,policy),a);
            case "sheet list":
            {
                var path=PathArg(a.Values[0]);
                if(Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".xlsm" or ".xltx" or ".xltm"))throw new ArgumentException("Open XML Excel workbook required.");
                if(policy!=null && new FileInfo(path).Length>20*1024*1024)throw new ArgumentException("Workbook exceeds MCP size limit.");
                return Page(NativeInventory.ReadPackage(path),a);
            }
            case "temporary copy":
            {
                var source=PathArg(a.Values[0]);
                if(policy!=null && (a.Path==null || !File.Exists(source) || new FileInfo(source).Length>50*1024*1024))
                    throw new UnauthorizedAccessException("MCP requires a single file (max 50 MiB) and an existing allowed destination.");
                var dest=a.Path==null ? null : policy==null ? PathArg(a.Path) : DirectoryArg(a.Path);
                return new { path=NativeTemporary.Copy(source,dest) };
            }
            case "ocr":
            {
                var path=PathArg(a.Values[0]);
                if(!File.Exists(path))throw new FileNotFoundException(path);
                var psi=new ProcessStartInfo(Program.SearchEngine){UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
                psi.ArgumentList.Add("ocr");psi.ArgumentList.Add(path);
                using var p=Process.Start(psi)??throw new IOException("OCR engine could not start.");
                try
                {
                    var stdout=p.StandardOutput.ReadToEndAsync(token);
                    var stderr=p.StandardError.ReadToEndAsync(token);
                    await p.WaitForExitAsync(token).WaitAsync(TimeSpan.FromMinutes(5),token);
                    var warning=await stderr;
                    if(p.ExitCode!=0)throw new IOException(warning.Length==0?"OCR failed.":warning);
                    return new { text=await stdout, warning };
                }
                finally {if(!p.HasExited)p.Kill();}
            }
            case "logs get":
            {
                string category=a.Values.Length>0?a.Values[0]:"Errors";
                if(category is not ("Errors" or "Restart" or "Logon" or "WindowsUpdate" or "Defender" or "All"))throw new ArgumentException("Unknown event category.");
                int hours=a.Values.Length>1?int.Parse(a.Values[1]):24;
                if(hours is <1 or >8760)throw new ArgumentException("Invalid hours.");
                return Page(ToolCommandRunner.ReadEvents(category,hours,Math.Min(100000,a.Offset+a.Limit+1)),a);
            }
            case "workspace list":
                return Page(Workspaces.Read().Select(x=>new { x.Id,x.Name }),a);
            case "workspace start":
            {
                var w=Resolve(Workspaces.Read(),a.Values[0],x=>x.Name,x=>x.Id.ToString());
                return new { status=WorkspaceApplication.Launch("run",w.Id.ToString()) };
            }
            case "tool list":
            {
                var tools=Catalog.Read(null).Where(Registered);
                if(policy!=null)tools=tools.Where(policy.ToolAllowed);
                return Page(tools.Select(t=>new { t.Name,t.Id,t.Kind }),a);
            }
            case "tool run":
            {
                if(policy!=null && !Guid.TryParse(a.Values[0],out _))throw new UnauthorizedAccessException("Approved tool ID required.");
                var t=Resolve(Catalog.Read(null).Where(Registered),a.Values[0],x=>x.Name,x=>x.Id);
                if(policy!=null && !policy.ToolAllowed(t))throw new UnauthorizedAccessException("Tool not approved.");
                var started=DateTimeOffset.Now;
                string status;
                try { status=policy==null?RunRegistered(t):policy.LaunchApproved(t); }
                catch(Exception e){ToolCommandRunner.Record(t,started,"Failed",e.Message);throw;}
                ToolCommandRunner.Record(t,started,status,null);
                return new { status };
            }
            default: throw new ArgumentException("Unknown command.");
        }
    }
}
