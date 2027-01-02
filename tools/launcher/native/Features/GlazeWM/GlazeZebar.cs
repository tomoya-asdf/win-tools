using System.Diagnostics;
using System.Text.Json;

namespace WinTools;

sealed partial class GlazeIntegration
{
    ZebarSession? bar;
    int barInset;
    DateTime barChanged;
    string[] independentTags = [];
    string barError = "";
    internal Action? OpenApps, OpenRun;
    bool endingSession;
    int recoveryGeneration;

    internal void EndSession()
    {
        endingSession = true;
        StopBar(waitForRestore: true, preserveInset: true);
    }

    // Windows may send both automatic and interactive resume notifications.
    // Wait for monitor enumeration to settle before re-opening our own preset.
    internal async void ResumeSession()
    {
        endingSession = false;
        if (disposed || !Options.ZebarEnabled || !activeConfigRunning) return;
        int ticket = ++recoveryGeneration;
        bool Pending() => ticket == recoveryGeneration && !disposed && !endingSession &&
            activeConfigRunning && Options.ZebarEnabled;
        bool first = true;
        foreach (int delay in new[] { 1500, 3000, 6000, 10000 })
        {
            await Task.Delay(delay);
            if (!Pending()) return;
            await gate.WaitAsync();
            try
            {
                if (!Pending()) return;
                if (!first && bar is { Running: true } && bar.ConnectedScreens >= Screen.AllScreens.Length)
                    return;

                first = false;
                // Zebar treats a preset as open even when just one monitor survives.
                // Close stale peers first so it recreates windows on every monitor.
                if (bar is { Active: true })
                {
                    bar.Close(waitForRestore: true);
                    bar = null;
                    await Task.Delay(500);
                    if (!Pending()) return;
                }
                await StartBar(true);
                nextDesktopRead = DateTime.MinValue;
                Invalidate();
            }
            catch (Exception e) { Trace.WriteLine(e.Message); }
            finally { gate.Release(); }
        }
    }
    internal string BarStatus => bar?.Status ?? (barError.Length > 0 ? barError : "オフ");

    async Task StartBar(bool reopen)
    {
        try
        {
            barError = "";
            if (bar is { Running: true })
            {
                bar.SetMode(Options.ZebarTaskbar);
                if (reopen && !bar.Active && ZebarSession.Executable() is { } exe) bar.Open(exe);
                return;
            }
            bar?.Dispose();
            bar = new ZebarSession(BarCommand, () =>
            {
                barChanged = DateTime.UtcNow;
                Invalidate();
            });
            await bar.Start(HelperPath, Options.ZebarTaskbar);
        }
        catch (Exception e)
        {
            barError = e.Message;
            bar?.Dispose();
            bar = null;
        }
    }

    void StopBar(bool waitForRestore = false, bool preserveInset = false)
    {
        recoveryGeneration++;
        calendar?.Close();
        windowMenu?.Close();
        bar?.Close(waitForRestore);
        bar = null;
        barError = "";
        if (!preserveInset) barInset = 0;
    }

    // GlazeWM has one outer gap for all monitors. Reserve only the maximum
    // shortfall, in logical pixels, after Zebar has docked all its windows.
    internal static int MissingBarHeight(GlazeContainer monitor)
    {
        if (monitor.WorkingRect == null) return 0;
        int dpi = monitor.Dpi > 0 ? monitor.Dpi : 96;
        int reserved = (int)Math.Round((monitor.WorkingRect.Top - monitor.Y) * 96d / dpi);
        return Math.Clamp(ZebarSession.Height - reserved, 0, ZebarSession.Height);
    }

    bool UpdateBarInset(GlazeSnapshot snapshot)
    {
        if (bar is { Active: true } && DateTime.UtcNow - barChanged < TimeSpan.FromSeconds(1)) return false;
        int inset = bar is { Active: true } && snapshot.Monitors.Length > 0
            ? snapshot.Monitors.Max(MissingBarHeight) : 0;
        if (barInset == inset) return false;
        int previous = barInset;
        barInset = inset;
        try { WriteConfig(Options, syncConfigured ? mapping.Values.ToArray() : null); }
        catch { barInset = previous; throw; }
        return true;
    }

