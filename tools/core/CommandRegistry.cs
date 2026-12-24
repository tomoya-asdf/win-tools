using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WinTools;

[Flags]
public enum CommandOptions { None=0, Path=1, Regex=2, Backend=4, Hash=8 }

public sealed record CommandSpec(string Id, string Usage, string Description, string? GuiKind, bool Mcp, bool Writes = false, int MinArgs = 1, int MaxArgs = 1, CommandOptions Options = CommandOptions.None);
public sealed record CommandArgs(string[] Values, string? Path = null, int Limit = 100, int Offset = 0, bool Hash = false, bool Regex = false, string? Backend = null);
public static partial class CommandRegistry
{
    sealed record Invocation(CommandSpec Spec, CommandArgs Args, McpPolicy? Policy, CancellationToken Token)
    {
        internal string PathArg(string path) => Policy==null ? Path.GetFullPath(path) : Policy.CheckPath(path);
        internal string DirectoryArg(string path)
        {
            var full=PathArg(path);
            if(!Directory.Exists(full))throw new DirectoryNotFoundException(full);
            return full;
        }
    }
    sealed record Definition(CommandSpec Spec, Func<Invocation,Task<object>> Handler);
    static Definition Sync(CommandSpec spec,Func<Invocation,object> handler) =>
        new(spec,invocation=>Task.FromResult(handler(invocation)));

    // Register the metadata and its handler together. All frontends use this
    // table; GUI-only definitions live in the manifest / GuiRegistry.
    static readonly Definition[] Definitions =
    [
        new(new("desktop snapshot", "desktop snapshot", "List desktop GUIDs and current desktop", null, true, MinArgs: 0, MaxArgs: 0),
            i => DesktopClient.Send(["snapshot"], i.Token)),
        new(new("desktop", "desktop <operation> [target] [value]", "Control desktops through the running launcher", null, false, true, MaxArgs: 3),
            i => i.Args.Values[0] is "workspace" or "subscribe"
                ? throw new ArgumentException("Reserved operation") : DesktopClient.Send(i.Args.Values, i.Token)),
        new(new("search", "search <query> [--path <folder>] [--regex] [--backend local|everything]", "Search indexed file names", "FilesSearch", true, Options: CommandOptions.Path | CommandOptions.Regex | CommandOptions.Backend), SearchCommand),
        new(new("grep", "grep <query> [--path <folder>] [--regex]", "Search indexed document excerpts", "GrepSearch", true, Options: CommandOptions.Path | CommandOptions.Regex), SearchCommand),
        Sync(new("folder compare", "folder compare <left> <right> [--hash]", "Compare folders", "FolderCompare", true, MinArgs: 2, MaxArgs: 2, Options: CommandOptions.Hash), CompareCommand),
        Sync(new("file list", "file list <folder>", "List files and folders recursively", "FileInventory", true), FileListCommand),
        Sync(new("sheet list", "sheet list <workbook>", "List Open XML Excel sheets", "SheetInventory", true), SheetListCommand),
        Sync(new("temporary copy", "temporary copy <source> [--path <destination>]", "Create a managed temporary copy", "TemporaryCopy", true, true, Options: CommandOptions.Path), CopyCommand),
        new(new("ocr", "ocr <file>", "Extract text through the existing OCR engine", "Ocr", false), OcrCommand),
        Sync(new("logs get", "logs get [category] [hours]", "Read Windows event logs", "WorkLogs", false, MinArgs: 0, MaxArgs: 2), EventsCommand),
        Sync(new("workspace list", "workspace list", "List workspace names and IDs", null, true, MinArgs: 0, MaxArgs: 0), WorkspaceListCommand),
        Sync(new("workspace start", "workspace start <name-or-id>", "Request workspace launch through existing host", "Workspace", false, true), WorkspaceStartCommand),
        Sync(new("tool list", "tool list", "List registered tools", null, true, MinArgs: 0, MaxArgs: 0), ToolListCommand),
        Sync(new("tool run", "tool run <name-or-id>", "Launch a registered tool", null, true, true), ToolRunCommand),
    ];
    static readonly IReadOnlyDictionary<string,Definition> ById=Definitions.ToDictionary(d=>d.Spec.Id,StringComparer.Ordinal);
    public static IReadOnlyList<CommandSpec> All { get; } = Array.AsReadOnly(Definitions.Select(d=>d.Spec).ToArray());
    public static CommandSpec Get(string id) => ById.TryGetValue(id,out var d) ? d.Spec : throw new ArgumentException("Unknown command.");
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
    internal static bool Registered(Tool t) => FindGui(t.Kind)?.Route=="registered";
    internal static string RunRegistered(Tool t)
    {
        if (!Registered(t)) throw new ArgumentException("Not a registered external tool.");
        if(t.Kind=="CustomTool"&&Uri.TryCreate(t.Path,UriKind.Absolute,out var uri)&&(uri.Scheme is "http" or "https")){CorePaths.Open(t.Path);return "Launched";}
        if(!Path.IsPathFullyQualified(t.Path)||(!File.Exists(t.Path)&&!Directory.Exists(t.Path)))throw new FileNotFoundException(t.Path);
        if(Path.GetExtension(t.Path).Equals(".ps1",StringComparison.OrdinalIgnoreCase))throw new NotSupportedException("PowerShell scripts are not supported.");
        var launch=new ProcessStartInfo(t.Path){UseShellExecute=true,WorkingDirectory=Directory.Exists(t.Path)?t.Path:Path.GetDirectoryName(t.Path)!};
        if(t.Kind=="ExcelMacro"&&Path.GetExtension(t.Path).Equals(".xltm",StringComparison.OrdinalIgnoreCase))launch.Verb="New";
        using var p=Process.Start(launch); return "Launched";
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

    public static Task<object> Execute(string id, CommandArgs a, bool mcp, CancellationToken token)
    {
        if(!ById.TryGetValue(id,out var definition))throw new ArgumentException("Unknown command.");
        var spec=definition.Spec;
        token.ThrowIfCancellationRequested();
        if(a.Limit is <1 or >1000 || a.Offset is <0 or >100000) throw new ArgumentException("Invalid limit or offset.");
        if(a.Values.Length<spec.MinArgs||a.Values.Length>spec.MaxArgs||a.Values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException(spec.Usage);
        if(a.Path!=null && !spec.Options.HasFlag(CommandOptions.Path)) throw new ArgumentException("--path is not supported for this command.");
        if(a.Regex && !spec.Options.HasFlag(CommandOptions.Regex))throw new ArgumentException("--regex is not supported for this command.");
        if(a.Backend!=null && (!spec.Options.HasFlag(CommandOptions.Backend) || a.Backend is not ("local" or "everything")))throw new ArgumentException("Invalid --backend.");
        if(a.Hash && !spec.Options.HasFlag(CommandOptions.Hash)) throw new ArgumentException("--hash is not supported for this command.");
        var policy=mcp ? McpPolicy.Load() : null;
        if(policy!=null)
        {
            policy.Authorize(spec);
            if(a.Regex || a.Backend!=null)throw new UnauthorizedAccessException("MCP uses local literal search only.");
        }
        return definition.Handler(new(spec,a,policy,token));
    }

    static async Task<object> SearchCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var token=c.Token;
        var id=c.Spec.Id;
        if(policy!=null && (a.Path==null || a.Values[0].Length>512))throw new ArgumentException("An allowed folder and a short query are required.");
        var path=a.Path==null ? null : c.DirectoryArg(a.Path);
        var rows=await SearchService.Search(id,a.Values[0],path,a.Regex,a.Backend,token);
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

    static object CompareCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var token=c.Token;
        if(policy!=null && a.Hash)throw new UnauthorizedAccessException("MCP hash comparison is disabled.");
        return Page(FolderComparison.Compare(c.DirectoryArg(a.Values[0]),c.DirectoryArg(a.Values[1]),new(a.Hash,true,0,false,false),token),a);
    }

    static object FileListCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var token=c.Token;
        return Page(Files(c.DirectoryArg(a.Values[0]),token,policy),a);
    }

