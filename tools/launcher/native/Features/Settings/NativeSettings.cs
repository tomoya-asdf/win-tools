using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Win32;
namespace WinTools;
static class NativeSettings
{
    internal static void Atomic(string path,string text)=>AtomicFile.Write(path,text);
    static FlowLayoutPanel Panel(Control parent){var p=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(12)};parent.Controls.Add(p);NativeUi.ResponsiveFields(p);return p;}
    static void Label(FlowLayoutPanel p,string text)=>p.Controls.Add(new Label{Text=text,AutoSize=true,MaximumSize=new Size(600,0)});
    static TextBox Field(FlowLayoutPanel p,string name,string value,bool multi=false){Label(p,name);var t=new TextBox{Text=value,Width=480,Multiline=multi,Height=multi?85:25,ScrollBars=multi?ScrollBars.Vertical:ScrollBars.None};p.Controls.Add(t);return t;}
    static void Action(FlowLayoutPanel p,string text,Action action)=>p.Controls.Add(Launcher.Button(text,()=>{try{action();}catch(Exception e){MessageBox.Show(p.FindForm(),e.Message,"Win Tools");}}));
    sealed class WheelSafeNumber : NumericUpDown
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }
    }
    sealed class WheelSafeChoice : ComboBox
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg != 0x020A) base.WndProc(ref m); // WM_MOUSEWHEEL must not change the selection.
        }
    }
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "WinTools";
    static string StartupCommand => "\"" + Environment.ProcessPath! + "\" --background";
    internal static void Build(Launcher owner,Control page)
    {
        var p=Panel(page); p.SuspendLayout(); var palette=new Palette(); var fields=new Dictionary<string,Func<object>>();
        var restore = new List<Action<Palette>>();
        p.Controls.Add(NativeUi.Heading("設定の同期"));
        p.Controls.Add(NativeUi.Description("GitHub・OneDrive・WebDAV で複数の PC の設定を共有できます。変更を保存してから同期してください。"));
        Action(p,"設定同期・履歴・プロファイル…",()=>SettingsSyncDialog.Show(owner));
        p.Controls.Add(NativeUi.Heading("Windows サインイン時の起動"));
        p.Controls.Add(NativeUi.Description("現在のユーザーで、画面を開かず通知領域に起動します。"));
        var startupStatus = NativeUi.Description("");
        void StartupStatus(){using var key=Registry.CurrentUser.OpenSubKey(RunKey);startupStatus.Text=(key?.GetValue(RunName) as string) == StartupCommand ? "登録済み（Windows のスタートアップ設定で無効にできます）" : key?.GetValue(RunName) != null ? "別の場所から登録済み。必要に応じて更新してください。" : "未登録";}
        p.Controls.Add(startupStatus); StartupStatus();
        var startupActions=NativeUi.ActionRow(p);
        Action(startupActions,"スタートアップに登録・更新",()=>{using var key=Registry.CurrentUser.CreateSubKey(RunKey);key.SetValue(RunName,StartupCommand,RegistryValueKind.String);StartupStatus();});
        Action(startupActions,"スタートアップを解除",()=>{using var key=Registry.CurrentUser.OpenSubKey(RunKey,true);key?.DeleteValue(RunName,false);StartupStatus();});
        void SettingRow(string label,Control field)
        {
            var row=new TableLayoutPanel{ColumnCount=2,RowCount=1,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(3,4,3,4)};
            int labelWidth=Math.Max(200,TextRenderer.MeasureText(label,owner.Font).Width+16);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,labelWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,0);
            field.Anchor=AnchorStyles.Left;row.Controls.Add(field,1,0);p.Controls.Add(row);
        }
        WheelSafeNumber Number(string key,string label,int def,int min,int max){var field=new WheelSafeNumber{Minimum=min,Maximum=max,Value=palette.Int(key,def,min,max),Width=120};SettingRow(label,field);fields[key]=()=>(int)field.Value;restore.Add(saved=>field.Value=saved.Int(key,def,min,max));return field;}
        void Bool(string key,string label,bool def){var field=new CheckBox{Text=label,Checked=palette.Bool(key,def),AutoSize=true};p.Controls.Add(field);fields[key]=()=>field.Checked;restore.Add(saved=>field.Checked=saved.Bool(key,def));}
        void Choice(string key,string label,string def,string[] choices,string[] captions){var field=new WheelSafeChoice{DropDownStyle=ComboBoxStyle.DropDownList,Width=220};field.Items.AddRange(captions);field.SelectedIndex=Array.IndexOf(choices,palette.Choice(key,def,choices));SettingRow(label,field);fields[key]=()=>choices[field.SelectedIndex];restore.Add(saved=>field.SelectedIndex=Array.IndexOf(choices,saved.Choice(key,def,choices)));}
        var resetSetup = NativeSetup.Build(owner, p, () =>
        {
            Number("TemporaryRetentionDays", "一時保存の保存期間（日）", NativeTemporary.DefaultRetentionDays, 1, NativeTemporary.MaxRetentionDays);
            p.Controls.Add(NativeUi.Description("保存期間は下の保存ボタンで確定します。期限を過ぎたコピーは Win Tools の起動中に自動で削除します。"));
        });
        p.Controls.Add(NativeUi.Heading("CLI / MCP連携"));
        Action(p,"CLIをユーザーPATHに登録",()=>IntegrationSettings.ChangePath(true));
        Action(p,"CLIのPATH登録を解除",()=>IntegrationSettings.ChangePath(false));
        Action(p,"MCP連携…",()=>IntegrationSettings.ShowMcp(owner));
        p.Controls.Add(NativeUi.Heading("外観"));
        var theme=palette.Theme;
        var themeLabel=NativeUi.Description(theme.Name);
        p.Controls.Add(themeLabel);
        Action(p,"テーマの選択・編集…",()=>
        {
            if(ThemeEditor.Edit(p.FindForm()??owner,theme,Palette.SystemDark) is not { } next)return;
            theme=next;themeLabel.Text=theme.Name;
        });
        fields["Theme"]=()=>theme.Selected;
        fields["CustomThemes"]=()=>theme.SerializeCustom();
        restore.Add(saved=>{theme=saved.Theme;themeLabel.Text=theme.Name;});
        Number("FontSize","文字サイズ",10,9,18); Number("CornerRadius","角丸 (px)",24,0,32); Number("OpacityPercent","不透明度 (%)",96,50,100);
        int workspaceSettingsStart = p.Controls.Count;
        p.Controls.Add(NativeUi.Heading("ワークスペース表示"));
        Number("WorkspaceCornerRadius", "角丸 (px)", 16, 0, 32);
        var workspaceOpacity = Number("WorkspaceOpacityPercent", "詳細表示の不透明度 (%)", 96, 50, 100);
        Action(p,"詳細・縮小表示の設定",()=>WorkspaceAppearance.Edit(p.FindForm()??owner,()=>{WorkspaceCard.RefreshAppearance();owner.NotifyWorkspaceOpacityChanged();}));
        void SyncWorkspaceOpacity() => workspaceOpacity.Value = new Palette().Int("WorkspaceOpacityPercent", 96, 50, 100);
        owner.WorkspaceOpacityChanged += SyncWorkspaceOpacity;
        p.Disposed += (_, _) => owner.WorkspaceOpacityChanged -= SyncWorkspaceOpacity;
        // Keep the fields for settings round-trips; update visibility after a probe or operation failure.
        var workspaceControls = p.Controls.Cast<Control>().Skip(workspaceSettingsStart).ToArray();
        void RefreshWorkspaceControls()
        {
            foreach (var control in workspaceControls) control.Visible = true;
        }
        RefreshWorkspaceControls();
        owner.WorkspaceAvailabilityChanged += RefreshWorkspaceControls;
        p.Disposed += (_, _) => owner.WorkspaceAvailabilityChanged -= RefreshWorkspaceControls;
        p.Controls.Add(NativeUi.Heading("ウィンドウ"));
        p.Controls.Add(NativeUi.Description("最前面・タスクバー・フォーカス時の設定は3画面共通です。コマンドパレットは常に中央に表示します。"));
        Number("WindowWidth","幅",1300,700,2400); Number("WindowHeight","高さ",800,460,1600);
        Choice("StartLocation","起動位置","Cursor",["Center","Cursor","Last"],["中央","マウス位置","前回位置"]);
        Bool("AlwaysOnTop","常に最前面",false); Bool("DragToMove","ドラッグで移動",true);
        Bool("CloseOnDeactivate","フォーカスを外すとトレイに隠す",false); Bool("ShowInTaskbar","タスクバーに表示",false);
        p.Controls.Add(NativeUi.Description("Alt＋マウス操作は Win Tools の常駐中、他のアプリのウィンドウにも適用します。"));
        Bool("AltLeftMove","Alt＋左ドラッグでウィンドウを移動",true);
        Bool("AltRightResize","Alt＋右ドラッグでウィンドウのサイズを変更",true);
        Bool("AltMiddleClose","Alt＋中クリックでウィンドウを閉じる",true);
        Bool("FollowVirtualDesktop", "仮想デスクトップ切替時に Win Tools を移動", true);
        string Serialize(){var data=fields.ToDictionary(x=>x.Key,x=>x.Value());data["SchemaVersion"]=1;return Palette.Serialize(data);}
        void Save(string text) => Palette.Save(text);
        void ApplySavedSettings(string message = "設定を保存しました。")
        {
            owner.ReloadPalette();
            owner.RefreshTemporaryCopies?.Invoke();
            MessageBox.Show(owner.DialogHost, message, "Win Tools");
        }
        string initialSettings = Serialize();
        owner.HasUnsavedSettings = () => Serialize() != initialSettings;
        void ResetPalette()
        {
            var saved = new Palette();
            foreach (var field in restore) field(saved);
            initialSettings = Serialize();
        }
        owner.SyncedSettings += ResetPalette;
        p.Disposed += (_, _) => { owner.SyncedSettings -= ResetPalette; owner.HasUnsavedSettings = null; };
        p.Controls.Add(NativeUi.Description("保存すると外観やマウス操作を反映します。"));
        var settingsActions=NativeUi.ActionRow(p);
        Action(settingsActions,"保存して反映",()=>{Save(Serialize());ApplySavedSettings();});
        Action(settingsActions,"既定値へ戻す",()=>{if(MessageBox.Show(owner.DialogHost,"ランチャーの外観・動作を既定値に戻しますか？","Win Tools",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;if(File.Exists(Palette.UserPath))File.Copy(Palette.UserPath,Palette.UserPath+".bak",true);Save("{\"SchemaVersion\":1}\n");ApplySavedSettings("設定を既定値に戻しました。");});
        Action(settingsActions,"リセット",()=>{ResetPalette();resetSetup();MessageBox.Show(owner.DialogHost,"編集中の値を保存済みの設定に戻しました。保存ファイルは変更していません。","Win Tools",MessageBoxButtons.OK,MessageBoxIcon.Information);});
        p.Controls.Add(NativeUi.Heading("ランチャーの外観・動作"));
        var transferActions=NativeUi.ActionRow(p);
        Action(transferActions, "外観・動作を書き出す", () =>
        {
            using var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = "Launcher.json" };
            if (dialog.ShowDialog(owner.DialogHost) != DialogResult.OK) return;
            if (string.Equals(dialog.FileName, Palette.UserPath, StringComparison.OrdinalIgnoreCase))
            {
                Save(Serialize());
                ApplySavedSettings();
            }
            else Atomic(dialog.FileName, AppSettings.ExportLauncher(Serialize()));
        });
        Action(transferActions, "外観・動作を読み込む", () =>
        {
            using var dialog = new OpenFileDialog { Filter = "JSON|*.json" };
            if (dialog.ShowDialog(owner.DialogHost) != DialogResult.OK) return;
            var document = AppSettings.Parse(File.ReadAllText(dialog.FileName));
            Save(AppSettings.Get(document, AppSettings.Launcher) ?? throw new InvalidDataException("ランチャー設定がありません。"));
            ApplySavedSettings();
        });
        Action(transferActions,"設定フォルダを開く",()=>{Directory.CreateDirectory(Program.UserDir);Program.Open(Program.UserDir);});
        p.Controls.Add(NativeUi.Heading("検索インデックス"));p.Controls.Add(NativeUi.Description("検索対象の設定とインデックスの更新"));AddIndexProgress(owner,p);var searchActions=NativeUi.ActionRow(p);Action(searchActions,"検索元・設定",()=>SearchConfig(owner));Action(searchActions,"今すぐ更新",RequestSearchRefresh);Action(searchActions,"NTFS/USN 更新（管理者）",async()=>await RequestNtfsRefresh(owner));p.Controls.Add(NativeUi.Description("バックグラウンド自動更新"));var scheduleActions=NativeUi.ActionRow(p);Action(scheduleActions,"自動更新を登録",RegisterIndexer);Action(scheduleActions,"自動更新を解除",()=>{try{TaskCommand("/End","/TN",TaskName);}catch{}TaskCommand("/Delete","/TN",TaskName,"/F");});p.Controls.Add(NativeUi.Description("キャッシュの管理（自動更新を停止してから実行）"));var cacheActions=NativeUi.ActionRow(p);Action(cacheActions,"DB最適化",async()=>{if(MessageBox.Show(owner.DialogHost,"自動更新を停止し、DBと同程度以上の空き容量を確保してください。最適化しますか？","Win Tools",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;try{using var process=SearchProcess("optimize");await process.WaitForExitAsync();MessageBox.Show(owner.DialogHost,process.ExitCode==0?"DB最適化完了":"DB最適化失敗（空き容量・自動更新の停止を確認）","Win Tools");}catch(Exception e){MessageBox.Show(owner.DialogHost,e.Message,"Win Tools");}});Action(cacheActions,"キャッシュ消去",()=>{if(MessageBox.Show(owner.DialogHost,"自動更新を停止してからキャッシュを消去してください。実行しますか？","Win Tools",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;using var process=SearchProcess("purge");process.WaitForExit();if(process.ExitCode!=0)throw new IOException("キャッシュ消去に失敗しました。インデクサーを停止してください。");});
        p.Controls.Add(NativeUi.Heading("その他"));
        var exitActions = NativeUi.ActionRow(p);
        var check = Launcher.Button("アップデートの確認");
        check.Click += async (_, _) =>
        {
            if (owner.CheckForUpdates is not { } update) return;
            check.Enabled = false;
            check.Text = "確認中…";
            try { await update(); }
            finally
            {
                if (!check.IsDisposed)
                {
                    check.Text = "アップデートの確認";
                    check.Enabled = true;
                }
            }
        };
        exitActions.Controls.Add(check);
        Action(exitActions, "Win Tools を終了", owner.RequestExit);
        p.ResumeLayout(true);
    }
    static void AddIndexProgress(Launcher owner,FlowLayoutPanel panel)
    {
        var progress=new IndexProgressPanel(owner,"all"){Dock=DockStyle.None};panel.Controls.Add(progress);
        void Fit(){int width=Math.Max(120,panel.ClientSize.Width-panel.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-12);if(progress.MaximumSize.Width==width)return;progress.MinimumSize=Size.Empty;progress.MaximumSize=new Size(width,0);progress.MinimumSize=new Size(width,0);progress.Width=width;}
        panel.ClientSizeChanged+=(_,_)=>Fit();Fit();
    }
    static string Data=>Path.Combine(Program.UserDir,"search");
    static string Engine=>Program.SearchEngine;
    static string TaskName=>"WinTools-Search-"+WindowsIdentity.GetCurrent().User!.Value;
    internal static void RequestSearchRefresh(){Directory.CreateDirectory(Data);File.WriteAllText(Path.Combine(Data,"refresh.request"),"1");using var process=SearchProcess("scan");}
    static async Task RequestNtfsRefresh(Launcher owner)
    {
        try
        {
            Directory.CreateDirectory(Data);
            try { using var available = new FileStream(Path.Combine(Data,"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) { throw new InvalidOperationException("インデクサーが実行中です。自動更新を停止してから NTFS/USN 更新を実行してください。"); }
            var start = new ProcessStartInfo(Engine) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var arg in new[] { "scan", "--base", Data }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("インデクサーを起動できませんでした。");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException("NTFS/USN 更新に失敗しました。検索進捗を確認してください。");
            if (!owner.IsDisposed) owner.ResetSearchViews();
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) { if (!owner.IsDisposed) MessageBox.Show(owner.DialogHost,e.Message,"Win Tools",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
    }
    static Process SearchProcess(string command){if(!File.Exists(Engine))throw new FileNotFoundException("検索エンジンがありません。");var p=new ProcessStartInfo(Engine){UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{command,"--base",Data})p.ArgumentList.Add(a);return Process.Start(p)!;}
    static void TaskCommand(params string[] args){var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"schtasks.exe")){UseShellExecute=false,CreateNoWindow=true};foreach(var a in args)psi.ArgumentList.Add(a);using var p=Process.Start(psi)!;p.WaitForExit();if(p.ExitCode!=0)throw new InvalidOperationException("タスク操作に失敗しました: "+p.ExitCode);}
    static void RegisterIndexer()
    {
        if(!File.Exists(Engine))throw new FileNotFoundException("検索エンジンがありません。");
        using var identity=WindowsIdentity.GetCurrent();var sid=identity.User!.Value;
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name,params object[] values)=>new(ns+name,values);
        var xml=new XDocument(new XDeclaration("1.0","utf-16",null),new XElement(ns+"Task",new XAttribute("version","1.2"),
            E("Triggers",E("LogonTrigger",E("Enabled","true"),E("UserId",sid))),
            E("Principals",new XElement(ns+"Principal",new XAttribute("id","Author"),E("UserId",sid),E("LogonType","InteractiveToken"),E("RunLevel","LeastPrivilege"))),
            E("Settings",E("MultipleInstancesPolicy","IgnoreNew"),E("DisallowStartIfOnBatteries","false"),E("StopIfGoingOnBatteries","false"),E("ExecutionTimeLimit","PT0S"),E("Enabled","true")),
            new XElement(ns+"Actions",new XAttribute("Context","Author"),E("Exec",E("Command",Engine),E("Arguments",$"loop --base \"{Data}\""),E("WorkingDirectory",AppContext.BaseDirectory)))));
        Directory.CreateDirectory(Data);var path=Path.Combine(Data,Guid.NewGuid().ToString("N")+".xml");
        try{using(var writer=new StreamWriter(path,false,Encoding.Unicode))xml.Save(writer);TaskCommand("/Create","/TN",TaskName,"/XML",path,"/F");TaskCommand("/Run","/TN",TaskName);}finally{File.Delete(path);}
    }
    internal static void SearchConfig(Launcher owner){var path=Path.Combine(Data,"SearchSettings.json");var cfg=File.Exists(path)?JsonNode.Parse(File.ReadAllText(path))!.AsObject():new JsonObject();using var d=new Form{Text="検索設定",Size=new Size(650,700),StartPosition=FormStartPosition.CenterParent};var p=Panel(d);p.Controls.Add(NativeUi.Description("保存済み検索元の進捗（編集中の内容は保存後に反映）"));AddIndexProgress(owner,p);string Roots(string k)=>cfg[k] is JsonArray a?string.Join(Environment.NewLine,a.Select(x=>x!.GetValue<string>())):"";var files=Field(p,"ファイル検索対象（1行1フォルダ）",Roots("fileRoots"),true);var grep=Field(p,"Grep検索対象（1行1フォルダ）",Roots("grepRoots"),true);var consent=new CheckBox{Text="本文のローカル保存を許可（インデックス暗号化）",AutoSize=true,Checked=(bool?)cfg["allowContentCache"]??false};p.Controls.Add(consent);Label(p,"許可されたデータのみ登録してください。権限変更後もキャッシュが残る場合があります。");var watch=new CheckBox{Text="変更通知による更新",AutoSize=true,Checked=(bool?)cfg["watchChanges"]??true};p.Controls.Add(watch);var daily=new CheckBox{Text="毎日指定時刻に両検索を再照合",AutoSize=true,Checked=cfg["dailyRefreshTime"]!=null};p.Controls.Add(daily);var time=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="HH:mm",ShowUpDown=true,Width=130};if(TimeOnly.TryParseExact((string?)cfg["dailyRefreshTime"],"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var savedTime))time.Value=DateTime.Today.Add(savedTime.ToTimeSpan());else time.Value=DateTime.Today.AddHours(3);time.Enabled=daily.Checked;daily.CheckedChanged+=(_,_)=>time.Enabled=daily.Checked;p.Controls.Add(time);Label(p,"定時更新には設定タブの「自動更新を登録」が必要です。ログオン中のローカル時刻で実行します。");var nums=new Dictionary<string,NumericUpDown>();foreach(var (k,l,v,min,max) in new[]{("intervalMinutes","更新間隔（分）",60,1,1440),("maxFileMB","最大文書サイズ MB",50,1,200),("maxCacheMB","両DBの上限 MiB（0=制限なし）",0,0,2000000),("minFreeGiB","DB配置ドライブの空き容量確保 GiB",10,1,1024),("scanDelayMs","走査待機 ms",0,0,1000),("scanBatchSize","走査バッチ件数",1000,100,10000),("maxResults","最大結果件数",1000,1,10000)}){Label(p,l);var n=new WheelSafeNumber{Minimum=min,Maximum=max,Value=Math.Clamp((int?)cfg[k]??v,min,max)};nums[k]=n;p.Controls.Add(n);}Action(p,"保存",()=>{JsonArray Parse(TextBox t){var a=new JsonArray();foreach(var s in t.Lines.Select(x=>x.Trim()).Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase)){if(!Path.IsPathFullyQualified(s))throw new ArgumentException("絶対パスを指定してください: "+s);a.Add(s);}return a;}cfg["schemaVersion"]=1;cfg["fileRoots"]=Parse(files);cfg["grepRoots"]=Parse(grep);cfg["allowContentCache"]=consent.Checked;cfg["watchChanges"]=watch.Checked;cfg["dailyRefreshTime"]=daily.Checked?time.Value.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture):null;foreach(var (k,n) in nums)cfg[k]=(int)n.Value;if((int?)cfg["maxCacheMB"] is >0 and <64)throw new ArgumentException("DB上限は0または64MB以上です。");Atomic(path,cfg.ToJsonString());owner.ResetSearchViews();d.Close();});owner.Theme(d);d.ShowDialog(owner.DialogHost);}
    static string CustomToolPath => Path.Combine(Program.UserDir, "Tools.json");
    static List<Tool> ReadCustomTools()
    {
        if (!File.Exists(CustomToolPath)) return [];
        using var doc = JsonDocument.Parse(File.ReadAllText(CustomToolPath));
        if (doc.RootElement.GetProperty("SchemaVersion").GetInt32() != 1)
            throw new InvalidDataException("未対応の独自ツール設定形式です。");
        return doc.RootElement.GetProperty("Tools").Deserialize<List<Tool>>(Program.Json)
            ?? throw new InvalidDataException("独自ツール設定が空です。");
    }
    static void WriteCustomTools(List<Tool> items) => Atomic(CustomToolPath, JsonSerializer.Serialize(new { SchemaVersion = 1, Tools = items }));
    internal static void SaveCustomToolIcon(Tool tool, string? icon)
    {
        var items = ReadCustomTools();
        int index = items.FindIndex(t => Guid.TryParse(t.Id, out var id) && Guid.TryParse(tool.Id, out var selected) && id == selected);
        if (index < 0) throw new InvalidOperationException("独自ツールが見つかりません。ツール一覧を更新してください。");
        items[index] = items[index] with { IconId = icon };
        WriteCustomTools(items);
    }
    internal static Form CreateCustomTools(Launcher owner)
    {
        var items = ReadCustomTools();
        Tool[] original=items.ToArray();
        var d = new Form { Text = "独自ツールの管理", Size = new Size(640, 590), StartPosition = FormStartPosition.CenterParent, Font = owner.Font };
        var p = Panel(d);
        var list = new ListBox { Width = 480, Height = 160, DisplayMember = nameof(Tool.Name) };
        p.Controls.Add(list);
        var name = Field(p, "名前", "");
        var target = Field(p, "パスまたは URL", "");
        var keywords = Field(p, "キーワード", "");
        string? icon = null;
        var iconStatus = NativeUi.Description("");
        void SetIcon(string? value) { icon = value; iconStatus.Text = value == null ? "アイコン：既定" : "アイコン：設定済み"; }
        void LoadFields()
        {
            var t = list.SelectedItem as Tool;
            name.Text = t?.Name ?? ""; target.Text = t?.Path ?? ""; keywords.Text = t?.Keywords ?? "";
            SetIcon(t?.IconId);
        }
        bool refreshing = false;
        list.SelectedIndexChanged += (_, _) => { if (!refreshing) LoadFields(); };
        void Refresh(int index)
        {
            refreshing = true;
            try { list.DataSource = items.ToArray(); list.SelectedIndex = index; }
            finally { refreshing = false; }
            LoadFields();
        }
        Refresh(items.Count == 0 ? -1 : 0);
        Tool Entry(string id)
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(target.Text)) throw new ArgumentException("名前とパスを入力してください。");
            return new Tool(name.Text.Trim(), "CustomTool", target.Text.Trim(), keywords.Text, id,
                icon ?? ToolIcons.Automatic(target.Text.Trim()));
        }
        var editActions = NativeUi.ActionRow(p);
        Action(editActions, "アイコンを設定…", () =>
        {
            if (ToolIcons.Pick(d, icon, ToolIcons.TargetDefault(target.Text.Trim()), owner.DarkTheme, out var next)) SetIcon(next);
        });
        Action(editActions, "新規入力", () => { list.ClearSelected(); LoadFields(); name.Focus(); });
        Action(editActions, "追加", () => { items.Add(Entry(Guid.NewGuid().ToString())); Refresh(items.Count - 1); });
        Action(editActions, "更新", () =>
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            items[i] = Entry(items[i].Id ?? Guid.NewGuid().ToString()); Refresh(i);
        });
        Action(editActions, "削除", () => { if (list.SelectedIndex < 0) return; items.RemoveAt(list.SelectedIndex); Refresh(-1); });
        p.Controls.Add(iconStatus);
        p.Controls.Add(NativeUi.Description("入力内容とアイコンは「追加」または「更新」で一覧に反映し、「保存」で確定します。"));
        Action(p, "保存", () => { if(!ReadCustomTools().SequenceEqual(original))throw new InvalidOperationException("登録内容が別の画面で変更されました。再読み込みしてから編集してください。");WriteCustomTools(items);original=items.ToArray();owner.ReloadCatalog();MessageBox.Show(d,"保存しました。",d.Text); });
        Action(p,"再読み込み",()=>{if(!items.SequenceEqual(original)&&MessageBox.Show(d,"編集中の内容を破棄して再読み込みしますか？",d.Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;items=ReadCustomTools();original=items.ToArray();Refresh(items.Count>0?0:-1);});
        return d;
    }
}
