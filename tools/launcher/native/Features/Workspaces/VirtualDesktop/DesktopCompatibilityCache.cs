using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinTools;

// Persist consent and historical results only for the exact OS/component/ABI identity.
// A cached successful operation is not a live capability; every session probes again.
static class DesktopCompatibilityCache
{
    internal sealed record Identity(int Schema, string OS, int Revision, string Architecture, string Explorer, string Shell);
    internal sealed record Snapshot(Identity Environment, bool Trial, bool Writes, bool Faulted,
        Dictionary<string, string> Results, DateTimeOffset CheckedAt);
    static string Store => Path.Combine(Program.UserDir, "DesktopCompatibility.json");
    internal static Identity? Current()
    {
        try
        {
            var revision = DesktopCompatibility.Revision;
            if (revision < 0) return null;
            string? explorer = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")).FileVersion;
            string? shell = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, "twinui.pcshell.dll")).FileVersion;
            if (string.IsNullOrWhiteSpace(explorer) || string.IsNullOrWhiteSpace(shell)) return null;
            return new(1, Environment.OSVersion.Version.ToString(), revision, RuntimeInformation.OSArchitecture + "/" + RuntimeInformation.ProcessArchitecture, explorer, shell);
        }
        catch (Exception) { return null; }
    }
    internal static Snapshot? Read(string path, Identity? identity)
    {
        if (identity == null) return null;
        try
        {
            var value = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            return value != null && value.Environment == identity && value.Results != null ? value : null;
        }
        catch (Exception) { return null; }
    }
    internal static bool RestoreWrites(Snapshot? value) => value is { Writes: true, Faulted: false };
    internal static Snapshot? Read(Identity? identity) => Read(Store, identity);
    internal static void Save(string path, Snapshot value) => NativeSettings.Atomic(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    internal static bool Save(Snapshot value)
    {
        try { Save(Store, value); return true; }
        catch (Exception) { return false; }
    }
}
