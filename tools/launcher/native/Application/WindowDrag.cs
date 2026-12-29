using System.Runtime.InteropServices;
using System.Text;

namespace WinTools;

// Runs on the hotkey thread. Never send synchronous messages to the target.
sealed class WindowDrag(bool move, bool resize, bool close) : IDisposable
{
    const int MouseMove = 0x200, LeftDown = 0x201, RightDown = 0x204, MiddleDown = 0x207, MiddleUp = 0x208;
    const uint NoSize = 1, NoZOrder = 4, NoActivate = 0x10, AsyncWindowPos = 0x4000;
    const int ThickFrame = 0x40000, Child = 0x40000000;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 10 };
    int release;
    nint target, cursor, previous;
    Point start, latest, axes;
    Rectangle original;
    bool pending, moved;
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
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern nint LoadCursorW(nint instance, nint id);
    [DllImport("user32.dll")] static extern nint GetCursor();
    [DllImport("user32.dll")] static extern nint SetCursor(nint value);

    internal static Point Axes(Rectangle r, Point p)
    {
        int x = p.X - r.Left, y = p.Y - r.Top;
        bool middleX = x >= r.Width / 3 && x < r.Width - r.Width / 3;
        bool middleY = y >= r.Height / 3 && y < r.Height - r.Height / 3;
        return new(middleX && !middleY ? 0 : x < r.Width / 2 ? -1 : 1,
            middleY && !middleX ? 0 : y < r.Height / 2 ? -1 : 1);
    }

    internal static Rectangle Bounds(Rectangle r, Point axes, int dx, int dy)
    {
        if (axes.IsEmpty) { r.Offset(dx, dy); return r; }
        int width = Math.Max(Math.Min(100, r.Width), r.Width + axes.X * dx);
        int height = Math.Max(Math.Min(80, r.Height), r.Height + axes.Y * dy);
        return new(axes.X < 0 ? r.Right - width : r.Left, axes.Y < 0 ? r.Bottom - height : r.Top, width, height);
    }

    static bool Available(nint hwnd) => IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) && !IsIconic(hwnd) && !IsZoomed(hwnd);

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
        if (message != release && message is not (LeftDown or RightDown or MiddleDown) && !(message == MouseMove && target != 0)) return false;
        // Accept forwarded input (Mouse Without Borders), except lower integrity injection.
        if (!Accepts(message, Marshal.ReadInt32(data, 12))) return false;
        var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        if (message == release)
        {
            if (target != 0 && Available(target)) Apply(point);
            Stop();
            release = 0;
            return true;
        }
        if (message == MouseMove)
        {
            latest = point;
            pending = true;
            return false;
        }
        // Recover from a lost button-up on an input desktop switch.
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
        if (IsZoomed(hwnd)) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        original = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!original.Contains(point)) return false;
        start = point;
        axes = message == LeftDown ? Point.Empty : Axes(original, point);
        target = hwnd;
        release = message + 1;
        moved = pending = false;
        cursor = LoadCursorW(0, axes.IsEmpty ? 32646 : axes.X == 0 ? 32645 : axes.Y == 0 ? 32644 :
            axes.X == axes.Y ? 32642 : 32643);
        if (cursor != 0) previous = SetCursor(cursor);
        timer.Tick += Tick;
        timer.Start();
        return true;
    }

    void Tick(object? sender, EventArgs e)
    {
        if (!Available(target)) { Stop(); return; }
        if (cursor != 0 && GetCursor() != cursor) SetCursor(cursor);
        if (pending) { pending = false; Apply(latest); }
    }

    void Apply(Point point)
    {
        int dx = point.X - start.X, dy = point.Y - start.Y;
        if (!moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        moved = true;
        var b = Bounds(original, axes, dx, dy);
        if (!SetWindowPos(target, 0, b.X, b.Y, b.Width, b.Height,
            NoZOrder | NoActivate | AsyncWindowPos | (axes.IsEmpty ? NoSize : 0))) Stop();
    }

    // Still consume the paired release after Esc.
    internal bool Stop()
    {
        if (target == 0) return false;
        target = 0;
        timer.Stop();
        timer.Tick -= Tick;
        if (cursor != 0 && GetCursor() == cursor) SetCursor(previous);
        return true;
    }

    public void Dispose() { Stop(); timer.Dispose(); }
}
