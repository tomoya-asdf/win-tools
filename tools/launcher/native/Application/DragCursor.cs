using System.Runtime.InteropServices;

namespace WinTools;

// SetCursor on the hook thread alone does not own the cursor over another
// process. Keep a small, non-activating hit target under the pointer for the
// duration of the gesture. Never replace the user's system cursor scheme.
sealed class DragCursor : NativeWindow, IDisposable
{
    const int Layered = 0x80000, ToolWindow = 0x80, NoActivate = 0x8000000;
    const uint ShowWindow = 0x40, HideWindow = 0x80, NoActivation = 0x10, KeepBoundsAndOrder = 0x7;
    const int Radius = 96;
    nint cursor;
    Point center;

    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern nint LoadCursorW(nint instance, nint id);
    [DllImport("user32.dll")] static extern nint SetCursor(nint value);

    internal void Show(Point point)
    {
        if (cursor == 0)
        {
            if (Handle == 0)
            {
                try
                {
                    CreateHandle(new CreateParams
                    {
                        Style = unchecked((int)0x80000000), // WS_POPUP
                        ExStyle = Layered | ToolWindow | NoActivate
                    });
                }
                catch (System.ComponentModel.Win32Exception) { return; }
                // Alpha zero would make the window transparent to hit testing.
                if (!SetLayeredWindowAttributes(Handle, 0, 1, 2)) { DestroyHandle(); return; }
            }
            cursor = LoadCursorW(0, 32646); // IDC_SIZEALL
            if (cursor == 0) return;
        }
        else if (Math.Abs(point.X - center.X) < Radius / 2 && Math.Abs(point.Y - center.Y) < Radius / 2) return;
        center = point;
        SetWindowPos(Handle, -1, point.X - Radius, point.Y - Radius, Radius * 2, Radius * 2, NoActivation | ShowWindow);
        SetCursor(cursor);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20 && cursor != 0) // WM_SETCURSOR
        {
            SetCursor(cursor);
            m.Result = 1;
            return;
        }
        base.WndProc(ref m);
    }

    internal void Hide()
    {
        if (cursor == 0) return;
        cursor = 0;
        SetWindowPos(Handle, 0, 0, 0, 0, 0, NoActivation | HideWindow | KeepBoundsAndOrder);
    }

    public void Dispose() { if (Handle != 0) DestroyHandle(); }
}
