using System.Diagnostics;
namespace WinTools;
internal static class WorkspaceClient
{
    internal static string Launch(string command, string? id = null)
    {
        string executable = Path.Combine(CorePaths.SupportDir,"WinTools.Workspace.exe");
        if(!File.Exists(executable))throw new FileNotFoundException("専用 EXE がありません。完全な配布 ZIP を展開するか、更新の確認から配布ファイルを補完してください。",executable);
        var start=new ProcessStartInfo(executable){UseShellExecute=false};
        start.ArgumentList.Add("--workspace"); start.ArgumentList.Add(command);
        if(id!=null) start.ArgumentList.Add(id);
        using var process=Process.Start(start)??throw new IOException("ワークスペースを起動できません。");
        return "Launched";
    }
}
