using System.Text.Json;

namespace WinTools;

// One editor per workspace, modeless, independent of workspace management dialogs.
sealed class WorkspaceMemoWindow : Form
{
    sealed record Session(Rectangle Bounds,bool TopMost,Guid[] Tabs,Guid? Selected);
    static readonly List<WorkspaceMemoWindow> Windows=[];
    static string StatePath=>Path.Combine(Program.UserDir,"WorkspaceMemoWindows.json");
    static bool restoring,stopping;
    readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    readonly Label status=new(){AutoSize=true};
    readonly Dictionary<Guid,TextBox> editors=[];
    readonly HashSet<Guid> dirty=[];
    readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    WorkspaceMemoWindow(Session? state=null)
    {
        Text="ワークスペースのメモ";FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=true;KeyPreview=true;
        Padding=new Padding(7);Font=new Font("Yu Gothic UI",10);Size=new Size(640,380);MinimumSize=new Size(330,200);StartPosition=FormStartPosition.CenterScreen;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        var pick=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=155,DisplayMember=nameof(Workspaces.Workspace.Name)};
        void Reload(){pick.DataSource=Workspaces.Read().OrderBy(x=>x.Name).ToArray();}
        pick.DropDown+=(_,_)=>Reload();Reload();
        bar.Controls.Add(pick);
        bar.Controls.Add(NativeUi.Button("＋タブ",()=>{if(pick.SelectedItem is Workspaces.Workspace w)Open(w.Id,this);}));
        bar.Controls.Add(NativeUi.Button("新規窓",()=>{var next=pick.SelectedItem is Workspaces.Workspace selected && Windows.All(x=>!x.editors.ContainsKey(selected.Id))?selected:Workspaces.Read().FirstOrDefault(w=>Windows.All(x=>!x.editors.ContainsKey(w.Id)));if(next!=null)Open(next.Id,new WorkspaceMemoWindow());else status.Text="未表示のワークスペースがありません。";}));
        bar.Controls.Add(NativeUi.Button("タブ×",()=>{if(tabs.SelectedTab?.Tag is Guid id && Flush()){var page=tabs.SelectedTab;editors.Remove(id);tabs.TabPages.Remove(page);page.Dispose();if(editors.Count==0)Close();else SaveSession();}}));
        var pin=new CheckBox{Text="最前面",AutoSize=true,Checked=state?.TopMost??false};TopMost=pin.Checked;pin.CheckedChanged+=(_,_)=>{TopMost=pin.Checked;SaveSession();};bar.Controls.Add(pin);
        bar.Controls.Add(NativeUi.Button("×",Close));bar.Controls.Add(status);
        Controls.Add(tabs);Controls.Add(bar);
        // Borderless: drag the empty toolbar, resize from the window edges (WM_NCHITTEST).
        bar.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left){ReleaseCapture();SendMessage(Handle,0xA1,(nint)2,0);}};
        timer.Tick+=(_,_)=>{timer.Stop();if(!Flush())timer.Start();SaveSession();};
        void Queue(){timer.Stop();timer.Start();}Move+=(_,_)=>Queue();Resize+=(_,_)=>Queue();tabs.SelectedIndexChanged+=(_,_)=>Queue();
        FormClosing+=(_,e)=>{if(!Flush())e.Cancel=true;};
        FormClosed+=(_,_)=>{Windows.Remove(this);SaveSession();};Disposed+=(_,_)=>timer.Dispose();
        NativeUi.Apply(this,new Palette().Dark);NativeUi.FitToScreen(this);
        if(state==null)NativeUi.RememberWindow(this,"WorkspaceMemo.LastWindow");
        if(state!=null){StartPosition=FormStartPosition.Manual;Bounds=state.Bounds;NativeUi.KeepInArea(this,Screen.FromRectangle(Bounds).WorkingArea);}
        Windows.Add(this);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern nint SendMessage(nint hwnd,int msg,nint w,nint l);
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if(m.Msg!=0x84 || m.Result!=(nint)1)return;
        var p=PointToClient(new Point(unchecked((short)((long)m.LParam&0xffff)),unchecked((short)(((long)m.LParam>>16)&0xffff))));
        const int edge=7;bool l=p.X<edge,r=p.X>=Width-edge,t=p.Y<edge,b=p.Y>=Height-edge;
        int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:1;m.Result=(nint)hit;
    }
    void Add(Workspaces.Workspace workspace)
    {
        var page=new TabPage(workspace.Name){Tag=workspace.Id};
        var input=new TextBox{Dock=DockStyle.Fill,Multiline=true,AcceptsReturn=true,ScrollBars=ScrollBars.Vertical,MaxLength=1048576,Text=workspace.Memo??""};
        input.TextChanged+=(_,_)=>{dirty.Add(workspace.Id);status.Text="保存中…";timer.Stop();timer.Start();};
        page.Controls.Add(input);editors.Add(workspace.Id,input);tabs.TabPages.Add(page);tabs.SelectedTab=page;NativeUi.Apply(page,new Palette().Dark);
    }
    bool Flush()
    {
        foreach(var id in dirty.ToArray())try{Workspaces.SaveMemo(id,editors[id].Text);dirty.Remove(id);}catch(Exception e){status.Text="保存失敗: "+e.Message;return false;}
        status.Text="自動保存・平文";return true;
    }
    internal static void Open(Guid id,WorkspaceMemoWindow? target=null)
    {
        var workspace=Workspaces.Read().FirstOrDefault(x=>x.Id==id)??throw new InvalidOperationException("ワークスペースが見つかりません。");
        var window=Windows.FirstOrDefault(x=>x.editors.ContainsKey(id));
        if(window==null){window=target??Windows.FirstOrDefault()??new WorkspaceMemoWindow();window.Add(workspace);}
        window.tabs.SelectedTab=window.tabs.TabPages.Cast<TabPage>().First(x=>Equals(x.Tag,id));window.Show();window.Activate();SaveSession();
    }
    static void SaveSession()
    {
        if(restoring||stopping)return;
        try{AtomicFile.Write(StatePath,JsonSerializer.Serialize(Windows.Where(x=>x.editors.Count>0).Select(x=>new Session(x.Bounds,x.TopMost,x.tabs.TabPages.Cast<TabPage>().Select(p=>(Guid)p.Tag!).ToArray(),x.tabs.SelectedTab?.Tag as Guid?))));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);}
    }
    internal static void Restore()
    {
        restoring=true;
        try{if(!File.Exists(StatePath))return;var workspaces=Workspaces.Read();foreach(var state in JsonSerializer.Deserialize<Session[]>(File.ReadAllText(StatePath))??[]){var existing=state.Tabs.Where(id=>Windows.All(w=>!w.editors.ContainsKey(id))).Select(id=>workspaces.FirstOrDefault(w=>w.Id==id)).OfType<Workspaces.Workspace>().ToArray();if(existing.Length==0)continue;var window=new WorkspaceMemoWindow(state);foreach(var w in existing)window.Add(w);if(state.Selected is Guid id)window.tabs.SelectedTab=window.tabs.TabPages.Cast<TabPage>().FirstOrDefault(p=>Equals(p.Tag,id))??window.tabs.SelectedTab;window.Show();}}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){System.Diagnostics.Trace.WriteLine(e.Message);}
        finally{restoring=false;}
    }
    internal static bool PrepareExit(){if(Windows.Any(w=>!w.Flush()))return false;SaveSession();stopping=true;return true;}
}
