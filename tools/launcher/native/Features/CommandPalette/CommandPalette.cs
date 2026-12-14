using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

// Separate keyboard-first window; the existing launcher owns tool execution and history.
sealed class CommandPalette : Form
{
    sealed record Entry(string Name,string Search,Func<Task> Run) { public override string ToString()=>Name; }
    readonly Launcher owner;
    readonly TextBox input=new(){Dock=DockStyle.Fill,PlaceholderText="ツール名・コマンド（例：notepad, cmd: dir）"};
    readonly ListBox matches=new(){Dock=DockStyle.Fill,IntegralHeight=false};
    readonly Label hint=NativeUi.Description("↑↓ 選択 / Enter 実行 / Esc 閉じる / cmd: 直接 / terminal: コンソール保持");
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
            void Add(string name,string alias,Action action)=>entries.Add(new(name,alias,()=>{action();return Task.CompletedTask;}));
            string[] labels=["ツール検索","ファイル検索","Grep検索","クリップボード履歴","ツール実行履歴","設定"];
            string[] aliases=["tools","files find","grep","clipboard","history","settings"];
            for(int i=0;i<labels.Length;i++){int index=i;Add(labels[i],aliases[i],()=>owner.OpenTab(index));}
            Add("検索インデックスを更新","refresh index",NativeSettings.RequestSearchRefresh);
            entries.Add(new("作業ワークスペースの管理","workspace manage",async()=>{owner.OpenTab(5);await Workspaces.Manage(owner);}));
            foreach(var t in tools)
                entries.Add(new(t.Name+"  ["+t.Category+"]",$"{t.Name} {t.Keywords} {t.Kind} {t.Path}",async()=>{
                    // Dialog-based tools and workspaces need a visible owner; ordinary launchers do not.
                    if(t.Kind is "TemporaryCopy" or "TemporaryClear" or "TemporaryManager" or "Workspace" or "AppFolder")owner.OpenTab(0);
                    await owner.ExecuteTool(t);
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
