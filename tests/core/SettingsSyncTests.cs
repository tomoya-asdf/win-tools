using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinTools;

static class SettingsSyncTests
{
    static void Check(bool valid, string label)
    {
        if (!valid) throw new InvalidOperationException("Settings sync: " + label);
    }

    static async Task Reject<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    internal static async Task Run(string root)
    {
        var schema = SettingsFiles.Schema([], [], (_, _) => { });
        var groups = schema.Where(g => g.Id is "appearance" or "mouse").ToArray();
        var dir = Directory.CreateDirectory(Path.Combine(root, "cloud")).FullName;
        var repo = new SyncEndpoint("", dir, 0, SyncStore.Folder);
        var store = new SyncStore(repo, SyncState.Default);
        string a = Path.Combine(root, "alpha"), b = Path.Combine(root, "beta");
        string Palette(string pc) => Path.Combine(pc, AppSettings.FileName);
        async Task<SettingsMerge.Plan> Sync(string pc, bool manual = true)
        {
            using var gate = SettingsFiles.Lock(pc, schema);
            var state = SyncState.Load(pc, schema);
            return await SettingsMerge.Run(pc, state, repo, groups, true, null,
                manual ? _ => { } : null, () => { }, default);
        }
        AppSettings.Save(a, AppSettings.Launcher, """{"SchemaVersion":1,"Theme":"Dark","CustomThemes":"[]","WorkspaceOpacityPercent":80,"Private":"local"}""");
        AppSettings.Save(a, AppSettings.Keys, """{"SchemaVersion":1,"Launch":"Alt+Q"}""");
        AppSettings.Save(a, AppSettings.Tabs, """["Settings"]""");
        AppSettings.Save(a, AppSettings.Workspace, """{"Monitor":"private-monitor"}""");
        AppSettings.Save(a, AppSettings.Glaze, """{"InnerGap":9}""");
        var config = JsonNode.Parse(File.ReadAllText(Palette(a)))!;
        Check(config.AsObject().Count == 6 && (string?)config["Launcher"]!["Theme"] == "Dark" &&
            (string?)config["Shortcuts"]!["Launch"] == "Alt+Q" && (string?)config["Tabs"]![0] == "Settings" &&
            (int?)config["GlazeWM"]!["InnerGap"] == 9 && (string?)config["Workspace"]!["Monitor"] == "private-monitor",
            "save preferences in one file");
        Check(config["Launcher"]!["CustomThemes"] is JsonArray && config["Launcher"]!["WorkspaceOpacityPercent"] == null &&
            (int?)config["Workspace"]!["WorkspaceOpacityPercent"] == 80, "group workspace style settings");
        var subset = AppSettings.Parse(AppSettings.ExportLauncher(AppSettings.Get(config.AsObject(), AppSettings.Launcher)!));
        Check(!subset.ContainsKey(AppSettings.Keys) && !subset.ToJsonString().Contains("private-monitor"), "export scope");
        var exported = SettingsFormat.Parse(AppSettings.Get(subset, AppSettings.Launcher)!);
        Check(Equals(exported["WorkspaceOpacityPercent"], 80) && Equals(exported["CustomThemes"], "[]"), "standalone export");
        var update = new SettingsFiles(a);
        var cards = schema.Single(g => g.Id == "cards");
        var appearance = schema.Single(g => g.Id == "workspace");
        var style = update.Export(appearance);
        style["Width"] = 800;
        update.Import(cards, cards.Defaults);
        update.Import(appearance, style);
        update.Commit();
        var combined = JsonNode.Parse(File.ReadAllText(Palette(a)))!["Workspace"]!;
        Check((int?)combined["WorkspaceOpacityPercent"] == 96 && (int?)combined["Width"] == 800 &&
            (string?)combined["Monitor"] == "private-monitor", "multiple edits to a section preserve private fields");
        var invalid = Path.Combine(root, "future");
        AtomicFile.Write(Palette(invalid), """{"SchemaVersion":99}""");
        await Reject<InvalidDataException>(() => Task.Run(() => AppSettings.Save(invalid, AppSettings.Tabs, "[]")));
        Check(File.ReadAllText(Palette(invalid)).Contains("99"), "refuse to overwrite a future schema");
        await Sync(a);
        var old = await store.Read(default);
        await Sync(b);
        await Reject<IOException>(() => store.Write(old, default));
        Check(!File.ReadAllText(Palette(b)).Contains("Private"), "device-only settings");
        AppSettings.Save(a, AppSettings.Launcher, """{"SchemaVersion":1,"Theme":"Forest","Private":"local"}""");
        AppSettings.Save(b, AppSettings.Launcher, """{"SchemaVersion":1,"Theme":"Dark","FontSize":12}""");
        await Sync(a, false);
        var merge = await Sync(b, false);
        Check(merge.Download.Count == 1 && merge.Upload.Count == 1 &&
            (int?)merge.After["appearance"]!["FontSize"] == 12 && (string?)merge.After["appearance"]!["Theme"] == "Forest",
            "disjoint edits in the same group");
        await Sync(a, false);
        Check(File.ReadAllText(Palette(a)).Contains("local"), "preserve excluded values");
        var stable = await Sync(a, false);
        Check(stable.Download.Count + stable.Upload.Count == 0, "convergence");
        var stateA = SyncState.Load(a, schema);
        Check(stateA.Current.Saved == null && stateA.Current.Snapshot.Count == 2, "share identical baseline");
        var disconnected = SyncState.Load(a, schema);
        disconnected.Update(null);
        Check(disconnected.Current.Snapshot.Count == 2, "keep snapshot after disconnect");
        Check(SyncState.HistoryList(a, stateA.Active).Count() >= 2, "local history");
        var record = SyncState.HistoryList(a, stateA.Active).Last();
        var recovery = new SettingsFiles(a);
        recovery.Import(groups[0], record.Data["appearance"]!.AsObject());
        stateA.Pause();
        recovery.Commit(stateA);
        Check(SyncState.Load(a, schema).Connection?.Automatic == false &&
            (string?)JsonNode.Parse(File.ReadAllText(Palette(a)))!["Launcher"]!["Theme"] == "Dark", "history restore and pause");
        var doc = await store.Read(default);
        Check(doc.Devices!.Count == 2, "device list");
        doc.Devices[stateA.DeviceId] = doc.Devices[stateA.DeviceId] with { Paused = true };
        await store.Write(doc, default);
        await Reject<InvalidOperationException>(() => Sync(a));
        Check((await new SyncStore(repo, "仕事").Read(default)).Sha == null, "separate profile");
        await Reject<InvalidDataException>(() => Task.FromResult(SyncStore.Parse("""{"version":9,"groups":{}}"""u8.ToArray(), "future")));
        AtomicFile.Write(Path.Combine(a, SyncState.FileName), """{"Version":99}""");
        await Reject<InvalidDataException>(() => Task.FromResult(SyncState.Load(a, schema)));
        using (SettingsFiles.Lock(a, schema))
            await Reject<IOException>(() => Task.FromResult(SettingsFiles.Lock(a, schema)));

        var pending = new Dictionary<string, object>
        {
            [AppSettings.FileName] = new { Before = "original", After = File.ReadAllText(Palette(a)) },
            ["Tools.json"] = new { Before = "old", After = "interrupted" }
        };
        AtomicFile.Write(Path.Combine(a, "Tools.json"), "subsequently edited");
        AtomicFile.Write(Path.Combine(a, "SettingsSync.pending.json"), JsonSerializer.Serialize(pending));
        using (SettingsFiles.Lock(a, schema)) { }
        Check(File.ReadAllText(Palette(a)) == "original" && File.ReadAllText(Path.Combine(a, "Tools.json")) == "subsequently edited",
            "recovery after interruption");

        var workspaces = schema.Single(g => g.Id == "workspaces");
        var tools = schema.Single(g => g.Id == "tools");
        var id = Guid.NewGuid();
        var workspace = new WorkspaceStore.Workspace(id, "sample", ["https://example.org/"],
            new() { ["https://example.org/"] = new("private", 1, 2, 3, 4, false) }, Memo: "private");
        var local = workspace with { Id = Guid.NewGuid(), Targets = ["instance:2|cmd: private"] };
        string path = Path.Combine(b, workspaces.File);
        AtomicFile.Write(path, JsonSerializer.Serialize(new[] { workspace, local }));
        var files = new SettingsFiles(b);
        var data = files.Export(workspaces);
        Check(!data.ToJsonString().Contains("private") && data["Items"]!.AsArray().Count == 1, "portable workspace projection");
        data["Items"]![0]!["Name"] = "updated";
        files.Import(workspaces, data);
        files.Commit();
        var restored = JsonSerializer.Deserialize<WorkspaceStore.Workspace[]>(File.ReadAllText(path))!;
        Check(restored.Length == 2 && restored[0].Name == "updated" && restored[0].Memo == "private" &&
            restored[0].Layout!.Count == 1 && restored[1].Id == local.Id, "workspace metadata");
        var away = new SettingsFiles(b);
        away.Import(workspaces, workspaces.Defaults);
        away.Commit();
        var back = new SettingsFiles(b);
        back.Import(workspaces, data);
        back.Commit();
        restored = JsonSerializer.Deserialize<WorkspaceStore.Workspace[]>(File.ReadAllText(path))!;
        Check(restored[0].Memo == "private" && restored[0].Layout!.Count == 1, "switch profiles and return");
        data["Items"]![0]!["Targets"]![0] = "cmd: private";
        await Reject<InvalidDataException>(() => Task.FromResult(SettingsFiles.Validate(workspaces, data)));
        var tool = new Tool("sample", "CustomTool", "https://example.org/", Id: id.ToString());
        AtomicFile.Write(Path.Combine(b, tools.File), JsonSerializer.Serialize(new
        {
            SchemaVersion = 1, Tools = new[] { tool, tool with { Id = Guid.NewGuid().ToString(), Path = "https://example.org/?private" } }
        }));
        Check(!files.Export(tools).ToJsonString().Contains("private"), "tool projection");

        if (!OperatingSystem.IsWindows()) return;
        string credential = SyncStore.Protect("example-test-password");
        Check(!credential.Contains("example-test-password") && SyncStore.Reveal(credential) == "example-test-password", "protected secret");
        using var api = new HttpClient(new FakeGitHub());
        var github = new GitHubSettingsStore(credential, api);
        var verified = await github.Connect("test", "sample", null, default);
        var file = SyncStore.FileName(SyncState.Default);
        var githubDoc = await github.Read(verified, file, default);
        Check(githubDoc.Sha == null, "new repository without settings");
        await github.Write(verified, file, githubDoc, default);
        await Reject<InvalidOperationException>(() => github.Connect("test", "sample", 987, default));
        using var http = new HttpClient(new FakeDav());
        var dav = new SyncEndpoint("test", "https://example.org/dav", 0, SyncStore.Dav, credential);
        await Reject<ArgumentException>(() => SyncStore.Connect(dav with { Name = "http://example.org" }, default));
        var davStore = new SyncStore(dav, SyncState.Default, http);
        var response = await davStore.Read(default);
        await Reject<IOException>(() => davStore.Write(response, default));
        await davStore.Write(response with { Sha = null }, default);
    }

