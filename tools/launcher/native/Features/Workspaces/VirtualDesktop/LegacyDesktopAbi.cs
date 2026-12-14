using System.Runtime.InteropServices;

namespace WinTools;

// ABI declarations for legacy desktop manager layouts. The compatibility
// profile selects these interfaces only for builds with a known layout.
static class LegacyDesktopAbi
{
    [ComImport, Guid("FF72FFDD-BE7E-43FC-9C03-AD81681E88E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVirtualDesktop
    {
        [PreserveSig] int IsViewVisible(nint view);
        Guid GetId();
    }

    [ComImport, Guid("F31574D6-B682-4CDC-BD56-1827860ABEC6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVirtualDesktopManagerInternal
    {
        int GetCount();
        void MoveViewToDesktop(nint view, IVirtualDesktop desktop);
        bool CanViewMoveDesktops(nint view);
        IVirtualDesktop GetCurrentDesktop();
        void GetDesktops(out IObjects desktops);
        [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop);
        void SwitchDesktop(IVirtualDesktop desktop);
        IVirtualDesktop CreateDesktop();
        void RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);
        IVirtualDesktop FindDesktop(ref Guid id);
    }

    [ComImport, Guid("0F3A72B0-4566-487E-9A33-4ED302F6D6CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVirtualDesktopManagerInternalWithNames
    {
        int GetCount();
        void MoveViewToDesktop(nint view, IVirtualDesktop desktop);
        bool CanViewMoveDesktops(nint view);
        IVirtualDesktop GetCurrentDesktop();
        void GetDesktops(out IObjects desktops);
        [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop);
        void SwitchDesktop(IVirtualDesktop desktop);
        IVirtualDesktop CreateDesktop();
        void RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);
        IVirtualDesktop FindDesktop(ref Guid id);
        void GetDesktopSwitchIncludeExcludeViews(IVirtualDesktop desktop, out IObjects include, out IObjects exclude);
        void SetDesktopName(IVirtualDesktop desktop, nint hstring);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IObjects
    {
        void GetCount(out int count);
        void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object value);
    }
}
