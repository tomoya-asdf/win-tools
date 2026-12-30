using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinTools;

// A memo has its own identity, independent of its window or workspace. The original
// Workspace.Memo remains the default memo, so old installations require no migration.
sealed class WorkspaceMemoWindow : Form
{
    sealed record MemoKey(Guid Workspace, Guid Note);
    sealed record Note(Guid Id,string Title,string Text);
    sealed record Session(Rectangle Bounds,bool TopMost,Guid[]? Tabs,Guid? Selected, MemoKey[]? Notes=null,MemoKey? SelectedNote=null);
    static readonly List<WorkspaceMemoWindow> Windows=[];
    static string StatePath=>Path.Combine(Program.UserDir,"WorkspaceMemoWindows.json");
    static string NotesPath(Guid workspace)=>Path.Combine(Program.UserDir,"WorkspaceNotes",workspace.ToString("N")+".json");
    static bool stopping,voiceConsent;
    static readonly HashSet<Guid> restoring=[];
    static readonly HashSet<Guid> suspended=[];
    readonly Guid workspaceId;
    static string WorkspaceStatePath(Guid id)=>Path.Combine(Program.UserDir,"WorkspaceMemoSessions",id.ToString("N")+".json");
    readonly TabControl tabs=new(){Dock=DockStyle.Fill,ShowToolTips=true};
    readonly ToolStripLabel status=new(){Text="自動保存"};
    readonly Dictionary<MemoKey,TextBox> editors=[];
    readonly HashSet<MemoKey> dirty=[];
    readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    static List<Note> ReadNotes(Guid workspace)=>File.Exists(NotesPath(workspace))
        ? JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(NotesPath(workspace)))??[] : [];
    static void SaveNotes(Guid workspace,List<Note> notes)=>AtomicFile.Write(NotesPath(workspace),JsonSerializer.Serialize(notes));
    WorkspaceMemoWindow(Guid workspaceId,Session? state=null)
    {
        this.workspaceId=workspaceId;
        Text="ワークスペースのメモ";FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=true;KeyPreview=true;
        Padding=new Padding(5);Font=new Font("Yu Gothic UI",10);Size=new Size(680,380);MinimumSize=new Size(330,200);StartPosition=FormStartPosition.CenterScreen;
        var bar=new ToolStrip{Dock=DockStyle.Top,GripStyle=ToolStripGripStyle.Hidden,Padding=new Padding(0),LayoutStyle=ToolStripLayoutStyle.HorizontalStackWithOverflow,CanOverflow=true};
        var pick=new ToolStripComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AutoSize=false,Width=130,ToolTipText="このメモが属するワークスペース"};
        Guid? Picked()=>pick.SelectedItem is WorkspaceStore.Workspace w?w.Id:null;
        void Reload(){var selected=Picked();pick.Items.Clear();foreach(var w in WorkspaceStore.Read().Where(x=>x.Id==workspaceId))pick.Items.Add(w);pick.ComboBox.DisplayMember=nameof(WorkspaceStore.Workspace.Name);if(pick.Items.Count>0)pick.SelectedIndex=Math.Max(0,pick.Items.Cast<WorkspaceStore.Workspace>().ToList().FindIndex(x=>x.Id==selected));}
        pick.DropDown+=(_,_)=>Guard(Reload);Reload();bar.Items.Add(pick);
        var registered=new ToolStripDropDownButton("メモ"){ToolTipText="保存済みメモを開く"};
        registered.DropDownItems.Add("読み込み中…");
        registered.DropDownOpening+=(_,_)=>Guard(()=>{
            foreach(ToolStripItem item in registered.DropDownItems.Cast<ToolStripItem>().ToArray()){registered.DropDownItems.Remove(item);item.Dispose();}
            if(Picked() is not Guid id)return;
            registered.DropDownItems.Add("既定メモ",null,(_,_)=>Guard(()=>OpenKey(new(id,Guid.Empty),this)));
            foreach(var note in ReadNotes(id))registered.DropDownItems.Add(note.Title,null,(_,_)=>Guard(()=>OpenKey(new(id,note.Id),this)));
            NativeUi.StyleMenu(registered.DropDown,NativeUi.ActiveTheme ?? new Palette().Colors);
        });bar.Items.Add(registered);
        ToolStripButton Button(string label,string tip,Action action){var button=new ToolStripButton(label){ToolTipText=tip};button.Click+=(_,_)=>Guard(action);bar.Items.Add(button);return button;}
        void NewNote(bool separate){if(Picked() is not Guid id)return;var notes=ReadNotes(id);string title="メモ "+(notes.Count+1);var note=new Note(Guid.NewGuid(),title,"");notes.Add(note);SaveNotes(id,notes);OpenKey(new(id,note.Id),separate?null:this,separate);}
        Button("＋","新規メモをタブに追加",()=>NewNote(false));
        Button("新規窓","同じワークスペースに独立メモを追加",()=>NewNote(true));
        Button("タブ×","選択タブを閉じる（メモは保存）",()=>{if(tabs.SelectedTab?.Tag is MemoKey key&&Flush()){var page=tabs.SelectedTab;editors.Remove(key);tabs.TabPages.Remove(page);page.Dispose();if(editors.Count==0)Close();else SaveSession(workspaceId);}});
        Button("音声","Windows 音声入力（マイク・オンライン）",StartDictation);
        var options=new ToolStripDropDownButton("⋯"){ToolTipText="メモの設定"};bar.Items.Add(options);
        options.DropDownItems.Add("選択タブを別ウィンドウへ",null,(_,_)=>Guard(MoveTab));
        options.DropDownItems.Add("メモ名を変更",null,(_,_)=>Guard(Rename));
        options.DropDownItems.Add("Windows の入力デバイス設定",null,(_,_)=>Guard(()=>Program.Open("ms-settings:sound")));
        var pin=options.DropDownItems.Add("最前面") as ToolStripMenuItem;TopMost=state?.TopMost??false;
        if(pin!=null){pin.CheckOnClick=true;pin.Checked=TopMost;pin.CheckedChanged+=(_,_)=>{TopMost=pin.Checked;SaveSession(workspaceId);};}
        var close=Button("×","ウィンドウを閉じる",Close);close.Alignment=ToolStripItemAlignment.Right;close.Overflow=ToolStripItemOverflow.Never;
        status.Overflow=ToolStripItemOverflow.AsNeeded;bar.Items.Add(status);
        tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
        tabs.DrawItem += (_, e) => NativeUi.DrawTab(tabs, e, NativeUi.ActiveTheme?.Dark ?? false);
        Controls.Add(tabs);Controls.Add(bar);
        bar.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left&&bar.GetItemAt(e.Location)==null){ReleaseCapture();SendMessage(Handle,0xA1,(nint)2,0);}};
        timer.Tick+=(_,_)=>{timer.Stop();if(!Flush())timer.Start();SaveSession(workspaceId);};
        void Queue(){timer.Stop();timer.Start();}Move+=(_,_)=>Queue();Resize+=(_,_)=>Queue();tabs.SelectedIndexChanged+=(_,_)=>{if(tabs.SelectedTab?.Tag is MemoKey key){for(int i=0;i<pick.Items.Count;i++)if(pick.Items[i] is WorkspaceStore.Workspace w&&w.Id==key.Workspace){pick.SelectedIndex=i;break;}}Queue();};
        FormClosing+=(_,e)=>{
            if(e.CloseReason is CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall)
            {if(!stopping&&!PrepareExit())e.Cancel=true;return;}
            if(!Flush()){e.Cancel=true;MessageBox.Show(this,"メモを保存できないため終了を中止しました。","メモ");return;}
            if(!suspended.Contains(workspaceId)&&!stopping&&!restoring.Contains(workspaceId))
                try{WriteSession(workspaceId,this);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){e.Cancel=true;MessageBox.Show(this,error.Message,"メモの終了状態を保存できません");}
        };
        FormClosed+=(_,_)=>{Windows.Remove(this);SaveSession(workspaceId);};Disposed+=(_,_)=>timer.Dispose();
        NativeUi.Apply(this,NativeUi.ActiveTheme?.Dark ?? false);NativeUi.FitToScreen(this);
        if(state==null)NativeUi.RememberWindow(this,"WorkspaceMemo.LastWindow");
        if(state!=null){StartPosition=FormStartPosition.Manual;Bounds=state.Bounds;NativeUi.KeepInArea(this,Screen.FromRectangle(Bounds).WorkingArea);}
        Windows.Add(this);
    }
    void Guard(Action action){try{action();}catch(Exception e){MessageBox.Show(this,e.Message,"メモ",MessageBoxButtons.OK,MessageBoxIcon.Error);}}
    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern nint SendMessage(nint hwnd,int msg,nint w,nint l);
    [DllImport("user32.dll")]static extern void keybd_event(byte vk,byte scan,uint flags,nuint extra);
    void StartDictation()
    {
        if(tabs.SelectedTab?.Tag is not MemoKey key||!editors.TryGetValue(key,out var input))return;
        if(!voiceConsent)
        {
            if(MessageBox.Show(this,"Windows 標準のオンライン音声入力（Win+H）を開きます。音声は Microsoft のサービスで処理されます。機密情報を入力する場合は所属組織の規則を確認してください。\n\nマイク入力のみ対応します。続行しますか？","音声入力",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            voiceConsent=true;
        }
        Activate();input.Focus();
        if(!input.Focused)throw new InvalidOperationException("メモにフォーカスできません。メモ本文を選択して Win+H を押してください。");
        // Invoke the documented OS dictation shortcut. No recording or cloud API key is stored by WinTools.
        keybd_event(0x5B,0,0,0);keybd_event(0x48,0,0,0);keybd_event(0x48,0,2,0);keybd_event(0x5B,0,2,0);
        status.Text="Win+H / マイク";
    }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);if(m.Msg!=0x84||m.Result!=(nint)1)return;
        var p=PointToClient(new Point(unchecked((short)((long)m.LParam&0xffff)),unchecked((short)(((long)m.LParam>>16)&0xffff))));
        int edge=Math.Max(5,DeviceDpi*6/96);bool l=p.X<edge,r=p.X>=Width-edge,t=p.Y<edge,b=p.Y>=Height-edge;
        int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:1;m.Result=(nint)hit;
    }
    void Add(WorkspaceStore.Workspace workspace,MemoKey key,Note? note)
    {
        var title=note==null?workspace.Name:workspace.Name+" / "+note.Title;
        var page=new TabPage(title){Tag=key,ToolTipText=title};
        var input=new TextBox{Dock=DockStyle.Fill,Multiline=true,AcceptsReturn=true,ScrollBars=ScrollBars.Vertical,MaxLength=1048576,Text=note?.Text??workspace.Memo??""};
        input.TextChanged+=(_,_)=>{dirty.Add(key);status.Text="保存中…";timer.Stop();timer.Start();};
        page.Controls.Add(input);editors.Add(key,input);tabs.TabPages.Add(page);tabs.SelectedTab=page;NativeUi.Apply(page,NativeUi.ActiveTheme?.Dark ?? false);
    }
    bool Flush()
    {
        foreach(var key in dirty.ToArray())try{
            if(key.Note==Guid.Empty)WorkspaceStore.SaveMemo(key.Workspace,editors[key].Text);
            else{var notes=ReadNotes(key.Workspace);int i=notes.FindIndex(x=>x.Id==key.Note);if(i<0)throw new InvalidOperationException("メモが見つかりません。");notes[i]=notes[i] with {Text=editors[key].Text};SaveNotes(key.Workspace,notes);}
            dirty.Remove(key);
        }catch(Exception e){status.Text="保存失敗";status.ToolTipText=e.Message;return false;}
        status.Text="自動保存";status.ToolTipText="メモはローカルに平文で保存されます。";return true;
    }
    void MoveTab()
    {
        if(tabs.SelectedTab?.Tag is not MemoKey key||!Flush())return;
        var page=tabs.SelectedTab;editors.Remove(key);tabs.TabPages.Remove(page);page.Dispose();
        OpenKey(key,null,true);if(editors.Count==0)Close();else SaveSession(workspaceId);
    }
    void Rename()
    {
        if(tabs.SelectedTab?.Tag is not MemoKey key||key.Note==Guid.Empty){MessageBox.Show(this,"既定メモ名はワークスペース名です。");return;}
        var notes=ReadNotes(key.Workspace);int i=notes.FindIndex(x=>x.Id==key.Note);if(i<0)return;
        using var dialog=new Form{Text="メモ名",ClientSize=new Size(360,85),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var input=new TextBox{Dock=DockStyle.Top,Text=notes[i].Title,MaxLength=100};var ok=new Button{Text="保存",Dock=DockStyle.Bottom,DialogResult=DialogResult.OK};dialog.Controls.Add(input);dialog.Controls.Add(ok);dialog.AcceptButton=ok;
        NativeUi.Apply(dialog, NativeUi.ActiveTheme?.Dark ?? false);
        if(dialog.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(input.Text))return;
        notes=ReadNotes(key.Workspace);i=notes.FindIndex(x=>x.Id==key.Note);if(i<0)return;
        notes[i]=notes[i] with {Title=input.Text.Trim()};SaveNotes(key.Workspace,notes);
        var w=WorkspaceStore.Read().FirstOrDefault(x=>x.Id==key.Workspace);tabs.SelectedTab.Text=(w?.Name??"")+" / "+notes[i].Title;tabs.SelectedTab.ToolTipText=tabs.SelectedTab.Text;
    }
    internal static void Open(Guid id)=>OpenKey(new(id,Guid.Empty));
    static void OpenKey(MemoKey key,WorkspaceMemoWindow? target=null,bool separate=false)
    {
        var workspace=WorkspaceStore.Read().FirstOrDefault(x=>x.Id==key.Workspace)??throw new InvalidOperationException("ワークスペースが見つかりません。");
        Note? note=key.Note==Guid.Empty?null:ReadNotes(key.Workspace).FirstOrDefault(x=>x.Id==key.Note)??throw new InvalidOperationException("メモが見つかりません。");
        var window=Windows.FirstOrDefault(x=>x.editors.ContainsKey(key));
        if(window==null){window=(target?.workspaceId==key.Workspace?target:null)??(separate?null:Windows.FirstOrDefault(x=>x.workspaceId==key.Workspace))??new WorkspaceMemoWindow(key.Workspace);window.Add(workspace,key,note);}
        window.tabs.SelectedTab=window.tabs.TabPages.Cast<TabPage>().First(x=>Equals(x.Tag,key));window.Show();window.Activate();SaveSession(key.Workspace);
        if(WorkspaceCard.MemoDesktop(key.Workspace) is Guid desktop)_=PlaceManual(window,desktop);
    }
    static async Task PlaceManual(WorkspaceMemoWindow window,Guid desktop)
    {
        try{await Place(window,desktop);}
        catch(Exception e){if(!window.IsDisposed){window.status.Text="デスクトップ移動失敗";window.status.ToolTipText=e.Message;}}
    }
    static async Task Place(WorkspaceMemoWindow window,Guid desktop)
    {
        bool moved=false;
        for(int i=0;i<40&&!window.IsDisposed;i++){
            if(WorkspaceDesktop.TryId(window.Handle,out var actual)){
                if(actual==desktop)return;
                if(!moved){WorkspaceDesktop.MoveOwnWindow(window.Handle,desktop);moved=true;}
            }
            await Task.Delay(100);
        }
        if(!window.IsDisposed)throw new InvalidOperationException("メモの仮想デスクトップ所属を確認できませんでした。");
    }
    static Session[] Snapshot(Guid id,WorkspaceMemoWindow? excluding=null)=>Windows.Where(x=>x!=excluding&&x.workspaceId==id&&x.editors.Count>0).Select(x=>new Session(
        x.WindowState==FormWindowState.Normal?x.Bounds:x.RestoreBounds,x.TopMost,null,null,
        x.tabs.TabPages.Cast<TabPage>().Select(p=>(MemoKey)p.Tag!).ToArray(),x.tabs.SelectedTab?.Tag as MemoKey)).ToArray();
    static void WriteSession(Guid id,WorkspaceMemoWindow? excluding=null)=>AtomicFile.Write(WorkspaceStatePath(id),JsonSerializer.Serialize(Snapshot(id,excluding)));
    static void SaveSession(Guid id)
    {
        if(restoring.Contains(id)||stopping||suspended.Contains(id))return;
        try{WriteSession(id);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);}
    }
    static MemoKey[] Keys(Session state)=>state.Notes??(state.Tabs??[]).Select(id=>new MemoKey(id,Guid.Empty)).ToArray();
    static Session[] ReadSession(Guid id)
    {
        // The v2.11.7 file may contain tabs from several workspaces. Import only the requested workspace.
        string path=WorkspaceStatePath(id);if(!File.Exists(path))path=StatePath;
        if(!File.Exists(path))return [];
        return (JsonSerializer.Deserialize<Session[]>(File.ReadAllText(path))??[]).Where(x=>Keys(x).Any(k=>k.Workspace==id)).ToArray();
    }
    internal static async Task Restore(Guid id,Guid desktop)
    {
        var workspace=WorkspaceStore.Read().FirstOrDefault(x=>x.Id==id);if(workspace==null)return;
        // Existing memo windows may have been opened from management before the workspace started.
        // Move only our own windows, and never open duplicate memo tabs.
        if(!restoring.Add(id))return;
        try{
            var states=ReadSession(id);
            foreach(var state in states){
                WorkspaceMemoWindow? window=null;
                foreach(var key in Keys(state).Where(k=>k.Workspace==id).Distinct()){
                    if(Windows.Any(x=>x.editors.ContainsKey(key)))continue;
                    var note=key.Note==Guid.Empty?null:ReadNotes(id).FirstOrDefault(x=>x.Id==key.Note);if(key.Note!=Guid.Empty&&note==null)continue;
                    window??=new WorkspaceMemoWindow(id,state);window.Add(workspace,key,note);
                }
                if(window==null)continue;
                var selected=state.SelectedNote??(state.Selected is Guid old?new MemoKey(old,Guid.Empty):null);
                window.tabs.SelectedTab=window.tabs.TabPages.Cast<TabPage>().FirstOrDefault(p=>Equals(p.Tag,selected))??window.tabs.SelectedTab;window.Show();
            }
            foreach(var window in Windows.Where(x=>x.workspaceId==id).ToArray())await Place(window,desktop);
            WriteSession(id); // also records an explicit empty state, so legacy tabs do not return later
        }finally{restoring.Remove(id);}
    }
    internal static void Checkpoint(Guid id)
    {
        var windows=Windows.Where(x=>x.workspaceId==id).ToArray();
        if(windows.Length==0)return; // retain a previous stop snapshot when retrying a failed shutdown
        if(windows.Any(w=>!w.Flush()))throw new IOException("メモを保存できないためワークスペースを終了できません。");
        WriteSession(id);
    }
    internal static void Suspend(Guid id)
    {
        var windows=Windows.Where(x=>x.workspaceId==id).ToArray();
        Checkpoint(id); // fail before closing anything if persistence failed
        suspended.Add(id);
        try{foreach(var window in windows)window.Close();if(windows.Any(w=>!w.IsDisposed))throw new IOException("メモを閉じられませんでした。");}
        finally{suspended.Remove(id);}
    }
    internal static bool PrepareExit()
    {
        if(Windows.Any(w=>!w.Flush()))return false;
        try{foreach(var id in Windows.Select(w=>w.workspaceId).Distinct())WriteSession(id);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);return false;}
        stopping=true;return true;
    }
}
