using Microsoft.Win32;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WinTools;

sealed class LaunchHotkey : NativeWindow, IDisposable
{
    const string SettingsKey = @"Software\WinTools";
    const int HotkeyId = 1;
    readonly Action reveal;
    string? current;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    internal static string? Saved
    {
        get
        {
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
            return settings?.GetValue("LaunchHotkey") as string;
        }
    }

    internal LaunchHotkey(Action reveal)
    {
        this.reveal = reveal;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
    }

    internal void Change(string? value)
    {
        value = value?.Replace(" ", "").ToUpperInvariant();
        if (value == current && value == Saved) return;
        var previous = current;
        if (previous != null) UnregisterHotKey(Handle, HotkeyId);
        current = null;
        try
        {
            if (value != null) Register(value);
            using var settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
            if (value == null) settings.DeleteValue("LaunchHotkey", false);
            else settings.SetValue("LaunchHotkey", value);
        }
        catch
        {
            if (current != null) UnregisterHotKey(Handle, HotkeyId);
            current = null;
            if (previous != null) Register(previous);
            throw;
        }
    }

    void Register(string value)
    {
        if (!Regex.IsMatch(value, @"^(CTRL\+ALT|CTRL\+SHIFT|ALT\+SHIFT)\+[A-Z0-9]$"))
            throw new ArgumentException("Ctrl+Alt+W のように指定してください。");
        uint modifiers = 0x4000;
        if (value.Contains("CTRL")) modifiers |= 2;
        if (value.Contains("ALT")) modifiers |= 1;
        if (value.Contains("SHIFT")) modifiers |= 4;
        if (!RegisterHotKey(Handle, HotkeyId, modifiers, value[^1]))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"起動キー {value} を登録できません。他のショートカットの割り当てを確認してください。");
        current = value;
    }

    internal void Restore()
    {
        if (Saved is { } value) Register(value);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0312 && message.WParam == HotkeyId) reveal();
        else base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (current != null) UnregisterHotKey(Handle, HotkeyId);
        DestroyHandle();
    }
}
