using System.Diagnostics;

namespace WinTools;
internal static class ProcessLifetime
{
    // Process.Dispose only releases a handle; it does not stop or wait for
    // the child. Always wait after killing our own worker.
    internal static void Stop(Process process, int timeoutMs = 5000)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited) { }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
        if (!process.WaitForExit(timeoutMs))
            throw new IOException("Worker did not exit (PID " + process.Id + ").");
    }
}