    static object SheetListCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var path=c.PathArg(a.Values[0]);
        if(Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".xlsm" or ".xltx" or ".xltm"))throw new ArgumentException("Open XML Excel workbook required.");
        if(policy!=null && new FileInfo(path).Length>20*1024*1024)throw new ArgumentException("Workbook exceeds MCP size limit.");
        return Page(NativeInventory.ReadPackage(path),a);
    }

    static object CopyCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var source=c.PathArg(a.Values[0]);
        if(policy!=null && (a.Path==null || !File.Exists(source) || new FileInfo(source).Length>50*1024*1024))
            throw new UnauthorizedAccessException("MCP requires a single file (max 50 MiB) and an existing allowed destination.");
        var dest=a.Path==null ? null : policy==null ? c.PathArg(a.Path) : c.DirectoryArg(a.Path);
        return new { path=NativeTemporary.Copy(source,dest) };
    }

    static async Task<object> OcrCommand(Invocation c)
    {
        var a=c.Args;
        var token=c.Token;
        var path=c.PathArg(a.Values[0]);
        if(!File.Exists(path))throw new FileNotFoundException(path);
        var (text,warning)=await OcrService.Recognize(path,null,token);
        return new { text, warning };
    }

    static object EventsCommand(Invocation c)
    {
        var a=c.Args;
        string category=a.Values.Length>0?a.Values[0]:"Errors";
        if(category is not ("Errors" or "Restart" or "Logon" or "WindowsUpdate" or "Defender" or "All"))throw new ArgumentException("Unknown event category.");
        int hours=a.Values.Length>1?int.Parse(a.Values[1]):24;
        if(hours is <1 or >8760)throw new ArgumentException("Invalid hours.");
        return Page(EventLogService.ReadEvents(category,hours,Math.Min(100000,a.Offset+a.Limit+1)),a);
    }

    static object WorkspaceListCommand(Invocation c)
    {
        var a=c.Args;
        return Page(WorkspaceStore.Read().Select(x=>new { x.Id,x.Name }),a);
    }

    static object WorkspaceStartCommand(Invocation c)
    {
        var a=c.Args;
        var w=Resolve(WorkspaceStore.Read(),a.Values[0],x=>x.Name,x=>x.Id.ToString());
        return new { status=WorkspaceClient.Launch("run",w.Id.ToString()) };
    }

    static object ToolListCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        var tools=ToolCatalog.Registered();
        if(policy!=null)tools=tools.Where(policy.ToolAllowed);
        return Page(tools.Select(t=>new { t.Name,t.Id,t.Kind }),a);
    }

    static object ToolRunCommand(Invocation c)
    {
        var a=c.Args;
        var policy=c.Policy;
        if(policy!=null && !Guid.TryParse(a.Values[0],out _))throw new UnauthorizedAccessException("Approved tool ID required.");
        var t=Resolve(ToolCatalog.Registered(),a.Values[0],x=>x.Name,x=>x.Id);
        if(policy!=null && !policy.ToolAllowed(t))throw new UnauthorizedAccessException("Tool not approved.");
        var started=DateTimeOffset.Now;
        string status;
        try { status=policy==null?RunRegistered(t):policy.LaunchApproved(t); }
        catch(Exception e){ExecutionHistory.Record(t,started,"Failed",e.Message);throw;}
        ExecutionHistory.Record(t,started,status,null);
        return new { status };
    }

}
