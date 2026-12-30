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
    internal static void SaveWorkspaceAppearance(int percent, WorkspaceAppearance appearance)
    {
        AppSettings.Update(Program.UserDir, document =>
        {
            AppSettings.Set(document, AppSettings.Workspace, JsonSerializer.Serialize(appearance));
            document[AppSettings.Workspace]!["WorkspaceOpacityPercent"] = Math.Clamp(percent, 50, 100);
        });
    }
    public int Int(string key,int fallback,int min,int max) => values.TryGetValue(key,out var value) && value is int n && n>=min && n<=max ? n : fallback;
    public bool Bool(string key,bool fallback) => values.TryGetValue(key,out var value) && value is bool b ? b : fallback;
    public string Choice(string key,string fallback,params string[] choices) => values.TryGetValue(key,out var value) && value is string s && choices.Contains(s) ? s : fallback;
    internal string String(string key,string fallback) => values.TryGetValue(key,out var value) && value is string s ? s : fallback;
    internal static bool SystemDark => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int i && i==0;
    internal ThemeSelection Theme => ThemeSelection.Read(String("Theme","System"),String("CustomThemes","[]"));
    internal ThemeColors Colors => Theme.Resolve(SystemDark);
    public bool Dark => Colors.Dark;
}
