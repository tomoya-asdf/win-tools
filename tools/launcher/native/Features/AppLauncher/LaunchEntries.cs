using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

sealed record LaunchEntry(string Id, string Name, string Category, string Search, string? IconId,
    string FallbackIcon, Bitmap? AppIcon, Func<Task> Run)
{
    public override string ToString() => Name + "  [" + Category + "]";
}

// The resident keeps the catalog warm. Opening either popup never waits for
// shell enumeration, filesystem access or icon extraction.
sealed class LaunchEntries : IDisposable
{
    readonly Launcher owner;
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 5000 };
    List<Tool> tools = [];
    List<InstalledApps.App> apps = [];
    List<LaunchEntry> windows = [];
    bool refreshing, refreshAgain, disposed;
    DateTime nextAppScan;
    internal List<LaunchEntry> Local { get; private set; }
    internal IEnumerable<LaunchEntry> All => Local.Concat(windows);
    internal event Action? LocalChanged, AppsChanged;

    internal LaunchEntries(Launcher owner)
    {
        this.owner = owner;
        tools = Catalog.Builtins().ToList();
        Local = BuildLocal(tools);
        refresh.Tick += (_, _) => { Refresh(); RefreshApps(); };
        owner.CatalogChanged += Refresh;
    }

    internal void Start() { refresh.Start(); Refresh(); RefreshApps(); }
    internal static string ToolId(Tool tool) => Guid.TryParse(tool.Id, out var id)
        ? "tool:" + tool.Kind + ":" + id.ToString("D")
        : "tool:" + tool.Kind + ":" + tool.Path;

    List<LaunchEntry> BuildLocal(List<Tool> source)
    {
        var result = new List<LaunchEntry>();
        foreach (var spec in CommandRegistry.Gui.Where(g => g.Route is "refresh" or "custom-manage" or "workspace-manage"))
            result.Add(new("manage:" + spec.Route, spec.Name, "管理", spec.Keywords ?? "", null,
                spec.Icon ?? "mono-settings", null, async () =>
            {
                switch (spec.Route)
                {
                    case "refresh": NativeSettings.RequestSearchRefresh(); break;
                    case "custom-manage":
                    case "workspace-manage":
                        bool wasVisible = owner.Visible;
                        try
                        {
                            if (spec.Route == "custom-manage") owner.ManageCustomTools();
                            else await Workspaces.Manage(owner);
                        }
                        finally { if (!wasVisible && owner.Visible) owner.HideToTray(); }
                        break;
                }
            }));
        foreach (var tool in source)
        {
            string fallback = ToolIcons.Default(tool);
            Bitmap? icon = ToolIcons.StoredBitmap(tool.IconId);
            if (tool.IconId == null && tool.Kind is "CustomTool" or "UserApp" or "AppFolder" or "ExcelMacro")
                icon = ToolIcons.ShellBitmap(tool.Path);
            result.Add(new(ToolId(tool), tool.Name, tool.Category,
                $"{tool.Name} {tool.Keywords} {tool.Kind} {tool.Path} {CommandRegistry.Aliases(tool)}",
                tool.IconId, fallback, icon, () => owner.ExecuteTool(tool, fromPalette: true)));
        }
        return result;
    }

    internal async void Refresh()
    {
        if (disposed) return;
        if (refreshing) { refreshAgain = true; return; }
        refreshing = true;
        try
        {
            do
            {
                refreshAgain = false;
                var previous = tools;
                var snapshot = await InstalledApps.OnSta(() =>
                {
                    var current = Catalog.Read(null);
                    return (current, entries: previous.SequenceEqual(current) ? null : BuildLocal(current));
                });
                if (disposed) { DisposeIcons(snapshot.entries); return; }
                if (snapshot.entries != null)
                {
                    var old = Local;
                    tools = snapshot.current; Local = snapshot.entries;
                    LocalChanged?.Invoke();
                    DisposeIcons(old);
                }
            } while (refreshAgain && !disposed);
        }
        catch (Exception e) { Trace.WriteLine(e.Message); }
        finally { refreshing = false; }
    }

    async void RefreshApps()
    {
        if (!disposed && DateTime.UtcNow >= nextAppScan)
        {
            nextAppScan = DateTime.UtcNow.AddMinutes(2);
            try
            {
                var previous = apps;
                var snapshot = await InstalledApps.OnSta(() =>
                {
                    var current = InstalledApps.Read();
                    var entries = previous.SequenceEqual(current) ? null : current.Select(app =>
                        new LaunchEntry("app:" + app.Target, app.Name, app.Category,
                            $"{app.Name} {app.Category} {app.Target}", null, "app",
                            ToolIcons.ShellBitmap(app.Target, app.ShellApp),
                            () => { app.Open(); return Task.CompletedTask; })).ToList();
                    return (current, entries);
                });
                if (disposed) { DisposeIcons(snapshot.entries); return; }
                if (snapshot.entries != null)
                {
                    var old = windows;
                    apps = snapshot.current; windows = snapshot.entries;
                    AppsChanged?.Invoke();
                    DisposeIcons(old);
                }
            }
            catch (Exception e) { Trace.WriteLine(e.Message); }
        }
    }

    static void DisposeIcons(IEnumerable<LaunchEntry>? entries)
    {
        if (entries != null) foreach (var entry in entries) entry.AppIcon?.Dispose();
    }
    public void Dispose()
    {
        disposed = true; refresh.Dispose(); owner.CatalogChanged -= Refresh;
        DisposeIcons(Local); DisposeIcons(windows);
    }
}
static class InstalledApps
{
    internal sealed record App(string Name, string Category, string Target, bool ShellApp)
    {
        internal void Open()
        {
            // Launch the actual shortcut or shell app ID, never a constructed cmd.exe command.
            var start = new ProcessStartInfo { UseShellExecute = true };
            if (ShellApp && !Path.IsPathFullyQualified(Target))
            {
                start.FileName = "explorer.exe";
                start.ArgumentList.Add(Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || Target.StartsWith("::{", StringComparison.Ordinal)
                    ? Target : @"shell:AppsFolder\" + Target);
            }
            else start.FileName = Target;
            using var process = Process.Start(start);
        }
    }

