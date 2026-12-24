using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace WinTools;

// Registry writes are invalidation hints only. Never decode undocumented binary values.
sealed class DesktopMonitor : IDisposable
{
    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter,
        SafeWaitHandle signal, bool asynchronous);
    readonly CancellationTokenSource stop = new();
    readonly Thread worker;
    internal DesktopMonitor(Control ui, Action changed, Action<bool> available)
    {
        void Post(Action a)
        {
            try { ui.BeginInvoke((Action)(() => { if (!stop.IsCancellationRequested) a(); })); }
            catch (InvalidOperationException) { }
        }
        worker = new Thread(() =>
        {
            const string explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\";
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var global = Registry.CurrentUser.OpenSubKey(explorer+"VirtualDesktops");
                    using var local = Registry.CurrentUser.OpenSubKey(explorer+$@"SessionInfo\{DesktopClient.Session}\VirtualDesktops");
                    using var one = new AutoResetEvent(false);
                    using var two = new AutoResetEvent(false);
                    var handles = new WaitHandle[] { stop.Token.WaitHandle, one, two };
                    bool Arm(RegistryKey? key, AutoResetEvent signal) =>
                        key != null && RegNotifyChangeKeyValue(key.Handle,true,5,signal.SafeWaitHandle,true) == 0;
                    bool a = Arm(global,one), b = Arm(local,two);
                    if (a || b)
                    {
                        Post(() => available(Environment.OSVersion.Version.Build >= 22000 ? a : b));
                        while (!stop.IsCancellationRequested)
                        {
                            int index = WaitHandle.WaitAny(handles);
                            if (index == 0) return;
                            if (!(index == 1 ? Arm(global,one) : Arm(local,two))) break;
                            Post(changed);
                        }
                    }
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
                Post(() => available(false));
                if (stop.Token.WaitHandle.WaitOne(5000)) break;
            }
        }) { IsBackground = true, Name = "DesktopMonitor" };
        worker.Start();
    }
    public void Dispose()
    {
        stop.Cancel();
        if (worker.Join(500)) stop.Dispose();
    }
}
