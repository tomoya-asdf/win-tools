using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

// Separate keyboard-first window; the existing launcher owns tool execution and history.
sealed class CommandPalette : Form
{
    sealed record Entry(string Name,string Search,Func<Task> Run) { public override string ToString()=>Name; }
    readonly Launcher owner;
    readonly TextBox input=new(){Dock=DockStyle.Fill,PlaceholderText="ツール名・コマンド（例：notepad, wt: search 報告書）"};
    readonly ListBox matches=new(){Dock=DockStyle.Fill,IntegralHeight=false};
    readonly Label hint=NativeUi.Description("↑↓ 選択 / Enter 実行 / Esc 閉じる / cmd: 直接 / terminal: コンソール保持 / wt: 共通コマンド");
    List<Entry> entries=[];
    bool opening,executing;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    internal CommandPalette(Launcher owner)
    {
        this.owner=owner;Text="Win Tools | コマンドパレット";Icon=Program.AppIcon.Value;AutoScaleMode=AutoScaleMode.Font;
        ShowInTaskbar=false;TopMost=true;FormBorderStyle=FormBorderStyle.None;ControlBox=false;StartPosition=FormStartPosition.Manual;
        ClientSize=new Size(680,290);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=3};
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(input,0,0);layout.Controls.Add(matches,0,1);layout.Controls.Add(hint,0,2);Controls.Add(layout);
        input.TextChanged+=(_,_)=>Filter();matches.DoubleClick+=(_,_)=>_=Execute();
        FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
        owner.StyleCommandPalette(this);
    }
    internal async Task Reveal()
    {
        if(opening||executing||IsDisposed)return;
        if(Visible){Hide();return;}
        opening=true;
        try
        {
            var tools=await Task.Run(()=>Catalog.Read(null));
            if(IsDisposed||!owner.CanOpenPalette)return;
            entries=[];
            foreach(var spec in CommandRegistry.Gui.Where(g=>g.Route is "refresh" or "custom-manage" or "workspace-manage"))
                entries.Add(new(spec.Name,spec.Keywords??"",async()=>{
                    switch(spec.Route)
                    {
                        case "refresh": NativeSettings.RequestSearchRefresh();break;
                        case "custom-manage": owner.OpenTab(0);owner.ManageCustomTools();break;
                        case "workspace-manage": owner.OpenTab(0);await Workspaces.Manage(owner);break;
                    }
                }));
            foreach(var t in tools)
                entries.Add(new(t.Name+"  ["+t.Category+"]",$"{t.Name} {t.Keywords} {t.Kind} {t.Path} {CommandRegistry.Aliases(t)}",async()=>{
                    // Dialog-based tools and workspaces need a visible owner; ordinary launchers do not.
                    if(t.Kind is "TemporaryCopy" or "TemporaryClear" or "Workspace" or "CaptureWorkspace")owner.OpenTab(0);
                    await owner.ExecuteTool(t,fromPalette:true);
                }));
            input.Clear();Filter();
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            NativeUi.FitToArea(this,area);Location=new Point(area.Left+(area.Width-Width)/2,area.Top+Math.Max(0,(area.Height-Height)/3));
            Show();
            // Reused hidden forms can retain the previous virtual desktop. Move only our own window.
            try { if(!WorkspaceDesktop.IsCurrent(Handle))WorkspaceDesktop.MoveOwnWindow(Handle,WorkspaceDesktop.Current()); }
            catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException or InvalidCastException){Trace.WriteLine(e.Message);}
            Activate();SetForegroundWindow(Handle);input.Focus();
        }
        finally{opening=false;}
    }
    void Filter()
    {
        string text=input.Text.Trim();bool terminal=text.StartsWith("terminal:",StringComparison.OrdinalIgnoreCase);bool explicitCommand=terminal||WorkspaceTargets.IsCommand(text);
        if(text.StartsWith("wt:",StringComparison.OrdinalIgnoreCase))
        {
            FilterShared(text[3..].Trim());return;
        }
        var words=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        matches.BeginUpdate();
        try
        {
            matches.Items.Clear();
            if(!explicitCommand)foreach(var entry in entries.Where(x=>words.All(w=>(x.Name+" "+x.Search).Contains(w,StringComparison.OrdinalIgnoreCase))).Take(100))matches.Items.Add(entry);
            if(text.Length>0)
            {
                string body=terminal?text[9..].Trim():explicitCommand?WorkspaceTargets.CommandBody(text):text;
                if(body.Length>0)matches.Items.Add(new Entry((terminal?"ターミナルで実行: ":"コマンド実行: ")+body,"",()=>{
                    var start=WorkspaceTargets.CommandStartInfo("cmd: "+body);
                    if(terminal)start.Arguments="/d /s /k \""+body+"\"";
                    using var process=Process.Start(start)??throw new IOException("コマンドを起動できません。");return Task.CompletedTask;
                }));
            }
            if(matches.Items.Count>0)matches.SelectedIndex=0;
        }
        finally{matches.EndUpdate();}
    }
    void FilterShared(string command)
    {
        matches.BeginUpdate();
        try
        {
            matches.Items.Clear();
            foreach(var spec in CommandRegistry.All.Where(s=>s.Id.StartsWith(command,StringComparison.OrdinalIgnoreCase) ||
                command.Equals(s.Id,StringComparison.OrdinalIgnoreCase) || command.StartsWith(s.Id+" ",StringComparison.OrdinalIgnoreCase)))
            {
                matches.Items.Add(new Entry(spec.Usage,"",async()=>{
                    string body=command;
                    // Prompt for missing arguments instead of launching a shell.
                    if(body.Length<spec.Id.Length || !body.StartsWith(spec.Id,StringComparison.OrdinalIgnoreCase))body=spec.Id;
                    string[] arguments=CommandLine.Split(body);
                    int required=spec.MinArgs;
                    if(arguments.Length<spec.Id.Split(' ').Length+required)
                    {
                        using var ask=new Form{Text=spec.Usage,Width=680,Height=160,StartPosition=FormStartPosition.CenterScreen};
                        var field=new TextBox{Dock=DockStyle.Top,Text=body};
                        var ok=Launcher.Button("実行",()=>ask.DialogResult=DialogResult.OK);ok.Dock=DockStyle.Bottom;
                        ask.Controls.Add(field);ask.Controls.Add(ok);ask.AcceptButton=ok;owner.Theme(ask);
                        if(ask.ShowDialog()!=DialogResult.OK)return;
                        arguments=CommandLine.Split(field.Text);
                    }
                    var parsed=CommandLine.Parse(arguments);
                    // Palette is an interactive local surface, not MCP. Output file option remains CLI-only.
                    if(parsed.Output!=null)throw new ArgumentException("--output はCLIで指定してください。");
                    using var cancel=new CancellationTokenSource();
                    using var resultForm=new Form{Text=parsed.Spec.Id,Width=900,Height=650,StartPosition=FormStartPosition.CenterScreen};
                    var resultText=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Text="実行中…"};
                    resultForm.Controls.Add(resultText);owner.Theme(resultForm);
                    resultForm.FormClosed+=(_,_)=>cancel.Cancel();
                    resultForm.Show();
                    try
                    {
                        var result=await Task.Run(()=>CommandRegistry.Execute(parsed.Spec.Id,parsed.Args,false,cancel.Token));
                        if(!resultForm.IsDisposed)resultText.Text=System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
                    }
                    catch(Exception e){if(!resultForm.IsDisposed)resultText.Text=e.Message;}
                    if(!resultForm.IsDisposed)
                    {
                        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        resultForm.FormClosed+=(_,_)=>closed.TrySetResult(true);
                        await closed.Task;
                    }
                }));
            }
            if(matches.Items.Count>0)matches.SelectedIndex=0;
        }
        finally{matches.EndUpdate();}
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(keyData==Keys.Escape){Hide();return true;}
        if(keyData==Keys.Enter){_=Execute();return true;}
        if((keyData is Keys.Up or Keys.Down) && matches.Items.Count>0){matches.SelectedIndex=Math.Clamp(matches.SelectedIndex+(keyData==Keys.Down?1:-1),0,matches.Items.Count-1);return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }
    async Task Execute()
    {
        if(executing||!owner.CanOpenPalette||matches.SelectedItem is not Entry entry)return;
        executing=true;Hide();
        try{await entry.Run();}
        catch(Exception e){MessageBox.Show(e.Message,"Win Tools | コマンドパレット");}
        finally{executing=false;}
    }
}
