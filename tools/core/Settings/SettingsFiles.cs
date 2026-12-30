using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinTools;

// Only fields in this catalog can cross devices. Multiple groups may share one local file.
sealed class SettingsFiles(string root)
{
    internal sealed record Group(string Id, string Label, string Source, JsonObject Defaults, Action<Group, JsonObject>? Verify = null)
    {
        internal string File => AppSettings.IsSection(Source) ? AppSettings.FileName : Source;
        internal bool Catalog => Id is "workspaces" or "tools";
    }
    const string PaletteFile = AppSettings.Launcher, KeysFile = AppSettings.Keys, TabsFile = AppSettings.Tabs;
    static JsonObject Fields(object source) => JsonSerializer.SerializeToNode(source)!.AsObject();
    internal static Group[] Schema(Dictionary<string, string> shortcuts, string[] tabs, Action<Group, JsonObject> verify) =>
    [
        new("appearance", "外観・カスタムテーマ", PaletteFile,
            Fields(new { Theme = "System", CustomThemes = Array.Empty<object>(), FontSize = 10, CornerRadius = 24, OpacityPercent = 96 }), verify),
        new("window", "ウィンドウのサイズ・起動位置・表示動作", PaletteFile,
            Fields(new { WindowWidth = 1300, WindowHeight = 800, StartLocation = "Cursor", AlwaysOnTop = false, DragToMove = true,
                CloseOnDeactivate = false, ShowInTaskbar = false, FollowVirtualDesktop = true })),
        new("mouse", "Alt＋マウス操作", PaletteFile, Fields(new { AltLeftMove = true, AltRightResize = true, AltMiddleClose = true })),
        new("keys", "キーボードショートカット（標準機能）", KeysFile,
            Fields(shortcuts), verify),
        new("tabs", "タブの種類と並び順", TabsFile, Fields(new { Pinned = tabs }), verify),
        new("glaze", "GlazeWM-Helper の動作・外観", AppSettings.Glaze, Fields(new GlazeProfile.Options())),
        new("cards", "ワークスペースの角丸・不透明度", AppSettings.Workspace, Fields(new { WorkspaceCornerRadius = 16, WorkspaceOpacityPercent = 96 })),
        new("workspace", "ワークスペースの表示スタイル", AppSettings.Workspace,
            Fields(new { Corner = "TL", TopMost = true, Width = 600, Height = 460, NameFont = "Yu Gothic UI", NameSize = 17f,
                NameColor = (int?)null, FullWidthBanner = false, ClickThroughBanner = true, NameBackground = (int?)null, CompactStyle = (object?)null }), verify),
        new("search", "検索の更新間隔・走査・結果件数", "search/SearchSettings.json",
            Fields(new { intervalMinutes = 60, maxFileMB = 50, scanBatchSize = 1000, scanDelayMs = 0, maxResults = 1000, watchChanges = true })),
        new("workspaces", "作業ワークスペースの登録・起動先", "Workspaces.json", new() { ["Items"] = new JsonArray() }),
        new("tools", "独自ツールの登録・起動先", "Tools.json", new() { ["Items"] = new JsonArray() })
    ];

