using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinTools;

internal sealed class McpPolicy
{
    internal static string SettingsPath => Path.Combine(CorePaths.UserDir,"McpSettings.json");
    internal static string AuditPath => Path.Combine(CorePaths.UserDir,"McpAudit.jsonl");
    public bool Enabled { get; set; }
    public bool ReadOnly { get; set; } = true;
    public string[] Features { get; set; } = [];
    public string[] Roots { get; set; } = [];
    public string[] ApprovedTools { get; set; } = [];
    internal static McpPolicy Load() => File.Exists(SettingsPath)
        ? JsonSerializer.Deserialize<McpPolicy>(File.ReadAllText(SettingsPath),CorePaths.Json) ?? throw new InvalidDataException("Invalid MCP settings.")
        : new();
    internal bool Exposes(CommandSpec s) => Enabled && s.Mcp && (!ReadOnly || !s.Writes) && Features.Contains(s.Id,StringComparer.Ordinal);
    internal void Authorize(CommandSpec s)
    {
        if(!Exposes(s))throw new UnauthorizedAccessException("MCP feature disabled or not approved.");
    }
    internal static bool IsWithin(string path,string root)
    {
        var relative=Path.GetRelativePath(root,path);
        return relative=="." || (!Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal));
    }
    static string Normalize(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.Length<3 || path[1]!=':' || path[2]!='\\' || !char.IsAsciiLetter(path[0]) ||
           path[2..].Contains(':') || path.Contains('/') || path.Split('\\').Any(x=>x.EndsWith(' ') || (x.EndsWith('.') && x!="." && x!="..")))
            throw new UnauthorizedAccessException("A normal absolute local drive path is required.");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(new DriveInfo(Path.GetPathRoot(full)!).DriveType!=DriveType.Fixed)
            throw new UnauthorizedAccessException("Only fixed local drives are permitted.");
        return full;
    }
    internal static string ValidateRoot(string path)
    {
        var full=Normalize(path);
        if(full==Path.GetPathRoot(full)||!Directory.Exists(full)||
            IsWithin(CorePaths.UserDir,full)||IsWithin(full,CorePaths.UserDir)||
            IsWithin(CorePaths.Root,full)||IsWithin(full,CorePaths.Root))
            throw new UnauthorizedAccessException("Select a data folder, not a drive, installation or settings directory.");
        CheckAncestors(full);
        return full;
    }
    static void CheckAncestors(string full)
    {
        for(string? current=full;current!=null;current=Path.GetDirectoryName(current))
        {
            var attributes=File.GetAttributes(current);
            if((attributes & FileAttributes.ReparsePoint)!=0 || (current!=Path.GetPathRoot(current) && (attributes & FileAttributes.System)!=0))
                throw new UnauthorizedAccessException("Reparse points and system files are not permitted.");
        }
    }
    internal string CheckPath(string path)
    {
        var full=Normalize(path);
        if(!Roots.Select(ValidateRoot).Any(r=>string.Equals(full,r,StringComparison.Ordinal) || full.StartsWith(r+Path.DirectorySeparatorChar,StringComparison.Ordinal)))throw new UnauthorizedAccessException("Path outside allowed folders.");
        CheckAncestors(full);
        if(File.Exists(full))
        {
            using var h=File.OpenHandle(full,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!GetFileInformationByHandle(h,out var info)||info.Links!=1)
                throw new UnauthorizedAccessException("Hard links are not permitted.");
        }
        return full;
    }
    internal bool CanRead(string path)
    {
        try { CheckPath(path); return true; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {return false;}
    }
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    internal static string Approval(Tool t)
    {
        if(t.Kind!="CustomTool" || !Guid.TryParse(t.Id,out _) ||
           !Path.GetExtension(t.Path).Equals(".exe",StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Only explicitly registered EXE tools can be approved.");
        var path=Normalize(t.Path);
        CheckAncestors(path);
        using var file=File.OpenRead(path);
        return $"{t.Id}|{path}|{Convert.ToHexString(SHA256.HashData(file))}";
    }
    internal bool ToolAllowed(Tool t)
    {
        try { return !ReadOnly && CanRead(t.Path) && ApprovedTools.Contains(Approval(t),StringComparer.OrdinalIgnoreCase); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {return false;}
    }
    internal string LaunchApproved(Tool t)
    {
        // Keep executable open without write/delete sharing while starting. No shell or model-supplied arguments.
        var path=CheckPath(t.Path);
        using var locked=File.OpenRead(path);
        if(!ToolAllowed(t))throw new UnauthorizedAccessException("Tool approval no longer matches.");
        var p=Process.Start(new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(path)!})
            ?? throw new IOException("Tool launch failed.");
        p.StandardInput.Close();
        _=Drain(p);
        return "Launched";
    }
    static async Task Drain(Process p)
    {
        using(p)
        {
            try { await Task.WhenAll(p.StandardOutput.BaseStream.CopyToAsync(Stream.Null),p.StandardError.BaseStream.CopyToAsync(Stream.Null),p.WaitForExitAsync()); }
            catch(IOException) {}
        }
    }
    internal static void Audit(string id,string status)
    {
        Directory.CreateDirectory(CorePaths.UserDir);
        var line=JsonSerializer.Serialize(new { time=DateTimeOffset.UtcNow, command=id, status });
        using var gate=new Mutex(false,@"Local\WinTools.McpAudit");
        try { if(!gate.WaitOne(TimeSpan.FromSeconds(5)))throw new IOException("MCP audit busy."); }
        catch(AbandonedMutexException) {}
        try { File.AppendAllText(AuditPath,line+Environment.NewLine); }
        finally { gate.ReleaseMutex(); }
    }
}
