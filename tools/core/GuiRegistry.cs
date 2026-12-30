using System.Text.Json;

namespace WinTools;

// The manifest contains the existing built-ins and remains the compatibility
// catalog shipped to older updaters. Non-catalog actions are defined here too.
// No UI types or delegates cross the Core boundary.
internal sealed record GuiSpec(string Kind, string Name, string Category, string? Keywords = null,
    bool Catalog = false, bool Tab = false, int? DefaultOrder = null, string? Standalone = null,
    string Route = "", string Icon = "app");

public static partial class CommandRegistry
{
    // CLI and MCP can run non-GUI commands without reading the GUI manifest.
    static class GuiCatalog
    {
        internal static readonly IReadOnlyList<GuiSpec> Entries = LoadGui();
        internal static readonly Dictionary<string,GuiSpec> ByKind = Entries.ToDictionary(g=>g.Kind,StringComparer.Ordinal);
    }
    internal static IReadOnlyList<GuiSpec> Gui => GuiCatalog.Entries;
    static IReadOnlyList<GuiSpec> LoadGui()
    {
        using var stream=typeof(CommandRegistry).Assembly.GetManifestResourceStream("WinTools.Builtins.json")
            ?? throw new InvalidDataException("Built-in command manifest is missing.");
        var builtins=JsonSerializer.Deserialize<GuiSpec[]>(stream,CorePaths.Json)
            ?? throw new InvalidDataException("Built-in command manifest is invalid.");
        GuiSpec[] extra =
        [
            new("RefreshIndex","検索インデックスを更新","Windows ツール","refresh index",Route:"refresh"),
            new("CustomToolManager","独自ツールの管理","アプリ","custom tools",Route:"custom-manage",Icon:"mono-settings"),
            new("WorkspaceManager","作業ワークスペースの管理","作業ワークスペース","workspace manage",Route:"workspace-manage",Icon:"workspace"),
            new("Workspace","作業ワークスペース","作業ワークスペース",Route:"workspace",Icon:"workspace"),
            new("AppFolder","アプリフォルダ","アプリ",Route:"folder",Icon:"folder"),
            new("UserApp","ユーザーアプリ","アプリ",Route:"registered",Icon:""),
            new("CustomTool","独自ツール","アプリ",Route:"registered",Icon:""),
            new("ExcelMacro","Excel マクロ","Excel マクロ",Route:"registered",Icon:"table"),
            new("TemporaryCopy","一時保存","一時保存",Route:"temporary-copy",Icon:"copy"),
            new("TemporaryClear","一時保存を削除","一時保存",Route:"temporary-clear",Icon:"delete")
        ];
        var all=builtins.Concat(extra).ToArray();
        if(all.Select(g=>g.Kind).Distinct(StringComparer.Ordinal).Count()!=all.Length)
            throw new InvalidDataException("Duplicate GUI command kind.");
        return Array.AsReadOnly(all);
    }
    internal static GuiSpec? FindGui(string kind) => kind == null ? null : GuiCatalog.ByKind.GetValueOrDefault(kind);
    internal static GuiSpec GetGui(string kind) => FindGui(kind) ?? throw new ArgumentException("Unknown GUI command: "+kind);
    internal static string GuiCategory(string kind) => FindGui(kind)?.Category ?? "Windows ツール";
    internal static string[] DefaultTabs() => Gui.Where(g=>g.Tab && g.DefaultOrder.HasValue).OrderBy(g=>g.DefaultOrder).Select(g=>g.Kind).ToArray();
    internal static GuiSpec? FindStandalone(string arg) => Gui.SingleOrDefault(g=>g.Standalone==arg);
}
