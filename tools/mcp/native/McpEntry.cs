using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace WinTools;
static class MCPEntry
{
    internal static async Task<int> Main()
    {
        try
        {
            var policy=McpPolicy.Load();
            if(!policy.Enabled){Console.Error.WriteLine("Win Tools MCP is disabled.");return 3;}
            var builder=Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders(); // stdout belongs exclusively to MCP.
            var server=builder.Services.AddMcpServer().WithStdioServerTransport();
            if(policy.Exposes(CommandRegistry.Get("search")))server.WithTools<SearchTool>();
            if(policy.Exposes(CommandRegistry.Get("grep")))server.WithTools<GrepTool>();
            if(policy.Exposes(CommandRegistry.Get("folder compare")))server.WithTools<FolderCompareTool>();
            if(policy.Exposes(CommandRegistry.Get("file list")))server.WithTools<FileListTool>();
            if(policy.Exposes(CommandRegistry.Get("sheet list")))server.WithTools<SheetListTool>();
            if(policy.Exposes(CommandRegistry.Get("temporary copy")))server.WithTools<TemporaryCopyTool>();
            if(policy.Exposes(CommandRegistry.Get("desktop snapshot")))server.WithTools<DesktopSnapshotTool>();
            if(policy.Exposes(CommandRegistry.Get("workspace list")))server.WithTools<WorkspaceListTool>();
            if(policy.Exposes(CommandRegistry.Get("tool list")))server.WithTools<ToolListTool>();
            if(policy.Exposes(CommandRegistry.Get("tool run")))server.WithTools<ToolRunTool>();
            await builder.Build().RunAsync();
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
    }
    static readonly SemaphoreSlim Gate=new(1,1);
    internal static async Task<string> Call(string id,CommandArgs args,CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            McpPolicy.Audit(id,"Requested");
            try
            {
                var result=await CommandRegistry.Execute(id,args,true,token);
                McpPolicy.Audit(id,"Succeeded");
                return JsonSerializer.Serialize(result);
            }
            catch(Exception)
            {
                McpPolicy.Audit(id,"Failed");
                throw;
            }
        }
        finally{Gate.Release();}
    }
}

[McpServerToolType]
public sealed class SearchTool
{
    [McpServerTool(Name="search"), Description("Search indexed filenames in an allowed folder. Results are limited to the existing index cap.")]
    public static Task<string> Invoke([Description("Nonempty search text")] string query, [Description("Allowed absolute folder")] string path, CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("search",new([query],path,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class GrepTool
{
    [McpServerTool(Name="grep"), Description("Search indexed document excerpts in an allowed folder. Cached excerpts may be stale.")]
    public static Task<string> Invoke([Description("Nonempty search text")] string query, [Description("Allowed absolute folder")] string path, CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("grep",new([query],path,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class FolderCompareTool
{
    [McpServerTool(Name="folder_compare"), Description("Compare metadata of two allowed folders; does not hash or read file contents.")]
    public static Task<string> Invoke([Description("First allowed folder")] string left, [Description("Second allowed folder")] string right, CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("folder compare",new([left,right],null,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class FileListTool
{
    [McpServerTool(Name="file_list"), Description("List metadata of files and folders under an allowed directory.")]
    public static Task<string> Invoke([Description("Allowed absolute folder")] string path, CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("file list",new([path],null,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class SheetListTool
{
    [McpServerTool(Name="sheet_list"), Description("Read sheet names and visibility from an allowed Open XML workbook.")]
    public static Task<string> Invoke([Description("Allowed absolute Excel file")] string path, CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("sheet list",new([path],null,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class TemporaryCopyTool
{
    [McpServerTool(Name="temporary_copy"), Description("Create a managed temporary copy of one file in an allowed destination. This writes data.")]
    public static Task<string> Invoke([Description("Allowed source file")] string source, [Description("Existing allowed destination folder")] string destination, CancellationToken cancellationToken)
        => MCPEntry.Call("temporary copy",new([source],destination),cancellationToken);
}

[McpServerToolType]
public sealed class DesktopSnapshotTool
{
    [McpServerTool(Name="desktop_snapshot"), Description("Read virtual desktop GUIDs from the running launcher.")]
    public static Task<string> Invoke(CancellationToken cancellationToken)
        => MCPEntry.Call("desktop snapshot",new([]),cancellationToken);
}

[McpServerToolType]
public sealed class WorkspaceListTool
{
    [McpServerTool(Name="workspace_list"), Description("List workspace IDs and names only; targets and memos are not disclosed.")]
    public static Task<string> Invoke(CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("workspace list",new([],null,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class ToolListTool
{
    [McpServerTool(Name="tool_list"), Description("List explicitly approved executable tools, when execution is enabled.")]
    public static Task<string> Invoke(CancellationToken cancellationToken, [Description("Page size, 1 to 1000")] int limit=100, [Description("Zero-based page offset")] int offset=0)
        => MCPEntry.Call("tool list",new([],null,limit,offset),cancellationToken);
}

[McpServerToolType]
public sealed class ToolRunTool
{
    [McpServerTool(Name="tool_run"), Description("Launch an explicitly approved executable without arguments. Runs as the current user.")]
    public static Task<string> Invoke([Description("Registered tool ID")] string id, CancellationToken cancellationToken)
        => MCPEntry.Call("tool run",new([id]),cancellationToken);
}
