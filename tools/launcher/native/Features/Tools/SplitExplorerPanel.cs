using System.Text;
using System.Text.Json;

namespace WinTools;

sealed record ExplorerFolderTab(string Path,uint Mode=4);
sealed record ExplorerPaneState(ExplorerFolderTab[] Tabs,int Selected=0);
sealed record ExplorerLayout(int Columns,ExplorerPaneState[] Panes,int Active=0,Dictionary<string,double>? SplitRatios=null,bool NavigationTree=false)
{
    internal static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static ExplorerPaneState NewPane(string? path=null)=>new([new(path??Home)]);
    internal static ExplorerLayout Default()=>new(2,Enumerable.Range(0,4).Select(_=>NewPane()).ToArray());
    internal ExplorerLayout Normalize()
    {
        var panes=(Panes??[]).Where(p=>p!=null).Take(9).Select(p=>
        {
            var tabs=(p.Tabs??[]).Where(t=>t!=null&&!string.IsNullOrWhiteSpace(t.Path)).Take(12)
                .Select(t=>t with {Mode=t.Mode is >=1 and <=8?t.Mode:4}).ToArray();
            return tabs.Length==0?NewPane():new ExplorerPaneState(tabs,Math.Clamp(p.Selected,0,tabs.Length-1));
        }).ToArray();
        if(panes.Length==0)return Default();
        return this with {Columns=Math.Clamp(Columns,1,Math.Min(4,panes.Length)),Panes=panes,Active=Math.Clamp(Active,0,panes.Length-1),
            SplitRatios=(SplitRatios??[]).Where(p=>double.IsFinite(p.Value)).ToDictionary(p=>p.Key,p=>Math.Clamp(p.Value,.05,.95))};
    }
}
sealed record ExplorerSavedLayout(string Name,ExplorerLayout Layout);
sealed record ExplorerStore(ExplorerLayout Last,ExplorerSavedLayout[] Favorites)
{
    static string PathName=>Path.Combine(Program.UserDir,"SplitExplorer.json");
    internal static ExplorerStore Read(string? path=null)
    {
        path??=PathName;
        try
        {
            if(File.Exists(path)&&JsonSerializer.Deserialize<ExplorerStore>(File.ReadAllText(path),Program.Json) is {Last:{}} saved)
                return new(saved.Last.Normalize(),(saved.Favorites??[]).Where(x=>x?.Layout!=null&&!string.IsNullOrWhiteSpace(x.Name)).Select(x=>x with {Layout=x.Layout.Normalize()}).ToArray());
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){System.Diagnostics.Trace.WriteLine(e.Message);}
        return new(ExplorerLayout.Default(),[]);
    }
    internal void Save(string? path=null)
    {
        path??=PathName;Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(stream,this);stream.Flush(true);}
            File.Move(temporary,path,true);
        }
        finally{File.Delete(temporary);}
    }
}

