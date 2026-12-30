using System.Diagnostics;
using System.Text.Json;
using System.Globalization;
namespace WinTools;
sealed class SearchPanel : UserControl
{
    readonly Launcher owner; readonly string mode; readonly TextBox query=new(){Dock=DockStyle.Fill}; readonly ComboBox sort=new(){DropDownStyle=ComboBoxStyle.DropDownList}; readonly CheckBox descending=new(){Text="降順",AutoSize=true}; readonly ListView results=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false}; readonly RichTextBox preview=new(){Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false}; readonly Label status=new(){AutoSize=true}; readonly System.Windows.Forms.Timer debounce=new(){Interval=160}; Dictionary<string,object?> filters=new(); CancellationTokenSource? running; int revision; string activeQuery="";
    readonly TableSort headerSort;
    Row[] displayed = [];
    ListViewItem?[] rendered = [];
    bool snippets;
    readonly SearchIcons icons = new();
    readonly System.Windows.Forms.Timer refreshTimer = new(){Interval=2000};
    DateTime progressStamp;
    bool initialized;
    int snippetColumn = -1;
    bool snippetDescending, changingSort;
    readonly CheckBox regex = new() { Text = "正規表現", AutoSize = true };
    readonly ComboBox backend = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 125 };
    bool activeRegex;
    bool UseEverything => mode == "files" && backend.SelectedIndex == 1;
    static readonly string Data=Path.Combine(Program.UserDir,"search");
    record Reply(Row[]? rows, string? error);
    record Row(string path,string name,string? ext,long size,long mtime,long is_dir,string? location,string? body);
    public SearchPanel(Launcher owner,string mode){this.owner=owner;this.mode=mode;Dock=DockStyle.Fill;query.PlaceholderText=mode=="grep"?"文書の本文を検索…":"ファイル名・フォルダ名を検索…";var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(grid);grid.Controls.Add(query,0,0);var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};if(mode=="files") { backend.Items.AddRange(["内蔵検索", "Everything"]); backend.SelectedIndex=0; bar.Controls.Add(backend); }
        bar.Controls.Add(regex); bar.Controls.Add(Launcher.Button("検索",()=>Schedule(true)));bar.Controls.Add(Launcher.Button("詳細フィルター",FilterDialog));bar.Controls.Add(Launcher.Button("条件解除",()=>{filters.Clear();Schedule(true);}));sort.Items.AddRange(new object[]{"名前","パス","更新日時","サイズ"});sort.SelectedIndex=2;descending.Checked=true;bar.Controls.Add(sort);bar.Controls.Add(descending);bar.Controls.Add(Launcher.Button("検索設定",()=>NativeSettings.SearchConfig(owner)));grid.Controls.Add(bar,0,1);results.VirtualMode=true;
        results.RetrieveVirtualItem+=(_,e)=>e.Item=RenderRow(e.ItemIndex);
        results.SmallImageList=icons.Images;results.Columns.Add("名前",200);results.Columns.Add("パス",330);results.Columns.Add("更新日時",130);results.Columns.Add("サイズ",200);results.ClientSizeChanged+=(_,_)=>FitColumns();FitColumns();var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,SplitterWidth=6};split.Panel1.Controls.Add(results);split.Panel2.Controls.Add(preview);var indexProgress=new IndexProgressPanel(owner,mode);grid.Controls.Add(indexProgress,0,2);grid.Controls.Add(split,0,3);split.HandleCreated+=(_,_)=>{if(split.Height>160)split.SplitterDistance=(int)(split.Height*.72);};var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};status.MaximumSize=new Size(650,0);foreach(var name in new[]{"開く","フォルダを開く","パスをコピー","一時保存して開く"})actions.Controls.Add(Launcher.Button(name,()=>Act(name)));actions.Controls.Add(status);grid.Controls.Add(actions,0,4);status.Text="キャッシュ検索：設定から検索元を登録してください。";query.TextChanged+=(_,_)=>{if(string.IsNullOrWhiteSpace(query.Text)){changingSort=true;try{sort.SelectedIndex=2;descending.Checked=true;snippetColumn=-1;}finally{changingSort=false;}ChangeEngineSort();}else ChangeEngineSort();};query.KeyDown+=(_,e)=>{if(e.Modifiers==Keys.None && e.KeyCode==Keys.Enter){Schedule(true);e.SuppressKeyPress=true;}};headerSort=new TableSort(results);headerSort.Set(2,true,false);sort.SelectedIndexChanged+=(_,_)=>ChangeEngineSort();descending.CheckedChanged+=(_,_)=>ChangeEngineSort();results.ColumnClick+=(_,e)=>ClickColumn(e.Column);results.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Right&&results.GetItemAt(e.X,e.Y) is { Tag: Row row } item){item.Selected=true;item.Focused=true;ShowExplorerMenu(row,results.PointToScreen(e.Location));}};results.KeyDown+=(_,e)=>{if((e.KeyCode==Keys.Apps||e.Shift&&e.KeyCode==Keys.F10)&&Selected() is { } row){e.SuppressKeyPress=true;ShowExplorerMenu(row,results.PointToScreen(results.Items[results.SelectedIndices[0]].Bounds.Location));}};results.ItemActivate+=(_,_)=>Act("開く");results.SelectedIndexChanged+=(_,_)=>Preview();debounce.Tick+=(_,_)=>{debounce.Stop();_=Search();};
        regex.CheckedChanged+=(_,_)=>Schedule(true);
        backend.SelectedIndexChanged+=(_,_)=>{indexProgress.Visible=!UseEverything;Schedule(true);};
        VisibleChanged+=(_,_)=>{if(!IsHandleCreated||IsDisposed)return;if(Visible){refreshTimer.Start();RefreshResults();}else refreshTimer.Stop();};
        HandleCreated+=(_,_)=>{if(Visible){refreshTimer.Start();RefreshResults();}};
        HandleDestroyed+=(_,_)=>refreshTimer.Stop();
        refreshTimer.Tick+=(_,_)=>{if(UseEverything||!initialized||running!=null||debounce.Enabled)return;var stamp=ReadProgressStamp();if(stamp!=progressStamp){progressStamp=stamp;Schedule(true,false);}};
    }
    void ClickColumn(int column)
    {
        if (mode == "grep" && !string.IsNullOrWhiteSpace(query.Text) && column>=2)
        {
            snippetDescending = snippetColumn == column && !snippetDescending;
            snippetColumn = column;
            headerSort.Set(column, snippetDescending, false);
            Display(displayed);
            return;
        }
        bool reverse = snippetColumn < 0 && sort.SelectedIndex == column && !descending.Checked;
        changingSort = true;
        try { sort.SelectedIndex = column; descending.Checked = reverse; }
        finally { changingSort = false; }
        ChangeEngineSort();
    }

    void ChangeEngineSort()
    {
        if (changingSort) return;
        snippetColumn = -1;
        int column = sort.SelectedIndex;
        headerSort.Set(mode == "grep" && !string.IsNullOrWhiteSpace(query.Text) && column>=2 ? -1 : column, descending.Checked, false);
        Schedule();
    }

    void FitColumns(){if(results.Columns.Count!=4)return;int available=Math.Max(0,results.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);var weights=mode=="grep"?new[]{25,35,15,25}:new[]{27,43,19,11};var minima=new[]{120,150,85,70};for(int i=0;i<4;i++)results.Columns[i].Width=Math.Max(minima[i],available*weights[i]/100);}
    public void FocusSearch()=>query.Focus();
    static DateTime ReadProgressStamp()
    {
        try { return File.GetLastWriteTimeUtc(Path.Combine(Data,"ScanProgress.json")); }
        catch(IOException){return DateTime.MinValue;}catch(UnauthorizedAccessException){return DateTime.MinValue;}
    }
    internal void RefreshResults(){initialized=true;progressStamp=ReadProgressStamp();Schedule(true,false);}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        var shortcuts = owner.Shortcuts;
        if(shortcuts.Matches(ShortcutSettings.Id.Refresh,keyData)){RefreshResults();return true;}
        if(results.Focused && shortcuts.Matches(ShortcutSettings.Id.CopyPath,keyData)){Act("パスをコピー");return true;}
        if(shortcuts.Matches(ShortcutSettings.Id.OpenFolder,keyData)){Act("フォルダを開く");return true;}
        if(query.Focused && keyData==Keys.Down && results.Items.Count>0){results.Focus();return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }
    void Schedule(bool immediate=false,bool clear=true){revision++;running?.Cancel();if(clear){Display([]);preview.Clear();}debounce.Stop();if(immediate)_=Search();else debounce.Start();}
    readonly SemaphoreSlim queryLock = new(1,1);
    Process? engine;

    Process StartQueryEngine() => SearchService.StartWorker();

    async Task Search()
    {
        int version = revision;
        using var token = new CancellationTokenSource();
        running = token;
        try
        {
            var request = new Dictionary<string,object?>(filters)
            {
                ["mode"] = mode, ["query"] = query.Text, ["sort"] = new[] { "name", "path", "modified", "size" }[sort.SelectedIndex],
                ["descending"] = descending.Checked, ["regex"] = regex.Checked, ["backend"] = UseEverything ? "everything" : "local"
            };
            activeQuery = query.Text; activeRegex = regex.Checked;
            status.Text = "検索中…";
            await queryLock.WaitAsync(token.Token);
            string output;
            try
            {
                token.Token.ThrowIfCancellationRequested();
                if (engine is { HasExited: true }) { engine.Dispose(); engine = null; }
                var worker = engine ??= StartQueryEngine();
                // Consume every reply, even if the user typed a newer query while this one was running.
                try { output = await SearchService.Query(worker,request,CancellationToken.None); }
                catch (Exception e) when(e is TimeoutException or IOException or InvalidOperationException)
                {
                    if(ReferenceEquals(engine,worker))
                    {
                        engine=null;
                        try { ProcessLifetime.Stop(worker); } finally { worker.Dispose(); }
                    }
                    if(e is TimeoutException)throw new IOException("検索がタイムアウトしました。検索語や条件を確認してください。",e);
                    throw;
                }
            }
            finally { queryLock.Release(); }
            if (IsDisposed || version != revision) return;
            var reply = await Task.Run(() => JsonSerializer.Deserialize<Reply>(output,Program.Json),token.Token);
            if (IsDisposed || version != revision) return;
            if (reply?.error != null) throw new InvalidOperationException(reply.error);
            var rows = reply?.rows ?? throw new InvalidDataException("検索結果を読み取れませんでした。");
            snippets = mode == "grep" && !string.IsNullOrWhiteSpace(activeQuery);
            if(mode=="grep")
            {
                bool recent=string.IsNullOrWhiteSpace(activeQuery);
                headerSort.SetCaption(2,recent?"更新日時":"位置");headerSort.SetCaption(3,recent?"サイズ":"一致箇所");
            }
            Display(rows);
            status.Text = $"{(UseEverything ? "Everything：" : "")}表示 {rows.Length} 件 (上限あり)";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!IsDisposed && revision == version) status.Text = e.Message; }
        finally { if (ReferenceEquals(running,token)) running = null; }
    }
    void ShowExplorerMenu(Row row, Point location)
    {
        try { ExplorerMenu.Show(this, row.path, location); }
        catch (Exception e) { status.Text = e.Message; }
    }
    // Only format visible rows. In particular, shell icon lookup is unnecessary for
    // the thousands of results that may never be scrolled into view.
    ListViewItem RenderRow(int index)
    {
        if ((uint)index >= (uint)displayed.Length) return new ListViewItem("");
        var row = displayed[index];
        return rendered[index] ??= new ListViewItem([
            row.name, row.path,
            snippets ? row.location ?? "" : DateTimeOffset.FromUnixTimeSeconds(row.mtime / 1000000000).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            snippets ? row.body ?? "" : row.size.ToString()
        ]) { Tag = row, ImageKey = icons.Key(row.ext, row.is_dir != 0) };
    }
    Row? Selected()
    {
        if (results.SelectedIndices.Count == 0) return null;
        int index = results.SelectedIndices[0];
        return (uint)index < (uint)displayed.Length ? displayed[index] : null;
    }
    void Display(Row[] rows)
    {
        var selected = Selected();
        if (snippetColumn >= 0 && rows.Length > 1)
        {
            string Value(Row row) => (snippetColumn == 2 ? row.location : row.body) ?? "";
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            rows = (snippetDescending ? rows.OrderByDescending(Value,comparer) : rows.OrderBy(Value,comparer)).ToArray();
        }
        results.BeginUpdate();
        try
        {
            results.SelectedIndices.Clear();
            results.VirtualListSize = 0;
            displayed = rows;
            rendered = new ListViewItem?[rows.Length];
            results.VirtualListSize = rows.Length;
            if (rows.Length > 0)
            {
                int index = selected == null ? 0 : Math.Max(0,Array.FindIndex(rows,r => r.path==selected.path && r.location==selected.location));
                results.SelectedIndices.Add(index);
                results.Items[index].Focused = true;
            }
        }
        finally { results.EndUpdate(); }
    }
    internal static bool Smoke(Launcher owner)
    {
        using var panel = new SearchPanel(owner,"grep") { Visible=false, snippets=true };
        _ = panel.results.Handle;
        var first = new Row("A.txt","A.txt",".txt",42,0,0,"Line 2","sample");
        var second = first with { location="Line 1" };
        panel.Display([first, second]);
        if (panel.Selected()!=first || panel.results.Items[1].SubItems[2].Text!="Line 1") return false;
        panel.query.Text="sample";
        panel.debounce.Stop();
        panel.Display([first,second]);
        panel.ClickColumn(2);
        if (panel.Selected()!=first || !Equals(panel.results.Items[0].Tag,second)) return false;
        panel.Display([]);
        return panel.Selected()==null && panel.results.VirtualListSize==0;
    }
    protected override void OnForeColorChanged(EventArgs e)
    {
        base.OnForeColorChanged(e);
        if (IsHandleCreated && !IsDisposed && !Disposing) BeginInvoke(Preview);
    }
    void Preview()
    {
        if (IsDisposed || Disposing) return;
        preview.Clear();
        var row = Selected();
        if (row == null) return;
        preview.Text = row.path + Environment.NewLine + row.location + " " + row.body;
        string content = preview.Text;
        var highlight = NativeUi.Accent(owner.DarkTheme);
        var foreground = ThemeColors.Foreground(highlight);
        void Highlight(int position, int length)
        {
            if (length == 0) return;
            preview.Select(position, length);
            preview.SelectionBackColor = highlight;
            preview.SelectionColor = foreground;
        }
        if (activeRegex && activeQuery.Length > 0)
        {
            try
            {
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(content, activeQuery,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)))
                    Highlight(match.Index, match.Length);
            }
            catch (ArgumentException) { }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        }
        else foreach (var term in activeQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(t=>!t.StartsWith("ext:",StringComparison.OrdinalIgnoreCase)))
        {
            int start = 0;
            while (start < content.Length)
            {
                int pos = content.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                if (pos < 0) break;
                Highlight(pos, term.Length);
                start = pos + term.Length;
            }
        }
        preview.Select(0, 0); preview.ScrollToCaret();
    }
    void Act(string action){var r=Selected();if(r==null)return;try{switch(action){case "パスをコピー":Clipboard.SetText(r.path);break;case "開く":Program.Open(r.path);if(owner.TopMost)owner.HideToTray();break;case "フォルダを開く":Program.Open(r.is_dir!=0?r.path:Path.GetDirectoryName(r.path)??r.path);if(owner.TopMost)owner.HideToTray();break;default:var psi=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};psi.ArgumentList.Add("--temporary-copy");psi.ArgumentList.Add(r.path);using(var p=Process.Start(psi)){}if(owner.TopMost)owner.HideToTray();break;}}catch(Exception e){status.Text=e.Message;}}
    void FilterDialog(){using var d=new Form{Text="詳細フィルター",Size=new Size(520,550),StartPosition=FormStartPosition.CenterParent,Font=owner.Font};var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(12)};d.Controls.Add(panel);NativeUi.ResponsiveFields(panel);var fields=new Dictionary<string,TextBox>();foreach(var (key,label) in new[]{("extension","拡張子"),("path","パスに含む文字"),("source","検索元 (絶対パス)"),("minBytes","最小サイズ (byte)"),("maxBytes","最大サイズ (byte)"),("modifiedAfter","更新日 開始 (yyyy-MM-dd)"),("modifiedBefore","更新日 終了 (yyyy-MM-dd)")}){panel.Controls.Add(new Label{Text=label,AutoSize=true});var field=new TextBox{Width=450};if(filters.TryGetValue(key,out var v))field.Text=key.StartsWith("modified")&&v is long n?DateTimeOffset.FromUnixTimeSeconds(n).LocalDateTime.AddDays(key=="modifiedBefore"?-1:0).ToString("yyyy-MM-dd"):v?.ToString();fields[key]=field;panel.Controls.Add(field);}var kind=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList};kind.Items.AddRange(new object[]{"すべて","ファイル","フォルダ"});kind.SelectedIndex=filters.TryGetValue("kind",out var k)?Equals(k,"file")?1:2:0;panel.Controls.Add(kind);panel.Controls.Add(Launcher.Button("適用",()=>{try{var f=new Dictionary<string,object?>();foreach(var (key,field) in fields){var s=field.Text.Trim();if(s.Length==0)continue;if(key.EndsWith("Bytes")){if(!long.TryParse(s,out var n)||n<0)throw new FormatException("サイズは0以上の整数です。");f[key]=n;}else if(key.StartsWith("modified")){var date=DateTime.ParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture);f[key]=new DateTimeOffset(date.AddDays(key=="modifiedBefore"?1:0)).ToUnixTimeSeconds();}else f[key]=s;}if(kind.SelectedIndex>0)f["kind"]=kind.SelectedIndex==1?"file":"folder";filters=f;d.DialogResult=DialogResult.OK;}catch(Exception e){MessageBox.Show(d,e.Message);}}));panel.Controls.Add(Launcher.Button("クリア",()=>{filters.Clear();d.DialogResult=DialogResult.OK;}));owner.Theme(d);if(d.ShowDialog(owner.DialogHost)==DialogResult.OK)Schedule(true);}
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            debounce.Stop();
            debounce.Dispose();
            refreshTimer.Stop();refreshTimer.Dispose();
            results.SmallImageList=null;icons.Dispose();
            running?.Cancel();
            if (engine != null)
            {
                var worker=engine;engine=null;
                try { ProcessLifetime.Stop(worker); }
                catch (Exception e) when(e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { System.Diagnostics.Trace.WriteLine(e); }
                finally { worker.Dispose(); }
            }
        }
        base.Dispose(disposing);
    }
}
