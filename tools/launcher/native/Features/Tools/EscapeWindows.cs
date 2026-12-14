using System.Runtime.InteropServices;

namespace WinTools;

sealed class EscapeWindows : IMessageFilter
{
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    public bool PreFilterMessage(ref Message message)
    {
        if (message.Msg != 0x0100 || message.WParam.ToInt64() != (int)Keys.Escape || Control.ModifierKeys != Keys.None)
            return false;
        var control = Control.FromChildHandle(message.HWnd);
        var form = control?.FindForm();
        if (form == null || !form.Visible || !form.Enabled || GetAncestor(message.HWnd, 2) != form.Handle)
            return false; // Native pickers and message boxes keep their own Escape handling.
        if ((message.LParam.ToInt64() & (1L << 30)) != 0) return true; // Don't close the parent on key repeat.
        for (var c = control; c != null; c = c.Parent)
            if (c is ComboBox { DroppedDown: true } combo) { combo.DroppedDown = false; return true; }
        if (form is Launcher launcher) launcher.HideToTray();
        else if (form.CancelButton is { } cancel) cancel.PerformClick();
        else form.Close();
        return true;
    }
}
