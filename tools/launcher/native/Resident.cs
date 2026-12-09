using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace WinTools;

static class Resident
{
    const string MutexName = @"Global\WinTools.Launcher.5A953B4E";
    static readonly string PipeName = "WinTools.Launcher.5A953B4E." + Process.GetCurrentProcess().SessionId;
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool FlashWindow(IntPtr hwnd, bool invert);

    internal static int Run(bool background)
    {
        Mutex gate;
        try { gate = new Mutex(false, MutexName); }
        catch (UnauthorizedAccessException) { return Existing(background); }
        bool restart = false;
        int result;
        using (gate)
        {
            try { if (!gate.WaitOne(0)) return Existing(background); }
            catch (AbandonedMutexException) { /* The previous resident terminated. */ }
            try { result = RunPrimary(background, out restart); }
            finally { gate.ReleaseMutex(); }
        }
        if (restart)
        {
            // Start only after the old pipe and global mutex have been released.
            using var next = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })
                ?? throw new InvalidOperationException("再起動できませんでした。Start-WinTools.bat から起動してください。");
        }
        return result;
    }

    static int Existing(bool background)
    {
        if (background) return 0;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            byte[] pid = new byte[4];
            pipe.ReadExactlyAsync(pid, timeout.Token).AsTask().GetAwaiter().GetResult();
            AllowSetForegroundWindow(BinaryPrimitives.ReadInt32LittleEndian(pid));
            pipe.WriteAsync(new byte[] { 1 }, timeout.Token).AsTask().GetAwaiter().GetResult();
            byte[] ack = new byte[1];
            pipe.ReadExactlyAsync(ack, timeout.Token).AsTask().GetAwaiter().GetResult();
            return ack[0] == 1 ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException)
        {
            MessageBox.Show("Win Tools は起動済みですが、現在の Windows セッションでは表示できません。起動したセッションで開いてください。", "Win Tools");
            return 1;
        }
    }

    static int RunPrimary(bool background, out bool restart)
    {
        restart = false;
        bool restartRequested = false;
        using var form = new Launcher();
        using var context = new ApplicationContext();
        using var menu = new ContextMenuStrip();
        using var clipboard = new ClipboardHistory(form, form.ClipboardPage);
        using var tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Win Tools", ContextMenuStrip = menu };
        using var stop = new CancellationTokenSource();
        _ = form.Handle;
        void Reveal()
        {
            form.Reveal();
            var active = form.OwnedForms.LastOrDefault(f => f.Visible) ?? form;
            if (!SetForegroundWindow(active.Handle)) FlashWindow(active.Handle, true);
        }
        menu.Items.Add("Win Tools を開く", null, (_, _) => Reveal());
        bool exiting = false;
        var exit = menu.Items.Add("終了", null, (_, _) => { exiting = true; form.Close(); });
        form.RestartRequested += () => { restartRequested = true; exiting = true; form.Close(); };
        menu.Opening += (_, _) => exit.Enabled = form.Enabled && !form.OwnedForms.Any(f => f.Visible);
        form.FormClosing += (_, e) => {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; form.HideToTray(); }
        };
        tray.DoubleClick += (_, _) => Reveal();
        form.FormClosed += (_, _) => context.ExitThread();
        tray.Visible = true;
        var server = Task.Run(() => Listen(form, Reveal, stop.Token));
        try
        {
            if (!background) Reveal();
            Application.Run(context);
            restart = restartRequested;
            return 0;
        }
        finally
        {
            tray.Visible = false;
            stop.Cancel();
            server.GetAwaiter().GetResult();
        }
    }

    static async Task Listen(Launcher form, Action reveal, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                byte[] pid = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(pid, Environment.ProcessId);
                await pipe.WriteAsync(pid, timeout.Token);
                byte[] command = new byte[1];
                if (await pipe.ReadAsync(command, timeout.Token) == 1 && command[0] == 1)
                {
                    form.BeginInvoke(reveal);
                    await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (!stop.IsCancellationRequested) await Task.Delay(100);
            }
        }
    }
}
