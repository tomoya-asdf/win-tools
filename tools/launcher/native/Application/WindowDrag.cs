using System.Runtime.InteropServices;
using System.Text;

namespace WinTools;

// Runs on the hotkey thread. Never send synchronous messages to the target.
sealed class WindowDrag(bool move, bool resize, bool close) : IDisposable
{
    const int MouseMove = 0x200, LeftDown = 0x201, RightDown = 0x204, MiddleDown = 0x207, MiddleUp = 0x208;
    const int ThickFrame = 0x40000, Child = 0x40000000;
    const uint SysCommand = 0x112, CancelMode = 0x1F, LeftUp = 0x202;
    const uint NoSize = 1, NoZOrder = 4, NoActivate = 0x10, AsyncWindowPos = 0x4000;
    const uint MoveSizeStart = 0x000A, MoveSizeEnd = 0x000B;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 10 };
    readonly DragCursor pointer = new();
    Point start, latest, origin, requested;
    long finishDeadline;
    bool pending, moved;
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

    // SC_SIZE | WMSZ_* starts the window's own interactive resize loop.
    internal static int Command(Point axes) => (axes.X, axes.Y) switch
    {
        (-1, 0) => 0xF001, (1, 0) => 0xF002,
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
        if (message != release && message is not (LeftDown or RightDown or MiddleDown) &&
            !(message == MouseMove && target != 0 && release == LeftUp)) return false;
        if (!Accepts(message, Marshal.ReadInt32(data, 12))) return false;
        var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
        if (message == MouseMove)
        {
            if (point != latest) { latest = point; pending = true; }
            return false;
        }
        if (message == release)
        {
            release = 0;
            if (message == LeftUp)
            {
                pointer.Hide();
                if (target != 0 && Available(target)) Apply(point);
                // Let the asynchronous move reach its owner before GlazeWM reads the position.
                if (target != 0 && moved) finishDeadline = Environment.TickCount64 + 100;
                else Stop();
                return true;
            }
            // SC_SIZE expects a left-button release even for a right drag.
            // Post only to this window, never synthesize desktop-wide input.
            if (target != 0) PostMessageW(target, LeftUp, 0, Packed(point));
            target = 0;
            return true;
        }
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
        if (IsZoomed(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
        var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!bounds.Contains(point)) return false;
        if (message == LeftDown)
        {
            BeginMove(hwnd, bounds.Location, point);
            return true;
        }
        var axes = Axes(bounds, point);
        SetForegroundWindow(hwnd);
        if (!PostMessageW(hwnd, SysCommand, Command(axes), Packed(point))) return false;
        target = hwnd;
        release = message + 1;
        return true;
    }

    // The hook consumes the button press. Some applications ignore SC_MOVE
    // without that press, so track the pointer relative to the initial bounds.
    internal void BeginMove(nint hwnd, Point location, Point point)
    {
        origin = location;
        start = latest = point;
        target = hwnd;
        release = (int)LeftUp;
        moved = pending = false;
        timer.Tick += Tick;
        timer.Start();
    }

    static bool Available(nint hwnd) => IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) && !IsIconic(hwnd) && !IsZoomed(hwnd);

    void Tick(object? sender, EventArgs e)
    {
        if (!Available(target)) { Stop(); return; }
        if (finishDeadline != 0)
        {
            if (Environment.TickCount64 >= finishDeadline || !GetWindowRect(target, out var r) ||
                (r.Left == requested.X && r.Top == requested.Y)) Stop();
            return;
        }
        pointer.Show(latest);
        if (pending) { pending = false; Apply(latest); }
    }

    void Apply(Point point)
    {
        int dx = point.X - start.X, dy = point.Y - start.Y;
        if (!moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        Point next = new(origin.X + dx, origin.Y + dy);
        if (moved && next == requested) return;
        if (!moved)
        {
            moved = true;
            NotifyWinEvent(MoveSizeStart, target, 0, 0);
        }
        requested = next;
        if (!SetWindowPos(target, 0, next.X, next.Y, 0, 0, NoSize | NoZOrder | NoActivate | AsyncWindowPos)) Stop();
    }

    // After Esc still consume the paired button release.
    internal bool Stop()
    {
        if (target == 0) return false;
        var hwnd = target;
        target = 0;
        if (release == RightDown + 1) PostMessageW(hwnd, CancelMode, 0, 0);
        else
        {
            finishDeadline = 0;
            timer.Stop();
            timer.Tick -= Tick;
            pointer.Hide();
            if (moved) NotifyWinEvent(MoveSizeEnd, hwnd, 0, 0);
        }
        return release != 0;
    }

    public void Dispose() { Stop(); pointer.Dispose(); timer.Dispose(); }
}
