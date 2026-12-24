using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace WinTools;

// One UTF-8 JSON array per connection. Subscribers receive one JSON object per line.
internal static class DesktopClient
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint id);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int pid, out uint id);
    internal static uint Session => ProcessIdToSessionId(Environment.ProcessId, out var id) ? id : throw new IOException();
    internal static string Name => $"WinTools.Desktop.v1.{Session}";
    internal static bool Local(NamedPipeServerStream pipe) =>
        GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var id) && id == Session;

    internal static async Task<object> Send(string[] args, CancellationToken token) =>
        await Exchange(args, token, false).ConfigureAwait(false) ?? throw new IOException("Launcher unavailable");

    // null means no pipe was opened. Never fall back locally once a byte could have been sent.
    internal static async Task<JsonElement?> Exchange(string[] args, CancellationToken token, bool optional)
    {
        using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { await pipe.ConnectAsync(optional ? 100 : 800, timeout.Token).ConfigureAwait(false); }
        catch (TimeoutException) when (optional) { return null; }
        if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var id) || id != Session)
            throw new UnauthorizedAccessException();
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args)+"\n"), timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(pipe);
        var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new IOException("DesktopHost disconnected");
        var result = JsonSerializer.Deserialize<JsonElement>(line);
        if (result.TryGetProperty("error", out var error)) throw new InvalidOperationException(error.GetString());
        return result;
    }
}
