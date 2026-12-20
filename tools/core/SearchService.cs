using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WinTools;

internal static class SearchService
{
    internal static Process StartWorker()
    {
        if (!File.Exists(CorePaths.SearchEngine)) throw new FileNotFoundException("Search engine missing.");
        var start = new ProcessStartInfo(CorePaths.SearchEngine)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "serve", "--base", Path.Combine(CorePaths.UserDir,"search") }) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("Cannot start search engine.");
    }
    // The caller owns the worker. A persistent GUI worker must consume the
    // reply before accepting another request; CLI uses a single-use worker.
    internal static async Task<string> Query(Process worker, object request, CancellationToken token)
    {
        await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(),token);
        return await worker.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(60),token)
            ?? throw new IOException("Search engine stopped.");
    }

    internal static async Task<JsonElement[]> Search(string id, string query, string? path, bool regex, string? backend, CancellationToken token)
    {
        using var worker=StartWorker();
        try
        {
            var output=await Query(worker,new { mode = id == "search" ? "files" : "grep", query, path, sort="path", descending=false, regex, backend=backend??"local" },token);
            using var doc=JsonDocument.Parse(output);
            if(doc.RootElement.TryGetProperty("error",out var error))throw new IOException(error.GetString());
            return doc.RootElement.GetProperty("rows").EnumerateArray().Select(x=>x.Clone()).ToArray();
        }
        finally { ProcessLifetime.Stop(worker); }
    }
}
