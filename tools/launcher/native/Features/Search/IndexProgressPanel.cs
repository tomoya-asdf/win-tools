using System.Diagnostics;
using System.Text.Json;

namespace WinTools;

// The progress display never queries SQLite or starts a search process.
sealed class IndexProgressPanel : TableLayoutPanel
{
    static readonly string Data = Path.Combine(Program.UserDir, "search");
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    readonly string mode;
    readonly Label summary = new() { AutoSize = true, Dock = DockStyle.Fill, Text = "インデックス：状態を取得中…", Margin = new Padding(3, 4, 3, 4) };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    bool reading;
    record Root(string RootPath, bool Files, bool Grep, string State, long Processed, long Committed, long Eligible, long GrepReady, long GrepFailed, int SkippedPaths, string? Error, string? Method);
    // Root is the JSON property name; map explicitly to avoid a member with the type's name.
    record Snapshot(int SchemaVersion, int ProcessId, long ProcessStarted, DateTimeOffset Updated, bool Finished, Root[] Roots);
    record Display(string Summary, string Details, long[][]? Capacity=null);
    static readonly string[] DbNames = ["files.v2.encrypted.db", "grep.v2.encrypted.db"];
    static readonly string[] Suffixes = ["", "-wal", "-shm", "-journal"];
    static long[] Sizes(string name) => Suffixes.Select(suffix => {
        try { return new FileInfo(Path.Combine(Data,name+suffix)).Length; }
        catch (FileNotFoundException) { return 0L; }
        catch (DirectoryNotFoundException) { return 0L; }
    }).ToArray();
    static string MiB(long bytes) => $"{bytes/1048576d:N1} MiB";
    static string CapacityText(long[][] sizes) => $"合計 {MiB(sizes.Sum(x=>x.Sum()))}  |  ファイル {MiB(sizes[0].Sum())}  |  Grep {MiB(sizes[1].Sum())}";
    static string CapacityDetails(long[][] sizes, int reserve) {
        var lines = sizes.Select((x,i) => $"{(i==0?"ファイル":"Grep")}：{MiB(x.Sum())}\r\n  DB {MiB(x[0])} / WAL {MiB(x[1])} / SHM {MiB(x[2])} / journal {MiB(x[3])}");
        var drive = new DriveInfo(Path.GetPathRoot(Data)!);
        return CapacityText(sizes)+"\r\n"+string.Join("\r\n",lines)+$"\r\nドライブ空き {drive.AvailableFreeSpace/1073741824d:N1} GiB / 確保目安 {reserve} GiB";
    }
    sealed class CapacityChart : Control {
        long[][] values = [[0,0,0,0],[0,0,0,0]];
        static readonly Color[] Colors = [Color.SteelBlue,Color.DarkOrange,Color.MediumSeaGreen,Color.MediumPurple];
        internal CapacityChart() { DoubleBuffered=true; Height=108; Dock=DockStyle.Top; }
        internal void UpdateValues(long[][] next) { if(values.SelectMany(x=>x).SequenceEqual(next.SelectMany(x=>x)))return; values=next; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e); var g=e.Graphics;
            int row=Math.Max(Font.Height+6,22), left=TextRenderer.MeasureText("ファイル",Font).Width+12, width=Math.Max(1,ClientSize.Width-left-12);
            long max=Math.Max(1,values.Max(x=>x.Sum()));
            for(int i=0;i<2;i++) {
                int y=5+i*row; TextRenderer.DrawText(g,i==0?"ファイル":"Grep",Font,new Point(4,y),ForeColor);
                int x=left; long cumulative=0;
                for(int j=0;j<4;j++) { cumulative+=values[i][j]; int end=left+(int)(width*(double)cumulative/max); using var brush=new SolidBrush(Colors[j]); if(end>x)g.FillRectangle(brush,x,y,end-x,row-6); x=end; }
            }
            int lx=4, ly=5+2*row; string[] labels=["DB","WAL","SHM","journal"];
            for(int j=0;j<4;j++) { using var brush=new SolidBrush(Colors[j]);g.FillRectangle(brush,lx,ly+3,12,12);TextRenderer.DrawText(g,labels[j],Font,new Point(lx+15,ly),ForeColor);lx+=TextRenderer.MeasureText(labels[j],Font).Width+27; }
        }
    }

    public IndexProgressPanel(Launcher owner, string mode)
    {
        this.mode = mode;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Dock = DockStyle.Top;
        ColumnCount = 2; RowCount = 1; Margin = new Padding(0);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var details = Launcher.Button("進捗詳細", () => ShowDetails(owner));
        Controls.Add(summary, 0, 0); Controls.Add(details, 1, 0);
        ClientSizeChanged += (_, _) => { int width = Math.Max(50, ClientSize.Width - details.Width - details.Margin.Horizontal - summary.Margin.Horizontal); if(summary.MaximumSize.Width != width) summary.MaximumSize = new Size(width, 0); };
        timer.Tick += async (_, _) => await RefreshStatus();
        VisibleChanged += (_, _) => { if (!IsHandleCreated || IsDisposed) return; if (Visible) { timer.Start(); _ = RefreshStatus(); } else timer.Stop(); };
        HandleCreated += (_, _) => { if (Visible) { timer.Start(); _ = RefreshStatus(); } };
        HandleDestroyed += (_, _) => timer.Stop();
    }
    async Task RefreshStatus()
    {
        if (reading || IsDisposed || Disposing || !Visible) return;
        reading = true;
        try { var value = await Task.Run(() => Read(mode)); if (!IsDisposed && !Disposing && summary.Text != value.Summary) summary.Text = value.Summary; }
        finally { reading = false; }
    }
    static JsonDocument OpenJson(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonDocument.Parse(stream);
    }
    static bool WorkerAlive(Snapshot s)
    {
        try { using var p = Process.GetProcessById(s.ProcessId); return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == s.ProcessStarted; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
    static Display Read(string mode)
    {
        try
        {
            string settings = Path.Combine(Data, "SearchSettings.json"), progress = Path.Combine(Data, "ScanProgress.json");
            string[] files = [], grep = []; bool consent = false; int reserve=10;
            if (File.Exists(settings))
            {
                using var doc = OpenJson(settings); var cfg = doc.RootElement;
                string[] Paths(string key) => cfg.TryGetProperty(key, out var a) ? a.EnumerateArray().Select(x => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x.GetString()!))).Distinct(CI).ToArray() : [];
                if(cfg.TryGetProperty("minFreeGiB",out var minimum)) reserve=minimum.GetInt32();
                files = Paths("fileRoots"); grep = Paths("grepRoots"); consent = cfg.TryGetProperty("allowContentCache", out var c) && c.GetBoolean();
            }
            if (!consent) grep = [];
            var roots = (mode=="grep" ? Array.Empty<string>() : files).Select(path=>(Path:path,Files:true,Grep:false))
                .Concat((mode=="files" ? Array.Empty<string>() : grep).Select(path=>(Path:path,Files:false,Grep:true))).ToArray();
            var sizes=DbNames.Select(Sizes).ToArray();
            string capacity=CapacityText(sizes), breakdown=CapacityDetails(sizes,reserve);
            if (roots.Length == 0)
            {
                string message = mode == "grep" && !consent ? "Grep：本文キャッシュが無効です" : "インデックス：検索元が未登録です";
                return new(message+"\r\n"+capacity, breakdown+"\r\n"+message + "。設定タブの「検索元・設定」を確認してください。",sizes);
            }
            Snapshot? snap = null;
            if (File.Exists(progress))
            {
                using var doc = OpenJson(progress); var j = doc.RootElement;
                if (j.GetProperty("SchemaVersion").GetInt32() == 1)
                {
                    var rows = j.GetProperty("Roots").EnumerateArray().Select(r => new Root(r.GetProperty("Root").GetString()!, r.GetProperty("Files").GetBoolean(), r.GetProperty("Grep").GetBoolean(), r.GetProperty("State").GetString()!, r.GetProperty("Processed").GetInt64(), r.GetProperty("Committed").GetInt64(), r.GetProperty("Eligible").GetInt64(), r.GetProperty("GrepReady").GetInt64(), r.GetProperty("GrepFailed").GetInt64(), r.TryGetProperty("SkippedPaths", out var skipped) ? skipped.GetInt32() : 0, r.GetProperty("Error").GetString(), r.TryGetProperty("Method",out var method) ? method.GetString() : null)).ToArray();
                    snap = new(1, j.GetProperty("ProcessId").GetInt32(), j.GetProperty("ProcessStarted").GetInt64(), j.GetProperty("Updated").GetDateTimeOffset(), j.GetProperty("Finished").GetBoolean(), rows);
                }
            }
            bool active = snap is { Finished: false } && WorkerAlive(snap);
            bool pending = File.Exists(Path.Combine(Data, "refresh.request"));
            int ready = 0, failed = 0, waiting = 0, scanning = 0; long processed = 0, committed = 0, eligible = 0, extracted = 0, errors = 0;
            var detail = new List<string>();
            foreach (var (path,f,g) in roots)
            {
                var r = snap?.Roots.FirstOrDefault(x => CI.Equals(x.RootPath, path) && (!f || x.Files) && (!g || x.Grep));
                string kind = f && g ? "ファイル / Grep" : f ? "ファイル" : "Grep";
                if (r == null) { waiting++; detail.Add($"[{kind}] {path}\r\n未計測・更新待ち"); continue; }
                string state;
                switch (r.State)
                {
                    case "Ready": ready++; state = r.Method switch { "NTFS/USN" => "NTFS/USN 差分更新完了", "NTFS/MFT+USN baseline" => "MFTディレクトリID・USN更新位置保存完了", "NTFS/USN baseline" => "走査・USN 更新位置保存完了", _ => "走査完了" }; break;
                    case "Incomplete": failed++; state = "未完了（エラー）"; break;
                    case "Scanning" when active: scanning++; state = "走査中"; break;
                    case "Waiting" when active: waiting++; state = "順番待ち"; break;
                    default: failed++; state = "中断・未完了"; break;
                }
                processed += r.Processed; committed += r.Committed;
                string counts = $"処理 {r.Processed:N0} 件 / DB反映 {r.Committed:N0} 件";
                if (g) { eligible += r.Eligible; extracted += r.GrepReady; errors += r.GrepFailed; counts += $"\r\n本文対象 {r.Eligible:N0} 件 / 抽出済 {r.GrepReady:N0} 件 / 失敗 {r.GrepFailed:N0} 件"; }
                string skipped = r.SkippedPaths == 0 ? "" : $"\r\nアクセス不能なパスをスキップ: {r.SkippedPaths:N0} 件";
                detail.Add($"[{kind}] {path}\r\n{state}：{counts}" + skipped + (string.IsNullOrEmpty(r.Error) ? "" : "\r\n" + r.Error));
            }
            string headline = $"インデックス：走査完了 {ready}/{roots.Length} 元" + (scanning > 0 ? $"・走査中 {scanning}" : "") + (waiting > 0 ? $"・待ち {waiting}" : "") + (failed > 0 ? $"・未完了 {failed}" : "");
            string numbers = mode == "grep" ? $"本文 抽出済 {extracted:N0}/{eligible:N0} 件・失敗 {errors:N0}" : $"処理 {processed:N0} 件・DB反映 {committed:N0} 件";
            if (mode == "all" && grep.Length > 0) numbers += $"・本文 {extracted:N0}/{eligible:N0} 件（失敗 {errors:N0}）";
            if (pending) headline += "・更新要求あり";
            if (snap != null) headline += $"（{snap.Updated.ToLocalTime():HH:mm:ss}）";
            string updated = snap == null ? "進捗記録なし（今すぐ更新を実行してください）" : $"最終記録：{snap.Updated.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            string notes = "件数は今回の走査分です。処理件数はファイル・フォルダを含み、DB反映はコミット済みの件数です。\r\n全件数は走査終了まで不明です。本文対象は発見済みの対応ファイルのみ、抽出済は再利用・空文書・文字数上限到達を含みます。未コミット分は中断時に取り消されることがあります。\r\n設定変更後は「今すぐ更新」で最新の条件を反映してください。自動更新を使用していない場合、更新要求が残ったら再度実行してください。";
            return new(headline + "\r\n" + numbers + "\r\n" + capacity, headline + "\r\n" + numbers + "\r\n" + breakdown + "\r\n" + updated + "\r\n\r\n" + string.Join("\r\n\r\n", detail) + "\r\n\r\n" + notes,sizes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException or NotSupportedException)
        { return new("インデックス：状態を取得できません（再試行中）", "状態取得エラー：" + e.Message); }
    }
    void ShowDetails(Launcher owner)
    {
        using var dialog = new Form { Text = "検索インデックスの進捗", Size = new Size(720, 480), StartPosition = FormStartPosition.CenterParent, Font = owner.Font, MinimizeBox = false };
        var chart = new CapacityChart();
        var body = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        footer.Controls.Add(Launcher.Button("閉じる", dialog.Close)); dialog.Controls.Add(body); dialog.Controls.Add(chart); dialog.Controls.Add(footer);
        using var refresh = new System.Windows.Forms.Timer { Interval = 1000 };
        bool busy = false;
        async Task Update()
        {
            if (busy || dialog.IsDisposed) return; busy = true;
            try { var value = await Task.Run(() => Read(mode)); if(!dialog.IsDisposed&&value.Capacity!=null)chart.UpdateValues(value.Capacity); if (!dialog.IsDisposed && body.Text != value.Details) { int pos = body.SelectionStart; body.Text = value.Details; body.SelectionStart = Math.Min(pos, body.TextLength); body.ScrollToCaret(); } }
            catch (Exception e) when(e is IOException or UnauthorizedAccessException) { if(!dialog.IsDisposed)body.Text=e.Message; }
            finally { busy = false; }
        }
        refresh.Tick += async (_, _) => await Update(); dialog.Shown += (_, _) => { refresh.Start(); _ = Update(); }; dialog.FormClosed += (_, _) => refresh.Stop();
        owner.Theme(dialog); dialog.ShowDialog(owner.DialogHost);
    }
    protected override void Dispose(bool disposing) { if (disposing) { timer.Stop(); base.Dispose(disposing); timer.Dispose(); } else base.Dispose(disposing); }
}
