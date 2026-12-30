using System.Text.Json;

namespace WinTools;

static class WorkspaceStore
{
    static readonly string Store = Path.Combine(CorePaths.UserDir, "Workspaces.json");
    static readonly string DesktopStore = Path.Combine(CorePaths.UserDir,"WorkspaceDesktops.json");
    internal sealed record Placement(string Monitor, int X, int Y, int Width, int Height, bool Maximized, string? TitleHint = null, string? ExecutableHint = null, bool Minimized = false);
    internal sealed record DesktopBinding(Guid Desktop, Guid Origin);
    internal static DateTime DesktopStamp => File.GetLastWriteTimeUtc(DesktopStore);
    internal static Dictionary<Guid,DesktopBinding> ReadDesktops() => File.Exists(DesktopStore)
        ? JsonSerializer.Deserialize<Dictionary<Guid,DesktopBinding>>(File.ReadAllText(DesktopStore),CorePaths.Json) ?? [] : [];
    internal static void BindDesktop(Guid workspace, DesktopBinding? binding)
    {
        var map = ReadDesktops();
        if(binding==null) map.Remove(workspace); else map[workspace]=binding;
        AtomicFile.Write(DesktopStore,JsonSerializer.Serialize(map));
    }
    internal sealed record Workspace(Guid Id, string Name, string[] Targets, Dictionary<string, WorkspaceStore.Placement>? Layout = null, string? Memo = null, Dictionary<string, string>? TargetIcons = null, int? ThemeColor = null, string? ThemeImage = null, string? IconId = null);
    internal static List<Workspace> Read() => File.Exists(Store)
        ? JsonSerializer.Deserialize<List<Workspace>>(File.ReadAllText(Store), CorePaths.Json) ?? []
        : [];
    internal static void SaveAll(List<Workspace> items)
    {
        var current=Read().ToDictionary(x=>x.Id);
        AtomicFile.Write(Store,JsonSerializer.Serialize(items.Select(x=>current.TryGetValue(x.Id,out var old)?x with {Memo=old.Memo}:x)));
    }
    // Update only captured targets; a missing or failed window must not erase an earlier placement.
    internal static Workspace MergeLayout(Workspace current, IReadOnlyDictionary<string, WorkspaceStore.Placement> captured)
    {
        var layout = current.Layout == null ? new Dictionary<string, WorkspaceStore.Placement>(StringComparer.Ordinal)
            : new Dictionary<string, WorkspaceStore.Placement>(current.Layout, StringComparer.Ordinal);
        foreach (var pair in captured)
            if (current.Targets.Contains(pair.Key, StringComparer.Ordinal)) layout[pair.Key] = pair.Value;
        return current with { Layout = layout };
    }
    // Retain layout only for exact, unchanged registrations.
    internal static Workspace WithTargets(Workspace current, string[] targets) => current with
    {
        Targets = targets,
        Layout = current.Layout?.Where(pair => targets.Contains(pair.Key, StringComparer.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        TargetIcons = WorkspaceTargets.RetainIcons(targets, current.TargetIcons)
    };
    internal static IEnumerable<Tool> Catalog() => Catalog(Read());
    internal static IEnumerable<Tool> Catalog(IEnumerable<Workspace> workspaces)
    {
        foreach (var workspace in workspaces)
            yield return new Tool(workspace.Name, "Workspace", workspace.Id.ToString(), string.Join(' ', workspace.Targets.Where(target => !WorkspaceTargets.IsCommand(target))), workspace.Id.ToString(), workspace.IconId);
    }
    internal static void SaveMemo(Guid id,string text)
    {
        var items=Read();int i=items.FindIndex(x=>x.Id==id);
        if(i<0)throw new InvalidOperationException("ワークスペースが削除されました。");
        items[i]=items[i] with {Memo=text};
        AtomicFile.Write(Store,JsonSerializer.Serialize(items));
    }

}
