namespace WinTools;

// A binding alone is not proof of a running desktop; never infer from the name.
static class WorkspaceRunState
{
    internal enum State { Stopped, Running, Unknown }
    internal static State Get(Guid id, IReadOnlyDictionary<Guid, WorkspaceStore.DesktopBinding> bindings, IReadOnlySet<Guid>? desktops)
    {
        if (!bindings.TryGetValue(id, out var binding)) return State.Stopped;
        if (binding.Desktop == Guid.Empty || desktops == null || bindings.Count(p => p.Value.Desktop == binding.Desktop) != 1) return State.Unknown;
        return desktops.Contains(binding.Desktop) ? State.Running : State.Stopped;
    }
}
