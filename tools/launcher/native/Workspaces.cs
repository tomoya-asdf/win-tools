using System.Text.Json;

namespace WinTools;

static class Workspaces
{
    static readonly string Store = Path.Combine(Program.UserDir, "Workspaces.json");
    static readonly string DesktopStore = Path.Combine(Program.UserDir,"WorkspaceDesktops.json");
    internal sealed record DesktopBinding(Guid Desktop, Guid Origin);
    internal static Dictionary<Guid,DesktopBinding> ReadDesktops() => File.Exists(DesktopStore)
        ? JsonSerializer.Deserialize<Dictionary<Guid,DesktopBinding>>(File.ReadAllText(DesktopStore),Program.Json) ?? [] : [];
    internal static void BindDesktop(Guid workspace, DesktopBinding? binding)
    {
        var map = ReadDesktops();
        if(binding==null) map.Remove(workspace); else map[workspace]=binding;
        NativeSettings.Atomic(DesktopStore,JsonSerializer.Serialize(map));
    }
    internal sealed record Workspace(Guid Id, string Name, string[] Targets, Dictionary<string, WorkspaceDesktop.Placement>? Layout = null);
    internal static List<Workspace> Read() => File.Exists(Store)
        ? JsonSerializer.Deserialize<List<Workspace>>(File.ReadAllText(Store), Program.Json) ?? []
        : [];
    internal static void SaveAll(List<Workspace> items) => NativeSettings.Atomic(Store, JsonSerializer.Serialize(items));
    // Update only captured targets; a missing or failed window must not erase an earlier placement.
    internal static Workspace MergeLayout(Workspace current, IReadOnlyDictionary<string, WorkspaceDesktop.Placement> captured)
    {
        var layout = current.Layout == null ? new Dictionary<string, WorkspaceDesktop.Placement>(StringComparer.Ordinal)
            : new Dictionary<string, WorkspaceDesktop.Placement>(current.Layout, StringComparer.Ordinal);
        foreach (var pair in captured)
            if (current.Targets.Contains(pair.Key, StringComparer.Ordinal)) layout[pair.Key] = pair.Value;
        return current with { Layout = layout };
    }
    internal static IEnumerable<Tool> Catalog() => Catalog(Read());
    internal static IEnumerable<Tool> Catalog(IEnumerable<Workspace> workspaces)
    {
        foreach (var workspace in workspaces)
            yield return new Tool(workspace.Name, "Workspace", workspace.Id.ToString(), string.Join(' ', workspace.Targets), workspace.Id.ToString());
    }
    internal static async Task<string> Run(Launcher owner, string id)
    {
        var workspace = Read().Find(item => item.Id == Guid.Parse(id)) ??
            throw new InvalidOperationException("ワークスペースが見つかりません。ツール一覧を更新してください。");
        bool supported = await VirtualDesktopControl.EnsureAsync();
        owner.RefreshWorkspaceAvailability();
        if (supported && VirtualDesktopControl.WritesAllowed)
            return await WorkspaceCard.Open(owner, workspace) ? "Launched" : "Cancelled";
        string reason = supported ? "専用デスクトップの変更操作は未許可です。管理画面で試験操作を許可できます。" : VirtualDesktopControl.UnsupportedMessage;
        // Never implicitly fall back after a mutation failure or bind the current desktop.
        if (MessageBox.Show(owner, reason + "\n\n専用デスクトップを作成せず、登録項目を通常起動しますか？\n配置復元・重複起動防止・監視・一括終了は行いません。必要なら Win+Tab で先に移動してください。",
            "作業ワークスペース（制限モード）", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return "Cancelled";
        var failures = new List<string>();
        int launched = 0;
        foreach (var target in workspace.Targets)
        {
            try { using var process = WorkspaceCard.Launch(target); launched++; }
            catch (Exception e) { failures.Add(target + ": " + e.Message); }
        }
        if (failures.Count > 0) MessageBox.Show(owner, $"起動要求: {launched}/{workspace.Targets.Length} 件\n" + string.Join("\n", failures), "制限モードの起動結果", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return launched > 0 ? "Launched" : "Failed";
    }
    static bool IsTarget(string target) => Path.IsPathFullyQualified(target) ||
        (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

    internal static async Task Manage(Launcher owner)
    {
        // Configuration remains accessible even if private desktop API is blocked.
        await VirtualDesktopControl.EnsureAsync();
        var items = Read();
        using var dialog = new Form { Text = "作業ワークスペースの管理", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(1080, 660), MinimumSize = new Size(650, 420), Font = owner.Font };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 6 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));

        var list = new ListBox { Dock = DockStyle.Fill, DisplayMember = nameof(Workspace.Name), IntegralHeight = false };
        var name = new TextBox { Dock = DockStyle.Fill };
        var targets = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false };
        var status = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 62 };
        var selectionActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var editActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        Guid? editing = null;
        bool refreshing = false;

        void Edit(Workspace? entry)
        {
            editing = entry?.Id;
            name.Text = entry?.Name ?? "";
            targets.Lines = entry?.Targets ?? [];
        }
        void Refresh(Guid? id)
        {
            refreshing = true;
            list.DataSource = items.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var selected = items.Find(item => item.Id == id);
            list.SelectedItem = selected;
            if (selected == null) list.ClearSelected();
            refreshing = false;
            Edit(selected);
        }
        void Save(List<Workspace> updated, Guid? id)
        {
            SaveAll(updated);
            items = updated;
            Refresh(id);
            owner.ReloadCatalog();
        }
        void Append(IEnumerable<string> paths) => targets.Lines = targets.Lines
            .Concat(paths).Select(line => line.Trim()).Where(line => line.Length != 0).ToArray();
        Button ActionButton(string label, Action action) => Launcher.Button(label, () =>
        {
            status.Text = "";
            try { action(); }
            catch (Exception e) { status.Text = e.Message; }
        });

        Button AsyncButton(string label, Func<Task> action) => Launcher.Button(label, async () =>
        {
            grid.Enabled = false;
            try { await action(); }
            catch (Exception e) { if (!dialog.IsDisposed) status.Text = e.Message; }
            finally { if (!dialog.IsDisposed) grid.Enabled = true; }
        });
        list.SelectedIndexChanged += (_, _) => { if (!refreshing) Edit(list.SelectedItem as Workspace); };
        selectionActions.Controls.Add(ActionButton("新規", () => { list.ClearSelected(); Edit(null); name.Focus(); }));
        selectionActions.Controls.Add(AsyncButton("削除", async () =>
        {
            if (editing is not Guid id || MessageBox.Show(dialog, "このワークスペースを削除しますか？", dialog.Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (await WorkspaceCard.IsOpen(id)) throw new InvalidOperationException("先にワークスペースを終了してください。");
            Save(Read().Where(item => item.Id != id).ToList(), null);
            status.Text = "削除しました。";
        }));
        editActions.Controls.Add(ActionButton("アプリ・ファイルを追加", () =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, Filter = "すべてのファイル|*.*" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append(picker.FileNames);
        }));
        editActions.Controls.Add(ActionButton("フォルダを追加", () =>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append([picker.SelectedPath]);
        }));
        editActions.Controls.Add(AsyncButton("保存", async () =>
        {
            var title = name.Text.Trim();
            var paths = targets.Lines.Select(line => line.Trim()).Where(line => line.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
            if (title.Length == 0 || paths.Length == 0) throw new ArgumentException("名前と起動する項目を入力してください。");
            if (paths.FirstOrDefault(path => !IsTarget(path)) is { } invalid)
                throw new ArgumentException("絶対パスまたは HTTP(S) URL を指定してください。\n" + invalid);
            var id = editing ?? Guid.NewGuid();
            if (await WorkspaceCard.IsOpen(id)) throw new InvalidOperationException("編集するには先にワークスペースを終了してください。");
            var current = Read();
            var layout = current.Find(item => item.Id == id)?.Layout?.Where(entry => paths.Contains(entry.Key, StringComparer.Ordinal))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            var updated = current.Where(item => item.Id != id).Append(new Workspace(id, title, paths, layout)).ToList();
            Save(updated, id);
            dialog.Close();
        }));

        selectionActions.Controls.Add(ActionButton("不明な関連付けを解除", () =>
        {
            if (editing is not Guid id || !ReadDesktops().TryGetValue(id, out var binding) || binding.Desktop != Guid.Empty) return;
            if (MessageBox.Show(dialog, "Win+Tab で前回の作成結果を確認しましたか？関連付けだけ解除し、デスクトップは削除しません。", dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) BindDesktop(id, null);
        }));
        selectionActions.Controls.Add(AsyncButton("デスクトップ管理", async () => { if (await DesktopManagement.Show(dialog)) dialog.Close(); }));
        selectionActions.Controls.Add(AsyncButton("互換性・診断", async () =>
        {
            await VirtualDesktopControl.EnsureAsync();
            using var diagnostic = new Form { Text = "仮想デスクトップ診断", ClientSize = new Size(680, 480), StartPosition = FormStartPosition.CenterParent, Font = dialog.Font };
            diagnostic.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Text = VirtualDesktopControl.Diagnostics.Replace("\n", Environment.NewLine) });
            NativeUi.FitToScreen(diagnostic, dialog); diagnostic.ShowDialog(dialog);
        }));
        grid.Controls.Add(NativeUi.Heading("ワークスペース"), 0, 0);
        grid.Controls.Add(list, 0, 1); grid.SetRowSpan(list, 3);
        grid.Controls.Add(selectionActions, 0, 4);
        grid.Controls.Add(NativeUi.Heading("名前"), 2, 0);
        grid.Controls.Add(name, 2, 1);
        grid.Controls.Add(NativeUi.Description("アプリ・ファイル・フォルダの絶対パス、または URL を 1 行に 1 件入力"), 2, 2);
        grid.Controls.Add(targets, 2, 3);
        grid.Controls.Add(editActions, 2, 4);
        grid.Controls.Add(status, 0, 5); grid.SetColumnSpan(status, 3);
        dialog.Controls.Add(grid);
        void FitActions()
        {
            int width = Math.Max(120, grid.ClientSize.Width - grid.Padding.Horizontal - 12);
            selectionActions.MaximumSize = new Size(Math.Max(100, (int)(width * .28) - 12), 0);
            editActions.MaximumSize = new Size(Math.Max(100, (int)(width * .72) - 12), 0);
        }
        grid.ClientSizeChanged += (_, _) => FitActions(); FitActions();
        Refresh(items.FirstOrDefault()?.Id);
        owner.Theme(dialog);
        NativeUi.FitToScreen(dialog, owner);
        bool top = owner.TopMost; owner.TopMost = false;
        try { dialog.ShowDialog(owner); } finally { if (!owner.IsDisposed) owner.TopMost = top; }
    }
}
