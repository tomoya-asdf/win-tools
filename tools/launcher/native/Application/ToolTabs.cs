using System.Text.Json;

namespace WinTools;

// Each WinTools view has one content instance. Moving it between a tab and a window
// preserves selection, running monitors, clipboard subscriptions and unsaved edits.
sealed class ToolTabs : IDisposable
{
    internal static readonly string[] DefaultKinds = ["FilesSearch","GrepSearch","ClipboardHistory","ExecutionHistory","Settings"];
    static readonly string[] OtherKinds = ["FileInventory","SheetInventory","FolderCompare","WorkLogs","FolderLogs","TemporaryManager","FileMonitor","Ocr","CustomToolManager","SplitExplorer"];
    const string DragFormat = "WinTools.ToolTab.Kind";
    static string Store => Path.Combine(Program.UserDir,"ToolTabs.json");
    sealed record ExplorerSession(string Mode="none",Rectangle? Bounds=null,bool Maximized=false);
    internal static bool CanHost(string kind) => DefaultKinds.Contains(kind,StringComparer.Ordinal) || OtherKinds.Contains(kind,StringComparer.Ordinal);
    internal static string[] Normalize(IEnumerable<string> kinds) => kinds.Where(CanHost).Distinct(StringComparer.Ordinal).ToArray();
    sealed class View(Tool tool)
    {
        internal readonly Tool Tool = tool;
        internal readonly Panel Content = new() { Dock=DockStyle.Fill };
        internal TabPage? Tab;
        internal Form? Window, Embedded;
        internal bool Built;
    }
    readonly Launcher owner;
    readonly TabControl tabs;
    readonly TabPage search;
    readonly Dictionary<string,View> views;
    readonly string storePath;
    readonly string explorerSessionPath;
    readonly System.Windows.Forms.Timer sessionTimer=new(){Interval=300};
    ExplorerSession explorerSession=new();
    bool sessionReady;
    string[] pinned;
    bool disposing, editing;
    Point? dragStart;
    string? dragged;
    internal Panel ClipboardContent => views["ClipboardHistory"].Content;
    internal IEnumerable<Form> Windows => views.Values.Select(v=>v.Window).OfType<Form>().Where(f=>!f.IsDisposed);
    internal bool HasModalWindow => Windows.Any(f=>!f.Enabled||f.OwnedForms.Any(child=>child.Visible))||views.Values.Any(v=>v.Embedded is {Visible:true,Enabled:false});
    internal bool IsPinned(string kind) => pinned.Contains(kind,StringComparer.Ordinal);

