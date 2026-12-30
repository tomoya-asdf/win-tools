using System.Text;
using System.Text.Json;

namespace WinTools;

static class ExecutionHistoryPanel
{
    const int Limit = 1000;
    static readonly string[] CsvFields = ["StartTime", "EndTime", "Name", "Kind", "ToolPath", "Status", "DurationMs", "Error"];
    sealed record Entry(JsonElement Data)
    {
        internal string Get(string name) => Data.TryGetProperty(name, out var value) ? value.ToString() : "";
        internal DateTimeOffset? Start { get; } = Data.TryGetProperty("StartTime",out var time) ? TableSort.Timestamp(time.ToString()) : null;
        long? duration;
        string? search;
        internal long? Duration => duration ??= TableSort.Number(Get("DurationMs"));
        internal string Search => search ??= string.Join(" ",Get("Name"),Get("Kind"),Get("ToolPath"),Get("Error"));
    }

    internal static void Build(Launcher owner, Control page)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var query = new TextBox { Width = 210, PlaceholderText = "ツール名・パス・エラーで絞り込み" };
        var filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
        filter.Items.AddRange(["すべて", "Succeeded", "Failed", "Launched", "Cancelled"]);
        filter.SelectedIndex = 0;
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        list.Columns.Add("実行時刻", 168); list.Columns.Add("ツール", 170); list.Columns.Add("結果", 105);
        list.Columns.Add("時間 (ms)", 95); list.Columns.Add("エラー", 200);
        var sorter = new TableSort(list, (item, column) => {
            var entry = (Entry)item.Tag!;
            return column switch { 0 => (IComparable?)entry.Start, 3 => (IComparable?)entry.Duration, _ => null };
        });
        sorter.Enable(); sorter.Set(0, true);
        var status = new Label { AutoSize = true };
        List<Entry> records = [];

        void Refresh()
        {
            var selected = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag : null;
            var text = query.Text.Trim();
            var state = filter.SelectedIndex == 0 ? null : filter.Text;
            var rows = records.Where(e => (state == null || e.Get("Status") == state) &&
                (text.Length == 0 || e.Search.Contains(text, StringComparison.OrdinalIgnoreCase)))
                .Select(e => new ListViewItem(new[] { e.Start?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? e.Get("StartTime"),
                    e.Get("Name"), e.Get("Status"), e.Get("DurationMs"), e.Get("Error") }) { Tag = e }).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear(); list.Items.AddRange(rows); list.Sort();
                if (selected != null && rows.FirstOrDefault(row => ReferenceEquals(row.Tag, selected)) is { } item) item.Selected = true;
            }
            finally { list.EndUpdate(); }
            status.Text = $"{rows.Length:N0} 件表示（直近 {Limit:N0} 件が対象）";
        }
        int revision = 0;
        async void Reload()
        {
            int request = ++revision;
            try
            {
                var data = await Task.Run(Read);
                if (list.IsDisposed || revision != request) return;
                records = data;
                Refresh();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!status.IsDisposed && revision == request) status.Text = "履歴を読み込めませんでした: " + e.Message; }
        }
        void Export()
        {
            if (list.Items.Count == 0) return;
            using var save = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "ツール実行履歴.csv" };
            if (save.ShowDialog(owner.DialogHost) != DialogResult.OK) return;
            try
            {
                var lines = list.Items.Cast<ListViewItem>().Select(row => {
                    var entry = (Entry)row.Tag!;
                    return string.Join(",", CsvFields.Select(field => Escape(entry.Get(field))));
                });
                File.WriteAllLines(save.FileName, lines.Prepend(string.Join(",", CsvFields)), new UTF8Encoding(true));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(owner.DialogHost, e.Message, "ツール実行履歴"); }
        }
        void Detail()
        {
            if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not Entry entry) return;
            using var dialog = new Form { Text = "ツール実行履歴の詳細", Size = new Size(800, 500), StartPosition = FormStartPosition.CenterParent };
            dialog.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
                Text = string.Join(Environment.NewLine, CsvFields.Select(field => field + ": " + entry.Get(field))) });
            owner.Theme(dialog); dialog.ShowDialog(owner.DialogHost);
        }
        bar.Controls.Add(query); bar.Controls.Add(filter);
        bar.Controls.Add(Launcher.Button("更新", Reload)); bar.Controls.Add(Launcher.Button("CSV保存", Export));
        bar.Controls.Add(Launcher.Button("詳細", Detail));
        grid.Controls.Add(bar, 0, 0); grid.Controls.Add(list, 0, 1); grid.Controls.Add(status, 0, 2);
        page.Controls.Add(grid);
        query.TextChanged += (_, _) => Refresh(); filter.SelectedIndexChanged += (_, _) => Refresh();
        list.ItemActivate += (_, _) => Detail();
        page.VisibleChanged += (_, _) => { if (page.Visible) Reload(); };
        if (page.Visible) Reload();
    }

    static List<Entry> Read()
    {
        var records = new List<Entry>();
        var directory = Path.Combine(Program.UserDir, "History");
        if (!Directory.Exists(directory)) return records;
        foreach (var file in HistoryFiles(directory))
        {
            var tail = new Queue<Entry>();
            foreach (var entry in Entries(file))
            {
                tail.Enqueue(entry);
                if (tail.Count > Limit) tail.Dequeue();
            }
            records.AddRange(tail.Reverse().Take(Limit - records.Count));
            if (records.Count == Limit) break;
        }
        return records;
    }

    static IEnumerable<string> HistoryFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.history.jsonl").OrderDescending(StringComparer.Ordinal);

    static IEnumerable<Entry> Entries(string file, bool retain = true)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException) { continue; }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object) yield return new Entry(retain ? root.Clone() : root);
            }
        }
    }

    internal static string HistoryKey(Tool tool) => Guid.TryParse(tool.Id, out var id)
        ? tool.Kind + "\0" + id.ToString()
        : LegacyKey(tool.Kind, tool.Path, tool.Name);

    internal static string LegacyKey(string kind, string path, string name) =>
        kind + "\0" + path + (kind == "CustomTool" ? "\0" + name : "");

    internal static Dictionary<string, DateTimeOffset> Latest()
    {
        var latest = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var directory = Path.Combine(Program.UserDir, "History");
        if (!Directory.Exists(directory)) return latest;
        foreach (var file in HistoryFiles(directory))
        foreach (var entry in Entries(file, retain: false))
        {
            if (entry.Start is not { } start) continue;
            string kind = entry.Get("Kind");
            string key = Guid.TryParse(entry.Get("ToolId"), out var id) ? kind + "\0" + id.ToString()
                : LegacyKey(kind, entry.Get("ToolPath"), entry.Get("Name"));
            if (!latest.TryGetValue(key, out var previous) || start > previous) latest[key] = start;
        }
        return latest;
    }

    static string Escape(string value)
    {
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
