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
    static (nint Window, uint Pid) checkedShell;
    static string failure = "";

    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    static (nint Window, uint Pid) Shell()
    {
        var window = GetShellWindow();
        GetWindowThreadProcessId(window, out var pid);
        return (window, pid);
    }
    internal static bool IsSupportedVersion(Version version) =>
        version.Major == 10 && version.Minor == 0 && version.Build >= 26100;
    internal static bool MeetsMinimumRequirements => OperatingSystem.IsWindows() && IsSupportedVersion(Environment.OSVersion.Version);
    // Unknown is offered for explicit testing, not treated as proof of compatibility.
    internal static bool IsSupported { get { lock (Gate) return MeetsMinimumRequirements && compatible != false; } }
    internal static string UnsupportedMessage
    {
        get
        {
            lock (Gate) return "この Windows 環境では作業ワークスペース機能を利用できません。\n" +
                "最低要件: Windows 11 24H2 (ビルド 26100) 以上。\n" +
                $"現在の OS ビルド: {Environment.OSVersion.Version.Build}\n" +
                (MeetsMinimumRequirements ? $"互換性確認: {failure}\n管理ボタンから再判定できます。\n" : "") +
                "その他の Win Tools 機能は引き続き利用できます。";
        }
    }
    internal sealed class HelperFailure(string message) : InvalidOperationException(message) { }
    sealed record Error(int HResult, string Message);

    static T Invoke<T>(int timeoutMs, params string[] args)
    {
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
        using var child = Process.Start(start) ?? throw new HelperFailure("互換性確認プロセスを起動できません。");
        var output = child.StandardOutput.ReadToEndAsync();
        if (!child.WaitForExit(timeoutMs))
        {
            try { child.Kill(entireProcessTree: true); } catch (Exception e) { Trace.WriteLine(e.Message); }
            throw new HelperFailure("タイムアウト: 仮想デスクトップ操作の応答がありません。");
        }
        if (!output.Wait(1000)) throw new HelperFailure("仮想デスクトップ操作の応答を取得できません。");
        var json = output.GetAwaiter().GetResult();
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
                throw new HelperFailure($"{kind} (0x{error.HResult:X8}): {error.Message}");
            }
            throw new HelperFailure($"仮想デスクトップ子プロセスが異常終了しました (0x{child.ExitCode:X8})。");
        }
        try
        {
            T? result = JsonSerializer.Deserialize<T>(json);
            return result is null ? throw new JsonException("応答なし") : result;
        }
        catch (JsonException e) { throw new HelperFailure("仮想デスクトップ操作の応答が不正です: " + e.Message); }
    }
    static void Failed(Exception e)
    {
        compatible = false; failure = e.Message; Trace.WriteLine(e);
    }
    internal static bool EnsureCompatible()
    {
        lock (Gate)
        {
            if (!MeetsMinimumRequirements) return false;
            try
            {
                var shell = Shell();
                if (shell.Window == 0 || shell.Pid == 0) throw new HelperFailure("Explorer が起動していません。");
                if (compatible == true && checkedShell == shell) return true;
                if (!Invoke<bool>(TimeoutMs, "probe")) throw new HelperFailure("互換性確認に失敗しました。");
                if (Shell() != shell) throw new HelperFailure("確認中に Explorer が再起動しました。再試行してください。");
                checkedShell = shell; compatible = true; failure = ""; return true;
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
            try { return Invoke<T>(TimeoutMs, args); }
            catch (Exception e)
            {
                Failed(e);
                throw new HelperFailure(e.Message + "\n操作結果を Win+Tab で確認してください。管理ボタンから再判定できます。");
            }
        }
    }
    internal static Guid Current() => Call<Guid>("current");
    internal static Guid[] List() => Call<Guid[]>("list");
    internal static Guid Create(string name) => Call<Guid>("create", name);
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
