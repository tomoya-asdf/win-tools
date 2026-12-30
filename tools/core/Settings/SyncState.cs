using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WinTools;

sealed record SyncProfile(SyncEndpoint Remote, bool Automatic, DateTimeOffset LastSync, JsonObject Ancestor);
sealed record LocalProfile(
    [property: JsonPropertyName("Snapshot"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonObject? Saved, SyncProfile? Connection)
{
    // Until this profile diverges, the sync baseline is also its saved configuration.
    internal JsonObject Snapshot => Saved ?? Connection?.Ancestor ?? throw new InvalidDataException("プロファイルの設定がありません。");
}

sealed class SyncState
{
    internal const string Default = "Default", FileName = "SettingsSync.json";
    public int Version { get; init; } = 1;
    public Guid DeviceId { get; init; } = Guid.NewGuid();
    public string DeviceName { get; set; } = "PC-" + Guid.NewGuid().ToString("N")[..6];
    public string Active { get; set; } = Default;
    public Dictionary<string, LocalProfile> Profiles { get; init; } = new() { [Default] = new(new(), null) };
    internal LocalProfile Current => Profiles[Active];
    internal SyncProfile? Connection => Current.Connection;
    internal string Serialize() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    internal static SyncState Load(string root, SettingsFiles.Group[] schema)
    {
        string path = Path.Combine(root, FileName);
        if (!File.Exists(path)) return new();
        var json = JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { AllowDuplicateProperties = false })!;
        InvalidDataException Invalid() => new("同期設定の形式が未対応です。設定ファイルとバージョンを確認してください。");
        var state = (int?)json["Version"] switch
        {
            1 => json.Deserialize<SyncState>() ?? throw Invalid(),
            _ => throw Invalid()
        };
        if (state.DeviceId == Guid.Empty || state.DeviceName is not { Length: > 0 and <= 64 } ||
            state.Profiles == null || !state.Profiles.ContainsKey(state.Active) || !state.Profiles.ContainsKey(Default)) throw Invalid();
        foreach (var (name, profile) in state.Profiles)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || profile?.Snapshot == null ||
                profile.Snapshot.Any(p => !schema.Any(g => g.Id == p.Key))) throw Invalid();
            if (profile.Connection is not { } saved) continue;
            if (saved.Remote == null || saved.Ancestor is not { Count: > 0 } ||
                saved.Remote.Provider is not (SyncStore.GitHub or SyncStore.Dav or SyncStore.Folder) ||
                saved.Remote.Provider == SyncStore.GitHub && saved.Remote.Id <= 0 ||
                saved.Ancestor.Any(p => !schema.Any(g => g.Id == p.Key))) throw Invalid();
        }
        return state;
    }

    internal void Update(SyncProfile? next) => Profiles[Active] = new(next == null ? Current.Snapshot : Current.Saved, next);
    internal void SaveActive(SettingsFiles files, SettingsFiles.Group[] schema, JsonObject extra)
    {
        var groups = schema.Where(g => Current.Snapshot.ContainsKey(g.Id) ||
            Connection?.Ancestor.ContainsKey(g.Id) == true || extra.ContainsKey(g.Id));
        var snapshot = Capture(files, groups);
        Profiles[Active] = new(JsonNode.DeepEquals(snapshot, Connection?.Ancestor) ? null : snapshot, Connection);
    }
    internal void Pause()
    {
        if (Connection is { } saved) Update(saved with { Automatic = false });
    }
    internal static JsonObject Capture(SettingsFiles files, IEnumerable<SettingsFiles.Group> groups)
    {
        var snapshot = new JsonObject();
        foreach (var group in groups) snapshot[group.Id] = files.Export(group);
        if (snapshot.Count == 0) throw new InvalidOperationException("設定項目を選択してください。");
        return snapshot;
    }

    internal sealed record History(string Profile, DateTimeOffset Time, string Reason, JsonObject Data, int Version = 1)
    {
        public override string ToString() => $"{Time.LocalDateTime:G}　{Reason}　({Data.Count} 項目)";
    }
    internal static IEnumerable<History> HistoryList(string root, string profile)
    {
        string folder = Path.Combine(root, "SyncHistory", SyncStore.FileName(profile));
        if (!Directory.Exists(folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderDescending())
        {
            History? item;
            try { item = JsonSerializer.Deserialize<History>(File.ReadAllText(path)); }
            catch (JsonException) { continue; }
            if (item is { Version: 1 } && item.Profile == profile) yield return item;
        }
    }
    internal void Remember(string root, string reason, JsonObject snapshot)
    {
        if (snapshot.Count == 0) return;
        string folder = Path.Combine(root, "SyncHistory", SyncStore.FileName(Active));
        var time = DateTimeOffset.UtcNow;
        string file = time.ToString("yyyyMMdd-HHmmss-fffffff") + "-" + Guid.NewGuid().ToString("N") + ".json";
        AtomicFile.Write(Path.Combine(folder, file), JsonSerializer.Serialize(new History(Active, time, reason, snapshot)));
    }
}
