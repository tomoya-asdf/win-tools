using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinTools;

// Only fields in this catalog can cross devices. Multiple groups may share one local file.
sealed class SettingsFiles(string root)
{
    internal sealed record Group(string Id, string Label, string File, JsonObject Defaults);
    const string PaletteFile = "WinToolsPalette.json", KeysFile = "KeyboardShortcuts.json", TabsFile = "ToolTabs.json";
    static JsonObject Fields(object source) => JsonSerializer.SerializeToNode(source)!.AsObject();
    internal static readonly Group[] Groups =
    [
        new("appearance", "外観・カスタムテーマ", PaletteFile,
            Fields(new { Theme = "System", CustomThemes = "[]", FontSize = 10, CornerRadius = 24, OpacityPercent = 96 })),
        new("window", "ウィンドウのサイズ・起動位置・表示動作", PaletteFile,
            Fields(new { WindowWidth = 1300, WindowHeight = 800, StartLocation = "Cursor", AlwaysOnTop = false, DragToMove = true,
                CloseOnDeactivate = false, ShowInTaskbar = false, FollowVirtualDesktop = true })),
        new("mouse", "Alt＋マウス操作", PaletteFile, Fields(new { AltLeftMove = true, AltRightResize = true, AltMiddleClose = true })),
        new("keys", "キーボードショートカット（標準機能）", KeysFile,
            Fields(ShortcutSettings.Bindings.ToDictionary(b => b.Id.ToString(), b => b.Default))),
        new("tabs", "タブの種類と並び順", TabsFile, Fields(new { Pinned = ToolTabs.DefaultKinds })),
        new("glaze", "GlazeWM-Helper の動作・外観", "GlazeWM.Settings.json", Fields(new GlazeProfile.Options())),
        new("cards", "ワークスペースの角丸・不透明度", PaletteFile, Fields(new { WorkspaceCornerRadius = 16, WorkspaceOpacityPercent = 96 })),
        new("workspace", "ワークスペースの表示スタイル", "WorkspaceAppearance.json",
            Fields(new { Corner = "TL", TopMost = true, Width = 600, Height = 460, NameFont = "Yu Gothic UI", NameSize = 17f,
                NameColor = (int?)null, FullWidthBanner = false, ClickThroughBanner = true, NameBackground = (int?)null, CompactStyle = (WorkspaceDisplayStyle?)null })),
        new("search", "検索の更新間隔・走査・結果件数", "search/SearchSettings.json",
            Fields(new { intervalMinutes = 60, maxFileMB = 50, scanBatchSize = 1000, scanDelayMs = 0, maxResults = 1000, watchChanges = true }))
    ];

    readonly Dictionary<string, string?> originals = new();
    readonly Dictionary<string, JsonObject> files = new();
    readonly HashSet<string> changed = new();
    string? Read(string file)
    {
        string path = Path.Combine(root, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    JsonObject Load(Group group)
    {
        string file = group.File;
        if (files.TryGetValue(file, out var cached)) return cached;
        string? text = originals[file] = Read(file);
        if (text == null && file == KeysFile && root == Program.UserDir) text = ShortcutSettings.Load().Serialize();
        JsonObject settings;
        if (file == TabsFile) settings = new() { ["Pinned"] = text == null ? group.Defaults["Pinned"]!.DeepClone() : JsonNode.Parse(text) };
        else if (file is PaletteFile or KeysFile)
        {
            if (text != null) _ = Palette.Parse(text);
            settings = text == null ? new() { ["SchemaVersion"] = 1 } :
                JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
        }
        else if (text != null) settings = JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = group.Id == "glaze" })!.AsObject();
        else if (group.Id == "glaze" && File.Exists(Path.Combine(root, GlazeIntegration.ConfigName)))
            settings = Fields(GlazeProfile.Defaults(File.ReadAllText(Path.Combine(root, GlazeIntegration.ConfigName))));
        else settings = new();
        if (group.Id == "search")
        {
            settings["schemaVersion"] ??= 1;
            if (settings["schemaVersion"]!.GetValue<int>() != 1) throw new InvalidDataException("未対応の検索設定です。");
        }
        return files[file] = settings;
    }

    internal JsonObject Export(Group group)
    {
        var source = Load(group);
        var data = new JsonObject();
        foreach (var (key, fallback) in group.Defaults)
            data[key] = (source.TryGetPropertyValue(key, out var value) ? value : fallback)?.DeepClone();
        return Validate(group, data);
    }

