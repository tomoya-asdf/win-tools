using System.Diagnostics;
using System.Text.Json;

namespace WinTools;

static class Program
{
    internal static readonly string UserDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTools");
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    internal static readonly Lazy<Icon> AppIcon = new(() => Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application);
    [STAThread] static int Main()
    {
        ApplicationConfiguration.Initialize();
        try { return ExplorerApplication.Run(); }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "分割エクスプローラ", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
    internal static void Open(string path) { using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
}