    const string WorkspaceCache = "WorkspaceLocal.json";
    JsonObject? document;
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
        string file = group.Source;
        if (files.TryGetValue(file, out var cached)) return cached;
        if (AppSettings.IsSection(file))
        {
            document ??= AppSettings.Parse(originals[AppSettings.FileName] = Read(AppSettings.FileName));
            var node = document[file];
            if (file == TabsFile)
                return files[file] = new() { ["Pinned"] = (node ?? group.Defaults["Pinned"])!.DeepClone() };
            if (node == null && file == AppSettings.Glaze && File.Exists(Path.Combine(root, "WinTools.GlazeWM.yaml")))
                return files[file] = Fields(GlazeProfile.Defaults(File.ReadAllText(Path.Combine(root, "WinTools.GlazeWM.yaml"))));
            return files[file] = node?.AsObject() ?? new();
        }
        string? text = originals[file] = Read(file);
        JsonObject settings;
        if (group.Id == "workspaces") settings = new() { ["Items"] = text == null ? new JsonArray() : JsonNode.Parse(text)!.AsArray() };
        else if (group.Id == "tools")
        {
            settings = text == null ? new() { ["SchemaVersion"] = 1, ["Tools"] = new JsonArray() } : JsonNode.Parse(text)!.AsObject();
            if ((int?)settings["SchemaVersion"] != 1 || settings["Tools"] is not JsonArray tools)
                throw new InvalidDataException("未対応の独自ツール設定です。");
            settings["Items"] = tools.DeepClone();
        }
        else settings = text == null ? new() : JsonNode.Parse(text)!.AsObject();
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
        if (group.Catalog) return SharedCatalog.Export(group.Id == "workspaces", source);
        var data = new JsonObject();
        foreach (var (key, fallback) in group.Defaults)
            data[key] = (source.TryGetPropertyValue(key, out var value) ? value : fallback)?.DeepClone();
        return Validate(group, data);
    }

    internal static JsonObject Validate(Group group, JsonObject data)
    {
        if (group.Catalog) return SharedCatalog.Validate(group.Id == "workspaces", data);
        InvalidDataException Invalid() => new($"「{group.Label}」の設定形式が不正か、別バージョンの設定です。");
        if (group.Id == "glaze" && !data.ContainsKey("ZebarEnabled") && !data.ContainsKey("ZebarTaskbar"))
        {
            data = data.DeepClone().AsObject();
            data["ZebarEnabled"] = false;
            data["ZebarTaskbar"] = "AutoHide";
        }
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
            case "glaze":
                if (Number("InnerGap") is < 0 or > 100 || Number("OuterGap") is < 0 or > 100 ||
                    result["ZebarTaskbar"]!.GetValue<string>() is not ("AutoHide" or "Keep" or "Show")) throw Invalid();
                break;
            case "search":
                if (Number("intervalMinutes") is < 1 or > 1440 || Number("maxFileMB") is < 1 or > 200 ||
                    Number("scanBatchSize") is < 100 or > 10000 || Number("scanDelayMs") is < 0 or > 1000 ||
                    Number("maxResults") is < 1 or > 10000) throw Invalid();
                break;
        }
        group.Verify?.Invoke(group, result);
        return result;
    }

    internal void Import(Group group, JsonObject incoming)
    {
        var settings = Load(group);
        var validated = Validate(group, incoming);
        if (group.Id == "workspaces")
        {
            // Retain local metadata even when a profile temporarily removes a workspace.
            if (!files.TryGetValue(WorkspaceCache, out var cache))
            {
                var text = originals[WorkspaceCache] = Read(WorkspaceCache);
                cache = files[WorkspaceCache] = text == null ? new() : JsonNode.Parse(text)!.AsObject();
            }
            SharedCatalog.ImportWorkspaces(settings, validated, cache);
            changed.Add(WorkspaceCache);
        }
        else if (group.Id == "tools") SharedCatalog.ImportTools(settings, validated);
        else foreach (var (key, value) in validated) settings[key] = value?.DeepClone();
        // Keep device-specific target shortcuts and check for collisions before writing.
        if (group.Source == KeysFile) group.Verify?.Invoke(group, settings);
        if (AppSettings.IsSection(group.Source))
        {
            var node = group.Source == TabsFile ? settings["Pinned"]! : settings;
            if (document![group.Source] != node) document[group.Source] = node.DeepClone();
            files[AppSettings.FileName] = document!;
        }
        changed.Add(group.File);
    }

    internal void CheckUnchanged()
    {
        foreach (var (file, original) in originals)
            if (original != Read(file)) throw new IOException("同期中にこの PC の設定が変更されました。再度同期してください。");
    }

    const string Journal = "SettingsSync.pending.json";
    sealed record Change(string? Before, string After);
    internal static FileStream Lock(string root, Group[] schema)
    {
        Directory.CreateDirectory(root);
        FileStream gate;
        try { gate = File.Open(Path.Combine(root, "SettingsSync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("別の同期処理が実行中です。", ex); }
        try
        {
            string journal = Path.Combine(root, Journal);
            if (File.Exists(journal))
            {
                var pending = JsonSerializer.Deserialize<Dictionary<string, Change>>(File.ReadAllText(journal))!;
                if (pending.Keys.Any(file => file is not (SyncState.FileName or WorkspaceCache) && !schema.Any(g => g.File == file)))
                    throw new InvalidDataException("同期の回復対象が不正です。");
                using var writer = AppSettings.WriteLock(root);
                new SettingsFiles(root).Rollback(pending);
            }
            return gate;
        }
        catch { gate.Dispose(); throw; }
    }

    void Rollback(Dictionary<string, Change> pending)
    {
        foreach (var (file, change) in pending.Reverse())
        {
            // Never overwrite a subsequent independent local edit during crash recovery.
            if (Read(file) != change.After) continue;
            if (change.Before == null) File.Delete(Path.Combine(root, file));
            else AtomicFile.Write(Path.Combine(root, file), change.Before);
        }
        File.Delete(Path.Combine(root, Journal));
    }

    internal void Commit(SyncState? state = null)
    {
        if (changed.Count == 0 && state == null) return;
        using var guard = AppSettings.WriteLock(root);
        CheckUnchanged();
        var backup = Path.Combine(root, "SyncBackups", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff"));
        var pending = new Dictionary<string, Change>();
        foreach (var file in changed)
        {
            if (originals[file] is string original) AtomicFile.Write(Path.Combine(backup, file), original);
            var data = file switch
            {
                "Workspaces.json" => files[file]["Items"]!,
                "Tools.json" => new JsonObject { ["SchemaVersion"] = 1, ["Tools"] = files[file]["Items"]!.DeepClone() },
                _ => files[file]
            };
            pending[file] = new(originals[file], data.ToJsonString(new() { WriteIndented = true }));
        }
        if (state != null) pending[SyncState.FileName] = new(Read(SyncState.FileName), state.Serialize());
        var journal = Path.Combine(root, Journal);
        if (File.Exists(journal)) throw new IOException("前回の同期の回復が必要です。再度同期してください。");
        AtomicFile.Write(journal, JsonSerializer.Serialize(pending));
        try
        {
            foreach (var (file, change) in pending)
            {
                if (Read(file) != change.Before) throw new IOException("同期中に設定が変更されました。");
                AtomicFile.Write(Path.Combine(root, file), change.After);
            }
            File.Delete(journal);
        }
        catch { Rollback(pending); throw; }
    }
}
