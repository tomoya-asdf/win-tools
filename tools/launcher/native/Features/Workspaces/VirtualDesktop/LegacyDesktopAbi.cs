using System.Runtime.InteropServices;

namespace WinTools;

// ABI declarations for legacy desktop manager layouts. Kept separate from the
// active profile selector: adding declarations does not enable older systems.
static class LegacyDesktopAbi
{
    [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVirtualDesktopLegacy
    {
        [PreserveSig] int IsViewVisible(nint view);
        [PreserveSig] int GetId(out Guid id);
        [PreserveSig] int GetName(out nint name);
    }

    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVirtualDesktopManagerInternalLegacy
    {
        [PreserveSig] int GetCount();
        [PreserveSig] int MoveViewToDesktop(nint view, IVirtualDesktopLegacy desktop);
        [PreserveSig] int CanViewMoveDesktops(nint view, [MarshalAs(UnmanagedType.Bool)] out bool canMove);
        [PreserveSig] int GetCurrentDesktop(out IVirtualDesktopLegacy desktop);
        [PreserveSig] int GetDesktops(out nint desktops);
        [PreserveSig] int GetAdjacentDesktop(IVirtualDesktopLegacy from, int direction, out IVirtualDesktopLegacy desktop);
        [PreserveSig] int SwitchDesktop(IVirtualDesktopLegacy desktop);
        [PreserveSig] int CreateDesktop(out IVirtualDesktopLegacy desktop);
        [PreserveSig] int MoveDesktop(IVirtualDesktopLegacy desktop, int index);
        [PreserveSig] int RemoveDesktop(IVirtualDesktopLegacy desktop, IVirtualDesktopLegacy fallback);
        [PreserveSig] int FindDesktop(in Guid id, out IVirtualDesktopLegacy desktop);
    }
}
