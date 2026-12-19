using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinTools;

sealed class ClipboardHistory : NativeWindow, IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    readonly RichTextBox preview = new() { Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = false };
    readonly CheckBox capture = new() { Text = "履歴の取得を有効にする", AutoSize = true, Anchor = AnchorStyles.Left };
    readonly System.Windows.Forms.Timer retry = new() { Interval = 60 };
    readonly Label status = new() { AutoSize = true, Text = "履歴は最大100件です。" };
    static readonly string CapturePath = Path.Combine(Program.UserDir, "ClipboardCapture.txt");
    static readonly string Store = Path.Combine(Program.UserDir, "ClipboardHistory.dat");
    static readonly string RetentionPath = Path.Combine(Program.UserDir, "ClipboardRetentionDays.txt");
    const int DefaultRetentionDays = 30;
    const int MaxRetentionDays = 365;
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 500 };
    readonly System.Windows.Forms.Timer expiryTimer = new() { Interval = 60_000 };
    bool dirty, loadFailed;
    readonly Queue<ListViewItem> captured = new();
    sealed record Entry(DateTimeOffset Time, string Text);
    string? last;
    uint pending, ignored;
    int attempts;
    int retentionDays = DefaultRetentionDays;
    bool listening, changingCapture;

    internal ClipboardHistory(Launcher owner, Control page)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new(SizeType.Percent, 66)); grid.ColumnStyles.Add(new(SizeType.Percent, 34));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.Absolute, 115));
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        void CopySelected()
        {
            if (list.SelectedItems.Count == 0) return;
            try { Clipboard.SetText(((Entry)list.SelectedItems[0].Tag!).Text); ignored = GetClipboardSequenceNumber(); }
            catch (ExternalException) { status.Text = "クリップボードを使用中です。再試行してください。"; }
        }
        void DeleteSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var selected = list.SelectedItems[0];
            int count = captured.Count;
            for (int i = 0; i < count; i++)
            {
                var item = captured.Dequeue();
                if (item != selected) captured.Enqueue(item);
            }
            list.Items.Remove(selected);
            last = (captured.LastOrDefault()?.Tag as Entry)?.Text;
            dirty = true;
            Save();
        }
        var menu = new ContextMenuStrip();
        menu.Items.Add("選択内容をコピー", null, (_, _) => CopySelected());
        menu.Items.Add("選択内容を削除", null, (_, _) => DeleteSelected());
        menu.Opening += (_, e) => e.Cancel = list.SelectedItems.Count == 0;
        list.MouseDown += (_, e) => { if (e.Button == MouseButtons.Right) { list.SelectedItems.Clear(); if (list.GetItemAt(e.X, e.Y) is { } item) item.Selected = item.Focused = true; } };
        list.ContextMenuStrip = menu;
        list.Disposed += (_, _) => menu.Dispose();
        list.ItemActivate += (_, _) => CopySelected();
        bar.Controls.Add(capture);
        bar.Controls.Add(Launcher.Button("全履歴を削除", () => { retry.Stop(); last = null; captured.Clear(); list.Items.Clear(); preview.Clear(); loadFailed = false; dirty = true; Save(); }));
        try
        {
            if (File.Exists(RetentionPath) && int.TryParse(File.ReadAllText(RetentionPath), out int saved) &&
                saved is >= 1 and <= MaxRetentionDays) retentionDays = saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e.Message); }
        var days = new NumericUpDown { Minimum = 1, Maximum = MaxRetentionDays, Value = retentionDays, Width = 70, Anchor = AnchorStyles.Left };
        bar.Controls.Add(new Label { Text = "保存期間（日）", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 3, 3, 3) });
        bar.Controls.Add(days);
        bar.Controls.Add(Launcher.Button("適用", () =>
        {
            try
            {
                NativeSettings.Atomic(RetentionPath, days.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                retentionDays = (int)days.Value;
                Expire();
                SetStatus();
                Save();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { status.Text = "保存期間を変更できませんでした。"; }
        }));
        list.Columns.Add("時刻", 160); list.Columns.Add("コピーしたテキスト", 480);
        new TableSort(list, (item, column) => column == 0 ? ((Entry)item.Tag!).Time : (IComparable?)null).Enable();
        list.ClientSizeChanged += (_, _) => list.Columns[1].Width = Math.Max(100, list.ClientSize.Width - list.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 4);
        list.SelectedIndexChanged += (_, _) => preview.Text = list.SelectedItems.Count > 0 ? ((Entry)list.SelectedItems[0].Tag!).Text : "";
        grid.Controls.Add(bar, 0, 0); grid.Controls.Add(status, 0, 1); grid.Controls.Add(list, 0, 2); grid.Controls.Add(preview, 0, 3);
        grid.SetColumnSpan(bar, 2); grid.SetColumnSpan(status, 2);
        var presets = new ClipboardPresets(owner, text => PresetClipboard.Copy(Handle, text));
        grid.Controls.Add(presets, 1, 2); grid.SetRowSpan(presets, 2);
        page.Controls.Add(grid); owner.Theme(page);
        Load();
        saveTimer.Tick += (_, _) => Save();
        expiryTimer.Tick += (_, _) => { Expire(); Save(); };
        expiryTimer.Start();
        retry.Tick += (_, _) => ReadPending();
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
        try
        {
            if (File.Exists(CapturePath))
            {
                if (!bool.TryParse(File.ReadAllText(CapturePath), out bool enabled)) throw new InvalidDataException();
                if (enabled) Start();
            }
            else Start();
            capture.Checked = listening;
            SetStatus();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ExternalException)
        { status.Text = "履歴の設定を復元できませんでした。取得はオフです。"; }
        Expire();
        Save();
        capture.CheckedChanged += (_, _) => {
            if (changingCapture) return;
            bool previous = listening;
            string? error = null;
            try
            {
                if (capture.Checked)
                {
                    if (MessageBox.Show(owner.DialogHost, "他のアプリのコピー内容も取得します。この設定は次回起動時も有効です。機密情報を扱うときはオフにしてください。",
                        "クリップボード履歴", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    Start();
                    try { NativeSettings.Atomic(CapturePath, "true"); }
                    catch { Stop(); throw; }
                }
                else
                {
                    Stop();
                    NativeSettings.Atomic(CapturePath, "false");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException)
            {
                error = previous && !listening
                    ? "取得を停止しましたが設定を保存できません。次回起動時に再度有効になる可能性があります。"
                    : "履歴の設定を変更できませんでした。";
            }
            finally
            {
                changingCapture = true; capture.Checked = listening; changingCapture = false;
                SetStatus(); if (error != null) status.Text = error;
            }
        };
    }
    void Start()
    {
        ignored = GetClipboardSequenceNumber();
        listening = AddClipboardFormatListener(Handle);
        if (!listening) throw new ExternalException("クリップボード履歴の取得を開始できませんでした。");
    }
    void SetStatus() => status.Text = (listening ? "取得中" : "取得停止中") + $"　保存期間 {retentionDays} 日・最大 100 件（暗号化）";

    void Expire()
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays);
        int count = captured.Count;
        for (int i = 0; i < count; i++)
        {
            var item = captured.Dequeue();
            if (((Entry)item.Tag!).Time > cutoff) captured.Enqueue(item);
            else { list.Items.Remove(item); dirty = true; }
        }
        last = (captured.LastOrDefault()?.Tag as Entry)?.Text;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x031D && listening)
        {
            pending = GetClipboardSequenceNumber(); attempts = 0;
            ReadPending();
        }
        base.WndProc(ref m);
    }

    void ReadPending()
    {
        retry.Stop();
        if (!listening || pending == ignored || pending != GetClipboardSequenceNumber()) return;
        try
        {
            if (PresetClipboard.Excluded) return;
            Expire();
            var text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (pending != GetClipboardSequenceNumber()) return;
            if (text.Length is 0 or > 65536 || text == last) return;
            Add(new Entry(DateTimeOffset.Now, text));
            dirty = true;
            saveTimer.Stop();
            saveTimer.Start();
        }
        catch (ExternalException) { if (++attempts < 5) retry.Start(); }
    }

    void Add(Entry entry)
    {
            var text = last = entry.Text;
            var row = new ListViewItem(new[] { entry.Time.ToString("MM-dd HH:mm:ss"), text[..Math.Min(120, text.Length)].Replace('\r', ' ').Replace('\n', ' ') }) { Tag = entry };
            captured.Enqueue(row);
            if (list.ListViewItemSorter == null) list.Items.Insert(0, row);
            else list.Items.Add(row);
            if (captured.Count > 100) list.Items.Remove(captured.Dequeue());
            if (list.ListViewItemSorter != null) list.Sort();
    }

    void Load()
    {
        if (!File.Exists(Store)) return;
        try
        {
            if (new FileInfo(Store).Length > 64 * 1024 * 1024) throw new InvalidDataException();
            var plain = UserDataProtection.Transform(Convert.FromBase64String(File.ReadAllText(Store)), false);
            try
            {
                var entries = JsonSerializer.Deserialize<Entry[]>(plain) ?? [];
                foreach (var entry in entries.TakeLast(100))
                    if (entry?.Text is { Length: > 0 and <= 65536 }) Add(entry);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or JsonException or FormatException or InvalidDataException)
        { loadFailed = true; }
    }

    void Save()
    {
        saveTimer.Stop();
        if (!dirty) return;
        if (loadFailed) { status.Text = "保存済みの履歴を読み込めません。全履歴を削除すると保存を再開できます。"; return; }
        try
        {
            if (captured.Count == 0) File.Delete(Store);
            else
            {
                var plain = JsonSerializer.SerializeToUtf8Bytes(captured.Select(row => (Entry)row.Tag!));
                try { NativeSettings.Atomic(Store, Convert.ToBase64String(UserDataProtection.Transform(plain, true))); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            dirty = false;
            SetStatus();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        { status.Text = "クリップボード履歴を保存できませんでした。"; }
    }

    void Stop() { retry.Stop(); if (listening) RemoveClipboardFormatListener(Handle); listening = false; }
    public void Dispose() { Stop(); expiryTimer.Dispose(); Save(); DestroyHandle(); retry.Dispose(); saveTimer.Dispose(); }
}
