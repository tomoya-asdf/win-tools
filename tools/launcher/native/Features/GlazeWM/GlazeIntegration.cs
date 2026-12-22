using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;

namespace WinTools;

// Resident owns the single Glaze IPC coordinator and Rust helper. The
// generated active config is separate from the user's editable profile.
sealed class GlazeIntegration : IDisposable
{
    internal const string HelperName = "wintools-glazewm.exe";
    internal const string ConfigName = "WinTools.GlazeWM.yaml";
    static string EnabledPath => Path.Combine(Program.UserDir, "GlazeWM.enabled");
    static string OptionsPath => Path.Combine(Program.UserDir, "GlazeWM.Settings.json");
    static string UserConfig => Path.Combine(Program.UserDir, ConfigName);
    static string ActiveConfig => Path.Combine(Program.UserDir, "WinTools.GlazeWM.Active.yaml");
    static string HelperPath => Path.Combine(Program.SupportDir, HelperName);
    readonly System.Windows.Forms.Timer timer = new() { Interval = 350 };
    readonly SemaphoreSlim gate = new(1);
    readonly GlazeLayouts layouts = new();
    Process? helper;
    bool disposed, activeConfigRunning, syncConfigured, applyTitleBars;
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

    internal GlazeIntegration()
    {
        try
        {
            Options = File.Exists(OptionsPath)
                ? JsonSerializer.Deserialize<GlazeProfile.Options>(File.ReadAllText(OptionsPath), Program.Json) ?? new()
                : GlazeProfile.Defaults(File.ReadAllText(File.Exists(UserConfig) ? UserConfig : Path.Combine(Program.SupportDir, ConfigName)));
        }
        catch (Exception e) { Trace.WriteLine(e.Message); Options = new(); }
        timer.Tick += async (_, _) => await Tick();
    }

    internal async void Restore()
    {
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

    static bool GlazeRunning()
    {
        using var current = Process.GetCurrentProcess();
        bool running = false;
        foreach (var process in Process.GetProcessesByName("glazewm"))
            using (process)
                try { running |= !process.HasExited && process.SessionId == current.SessionId; }
                catch (InvalidOperationException) { }
        return running;
    }

    static GlazeProfile.Monitor[] ScreenMonitors() => Screen.AllScreens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)
        .Select((screen, index) => new GlazeProfile.Monitor(screen.DeviceName, index)).ToArray();
    static GlazeProfile.Monitor[] CurrentMonitors(GlazeSnapshot snapshot) => snapshot.Monitors
        .OrderBy(m => m.X).ThenBy(m => m.Y).Select((m, index) => new GlazeProfile.Monitor(m.MonitorDevice, index)).ToArray();

    void WriteConfig(GlazeProfile.Options options, GlazeProfile.Workspace[]? workspaces)
    {
        string yaml = GlazeProfile.Render(File.ReadAllText(PrepareConfig()), options, workspaces);
        if (!File.Exists(ActiveConfig) || File.ReadAllText(ActiveConfig) != yaml)
            AtomicFile.Write(ActiveConfig, yaml);
    }

