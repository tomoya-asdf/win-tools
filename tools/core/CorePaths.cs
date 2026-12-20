using System.Diagnostics;
using System.Text.Json;

namespace WinTools;

// Both root-layout and legacy bin-layout releases are supported. Never use
// the current working directory to locate installation binaries.
internal static class CorePaths
{
    internal static readonly string Base = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static readonly string SupportDir =
        Path.GetFileName(Base).Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(Base, "WinTools.Builtins.json")) ||
        File.Exists(Path.Combine(Base, "WinTools.Search.exe")) ? Base : Path.Combine(Base, "bin");
    internal static readonly string Root = SupportDir == Base && Path.GetFileName(Base).Equals("bin", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(Base)! : Base;
    internal static readonly string SearchEngine = Path.Combine(SupportDir, "WinTools.Search.exe");
    internal static readonly string UserDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTools");
    internal static readonly string UserTools = Path.Combine(UserDir, "Tools");
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    internal static void Open(string path) { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
}
