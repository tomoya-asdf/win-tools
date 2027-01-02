using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace WinTools;
static class NativeSmoke
{
    static bool Fail([CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        Console.Error.WriteLine($"Smoke assertion failed: NativeSmoke.{member} (line {line})");
        return false;
    }
    static bool ShortcutSmoke()
    {
        var defaults = ShortcutSettings.Defaults();
        if (!defaults.Matches(ShortcutSettings.Id.PaletteGlobal, Keys.Control | Keys.Shift | Keys.Space) ||
            !defaults.Matches(ShortcutSettings.Id.AppLauncherGlobal, Keys.Alt | Keys.W) ||
            !defaults.Matches(ShortcutSettings.Id.Refresh, Keys.F5) || defaults.Matches(ShortcutSettings.Id.Launch, Keys.None)) return Fail();
        var edited = ShortcutSettings.Create(new Dictionary<ShortcutSettings.Id, string> {
            [ShortcutSettings.Id.PaletteGlobal] = "Alt+Ctrl+Q", [ShortcutSettings.Id.Refresh] = "", [ShortcutSettings.Id.Files] = "F8" });
        if (edited.Text(ShortcutSettings.Id.PaletteGlobal) != "Ctrl+Alt+Q" || edited.Matches(ShortcutSettings.Id.Refresh, Keys.F5) ||
            !edited.Matches(ShortcutSettings.Id.Files, Keys.F8) || edited.Matches(ShortcutSettings.Id.Files, Keys.Control | Keys.D2)) return Fail();
        var serialized = edited.Serialize();
        var read = ShortcutSettings.Read(serialized);
        if (!Equals(Palette.Parse(serialized)["SchemaVersion"], 1) ||
            ShortcutSettings.Bindings.Any(b => read[b.Id] != edited[b.Id])) return Fail();
        bool RejectJson(string json)
        {
            try { ShortcutSettings.Read(json); return false; }
            catch (InvalidDataException) { return true; }
        }
        if (!RejectJson("{}") || !RejectJson("{\"SchemaVersion\":2}")) return Fail();
        bool Reject(ShortcutSettings.Id id, string key)
        {
            try { ShortcutSettings.Create(new Dictionary<ShortcutSettings.Id, string> { [id] = key }); return false; }
            catch (ArgumentException) { return true; }
        }
        if (!Reject(ShortcutSettings.Id.Launch, "Ctrl+Shift+Space") || !Reject(ShortcutSettings.Id.Files, "Ctrl+1") ||
            !Reject(ShortcutSettings.Id.Launch, "Ctrl+Alt+Delete") || !Reject(ShortcutSettings.Id.Launch, "Win+L") ||
            !Reject(ShortcutSettings.Id.Launch, "Alt+W") || !Reject(ShortcutSettings.Id.Files, "Alt+F4") ||
            !Reject(ShortcutSettings.Id.Files, "Ctrl+V") || !Reject(ShortcutSettings.Id.Files, "Ctrl+Ctrl+Q")) return Fail();
        var single = ShortcutSettings.Create(new Dictionary<ShortcutSettings.Id, string> {
            [ShortcutSettings.Id.Launch] = "A", [ShortcutSettings.Id.PaletteGlobal] = "Win+E",
            [ShortcutSettings.Id.AppLauncherGlobal] = "Alt+F4" });
        if (single[ShortcutSettings.Id.Launch] != Keys.A ||
            single[ShortcutSettings.Id.PaletteGlobal] != (ShortcutSettings.WinModifier | Keys.E) ||
            single[ShortcutSettings.Id.AppLauncherGlobal] != (Keys.Alt | Keys.F4) ||
            ShortcutSettings.Read(single.Serialize()).Text(ShortcutSettings.Id.PaletteGlobal) != "Win+E") return Fail();
        var partial = ShortcutSettings.Read("{\"SchemaVersion\":1,\"Launch\":\"Ctrl+Alt+Q\"}");
        if (partial.Text(ShortcutSettings.Id.Launch) != "Ctrl+Alt+Q" ||
            partial.Text(ShortcutSettings.Id.AppLauncherGlobal) != "Alt+W") return Fail();
        var targetId = "tool:CustomTool:7e7be1fa-6c8c-4dc5-8152-5f838579b596";
        var targetKeys = ShortcutSettings.Create(new Dictionary<ShortcutSettings.Id,string>(),
            new Dictionary<string,string> { [targetId] = "Win+F8" });
        if (ShortcutSettings.Read(targetKeys.Serialize()).TargetKeys[targetId] != (ShortcutSettings.WinModifier | Keys.F8)) return Fail();
        try
        {
            ShortcutSettings.Create(new Dictionary<ShortcutSettings.Id,string>(), new Dictionary<string,string> { [targetId] = "Alt+W" });
            return Fail();
        }
        catch (ArgumentException) { }
        if (ShortcutSettings.Parse(ShortcutSettings.Format(Keys.Alt | Keys.Oemcomma), true, ShortcutSettings.Id.Launch) != (Keys.Alt | Keys.Oemcomma) ||
            InstalledApps.GuessCategory("Visual Studio Code") != "開発" ||
            InstalledApps.GuessCategory("Microsoft Excel") != "Office・仕事") return Fail();
        return (WorkspaceStatusDrawing.MarkerColor("running") == Color.FromArgb(32, 166, 80) &&
            WorkspaceStatusDrawing.MarkerColor("stopped") == Color.FromArgb(234, 179, 8) &&
            WorkspaceStatusDrawing.MarkerColor("unknown") == Color.Gray && WorkspaceStatusDrawing.MarkerColor("") == null) || Fail();
    }
    static bool SettingsSyncSmoke(string root)
    {
        string a = Path.Combine(root, "pc-a"), b = Path.Combine(root, "pc-b");
        var groups = LauncherSchema.Groups;
        AppSettings.Save(a, AppSettings.Launcher, """{"SchemaVersion":1,"Theme":"Dark","AltLeftMove":false,"TemporaryRetentionDays":3,"Other":"private-value"}""");
        AppSettings.Save(a, AppSettings.Keys, """{"SchemaVersion":1,"Launch":"Alt+Q","Target:private-value":"F9"}""");
        AppSettings.Save(a, AppSettings.Workspace, """{"DefaultWallpaper":"private-value","Monitor":"private-value","NameSize":22}""");
        AtomicFile.Write(Path.Combine(a, "search","SearchSettings.json"), """{"schemaVersion":1,"fileRoots":["private-value"],"maxResults":500,"allowContentCache":true}""");
        var first = SettingsMerge.Compare(a, groups, null, GitHubSettingsStore.Decode(null), null);
        var payload = GitHubSettingsStore.Encode(first.Document);
        if (first.Upload.Count != groups.Length || payload.ContainsKey("sha") ||
            first.Document.Groups.ToJsonString().Contains("private-value") || first.Document.Groups.ToJsonString().Contains("allowContentCache"))
            return Fail();
        var remote = GitHubSettingsStore.Decode(new JsonObject
        {
            ["content"] = payload["content"]!.DeepClone(), ["encoding"] = "base64", ["type"] = "file", ["size"] = 123, ["sha"] = "revision"
        });
        var repo = new SyncEndpoint("test", "private-settings", 123);
        var info = JsonNode.Parse("""{"owner":{"login":"test"},"name":"private-settings","private":true,"visibility":"private","id":123,"fork":false}""")!.AsObject();
        if (GitHubSettingsStore.Verify(repo.Account, repo.Name, info, repo.Id) != repo) return Fail();
        info["private"] = false;
        try { GitHubSettingsStore.Verify(repo.Account, repo.Name, info, repo.Id); return Fail(); }
        catch (InvalidOperationException) { }
        AppSettings.Save(b, AppSettings.Launcher, """{"SchemaVersion":1,"TemporaryRetentionDays":14}""");
        var second = SettingsMerge.Compare(b, groups, null, remote, null);
        second.Local.Commit();
        var palette = Palette.Parse(AppSettings.Read(b, AppSettings.Launcher)!);
        if (!Equals(palette["Theme"], "Dark") || !Equals(palette["AltLeftMove"], false) ||
            !Equals(palette["TemporaryRetentionDays"], 14) || !Directory.Exists(Path.Combine(b,"SyncBackups"))) return Fail();
        var profile = new SyncProfile(repo, true, DateTimeOffset.Now, second.After);
        var same = SettingsMerge.Compare(b, groups, profile, remote, null);
        if (same.Upload.Count != 0 || same.Download.Count != 0) return Fail();
        palette["AltLeftMove"] = true;
        AppSettings.Save(b, AppSettings.Launcher, Palette.Serialize(palette));
        remote.Groups["appearance"]!["Theme"] = "Forest";
        var merge = SettingsMerge.Compare(b, groups.Where(g => g.Id is "mouse" or "appearance"), profile, remote, null);
        if (merge.Upload.Count != 1 || merge.Download.Count != 1 || !merge.Document.Groups.ContainsKey("keys") ||
            GitHubSettingsStore.Encode(merge.Document)["sha"]!.GetValue<string>() != "revision") return Fail();
        merge.Local.Commit();
        remote.Groups["mouse"]!["AltRightResize"] = false;
        var combined = SettingsMerge.Compare(b, groups, profile, remote, null);
        if ((bool?)combined.After["mouse"]!["AltRightResize"] != false || (bool?)combined.After["mouse"]!["AltLeftMove"] != true) return Fail();
        remote.Groups["appearance"]!["Theme"] = "Sand";
        try { SettingsMerge.Compare(b, groups, profile, remote, null); return Fail(); }
        catch (InvalidOperationException) { }
        var resolve = SettingsMerge.Compare(b, groups, profile, remote, (_, _, _) => false);
        AppSettings.Save(b, AppSettings.Launcher, """{"SchemaVersion":1}""");
        try { resolve.Local.Commit(); return Fail(); }
        catch (IOException) { }
        remote.Groups["mouse"]!["Untrusted"] = "ignored";
        try { SettingsMerge.Compare(b, groups, profile, remote, (_, _, _) => false); return Fail(); }
        catch (InvalidDataException) { }
        return true;
    }

    sealed class DragTestWindow : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    static bool MouseSmoke()
    {
        using var move = new WindowDrag(true, false, false);
        using var resize = new WindowDrag(false, true, false);
        using var close = new WindowDrag(false, false, true);
        if (!move.Accepts(0x201, 1) || move.Accepts(0x204, 0) || move.Accepts(0x207, 0) ||
            !resize.Accepts(0x204, 1) || resize.Accepts(0x201, 0) || resize.Accepts(0x204, 3) ||
            !close.Accepts(0x207, 0) || close.Accepts(0x207, 1) || close.Accepts(0x201, 0)) return Fail();
        var r = new Rectangle(-800, 100, 600, 400);
        if (WindowDrag.Command(WindowDrag.Axes(r, new(-790, 300))) != 0xF001 ||
            WindowDrag.Command(WindowDrag.Axes(r, new(-500, 110))) != 0xF003 ||
            WindowDrag.Command(WindowDrag.Axes(r, new(-780, 120))) != 0xF004 ||
            WindowDrag.Command(WindowDrag.Axes(r, new(-210, 110))) != 0xF005 ||
            WindowDrag.Command(WindowDrag.Axes(r, new(-210, 480))) != 0xF008 ||
            WindowDrag.Packed(new(-1, -2)) != -65537) return Fail();

        // Complete a quick drag before the first timer tick. No desktop input is sent.
        using var target = new DragTestWindow { ShowInTaskbar = false, Opacity = 0, FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 100, 300, 200) };
        target.Show();
        var before = target.Bounds;
        var start = new Point(before.Left + 50, before.Top + 50);
        var data = System.Runtime.InteropServices.Marshal.AllocHGlobal(32);
        try
        {
            bool Release(int dx, int dy)
            {
                System.Runtime.InteropServices.Marshal.WriteInt32(data, 0, start.X + dx);
                System.Runtime.InteropServices.Marshal.WriteInt32(data, 4, start.Y + dy);
                System.Runtime.InteropServices.Marshal.WriteInt32(data, 12, 1);
                return move.Handle(0x202, data, false);
            }
            move.BeginMove(target.Handle, before.Location, start);
            if (!Release(1, 2) || target.Bounds != before) return Fail();
            move.BeginMove(target.Handle, before.Location, start);
            if (!move.Stop() || !Release(30, 40) || target.Bounds != before) return Fail();
            move.BeginMove(target.Handle, before.Location, start);
            if (!Release(-15, 20) || target.Bounds != new Rectangle(before.X - 15, before.Y + 20, before.Width, before.Height)) return Fail();
            move.Stop();
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(data); }
        return true;
    }