    internal void OpenConfig() => Program.Open(PrepareConfig());
    internal void OpenActiveConfig() => Program.Open(ActiveConfig);
    internal async Task Apply(GlazeProfile.Options options, bool explicitApply = true)
    {
        await gate.WaitAsync();
        try
        {
            if (disposed) return;
            if (!File.Exists(HelperPath)) throw new FileNotFoundException("GlazeWM 補助ツールを含む最新の配布 ZIP を展開してください。", HelperPath);
            string executable = FindGlaze();
            bool synchronize = options.SyncDesktops && await VirtualDesktopControl.EnsureAsync() && VirtualDesktopControl.WritesAllowed;
            if (options.SyncDesktops && !synchronize && explicitApply)
                throw new InvalidOperationException("仮想デスクトップの変更操作が利用できません。互換性確認・試験操作の許可を行うか、同期を解除してください。");
            syncReady = false;
            var previousMapping = mapping;
            monitors = ScreenMonitors();
            desktops = synchronize ? await VirtualDesktopControl.SnapshotAsync() : null;
            var workspaces = desktops != null ? GlazeProfile.Workspaces(desktops.Desktops, monitors) : null;
            var nextMapping = workspaces?.ToDictionary(w => w.Name, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
            WriteConfig(options, workspaces);

            // When an older profile or independent GlazeWM is running,
            // explicitly applying the dedicated settings restarts it using
            // the generated path. Ordinary title-bar edits can reload in place.
            bool running = GlazeRunning();
            bool recognized = false;
            if (running)
            {
                using var client = await GlazeClient.Connect();
                var snapshot = await client.Snapshot();
                bool alreadyMapped = synchronize && snapshot.Workspaces.Any(w => nextMapping.ContainsKey(w.Name));
                recognized = activeConfigRunning && syncConfigured == synchronize || alreadyMapped;
                if (recognized)
                    await client.Command("wm-reload-config");
                else if (explicitApply)
                {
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
                    running = false;
                }
                // A running instance from another config can be left in
                // place during login; the settings window can apply ours.
            }
            if (!running)
            {
                StartGlaze(executable);
                recognized = true;
            }
            activeConfigRunning = recognized;
            syncConfigured = synchronize && recognized;
            mapping = syncConfigured ? nextMapping : new(StringComparer.Ordinal);
            applyTitleBars = explicitApply && Options.HideTitleBars != options.HideTitleBars;
            Options = options;
            NativeSettings.Atomic(OptionsPath, JsonSerializer.Serialize(Options, new JsonSerializerOptions { WriteIndented = true }));
            NativeSettings.Atomic(EnabledPath, "enabled");
            StartHelper();
            ResetObservation(keepRestored: running && recognized);
            Status = syncConfigured ? "仮想デスクトップ同期の初期化中…" :
                synchronize ? "GlazeWM が別の設定で起動中です。専用設定で「適用・起動」を選択してください。" :
                options.SyncDesktops ? "補助ツール有効。仮想デスクトップの互換性確認・試験操作の許可が必要です。" : "補助ツール有効";
            timer.Start();
        }
        finally { gate.Release(); }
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
        observed.Clear(); if (!keepRestored) restored.Clear(); synchronizedDesktop = Guid.Empty;
        lastFocused = null; latest = null; nextDesktopRead = DateTime.MinValue;
        nextCapture = DateTime.UtcNow.AddSeconds(2);
    }

    void StartHelper()
    {
        if (Running) return;
        helper?.Dispose();
        var start = new ProcessStartInfo(HelperPath) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--parent");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        helper = Process.Start(start) ?? throw new IOException("GlazeWM 補助ツールを起動できません。");
    }

    static Task<Dictionary<nint, Guid>> NativeIds(GlazeSnapshot snapshot) =>
        Task.Run(() => WorkspaceDesktop.DesktopIds(snapshot.Workspaces.SelectMany(w => w.Windows).Select(w => (nint)w.Handle).Distinct()));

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

    async Task<GlazeSnapshot> Synchronize(GlazeClient client, GlazeSnapshot snapshot, DesktopSnapshot native)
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
            if (Options.AutoSaveLayouts && latest != null && synchronizedDesktop != Guid.Empty)
                layouts.Capture(latest.Displayed, mapping, await NativeIds(latest), automatic: true);
            if (synchronizedDesktop != Guid.Empty && synchronizedDesktop != native.Current) recentDesktop = synchronizedDesktop;
            nextCapture = DateTime.UtcNow.AddSeconds(2);
        }
        var ids = await NativeIds(snapshot);
        bool moved = false;
        foreach (var workspace in snapshot.Workspaces)
        {
            mapping.TryGetValue(workspace.Name, out var currentGroup);
            foreach (var window in workspace.Windows)
            {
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
        if (PopupVisible) { syncReady = false; return snapshot; }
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
                !ids.TryGetValue((nint)window.Handle, out var desktop) || !native.Desktops.Contains(desktop) ||
                Target(desktop, w.Monitor.MonitorDevice)?.Name == w.Name));
        Status = syncReady ? $"同期中: Windows デスクトップ {Array.IndexOf(native.Desktops, native.Current) + 1} / {native.Desktops.Length}" :
            "同期調整中: 各モニターのワークスペースを確認しています。";
        return final;
    }

    async Task UpdateLayouts(GlazeClient client, GlazeSnapshot snapshot)
    {
        var windows = snapshot.Displayed.SelectMany(w => w.Windows).ToArray();
        var ids = mapping.Count > 0 ? await NativeIds(snapshot) : new Dictionary<nint, Guid>();
        var fresh = windows.Select(w => w.Id).Where(id => !restored.Contains(id)).ToHashSet(StringComparer.Ordinal);
        if (Options.RestoreLayouts && fresh.Count > 0)
        {
            foreach (var workspace in snapshot.Displayed)
                await layouts.Restore(client, workspace, mapping, ids, fresh);
            nextCapture = DateTime.UtcNow.AddSeconds(2);
        }
        foreach (var window in windows) restored.Add(window.Id);
        var currentIds = snapshot.Workspaces.SelectMany(w => w.Windows).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        restored.IntersectWith(currentIds);
        if (Options.AutoSaveLayouts && DateTime.UtcNow >= nextCapture)
        {
            layouts.Capture(snapshot.Displayed, mapping, ids, automatic: true);
            nextCapture = DateTime.UtcNow.AddSeconds(3);
        }
    }

    async Task Tick()
    {
        if (disposed || PopupVisible || !Enabled || DateTime.UtcNow < nextConnect || !gate.Wait(0)) return;
        try
        {
            if (!Running && DateTime.UtcNow >= nextHelperAttempt)
            {
                nextHelperAttempt = DateTime.UtcNow.AddSeconds(5);
                StartHelper();
            }
            if (!await Task.Run(GlazeRunning))
            {
                syncReady = false; activeConfigRunning = false; latest = null;
                Status = "GlazeWM は停止中です。"; nextConnect = DateTime.UtcNow.AddSeconds(2); return;
            }
            using var client = await GlazeClient.Connect();
            if (await client.Paused()) { syncReady = false; Status = "GlazeWM 一時停止中"; return; }
            var snapshot = await client.Snapshot();
            if (applyTitleBars)
            {
                applyTitleBars = false;
                string visibility = Options.HideTitleBars ? "hidden" : "shown";
                foreach (var window in snapshot.Workspaces.SelectMany(w => w.Windows))
                    try { await client.Command("set-title-bar-visibility " + visibility, window.Id); }
                    catch (InvalidOperationException e) { Trace.WriteLine(e.Message); }
            }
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
                    if (Options.AutoSaveLayouts)
                        layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
                    var workspaces = GlazeProfile.Workspaces(native.Desktops, currentMonitors);
                    WriteConfig(Options, workspaces);
                    syncReady = false;
                    await ExitGlaze(client);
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
                    mapping.Clear(); ResetObservation();
                    Status = "別の GlazeWM 設定が起動中です。専用設定から適用してください。"; return;
                }
                snapshot = await Synchronize(client, snapshot, await ReadDesktops());
            }
            else syncReady = false;
            latest = snapshot;
            try { await UpdateLayouts(client, snapshot); }
            catch (Exception e) { Status += " / 配置: " + e.Message; Trace.WriteLine(e.Message); }
            if (!syncConfigured && !Options.SyncDesktops) Status = "補助ツール有効";
        }
        catch (Exception e)
        {
            syncReady = false; Status = e.Message; Trace.WriteLine(e.Message);
            nextConnect = DateTime.UtcNow.AddSeconds(1);
            // Refresh native/Glaze observations before attempting further mutations.
            observed.Clear(); synchronizedDesktop = Guid.Empty; lastFocused = null;
            nextDesktopRead = DateTime.MinValue;
        }
        finally { gate.Release(); }
    }

    internal bool IsShortcut(Keys chord)
    {
        if (!syncReady) return false;
        Keys key = chord & Keys.KeyCode, modifiers = chord & ~Keys.KeyCode;
        return key is >= Keys.D1 and <= Keys.D9 && (modifiers == Keys.Alt || modifiers == (Keys.Alt | Keys.Shift)) ||
            key is Keys.Left or Keys.Right && (modifiers == Keys.Alt || modifiers == ShortcutSettings.WinModifier) ||
            key == Keys.Escape && modifiers == Keys.Alt;
    }

    internal async void HandleShortcut(Keys chord)
    {
        await gate.WaitAsync();
        try
        {
            if (disposed || !syncConfigured || !VirtualDesktopControl.WritesAllowed) return;
            using var client = await GlazeClient.Connect();
            if (await client.Paused()) return;
            var native = await ReadDesktops(true);
            var snapshot = await client.Snapshot();
            int index = Array.IndexOf(native.Desktops, native.Current);
            Keys key = chord & Keys.KeyCode, modifiers = chord & ~Keys.KeyCode;
            Guid target;
            if (key is >= Keys.D1 and <= Keys.D9)
            {
                int wanted = (int)key - (int)Keys.D1;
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
            else if (key == Keys.Escape) target = recentDesktop;
            else
            {
                var choices = modifiers == ShortcutSettings.WinModifier
                    ? native.Desktops.Where(d => d == native.Current || snapshot.Workspaces.Any(w =>
                        mapping.TryGetValue(w.Name, out var mapped) && mapped.Desktop == d && w.Windows.Any())).ToArray()
                    : native.Desktops;
                index = Array.IndexOf(choices, native.Current);
                target = choices[(index + (key == Keys.Right ? 1 : choices.Length - 1)) % choices.Length];
            }
            if (!native.Desktops.Contains(target) || target == native.Current) return;
            if (modifiers == (Keys.Alt | Keys.Shift))
            {
                var workspace = snapshot.Focused;
                var window = workspace?.Windows.FirstOrDefault(w => w.HasFocus);
                if (workspace == null || window == null || (nint)window.Handle != WorkspaceDesktop.Foreground) return;
                var identity = WorkspaceDesktop.Identity((nint)window.Handle);
                var destination = Target(target, workspace.Monitor.MonitorDevice);
                if (identity == null || destination == null || !WorkspaceDesktop.InDesktop(identity, native.Current)) return;
                await VirtualDesktopControl.MoveAsync(identity, target);
                await client.Command("move --workspace " + destination.Name, window.Id);
            }
            else
            {
                if (Options.AutoSaveLayouts)
                    layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
                await VirtualDesktopControl.SwitchAsync(target);
                native = await ReadDesktops(true);
            }
            latest = await Synchronize(client, await client.Snapshot(), native);
        }
        catch (Exception e)
        {
            syncReady = false; Status = e.Message; Trace.WriteLine(e.Message);
            observed.Clear(); synchronizedDesktop = Guid.Empty; nextDesktopRead = DateTime.MinValue;
        }
        finally { gate.Release(); }
    }

    internal Scope[] Scopes() => latest?.Displayed.Select(w => new Scope(w.Container.Id,
        $"{w.Container.DisplayName ?? w.Name} — {w.Monitor.MonitorDevice}",
        layouts.Find(w, mapping) is { } saved ? saved.SavedAt.ToString("MM/dd HH:mm:ss") : "未保存")).ToArray() ?? [];

    internal async Task SaveLayout(string? id, bool restore)
    {
        await gate.WaitAsync();
        try
        {
            using var client = await GlazeClient.Connect();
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
        finally { gate.Release(); }
    }

    internal async Task SetLayout(string? id, string direction)
    {
        if (direction is not ("horizontal" or "vertical" or "floating")) throw new ArgumentException(nameof(direction));
        await gate.WaitAsync();
        try
        {
            using var client = await GlazeClient.Connect();
            var snapshot = await client.Snapshot();
            var selected = snapshot.Displayed.Where(w => id == null || w.Container.Id == id).ToArray();
            if (selected.Length == 0) throw new InvalidOperationException("表示中のワークスペースがありません。");
            foreach (var workspace in selected)
            {
                foreach (var window in workspace.Windows.Where(w => w.State?.Type is "tiling" or "floating"))
                {
                    if (direction == "floating" && window.State?.Type == "tiling")
                        await client.Command($"set-floating --centered=false --x-pos {window.X} --y-pos {window.Y} --width {window.Width}px --height {window.Height}px", window.Id);
                    else if (direction != "floating" && window.State?.Type == "floating")
                        await client.Command("set-tiling", window.Id);
                }
                if (direction != "floating") await client.Command("set-tiling-direction " + direction, workspace.Container.Id);
            }
            latest = await client.Snapshot();
            var updated = latest.Displayed.Where(w => selected.Any(s => s.Container.Id == w.Container.Id));
            var nativeIds = mapping.Count > 0 ? await NativeIds(latest) : new Dictionary<nint, Guid>();
            layouts.Capture(updated, mapping, nativeIds, automatic: false);
            nextCapture = DateTime.UtcNow.AddSeconds(3);
        }
        finally { gate.Release(); }
    }

    internal async Task Stop()
    {
        await gate.WaitAsync();
        try
        {
            syncReady = false;
            // Restore the independent configuration before stopping the
            // sync coordinator. Native desktops and window membership stay.
            if (syncConfigured && GlazeRunning())
            {
                using var client = await GlazeClient.Connect();
                if (Options.AutoSaveLayouts)
                {
                    var snapshot = await client.Snapshot();
                    layouts.Capture(snapshot.Displayed, mapping, await NativeIds(snapshot), automatic: true);
                }
                WriteConfig(Options, null);
                await ExitGlaze(client);
                StartGlaze(FindGlaze());
            }
            File.Delete(EnabledPath);
            StopHelper();
            syncConfigured = false; mapping.Clear(); ResetObservation();
            Status = "停止中";
        }
        finally { gate.Release(); }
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
        disposed = true; syncReady = false; timer.Dispose(); StopHelper();
        GlazeSettings.Current?.Dispose();
    }
}
