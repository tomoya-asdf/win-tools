using System.Text.Json;
using WinTools;

static void Check(bool condition, string message)
{
    if(!condition)throw new InvalidOperationException(message);
}
static async Task Reject<T>(Func<Task> action) where T:Exception
{
    try { await action(); }
    catch(T) { return; }
    throw new InvalidOperationException("Expected "+typeof(T).Name);
}
static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

var token=CancellationToken.None;
var commands=CommandRegistry.All;
Check(commands.Count==12 && commands.Select(c=>c.Id).Distinct().Count()==commands.Count,"Command IDs");
Check(commands.All(c=>c.GuiKind==null || CommandRegistry.FindGui(c.GuiKind)!=null),"GUI associations");
Check(commands.All(c=>c.MinArgs>=0 && c.MaxArgs>=c.MinArgs),"Argument ranges");
Check(commands.Where(c=>c.Mcp).Select(c=>c.Id).Order().SequenceEqual(new[]{
    "file list","folder compare","grep","search","sheet list","temporary copy","tool list","tool run","workspace list"
}.Order()),"MCP exposure must not silently expand");
Check(!typeof(CommandRegistry).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="System.Windows.Forms" || a.Name=="WinTools.Launcher"),"Core UI dependency");
var gui=CommandRegistry.Gui;
Check(gui.Select(g=>g.Kind).Distinct().Count()==gui.Count,"GUI IDs");
Check(gui.Where(g=>g.Standalone!=null).Select(g=>g.Standalone).Distinct().Count()==gui.Count(g=>g.Standalone!=null),"Standalone flags");
Check(CommandRegistry.DefaultTabs().SequenceEqual(new[]{"FilesSearch","GrepSearch","ClipboardHistory","ExecutionHistory","Settings"}),"Default tabs");
Check(ToolCatalog.Builtins().Select(t=>t.Kind).SequenceEqual(new[]{
    "FilesSearch","GrepSearch","ClipboardHistory","ExecutionHistory","Settings","SplitExplorer","CaptureWorkspace",
    "FileInventory","SheetInventory","FolderCompare","WorkLogs","FolderLogs","TemporaryManager","FileMonitor","Ocr"
}),"Built-in catalog compatibility");
Check(CommandRegistry.FindStandalone("--folder-compare")?.Kind=="FolderCompare","Legacy argument");
Check(CommandRegistry.GetGui("WorkspaceManager").Keywords=="workspace manage","Legacy palette alias");
var parsed=CommandLine.Parse(["folder","compare",@"C:\Old",@"C:\New","--hash","--json"]);
Check(parsed.Spec.Id=="folder compare" && parsed.Args.Hash && parsed.Json,"CLI parser");
Check(CommandLine.Split("search \"報告 書\"").SequenceEqual(new[]{"search","報告 書"}),"Palette quoting");
await Reject<ArgumentException>(()=>CommandRegistry.Execute("file list",new([],Limit:1),false,token));
await Reject<ArgumentException>(()=>CommandRegistry.Execute("file list",new(["x"],Regex:true),false,token));
await Reject<ArgumentException>(()=>CommandRegistry.Execute("file list",new(["x"],Limit:0),false,token));
using(var stop=new CancellationTokenSource())
{
    stop.Cancel();
    await Reject<OperationCanceledException>(()=>CommandRegistry.Execute("file list",new(["x"]),false,stop.Token));
}
var disabled=new McpPolicy();
Check(commands.All(c=>!disabled.Exposes(c)),"MCP disabled by default");
var readOnly=new McpPolicy{Enabled=true,ReadOnly=true,Features=commands.Select(c=>c.Id).ToArray()};
Check(!readOnly.Exposes(CommandRegistry.Get("temporary copy")) &&
      !readOnly.Exposes(CommandRegistry.Get("tool run")) &&
      !readOnly.Exposes(CommandRegistry.Get("workspace start")) &&
      readOnly.Exposes(CommandRegistry.Get("file list")),"Read-only policy");
var root=Path.Combine(Path.GetTempPath(),"WinToolsCoreTests-"+Guid.NewGuid().ToString("N"));
try
{
    var left=Directory.CreateDirectory(Path.Combine(root,"left")).FullName;
    var right=Directory.CreateDirectory(Path.Combine(root,"right")).FullName;
    File.WriteAllText(Path.Combine(left,"a.txt"),"abc");
    File.WriteAllText(Path.Combine(left,"b.txt"),"def");
    File.WriteAllText(Path.Combine(right,"a.txt"),"xyz");
    var first=Json(await CommandRegistry.Execute("file list",new([left],Limit:1),false,token));
    var second=Json(await CommandRegistry.Execute("file list",new([left],Limit:1,Offset:1),false,token));
    Check(first.GetProperty("nextOffset").GetInt32()==1 && second.GetProperty("nextOffset").ValueKind==JsonValueKind.Null,"Page boundaries");
    Check(first.GetProperty("rows")[0].GetProperty("name").GetString()=="a.txt" &&
          second.GetProperty("rows")[0].GetProperty("name").GetString()=="b.txt","Stable page order");
    var diff=Json(await CommandRegistry.Execute("folder compare",new([left,right],Hash:true),false,token));
    Check(diff.GetProperty("rows").GetArrayLength()==2,"Shared folder comparison");
    Check(NativeInventory.Smoke(root),"Inventory / OpenXML regression");
    var dest=Path.Combine(root,"temp");
    var copy=NativeTemporary.Copy(Path.Combine(left,"a.txt"),dest,Path.Combine(root,"copy.db"));
    Check(File.ReadAllText(copy)=="abc","Temporary copy");
    Check(NativeTemporary.DeleteCopies(dest,DateTimeOffset.MaxValue,Path.Combine(root,"copy.db")).Length==0 && !File.Exists(copy),"Journal cleanup");
}
finally { if(Directory.Exists(root))Directory.Delete(root,true); }
Console.WriteLine("WinTools.Core tests passed.");
