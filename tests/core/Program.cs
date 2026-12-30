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
Check(commands.Count==14 && commands.Select(c=>c.Id).Distinct().Count()==commands.Count,"Command IDs");
Check(commands.All(c=>c.GuiKind==null || CommandRegistry.FindGui(c.GuiKind)!=null),"GUI associations");
Check(commands.All(c=>c.MinArgs>=0 && c.MaxArgs>=c.MinArgs),"Argument ranges");
Check(commands.Where(c=>c.Mcp).Select(c=>c.Id).Order().SequenceEqual(new[]{
    "desktop snapshot","file list","folder compare","grep","search","sheet list","temporary copy","tool list","tool run","workspace list"
}.Order()),"MCP exposure must not silently expand");
Check(!typeof(CommandRegistry).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="System.Windows.Forms" || a.Name=="WinTools.Launcher"),"Core UI dependency");
Check(CommandLine.Parse(["desktop","snapshot"]).Spec.Mcp,"Desktop read");
Check(!CommandLine.Parse(["desktop","switch","2"]).Spec.Mcp,"Desktop mutation must not be exposed");
var gui=CommandRegistry.Gui;
Check(gui.Select(g=>g.Kind).Distinct().Count()==gui.Count,"GUI IDs");
Check(gui.Where(g=>g.Standalone!=null).Select(g=>g.Standalone).Distinct().Count()==gui.Count(g=>g.Standalone!=null),"Standalone flags");
Check(CommandRegistry.DefaultTabs().SequenceEqual(new[]{"FilesSearch","GrepSearch","ClipboardHistory","ExecutionHistory","Settings"}),"Default tabs");
Check(ToolCatalog.Builtins().Select(t=>t.Kind).SequenceEqual(new[]{
    "FilesSearch","GrepSearch","ClipboardHistory","ExecutionHistory","Settings","SplitExplorer","CaptureWorkspace",
    "FileInventory","SheetInventory","FolderCompare","WorkLogs","FolderLogs","TemporaryManager","FileMonitor","Ocr","GlazeSettings"
}),"Built-in catalog compatibility");
Check(CommandRegistry.FindStandalone("--folder-compare")?.Kind=="FolderCompare","Legacy argument");
Check(CommandRegistry.GetGui("WorkspaceManager").Keywords=="workspace manage","Legacy palette alias");
var desktop1=Guid.NewGuid();var desktop2=Guid.NewGuid();
var screens=new[] { new GlazeProfile.Monitor(@"\\.\DISPLAY1",0), new GlazeProfile.Monitor(@"\\.\DISPLAY2",1) };
var mapping=GlazeProfile.Workspaces([desktop1,desktop2],screens);
Check(mapping.Length==4 && mapping.Select(w=>w.Name).Distinct().Count()==4 &&
    mapping.Where(w=>w.Desktop==desktop2).Select(w=>w.Index).SequenceEqual(new[]{0,1}),"GlazeWM desktop/monitor mapping");
Check(mapping.Single(w=>w.Desktop==desktop1&&w.Index==0).Name ==
    GlazeProfile.Workspaces([desktop2,desktop1],screens).Single(w=>w.Desktop==desktop1&&w.Index==0).Name,"Workspace identity survives reorder");
Check(GlazeProfile.FollowGlazeMove(desktop1,desktop2,desktop1,desktop1,false) &&
    !GlazeProfile.FollowGlazeMove(desktop2,desktop1,desktop1,desktop1,false) &&
    !GlazeProfile.FollowGlazeMove(desktop1,desktop2,desktop1,desktop1,true),"Native change takes precedence over automatic Glaze focus");
string glazeYaml=GlazeProfile.Render("""
general:
  focus_follows_cursor: true
window_effects:
  focused_window:
    hide_title_bar: { enabled: false }
workspaces:
  - name: '1'
keybindings:
  - commands: ['focus --workspace 1']
    bindings: ['alt+1']
  - commands: ['focus --direction left']
    bindings: ['alt+h']
window_rules:
  - commands: ['move --workspace 1', 'set-floating']
    match: [{window_process: {equals: example}}]
""",new GlazeProfile.Options(HideTitleBars:true,InnerGap:9),mapping);
var yamlTree=new YamlDotNet.RepresentationModel.YamlStream();
yamlTree.Load(new StringReader(glazeYaml));
var yamlRoot=(YamlDotNet.RepresentationModel.YamlMappingNode)yamlTree.Documents[0].RootNode;
Check(!GlazeProfile.Defaults(glazeYaml).FocusFollowsCursor &&
    !GlazeProfile.Defaults(GlazeProfile.Render(glazeYaml,new(),null)).FocusFollowsCursor &&
    GlazeProfile.Defaults(GlazeProfile.Render(glazeYaml,new(),null,useHelper:false)).FocusFollowsCursor &&
    !GlazeProfile.Defaults(GlazeProfile.Render(glazeYaml,new(FocusFollowsCursor:false),null,useHelper:false)).FocusFollowsCursor,
    "Only standalone GlazeWM uses native cursor focus");
Check(yamlRoot["workspaces"] is YamlDotNet.RepresentationModel.YamlSequenceNode { Children.Count:4 } &&
    !glazeYaml.Contains("focus --workspace 1") && !glazeYaml.Contains("move --workspace 1") &&
    glazeYaml.Contains("focus --direction left") && glazeYaml.Contains("set-floating") &&
    glazeYaml.Contains("inner_gap: 9px"),"Generated GlazeWM profile");
