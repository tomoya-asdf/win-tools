using System.Text.Json;
using System.Text.Json.Nodes;
using Workspace = WinTools.WorkspaceStore.Workspace;

namespace WinTools;

// The wire format deliberately has no fields for commands, desktop bindings, notes or captured geometry.
static class SharedCatalog
{
    sealed record SharedWorkspace(Guid Id, string Name, string[] Targets, int? ThemeColor, string? IconId);
    sealed record SharedTool(Guid Id, string Name, string Path, string? Keywords, string? IconId);
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    const string Placeholder = @"%USERPROFILE%\";
    static InvalidDataException Invalid() => new("登録内容が不正です。ID、名前、起動先を確認してください。");

    static string? Share(string? target, bool workspace)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl)) return null;
        var value = workspace ? WorkspaceTargets.LaunchValue(target) : target;
        var prefix = target[..(target.Length - value.Length)];
        if (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/')
        {
            if (value.AsSpan(2).ContainsAny(':', '"') || value.Split('\\', '/').Contains("..")) return null;
            if (value.StartsWith(Home + "\\", StringComparison.OrdinalIgnoreCase))
                return prefix + Placeholder + value[(Home.Length + 1)..];
            return target;
        }
        return Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
            url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 ? target : null;
    }

    static string Expand(string target, bool workspace)
    {
        if (string.IsNullOrWhiteSpace(target)) throw Invalid();
        var value = workspace ? WorkspaceTargets.LaunchValue(target) : target;
        string expanded = value.StartsWith(Placeholder, StringComparison.Ordinal)
            ? target[..(target.Length - value.Length)] + Home + "\\" + value[Placeholder.Length..] : target;
        if (Share(expanded, workspace) != target) throw Invalid();
        return expanded;
    }

    static string? Icon(string? id) => id is { Length: > 0 and < 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? id : null;
    static string? LocalIcon(string? old, string? incoming) => old != null && Icon(old) == null ? old : incoming;
    static bool Portable(Workspace row) => row.Targets is { Length: > 0 } && row.Targets.All(t => Share(t, true) != null);
    static bool Portable(Tool row) => Share(row.Path, false) != null && Guid.TryParse(row.Id, out _);

    static List<T> Rows<T>(JsonObject settings) => settings["Items"]!.Deserialize<List<T>>(CorePaths.Json) ?? throw Invalid();

    internal static JsonObject Export(bool workspaces, JsonObject settings)
    {
        JsonNode? items = workspaces
            ? JsonSerializer.SerializeToNode(Rows<Workspace>(settings).Where(Portable).Select(w =>
                new SharedWorkspace(w.Id, w.Name, w.Targets.Select(t => Share(t, true)!).ToArray(), w.ThemeColor, Icon(w.IconId))))
            : JsonSerializer.SerializeToNode(Rows<Tool>(settings).Where(Portable).Select(t =>
                new SharedTool(Guid.Parse(t.Id!), t.Name, Share(t.Path, false)!, t.Keywords, Icon(t.IconId))));
        return Validate(workspaces, new() { ["Items"] = items });
    }

    internal static JsonObject Validate(bool workspaces, JsonObject data)
    {
        var seen = new HashSet<Guid>();
        void Check(Guid id, string name, string? icon)
        {
            if (id == Guid.Empty || !seen.Add(id) || string.IsNullOrWhiteSpace(name) ||
                name.Any(char.IsControl) || icon != Icon(icon)) throw Invalid();
        }
        if (data.Count != 1 || data["Items"] is not JsonArray items) throw Invalid();
        JsonNode? result;
        if (workspaces)
        {
            var rows = Rows<SharedWorkspace>(data);
            foreach (var w in rows)
            {
                Check(w.Id, w.Name, w.IconId);
                if (w.Targets is not { Length: > 0 }) throw Invalid();
                foreach (var target in w.Targets) Expand(target, true);
            }
            result = JsonSerializer.SerializeToNode(rows);
        }
        else
        {
            var rows = Rows<SharedTool>(data);
            foreach (var tool in rows)
            {
                Check(tool.Id, tool.Name, tool.IconId);
                Expand(tool.Path, false);
            }
            result = JsonSerializer.SerializeToNode(rows);
        }
        if (!JsonNode.DeepEquals(items, result)) throw Invalid();
        return new() { ["Items"] = result };
    }

    static Exception Collision() => new InvalidOperationException("同じ ID の PC 固有の登録があるため上書きできません。");

    internal static void ImportWorkspaces(JsonObject settings, JsonObject incoming, JsonObject cache)
    {
        var current = Rows<Workspace>(settings).ToDictionary(w => w.Id);
        var updated = new List<Workspace>();
        foreach (var w in Rows<SharedWorkspace>(incoming))
        {
            current.TryGetValue(w.Id, out var old);
            if (old != null && !Portable(old)) throw Collision();
            old ??= cache[w.Id.ToString()]?.Deserialize<Workspace>();
            cache.Remove(w.Id.ToString());
            var row = WorkspaceStore.WithTargets(old ?? new(w.Id, w.Name, []),
                w.Targets.Select(t => Expand(t, true)).ToArray());
            updated.Add(row with { Name = w.Name, ThemeColor = w.ThemeColor, IconId = LocalIcon(old?.IconId, w.IconId) });
        }
        var retained = updated.Select(w => w.Id).ToHashSet();
        foreach (var old in current.Values.Where(w => Portable(w) && !retained.Contains(w.Id)))
        {
            cache[old.Id.ToString()] = JsonSerializer.SerializeToNode(old with
            {
                Name = "", Targets = [], ThemeColor = null, IconId = LocalIcon(old.IconId, null)
            });
        }
        updated.AddRange(current.Values.Where(w => !Portable(w)));
        settings["Items"] = JsonSerializer.SerializeToNode(updated);
    }

    internal static void ImportTools(JsonObject settings, JsonObject incoming)
    {
        var current = Rows<Tool>(settings);
        var byId = current.Where(t => Guid.TryParse(t.Id, out _)).ToDictionary(t => Guid.Parse(t.Id!));
        var updated = new List<Tool>();
        foreach (var t in Rows<SharedTool>(incoming))
        {
            byId.TryGetValue(t.Id, out var old);
            if (old != null && !Portable(old)) throw Collision();
            updated.Add(new(t.Name, "CustomTool", Expand(t.Path, false), t.Keywords,
                old?.Id ?? t.Id.ToString(), LocalIcon(old?.IconId, t.IconId)));
        }
        updated.AddRange(current.Where(t => !Portable(t)));
        settings["Items"] = JsonSerializer.SerializeToNode(updated);
    }
}
