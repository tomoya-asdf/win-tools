using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WinTools;

// Parent-side client. No private Explorer COM calls are permitted in this process.
static class VirtualDesktopControl
{
    const int TimeoutMs = 5000;
    static readonly object Gate = new();
    static bool? compatible;
    static volatile bool blocked;
    static bool quarantined;
    static volatile bool experimentalWrites;
    internal static bool WritesAllowed => DesktopCompatibility.Current.Writable ||
        (DesktopCompatibility.AllowsExperimentalWrites(DesktopCompatibility.Current) && experimentalWrites && !blocked);
    internal static bool EnableExperimentalWrites()
    {
        if (!DesktopCompatibility.AllowsExperimentalWrites(DesktopCompatibility.Current) || !IsSupported) return false;
        experimentalWrites = true; return true;
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> capabilities = new();
    static volatile string lastDiagnostic = "";
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> diagnosticHistory = new();
    static void RecordDiagnostic(string message)
    {
        diagnosticHistory.Enqueue(message);
        while (diagnosticHistory.Count > 20) diagnosticHistory.TryDequeue(out _);
    }
    static (nint Window, uint Pid) checkedShell;
    static volatile string failure = "";

    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    static (nint Window, uint Pid) Shell()
    {
        var window = GetShellWindow();
        GetWindowThreadProcessId(window, out var pid);
        return (window, pid);
    }
    internal static bool IsSupportedVersion(Version version) =>
        DesktopCompatibility.Select(version, version.Revision).Readable;
    internal static bool MeetsMinimumRequirements => DesktopCompatibility.Current.Readable;
    // Unknown is offered for explicit testing, not treated as proof of compatibility.
    internal static bool IsSupported => MeetsMinimumRequirements && !blocked;
    internal static string UnsupportedMessage
    {
        get
        {
            return "この Windows 環境では専用の仮想デスクトップ管理を利用できません。\n" +
                "対応候補: 23H2 (22631.3085+), 24H2 (26100), 25H2 (26200)、26H2 (26300.9550+)。\n" +
                $"現在の OS ビルド: {Environment.OSVersion.Version.Build}\n" +
                (MeetsMinimumRequirements ? $"互換性確認: {failure}\n管理ボタンから再判定できます。異常終了後は Explorer または Win Tools の再起動が必要な場合があります。\n" : "") +
                "登録済みワークスペースとその他の Win Tools 機能は引き続き利用できます。";
        }
    }
    internal sealed class HelperFailure(string message, bool unknown = false, bool fatal = true) : InvalidOperationException(message)
    { internal bool Unknown => unknown; internal bool Fatal => fatal; }
    internal static string Diagnostics => $"OS {Environment.OSVersion.Version.Build}.{DesktopCompatibility.Revision} / {DesktopCompatibility.Current.Name}\n" +
        $"Private IID (candidate, not detected): {(MeetsMinimumRequirements ? "53F5CA0B-158F-4124-900C-057158060B27" : "none")}\n" +
        $"Private API: {(!MeetsMinimumRequirements ? "OS profile unavailable" : blocked ? "blocked: " + failure : compatible == true ? "read probe passed" : "not yet verified")}\n" +
        "Official API: window enumeration / window desktop ID / own-window move (independent of private API)\n" +
        "Private operations:\n" +
        string.Join("\n", new[] { "list", "current", "name", "create", "rename", "switch", "remove", "reorder", "move", "pin" }.Select(op =>
            $"{op}: {(op == "pin" || !MeetsMinimumRequirements || blocked || DesktopCompatibility.IsMutation(op) && !WritesAllowed ? "Unavailable" : capabilities.GetValueOrDefault(op, "Unknown"))}")) + "\n" + string.Join("\n", diagnosticHistory);
    internal static Task<bool> EnsureAsync(bool retry = false) => Task.Run(() => EnsureCompatible(retry));
    internal static Task<Guid> CurrentAsync() => Task.Run(Current);
    internal static Task<Guid[]> ListAsync() => Task.Run(List);
    internal static Task<Guid> CreateAsync() => Task.Run(() => Call<Guid>("create"));
    internal static Task RenameAsync(Guid id, string name) => Task.Run(() => Rename(id, name));
    internal static Task SwitchAsync(Guid id) => Task.Run(() => Switch(id));
    internal static Task RemoveAsync(Guid id, Guid fallback) => Task.Run(() => Remove(id, fallback));
    internal static Task ReorderAsync(Guid id, int index) => Task.Run(() => Call<bool>("reorder", id.ToString(), index.ToString()));
    internal static Task<string> NameAsync(Guid id) => Task.Run(() => Call<string>("name", id.ToString()));
    internal static Task MoveAsync(WorkspaceDesktop.Window window, Guid id) => Task.Run(() =>
    {
        if (!WorkspaceDesktop.Same(window)) throw new InvalidOperationException("Window identity changed.");
        if (window.Pid == (uint)Environment.ProcessId) WorkspaceDesktop.MoveOwnWindow(window.Handle, id);
        else { Call<bool>("move", id.ToString(), window.Handle.ToInt64().ToString(), window.Pid.ToString(), window.Started.ToString()); }
        if (!WorkspaceDesktop.InDesktop(window, id)) throw new HelperFailure("移動結果を確認できません。", true, false);
    });
    sealed record Error(int HResult, string Message);

    static T Invoke<T>(int timeoutMs, params string[] args) => InvokeAsync<T>(timeoutMs, args).GetAwaiter().GetResult();
    static async Task<T> InvokeAsync<T>(int timeoutMs, string[] args)
    {
        var watch = Stopwatch.StartNew();
        var executable = Environment.ProcessPath ?? throw new HelperFailure("実行ファイルを特定できません。");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        // Also support `dotnet WinTools.Launcher.dll` during development.
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--desktop-helper");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("WINTOOLS_DESKTOP_EXPERIMENTAL");
        if (experimentalWrites && DesktopCompatibility.AllowsExperimentalWrites(DesktopCompatibility.Current)) start.Environment["WINTOOLS_DESKTOP_EXPERIMENTAL"] = "1";
        using var child = Process.Start(start) ?? throw new HelperFailure("互換性確認プロセスを起動できません。");
        var output = child.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMs);
        string json;
        try
        {
            await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            json = await output.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception) { /* bounded cleanup; report uncertainty */ }
            lastDiagnostic = $"{args[0]}: timeout, {watch.ElapsedMilliseconds} ms"; RecordDiagnostic(lastDiagnostic);
            throw new HelperFailure("タイムアウト: 仮想デスクトップ操作の結果は不明です。", true, !DesktopCompatibility.IsMutation(args[0]));
        }
        lastDiagnostic = $"{args[0]}: exit=0x{child.ExitCode:X8}, {watch.ElapsedMilliseconds} ms";
        if (child.ExitCode != 0)
        {
            Error? error = null;
            if (child.ExitCode == 3)
                try { error = JsonSerializer.Deserialize<Error>(json); } catch (JsonException) { }
            if (error != null)
            {
                string kind = unchecked((uint)error.HResult) switch
                {
                    0x80004002 or 0x80040154 => "COM API 非互換または未登録",
                    0x80070005 => "アクセス拒否",
                    0x800706BA or 0x80010108 => "Explorer 接続エラー",
                    _ => "仮想デスクトップ操作エラー"
                };
                lastDiagnostic += $", HRESULT=0x{error.HResult:X8}, {error.Message}"; RecordDiagnostic(lastDiagnostic);
                bool fatal = unchecked((uint)error.HResult) is 0x80004002 or 0x80040154 or 0x800706BA or 0x80010108;
                throw new HelperFailure($"{kind} (0x{error.HResult:X8}): {error.Message}", DesktopCompatibility.IsMutation(args[0]), fatal);
            }
            RecordDiagnostic(lastDiagnostic);
            throw new HelperFailure($"仮想デスクトップ子プロセスが異常終了しました (0x{child.ExitCode:X8})。", true);
        }
        RecordDiagnostic(lastDiagnostic);
        try
        {
            T? result = JsonSerializer.Deserialize<T>(json);
            return result is null ? throw new JsonException("応答なし") : result;
        }
        catch (JsonException e) { throw new HelperFailure("仮想デスクトップ操作の応答が不正です: " + e.Message); }
    }
    static void Failed(Exception e)
    {
        compatible = false; blocked = true; failure = e.Message; Trace.WriteLine(e.GetType().Name);
    }
    internal static bool EnsureCompatible(bool retry = false)
    {
        lock (Gate)
        {
            if (!MeetsMinimumRequirements) return false;
            try
            {
                var shell = Shell();
                if (shell.Window == 0 || shell.Pid == 0) throw new HelperFailure("Explorer が起動していません。");
                if (checkedShell != shell) { compatible = null; blocked = false; quarantined = false; experimentalWrites = false; capabilities.Clear(); checkedShell = shell; }
                if (quarantined) return false;
                if (compatible == true && !retry) return true;
                if (blocked && !retry) return false;
                if (retry) capabilities.Clear();
                if (!Invoke<bool>(TimeoutMs, "probe")) throw new HelperFailure("互換性確認に失敗しました。");
                if (Shell() != shell) throw new HelperFailure("確認中に Explorer が再起動しました。再試行してください。");
                checkedShell = shell; compatible = true; blocked = false; failure = ""; capabilities["list"] = capabilities["current"] = "Available"; return true;
            }
            catch (Exception e) { Failed(e); return false; }
        }
    }
    static T Call<T>(params string[] args)
    {
        lock (Gate)
        {
            // Do not silently retry a possibly completed mutating command.
            if (!EnsureCompatible()) throw new HelperFailure(UnsupportedMessage);
            if (DesktopCompatibility.IsMutation(args[0]) && !WritesAllowed) throw new HelperFailure("変更操作は未対応または未許可です。管理画面から試験的な操作を許可してください。", false, false);
            try
            {
                var result = Invoke<T>(TimeoutMs, args);
                if (Shell() != checkedShell) throw new HelperFailure("Explorer が再起動しました。操作結果は不明です。", true);
                if (DesktopCompatibility.IsMutation(args[0]) && args[0] != "move")
                {
                    var verification = new DesktopVerification(
                        () => Invoke<Guid[]>(TimeoutMs, "list"), () => Invoke<Guid>(TimeoutMs, "current"),
                        id => Invoke<string>(TimeoutMs, "name", id.ToString()));
                    if (!verification.Matches(args, result)) throw new HelperFailure("変更結果を確認できません。", true, false);
                    if (Shell() != checkedShell) throw new HelperFailure("確認中に Explorer が再起動しました。", true);
                }
                capabilities[args[0]] = "Available"; return result;
            }
            catch (Exception e)
            {
                bool fatal = e is not HelperFailure h || h.Fatal;
                bool unknown = DesktopCompatibility.IsMutation(args[0]);
                capabilities[args[0]] = unknown ? "Unknown" : "Unavailable";
                if (fatal) { quarantined = true; Failed(e); }
                // A read-only snapshot may clarify a nonfatal failure; never retry a mutation.
                if (unknown && !fatal)
                {
                    try
                    {
                        if (Shell() != checkedShell) throw new HelperFailure("Explorer changed.", true);
                        var ids = Invoke<Guid[]>(TimeoutMs, "list");
                        var current = Invoke<Guid>(TimeoutMs, "current");
                        RecordDiagnostic($"{args[0]}: read-only refresh, count={ids.Length}; rollback=not attempted");
                        if (Shell() == checkedShell && (args[0] == "remove" && !ids.Contains(Guid.Parse(args[1])) || args[0] == "switch" && current == Guid.Parse(args[1])))
                            if (typeof(T) == typeof(bool)) { capabilities[args[0]] = "Available"; return (T)(object)true; }
                    }
                    catch (Exception refresh) { quarantined = true; Failed(refresh); }
                }
                throw new HelperFailure(e.Message + "\n変更結果が不明な場合は Win+Tab で確認してください。自動再実行しません。", unknown, fatal);
            }
        }
    }
    internal static Guid Current() => Call<Guid>("current");
    internal static Guid[] List() => Call<Guid[]>("list");

    internal static void Rename(Guid id, string name) => Call<bool>("rename", id.ToString(), name);
    internal static void Switch(Guid id) => Call<bool>("switch", id.ToString());
    internal static void Remove(Guid id, Guid fallback) => Call<bool>("remove", id.ToString(), fallback.ToString());

    // CI can exercise the subprocess protocol without Explorer or modifying desktops.
    internal static bool Smoke()
    {
        if (!Invoke<bool>(TimeoutMs, "test-ping")) return false;
        bool Fails(int timeout, string arg, string expected)
        {
            try { Invoke<bool>(timeout, arg); return false; }
            catch (HelperFailure e) { return e.Message.Contains(expected, StringComparison.Ordinal); }
        }
        return Fails(TimeoutMs, "test-error", "80004002") &&
            Fails(TimeoutMs, "test-exit", "異常終了") && Fails(500, "test-timeout", "タイムアウト");
    }
}
