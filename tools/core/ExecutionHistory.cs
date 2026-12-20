using System.Text.Json;
namespace WinTools;
internal static class ExecutionHistory
{
    internal static void Record(Tool t,DateTimeOffset started,string status,string? error){var dir=Path.Combine(CorePaths.UserDir,"History");Directory.CreateDirectory(dir);var path=Path.Combine(dir,DateTime.Now.ToString("yyyy-MM")+".history.jsonl");var now=DateTimeOffset.Now;var line=JsonSerializer.Serialize(new{SchemaVersion=1,Id=Guid.NewGuid().ToString("N"),StartTime=started.ToString("o"),EndTime=now.ToString("o"),Name=t.Name,Kind=t.Kind,ToolPath=t.Path,ToolId=t.Id,Status=status,DurationMs=(long)(now-started).TotalMilliseconds,Error=error});for(int i=0;;i++){try{using var fs=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read);using var writer=new StreamWriter(fs);writer.WriteLine(line);return;}catch(IOException) when(i<4){Thread.Sleep(50);}}}
}
