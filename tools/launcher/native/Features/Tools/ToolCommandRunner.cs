using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
namespace WinTools;

static class ToolCommandRunner
{
    static Form Dialog(Launcher? owner,string title)=>new(){Text=title,Icon=Program.AppIcon.Value,Size=new Size(1120,700),StartPosition=owner==null?FormStartPosition.CenterScreen:FormStartPosition.CenterParent,Font=owner?.Font??SystemFonts.MessageBoxFont!,MinimizeBox=owner==null,MinimumSize=new Size(600,400),Padding=new Padding(12)};
    static void ShowStandalone(Form form, Palette palette)
    {
        using var font = new Font(form.Font.FontFamily, palette.Int("FontSize", 10, 9, 18));
        form.Font = font;
        NativeUi.Apply(form, palette.Dark);
        NativeUi.FitToScreen(form);
        using var themes = palette.WatchTheme(theme => NativeUi.Apply(form,theme));
        Application.Run(form);
    }
    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    internal static string LaunchStandalone(string argument, bool elevate = false)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, argument) { UseShellExecute = elevate };
            if (elevate) start.Verb = "runas";
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ツールを起動できませんでした。");
            return "Launched";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "Cancelled"; }
    }
    internal static void LaunchExplorer()
    {
        string executable=Path.Combine(Program.SupportDir,"WinTools.Explorer.exe");
        // Older updaters only extract the launcher, search engine and built-in catalog.
        // Their first launch uses the same isolated entry point until a complete ZIP is installed.
        if(!File.Exists(executable)){LaunchStandalone("--split-explorer");return;}
        using var process=Process.Start(new ProcessStartInfo(executable){UseShellExecute=false})
            ?? throw new IOException("分割エクスプローラを起動できませんでした。");
    }
    internal static int RunStandalone(string argument)
    {
        var spec=CommandRegistry.FindStandalone(argument) ?? throw new ArgumentException(nameof(argument));
        if (spec.Kind == "FolderLogs" && !IsAdministrator()) return LaunchStandalone(argument, true) == "Launched" ? 0 : 1;
        var palette = new Palette();
        NativeUi.ActiveTheme = palette.Colors;
        using var form = CreateView(null,spec.Kind);
        ShowStandalone(form, palette);
        return 0;
    }
    internal static Form CreateView(Launcher? owner,string kind) => kind switch
    {
        "FolderCompare" => FolderComparisonView.CreateForm(), "WorkLogs" => CreateEvents(),
        "FileMonitor" => CreateFileOperationMonitor(), "FileInventory" => NativeInventoryView.CreateForm(false),
        "SheetInventory" => NativeInventoryView.CreateForm(true), "Ocr" => NativeOcr.CreateForm(),
        "TemporaryManager" => NativeTemporaryView.CreateManager(owner ?? throw new ArgumentNullException(nameof(owner))),
        "FolderLogs" => CreateFolderLogs(), _ => throw new ArgumentException(kind)
    };
    static FlowLayoutPanel Bar(Form d){var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(0,0,0,8)};d.Controls.Add(bar);bar.SendToBack();return bar;}
    static ListView List(Form d,params string[] columns){var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false};foreach(var c in columns)list.Columns.Add(c,Math.Max(100,820/columns.Length));d.Controls.Add(list);list.BringToFront();return list;}
    static void Button(FlowLayoutPanel bar,string text,Action action)=>bar.Controls.Add(Launcher.Button(text,()=>{try{action();}catch(Exception e){MessageBox.Show(bar.FindForm(),e.Message,"Win Tools");}}));
    static void Detail(Form owner,string text){using var d=new Form{Text="詳細",Size=new Size(880,560),StartPosition=FormStartPosition.CenterParent};d.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Text=text});NativeUi.Apply(d, NativeUi.ActiveTheme?.Dark ?? false);NativeUi.FitToScreen(d,owner);d.ShowDialog(owner);}
    static string? Ask(Launcher owner,string title,string initial,bool folder=false){using var d=new Form{Text=title,Size=new Size(650,160),StartPosition=FormStartPosition.CenterParent};var p=Bar(d);var t=new TextBox{Width=480,Text=initial};p.Controls.Add(t);Button(p,"参照",()=>{if(folder){using var x=new FolderBrowserDialog();if(x.ShowDialog(d)==DialogResult.OK)t.Text=x.SelectedPath;}else{using var x=new OpenFileDialog();if(x.ShowDialog(d)==DialogResult.OK)t.Text=x.FileName;}});var ok=Launcher.Button("OK",()=>d.DialogResult=DialogResult.OK);p.Controls.Add(ok);d.AcceptButton=ok;owner.Theme(d);return d.ShowDialog(owner)==DialogResult.OK?t.Text.Trim():null;}
    internal static string Run(Launcher owner,Tool t)
    {
        var spec=CommandRegistry.GetGui(t.Kind);
        if(spec.Standalone is { } argument)return LaunchStandalone(argument,spec.Kind=="FolderLogs"&&!IsAdministrator());
        switch(spec.Route)
        {
            case "glaze-settings":
                GlazeSettings.Show(owner);
                return "Succeeded";
            case "temporary-copy":
                var source=Ask(owner,"コピーするファイル・フォルダ（パス入力可）","");
                if(string.IsNullOrEmpty(source))return "Cancelled";
                var target=Ask(owner,"一時保存先",NativeSetup.CopyFolder(),true);
                if(string.IsNullOrEmpty(target))return "Cancelled";
                Program.Open(NativeTemporary.Copy(source,target));return "Launched";
            case "temporary-clear": return NativeTemporaryView.Clear(NativeSetup.CopyFolder(),owner) ? "Succeeded" : "Cancelled";
            case "tab" when t.Kind=="TemporaryManager":
                using(var dialog=NativeTemporaryView.CreateManager(owner)){owner.Theme(dialog);dialog.ShowDialog(owner);}return "Launched";
            case "workspace": throw new InvalidOperationException("Workspace operations must be awaited by the launcher.");
            case "capture": return WorkspaceCapture.Show(owner) ? "Succeeded" : "Cancelled";
            case "registered": return CommandRegistry.RunRegistered(t);
            default: throw new NotSupportedException(t.Kind);
        }
    }

    sealed class CaptureLog
    {
        readonly Queue<string[]> rows = new();
        readonly string[] columns;
        readonly ListView view;
        readonly Label count;

        internal CaptureLog(Form form, FlowLayoutPanel actions, params string[] columns)
        {
            this.columns = columns;
            view = List(form, columns);
            Button(actions,"CSV に保存",()=>Export(form));
            Button(actions,"消去",()=>{ rows.Clear(); view.Items.Clear(); UpdateCount(); });
            count = new Label { AutoSize = true, Padding = new Padding(5,8,0,0) };
            actions.Controls.Add(count);
            UpdateCount();
            view.ItemActivate += (_,_) =>
            {
                if (view.SelectedItems.Count > 0 && view.SelectedItems[0].Tag is string[] entry)
                    Detail(form,string.Join(Environment.NewLine,columns.Zip(entry,(name,value)=>name+"  "+value)));
            };
        }

        internal void Append(IEnumerable<string[]> entries)
        {
            const int visibleLimit = 1000;
            var tail = new Queue<string[]>();
            foreach (var entry in entries)
            {
                rows.Enqueue(entry);
                if (rows.Count > 100000) rows.Dequeue();
                tail.Enqueue(entry);
                if (tail.Count > visibleLimit) tail.Dequeue();
            }
            if (tail.Count == 0) return;
            // Keep the export history, but never construct rows that would immediately scroll out.
            int count = tail.Count;
            var items = new ListViewItem[count];
            for (int i = 0; i < count; i++)
            {
                var entry = tail.Dequeue();
                items[i] = new ListViewItem(entry) { Tag = entry, ToolTipText = string.Join(Environment.NewLine,entry) };
            }
            view.BeginUpdate();
            try
            {
                if (count == visibleLimit) view.Items.Clear();
                else while (view.Items.Count + count > visibleLimit) view.Items.RemoveAt(0);
                view.Items.AddRange(items);
            }
            finally { view.EndUpdate(); }
            UpdateCount();
        }

        void UpdateCount() => count.Text = $"{rows.Count:N0} 件（表示 {view.Items.Count:N0} 件）";

        void Export(Form owner)
        {
            using var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"WinTools-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            static string Line(string[] cells) => string.Join(",",cells.Select(value=>"\""+value.Replace("\"","\"\"")+"\""));
            using var writer = new StreamWriter(dialog.FileName,false,new System.Text.UTF8Encoding(true));
            writer.WriteLine(Line(columns));
            foreach (var row in rows) writer.WriteLine(Line(row));
        }
    }

    static Form CreateFileOperationMonitor()
    {
        var dialog = Dialog(null,"ファイル操作監視");
        dialog.ClientSize = new Size(1220, 760);
        var bar = Bar(dialog);
        bar.WrapContents = true;
        var folder = new TextBox { Width=360 };
        var sub = new CheckBox { Text="サブフォルダ",AutoSize=true };
        var notifications = new CheckBox { Text="通知", Checked=true, AutoSize=true };
        var notifier = new NotifyIcon { Icon = Program.AppIcon.Value, Visible = false, Text = "Win Tools ファイル監視" };
        bar.Controls.Add(folder);
        bar.Controls.Add(sub);
        bar.Controls.Add(notifications);
        var browse = Launcher.Button("参照",()=>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(dialog) == DialogResult.OK) folder.Text = picker.SelectedPath;
        });
        bar.Controls.Add(browse);
        var timer = new System.Windows.Forms.Timer { Interval=250 };
        FileSystemWatcher? watcher = null;
        var queue = new ConcurrentQueue<string[]>();
        int dropped = 0;
        void Push(string operation,string path,string oldPath="")
        {
            if (queue.Count >= 10000) { Interlocked.Increment(ref dropped); return; }
            queue.Enqueue([DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"),operation,path,oldPath]);
        }
        var start = Launcher.Button("開始");
        var stop = Launcher.Button("停止");
        bar.Controls.AddRange([start,stop]);
        var log = new CaptureLog(dialog,bar,"時刻","操作","パス","変更前のパス");
        var view = dialog.Controls.OfType<ListView>().Single();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100));
        dialog.Controls.Remove(bar); dialog.Controls.Remove(view); bar.Dock = DockStyle.Fill; view.Dock = DockStyle.Fill;
        layout.Controls.Add(bar, 0, 0); layout.Controls.Add(view, 0, 1); dialog.Controls.Add(layout);
        view.ShowItemToolTips = true;
        void FitColumns()
        {
            view.Columns[0].Width = TextRenderer.MeasureText("2026-12-10 00:00:00.000 +09:00", view.Font).Width + 16;
            view.Columns[1].Width = TextRenderer.MeasureText("Overflow", view.Font).Width + 20;
            int remaining = Math.Max(360, view.ClientSize.Width - view.Columns[0].Width - view.Columns[1].Width - SystemInformation.VerticalScrollBarWidth - 8);
            view.Columns[2].Width = remaining / 2; view.Columns[3].Width = remaining - remaining / 2;
        }
        view.ClientSizeChanged += (_, _) => FitColumns(); dialog.Shown += (_, _) => FitColumns();
        var stateLabel = new Label { AutoSize = true, Padding = new Padding(5,8,0,0) };
        bar.Controls.Add(stateLabel);
        void Flush(int limit)
        {
            var batch = new List<string[]>();
            while (batch.Count < limit && queue.TryDequeue(out var entry)) batch.Add(entry);
            var lost = Interlocked.Exchange(ref dropped,0);
            if (lost > 0) batch.Add([DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"),"Overflow",$"{lost} 件省略",""]);
            if (batch.Count > 0)
            {
                log.Append(batch);
                var important = batch.Where(entry => entry[1] is "Created" or "Deleted" or "Renamed" or "Error" or "Overflow").ToArray();
                if (notifications.Checked && important.Length > 0)
                {
                    var latest = important[^1];
                    string message = important.Length == 1 ? $"{latest[1]}: {latest[2]}" : $"{important.Length} 件のファイル操作を検出しました。\n{latest[1]}: {latest[2]}";
                    notifier.ShowBalloonTip(3000, "ファイル操作を検出", message, ToolTipIcon.Info);
                }
            }
        }
        void SetRunning(bool state)
        {
            notifier.Visible = state;
            start.Enabled = !state && Directory.Exists(folder.Text);
            folder.Enabled = browse.Enabled = sub.Enabled = !state;
            stop.Enabled = state;
            stateLabel.Text = state ? "監視中" : "停止中";
        }
        folder.TextChanged += (_,_) => SetRunning(watcher != null);
        SetRunning(false);
        start.Click += (_,_) =>
        {
            FileSystemWatcher? next = null;
            try
            {
                next = new FileSystemWatcher(folder.Text)
                {
                    IncludeSubdirectories=sub.Checked,
                    InternalBufferSize=32768,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.Attributes
                };
                next.Created += (_,e)=>Push("Created",e.FullPath);
                next.Changed += (_,e)=>Push("Changed",e.FullPath);
                next.Deleted += (_,e)=>Push("Deleted",e.FullPath);
                next.Renamed += (_,e)=>Push("Renamed",e.FullPath,e.OldFullPath);
                next.Error += (_,e)=>Push("Error",e.GetException().Message);
                next.EnableRaisingEvents = true;
                watcher = next;
                SetRunning(true);
                timer.Start();
            }
            catch (Exception e) { next?.Dispose(); MessageBox.Show(dialog,e.Message,dialog.Text); }
        };
        stop.Click += (_,_) =>
        {
            watcher?.Dispose();
            watcher = null;
            timer.Stop();
            Flush(int.MaxValue);
            SetRunning(false);
        };
        timer.Tick += (_,_)=>Flush(500);
        dialog.Load += (_, _) =>
        {
            var dark = NativeUi.ActiveTheme?.Dark ?? false;
            NativeUi.StyleMonitorButton(start, dark);
            NativeUi.StyleMonitorButton(stop, dark);
        };
        dialog.Disposed += (_,_)=>{timer.Dispose();watcher?.Dispose();notifier.Dispose();};
        return dialog;
    }
    static Form CreateEvents(){var d=Dialog(null,"業務イベントログ取得");var list=List(d,"時刻","カテゴリ","ID","メッセージ");var bar=Bar(d);var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};kind.Items.AddRange(new object[]{"Errors","Restart","Logon","WindowsUpdate","Defender","All"});kind.SelectedIndex=0;bar.Controls.Add(kind);var hours=new NumericUpDown{Minimum=1,Maximum=8760,Value=24};bar.Controls.Add(new Label{Text="過去（時間）",AutoSize=true});bar.Controls.Add(hours);var max=new NumericUpDown{Minimum=1,Maximum=100000,Value=100};bar.Controls.Add(max);bar.Controls.Add(Launcher.Button("取得",async()=>{bar.Enabled=false;try{var k=kind.Text;var h=(int)hours.Value;var n=(int)max.Value;var rows=await Task.Run(()=>EventLogService.ReadEvents(k,h,n));if(d.IsDisposed)return;list.BeginUpdate();try{list.Items.Clear();list.Items.AddRange(rows.Select(r=>new ListViewItem(r){Tag=r[3]}).ToArray());}finally{list.EndUpdate();}}catch(Exception e){if(!d.IsDisposed)MessageBox.Show(d,e.Message);}finally{if(!d.IsDisposed)bar.Enabled=true;}}));list.ItemActivate+=(_,_)=>{if(list.SelectedItems.Count>0)Detail(d,(string)list.SelectedItems[0].Tag!);};return d;}

    static Form CreateFolderLogs()
    {
        var dialog = Dialog(null,"フォルダ操作ログ取得（管理者）");
        bool administrator=IsAdministrator();
        var bar = Bar(dialog);
        var drive = new TextBox { Width=45,Text=Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\') };
        var name = new TextBox { Width=145,PlaceholderText="名前で絞り込み" };
        var hours = new NumericUpDown { Width=70,Minimum=1,Maximum=8760,Value=24 };
        bar.Controls.AddRange([drive,name,new Label{ Text="初回の過去（時間）",AutoSize=true },hours]);
        var start = new Button { Text="開始", AutoSize=true };
        var stop = new Button { Text="停止", AutoSize=true, Enabled=false };
        bar.Controls.AddRange([start,stop]);
        var log = new CaptureLog(dialog,bar,"時刻","操作","名前","パス参考値");
        var timer = new System.Windows.Forms.Timer { Interval=1000 };
        CancellationTokenSource? session = null;
        FolderLogSession? helper=null;
        UsnJournal.Position? position = null;
        string volume = "", term = "";
        DateTime since = default;
        bool reading = false;
        void End()
        {
            timer.Stop();
            session?.Cancel();
            stop.Enabled = false;
            if (reading) return;
            helper?.Dispose();helper=null;
            session?.Dispose();
            session = null;
            if (!dialog.IsDisposed) start.Enabled = drive.Enabled = name.Enabled = hours.Enabled = true;
        }
        async Task Poll()
        {
            if (reading || session == null) return;
            var token = session.Token;
            reading = true;
            try
            {
                int limit=position==null?5000:100000;
                if(!administrator)helper??=await FolderLogSession.Connect(token);
                var next = administrator
                    ? await Task.Run(()=>UsnJournal.Read(volume,since,DateTime.MaxValue,limit,term,position,token),token)
                    : await helper!.Read(volume,since,limit,term,position,token);
                if (token.IsCancellationRequested || dialog.IsDisposed) return;
                position = next.Next;
                log.Append(next.Rows.Reverse().Select(row=>new[] { row.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss.fff"),row.Operation,row.Name,row.PathHint??"" }));
            }
            catch (OperationCanceledException) { }
            catch (System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==1223){if(!dialog.IsDisposed)End();}
            catch (Exception e)
            {
                if (!dialog.IsDisposed && !token.IsCancellationRequested) MessageBox.Show(dialog,e.Message,dialog.Text);
                if (!dialog.IsDisposed) End();
            }
            finally
            {
                reading = false;
                if (token.IsCancellationRequested && !dialog.IsDisposed) End();
            }
        }
        start.Click += async (_,_) =>
        {
            try
            {
                volume = drive.Text.Trim().TrimEnd(':')+":";
                if (!System.Text.RegularExpressions.Regex.IsMatch(volume,"^[A-Za-z]:$")) throw new ArgumentException("ドライブ文字を指定してください。");
                var info = new DriveInfo(volume+"\\");
                if (!info.IsReady || info.DriveType == DriveType.Network || info.DriveFormat != "NTFS")
                    throw new ArgumentException("ローカル NTFS ドライブを指定してください。");
            }
            catch (Exception e) { MessageBox.Show(dialog,e.Message,dialog.Text); return; }
            term = name.Text;
            since = DateTime.Now.AddHours(-(int)hours.Value);
            position = null;
            session = new CancellationTokenSource();
            start.Enabled = drive.Enabled = name.Enabled = hours.Enabled = false;
            stop.Enabled = true;
            timer.Start();
            await Poll();
        };
        stop.Click += (_,_)=>End();
        timer.Tick += async (_,_)=>await Poll();
        dialog.FormClosing += (_,_)=>End();
        dialog.Disposed += (_,_)=>{timer.Dispose();session?.Cancel();helper?.Dispose();session?.Dispose();};
        return dialog;
    }
}
