using Microsoft.Win32;

namespace WinTools;

// Build-selected ABI profiles. A matching build is evidence of layout, not proof of runtime success.
static class DesktopCompatibility
{
    internal sealed record Profile(string Name, bool LegacySlots, bool Readable, bool Writable)
    {
        internal bool Windows10Abi => Name.StartsWith("Windows10", StringComparison.Ordinal);
        internal bool SupportsDesktopNames => !Windows10Abi || Name == "Windows10-2004+";
        internal bool SupportsReorder => !Windows10Abi;
    }
    internal static Profile Select(Version v, int revision) => (v.Major, v.Minor, v.Build) switch
    {
        (10, 0, >= 17763 and < 19041) => new("Windows10", true, true, true),
        (10, 0, >= 19041 and <= 19045) => new("Windows10-2004+", true, true, true),
        (10, 0, 22000) => new("Win11-21H2", false, true, true),
        (10, 0, 22621) => new("Win11-22H2", false, true, true),
        (10, 0, 22631) when revision >= 3085 => new("Win11-23H2", true, true, true),
        (10, 0, 26100) => new("Win11-24H2", false, true, true),
        // 25H2 uses the 24H2 slots in published implementations; keep it a separate candidate.
        (10, 0, 26200) => new("Win11-25H2 (experimental)", false, true, false),
        // KB5121794: 24H2/25H2/26H2 share system files; 26300 read slots also reported by waku.
        // Only a candidate: mutation requires explicit session consent, not just a successful probe.
        (10, 0, 26300) when revision >= 9550 => new("Win11-26H2 (experimental)", false, true, false),
        _ => new("Official-only", false, false, false)
    };
    internal static bool BelowWorkspaceMinimum(Version version, int revision) =>
        version.Major < 10 || (version.Major == 10 && version.Minor == 0 &&
            (version.Build < 17763 || version.Build == 22631 && revision < 3085));
    internal static int Revision
    {
        get { try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", -1) is int v ? v : -1; } catch { return -1; } }
    }
    internal static Profile Current => OperatingSystem.IsWindows() ? Select(Environment.OSVersion.Version, Revision) : new("Official-only", false, false, false);
    // Unknown future builds are never selected automatically. An explicit opt-in
    // selects the compiled modern ABI only; no arbitrary GUID or slot overrides.
    internal static bool CanTryUnknown(Version v, int revision) =>
        v.Major == 10 && v.Minor == 0 && v.Build >= 26100 && !Select(v, revision).Readable;
    internal static Profile WithTrial(Profile known, bool trial) => !known.Readable && trial
        ? new("Modern ABI (unverified build)", false, true, false) : known;
    internal static bool CanTryCurrent => OperatingSystem.IsWindows() && CanTryUnknown(Environment.OSVersion.Version, Revision);
    internal static Profile ForHelper => WithTrial(Current, CanTryCurrent && Environment.GetEnvironmentVariable("WINTOOLS_DESKTOP_TRIAL") == "1");
    internal static bool AllowsExperimentalWrites(Profile profile) => profile.Readable && !profile.Writable;
    internal static bool IsMutation(string op) => op is "create" or "rename" or "switch" or "remove" or "reorder" or "move" or "pin";
}
