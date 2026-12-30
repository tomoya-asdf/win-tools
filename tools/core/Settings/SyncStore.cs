using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinTools;

sealed record SyncEndpoint(string Account, string Name, long Id, string Provider = SyncStore.GitHub, string? Secret = null);
sealed record SyncDevice(string Name, DateTimeOffset Seen, bool Paused = false);
sealed record SyncDocument(string? Sha, JsonObject Groups, Dictionary<Guid, SyncDevice>? Devices = null);

sealed class SyncStore(SyncEndpoint remote, string profile, HttpClient? client = null)
{
    internal const string GitHub = "GitHub", Folder = "OneDrive", Dav = "WebDAV";
    internal static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(35), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    const int Limit = 512 * 1024;
    internal static string Protect(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) throw new ArgumentException("認証情報を入力してください。");
        var bytes = Encoding.UTF8.GetBytes(secret);
        try { return Convert.ToBase64String(UserDataProtection.Transform(bytes, true)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal static string Reveal(string secret)
    {
        var bytes = UserDataProtection.Transform(Convert.FromBase64String(secret), false);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    internal static string FileName(string name) => name == SyncState.Default ? "win-tools.settings.json" :
        $"win-tools.{Hash(Encoding.UTF8.GetBytes(name))}.settings.json";

    internal static SyncDocument Parse(byte[] bytes, string revision)
    {
        if (bytes.Length > Limit || string.IsNullOrWhiteSpace(revision)) throw new InvalidDataException("同期ファイルのサイズまたは版が不正です。");
        var data = JsonNode.Parse(bytes, documentOptions: new() { AllowDuplicateProperties = false })!.AsObject();
        if (data["version"]?.GetValue<int>() != 1 || data["groups"] is not JsonObject groups ||
            (int?)data["schema"] != 1 || data["devices"] is not JsonObject)
            throw new InvalidDataException("未対応の同期ファイルです。Win Tools のバージョンを確認してください。");
        var devices = data["devices"]?.Deserialize<Dictionary<Guid, SyncDevice>>() ?? [];
        if (devices.Any(p => p.Key == Guid.Empty || p.Value?.Name is not { Length: > 0 and <= 64 }))
            throw new InvalidDataException("デバイス情報が不正です。");
        return new(revision, groups, devices);
    }
    internal static byte[] Serialize(SyncDocument document)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, schema = 1, groups = document.Groups,
            devices = document.Devices ?? [] }, new JsonSerializerOptions { WriteIndented = true });
        if (bytes.Length > Limit) throw new InvalidDataException("同期設定が 512 KB を超えています。");
        return bytes;
    }

    internal static async Task<SyncEndpoint> Connect(SyncEndpoint input, CancellationToken token)
    {
        switch (input.Provider)
        {
            case GitHub:
                var github = new GitHubSettingsStore(input.Secret ?? throw new ArgumentException("トークンが必要です。"));
                var account = input.Id == 0 ? await github.Account(token) : input.Account;
                var repo = await github.Connect(account, input.Name, input.Id == 0 ? null : input.Id, token);
                return repo with { Provider = input.Provider, Secret = input.Secret };
            case Folder:
                if (!Path.IsPathFullyQualified(input.Name) || !Directory.Exists(input.Name))
                    throw new IOException("同期済みの OneDrive フォルダーを指定してください。");
                return input;
            case Dav:
                if (!Uri.TryCreate(input.Name, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || string.IsNullOrWhiteSpace(input.Account) ||
                    input.Account.Contains(':') || input.Secret == null)
                    throw new ArgumentException("HTTPS の WebDAV フォルダー URL と認証情報を指定してください。");
                return input;
            default: throw new InvalidDataException("未対応の同期先です。");
        }
    }

    string PathName => Path.Combine(remote.Name, FileName(profile));
    SyncDocument ReadFolder()
    {
        if (!Directory.Exists(remote.Name)) throw new DirectoryNotFoundException("同期フォルダーが見つかりません。");
        try
        {
            using var stream = File.OpenRead(PathName);
            if (stream.Length > Limit) throw new InvalidDataException("同期設定が 512 KB を超えています。");
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Parse(bytes, Hash(bytes));
        }
        catch (FileNotFoundException) { return new(null, new()); }
    }

    HttpRequestMessage Request(HttpMethod method)
    {
        var request = new HttpRequestMessage(method, remote.Name.TrimEnd('/') + "/" + FileName(profile));
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes(remote.Account + ":" + Reveal(remote.Secret!))));
        return request;
    }
    internal async Task<SyncDocument> Read(CancellationToken token)
    {
        if (remote.Provider == Folder) return await Task.Run(ReadFolder, token);
        if (remote.Provider != Dav) return await new GitHubSettingsStore(remote.Secret!, client).Read(remote, FileName(profile), token);
        using var request = Request(HttpMethod.Get);
        using var response = await (client ?? Http).SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(null, new());
        response.EnsureSuccessStatusCode();
        if (response.Headers.ETag is not { IsWeak: false } tag || tag.Tag == "*")
            throw new IOException("競合を検出するため、強い ETag を返す WebDAV が必要です。");
        return Parse(await response.Content.ReadAsByteArrayAsync(token), tag.Tag);
    }

    internal async Task Write(SyncDocument document, CancellationToken token)
    {
        if (remote.Provider == Folder)
        {
            await Task.Run(() =>
            {
                using var guard = new FileStream(PathName + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
                if (ReadFolder().Sha != document.Sha) throw new IOException("同期先が更新されました。再度同期してください。");
                AtomicFile.Write(PathName, Encoding.UTF8.GetString(Serialize(document)));
            }, token);
        }
        else if (remote.Provider == Dav)
        {
            using var request = Request(HttpMethod.Put);
            if (document.Sha == null) request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            else request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(document.Sha));
            request.Content = new ByteArrayContent(Serialize(document));
            request.Content.Headers.ContentType = new("application/json");
            using var response = await (client ?? Http).SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
                throw new IOException("WebDAV 側が更新されました。再度同期してください。");
            response.EnsureSuccessStatusCode();
        }
        else await new GitHubSettingsStore(remote.Secret!, client).Write(remote, FileName(profile), document, token);
    }
}
