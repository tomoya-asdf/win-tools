using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WinTools;

static class NativeInventory
{
    const int MaxDataRows = 1_048_575;
    static readonly string[] PackageExtensions = [".xlsx", ".xlsm", ".xltx", ".xltm", ".xlam"];
    static readonly string[] LegacyExtensions = [".xls", ".xlsb", ".xlt", ".xla"];
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace Strict = "http://purl.oclc.org/ooxml/spreadsheetml/main";
    static readonly XNamespace Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace StrictOffice = "http://purl.oclc.org/ooxml/officeDocument/relationships";
    static readonly XNamespace Relations = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace Content = "http://schemas.openxmlformats.org/package/2006/content-types";
    internal record Sheet(int Index, string Name, string Kind, string Visibility);
    record Filters(Regex? Name, Regex? Folder, Regex? Exclude, Regex? Extra);
    record Candidate(FileInfo File, string Folder, string Relative);
    const int PreviewLimit = 1000;
    record Result(int Rows, int Errors);
    sealed class PreviewData
    {
        internal List<object[]> Rows { get; } = [];
        internal List<object[]> Errors { get; } = [];
    }
    static string[] Headers(bool sheets) => sheets ? ["No", "ブック名", "相対パス", "フルパス", "シート順", "シート名", "種類", "表示状態", "相対フォルダ"] :
        ["No", "ファイル名", "拡張子", "相対フォルダ", "相対パス", "フルパス", "サイズ (byte)", "更新日時"];

