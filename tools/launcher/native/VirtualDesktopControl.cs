using System.Runtime.InteropServices;

namespace WinTools;

// Private Explorer COM ABI: Windows 11 24H2/25H2 only. Never guess a vtable on unknown builds.
// Interface layout reference: https://github.com/MScholtes/VirtualDesktop/blob/master/VirtualDesktop11-24H2.cs
static class VirtualDesktopControl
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
    internal static bool IsSupportedVersion(Version version) =>
        version.Major == 10 && version.Minor == 0 && version.Build is (26100 or 26200);
    internal static bool IsSupported => OperatingSystem.IsWindows() && IsSupportedVersion(Environment.OSVersion.Version);
    internal static string UnsupportedMessage =>
        "この Windows では作業ワークスペース機能を利用できません。\n" +
        "対応 OS: Windows 11 24H2 / 25H2 (ビルド 26100 / 26200)。\n" +
        $"現在の OS ビルド: {Environment.OSVersion.Version.Build}\n" +
        "その他の Win Tools 機能は引き続き利用できます。";
    static T Use<T>(Func<IManager,T> action)
    {
        if (!IsSupported) throw new NotSupportedException(UnsupportedMessage);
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
    internal static Guid Current() => Use(Current);
    internal static Guid[] List() => Use(List);
    static void Name(IManager manager, IDesktop desktop, string name)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out var value));
        try { manager.SetDesktopName(desktop, value); } finally { WindowsDeleteString(value); }
    }
    internal static void Switch(Guid id) => Use(m => WithDesktop(m,id,d => { m.SwitchDesktop(d); return true; }));
    internal static Guid Create(string name) => Use(m =>
    {
        var origin = Current(m); var desktop = m.CreateDesktop();
        try
        {
            Name(m,desktop,name); m.SwitchDesktop(desktop); return desktop.GetId();
        }
        catch
        {
            try { WithDesktop(m,origin,d => { m.RemoveDesktop(desktop,d); return true; }); } catch (COMException) { }
            throw;
        }
        finally { Release(desktop); }
    });
    internal static void Rename(Guid id,string name) => Use(m => WithDesktop(m,id,d => { Name(m,d,name); return true; }));
    internal static void Remove(Guid id, Guid preferredFallback) => Use(m =>
    {
        var ids = List(m);
        if (!ids.Contains(id)) return false;
        var fallback = ids.Contains(preferredFallback) && preferredFallback != id ? preferredFallback : ids.FirstOrDefault(x => x != id);
        if (fallback == Guid.Empty) throw new InvalidOperationException("最後の仮想デスクトップは削除できません。");
        return WithDesktop(m,id,d => WithDesktop(m,fallback,f => { m.RemoveDesktop(d,f); return true; }));
    });
}
