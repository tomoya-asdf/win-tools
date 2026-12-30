using System.Text.Json.Nodes;
using Group = WinTools.SettingsFiles.Group;

namespace WinTools;

static class SettingsMerge
{
    internal delegate bool PreferLocal(Group group, JsonObject local, JsonObject? remote);

    internal sealed record Plan(SettingsFiles Local, SyncDocument Document)
    {
        internal JsonObject Before { get; } = new();
        internal JsonObject After { get; } = new();
        internal List<Group> Upload { get; } = [];
        internal List<Group> Download { get; } = [];
    }

    static JsonObject Combine(Group group, JsonObject local, JsonObject remote, JsonObject? ancestor, PreferLocal? resolve)
    {
        JsonNode? Merge(string key, JsonNode? here, JsonNode? there, JsonNode? prior, bool known)
        {
            if (JsonNode.DeepEquals(here, there) || known && JsonNode.DeepEquals(there, prior)) return here?.DeepClone();
            if (known && JsonNode.DeepEquals(here, prior)) return there?.DeepClone();
            if (here is JsonObject a && there is JsonObject b && prior is JsonObject old &&
                a.Count == b.Count && a.All(p => b.ContainsKey(p.Key) && old.ContainsKey(p.Key)))
            {
                var result = new JsonObject();
                foreach (var (field, value) in a)
                    result[field] = Merge(key + "." + field, value, b[field], old[field], true);
                return result;
            }
            if (resolve == null) throw new InvalidOperationException($"「{group.Label} / {key}」が競合しています。手動で同期してください。");
            bool keep = resolve(group, new() { [key] = here?.DeepClone() }, new() { [key] = there?.DeepClone() });
            return (keep ? here : there)?.DeepClone();
        }

        if (group.Catalog && ancestor != null)
        {
            static Dictionary<string, JsonNode> Index(JsonObject data) => data["Items"]!.AsArray()
                .ToDictionary(item => item!["Id"]!.GetValue<string>(), item => item!);
            var a = Index(local);
            var b = Index(remote);
            var old = Index(ancestor);
            var rows = new JsonArray();
            // Preserve the order of the side that changed it. Match edits and deletions by stable ID.
            var order = a.Keys.SequenceEqual(old.Keys) ? b.Keys.Union(a.Keys) : a.Keys.Union(b.Keys);
            foreach (var id in order)
            {
                var row = Merge(id, a.GetValueOrDefault(id), b.GetValueOrDefault(id), old.GetValueOrDefault(id), true);
                if (row != null) rows.Add(row);
            }
            return new() { ["Items"] = rows };
        }
        var combined = new JsonObject();
        foreach (var (key, value) in local)
            combined[key] = Merge(key, value, remote[key], ancestor?[key], ancestor?.ContainsKey(key) == true);
        return combined;
    }

    internal static Plan Compare(string root, IEnumerable<Group> selected, SyncProfile? saved,
        SyncDocument document, PreferLocal? resolve)
    {
        var files = new SettingsFiles(root);
        var plan = new Plan(files, document with { Groups = document.Groups.DeepClone().AsObject() });
        foreach (var group in selected)
        {
            var local = files.Export(group);
            string id = group.Id;
            var previous = saved?.Ancestor[id]?.AsObject();
            var remote = document.Groups.TryGetPropertyValue(id, out var item)
                ? SettingsFiles.Validate(group, item?.AsObject() ?? throw new InvalidDataException(group.Label)) : null;
            JsonObject merged;
            if (remote == null)
            {
                if (previous != null && resolve?.Invoke(group, local, null) != true)
                    throw new InvalidOperationException("同期先の項目が削除されています。手動で確認してください。");
                merged = local;
            }
            else if (JsonNode.DeepEquals(local, remote) || JsonNode.DeepEquals(previous, remote)) merged = local;
            else if (JsonNode.DeepEquals(previous, local) || previous == null && JsonNode.DeepEquals(local, group.Defaults)) merged = remote;
            else
            {
                merged = SettingsFiles.Validate(group, Combine(group, local, remote, previous, resolve));
            }
            plan.Before[id] = local.DeepClone();
            plan.After[id] = merged.DeepClone();
            if (!JsonNode.DeepEquals(merged, remote))
            {
                plan.Document.Groups[id] = merged.DeepClone();
                plan.Upload.Add(group);
            }
            if (!JsonNode.DeepEquals(merged, local))
            {
                files.Import(group, merged);
                plan.Download.Add(group);
            }
        }
        return plan;
    }

    internal static bool Register(Dictionary<Guid, SyncDevice> devices, Guid id, string name, DateTimeOffset now, bool manual)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl))
            throw new InvalidDataException("デバイス名を 1～64 文字で指定してください。");
        if (devices.TryGetValue(id, out var device))
        {
            if (device.Paused) throw new InvalidOperationException("このデバイスの同期は停止されています。別の PC で再開してください。");
            if (!manual && device.Name == name && now - device.Seen < TimeSpan.FromDays(1)) return false;
        }
        devices[id] = new(name, now);
        return true;
    }

    internal static async Task<Plan> Run(string root, SyncState state, SyncEndpoint remote, Group[] selected, bool automatic,
        PreferLocal? resolve, Action<Plan>? preview, Action checkIdle, CancellationToken token)
    {
        if (selected.Length == 0) throw new InvalidOperationException("同期する項目を選択してください。");
        var store = new SyncStore(remote, state.Active);
        var document = await store.Read(token);
        if (document.Sha == null && state.Connection != null)
            throw new IOException("同期ファイルが見つかりません。同期先を確認し、再作成する場合は一度解除してください。");
        var devices = document.Devices ?? [];
        bool register = Register(devices, state.DeviceId, state.DeviceName, DateTimeOffset.UtcNow, preview != null);
        var plan = Compare(root, selected, state.Connection, document with { Devices = devices }, resolve);
        bool changed = plan.Upload.Count + plan.Download.Count > 0;
        if (preview == null && plan.Upload.Concat(plan.Download).Any(g => g.Catalog))
            throw new InvalidOperationException("起動先の変更があります。手動同期で確認してください。");
        if (changed || register) preview?.Invoke(plan);
        checkIdle();
        token.ThrowIfCancellationRequested();
        plan.Local.CheckUnchanged();
        if (changed) state.Remember(root, "同期前", plan.Before);
        if (plan.Upload.Count != 0 || register) await store.Write(plan.Document, token);
        checkIdle();
        token.ThrowIfCancellationRequested();
        state.Profiles[state.Active] = new(plan.After, new(remote, automatic, DateTimeOffset.Now, plan.After));
        plan.Local.Commit(state);
        if (changed)
        {
            // Post-commit history failures must not prevent refreshing the running application.
            try { state.Remember(root, "同期後", plan.After); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.WriteLine(e.Message); }
        }
        return plan;
    }
}
