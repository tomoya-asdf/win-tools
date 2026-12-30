using System.Diagnostics;
using System.Text.Json;

namespace WinTools;
static class Program
{
    internal static readonly Stopwatch Startup = Stopwatch.StartNew();
    internal static string Base => CorePaths.Base;
    internal static string SupportDir => CorePaths.SupportDir;
    internal static string Root => CorePaths.Root;
    internal static string SearchEngine => CorePaths.SearchEngine;
    internal static string UserDir => CorePaths.UserDir;
    internal static string UserTools => CorePaths.UserTools;
    internal static JsonSerializerOptions Json => CorePaths.Json;
    internal static readonly Lazy<Icon> AppIcon = new(() => System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application);
    [STAThread] static int Main(string[] args)
    {
        if(args is ["--folder-logs-worker",_])return FolderLogSession.Run(args[1]);
        if (args is ["--desktop-host"]) return DesktopHelper.Serve();
        if (args.Length > 0 && args[0] == "--desktop-helper")
        {
            try { return DesktopHelper.Run(args[1..]); }
            catch (Exception) { return 4; } // Never enter the resident launcher or show a dialog.
        }
        // CI has no operator to dismiss the default WinForms exception dialog.
        if (args.FirstOrDefault() == "--self-test")
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try
        {
            bool workspace = args.Length == 0 && System.Reflection.Assembly.GetExecutingAssembly().GetName().Name == "WinTools.Workspace";
            if ((args.Length == 0 && !workspace) || args is ["--background"])
                return Resident.Run(args.Length != 0);
            ApplicationConfiguration.Initialize();
            if (args is ["--split-explorer"]) return ExplorerApplication.Run();
            Application.AddMessageFilter(new EscapeWindows());
            if(args is ["--workspace",_] or ["--workspace",_,_])return WorkspaceApplication.Run(args[1],args.Length==3?args[2]:null);
            if(workspace)return WorkspaceApplication.Run("manage",null);
            if (args is ["--apply-update", _, _, _, _]) return ReleaseUpdate.Apply(args[1], int.Parse(args[2]), args[3], args[4]);
            if (args is ["--self-test"] or ["--self-test", "--log", _])
                return RunSelfTest(args.Length == 3 ? args[2] : null);
            if (args is ["--self-test-explorer", "--log", _])
            {
                using var writer=new StreamWriter(args[2],false){AutoFlush=true};var previous=Console.Error;Console.SetError(writer);
                try{bool passed=NativeSmoke.ExplorerShellSmoke();writer.WriteLine(passed?"Explorer shell smoke passed.":"Explorer shell smoke failed.");return passed?0:2;}
                catch(Exception e){writer.WriteLine(e);return 1;}
                finally{Console.SetError(previous);}
            }
            if (args is ["--temporary-copy", _] or ["--temporary-copy", _, "--folder", _])
            {
                Open(NativeTemporary.Copy(args[1], args.Length == 4 ? args[3] : null));
                return 0;
            }
            if (args is ["--temporary-clear"] or ["--temporary-clear", _])
            {
                NativeUi.ActiveTheme = new Palette().Colors;
                NativeTemporaryView.Clear(args.Length == 2 ? args[1] : NativeSetup.CopyFolder());
                return 0;
            }
            if (args.Length == 1 && CommandRegistry.FindStandalone(args[0]) != null)
                return ToolCommandRunner.RunStandalone(args[0]);
            throw new ArgumentException("未対応の起動引数です。");
        }
        catch (Exception e)
        {
            if (args.Contains("--self-test")) Console.Error.WriteLine(e);
            else MessageBox.Show(e.Message, "Win Tools", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
    // WinExe may not have a console (including CI). Write diagnostics to an explicit file when requested.
    static int RunSelfTest(string? logPath)
    {
        var previousError = Console.Error;
        using var log = logPath is null ? null : new StreamWriter(logPath, false) { AutoFlush = true };
        if (log is not null) Console.SetError(log);
        try
        {
            Console.Error.WriteLine("Launcher self-test started.");
            bool passed = NativeSmoke.Run(Catalog.Read(null));
            Console.Error.WriteLine(passed ? "Launcher self-test passed." : "Launcher self-test failed (assertion).");
            return passed ? 0 : 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.ToString());
            return 1;
        }
        finally
        {
            if (log is not null) Console.SetError(previousError);
        }
    }
    internal static void Open(string path) => CorePaths.Open(path);
}