    static async Task<bool> ZebarSmoke(string helper, string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        var command = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int changes = 0;
        using var session = new ZebarSession(line => command.TrySetResult(line), () =>
        {
            if (++changes == 2) closed.TrySetResult();
        });
        // Leave the real taskbar, Zebar and the user's widget packs untouched.
        var endpoint = await session.Connect(helper, "Keep", directory);
        using var client = new System.Net.WebSockets.ClientWebSocket();
        client.Options.Proxy = null;
        client.Options.SetRequestHeader("Origin", "http://127.0.0.1:6124");
        await client.ConnectAsync(endpoint, token);
        Task Send(string message) => client.SendAsync(new ArraySegment<byte>(System.Text.Encoding.UTF8.GetBytes(message)),
            System.Net.WebSockets.WebSocketMessageType.Text, true, token);
        const string state = """[{"label":"主窓右"}]""";
        const string action = """{"action":"apps"}""";
        session.Publish(state);
        await Send("ready");
        await Send(action);
        if (await command.Task.WaitAsync(token) != action || !session.Active) return false;
        var buffer = new byte[256];
        string received;
        do
        {
            var result = await client.ReceiveAsync(buffer.AsMemory(), token);
            received = System.Text.Encoding.UTF8.GetString(buffer, 0, result.Count);
        } while (received == "[]");
        await client.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", token);
        await closed.Task.WaitAsync(token);
        if (session.Active || !session.Running || received != state) return false;
        // Re-opening a widget after resume reuses the live bridge and its last snapshot.
        using var resumed = new System.Net.WebSockets.ClientWebSocket();
        resumed.Options.Proxy = null;
        resumed.Options.SetRequestHeader("Origin", "http://127.0.0.1:6124");
        await resumed.ConnectAsync(endpoint, token);
        await resumed.SendAsync("ready"u8.ToArray().AsMemory(), System.Net.WebSockets.WebSocketMessageType.Text, true, token);
        var replay = await resumed.ReceiveAsync(buffer.AsMemory(), token);
        if (System.Text.Encoding.UTF8.GetString(buffer, 0, replay.Count) != state) return false;
        await resumed.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", token);
        session.Close(waitForRestore: true);
        return !session.Active && !session.Running;
    }

