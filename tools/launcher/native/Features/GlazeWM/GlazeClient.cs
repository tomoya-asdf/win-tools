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
    async Task<JsonElement> Request(string message)
    {
        try { return await Exchange(message); }
        catch { socket.Abort(); throw; } // Never replay commands on reconnect.
    }

    // Separate connection so unsolicited messages cannot consume a command reply.
    internal async Task Watch(Action<bool> notify, CancellationToken token)
    {
        const string command = "sub -e workspace_activated workspace_deactivated workspace_updated focus_changed focused_container_moved monitor_added monitor_removed monitor_updated window_managed window_unmanaged binding_modes_changed pause_changed";
        using var registration = token.Register(socket.Abort);
        await Request(command);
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

    async Task<JsonElement> Exchange(string message)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, timeout.Token);
        byte[] buffer = new byte[16384];
        while (true)
        {
            using var output = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close) throw new IOException("GlazeWM が IPC 接続を閉じました。");
                if (output.Length + result.Count > 16 * 1024 * 1024) throw new IOException("GlazeWM の応答が大きすぎます。");
                output.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            using var json = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length));
            var root = json.RootElement;
            if (!root.TryGetProperty("clientMessage", out var request) || request.GetString() != message) continue;
            if (!root.GetProperty("success").GetBoolean()) throw new InvalidOperationException("GlazeWM: " + root.GetProperty("error").ToString());
            return root.GetProperty("data").Clone();
        }
    }
    internal async Task<bool> Paused() => (await Request("query paused")).GetBoolean();
    internal async Task<bool> InBindingMode() => (await Request("query binding-modes")).GetProperty("bindingModes").GetArrayLength() != 0;
    internal async Task<GlazeSnapshot> Snapshot()
    {
        var data = await Request("query monitors");
        return new(data.GetProperty("monitors").Deserialize<GlazeContainer[]>(Program.Json) ?? []);
    }
    internal async Task<string?> Command(string command, string? id = null)
    {
        if (id != null && !Guid.TryParse(id, out _)) throw new ArgumentException("GlazeWM のコンテナ ID が不正です。");
        var data = await Request(id == null ? "command " + command : $"command --id {id} {command}");
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("subjectContainerId", out var subject) ? subject.GetString() : null;
    }
    public void Dispose() => socket.Dispose();
}

sealed record GlazeWindowState(string Type = "", bool ShownOnTop = false, bool Maximized = false);
sealed class GlazeContainer
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string Name { get; init; } = "";
    public string? DisplayName { get; init; }
    public string DeviceName { get; init; } = "";
    public int Dpi { get; init; }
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
