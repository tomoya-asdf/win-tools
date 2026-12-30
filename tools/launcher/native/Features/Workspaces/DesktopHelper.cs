using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinTools;

// Private Explorer COM ABI, called only in the isolated desktop helper process.
// Interface layout reference: https://github.com/MScholtes/VirtualDesktop/blob/master/VirtualDesktop11-24H2.cs
static class DesktopHelper
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid iid);
    }
    [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktop
    {
        bool IsViewVisible(nint view);
        Guid GetId();
        [PreserveSig] int GetName(out nint name);
    }
    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjects
    {
        void GetCount(out int count);
        void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object value);
    }
    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager23
    {
        int GetCount();
        void MoveViewToDesktop(nint view, IDesktop desktop);
        bool CanViewMoveDesktops(nint view);
        IDesktop GetCurrentDesktop();
        void GetDesktops(out IObjects desktops);
        [PreserveSig] int GetAdjacentDesktop(IDesktop from, int direction, out IDesktop desktop);
        void SwitchDesktop(IDesktop desktop);
        IDesktop CreateDesktop();
        void MoveDesktop(IDesktop desktop, int index);
        void RemoveDesktop(IDesktop desktop, IDesktop fallback);
        IDesktop FindDesktop(ref Guid id);
        void GetDesktopSwitchIncludeExcludeViews(IDesktop desktop, out IObjects include, out IObjects exclude);
        void SetDesktopName(IDesktop desktop, nint hstring);
    }
    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager24
    {
        int GetCount();
        void MoveViewToDesktop(nint view, IDesktop desktop);
        bool CanViewMoveDesktops(nint view);
        IDesktop GetCurrentDesktop();
        void GetDesktops(out IObjects desktops);
        [PreserveSig] int GetAdjacentDesktop(IDesktop from, int direction, out IDesktop desktop);
        void SwitchDesktop(IDesktop desktop);
        void SwitchDesktopAndMoveForegroundView(IDesktop desktop);
        IDesktop CreateDesktop();
        void MoveDesktop(IDesktop desktop, int index);
        void RemoveDesktop(IDesktop desktop, IDesktop fallback);
        IDesktop FindDesktop(ref Guid id);
        void GetDesktopSwitchIncludeExcludeViews(IDesktop desktop, out IObjects include, out IObjects exclude);
        void SetDesktopName(IDesktop desktop, nint hstring);
    }
    // Optional Windows shell service. Only the isolated desktop host calls it.
    [ComImport, Guid("4CE81583-1E4C-4632-A621-07A53543148F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPinnedViews
    {
        bool IsAppIdPinned(nint app);
        void PinAppId(nint app);
        void UnpinAppId(nint app);
        bool IsViewPinned(nint view);
        void PinView(nint view);
        void UnpinView(nint view);
    }
    // GetViewForHwnd returns an interface pointer. We never invoke IApplicationView's vtable.
    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IViews
    {
        void GetViews(out IObjects views);
        void GetViewsByZOrder(out IObjects views);
        void GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out IObjects views);
        void GetViewForHwnd(nint window, out nint view);
    }
    sealed class Manager(object raw, DesktopCompatibility.Profile profile, IServiceProvider shell)
    {
        bool win10 => profile.Windows10Abi;
        bool old => profile.LegacySlots;
        IManager23 V23 => (IManager23)raw;
        IManager24 V24 => (IManager24)raw;
        LegacyDesktopAbi.IVirtualDesktopManagerInternal V10 => (LegacyDesktopAbi.IVirtualDesktopManagerInternal)raw;
        internal int GetCount() => win10 ? V10.GetCount() : old ? V23.GetCount() : V24.GetCount();
        internal void MoveViewToDesktop(nint view, object desktop)
        { if (win10) V10.MoveViewToDesktop(view, (LegacyDesktopAbi.IVirtualDesktop)desktop); else if (old) V23.MoveViewToDesktop(view, (IDesktop)desktop); else V24.MoveViewToDesktop(view, (IDesktop)desktop); }
        internal bool CanViewMoveDesktops(nint view) => win10 ? V10.CanViewMoveDesktops(view) : old ? V23.CanViewMoveDesktops(view) : V24.CanViewMoveDesktops(view);
        internal object GetCurrentDesktop() => win10 ? V10.GetCurrentDesktop() : old ? V23.GetCurrentDesktop() : V24.GetCurrentDesktop();
        internal Guid DesktopId(object desktop) => win10 ? ((LegacyDesktopAbi.IVirtualDesktop)desktop).GetId() : ((IDesktop)desktop).GetId();
        internal Guid DesktopInterfaceId => win10 ? typeof(LegacyDesktopAbi.IVirtualDesktop).GUID : typeof(IDesktop).GUID;
        internal void GetDesktops(out IObjects desktops)
        {
            if (win10) { V10.GetDesktops(out var values); desktops = (IObjects)values; }
            else if (old) V23.GetDesktops(out desktops); else V24.GetDesktops(out desktops);
        }
        internal void SwitchDesktop(object desktop) { if (win10) V10.SwitchDesktop((LegacyDesktopAbi.IVirtualDesktop)desktop); else if (old) V23.SwitchDesktop((IDesktop)desktop); else V24.SwitchDesktop((IDesktop)desktop); }
        internal object CreateDesktop() => win10 ? V10.CreateDesktop() : old ? V23.CreateDesktop() : V24.CreateDesktop();
        internal void MoveDesktop(object desktop, int index)
        { if (win10) throw new NotSupportedException("このWindows 10 ABIではデスクトップの並べ替えを利用できません。"); else if (old) V23.MoveDesktop((IDesktop)desktop, index); else V24.MoveDesktop((IDesktop)desktop, index); }
        internal void RemoveDesktop(object desktop, object fallback)
        { if (win10) V10.RemoveDesktop((LegacyDesktopAbi.IVirtualDesktop)desktop, (LegacyDesktopAbi.IVirtualDesktop)fallback); else if (old) V23.RemoveDesktop((IDesktop)desktop, (IDesktop)fallback); else V24.RemoveDesktop((IDesktop)desktop, (IDesktop)fallback); }
        internal object FindDesktop(ref Guid id) => win10 ? V10.FindDesktop(ref id) : old ? V23.FindDesktop(ref id) : V24.FindDesktop(ref id);
        internal string DesktopName(object desktop)
        {
            if (!win10) return ((IDesktop)desktop).GetName(out var name) < 0 || name == 0 ? "" : ReadHString(name);
            var id = DesktopId(desktop);
            string? value = Registry.GetValue($@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops\{{{id}}}", "Name", null) as string;
            if (!string.IsNullOrWhiteSpace(value)) return value;
            var ids = DesktopIds(); return $"Desktop {Array.IndexOf(ids, id) + 1}";
        }
        Guid[] DesktopIds()
        {
            GetDesktops(out var array);
            try { array.GetCount(out int count); var ids = new Guid[count]; var iid = DesktopInterfaceId; for (int i = 0; i < count; i++) { array.GetAt(i, ref iid, out var item); try { ids[i] = DesktopId(item); } finally { Release(item); } } return ids; }
            finally { Release(array); }
        }
        internal void SetDesktopName(object desktop, nint hstring)
        {
            if (win10)
            {
                if (!profile.SupportsDesktopNames) throw new NotSupportedException("このWindows 10ビルドではデスクトップ名の変更を利用できません。");
                var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
                var iid = typeof(LegacyDesktopAbi.IVirtualDesktopManagerInternalWithNames).GUID;
                object extended = shell.QueryService(ref service, ref iid);
                try { ((LegacyDesktopAbi.IVirtualDesktopManagerInternalWithNames)extended).SetDesktopName((LegacyDesktopAbi.IVirtualDesktop)desktop, hstring); }
                finally { Release(extended); }
            }
            else if (old) V23.SetDesktopName((IDesktop)desktop, hstring); else V24.SetDesktopName((IDesktop)desktop, hstring);
        }
        internal void MoveWindow(nint window, object desktop) => WithView(window, view =>
        {
            if (!CanViewMoveDesktops(view)) throw new InvalidOperationException("Window cannot be moved.");
            MoveViewToDesktop(view, desktop);
            return true;
        });
        internal bool TogglePin(WorkspaceDesktop.Window window) => WithView(window.Handle, view =>
        {
            var iid = typeof(IPinnedViews).GUID;
            var service = new Guid("B5A399E7-1C87-46B8-88E9-FC5747B171BD");
            var pins = (IPinnedViews)shell.QueryService(ref service, ref iid);
            try
            {
                bool pinned = pins.IsViewPinned(view);
                if (!WorkspaceDesktop.Same(window) || WorkspaceDesktop.Foreground != window.Handle)
                    throw new InvalidOperationException("対象の窓が変わりました。");
                if (pinned) pins.UnpinView(view); else pins.PinView(view);
                if (pins.IsViewPinned(view) == pinned) throw new InvalidOperationException("ピン留めの変更を確認できません。");
                return !pinned;
            }
            finally { Release(pins); }
        });
        bool WithView(nint window, Func<nint, bool> action)
        {
            var iid = typeof(IViews).GUID; var service = iid;
            var views = (IViews)shell.QueryService(ref service, ref iid);
            try
            {
                views.GetViewForHwnd(window, out var view);
                if (view == 0) throw new InvalidOperationException("Window has no application view.");
                try { return action(view); }
                finally { Marshal.Release(view); }
            }
            finally { Release(views); }
        }
    }
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int WindowsCreateString(string source, uint length, out nint value);
    [DllImport("combase.dll", ExactSpelling = true)] static extern int WindowsDeleteString(nint value);
    static void Release(object obj) => Marshal.ReleaseComObject(obj);
    static string ReadHString(nint value)
    {
        try { return Marshal.PtrToStringUni(WindowsGetStringRawBuffer(value, out var length), checked((int)length)) ?? ""; }
        finally { WindowsDeleteString(value); }
    }
    static T Use<T>(Func<Manager,T> action)
    {
        var profile = DesktopCompatibility.ForHelper;
        if (!profile.Readable) throw new NotSupportedException("Unsupported private desktop ABI.");
        var shell = (IServiceProvider)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"), true)!)!;
        try
        {
            var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
            var iid = profile.Windows10Abi ? typeof(LegacyDesktopAbi.IVirtualDesktopManagerInternal).GUID : typeof(IManager24).GUID;
            var raw = shell.QueryService(ref service, ref iid);
            try { return action(new Manager(raw, profile, shell)); } finally { Release(raw); }
        }
        finally { Release(shell); }
    }
    static T WithDesktop<T>(Manager manager, Guid id, Func<object,T> action)
    {
        // On unregistered builds avoid the late FindDesktop slot; enumerate via the
        // same early slots checked by the explicit trial instead.
        if (DesktopCompatibility.CanTryCurrent)
        {
            manager.GetDesktops(out var array);
            try
            {
                array.GetCount(out int count);
                if (count is < 1 or > 10000) throw new InvalidOperationException("Invalid desktop count.");
                var iid = manager.DesktopInterfaceId;
                for (int i = 0; i < count; i++)
                {
                    array.GetAt(i, ref iid, out var item);
                    try { if (manager.DesktopId(item) == id) return action(item); }
                    finally { Release(item); }
                }
                throw new InvalidOperationException("Desktop not found.");
            }
            finally { Release(array); }
        }
        var desktop = manager.FindDesktop(ref id);
        try { return action(desktop); } finally { Release(desktop); }
    }
    static Guid Current(Manager manager)
    {
        var current = manager.GetCurrentDesktop();
        try { return manager.DesktopId(current); } finally { Release(current); }
    }
    static Guid[] List(Manager manager)
    {
        manager.GetDesktops(out var array);
        try
        {
            array.GetCount(out int count);
            if (count is < 1 or > 10000) throw new InvalidOperationException("仮想デスクトップ数が不正です。");
            var ids = new Guid[count]; var iid = manager.DesktopInterfaceId;
            for (int i=0; i<count; i++)
            {
                array.GetAt(i, ref iid, out var item);
                try { ids[i] = manager.DesktopId(item); } finally { Release(item); }
            }
            return ids;
        }
        finally { Release(array); }
    }
    static Guid Current() => Use(Current);
    static Guid[] List() => Use(List);
    static void Name(Manager manager, object desktop, string name)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out var value));
        try { manager.SetDesktopName(desktop, value); } finally { WindowsDeleteString(value); }
    }
    static void Switch(Guid id) => Use(m => WithDesktop(m,id,d => { m.SwitchDesktop(d); return true; }));
    static Guid Create() => Use(m =>
    {
        var desktop = m.CreateDesktop();
        try { return m.DesktopId(desktop); } finally { Release(desktop); }
    });
    static void Reorder(Guid id, int index) => Use(m =>
    {
        var ids = List(m);
        if (index < 0 || index >= ids.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return WithDesktop(m, id, d => { m.MoveDesktop(d, index); return true; });
    });
    static void MoveWindow(Guid id, nint hwnd, uint pid, long started) => Use(m =>
    {
        if (!WorkspaceDesktop.IsMovableRoot(new(hwnd, pid, started, ""))) throw new InvalidOperationException("Window identity changed.");
        return WithDesktop(m, id, d => { m.MoveWindow(hwnd, d); return true; });
    });
    static void Rename(Guid id,string name) => Use(m => WithDesktop(m,id,d => { Name(m,d,name); return true; }));
    static void Remove(Guid id, Guid preferredFallback) => Use(m =>
    {
        var ids = List(m);
        if (!ids.Contains(id)) return false;
        var fallback = ids.Contains(preferredFallback) && preferredFallback != id ? preferredFallback : ids.FirstOrDefault(x => x != id);
        if (fallback == Guid.Empty) throw new InvalidOperationException("最後の仮想デスクトップは削除できません。");
        return WithDesktop(m,id,d => WithDesktop(m,fallback,f => { m.RemoveDesktop(d,f); return true; }));
    });
    // Read-only probe: do not create, rename, switch or delete a desktop.
    static bool Probe() => Use(m =>
    {
        int count = m.GetCount();
        var ids = List(m); var current = Current(m);
        if (count != ids.Length || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length || !ids.Contains(current))
            throw new InvalidOperationException("仮想デスクトップ一覧と現在のデスクトップが一致しません。");
        // Do not invoke FindDesktop on an unknown ABI during the initial read probe.
        if (!DesktopCompatibility.CanTryCurrent)
            foreach (var id in ids) WithDesktop(m, id, d =>
            {
                if (m.DesktopId(d) != id) throw new InvalidOperationException("仮想デスクトップ ID が一致しません。");
                return true;
            });
        return true;
    });
    [DllImport("combase.dll", ExactSpelling = true)] static extern nint WindowsGetStringRawBuffer(nint value, out uint length);
    static string ReadName(Guid id) => Use(m => WithDesktop(m, id, d =>
    {
        return m.DesktopName(d);
    }));
    static object ReorderResult(Guid id, int index) { Reorder(id, index); return true; }
    static object MoveResult(Guid id, nint hwnd, uint pid, long started) { MoveWindow(id, hwnd, pid, started); return true; }
    static object SwitchResult(Guid id) { Switch(id); return true; }
    static object RenameResult(Guid id, string name) { Rename(id, name); return true; }
    static object RemoveResult(Guid id, Guid fallback) { Remove(id, fallback); return true; }
    internal static int Run(string[] args)
    {
        // This entry point runs before any resident/UI initialization. Never show a dialog here.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
        return Execute(args, output);
    }

    // Single STA owner. The parent exclusively owns both inherited pipe ends.
    internal static int Serve()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        using var buffer = new StringWriter();
        while (input.ReadLine() is string line)
        {
            var args = System.Text.Json.JsonSerializer.Deserialize<string[]>(line);
            if (args == null) return 4;
            buffer.GetStringBuilder().Clear();
            int status = Execute(args, buffer);
            output.WriteLine(status + " " + buffer.ToString().TrimEnd());
        }
        return 0;
    }

    static int Execute(string[] args, TextWriter output)
    {
        try
        {
            if (args.Length > 0 && DesktopCompatibility.IsMutation(args[0]) && !DesktopCompatibility.ForHelper.Writable && !(DesktopCompatibility.AllowsExperimentalWrites(DesktopCompatibility.ForHelper) && Environment.GetEnvironmentVariable("WINTOOLS_DESKTOP_EXPERIMENTAL") == "1"))
                throw new NotSupportedException("Private mutation is not enabled for this build.");
            object result = args switch
            {
                ["probe"] => Probe(),
                ["list"] => List(),
                ["current"] => Current(),
                ["snapshot"] => Use(m => new DesktopSnapshot(Current(m), List(m))),
                ["create"] => Create(),
                ["name", var id] => ReadName(Guid.Parse(id)),
                ["reorder", var id, var index] => ReorderResult(Guid.Parse(id), int.Parse(index)),
                ["pin", var hwnd, var pid, var started] => Use(m => m.TogglePin(new((nint)long.Parse(hwnd), uint.Parse(pid), long.Parse(started), ""))),
                ["move", var id, var hwnd, var pid, var started] => MoveResult(Guid.Parse(id), (nint)long.Parse(hwnd), uint.Parse(pid), long.Parse(started)),
                ["rename", var id, var name] => RenameResult(Guid.Parse(id), name),
                ["switch", var id] => SwitchResult(Guid.Parse(id)),
                ["remove", var id, var fallback] => RemoveResult(Guid.Parse(id), Guid.Parse(fallback)),
                ["test-ping"] => true,
                ["test-error"] => throw new COMException("test error", unchecked((int)0x80004002)),
                ["test-timeout"] => TestTimeout(),
                ["test-exit"] => TestExit(),
                _ => throw new ArgumentException("未対応の仮想デスクトップ操作です。")
            };
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
            return 0;
        }
        catch (Exception e)
        {
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { e.HResult, Message = e.GetType().Name }));
            return 3;
        }
    }
    static bool TestTimeout() { Thread.Sleep(30000); return true; }
    static bool TestExit() { Environment.Exit(17); return false; }
}
