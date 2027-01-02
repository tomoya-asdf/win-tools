using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinTools;

static class WorkspaceDesktop
{
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window, [MarshalAs(UnmanagedType.Bool)] out bool current);
        [PreserveSig] int GetWindowDesktopId(nint window, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(nint window, in Guid desktop);
    }
    static T WithManager<T>(Func<IDesktopManager, T> action)
    {
        var type = Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"), throwOnError: true)!;
        var manager = (IDesktopManager)Activator.CreateInstance(type)!;
        try { return action(manager); }
        finally { Marshal.ReleaseComObject(manager); }
    }
    static readonly Guid PinnedWindow = new("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC");
    static readonly Guid PinnedApp = new("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC");
    internal static bool IsPinned(Guid id) => id == PinnedWindow || id == PinnedApp;
    internal static Guid Id(nint window) => WithManager(m =>
    {
        Marshal.ThrowExceptionForHR(m.GetWindowDesktopId(window, out var desktop));
        if (desktop == Guid.Empty || IsPinned(desktop))
            throw new InvalidOperationException("仮想デスクトップへの単一所属が未確認です（固定ウィンドウを含む）。");
        return desktop;
    });
    internal static bool TryId(nint window, out Guid id)
    {
        try { id = Id(window); return true; }
        catch (Exception e) when (e is COMException or InvalidOperationException or InvalidCastException) { id = Guid.Empty; return false; }
    }
    internal static Dictionary<nint, Guid> DesktopIds(IEnumerable<nint> windows) => WithManager(manager =>
    {
        var result = new Dictionary<nint, Guid>();
        foreach (var window in windows)
            if (manager.GetWindowDesktopId(window, out var desktop) >= 0 && desktop != Guid.Empty)
                result[window] = desktop;
        return result;
    });
    internal static bool IsCurrent(nint window)
    {
        try { return WithManager(m => m.IsWindowOnCurrentVirtualDesktop(window, out var current) == 0 && current); }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }
    internal static void MoveOwnWindow(nint window, Guid desktop) => WithManager(m =>
    { Marshal.ThrowExceptionForHR(m.MoveWindowToDesktop(window, in desktop)); return true; });
    internal static Guid Current() => WithManager(manager =>
    {
        // A pinned foreground window (including the bar) cannot identify a
        // single desktop. Stop at the first usable root, without collecting
        // titles, process start times or creating a COM manager per candidate.
        Guid current = Guid.Empty;
        bool Find(nint handle)
        {
            if (manager.IsWindowOnCurrentVirtualDesktop(handle, out bool active) != 0 || !active ||
                manager.GetWindowDesktopId(handle, out var id) < 0 || id == Guid.Empty || IsPinned(id)) return false;
            current = id;
            return true;
        }
        var foreground = GetForegroundWindow();
        if (foreground != 0 && Find(foreground)) return current;
        EnumWindows((handle, _) =>
        {
            if (handle == foreground || !IsWindowVisible(handle) || GetWindow(handle, 4) != 0 ||
                (GetWindowLongW(handle, -20) & 0x80) != 0) return true;
            try { return !Find(handle); }
            catch (COMException) { return true; }
        }, 0);
        return current != Guid.Empty ? current :
            throw new InvalidOperationException("現在のデスクトップ ID を確認できません。時間をおいて開き直してください。");
    });

    internal sealed record Window(nint Handle, uint Pid, long Started, string Title)
    {
        public string Caption => $"{Title} (PID {Pid})";
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct WindowPlacement
    {
        public int Length, Flags, Show;
        public NativePoint Min, Max;
        public Rect Normal;
    }
    delegate bool EnumProc(nint window, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    internal static nint Foreground => GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);
    internal static bool IsVisibleRoot(Window window) => Same(window) && IsWindowVisible(window.Handle) && GetAncestor(window.Handle, 3) == window.Handle;
    internal static bool IsMovableRoot(Window window) => IsVisibleRoot(window) && TryId(window.Handle, out _);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, StringBuilder text, int length);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(nint window, in WindowPlacement placement);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(nint window, uint message, nint wparam, nint lparam);

    static long Started(uint pid)
    {
        try { using var process = Process.GetProcessById((int)pid); return process.StartTime.ToUniversalTime().Ticks; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }
    internal static string? Executable(Window w)
    {
        try { using var process = Process.GetProcessById((int)w.Pid); return process.MainModule?.FileName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
    internal static bool IsProcess(uint pid,long started) => started != 0 && Started(pid)==started;
    internal static Window? Identity(nint handle)
    {
        if (GetWindowThreadProcessId(handle, out var pid) == 0 || pid == 0) return null;
        long started = Started(pid);
        return started == 0 ? null : new Window(handle, pid, started, "");
    }
    internal static bool Same(Window w) => GetWindowThreadProcessId(w.Handle, out var pid) != 0 && pid == w.Pid && w.Started != 0 && Started(pid) == w.Started;
    internal static bool InDesktop(Window w, Guid desktop)
    {
        return Same(w) && TryId(w.Handle, out var id) && id == desktop;
    }
    internal static List<Window> Windows(Guid? desktop = null)
    {
        var windows = new List<Window>();
        IDesktopManager? manager = null;
        bool Visit(nint handle, nint _)
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, 4) != 0 || (GetWindowLongW(handle, -20) & 0x80) != 0 ||
                (DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(int)) == 0 && (cloaked & ~2) != 0)) return true;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == (uint)Environment.ProcessId || pid == 0) return true;
            if (desktop.HasValue && (manager!.GetWindowDesktopId(handle, out var id) < 0 || id != desktop.Value)) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(handle, title, title.Capacity) == 0) return true;
            var started = Started(pid);
            if (started != 0) windows.Add(new(handle, pid, started, title.ToString()));
            return true;
        }
        if (desktop.HasValue) WithManager(m => { manager = m; return EnumWindows(Visit, 0); });
        else EnumWindows(Visit, 0);
        return windows;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint window,StringBuilder name,int length);
    internal static bool IsFileExplorer(Window window)
    {
        var name=new StringBuilder(128);
        return Same(window)&&GetClassName(window.Handle,name,name.Capacity)>0&&(name.ToString() is "CabinetWClass" or "ExploreWClass")&&
            StringComparer.OrdinalIgnoreCase.Equals(Executable(window),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
    }
    // Explorer may reuse its process and HWND; only an unambiguous current folder is a candidate.
    internal static Dictionary<nint,string> ExplorerFolders()
    {
        var result = new Dictionary<nint,string>();
        var ambiguous = new HashSet<nint>();
        var seen = new HashSet<nint>();
        object? shell = null, collection = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!);
            collection = ((dynamic)shell!).Windows();
            int count = ((dynamic)collection!).Count;
            for(int i=0;i<count;i++)
            {
                object? window = null;
                try
                {
                    window = ((dynamic)collection).Item(i);
                    if(window==null) continue;
                    dynamic w = window;
                    nint hwnd = (nint)Convert.ToInt64(w.HWND);
                    if(hwnd==0)continue;
                    // Count every enumerated tab, including virtual locations without a file URL.
                    if(!seen.Add(hwnd)) { ambiguous.Add(hwnd); continue; }
                    string url = w.LocationURL;
                    if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || !uri.IsFile) continue;
                    result[hwnd] = uri.LocalPath;
                }
                catch(Exception e) when(e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { if(window!=null && Marshal.IsComObject(window)) Marshal.ReleaseComObject(window); }
            }
        }
        catch(Exception e) when(e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        finally
        {
            if(collection!=null && Marshal.IsComObject(collection)) Marshal.ReleaseComObject(collection);
            if(shell!=null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
        foreach(var hwnd in ambiguous) result.Remove(hwnd);
        return result;
    }
    internal static WorkspaceStore.Placement Capture(Window w, Guid desktop)
    {
        if (!InDesktop(w, desktop)) throw new InvalidOperationException("選択したウィンドウが見つかりません。");
        var native = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(w.Handle, ref native)) throw new InvalidOperationException("ウィンドウ配置を取得できません。");
        // MonitorFromWindow (used by Screen.FromHandle) uses the pre-minimized rectangle.
        var screen = Screen.FromHandle(w.Handle);
        // WINDOWPLACEMENT uses workspace coordinates for non-tool windows.
        return new(screen.DeviceName, native.Normal.Left - screen.Bounds.Left, native.Normal.Top - screen.Bounds.Top,
            native.Normal.Right - native.Normal.Left, native.Normal.Bottom - native.Normal.Top,
            native.Show == 3 || (native.Show == 2 && (native.Flags & 2) != 0), Minimized: native.Show is 2 or 6 or 7);
    }
    internal static void Restore(Window w, Guid desktop, WorkspaceStore.Placement saved)
    {
        if (!InDesktop(w, desktop)) throw new InvalidOperationException("配置を復元するウィンドウが見つかりません。");
        var screen = Screen.AllScreens.FirstOrDefault(x => x.DeviceName == saved.Monitor) ?? Screen.FromHandle(w.Handle);
        var bounds=RestoreBounds(saved,screen.Bounds,screen.WorkingArea);
        int x=bounds.X,y=bounds.Y,width=bounds.Width,height=bounds.Height;
        var native = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(w.Handle, ref native)) throw new InvalidOperationException("現在の配置を取得できません。");
        native.Normal = new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
        native.Flags = 4 | (saved.Minimized && saved.Maximized ? 2 : 0); // WPF_ASYNCWINDOWPLACEMENT: don't block on another UI thread.
        native.Show = saved.Minimized ? 2 : saved.Maximized ? 3 : 1;
        if (!SetWindowPlacement(w.Handle, in native)) throw new InvalidOperationException("ウィンドウ配置を復元できません。");
    }
    // WINDOWPLACEMENT uses workspace coordinates; offsets are relative to monitor bounds,
    // not screen-coordinate WorkingArea.Left/Top. Keep legacy saved placements compatible.
    internal static Rectangle RestoreBounds(WorkspaceStore.Placement saved,Rectangle monitor,Rectangle work)
    {
        int width=Math.Clamp(saved.Width,1,work.Width),height=Math.Clamp(saved.Height,1,work.Height);
        return new Rectangle(monitor.Left+Math.Clamp(saved.X,0,work.Width-width),monitor.Top+Math.Clamp(saved.Y,0,work.Height-height),width,height);
    }
    internal static bool RequestClose(Window w, Guid desktop) => InDesktop(w, desktop) && PostMessage(w.Handle, 0x0010, 0, 0);

    [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] struct InputData { [FieldOffset(0)] public Keyboard Key; [FieldOffset(0)] public Mouse Mouse; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] input, int size);
    internal static void OpenTaskView()
    {
        static Input Key(ushort key, uint flags = 0) => new() { Type = 1, Data = new() { Key = new() { Key = key, Flags = flags } } };
        var size = Marshal.SizeOf<Input>();
        if (SendInput(4, [Key(0x5B, 1), Key(9), Key(9, 2), Key(0x5B, 3)], size) == 4) return;
        SendInput(2, [Key(9, 2), Key(0x5B, 3)], size);
        throw new InvalidOperationException("タスクビューを開けませんでした。Win+Tab を押してください。");
    }
}