    sealed class FakeGitHub : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Headers.Authorization?.Scheme == "Bearer" && request.RequestUri?.Host == "api.github.com",
                "GitHub authentication");
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/user") return new() { Content = new StringContent("""{"login":"test"}""") };
            if (path == "/repos/test/sample")
                return new() { Content = new StringContent("""{"private":true,"visibility":"private","fork":false,"id":456,"owner":{"login":"test"},"name":"sample"}""") };
            Check(path == "/repos/test/sample/contents/win-tools.settings.json", "GitHub content path");
            if (request.Method == HttpMethod.Get) return new(HttpStatusCode.NotFound);
            var payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            Check(request.Method == HttpMethod.Put && !payload.Contains("example-test-password"), "GitHub write");
            var bytes = Convert.FromBase64String((string)JsonNode.Parse(payload)!["content"]!);
            Check(SyncStore.Parse(bytes, "sha").Groups.Count == 0, "GitHub payload");
            return new(HttpStatusCode.Created) { Content = new StringContent("{}") };
        }
    }

    sealed class FakeDav : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Headers.Authorization?.Scheme == "Basic" &&
                request.RequestUri?.AbsolutePath == "/dav/win-tools.settings.json", "WebDAV request");
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage
                {
                    Headers = { ETag = new("\"rev1\"") },
                    Content = new ByteArrayContent(SyncStore.Serialize(new(null, new())))
                });
            if (request.Headers.IfNoneMatch.Any(t => t.Tag == "*")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
            Check(request.Method == HttpMethod.Put && request.Headers.IfMatch.Single().Tag == "\"rev1\"", "ETag compare");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        }
    }
}