    internal ToolTabs(Launcher owner,TabControl tabs,TabPage search,ListView list,string? layoutPath=null)
    {
        this.owner=owner;this.tabs=tabs;this.search=search;storePath=layoutPath??Store;
        explorerSessionPath=Path.Combine(Path.GetDirectoryName(storePath)!,"SplitExplorerSession.json");
        try{if(File.Exists(explorerSessionPath))explorerSession=JsonSerializer.Deserialize<ExplorerSession>(File.ReadAllText(explorerSessionPath))??new();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){System.Diagnostics.Trace.WriteLine(e.Message);}
        sessionTimer.Tick+=(_,_)=>{sessionTimer.Stop();SaveExplorerSession();};
        views=Catalog.Builtins().Where(t=>CanHost(t.Kind)).ToDictionary(t=>t.Kind,t=>new View(t),StringComparer.Ordinal);
        pinned=DefaultKinds.Where(views.ContainsKey).ToArray();
        try { if(File.Exists(storePath)) pinned=Normalize(JsonSerializer.Deserialize<string[]>(File.ReadAllText(storePath))??DefaultKinds).Where(views.ContainsKey).ToArray(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.WriteLine(e.Message); }
        foreach(string kind in pinned) AddTab(views[kind]);
        tabs.AllowDrop=list.AllowDrop=true;
        list.ItemDrag+=(_,e)=>{if(e.Item is ListViewItem {Tag:Tool tool} && CanHost(tool.Kind)) Drag(list,tool.Kind);};
        tabs.MouseDown+=(_,e)=>{dragStart=null;dragged=null;if(e.Button!=MouseButtons.Left)return;int i=HeaderAt(e.Location);if(i>0&&tabs.TabPages[i].Tag is string kind){dragStart=e.Location;dragged=kind;}};
        tabs.MouseMove+=(_,e)=>{if(e.Button!=MouseButtons.Left||dragStart is not Point start||dragged==null)return;var size=SystemInformation.DragSize;if(Math.Abs(e.X-start.X)<size.Width/2&&Math.Abs(e.Y-start.Y)<size.Height/2)return;string kind=dragged;dragStart=null;dragged=null;Drag(tabs,kind);};
        tabs.MouseUp+=(_,_)=>{dragStart=null;dragged=null;};
        tabs.DragEnter+=(_,e)=>Effect(e); tabs.DragOver+=(_,e)=>Effect(e);
        tabs.DragDrop+=(_,e)=>SafeEdit(()=>
        {
            if(Data(e) is not string kind)return;
            Point point=tabs.PointToClient(new Point(e.X,e.Y));int index=HeaderAt(point);
            if(index==0){Unpin(kind);return;}
            int position=pinned.Length;
            if(index>0){var rect=tabs.GetTabRect(index);position=index-1+(point.X>=rect.Left+rect.Width/2?1:0);}
            Pin(kind,position);
        });
        list.DragEnter+=(_,e)=>Effect(e); list.DragOver+=(_,e)=>Effect(e);
        list.DragDrop+=(_,e)=>SafeEdit(()=>{if(Data(e) is string kind)Unpin(kind);});
        var menu=new ContextMenuStrip();
        menu.Items.Add("サブウィンドウで開く",null,(_,_)=>{if(menu.Tag is string kind) _=owner.ExecuteTool(views[kind].Tool);});
        menu.Items.Add("ツール検索に戻す",null,(_,_)=>SafeEdit(()=>{if(menu.Tag is string kind)Unpin(kind);}));
        tabs.MouseUp+=(_,e)=>{if(e.Button!=MouseButtons.Right)return;int i=HeaderAt(e.Location);if(i<=0)return;menu.Tag=tabs.TabPages[i].Tag;menu.Show(tabs,e.Location);};
        tabs.Disposed+=(_,_)=>menu.Dispose();
    }
    void SafeEdit(Action action){try{action();}catch(Exception e){MessageBox.Show(owner,e.Message,"タブの編集");}}
    int HeaderAt(Point point){for(int i=0;i<tabs.TabCount;i++)if(tabs.GetTabRect(i).Contains(point))return i;return -1;}
    static void Drag(Control source,string kind){var data=new DataObject();data.SetData(DragFormat,false,kind);source.DoDragDrop(data,DragDropEffects.Move);}
    string? Data(DragEventArgs e) => e.Data?.GetDataPresent(DragFormat,false)==true && e.Data.GetData(DragFormat,false) is string kind && views.ContainsKey(kind) ? kind : null;
    void Effect(DragEventArgs e)=>e.Effect=Data(e)!=null?DragDropEffects.Move:DragDropEffects.None;

    void AddTab(View view)
    {
        view.Tab=new TabPage(view.Tool.Name){Tag=view.Tool.Kind};owner.Theme(view.Tab);tabs.TabPages.Add(view.Tab);
        if(view.Window==null)view.Tab.Controls.Add(view.Content);else Placeholder(view);
    }
    void Placeholder(View view)
    {
        if(view.Tab==null)return;
        var panel=new FlowLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(12) };
        panel.Controls.Add(Launcher.Button("サブウィンドウを表示",()=>view.Window?.Activate()));
        owner.Theme(panel);view.Tab.Controls.Add(panel);
    }
    void Restore(View view)
    {
        if(view.Tab==null)return;
        foreach(Control c in view.Tab.Controls.Cast<Control>().Where(c=>c!=view.Content).ToArray())c.Dispose();
        view.Tab.Controls.Add(view.Content);
    }
    void SetLayout(string[] next)
    {
        NativeSettings.Atomic(storePath,JsonSerializer.Serialize(next));
        string? selected=tabs.SelectedTab?.Tag as string;
        editing=true; tabs.SuspendLayout();
        try
        {
            foreach(var view in views.Values.Where(v=>v.Tab!=null).ToArray())
            {
                if(view.Content.Parent==view.Tab)view.Tab!.Controls.Remove(view.Content);
                tabs.TabPages.Remove(view.Tab!);view.Tab!.Dispose();view.Tab=null;
            }
            pinned=next;
            foreach(string kind in pinned)AddTab(views[kind]);
            tabs.SelectedTab=selected!=null&&views.TryGetValue(selected,out var viewSelected)&&viewSelected.Tab!=null?viewSelected.Tab:search;
        }
        finally{editing=false;tabs.ResumeLayout(true);}
        owner.TabLayoutChanged();
        InitSelected();
    }
    internal void Pin(string kind,int position=int.MaxValue)
    {
        if(!views.ContainsKey(kind))return;
        var next=pinned.ToList();int old=next.IndexOf(kind);
        if(old>=0){next.RemoveAt(old);if(old<position&&position!=int.MaxValue)position--;}
        next.Insert(Math.Clamp(position,0,next.Count),kind);SetLayout(next.ToArray());tabs.SelectedTab=views[kind].Tab;
    }
    internal void Unpin(string kind){if(IsPinned(kind))SetLayout(pinned.Where(x=>x!=kind).ToArray());tabs.SelectedTab=search;}
    internal void InitSelected(){if(editing)return;if(tabs.SelectedTab?.Tag is string kind&&views.TryGetValue(kind,out var view)&&view.Window==null)Build(view);SaveExplorerSession();}
    internal void RestoreExplorerSession()
    {
        if(sessionReady)return;sessionReady=true;
        if(explorerSession.Mode=="window")Open("SplitExplorer",true);
        else if(explorerSession.Mode=="tab"&&views["SplitExplorer"].Tab is { } tab){tabs.SelectedTab=tab;InitSelected();}
    }
    void SaveExplorerSession()
    {
        if(disposing||editing||!sessionReady)return;
        try
        {
            var view=views["SplitExplorer"];
            var next=explorerSession with {Mode=view.Window!=null?"window":view.Tab!=null&&tabs.SelectedTab==view.Tab?"tab":"none"};
            if(view.Window is {IsDisposed:false} window&&window.WindowState!=FormWindowState.Minimized)
                next=next with {Bounds=window.WindowState==FormWindowState.Normal?window.Bounds:window.RestoreBounds,Maximized=window.WindowState==FormWindowState.Maximized};
            if(next==explorerSession)return;
            NativeSettings.Atomic(explorerSessionPath,JsonSerializer.Serialize(next));explorerSession=next;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);}
    }
    internal void Open(string kind,bool window,bool show=true)
    {
        if(!views.TryGetValue(kind,out var view))return;
        if(!window&&view.Tab!=null){tabs.SelectedTab=view.Tab;InitSelected();if(view.Window!=null)view.Window.Activate();else owner.Reveal();return;}
        Build(view);
        if(view.Window is {IsDisposed:false} existing){if(existing.WindowState==FormWindowState.Minimized)existing.WindowState=FormWindowState.Normal;existing.Show();existing.Activate();return;}
        var form=new Form { Text=view.Tool.Name, Icon=Program.AppIcon.Value, Font=owner.Font, StartPosition=FormStartPosition.CenterScreen,
            ClientSize=new Size(1100,720), MinimumSize=new Size(520,360), KeyPreview=true, ShowInTaskbar=true };
        if(kind=="SplitExplorer")form.ClientSize=new Size(1280,820);
        NativeUi.Apply(form,owner.DarkTheme);
        view.Window=form;
        form.Controls.Add(view.Content);
        Placeholder(view);
        form.FormClosing+=(_,e)=>{if(!disposing&&!CheckClose(view))e.Cancel=true;};
        form.FormClosed+=(_,_)=>{
            if(view.Content.Parent==form)form.Controls.Remove(view.Content);view.Window=null;
            if(disposing)return;
            if(view.Tab!=null)Restore(view);
            else if(view.Tool.Kind!="ClipboardHistory")
            {
                foreach(Control child in view.Content.Controls.Cast<Control>().ToArray())child.Dispose();
                view.Embedded=null;view.Built=false;
            }
            SaveExplorerSession();
        };
        form.KeyDown+=(_,e)=>{if(owner.Shortcuts.Matches(ShortcutSettings.Id.PaletteLocal,e.KeyData)){owner.ShowCommandPalette?.Invoke();e.SuppressKeyPress=true;}};
        NativeUi.FitToScreen(form,owner.Visible?owner:null);
        if(kind=="SplitExplorer")
        {
            if(explorerSession.Bounds is Rectangle bounds&&bounds.Width>=520&&bounds.Height>=360)
            {
                form.Bounds=bounds;NativeUi.KeepInArea(form,Screen.FromRectangle(bounds).WorkingArea);
                if(explorerSession.Maximized)form.WindowState=FormWindowState.Maximized;
            }
            form.Move+=(_,_)=>{sessionTimer.Stop();sessionTimer.Start();};
            form.Resize+=(_,_)=>{sessionTimer.Stop();sessionTimer.Start();};
            form.ResizeEnd+=(_,_)=>SaveExplorerSession();
        }
        if(show){form.Show();form.Activate();}else _=form.Handle;
        SaveExplorerSession();
    }
    void Build(View view)
    {
        if(view.Built)return;
        string kind=view.Tool.Kind;
        try
        {
            switch(kind)
            {
                case "FilesSearch": case "GrepSearch": view.Content.Controls.Add(new SearchPanel(owner,kind=="FilesSearch"?"files":"grep"));break;
                case "ClipboardHistory": break; // Resident owns the listener and its single view.
                case "ExecutionHistory": ExecutionHistoryPanel.Build(owner,view.Content);break;
                case "Settings": NativeSettings.Build(owner,view.Content);break;
                case "SplitExplorer": view.Content.Controls.Add(new SplitExplorerPanel(owner));break;
                default:
                    var embedded=ToolCommandRunner.CreateView(owner,kind);view.Embedded=embedded;
                    embedded.Font=owner.Font;embedded.AutoScaleMode=AutoScaleMode.Font;
                    embedded.TopLevel=false;embedded.FormBorderStyle=FormBorderStyle.None;embedded.ShowInTaskbar=false;embedded.Dock=DockStyle.Fill;embedded.MinimumSize=Size.Empty;
                    embedded.FormClosing+=(_,e)=>{bool blocked=e.Cancel;e.Cancel=true;if(!blocked){if(view.Window!=null)view.Window.BeginInvoke(view.Window.Close);else tabs.SelectedTab=search;}};
                    view.Content.Controls.Add(embedded);owner.Theme(view.Content);embedded.Show();view.Built=true;return;
            }
            owner.Theme(view.Content);view.Built=true;
        }
        catch(Exception e)
        {
            foreach(Control c in view.Content.Controls.Cast<Control>().ToArray())c.Dispose();view.Embedded=null;
            view.Built=true;view.Content.Controls.Add(NativeUi.Description(e.Message));view.Content.Controls.Add(Launcher.Button("再試行",()=>{foreach(Control c in view.Content.Controls.Cast<Control>().ToArray())c.Dispose();view.Built=false;Build(view);}));
        }
    }
    static bool CheckClose(View view)=>view.Embedded?.Tag is not Func<bool> ready||ready();
    internal bool ReadyToClose(){bool ready=true;foreach(var view in views.Values)if(!CheckClose(view))ready=false;return ready;}
    internal void ResetSearch()
    {
        foreach(string kind in DefaultKinds.Take(2))
        {
            var view=views[kind];foreach(Control c in view.Content.Controls.Cast<Control>().ToArray())c.Dispose();view.Built=false;
            if(view.Window!=null||view.Tab==tabs.SelectedTab)Build(view);
        }
    }
    internal void FocusSearch(){if(tabs.SelectedTab?.Tag is string kind&&views.TryGetValue(kind,out var view))view.Content.Controls.OfType<SearchPanel>().FirstOrDefault()?.FocusSearch();}
    internal bool Smoke()
    {
        if(!pinned.SequenceEqual(DefaultKinds))return false;
        var view=views["FolderCompare"];var content=view.Content;
        Pin(view.Tool.Kind,1);
        if(pinned[1]!=view.Tool.Kind||content.Parent!=view.Tab)return false;
        Open(view.Tool.Kind,true,show:false);
        if(content.Parent!=view.Window||view.Tab==null||view.Window==null)return false;
        view.Window.Close();
        if(view.Window!=null||content.Parent!=view.Tab)return false;
        Unpin(view.Tool.Kind);if(view.Tab!=null||content.Parent!=null)return false;
        Pin("ClipboardHistory",0);
        return pinned[0]=="ClipboardHistory"&&JsonSerializer.Deserialize<string[]>(File.ReadAllText(storePath))!.SequenceEqual(pinned);
    }
    public void Dispose(){if(disposing)return;SaveExplorerSession();disposing=true;sessionTimer.Dispose();foreach(var view in views.Values){view.Window?.Dispose();view.Content.Dispose();}}
}
