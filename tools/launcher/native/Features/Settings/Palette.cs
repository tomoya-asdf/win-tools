using System.Text.Json;
using Microsoft.Win32;

namespace WinTools;

sealed class Palette
{
    internal static readonly string UserPath = Path.Combine(Program.UserDir, AppSettings.FileName);
    readonly Dictionary<string, object> values = new(StringComparer.OrdinalIgnoreCase);
    internal static string Serialize(Dictionary<string, object> data) => JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    internal static Dictionary<string, object> Parse(string text) => SettingsFormat.Parse(text);
    public Palette()
    {
        try
        {
            if (AppSettings.Read(Program.UserDir, AppSettings.Launcher) is string text) values = Parse(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { System.Diagnostics.Trace.WriteLine(e.Message); }
    }
    internal static void Save(string text) => AppSettings.Save(Program.UserDir, AppSettings.Launcher, text);
    public int Int(string key,int fallback,int min,int max) => values.TryGetValue(key,out var value) && value is int n && n>=min && n<=max ? n : fallback;
    public bool Bool(string key,bool fallback) => values.TryGetValue(key,out var value) && value is bool b ? b : fallback;
    public string Choice(string key,string fallback,params string[] choices) => values.TryGetValue(key,out var value) && value is string s && choices.Contains(s) ? s : fallback;
    internal string String(string key,string fallback) => values.TryGetValue(key,out var value) && value is string s ? s : fallback;
    internal static bool SystemDark => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int i && i==0;
    ThemeSelection? theme;
    ThemeColors? colors;
    internal ThemeSelection Theme => theme ??= ThemeSelection.Read(String("Theme","System"),String("CustomThemes","[]"));
    internal ThemeColors Colors => colors ??= Theme.CurrentColors();
    public bool Dark => Colors.Dark;

    // One UI timer per process. Re-read JSON only when the shared file changes.
    internal IDisposable WatchTheme(Action<ThemeColors> apply, Func<ThemeSelection?>? local = null)
    {
        var shared = Theme;
        DateTime? stamp = null;
        var timer = new System.Windows.Forms.Timer { Interval = 2000 };
        timer.Tick += (_, _) =>
        {
            var selection = local?.Invoke();
            if (selection == null)
            {
                try
                {
                    var modified = File.GetLastWriteTimeUtc(UserPath);
                    if (modified != stamp)
                    {
                        shared = new Palette().Theme;
                        stamp = modified;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
                selection = shared;
            }
            var next = selection.CurrentColors();
            if (next == NativeUi.ActiveTheme) return;
            NativeUi.ActiveTheme = next;
            apply(next);
        };
        timer.Start();
        return timer;
    }
}
