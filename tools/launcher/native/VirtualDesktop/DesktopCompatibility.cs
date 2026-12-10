using Microsoft.Win32;

namespace WinTools;

// Build-selected ABI profiles. A matching build is evidence of layout, not proof of runtime success.
static class DesktopCompatibility
{
    internal sealed record Profile(string Name, bool LegacySlots, bool Readable, bool Writable);
    internal static Profile Select(Version v, int revision) => (v.Major, v.Minor, v.Build) switch
    {
        (10, 0, 22631) when revision >= 3085 => new("Win11-23H2", true, true, true),
        (10, 0, 26100) => new("Win11-24H2", false, true, true),
        // 25H2 uses the 24H2 slots in published implementations; keep it a separate candidate.
        (10, 0, 26200) => new("Win11-25H2 (experimental)", false, true, false),
        _ => new("Official-only", false, false, false)
    };
    internal static int Revision
    {
        get { try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", -1) is int v ? v : -1; } catch { return -1; } }
    }
    internal static Profile Current => OperatingSystem.IsWindows() ? Select(Environment.OSVersion.Version, Revision) : new("Official-only", false, false, false);
    internal static bool IsMutation(string op) => op is "create" or "rename" or "switch" or "remove" or "reorder" or "move";
}