var firstWorkspace=(YamlDotNet.RepresentationModel.YamlMappingNode)((YamlDotNet.RepresentationModel.YamlSequenceNode)yamlRoot["workspaces"]).Children[0];
var titleEffects=(YamlDotNet.RepresentationModel.YamlMappingNode)yamlRoot["window_effects"];
foreach(string state in new[]{"focused_window","other_windows"})
{
    var title=(YamlDotNet.RepresentationModel.YamlMappingNode)((YamlDotNet.RepresentationModel.YamlMappingNode)titleEffects[state])["hide_title_bar"];
    Check(title["enabled"] is YamlDotNet.RepresentationModel.YamlScalarNode { Value:"true",Style:YamlDotNet.Core.ScalarStyle.Plain },"Title-bar boolean");
}
Check(firstWorkspace["bind_to_monitor"] is YamlDotNet.RepresentationModel.YamlScalarNode { Value:"0",Style:YamlDotNet.Core.ScalarStyle.Plain } &&
    firstWorkspace["keep_alive"] is YamlDotNet.RepresentationModel.YamlScalarNode { Value:"true",Style:YamlDotNet.Core.ScalarStyle.Plain },"Workspace configuration scalar types");
var withBar = new GlazeProfile.Options(ZebarEnabled:true, OuterGap:7);
var fallbackBar = GlazeProfile.Render(glazeYaml, withBar, mapping, barInset:24);
Check(fallbackBar.Contains("top: 31px") && fallbackBar.Contains("bottom: 7px") && fallbackBar.Contains("equals: zebar") &&
    GlazeProfile.Render(glazeYaml, withBar, mapping).Contains("top: 7px") &&
    GlazeProfile.Render(glazeYaml, withBar, null, useHelper:false, barInset:24).Contains("top: 7px") &&
    GlazeProfile.Render(glazeYaml, new(), null, barInset:24).Contains("top: 6px") &&
    JsonSerializer.Deserialize<GlazeProfile.Options>("{}") is { ZebarEnabled:false, ZebarTaskbar:"AutoHide" },
    "Zebar only adds the unreserved top inset during integration");
var independent = new GlazeProfile.Editor("workspaces: [{name: '1'}, {name: '3'}]");
Check(independent.EditWorkspace(null, null, 2) == "2", "Generate a unique Glaze workspace");
independent.EditWorkspace("2", "開発 #2", 2);
Check(independent.Save().Contains("開発 #2"), "Workspace display name");
independent.EditWorkspace("2", null, 2);
try { independent.EditWorkspace("1", null, 2); throw new Exception("Removed required workspace"); }
catch (InvalidOperationException) { }
independent.AddAction("wt-test", ["alt+s"]);
Check(!GlazeProfile.Render(independent.Save(), new(), mapping).Contains("wt-test"), "Helper bindings excluded from synced native config");

var profile = new GlazeProfile.Editor("""
keybindings:
  - commands: ['focus --workspace 1']
    bindings: ['alt+1']
binding_modes:
  - name: 'resize'
    keybindings:
      - commands: ['resize --width +2%']
        bindings: ['l', 'right']
window_rules:
  - commands: ['ignore']
    match:
      - window_process: { equals: 'remove' }
      - window_title: { equals: 'keep' }
        window_class: { regex: 'x.*' }
  - commands: ['set-floating']
    match: [{window_process: {equals: untouched}}]
""");
Check(profile.Bindings.Length == 2 && profile.Bindings[1].Mode == "resize" &&
      profile.IgnoreLabels.Length == 2, "GlazeWM editor reads modes and grouped ignores");
profile.SetKeys(0, ["win+e", "alt+g"]);
profile.SetKeys(1, []);
profile.RemoveIgnore(0);
profile.AddIgnore("window_process","equals","test: #example");
var modified = new GlazeProfile.Editor(profile.Save());
Check(modified.Bindings[0].Keys is ["win+e", "alt+g"] && modified.Bindings[1].Keys.Length == 0 &&
      modified.IgnoreLabels is [var kept, var added] && kept.Contains("keep") && kept.Contains("x.*") &&
      added.Contains("test: #example") && modified.Save().Contains("untouched"), "GlazeWM editor round trip");
modified.RemoveIgnore(1);
modified.RemoveIgnore(0);
Check(!modified.Save().Contains("ignore") && modified.Save().Contains("set-floating"), "Remove last ignore match only");
Check(!GlazeProfile.Defaults(GlazeProfile.Render(glazeYaml, new(), null)).HideTitleBars &&
      JsonSerializer.Deserialize<GlazeProfile.Options>("{}") is { PrioritizeShortcuts:false, SyncDesktops:true },
      "Restore title bars and migrate old GlazeWM options");
var parsed=CommandLine.Parse(["folder","compare",@"C:\Old",@"C:\New","--hash","--json"]);
Check(parsed.Spec.Id=="folder compare" && parsed.Args.Hash && parsed.Json,"CLI parser");
if (OperatingSystem.IsWindows()) Check(CommandLine.Split("search \"報告 書\"").SequenceEqual(new[]{"search","報告 書"}),"Palette quoting");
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
    await SettingsSyncTests.Run(root);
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
    if (!OperatingSystem.IsWindows())
    {
        Console.WriteLine("Portable checks passed. Windows shell quoting and native temporary-copy checks skipped.");
        return;
    }
    var dest=Path.Combine(root,"temp");
    var copy=NativeTemporary.Copy(Path.Combine(left,"a.txt"),dest,Path.Combine(root,"copy.db"));
    Check(File.ReadAllText(copy)=="abc","Temporary copy");
    Check(NativeTemporary.DeleteCopies(dest,DateTimeOffset.MaxValue,Path.Combine(root,"copy.db")).Length==0 && !File.Exists(copy),"Journal cleanup");
}
finally { if(Directory.Exists(root))Directory.Delete(root,true); }
Console.WriteLine("WinTools.Core tests passed.");
