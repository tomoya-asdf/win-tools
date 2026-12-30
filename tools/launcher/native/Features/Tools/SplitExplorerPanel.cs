using System.Text;
using System.Text.Json;

namespace WinTools;

sealed record ExplorerFolderTab(string Path,uint Mode=4);
sealed record ExplorerPaneState(ExplorerFolderTab[] Tabs,int Selected=0,string? Name=null);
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
            string? name=string.IsNullOrWhiteSpace(p.Name)?null:p.Name.Trim();
            return tabs.Length==0?NewPane() with {Name=name}:new ExplorerPaneState(tabs,Math.Clamp(p.Selected,0,tabs.Length-1),name);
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
    readonly Panel host=new(){Dock=DockStyle.Fill,AutoScroll=true};
    readonly Panel canvas=new(){Location=Point.Empty};
    readonly NumericUpDown count=new(){Minimum=1,Maximum=9,Width=80},columns=new(){Minimum=1,Maximum=4,Width=80};
    readonly CheckBox tree=new(){Text="サイドバー",AutoSize=true};
    readonly ComboBox favorites=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=165};
    readonly Label status=new(){AutoSize=true};
    readonly List<ExplorerPane> panes=[];
    readonly Dictionary<string,double> ratios=[];
    readonly string? storePath;
    readonly bool sharedFavorites;
    static string FavoritesPath=>Path.Combine(Program.UserDir,"SplitExplorerFavorites.json");
    readonly System.Windows.Forms.Timer saveTimer=new(){Interval=1000};
    List<ExplorerSavedLayout> saved;
    int active,layoutColumns;
    bool rebuilding,disposed,layoutTree,fittingCanvas;
    readonly bool externalSession;
    string? lastSerialized;
    DateTime favoriteStamp;
    long favoriteLength=-1;
    ExplorerLayout? pendingLayout;

    bool Dark => NativeUi.ActiveTheme?.Dark ?? false;
    internal SplitExplorerPanel(Action editTheme, Action followLauncherTheme, string? storePath=null, Action? newWindow=null, Action? closeAll=null)
    {
        Dock=DockStyle.Fill;this.storePath=storePath;sharedFavorites=newWindow!=null;externalSession=closeAll!=null;
        var store=ExplorerStore.Read(storePath);saved=store.Favorites.ToList();
        if(sharedFavorites){if(!File.Exists(FavoritesPath))new ExplorerStore(store.Last,saved.ToArray()).Save(FavoritesPath);saved=ExplorerStore.Read(FavoritesPath).Favorites.ToList();}
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(8)};
        grid.RowStyles.Add(new(SizeType.AutoSize));grid.RowStyles.Add(new(SizeType.Percent,100));grid.RowStyles.Add(new(SizeType.AutoSize));
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,0,0,8)};
        count.Margin=columns.Margin=new Padding(3,7,8,3);
        tree.Anchor=AnchorStyles.Left;favorites.Anchor=AnchorStyles.Left;favorites.Width=180;
        bar.Controls.AddRange([new Label{Text="ペイン数",AutoSize=true,Anchor=AnchorStyles.Left},count,new Label{Text="列数",AutoSize=true,Anchor=AnchorStyles.Left},columns,tree,
            NativeUi.Button("適用",()=>Guard(()=>ApplyLayout(Snapshot() with {Columns=(int)columns.Value,Panes=ResizePanes((int)count.Value),NavigationTree=tree.Checked}))),
            new Label{Text="配置",AutoSize=true,Anchor=AnchorStyles.Left},favorites,NativeUi.Button("呼び出し",()=>Guard(LoadFavorite)),
            NativeUi.MenuButton("配置・操作",
                NativeUi.Button("列幅・行高を均等化",()=>Guard(()=>ApplyLayout(Snapshot() with {SplitRatios=null}))),
                NativeUi.Button("新規ウィンドウ",()=>newWindow?.Invoke()),
                NativeUi.Button("全ウィンドウを保存して終了",()=>closeAll?.Invoke()),
                NativeUi.Button("現在の配置を保存…",()=>Guard(SaveFavorite)),NativeUi.Button("登録した配置を削除",()=>Guard(DeleteFavorite)),
                NativeUi.Button("次ペインに同じ場所",()=>Guard(CopyLocationToNext)),
                NativeUi.Button("キー操作",()=>MessageBox.Show(FindForm(),"Alt+← / → / ↑：戻る / 進む / 親\nCtrl+L：アドレス\nCtrl+F：フォルダー内を検索\nCtrl+T / W：タブ追加 / 閉じる\nCtrl+Tab / Ctrl+Shift+Tab：タブ切替\nAlt+1〜9：ペイン切替\nF5：更新\n標準のコピー・貼り付けやドラッグ＆ドロップも利用できます。","分割エクスプローラ"))),
            NativeUi.MenuButton("テーマ",NativeUi.Button("テーマの選択・編集…",editTheme),NativeUi.Button("ランチャーの配色に戻す",followLauncherTheme))]);
        void FitNumbers()
        {
            count.Width=columns.Width=Math.Max(76*DeviceDpi/96,TextRenderer.MeasureText("99",Font).Width+SystemInformation.VerticalScrollBarWidth+24*DeviceDpi/96);
        }
        FontChanged+=(_,_)=>{FitNumbers();FitFavoriteWidth();FitCanvas();};
        DpiChangedAfterParent+=(_,_)=>{FitNumbers();FitFavoriteWidth();FitCanvas();};FitNumbers();
        status.Margin=new Padding(2,7,0,0);
        host.Controls.Add(canvas);
        host.Layout+=(_,_)=>FitCanvas();
        grid.Controls.Add(bar,0,0);grid.Controls.Add(host,0,1);grid.Controls.Add(status,0,2);Controls.Add(grid);
        RefreshFavorites(null);pendingLayout=store.Last;
        tree.CheckedChanged+=(_,_)=>{
            if(rebuilding||disposed||panes.Count==0)return;
            // Toggle immediately, independently of the pending pane/column inputs.
            var requestedCount=count.Value;var requestedColumns=columns.Value;
            Guard(()=>ApplyLayout(Snapshot() with {NavigationTree=tree.Checked}));
            count.Value=requestedCount;columns.Value=requestedColumns;
        };
        HandleCreated+=(_,_)=>{if(pendingLayout!=null){var layout=pendingLayout;pendingLayout=null;ApplyLayout(layout);}saveTimer.Start();};
        HandleDestroyed+=(_,_)=>{if(!disposed)saveTimer.Stop();};
        saveTimer.Tick+=(_,_)=>{if(sharedFavorites){var info=new FileInfo(FavoritesPath);if(info.Exists&&(info.LastWriteTimeUtc!=favoriteStamp||info.Length!=favoriteLength)){favoriteStamp=info.LastWriteTimeUtc;favoriteLength=info.Length;var next=ExplorerStore.Read(FavoritesPath).Favorites;if(JsonSerializer.Serialize(next)!=JsonSerializer.Serialize(saved)){string? selected=favorites.SelectedItem as string;saved=next.ToList();RefreshFavorites(selected);}}}if(!externalSession)Persist();};
    }
    void Guard(Action action){try{action();}catch(Exception e){status.Text=e.Message;}}
    ExplorerPaneState[] ResizePanes(int number)=>panes.Select(p=>p.Snapshot()).Take(number)
        .Concat(Enumerable.Range(0,Math.Max(0,number-panes.Count)).Select(_=>ExplorerLayout.NewPane())).ToArray();
    internal ExplorerLayout CurrentLayout()=>pendingLayout??(panes.Count==0?ExplorerStore.Read(storePath).Last:Snapshot());
    ExplorerLayout Snapshot()=>new(layoutColumns,panes.Select(p=>p.Snapshot()).ToArray(),active,new(ratios),layoutTree);
    Size MinimumPaneSize()
    {
        int Scale(int value)=>value*DeviceDpi/96;
        int width=TextRenderer.MeasureText("このフォルダーを検索",Font).Width+TextRenderer.MeasureText("検索",Font).Width+Scale(100);
        return new Size(Math.Max(Scale(250),width),Math.Max(Scale(190),Font.Height*8+Scale(60)));
    }
    void FitCanvas()
    {
        if(fittingCanvas||disposed||panes.Count==0||layoutColumns==0)return;
        fittingCanvas=true;
        try
        {
            var minimum=MinimumPaneSize();
            int rows=(panes.Count+layoutColumns-1)/layoutColumns;
            int divider=10*DeviceDpi/96;
            host.AutoScrollMinSize=new Size(minimum.Width*layoutColumns+divider*(layoutColumns-1),minimum.Height*rows+divider*(rows-1));
            var size=new Size(Math.Max(host.ClientSize.Width,host.AutoScrollMinSize.Width),Math.Max(host.ClientSize.Height,host.AutoScrollMinSize.Height));
            if(canvas.Size!=size)canvas.Size=size;
        }
        finally{fittingCanvas=false;}
    }
    void ApplyLayout(ExplorerLayout requested)
    {
        var layout=requested.Normalize();rebuilding=true;host.SuspendLayout();
        try
        {
            foreach(Control control in canvas.Controls.Cast<Control>().ToArray())control.Dispose();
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
            host.AutoScrollPosition=Point.Empty;
            FitCanvas();
            canvas.Controls.Add(Split(rows.ToArray(),Orientation.Horizontal,"rows"));SetActive(layout.Active);
            RefreshTheme();
        }
        finally{host.ResumeLayout(true);rebuilding=false;}
        Persist();
    }
    Control Split(Control[] controls,Orientation orientation,string key)
    {
        if(controls.Length==1){controls[0].Dock=DockStyle.Fill;return controls[0];}
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=orientation,SplitterWidth=10*DeviceDpi/96,Panel1MinSize=0,Panel2MinSize=0};
        split.Panel1.Controls.Add(controls[0]);split.Panel2.Controls.Add(Split(controls[1..],orientation,key+"-next"));
        controls[0].Dock=DockStyle.Fill;
        bool customRatio=ratios.TryGetValue(key,out double ratio);
        if(!customRatio)ratio=1d/controls.Length;
        bool initial=false, sizing=false;
        int Length()=>(orientation==Orientation.Vertical?split.ClientSize.Width:split.ClientSize.Height)-split.SplitterWidth;
        int ClampDistance(int distance,int length)
        {
            var minimum=MinimumPaneSize();
            int first=orientation==Orientation.Vertical?minimum.Width:minimum.Height;
            int rest=first*(controls.Length-1)+split.SplitterWidth*(controls.Length-2);
            return length>=first+rest?Math.Clamp(distance,first,length-rest):Math.Clamp(distance,0,length);
        }
        void SizeSplit()
        {
            int length=Length();
            if(length<20)return;
            sizing=true;
            try{split.SplitterDistance=ClampDistance((int)Math.Round(customRatio?length*ratio:(length-split.SplitterWidth*(controls.Length-2))/(double)controls.Length),length);initial=true;}
            finally{sizing=false;}
        }
        split.SizeChanged+=(_,_)=>SizeSplit();
        split.SplitterMoved+=(_,_)=>{
            if(sizing||!initial||rebuilding)return;
            int length=Length();
            if(length<=0)return;
            ratio=Math.Clamp((double)ClampDistance(split.SplitterDistance,length)/length,.05,.95);customRatio=true;
            SizeSplit();ratios[key]=ratio;Persist();
        };
        SizeSplit();return split;
    }
    void SetActive(int index)
    {
        if(panes.Count==0)return;index=Math.Clamp(index,0,panes.Count-1);if(!rebuilding&&active==index)return;active=index;
        for(int i=0;i<panes.Count;i++)panes[i].Highlight(i==active,Dark);
        status.Text=$"ペイン {active+1} / {panes.Count}";Persist();
    }
    internal void RefreshTheme(bool applyColors = true)
    {
        if (applyColors) NativeUi.Apply(this,Dark);
        void ColorSplitters(Control control)
        {
            if(control is SplitContainer)control.BackColor=NativeUi.Border(Dark);
            foreach(Control child in control.Controls)ColorSplitters(child);
        }
        ColorSplitters(host);
        for(int i=0;i<panes.Count;i++)panes[i].Highlight(i==active,Dark);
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
        favorites.Items.Clear();favorites.Items.Add("");favorites.Items.AddRange(saved.Select(x=>x.Name).Cast<object>().ToArray());
        FitFavoriteWidth();
        int index=saved.FindIndex(x=>x.Name==name);favorites.SelectedIndex=index>=0?index+1:0;
    }
    void FitFavoriteWidth()
    {
        int minimum=180*DeviceDpi/96;
        int width=saved.Select(x=>TextRenderer.MeasureText(x.Name,favorites.Font).Width+SystemInformation.VerticalScrollBarWidth+64*DeviceDpi/96).DefaultIfEmpty(minimum).Max();
        int screenWidth=Screen.FromControl(this).WorkingArea.Width;
        favorites.Width=Math.Min(Math.Max(minimum,width),Math.Max(minimum,screenWidth-100*DeviceDpi/96));
        favorites.DropDownWidth=Math.Max(favorites.Width,Math.Min(width,screenWidth));
        favorites.Margin=new Padding(8*DeviceDpi/96,3,8*DeviceDpi/96,3);
    }
    void SaveFavorite()
    {
        using var dialog=new Form{Text="エクスプローラ状態を登録",Font=Font,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(500,190),AutoScaleMode=AutoScaleMode.Font};
        var layout=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,AutoScroll=true,WrapContents=false,Padding=new Padding(12)};
        var name=new TextBox{Width=400,Text=favorites.SelectedItem as string??"",PlaceholderText="登録名"};
        layout.Controls.Add(name);var save=NativeUi.Button("登録",()=>{if(!string.IsNullOrWhiteSpace(name.Text))dialog.DialogResult=DialogResult.OK;});layout.Controls.Add(save);dialog.Controls.Add(layout);dialog.AcceptButton=save;
        NativeUi.ResponsiveFields(layout);NativeUi.Apply(dialog,Dark);NativeUi.FitToScreen(dialog,FindForm());if(dialog.ShowDialog(FindForm())!=DialogResult.OK)return;
        string title=name.Text.Trim();if(sharedFavorites)saved=ExplorerStore.Read(FavoritesPath).Favorites.ToList();int old=saved.FindIndex(x=>x.Name.Equals(title,StringComparison.OrdinalIgnoreCase));
        if(old>=0&&MessageBox.Show(FindForm(),"同じ名前の状態を上書きしますか？","状態の登録",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        var entry=new ExplorerSavedLayout(title,Snapshot());if(old>=0)saved[old]=entry;else saved.Add(entry);
        if(sharedFavorites)new ExplorerStore(Snapshot(),saved.ToArray()).Save(FavoritesPath);RefreshFavorites(title);Persist();status.Text="状態を登録しました。";
    }
    void LoadFavorite()
    {
        if(favorites.SelectedIndex<=0)return;
        string name=(string)favorites.SelectedItem!;
        if(sharedFavorites)saved=ExplorerStore.Read(FavoritesPath).Favorites.ToList();
        var entry=saved.FirstOrDefault(x=>x.Name==name);
        if(entry==null){RefreshFavorites(null);status.Text="登録した配置が見つかりません。";return;}
        ApplyLayout(entry.Layout);RefreshFavorites(null);status.Text="呼び出し: "+name;
    }
    void DeleteFavorite()
    {
        if(favorites.SelectedIndex<=0)return;
        if(MessageBox.Show(FindForm(),"選択した登録状態を削除しますか？","状態の削除",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        string? selected=favorites.SelectedItem as string;
        if(sharedFavorites)saved=ExplorerStore.Read(FavoritesPath).Favorites.ToList();
        saved.RemoveAll(x=>x.Name==selected);if(sharedFavorites)new ExplorerStore(Snapshot(),saved.ToArray()).Save(FavoritesPath);RefreshFavorites(null);Persist();
    }
    void Persist()
    {
        if(rebuilding||disposed||panes.Count==0)return;
        try
        {
            var store=new ExplorerStore(Snapshot(),saved.ToArray());string json=JsonSerializer.Serialize(store);
            if(json==lastSerialized)return;store.Save(storePath);lastSerialized=json;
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
    readonly TabControl tabs=new(){Dock=DockStyle.Fill,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Normal};
    readonly TextBox address=new(){Dock=DockStyle.Fill,AutoCompleteMode=AutoCompleteMode.SuggestAppend,AutoCompleteSource=AutoCompleteSource.FileSystem,PlaceholderText="フォルダーのパス"};
    readonly TextBox search=new(){Dock=DockStyle.Fill,PlaceholderText="このフォルダーを検索"};
    readonly Label caption=new(){AutoEllipsis=true,Margin=new Padding(4),TextAlign=ContentAlignment.MiddleLeft,Anchor=AnchorStyles.Left};
    readonly ToolTip hints=new();
    readonly ContextMenuStrip menu=new();
    readonly List<FolderTab> folders=[];
    readonly Action activate,changed;
    readonly Func<Keys,bool> globalShortcut;
    readonly int number;
    readonly bool showTree;
    string? paneName;
    bool selecting,activePane;
    readonly System.Windows.Forms.Timer searchTimer=new(){Interval=400};
    string? pendingQuery;
    static readonly uint[] Modes=[4,3,1,2,5,6];
    FolderTab? Current=>tabs.SelectedIndex>=0&&tabs.SelectedIndex<folders.Count?folders[tabs.SelectedIndex]:null;
    internal string CurrentPath=>Current?.Browser?.LocationPath??Current?.State.Path??ExplorerLayout.Home;
    string SearchScope=>ShellExplorerView.IsSearch(CurrentPath)?ShellExplorerView.SearchArgument(CurrentPath,"scope")??ExplorerLayout.Home:CurrentPath;
    bool Dark=>NativeUi.ActiveTheme?.Dark??false;
    internal ExplorerPane(ExplorerPaneState state,int number,bool showTree,Action activate,Action changed,Func<Keys,bool> globalShortcut)
    {
        this.number=number;this.showTree=showTree;this.activate=activate;this.changed=changed;this.globalShortcut=globalShortcut;paneName=state.Name;Dock=DockStyle.Fill;Padding=new Padding(5);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Margin=new Padding(0)};
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,0,0,3)};
        bar.Controls.Add(caption);
        SizeChanged+=(_,_)=>FitCaption();caption.FontChanged+=(_,_)=>FitCaption();FitCaption();
        Button Compact(string text,string tip,Action action)
        {
            var button=NativeUi.Button(text,()=>{activate();Guard(action);});
            button.Padding=new Padding(4,1,4,1);button.Margin=new Padding(1,2,1,2);
            button.MinimumSize=new Size(30,28);
            button.AccessibleName=tip;hints.SetToolTip(button,tip);
            return button;
        }
        bar.Controls.Add(Compact("←","戻る (Alt+←)",()=>Current?.Browser?.Navigate(ShellExplorerView.Back)));
        bar.Controls.Add(Compact("→","進む (Alt+→)",()=>Current?.Browser?.Navigate(ShellExplorerView.Forward)));
        bar.Controls.Add(Compact("↑","親フォルダー (Alt+↑)",()=>Current?.Browser?.Navigate(ShellExplorerView.ParentFolder)));
        bar.Controls.Add(Compact("+","タブを追加 (Ctrl+T)",AddCurrent));
        void MenuItem(string title,Action action)=>menu.Items.Add(title,null,(_,_)=>Guard(action));
        MenuItem("ペイン名を編集…",Rename);
        MenuItem("タブを閉じる (Ctrl+W)",CloseTab);
        MenuItem("更新 (F5)",()=>Current?.Browser?.RefreshFolder());
        MenuItem("PC",()=>Navigate(ShellExplorerView.ThisPc));
        MenuItem("フォルダーを選択…",()=>{using var pick=new FolderBrowserDialog();if(Directory.Exists(SearchScope))pick.SelectedPath=SearchScope;if(pick.ShowDialog(FindForm())==DialogResult.OK)Navigate(pick.SelectedPath);});
        MenuItem("現在のパスをコピー",()=>Clipboard.SetText(CurrentPath));
        MenuItem("エクスプローラーで開く",()=>Program.Open(CurrentPath));
        menu.Items.Add(new ToolStripSeparator());
        var viewMenu=new ToolStripMenuItem("表示形式");
        string[] modeNames=["詳細","一覧","大アイコン","小アイコン","縮小版","タイル"];
        for(int i=0;i<Modes.Length;i++)
        {
            uint value=Modes[i];var item=new ToolStripMenuItem(modeNames[i]);
            item.Click+=(_,_)=>Guard(()=>{if(Current is { } tab){tab.State=tab.State with {Mode=value};tab.Browser?.SetViewMode(value);changed();}});
            viewMenu.DropDownItems.Add(item);
        }
        viewMenu.DropDownOpening+=(_,_)=>{for(int i=0;i<Modes.Length;i++)((ToolStripMenuItem)viewMenu.DropDownItems[i]).Checked=Modes[i]==(Current?.Browser?.ViewMode??Current?.State.Mode);};
        menu.Items.Add(viewMenu);
        var more=Compact("⋯","ペイン操作・表示形式",()=>{});
        more.ContextMenuStrip=menu;more.Click+=(_,_)=>{if(!menu.IsDisposed)menu.Show(more,new Point(0,more.Height));};
        bar.Controls.Add(more);
        var addressRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,Margin=new Padding(0)};
        addressRow.ColumnStyles.Add(new(SizeType.Percent,100));addressRow.ColumnStyles.Add(new(SizeType.AutoSize));address.Anchor=AnchorStyles.Left|AnchorStyles.Right;
        addressRow.Controls.Add(address,0,0);
        addressRow.Controls.Add(Compact("↵","パスへ移動 (Enter)",()=>Navigate(address.Text)),1,0);
        address.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&e.Modifiers==Keys.None){Navigate(address.Text);e.SuppressKeyPress=true;}};
        var searchRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,Margin=new Padding(0,0,0,4)};
        searchRow.ColumnStyles.Add(new(SizeType.Percent,100));searchRow.ColumnStyles.Add(new(SizeType.AutoSize));
        search.Anchor=AnchorStyles.Left|AnchorStyles.Right;searchRow.Controls.Add(search,0,0);
        searchRow.Controls.Add(Compact("×","検索を解除",ClearSearch),1,0);
        search.TextChanged+=(_,_)=>{if(selecting)return;pendingQuery=search.Text;searchTimer.Stop();searchTimer.Start();};
        searchTimer.Tick+=(_,_)=>{searchTimer.Stop();if(pendingQuery!=null){if(Current?.Browser?.IsNavigating==true)searchTimer.Start();else Guard(StartSearch);}};
        address.Click+=(_,_)=>address.SelectAll();search.Click+=(_,_)=>search.SelectAll();
        search.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter&&e.Modifiers==Keys.None){Guard(StartSearch);e.SuppressKeyPress=true;}else if(e.KeyCode==Keys.Escape){Guard(ClearSearch);e.SuppressKeyPress=true;}};
        tabs.DrawItem+=(_,e)=>NativeUi.DrawTab(tabs,e,Dark);
        NativeUi.ConfigureTabMetrics(tabs,12);
        layout.Controls.Add(bar,0,0);layout.Controls.Add(addressRow,0,1);layout.Controls.Add(searchRow,0,2);layout.Controls.Add(tabs,0,3);Controls.Add(layout);
        selecting=true;foreach(var tab in state.Tabs)AddTab(tab,false);tabs.SelectedIndex=state.Selected;selecting=false;
        tabs.SelectedIndexChanged+=(_,_)=>{if(selecting)return;searchTimer.Stop();pendingQuery=null;EnsureSelected();activate();changed();};
        VisibleChanged+=(_,_)=>{if(Visible)EnsureSelected();};
        Enter+=(_,_)=>activate();address.Enter+=(_,_)=>activate();search.Enter+=(_,_)=>activate();tabs.MouseDown+=(_,_)=>activate();
        Disposed+=(_,_)=>{searchTimer.Dispose();hints.Dispose();menu.Dispose();};
        EnsureSelected();
    }
    internal ExplorerPaneState Snapshot()=>new(folders.Select(t=>t.Browser==null?t.State:new ExplorerFolderTab(t.Browser.LocationPath,t.Browser.ViewMode)).ToArray(),Math.Max(0,tabs.SelectedIndex),paneName);
    void FitCaption()
    {
        if(IsDisposed||Disposing||caption.IsDisposed)return;
        string title=paneName??$"ペイン {number+1}";
        caption.Text=activePane?"● "+title:title;
        caption.AccessibleName=title;hints.SetToolTip(caption,title);
        var size=TextRenderer.MeasureText(caption.Text,caption.Font);
        caption.Size=new Size(Math.Min(size.Width+6,Math.Max(64*DeviceDpi/96,ClientSize.Width*2/5)),size.Height+8*DeviceDpi/96);
    }
    void Rename()
    {
        using var dialog=new Form{Text="ペイン名を編集",StartPosition=FormStartPosition.CenterParent,Font=Font,
            ClientSize=new Size(500,190),AutoScaleMode=AutoScaleMode.Font};
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
        body.RowStyles.Add(new(SizeType.AutoSize));body.RowStyles.Add(new(SizeType.AutoSize));body.RowStyles.Add(new(SizeType.AutoSize));
        var name=new TextBox{Dock=DockStyle.Fill,Text=paneName??"",PlaceholderText=$"ペイン {number+1}"};
        body.Controls.Add(NativeUi.Description("名前を空欄にすると既定の表示に戻ります。"),0,0);
        body.Controls.Add(name,0,1);
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,AutoSizeMode=AutoSizeMode.GrowAndShrink};
        var save=NativeUi.Button("保存",()=>dialog.DialogResult=DialogResult.OK);
        buttons.Controls.Add(save);buttons.Controls.Add(NativeUi.Button("キャンセル",()=>dialog.DialogResult=DialogResult.Cancel));
        body.Controls.Add(buttons,0,2);dialog.Controls.Add(body);dialog.AcceptButton=save;
        NativeUi.Apply(dialog,Dark);NativeUi.FitToScreen(dialog,FindForm());
        if(dialog.ShowDialog(FindForm())!=DialogResult.OK)return;
        paneName=string.IsNullOrWhiteSpace(name.Text)?null:name.Text.Trim();
        FitCaption();changed();
    }
    internal void Highlight(bool active,bool dark)
    {
        activePane=active;caption.ForeColor=active?NativeUi.Accent(dark):NativeUi.Text(dark);
        FitCaption();
        BackColor=active?NativeUi.Accent(dark):NativeUi.Border(dark);tabs.Invalidate();
    }
    void Guard(Action action){try{action();}catch(Exception e){MessageBox.Show(FindForm(),e.Message,"分割エクスプローラ");}}
    void AddTab(ExplorerFolderTab state,bool select)
    {
        var tab=new FolderTab(state);tab.Page.Text=Title(state.Path);folders.Add(tab);tabs.TabPages.Add(tab.Page);
        if(select)tabs.SelectedTab=tab.Page;
    }
    static string Title(string path)=>ShellExplorerView.IsSearch(path)?"検索結果":path==ShellExplorerView.ThisPc?"PC":Path.IsPathFullyQualified(path)?Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is {Length:>0} name?name:path:path;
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
            tab.Browser.Error+=message=>
            {
                if(Current!=tab||IsDisposed||Disposing)return;
                address.Text=SearchScope;address.BackColor=Color.MistyRose;address.ForeColor=Color.DarkRed;
                address.AccessibleDescription=message;
                if(address.IsHandleCreated&&address.Visible)hints.Show(message,address,0,address.Height,4500);
            };
            tab.Browser.Activated+=activate;tab.Browser.Shortcut=HandleShortcut;
            tab.Page.Controls.Add(tab.Browser);
        }
        UpdateAddress();
    }
    void UpdateAddress()
    {
        if(Current is not { } tab)return;selecting=true;
        try
        {
            address.Text=SearchScope;address.BackColor=NativeUi.Surface(Dark);address.ForeColor=NativeUi.Text(Dark);
            address.AccessibleDescription="";
            if(pendingQuery==null)search.Text=ShellExplorerView.SearchArgument(CurrentPath,"query")??"";
            search.PlaceholderText="このフォルダーを検索";
        }
        finally{selecting=false;}
    }
    void StartSearch()
    {
        searchTimer.Stop();
        if(Current?.Browser?.IsNavigating==true){pendingQuery=search.Text;searchTimer.Start();return;}
        string query=(pendingQuery??search.Text).Trim();pendingQuery=null;
        if(query.Length==0){ClearSearch();return;}
        string scope=SearchScope;
        if(!Path.IsPathFullyQualified(scope))throw new InvalidOperationException("検索するフォルダーを開いてください。");
        Navigate(ShellExplorerView.SearchPath(scope,query));
    }
    void ClearSearch()
    {
        searchTimer.Stop();pendingQuery=null;selecting=true;try{search.Clear();}finally{selecting=false;}
        if(Current?.Browser?.IsNavigating==true){pendingQuery="";searchTimer.Start();return;}
        if(ShellExplorerView.IsSearch(CurrentPath))Navigate(SearchScope);
    }
    internal void Navigate(string path){if(Current?.Browser==null)EnsureSelected();Current?.Browser?.Navigate(path);}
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
            case Keys.Control|Keys.F: search.Focus();search.SelectAll();return true;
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
