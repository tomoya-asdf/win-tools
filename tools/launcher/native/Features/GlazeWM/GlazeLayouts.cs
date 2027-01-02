using System.Text.Json;

namespace WinTools;

// Saved geometry belongs to the workspace and the physical monitor. Use the
// Win Tools registration ID when a registered desktop can be recreated.
sealed class GlazeLayouts
{
    internal sealed record SavedWindow(string Id, string Process, string Class, string Title,
        int X, int Y, int Width, int Height, string State, bool OnTop, bool Maximized);
    internal sealed record SavedLayout(string Scope, string Monitor, string Caption, string Direction,
        int Width, int Height, DateTimeOffset SavedAt, SavedWindow[] Windows, string? Style = null, GlazeTiling.Settings? Tile = null);
    readonly string path;
    Task pending = Task.CompletedTask;
    internal void Flush() => pending.GetAwaiter().GetResult();
    void Persist(Dictionary<string, SavedLayout> value) =>
        AtomicFile.Write(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    Dictionary<string, SavedLayout> saved;
    internal GlazeLayouts(string? store = null)
    {
        path = store ?? Path.Combine(Program.UserDir, "GlazeWM.Layouts.json");
        try
        {
            saved = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, SavedLayout>>(
                File.ReadAllText(path), Program.Json) ?? new() : new();
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); saved = new(); }
    }
    DateTime? bindingsStamp;
    Dictionary<Guid, Guid> registrations = [];
    string Scope(GlazeWorkspace workspace, IReadOnlyDictionary<string, GlazeProfile.Workspace> mapping)
    {
        if (!mapping.TryGetValue(workspace.Name, out var mapped)) return "glaze:" + workspace.Name;
        var registration = Registrations().GetValueOrDefault(mapped.Desktop);
        return registration == Guid.Empty ? "desktop:" + mapped.Desktop.ToString("D") : "workspace:" + registration.ToString("D");
    }
    internal IReadOnlyDictionary<Guid, Guid> Registrations()
    {
        // Layout, tray and bar labels look up the same registration many times
        // per snapshot. Only deserialize bindings after an atomic replacement.
        var stamp = WorkspaceStore.DesktopStamp;
        if (stamp != bindingsStamp)
        {
            registrations = WorkspaceStore.ReadDesktops().GroupBy(pair => pair.Value.Desktop)
                .ToDictionary(group => group.Key, group => group.First().Key);
            bindingsStamp = stamp;
        }
        return registrations;
    }
    static string Key(string scope, string monitor) => scope + "|" + monitor;
    internal string Key(GlazeWorkspace workspace, IReadOnlyDictionary<string, GlazeProfile.Workspace> mapping) =>
        Key(Scope(workspace, mapping), workspace.Monitor.MonitorKey);
    internal SavedLayout? Find(GlazeWorkspace workspace, IReadOnlyDictionary<string, GlazeProfile.Workspace> mapping) =>
        saved.GetValueOrDefault(Key(workspace, mapping));
    internal int Count => saved.Count;
    internal void Capture(IEnumerable<GlazeWorkspace> workspaces, IReadOnlyDictionary<string, GlazeProfile.Workspace> mapping,
        IReadOnlyDictionary<nint, Guid> nativeIds, bool automatic, string? style = null, GlazeTiling.Settings? tile = null)
    {
        bool changed = false;
        var next = new Dictionary<string, SavedLayout>(saved);
        foreach (var workspace in workspaces)
        {
            // A tile becomes temporarily floating while GlazeWM processes a drag.
            if (automatic && workspace.Windows.Any(w => w.ActiveDrag != null)) continue;
            var monitor = workspace.Monitor;
            if (monitor.Width <= 0 || monitor.Height <= 0) continue;
            var windows = workspace.Windows.Where(w => w.Width > 0 && w.Height > 0 && w.State != null &&
                (!mapping.TryGetValue(workspace.Name, out var mapped) ||
                    nativeIds.GetValueOrDefault((nint)w.Handle) == mapped.Desktop))
                .Select(w => new SavedWindow(w.Id, w.ProcessName, w.ClassName, w.Title, w.X - monitor.X,
                    w.Y - monitor.Y, w.Width, w.Height, w.State!.Type, w.State.ShownOnTop, w.State.Maximized)).ToList();
            if (windows.Count == 0 && style == null) continue;
            string scope = Scope(workspace, mapping);
            string key = Key(scope, monitor.MonitorKey);
            var old = next.GetValueOrDefault(key);
            // Closed/unmanaged windows can return after a desktop switch.
            if (automatic && old != null)
                windows.AddRange(old.Windows.Where(previous => !windows.Any(current => SameIdentity(previous, current))));
            string direction = workspace.Container.TilingDirection == "vertical" ? "vertical" : "horizontal";
            string? selected = style ?? old?.Style;
            var settings = tile ?? GlazeTiling.Measure(workspace.Container, selected, old?.Tile ?? new());
            if (old != null && old.Tile == settings && old.Style == selected && old.Direction == direction && old.Width == monitor.Width && old.Height == monitor.Height &&
                old.Windows.SequenceEqual(windows)) continue;
            next[key] = new(scope, monitor.MonitorKey, workspace.Container.DisplayName ?? workspace.Name,
                direction, monitor.Width, monitor.Height, DateTimeOffset.Now, windows.ToArray(), selected, settings);
            changed = true;
        }
        if (!changed) return;
        // Captures build new dictionaries. Serialize immutable snapshots in order.
        if (automatic || tile != null)
        {
            var before = pending;
            pending = Task.Run(async () =>
            {
                await before;
                try { Persist(next); }
                catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); }
            });
        }
        else { Flush(); Persist(next); }
        saved = next;
    }

    static bool SameIdentity(SavedWindow first, SavedWindow second) =>
        first.Process.Equals(second.Process, StringComparison.OrdinalIgnoreCase) &&
        first.Class == second.Class && first.Title == second.Title;

    internal static IReadOnlyList<(SavedWindow Saved, GlazeContainer Window)> Match(SavedLayout layout, GlazeContainer[] windows)
    {
        var pairs = new List<(SavedWindow, GlazeContainer)>();
        var remaining = windows.ToList();
        foreach (var previous in layout.Windows)
        {
            bool SameApp(GlazeContainer w) => w.ProcessName.Equals(previous.Process, StringComparison.OrdinalIgnoreCase) && w.ClassName == previous.Class;
            var live = remaining.FirstOrDefault(w => w.Id == previous.Id && SameApp(w));
            if (live == null)
            {
                var exact = remaining.Where(w => SameApp(w) && w.Title == previous.Title).ToArray();
                // Multiple identical windows do not have a durable identity.
                if (exact.Length == 1 && layout.Windows.Count(w => SameIdentity(previous, w)) == 1) live = exact[0];
                else if (exact.Length == 0)
                {
                    var app = remaining.Where(SameApp).ToArray();
                    if (app.Length == 1 && layout.Windows.Count(w => w.Process.Equals(previous.Process, StringComparison.OrdinalIgnoreCase) && w.Class == previous.Class) == 1)
                        live = app[0];
                }
            }
            if (live == null) continue;
            pairs.Add((previous, live)); remaining.Remove(live);
        }
        return pairs;
    }

    internal async Task<int> Restore(GlazeClient client, GlazeWorkspace workspace,
        IReadOnlyDictionary<string, GlazeProfile.Workspace> mapping, IReadOnlyDictionary<nint, Guid> nativeIds,
        HashSet<string>? newWindows = null, bool arrangeTiles = false)
    {
        var layout = Find(workspace, mapping);
        if (layout == null || layout.Width <= 0 || layout.Height <= 0) return 0;
        var candidates = workspace.Windows.Where(w => !mapping.TryGetValue(workspace.Name, out var mapped) ||
            nativeIds.GetValueOrDefault((nint)w.Handle) == mapped.Desktop).ToArray();
        var pairs = Match(layout, candidates).Where(pair => newWindows == null || newWindows.Contains(pair.Window.Id)).ToArray();
        if (pairs.Length == 0) return 0;
        // A named master layout owns both the split direction and tile sizes.
        // Restoring pixel sizes against GlazeWM's initial tree first resizes
        // unrelated siblings and can briefly collapse the master area.
        bool managed = arrangeTiles && GlazeTiling.Master(layout.Style);
        int changes = 0;
        if (!managed && workspace.Container.TilingDirection != layout.Direction)
        {
            changes++;
            await client.Command("set-tiling-direction " + (layout.Direction == "vertical" ? "vertical" : "horizontal"), workspace.Container.Id);
        }
        foreach (var (previous, window) in pairs)
            foreach (var command in RestoreCommands(layout, workspace.Monitor, previous, window, managed, automatic: newWindows != null))
            {
                await client.Command(command, window.Id);
                changes++;
            }
        // Explicit restore reports matched windows even when the layout already
        // matches. Automatic callers only need a new snapshot after a command.
        return newWindows == null ? pairs.Length : changes;
    }

    internal static IEnumerable<string> RestoreCommands(SavedLayout layout, GlazeContainer monitor,
        SavedWindow previous, GlazeContainer window, bool managed, bool automatic = false)
    {
        int x = monitor.X + (int)Math.Round(previous.X * (double)monitor.Width / layout.Width);
        int y = monitor.Y + (int)Math.Round(previous.Y * (double)monitor.Height / layout.Height);
        int width = Math.Max(100, (int)Math.Round(previous.Width * (double)monitor.Width / layout.Width));
        int height = Math.Max(80, (int)Math.Round(previous.Height * (double)monitor.Height / layout.Height));
        string size = $"--width {width}px --height {height}px";
        var state = window.State;
        switch (previous.State)
        {
            case "tiling":
                if (state?.Type != "tiling") yield return "set-tiling";
                // A saved window may have occupied the whole monitor. Replaying its
                // pixel width on launch would shrink every new sibling to the minimum.
                if (!automatic && !managed && (state?.Type != "tiling" || window.Width != width || window.Height != height))
                    yield return "size " + size;
                break;
            case "floating":
                if (state?.Type != "floating" || state.ShownOnTop != previous.OnTop || window.Bounds != new Rectangle(x, y, width, height))
                    yield return $"set-floating --centered=false --shown-on-top={previous.OnTop.ToString().ToLowerInvariant()} --x-pos {x} --y-pos {y} {size}";
                break;
            case "fullscreen":
                if (state?.Type != "fullscreen" || state.Maximized != previous.Maximized)
                    yield return $"set-fullscreen --maximized={previous.Maximized.ToString().ToLowerInvariant()}";
                break;
            case "minimized":
                if (state?.Type != "minimized") yield return "set-minimized";
                break;
        }
    }
}
