using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;

namespace WinTools;

// Resident owns the single Glaze IPC coordinator and Rust helper. The
// generated active config is separate from the user's editable profile.
sealed partial class GlazeIntegration : IDisposable
{
    internal const string HelperName = "wintools-glazewm.exe";
    internal const string ConfigName = "WinTools.GlazeWM.yaml";
    static string EnabledPath => Path.Combine(Program.UserDir, "GlazeWM.enabled");
    static string? SavedOptions() => AppSettings.Read(Program.UserDir, AppSettings.Glaze);
    static string UserConfig => Path.Combine(Program.UserDir, ConfigName);
    static string ActiveConfig => Path.Combine(Program.UserDir, "WinTools.GlazeWM.Active.yaml");
    static string HelperPath => Path.Combine(Program.SupportDir, HelperName);
    readonly System.Windows.Forms.Timer timer = new() { Interval = 350 };
    GlazeClient? connection;
    CancellationTokenSource? subscription;
    Task? watcher;
    bool dirty;
    readonly System.Windows.Forms.Timer wake = new() { Interval = 16 };

    // All command traffic owns gate. A failed request invalidates the socket.
    async Task<GlazeClient> Client()
    {
        if (connection is { Connected: true }) return connection;
        connection?.Dispose();
        return connection = await GlazeClient.Connect();
    }
    void Disconnect()
    {
        subscription?.Cancel();
        subscription?.Dispose();
        subscription = null;
        connection?.Dispose();
        connection = null;
    }
    async Task Watch(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var events = await GlazeClient.Connect();
                await events.Watch(ready =>
                {
                    if (token.IsCancellationRequested) return;
                    if (ready) { timer.Interval = 2000; }
                    Invalidate();
                }, token);
            }
            catch (Exception ex) { Trace.WriteLine(ex.Message); }
            if (token.IsCancellationRequested) return;
            timer.Interval = 350;
            try { await Task.Delay(5000, token); } catch (OperationCanceledException) { return; }
        }
    }
    void Invalidate()
    {
        if (disposed) return;
        dirty = true;
        if (!wake.Enabled) wake.Start();
    }
    internal void DesktopChanged()
    {
        nextDesktopRead = DateTime.MinValue;
        Invalidate();
    }
    readonly SemaphoreSlim gate = new(1);
    GlazeLayouts? savedLayouts;
    GlazeLayouts layouts => savedLayouts ??= new();
    Process? helper;
    bool helperFollowsCursor;
    readonly Launcher owner;
    bool disposed, activeConfigRunning, syncConfigured, reloadPending;
    volatile bool shortcutsReady;
    volatile HashSet<nint> managedWindows = [];
    volatile Dictionary<Keys, string[]> shortcuts = new();
    GlazeProfile.Binding[] bindings = [];
    readonly Dictionary<string, int> titleAttempts = new();
    DateTime nextTitleCheck, nextArrange, nextProcessCheck;
    volatile bool syncReady;
    DateTime nextHelperAttempt, nextDesktopRead, nextCapture, nextConnect, lastTopologyRestart;
    DesktopSnapshot? desktops;
    Guid synchronizedDesktop, recentDesktop;
    string? lastFocused;
    GlazeProfile.Monitor[] monitors = [];
    Dictionary<string, GlazeProfile.Workspace> mapping = new(StringComparer.Ordinal);
    Dictionary<string, (Guid Native, Guid Glaze)> observed = new(StringComparer.Ordinal);
    readonly HashSet<string> restored = new(StringComparer.Ordinal);
    GlazeSnapshot? latest;
    internal GlazeProfile.Options Options { get; private set; }
    internal bool Enabled => File.Exists(EnabledPath);
    internal bool Running => helper is { HasExited: false };
    internal bool SyncReady => syncReady;
    internal bool PopupVisible { get; set; }
    internal string Status { get; private set; } = "停止中";
    internal int SavedLayoutCount => layouts.Count;

    internal sealed record Scope(string Id, string Caption, string Saved)
    {
        public override string ToString() => Caption + "  [" + Saved + "]";
    }

    internal GlazeIntegration(Launcher owner)
    {
        this.owner = owner;
        try
        {
            Options = SavedOptions() is string text
                ? JsonSerializer.Deserialize<GlazeProfile.Options>(text, Program.Json) ?? new()
                : GlazeProfile.Defaults(File.ReadAllText(File.Exists(UserConfig) ? UserConfig : Path.Combine(Program.SupportDir, ConfigName)));
        }
        catch (Exception e) { Trace.WriteLine(e.Message); Options = new(); }
        wake.Tick += async (_, _) =>
        {
            wake.Stop();
            if (dirty) await Tick();
        };
        timer.Tick += async (_, _) => await Tick();
    }

    internal async Task ReloadOptions()
    {
        var next = JsonSerializer.Deserialize<GlazeProfile.Options>(SavedOptions()!, Program.Json)!;
        if (Enabled) await Apply(next, explicitApply: false);
        else Options = next;
    }

    internal async void Restore()
    {
        if (File.Exists(Path.Combine(Program.UserDir, "GlazeWM.taskbar")))
        {
            try
            {
                using var recovery = Process.Start(new ProcessStartInfo(HelperPath, "--restore-taskbar")
                    { UseShellExecute = false, CreateNoWindow = true });
                if (recovery != null) await recovery.WaitForExitAsync();
            }
            catch (Exception e) { Trace.WriteLine(e.Message); }
        }
        if (disposed) return;
        if (Enabled)
        {
            try { await Apply(Options, explicitApply: false); }
            catch (Exception e) { Status = e.Message; Trace.WriteLine(e.Message); }
        }
        if (!disposed) timer.Start();
    }

    static string PrepareConfig()
    {
        if (!File.Exists(UserConfig))
        {
            Directory.CreateDirectory(Program.UserDir);
            File.Copy(Path.Combine(Program.SupportDir, ConfigName), UserConfig);
        }
        return UserConfig;
    }

    static string FindGlaze()
    {
        string[] directories = [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "glzr.io", "GlazeWM"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GlazeWM"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        ];
        foreach (var directory in directories)
        {
            var path = Path.Combine(directory.Trim('"'), "glazewm.exe");
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        throw new FileNotFoundException("GlazeWM 3.10.x をインストールしてください。winget install GlazeWM");
    }

    static string? GlazeInstance()
    {
        using var current = Process.GetCurrentProcess();
        string? instance = null;
        foreach (var process in Process.GetProcessesByName("glazewm"))
            using (process)
                try
                {
                    if (!process.HasExited && process.SessionId == current.SessionId)
                    {
                        instance = "enabled";
                        try { instance = $"{process.Id}-{process.StartTime.ToFileTimeUtc()}"; }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                }
                catch (InvalidOperationException) { }
        return instance;
    }
    static bool GlazeRunning() => GlazeInstance() != null;

    static GlazeProfile.Monitor[] ScreenMonitors() => Screen.AllScreens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)
        .Select((screen, index) => new GlazeProfile.Monitor(screen.DeviceName, index)).ToArray();
    static GlazeProfile.Monitor[] CurrentMonitors(GlazeSnapshot snapshot) => snapshot.Monitors
        .OrderBy(m => m.X).ThenBy(m => m.Y).Select((m, index) => new GlazeProfile.Monitor(m.MonitorDevice, index)).ToArray();

    internal static string ReadProfile() => File.ReadAllText(PrepareConfig());
    internal static void SaveProfile(string original, string yaml)
    {
        if (ReadProfile() != original) throw new IOException("編集中に YAML が変更されました。開き直してください。");
        _ = new GlazeProfile.Editor(yaml);
        AtomicFile.Write(UserConfig + ".bak", original);
        AtomicFile.Write(UserConfig, yaml);
    }

    void WriteConfig(GlazeProfile.Options options, GlazeProfile.Workspace[]? workspaces, bool useHelper = true)
    {
        string source = ReadProfile();
        var editor = GlazeShortcuts.Prepare(source, owner.Shortcuts);
        string yaml = useHelper ? editor.RenderActive(options, workspaces, barInset) :
            GlazeProfile.Render(source, options, workspaces, false, barInset);
        independentTags = editor.WorkspaceNames;
        if (!File.Exists(ActiveConfig) || File.ReadAllText(ActiveConfig) != yaml)
            AtomicFile.Write(ActiveConfig, yaml);
        bindings = editor.Bindings;
        shortcuts = GlazeShortcuts.Map(bindings, workspaces is { Length: > 0 }, options.PrioritizeShortcuts);
    }

    internal void OpenConfig() => Program.Open(PrepareConfig());
    internal void OpenActiveConfig() => Program.Open(ActiveConfig);
    internal async Task Apply(GlazeProfile.Options options, bool explicitApply = true)
    {
        await gate.WaitAsync();
        try
        {
            if (disposed) return;
            if (!File.Exists(HelperPath)) throw new FileNotFoundException("GlazeWM-Helperを含む最新の配布 ZIP を展開してください。", HelperPath);
            string executable = FindGlaze();
            bool synchronize = options.SyncDesktops && await VirtualDesktopControl.EnsureAsync() && VirtualDesktopControl.WritesAllowed;
            if (options.SyncDesktops && !synchronize && explicitApply)
                throw new InvalidOperationException("仮想デスクトップの変更操作が利用できません。互換性確認・試験操作の許可を行うか、同期を解除してください。");
            if (options.ZebarEnabled && explicitApply && ZebarSession.Executable() == null)
                throw new FileNotFoundException("Zebar 3.3.1 以降をインストールしてください。");
            if (!options.ZebarEnabled) StopBar();
            var previousMapping = mapping;
            monitors = ScreenMonitors();
            desktops = synchronize ? await VirtualDesktopControl.SnapshotAsync() : null;
            var workspaces = desktops != null ? GlazeProfile.Workspaces(desktops.Desktops, monitors) : null;
            var nextMapping = workspaces?.ToDictionary(w => w.Name, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
            // When an older profile or independent GlazeWM is running,
            // explicitly applying the dedicated settings restarts it using
            // the generated path. Ordinary title-bar edits can reload in place.
            var instance = GlazeInstance();
            bool running = instance != null;
            bool recognized = false;
            if (running)
            {
                var client = await Client();
                var snapshot = await client.Snapshot();
                bool alreadyMapped = synchronize && snapshot.Workspaces.Any(w => nextMapping.ContainsKey(w.Name));
                // A launcher update can leave our independent GlazeWM process
                // running. Never assume another instance uses our YAML.
                bool ours = !synchronize && instance != "enabled" && Enabled && File.ReadAllText(EnabledPath) == instance;
                recognized = activeConfigRunning && syncConfigured == synchronize || alreadyMapped || ours;
                bool paused = await client.Paused();
                if (!recognized && explicitApply && paused)
                    throw new InvalidOperationException("GlazeWM の一時停止を解除してから専用設定に切り替えてください。");
                if (recognized)
                {
                    // Paused GlazeWM acknowledges commands without executing them.
                    WriteConfig(options, workspaces);
                    reloadPending = paused;
                    if (!reloadPending) await client.Command("wm-reload-config");
                }
                else if (explicitApply)
                {
                    WriteConfig(options, workspaces);
                    var ids = await NativeIds(snapshot);
                    layouts.Capture(snapshot.Displayed, previousMapping, ids, automatic: true);
                    if (synchronize && nextMapping.Count > 0)
                    {
                        // Preserve existing window geometry when converting a
                        // numbered GlazeWM profile to native desktop groups.
                        var converted = new List<GlazeWorkspace>();
                        foreach (var workspace in snapshot.Workspaces.OrderBy(w => w.Container.IsDisplayed))
                            foreach (var group in workspace.Windows.GroupBy(w => ids.GetValueOrDefault((nint)w.Handle)))
                                if (nextMapping.Values.FirstOrDefault(w => w.Desktop == group.Key &&
                                    w.Monitor.Equals(workspace.Monitor.MonitorDevice, StringComparison.OrdinalIgnoreCase)) is { } mapped)
                                    converted.Add(new(workspace.Monitor, new GlazeContainer
                                    {
                                        Type = "workspace", Name = mapped.Name, DisplayName = mapped.Caption,
                                        TilingDirection = workspace.Container.TilingDirection, Children = group.ToArray()
                                    }));
                        layouts.Capture(converted, nextMapping, ids, automatic: true);
                    }
                    await ExitGlaze(client);
                    Disconnect(); timer.Interval = 350;
                    running = false;
                }
                // A running instance from another config can be left in
                // place during login; the settings window can apply ours.
            }
            if (!running)
            {
                if (instance == null) WriteConfig(options, workspaces);
                reloadPending = false;
                StartGlaze(executable);
                recognized = true;
            }
            syncReady = shortcutsReady = false;
            activeConfigRunning = recognized;
            syncConfigured = synchronize && recognized;
            mapping = syncConfigured ? nextMapping : new(StringComparer.Ordinal);
            Options = options;
            AppSettings.Save(Program.UserDir, AppSettings.Glaze, JsonSerializer.Serialize(Options));
            NativeSettings.Atomic(EnabledPath, recognized && !synchronize ? GlazeInstance() ?? "enabled" : "enabled");
            StartHelper();
            ResetObservation(keepRestored: running && recognized);
            if (recognized && options.ZebarEnabled && !endingSession) await StartBar(explicitApply);
            else StopBar();
            Invalidate();
            Status = syncConfigured ? "仮想デスクトップ同期の初期化中…" :
                !recognized ? "GlazeWM が別の設定で起動中です。専用設定で「適用・起動」を選択してください。" :
                options.SyncDesktops ? "補助ツール有効。仮想デスクトップの互換性確認・試験操作の許可が必要です。" : "補助ツール有効";
            timer.Start();
        }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    static void StartGlaze(string executable)
    {
        // GlazeWM may require UIAccess; launch through the Windows shell
        // rather than CreateProcess, without forcing administrator elevation.
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory
        };
        start.ArgumentList.Add("start");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(ActiveConfig);
        using var process = Process.Start(start) ?? throw new IOException("GlazeWM を起動できません。");
    }
    static async Task ExitGlaze(GlazeClient client)
    {
        try { await client.Command("wm-exit"); }
        catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException) { }
        for (int i = 0; i < 30 && GlazeRunning(); i++) await Task.Delay(150);
        if (GlazeRunning()) throw new IOException("GlazeWM を終了できませんでした。");
    }

    void ResetObservation(bool keepRestored = false)
    {
        shortcutsReady = false;
        titleAttempts.Clear();
        nextTitleCheck = nextArrange = DateTime.MinValue;
        observed.Clear(); if (!keepRestored) restored.Clear(); synchronizedDesktop = Guid.Empty;
        lastFocused = null; latest = null; nextDesktopRead = DateTime.MinValue;
        nextCapture = DateTime.UtcNow.AddSeconds(2);
    }

    void StartHelper()
    {
        bool follow = activeConfigRunning && Options.FocusFollowsCursor;
        if (Running && follow == helperFollowsCursor) return;
        StopHelper();
        var start = new ProcessStartInfo(HelperPath) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--parent");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        if (follow) start.ArgumentList.Add("--focus-follows-cursor");
        helper = Process.Start(start) ?? throw new IOException("GlazeWM-Helperを起動できません。");
        helperFollowsCursor = follow;
    }

    static Task<Dictionary<nint, Guid>> NativeIds(GlazeSnapshot snapshot) =>
        Task.Run(() => DesktopBroker.WindowIds(snapshot.Workspaces.SelectMany(w => w.Windows).Select(w => (nint)w.Handle).Distinct()));

    async Task<DesktopSnapshot> ReadDesktops(bool force = false)
    {
        // The official window API detects switches promptly. The isolated
        // combined snapshot also handles empty desktops, creation/deletion,
        // and native desktop reorder without polling separate COM processes.
        if (!force && desktops != null && DateTime.UtcNow < nextDesktopRead)
        {
            try
            {
                if (await Task.Run(WorkspaceDesktop.Current) == desktops.Current) return desktops;
            }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException)
            { return desktops; }
        }
        var value = await VirtualDesktopControl.SnapshotAsync();
        if (!value.Desktops.Contains(value.Current) || value.Desktops.Length == 0)
            throw new InvalidOperationException("Windows の仮想デスクトップ一覧を取得できません。");
        nextDesktopRead = DateTime.UtcNow.AddMilliseconds(1500);
        return value;
    }

    async Task<bool> UpdateConfig(GlazeClient client, DesktopSnapshot current, GlazeProfile.Monitor[] actualMonitors)
    {
        var workspaces = GlazeProfile.Workspaces(current.Desktops, actualMonitors);
        var nextMapping = workspaces.ToDictionary(w => w.Name, StringComparer.Ordinal);
        bool changed = !mapping.Values.SequenceEqual(nextMapping.Values);
        if (!changed) return false;
        // Layouts are associated with desktop GUID and monitor identity, not
        // a volatile workspace index. Reload rebinding adds native desktops.
        WriteConfig(Options, workspaces);
        await client.Command("wm-reload-config");
        mapping = nextMapping;
        monitors = actualMonitors;
        observed.Clear(); synchronizedDesktop = Guid.Empty; lastFocused = null;
        nextCapture = DateTime.UtcNow.AddSeconds(2);
        return true;
    }

    GlazeProfile.Workspace? Target(Guid desktop, string monitor) => mapping.Values.FirstOrDefault(w =>
        w.Desktop == desktop && w.Monitor.Equals(monitor, StringComparison.OrdinalIgnoreCase));

    async Task<bool> FocusDesktop(GlazeClient client, GlazeSnapshot snapshot, Guid desktop)
    {
        bool changed = false;
        // Focus other monitors first; return focus to the previously focused
        // monitor when changing the complete Windows desktop.
        foreach (var monitor in snapshot.Monitors.OrderBy(m => m.HasFocus))
        {
            var target = Target(desktop, monitor.MonitorDevice);
            if (target == null) continue;
            if (monitor.Children.Any(w => w.IsDisplayed && w.Name == target.Name)) continue;
            await client.Command("focus --workspace " + target.Name);
            changed = true;
        }
        var focusedMonitor = snapshot.Monitors.FirstOrDefault(m => m.HasFocus);
        if (changed && focusedMonitor != null && Target(desktop, focusedMonitor.MonitorDevice) is { } focusedTarget)
        {
            var actual = await client.Snapshot();
            if (actual.Focused?.Name != focusedTarget.Name) await client.Command("focus --workspace " + focusedTarget.Name);
        }
        return changed;
    }

    async Task<(GlazeSnapshot Snapshot, Dictionary<nint, Guid>? Membership)> Synchronize(
        GlazeClient client, GlazeSnapshot snapshot, DesktopSnapshot native, bool captured = false)
    {
        var actualMonitors = CurrentMonitors(snapshot);
        if (actualMonitors.Length == 0) throw new IOException("GlazeWM のモニター一覧が空です。");
        if (await UpdateConfig(client, native, actualMonitors))
        // Reload may rename removed workspaces.
            snapshot = await client.Snapshot();
        bool windowsChanged = native.Current != synchronizedDesktop;
        Guid requestedDesktop = Guid.Empty;
        if (!windowsChanged)
        {
            if (snapshot.Focused is { } focused && focused.Name != lastFocused &&
                mapping.TryGetValue(focused.Name, out var requested) && requested.Desktop != native.Current)
                requestedDesktop = requested.Desktop;
            else if (latest != null)
            {
                var changedDisplays = snapshot.Displayed.Where(w => !latest.Displayed.Any(previous =>
                        previous.Monitor.MonitorDevice == w.Monitor.MonitorDevice && previous.Name == w.Name))
                    .Select(w => mapping.GetValueOrDefault(w.Name)?.Desktop ?? Guid.Empty)
                    .Where(id => id != Guid.Empty && id != native.Current).Distinct().ToArray();
                if (changedDisplays.Length == 1) requestedDesktop = changedDisplays[0];
            }
        }
        if (requestedDesktop != Guid.Empty)
        {
            // Recheck Windows immediately before a Glaze-initiated switch.
            var confirmed = await ReadDesktops(true);
            if (confirmed.Current == native.Current && confirmed.Desktops.Contains(requestedDesktop))
            {
                await VirtualDesktopControl.SwitchAsync(requestedDesktop);
                native = await ReadDesktops(true);
                windowsChanged = true;
            }
            else { native = confirmed; windowsChanged = true; }
        }
        if (windowsChanged)
        {
            if (!captured && !mouseMode && Options.AutoSaveLayouts && latest != null && synchronizedDesktop != Guid.Empty)
                layouts.Capture(latest.Displayed, mapping, await NativeIds(latest), automatic: true);
            if (synchronizedDesktop != Guid.Empty && synchronizedDesktop != native.Current) recentDesktop = synchronizedDesktop;
            nextCapture = DateTime.UtcNow.AddSeconds(2);
        }
        var membershipSnapshot = snapshot;
        var ids = await NativeIds(snapshot);
        bool moved = false;
        foreach (var workspace in snapshot.Workspaces)
        {
            mapping.TryGetValue(workspace.Name, out var currentGroup);
            foreach (var window in workspace.Windows)
            {
                if (ids.TryGetValue((nint)window.Handle, out var membership))
                {
                    if (WorkspaceDesktop.IsPinned(membership)) pinned.Add(window.Id);
                    else if (native.Desktops.Contains(membership)) pinned.Remove(window.Id);
                }
                if (pinned.Contains(window.Id))
                {
                    if (Target(native.Current, workspace.Monitor.MonitorDevice) is { } sticky && sticky.Name != workspace.Name)
                    {
                        await client.Command("move --workspace " + sticky.Name, window.Id);
                        moved = true;
                    }
                    continue;
                }
                if (!ids.TryGetValue((nint)window.Handle, out var desktop) || !native.Desktops.Contains(desktop)) continue;
                // A window deliberately moved in GlazeWM since the last
                // verified snapshot follows to the corresponding native desktop.
                if (currentGroup != null && observed.TryGetValue(window.Id, out var previous) &&
                    GlazeProfile.FollowGlazeMove(desktop, currentGroup.Desktop, previous.Native, previous.Glaze, windowsChanged))
                {
                    var identity = WorkspaceDesktop.Identity((nint)window.Handle);
                    if (identity != null && WorkspaceDesktop.InDesktop(identity, desktop))
                    {
                        await VirtualDesktopControl.MoveAsync(identity, currentGroup.Desktop);
                        desktop = currentGroup.Desktop;
                        ids[(nint)window.Handle] = desktop;
                    }
                }
                var target = Target(desktop, workspace.Monitor.MonitorDevice);
                if (target != null && target.Name != workspace.Name)
                {
                    await client.Command("move --workspace " + target.Name, window.Id);
                    moved = true;
                }
            }
        }
        if (moved) snapshot = await client.Snapshot();
        if (PopupVisible) { syncReady = false; return (snapshot, null); }
        // A Windows switch can re-manage several windows in the default split.
        // Finish the destination's layout while GlazeWM still has it cloaked.
        if (activeConfigRunning && !mouseMode)
        {
            var hidden = snapshot.Workspaces.Where(w => !w.Container.IsDisplayed &&
                Target(native.Current, w.Monitor.MonitorDevice)?.Name == w.Name && w.Windows.Any()).ToArray();
            if (hidden.Length > 0)
            {
                try { snapshot = await PrepareLayouts(client, snapshot, latest, hidden, ids); }
                catch (InvalidOperationException e)
                {
                    // A disappearing window or unsupported split must not prevent focus.
                    Trace.WriteLine(e.Message);
                    snapshot = await client.Snapshot();
                }
            }
        }
        var final = await FocusDesktop(client, snapshot, native.Current) ? await client.Snapshot() : snapshot;
        observed = final.Workspaces.Where(w => mapping.ContainsKey(w.Name)).SelectMany(w => w.Windows
            .Where(window => ids.ContainsKey((nint)window.Handle)).Select(window => (window.Id, Native: ids[(nint)window.Handle], Glaze: mapping[w.Name].Desktop)))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => (g.First().Native, g.First().Glaze), StringComparer.Ordinal);
        synchronizedDesktop = native.Current;
        desktops = native;
        lastFocused = final.Focused?.Name;
        syncReady = final.Monitors.All(m => Target(native.Current, m.MonitorDevice) is { } target &&
            m.Children.Any(w => w.IsDisplayed && w.Name == target.Name)) &&
            final.Workspaces.All(w => w.Windows.All(window =>
                pinned.Contains(window.Id) || !ids.TryGetValue((nint)window.Handle, out var desktop) || !native.Desktops.Contains(desktop) ||
                Target(desktop, w.Monitor.MonitorDevice)?.Name == w.Name));
        Status = syncReady ? $"同期中: Windows デスクトップ {Array.IndexOf(native.Desktops, native.Current) + 1} / {native.Desktops.Length}" :
            "同期調整中: 各モニターのワークスペースを確認しています。";
        return (final, ReferenceEquals(final, membershipSnapshot) ? ids : null);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int WindowStyle(nint hwnd, int index);

    internal static bool NeedsFrameUpdate(int style, bool hide)
    {
        const int Border = 0x800000, DialogFrame = 0x400000, SystemMenu = 0x80000;
        if ((style & Border) == 0) return false;
        return hide ? (style & DialogFrame) != 0 : (style & DialogFrame) == 0 && (style & SystemMenu) != 0;
    }
    async Task UpdateTitleBars(GlazeClient client, GlazeSnapshot snapshot)
    {
        if (!activeConfigRunning || DateTime.UtcNow < nextTitleCheck) return;
        nextTitleCheck = DateTime.UtcNow.AddSeconds(1);
        var windows = snapshot.Workspaces.SelectMany(w => w.Windows).ToDictionary(w => w.Id);
        foreach (var id in titleAttempts.Keys.Where(id => !windows.ContainsKey(id)).ToArray()) titleAttempts.Remove(id);
        foreach (var window in windows.Values)
        {
            if (window.State?.Type is "fullscreen" or "minimized" || window.Handle == 0) continue;
            // GlazeWM 3.10 toggles WS_DLGFRAME and refreshes the non-client
            // area. Disabling both YAML effects alone never restores this bit.
            int style = WindowStyle((nint)window.Handle, -16);
            bool hide = Options.HideTitleBars && !mouseMode;
            if (!NeedsFrameUpdate(style, hide))
            {
                titleAttempts.Remove(window.Id);
                continue;
            }
            int attempts = titleAttempts.GetValueOrDefault(window.Id);
            if (attempts >= 3) continue;
            titleAttempts[window.Id] = attempts + 1;
            try { await client.Command("set-title-bar-visibility " + (hide ? "hidden" : "shown"), window.Id); }
            catch (InvalidOperationException e) { Trace.WriteLine(e.Message); }
        }
    }

    async Task UpdateLayouts(GlazeClient client, GlazeSnapshot snapshot, GlazeSnapshot? previous, Dictionary<nint, Guid>? membership)
    {
        if (mouseMode) { await MouseWindows(client, snapshot, true); return; }
        bool capture = Options.AutoSaveLayouts && DateTime.UtcNow >= nextCapture;
        var displayed = snapshot.Displayed.ToArray();
        bool restore = Options.RestoreLayouts && displayed.Any(w => w.Windows.Any(window => !restored.Contains(window.Id)));
        var ids = mapping.Count > 0 && (restore || capture)
            ? membership ?? await NativeIds(snapshot) : new Dictionary<nint, Guid>();
        latest = await PrepareLayouts(client, snapshot, previous, displayed, ids);
        if (capture && DateTime.UtcNow >= nextCapture)
        {
            layouts.Capture(latest.Displayed, mapping, ids, automatic: true);
            nextCapture = DateTime.UtcNow.AddSeconds(3);
        }
    }

    async Task<GlazeSnapshot> PrepareLayouts(GlazeClient client, GlazeSnapshot snapshot, GlazeSnapshot? previous,
        GlazeWorkspace[] selected, IReadOnlyDictionary<nint, Guid> ids)
    {
        var windows = selected.Where(w => !w.Windows.Any(window => window.ActiveDrag != null)).SelectMany(w => w.Windows);
        var fresh = windows.Select(w => w.Id).Where(id => !restored.Contains(id)).ToHashSet(StringComparer.Ordinal);
        if (Options.RestoreLayouts && fresh.Count > 0)
        {
            int count = 0;
            foreach (var workspace in selected)
                count += await layouts.Restore(client, workspace, mapping, ids, fresh, arrangeTiles: activeConfigRunning);
            if (count > 0)
            {
                snapshot = await client.Snapshot();
                var targets = selected.Select(w => (w.Container.Id, w.Container.IsDisplayed)).ToHashSet();
                selected = snapshot.Workspaces.Where(w => targets.Contains((w.Container.Id, w.Container.IsDisplayed))).ToArray();
            }
            nextCapture = DateTime.UtcNow.AddSeconds(2);
        }
        var currentIds = snapshot.Workspaces.SelectMany(w => w.Windows).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        restored.UnionWith(fresh);
        restored.IntersectWith(currentIds);
        pinned.IntersectWith(currentIds);
        floatedByCycle.IntersectWith(currentIds);
        if (activeConfigRunning && (fresh.Count > 0 || DateTime.UtcNow >= nextArrange))
        {
            foreach (var workspace in selected)
            {
                var saved = layouts.Find(workspace, mapping);
                if (saved?.Style is not { } style || workspace.Windows.Any(w => w.ActiveDrag != null)) continue;
                var before = previous?.Workspaces.FirstOrDefault(w => w.Container.Id == workspace.Container.Id);
                if (style == "floating")
                {
                    bool changed = false;
                    foreach (var w in workspace.Windows.Where(w => w.State?.Type == "tiling" &&
                        (fresh.Contains(w.Id) || before != null && !before.Windows.Any(old => old.Id == w.Id))))
                    {
                        await Float(client, w, floatedByCycle);
                        changed = true;
                    }
                    if (changed) snapshot = await client.Snapshot();
                    continue;
                }
                if (!GlazeTiling.Master(style)) continue;
                var tile = (saved.Tile ?? new()).Change(null);
                var order = GlazeTiling.Order(workspace.Container, style, tile);
                var target = GlazeTiling.Layout(order, style, tile);
                bool applyRatio = GlazeTiling.NeedsRatio(workspace.Container, target, before?.Container, fresh);
                if (!applyRatio && GlazeTiling.Plan(workspace.Container, target) == null) continue;
                nextArrange = DateTime.UtcNow.AddSeconds(3);
                if (await GlazeTiling.Arrange(client, workspace, target, applyRatio)) snapshot = await client.Snapshot();
                nextArrange = DateTime.UtcNow.AddMilliseconds(100);
            }
        }
        return snapshot;
    }

    async Task Tick()
    {
        if (disposed || endingSession || waiting != 0 || PopupVisible || !Enabled || DateTime.UtcNow < nextConnect || !gate.Wait(0)) return;
        try
        {
            dirty = false;
            if (watcher == null || watcher.IsCompleted)
            {
                subscription?.Dispose();
                subscription = new();
                watcher = Watch(subscription.Token);
            }
            if (!Running && DateTime.UtcNow >= nextHelperAttempt)
            {
                nextHelperAttempt = DateTime.UtcNow.AddSeconds(5);
                StartHelper();
            }
            if ((connection?.Connected != true || DateTime.UtcNow >= nextProcessCheck) && !await Task.Run(GlazeRunning))
            {
                Disconnect(); timer.Interval = 350;
                shortcutsReady = syncReady = false; activeConfigRunning = false; latest = null;
                if (helperFollowsCursor) StopHelper();
                StopBar();
                Status = "GlazeWM は停止中です。"; nextConnect = DateTime.UtcNow.AddSeconds(2); return;
            }
            if (DateTime.UtcNow >= nextProcessCheck) nextProcessCheck = DateTime.UtcNow.AddSeconds(2);
            var client = await Client();
            if (await client.Paused())
            {
                shortcutsReady = syncReady = false;
                Status = reloadPending ? "一時停止中。再開時に設定を反映します。" : "GlazeWM 一時停止中";
                return;
            }
            if (reloadPending)
            {
                await client.Command("wm-reload-config");
                reloadPending = false;
            }
            var snapshot = await client.Snapshot();
            if (activeConfigRunning && Options.ZebarEnabled && UpdateBarInset(snapshot))
            {
                reloadPending = true;
                await client.Command("wm-reload-config");
                reloadPending = false;
                snapshot = await client.Snapshot();
            }
            managedWindows = snapshot.Displayed.SelectMany(w => w.Windows).Where(w => w.State?.Type != "minimized")
                .Select(w => (nint)w.Handle).ToHashSet();
            bool ready = activeConfigRunning && !await client.InBindingMode();
            if (ready && !shortcutsReady && Options.PrioritizeShortcuts) owner.GlobalHotkeys?.RefreshPriority();
            shortcutsReady = ready;
            if (waiting != 0) { dirty = true; return; }
            await UpdateTitleBars(client, snapshot);
            Dictionary<nint, Guid>? membership = null;
            if (syncConfigured)
            {
                if (!VirtualDesktopControl.WritesAllowed) { syncReady = false; Status = "仮想デスクトップの変更操作が利用できません。"; return; }
                // A monitor disconnect can leave an active workspace on a
                // different monitor even after a config reload. Rebuild the
                // WM once using the current binding indices.
                var currentMonitors = CurrentMonitors(snapshot);
                bool wrongMonitor = snapshot.Workspaces.Any(w => mapping.TryGetValue(w.Name, out var configured) &&
                    !configured.Monitor.Equals(w.Monitor.MonitorDevice, StringComparison.OrdinalIgnoreCase));
                if ((wrongMonitor || !monitors.SequenceEqual(currentMonitors)) && DateTime.UtcNow - lastTopologyRestart > TimeSpan.FromSeconds(15))
                {
                    var native = await ReadDesktops(true);
                    if (!mouseMode && Options.AutoSaveLayouts)
                        layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
                    var workspaces = GlazeProfile.Workspaces(native.Desktops, currentMonitors);
                    WriteConfig(Options, workspaces);
                    syncReady = false;
                    await ExitGlaze(client);
                    Disconnect(); timer.Interval = 350;
                    StartGlaze(FindGlaze());
                    mapping = workspaces.ToDictionary(w => w.Name, StringComparer.Ordinal);
                    monitors = currentMonitors; desktops = native;
                    lastTopologyRestart = DateTime.UtcNow;
                    ResetObservation();
                    Status = "モニター構成の同期を再初期化しています。";
                    return;
                }
                if (!snapshot.Workspaces.Any(w => mapping.ContainsKey(w.Name)))
                {
                    syncReady = false; activeConfigRunning = false; syncConfigured = false;
                    if (helperFollowsCursor) StartHelper();
                    StopBar(); mapping.Clear(); ResetObservation();
                    Status = "別の GlazeWM 設定が起動中です。専用設定から適用してください。"; return;
                }
                (snapshot, membership) = await Synchronize(client, snapshot, await ReadDesktops());
            }
            else syncReady = false;
            var previous = latest;
            latest = snapshot;
            if (activeConfigRunning && !syncConfigured && !Options.SyncDesktops) Status = "補助ツール有効";
            if (waiting != 0) { dirty = true; return; }
            try { await UpdateLayouts(client, snapshot, previous, membership); }
            catch (Exception e) { Status += " / 配置: " + e.Message; Trace.WriteLine(e.Message); }
            PublishBar();
        }
        catch (Exception e)
        {
            shortcutsReady = syncReady = false; Status = e.Message; Trace.WriteLine(e.Message);
            nextConnect = DateTime.UtcNow.AddSeconds(1);
            // Refresh native/Glaze observations before attempting further mutations.
            observed.Clear(); synchronizedDesktop = Guid.Empty; lastFocused = null;
            nextDesktopRead = DateTime.MinValue;
        }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    internal void ValidateGlobals(ShortcutSettings next)
    {
        if (!activeConfigRunning) return;
        var keys = ShortcutSettings.Bindings.Where(b => b.Global && owner.Shortcuts[b.Id] != next[b.Id])
            .Select(b => next[b.Id]).Concat(next.TargetKeys.Where(p => owner.Shortcuts.TargetKeys.GetValueOrDefault(p.Key) != p.Value)
                .Select(p => p.Value)).Where(k => k != Keys.None);
        foreach (var key in keys)
            if (GlazeShortcuts.Extras.ContainsKey(key) || bindings.Any(r => r.Mode == "" &&
                !GlazeShortcuts.Shared(key, r, next) && r.Keys.Any(k => GlazeShortcuts.TryParse(k) == key)))
                throw new ArgumentException($"{ShortcutSettings.Format(key)} は GlazeWM で使用中です。先にキー設定で解除してください。");
    }

    internal bool IsShortcut(Keys chord)
    {
        if (!shortcutsReady) return false;
        if (chord == GlazeShortcuts.Help) return true;
        if (!shortcuts.TryGetValue(chord, out var commands)) return false;
        if (commands is [var action] && action.StartsWith("wt-", StringComparison.Ordinal))
        {
            if (action is "wt-windows" or "wt-run" or "wt-palette" or "wt-mouse" or "wt-create" or "wt-rename" or "wt-delete"
                or "wt-focus-next" or "wt-focus-prev") return true;
            return managedWindows.Contains(WorkspaceDesktop.Foreground);
        }
        return !syncConfigured || syncReady || !commands.Any(GlazeProfile.IsWorkspaceCommand);
    }

    internal void ShowHelp() => GlazeEditor.ToggleHelp(owner,
        bindings.Length == 0 ? GlazeShortcuts.Prepare(ReadProfile(), owner.Shortcuts).Bindings : bindings, CurrentStyle);

    sealed class FocusBatch { internal long Latest; }
    FocusBatch? pendingFocus;
    int waiting;
    internal async void HandleShortcut(Keys chord)
    {
        // Only supersede consecutive pending absolute focus requests. A move,
        // relative step or macro forms a barrier and retains its place in FIFO.
        bool absolute = syncConfigured && shortcuts.TryGetValue(chord, out var binding) &&
            binding is [var single] && single.StartsWith("focus --workspace ", StringComparison.Ordinal);
        if (!absolute) pendingFocus = null;
        var batch = absolute ? pendingFocus ??= new FocusBatch() : null;
        long ticket = batch == null ? 0 : ++batch.Latest;
        waiting++;
        await gate.WaitAsync();
        waiting--;
        try
        {
            if (batch != null && ticket != batch.Latest) return;
            if (disposed || !IsShortcut(chord)) return;
            if (chord == GlazeShortcuts.Help) { ShowHelp(); return; }
            var client = await Client();
            if (await client.Paused() || await client.InBindingMode()) return;
            if (!shortcuts.TryGetValue(chord, out var commands)) return;
            if (commands is [var action] && action.StartsWith("wt-", StringComparison.Ordinal))
            {
                await RunAction(client, action[3..]);
                return;
            }
            string? subject = null;
            foreach (string command in commands)
            {
                if (syncConfigured && GlazeProfile.IsWorkspaceCommand(command))
                {
                    if (syncReady && VirtualDesktopControl.WritesAllowed) await DesktopCommand(client, command);
                }
                else
                {
                    subject = await client.Command(command, subject);
                    if (command.StartsWith("wm-enable-binding-mode ", StringComparison.Ordinal)) shortcutsReady = false;
                }
            }
        }
        catch (Exception e) { Status = e.Message; Trace.WriteLine(e.Message); LayoutChanged?.Invoke(e.Message); }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    async Task DesktopCommand(GlazeClient client, string command)
    {
        var native = await ReadDesktops(true);
        var snapshot = await client.Snapshot();
        int index = Array.IndexOf(native.Desktops, native.Current);
        var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) return;
        Guid target;
        if (words[1] == "--workspace")
        {
            if (words.Length < 3 || !int.TryParse(words[2].Trim('\'', '"'), out int number) || number is < 1 or > 9) return;
            int wanted = number - 1;
            if (wanted >= native.Desktops.Length)
            {
                // Numbered workspaces create corresponding Windows desktops
                // on demand. Never remove a native desktop automatically.
                for (int i = native.Desktops.Length; i <= wanted; i++) await VirtualDesktopControl.CreateAsync();
                native = await ReadDesktops(true);
                await UpdateConfig(client, native, CurrentMonitors(snapshot));
            }
            target = native.Desktops[wanted];
        }
        else if (words[1] == "--recent-workspace") target = recentDesktop;
        else
        {
            if (!words[1].StartsWith("--next-") && !words[1].StartsWith("--prev-")) return;
            var choices = words[1].Contains("active-workspace", StringComparison.Ordinal)
                ? native.Desktops.Where(d => d == native.Current || snapshot.Workspaces.Any(w =>
                    mapping.TryGetValue(w.Name, out var mapped) && mapped.Desktop == d && w.Windows.Any())).ToArray()
                : native.Desktops;
            index = Array.IndexOf(choices, native.Current);
            target = choices[(index + (words[1].StartsWith("--next-", StringComparison.Ordinal) ? 1 : choices.Length - 1)) % choices.Length];
        }
        await ChangeDesktop(client, snapshot, native, target, words[0] == "move");
    }

    async Task ChangeDesktop(GlazeClient client, GlazeSnapshot snapshot, DesktopSnapshot native, Guid target, bool move, GlazeWorkspace? barSource = null)
    {
        if (!native.Desktops.Contains(target) || target == native.Current) return;
        if (move)
        {
            var workspace = barSource ?? snapshot.Focused;
            var window = workspace?.Windows.FirstOrDefault(w => w.HasFocus);
            if (workspace == null || window == null || pinned.Contains(window.Id) || (barSource == null && (nint)window.Handle != WorkspaceDesktop.Foreground)) return;
            var identity = WorkspaceDesktop.Identity((nint)window.Handle);
            var destination = Target(target, workspace.Monitor.MonitorDevice);
            if (identity == null || destination == null || !WorkspaceDesktop.InDesktop(identity, native.Current)) return;
            await VirtualDesktopControl.MoveAsync(identity, target);
            await client.Command("move --workspace " + destination.Name, window.Id);
        }
        else
        {
            if (!mouseMode && Options.AutoSaveLayouts)
                layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
            await VirtualDesktopControl.SwitchAsync(target);
            native = await ReadDesktops(true);
        }
        (latest, _) = await Synchronize(client, await client.Snapshot(), native, captured: !move);
    }

    string Style(GlazeWorkspace workspace)
    {
        var style = layouts.Find(workspace, mapping)?.Style;
        return style != null && (GlazeTiling.Master(style) || style == "floating" &&
            !workspace.Windows.Any(w => w.State?.Type == "tiling")) ? style : GlazeTiling.Actual(workspace);
    }
    internal string CurrentStyle => mouseMode ? "マウス操作" : latest?.Focused is { } current ? GlazeTiling.Styles[Style(current)] : "未取得";
    internal event Action<string>? LayoutChanged;

    string LayoutLabel(GlazeWorkspace workspace)
    {
        string style = Style(workspace);
        if (!GlazeTiling.Master(style)) return GlazeTiling.Styles[style];
        var settings = layouts.Find(workspace, mapping)?.Tile ?? new();
        return $"{GlazeTiling.Styles[style]}  主窓 {settings.Masters} / {settings.Columns} 列 / {settings.Ratio:P0}";
    }
    internal Scope[] Scopes() => latest?.Displayed.Select(w => new Scope(w.Container.Id,
        $"{w.Container.DisplayName ?? w.Name} — {w.Monitor.MonitorDevice}  /  {LayoutLabel(w)}",
        layouts.Find(w, mapping) is { } saved ? saved.SavedAt.ToString("MM/dd HH:mm:ss") : "未保存")).ToArray() ?? [];

    internal async Task SaveLayout(string? id, bool restore)
    {
        await gate.WaitAsync();
        try
        {
            var client = await Client();
            var snapshot = await client.Snapshot();
            var selected = snapshot.Displayed.Where(w => id == null || w.Container.Id == id).ToArray();
            if (selected.Length == 0) throw new InvalidOperationException("表示中のワークスペースがありません。");
            var ids = mapping.Count > 0 ? await NativeIds(snapshot) : new Dictionary<nint, Guid>();
            if (restore)
            {
                int count = 0;
                foreach (var workspace in selected) count += await layouts.Restore(client, workspace, mapping, ids);
                if (count == 0) throw new InvalidOperationException("復元できる保存済みウィンドウがありません。");
            }
            else layouts.Capture(selected, mapping, ids, automatic: false);
            latest = await client.Snapshot();
            nextCapture = DateTime.UtcNow.AddSeconds(3);
        }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    internal async Task SetLayout(string? id, string direction)
    {
        if (!GlazeTiling.Styles.ContainsKey(direction)) throw new ArgumentException(nameof(direction));
        await gate.WaitAsync();
        try
        {
            var client = await Client();
            if (await client.Paused()) throw new InvalidOperationException("GlazeWM の一時停止を解除してください。");
            await ChangeLayout(client, await client.Snapshot(), id, direction, false);
        }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    readonly HashSet<string> floatedByCycle = [];
    async Task ChangeLayout(GlazeClient client, GlazeSnapshot snapshot, string? id, string direction, bool cycling, string? action = null, string? focused = null)
    {
        if (mouseMode) throw new InvalidOperationException("マウスモードを解除してください。");
        var selected = snapshot.Displayed.Where(w => id == null || w.Container.Id == id).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("表示中のワークスペースがありません。");
        floatedByCycle.IntersectWith(snapshot.Workspaces.SelectMany(w => w.Windows).Select(w => w.Id));
        foreach (var workspace in selected)
        {
            if (workspace.Windows.Any(w => w.ActiveDrag != null)) continue;
            var old = layouts.Find(workspace, mapping);
            var previous = GlazeTiling.Measure(workspace.Container, old?.Style, (old?.Tile ?? new()).Change(null));
            var tile = previous.Change(action);
            bool tileAll = !cycling || !workspace.Windows.Any(w => w.State?.Type == "tiling" || floatedByCycle.Contains(w.Id));
            bool changed = false;
            foreach (var window in workspace.Windows)
            {
                if (direction == "floating" && window.State?.Type == "tiling")
                {
                    await Float(client, window, floatedByCycle);
                    changed = true;
                }
                else if (direction != "floating" && window.State?.Type == "floating" &&
                    (tileAll || floatedByCycle.Contains(window.Id)))
                {
                    await client.Command("set-tiling", window.Id);
                    floatedByCycle.Remove(window.Id);
                    changed = true;
                }
            }
            if (changed) snapshot = await client.Snapshot();
            var current = snapshot.Displayed.FirstOrDefault(w => w.Container.Id == workspace.Container.Id);
            if (current == null) continue;
            if (direction != "floating")
            {
                var order = GlazeTiling.Order(current.Container, Style(workspace), previous);
                if (action?.StartsWith("swap-") == true &&
                    !GlazeTiling.Swap(order, focused!, action)) return;
                var target = GlazeTiling.Layout(order, direction, tile);
                if (await GlazeTiling.Arrange(client, current, target, action == "reset" || direction != old?.Style ||
                    action is "masters-more" or "masters-less" or "columns-more" or "columns-less"))
                    snapshot = await client.Snapshot();
            }
            var updated = snapshot.Displayed.Where(w => w.Container.Id == workspace.Container.Id);
            var nativeIds = mapping.Count > 0 ? await NativeIds(snapshot) : new Dictionary<nint, Guid>();
            layouts.Capture(updated, mapping, nativeIds, automatic: false, style: direction, tile: tile);
        }
        latest = snapshot;
        nextCapture = DateTime.UtcNow.AddSeconds(3);
        PublishBar();
        LayoutChanged?.Invoke(GlazeTiling.Styles[direction]);
    }

    internal async Task Stop()
    {
        await gate.WaitAsync();
        try
        {
            shortcutsReady = syncReady = false;
            GlazeEditor.CloseHelp();
            StopBar();
            if (mouseMode && GlazeRunning())
            {
                var active = await Client();
                await ToggleMouse(active, await active.Snapshot());
            }
            // Restore the independent configuration before stopping the
            // sync coordinator. Native desktops and window membership stay.
            if (syncConfigured && GlazeRunning())
            {
                var client = await Client();
                if (await client.Paused()) throw new InvalidOperationException("GlazeWM の一時停止を解除してから連携を停止してください。");
                if (Options.AutoSaveLayouts)
                {
                    var snapshot = await client.Snapshot();
                    layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
                }
                WriteConfig(Options, null, useHelper: false);
                await ExitGlaze(client);
                Disconnect(); timer.Interval = 350;
                StartGlaze(FindGlaze());
            }
            else if (activeConfigRunning && GlazeRunning())
            {
                var client = await Client();
                WriteConfig(Options, null, useHelper: false);
                await client.Command("wm-reload-config");
            }
            mouseFloats.Clear(); mouseMode = false;
            Disconnect(); timer.Interval = 350;
            File.Delete(EnabledPath);
            StopHelper();
            activeConfigRunning = syncConfigured = false; mapping.Clear(); ResetObservation();
            Status = "停止中";
        }
        finally { gate.Release(); if (dirty) Invalidate(); }
    }

    void StopHelper()
    {
        if (helper == null) return;
        using (helper)
        {
            try { if (!helper.HasExited) { helper.Kill(); helper.WaitForExit(3000); } }
            catch (InvalidOperationException) { }
        }
        helper = null;
    }

    public void Dispose()
    {
        disposed = true; StopBar(waitForRestore: true); wake.Dispose(); Disconnect(); savedLayouts?.Flush(); shortcutsReady = syncReady = false; timer.Dispose(); StopHelper();
        GlazeEditor.CloseHelp();
        GlazeSettings.Current?.Dispose();
    }
}
