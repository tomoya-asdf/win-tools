using System.ComponentModel;
using System.Runtime.InteropServices;
using Id = WinTools.ShortcutSettings.Id;

namespace WinTools;

// Only configured chords (or one explicit capture) are consumed; no input is recorded.
sealed class LaunchHotkey : NativeWindow, IDisposable
{
    const int Dispatch = 0x8001, Captured = 0x8002, RefreshHook = 0x8003;
    readonly Action reveal, openPalette, openApps;
    readonly Action<string> runTarget;
    readonly Action dismissPalette;
    readonly Func<Keys, bool> isGlazeShortcut;
    readonly Action<Keys> runGlazeShortcut;
    volatile bool paletteVisible;
    internal bool PaletteVisible { set => paletteVisible = value; }
    readonly Dictionary<Id, Keys> registered = new();
    readonly Dictionary<Keys, string> targets = new();
    readonly HashSet<int> held = new(), suppressed = new();
    static readonly Id[] Globals = [Id.Launch, Id.PaletteGlobal, Id.AppLauncherGlobal];
    readonly HookProc callback;
    readonly IntPtr dispatchWindow;
    readonly object gate = new();
    Thread? hookThread;
    uint hookThreadId;
    bool hookInstalled, paused;
    int generation, captureGeneration;
    IntPtr captureWindow;
    Action<Keys>? capture;
    bool capturePending;
    internal bool Paused { get { lock (gate) return paused; } set { lock (gate) { paused = value; generation++; } } }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }


    internal LaunchHotkey(Action reveal, Action openPalette, Action openApps, Action<string> runTarget,
        Action dismissPalette, Func<Keys, bool> isGlazeShortcut, Action<Keys> runGlazeShortcut)
    {
        this.reveal = reveal; this.openPalette = openPalette; this.openApps = openApps; this.runTarget = runTarget;
        this.dismissPalette = dismissPalette;
        this.isGlazeShortcut = isGlazeShortcut; this.runGlazeShortcut = runGlazeShortcut;
        callback = OnKey;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        dispatchWindow = Handle;
    }
    void EnsureHook()
    {
        lock (gate) { if (hookInstalled) return; }
        hookThread?.Join();
        using var ready = new ManualResetEventSlim();
        int error = 0;
        hookThread = new Thread(() =>
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                // Create the native message queue before reporting readiness.
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                hookThreadId = GetCurrentThreadId();
                handle = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0); // WH_KEYBOARD_LL
                if (handle == IntPtr.Zero) error = Marshal.GetLastWin32Error();
                lock (gate) hookInstalled = handle != IntPtr.Zero;
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); error = -1; }
            finally { ready.Set(); }
            if (handle == IntPtr.Zero) return;
            try
            {
                while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                {
                    // GlazeWM and its helper also install low-level hooks. Put
                    // capture and priority bindings first after they start.
                    if (message.Window == IntPtr.Zero && message.Message == RefreshHook)
                    {
                        var next = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
                        if (next != IntPtr.Zero) { UnhookWindowsHookEx(handle); handle = next; }
                        continue;
                    }
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
            }
            finally
            {
                UnhookWindowsHookEx(handle);
                lock (gate) { hookInstalled = false; held.Clear(); suppressed.Clear(); }
            }
        }) { IsBackground = true, Name = "WinTools global hotkeys" };
        hookThread.Start();
        ready.Wait();
        lock (gate)
            if (!hookInstalled) throw new Win32Exception(error, "グローバルキーボードフックを開始できません。");
    }
    internal string? Restore(ShortcutSettings settings)
    {
        try { EnsureHook(); SetBindings(settings); return null; }
        catch (Exception e) { return e.Message; }
    }
    void SetBindings(ShortcutSettings settings)
    {
        lock (gate)
        {
            generation++;
            registered.Clear();
            targets.Clear();
            foreach (var id in Globals)
                if (settings[id] != Keys.None) registered.Add(id, settings[id]);
            foreach (var (id, key) in settings.TargetKeys) targets.Add(key, id);
        }
    }
    internal bool IsRegistered(Id id) { lock (gate) return hookInstalled && registered.ContainsKey(id); }
    internal void Change(ShortcutSettings next)
    {
        EnsureHook();
        // Save first: failure leaves the previous live bindings untouched.
        next.Save();
        SetBindings(next);
    }
    internal void RefreshPriority()
    {
        lock (gate) if (hookInstalled) PostThreadMessage(hookThreadId, RefreshHook, IntPtr.Zero, IntPtr.Zero);
    }
    internal void BeginCapture(IntPtr window, Action<Keys> receive)
    {
        EnsureHook();
        RefreshPriority();
        lock (gate)
        {
            captureGeneration++;
            captureWindow = window;
            capturePending = false;
            capture = receive;
        }
    }
    internal void EndCapture()
    {
        lock (gate)
        {
            captureGeneration++;
            capture = null;
            captureWindow = IntPtr.Zero;
            capturePending = false;
        }
    }
    static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    static Keys Modifiers() =>
        (Down(0x11) ? Keys.Control : Keys.None) |
        (Down(0x12) ? Keys.Alt : Keys.None) |
        (Down(0x10) ? Keys.Shift : Keys.None) |
        (Down(0x5B) || Down(0x5C) ? ShortcutSettings.WinModifier : Keys.None);
    static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;
    IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int vk = Marshal.ReadInt32(lParam);
            int flags = Marshal.ReadInt32(lParam, 8);
            // Ignore injected events. Do not interfere with modifier-only input.
            if ((flags & 0x10) == 0 && !IsModifier(vk))
            lock (gate)
            {
                int message = wParam.ToInt32();
                if (message is 0x101 or 0x105)
                {
                    held.Remove(vk);
                    if (suppressed.Remove(vk)) return (IntPtr)1;
                }
                else if (message is 0x100 or 0x104)
                {
                    if (!held.Add(vk))
                    {
                        if (suppressed.Contains(vk)) return (IntPtr)1;
                    }
                    else
                    {
                        var chord = (Keys)vk | Modifiers() | ((flags & 0x20) != 0 ? Keys.Alt : Keys.None);
                        if (capture != null && !capturePending && GetForegroundWindow() == captureWindow)
                        {
                            if (PostMessage(dispatchWindow, Captured, (IntPtr)captureGeneration, (IntPtr)(int)chord))
                            { capturePending = true; suppressed.Add(vk); return (IntPtr)1; }
                        }
                        else if (!paused && capture == null && (chord == Keys.Escape && paletteVisible ||
                            registered.ContainsValue(chord) || targets.ContainsKey(chord) || isGlazeShortcut(chord)))
                        {
                            if (PostMessage(dispatchWindow, Dispatch, (IntPtr)generation, (IntPtr)(int)chord))
                            { suppressed.Add(vk); return (IntPtr)1; }
                        }
                    }
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == Captured)
        {
            Action<Keys>? receive;
            lock (gate) receive = message.WParam.ToInt32() == captureGeneration ? capture : null;
            receive?.Invoke((Keys)message.LParam.ToInt32());
            return;
        }
        if (message.Msg == Dispatch)
        {
            Action? action = null;
            lock (gate)
            {
                if (!paused && capture == null && message.WParam.ToInt32() == generation)
                {
                    var chord = (Keys)message.LParam.ToInt32();
                    if(chord == Keys.Escape && paletteVisible) action = dismissPalette;
                    else foreach (var id in Globals)
                        if (registered.TryGetValue(id, out var key) && key == chord)
                        {
                            action = id == Id.Launch ? reveal : id == Id.PaletteGlobal ? openPalette : openApps;
                            break;
                        }
                    if (action == null && targets.TryGetValue(chord, out var target))
                        action = () => runTarget(target);
                    if (action == null && isGlazeShortcut(chord)) action = () => runGlazeShortcut(chord);
                }
            }
            action?.Invoke();
            return;
        }
        base.WndProc(ref message);
    }
    public void Dispose()
    {
        EndCapture();
        Paused = true;
        if (hookThread is { IsAlive: true })
        {
            PostThreadMessage(hookThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
            hookThread.Join();
        }
        lock (gate) { registered.Clear(); targets.Clear(); }
        DestroyHandle();
    }
}
