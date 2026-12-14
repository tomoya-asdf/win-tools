using System.Diagnostics;
using System.Text.Json;

namespace WinTools;
static class Program
{
    internal static readonly Stopwatch Startup = Stopwatch.StartNew();
    internal static readonly string Base = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static readonly string SupportDir = File.Exists(Path.Combine(Base, "WinTools.Builtins.json")) ? Base : Path.Combine(Base, "bin");
    internal static readonly string Root = SupportDir == Base && Path.GetFileName(Base).Equals("bin", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(Base)! : Base;
    internal static readonly string SearchEngine = Path.Combine(SupportDir, "WinTools.Search.exe");
    internal static readonly string UserDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTools");
    internal static readonly string UserTools = Path.Combine(UserDir, "Tools");
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    internal static readonly Lazy<Icon> AppIcon = new(() => System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application);
    [STAThread] static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--desktop-helper")
        {
            try { return DesktopHelper.Run(args[1..]); }
            catch (Exception) { return 4; } // Never enter the resident launcher or show a dialog.
        }
        ApplicationConfiguration.Initialize();
        Application.AddMessageFilter(new EscapeWindows());
        try
        {
            if (args is ["--apply-update", _, _, _, _]) return ReleaseUpdate.Apply(args[1], int.Parse(args[2]), args[3], args[4]);
            if (args is ["--self-test"] or ["--self-test", "--log", _])
                return RunSelfTest(args.Length == 3 ? args[2] : null);
            if (args is ["--temporary-copy", _] or ["--temporary-copy", _, "--folder", _])
            {
                Open(NativeTemporary.Copy(args[1], args.Length == 4 ? args[3] : null));
                return 0;
            }
            if (args is ["--temporary-clear"] or ["--temporary-clear", _])
            {
                NativeTemporary.Clear(args.Length == 2 ? args[1] : NativeSetup.CopyFolder());
                return 0;
            }
            if (args is ["--folder-compare"] or ["--folder-logs"] or ["--file-monitor"] or ["--work-logs"] or ["--file-inventory"] or ["--sheet-inventory"] or ["--ocr"])
                return NativeTools.RunStandalone(args[0]);
            if (args.Length != 0 && args is not ["--background"])
                throw new ArgumentException("未対応の起動引数です。");
            return Resident.Run(args.Length != 0);
        }
        catch (Exception e)
        {
            if (args.Contains("--self-test")) Console.Error.WriteLine(e);
            else MessageBox.Show(e.Message, "Win Tools", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
    // WinExe may not have a console (including CI). Write diagnostics to an explicit file when requested.
    static int RunSelfTest(string? logPath)
    {
        var previousError = Console.Error;
        using var log = logPath is null ? null : new StreamWriter(logPath, false) { AutoFlush = true };
        if (log is not null) Console.SetError(log);
        try
        {
            Console.Error.WriteLine("Launcher self-test started.");
            bool passed = NativeSmoke.Run(Catalog.Read(null));
            Console.Error.WriteLine(passed ? "Launcher self-test passed." : "Launcher self-test failed (assertion).");
            return passed ? 0 : 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.ToString());
            return 1;
        }
        finally
        {
            if (log is not null) Console.SetError(previousError);
        }
    }
    internal static void Open(string path) { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
}
record Tool(string Name,string Kind,string Path,string? Keywords=null,string? Id=null,string? IconId=null)
{
    public string Category => Kind switch { "AppFolder" or "UserApp" or "CustomTool" => "アプリ", "Workspace"=>"作業ワークスペース", "ExcelMacro"=>"Excel マクロ", "FileInventory" or "SheetInventory"=>"一覧作成", _ when Kind.StartsWith("Temporary")=>"一時保存", _=>"Windows ツール" };
}
record Builtin(string Name,string Kind,string? Path,string? Keywords,bool GuiOnly=false);
static class Catalog
{
    static bool Visible(FileSystemInfo f) => (f.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0 && !f.Name.StartsWith('.') && !f.Name.StartsWith("~$");
    public static List<Tool> Read(string? folder)
    {
        var items=new List<Tool>();
        var overrides = ToolIcons.Overrides();
        Tool WithIcon(Tool tool) => tool with { IconId = overrides.GetValueOrDefault(ToolIcons.OverrideKey(tool)) };
        void Apps(string dir) { if (!Directory.Exists(dir)) return; foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(Visible).OrderBy(f=>f is not DirectoryInfo).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)) items.Add(WithIcon(new(f.Name,f is DirectoryInfo ? "AppFolder" : f.Extension.Equals(".xltm", StringComparison.OrdinalIgnoreCase) ? "ExcelMacro" : "UserApp",f.FullName))); }
        if(folder!=null) { Apps(folder); return items; }
        var definitions=JsonSerializer.Deserialize<Builtin[]>(File.ReadAllText(Path.Combine(Program.SupportDir,"WinTools.Builtins.json")),Program.Json)??[];
        foreach(var b in definitions) { var path=b.GuiOnly?b.Kind:Path.Combine(Program.Root,b.Path??""); items.Add(WithIcon(new(b.Name,b.Kind,path,b.Keywords))); }
        Apps(Program.UserTools);
        var custom=Path.Combine(Program.UserDir,"Tools.json");
        if(File.Exists(custom)) { using var doc=JsonDocument.Parse(File.ReadAllText(custom)); if(doc.RootElement.GetProperty("SchemaVersion").GetInt32()==1) foreach(var t in doc.RootElement.GetProperty("Tools").EnumerateArray()) { var entry=t.Deserialize<Tool>(Program.Json); if(entry!=null && Guid.TryParse(entry.Id,out _) && !string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(entry.Path)) items.Add(entry with {Kind="CustomTool"}); } }
        items.AddRange(Workspaces.Catalog());
        return items;
    }
}
sealed class Launcher : Form, IMessageFilter
{
    readonly Palette palette=new(); readonly TabControl tabs=new(){Dock=DockStyle.Fill,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Fixed,Multiline=true}; readonly TextBox input=new(){Dock=DockStyle.Fill}; readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false}; readonly ComboBox category=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145}; readonly Label status=new(){AutoSize=true}; readonly Button back=new(){Text="上の階層へ",AutoSize=true};
    readonly System.Windows.Forms.Timer workspaceStatusTimer = new() { Interval = 5000 };
    readonly ToolIcons.Renderer toolIcons = new();
    bool workspaceStatusBusy;
    Dictionary<Guid, Workspaces.DesktopBinding>? workspaceBindings;
    HashSet<Guid>? workspaceDesktops;
    readonly int configuredWidth, configuredHeight;
    Rectangle? restoredBounds;
    bool expanded;
    List<Tool> items=[]; string? folder; int revision; bool busy; readonly bool dark; readonly System.Windows.Forms.Timer dismiss=new(){Interval=220};
    readonly Dictionary<string, DateTimeOffset> latest = new(StringComparer.OrdinalIgnoreCase);
    readonly TabPage clipboardPage = new("クリップボード履歴");
    readonly TabPage historyPage = new("ツール実行履歴");
    readonly TabPage settingsPage = new("設定");
    internal TabPage ClipboardPage => clipboardPage;
    internal event Action? RestartRequested;
    // Runtime settings are persisted by ShortcutSettings, not the WinForms designer.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal ShortcutSettings Shortcuts { get; set; } = ShortcutSettings.Defaults();
    internal Action<ShortcutSettings>? ChangeShortcuts;
    internal Func<ShortcutSettings.Id, bool>? IsGlobalShortcutRegistered;
    internal event Action? ExitRequested;
    internal Func<Task>? CheckForUpdates;
    internal Action? RefreshTemporaryCopies;
    internal void RequestExit() => ExitRequested?.Invoke();
    internal void RequestRestart() => RestartRequested?.Invoke();
    internal void HideToTray(){ dismiss.Stop(); Hide(); }
    internal async void Reveal(){
        if (!Visible)
        {
            var startLocation = palette.Choice("StartLocation", "Cursor", "Center", "Cursor", "Last");
            if (startLocation is "Cursor" or "Center")
            {
                var point = Cursor.Position;
                var area = Screen.FromPoint(point).WorkingArea;
                if (expanded) ToggleExpanded();
                NativeUi.FitToArea(this, area);
                Location = startLocation == "Center"
                    ? new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2)
                    : new Point(Math.Clamp(point.X, area.Left, Math.Max(area.Left, area.Right - Width)),
                        Math.Clamp(point.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            }
            Show();
        }
        try
        {
            if (Enabled && !OwnedForms.Any(f => f.Visible) && !WorkspaceDesktop.IsCurrent(Handle))
            {
                Guid current;
                try { current = WorkspaceDesktop.Current(); }
                catch (InvalidOperationException) when (VirtualDesktopControl.IsSupported) { current = await VirtualDesktopControl.CurrentAsync(); }
                if (!IsDisposed && Visible && Enabled && !OwnedForms.Any(f => f.Visible)) WorkspaceDesktop.MoveOwnWindow(Handle, current);
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException)
        { Trace.WriteLine(e.Message); }
        if (IsDisposed || !Visible) return;
        if(WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
        var active = OwnedForms.LastOrDefault(f => f.Visible) ?? this;
        active.Activate();
    }
    bool shown;
    readonly bool dragEnabled;
    bool dragFilterRegistered;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    public Launcher()
    {
        Icon = Program.AppIcon.Value;
        dragEnabled=palette.Bool("DragToMove",true);
        dark=palette.Dark;
        Text="Win Tools"; Font=new Font("Yu Gothic UI",palette.Int("FontSize",10,9,18)); AutoScaleMode=AutoScaleMode.Font; FormBorderStyle=FormBorderStyle.None; ControlBox=false; MinimizeBox=false; MaximizeBox=false; ShowInTaskbar=palette.Bool("ShowInTaskbar",false); TopMost=palette.Bool("AlwaysOnTop",false); Opacity=WindowOpacity; Padding=new Padding(12); KeyPreview=true; DoubleBuffered=true; SuspendLayout();
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        configuredWidth=palette.Int("WindowWidth",1300,700,2400); configuredHeight=palette.Int("WindowHeight",800,460,1600);
        MinimumSize=new Size(Math.Min(700,area.Width),Math.Min(460,area.Height));
        var initial=new Size(configuredWidth,configuredHeight);
        try { using var state=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.UserDir,"WindowState.json"))); var j=state.RootElement;
            if(j.GetProperty("ConfiguredWidth").GetInt32()==configuredWidth && j.GetProperty("ConfiguredHeight").GetInt32()==configuredHeight)
                initial=new Size(Math.Max(MinimumSize.Width,j.GetProperty("Width").GetInt32()),Math.Max(MinimumSize.Height,j.GetProperty("Height").GetInt32()));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) {}
        var location = palette.Choice("StartLocation", "Cursor", "Center", "Cursor", "Last");
        var point = Cursor.Position;
        bool center = location == "Center";
        if (location == "Last")
        {
            try
            {
                using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.UserDir, "WindowState.json")));
                point = new Point(state.RootElement.GetProperty("X").GetInt32(), state.RootElement.GetProperty("Y").GetInt32());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            { center = true; }
        }
        area = Screen.FromPoint(point).WorkingArea;
        ClientSize = initial;
        NativeUi.FitToArea(this, area);
        StartPosition = FormStartPosition.Manual;
        Location = center
            ? new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2)
            : new Point(Math.Clamp(point.X, area.Left, area.Right - Width), Math.Clamp(point.Y, area.Top, area.Bottom - Height));
        tabs.DrawItem+=(_,e)=>NativeUi.DrawTab(tabs,e,dark);
        var page=new TabPage("ツール検索"); tabs.TabPages.Add(page); tabs.TabPages.Add(new TabPage("ファイル検索"));tabs.TabPages.Add(new TabPage("Grep検索"));tabs.TabPages.AddRange([clipboardPage,historyPage,settingsPage]);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));page.Controls.Add(grid);
        var top=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3};top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));input.PlaceholderText="ツール名・キーワードで検索";input.Margin=new Padding(0,8,8,12);top.Controls.Add(input,0,0);top.Controls.Add(category,1,0);top.Controls.Add(back,2,0);grid.Controls.Add(top,0,0);category.Items.AddRange(new object[]{"すべて","一覧作成","一時保存","Windows ツール","アプリ","Excel マクロ"});category.Items.Add("作業ワークスペース");category.SelectedIndex=0;
        category.DropDownWidth = 190;
        list.Columns.Add("名前",490);list.Columns.Add("カテゴリ",180);list.Columns.Add("最終実行日時",190);
        list.ShowItemToolTips = true;
        list.OwnerDraw = true;
        list.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        list.DrawItem += (_, e) => e.DrawDefault = false;
        list.DrawSubItem += (_, e) => WorkspaceStatusDrawing.Draw(list, e, (g, bounds, row, color) =>
        {
            if (row.Tag is not Tool tool) return;
            if (tool.Kind == "Workspace")
                toolIcons.Draw(g, bounds, null, "workspace", WorkspaceStatusDrawing.MarkerColor(row.Name) ?? Color.Gray);
            else toolIcons.Draw(g, bounds, tool.IconId, ToolIcons.Default(tool), color);
        });
        var iconMenu = new ContextMenuStrip();
        iconMenu.Items.Add("アイコンを設定…", null, (_, _) => EditToolIcon());
        iconMenu.Opening += (_, e) => e.Cancel = busy || list.SelectedItems.Count != 1 ||
            list.SelectedItems[0].Tag is not Tool { Kind: not "Workspace" };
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
        var footer=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        footer.Controls.Add(Button("開く",OpenTool));footer.Controls.Add(Button("更新",()=>_ = LoadTools()));
        footer.Controls.Add(Button("独自ツールの管理", () =>
        {
            try { NativeSettings.CustomTools(this); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "独自ツールの管理"); }
        }));
        footer.Controls.Add(Button("作業ワークスペースの管理", async () =>
        {
            if (busy) return;
            try { busy = true; await Workspaces.Manage(this); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "作業ワークスペースの管理"); }
            finally { busy = false; RefreshWorkspaceAvailability(); }
        }));
        footer.Controls.Add(status);grid.Controls.Add(footer,0,2);
        // Auto-sized outer rows reserve enough height for the heading and the close button at any font size.
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading=new Label{Text="Win Tools",AutoSize=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,Math.Max(15,Font.Size+3),FontStyle.Bold),Padding=new Padding(4,5,4,5),Margin=new Padding(0,0,0,4)};
        var windowFooter=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=new Padding(0)};
        windowFooter.Controls.Add(Button("閉じる",HideToTray));
        shell.Controls.Add(heading,0,0);shell.Controls.Add(tabs,0,1);shell.Controls.Add(windowFooter,0,2);Controls.Add(shell);
        heading.DoubleClick+=(_,_)=>ToggleExpanded();
        tabs.HandleCreated+=(_,_)=>FitTabMetrics();tabs.FontChanged+=(_,_)=>FitTabMetrics();tabs.DpiChangedAfterParent+=(_,_)=>FitTabMetrics();
        input.TextChanged+=(_,_)=>Filter();category.SelectedIndexChanged+=(_,_)=>Filter();list.ItemActivate+=(_,_)=>OpenTool();back.Click+=(_,_)=>{var parent=folder==null?null:Path.GetDirectoryName(folder);folder=string.Equals(parent,Program.UserTools,StringComparison.OrdinalIgnoreCase)?null:parent;items=[];input.Clear();_=LoadTools();};
        input.KeyDown+=(_,e)=>{if(e.Modifiers==Keys.None && e.KeyCode==Keys.Enter){OpenTool();e.SuppressKeyPress=true;}else if(e.Modifiers==Keys.None && (e.KeyCode is Keys.Up or Keys.Down) && list.Items.Count>0){int i=list.SelectedIndices.Count>0?list.SelectedIndices[0]:0;i=Math.Clamp(i+(e.KeyCode==Keys.Down?1:-1),0,list.Items.Count-1);list.Items[i].Selected=true;list.Items[i].EnsureVisible();e.SuppressKeyPress=true;}};
        tabs.SelectedIndexChanged+=(_,_)=>{InitTab(); _ = RefreshWorkspaceIndicators();};
        Shown+=(_,_)=>{shown=true;if(dragEnabled){Application.AddMessageFilter(this);dragFilterRegistered=true;}FitTabMetrics();input.Focus();if(Environment.GetEnvironmentVariable("WINTOOLS_STARTUP_TRACE")=="1")Debug.WriteLine($"[WinTools startup] Window shown: {Program.Startup.ElapsedMilliseconds} ms");_=LoadTools();};
        dismiss.Tick+=(_,_)=>CheckDismiss();
        Deactivate+=(_,_)=>{if(shown&&palette.Bool("CloseOnDeactivate",false))dismiss.Start();};
        Activated+=(_,_)=>{dismiss.Stop(); _ = RefreshWorkspaceIndicators();};
        FormClosed+=(_,_)=>{RemoveDragFilter();if(!shown)return;try{Directory.CreateDirectory(Program.UserDir);File.WriteAllText(Path.Combine(Program.UserDir,"WindowState.json"),JsonSerializer.Serialize(new{X=(restoredBounds??Bounds).X,Y=(restoredBounds??Bounds).Y,Width=(restoredBounds??Bounds).Width,Height=(restoredBounds??Bounds).Height,ConfiguredWidth=configuredWidth,ConfiguredHeight=configuredHeight}));}catch{}};
        SizeChanged+=(_,_)=>Round();DpiChanged+=(_,_)=>Round();list.ClientSizeChanged+=(_,_)=>FitToolColumns();FitToolColumns();Round();Theme(this);if(dragEnabled)AttachDragTree(this);ResumeLayout(true);
    }
    internal static Button Button(string text,Action? action=null){var b=new Button{Text=text,AutoSize=true,Padding=new Padding(9,4,9,4),MinimumSize=new Size(0,30),Margin=new Padding(3,4,3,4)};if(action!=null)b.Click+=(_,_)=>action();return b;}
    // A deactivation can be temporary (owned dialog, native file picker or UAC).
    // Keep checking until external focus is stable; never close an active modal operation.
    void CheckDismiss(){
        if(IsDisposed||!Visible||!shown||!palette.Bool("CloseOnDeactivate",false)){dismiss.Stop();return;}
        if(ContainsFocus||Form.ActiveForm==this){dismiss.Stop();return;}
        if(busy||!Enabled||WindowState==FormWindowState.Minimized||NativeUi.HasOpenCombo(this))return;
        var foreground=GetForegroundWindow();if(foreground==IntPtr.Zero)return;
        if(GetAncestor(foreground,3)==Handle)return;
        GetWindowThreadProcessId(foreground,out uint processId);
        if(processId==(uint)Environment.ProcessId)return;
        HideToTray();
    }
    void FitToolColumns()
    {
        if (list.Columns.Count != 3) return;
        int available = Math.Max(0, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        list.Columns[1].Width = Math.Max(TextRenderer.MeasureText("作業ワークスペース", list.Font).Width + 24, available / 5);
        list.Columns[2].Width = Math.Max(TextRenderer.MeasureText("0000-00-00 00:00:00", list.Font).Width + 24, available / 5);
        list.Columns[0].Width = Math.Max(120, available - list.Columns[1].Width - list.Columns[2].Width);
    }
    void ToggleExpanded(){if(expanded){expanded=false;if(restoredBounds is Rectangle r)Bounds=r;restoredBounds=null;}else{restoredBounds=Bounds;expanded=true;Bounds=Screen.FromControl(this).WorkingArea;}Round();}
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST=0x84;
        base.WndProc(ref m);
        if(m.Msg!=WM_NCHITTEST || m.Result!=(IntPtr)1 || expanded)return;
        long packed=m.LParam.ToInt64();var p=PointToClient(new Point(unchecked((short)(packed&0xffff)),unchecked((short)((packed>>16)&0xffff))));
        int edge=Math.Max(6,DeviceDpi*8/96);
        bool l=p.X<edge,r=p.X>=ClientSize.Width-edge,t=p.Y<edge,b=p.Y>=ClientSize.Height-edge;
        int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:1;
        m.Result=(IntPtr)hit;
    }
    protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.Style|=0x00040000; return cp; } }
    void Round() => NativeUi.RoundWindow(this, expanded ? 0 : palette.Int("CornerRadius", 24, 0, 32));
    double WindowOpacity => palette.Int("OpacityPercent", 96, 50, 100) / 100d;
    internal bool DarkTheme => dark;
    internal void StyleCommandPalette(Form form)
    {
        form.Font = Font;
        form.Opacity = WindowOpacity;
        NativeUi.Apply(form, dark);
        void RoundPalette() => NativeUi.RoundWindow(form, palette.Int("CornerRadius", 24, 0, 32));
        form.SizeChanged += (_, _) => RoundPalette();
        form.DpiChanged += (_, _) => RoundPalette();
        RoundPalette();
    }
    void FitTabMetrics()
    {
        if(!tabs.IsHandleCreated||tabs.TabCount==0)return;
        using var graphics=tabs.CreateGraphics();
        var sizes=tabs.TabPages.Cast<TabPage>().Select(p=>TextRenderer.MeasureText(graphics,p.Text,tabs.Font,new Size(int.MaxValue,int.MaxValue),TextFormatFlags.SingleLine|TextFormatFlags.NoPadding)).ToArray();
        int padding=Math.Max(16,24*tabs.DeviceDpi/96);
        var size=new Size(sizes.Max(s=>s.Width)+padding,sizes.Max(s=>s.Height)+padding/2);
        if(tabs.ItemSize!=size)tabs.ItemSize=size;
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
        c.MouseDown+=(_,e)=>{if(!expanded&&e.Button==MouseButtons.Left){anchor=Cursor.Position;start=Location;c.Capture=true;}};
        c.MouseMove+=(_,_)=>{if(anchor is Point p&&c.Capture)Location=new(start.X+Cursor.Position.X-p.X,start.Y+Cursor.Position.Y-p.Y);};
        c.MouseUp+=(_,_)=>{if(anchor!=null){anchor=null;c.Capture=false;}};
        c.MouseCaptureChanged+=(_,_)=>{if(!c.Capture)anchor=null;};
    }
    // Alt+left-drag can start on any client control without stealing normal click/selection gestures.
    public bool PreFilterMessage(ref Message m)
    {
        if(m.Msg!=0x0201||expanded||IsDisposed||!Enabled||(ModifierKeys&Keys.Alt)==0)return false;
        var target=Control.FromChildHandle(m.HWnd);
        if(target==null||target.FindForm()!=this)return false;
        var p=Cursor.Position;ReleaseCapture();
        SendMessage(Handle,0x00A1,(IntPtr)2,(IntPtr)(((int)(ushort)p.Y<<16)|(ushort)p.X));
        return true;
    }
    void RemoveDragFilter(){if(dragFilterRegistered){Application.RemoveMessageFilter(this);dragFilterRegistered=false;}}
    protected override void Dispose(bool disposing){if(disposing){RemoveDragFilter();dismiss.Dispose();}base.Dispose(disposing);}
    internal void Theme(Control c)
    {
        NativeUi.Apply(c,dark);
        if (c is Form dialog && dialog != this) NativeUi.FitToScreen(dialog, this);
    }
    async Task LoadTools()
    {
        int version=++revision;
        var target=folder;
        status.Text="読み込み中…";
        try
        {
            var (result, history) = await Task.Run(() =>
            {
                var catalog = Catalog.Read(target);
                try { return (catalog, ExecutionHistoryPanel.Latest()); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine(e.Message);
                    return (catalog, new Dictionary<string, DateTimeOffset>());
                }
            });
            if (IsDisposed || version != revision) return;
            foreach (var (key, time) in history)
                if (!latest.TryGetValue(key, out var previous) || time > previous) latest[key] = time;
            items=result;
            toolIcons.Clear();
            Filter();
            _ = RefreshWorkspaceIndicators();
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
    void Filter(){if(category.SelectedIndex<0)return;var words=input.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);list.BeginUpdate();try{list.Items.Clear();foreach(var t in items){if(folder==null&&category.SelectedIndex!=0&&t.Category!=(string?)category.SelectedItem)continue;if(!words.All(w=>($"{t.Name} {t.Path} {t.Kind} {t.Keywords} {t.Category}").Contains(w,StringComparison.OrdinalIgnoreCase)))continue;var row=new ListViewItem([t.Name,t.Category,LastRunText(t)]){Tag=t}; ApplyWorkspaceIndicator(row); list.Items.Add(row);}if(list.Items.Count>0)list.Items[0].Selected=true;}finally{list.EndUpdate();}back.Visible=folder!=null;category.Enabled=folder==null;status.Text=$"{list.Items.Count} 件";}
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
                var bindings = Workspaces.ReadDesktops();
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
        list.BeginUpdate();
        try { foreach (ListViewItem row in list.Items) ApplyWorkspaceIndicator(row); }
        finally { list.EndUpdate(); }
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
    internal bool CanOpenPalette => Enabled && !busy && !OwnedForms.Any(f=>f.Visible);
    internal Action? ShowCommandPalette;
    internal void OpenTab(int index)
    {
        tabs.SelectedIndex=index;InitTab();Reveal();
        if(index==0)input.Focus();else tabs.SelectedTab?.Controls.OfType<SearchPanel>().FirstOrDefault()?.FocusSearch();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if (Enabled && !OwnedForms.Any(f => f.Visible))
        {
            var shortcuts = Shortcuts;
            if (shortcuts.Matches(ShortcutSettings.Id.FocusSearch, keyData) && tabs.SelectedIndex is >= 0 and <= 2)
            { if (tabs.SelectedIndex == 0) input.Focus(); else tabs.SelectedTab?.Controls.OfType<SearchPanel>().FirstOrDefault()?.FocusSearch(); return true; }
            if (shortcuts.Matches(ShortcutSettings.Id.PaletteLocal, keyData)) { ShowCommandPalette?.Invoke(); return true; }
            for (int i = 0; i < ShortcutSettings.Tabs.Length; i++)
                if (shortcuts.Matches(ShortcutSettings.Tabs[i], keyData)) { OpenTab(i); return true; }
            if (shortcuts.Matches(ShortcutSettings.Id.Refresh, keyData) && tabs.SelectedIndex == 0) { ReloadCatalog(); return true; }
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    internal async Task ExecuteTool(Tool t)
    {
        if(busy)return;
        if(t.Kind=="AppFolder"){OpenTab(0);folder=t.Path;items=[];input.Clear();_=LoadTools();return;}
        busy=true;var started=DateTimeOffset.Now;string outcome="Failed";string? error=null;
        bool wasTopMost=TopMost;
        try{
            if(wasTopMost)TopMost=false;
            outcome=t.Kind=="Workspace" ? await Workspaces.Run(this,t.Path) : NativeTools.Run(this,t);status.Text=t.Name+": "+outcome;
            if(wasTopMost && outcome=="Launched")HideToTray();
        }
        catch(Exception e){error=e.Message;MessageBox.Show(this,error,"Win Tools");if(t.Kind=="Workspace")RefreshWorkspaceAvailability();}
        finally
        {
            if(wasTopMost)TopMost=true;
            try
            {
                NativeTools.Record(t, started, outcome, error);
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
    internal void ReloadCatalog()=>_ = LoadTools();
    internal void ResetSearchViews(){foreach(var page in new[]{tabs.TabPages[1],tabs.TabPages[2]}){foreach(Control c in page.Controls.Cast<Control>().ToArray())c.Dispose();}InitTab();}
    void InitTab(){var page=tabs.SelectedTab;if(page==null||tabs.SelectedIndex==0||page.Controls.Count>0)return;if(tabs.SelectedIndex is 1 or 2){page.Controls.Add(new SearchPanel(this,tabs.SelectedIndex==1?"files":"grep"));}else if(page==historyPage){ExecutionHistoryPanel.Build(this,page);}else if(page==settingsPage){NativeSettings.Build(this,page);}Theme(page);}
}
