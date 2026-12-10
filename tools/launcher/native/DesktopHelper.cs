using System.Runtime.InteropServices;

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
        void Reserved();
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
    interface IManager
    {
        int GetCount();
        void ReservedMove();
        void ReservedCanMove();
        IDesktop GetCurrentDesktop();
        void GetDesktops(out IObjects desktops);
        void ReservedAdjacent();
        void SwitchDesktop(IDesktop desktop);
        void ReservedSwitchAndMove();
        IDesktop CreateDesktop();
        void ReservedMoveDesktop();
        void RemoveDesktop(IDesktop desktop, IDesktop fallback);
        IDesktop FindDesktop(ref Guid id);
        void ReservedIncludeExclude();
        void SetDesktopName(IDesktop desktop, nint hstring);
    }
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int WindowsCreateString(string source, uint length, out nint value);
    [DllImport("combase.dll", ExactSpelling = true)] static extern int WindowsDeleteString(nint value);
    static void Release(object obj) => Marshal.ReleaseComObject(obj);
    static T Use<T>(Func<IManager,T> action)
    {
        if (!VirtualDesktopControl.MeetsMinimumRequirements) throw new NotSupportedException("Windows build 26100 以上が必要です。");
        var shell = (IServiceProvider)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"), true)!)!;
        try
        {
            var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
            var iid = typeof(IManager).GUID;
            var manager = (IManager)shell.QueryService(ref service, ref iid);
            try { return action(manager); } finally { Release(manager); }
        }
        finally { Release(shell); }
    }
    static T WithDesktop<T>(IManager manager, Guid id, Func<IDesktop,T> action)
    {
        var desktop = manager.FindDesktop(ref id);
        try { return action(desktop); } finally { Release(desktop); }
    }
    static Guid Current(IManager manager)
    {
        var current = manager.GetCurrentDesktop();
        try { return current.GetId(); } finally { Release(current); }
    }
    static Guid[] List(IManager manager)
    {
        manager.GetDesktops(out var array);
        try
        {
            array.GetCount(out int count);
            if (count is < 1 or > 10000) throw new InvalidOperationException("仮想デスクトップ数が不正です。");
            var ids = new Guid[count]; var iid = typeof(IDesktop).GUID;
            for (int i=0; i<count; i++)
            {
                array.GetAt(i, ref iid, out var item);
                try { ids[i] = ((IDesktop)item).GetId(); } finally { Release(item); }
            }
            return ids;
        }
        finally { Release(array); }
    }
    static Guid Current() => Use(Current);
    static Guid[] List() => Use(List);
    static void Name(IManager manager, IDesktop desktop, string name)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out var value));
        try { manager.SetDesktopName(desktop, value); } finally { WindowsDeleteString(value); }
    }
    static void Switch(Guid id) => Use(m => WithDesktop(m,id,d => { m.SwitchDesktop(d); return true; }));
    static Guid Create(string name) => Use(m =>
    {
        var origin = Current(m); var desktop = m.CreateDesktop();
        try
        {
            Name(m,desktop,name); m.SwitchDesktop(desktop); return desktop.GetId();
        }
        catch
        {
            try { WithDesktop(m,origin,d => { m.RemoveDesktop(desktop,d); return true; }); } catch (Exception) { }
            throw;
        }
        finally { Release(desktop); }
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
        foreach (var id in ids) WithDesktop(m, id, d =>
        {
            if (d.GetId() != id) throw new InvalidOperationException("仮想デスクトップ ID が一致しません。");
            Marshal.ThrowExceptionForHR(d.GetName(out var name));
            // An unnamed desktop may return a null HSTRING; that is valid.
            if (name != 0) WindowsDeleteString(name);
            return true;
        });
        return true;
    });
    static object SwitchResult(Guid id) { Switch(id); return true; }
    static object RenameResult(Guid id, string name) { Rename(id, name); return true; }
    static object RemoveResult(Guid id, Guid fallback) { Remove(id, fallback); return true; }
    internal static int Run(string[] args)
    {
        // This entry point runs before any resident/UI initialization. Never show a dialog here.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
        try
        {
            object result = args switch
            {
                ["probe"] => Probe(),
                ["list"] => List(),
                ["current"] => Current(),
                ["create", var name] => Create(name),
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
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { e.HResult, e.Message }));
            return 3;
        }
    }
    static bool TestTimeout() { Thread.Sleep(30000); return true; }
    static bool TestExit() { Environment.Exit(17); return false; }
}
