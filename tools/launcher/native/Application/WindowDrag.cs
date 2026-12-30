using System.Runtime.InteropServices;
using System.Text;

namespace WinTools;

// Runs on the hotkey thread. Never send synchronous messages to the target.
sealed class WindowDrag(bool move, bool resize, bool close) : IDisposable
{
    const int LeftDown = 0x201, RightDown = 0x204, MiddleDown = 0x207, MiddleUp = 0x208;
    const int ThickFrame = 0x40000, Child = 0x40000000;
    const uint SysCommand = 0x112, CancelMode = 0x1F, LeftUp = 0x202;
    int release;
    nint target;
    internal bool Enabled => move || resize || close;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern nint GetDesktopWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder name, int length);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    internal static Point Axes(Rectangle r, Point p)
    {
        int x = p.X - r.Left, y = p.Y - r.Top;
        bool middleX = x >= r.Width / 3 && x < r.Width - r.Width / 3;
        bool middleY = y >= r.Height / 3 && y < r.Height - r.Height / 3;
        return new(middleX && !middleY ? 0 : x < r.Width / 2 ? -1 : 1,
            middleY && !middleX ? 0 : y < r.Height / 2 ? -1 : 1);
    }

    // SC_MOVE | HTCAPTION and SC_SIZE | WMSZ_* start the window's own
    // interactive move/size loop. Windows handles constraints, DPI and snap.
    internal static int Command(Point axes) => (axes.X, axes.Y) switch
    {
        (0, 0) => 0xF012, (-1, 0) => 0xF001, (1, 0) => 0xF002,
        (0, -1) => 0xF003, (-1, -1) => 0xF004, (1, -1) => 0xF005,
        (0, 1) => 0xF006, (-1, 1) => 0xF007, (1, 1) => 0xF008,
        _ => throw new ArgumentOutOfRangeException(nameof(axes))
    };
    internal static int Packed(Point p) => (p.X & 0xffff) | (p.Y << 16);

    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    internal bool Accepts(int message, int flags) => (flags & 2) == 0 && message switch
    {
        LeftDown => move,
        RightDown => resize,
        MiddleDown or MiddleUp => close && (flags & 1) == 0,
        _ => true
    };

    internal bool Handle(int message, nint data, bool altOnly)
    {
        if (message != release && message is not (LeftDown or RightDown or MiddleDown)) return false;
        if (!Accepts(message, Marshal.ReadInt32(data, 12))) return false;
        var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        if (message == release)
        {
            release = 0;
            // SC_SIZE expects a left-button release even for a right drag.
            // Post only to this window, never synthesize desktop-wide input.
            if (target != 0) PostMessageW(target, LeftUp, 0, Packed(point));
            target = 0;
            return true;
        }
        if (release == message + 1) { Stop(); release = 0; }
        if (release != 0 || !altOnly) return false;
        var hwnd = GetAncestor(WindowFromPoint(point), 2);
        if (hwnd == 0 || hwnd == GetDesktopWindow() || hwnd == GetShellWindow() || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd) || IsIconic(hwnd)) return false;
        var name = new StringBuilder(128);
        if (GetClassName(hwnd, name, name.Capacity) == 0 ||
            name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768") return false;
        int style = GetWindowLongW(hwnd, -16);
        if (style == 0 || (style & Child) != 0 || (message == RightDown && (style & ThickFrame) == 0)) return false;
        if (message == MiddleDown)
        {
            if (!PostMessageW(hwnd, 0x10, 0, 0)) return false; // WM_CLOSE
            release = MiddleUp;
            return true;
        }
        if (IsZoomed(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
        var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!bounds.Contains(point)) return false;
        var axes = message == RightDown ? Axes(bounds, point) : Point.Empty;
        SetForegroundWindow(hwnd);
        if (!PostMessageW(hwnd, SysCommand, Command(axes), Packed(point))) return false;
        target = hwnd;
        release = message + 1;
        return true;
    }

    internal bool Stop()
    {
        if (target == 0) return false;
        PostMessageW(target, CancelMode, 0, 0);
        target = 0;
        return true;
    }
    public void Dispose() => Stop();
}
