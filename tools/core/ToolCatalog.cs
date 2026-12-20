using System.Text.Json;

namespace WinTools;
record Tool(string Name,string Kind,string Path,string? Keywords=null,string? Id=null,string? IconId=null)
{
    public string Category => CommandRegistry.GuiCategory(Kind);
}
internal static class ToolCatalog
{
    internal static IEnumerable<Tool> Builtins() => CommandRegistry.Gui.Where(g=>g.Catalog)
        .Select(g=>new Tool(g.Name,g.Kind,g.Kind,g.Keywords));
    internal static IEnumerable<Tool> Apps(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos()
            .Where(f=>(f.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0 &&
                !f.Name.StartsWith('.') && !f.Name.StartsWith("~$"))
            .OrderBy(f=>f is not DirectoryInfo).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase))
            yield return new(f.Name,f is DirectoryInfo ? "AppFolder" : f.Extension.Equals(".xltm",StringComparison.OrdinalIgnoreCase) ? "ExcelMacro" : "UserApp",f.FullName);
    }
    internal static IEnumerable<Tool> Custom()
    {
        var path=Path.Combine(CorePaths.UserDir,"Tools.json");
        if (!File.Exists(path)) yield break;
        using var doc=JsonDocument.Parse(File.ReadAllText(path));
        if(doc.RootElement.GetProperty("SchemaVersion").GetInt32()!=1)yield break;
        foreach(var row in doc.RootElement.GetProperty("Tools").EnumerateArray())
        {
            var entry=row.Deserialize<Tool>(CorePaths.Json);
            if(entry!=null && Guid.TryParse(entry.Id,out _) && !string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(entry.Path))
                yield return entry with {Kind="CustomTool"};
        }
    }
    internal static IEnumerable<Tool> Registered() => Apps(CorePaths.UserTools).Where(CommandRegistry.Registered).Concat(Custom());
}
