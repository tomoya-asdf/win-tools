using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinTools;
static class Program
{
    internal static readonly Stopwatch Startup = Stopwatch.StartNew();
    internal static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    internal static readonly string UserDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTools");
    internal static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    [STAThread] static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try { if(args.Length>0 && args[0]=="--temporary-copy") { if(args.Length is not (2 or 4) || (args.Length==4 && args[2]!="--folder"))throw new ArgumentException("--temporary-copy PATH [--folder PATH]"); Program.Open(NativeTemporary.Copy(args[1],args.Length==4?args[3]:null)); return 0; } if(args.Length>0 && args[0]=="--temporary-clear") { if(args.Length>2)throw new ArgumentException("--temporary-clear [PATH]"); NativeTemporary.Clear(args.Length==2?args[1]:NativeSetup.CopyFolder());return 0; } if(args.Length>0 && args[0]=="--temporary-watch") { if(args.Length>2)throw new ArgumentException("--temporary-watch [PATH]"); NativeTemporary.Watch(args.Length==2?args[1]:NativeSetup.CopyFolder());return 0; } if(args.Contains("--folder-logs")){using var logOwner=new Launcher(); NativeTools.FolderLogs(logOwner);return 0;} if(args.Contains("--self-test")) { _ = new Palette(); var tools = Catalog.Read(null); return NativeSmoke.Run(tools) ? 0 : 2; } if(args.Length!=0)throw new ArgumentException("未対応の起動引数です。"); using var form = new Launcher(); Application.Run(form); return 0; }
        catch (Exception e) { if(!args.Contains("--self-test")) MessageBox.Show(e.Message, "Win Tools", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }
    internal static void Open(string path) { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
}
// Read only the scalar subset produced by the existing palette writer; never execute PSD1.
sealed class Palette
{
    readonly Dictionary<string,string> values = new(StringComparer.OrdinalIgnoreCase);
    public Palette()
    {
        foreach (var path in new[] { Path.Combine(Program.Root,"WinToolsPalette.psd1"), Path.Combine(Program.UserDir,"WinToolsPalette.psd1") })
        try {
            var entries = File.ReadLines(path).Select(l => Regex.Match(l, @"^\s*(\w+)\s*=\s*(?:'([A-Za-z]+)'|(\$true|\$false|\d+))\s*;?\s*(?:#.*)?$", RegexOptions.IgnoreCase)).Where(m=>m.Success).ToArray();
            var version = entries.LastOrDefault(m=>m.Groups[1].Value.Equals("SchemaVersion",StringComparison.OrdinalIgnoreCase));
            if(version != null && version.Groups[3].Value is not ("1" or "2")) continue;
            foreach(var m in entries) values[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        } catch (IOException) {} catch (UnauthorizedAccessException) {}
    }
    public int Int(string key,int fallback,int min,int max) => values.TryGetValue(key,out var s)&&int.TryParse(s,out var n)&&n>=min&&n<=max?n:fallback;
    public bool Bool(string key,bool fallback) => values.TryGetValue(key,out var s) ? s.ToLowerInvariant() switch { "$true"=>true,"$false"=>false,_=>fallback } : fallback;
    public string Choice(string key,string fallback,params string[] choices) => values.TryGetValue(key,out var s)&&choices.Contains(s)?s:fallback;
    public bool Dark => Choice("Theme","System","System","Light","Dark") switch { "Dark"=>true,"Light"=>false,_=> Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int i && i==0 };
}
record Tool(string Name,string Kind,string Path,string? Keywords=null,string? Id=null)
{
    public string Category => Kind switch { "AppFolder" or "UserApp" or "CustomTool" => "アプリ", "ExcelMacro"=>"Excel マクロ", _ when Kind.StartsWith("Temporary")=>"一時保存", _=>"Windows ツール" };
}
record Builtin(string Name,string Kind,string? Path,string? Keywords,bool GuiOnly=false);
static class Catalog
{
    static bool Visible(FileSystemInfo f) => (f.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0 && !f.Name.StartsWith('.') && !f.Name.StartsWith("~$");
    public static List<Tool> Read(string? folder)
    {
        var items=new List<Tool>();
        void Apps(string dir) { if (!Directory.Exists(dir)) return; foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(Visible).OrderBy(f=>f is not DirectoryInfo).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)) items.Add(new(f.Name,f is DirectoryInfo?"AppFolder":"UserApp",f.FullName)); }
        if(folder!=null) { Apps(folder); return items; }
        var definitions=JsonSerializer.Deserialize<Builtin[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"WinTools.Builtins.json")),Program.Json)??[];
        foreach(var b in definitions) { var path=b.GuiOnly?b.Kind:Path.Combine(Program.Root,b.Path??""); items.Add(new(b.Name,b.Kind,path,b.Keywords)); }
        Apps(Path.Combine(Program.Root,"apps"));
        var custom=Path.Combine(Program.UserDir,"Tools.json");
        if(File.Exists(custom)) { using var doc=JsonDocument.Parse(File.ReadAllText(custom)); if(doc.RootElement.GetProperty("SchemaVersion").GetInt32()==1) foreach(var t in doc.RootElement.GetProperty("Tools").EnumerateArray()) { var entry=t.Deserialize<Tool>(Program.Json); if(entry!=null && Guid.TryParse(entry.Id,out _) && !string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(entry.Path)) items.Add(entry with {Kind="CustomTool"}); } }
        var pending=new Stack<string>(); var macro=Path.Combine(Program.Root,"tools","excel-macros"); if(Directory.Exists(macro))pending.Push(macro);
        while(pending.TryPop(out var dir)) { foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(Visible)) { if(f.Name.Contains(".local.",StringComparison.OrdinalIgnoreCase)||f.Name.Contains(".secrets.",StringComparison.OrdinalIgnoreCase)||f.Name.Contains(".credentials.",StringComparison.OrdinalIgnoreCase))continue; if(f is DirectoryInfo) { if(!new[]{"data","input","output","local"}.Contains(f.Name,StringComparer.OrdinalIgnoreCase))pending.Push(f.FullName); } else if(new[]{".xlsm",".xlsb",".xlam",".xltm"}.Contains(f.Extension,StringComparer.OrdinalIgnoreCase))items.Add(new(Path.GetRelativePath(macro,f.FullName),"ExcelMacro",f.FullName)); } }
        return items;
    }
}
sealed class Launcher : Form, IMessageFilter
{
    readonly Palette palette=new(); readonly TabControl tabs=new(){Dock=DockStyle.Fill,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Fixed,Multiline=true}; readonly TextBox input=new(){Dock=DockStyle.Fill}; readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false}; readonly ComboBox category=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145}; readonly Label status=new(){AutoSize=true}; readonly Button back=new(){Text="上の階層へ",AutoSize=true};
    readonly int configuredWidth, configuredHeight;
    Rectangle? restoredBounds;
    bool expanded;
    List<Tool> items=[]; string? folder; int revision; bool busy; readonly bool dark; readonly Color bg,fg,surface; readonly System.Windows.Forms.Timer dismiss=new(){Interval=220};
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
        dragEnabled=palette.Bool("DragToMove",true);
        dark=palette.Dark; bg=ColorTranslator.FromHtml(dark?"#20242C":"#F5F7FA"); fg=ColorTranslator.FromHtml(dark?"#F1F3F5":"#20242C"); surface=ColorTranslator.FromHtml(dark?"#2C323D":"#FFFFFF");
        Text="Win Tools"; Font=new Font("Yu Gothic UI",palette.Int("FontSize",10,9,18)); AutoScaleMode=AutoScaleMode.Font; FormBorderStyle=FormBorderStyle.None; ControlBox=false; MinimizeBox=false; MaximizeBox=false; ShowInTaskbar=palette.Bool("ShowInTaskbar",false); TopMost=palette.Bool("AlwaysOnTop",false); Opacity=palette.Int("OpacityPercent",96,50,100)/100d; Padding=new Padding(12); KeyPreview=true; DoubleBuffered=true; SuspendLayout();
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        configuredWidth=palette.Int("WindowWidth",860,700,2400); configuredHeight=palette.Int("WindowHeight",560,460,1600);
        MinimumSize=new Size(Math.Min(700,area.Width),Math.Min(460,area.Height));
        var initial=new Size(configuredWidth,configuredHeight);
        try { using var state=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.UserDir,"WindowState.json"))); var j=state.RootElement;
            if(j.GetProperty("ConfiguredWidth").GetInt32()==configuredWidth && j.GetProperty("ConfiguredHeight").GetInt32()==configuredHeight)
                initial=new Size(Math.Max(MinimumSize.Width,j.GetProperty("Width").GetInt32()),Math.Max(MinimumSize.Height,j.GetProperty("Height").GetInt32()));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) {}
        ClientSize=new Size(Math.Min(area.Width,initial.Width),Math.Min(area.Height,initial.Height)); StartPosition=FormStartPosition.CenterScreen;
        var location=palette.Choice("StartLocation","Center","Center","Cursor","Last"); if(location!="Center") { var point=Cursor.Position; if(location=="Last")try{using var j=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.UserDir,"WindowState.json")));point=new(j.RootElement.GetProperty("X").GetInt32(),j.RootElement.GetProperty("Y").GetInt32());}catch{point=new(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);} area=Screen.FromPoint(point).WorkingArea;StartPosition=FormStartPosition.Manual;Location=new(Math.Max(area.Left,Math.Min(point.X,area.Right-Width)),Math.Max(area.Top,Math.Min(point.Y,area.Bottom-Height))); }
        tabs.DrawItem+=(_,e)=>NativeUi.DrawTab(tabs,e,dark);
        var page=new TabPage("ツール検索"); tabs.TabPages.Add(page); tabs.TabPages.Add(new TabPage("ファイル検索"));tabs.TabPages.Add(new TabPage("Grep検索"));tabs.TabPages.Add(new TabPage("セットアップ"));tabs.TabPages.Add(new TabPage("設定"));
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));page.Controls.Add(grid);
        var top=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3};top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));input.PlaceholderText="ツール名・キーワードで検索";input.Margin=new Padding(0,8,8,12);top.Controls.Add(input,0,0);top.Controls.Add(category,1,0);top.Controls.Add(back,2,0);grid.Controls.Add(top,0,0);category.Items.AddRange(new object[]{"すべて","Windows ツール","一時保存","アプリ","Excel マクロ"});category.SelectedIndex=0;
        list.Columns.Add("名前",490);list.Columns.Add("カテゴリ",145);grid.Controls.Add(list,0,1);var footer=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};footer.Controls.Add(Button("更新",()=>_ = LoadTools()));footer.Controls.Add(Button("開く",OpenTool));footer.Controls.Add(status);grid.Controls.Add(footer,0,2);
        // Auto-sized outer rows reserve enough height for the heading and the close button at any font size.
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0)};
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading=new Label{Text="Win Tools",AutoSize=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,Math.Max(15,Font.Size+3),FontStyle.Bold),Padding=new Padding(4,5,4,5),Margin=new Padding(0,0,0,4)};
        var windowFooter=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=new Padding(0)};
        windowFooter.Controls.Add(Button("閉じる",Close));
        shell.Controls.Add(heading,0,0);shell.Controls.Add(tabs,0,1);shell.Controls.Add(windowFooter,0,2);Controls.Add(shell);
        heading.DoubleClick+=(_,_)=>ToggleExpanded();
        tabs.HandleCreated+=(_,_)=>FitTabMetrics();tabs.FontChanged+=(_,_)=>FitTabMetrics();tabs.DpiChangedAfterParent+=(_,_)=>FitTabMetrics();
        input.TextChanged+=(_,_)=>Filter();category.SelectedIndexChanged+=(_,_)=>Filter();list.ItemActivate+=(_,_)=>OpenTool();back.Click+=(_,_)=>{var parent=folder==null?null:Path.GetDirectoryName(folder);folder=string.Equals(parent,Path.Combine(Program.Root,"apps"),StringComparison.OrdinalIgnoreCase)?null:parent;items=[];input.Clear();_=LoadTools();};
        input.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){OpenTool();e.SuppressKeyPress=true;}else if((e.KeyCode is Keys.Up or Keys.Down) && list.Items.Count>0){int i=list.SelectedIndices.Count>0?list.SelectedIndices[0]:0;i=Math.Clamp(i+(e.KeyCode==Keys.Down?1:-1),0,list.Items.Count-1);list.Items[i].Selected=true;list.Items[i].EnsureVisible();e.SuppressKeyPress=true;}};
        tabs.SelectedIndexChanged+=(_,_)=>InitTab();KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){Close();e.SuppressKeyPress=true;}if(e.Control&&e.KeyCode==Keys.F){if(tabs.SelectedIndex==0)input.Focus();else tabs.SelectedTab?.Controls.OfType<SearchPanel>().FirstOrDefault()?.FocusSearch();e.SuppressKeyPress=true;}};
        Shown+=(_,_)=>{shown=true;if(dragEnabled){Application.AddMessageFilter(this);dragFilterRegistered=true;}FitTabMetrics();input.Focus();if(Environment.GetEnvironmentVariable("WINTOOLS_STARTUP_TRACE")=="1")Debug.WriteLine($"[WinTools startup] Window shown: {Program.Startup.ElapsedMilliseconds} ms");_=LoadTools();};
        dismiss.Tick+=(_,_)=>CheckDismiss();
        Deactivate+=(_,_)=>{if(shown&&palette.Bool("CloseOnDeactivate",true))dismiss.Start();};
        Activated+=(_,_)=>dismiss.Stop();
        FormClosed+=(_,_)=>{RemoveDragFilter();dismiss.Dispose();try{Directory.CreateDirectory(Program.UserDir);File.WriteAllText(Path.Combine(Program.UserDir,"WindowState.json"),JsonSerializer.Serialize(new{X=(restoredBounds??Bounds).X,Y=(restoredBounds??Bounds).Y,Width=(restoredBounds??Bounds).Width,Height=(restoredBounds??Bounds).Height,ConfiguredWidth=configuredWidth,ConfiguredHeight=configuredHeight}));}catch{}};
        SizeChanged+=(_,_)=>Round();list.ClientSizeChanged+=(_,_)=>FitToolColumns();FitToolColumns();Round();Theme(this);if(dragEnabled)AttachDragTree(this);ResumeLayout(true);
    }
    internal static Button Button(string text,Action action){var b=new Button{Text=text,AutoSize=true,Padding=new Padding(9,4,9,4),MinimumSize=new Size(0,30),Margin=new Padding(3,4,3,4)};b.Click+=(_,_)=>action();return b;}
    // A deactivation can be temporary (owned dialog, native file picker or UAC).
    // Keep checking until external focus is stable; never close an active modal operation.
    void CheckDismiss(){
        if(IsDisposed||!shown||!palette.Bool("CloseOnDeactivate",true)){dismiss.Stop();return;}
        if(ContainsFocus||Form.ActiveForm==this){dismiss.Stop();return;}
        if(busy||!Enabled||WindowState==FormWindowState.Minimized||NativeUi.HasOpenCombo(this))return;
        var foreground=GetForegroundWindow();if(foreground==IntPtr.Zero)return;
        if(GetAncestor(foreground,3)==Handle)return;
        GetWindowThreadProcessId(foreground,out uint processId);
        if(processId==(uint)Environment.ProcessId)return;
        dismiss.Stop();Close();
    }
    void FitToolColumns(){if(list.Columns.Count!=2)return;int available=Math.Max(0,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);list.Columns[1].Width=Math.Max(110,available/4);list.Columns[0].Width=Math.Max(160,available-list.Columns[1].Width);}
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
    void Round(){if(expanded||palette.Int("CornerRadius",12,0,32)==0){var previous=Region;Region=null;previous?.Dispose();return;}int d=Math.Min(palette.Int("CornerRadius",12,0,32)*2,Math.Min(ClientSize.Width,ClientSize.Height));if(d<=0)return;using var path=new GraphicsPath();path.AddArc(0,0,d,d,180,90);path.AddArc(Width-d,0,d,d,270,90);path.AddArc(Width-d,Height-d,d,d,0,90);path.AddArc(0,Height-d,d,d,90,90);path.CloseFigure();var old=Region;Region=new Region(path);old?.Dispose();}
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
    protected override void Dispose(bool disposing){if(disposing)RemoveDragFilter();base.Dispose(disposing);}
    internal void Theme(Control c)=>NativeUi.Apply(c,dark);
    async Task LoadTools(){int version=++revision;var target=folder;status.Text="読み込み中…";try{var result=await Task.Run(()=>Catalog.Read(target));if(IsDisposed||version!=revision)return;items=result;Filter();}catch(Exception e){if(!IsDisposed&&version==revision)status.Text=e.Message;} }
    void Filter(){if(category.SelectedIndex<0)return;var words=input.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);list.BeginUpdate();try{list.Items.Clear();foreach(var t in items){if(folder==null&&category.SelectedIndex!=0&&t.Category!=(string?)category.SelectedItem)continue;if(!words.All(w=>($"{t.Name} {t.Path} {t.Kind} {t.Keywords} {t.Category}").Contains(w,StringComparison.OrdinalIgnoreCase)))continue;var row=new ListViewItem(t.Name){Tag=t};row.SubItems.Add(t.Category);list.Items.Add(row);}if(list.Items.Count>0)list.Items[0].Selected=true;}finally{list.EndUpdate();}back.Visible=folder!=null;category.Enabled=folder==null;status.Text=$"{list.Items.Count} 件";}
    void OpenTool()
    {
        if(busy||list.SelectedItems.Count==0||list.SelectedItems[0].Tag is not Tool t)return;
        if(t.Kind=="AppFolder"){folder=t.Path;items=[];input.Clear();_=LoadTools();return;}
        busy=true;var started=DateTimeOffset.Now;string outcome="Failed";string? error=null;
        try{outcome=NativeTools.Run(this,t);status.Text=t.Name+": "+outcome;}
        catch(Exception e){error=e.Message;MessageBox.Show(this,error,"Win Tools");}
        finally{try{NativeTools.Record(t,started,outcome,error);}catch(Exception e){status.Text="履歴保存失敗: "+e.Message;}busy=false;}
    }
    internal void ReloadCatalog()=>_ = LoadTools();
    internal void ResetSearchViews(){foreach(var page in new[]{tabs.TabPages[1],tabs.TabPages[2]}){foreach(Control c in page.Controls.Cast<Control>().ToArray())c.Dispose();}}
    void InitTab(){var page=tabs.SelectedTab;if(page==null||tabs.SelectedIndex==0||page.Controls.Count>0)return;if(tabs.SelectedIndex is 1 or 2){page.Controls.Add(new SearchPanel(this,tabs.SelectedIndex==1?"files":"grep"));}else if(tabs.SelectedIndex==4){NativeSettings.Build(this,page);}else{NativeSetup.Build(this,page);}Theme(page);}
}
