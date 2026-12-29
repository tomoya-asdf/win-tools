using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinTools;

// gh owns authentication. Neither an access token nor the document is passed on the command line.
sealed class GitHubSettingsStore
{
    internal const string DefaultRepo = "win-tools-settings";
    const string FileName = "win-tools.settings.json";
    internal sealed record Repository(string Account, string Name, long Id);
    internal sealed record Document(string? Sha, JsonObject Groups);

    static ProcessStartInfo Cli(params string[] arguments)
    {
        var paths = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\GitHub CLI" }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(p => p.Trim('"')));
        string? exe = paths.Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p, "gh.exe")).FirstOrDefault(File.Exists);
        if (exe == null) throw new InvalidOperationException("GitHub CLI が必要です。インストール後に Win Tools を再起動してください。");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        foreach (var key in new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_DEBUG", "GH_HOST", "GH_REPO" }) start.Environment.Remove(key);
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        return start;
    }

    internal static async Task Login(CancellationToken token)
    {
        var start = Cli("auth", "login", "--hostname", "github.com", "--git-protocol", "https", "--web", "--skip-ssh-key");
        using var process = Process.Start(start) ?? throw new IOException("GitHub CLI を起動できません。");
        try { await process.WaitForExitAsync(token); }
        finally { if (!process.HasExited) process.Kill(); }
        if (process.ExitCode != 0) throw new InvalidOperationException("GitHub CLI のサインインが完了しませんでした。");
    }

    static async Task<JsonObject?> Api(string endpoint, CancellationToken token, string method = "GET",
        JsonObject? body = null, bool allowMissing = false)
    {
        var start = Cli("api", "--hostname", "github.com", "--include", "--method", method, endpoint);
        start.CreateNoWindow = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        if (body != null)
        {
            start.ArgumentList.Add("--input");
            start.ArgumentList.Add("-");
            start.RedirectStandardInput = true;
            start.StandardInputEncoding = new UTF8Encoding(false);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        using var process = Process.Start(start) ?? throw new IOException("GitHub CLI を起動できません。");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            if (body != null)
            {
                await process.StandardInput.WriteAsync(body.ToJsonString().AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
            string response = (await output).Replace("\r\n", "\n");
            await errors; // Do not display raw API responses or credentials in the UI.
            string status = response.Split('\n', 2)[0].Split(' ').ElementAtOrDefault(1) ?? "";
            if (allowMissing && status == "404") return null;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(status switch
                {
                    "409" or "422" => "GitHub 側で変更がありました。同期先と書き込み権限を確認して再実行してください。",
                    "403" => "GitHub へのアクセスが拒否されました。権限または API の利用制限を確認してください。",
                    "404" => "同期先にアクセスできません。リポジトリとアカウントを確認してください。",
                    _ => "GitHub に接続できません。GitHub CLI のサインインとネットワークを確認してください。"
                });
            int index = response.IndexOf("\n\n", StringComparison.Ordinal);
            if (index < 0 || !status.StartsWith('2')) throw new InvalidDataException("GitHub の応答が不正です。");
            return JsonNode.Parse(response[(index + 2)..])!.AsObject();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("GitHub への接続がタイムアウトしました。"); }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    internal static async Task<string> Account(CancellationToken token)
    {
        var user = await Api("user", token);
        return user!["login"]!.GetValue<string>();
    }

    internal static Repository Verify(string account, string name, JsonObject info, long? expected)
    {
        long id = info["id"]!.GetValue<long>();
        if (info["private"]?.GetValue<bool>() != true || info["visibility"]?.GetValue<string>() != "private" ||
            info["owner"]?["login"]?.GetValue<string>() != account || info["name"]?.GetValue<string>() != name ||
            info["fork"]?.GetValue<bool>() != false || expected != null && id != expected)
            throw new InvalidOperationException("本人所有の非公開リポジトリを指定してください。同期先が変更された場合は一度解除してください。");
        return new(account, name, id);
    }

    internal static async Task<Repository> Connect(string account, string name, long? expected,
        Func<bool>? confirmCreate, CancellationToken token)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-][A-Za-z0-9._-]{0,99}\z") || !Regex.IsMatch(account, @"\A[A-Za-z0-9-]+\z"))
            throw new ArgumentException("リポジトリ名のみを入力してください。");
        if (await Account(token) != account) throw new InvalidOperationException("GitHub アカウントが変わりました。同期を解除して接続し直してください。");
        var info = await Api($"repos/{account}/{name}", token, allowMissing: expected == null);
        if (info == null)
        {
            if (confirmCreate?.Invoke() != true) throw new OperationCanceledException();
            info = await Api("user/repos", token, "POST", new() { ["name"] = name, ["private"] = true, ["auto_init"] = true });
        }
        return Verify(account, name, info!, expected);
    }

    static string PathFor(Repository repo) => $"repos/{repo.Account}/{repo.Name}/contents/{FileName}";
    internal static async Task<Document> Read(Repository repo, CancellationToken token)
    {
        var file = await Api(PathFor(repo), token, allowMissing: true);
        return Decode(file);
    }

    internal static Document Decode(JsonObject? file)
    {
        if (file == null) return new(null, new());
        if (file["type"]?.GetValue<string>() != "file" || file["encoding"]?.GetValue<string>() != "base64" ||
            file["size"]!.GetValue<int>() > 512 * 1024) throw new InvalidDataException("同期ファイルの形式またはサイズが不正です。");
        var json = JsonNode.Parse(Convert.FromBase64String(file["content"]!.GetValue<string>()))!.AsObject();
        if (json["version"]?.GetValue<int>() != 1 || json["groups"] is not JsonObject groups)
            throw new InvalidDataException("対応していない同期ファイルです。");
        return new(file["sha"]!.GetValue<string>(), groups);
    }

    internal static JsonObject Encode(Document document)
    {
        var data = new JsonObject { ["version"] = 1, ["groups"] = document.Groups.DeepClone() };
        var content = Encoding.UTF8.GetBytes(data.ToJsonString(new() { WriteIndented = true }));
        if (content.Length > 512 * 1024) throw new InvalidDataException("同期設定が 512 KB を超えています。");
        var payload = new JsonObject { ["message"] = "Sync Win Tools settings", ["content"] = Convert.ToBase64String(content) };
        if (document.Sha != null) payload["sha"] = document.Sha;
        return payload;
    }

    internal static async Task Write(Repository repo, Document document, CancellationToken token)
    {
        var payload = Encode(document);
        // Recheck visibility and identity after any interactive conflict resolution.
        await Connect(repo.Account, repo.Name, repo.Id, null, token);
        await Api(PathFor(repo), token, "PUT", payload);
    }
}