    static bool GlazeActionsSmoke()
    {
        var defaults = ShortcutSettings.Defaults();
        var profile = GlazeShortcuts.Prepare(File.ReadAllText(Path.Combine(Program.SupportDir, GlazeIntegration.ConfigName)), defaults);
        var bindings = profile.Bindings;
        var keys = bindings.Where(r => r.Mode == "").SelectMany(r => r.Keys).Select(GlazeShortcuts.TryParse).Where(k => k != Keys.None).ToArray();
        var actions = GlazeShortcuts.Map(bindings, false, false);
        if (keys.Distinct().Count() != keys.Length || actions.Count != 31 ||
            actions[Keys.Alt | Keys.R].Single() != "wt-run" ||
            actions[Keys.Alt | Keys.O].Single() != "wt-monitor-next" ||
            actions[GlazeShortcuts.SharedPalette].Single() != "wt-layout-prev" ||
            actions[Keys.Alt | Keys.Control | Keys.Enter].Single() != "wt-swap-master") return Fail();
        var custom = GlazeShortcuts.Prepare("""
            keybindings:
              - commands: ['move --workspace-in-direction right']
                bindings: ['alt+o']
              - commands: ['close']
                bindings: ['alt+shift+h']
            """, defaults);
        if (custom.Bindings[0].Keys.Single() != "alt+ctrl+o" ||
            custom.Bindings.Single(b => b.Commands[0] == "wt-swap-next").Keys.Length != 0) return Fail();
        custom.SetKeys(Array.FindIndex(custom.Bindings, b => b.Commands[0] == "wt-monitor-next"), []);
        if (GlazeShortcuts.Prepare(custom.Save(), defaults).Bindings.Single(b => b.Commands[0] == "wt-monitor-next").Keys.Length != 0 ||
            GlazeProfile.Render(custom.Save(), new(), null).Contains("win_tools:")) return Fail();
        GlazeContainer Screen(string name, int x, int y, int width = 1920, int height = 1080, int dpi = 96) =>
            new() { Type = "monitor", DevicePath = name, X = x, Y = y, Width = width, Height = height, Dpi = dpi,
                Children = [new() { Name = name, Type = "workspace", IsDisplayed = true }] };
        if (GlazeIntegration.MissingBarHeight(new() { Y = -2160, Dpi = 144, WorkingRect = new(-2124) }) != 0 ||
            GlazeIntegration.MissingBarHeight(new() { Dpi = 192, WorkingRect = new(0) }) != 24 ||
            GlazeIntegration.MissingBarHeight(new() { Dpi = 192, WorkingRect = new(36) }) != 6) return Fail();
        var a = Screen("a", 0, 0);
        var b = Screen("b", -2560, -600, 2560, 1440, 144);
        var c = Screen("c", 800, -1080);
        var d = Screen("d", 1920, 250);
        var e = Screen("e", -300, 1080);
        foreach (var state in new[] { new GlazeWindowState("tiling"), new("floating", true), new("fullscreen"), new("fullscreen", false, true) })
            if (!GlazeIntegration.CanMove(new() { State = state })) return Fail();
        if (GlazeIntegration.CanMove(new() { State = new("minimized") }) ||
            GlazeIntegration.CanMove(new() { State = new("tiling"), ActiveDrag = System.Text.Json.JsonSerializer.SerializeToElement(new { }) }) ||
            !DesktopCompatibility.IsMutation("pin")) return Fail();
        var single = new GlazeSnapshot([a]);
        var screens = new GlazeSnapshot([e, a, c, b, d]);
        var first = single.Displayed.Single();
        GlazeWorkspace? Go(string direction) => GlazeIntegration.Destination(screens, first, direction);
        if (GlazeIntegration.Destination(single, first, "next") != null || Go("left")?.Monitor != b ||
            Go("up")?.Monitor != c || Go("right")?.Monitor != d || Go("down")?.Monitor != e ||
            Go("next")?.Monitor != b || Go("prev")?.Monitor != e ||
            GlazeIntegration.Destination(screens, Go("prev")!, "next")?.Monitor != a ||
            GlazeIntegration.Destination(new([a,c]), first, "left") != null) return Fail();

        string[] order = ["1","2","3","4","5","6","7"];
        var tile = new GlazeTiling.Settings(2, 2, .65);
        if (tile.Change("reset") != new GlazeTiling.Settings(2, 2, .5) ||
            tile.Change("masters-less").Change("masters-less").Masters != 1) return Fail();
        for (int i = 0; i < 70; i++) GlazeTiling.Swap(order, "1", "swap-next");
        if (order[0] != "1" || !GlazeTiling.Swap(order, "1", "swap-prev") || order[^1] != "1" ||
            !GlazeTiling.Swap(order, "1", "swap-master") || order[0] != "1") return Fail();
        foreach (string style in new[] { "left", "right", "up", "down" })
        {
            var target = GlazeTiling.Layout(order, style, tile);
            if (!target.Groups[target.Main].SequenceEqual(order[..2]) ||
                !target.Groups.Select(g => g.Length).Order().SequenceEqual([2, 2, 3]) ||
                (target.Axis == "horizontal") != (style is "left" or "right")) return Fail();
        }
        return true;
    }

