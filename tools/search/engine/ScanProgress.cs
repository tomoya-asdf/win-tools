using System.Diagnostics;
using System.Text.Json;

// Separate from SQLite so a long extraction/write transaction cannot block UI polling.
sealed class ScanProgress
{
    public sealed class RootProgress(string root, bool files, bool grep)
    {
        public string Root { get; } = root;
        public bool Files { get; } = files;
        public bool Grep { get; } = grep;
        public string State { get; set; } = "Waiting";
        public long Processed { get; set; }
        public long Committed { get; set; }
        public long Eligible { get; set; }
        public long GrepReady { get; set; }
        public long GrepFailed { get; set; }
        public int SkippedPaths { get; set; }
        public string? Error { get; set; }
        public string? Method { get; set; }
    }
    internal const string FileName = "ScanProgress.json";
    readonly string path;
    readonly Stopwatch throttle = Stopwatch.StartNew();
    readonly int pid = Environment.ProcessId;
    readonly long processStarted = ProcessStartTicks();
    static long ProcessStartTicks() { using var process = Process.GetCurrentProcess(); return process.StartTime.ToUniversalTime().Ticks; }
    readonly string started = DateTimeOffset.UtcNow.ToString("O");
    readonly RootProgress[] roots;
    public ScanProgress(string directory, string[] all, string[] files, string[] grep)
    {
        path = Path.Combine(directory, FileName);
        roots = all.Select(r => new RootProgress(r, files.Contains(r, StringComparer.OrdinalIgnoreCase), grep.Contains(r, StringComparer.OrdinalIgnoreCase))).ToArray();
        Publish(true);
    }
    public RootProgress For(string root) => roots.First(r => StringComparer.OrdinalIgnoreCase.Equals(r.Root, root));
    public void Publish(bool force = false, bool finished = false)
    {
        if (!force && throttle.ElapsedMilliseconds < 750) return;
        throttle.Restart();
        string tmp = path + ".tmp"; // only the worker holding worker.lock writes here
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(new { SchemaVersion = 1, ProcessId = pid, ProcessStarted = processStarted, Started = started, Updated = DateTimeOffset.UtcNow.ToString("O"), Finished = finished, Roots = roots }));
            File.Move(tmp, path, true);
        }
        // Telemetry must never interrupt indexing. The UI shows the last update time.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
