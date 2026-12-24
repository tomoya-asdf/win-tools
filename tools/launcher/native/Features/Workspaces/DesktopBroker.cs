using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Diagnostics;

namespace WinTools;

// Lives in the resident process. Only VirtualDesktopControl can enter the private COM worker.
static class DesktopBroker
{
    static readonly SemaphoreSlim commands = new(1, 1);
    static readonly object sync = new();
    static DesktopSnapshot? last;
    static Guid previous;
    static long revision;
    static TaskCompletionSource changed = NewSignal();
    static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Dictionary<nint, Guid> membership = new();
    static long membershipTime = -1, epoch;
    internal static void InvalidateWindows()
    {
        lock (sync) { epoch++; membershipTime = -1; membership.Clear(); }
    }
    // Share a burst of layout/sync reads only. Mutation authorization always uses
    // WorkspaceDesktop.Same/InDesktop against the actual window and process.
    internal static Dictionary<nint, Guid> WindowIds(IEnumerable<nint> windows)
    {
        var requested = windows.Distinct().ToArray();
        long observedEpoch;
        lock (sync)
        {
            observedEpoch = epoch;
            if (membershipTime >= 0 && Environment.TickCount64 - membershipTime < 25 &&
                requested.All(membership.ContainsKey))
                return requested.ToDictionary(h => h, h => membership[h]);
        }
        var started = Environment.TickCount64;
        var fresh = WorkspaceDesktop.DesktopIds(requested);
        lock (sync)
        {
            if (epoch == observedEpoch && started >= membershipTime)
            {
                membership = new(fresh);
                membershipTime = started;
            }
        }
        return fresh;
    }
    internal static void Observe(DesktopSnapshot snapshot)
    {
        lock (sync)
        {
            if (last?.Current == snapshot.Current && last.Desktops.SequenceEqual(snapshot.Desktops)) return;
            if (last != null && last.Current != snapshot.Current) previous = last.Current;
            if (!snapshot.Desktops.Contains(previous)) previous = Guid.Empty;
            InvalidateWindows();
            last = snapshot;
            revision++;
            changed.TrySetResult();
            changed = NewSignal();
        }
    }

    internal static async Task Listen(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new(DesktopClient.Name, PipeDirection.InOut, 16, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                if (DesktopClient.Local(pipe))
                {
                    var accepted = pipe;
                    pipe = null;
                    _ = Task.Run(() => Serve(accepted, token));
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Trace.WriteLine(ex.Message); await Task.Delay(500); }
            finally { pipe?.Dispose(); }
        }
    }