    internal static string BarLabel(string style) => style switch
    {
        "left" => "主窓左", "right" => "主窓右", "up" => "主窓上", "down" => "主窓下",
        "floating" => "フロート", "mouse" => "マウス操作", _ => GlazeTiling.Styles[style]
    };

    IEnumerable<string> BarTags(GlazeWorkspace workspace) => syncConfigured
        ? mapping.Values.Where(w => w.Monitor.Equals(workspace.Monitor.MonitorDevice, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Name)
        : independentTags;

    void PublishBar()
    {
        if (bar is not { Active: true } || latest is not { } snapshot) return;
        var linked = syncConfigured ? layouts.Registrations() : null;
        var occupied = snapshot.Workspaces.Where(w => w.Windows.Any()).Select(w => w.Name).ToHashSet();
        bar.Publish(JsonSerializer.Serialize(snapshot.Displayed.Select(w =>
        {
            string style = mouseMode ? "mouse" : Style(w);
            return new
            {
                monitor = w.Monitor.MonitorDevice, workspace = w.Container.Id, style, label = BarLabel(style),
                tags = BarTags(w).Select((name, index) => new
                {
                    name, label = syncConfigured ? (index + 1).ToString() : name, active = name == w.Name,
                    linked = mapping.TryGetValue(name, out var mapped) && linked?.ContainsKey(mapped.Desktop) == true,
                    occupied = occupied.Contains(name)
                }),
                tasks = w.Windows.Select(t => new
                {
                    id = t.Id, title = string.IsNullOrWhiteSpace(t.Title) ? t.ProcessName : t.Title,
                    focused = t.HasFocus, minimized = t.State?.Type == "minimized"
                })
            };
        })));
    }

    sealed record BarRequest(string Action, string Workspace, string? Value);

    // Only fixed actions and identifiers validated against a fresh tree cross
    // this boundary. Never forward arbitrary strings to the shell or the WM.
    async void BarCommand(string json)
    {
        var session = bar;
        try
        {
            if (disposed || session is not { Active: true } ||
                JsonSerializer.Deserialize<BarRequest>(json, Program.Json) is not { } request) return;
            switch (request.Action)
            {
                case "apps": OpenApps?.Invoke(); return;
                case "settings": GlazeSettings.Show(owner); return;
                case "palette": owner.ShowCommandPalette?.Invoke(); return;
                case "calendar": Calendar(); return;
                case "power":
                    // The Windows dialog leaves the final action to the user.
                    if (Type.GetTypeFromProgID("Shell.Application") is { } shell)
                    {
                        dynamic desktop = Activator.CreateInstance(shell)!;
                        desktop.ShutdownWindows();
                    }
                    return;
                case "brighter": case "dimmer":
                    await AdjustBrightness(request.Action == "brighter" ? 2 : -2);
                    return;
                case "sound": Program.Open("ms-settings:sound"); return;
                case "display": Program.Open("ms-settings:display"); return;
                case "network": Program.Open("ms-settings:network-status"); return;
                case "performance": Program.Open(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")); return;
                case "windows": WindowMenu(request.Workspace); return;
                case "tasks": WorkspaceDesktop.OpenTaskView(); return;
            }
            if (!Guid.TryParse(request.Workspace, out _) || waiting > 3) return;
            waiting++;
            await gate.WaitAsync();
            waiting--;
            try
            {
                if (disposed || session != bar || !session.Active || !activeConfigRunning) return;
                var client = await Client();
                if (await client.Paused() || await client.InBindingMode()) return;
                var snapshot = await client.Snapshot();
                var workspace = snapshot.Displayed.FirstOrDefault(w => w.Container.Id == request.Workspace);
                if (workspace == null) return;
                if (request.Action is "next" or "prev" or "first")
                {
                    if (mouseMode) return;
                    var style = request.Action == "first" ? "floating" :
                        GlazeTiling.Next(Style(workspace), request.Action == "next" ? 1 : -1);
                    await ChangeLayout(client, snapshot, request.Workspace, style, true);
                }
                else if (request.Action is "tag" or "move" && request.Value is { } name && BarTags(workspace).Contains(name))
                {
                    bool move = request.Action == "move";
                    if (syncConfigured)
                    {
                        if (!syncReady || !VirtualDesktopControl.WritesAllowed || !mapping.TryGetValue(name, out var target)) return;
                        var native = await ReadDesktops(true);
                        if (native.Current == synchronizedDesktop)
                            await ChangeDesktop(client, snapshot, native, target.Desktop, move, workspace);
                    }
                    else if (!move) await client.Command("focus --workspace " + WorkspaceArgument(name), workspace.Container.Id);
                    else if (workspace.Windows.FirstOrDefault(w => w.HasFocus) is { } window)
                        await client.Command("move --workspace " + WorkspaceArgument(name), window.Id);
                }
                else if (request.Action is "task" or "focus" && Guid.TryParse(request.Value, out _) &&
                    workspace.Windows.FirstOrDefault(w => w.Id == request.Value) is { } task)
                {
                    if (task.State?.Type == "minimized") await client.Command("toggle-minimized", task.Id);
                    else if (request.Action == "task" && task.HasFocus)
                    {
                        await client.Command("set-minimized", task.Id);
                        return;
                    }
                    await client.Command("focus --container-id " + task.Id);
                }
            }
            finally { gate.Release(); Invalidate(); }
        }
        catch (Exception e) { Trace.WriteLine(e.Message); Status = "Zebar / " + e.Message; }
    }

    bool changingBrightness;
    async Task AdjustBrightness(int step)
    {
        if (changingBrightness) return;
        changingBrightness = true;
        try
        {
            // Only internal panels exposing the Windows brightness classes.
            await Task.Run(() =>
            {
                var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw new InvalidOperationException();
                dynamic locator = Activator.CreateInstance(type)!;
                dynamic wmi = locator.ConnectServer(".", @"root\WMI");
                var levels = new Dictionary<string, int>();
                foreach (dynamic item in wmi.ExecQuery("SELECT * FROM WmiMonitorBrightness WHERE Active=TRUE"))
                    levels[(string)item.InstanceName] = (int)item.CurrentBrightness;
                foreach (dynamic item in wmi.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                    if (levels.TryGetValue((string)item.InstanceName, out int current))
                        item.WmiSetBrightness(0, Math.Clamp(current + step, 0, 100));
            });
        }
        finally { changingBrightness = false; }
    }

    ContextMenuStrip? windowMenu;
    void WindowMenu(string workspace)
    {
        var source = latest?.Displayed.FirstOrDefault(w => w.Container.Id == workspace);
        if (source == null) return;
        windowMenu?.Close();
        var menu = windowMenu = new ContextMenuStrip { Font = owner.Font };
        foreach (var task in source.Windows)
        {
            string title = string.IsNullOrWhiteSpace(task.Title) ? task.ProcessName : task.Title;
            var item = new ToolStripMenuItem((task.State?.Type == "minimized" ? "▁ " : "") + title.Replace("&", "&&"))
                { Checked = task.HasFocus };
            item.Click += (_, _) => BarCommand(JsonSerializer.Serialize(new BarRequest("focus", workspace, task.Id)));
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add("ウィンドウがありません").Enabled = false;
        NativeUi.StyleMenu(menu, NativeUi.ActiveTheme!);
        menu.Closed += (_, _) =>
        {
            if (windowMenu == menu) windowMenu = null;
            if (!owner.IsDisposed && owner.IsHandleCreated) owner.BeginInvoke(menu.Dispose);
        };
        menu.Show(Cursor.Position);
    }

    Form? calendar;
    internal void Calendar()
    {
        if (calendar is { IsDisposed: false } existing) { existing.Close(); return; }
        var month = new MonthCalendar { MaxSelectionCount = 1, Location = Point.Empty, Margin = Padding.Empty };
        var popup = calendar = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false, TopMost = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Text = "Win Tools | カレンダー"
        };
        popup.Controls.Add(month);
        var cursor = Cursor.Position;
        popup.Location = cursor;
        popup.Shown += (_, _) =>
        {
            popup.Location = new Point(cursor.X - popup.Width, cursor.Y);
            NativeUi.KeepInArea(popup, Screen.FromPoint(cursor).WorkingArea);
        };
        popup.Deactivate += (_, _) =>
        {
            if (!popup.Disposing && popup.IsHandleCreated)
                popup.BeginInvoke(() => { if (!popup.IsDisposed && !popup.ContainsFocus) popup.Close(); });
        };
        popup.FormClosed += (_, _) => { if (calendar == popup) calendar = null; };
        popup.Show();
        popup.Activate();
    }
}
