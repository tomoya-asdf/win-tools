using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace WinTools;

// GlazeWM 3.10's local IPC accepts the same commands as its CLI.
sealed class GlazeClient : IDisposable
{
    readonly ClientWebSocket socket = new();
    internal static async Task<GlazeClient> Connect()
    {
        var client = new GlazeClient();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await client.socket.ConnectAsync(new Uri("ws://127.0.0.1:6123"), timeout.Token);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    internal bool Connected => socket.State == WebSocketState.Open;
    // Commands are serialized by the coordinator. Reuse the receive buffer
    // and decode each result before disposing the document.
    ArrayBufferWriter<byte> buffer = new(16384);
    async Task<T> Request<T>(string message, Func<JsonElement, T> read)
    {
        try { return await Exchange(message, read); }
        catch { socket.Abort(); throw; } // Never replay commands on reconnect.
    }

    // Separate connection so unsolicited messages cannot consume a command reply.
    internal async Task Watch(Action<bool> notify, CancellationToken token)
    {
        const string command = "sub -e workspace_activated workspace_deactivated workspace_updated focus_changed focused_container_moved monitor_added monitor_removed monitor_updated window_managed window_unmanaged binding_modes_changed pause_changed";
        using var registration = token.Register(socket.Abort);
        await Request(command, _ => true);
        notify(true);
        byte[] buffer = new byte[8192];
        while (!token.IsCancellationRequested)
        {
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (part.MessageType == WebSocketMessageType.Close) return;
            } while (!part.EndOfMessage);
            notify(false);
        }
    }

    async Task<T> Exchange<T>(string message, Func<JsonElement, T> read)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, timeout.Token);
        while (true)
        {
            if (buffer.Capacity > 1024 * 1024) buffer = new(16384);
            buffer.ResetWrittenCount();
            ValueWebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer.GetMemory(4096), timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close) throw new IOException("GlazeWM が IPC 接続を閉じました。");
                if (buffer.WrittenCount + result.Count > 16 * 1024 * 1024) throw new IOException("GlazeWM の応答が大きすぎます。");
                buffer.Advance(result.Count);
            } while (!result.EndOfMessage);
            using var json = JsonDocument.Parse(buffer.WrittenMemory);
            var root = json.RootElement;
            if (!root.TryGetProperty("clientMessage", out var request) || request.GetString() != message) continue;
            if (!root.GetProperty("success").GetBoolean()) throw new InvalidOperationException("GlazeWM: " + root.GetProperty("error").ToString());
            return read(root.GetProperty("data"));
        }
    }
    internal Task<bool> Paused() => Request("query paused", data => data.GetBoolean());
    internal Task<bool> InBindingMode() => Request("query binding-modes", data => data.GetProperty("bindingModes").GetArrayLength() != 0);
    internal Task<GlazeSnapshot> Snapshot() => Request("query monitors", data =>
        new GlazeSnapshot(data.GetProperty("monitors").Deserialize<GlazeContainer[]>(Program.Json) ?? []));
    internal Task<string?> Command(string command, string? id = null)
    {
        if (id != null && !Guid.TryParse(id, out _)) throw new ArgumentException("GlazeWM のコンテナ ID が不正です。");
        return Request(id == null ? "command " + command : $"command --id {id} {command}", data =>
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty("subjectContainerId", out var subject) ? subject.GetString() : null);
    }
    public void Dispose() => socket.Dispose();
}

sealed record GlazeWindowState(string Type = "", bool ShownOnTop = false, bool Maximized = false);
sealed record GlazeWorkingRect(int Top);
sealed class GlazeContainer
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string Name { get; init; } = "";
    public string? DisplayName { get; init; }
    public string DeviceName { get; init; } = "";
    public int Dpi { get; init; }
    public GlazeWorkingRect? WorkingRect { get; init; }
    public string? DevicePath { get; init; }
    public bool IsDisplayed { get; init; }
    public bool HasFocus { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double? TilingSize { get; init; }
    public string? TilingDirection { get; init; }
    public GlazeContainer[] Children { get; init; } = [];
    public long Handle { get; init; }
    public string ProcessName { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string Title { get; init; } = "";
    public GlazeWindowState? State { get; init; }
    public JsonElement? ActiveDrag { get; init; }
    public Rectangle Bounds => new(X, Y, Width, Height);
    public string MonitorDevice => DeviceName.TrimEnd('\0');
    public string MonitorKey => string.IsNullOrWhiteSpace(DevicePath) ? MonitorDevice : DevicePath.TrimEnd('\0');
    internal IEnumerable<GlazeContainer> Windows() => Type == "window" ? [this] :
        Children.SelectMany(child => child.Windows());
}

sealed record GlazeWorkspace(GlazeContainer Monitor, GlazeContainer Container)
{
    internal string Name => Container.Name;
    internal IEnumerable<GlazeContainer> Windows => Container.Windows();
}

sealed class GlazeSnapshot(GlazeContainer[] monitors)
{
    internal GlazeContainer[] Monitors { get; } = monitors;
    internal IEnumerable<GlazeWorkspace> Workspaces => Monitors.SelectMany(m => m.Children
        .Where(w => w.Type == "workspace").Select(w => new GlazeWorkspace(m, w)));
    internal GlazeWorkspace? Focused => Workspaces.FirstOrDefault(w => w.Container.HasFocus) ??
        Workspaces.FirstOrDefault(w => w.Monitor.HasFocus && w.Container.IsDisplayed);
    internal IEnumerable<GlazeWorkspace> Displayed => Workspaces.Where(w => w.Container.IsDisplayed);
}
