using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace WinTools;

static class Resident
{
    internal const string MutexName = @"Global\WinTools.Launcher.5A953B4E";
    static readonly string PipeName = "WinTools.Launcher.5A953B4E." + Process.GetCurrentProcess().SessionId;
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    internal static int Run(bool background)
    {
        Mutex gate;
        try { gate = new Mutex(false, MutexName); }
        catch (UnauthorizedAccessException) { return Existing(background); }
        bool restart = false;
        int result;
        using (gate)
        {
            try { if (!gate.WaitOne(0)) return Existing(background); }
            catch (AbandonedMutexException) { /* The previous resident terminated. */ }
            try { result = RunPrimary(background, out restart); }
            finally { gate.ReleaseMutex(); }
        }
        if (restart)
        {
            // Start only after the old pipe and global mutex have been released.
            using var next = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })
                ?? throw new InvalidOperationException("再起動できませんでした。WinTools.Launcher.exe から起動してください。");
        }
        return result;
    }

    static int Existing(bool background)
    {
        if (background) return 0;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            byte[] pid = new byte[4];
            pipe.ReadExactlyAsync(pid, timeout.Token).AsTask().GetAwaiter().GetResult();
            AllowSetForegroundWindow(BinaryPrimitives.ReadInt32LittleEndian(pid));
            pipe.WriteAsync(new byte[] { 1 }, timeout.Token).AsTask().GetAwaiter().GetResult();
            byte[] ack = new byte[1];
            pipe.ReadExactlyAsync(ack, timeout.Token).AsTask().GetAwaiter().GetResult();
            return ack[0] == 1 ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException)
        {
            MessageBox.Show("Win Tools は起動済みですが、現在の Windows セッションでは表示できません。起動したセッションで開いてください。", "Win Tools");
            return 1;
        }
    }

    static int RunPrimary(bool background, out bool restart)
    {
        ApplicationConfiguration.Initialize();
        Application.AddMessageFilter(new EscapeWindows());
        ReleaseUpdate.CleanOldHelpers();
        restart = false;
        bool restartRequested = false;
        using (SettingsFiles.Lock(Program.UserDir, LauncherSchema.Groups)) { } // Recover first, before reading settings.
        using var form = new Launcher();
        void Reveal() => form.Reveal();
        // Paint the main window before building the resident menus, hooks and popups.
        if (!background) { Reveal(); form.Update(); }
        using var context = new ApplicationContext();
        using var menu = new ContextMenuStrip();
        using var clipboard = new ClipboardHistory(form, form.ClipboardPage);
        using var glaze = new GlazeIntegration(form);
        form.Glaze = glaze;
        using var tray = new NotifyIcon { Icon = Program.AppIcon.Value, Text = "Win Tools", ContextMenuStrip = menu };
        using var stop = new CancellationTokenSource();
        _ = Task.Run(() => DesktopBroker.Listen(stop.Token));
        _ = form.Handle;
        using var dispatcher = new Control();
        _ = dispatcher.Handle; // Keep pipe dispatch independent of the launcher window.
        using var launchEntries = new LaunchEntries(form);
        using var commandPalette = new CommandPalette(form, launchEntries);
        using var appLauncher = new AppLauncher(form, launchEntries);
        // Create popup handles and prepare the shared catalog after first paint.
        using var warm = new System.Windows.Forms.Timer { Interval = 200 };
        warm.Tick += (_, _) =>
        {
            warm.Stop();
            _ = commandPalette.Handle;
            _ = appLauncher.Handle;
            appLauncher.Warm();
            commandPalette.PrepareEntries();
        };
        bool followVirtualDesktop = form.Settings.Bool("FollowVirtualDesktop", true);
        Guid? wallpaperDesktop = null;
        using var desktopFollowTimer = new System.Windows.Forms.Timer { Interval = 500 };
        void FollowDesktop()
        {
            try
            {
                var current = WorkspaceDesktop.Current();
                if (wallpaperDesktop != current)
                {
                    wallpaperDesktop = current;
                    bool windows10 = Environment.OSVersion.Version.Build < 22000;
                    if (!windows10 || WorkspaceAppearance.Read().EnableWindows10WallpaperFallback)
                    {
                        var binding = WorkspaceStore.ReadDesktops().FirstOrDefault(pair => pair.Value.Desktop == current);
                        if (binding.Key != Guid.Empty)
                        {
                            var workspace = WorkspaceStore.Read().FirstOrDefault(item => item.Id == binding.Key);
                            if (workspace != null) WorkspaceWallpaper.Apply(workspace);
                        }
                    }
                }
                if (!followVirtualDesktop) return;
                foreach (var window in new Form?[] { form, commandPalette, appLauncher, GlazeSettings.Current })
                    if (window is { IsHandleCreated: true } && WorkspaceDesktop.TryId(window.Handle, out var desktop) && desktop != current)
                        WorkspaceDesktop.MoveOwnWindow(window.Handle, current);
            }
            catch (Exception e) when (e is InvalidOperationException or COMException or InvalidCastException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            { Trace.WriteLine("仮想デスクトップ追従: " + e.Message); }
        }
        desktopFollowTimer.Tick += (_, _) => FollowDesktop();
        desktopFollowTimer.Start();
        using var monitor = new DesktopMonitor(dispatcher, () =>
        {
            DesktopBroker.InvalidateWindows();
            FollowDesktop();
            glaze.DesktopChanged();
            DesktopBroker.RefreshSubscribers();
        }, available => desktopFollowTimer.Interval = available ? 2500 : 500);
        void ShowPalette() => OpenPalette(false);
        void OpenPalette(bool run)
        {
            if(!form.CanOpenPalette)return;
            try { appLauncher.Hide(); commandPalette.Reveal(run); }
            catch(Exception e){tray.ShowBalloonTip(5000,"Win Tools",e.Message,ToolTipIcon.Warning);}
        }
        void ShowApps()
        {
            if (!form.CanOpenPalette) return;
            try { commandPalette.Dismiss(); appLauncher.Reveal(); }
            catch (Exception e) { appLauncher.Hide(); tray.ShowBalloonTip(5000, "Win Tools", e.Message, ToolTipIcon.Warning); }
        }
        form.ShowCommandPalette=ShowPalette;
        glaze.OpenRun = () => OpenPalette(true);
        glaze.OpenApps = () =>
        {
            if (appLauncher.Visible) appLauncher.Hide();
            else ShowApps();
        };
        async void RunTarget(string id)
        {
            if (!form.CanOpenPalette) return;
            var target = launchEntries.Local.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (target == null) return;
            commandPalette.Dismiss(); appLauncher.Hide();
            try { await target.Run(); }
            catch (Exception e) { tray.ShowBalloonTip(5000, "Win Tools", e.Message, ToolTipIcon.Warning); }
        }
        using var hotkey = new LaunchHotkey(Reveal, ShowPalette, ShowApps, RunTarget, form.Settings,
            glaze.IsShortcut, glaze.HandleShortcut);
        foreach (var popup in new Form[] { commandPalette, appLauncher })
        {
            popup.Activated += (_, _) => glaze.PopupVisible = true;
            popup.Deactivate += (_, _) => glaze.PopupVisible = false;
        }
        form.GlobalHotkeys = hotkey;
        string? hotkeyError = null;
        try { form.Shortcuts = ShortcutSettings.Load(); }
        catch (Exception e) { hotkeyError = "ショートカット設定の読み込みに失敗しました。既定値で起動します。\n" + e.Message; }
        var registrationError = hotkey.Restore(form.Shortcuts);
        hotkeyError = string.Join("\n", new[] { hotkeyError, registrationError }.Where(x => !string.IsNullOrEmpty(x)));
        var launcherItem = menu.Items.Add("Win Tools を開く", null, (_, _) => Reveal());
        var paletteItem = menu.Items.Add("コマンドパレット", null, (_, _) => ShowPalette());
        var appsItem = menu.Items.Add("アプリランチャー", null, (_, _) => ShowApps());
        var layoutItem = menu.Items.Add("GlazeWM-Helper", null, (_, _) => GlazeSettings.Show(form));
        menu.Opening += (_, _) =>
        {
            layoutItem.Visible = glaze.Enabled;
            layoutItem.Text = "GlazeWM-Helper  /  " + glaze.CurrentStyle;
        };
        glaze.LayoutChanged += style => tray.ShowBalloonTip(1600, "GlazeWM-Helper", style, ToolTipIcon.Info);
        void UpdateHotkeyLabels()
        {
            string Caption(string label, ShortcutSettings.Id id) => hotkey.IsRegistered(id) ? $"{label} ({form.Shortcuts.Text(id)})" : label;
            launcherItem.Text = Caption("Win Tools を開く", ShortcutSettings.Id.Launch);
            paletteItem.Text = Caption("コマンドパレット", ShortcutSettings.Id.PaletteGlobal);
            appsItem.Text = Caption("アプリランチャー", ShortcutSettings.Id.AppLauncherGlobal);
        }
        form.IsGlobalShortcutRegistered = hotkey.IsRegistered;
        form.ChangeShortcuts = next =>
        {
            try { hotkey.Change(next); form.Shortcuts = next; hotkeyError = null; }
            finally { UpdateHotkeyLabels(); }
        };
        form.ShortcutsReloaded += UpdateHotkeyLabels;
        void StyleMenu() => NativeUi.StyleMenu(menu, NativeUi.ActiveTheme!);
        form.PaletteChanged += next =>
        {
            StyleMenu();
            commandPalette.ApplyPalette(next);
            appLauncher.ApplyPalette(next);
            hotkey.ReloadMouse(next);
            followVirtualDesktop = next.Bool("FollowVirtualDesktop", true);
        };
        UpdateHotkeyLabels();
        bool exiting = false;
        void Exit() { if(!form.ReadyToCloseTools()){MessageBox.Show(form,"ツールの処理を中止しています。完了後に再度終了してください。","Win Tools");return;} exiting = true; form.Close(); }
        form.ExitRequested += Exit;
        using var updater = new ReleaseUpdate(form, tray, Exit);
        form.CheckForUpdates = () => updater.Check(true);
        var check = menu.Items.Add("アプリの更新を確認", null, async (_, _) => { Reveal(); await updater.Check(true); });
        var exit = menu.Items.Add("終了", null, (_, _) => Exit());
        StyleMenu();
        using var themes = form.Settings.WatchTheme(theme =>
        {
            form.RefreshColors(theme);
            NativeUi.Apply(commandPalette, theme);
            NativeUi.Apply(appLauncher, theme);
            StyleMenu();
        }, () => form.Settings.Theme);
        using var updateTimer = new System.Windows.Forms.Timer { Interval = 10000 };
        using var sync = new SettingsWatcher(form, tray, stop.Token);
        using var expiryTimer = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000 };
        bool expiring = false;
        async void ExpireCopies()
        {
            if (expiring) return;
            expiring = true;
            try
            {
                var errors = await Task.Run(() =>
                {
                    int days = new Palette().Int("TemporaryRetentionDays", NativeTemporary.DefaultRetentionDays, 1, NativeTemporary.MaxRetentionDays);
                    return NativeTemporary.DeleteCopies(null, DateTimeOffset.UtcNow.AddDays(-days));
                });
                foreach (var error in errors) Trace.WriteLine(error);
            }
            catch (Exception e) { Trace.WriteLine(e.Message); }
            finally { expiring = false; }
        }
        form.RefreshTemporaryCopies = ExpireCopies;
        expiryTimer.Tick += (_, _) => ExpireCopies();
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            if (!string.IsNullOrEmpty(hotkeyError)) tray.ShowBalloonTip(5000, "Win Tools", hotkeyError, ToolTipIcon.Warning);
            await updater.Check(false);
            if (!form.IsDisposed)
            {
                updateTimer.Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds;
                updateTimer.Start();
            }
        };
        form.RestartRequested += () => { if(!form.ReadyToCloseTools()){MessageBox.Show(form,"ツールの処理を中止しています。完了後に再起動してください。","Win Tools");return;} restartRequested = true; exiting = true; form.Close(); };
        menu.Opening += (_, _) => check.Enabled = exit.Enabled = form.Enabled && !form.OwnedForms.Any(f => f.Visible);
        form.FormClosing += (_, e) => {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; form.HideToTray(); }
        };
        tray.DoubleClick += (_, _) => Reveal();
        form.FormClosed += (_, _) => context.ExitThread();
        tray.Visible = true;
        updateTimer.Start();
        expiryTimer.Start();
        var server = Task.Run(() => Listen(dispatcher, Reveal, stop.Token));
        try
        {
            launchEntries.Start();
            warm.Start();
            dispatcher.BeginInvoke(() =>
            {
                if (stop.IsCancellationRequested) return;
                glaze.Restore();
                sync.Start();
                ExpireCopies();
                form.RestoreExplorerSession();
                if (File.Exists(Path.Combine(Program.UserDir,"WorkspaceMemoWindows.json")))
                    try { WorkspaceApplication.Launch("restore"); } catch(Exception e) { Trace.WriteLine(e.Message); }
            });
            Application.Run(context);
            restart = restartRequested;
            return 0;
        }
        finally
        {
            tray.Visible = false;
            WorkspaceCard.DisposeAll();
            stop.Cancel();
            server.GetAwaiter().GetResult();
        }
    }

    static async Task Listen(Control dispatcher, Action reveal, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                byte[] pid = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(pid, Environment.ProcessId);
                await pipe.WriteAsync(pid, timeout.Token);
                byte[] command = new byte[1];
                if (await pipe.ReadAsync(command, timeout.Token) == 1 && command[0] == 1)
                {
                    dispatcher.BeginInvoke(reveal);
                    await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!stop.IsCancellationRequested) await Task.Delay(100);
            }
        }
    }
}