    internal static string Show(Launcher owner, bool sheets)
    {
        string title = sheets ? "Excel シート一覧を作成" : "ファイル一覧を作成";
        using var dialog = new Form { Text = title, Font = owner.Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(690, 480), MinimumSize = new Size(560, 400), MinimizeBox = false };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        NativeUi.ResponsiveFields(panel);
        layout.Controls.Add(panel, 0, 0); dialog.Controls.Add(layout);
        panel.Controls.Add(NativeUi.Heading("1. 対象を選ぶ"));
        var path = new TextBox { PlaceholderText = "対象の絶対パス" }; panel.Controls.Add(path);
        var pick = NativeUi.ActionRow(panel);
        pick.Controls.Add(Launcher.Button("フォルダを選択", () => { using var d = new FolderBrowserDialog(); if (d.ShowDialog(dialog) == DialogResult.OK) path.Text = d.SelectedPath; }));
        if (sheets) pick.Controls.Add(Launcher.Button("Excel ファイルを選択", () => {
            using var d = new OpenFileDialog { Filter = "Excel ブック|" + string.Join(";", PackageExtensions.Concat(LegacyExtensions).Select(e => "*" + e)) };
            if (d.ShowDialog(dialog) == DialogResult.OK) path.Text = d.FileName;
        }));
        panel.Controls.Add(NativeUi.Heading("2. 絞り込み（任意・正規表現）"));
        TextBox Field(string caption, string example) { panel.Controls.Add(NativeUi.Description(caption)); var t = new TextBox { PlaceholderText = example }; panel.Controls.Add(t); return t; }
        var name = Field(sheets ? "ブック名" : "ファイル名", "例: ^売上");
        var extra = Field(sheets ? "シート名" : "拡張子（ドットなし）", sheets ? "例: ^集計" : "例: ^(xlsx|csv)$");
        var folder = Field("相対フォルダ（対象ルートは .）", "例: 請求");
        var exclude = Field("探索しないフォルダ", "例: node_modules");
        var legacy = new CheckBox { Text = "旧形式をデスクトップ版 Excel で読み取る（信頼できるブックのみ）", AutoSize = true };
        if (sheets) panel.Controls.Add(legacy);
        var status = NativeUi.Description("空欄は全件です。条件は AND で、大文字小文字は区別しません。");
        layout.Controls.Add(status, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(actions, 0, 2);
        CancellationTokenSource? active = null;
        string outcome = "Cancelled";
        var close = Launcher.Button("閉じる", () => { if (active == null) dialog.Close(); else active.Cancel(); });
        string? savedPath = null;
        var open = Launcher.Button("結果を開く", () => {
            try
            {
                if (savedPath == null) return;
                Program.Open(savedPath);
                if (owner.AlwaysOnTopEnabled) { dialog.Close(); owner.HideToTray(); }
            }
            catch (Exception e) { MessageBox.Show(dialog, e.Message); }
        });
        open.Enabled = false;
        Button run = null!;
        run = Launcher.Button("3. 結果を確認", async () => {
            string? stage = null;
            try
            {
                var target = path.Text.Trim();
                if (!Path.IsPathFullyQualified(target) || !(Directory.Exists(target) || (sheets && File.Exists(target))))
                    throw new ArgumentException("対象フォルダまたは Excel ファイルを指定してください。");
                target = Path.GetFullPath(target);
                bool includeLegacy = legacy.Checked;
                if (File.Exists(target) && !PackageExtensions.Contains(Path.GetExtension(target), CI) &&
                    !(includeLegacy && LegacyExtensions.Contains(Path.GetExtension(target), CI)))
                    throw new ArgumentException("対応する Excel ファイルを選択してください。旧形式はチェックをオンにしてください。");
                var filters = new Filters(Pattern(name.Text), Pattern(folder.Text), Pattern(exclude.Text), Pattern(extra.Text));
                using var cts = new CancellationTokenSource(); active = cts;
                panel.Enabled = run.Enabled = open.Enabled = false; close.Text = "中止";
                var progress = new Progress<string>(message => { if (!dialog.IsDisposed && active == cts) status.Text = message; });
                stage = Path.Combine(Program.UserDir, ".wintools-" + Guid.NewGuid().ToString("N") + ".tmp");
                Directory.CreateDirectory(Program.UserDir);
                var preview = new PreviewData();
                var result = await OnSta(() => Build(target, stage!, sheets, includeLegacy, filters, progress, cts.Token, preview));
                cts.Token.ThrowIfCancellationRequested();
                status.Text = $"探索完了：{result.Rows:N0} 行 / エラー {result.Errors:N0} 件";
                var destination = ShowPreview(owner, dialog, title, target, sheets, result, preview);
                if (destination == null) { status.Text = "保存しませんでした。"; return; }
                var (output, overwrite) = destination.Value;
                status.Text = "Excel を保存中…";
                await Task.Run(() => Publish(stage!, output, overwrite, cts.Token));
                outcome = "Succeeded";
                status.Text = $"保存しました：{result.Rows:N0} 行 / エラー {result.Errors:N0} 件";
                open.Enabled = true; savedPath = output;
            }
            catch (OperationCanceledException) { status.Text = "中止しました。出力ファイルは変更していません。"; }
            catch (Exception e) { status.Text = "一覧を作成できませんでした。"; MessageBox.Show(dialog, e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally
            {
                active = null; panel.Enabled = run.Enabled = true; open.Enabled = savedPath != null; close.Text = "閉じる";
                if (stage != null) DeleteStage(stage);
            }
        });
        dialog.FormClosing += (_, e) => { if (active != null) { e.Cancel = true; active.Cancel(); } };
        actions.Controls.Add(close); actions.Controls.Add(run); actions.Controls.Add(open);
        dialog.AcceptButton = run; dialog.CancelButton = close;
        owner.Theme(dialog); dialog.ShowDialog(owner);
        return outcome;
    }

    static (string Path, bool Overwrite)? ShowPreview(Launcher owner, Form parent, string title, string target, bool sheets, Result result, PreviewData data)
    {
        using var form = new Form { Text = title + "：保存前の確認", Font = parent.Font,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(1000, 560), MinimumSize = new Size(600, 360) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(NativeUi.Description($"結果 {result.Rows:N0} 行 / 探索エラー {result.Errors:N0} 件。各タブは先頭 {PreviewLimit:N0} 件まで表示。Excel には取得済みの全結果を保存します。"), 0, 0);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        void AddTab(string name, string[] headers, List<object[]> rows)
        {
            var page = new TabPage(name);
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true };
            foreach (var header in headers) list.Columns.Add(header, header.Contains("パス") || header == "内容" ? 330 : header == "No" ? 70 : 150);
            list.BeginUpdate();
            foreach (var row in rows)
            {
                var values = row.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").ToArray();
                list.Items.Add(new ListViewItem(values) { ToolTipText = string.Join(Environment.NewLine, values) });
            }
            list.EndUpdate(); page.Controls.Add(list); tabs.TabPages.Add(page);
        }
        AddTab("結果", Headers(sheets), data.Rows);
        AddTab("探索エラー", ["対象パス", "内容"], data.Errors);
        layout.Controls.Add(tabs, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = Launcher.Button("保存せず閉じる", () => form.DialogResult = DialogResult.Cancel);
        (string Path, bool Overwrite)? destination = null;
        var save = Launcher.Button("Excel に保存", () => {
            using var picker = new SaveFileDialog { Filter = "Excel ブック|*.xlsx", FileName = sheets ? "シート一覧.xlsx" : "ファイル一覧.xlsx", OverwritePrompt = false };
            if (picker.ShowDialog(form) != DialogResult.OK) return;
            var output = Path.GetFullPath(picker.FileName);
            bool overwrite = File.Exists(output);
            if (CI.Equals(target, output) || (overwrite && Directory.Exists(target) && IsInside(target, output)))
            {
                MessageBox.Show(form, "入力ファイルの上書きを避けるため、別の保存先を指定してください。", title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (overwrite && MessageBox.Show(form, "既存のファイルを上書きしますか？\n" + output, title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            destination = (output, overwrite);
            form.DialogResult = DialogResult.OK;
        });
        actions.Controls.Add(cancel); actions.Controls.Add(save); layout.Controls.Add(actions, 0, 2);
        form.Controls.Add(layout); form.CancelButton = cancel; owner.Theme(form);
        return form.ShowDialog(parent) == DialogResult.OK ? destination : null;
    }
    static void DeleteStage(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e.Message); }
    }
    static void Publish(string stage, string output, bool overwrite, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var temp = Path.Combine(Path.GetDirectoryName(output)!, ".wintools-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var input = File.OpenRead(stage))
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyToAsync(file, 81920, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite);
        }
        finally { DeleteStage(temp); }
    }
    static Regex? Pattern(string text) => text.Length == 0 ? null : new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    static bool Match(Regex? regex, string text) => regex == null || regex.IsMatch(text);
    static bool IsInside(string root, string path) => path.StartsWith(Path.TrimEndingDirectorySeparator(root) + (Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(root)) ? "" : Path.DirectorySeparatorChar.ToString()), StringComparison.OrdinalIgnoreCase);
    static Task<T> OnSta<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { completion.SetResult(work()); } catch (Exception e) { completion.SetException(e); } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }

    static Result Build(string target, string stage, bool sheets, bool legacy, Filters filters, IProgress<string>? progress, CancellationToken token, PreviewData? preview = null)
    {
        var candidates = new List<Candidate>();
        var issues = new List<object[]>();
        int skipped = 0, excluded = 0, examined = 0, issueCount = 0, completed = 0, count = 0;
        void Error(string path, string message)
        {
            issueCount++;
            if (issues.Count >= MaxDataRows) return;
            object[] row = [path, message]; issues.Add(row);
            if (preview != null && preview.Errors.Count < PreviewLimit) preview.Errors.Add(row);
        }
        void Add(FileInfo file, string folder, string relative)
        {
            examined++;
            if (sheets && file.Name.StartsWith("~$")) return;
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; return; }
            if (!Match(filters.Name, file.Name) || !Match(filters.Folder, folder)) return;
            if (sheets ? !(PackageExtensions.Contains(file.Extension, CI) || (legacy && LegacyExtensions.Contains(file.Extension, CI))) : !Match(filters.Extra, file.Extension.TrimStart('.'))) return;
            candidates.Add(new(file, folder, relative));
        }
        progress?.Report("対象を収集中…");
        if (File.Exists(target))
        {
            if (filters.Exclude?.IsMatch(".") == true) excluded++; else Add(new FileInfo(target), ".", Path.GetFileName(target));
        }
        else
        {
            var pending = new Stack<DirectoryInfo>(); pending.Push(new(target));
            while (pending.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(target, dir.FullName);
                try
                {
                    if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    if (filters.Exclude?.IsMatch(relative) == true) { excluded++; continue; }
                    foreach (var item in dir.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (item is DirectoryInfo child) pending.Push(child);
                        else if (item is FileInfo file) Add(file, relative, Path.GetRelativePath(target, file.FullName));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error(dir.FullName, e.Message); }
            }
        }
        candidates.Sort((a, b) => CI.Compare(a.Relative, b.Relative));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        IEnumerable<object[]> Rows()
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                var (file, folder, relative) = candidate;
                List<object[]> rows = [];
                try
                {
                    file.Refresh();
                    if (!file.Exists) throw new FileNotFoundException("ファイルが見つかりません。", file.FullName);
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; }
                    else if (!sheets) rows.Add([file.Name, file.Extension.TrimStart('.'), folder, relative, file.FullName, file.Length, file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)]);
                    else
                    {
                        var metadata = PackageExtensions.Contains(file.Extension, CI) ? ReadPackage(file.FullName) : ReadLegacy(file.FullName, token);
                        foreach (var sheet in metadata.Where(x => Match(filters.Extra, x.Name)))
                            rows.Add([file.Name, relative, file.FullName, sheet.Index, sheet.Name, sheet.Kind, sheet.Visibility, folder]);
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or ArgumentException or COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                { Error(file.FullName, e.Message); }
                foreach (var row in rows)
                {
                    if (count == MaxDataRows) { Error(file.FullName, "Excel の行数上限に達しました。取得済みの結果を保存します。"); yield break; }
                    var numbered = new object[] { ++count }.Concat(row).ToArray();
                    if (preview != null && preview.Rows.Count < PreviewLimit) preview.Rows.Add(numbered);
                    yield return numbered;
                }
                completed++;
                if (timer.ElapsedMilliseconds >= 150 || completed == candidates.Count)
                { progress?.Report($"一覧作成中：{100L * completed / candidates.Count}% ({completed:N0}/{candidates.Count:N0})"); timer.Restart(); }
            }
        }
        using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteWorkbook(zip, sheets ? "シート一覧" : "ファイル一覧");
            WriteSheet(zip, 1, Headers(sheets), Rows(), token);
            WriteSheet(zip, 2, ["対象パス", "内容"], issues, token);
            WriteSheet(zip, 3, ["項目", "値"], new object[][] {
                ["状態", completed == candidates.Count ? "完了" : "行数上限"], ["対象", target], ["一致行数", count], ["対象ファイル数", candidates.Count],
                ["処理済みファイル数", completed], ["確認したファイル数", examined], ["探索エラー件数", issueCount],
                ["スキップしたリンク数", skipped], ["除外したフォルダ数", excluded], ["名前の条件", filters.Name?.ToString() ?? ""],
                ["相対フォルダの条件", filters.Folder?.ToString() ?? ""], ["除外フォルダの条件", filters.Exclude?.ToString() ?? ""],
                [sheets ? "シート名の条件" : "拡張子の条件", filters.Extra?.ToString() ?? ""],
                ["進捗率", (candidates.Count == 0 ? 100 : 100L * completed / candidates.Count) + "%"] }, token);
        }
        token.ThrowIfCancellationRequested();
        return new(count, issueCount);
    }
    static XDocument ReadXml(ZipArchive zip, string part)
    {
        var entry = zip.GetEntry(part) ?? throw new InvalidDataException("構成ファイルがありません: " + part);
        const int limit = 16 * 1024 * 1024;
        if (entry.Length > limit) throw new InvalidDataException("ブックのメタデータが大きすぎます。");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit });
        return XDocument.Load(reader);
    }

    internal static List<Sheet> ReadPackage(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var office = ReadXml(zip, "_rels/.rels").Root!.Elements(Relations + "Relationship").SingleOrDefault(e =>
            (string?)e.Attribute("Type") is "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" or "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument")
            ?? throw new InvalidDataException("ブックへの内部参照がありません。");
        if ((string?)office.Attribute("TargetMode") == "External" ||
            !Uri.TryCreate(new Uri("http://package/"), (string?)office.Attribute("Target"), out var uri) || uri.Scheme != "http" || uri.Host != "package" || uri.Query != "" || uri.Fragment != "")
            throw new InvalidDataException("ブックの内部参照が不正です。");
        var part = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        var book = ReadXml(zip, part).Root ?? throw new InvalidDataException("ブックの XML が空です。");
        var ns = book.Name.Namespace;
        if ((ns != Main && ns != Strict) || book.Name.LocalName != "workbook") throw new InvalidDataException("対応する Open XML ブックではありません。");
        int slash = part.LastIndexOf('/') + 1;
        var rels = ReadXml(zip, part[..slash] + "_rels/" + part[slash..] + ".rels").Root!
            .Elements(Relations + "Relationship").ToDictionary(e => (string?)e.Attribute("Id") ?? "", StringComparer.Ordinal);
        var result = new List<Sheet>();
        foreach (var sheet in book.Element(ns + "sheets")?.Elements(ns + "sheet") ?? Enumerable.Empty<XElement>())
        {
            var id = (string?)sheet.Attribute(Office + "id") ?? (string?)sheet.Attribute(StrictOffice + "id") ?? "";
            if (!rels.TryGetValue(id, out var rel) || (string?)rel.Attribute("TargetMode") == "External") throw new InvalidDataException("シートの内部参照が不正です。");
            string kind = ((string?)rel.Attribute("Type"))?.Split('/').Last() switch {
                "worksheet" or "xlMacrosheet" or "xlIntlMacrosheet" => "ワークシート", "chartsheet" => "グラフ", "dialogsheet" => "ダイアログ",
                _ => throw new InvalidDataException("対応していないシート種別です。") };
            string state = (string?)sheet.Attribute("state") switch { null or "visible" => "表示", "hidden" => "非表示", "veryHidden" => "VeryHidden", _ => throw new InvalidDataException("シートの表示状態が不正です。") };
            var name = Regex.Replace((string?)sheet.Attribute("name") ?? "", @"_x([0-9a-fA-F]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            result.Add(new(result.Count + 1, name, kind, state));
        }
        return result;
    }

    static List<Sheet> ReadLegacy(string path, CancellationToken token)
    {
        var type = Type.GetTypeFromProgID("Excel.Application") ?? throw new InvalidOperationException("旧形式の読み取りにはデスクトップ版 Excel が必要です。");
        object? excel = null, books = null, book = null, sheets = null;
        static void Release(object? obj) { if (obj != null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj); }
        try
        {
            excel = Activator.CreateInstance(type)!;
            dynamic app = excel;
            app.Visible = false; app.DisplayAlerts = false; app.EnableEvents = false; app.AutomationSecurity = 3;
            books = app.Workbooks;
            book = ((dynamic)books).Open(Filename: path, UpdateLinks: 0, ReadOnly: true, Password: "", WriteResPassword: "", IgnoreReadOnlyRecommended: true, Editable: true, Notify: false, AddToMru: false);
            sheets = ((dynamic)book).Sheets;
            var result = new List<Sheet>();
            int total = ((dynamic)sheets).Count;
            for (int i = 1; i <= total; i++)
            {
                token.ThrowIfCancellationRequested();
                object sheet = ((dynamic)sheets)[i];
                try
                {
                    dynamic value = sheet;
                    string kind;
                    try { kind = ((int)value.Type) switch { -4167 => "ワークシート", -4109 => "グラフ", -4116 => "ダイアログ", 3 or 4 => "マクロシート", _ => "その他" }; }
                    catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { kind = "グラフ"; }
                    string state = ((int)value.Visible) switch { -1 => "表示", 0 => "非表示", 2 => "VeryHidden", _ => "不明" };
                    result.Add(new(i, (string)value.Name, kind, state));
                }
                finally { Release(sheet); }
            }
            return result;
        }
        finally
        {
            try { if (book != null) ((dynamic)book).Close(false); }
            finally { try { if (excel != null) ((dynamic)excel).Quit(); } finally { Release(sheets); Release(book); Release(books); Release(excel); } }
        }
    }

    static void WriteWorkbook(ZipArchive zip, string title)
    {
        void Part(string path, XElement root) { using var stream = zip.CreateEntry(path).Open(); new XDocument(root).Save(stream); }
        var ids = Enumerable.Range(1, 3).ToArray();
        Part("[Content_Types].xml", new XElement(Content + "Types",
            new XElement(Content + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Content + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(Content + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            ids.Select(i => new XElement(Content + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));
        XElement Rel(int i, string kind, string target) => new(Relations + "Relationship", new XAttribute("Id", "rId" + i), new XAttribute("Type", Office.NamespaceName + "/" + kind), new XAttribute("Target", target));
        Part("_rels/.rels", new XElement(Relations + "Relationships", Rel(1, "officeDocument", "xl/workbook.xml")));
        Part("xl/_rels/workbook.xml.rels", new XElement(Relations + "Relationships", ids.Select(i => Rel(i, "worksheet", $"worksheets/sheet{i}.xml"))));
        string[] names = [title, "探索エラー", "実行情報"];
        Part("xl/workbook.xml", new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Office.NamespaceName),
            new XElement(Main + "bookViews", new XElement(Main + "workbookView")),
            new XElement(Main + "sheets", ids.Select(i => new XElement(Main + "sheet", new XAttribute("name", names[i - 1]), new XAttribute("sheetId", i), new XAttribute(Office + "id", "rId" + i))))));
    }

    static string CellText(string value)
    {
        if (value.Length > 32767) value = value[..(char.IsHighSurrogate(value[32766]) ? 32766 : 32767)];
        return Regex.Replace(value, @"_x[0-9a-fA-F]{4}_|[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]", m =>
            m.Length == 1 ? $"_x{(int)m.Value[0]:X4}_" : "_x005F_" + m.Value[1..]);
    }

    static void WriteSheet(ZipArchive zip, int index, string[] headers, IEnumerable<object[]> rows, CancellationToken token)
    {
        using var stream = zip.CreateEntry($"xl/worksheets/sheet{index}.xml").Open();
        using var xml = XmlWriter.Create(stream);
        string ns = Main.NamespaceName;
        void Start(string tag) => xml.WriteStartElement(tag, ns);
        int number = 0;
        void Row(IEnumerable<object> values)
        {
            token.ThrowIfCancellationRequested();
            Start("row"); xml.WriteAttributeString("r", (++number).ToString(CultureInfo.InvariantCulture));
            int column = 0;
            foreach (var value in values)
            {
                Start("c"); xml.WriteAttributeString("r", $"{(char)('A' + column++)}{number.ToString(CultureInfo.InvariantCulture)}");
                if (value is int or long) xml.WriteElementString("v", ns, Convert.ToString(value, CultureInfo.InvariantCulture));
                else
                {
                    xml.WriteAttributeString("t", "inlineStr"); Start("is"); Start("t");
                    xml.WriteAttributeString("xml", "space", XNamespace.Xml.NamespaceName, "preserve");
                    xml.WriteString(CellText(value.ToString() ?? "")); xml.WriteEndElement(); xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        Start("worksheet");
        Start("sheetViews"); Start("sheetView"); xml.WriteAttributeString("workbookViewId", "0");
        Start("pane"); xml.WriteAttributeString("ySplit", "1"); xml.WriteAttributeString("topLeftCell", "A2"); xml.WriteAttributeString("activePane", "bottomLeft"); xml.WriteAttributeString("state", "frozen");
        xml.WriteEndElement(); xml.WriteEndElement(); xml.WriteEndElement();
        Start("cols");
        for (int i = 1; i <= headers.Length; i++)
        {
            Start("col"); string column = i.ToString(CultureInfo.InvariantCulture); xml.WriteAttributeString("min", column); xml.WriteAttributeString("max", column);
            xml.WriteAttributeString("width", headers[i - 1].Contains("パス") ? "52" : "22"); xml.WriteAttributeString("customWidth", "1"); xml.WriteEndElement();
        }
        xml.WriteEndElement();
        Start("sheetData"); Row(headers); foreach (var row in rows) Row(row); xml.WriteEndElement();
        Start("autoFilter"); xml.WriteAttributeString("ref", $"A1:{(char)('A' + headers.Length - 1)}{number}"); xml.WriteEndElement();
        xml.WriteEndElement();
    }

    internal static bool Smoke(string root)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "inventory")).FullName;
        File.WriteAllText(Path.Combine(input, "=1+1.txt"), "sample");
        var output = Path.Combine(root, "inventory.xlsx");
        var stage = Path.Combine(root, "stage.tmp");
        var preview = new PreviewData();
        var result = Build(input, stage, false, false, new(null, null, null, Pattern("^txt$")), null, CancellationToken.None, preview);
        if (File.Exists(output) || preview.Rows.Count != 1 || !Equals(preview.Rows[0][1], "=1+1.txt") || preview.Errors.Count != 0) return false;
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { Publish(stage, output, false, cancelled.Token); return false; }
            catch (OperationCanceledException) { if (File.Exists(output)) return false; }
        }
        Publish(stage, output, false, CancellationToken.None);
        File.Delete(stage);
        var sheets = ReadPackage(output);
        using (var zip = ZipFile.OpenRead(output))
        {
            var xml = ReadXml(zip, "xl/worksheets/sheet1.xml");
            if (result != new Result(1, 0) || !sheets.Select(x => x.Name).SequenceEqual(new[] { "ファイル一覧", "探索エラー", "実行情報" }) ||
                !xml.Descendants(Main + "t").Any(e => e.Value == "=1+1.txt") || xml.Descendants(Main + "f").Any()) return false;
        }
        var sheetsOutput = Path.Combine(root, "sheets.xlsx");
        var sheetResult = Build(output, sheetsOutput, true, false, new(null, null, null, Pattern("^実行")), null, CancellationToken.None);
        using var report = ZipFile.OpenRead(sheetsOutput);
        var data = ReadXml(report, "xl/worksheets/sheet1.xml");
        return sheetResult == new Result(1, 0) && data.Descendants(Main + "t").Any(e => e.Value == "実行情報");
    }
}