    static bool GlazeSmoke()
    {
        GlazeProfile.Binding[] bindings = [
            new("", ["focus --workspace 3"], ["win+e"]),
            new("", ["focus --direction left"], ["alt+h"]),
            new("resize", ["resize --height +5%"], ["j"]),
            new("", ["wm-toggle-pause"], ["alt+p"])
        ];
        var mapped = GlazeShortcuts.Map(bindings, true, false);
        if (mapped.Count != 1 || mapped[ShortcutSettings.WinModifier | Keys.E][0] != "focus --workspace 3" ||
            GlazeShortcuts.Map(bindings, false, false).Count != 0 || GlazeShortcuts.Map(bindings, false, true).Count != 2 ||
            GlazeShortcuts.Parse("alt+shift+/") != GlazeShortcuts.Help ||
            GlazeShortcuts.TryParse("win+l") != Keys.None) return Fail();
        foreach (var text in new[] { "win+e", "alt+shift+oem_question", "ctrl+page_up", "shift+1", "alt+enter", "win+numpad1" })
            if (GlazeShortcuts.Format(GlazeShortcuts.Parse(text)) != text) return Fail();
        GlazeContainer Tile(string id) => new() { Id = id, Type = "window", State = new("tiling") };
        GlazeContainer Root(string axis, params GlazeContainer[] nodes) => new()
            { Id = "root", Type = "workspace", TilingDirection = axis, Children = nodes };
        var a = Tile("a"); var b = Tile("b"); var c = Tile("c");
        var stack = new GlazeContainer { Type = "split", TilingDirection = "vertical", Children = [b, c] };
        var tile = new GlazeTiling.Settings();
        var left = GlazeTiling.Layout(["a", "b", "c"], "left", tile);
        if (GlazeTiling.Plan(Root("horizontal", a, b, c), left) != new GlazeTiling.Step("b", "toggle-tiling-direction") ||
            GlazeTiling.Plan(Root("vertical", a, b, c), left) != new GlazeTiling.Step("root", "set-tiling-direction horizontal") ||
            GlazeTiling.Plan(Root("horizontal", a, stack), left) != null ||
            GlazeTiling.Plan(Root("horizontal", stack, a), GlazeTiling.Layout(["a","b","c"], "right", tile)) != null ||
            GlazeTiling.Next("horizontal", 1) != "left" || GlazeTiling.Next("left", -1) != "floating") return Fail();
        var live = Root("horizontal", a, stack);
        var matching = Root("horizontal", new() { Id = "a", Type = "window", State = new("tiling"), TilingSize = .5001 }, stack);
        var revealed = new GlazeContainer { IsDisplayed = true, Type = "workspace", TilingDirection = "horizontal",
            Children = [new() { Id = "a", Type = "window", State = new("tiling"), TilingSize = .6 }, stack] };
        if (GlazeTiling.NeedsRatio(live, left, live, []) ||
            !GlazeTiling.NeedsRatio(revealed, left, matching, []) ||
            GlazeTiling.NeedsRatio(matching, left, null, ["a"]) ||
            !GlazeTiling.NeedsRatio(live, left, Root("horizontal", a), ["b", "c"])) return Fail();
        if (!GlazeIntegration.NeedsFrameUpdate(0xC80000, true) || !GlazeIntegration.NeedsFrameUpdate(0x880000, false) ||
            GlazeIntegration.NeedsFrameUpdate(0xC80000, false) || GlazeIntegration.NeedsFrameUpdate(0x880000, true) ||
            GlazeIntegration.NeedsFrameUpdate(0, false)) return Fail();
        return true;
    }
    internal static bool Run(List<Tool> tools)
    {
        if (!ShortcutSmoke() || !GlazeSmoke() || !GlazeActionsSmoke()) return Fail();
        if (GlazeIntegration.BarLabel("right") != "主窓右" || GlazeIntegration.BarLabel("horizontal") != "水平タイル" ||
            GlazeTiling.Styles.Keys.Select(GlazeIntegration.BarLabel).Distinct().Count() != 7) return Fail();
        var savedWindow = new GlazeLayouts.SavedWindow("previous", "editor", "Editor", "notes", 0, 0, 800, 600, "tiling", false, false);
        var savedLayout = new GlazeLayouts.SavedLayout("desktop", "monitor", "desktop", "horizontal", 1920, 1080, DateTimeOffset.Now, [savedWindow]);
        var restoreMonitor = new GlazeContainer { Width = 1920, Height = 1080 };
        var resized = new GlazeContainer { State = new("tiling"), Width = 960, Height = 1080 };
        var same = new GlazeContainer { State = new("tiling"), Width = 800, Height = 600 };
        if (GlazeLayouts.RestoreCommands(savedLayout, restoreMonitor, savedWindow with { Width = 1920 }, resized, false, automatic: true).Any() ||
            GlazeLayouts.RestoreCommands(savedLayout, restoreMonitor, savedWindow, resized, true).Any() ||
            GlazeLayouts.RestoreCommands(savedLayout, restoreMonitor, savedWindow, same, false).Any() ||
            GlazeLayouts.RestoreCommands(savedLayout, restoreMonitor, savedWindow, resized, false).Single() != "size --width 800px --height 600px" ||
            GlazeLayouts.RestoreCommands(savedLayout, restoreMonitor, savedWindow, new() { State = new("floating") }, true).Single() != "set-tiling") return Fail();
        var reopened = new GlazeContainer { Id = "new", ProcessName = "editor", ClassName = "Editor", Title = "notes" };
        var ambiguous = new GlazeContainer { Id = "other", ProcessName = "editor", ClassName = "Editor", Title = "notes" };
        if (GlazeLayouts.Match(savedLayout, [reopened]).Single().Window != reopened ||
            GlazeLayouts.Match(savedLayout, [reopened, ambiguous]).Count != 0) return Fail();
        if (Environment.GetEnvironmentVariable("WINTOOLS_TEST_GLAZE_IPC") == "1")
        {
            var snapshot = Task.Run(async () =>
            {
                using var client = await GlazeClient.Connect();
                _ = await client.Paused();
                _ = await client.InBindingMode();
                return await client.Snapshot();
            }).GetAwaiter().GetResult();
            if (snapshot.Monitors.Length == 0 || snapshot.Workspaces.Any(w => !Guid.TryParse(w.Container.Id, out _))) return Fail();
            Console.Error.WriteLine($"GlazeWM read-only IPC passed ({snapshot.Monitors.Length} monitor(s)).");
        }
        Console.Error.WriteLine("Testing launcher windows and mouse settings.");
        using (var owner = new Launcher())
        using (var catalog = new LaunchEntries(owner))
        using (var appLauncher = new AppLauncher(owner, catalog))
        using (var palette = new CommandPalette(owner, catalog))
        {
            _ = appLauncher.Handle;
            appLauncher.Warm();
            _ = palette.Handle;
            Console.Error.WriteLine("Testing launcher menus and calendar.");
            var columns = appLauncher.Controls.OfType<ListBox>().ToArray();
            var categories = columns.Single(list => list.Items.Count > 0);
            var apps = columns.Single(list => list != categories);
            appLauncher.Opacity = 0;
            appLauncher.Show();
            if (apps.Visible || categories.Items.Count != catalog.Local.Select(e => e.Category).Distinct(StringComparer.CurrentCultureIgnoreCase).Count()) return Fail();
            appLauncher.OpenCategory();
            if (!apps.Visible || apps.Items.Count == 0 || apps.Width < 1 ||
                apps.Items.Cast<LaunchEntry>().Any(entry => entry.Category != (string?)categories.SelectedItem)) return Fail();
            appLauncher.Collapse();
            if (apps.Visible) return Fail();
            appLauncher.Hide();
            using (var integration = new GlazeIntegration(owner))
            {
                for (int i = 0; i < 2; i++) { integration.Calendar(); integration.Calendar(); }
                if (Application.OpenForms.Cast<Form>().Any(f => f.Controls.OfType<MonthCalendar>().Any())) return Fail();
            }
            if (!SearchPanel.Smoke(owner)) return Fail();
            owner.PaletteChanged += next => { appLauncher.ApplyPalette(next); palette.ApplyPalette(next); };
            owner.ReloadPalette();
            if (owner.Settings != palette.Settings || appLauncher.Settings != owner.Settings) return Fail();
            if (!MouseSmoke() || new Form[] { appLauncher, palette }.Any(f => f.TopMost != owner.TopMost ||
                f.ShowInTaskbar != owner.ShowInTaskbar || f.Opacity != owner.Opacity)) return Fail();
            Console.Error.WriteLine("Testing GlazeWM-Helper navigation.");
            using var help = new GlazeHelp(owner, [], "left");
            _ = help.Handle;
            var helpList = help.Controls[0].Controls.OfType<ListView>().Single();
            _ = helpList.Handle;
            if (help.ShowInTaskbar || help.FormBorderStyle != FormBorderStyle.None ||
                !help.Navigate(Keys.J) || help.Index != 1 || !help.Navigate(Keys.K) || help.Index != 0 ||
                !help.Navigate(Keys.Control | Keys.F) || help.Index == 0 ||
                !help.Navigate(Keys.Shift | Keys.G) || help.Index != helpList.Items.Count - 1 ||
                !help.Navigate(Keys.G) || !help.Navigate(Keys.G) || help.Index != 0) return Fail();
            var search = help.Controls[0].Controls.OfType<TextBox>().Single();
            int total = helpList.Items.Count;
            search.Text = "no matching command";
            if (helpList.Items.Count != 0 || !help.Navigate(Keys.Control | Keys.B)) return Fail();
            search.Clear();
            if (helpList.Items.Count != total) return Fail();
            // Exercise scrollbar changes while the native list columns are being destroyed.
            help.Size = new Size(1024, 682);
            help.PerformLayout();
            help.Dispose();
            if (catalog.Local.Count == 0 || catalog.Local.Any(entry => entry.Id.StartsWith("app:"))) return Fail();
            Console.Error.WriteLine("Testing palette placement.");
            using var largeFont = new Font(palette.Font.FontFamily, 18);
            palette.Font = largeFont;
            var paletteLayout = palette.Controls.OfType<TableLayoutPanel>().Single();
            var hint = paletteLayout.Controls.OfType<Label>().Single();
            foreach (var area in new[] { new Rectangle(-480, -800, 480, 800), new Rectangle(0, 0, 1920, 1080) })
            {
                palette.PlaceCentered(area);
                palette.PerformLayout();
                paletteLayout.PerformLayout();
                if (!area.Contains(palette.Bounds) || palette.Left != area.Left + (area.Width - palette.Width) / 2 ||
                    palette.Top != area.Top + (area.Height - palette.Height) / 2 ||
                    paletteLayout.Controls.Cast<Control>().Any(c => c.Right > paletteLayout.ClientSize.Width - paletteLayout.Padding.Right) ||
                    hint.Height < hint.GetPreferredSize(new Size(hint.Width, 0)).Height)
                {
                    Console.Error.WriteLine($"Palette area={area} bounds={palette.Bounds} hint={hint.Bounds}");
                    return Fail();
                }
            }
        }
        Console.Error.WriteLine("Testing catalog and desktop compatibility.");
        if (ToolIcons.Default(new("OCR", "Ocr", "Ocr")) != "image" || ToolIcons.TargetDefault("cmd: dir") != "terminal") return Fail();
        var oldTool = System.Text.Json.JsonSerializer.Deserialize<Tool>("{\"Name\":\"Legacy\",\"Kind\":\"CustomTool\",\"Path\":\"https://example.invalid/\"}");
        if (oldTool is not { IconId: null } || System.Text.Json.JsonSerializer.Deserialize<Tool>(
            System.Text.Json.JsonSerializer.Serialize(oldTool with { IconId = "star" })) is not { IconId: "star" }) return Fail();
        // Test the minimum OS requirement and isolated IPC without invoking private Explorer COM.
        foreach (int build in new[] { 10240, 14393, 15063, 17134, 19046, 21999, 22620, 22622, 22631, 26099, 26101, 26300, 27000 })
            if (VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, build))) return Fail();
        foreach (int build in new[] { 17763, 18362, 19041, 19045, 22000, 22621 })
            if (!VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, build))) return Fail();
        foreach (int build in new[] { 26100, 26200 })
            if (!VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, build, 1234))) return Fail();
        if (VirtualDesktopControl.IsSupportedVersion(new Version(11, 0, 26100))) return Fail();
        if (!VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, 22631, 3085))) return Fail();
        if (VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, 22631, 3084))) return Fail();
        if (DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 17763), 0)) return Fail();
        if (DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 22621), 9999)) return Fail();
        if (!DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 22631), 3084)) return Fail();
        if (DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 22631), 3085)) return Fail();
        if (!DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 22631), -1)) return Fail();
        if (DesktopCompatibility.BelowWorkspaceMinimum(new Version(10, 0, 26100), 0)) return Fail();
        var win10 = DesktopCompatibility.Select(new Version(10, 0, 19045), 0);
        var win10Old = DesktopCompatibility.Select(new Version(10, 0, 18362), 0);
        if (!win10.Windows10Abi || !win10.Writable || !win10.SupportsDesktopNames || win10.SupportsReorder ||
            win10Old.SupportsDesktopNames || !DesktopCompatibility.Select(new Version(10, 0, 22000), 0).Writable ||
            DesktopCompatibility.Select(new Version(10, 0, 22000), 0).LegacySlots ||
            !DesktopCompatibility.Select(new Version(10, 0, 22621), 0).Writable ||
            DesktopCompatibility.Select(new Version(10, 0, 22621), 0).LegacySlots) return Fail();
        if (DesktopCompatibility.Select(new Version(10, 0, 26200), 1000).Writable) return Fail();
        if (!VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, 26300, 9974))) return Fail();
        if (VirtualDesktopControl.IsSupportedVersion(new Version(10, 0, 26300, 9549))) return Fail();
        var p26 = DesktopCompatibility.Select(new Version(10, 0, 26300), 9974);
        if (!p26.Readable || p26.Writable || p26.LegacySlots || !DesktopCompatibility.AllowsExperimentalWrites(p26)) return Fail();
        if (DesktopCompatibility.AllowsExperimentalWrites(DesktopCompatibility.Select(new Version(10, 0, 27000), 0))) return Fail();
        var unknownVersion = new Version(10, 0, 27000);
        if (!DesktopCompatibility.CanTryUnknown(unknownVersion, 1234) || DesktopCompatibility.CanTryUnknown(new Version(10, 0, 22000), 0)) return Fail();
        if (DesktopCompatibility.CanTryUnknown(new Version(10, 0, 26300), 9974) || !DesktopCompatibility.CanTryUnknown(new Version(10, 0, 26300), 9549)) return Fail();
        var unknown = DesktopCompatibility.Select(unknownVersion, 1234);
        if (DesktopCompatibility.WithTrial(unknown, false).Readable || DesktopCompatibility.WithTrial(unknown, true) is not { Readable: true, Writable: false, LegacySlots: false }) return Fail();
        var catalogItem = WorkspaceStore.Catalog([new WorkspaceStore.Workspace(Guid.NewGuid(), "Saved workspace", ["https://example.invalid/"])]).Single();
        if (catalogItem.Kind != "Workspace" || catalogItem.Name != "Saved workspace") return Fail();
        var wid = Guid.NewGuid(); var desktop = Guid.NewGuid(); var map = new Dictionary<Guid, WorkspaceStore.DesktopBinding>();
        if (WorkspaceRunState.Get(wid, map, null) != WorkspaceRunState.State.Stopped) return Fail();
        map[wid] = new(desktop, Guid.Empty);
        if (WorkspaceRunState.Get(wid, map, null) != WorkspaceRunState.State.Unknown ||
            WorkspaceRunState.Get(wid, map, new HashSet<Guid> { desktop }) != WorkspaceRunState.State.Running ||
            WorkspaceRunState.Get(wid, map, new HashSet<Guid>()) != WorkspaceRunState.State.Stopped) return Fail();
        map[Guid.NewGuid()] = new(desktop, Guid.Empty);
        if (WorkspaceRunState.Get(wid, map, new HashSet<Guid> { desktop }) != WorkspaceRunState.State.Unknown) return Fail();
        map[wid] = new(Guid.Empty, Guid.Empty);
        if (WorkspaceRunState.Get(wid, map, new HashSet<Guid> { desktop }) != WorkspaceRunState.State.Unknown) return Fail();
        if (!DesktopVerification.Smoke() || !VirtualDesktopControl.Smoke()) return Fail();
        var oldPlacement = System.Text.Json.JsonSerializer.Deserialize<WorkspaceStore.Placement>("{\"Monitor\":\"DISPLAY1\",\"X\":0,\"Y\":0,\"Width\":800,\"Height\":600,\"Maximized\":true}");
        if (oldPlacement is not { Maximized: true, Minimized: false }) return Fail();
        var oldAppearance = System.Text.Json.JsonSerializer.Deserialize<WorkspaceAppearance>("{\"Corner\":\"TR\",\"Width\":600,\"Height\":460}");
        if (oldAppearance is not { SaveLayoutOnExit: false, Corner: "TR", Monitor: "Cursor" }) return Fail();
        if(oldAppearance.Style(false,88)!=oldAppearance.Style(true,88))return Fail();
        var compactStyle=new WorkspaceDisplayStyle("Yu Gothic UI",14,Color.Red.ToArgb(),Color.Blue.ToArgb(),66);
        var appearanceRoundTrip=System.Text.Json.JsonSerializer.Deserialize<WorkspaceAppearance>(System.Text.Json.JsonSerializer.Serialize(oldAppearance with {CompactStyle=compactStyle}));
        if(appearanceRoundTrip?.Style(true,88)!=compactStyle||appearanceRoundTrip.Style(false,88).Opacity!=88)return Fail();
        var secondary = new Rectangle(-1920,0,1920,1080);
        var restored = WorkspaceDesktop.RestoreBounds(oldPlacement with { X=1900,Y=1200,Width=800,Height=600 },secondary,new Rectangle(-1920,0,1920,1040));
        if(restored != new Rectangle(-800,440,800,600))return Fail();
        var savedAppearance = new WorkspaceAppearance(SaveLayoutOnExit: true);
        if (System.Text.Json.JsonSerializer.Deserialize<WorkspaceAppearance>(System.Text.Json.JsonSerializer.Serialize(savedAppearance)) is not { SaveLayoutOnExit: true }) return Fail();
        var originalLayout = new Dictionary<string, WorkspaceStore.Placement> { ["a"] = oldPlacement, ["b"] = oldPlacement };
        const string memo = "確認事項\r\n次回の作業";
        var layoutWorkspace = new WorkspaceStore.Workspace(wid, "Layout test", ["a", "b"], originalLayout, memo);
        var movedPlacement = oldPlacement with { X = 42, Minimized = true };
        var mergedLayout = WorkspaceStore.MergeLayout(layoutWorkspace, new Dictionary<string, WorkspaceStore.Placement> { ["a"] = movedPlacement, ["unregistered"] = movedPlacement }).Layout!;
        if (mergedLayout.Count != 2 || mergedLayout["a"] != movedPlacement || mergedLayout["b"] != oldPlacement || originalLayout["a"] != oldPlacement) return Fail();
        const string command = "cmd: echo \"hello world\" & echo done";
        var editedTargets = WorkspaceTargets.Parse(["https://example.invalid/", command, "", command]);
        if (!editedTargets.SequenceEqual(new[] { "https://example.invalid/", command }) ||
            WorkspaceTargets.IsValid("cmd: ") || WorkspaceTargets.IsValid("cmd: echo a\necho b") ||
            WorkspaceTargets.IsValid("relative.exe") || !WorkspaceTargets.IsValid(@"C:\Windows\notepad.exe")) return Fail();
        var startInfo = WorkspaceTargets.CommandStartInfo(command);
        if (startInfo.UseShellExecute || Path.GetFileName(startInfo.FileName) != "cmd.exe" ||
            startInfo.Arguments != "/d /s /c \"echo \"hello world\" & echo done\"") return Fail();
        var withIcons = layoutWorkspace with { TargetIcons = new() { ["a"] = "file", ["b"] = "folder" } };
        var editedWorkspace = WorkspaceStore.WithTargets(withIcons, ["b", command]);
        if (editedWorkspace.TargetIcons is not { Count: 1 } || editedWorkspace.TargetIcons["b"] != "folder" ||
            withIcons.TargetIcons!.Count != 2 || !WorkspaceTargets.SameIcons(editedWorkspace.TargetIcons,
                System.Text.Json.JsonSerializer.Deserialize<WorkspaceStore.Workspace>(System.Text.Json.JsonSerializer.Serialize(editedWorkspace))?.TargetIcons)) return Fail();
        if (editedWorkspace.Id != wid || editedWorkspace.Layout is not { Count: 1 } ||
            editedWorkspace.Layout["b"] != oldPlacement || originalLayout.Count != 2 ||
            WorkspaceStore.Catalog([editedWorkspace]).Single().Keywords!.Contains(command, StringComparison.Ordinal)) return Fail();
        var commandRoundTrip = System.Text.Json.JsonSerializer.Deserialize<WorkspaceStore.Workspace>(System.Text.Json.JsonSerializer.Serialize(editedWorkspace));
        if (commandRoundTrip == null || commandRoundTrip.Memo != memo || !commandRoundTrip.Targets.SequenceEqual(editedWorkspace.Targets) ||
            WorkspaceStore.MergeLayout(layoutWorkspace, new Dictionary<string, WorkspaceStore.Placement>()).Memo != memo ||
            WorkspaceStore.Catalog([commandRoundTrip]).Single().Keywords!.Contains(memo, StringComparison.Ordinal)) return Fail();
        if (!WorkspaceTargets.IsValid(@"instance:2|C:\Windows\notepad.exe") || WorkspaceTargets.LaunchValue(@"instance:2|C:\Windows\notepad.exe") != @"C:\Windows\notepad.exe") return Fail();
        string[] kinds=["FolderCompare","WorkLogs","FolderLogs","TemporaryManager","FileMonitor","FileInventory","SheetInventory","Ocr","CaptureWorkspace","SplitExplorer",..ToolTabs.DefaultKinds];
        if(!kinds.All(k=>tools.Any(t=>t.Kind==k)))return Fail();
        if(tools.Any(t=>t.Kind is "TemporaryCopy" or "TemporaryClear"))return Fail();
        if(tools.Any(t=>t.Kind is "TemporaryWatch"))return Fail();
        if(!ToolTabs.Normalize(["Settings","CustomTool","SplitExplorer","Settings","Workspace","CustomToolManager"]).SequenceEqual(["Settings","SplitExplorer"]))return Fail();
        var theme=new ThemeEntry("Custom:test","Test",ThemeSelection.Presets[3].Colors);
        var themeSelection=new ThemeSelection(theme.Id,[theme]);
        var restoredTheme=ThemeSelection.Read(theme.Id,themeSelection.SerializeCustom());
        if(restoredTheme.Resolve(false)!=theme.Colors||restoredTheme.Name!="Test"||ThemeSelection.Read("missing","[]").Selected!="System")return Fail();
        if(!ThemeColors.TryRgb("#aBcDEF",out var rgb) || rgb.ToArgb()!=unchecked((int)0xFFABCDEF) ||
            ThemeColors.TryRgb("12345",out _) || ThemeColors.TryRgb("#GG0000",out _))return Fail();
        foreach (var id in new[] { "Graphite","Lagoon","Pine","Iris","Ember" })
        {
            var colors = ThemeSelection.Read(id,"[]").Resolve(false);
            var automatic = ThemeSelection.Read("System:" + id,"[]");
            if (!colors.Dark || !colors.Valid || colors.TextContrast < 4.5 ||
                automatic.Resolve(false) != ThemeSelection.Default.Resolve(false) || automatic.Resolve(true) != colors) return Fail();
            var custom = new ThemeSelection("System:Custom:test",[theme with { Colors=colors }]);
            if(ThemeSelection.Read(custom.Selected,custom.SerializeCustom()).Resolve(true)!=colors)return Fail();
            using var panel = new Panel();
            var field = new TextBox();
            var action = NativeUi.Button("検索");
            panel.Controls.AddRange([field,action]);
            NativeUi.Apply(panel,colors);
            if(panel.BackColor.ToArgb()!=colors.Background || field.BackColor.ToArgb()!=colors.Surface ||
                action.BackColor.ToArgb()!=colors.Primary || action.ForeColor!=ThemeColors.Foreground(action.BackColor))return Fail();
        }
        if (ThemeSelection.Read("System:Light","[]").Selected!="System" ||
            ThemeSelection.Read("System:Custom:missing","[]").Selected!="System")return Fail();
        string query="資料 & report";
        string searchFolder=@"C:\Shared Files\資料";
        string searchPath=ShellExplorerView.SearchPath(searchFolder,query);
        if(ShellExplorerView.SearchArgument(searchPath,"scope")!=searchFolder||ShellExplorerView.SearchArgument(searchPath,"query")!=query)return Fail();
        var layout=ExplorerLayout.Default() with {Columns=3,Panes=Enumerable.Range(0,6).Select(i=>ExplorerLayout.NewPane($@"C:\{i}") with {Name=$"作業 {i}"}).ToArray(),Active=5};
        var layoutRead=System.Text.Json.JsonSerializer.Deserialize<ExplorerLayout>(System.Text.Json.JsonSerializer.Serialize(layout))?.Normalize();
        if(layoutRead==null||layoutRead.Panes.Length!=6||layoutRead.Columns!=3||layoutRead.Active!=5||layoutRead.Panes[5].Tabs[0].Path!=@"C:\5")return Fail();
        var parsed=Palette.Parse("""{"SchemaVersion":1,"Theme":"Dark","ShowInTaskbar":true,"WindowWidth":900}""");
        if(!Equals(parsed["Theme"],"Dark")||!Equals(parsed["ShowInTaskbar"],true)||!Equals(parsed["WindowWidth"],900))return Fail();
        var sample = System.Text.Encoding.Unicode.GetBytes("WinTools smoke test 定型文");
        var encrypted = UserDataProtection.Transform(sample, true);
        if (sample.SequenceEqual(encrypted) || !sample.SequenceEqual(UserDataProtection.Transform(encrypted, false))) return Fail();
        using var list = new ListView { View = View.Details };
        list.Columns.Add("Duration");
        var sorter = new TableSort(list, (row, _) => (IComparable?)TableSort.Number(row.Text));
        var two = new ListViewItem("2"); var ten = new ListViewItem("10");
        sorter.Set(0, false);
        if(sorter.Compare(two, ten) >= 0)return Fail();
        sorter.Toggle(0);
        if(sorter.Compare(two, ten) <= 0)return Fail();
        if(!(TableSort.Timestamp("2026-12-09T10:00:00+09:00") < TableSort.Timestamp("2026-12-09T02:00:00+00:00")))return Fail();
        var root=Path.Combine(Path.GetTempPath(),"WinToolsNativeSmoke-"+Guid.NewGuid().ToString("N"));
        Exception? failure=null;
        try{
            var pack = Path.Combine(root, "test-zebar");
            ZebarSession.Install(pack, 45567, "test-key");
            ZebarSession.Install(pack, 56789, "new-key");
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(pack, "zpack.json")))!;
            var bar = manifest["widgets"]![0]!;
            var preset = bar["presets"]![0]!;
            if ((string?)manifest["widgets"]![1]!["name"] != "tray" ||
                !File.Exists(Path.Combine(pack, "tray.js")) || !File.Exists(Path.Combine(pack, "tray.html"))) return Fail();
            if ((string?)manifest["name"] != ZebarSession.Pack || (string?)bar["name"] != "bar" ||
                (string?)preset["height"] != $"{ZebarSession.Height}px" || (bool?)preset["dockToEdge"]!["enabled"] != true ||
                (string?)preset["monitorSelection"]!["type"] != "all" ||
                !File.ReadAllText(Path.Combine(pack, "index.html")).Contains("ws://127.0.0.1:56789/new-key")) return Fail();
            string bridgePath = Path.Combine(Program.SupportDir, GlazeIntegration.HelperName);
            if (File.Exists(bridgePath))
            {
                Console.Error.WriteLine("Testing Zebar IPC in Keep mode.");
                if (!Task.Run(() => ZebarSmoke(bridgePath, pack)).GetAwaiter().GetResult()) return Fail();
            }
            Console.Error.WriteLine("Testing settings sync with two local profiles.");
            if (!SettingsSyncSmoke(root)) return Fail();
            if (!CompatibilityCache(root)) return Fail();
            Console.Error.WriteLine("Testing tab layout.");
            if (!Launcher.TabLayoutSmoke(Path.Combine(root,"tool-tabs.json"))) return Fail();
            var layoutStore = Path.Combine(root, "glaze-layouts.json");
            var glazeLayouts = new GlazeLayouts(layoutStore);
            var monitor = new GlazeContainer { DeviceName = "test", Width = 1920, Height = 1080 };
            var glazeWorkspace = new GlazeWorkspace(monitor, new GlazeContainer { Name = "1", Children = [
                new GlazeContainer { Type = "window", Id = "1", State = new("tiling"), Width = 700, Height = 500 }
            ] });
            var noSync = new Dictionary<string, GlazeProfile.Workspace>();
            var ids = new Dictionary<nint, Guid>();
            var counts = new GlazeTiling.Settings(2, 3, .63);
            glazeLayouts.Capture([glazeWorkspace], noSync, ids, automatic: false, style: "left", tile: counts);
            glazeLayouts.Flush();
            if (new GlazeLayouts(layoutStore).Find(glazeWorkspace, noSync)?.Tile != counts) return Fail();
            var duringDrag = new GlazeWorkspace(monitor, new GlazeContainer { Name = "1", Children = [
                new GlazeContainer { Type = "window", Id = "1", State = new("floating"), Width = 700, Height = 500,
                    ActiveDrag = System.Text.Json.JsonSerializer.SerializeToElement(new { isFromFloating = false }) }
            ] });
            glazeLayouts.Capture([duringDrag], noSync, ids, automatic: true);
            if (glazeLayouts.Find(glazeWorkspace, noSync)?.Windows.Single().State != "tiling") return Fail();
            glazeLayouts.Capture([glazeWorkspace], noSync, ids, automatic: true);
            if (new GlazeLayouts(layoutStore).Find(glazeWorkspace, noSync)?.Style != "left") return Fail();
            glazeLayouts.Capture([glazeWorkspace], noSync, ids, automatic: false, style: "horizontal");
            if (new GlazeLayouts(layoutStore).Find(glazeWorkspace, noSync)?.Style != "horizontal") return Fail();
            string explorerStore=Path.Combine(root,"explorer.json");
            new ExplorerStore(layout,[new("six panes",layout)]).Save(explorerStore);
            var stored=ExplorerStore.Read(explorerStore);
            if(stored.Last.Panes.Length!=6||stored.Last.Active!=5||stored.Favorites.Length!=1||stored.Favorites[0].Layout.Panes.Length!=6||
                stored.Last.Panes[5].Name!="作業 5"||stored.Favorites[0].Layout.Panes[2].Name!="作業 2")return Fail();
            var left=Directory.CreateDirectory(Path.Combine(root,"left")).FullName;
            var right=Directory.CreateDirectory(Path.Combine(root,"right")).FullName;
            var src=Path.Combine(left,"test.txt");File.WriteAllText(src,"abc");File.WriteAllText(Path.Combine(right,"test.txt"),"xyz");
            List<string[]> Compare(bool hash, bool timestamp = false, int tolerance = 0) =>
                FolderComparison.Compare(left, right, new(hash, timestamp, tolerance, false, false), CancellationToken.None);
            if (Compare(false).Count != 0 || Compare(true).Single()[0] != "DifferentContent") return Fail();
            var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(src, stamp);
            File.SetLastWriteTimeUtc(Path.Combine(right, "test.txt"), stamp.AddSeconds(2));
            if (Compare(false, true).Single()[0] != "DifferentTimestamp" || Compare(false, true, 2).Count != 0) return Fail();
            if (FolderComparison.CsvCell("=1+1") != "\"'=1+1\"" || FolderComparison.CsvCell("a,\"b") != "\"a,\"\"b\"") return Fail();
            const string legacy = "{\"Id\":\"01234567-89ab-cdef-0123-456789abcdef\",\"Name\":\"Legacy\",\"Targets\":[\"https://example.invalid/\"]}";
            var workspace = System.Text.Json.JsonSerializer.Deserialize<WorkspaceStore.Workspace>(legacy);
            if (workspace is not { Name: "Legacy", Layout: null, Memo: null, TargetIcons: null } || workspace.Targets.Length != 1) return Fail();
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                try { FolderComparison.Compare(left, right, new(false, false, 0, false, false), cancelled.Token); return Fail(); }
                catch (OperationCanceledException) { }
            }
            Console.Error.WriteLine("Testing temporary copies and inventory.");
            if (!TemporaryCopies(root, left, src)) return Fail();
            if (!NativeInventory.Smoke(root)) return Fail();
            Console.Error.WriteLine("Testing update rollback.");
            if (!UpdateRollback(root)) return Fail();
            return true;
        }
        catch(Exception e){failure=e;throw;}
        finally
        {
            try { DeleteSmokeDirectory(root); }
            catch(Exception cleanup) when(failure!=null)
            { Console.Error.WriteLine("Additional smoke cleanup failure: "+cleanup); }
        }
    }

    static bool CompatibilityCache(string root)
    {
        var path = Path.Combine(root, "DesktopCompatibility.json");
        var identity = new DesktopCompatibilityCache.Identity(1, "10.0.27000.0", 100, "X64/X64", "1.0", "2.0");
        var snapshot = new DesktopCompatibilityCache.Snapshot(identity, true, true, false, new() { ["list"] = "Available", ["create"] = "Unknown" }, DateTimeOffset.UtcNow);
        DesktopCompatibilityCache.Save(path, snapshot);
        var loaded = DesktopCompatibilityCache.Read(path, identity);
        if (loaded is not { Trial: true, Writes: true } || loaded.Results["list"] != "Available" || !DesktopCompatibilityCache.RestoreWrites(loaded)) return Fail();
        if (DesktopCompatibilityCache.Read(path, identity with { Revision = 101 }) != null ||
            DesktopCompatibilityCache.Read(path, identity with { OS = "10.0.28000.0" }) != null ||
            DesktopCompatibilityCache.Read(path, identity with { Schema = 2 }) != null ||
            DesktopCompatibilityCache.Read(path, identity with { Shell = "3.0" }) != null) return Fail();
        DesktopCompatibilityCache.Save(path, snapshot with { Faulted = true });
        if (DesktopCompatibilityCache.RestoreWrites(DesktopCompatibilityCache.Read(path, identity))) return Fail();
        File.WriteAllText(path, "invalid json");
        return DesktopCompatibilityCache.Read(path, identity) == null || Fail();
    }

    static bool TemporaryCopies(string root, string folder, string source)
    {
        var store = Path.Combine(root, "copies.db");
        var dest = Path.Combine(root, "temp");
        var other = Path.Combine(root, "other");
        var first = NativeTemporary.Copy(source, dest, store);
        var again = NativeTemporary.Copy(source, dest, store);
        var copiedFolder = NativeTemporary.Copy(folder, dest, store);
        var copiedElsewhere = NativeTemporary.Copy(source, other, store);
        if (first == again || File.ReadAllText(first) != "abc" ||
            !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(first), @"^【一時保存】＜\d{14}＞")) return Fail();

        var untracked = Path.Combine(dest, "【一時保存】＜20000101000000＞old.txt");
        File.WriteAllText(untracked, "old");
        var added = Path.Combine(copiedFolder, "added.txt");
        File.WriteAllText(added, "added after the copy");
        File.Move(first, Path.Combine(root, "moved.txt"));
        File.WriteAllText(first, "replacement");
        File.SetAttributes(again, FileAttributes.ReadOnly);
        if (NativeTemporary.DeleteCopies(null, DateTimeOffset.UtcNow.AddDays(-1), store).Length != 0 || !File.Exists(again)) return Fail();
        using (var held = File.OpenRead(again))
        {
            if (NativeTemporary.DeleteCopies(dest, DateTimeOffset.MaxValue, store).Length != 1 || !File.Exists(again)) return Fail();
        }
        if (NativeTemporary.DeleteCopies(dest, DateTimeOffset.MaxValue, store).Length != 0) return Fail();
        if (File.Exists(again) || File.Exists(Path.Combine(copiedFolder, Path.GetFileName(source))) ||
            !File.Exists(added) || !File.Exists(untracked) || File.ReadAllText(first) != "replacement" ||
            File.ReadAllText(source) != "abc" || !File.Exists(copiedElsewhere)) return Fail();
        return (NativeTemporary.DeleteCopies(null, DateTimeOffset.MaxValue, store).Length == 0 && !File.Exists(copiedElsewhere)) || Fail();
    }

    static bool UpdateRollback(string root)
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        var backup = Path.Combine(root, "backup");
        const string launcher = "WinTools.Launcher.exe";
        const string search = "WinTools.Search.exe";
        const string catalog = "WinTools.Builtins.json";
        File.WriteAllText(Path.Combine(root, launcher), "old");
        foreach (var name in new[] { search, catalog }) File.WriteAllText(Path.Combine(bin, name), "old");
        File.WriteAllText(Path.Combine(stage, launcher), "new");
        try { ReleaseUpdate.ReplaceFiles(root, bin, stage, backup); return Fail(); }
        catch (FileNotFoundException) { }
        if (File.ReadAllText(Path.Combine(root, launcher)) != "old") return Fail();
        foreach (var name in ReleaseUpdate.RequiredFiles) File.WriteAllText(Path.Combine(stage, name), "new");
        const string sdk="Everything64.dll";
        File.WriteAllText(Path.Combine(stage,sdk),"sdk");
        // Release the file even when a missing/invalid staged file causes ReplaceFiles to throw.
        using(var locked=new FileStream(Path.Combine(bin,search),FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var unlock=Task.Run(async()=>{await Task.Delay(400);locked.Dispose();});
            try { ReleaseUpdate.ReplaceFiles(root, bin, stage, backup); }
            finally { unlock.GetAwaiter().GetResult(); }
        }
        if(File.Exists(Program.SearchEngine))
        {
            // Simulate a search process still running from this installation; never target the real indexer.
            var processRoot=Directory.CreateDirectory(Path.Combine(root,"process-test")).FullName;
            var executable=Path.Combine(processRoot,search);File.Copy(Program.SearchEngine,executable);
            var start=new System.Diagnostics.ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
            start.ArgumentList.Add("serve");start.ArgumentList.Add("--base");start.ArgumentList.Add(Path.Combine(processRoot,"cache"));
            using var child=System.Diagnostics.Process.Start(start)!;
            try
            {
                ReleaseUpdate.CloseInstallationProcesses(Path.Combine(processRoot,launcher),executable);
                if(!child.WaitForExit(5000))return Fail();
            }
            finally{ProcessLifetime.Stop(child);}
        }
        return (File.ReadAllText(Path.Combine(root, launcher)) == "new" &&
            ReleaseUpdate.RequiredFiles.Where(name=>name!=launcher).All(name => File.ReadAllText(Path.Combine(bin, name)) == "new") && File.ReadAllText(Path.Combine(bin,sdk))=="sdk") || Fail();
    }

    static void DeleteSmokeDirectory(string path)
    {
        // Windows can retain an image handle briefly after the last worker exits.
        for(int attempt=0;Directory.Exists(path);attempt++)
        {
            try { Directory.Delete(path,true);return; }
            catch(Exception e) when(attempt<20 && (e is IOException or UnauthorizedAccessException))
            { Thread.Sleep(150); }
        }
    }

    // Interactive Shell integration smoke; uses a temporary folder and a transparent host.
    internal static bool ExplorerShellSmoke()
    {
        string root=Path.Combine(Path.GetTempPath(),"WinToolsExplorerSmoke-"+Guid.NewGuid().ToString("N"));
        string next=Path.Combine(root,"next");Directory.CreateDirectory(next);
        File.WriteAllText(Path.Combine(root,"next.txt"),"search smoke");
        File.WriteAllText(Path.Combine(root,"other.txt"),"unrelated");
        try
        {
            using var form=new Form{ShowInTaskbar=false,Opacity=0,Size=new Size(600,400)};
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2};
            for(int i=0;i<2;i++){grid.ColumnStyles.Add(new(SizeType.Percent,50));grid.RowStyles.Add(new(SizeType.Percent,50));}
            var browsers=Enumerable.Range(0,4).Select(i=>new ShellExplorerView(root,4,"WinTools.SplitExplorer.Smoke."+i)).ToArray();
            string? error=null;var navigations=new int[4];
            for(int i=0;i<browsers.Length;i++)
            {
                int index=i;browsers[i].Error+=message=>error=message;browsers[i].Navigated+=()=>navigations[index]++;
                grid.Controls.Add(browsers[i],i%2,i/2);
            }
            var browser=browsers[0];
            form.Controls.Add(grid);form.Show();
            bool WaitFor(Func<bool> condition)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while(!condition()&&error==null&&timer.ElapsedMilliseconds<8000){Application.DoEvents();Thread.Sleep(10);}
                if(error!=null)Console.Error.WriteLine(error);
                return condition()&&error==null;
            }
            if(!WaitFor(()=>navigations.All(n=>n>=1)))return Fail();
            browser.Navigate(next);if(!WaitFor(()=>navigations[0]>=2)||!browser.LocationPath.Equals(next,StringComparison.OrdinalIgnoreCase)||browsers.Skip(1).Any(b=>!b.LocationPath.Equals(root,StringComparison.OrdinalIgnoreCase)))return Fail();
            browser.Navigate(ShellExplorerView.Back);if(!WaitFor(()=>navigations[0]>=3)||!browser.LocationPath.Equals(root,StringComparison.OrdinalIgnoreCase))return Fail();
            browser.SetViewMode(3);if(browser.ViewMode!=3)return Fail();
            string query=ShellExplorerView.SearchPath(root,"next");
            browser.Navigate(query);
            if(!WaitFor(()=>navigations[0]>=4)||browser.LocationPath!=query||browsers.Skip(1).Any(b=>!b.LocationPath.Equals(root,StringComparison.OrdinalIgnoreCase)))return Fail();
            if(!WaitFor(()=>browser.ItemCount>=2)||browser.ItemCount!=2)return Fail();
            browser.Navigate(ShellExplorerView.Back);
            if(!WaitFor(()=>navigations[0]>=5)||!browser.LocationPath.Equals(root,StringComparison.OrdinalIgnoreCase))return Fail();
            form.Hide();
            return ExplorerPanelSmoke(root);
        }
        finally{Directory.Delete(root,true);}
    }
    static bool ExplorerPanelSmoke(string root)
    {
        string storePath=Path.Combine(root,"layout.json");
        var layout=ExplorerLayout.Default() with {Panes=Enumerable.Range(0,4)
            .Select(i=>ExplorerLayout.NewPane(root) with {Name=$"作業 {i+1}"}).ToArray()};
        var maximum=layout with {Columns=4,Panes=Enumerable.Range(0,9)
            .Select(i=>ExplorerLayout.NewPane(root) with {Name=$"作業 {i+1}"}).ToArray()};
        new ExplorerStore(layout,[new("最大配置",maximum)]).Save(storePath);
        using var form=new Form{ShowInTaskbar=false,Opacity=0,Size=new Size(1280,820),Font=new Font("Yu Gothic UI",12)};
        using var panel=new SplitExplorerPanel(()=>{},()=>{},storePath);
        form.Controls.Add(panel);form.Show();Application.DoEvents();
        IEnumerable<Control> Descendants(Control control)=>control.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(Descendants(c)));
        var controls=Descendants(panel).ToArray();
        var panes=controls.OfType<ExplorerPane>().ToArray();
        var numbers=controls.OfType<NumericUpDown>().ToArray();
        if(panes.Length!=4||numbers.Length!=2||numbers.Any(n=>n.Width<TextRenderer.MeasureText("99",n.Font).Width+25))return Fail();
        if(panes.Any(p=>p.Snapshot().Name==null))return Fail();
        var more=Descendants(panes[0]).OfType<Button>().Single(b=>b.Text=="⋯");
        var menu=more.ContextMenuStrip!;
        for(int i=0;i<2;i++)
        {
            menu.Show(more,new Point(0,more.Height));Application.DoEvents();menu.Close();Application.DoEvents();
            if(menu.IsDisposed)return Fail();
        }
        numbers[0].Value=3;
        controls.OfType<Button>().Single(b=>b.Text=="適用").PerformClick();
        Application.DoEvents();
        if(!menu.IsDisposed||Descendants(panel).OfType<ExplorerPane>().Count()!=3)return Fail();
        using var largeFont=new Font("Yu Gothic UI",18);
        form.Font=largeFont;form.Size=new Size(700,440);Application.DoEvents();
        var favorites=controls.OfType<ComboBox>().Single();
        if(favorites.SelectedIndex!=0||(favorites.SelectedItem as string)!="")return Fail();
        controls.OfType<Button>().Single(b=>b.Text=="呼び出し").PerformClick(); // empty selection must do nothing
        if(Descendants(panel).OfType<ExplorerPane>().Count()!=3)return Fail();
        favorites.SelectedIndex=1;
        controls.OfType<Button>().Single(b=>b.Text=="呼び出し").PerformClick();
        if(favorites.SelectedIndex!=0)return Fail();
        Application.DoEvents();
        var resized=Descendants(panel).OfType<ExplorerPane>().ToArray();
        int minimumWidth=TextRenderer.MeasureText("このフォルダーを検索",largeFont).Width;
        if(resized.Length!=9||resized.Any(p=>p.ClientSize.Width<minimumWidth||
            Descendants(p).OfType<TextBox>().Any(t=>t.Width<40)))return Fail();
        numbers[0].Value=3;numbers[1].Value=2;
        controls.OfType<Button>().Single(b=>b.Text=="適用").PerformClick();
        var sidebar=controls.OfType<CheckBox>().Single(c=>c.Text=="サイドバー");
        if(sidebar.Checked||panel.CurrentLayout().NavigationTree)return Fail();
        sidebar.Checked=true;Application.DoEvents();
        if(!panel.CurrentLayout().NavigationTree||panel.CurrentLayout().Panes.Length!=3)return Fail();
        sidebar.Checked=false;Application.DoEvents();
        if(panel.CurrentLayout().NavigationTree)return Fail();
        Application.DoEvents();
        form.Close();
        return ExplorerStore.Read(storePath).Last.Panes.Select(p=>p.Name).SequenceEqual(["作業 1","作業 2","作業 3"])||Fail();
    }
}