    internal static JsonObject Validate(Group group, JsonObject data)
    {
        InvalidDataException Invalid() => new($"「{group.Label}」の設定形式が不正か、別バージョンの設定です。");
        if (data.Count != group.Defaults.Count) throw Invalid();
        var result = new JsonObject();
        foreach (var (key, fallback) in group.Defaults)
        {
            if (!data.TryGetPropertyValue(key, out var value)) throw Invalid();
            if (fallback != null && fallback.GetValueKind() != value?.GetValueKind() &&
                !(fallback.GetValueKind() is JsonValueKind.True or JsonValueKind.False &&
                  value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)) throw Invalid();
            if (value?.GetValueKind() == JsonValueKind.Number && key != "NameSize") _ = value.GetValue<int>();
            result[key] = value?.DeepClone();
        }
        int Number(string key) => result[key]!.GetValue<int>();
        switch (group.Id)
        {
            case "appearance":
                var themes = result["CustomThemes"]!.GetValue<string>();
                var selected = result["Theme"]!.GetValue<string>();
                var theme = ThemeSelection.Read(selected, themes);
                if (theme.Selected != selected || theme.Custom.Length != JsonNode.Parse(themes)!.AsArray().Count) throw Invalid();
                result["CustomThemes"] = theme.SerializeCustom();
                if (Number("FontSize") is < 9 or > 18 || Number("CornerRadius") is < 0 or > 32 ||
                    Number("OpacityPercent") is < 50 or > 100) throw Invalid();
                break;
            case "window":
                if (Number("WindowWidth") is < 700 or > 2400 || Number("WindowHeight") is < 460 or > 1600 ||
                    result["StartLocation"]!.GetValue<string>() is not ("Cursor" or "Last" or "Center")) throw Invalid();
                break;
            case "cards":
                if (Number("WorkspaceCornerRadius") is < 0 or > 32 || Number("WorkspaceOpacityPercent") is < 50 or > 100) throw Invalid();
                break;
            case "workspace":
                var style = result.Deserialize<WorkspaceAppearance>()!;
                if (style.Width is < 320 or > 1000 || style.Height is < 240 or > 800 || style.NameSize is < 10 or > 40 ||
                    style.Corner is not ("TL" or "TR" or "BL" or "BR") || string.IsNullOrWhiteSpace(style.NameFont)) throw Invalid();
                result["CompactStyle"] = JsonSerializer.SerializeToNode(style.CompactStyle?.Normalize());
                break;
            case "keys":
                var keys = result.DeepClone().AsObject();
                keys["SchemaVersion"] = 1;
                _ = ShortcutSettings.Read(keys.ToJsonString());
                break;
            case "tabs":
                var pinned = result["Pinned"]!.Deserialize<string[]>()!;
                if (!ToolTabs.Normalize(pinned).SequenceEqual(pinned)) throw Invalid();
                break;
            case "glaze":
                if (Number("InnerGap") is < 0 or > 100 || Number("OuterGap") is < 0 or > 100) throw Invalid();
                break;
            case "search":
                if (Number("intervalMinutes") is < 1 or > 1440 || Number("maxFileMB") is < 1 or > 200 ||
                    Number("scanBatchSize") is < 100 or > 10000 || Number("scanDelayMs") is < 0 or > 1000 ||
                    Number("maxResults") is < 1 or > 10000) throw Invalid();
                break;
        }
        return result;
    }

    internal void Import(Group group, JsonObject incoming)
    {
        var settings = Load(group);
        foreach (var (key, value) in Validate(group, incoming)) settings[key] = value?.DeepClone();
        // Keep device-specific target shortcuts and check for collisions before writing.
        if (group.File == KeysFile) _ = ShortcutSettings.Read(settings.ToJsonString());
        changed.Add(group.File);
    }

    internal void CheckUnchanged()
    {
        foreach (var (file, original) in originals)
            if (original != Read(file)) throw new IOException("同期中にこの PC の設定が変更されました。再度同期してください。");
    }

    internal void Commit()
    {
        CheckUnchanged();
        if (changed.Count == 0) return;
        var backup = Path.Combine(root, "SyncBackups", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff"));
        foreach (var file in changed)
            if (originals[file] is string original) AtomicFile.Write(Path.Combine(backup, file), original);
        var written = new List<string>();
        try
        {
            foreach (var file in changed)
            {
                var data = file == TabsFile ? files[file]["Pinned"]! : files[file];
                AtomicFile.Write(Path.Combine(root, file), data.ToJsonString(new() { WriteIndented = true }));
                written.Add(file);
            }
        }
        catch
        {
            foreach (var file in written)
            {
                if (originals[file] is string original) AtomicFile.Write(Path.Combine(root, file), original);
                else File.Delete(Path.Combine(root, file));
            }
            throw;
        }
    }
}
