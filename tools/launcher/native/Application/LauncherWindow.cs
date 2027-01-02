using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

abstract class LauncherWindow : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    void ApplyFrame()
    {
        if (!IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int color = ColorTranslator.ToWin32(BackColor);
        _ = DwmSetWindowAttribute(Handle, 34, ref color, sizeof(int)); // DWMWA_BORDER_COLOR
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool FlashWindow(nint hwnd, bool invert);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);

    readonly System.Windows.Forms.Timer dismiss = new() { Interval = 220 };
    bool closeOnDeactivate;
    long protectedUntil;
    int generation;
    bool presented;
    protected virtual bool Busy => false;
    protected virtual bool KeepOpenFor(nint foreground) => false;
    internal Palette Settings { get; private set; }
    protected string StartLocation => Settings.Choice("StartLocation", "Cursor", "Center", "Cursor", "Last");

    protected LauncherWindow(Launcher? owner = null)
    {
        Settings = owner?.Settings ?? new Palette();
        HandleCreated += (_, _) => ApplyFrame();
        BackColorChanged += (_, _) => ApplyFrame();
        Icon = Program.AppIcon.Value;
        Font = owner?.Font ?? new Font("Yu Gothic UI", Settings.Int("FontSize", 10, 9, 18));
        FormBorderStyle = FormBorderStyle.None;
        ControlBox = MinimizeBox = MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = Settings.Bool("ShowInTaskbar", false);
        TopMost = Settings.Bool("AlwaysOnTop", false);
        Opacity = Settings.Int("OpacityPercent", 96, 50, 100) / 100d;
        closeOnDeactivate = Settings.Bool("CloseOnDeactivate", false);
        Deactivate += (_, _) => { if (closeOnDeactivate && Visible) dismiss.Start(); };
        Activated += (_, _) => dismiss.Stop();
        VisibleChanged += (_, _) => { if (!Visible) { generation++; dismiss.Stop(); } };
        dismiss.Tick += (_, _) =>
        {
            if (!Visible || ContainsFocus || ActiveForm == this) { dismiss.Stop(); return; }
            if (Environment.TickCount64 < protectedUntil || Busy || !Enabled ||
                WindowState == FormWindowState.Minimized || NativeUi.HasOpenCombo(this)) return;
            var foreground = GetForegroundWindow();
            if (foreground == 0 || GetAncestor(foreground, 3) == Handle) return;
            GetWindowThreadProcessId(foreground, out uint process);
            if (process != 0 && process != Environment.ProcessId && !KeepOpenFor(foreground)) Hide();
        };
        if (owner != null)
        {
            FormClosing += (_, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
        }
    }

    internal void ApplyPalette(Palette next)
    {
        Settings = next;
        int points = next.Int("FontSize", 10, 9, 18);
        if (Math.Abs(Font.SizeInPoints - points) > .01) Font = new Font("Yu Gothic UI", points);
        TopMost = next.Bool("AlwaysOnTop", false);
        ShowInTaskbar = next.Bool("ShowInTaskbar", false);
        Opacity = next.Int("OpacityPercent", 96, 50, 100) / 100d;
        closeOnDeactivate = next.Bool("CloseOnDeactivate", false);
        dismiss.Stop();
        NativeUi.Apply(this, next.Dark);
        NativeUi.RoundWindow(this, next.Int("CornerRadius", 24, 0, 32));
        Invalidate(true);
    }

    internal static void Place(Form form, Rectangle area, Point? anchor, Size? logicalSize = null)
    {
        // A move between monitors can synchronously change the DPI and suggested bounds.
        for (int pass = 0; pass < 2; pass++)
        {
            int dpi = form.DeviceDpi;
            if (logicalSize is Size size)
            {
                var scaled = form.LogicalToDeviceUnits(size);
                form.Size = new Size(Math.Min(area.Width, scaled.Width), Math.Min(area.Height, scaled.Height));
            }
            NativeUi.FitToArea(form, area);
            form.Location = anchor is Point p
                ? new(Math.Clamp(p.X, area.Left, Math.Max(area.Left, area.Right - form.Width)),
                      Math.Clamp(p.Y, area.Top, Math.Max(area.Top, area.Bottom - form.Height)))
                : new(area.Left + (area.Width - form.Width) / 2, area.Top + (area.Height - form.Height) / 2);
            if (dpi == form.DeviceDpi) break;
        }
    }

    protected async void Present(Control? focus = null, Size? logicalSize = null, bool center = false)
    {
        int request = ++generation;
        bool Ready() => !IsDisposed && request == generation;
        var cursor = Cursor.Position;
        var location = center ? "Center" : StartLocation;
        Point? anchor = location switch
        {
            "Center" => null,
            "Last" when logicalSize == null || presented => Location,
            _ => cursor
        };
        var area = Screen.FromPoint(anchor ?? cursor).WorkingArea;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        bool place = !Visible || logicalSize != null;
        if (place) Place(this, area, anchor, logicalSize);
        try
        {
            if (Enabled && !OwnedForms.Any(f => f.Visible) && !WorkspaceDesktop.IsCurrent(Handle))
            {
                Guid current;
                try { current = WorkspaceDesktop.Current(); }
                catch (InvalidOperationException) when (VirtualDesktopControl.IsSupported) { current = await VirtualDesktopControl.CurrentAsync(); }
                if (!Ready()) return;
                if (Enabled && !OwnedForms.Any(f => f.Visible)) WorkspaceDesktop.MoveOwnWindow(Handle, current);
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or InvalidCastException or System.ComponentModel.Win32Exception)
        { Trace.WriteLine(e.Message); }
        if (!Ready()) return;
        // Allow the invoking chord and temporary system menus to finish before auto-hide.
        protectedUntil = Environment.TickCount64 + 500;
        var placed = (Bounds, DeviceDpi);
        if (!Visible) Show();
        presented = true;
        if (place && placed != (Bounds, DeviceDpi)) Place(this, area, anchor, logicalSize);
        var active = OwnedForms.LastOrDefault(f => f.Visible) ?? this;
        active.Activate();
        if (!SetForegroundWindow(active.Handle) && GetForegroundWindow() != active.Handle)
            FlashWindow(active.Handle, true);
        if (active == this) focus?.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) dismiss.Dispose();
        base.Dispose(disposing);
    }
}
