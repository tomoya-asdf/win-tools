using System.Runtime.InteropServices;
using System.Text;

namespace WinTools;

// Runs on the hotkey thread. Never send synchronous messages to the target.
sealed class WindowDrag(bool move, bool resize, bool close) : IDisposable
{
    const int MouseMove = 0x200, LeftDown = 0x201, RightDown = 0x204, MiddleDown = 0x207, MiddleUp = 0x208;
    const uint NoSize = 1, NoZOrder = 4, NoActivate = 0x10, AsyncWindowPos = 0x4000;
    const int ThickFrame = 0x40000, Child = 0x40000000;
    const uint MoveSizeStart = 0x000A, MoveSizeEnd = 0x000B;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 10 };
    readonly DragCursor pointer = new();
    int release;
    nint target;
    Point start, latest, axes;
    Rectangle original, requested;
    long finishDeadline;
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
    [DllImport("user32.dll")] static extern void NotifyWinEvent(uint type, nint hwnd, int objectId, int childId);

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
        if (message != release && message is not (LeftDown or RightDown or MiddleDown) &&
            !(message == MouseMove && target != 0 && release != 0)) return false;
        // Accept forwarded input (Mouse Without Borders), except lower integrity injection.
        if (!Accepts(message, Marshal.ReadInt32(data, 12))) return false;
        var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        if (message == release)
        {
            release = 0;
            pointer.Hide();
            if (target != 0 && Available(target)) Apply(point);
            // SWP_ASYNCWINDOWPOS posts to the owning thread. Let the last frame
            // reach that window before the WM reads its final dimensions.
            if (target != 0 && moved) finishDeadline = Environment.TickCount64 + 100;
            else Stop();
            return true;
        }
        if (message == MouseMove)
        {
            if (point != latest) { latest = point; pending = true; }
            return false;
        }
        // Recover from a lost button-up on an input desktop switch.
        if (finishDeadline != 0 || release == message + 1) { Stop(); release = 0; }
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
        return Begin(hwnd, point, message == RightDown);
    }

    internal bool Begin(nint hwnd, Point point, bool resizing)
    {
        if (target != 0 || IsZoomed(hwnd)) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        original = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!original.Contains(point)) return false;
        start = latest = point;
        axes = resizing ? Axes(original, point) : Point.Empty;
        target = hwnd;
        release = (resizing ? RightDown : LeftDown) + 1;
        moved = pending = false;
        timer.Tick += Tick;
        timer.Start();
        return true;
    }

    void Tick(object? sender, EventArgs e)
    {
        if (!Available(target)) { Stop(); return; }
        if (finishDeadline != 0)
        {
            if (Environment.TickCount64 >= finishDeadline || !GetWindowRect(target, out var r) ||
                Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) == requested) Stop();
            return;
        }
        pointer.Show(latest, axes);
        if (pending) { pending = false; Apply(latest); }
    }

    void Apply(Point point)
    {
        int dx = point.X - start.X, dy = point.Y - start.Y;
        if (!moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        var b = Bounds(original, axes, dx, dy);
        if (b == (moved ? requested : original)) return;
        if (!moved)
        {
            // SetWindowPos alone doesn't enter the system move/size loop.
            // Announce the same gesture boundaries as a title bar or frame drag.
            moved = true;
            NotifyWinEvent(MoveSizeStart, target, 0, 0);
        }
        requested = b;
        if (!SetWindowPos(target, 0, b.X, b.Y, b.Width, b.Height,
            NoZOrder | NoActivate | AsyncWindowPos | (axes.IsEmpty ? NoSize : 0))) Stop();
    }

    // Still consume the paired release after Esc.
    internal bool Stop()
    {
        if (target == 0) return false;
        bool dragging = release != 0;
        var hwnd = target;
        target = 0;
        finishDeadline = 0;
        timer.Stop();
        timer.Tick -= Tick;
        pointer.Hide();
        if (moved) NotifyWinEvent(MoveSizeEnd, hwnd, 0, 0);
        return dragging;
    }

    public void Dispose() { Stop(); pointer.Dispose(); timer.Dispose(); }
}