    // Shell automation and icon extraction run on an STA worker.
    internal static Task<T> OnSta<T>(Func<T> read)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.TrySetResult(read()); }
            catch (Exception e) { completion.TrySetException(e); }
        }) { IsBackground = true, Name = "WinTools app catalog" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }
    internal static List<App> Read()
    {
        var apps = new List<App>();
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        // User shortcuts take precedence. Start menu folder names provide real categories.
        foreach (var special in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(special);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            try
            {
                foreach (string path in Directory.EnumerateFiles(root, "*", options))
                {
                    if (Path.GetExtension(path).ToLowerInvariant() is not (".lnk" or ".appref-ms" or ".exe")) continue;
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (string.IsNullOrWhiteSpace(name) || !names.Add(name)) continue;
                    string relative = Path.GetRelativePath(root, path);
                    string category = relative.Contains(Path.DirectorySeparatorChar)
                        ? relative.Split(Path.DirectorySeparatorChar)[0] : GuessCategory(name);
                    apps.Add(new(name, category, path, false));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine("Start menu: " + e.Message); }
        }

        object? shell = null, folder = null, items = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type != null)
            {
                shell = Activator.CreateInstance(type);
                if (shell != null) folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
                if (folder != null) items = ((dynamic)folder).Items();
                if (items != null)
                {
                    int count = ((dynamic)items).Count;
                    for (int i = 0; i < count; i++)
                    {
                        object? item = null;
                        try
                        {
                            item = ((dynamic)items).Item(i);
                            if (item == null) continue;
                            string name = Convert.ToString(((dynamic)item).Name) ?? "";
                            string target = Convert.ToString(((dynamic)item).Path) ?? "";
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target) || target.Contains('"') || !names.Add(name)) continue;
                            apps.Add(new(name, GuessCategory(name), target, true));
                        }
                        catch (Exception e) { Trace.WriteLine("AppsFolder item: " + e.Message); }
                        finally { Release(item); }
                    }
                }
            }
        }
        catch (Exception e) { Trace.WriteLine("AppsFolder: " + e.Message); }
        finally { Release(items); Release(folder); Release(shell); }
        return apps.OrderBy(a => a.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
    internal static string GuessCategory(string name)
    {
        bool Has(params string[] terms) => terms.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));
        if (Has("Visual Studio", "VS Code", "Git", "Python", "Terminal", "PowerShell", "開発")) return "開発";
        if (Has("Chrome", "Firefox", "Edge", "Brave", "Opera", "ブラウザー")) return "インターネット";
        if (Has("Word", "Excel", "PowerPoint", "OneNote", "Office", "Outlook", "LibreOffice")) return "Office・仕事";
        if (Has("Photos", "フォト", "Paint", "ペイント", "Camera", "カメラ", "VLC", "Spotify", "メディア")) return "画像・音楽・動画";
        if (Has("Settings", "設定", "Explorer", "エクスプローラー", "Windows", "Calculator", "電卓", "Notepad", "メモ帳")) return "Windows・ユーティリティ";
        if (Has("Teams", "Slack", "Discord", "Zoom", "メール")) return "コミュニケーション";
        if (Has("Xbox", "Steam", "ゲーム")) return "ゲーム";
        return "その他";
    }
}
