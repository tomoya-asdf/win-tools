using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinTools;

sealed class GitHubSettingsStore(string credential, HttpClient? client = null)
{
    internal const string DefaultRepo = "win-tools-settings";


    async Task<JsonObject?> Api(string endpoint, CancellationToken token, string method = "GET",
        JsonObject? body = null, bool allowMissing = false)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), "https://api.github.com/" + endpoint);
        request.Headers.Authorization = new("Bearer", SyncStore.Reveal(credential));
        request.Headers.UserAgent.ParseAdd("WinTools/2");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await (client ?? SyncStore.Http).SendAsync(request, token);
        if (allowMissing && response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new IOException($"GitHub 接続エラー ({(int)response.StatusCode})。トークン、対象リポジトリ、Contents 権限、競合を確認してください。");
        return JsonNode.Parse(await response.Content.ReadAsByteArrayAsync(token))!.AsObject();
    }

    internal async Task<string> Account(CancellationToken token)
    {
        var user = await Api("user", token);
        return user!["login"]!.GetValue<string>();
    }

    internal static SyncEndpoint Verify(string account, string name, JsonObject info, long? expected)
    {
        long id = info["id"]!.GetValue<long>();
        if (info["private"]?.GetValue<bool>() != true || info["visibility"]?.GetValue<string>() != "private" ||
            info["owner"]?["login"]?.GetValue<string>() != account || info["name"]?.GetValue<string>() != name ||
            info["fork"]?.GetValue<bool>() != false || expected != null && id != expected)
            throw new InvalidOperationException("本人所有の非公開リポジトリを指定してください。同期先が変更された場合は一度解除してください。");
        return new(account, name, id);
    }

    internal async Task<SyncEndpoint> Connect(string account, string name, long? expected, CancellationToken token)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-][A-Za-z0-9._-]{0,99}\z") || !Regex.IsMatch(account, @"\A[A-Za-z0-9-]+\z"))
            throw new ArgumentException("リポジトリ名のみを入力してください。");
        if (await Account(token) != account) throw new InvalidOperationException("GitHub アカウントが変わりました。同期を解除して接続し直してください。");
        var info = await Api($"repos/{account}/{name}", token);
        return Verify(account, name, info!, expected);
    }

    static string PathFor(SyncEndpoint repo, string file) => $"repos/{repo.Account}/{repo.Name}/contents/{file}";
    internal async Task<SyncDocument> Read(SyncEndpoint repo, string name, CancellationToken token)
    {
        var file = await Api(PathFor(repo, name), token, allowMissing: true);
        return Decode(file);
    }

    internal static SyncDocument Decode(JsonObject? file)
    {
        if (file == null) return new(null, new());
        if (file["type"]?.GetValue<string>() != "file" || file["encoding"]?.GetValue<string>() != "base64" ||
            file["size"]!.GetValue<int>() > 512 * 1024) throw new InvalidDataException("同期ファイルの形式またはサイズが不正です。");
        return SyncStore.Parse(Convert.FromBase64String(file["content"]!.GetValue<string>()), file["sha"]!.GetValue<string>());
    }

    internal static JsonObject Encode(SyncDocument document)
    {
        var content = SyncStore.Serialize(document);
        var payload = new JsonObject { ["message"] = "Sync Win Tools settings", ["content"] = Convert.ToBase64String(content) };
        if (document.Sha != null) payload["sha"] = document.Sha;
        return payload;
    }

    internal async Task Write(SyncEndpoint repo, string name, SyncDocument document, CancellationToken token)
    {
        var payload = Encode(document);
        // Recheck visibility and identity after any interactive conflict resolution.
        await Connect(repo.Account, repo.Name, repo.Id, token);
        await Api(PathFor(repo, name), token, "PUT", payload);
    }
}
