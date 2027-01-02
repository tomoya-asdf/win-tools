using System.Diagnostics;
using System.Text.Json;

namespace WinTools;
sealed class Launcher : LauncherWindow
{
    sealed class ToolList : ListView
    {
        public ToolList() => DoubleBuffered = true;
    }
    Palette palette => Settings; readonly TabControl tabs=new ThemedTabs(){Dock=DockStyle.Fill,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Normal,Multiline=true}; readonly TextBox input=new(){Dock=DockStyle.Fill}; readonly ListView list=new ToolList(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false}; readonly ComboBox category=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145}; readonly Label status=new(){AutoSize=true}; readonly Button back=new(){Text="上の階層へ",AutoSize=true};
    readonly System.Windows.Forms.Timer workspaceStatusTimer = new() { Interval = 5000 };
    readonly ToolIcons.Renderer toolIcons = new();
    bool workspaceStatusBusy;
    Dictionary<Guid, WorkspaceStore.DesktopBinding>? workspaceBindings;
    HashSet<Guid>? workspaceDesktops;
    int configuredWidth, configuredHeight;
    Rectangle? restoredBounds;
    bool expanded, interactiveResize, layoutDeferred;
    (Tool Tool,string Search)[] items=[]; string? folder; int revision; bool busy; bool dark;
    readonly Dictionary<string, DateTimeOffset> latest = new(StringComparer.OrdinalIgnoreCase);
    readonly ToolTabs toolTabs;
    internal Control ClipboardPage => toolTabs.ClipboardContent;
    internal bool ReadyToCloseTools() => !GlazeSettings.Busy&&!toolTabs.HasModalWindow&&toolTabs.ReadyToClose();
    internal void RestoreExplorerSession()=>toolTabs.RestoreExplorerSession();
    internal Form DialogHost => Form.ActiveForm is { } active&&toolTabs?.Windows.Contains(active)==true?active:this;
    internal event Action? RestartRequested;
    // Runtime settings are persisted by ShortcutSettings, not the WinForms designer.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal ShortcutSettings Shortcuts { get; set; } = ShortcutSettings.Defaults();
    internal Action<ShortcutSettings>? ChangeShortcuts;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal LaunchHotkey? GlobalHotkeys { get; set; }
    internal Func<ShortcutSettings.Id, bool>? IsGlobalShortcutRegistered;
    internal event Action? ExitRequested;
    internal Func<Task>? CheckForUpdates;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal GlazeIntegration? Glaze { get; set; }
    internal Action? RefreshTemporaryCopies;
    internal event Action? SyncedSettings;
    internal Func<bool>? HasUnsavedSettings;
    internal event Action<Palette>? PaletteChanged;
    internal void RefreshColors(ThemeColors theme)
    {
        dark = theme.Dark;
        NativeUi.Apply(this,theme);
        RefreshToolColors(theme);
    }
    void RefreshToolColors(ThemeColors theme)
    {
        foreach (var window in toolTabs.Windows) NativeUi.Apply(window, theme);
        if (GlazeSettings.Current is { } glaze) NativeUi.Apply(glaze,theme);
        foreach (var help in Application.OpenForms.OfType<GlazeHelp>().ToArray()) NativeUi.Apply(help,theme);
        Invalidate(true);
    }
    internal void ReloadPalette()
    {
        var next = new Palette();
        NativeUi.ActiveTheme = next.Colors;
        dark = next.Dark;
        dragEnabled = next.Bool("DragToMove", true);
        ApplyPalette(next);
        RefreshToolColors(next.Colors);
        int width = next.Int("WindowWidth",1300,700,2400), height = next.Int("WindowHeight",800,460,1600);
        if (width != configuredWidth || height != configuredHeight)
        {
            configuredWidth = width;
            configuredHeight = height;
            if (expanded) ToggleExpanded();
            ClientSize = new(width,height);
            NativeUi.FitToArea(this, Screen.FromControl(this).WorkingArea);
        }
        Round();
        PaletteChanged?.Invoke(next);
        SyncedSettings?.Invoke();
        WorkspaceCard.RefreshAppearance();
    }
    internal async Task RefreshSyncedSettings(IEnumerable<SettingsFiles.Group> changed)
    {
        var ids = changed.Select(g => g.Id).ToHashSet();
        if (ids.Overlaps(["window","appearance","mouse","cards"])) ReloadPalette();
        if (ids.Contains("tabs")) toolTabs.Reload();
        if (ids.Contains("workspace")) WorkspaceCard.RefreshAppearance();
        if (ids.Contains("search")) ResetSearchViews();
        if (ids.Overlaps(["tools","workspaces"])) ReloadCatalog();
        if (ids.Contains("keys"))
        {
            Shortcuts = ShortcutSettings.Load();
            if (GlobalHotkeys?.Restore(Shortcuts) is { } error) throw new InvalidOperationException(error);
            ShortcutsReloaded?.Invoke();
        }
        if (ids.Contains("glaze") && Glaze != null) await Glaze.ReloadOptions();
    }
    internal event Action? ShortcutsReloaded;
    internal void RequestExit() => ExitRequested?.Invoke();
    internal void RequestRestart() => RestartRequested?.Invoke();
    protected override bool Busy => busy;
    internal void HideToTray() => Hide();
    internal void Reveal()
    {
        if (!Visible && expanded && StartLocation != "Last") ToggleExpanded();
        Present();
    }
    bool shown;
    bool dragEnabled;
    public Launcher(string? tabLayoutPath=null)
    {
        dragEnabled=palette.Bool("DragToMove",true);
        NativeUi.ActiveTheme=palette.Colors;
        dark=palette.Dark;
        Text="Win Tools"; AutoScaleMode=AutoScaleMode.Font; Padding=new Padding(12); KeyPreview=true; DoubleBuffered=true; SuspendLayout();
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        configuredWidth=palette.Int("WindowWidth",1300,700,2400); configuredHeight=palette.Int("WindowHeight",800,460,1600);
        MinimumSize=new Size(Math.Min(700,area.Width),Math.Min(460,area.Height));
        var initial=new Size(configuredWidth,configuredHeight);
        var location = palette.Choice("StartLocation", "Cursor", "Center", "Cursor", "Last");
        var point = Cursor.Position;
        bool center = location == "Center";
        try
        {
            using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.UserDir,"WindowState.json")));
            var saved = state.RootElement;
            if (location == "Last") point = new Point(saved.GetProperty("X").GetInt32(),saved.GetProperty("Y").GetInt32());
            if (saved.GetProperty("ConfiguredWidth").GetInt32()==configuredWidth && saved.GetProperty("ConfiguredHeight").GetInt32()==configuredHeight)
                initial = new Size(Math.Max(MinimumSize.Width,saved.GetProperty("Width").GetInt32()),Math.Max(MinimumSize.Height,saved.GetProperty("Height").GetInt32()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { if (location=="Last") center = true; }
        area = Screen.FromPoint(point).WorkingArea;
        ClientSize = initial;
        Place(this, area, center ? null : point);
        tabs.DrawItem+=(_,e)=>NativeUi.DrawTab(tabs,e,dark);
        var page=new TabPage("ツール検索"); tabs.TabPages.Add(page);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));page.Controls.Add(grid);
        var top=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,Margin=new Padding(0,0,0,8)};top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));input.PlaceholderText="ツール名・キーワードで検索";input.Margin=new Padding(0,7,10,7);input.Anchor=AnchorStyles.Left|AnchorStyles.Right;category.Anchor=AnchorStyles.Left;back.Anchor=AnchorStyles.Left;top.Controls.Add(input,0,0);top.Controls.Add(category,1,0);top.Controls.Add(back,2,0);grid.Controls.Add(top,0,0);category.Items.AddRange(new object[]{"すべて","一覧作成","一時保存","Windows ツール","アプリ","Excel マクロ"});category.Items.Add("作業ワークスペース");category.SelectedIndex=0;
        category.Width = Math.Max(170,TextRenderer.MeasureText("作業ワークスペース",Font).Width+SystemInformation.VerticalScrollBarWidth+20);
        category.DropDownWidth = category.Width;
        list.Columns.Add("名前",490);list.Columns.Add("カテゴリ",180);list.Columns.Add("最終実行日時",190);
        list.ShowItemToolTips = true;
        list.OwnerDraw = true;
        list.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        list.DrawItem += (_, e) => e.DrawDefault = false;
        list.DrawSubItem += (_, e) => WorkspaceStatusDrawing.Draw(list, e, (g, bounds, row, color) =>
        {
            if (row.Tag is not Tool tool) return;
            if (tool.Kind == "Workspace")
                toolIcons.Draw(g, bounds, tool.IconId, "workspace", WorkspaceStatusDrawing.MarkerColor(row.Name) ?? Color.Gray);
            else toolIcons.Draw(g, bounds, tool.IconId, ToolIcons.Default(tool), color);
        });
        var iconMenu = new ContextMenuStrip();
        iconMenu.Items.Add("アイコンを設定…", null, (_, _) => EditToolIcon());
        var pin = iconMenu.Items.Add("タブに追加",null,(_,_)=>{if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is Tool tool)try{toolTabs?.Pin(tool.Kind);}catch(Exception ex){MessageBox.Show(this,ex.Message,"タブの編集");}});
        iconMenu.Opening += (_, e) => e.Cancel = busy || list.SelectedItems.Count != 1 ||
            list.SelectedItems[0].Tag is not Tool { Kind: not "Workspace" };
        iconMenu.Opening += (_,_)=>pin.Enabled=list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is Tool tool&&ToolTabs.CanHost(tool.Kind);
        list.ContextMenuStrip = iconMenu;
        list.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            if (list.GetItemAt(e.X, e.Y) is { } row) { row.Selected = true; row.Focused = true; }
            else foreach (ListViewItem selected in list.SelectedItems.Cast<ListViewItem>().ToArray()) selected.Selected = false;
        };
        Disposed += (_, _) => iconMenu.Dispose();
        new TableSort(list, (row,column) => row.Tag is Tool tool ? column switch { 0 => (IComparable)tool.Name, 2 => (IComparable?)LastRun(tool), _ => null } : null).Enable();
        workspaceStatusTimer.Tick += (_, _) => _ = RefreshWorkspaceIndicators();
        VisibleChanged += (_, _) => { if (Visible) { workspaceStatusTimer.Start(); _ = RefreshWorkspaceIndicators(); } else workspaceStatusTimer.Stop(); };
        Disposed += (_, _) => { workspaceStatusTimer.Dispose(); toolIcons.Dispose(); };
        grid.Controls.Add(list,0,1);
        var footer=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,Margin=new Padding(0,6,0,0)};
        footer.Controls.Add(Button("開く",OpenTool));footer.Controls.Add(Button("更新",()=>_ = LoadTools()));
        footer.Controls.Add(Button("独自ツールの管理", ManageCustomTools));
        footer.Controls.Add(Button("作業ワークスペースの管理", async () =>
        {
            if (busy) return;
            try { busy = true; await Workspaces.Manage(this); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "作業ワークスペースの管理"); }
            finally { busy = false; RefreshWorkspaceAvailability(); }
        }));
        status.Anchor=AnchorStyles.Left;status.Margin=new Padding(8,8,3,3);
        footer.Controls.Add(status);grid.Controls.Add(footer,0,2);
        toolTabs=new ToolTabs(this,tabs,page,list,tabLayoutPath);
        // Auto-sized outer rows reserve enough height for the heading and the close button at any font size.
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading=new Label{Text="Win Tools",AutoSize=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,Math.Max(15,Font.Size+3),FontStyle.Bold),Padding=new Padding(4,5,4,5),Margin=new Padding(0,0,0,4)};
        var windowFooter=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=new Padding(0)};
        windowFooter.Controls.Add(Button("閉じる",HideToTray));
        shell.Controls.Add(heading,0,0);shell.Controls.Add(tabs,0,1);shell.Controls.Add(windowFooter,0,2);Controls.Add(shell);
        heading.DoubleClick+=(_,_)=>ToggleExpanded();
        NativeUi.ConfigureTabMetrics(tabs,14);
        input.TextChanged+=(_,_)=>Filter();category.SelectedIndexChanged+=(_,_)=>Filter();list.ItemActivate+=(_,_)=>OpenTool();back.Click+=(_,_)=>{var parent=folder==null?null:Path.GetDirectoryName(folder);folder=string.Equals(parent,Program.UserTools,StringComparison.OrdinalIgnoreCase)?null:parent;items=[];input.Clear();_=LoadTools();};
        input.KeyDown+=(_,e)=>{if(e.Modifiers==Keys.None && e.KeyCode==Keys.Enter){OpenTool();e.SuppressKeyPress=true;}else if(e.Modifiers==Keys.None && (e.KeyCode is Keys.Up or Keys.Down) && list.Items.Count>0){int i=list.SelectedIndices.Count>0?list.SelectedIndices[0]:0;i=Math.Clamp(i+(e.KeyCode==Keys.Down?1:-1),0,list.Items.Count-1);list.Items[i].Selected=true;list.Items[i].EnsureVisible();e.SuppressKeyPress=true;}};
        tabs.SelectedIndexChanged+=(_,_)=>{InitTab(); _ = RefreshWorkspaceIndicators();};
        Shown+=(_,_)=>{shown=true;FitTabMetrics();input.Focus();if(Environment.GetEnvironmentVariable("WINTOOLS_STARTUP_TRACE")=="1")Debug.WriteLine($"[WinTools startup] Window shown: {Program.Startup.ElapsedMilliseconds} ms");_=LoadTools();};
        DateTime workspaceStamp=File.GetLastWriteTimeUtc(Path.Combine(Program.UserDir,"Workspaces.json"));
        Activated+=(_,_)=>{
            var stamp=File.GetLastWriteTimeUtc(Path.Combine(Program.UserDir,"Workspaces.json"));
            if(stamp!=workspaceStamp){workspaceStamp=stamp;ReloadCatalog();}
            _ = RefreshWorkspaceIndicators();};
        FormClosed+=(_,_)=>{if(!shown)return;try{Directory.CreateDirectory(Program.UserDir);File.WriteAllText(Path.Combine(Program.UserDir,"WindowState.json"),JsonSerializer.Serialize(new{X=(restoredBounds??Bounds).X,Y=(restoredBounds??Bounds).Y,Width=(restoredBounds??Bounds).Width,Height=(restoredBounds??Bounds).Height,ConfiguredWidth=configuredWidth,ConfiguredHeight=configuredHeight}));}catch{}};
        SizeChanged+=(_,_)=>Round();DpiChanged+=(_,_)=>Round();list.ClientSizeChanged+=(_,_)=>FitToolColumns();FitToolColumns();Round();Theme(this);AttachDragTree(this);ResumeLayout(true);
    }
    internal static Button Button(string text,Action? action=null)=>NativeUi.Button(text,action);
    protected override void OnResizeBegin(EventArgs e)
    {
        interactiveResize = true;
        base.OnResizeBegin(e);
    }

    protected override void OnResize(EventArgs e)
    {
        // WM_ENTERSIZEMOVE also covers moving the window. Defer the docked
        // control tree only once a size actually changes, before WinForms layout.
        if (interactiveResize && !layoutDeferred)
        {
            layoutDeferred = true;
            SuspendLayout();
            Region = null; // The original rounded region would clip a growing window.
        }
        base.OnResize(e);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        interactiveResize = false;
        if (layoutDeferred)
        {
            layoutDeferred = false;
            ResumeLayout(true);
            Round();
        }
        base.OnResizeEnd(e);
    }

    void FitToolColumns()
    {
        if (layoutDeferred || list.Columns.Count != 3) return;
        int available = Math.Max(0, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        int categoryWidth = Math.Max(TextRenderer.MeasureText("作業ワークスペース", list.Font).Width + 24, available / 5);
        int dateWidth = Math.Max(TextRenderer.MeasureText("0000-00-00 00:00:00", list.Font).Width + 24, available / 5);
        int nameWidth = Math.Max(120, available - categoryWidth - dateWidth);
        if (list.Columns[1].Width != categoryWidth) list.Columns[1].Width = categoryWidth;
        if (list.Columns[2].Width != dateWidth) list.Columns[2].Width = dateWidth;
        if (list.Columns[0].Width != nameWidth) list.Columns[0].Width = nameWidth;
    }
    void ToggleExpanded(){if(expanded){expanded=false;if(restoredBounds is Rectangle r){Bounds=r;NativeUi.KeepInArea(this,Screen.FromRectangle(r).WorkingArea);}restoredBounds=null;}else{restoredBounds=Bounds;expanded=true;Bounds=Screen.FromControl(this).WorkingArea;}Round();}
    protected override void WndProc(ref Message m)
    {
        // Keep WS_THICKFRAME for the native resize loop, but extend the themed
        // client surface through its otherwise pale non-client border.
        const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84;
        const int WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16, WM_POWERBROADCAST = 0x218;
        if (m.Msg == WM_QUERYENDSESSION) Glaze?.EndSession();
        if (m.Msg == WM_ENDSESSION && m.WParam == 0) Glaze?.ResumeSession();
        if (m.Msg == WM_POWERBROADCAST && (int)m.WParam is 7 or 18) Glaze?.ResumeSession();
        if (m.Msg == WM_NCCALCSIZE) { m.Result = 0; return; }
        base.WndProc(ref m);
        if(m.Msg!=WM_NCHITTEST || m.Result!=(IntPtr)1 || expanded)return;
        long packed=m.LParam.ToInt64();var p=PointToClient(new Point(unchecked((short)(packed&0xffff)),unchecked((short)((packed>>16)&0xffff))));
        int edge=Math.Max(6,DeviceDpi*8/96);
        bool l=p.X<edge,r=p.X>=ClientSize.Width-edge,t=p.Y<edge,b=p.Y>=ClientSize.Height-edge;
        int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:1;
        m.Result=(IntPtr)hit;
    }
    protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.Style|=0x00040000; return cp; } }
    void Round()
    {
        if (!layoutDeferred) NativeUi.RoundWindow(this, expanded ? 0 : palette.Int("CornerRadius", 24, 0, 32));
    }
    internal bool DarkTheme => dark;
    internal void StylePopup(Form form)
    {
        NativeUi.Apply(form, dark);
        void RoundPalette() => NativeUi.RoundWindow(form, palette.Int("CornerRadius", 24, 0, 32));
        form.SizeChanged += (_, _) => RoundPalette();
        form.DpiChanged += (_, _) => RoundPalette();
        RoundPalette();
        AttachDragTree(form);
    }
    void FitTabMetrics()
    {
        NativeUi.FitTabMetrics(tabs,14);
    }
    // Ordinary left-drag works on non-interactive surfaces, including lazily created tabs.
    // Keep text selection, list selection, tab clicks, splitters and scrollbars functional.
    void AttachDragTree(Control c)
    {
        if(c is Form or Panel or Label or GroupBox or UserControl)Drag(c);
        c.ControlAdded+=(_,e)=>AttachDragTree(e.Control!);
        foreach(Control child in c.Controls)AttachDragTree(child);
    }
    void Drag(Control c)
    {
        Point? anchor=null;Point start=default;
        c.MouseDown+=(_,e)=>{if(dragEnabled && c.FindForm() is { } form && (form!=this||!expanded) && e.Button==MouseButtons.Left && ModifierKeys==Keys.None){anchor=Cursor.Position;start=form.Location;c.Capture=true;}};
        c.MouseMove+=(_,_)=>{if(anchor is Point p&&c.Capture&&c.FindForm() is { } form)form.Location=new(start.X+Cursor.Position.X-p.X,start.Y+Cursor.Position.Y-p.Y);};
        c.MouseUp+=(_,_)=>{if(anchor!=null){anchor=null;c.Capture=false;}};
        c.MouseCaptureChanged+=(_,_)=>{if(!c.Capture)anchor=null;};
    }
    protected override void Dispose(bool disposing){if(disposing){toolTabs?.Dispose();}base.Dispose(disposing);}
    internal void Theme(Control c)
    {
        NativeUi.Apply(c,dark);
        if (c is Form dialog && dialog != this) NativeUi.FitToScreen(dialog, DialogHost);
    }
    async Task LoadTools()
    {
        int version=++revision;
        var target=folder;
        status.Text="読み込み中…";
        try
        {
            var history = Task.Run(() =>
            {
                try { return ExecutionHistoryPanel.Latest(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine(e.Message);
                    return new Dictionary<string, DateTimeOffset>();
                }
            });
            var result = await Task.Run(() => Catalog.Read(target)
                .Select(t => (t, $"{t.Name} {t.Path} {t.Kind} {t.Keywords} {t.Category}")).ToArray());
            if (IsDisposed || version != revision) return;
            items=result;
            toolIcons.Clear();
            Filter();
            _ = RefreshWorkspaceIndicators();
            var times = await history;
            if (IsDisposed || version != revision) return;
            foreach (var (key, time) in times)
                if (!latest.TryGetValue(key, out var previous) || time > previous) latest[key] = time;
            foreach (ListViewItem row in list.Items)
                if (row.Tag is Tool tool && LastRunText(tool) is { } time && row.SubItems[2].Text != time)
                    row.SubItems[2].Text = time;
        }
        catch (Exception e) { if (!IsDisposed && version==revision) status.Text=e.Message; }
    }
    DateTimeOffset? LastRun(Tool t)
    {
        if (latest.TryGetValue(ExecutionHistoryPanel.HistoryKey(t), out var time) ||
            latest.TryGetValue(ExecutionHistoryPanel.LegacyKey(t.Kind, t.Path, t.Name), out time)) return time;
        return null;
    }
    string LastRunText(Tool t) => LastRun(t)?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "";
    void Filter()
    {
        if (category.SelectedIndex < 0) return;
        var words = input.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var group = folder == null && category.SelectedIndex != 0 ? category.SelectedItem as string : null;
        var rows = new List<ListViewItem>();
        foreach (var (tool,search) in items)
        {
            if (toolTabs?.IsPinned(tool.Kind) == true || group != null && tool.Category != group) continue;
            if (!words.All(w=>search.Contains(w,StringComparison.OrdinalIgnoreCase))) continue;
            var row = new ListViewItem([tool.Name,tool.Category,LastRunText(tool)]) { Tag=tool };
            ApplyWorkspaceIndicator(row);
            rows.Add(row);
        }
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            list.Items.AddRange(rows.ToArray());
            if (rows.Count > 0) rows[0].Selected=true;
        }
        finally { list.EndUpdate(); }
        back.Visible=folder!=null;
        category.Enabled=folder==null;
        status.Text=$"{rows.Count} 件";
    }
    void ApplyWorkspaceIndicator(ListViewItem row)
    {
        if (row.Tag is not Tool { Kind: "Workspace" } tool) return;
        var state = workspaceBindings != null && Guid.TryParse(tool.Path, out var id)
            ? WorkspaceRunState.Get(id, workspaceBindings, workspaceDesktops) : WorkspaceRunState.State.Unknown;
        var (key, caption) = state switch
        {
            WorkspaceRunState.State.Running => ("running", "起動中"),
            WorkspaceRunState.State.Stopped => ("stopped", "停止中"),
            _ => ("unknown", "未確認")
        };
        // Cache the state key on the row; painting does not reclassify desktop bindings.
        if (row.Name == key) return;
        row.Name = key;
        string text = $"{tool.Name}  [{caption}]";
        if (row.Text != text)
        {
            row.Text = text;
            if (row.ListView == list) list.Invalidate(row.Bounds);
        }
        row.ToolTipText = state switch { WorkspaceRunState.State.Running => "起動中：関連付け済みの仮想デスクトップを確認", WorkspaceRunState.State.Stopped => "停止中：専用デスクトップなし", _ => "状態未確認：互換性または GUID を確認できません" };
    }
    async Task RefreshWorkspaceIndicators()
    {
        if (IsDisposed || Disposing || !Visible || tabs.SelectedIndex != 0 || busy || workspaceStatusBusy || !list.Items.Cast<ListViewItem>().Any(row => row.Tag is Tool { Kind: "Workspace" })) return;
        workspaceStatusBusy = true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var bindings = WorkspaceStore.ReadDesktops();
                HashSet<Guid>? ids = null;
                if (bindings.Values.Any(b => b.Desktop != Guid.Empty) && VirtualDesktopControl.IsSupported)
                    try { ids = VirtualDesktopControl.List().ToHashSet(); } catch (Exception) { /* unknown, not stopped */ }
                return (bindings, ids);
            });
            if (IsDisposed) return;
            workspaceBindings = snapshot.bindings; workspaceDesktops = snapshot.ids;
        }
        catch (Exception) { workspaceBindings = null; workspaceDesktops = null; }
        finally { workspaceStatusBusy = false; }
        if (IsDisposed || Disposing) return;
        foreach (ListViewItem row in list.Items)
            if (row.Tag is Tool { Kind: "Workspace" }) ApplyWorkspaceIndicator(row);
    }
    void EditToolIcon()
    {
        if (busy || list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not Tool tool || tool.Kind == "Workspace") return;
        try
        {
            if (!ToolIcons.Pick(this, tool.IconId, ToolIcons.Default(tool), dark, out var icon) || icon == tool.IconId) return;
            if (tool.Kind == "CustomTool") NativeSettings.SaveCustomToolIcon(tool, icon);
            else ToolIcons.SaveOverride(tool, icon);
            ReloadCatalog();
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "アイコンを設定"); }
    }
    async void OpenTool()
    {
        if(list.SelectedItems.Count==0||list.SelectedItems[0].Tag is not Tool t)return;
        await ExecuteTool(t);
    }
    internal bool CanOpenPalette => Enabled && !busy && !OwnedForms.Any(f=>f.Visible)&&!toolTabs.HasModalWindow;
    internal Action? ShowCommandPalette;
    internal void OpenTab(int index)
    {
        if(index==0){tabs.SelectedIndex=0;Reveal();input.Focus();return;}
        if(index>0&&index<=ToolTabs.DefaultKinds.Length){toolTabs.Open(ToolTabs.DefaultKinds[index-1],false);toolTabs.FocusSearch();}
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if (Enabled && !OwnedForms.Any(f => f.Visible))
        {
            var shortcuts = Shortcuts;
            if (shortcuts.Matches(ShortcutSettings.Id.FocusSearch, keyData) && (tabs.SelectedIndex==0||tabs.SelectedTab?.Tag is "FilesSearch" or "GrepSearch"))
            { if (tabs.SelectedIndex == 0) input.Focus(); else toolTabs.FocusSearch(); return true; }
            if (shortcuts.Matches(ShortcutSettings.Id.PaletteLocal, keyData)) { ShowCommandPalette?.Invoke(); return true; }
            for (int i = 0; i < ShortcutSettings.Tabs.Length; i++)
                if (shortcuts.Matches(ShortcutSettings.Tabs[i], keyData)) { OpenTab(i); return true; }
            if (shortcuts.Matches(ShortcutSettings.Id.Refresh, keyData) && tabs.SelectedIndex == 0) { ReloadCatalog(); return true; }
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    internal async Task ExecuteTool(Tool t,bool fromPalette=false)
    {
        if(busy)return;
        if(t.Kind=="AppFolder"&&!fromPalette){OpenTab(0);folder=t.Path;items=[];input.Clear();_=LoadTools();return;}
        busy=true;var started=DateTimeOffset.Now;string outcome="Failed";string? error=null;
        bool wasTopMost=TopMost;
        bool wasVisible=Visible;
        try{
            if(wasTopMost)TopMost=false;
            if(ToolTabs.CanHost(t.Kind)){toolTabs.Open(t.Kind,true);outcome="Launched";}
            else if(t.Kind=="AppFolder"){Program.Open(t.Path);outcome="Launched";}
            else outcome=CommandRegistry.GetGui(t.Kind).Route=="workspace" ? await Workspaces.Run(this,t.Path) : ToolCommandRunner.Run(this,t);
            status.Text=t.Name+": "+outcome;
            if(wasTopMost && outcome=="Launched")HideToTray();
        }
        catch(Exception e){error=e.Message;MessageBox.Show(this,error,"Win Tools");if(t.Kind=="Workspace")RefreshWorkspaceAvailability();}
        finally
        {
            if(wasTopMost)TopMost=true;
            if(fromPalette&&!wasVisible&&Visible)HideToTray();
            try
            {
                ExecutionHistory.Record(t, started, outcome, error);
                latest[ExecutionHistoryPanel.HistoryKey(t)] = started;
                if (list.Items.Cast<ListViewItem>().FirstOrDefault(row => Equals(row.Tag, t)) is { } row)
                    row.SubItems[2].Text = LastRunText(t);
                if (list.ListViewItemSorter != null) list.Sort();
            }
            catch (Exception e) { status.Text="履歴保存失敗: "+e.Message; }
            busy=false;
            _ = RefreshWorkspaceIndicators();
        }
    }
    internal event Action? WorkspaceOpacityChanged;
    internal void NotifyWorkspaceOpacityChanged() => WorkspaceOpacityChanged?.Invoke();
    internal event Action? WorkspaceAvailabilityChanged;
    internal void RefreshWorkspaceAvailability()
    {
        // Catalog entries and settings are independent of private COM capability.
        WorkspaceAvailabilityChanged?.Invoke();
        _ = RefreshWorkspaceIndicators();
    }
    internal event Action? CatalogChanged;
    internal void ReloadCatalog(){CatalogChanged?.Invoke();_ = LoadTools();}
    internal void ManageCustomTools()
    {
        if(busy)return;
        try
        {
            busy=true;
            using var dialog=NativeSettings.CreateCustomTools(this);
            Theme(dialog);dialog.ShowDialog(this);
        }
        catch(Exception e){MessageBox.Show(this,e.Message,"独自ツールの管理");}
        finally{busy=false;}
    }
    internal void ResetSearchViews()=>toolTabs.ResetSearch();
    internal void TabLayoutChanged(bool membershipChanged){FitTabMetrics();if(membershipChanged)Filter();}
    void InitTab()=>toolTabs.InitSelected();
    internal static bool TabLayoutSmoke(string path)
    {
        using var form=new Launcher(path);
        _=form.Handle;_=form.tabs.Handle;
        bool Fits()
        {
            int textWidth=TextRenderer.MeasureText(form.tabs.TabPages[0].Text,form.tabs.Font).Width;
            int width = form.tabs.GetTabRect(0).Width;
            Console.Error.WriteLine($"Tab fit: font={form.Font.Size}, width={width}, text={textWidth}, dpi={form.tabs.DeviceDpi}");
            return width>=textWidth+12*form.tabs.DeviceDpi/96;
        }
        if(!Fits())return false;
        var shell = form.Controls.OfType<TableLayoutPanel>().Single();
        // Small CI desktops can already be at the maximum tracking size.
        // Shrink from the actual bounds and check the docked client area.
        var minimum = form.MinimumSize;
        form.MinimumSize = Size.Empty;
        var original = form.Size;
        var originalClient = form.ClientSize;
        int layouts = 0;
        shell.SizeChanged += (_, _) => layouts++;
        form.OnResizeBegin(EventArgs.Empty);
        for (int i = 0; i < 30; i++) form.Size -= new Size(2, 1);
        if (layouts != 0 || form.Region != null) return false;
        form.OnResizeEnd(EventArgs.Empty);
        var expected = form.ClientSize - form.Padding.Size;
        Console.Error.WriteLine($"Launcher resize: {layouts} layout change(s) for 30 steps, panel={shell.Size}, expected={expected}.");
        if (layouts != 1 || form.ClientSize == originalClient || shell.Size != expected) return false;
        form.MinimumSize = minimum;
        form.Size = original;
        using (var sample = new ThemedTabs { Size = new Size(520, 150), DrawMode = TabDrawMode.OwnerDrawFixed })
        using (var image = new Bitmap(520, 150))
        {
            sample.TabPages.Add("設定");
            sample.DrawToBitmap(image, sample.ClientRectangle);
            bool dark = NativeUi.ActiveTheme?.Dark ?? ThemeColors.IsDark(sample.BackColor);
            var color = NativeUi.Background(dark);
            if (image.GetPixel(500, 8).ToArgb() != color.ToArgb() || image.GetPixel(1, 100).ToArgb() != color.ToArgb())
            {
                Console.Error.WriteLine("Tab margin color mismatch.");
                return false;
            }
        }
        using var largeFont=new Font(form.Font.FontFamily,18);
        form.Font=largeFont;Application.DoEvents();
        if(!Fits())return false;
        return form.toolTabs.Smoke()&&form.tabs.GetTabRect(0).Width>=20;
    }
}
