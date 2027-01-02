using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace WinTools;

// Only this pack is managed by Win Tools. Never replace settings.json, stop
// Zebar itself, or modify another pack's files.
sealed class ZebarSession(Action<string> receive, Action changed) : IDisposable
{
    internal const string Pack = "wintools-powerarrow";
    internal const int Height = 24;
    internal static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glzr", "zebar", Pack);
    internal int ConnectedScreens { get; private set; }
    internal bool Active => ConnectedScreens > 0;
    internal string Status { get; private set; } = "接続待ち";
    Process? bridge;
    string? last;
    bool disposed;
    readonly Channel<(string Mode, string State)> updates = Channel.CreateBounded<(string, string)>(new BoundedChannelOptions(1)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
    });

    internal static string? Executable()
    {
        string[] paths = [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "glzr.io", "Zebar"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Zebar"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
        ];
        return paths.Select(p => Path.Combine(p.Trim('"'), "zebar.exe")).FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(p));
    }

    internal static void Install(string directory, int port, string key)
    {
        Directory.CreateDirectory(directory);
        string marker = Path.Combine(directory, ".wintools");
        if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException($"{directory} は既に使用されています。別の名前に変更してください。");
        if (!File.Exists(marker)) AtomicFile.Write(marker, Pack);
        foreach (var file in new[] { "bar.css", "bar.js", "index.html", "tray.html", "tray.js", "zpack.json" })
        {
            using var stream = typeof(ZebarSession).Assembly.GetManifestResourceStream("Zebar." + file)
                ?? throw new FileNotFoundException(file);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().Replace("__ENDPOINT__", $"ws://127.0.0.1:{port}/{key}");
            var path = Path.Combine(directory, file);
            if (!File.Exists(path) || File.ReadAllText(path) != text) AtomicFile.Write(path, text);
        }
    }

    string taskbar = "Keep";
    internal void SetMode(string mode)
    {
        taskbar = mode is "AutoHide" or "Show" ? mode : "Keep";
        updates.Writer.TryWrite((taskbar, last ?? "[]"));
    }

    internal async Task Start(string helper, string mode)
    {
        var executable = Executable() ?? throw new FileNotFoundException("Zebar 3.3.1 以降をインストールしてください。");
        await Connect(helper, mode, DirectoryPath);
        if (!disposed) Open(executable);
    }

    internal async Task<Uri> Connect(string helper, string mode, string directory)
    {
        var encoding = new UTF8Encoding(false);
        bridge = Process.Start(new ProcessStartInfo(helper, "--zebar")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, StandardInputEncoding = encoding,
            RedirectStandardOutput = true, StandardOutputEncoding = encoding
        }) ?? throw new IOException("Zebar 連携を開始できません。");
        var key = RandomNumberGenerator.GetHexString(64);
        await bridge.StandardInput.WriteLineAsync(key);
        SetMode(mode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (!ushort.TryParse(await bridge.StandardOutput.ReadLineAsync(timeout.Token), out var port) || port == 0)
            throw new IOException("Zebar 連携の初期化に失敗しました。");
        await Task.Run(() => Install(directory, port, key));
        if (!disposed) _ = Pump(bridge);
        return new Uri($"ws://127.0.0.1:{port}/{key}");
    }

    internal void Open(string executable)
    {
        using var child = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "start-widget-preset", "--pack", Pack, "--widget-name", "bar", "--preset", "default" }
        });
        if (child == null) throw new IOException("Zebar を起動できません。");
        if (!Active) Status = "接続待ち。既に Zebar が起動していた場合はトレイで Exit を選び、再度「適用・起動」してください。";
    }

    async Task Pump(Process child)
    {
        try
        {
            var writer = WriteUpdates(child.StandardInput);
            while (!disposed && await child.StandardOutput.ReadLineAsync() is { } line)
            {
                if (disposed) return;
                if (line.StartsWith("active ") && int.TryParse(line.AsSpan(7), out int count))
                {
                    ConnectedScreens = count;
                    Status = Active ? $"接続中（{count} 画面）" : "停止中。「適用・起動」で再表示できます。";
                    changed();
                }
                else if (Active) receive(line);
            }
            updates.Writer.TryComplete();
            await writer;
        }
        catch (Exception e) { Trace.WriteLine(e.Message); }
        finally
        {
            if (!disposed)
            {
                Status = "通信が終了しました。「適用・起動」で再接続してください。";
                Dispose();
                changed();
            }
        }
    }

    async Task WriteUpdates(StreamWriter writer)
    {
        string? previousMode = null;
        await foreach (var (mode, state) in updates.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (mode != previousMode) await writer.WriteLineAsync(mode).ConfigureAwait(false);
            previousMode = mode;
            await writer.WriteLineAsync(state).ConfigureAwait(false);
        }
    }

    internal void Publish(string state)
    {
        if (last != state && updates.Writer.TryWrite((taskbar, state))) last = state;
    }

    internal bool Running => !disposed && bridge is { HasExited: false };
    public void Dispose() => Close(false);
    internal void Close(bool waitForRestore)
    {
        if (disposed) return;
        disposed = true;
        ConnectedScreens = 0;
        updates.Writer.TryComplete();
        if (bridge == null) return;
        // Closing stdin releases the shell setting. Do not kill the guard.
        try { bridge.StandardInput.BaseStream.Close(); }
        catch (Exception e) { Trace.WriteLine(e.Message); }
        if (waitForRestore)
            try { bridge.WaitForExit(1000); }
            catch (InvalidOperationException e) { Trace.WriteLine(e.Message); }
        bridge.Dispose();
    }
}
