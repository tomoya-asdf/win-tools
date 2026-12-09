using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
namespace WinTools;

static class NativeTools
{
    static Form Dialog(Launcher? owner,string title)=>new(){Text=title,Icon=Program.AppIcon.Value,Size=new Size(1120,700),StartPosition=owner==null?FormStartPosition.CenterScreen:FormStartPosition.CenterParent,Font=owner?.Font??SystemFonts.MessageBoxFont!,MinimizeBox=owner==null,MinimumSize=new Size(600,400),Padding=new Padding(12)};
    internal static void ShowStandalone(Form form)
    {
        var palette = new Palette();
        using var font = new Font(form.Font.FontFamily, palette.Int("FontSize", 10, 9, 18));
        form.Font = font;
        NativeUi.Apply(form, palette.Dark);
        NativeUi.FitToScreen(form);
        Application.Run(form);
    }
    static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    static string LaunchStandalone(string argument, bool elevate = false)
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
    internal static int RunStandalone(string argument)
    {
        switch (argument)
        {
            case "--work-logs": Events(); break;
            case "--file-monitor": Monitor(); break;
            case "--file-inventory": NativeInventory.Show(false); break;
            case "--sheet-inventory": NativeInventory.Show(true); break;
            case "--ocr": NativeOcr.Show(); break;
            case "--folder-logs":
                if (!IsAdministrator()) return LaunchStandalone(argument, true) == "Launched" ? 0 : 1;
                FolderLogs(); break;
            default: throw new ArgumentException(nameof(argument));
        }
        return 0;
    }
    static FlowLayoutPanel Bar(Form d){var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(0,0,0,8)};d.Controls.Add(bar);bar.SendToBack();return bar;}
    static ListView List(Form d,params string[] columns){var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false};foreach(var c in columns)list.Columns.Add(c,Math.Max(100,820/columns.Length));d.Controls.Add(list);list.BringToFront();return list;}
    static void Row(ListView list,object? tag,params string[] values){var r=new ListViewItem(values){Tag=tag};list.Items.Add(r);}
    static void Button(FlowLayoutPanel bar,string text,Action action)=>bar.Controls.Add(Launcher.Button(text,()=>{try{action();}catch(Exception e){MessageBox.Show(bar.FindForm(),e.Message,"Win Tools");}}));
    static void Detail(Form owner,string text){using var d=new Form{Text="詳細",Size=new Size(880,560),StartPosition=FormStartPosition.CenterParent};d.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Text=text});NativeUi.FitToScreen(d,owner);d.ShowDialog(owner);}
    static string? Ask(Launcher owner,string title,string initial,bool folder=false){using var d=new Form{Text=title,Size=new Size(650,160),StartPosition=FormStartPosition.CenterParent};var p=Bar(d);var t=new TextBox{Width=480,Text=initial};p.Controls.Add(t);Button(p,"参照",()=>{if(folder){using var x=new FolderBrowserDialog();if(x.ShowDialog(d)==DialogResult.OK)t.Text=x.SelectedPath;}else{using var x=new OpenFileDialog();if(x.ShowDialog(d)==DialogResult.OK)t.Text=x.FileName;}});var ok=Launcher.Button("OK",()=>d.DialogResult=DialogResult.OK);p.Controls.Add(ok);d.AcceptButton=ok;owner.Theme(d);return d.ShowDialog(owner)==DialogResult.OK?t.Text.Trim():null;}
    internal static string Run(Launcher owner,Tool t)
    {
        switch(t.Kind){
            case "FolderCompare": Compare(owner);break;
            case "WorkLogs": return LaunchStandalone("--work-logs");
            case "FolderLogs": return LaunchStandalone("--folder-logs", !IsAdministrator());
            case "TemporaryCopy": var source=Ask(owner,"コピーするファイル・フォルダ（パス入力可）","");if(string.IsNullOrEmpty(source))return "Cancelled";var target=Ask(owner,"一時保存先",NativeSetup.CopyFolder(),true);if(string.IsNullOrEmpty(target))return "Cancelled";Program.Open(NativeTemporary.Copy(source,target));return "Launched";
            case "TemporaryClear": return NativeTemporary.Clear(NativeSetup.CopyFolder(),owner) ? "Succeeded" : "Cancelled";
            case "FileInventory": return LaunchStandalone("--file-inventory");
            case "SheetInventory": return LaunchStandalone("--sheet-inventory");
            case "FileMonitor": return LaunchStandalone("--file-monitor");
            case "Workspace": Workspaces.Run(owner, t.Path); return "Launched";
            case "Ocr": return LaunchStandalone("--ocr");
            case "ExcelMacro": case "UserApp": case "CustomTool":
                if(t.Kind=="CustomTool"&&Uri.TryCreate(t.Path,UriKind.Absolute,out var uri)&&(uri.Scheme is "http" or "https")){Program.Open(t.Path);return "Launched";}
                if(!Path.IsPathFullyQualified(t.Path)||(!File.Exists(t.Path)&&!Directory.Exists(t.Path)))throw new FileNotFoundException(t.Path);
                if(Path.GetExtension(t.Path).Equals(".ps1",StringComparison.OrdinalIgnoreCase))throw new NotSupportedException("PowerShell スクリプトはネイティブ版の実行対象外です。EXE 等に置き換えてください。");
                var launch=new ProcessStartInfo(t.Path){UseShellExecute=true,WorkingDirectory=Directory.Exists(t.Path)?t.Path:Path.GetDirectoryName(t.Path)!};if(t.Kind=="ExcelMacro"&&Path.GetExtension(t.Path).Equals(".xltm",StringComparison.OrdinalIgnoreCase))launch.Verb="New";using(var p=Process.Start(launch)){}return "Launched";
            default: throw new NotSupportedException(t.Kind);
        }return "Succeeded";
    }
    internal static void Record(Tool t,DateTimeOffset started,string status,string? error){var dir=Path.Combine(Program.UserDir,"History");Directory.CreateDirectory(dir);var path=Path.Combine(dir,DateTime.Now.ToString("yyyy-MM")+".history.jsonl");var now=DateTimeOffset.Now;var line=JsonSerializer.Serialize(new{SchemaVersion=1,Id=Guid.NewGuid().ToString("N"),StartTime=started.ToString("o"),EndTime=now.ToString("o"),Name=t.Name,Kind=t.Kind,ToolPath=t.Path,ToolId=t.Id,Status=status,DurationMs=(long)(now-started).TotalMilliseconds,Error=error});for(int i=0;;i++){try{using var fs=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read);using var writer=new StreamWriter(fs);writer.WriteLine(line);return;}catch(IOException) when(i<4){Thread.Sleep(50);}}}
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
            view.BeginUpdate();
            try
            {
                foreach (var entry in entries)
                {
                    rows.Enqueue(entry);
                    if (rows.Count > 100000) rows.Dequeue();
                    Row(view,entry,entry);
                    if (view.Items.Count > 1000) view.Items.RemoveAt(0);
                }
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

    static void Monitor()
    {
        using var dialog = Dialog(null,"ファイル操作監視");
        var bar = Bar(dialog);
        var folder = new TextBox { Width=290 };
        var sub = new CheckBox { Text="サブフォルダ",AutoSize=true };
        bar.Controls.Add(folder);
        bar.Controls.Add(sub);
        var browse = Launcher.Button("参照",()=>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(dialog) == DialogResult.OK) folder.Text = picker.SelectedPath;
        });
        bar.Controls.Add(browse);
        using var timer = new System.Windows.Forms.Timer { Interval=250 };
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
        var stateLabel = new Label { AutoSize = true, Padding = new Padding(5,8,0,0) };
        bar.Controls.Add(stateLabel);
        void Flush(int limit)
        {
            var batch = new List<string[]>();
            while (batch.Count < limit && queue.TryDequeue(out var entry)) batch.Add(entry);
            var lost = Interlocked.Exchange(ref dropped,0);
            if (lost > 0) batch.Add([DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"),"Overflow",$"{lost} 件省略",""]);
            if (batch.Count > 0) log.Append(batch);
        }
        void SetRunning(bool state)
        {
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
            var dark = new Palette().Dark;
            NativeUi.StyleMonitorButton(start, dark);
            NativeUi.StyleMonitorButton(stop, dark);
        };
        try { ShowStandalone(dialog); }
        finally { watcher?.Dispose(); }
    }
    record Entry(string Kind,string Path,long Length,DateTime Stamp,string? Error=null);
    static (Dictionary<string,Entry> Entries,List<string> Blocked) Inventory(string root){var entries=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);var blocked=new List<string>();var pending=new Stack<string>();pending.Push(".");while(pending.TryPop(out var relative)){var dir=Path.Combine(root,relative);try{if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクは走査しません。");foreach(var f in new DirectoryInfo(dir).GetFileSystemInfos()){var key=Path.GetRelativePath(root,f.FullName);bool link=(f.Attributes&FileAttributes.ReparsePoint)!=0;entries[key]=new(link?"Link":f is DirectoryInfo?"Directory":"File",f.FullName,!link&&f is FileInfo fi?fi.Length:0,f.LastWriteTimeUtc);if(link)blocked.Add(key);else if(f is DirectoryInfo)pending.Push(key);}}catch(Exception e) when(e is IOException or UnauthorizedAccessException){blocked.Add(relative);entries[relative]=new("Directory",dir,0,default,e.Message);}}return(entries,blocked);}
    static string Hash(Entry e){var f=new FileInfo(e.Path);if(f.Length!=e.Length||f.LastWriteTimeUtc!=e.Stamp)throw new IOException("列挙後に変更されました。");using var stream=new FileStream(e.Path,FileMode.Open,FileAccess.Read,FileShare.Read);var hash=Convert.ToHexString(SHA256.HashData(stream));f.Refresh();if(f.Length!=e.Length||f.LastWriteTimeUtc!=e.Stamp)throw new IOException("読み取り中に変更されました。");return hash;}
    internal static List<string[]> CompareCore(string left,string right,bool hash){var a=Inventory(left);var b=Inventory(right);var result=new List<string[]>();foreach(var key in a.Entries.Keys.Union(b.Entries.Keys,StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)){a.Entries.TryGetValue(key,out var x);b.Entries.TryGetValue(key,out var y);string status,note="";if(x?.Error!=null||y?.Error!=null){status="ReadError";note=x?.Error+" / "+y?.Error;}else if(a.Blocked.Concat(b.Blocked).Any(p=>p=="."||key.StartsWith(p+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))){status="NotCompared";}else if(x?.Kind=="Link"||y?.Kind=="Link")status="SkippedLink";else if(x==null)status="OnlyRight";else if(y==null)status="OnlyLeft";else if(x.Kind!=y.Kind)status="TypeMismatch";else if(x.Kind=="Directory")continue;else if(x.Length!=y.Length)status="DifferentSize";else if(!hash)continue;else{try{if(Hash(x)==Hash(y))continue;status="DifferentContent";}catch(Exception e){status="ReadError";note=e.Message;}}result.Add([status,key,x?.Length.ToString()??"",y?.Length.ToString()??"",note]);}return result;}
    static void Compare(Launcher owner){using var d=Dialog(owner,"フォルダ比較");var list=List(d,"状態","相対パス","左サイズ","右サイズ","備考");var bar=Bar(d);var left=new TextBox{Width=220};var right=new TextBox{Width=220};bar.Controls.Add(left);Button(bar,"左参照",()=>{using var f=new FolderBrowserDialog();if(f.ShowDialog(d)==DialogResult.OK)left.Text=f.SelectedPath;});bar.Controls.Add(right);Button(bar,"右参照",()=>{using var f=new FolderBrowserDialog();if(f.ShowDialog(d)==DialogResult.OK)right.Text=f.SelectedPath;});var hash=new CheckBox{Text="SHA-256",AutoSize=true};bar.Controls.Add(hash);var run=Launcher.Button("比較",async()=>{if(!Directory.Exists(left.Text)||!Directory.Exists(right.Text)){MessageBox.Show(d,"フォルダを指定してください。");return;}var l=left.Text;var r=right.Text;var h=hash.Checked;bar.Enabled=false;try{var rows=await Task.Run(()=>CompareCore(l,r,h));if(d.IsDisposed)return;list.Items.Clear();foreach(var row in rows)Row(list,null,row);if(rows.Count==0)MessageBox.Show(d,h?"差分なし":"サイズ差分なし（内容一致とは限りません）");}catch(Exception e){if(!d.IsDisposed)MessageBox.Show(d,e.Message);}finally{if(!d.IsDisposed)bar.Enabled=true;}});bar.Controls.Add(run);owner.Theme(d);d.ShowDialog(owner);}
    static void Events(){using var d=Dialog(null,"業務イベントログ取得");var list=List(d,"時刻","カテゴリ","ID","メッセージ");var bar=Bar(d);var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};kind.Items.AddRange(new object[]{"Errors","Restart","Logon","WindowsUpdate","Defender","All"});kind.SelectedIndex=0;bar.Controls.Add(kind);var hours=new NumericUpDown{Minimum=1,Maximum=8760,Value=24};bar.Controls.Add(new Label{Text="過去（時間）",AutoSize=true});bar.Controls.Add(hours);var max=new NumericUpDown{Minimum=1,Maximum=100000,Value=100};bar.Controls.Add(max);bar.Controls.Add(Launcher.Button("取得",async()=>{bar.Enabled=false;try{var k=kind.Text;var h=(int)hours.Value;var n=(int)max.Value;var rows=await Task.Run(()=>ReadEvents(k,h,n));if(d.IsDisposed)return;list.Items.Clear();foreach(var r in rows)Row(list,r[3],r);}catch(Exception e){if(!d.IsDisposed)MessageBox.Show(d,e.Message);}finally{if(!d.IsDisposed)bar.Enabled=true;}}));list.ItemActivate+=(_,_)=>{if(list.SelectedItems.Count>0)Detail(d,(string)list.SelectedItems[0].Tag!);};ShowStandalone(d);}
    static List<string[]> ReadEvents(string kind,int hours,int max){var defs=new[]{("Errors","System","Level=1 or Level=2 or Level=3"),("Errors","Application","Level=1 or Level=2 or Level=3"),("Restart","System","(Provider[@Name='User32'] and EventID=1074) or (Provider[@Name='EventLog'] and (EventID=6005 or EventID=6006 or EventID=6008)) or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)"),("Logon","Security","Provider[@Name='Microsoft-Windows-Security-Auditing'] and (EventID=4624 or EventID=4625 or EventID=4634 or EventID=4647 or EventID=4800 or EventID=4801)"),("WindowsUpdate","Microsoft-Windows-WindowsUpdateClient/Operational","EventID>=0"),("Defender","Microsoft-Windows-Windows Defender/Operational","Level=1 or Level=2 or Level=3")};var rows=new Dictionary<string,(DateTime Time,string[] Row)>();var errors=new List<string[]>();foreach(var (category,log,condition) in defs.Where(x=>kind=="All"||x.Item1==kind)){try{var query=new EventLogQuery(log,PathType.LogName,$"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {hours*3600000L}]]]"){ReverseDirection=true};using var reader=new EventLogReader(query);for(int i=0;i<max;i++){using var e=reader.ReadEvent();if(e==null)break;var key=log+":"+e.RecordId;if(rows.TryGetValue(key,out var existing)){if(!existing.Row[1].Contains(category))existing.Row[1]+=", "+category;continue;}string message;try{message=e.FormatDescription()??e.ToXml();}catch{message=e.ToXml();}var stamp=e.TimeCreated??DateTime.MinValue;rows[key]=(stamp,[stamp.ToString("yyyy-MM-dd HH:mm:ss"),category,e.Id.ToString(),message]);}}catch(Exception e){errors.Add(["",category,"Error",log+": "+e.Message]);}}return rows.Values.OrderByDescending(r=>r.Time).Take(max).Select(r=>r.Row).Concat(errors).ToList();}
    static void FolderLogs()
    {
        using var dialog = Dialog(null,"フォルダ操作ログ取得（管理者）");
        var bar = Bar(dialog);
        var drive = new TextBox { Width=45,Text=Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\') };
        var name = new TextBox { Width=145,PlaceholderText="名前で絞り込み" };
        var hours = new NumericUpDown { Width=70,Minimum=1,Maximum=8760,Value=24 };
        bar.Controls.AddRange([drive,name,new Label{ Text="初回の過去（時間）",AutoSize=true },hours]);
        var start = new Button { Text="開始", AutoSize=true };
        var stop = new Button { Text="停止", AutoSize=true, Enabled=false };
        bar.Controls.AddRange([start,stop]);
        var log = new CaptureLog(dialog,bar,"時刻","操作","名前","パス参考値");
        using var timer = new System.Windows.Forms.Timer { Interval=1000 };
        CancellationTokenSource? session = null;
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
                var next = await Task.Run(()=>UsnJournal.Read(volume,since,DateTime.MaxValue,position == null ? 5000 : 100000,term,position,token),token);
                if (token.IsCancellationRequested || dialog.IsDisposed) return;
                position = next.Next;
                log.Append(next.Rows.Reverse().Select(row=>new[] { row.TimeCreated.ToString("yyyy-MM-dd HH:mm:ss.fff"),row.Operation,row.Name,row.PathHint??"" }));
            }
            catch (OperationCanceledException) { }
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
        try { ShowStandalone(dialog); }
        finally { session?.Dispose(); }
    }
}