    static async Task Serve(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using (pipe)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            try
            {
                timeout.CancelAfter(3000);
                var bytes = new byte[8192];
                int n = 0;
                while (true)
                {
                    int count = await pipe.ReadAsync(bytes.AsMemory(n), timeout.Token);
                    if (count == 0) return;
                    n += count;
                    if (bytes[n-1] == 10) break;
                    if (n == bytes.Length) return;
                }
                var args = JsonSerializer.Deserialize<string[]>(bytes.AsSpan(0,n)) ?? [];
                timeout.CancelAfter(20000);
                if (args is ["subscribe"])
                {
                    timeout.CancelAfter(Timeout.Infinite);
                    Interlocked.Increment(ref subscribers);
                    try { await Subscribe(pipe, timeout.Token); }
                    finally { Interlocked.Decrement(ref subscribers); }
                    return;
                }
                await commands.WaitAsync(timeout.Token);
                object result;
                try { result = await Execute(args); }
                finally { commands.Release(); }
                await Send(pipe, result, timeout.Token);
            }
            catch (Exception ex)
            {
                try { await Send(pipe, new { error = ex.Message }, timeout.Token); }
                catch (Exception) { /* client left */ }
            }
        }
    }
    static async Task Send(Stream pipe, object value, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(2000);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)+"\n"), limit.Token);
    }

    static int subscribers;
    internal static async void RefreshSubscribers()
    {
        if (Volatile.Read(ref subscribers) == 0) return;
        try { await VirtualDesktopControl.SnapshotAsync(); }
        catch (Exception e) { Trace.WriteLine(e.Message); }
    }
    static async Task Subscribe(Stream pipe, CancellationToken token)
    {
        long seen = -1;
        var closed = pipe.ReadAsync(new byte[1].AsMemory(), token).AsTask();
        await VirtualDesktopControl.SnapshotAsync();
        while (!closed.IsCompleted && !token.IsCancellationRequested)
        {
            Task signal;
            object? message = null;
            lock (sync)
            {
                if (revision != seen) message = new { revision, snapshot = last, previous };
                seen = revision;
                signal = changed.Task;
            }
            if (message != null) await Send(pipe, message, token);
            var reconcile = Task.Delay(3000, token);
            if (await Task.WhenAny(closed, signal, reconcile) == reconcile && !token.IsCancellationRequested)
                await VirtualDesktopControl.SnapshotAsync();
        }
    }

    // Keep the public surface typed. Never forward raw worker commands or test verbs.
    static async Task<object> Workspace(string[] op)
    {
        if (!VirtualDesktopControl.Profile.Writable) throw new UnauthorizedAccessException();
        switch (op)
        {
            case ["probe"]: return await VirtualDesktopControl.EnsureAsync();
            case ["current"]: return await VirtualDesktopControl.CurrentAsync();
            case ["list"]: return await VirtualDesktopControl.ListAsync();
            case ["snapshot"]: return await VirtualDesktopControl.SnapshotAsync();
            case ["create"]: return await VirtualDesktopControl.CreateAsync();
            case ["name", var id]: return await VirtualDesktopControl.NameAsync(Guid.Parse(id));
            case ["switch", var desktop]: await VirtualDesktopControl.SwitchAsync(Guid.Parse(desktop)); break;
            case ["rename", var source, var name]: await VirtualDesktopControl.RenameAsync(Guid.Parse(source),name); break;
            case ["reorder", var item, var index]: await VirtualDesktopControl.ReorderAsync(Guid.Parse(item),int.Parse(index)); break;
            case ["remove", var removed, var fallback]: await VirtualDesktopControl.RemoveAsync(Guid.Parse(removed),Guid.Parse(fallback)); break;
            case ["move", var target, var hwnd, var pid, var started]:
                var w = new WorkspaceDesktop.Window((nint)long.Parse(hwnd),uint.Parse(pid),long.Parse(started),"");
                if (!await VirtualDesktopControl.EnsureAsync() || !VirtualDesktopControl.WritesAllowed ||
                    !WorkspaceDesktop.IsMovableRoot(w)) throw new UnauthorizedAccessException();
                await VirtualDesktopControl.MoveAsync(w, Guid.Parse(target)); break;
            default: throw new ArgumentException("Invalid workspace operation");
        }
        return true;
    }
    static async Task<object> Execute(string[] args)
    {
        if (args is ["workspace", .. var op]) return new { result = await Workspace(op) };
        if (args is ["capabilities"])
            return new { readable = await VirtualDesktopControl.EnsureAsync(), writable = VirtualDesktopControl.WritesAllowed,
                profile = VirtualDesktopControl.Profile.Name, reorder = VirtualDesktopControl.SupportsDesktopReorder,
                names = VirtualDesktopControl.SupportsDesktopNames };
        var state = await VirtualDesktopControl.SnapshotAsync();
        var ids = state.Desktops;
        Guid Target(string value)
        {
            if (Guid.TryParse(value, out var id) && ids.Contains(id)) return id;
            if (int.TryParse(value, out int index) && index > 0 && index <= ids.Length) return ids[index - 1];
            throw new ArgumentException("Desktop GUID or 1-based number required");
        }
        switch (args)
        {
            case ["snapshot"] or ["list"] or ["current"]:
                lock (sync) return new { snapshot = state, previous, revision };
            case ["windows"]:
                var handles = WorkspaceDesktop.Windows().Select(w => w.Handle);
                return new { windows = WindowIds(handles).ToDictionary(p => p.Key.ToInt64(), p => p.Value) };
            case ["switch", var target]:
                await VirtualDesktopControl.SwitchAsync(Target(target)); break;
            case ["next"] or ["previous"]:
                int offset = args[0] == "next" ? 1 : -1;
                int current = Array.IndexOf(ids, state.Current);
                if (current < 0) throw new IOException("Desktop changed");
                await VirtualDesktopControl.SwitchAsync(ids[(current + offset + ids.Length) % ids.Length]); break;
            case ["recent"]:
                Guid recent;
                lock (sync) recent = previous;
                await VirtualDesktopControl.SwitchAsync(Target(recent.ToString())); break;
            case ["create"]:
                var created = await VirtualDesktopControl.CreateAsync();
                return new { created, snapshot = await VirtualDesktopControl.SnapshotAsync() };
            case ["rename", var desktop, var name] when !string.IsNullOrWhiteSpace(name) && name.Length <= 256:
                await VirtualDesktopControl.RenameAsync(Target(desktop), name); break;
            case ["remove", var remove, var fallback] when Target(remove) != Target(fallback):
                await VirtualDesktopControl.RemoveAsync(Target(remove), Target(fallback)); break;
            case ["reorder", var source, var position]:
                await VirtualDesktopControl.ReorderAsync(Target(source), Array.IndexOf(ids,Target(position))); break;
            case ["move" or "move-follow", var handle, var destination]:
                var window = WorkspaceDesktop.Identity((nint)long.Parse(handle)) ?? throw new IOException("Window unavailable");
                var to = Target(destination);
                if (!VirtualDesktopControl.WritesAllowed) throw new UnauthorizedAccessException();
                await VirtualDesktopControl.MoveAsync(window, to);
                if (args[0] == "move-follow") await VirtualDesktopControl.SwitchAsync(to);
                break;
            default: throw new ArgumentException("Unsupported desktop request");
        }
        return new { snapshot = await VirtualDesktopControl.SnapshotAsync() };
    }
}
