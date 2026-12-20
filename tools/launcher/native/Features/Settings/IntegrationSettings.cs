using System.Text.Json;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace WinTools;
static class IntegrationSettings
{
    static readonly string PathMarker=Path.Combine(Program.UserDir,"CliPath.json");
    static bool Same(string a,string b)=>string.Equals(a.Trim().Trim('"').TrimEnd('\\'),b.Trim().Trim('"').TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,UIntPtr wp,string lp,uint flags,uint timeout,out UIntPtr result);
    internal static void ChangePath(bool add)
    {
        using var key=Registry.CurrentUser.CreateSubKey("Environment");
        var old=key.GetValue("Path","",RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var entries=old.Split(';').ToList();
        var managed=File.Exists(PathMarker)?JsonSerializer.Deserialize<string>(File.ReadAllText(PathMarker)):null;
        if(add)
        {
            if(!File.Exists(Path.Combine(Program.SupportDir,"wintools-cli.exe")))throw new FileNotFoundException("wintools-cli.exe がありません。");
            if(managed!=null)entries.RemoveAll(x=>Same(x,managed));
            if(entries.Any(x=>Same(x,Program.SupportDir)))return; // existing user entry is not ours
            entries.Add(Program.SupportDir);
            NativeSettings.Atomic(PathMarker,JsonSerializer.Serialize(Program.SupportDir));
        }
        else
        {
            if(managed==null)return;
            entries.RemoveAll(x=>Same(x,managed));
        }
        var kind=key.GetValueNames().Contains("Path",StringComparer.OrdinalIgnoreCase)?key.GetValueKind("Path"):RegistryValueKind.ExpandString;
        key.SetValue("Path",string.Join(';',entries),kind);
        if(!add)File.Delete(PathMarker);
        SendMessageTimeout(new IntPtr(0xffff),0x1a,UIntPtr.Zero,"Environment",2,1000,out _);
    }
    internal static void ShowMcp(Launcher owner)
    {
        var cfg=McpPolicy.Load();
        using var d=new Form{Text="MCP連携",Width=750,Height=760,StartPosition=FormStartPosition.CenterParent};
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};
        d.Controls.Add(panel);
        var enabled=new CheckBox{Text="MCPを有効にする",Checked=cfg.Enabled,AutoSize=true};
        var ro=new CheckBox{Text="読み取り専用（推奨）",Checked=cfg.ReadOnly,AutoSize=true};
        panel.Controls.AddRange([enabled,ro,NativeUi.Description("公開する機能（変更後はMCPクライアントを再起動）")]);
        var features=new CheckedListBox{Width=650,Height=185,CheckOnClick=true};
        foreach(var s in CommandRegistry.All.Where(x=>x.Mcp))features.Items.Add(s.Id,cfg.Features.Contains(s.Id));
        panel.Controls.Add(features);
        panel.Controls.Add(NativeUi.Description("許可するローカルデータフォルダ（絶対パス、1行1件）"));
        var roots=new TextBox{Multiline=true,Width=650,Height=100,ScrollBars=ScrollBars.Vertical,Text=string.Join(Environment.NewLine,cfg.Roots)};
        panel.Controls.Add(roots);
        panel.Controls.Add(NativeUi.Description("実行を許可する登録済みEXE（読み取り専用時は実行不可）。EXEは現在のユーザー権限で動作します。"));
        var tools=new CheckedListBox{Width=650,Height=100,CheckOnClick=true};
        var approvals=new List<string>();
        foreach(var t in Catalog.Read(null).Where(x=>x.Kind=="CustomTool"))
        {
            try { var approval=McpPolicy.Approval(t); approvals.Add(approval);tools.Items.Add(t.Name+" — "+t.Path,cfg.ApprovedTools.Contains(approval,StringComparer.OrdinalIgnoreCase)); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        }
        panel.Controls.Add(tools);
        void Action(string name,Action work)=>panel.Controls.Add(Launcher.Button(name,()=>{try{work();}catch(Exception e){MessageBox.Show(d,e.Message,"MCP連携");}}));
        Action("保存",()=>{
            var next=new McpPolicy{Enabled=enabled.Checked,ReadOnly=ro.Checked,
                Features=features.CheckedItems.Cast<string>().ToArray(),
                Roots=roots.Lines.Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>McpPolicy.ValidateRoot(x.Trim())).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                ApprovedTools=tools.CheckedIndices.Cast<int>().Select(i=>approvals[i]).ToArray()};
            if(next.Enabled&&!next.ReadOnly && MessageBox.Show(d,"書き込み・EXE実行は信頼できるクライアントとデータに限定してください。続行しますか？","MCP",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            NativeSettings.Atomic(McpPolicy.SettingsPath,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));
            MessageBox.Show(d,"保存しました。MCPクライアントを再起動してください。");
        });
        Action("クライアント設定JSONをコピー",()=>{
            var exe=Path.Combine(Program.SupportDir,"wintools-mcp.exe");
            if(!File.Exists(exe))throw new FileNotFoundException(exe);
            Clipboard.SetText(JsonSerializer.Serialize(new { mcpServers=new { wintools=new { command=exe,args=Array.Empty<string>() } } },new JsonSerializerOptions{WriteIndented=true}));
        });
        Action("操作ログを開く",()=>{if(File.Exists(McpPolicy.AuditPath))Program.Open(McpPolicy.AuditPath);else MessageBox.Show(d,"操作ログはまだありません。");});
        owner.Theme(d);NativeUi.FitToScreen(d,owner);d.ShowDialog(owner);
    }
}
