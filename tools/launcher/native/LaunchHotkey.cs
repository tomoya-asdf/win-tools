using System.ComponentModel;
using System.Runtime.InteropServices;
using Id = WinTools.ShortcutSettings.Id;

namespace WinTools;

sealed class LaunchHotkey : NativeWindow, IDisposable
{
    readonly Action reveal, openPalette;
    readonly Dictionary<Id, Keys> registered = new();
    static readonly Id[] Globals = [Id.Launch, Id.PaletteGlobal];
    static int HotkeyId(Id id) => id == Id.Launch ? 1 : 2;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    internal LaunchHotkey(Action reveal, Action openPalette)
    {
        this.reveal = reveal;
        this.openPalette = openPalette;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
    }
    void Register(Id id, Keys value)
    {
        if (value == Keys.None) return;
        uint modifiers = 0x4000; // MOD_NOREPEAT
        if ((value & Keys.Control) != 0) modifiers |= 2;
        if ((value & Keys.Alt) != 0) modifiers |= 1;
        if ((value & Keys.Shift) != 0) modifiers |= 4;
        if (!RegisterHotKey(Handle, HotkeyId(id), modifiers, (uint)(value & Keys.KeyCode)))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"{ShortcutSettings.Format(value)} を登録できません。他のアプリや Windows の割り当てを確認してください。");
        registered.Add(id, value);
    }
    void Remove(Id id)
    {
        if (!registered.ContainsKey(id)) return;
        if (!UnregisterHotKey(Handle, HotkeyId(id)))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "ショートカットの解除に失敗しました。");
        registered.Remove(id);
    }
    internal string? Restore(ShortcutSettings settings)
    {
        var errors = new List<string>();
        foreach (var id in Globals)
            try { Register(id, settings[id]); }
            catch (Exception e) { errors.Add(e.Message); }
        return errors.Count == 0 ? null : string.Join("\n", errors);
    }
    internal bool IsRegistered(Id id) => registered.ContainsKey(id);
    internal void Change(ShortcutSettings next)
    {
        // Release changed bindings first so swapping two keys works. Keep unchanged registrations intact.
        var previous = new Dictionary<Id, Keys>(registered);
        var changed = Globals.Where(id => registered.GetValueOrDefault(id) != next[id]).ToArray();
        try
        {
            foreach (var id in changed) Remove(id);
            foreach (var id in changed) Register(id, next[id]);
            next.Save();
        }
        catch (Exception e)
        {
            var errors = new List<string>();
            foreach (var id in changed)
                if (registered.GetValueOrDefault(id) != previous.GetValueOrDefault(id))
                    try { Remove(id); } catch (Exception rollback) { errors.Add(rollback.Message); }
            foreach (var id in changed)
                if (!registered.ContainsKey(id) && previous.TryGetValue(id, out var old))
                    try { Register(id, old); } catch (Exception rollback) { errors.Add(rollback.Message); }
            if (errors.Count > 0) throw new InvalidOperationException(e.Message + "\n以前のキーの復元にも失敗しました。再設定してください。\n" + string.Join("\n", errors), e);
            throw;
        }
    }
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0312)
        {
            // Ignore queued messages from bindings removed/replaced while saving.
            var id = message.WParam.ToInt32() switch { 1 => Id.Launch, 2 => Id.PaletteGlobal, _ => (Id?)null };
            if (id is { } action && registered.TryGetValue(action, out var key))
            {
                uint packed = unchecked((uint)message.LParam.ToInt64());
                uint mods = 0;
                if ((key & Keys.Control) != 0) mods |= 2;
                if ((key & Keys.Alt) != 0) mods |= 1;
                if ((key & Keys.Shift) != 0) mods |= 4;
                if ((packed & 7) == mods && (packed >> 16) == (uint)(key & Keys.KeyCode))
                { if (action == Id.Launch) reveal(); else openPalette(); }
            }
            return;
        }
        base.WndProc(ref message);
    }
    public void Dispose()
    {
        foreach (var id in registered.Keys.ToArray()) UnregisterHotKey(Handle, HotkeyId(id));
        registered.Clear();
        DestroyHandle();
    }
}
