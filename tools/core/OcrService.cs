using System.Diagnostics;
using System.Text;

namespace WinTools;
internal static class OcrService
{
    internal static async Task<(string Text, string Warning)> Recognize(string path, string? mode, CancellationToken token)
    {
        if (!File.Exists(CorePaths.SearchEngine)) throw new FileNotFoundException("検索エンジンがありません。");
        var start = new ProcessStartInfo(CorePaths.SearchEngine) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("ocr");
        start.ArgumentList.Add(path);
        if(mode!=null)start.ArgumentList.Add(mode);
        using var process = Process.Start(start) ?? throw new IOException("検索エンジンを起動できませんでした。");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            var wait=process.WaitForExitAsync(token);
            if(mode==null)await wait.WaitAsync(TimeSpan.FromMinutes(5),token); // CLI legacy timeout
            else await wait; // GUI allows long PDFs and explicit cancellation
        }
        finally { ProcessLifetime.Stop(process); }
        var warning = await errors;
        if(mode!=null)warning=warning.Trim();
        if (process.ExitCode != 0) throw new IOException(warning.Length==0?"OCR failed.":warning);
        return (await output, warning);
    }
}
