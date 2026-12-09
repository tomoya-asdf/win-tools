using System.Runtime.InteropServices;

namespace WinTools;

static class ExplorerMenu
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr id, uint mask, out uint attributes);

    [DllImport("shell32.dll")]
    static extern int SHBindToParent(IntPtr id, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder folder, out IntPtr child);

    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")]
    static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        [PreserveSig] int GetUIObjectOf(IntPtr window, uint count, ref IntPtr children, in Guid iid,
            IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out IContextMenu context);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint position, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Command info);
        void GetCommandString();
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        void QueryContextMenu();
        void InvokeCommand();
        void GetCommandString();
        [PreserveSig] int HandleMenuMsg(int message, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        void QueryContextMenu();
        void InvokeCommand();
        void GetCommandString();
        void HandleMenuMsg();
        [PreserveSig] int HandleMenuMsg2(int message, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Command
    {
        internal int Size;
        internal uint Mask;
        internal IntPtr Window, Verb, Parameters, Directory;
        internal int Show;
        internal uint HotKey;
        internal IntPtr Icon;
    }

    // Menu extensions can draw their own entries and populate submenus on demand.
    sealed class MenuWindow(IntPtr window, IContextMenu context) : NativeWindow, IDisposable
    {
        internal void Attach() => AssignHandle(window);
        protected override void WndProc(ref Message m)
        {
            if (m.Msg is 0x0117 or 0x002B or 0x002C or 0x0120)
            {
                if (context is IContextMenu3 third && third.HandleMenuMsg2(m.Msg, m.WParam, m.LParam, out var result) == 0)
                {
                    m.Result = result;
                    return;
                }
                if (m.Msg != 0x0120 && context is IContextMenu2 second && second.HandleMenuMsg(m.Msg, m.WParam, m.LParam) == 0)
                {
                    m.Result = new IntPtr(1);
                    return;
                }
            }
            base.WndProc(ref m);
        }
        public void Dispose() => ReleaseHandle();
    }

    internal static void Show(Control owner, string path, Point point)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out var id, 0, out _));
        try
        {
            Marshal.ThrowExceptionForHR(SHBindToParent(id, typeof(IShellFolder).GUID, out var folder, out var child));
            try
            {
                var window = owner.Handle;
                Marshal.ThrowExceptionForHR(folder.GetUIObjectOf(window, 1, ref child, typeof(IContextMenu).GUID, IntPtr.Zero, out var context));
                try
                {
                    var menu = CreatePopupMenu();
                    if (menu == IntPtr.Zero) throw new InvalidOperationException("右クリックメニューを作成できません。");
                    try
                    {
                        const uint first = 1;
                        uint flags = (Control.ModifierKeys & Keys.Shift) != 0 ? 0x100u : 0u;
                        Marshal.ThrowExceptionForHR(context.QueryContextMenu(menu, 0, first, 0x7fff, flags));
                        uint choice;
                        using (var messages = new MenuWindow(window, context))
                        {
                            messages.Attach();
                            choice = TrackPopupMenuEx(menu, 0x0102, point.X, point.Y, window, IntPtr.Zero);
                        }
                        if (choice != 0)
                        {
                            var command = new Command { Size = Marshal.SizeOf<Command>(), Window = window, Verb = new IntPtr(choice - first), Show = 1 };
                            Marshal.ThrowExceptionForHR(context.InvokeCommand(ref command));
                        }
                    }
                    finally { DestroyMenu(menu); }
                }
                finally { Marshal.ReleaseComObject(context); }
            }
            finally { Marshal.ReleaseComObject(folder); }
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }
}