sealed class SplitExplorerPanel : UserControl
{
    readonly Launcher owner;
    readonly Panel host=new(){Dock=DockStyle.Fill};
    readonly NumericUpDown count=new(){Minimum=1,Maximum=9,Width=45},columns=new(){Minimum=1,Maximum=4,Width=45};
    readonly CheckBox tree=new(){Text="ナビゲーション",AutoSize=true};
    readonly ComboBox favorites=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=165};
    readonly Label status=new(){AutoSize=true};
    readonly List<ExplorerPane> panes=[];
    readonly Dictionary<string,double> ratios=[];
    readonly System.Windows.Forms.Timer saveTimer=new(){Interval=1000};
    List<ExplorerSavedLayout> saved;
    int active,layoutColumns;
    bool rebuilding,disposed,layoutTree;
    string? lastSerialized;
    ExplorerLayout? pendingLayout;

    internal SplitExplorerPanel(Launcher owner)
    {
        this.owner=owner;Dock=DockStyle.Fill;
        var store=ExplorerStore.Read();saved=store.Favorites.ToList();
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(5)};
        grid.RowStyles.Add(new(SizeType.AutoSize));grid.RowStyles.Add(new(SizeType.Percent,100));grid.RowStyles.Add(new(SizeType.AutoSize));
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,Margin=new Padding(0)};
        bar.Controls.AddRange([new Label{Text="ペイン数",AutoSize=true,Anchor=AnchorStyles.Left},count,new Label{Text="列数",AutoSize=true,Anchor=AnchorStyles.Left},columns,tree,
            Launcher.Button("適用",()=>Guard(()=>ApplyLayout(Snapshot() with {Columns=(int)columns.Value,Panes=ResizePanes((int)count.Value),NavigationTree=tree.Checked}))),
            favorites,Launcher.Button("保存…",()=>Guard(SaveFavorite)),Launcher.Button("呼び出し",()=>Guard(LoadFavorite)),
            Launcher.Button("削除",()=>Guard(DeleteFavorite)),Launcher.Button("次ペインに同じ場所",()=>CopyLocationToNext()),
            Launcher.Button("キー操作",()=>MessageBox.Show(FindForm(),"Alt+← / → / ↑：戻る / 進む / 親\nCtrl+L：アドレス\nCtrl+T / W：タブ追加 / 閉じる\nCtrl+Tab / Ctrl+Shift+Tab：タブ切替\nAlt+1〜9：ペイン切替\nF5：更新\n標準のコピー・貼り付けやドラッグ＆ドロップも利用できます。","分割エクスプローラ"))]);
        grid.Controls.Add(bar,0,0);grid.Controls.Add(host,0,1);grid.Controls.Add(status,0,2);Controls.Add(grid);
        RefreshFavorites(null);pendingLayout=store.Last;
        HandleCreated+=(_,_)=>{if(pendingLayout!=null){var layout=pendingLayout;pendingLayout=null;ApplyLayout(layout);}saveTimer.Start();};
        HandleDestroyed+=(_,_)=>saveTimer.Stop();
        saveTimer.Tick+=(_,_)=>Persist();
    }
    void Guard(Action action){try{action();}catch(Exception e){status.Text=e.Message;}}
    ExplorerPaneState[] ResizePanes(int number)=>panes.Select(p=>p.Snapshot()).Take(number)
        .Concat(Enumerable.Range(0,Math.Max(0,number-panes.Count)).Select(_=>ExplorerLayout.NewPane())).ToArray();
    ExplorerLayout Snapshot()=>new(layoutColumns,panes.Select(p=>p.Snapshot()).ToArray(),active,new(ratios),layoutTree);
    void ApplyLayout(ExplorerLayout requested)
    {
        var layout=requested.Normalize();rebuilding=true;host.SuspendLayout();
        try
        {
            foreach(Control control in host.Controls.Cast<Control>().ToArray())control.Dispose();
            panes.Clear();ratios.Clear();foreach(var pair in layout.SplitRatios??[])ratios[pair.Key]=pair.Value;
            count.Value=layout.Panes.Length;columns.Value=layoutColumns=layout.Columns;tree.Checked=layoutTree=layout.NavigationTree;
            for(int i=0;i<layout.Panes.Length;i++)
            {
                int index=i;var pane=new ExplorerPane(layout.Panes[i],i,layout.NavigationTree,()=>SetActive(index),()=>Persist(),Shortcut);
                panes.Add(pane);
            }
            var rows=new List<Control>();
            for(int i=0;i<panes.Count;i+=layoutColumns)
                rows.Add(Split(panes.Skip(i).Take(layoutColumns).Cast<Control>().ToArray(),Orientation.Vertical,"row"+(i/layoutColumns)));
            host.Controls.Add(Split(rows.ToArray(),Orientation.Horizontal,"rows"));SetActive(layout.Active);
            NativeUi.Apply(host,owner.DarkTheme);foreach(var pane in panes)pane.Highlight(pane==panes[active],owner.DarkTheme);
        }
        finally{host.ResumeLayout(true);rebuilding=false;}
        Persist();
    }
    Control Split(Control[] controls,Orientation orientation,string key)
    {
        if(controls.Length==1){controls[0].Dock=DockStyle.Fill;return controls[0];}
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=orientation,SplitterWidth=6,Panel1MinSize=0,Panel2MinSize=0};
        split.Panel1.Controls.Add(controls[0]);split.Panel2.Controls.Add(Split(controls[1..],orientation,key+"-next"));
        controls[0].Dock=DockStyle.Fill;
        double ratio=ratios.GetValueOrDefault(key,1d/controls.Length);
        bool initial=false, sizing=false;
        void SizeSplit()
        {
            int length=(orientation==Orientation.Vertical?split.ClientSize.Width:split.ClientSize.Height)-split.SplitterWidth;
            if(length<20)return;
            sizing=true;
            try{split.SplitterDistance=Math.Clamp((int)Math.Round(length*ratio),0,length);initial=true;}
            finally{sizing=false;}
        }
        split.SizeChanged+=(_,_)=>SizeSplit();
        split.SplitterMoved+=(_,_)=>{if(sizing||!initial||rebuilding)return;int length=(orientation==Orientation.Vertical?split.ClientSize.Width:split.ClientSize.Height)-split.SplitterWidth;if(length>0){ratio=Math.Clamp((double)split.SplitterDistance/length,.05,.95);ratios[key]=ratio;Persist();}};
        SizeSplit();return split;
    }
    void SetActive(int index)
    {
        if(panes.Count==0)return;index=Math.Clamp(index,0,panes.Count-1);if(!rebuilding&&active==index)return;active=index;
        for(int i=0;i<panes.Count;i++)panes[i].Highlight(i==active,owner.DarkTheme);
        status.Text=$"ペイン {active+1} / {panes.Count}";Persist();
    }
    bool Shortcut(Keys key)
    {
        if((key&Keys.Modifiers)==Keys.Alt&&(key&Keys.KeyCode) is >=Keys.D1 and <=Keys.D9)
        {
            int index=(int)(key&Keys.KeyCode)-(int)Keys.D1;if(index>=panes.Count)return true;
            SetActive(index);panes[index].FocusBrowser();return true;
        }
        return false;
    }
    void CopyLocationToNext()
    {
        if(panes.Count<2)return;int next=(active+1)%panes.Count;panes[next].Navigate(panes[active].CurrentPath);SetActive(next);
    }
    void RefreshFavorites(string? name)
    {
        favorites.Items.Clear();favorites.Items.AddRange(saved.Select(x=>x.Name).Cast<object>().ToArray());
        int index=saved.FindIndex(x=>x.Name==name);favorites.SelectedIndex=index>=0?index:saved.Count>0?0:-1;
    }
    void SaveFavorite()
    {
        using var dialog=new Form{Text="エクスプローラ状態を登録",Font=Font,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(400,135)};
        var layout=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,Padding=new Padding(12)};
        var name=new TextBox{Width=345,Text=favorites.SelectedItem as string??"",PlaceholderText="登録名"};
        layout.Controls.Add(name);var save=Launcher.Button("登録",()=>{if(!string.IsNullOrWhiteSpace(name.Text))dialog.DialogResult=DialogResult.OK;});layout.Controls.Add(save);dialog.Controls.Add(layout);dialog.AcceptButton=save;
        NativeUi.Apply(dialog,owner.DarkTheme);if(dialog.ShowDialog(FindForm())!=DialogResult.OK)return;
        string title=name.Text.Trim();int old=saved.FindIndex(x=>x.Name.Equals(title,StringComparison.OrdinalIgnoreCase));
        if(old>=0&&MessageBox.Show(FindForm(),"同じ名前の状態を上書きしますか？","状態の登録",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        var entry=new ExplorerSavedLayout(title,Snapshot());if(old>=0)saved[old]=entry;else saved.Add(entry);
        RefreshFavorites(title);Persist();status.Text="状態を登録しました。";
    }
    void LoadFavorite(){if(favorites.SelectedIndex>=0)ApplyLayout(saved[favorites.SelectedIndex].Layout);}
    void DeleteFavorite()
    {
        if(favorites.SelectedIndex<0)return;
        if(MessageBox.Show(FindForm(),"選択した登録状態を削除しますか？","状態の削除",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        saved.RemoveAt(favorites.SelectedIndex);RefreshFavorites(null);Persist();
    }
    void Persist()
    {
        if(rebuilding||disposed||panes.Count==0)return;
        try
        {
            var store=new ExplorerStore(Snapshot(),saved.ToArray());string json=JsonSerializer.Serialize(store);
            if(json==lastSerialized)return;store.Save();lastSerialized=json;
        }
        catch(Exception e){status.Text="状態を保存できません: "+e.Message;}
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!disposed){Persist();disposed=true;saveTimer.Dispose();}
        base.Dispose(disposing);
    }
}

sealed class ExplorerPane : UserControl
{
    sealed class FolderTab(ExplorerFolderTab state)
    {
        internal readonly TabPage Page=new(){Padding=new Padding(0)};
        internal ExplorerFolderTab State=state;
        internal ShellExplorerView? Browser;
    }
    readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    readonly TextBox address=new(){Dock=DockStyle.Fill,AutoCompleteMode=AutoCompleteMode.SuggestAppend,AutoCompleteSource=AutoCompleteSource.FileSystem,PlaceholderText="フォルダーのパス"};
    readonly ComboBox mode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=82};
    readonly Label caption=new(){AutoSize=true,Margin=new Padding(4),TextAlign=ContentAlignment.MiddleLeft};
    readonly List<FolderTab> folders=[];
    readonly Action activate,changed;
    readonly Func<Keys,bool> globalShortcut;
    readonly int number;
    readonly bool showTree;
    bool selecting;
    static readonly uint[] Modes=[4,3,1,2,5,6];
    FolderTab? Current=>tabs.SelectedIndex>=0&&tabs.SelectedIndex<folders.Count?folders[tabs.SelectedIndex]:null;
    internal string CurrentPath=>Current?.Browser?.LocationPath??Current?.State.Path??ExplorerLayout.Home;
    internal ExplorerPane(ExplorerPaneState state,int number,bool showTree,Action activate,Action changed,Func<Keys,bool> globalShortcut)
    {
        this.number=number;this.showTree=showTree;this.activate=activate;this.changed=changed;this.globalShortcut=globalShortcut;Dock=DockStyle.Fill;Padding=new Padding(2);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,Margin=new Padding(0)};
        caption.Text=$"ペイン {number+1}";bar.Controls.Add(caption);
        void Action(string text,Action action){var button=new Button{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(1),Padding=new Padding(2)};button.Click+=(_,_)=>Guard(action);bar.Controls.Add(button);}
        Action("←",()=>Current?.Browser?.Navigate(ShellExplorerView.Back));Action("→",()=>Current?.Browser?.Navigate(ShellExplorerView.Forward));
        Action("↑",()=>Current?.Browser?.Navigate(ShellExplorerView.ParentFolder));Action("↻",()=>Current?.Browser?.RefreshFolder());
        Action("PC",()=>Navigate(ShellExplorerView.ThisPc));Action("+",()=>AddCurrent());Action("×",CloseTab);
        mode.Items.AddRange(["詳細","一覧","大アイコン","小アイコン","縮小版","タイル"]);mode.SelectedIndex=0;bar.Controls.Add(mode);
        mode.SelectedIndexChanged+=(_,_)=>{if(!selecting&&mode.SelectedIndex>=0&&Current is { } tab){tab.State=tab.State with {Mode=Modes[mode.SelectedIndex]};tab.Browser?.SetViewMode(tab.State.Mode);changed();}};
        Action("…",()=>
        {
            var menu=new ContextMenuStrip();menu.Items.Add("フォルダーを選択",null,(_,_)=>{using var pick=new FolderBrowserDialog();if(Directory.Exists(CurrentPath))pick.SelectedPath=CurrentPath;if(pick.ShowDialog(FindForm())==DialogResult.OK)Navigate(pick.SelectedPath);});
            menu.Items.Add("現在のパスをコピー",null,(_,_)=>Guard(()=>Clipboard.SetText(CurrentPath)));
            menu.Items.Add("エクスプローラーで開く",null,(_,_)=>Guard(()=>Program.Open(CurrentPath)));
            menu.Closed+=(_,_)=>menu.Dispose();menu.Show(bar,new Point(bar.Width,bar.Height));
        });
        var addressRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,Margin=new Padding(0)};
        addressRow.ColumnStyles.Add(new(SizeType.Percent,100));addressRow.ColumnStyles.Add(new(SizeType.AutoSize));addressRow.Controls.Add(address,0,0);
        addressRow.Controls.Add(Launcher.Button("移動",()=>Navigate(address.Text)),1,0);
        address.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&e.Modifiers==Keys.None){Navigate(address.Text);e.SuppressKeyPress=true;}};
        layout.Controls.Add(bar,0,0);layout.Controls.Add(addressRow,0,1);layout.Controls.Add(tabs,0,2);Controls.Add(layout);
        selecting=true;foreach(var tab in state.Tabs)AddTab(tab,false);tabs.SelectedIndex=state.Selected;selecting=false;
        tabs.SelectedIndexChanged+=(_,_)=>{if(selecting)return;EnsureSelected();activate();changed();};
        VisibleChanged+=(_,_)=>{if(Visible)EnsureSelected();};
        Enter+=(_,_)=>activate();address.Enter+=(_,_)=>activate();tabs.MouseDown+=(_,_)=>activate();
        EnsureSelected();
    }
    internal ExplorerPaneState Snapshot()=>new(folders.Select(t=>t.Browser==null?t.State:new ExplorerFolderTab(t.Browser.LocationPath,t.Browser.ViewMode)).ToArray(),Math.Max(0,tabs.SelectedIndex));
    internal void Highlight(bool active,bool dark)=>caption.ForeColor=active?NativeUi.Accent(dark):NativeUi.Text(dark);
    void Guard(Action action){try{action();}catch(Exception e){MessageBox.Show(FindForm(),e.Message,"分割エクスプローラ");}}
    void AddTab(ExplorerFolderTab state,bool select)
    {
        var tab=new FolderTab(state);tab.Page.Text=Title(state.Path);folders.Add(tab);tabs.TabPages.Add(tab.Page);
        if(select)tabs.SelectedTab=tab.Page;
    }
    static string Title(string path)=>path==ShellExplorerView.ThisPc?"PC":Path.IsPathFullyQualified(path)?Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is {Length:>0} name?name:path:path;
    void EnsureSelected()
    {
        if(Current is not { } tab||IsDisposed)return;
        if(tab.Browser==null)
        {
            tab.Browser=new ShellExplorerView(tab.State.Path,tab.State.Mode,$"WinTools.SplitExplorer.{number}.{folders.IndexOf(tab)}",showTree);
            tab.Browser.Navigated+=()=>
            {
                tab.State=new(tab.Browser.LocationPath,tab.Browser.ViewMode);tab.Page.Text=tab.Browser.DisplayName;
                if(Current==tab)UpdateAddress();changed();
            };
            tab.Browser.Error+=message=>{if(Current==tab){address.Text=tab.State.Path;address.BackColor=Color.MistyRose;address.AccessibleDescription=message;}};
            tab.Browser.Activated+=activate;tab.Browser.Shortcut=HandleShortcut;
            tab.Page.Controls.Add(tab.Browser);
        }
        UpdateAddress();
    }
    void UpdateAddress()
    {
        if(Current is not { } tab)return;selecting=true;
        try{address.Text=CurrentPath;address.BackColor=NativeUi.Surface(new Palette().Dark);mode.SelectedIndex=Math.Max(0,Array.IndexOf(Modes,tab.Browser?.ViewMode??tab.State.Mode));}
        finally{selecting=false;}
    }
    internal void Navigate(string path){EnsureSelected();Current?.Browser?.Navigate(path);}
    internal void FocusBrowser(){EnsureSelected();Current?.Browser?.FocusFolder();}
    void AddCurrent(){if(folders.Count>=12)return;AddTab(new(CurrentPath,Current?.Browser?.ViewMode??4),true);EnsureSelected();changed();}
    void CloseTab()
    {
        if(folders.Count<=1||Current is not { } tab)return;
        selecting=true;int index=tabs.SelectedIndex;tabs.TabPages.Remove(tab.Page);folders.Remove(tab);tab.Page.Dispose();tabs.SelectedIndex=Math.Min(index,folders.Count-1);selecting=false;EnsureSelected();changed();
    }
    bool HandleShortcut(Keys key)
    {
        if(globalShortcut(key))return true;
        switch(key)
        {
            case Keys.Alt|Keys.Left: Current?.Browser?.Navigate(ShellExplorerView.Back);return true;
            case Keys.Alt|Keys.Right: Current?.Browser?.Navigate(ShellExplorerView.Forward);return true;
            case Keys.Alt|Keys.Up: Current?.Browser?.Navigate(ShellExplorerView.ParentFolder);return true;
            case Keys.Control|Keys.L: address.Focus();address.SelectAll();return true;
            case Keys.Control|Keys.T: AddCurrent();return true;
            case Keys.Control|Keys.W: CloseTab();return true;
            case Keys.Control|Keys.Tab: tabs.SelectedIndex=(tabs.SelectedIndex+1)%folders.Count;FocusBrowser();return true;
            case Keys.Control|Keys.Shift|Keys.Tab: tabs.SelectedIndex=(tabs.SelectedIndex+folders.Count-1)%folders.Count;FocusBrowser();return true;
            case Keys.F5: Current?.Browser?.RefreshFolder();return true;
            default:return false;
        }
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)=>HandleShortcut(keyData)||base.ProcessCmdKey(ref msg,keyData);
}
