using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WinTools;

internal sealed record DesktopSnapshot(Guid Current, Guid[] Desktops);

// Parent-side client. No private Explorer COM calls are permitted in this process.
static class VirtualDesktopControl
{
    const int TimeoutMs = 5000;
    static readonly object Gate = new();
    static bool? compatible;
    static volatile bool blocked;
    static bool quarantined;
    static volatile bool experimentalWrites;
    static volatile bool unknownTrial;
    static volatile bool savedFault;
    static DesktopCompatibilityCache.Identity? identity = DesktopCompatibilityCache.Current();
    static DesktopCompatibilityCache.Snapshot? saved = DesktopCompatibilityCache.Read(identity);
    static string cacheStatus = "未保存";
    static VirtualDesktopControl() => LoadConsent();
    static void LoadConsent()
    {
        unknownTrial = DesktopCompatibility.CanTryCurrent && saved?.Trial == true;
        experimentalWrites = DesktopCompatibilityCache.RestoreWrites(saved);
        savedFault = saved?.Faulted == true;
        cacheStatus = saved == null ? "一致する保存結果なし" : "保存結果あり（再確認が必要）";
    }
    internal static DesktopCompatibility.Profile Profile => DesktopCompatibility.WithTrial(DesktopCompatibility.Current, DesktopCompatibility.CanTryCurrent && unknownTrial);
    internal static bool CanTryUnknown => DesktopCompatibility.CanTryCurrent;
    internal static bool SupportsDesktopNames => Profile.SupportsDesktopNames;
    internal static bool SupportsDesktopReorder => Profile.SupportsReorder;
    internal static bool ExperimentalWritesEnabled => experimentalWrites && !savedFault && !blocked;
    internal static bool UnknownTrialEnabled => unknownTrial;
    internal static bool WritesAllowed => !blocked && !savedFault && compatible == true && (Profile.Writable ||
        (DesktopCompatibility.AllowsExperimentalWrites(Profile) && experimentalWrites));
    static void SaveResult(bool fault = false, bool force = false)
    {
        if (identity == null) { cacheStatus = "環境情報を取得できないため保存しません"; return; }
        var results = saved?.Results != null ? new Dictionary<string, string>(saved.Results) : new Dictionary<string, string>();
        foreach (var pair in capabilities) results[pair.Key] = pair.Value;
        if (!force && saved is { } prior && prior.Trial == unknownTrial && prior.Writes == (experimentalWrites && !fault) && prior.Faulted == fault &&
            prior.Results.Count == results.Count && results.All(p => prior.Results.GetValueOrDefault(p.Key) == p.Value) && cacheStatus == "保存済み") return;
        var value = new DesktopCompatibilityCache.Snapshot(identity, unknownTrial, experimentalWrites && !fault, fault, results, DateTimeOffset.UtcNow);
        saved = value;
        cacheStatus = DesktopCompatibilityCache.Save(value) ? "保存済み" : "保存失敗（今回のセッションのみ）";
    }
    internal static bool EnableUnknownTrial()
    {
        lock (Gate)
        {
            if (!CanTryUnknown || quarantined) return false;
            if (unknownTrial && !savedFault) return EnsureCompatible();
            unknownTrial = true; experimentalWrites = false;
            return EnsureCompatible(true);
        }
    }
    internal static bool EnableExperimentalWrites()
    {
        lock (Gate)
        {
            if (!DesktopCompatibility.AllowsExperimentalWrites(Profile) || !EnsureCompatible()) return false;
            experimentalWrites = true; SaveResult(); return true;
        }
    }
    internal static void DisableTrial()
    {
        lock (Gate)
        {
            unknownTrial = false; experimentalWrites = false; compatible = null; capabilities.Clear();
            SaveResult(savedFault, force: true);
        }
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
    internal static bool MeetsMinimumRequirements => Profile.Readable;
    // Unknown is offered for explicit testing, not treated as proof of compatibility.
    internal static bool IsSupported => MeetsMinimumRequirements && !blocked && !savedFault;
    internal static string? WorkspaceMinimumNotice
    {
        get
        {
            var version = Environment.OSVersion.Version;
            int revision = DesktopCompatibility.Revision;
            return DesktopCompatibility.BelowWorkspaceMinimum(version, revision)
                ? $"この PC は作業ワークスペースの専用デスクトップ機能に対応していません。\n最低要件: Windows 10 1809 (OS ビルド 17763)\n現在: OS ビルド {version.Build}.{(revision >= 0 ? revision.ToString() : "不明")}\nWindows の更新をご確認ください。登録内容の編集は引き続き利用できます。"
                : null;
        }
    }
    internal static string UnsupportedMessage
    {
        get
        {
            return WorkspaceMinimumNotice ?? ("この Windows 環境では専用の仮想デスクトップ管理を利用できません。\n" +
                "対応: Windows 10 1809以降、Windows 11 21H2以降の既知ABI。未登録の将来ビルドは管理画面から明示的に試験できます。\n" +
                $"現在の OS ビルド: {Environment.OSVersion.Version.Build}（UBR: {DesktopCompatibility.Revision}）\n" +
                (MeetsMinimumRequirements ? $"互換性確認: {failure}\n管理ボタンから再判定できます。異常終了後は Explorer または Win Tools の再起動が必要な場合があります。\n" : "") +
                "登録済みワークスペースの設定とその他の Win Tools 機能は引き続き利用できます。");
        }
    }
    internal sealed class HelperFailure(string message, bool unknown = false, bool fatal = true) : InvalidOperationException(message)
    { internal bool Unknown => unknown; internal bool Fatal => fatal; }
    internal static string Diagnostics => $"OS {Environment.OSVersion.Version.Build}.{DesktopCompatibility.Revision} / {Profile.Name}\n" +
        $"Private IID (candidate, not detected): {(MeetsMinimumRequirements ? "53F5CA0B-158F-4124-900C-057158060B27" : "none")}\n" +
        $"Private API: {(!MeetsMinimumRequirements ? "OS profile unavailable" : blocked || savedFault ? "blocked: " + failure : compatible == true ? "read probe passed" : "not yet verified")}\n" +
        "Official API: window enumeration / window desktop ID / own-window move (independent of private API)\n" +
        $"Compatibility cache: {cacheStatus}; trial={unknownTrial}; consent={experimentalWrites}\n" +
        (saved is { } previous ? $"Last saved: {previous.CheckedAt:u}; historical: {string.Join(", ", previous.Results.Select(p => p.Key + "=" + p.Value))}\n" : "") +
        "Private operations (current session):\n" +
        string.Join("\n", new[] { "list", "current", "name", "create", "rename", "switch", "remove", "reorder", "move", "pin" }.Select(op =>
            $"{op}: {(!MeetsMinimumRequirements || blocked || savedFault || DesktopCompatibility.IsMutation(op) && !WritesAllowed ? "Unavailable" : capabilities.GetValueOrDefault(op, "Unknown"))}")) + "\n" + string.Join("\n", diagnosticHistory);
    internal static Task<bool> EnsureAsync(bool retry = false) => Task.Run(() => EnsureCompatible(retry));
    internal static Task<Guid> CurrentAsync() => Task.Run(Current);
    internal static Task<Guid[]> ListAsync() => Task.Run(List);
    internal static Task<DesktopSnapshot> SnapshotAsync() => Task.Run(() => Call<DesktopSnapshot>("snapshot"));
    internal static Task<Guid> CreateAsync() => Task.Run(() => Call<Guid>("create"));
    internal static Task RenameAsync(Guid id, string name) => Task.Run(() => Rename(id, name));
    internal static Task SwitchAsync(Guid id) => Task.Run(() => Switch(id));
    internal static Task RemoveAsync(Guid id, Guid fallback) => Task.Run(() => Remove(id, fallback));
    internal static Task ReorderAsync(Guid id, int index) => Task.Run(() =>
    {
        if (!SupportsDesktopReorder) throw new NotSupportedException("この仮想デスクトップABIでは並べ替えを利用できません。");
        return Call<bool>("reorder", id.ToString(), index.ToString());
    });
    internal static Task<string> NameAsync(Guid id) => Task.Run(() => Call<string>("name", id.ToString()));
    internal static Task<bool> TogglePinAsync(WorkspaceDesktop.Window w) => Task.Run(() =>
        Call<bool>("pin", w.Handle.ToInt64().ToString(), w.Pid.ToString(), w.Started.ToString()));
    internal static Task MoveAsync(WorkspaceDesktop.Window window, Guid id) => Task.Run(() =>
    {
        if (!WorkspaceDesktop.Same(window)) throw new InvalidOperationException("Window identity changed.");
        if (window.Pid == (uint)Environment.ProcessId)
        {
            WorkspaceDesktop.MoveOwnWindow(window.Handle, id);
            DesktopBroker.InvalidateWindows();
            if (!WorkspaceDesktop.InDesktop(window, id)) throw new HelperFailure("移動結果を確認できません。", true, false);
            return;
        }
        lock (Gate)
        {
            Call<bool>("move", id.ToString(), window.Handle.ToInt64().ToString(), window.Pid.ToString(), window.Started.ToString());
            if (Shell() != checkedShell) { var error = new HelperFailure("Explorer が再起動しました。移動結果は不明です。", true); capabilities["move"] = "Unknown"; quarantined = true; Failed(error); throw error; }
            if (!WorkspaceDesktop.InDesktop(window, id)) { capabilities["move"] = "Unknown"; SaveResult(); throw new HelperFailure("移動結果を確認できません。", true, false); }
            capabilities["move"] = "Available"; SaveResult();
        }
    });
    sealed record Error(int HResult, string Message);

    // All requests, including verification, are serialized by Gate. A timeout
    // invalidates the entire stream so a late reply can never satisfy another call.
    static readonly bool workspaceClient = typeof(VirtualDesktopControl).Assembly.GetName().Name == "WinTools.Workspace";
    static long retryBrokerAfter;
    static Process? host;
    static (bool Trial, bool Writes, uint Shell, int Revision) hostKey;
    static void ResetHost()
    {
        using var old = host;
        host = null;
        try { if (old != null && !old.HasExited) old.Kill(); }
        catch (Exception e) { Trace.WriteLine(e.Message); }
    }
    static Process StartHost()
    {
        var executable = Environment.ProcessPath ?? throw new HelperFailure("実行ファイルを特定できません。");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };
        // For `dotnet WinTools.Launcher.dll`, argument zero is the entry-point DLL.
        // The published single-file executable needs no DLL argument.
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        start.ArgumentList.Add("--desktop-host");
        start.Environment.Remove("WINTOOLS_DESKTOP_EXPERIMENTAL");
        start.Environment.Remove("WINTOOLS_DESKTOP_TRIAL");
        if (unknownTrial && CanTryUnknown) start.Environment["WINTOOLS_DESKTOP_TRIAL"] = "1";
        if (experimentalWrites && DesktopCompatibility.AllowsExperimentalWrites(Profile)) start.Environment["WINTOOLS_DESKTOP_EXPERIMENTAL"] = "1";
        return Process.Start(start) ?? throw new HelperFailure("DesktopHost を起動できません。");
    }
    static T Invoke<T>(int timeoutMs, params string[] args)
    {
        lock (Gate) return InvokeAsync<T>(timeoutMs, args).GetAwaiter().GetResult();
    }
    static async Task<T> InvokeAsync<T>(int timeoutMs, string[] args)
    {
        var watch = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(timeoutMs);
        // Known profiles can share the resident's isolated worker. Trials stay
        // local to the process in which the user granted consent.
        if (workspaceClient && Profile.Writable && !args[0].StartsWith("test-", StringComparison.Ordinal) &&
            Environment.TickCount64 >= retryBrokerAfter)
        {
            try
            {
                var reply = await DesktopClient.Exchange(["workspace", .. args], timeout.Token, true).ConfigureAwait(false);
                if (reply is { } response)
                {
                    ResetHost();
                    return response.GetProperty("result").Deserialize<T>() ?? throw new IOException("Empty result");
                }
                retryBrokerAfter = Environment.TickCount64 + 5000;
            }
            catch (Exception e)
            {
                throw new HelperFailure("Workspace IPC: " + e.Message, DesktopCompatibility.IsMutation(args[0]), false);
            }
        }
        string json;
        int status;
        try
        {
            var key = (unknownTrial, experimentalWrites, checkedShell.Pid, DesktopCompatibility.Revision);
            if (host == null || host.HasExited || key != hostKey)
            {
                ResetHost();
                host = StartHost();
                hostKey = key;
            }
            var child = host;
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(args)).WaitAsync(timeout.Token).ConfigureAwait(false);
            string? line = await child.StandardOutput.ReadLineAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
            if (line == null || line.Length < 3 || line[1] != ' ' || line[0] is not ('0' or '3'))
                throw new IOException("DesktopHost protocol");
            status = line[0] - '0';
            json = line[2..];
        }
        catch (OperationCanceledException)
        {
            ResetHost();
            lastDiagnostic = $"{args[0]}: timeout, {watch.ElapsedMilliseconds} ms"; RecordDiagnostic(lastDiagnostic);
            throw new HelperFailure("タイムアウト: 仮想デスクトップ操作の結果は不明です。", true, !DesktopCompatibility.IsMutation(args[0]));
        }
        catch (Exception ex)
        {
            // Preserve ABI quarantine for native crashes. Never replay an in-flight mutation.
            bool crashed = host is { HasExited: true } failed && failed.ExitCode < 0;
            ResetHost();
            throw new HelperFailure("DesktopHost が異常終了しました。結果は不明です。 " + ex.Message, true, crashed);
        }
        lastDiagnostic = $"{args[0]}: status=0x{status:X8}, {watch.ElapsedMilliseconds} ms";
        if (status != 0)
        {
            Error? error = null;
            if (status == 3)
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
                bool fatal = unchecked((uint)error.HResult) is 0x80004002 or 0x80040154 or 0x800706BA or 0x80010108 or 0x800703E6 or 0x8000FFFF;
                throw new HelperFailure($"{kind} (0x{error.HResult:X8}): {error.Message}", DesktopCompatibility.IsMutation(args[0]), fatal);
            }
            RecordDiagnostic(lastDiagnostic);
            throw new HelperFailure($"仮想デスクトップ子プロセスが異常終了しました (0x{status:X8})。", true);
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
        compatible = false; blocked = true; savedFault = true; experimentalWrites = false; failure = e.Message; Trace.WriteLine(e.GetType().Name); SaveResult(true);
    }
    internal static bool EnsureCompatible(bool retry = false)
    {
        lock (Gate)
        {
            try
            {
                var shell = Shell();
                if (shell.Window == 0 || shell.Pid == 0)
                { compatible = null; return false; }
                bool shellChanged = checkedShell != shell;
                if (shellChanged || retry || (identity != null && identity.Revision != DesktopCompatibility.Revision))
                {
                    var currentIdentity = DesktopCompatibilityCache.Current();
                    bool environmentChanged = identity != currentIdentity;
                    if (environmentChanged) { identity = currentIdentity; saved = DesktopCompatibilityCache.Read(identity); LoadConsent(); }
                    if (shellChanged || environmentChanged)
                    {
                        compatible = null; blocked = false; capabilities.Clear();
                        if (shellChanged) { quarantined = false; ResetHost(); DesktopBroker.InvalidateWindows(); }
                        checkedShell = shell;
                    }
                }
                if (!MeetsMinimumRequirements) return false;
                if (savedFault && !retry) return false;
                if (quarantined) return false;
                if (compatible == true && !retry) return true;
                if (blocked && !retry) return false;
                if (retry) { capabilities.Clear(); if (savedFault) experimentalWrites = false; }
                if (!Invoke<bool>(TimeoutMs, "probe")) throw new HelperFailure("互換性確認に失敗しました。");
                if (Shell() != shell) throw new HelperFailure("確認中に Explorer が再起動しました。再試行してください。");
                checkedShell = shell; compatible = true; blocked = false; savedFault = false; failure = ""; capabilities["list"] = capabilities["current"] = "Available"; SaveResult(force: true); return true;
            }
            catch (Exception e) { quarantined = true; Failed(e); return false; }
        }
    }
    static T Call<T>(params string[] args)
    {
        lock (Gate)
        {
            // Do not silently retry a possibly completed mutating command.
            if (!EnsureCompatible()) throw new HelperFailure(UnsupportedMessage);
            if (DesktopCompatibility.IsMutation(args[0]) && !WritesAllowed) throw new HelperFailure("このビルドでは変更操作を利用できません。診断画面で対応状況を確認してください。", false, false);
            try
            {
                var result = Invoke<T>(TimeoutMs, args);
                if (DesktopCompatibility.IsMutation(args[0])) DesktopBroker.InvalidateWindows();
                if (Shell() != checkedShell) throw new HelperFailure("Explorer が再起動しました。操作結果は不明です。", true);
                if (result is DesktopSnapshot snapshot) DesktopBroker.Observe(snapshot);
                if (DesktopCompatibility.IsMutation(args[0]) && args[0] is not ("move" or "pin"))
                {
                    var verification = new DesktopVerification(
                        () => Invoke<Guid[]>(TimeoutMs, "list"), () => Invoke<Guid>(TimeoutMs, "current"),
                        id => Invoke<string>(TimeoutMs, "name", id.ToString()));
                    if (!verification.Matches(args, result)) throw new HelperFailure("変更結果を確認できません。", true, false);
                    if (Shell() != checkedShell) throw new HelperFailure("確認中に Explorer が再起動しました。", true);
                }
                if (args[0] != "move") { capabilities[args[0]] = "Available"; SaveResult(); } return result;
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
                            if (typeof(T) == typeof(bool)) { capabilities[args[0]] = "Available"; SaveResult(); return (T)(object)true; }
                    }
                    catch (Exception refresh) { quarantined = true; Failed(refresh); }
                }
                SaveResult(savedFault);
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
        int? pid = host?.Id;
        if (pid == null || !Invoke<bool>(TimeoutMs, "test-ping") || host?.Id != pid) return false;
        bool Fails(int timeout, string arg, string expected)
        {
            try { Invoke<bool>(timeout, arg); return false; }
            catch (HelperFailure e) { return e.Message.Contains(expected, StringComparison.Ordinal); }
        }
        return Fails(TimeoutMs, "test-error", "80004002") &&
            Fails(TimeoutMs, "test-exit", "異常終了") && Invoke<bool>(TimeoutMs, "test-ping") &&
            Fails(500, "test-timeout", "タイムアウト") && Invoke<bool>(TimeoutMs, "test-ping");
    }
}
