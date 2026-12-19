using System.Text.Json;

namespace WinTools;
record Tool(string Name,string Kind,string Path,string? Keywords=null,string? Id=null,string? IconId=null)
{
    public string Category => Kind switch { "AppFolder" or "UserApp" or "CustomTool" => "アプリ", "Workspace" or "CaptureWorkspace"=>"作業ワークスペース", "ExcelMacro"=>"Excel マクロ", "FileInventory" or "SheetInventory"=>"一覧作成", _ when Kind.StartsWith("Temporary")=>"一時保存", _=>"Windows ツール" };
}
record Builtin(string Name,string Kind,string? Path,string? Keywords,bool GuiOnly=false);
static class Catalog
{
    static bool Visible(FileSystemInfo f) => (f.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0 && !f.Name.StartsWith('.') && !f.Name.StartsWith("~$");
    public static List<Tool> Read(string? folder)
    {
        var items=new List<Tool>();
        var overrides = ToolIcons.Overrides();
        Tool WithIcon(Tool tool) => tool with { IconId = overrides.GetValueOrDefault(ToolIcons.OverrideKey(tool)) };
        void Apps(string dir) { if (!Directory.Exists(dir)) return; foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(Visible).OrderBy(f=>f is not DirectoryInfo).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)) items.Add(WithIcon(new(f.Name,f is DirectoryInfo ? "AppFolder" : f.Extension.Equals(".xltm", StringComparison.OrdinalIgnoreCase) ? "ExcelMacro" : "UserApp",f.FullName))); }
        if(folder!=null) { Apps(folder); return items; }
        var definitions=JsonSerializer.Deserialize<Builtin[]>(File.ReadAllText(Path.Combine(Program.SupportDir,"WinTools.Builtins.json")),Program.Json)??[];
        foreach(var b in definitions) { var path=b.GuiOnly?b.Kind:Path.Combine(Program.Root,b.Path??""); items.Add(WithIcon(new(b.Name,b.Kind,path,b.Keywords))); }
        Apps(Program.UserTools);
        var custom=Path.Combine(Program.UserDir,"Tools.json");
        if(File.Exists(custom)) { using var doc=JsonDocument.Parse(File.ReadAllText(custom)); if(doc.RootElement.GetProperty("SchemaVersion").GetInt32()==1) foreach(var t in doc.RootElement.GetProperty("Tools").EnumerateArray()) { var entry=t.Deserialize<Tool>(Program.Json); if(entry!=null && Guid.TryParse(entry.Id,out _) && !string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(entry.Path)) items.Add(entry with {Kind="CustomTool"}); } }
        items.AddRange(Workspaces.Catalog());
        return items;
    }
}
