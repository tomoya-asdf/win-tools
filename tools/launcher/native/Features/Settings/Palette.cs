using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinTools;

sealed class Palette
{
    internal static readonly string UserPath = Path.Combine(Program.UserDir, "WinToolsPalette.json");
    readonly Dictionary<string, object> values = new(StringComparer.OrdinalIgnoreCase);
    internal static string Serialize(Dictionary<string, object> data) => JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    internal static Dictionary<string, object> Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("SchemaVersion", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1)
            throw new InvalidDataException("未対応の設定形式またはバージョンです。");
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.EnumerateObject())
        {
            object value = p.Value.ValueKind switch {
                JsonValueKind.String => p.Value.GetString()!, JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Number when p.Value.TryGetInt32(out int number) => number,
                _ => throw new InvalidDataException("設定値が不正です: " + p.Name)
            };
            if (!result.TryAdd(p.Name, value)) throw new InvalidDataException("設定項目が重複しています: " + p.Name);
        }
        return result;
    }

    internal static Dictionary<string, object> ParseLegacy(string text)
    {
        var data = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["SchemaVersion"] = 1 };
        foreach (var line in text.Split('\n'))
        {
            var m = Regex.Match(line, @"^\s*(\w+)\s*=\s*(?:'([A-Za-z]+)'|(\$true|\$false|\d+))\s*;?\s*(?:#.*)?$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var key = m.Groups[1].Value;
            var scalar = m.Groups[3].Value;
            if (key.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                if (scalar is not ("1" or "2")) throw new InvalidDataException("未対応の旧設定バージョンです。");
                continue;
            }
            if (m.Groups[2].Success) data[key] = m.Groups[2].Value;
            else if (scalar.Equals("$true", StringComparison.OrdinalIgnoreCase)) data[key] = true;
            else if (scalar.Equals("$false", StringComparison.OrdinalIgnoreCase)) data[key] = false;
            else if (int.TryParse(scalar, out int number)) data[key] = number;
        }
        return data;
    }

    public Palette()
    {
        void Merge(Dictionary<string, object> data) { foreach (var (key, value) in data) values[key] = value; }
        var legacy = Path.Combine(Program.UserDir, "WinToolsPalette.psd1");
        if (File.Exists(UserPath))
        {
            try { Merge(Parse(File.ReadAllText(UserPath))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            { System.Diagnostics.Trace.WriteLine(e.Message); } // Keep the invalid file intact for recovery.
        }
        else if (File.Exists(legacy))
        {
            try
            {
                var migrated = ParseLegacy(File.ReadAllText(legacy));
                Merge(migrated);
                AtomicFile.Write(UserPath, Serialize(migrated));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            { System.Diagnostics.Trace.WriteLine(e.Message); }
        }
    }
    internal static void SaveWorkspaceOpacity(int percent)
    {
        var data = File.Exists(UserPath) ? Parse(File.ReadAllText(UserPath)) : new Palette().values;
        data["SchemaVersion"] = 1;
        data["WorkspaceOpacityPercent"] = Math.Clamp(percent, 50, 100);
        AtomicFile.Write(UserPath, Serialize(data));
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
