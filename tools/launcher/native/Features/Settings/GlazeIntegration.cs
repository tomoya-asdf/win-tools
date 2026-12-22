using System.Diagnostics;

namespace WinTools;

// The helper has a parent-process handle and stops automatically if Win Tools
// exits unexpectedly. GlazeWM continues managing its existing workspaces.
sealed class GlazeIntegration : IDisposable
{
    internal const string HelperName = "wintools-glazewm.exe";
    internal const string ConfigName = "WinTools.GlazeWM.yaml";
    static string EnabledPath => Path.Combine(Program.UserDir, "GlazeWM.enabled");
    static string UserConfig => Path.Combine(Program.UserDir, ConfigName);
    static string HelperPath => Path.Combine(Program.SupportDir, HelperName);
    readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    Process? helper;
    internal bool Enabled => File.Exists(EnabledPath);
    internal bool Running => helper is { HasExited: false };

    internal GlazeIntegration()
    {
        timer.Tick += (_, _) =>
        {
            if (!Enabled || Running) return;
            try { StartHelper(); }
            catch (Exception e) { Trace.WriteLine(e.Message); }
        };
    }

    internal void Restore()
    {
        if (Enabled)
        {
            try { Start(); }
            catch (Exception e) { Trace.WriteLine(e.Message); }
        }
        timer.Start();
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

    internal void OpenConfig() => Program.Open(PrepareConfig());
    internal void Start()
    {
        if (!File.Exists(HelperPath)) throw new FileNotFoundException("GlazeWM 補助ツールを含む最新の配布 ZIP を展開してください。", HelperPath);
        var config = PrepareConfig();
        if (!GlazeRunning())
        {
            var start = new ProcessStartInfo(FindGlaze()) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("start");
            start.ArgumentList.Add("--config");
            start.ArgumentList.Add(config);
            using var process = Process.Start(start) ?? throw new IOException("GlazeWM を起動できません。");
        }
        StartHelper();
        Directory.CreateDirectory(Program.UserDir);
        NativeSettings.Atomic(EnabledPath, "enabled");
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
    internal void Stop()
    {
        File.Delete(EnabledPath);
        StopHelper();
    }
    void StopHelper()
    {
        if (helper == null) return;
        using (helper)
        {
            if (!helper.HasExited) { helper.Kill(); helper.WaitForExit(3000); }
        }
        helper = null;
    }
    public void Dispose()
    {
        timer.Dispose();
        StopHelper();
    }
}
