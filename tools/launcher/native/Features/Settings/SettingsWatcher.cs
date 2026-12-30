namespace WinTools;

// Marshal changes from all writers (including the workspace process) back to the UI thread.
sealed class SettingsWatcher : IDisposable
{
    readonly FileSystemWatcher watcher;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 20000 };
    readonly HashSet<string> paths = LauncherSchema.Groups.Select(g => Path.GetFullPath(Path.Combine(Program.UserDir, g.File)))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal SettingsWatcher(Launcher owner, NotifyIcon tray, CancellationToken token)
    {
        watcher = new FileSystemWatcher(Program.UserDir)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
            IncludeSubdirectories = true, SynchronizingObject = owner
        };
        void Queue(object sender, FileSystemEventArgs e)
        {
            if (!token.IsCancellationRequested && paths.Contains(e.FullPath))
            {
                timer.Stop();
                timer.Interval = 3500;
                timer.Start();
            }
        }
        watcher.Changed += Queue;
        watcher.Created += Queue;
        watcher.Deleted += Queue;
        watcher.Renamed += Queue;
        timer.Tick += async (_, _) =>
        {
            if (SettingsSync.Running || SettingsSync.Editing) return;
            timer.Interval = SettingsSync.Idle(owner) ? 300000 : 15000;
            if (timer.Interval == 300000) await SettingsSync.Automatic(owner, tray, token);
        };
    }
    internal void Start() { watcher.EnableRaisingEvents = true; timer.Start(); }
    public void Dispose() { watcher.Dispose(); timer.Dispose(); }
}
