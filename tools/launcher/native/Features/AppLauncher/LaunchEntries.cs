using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

// Both interactive surfaces use the same discovery and execution paths.
// This catalog is intentionally not exposed to CLI/MCP.
sealed record LaunchEntry(string Name, string Category, string Search, bool WindowsApp, Func<Task> Run)
{
    public override string ToString() => Name + "  [" + Category + "]";
}

static class LaunchEntries
{
    internal static async Task<List<LaunchEntry>> Read(Launcher owner)
    {
        var toolTask = Task.Run(() => Catalog.Read(null));
        var appTask = InstalledApps.ReadAsync();
        var tools = await toolTask;
        var result = new List<LaunchEntry>();
        foreach (var spec in CommandRegistry.Gui.Where(g => g.Route is "refresh" or "custom-manage" or "workspace-manage"))
            result.Add(new(spec.Name, "管理", spec.Keywords ?? "", false, async () =>
            {
                switch (spec.Route)
                {
                    case "refresh": NativeSettings.RequestSearchRefresh(); break;
                    case "custom-manage": owner.OpenTab(0); owner.ManageCustomTools(); break;
                    case "workspace-manage": owner.OpenTab(0); await Workspaces.Manage(owner); break;
                }
            }));
        foreach (var tool in tools)
            result.Add(new(tool.Name, tool.Category, $"{tool.Name} {tool.Keywords} {tool.Kind} {tool.Path} {CommandRegistry.Aliases(tool)}", false, async () =>
            {
                if (tool.Kind is "TemporaryCopy" or "TemporaryClear" or "Workspace" or "CaptureWorkspace") owner.OpenTab(0);
                await owner.ExecuteTool(tool, fromPalette: true);
            }));
        foreach (var app in await appTask)
            result.Add(new(app.Name, app.Category, $"{app.Name} {app.Category} {app.Target}", true, () =>
            {
                app.Open();
                return Task.CompletedTask;
            }));
        return result;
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

    // Shell automation requires STA. Keep enumeration off the GUI/hook message loop.
    // Share an in-flight scan between the two surfaces, but refresh on the next opening.
    static readonly object Gate = new();
    static Task<List<App>>? pending;
    internal static Task<List<App>> ReadAsync()
    {
        lock (Gate)
        {
            if (pending is { IsCompleted: false }) return pending;
            var completion = new TaskCompletionSource<List<App>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() =>
            {
                try { completion.TrySetResult(Read()); }
                catch (Exception e) { completion.TrySetException(e); }
            }) { IsBackground = true, Name = "WinTools app catalog" };
            worker.SetApartmentState(ApartmentState.STA);
            pending = completion.Task;
            worker.Start();
            return pending;
        }
    }

    static List<App> Read()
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
