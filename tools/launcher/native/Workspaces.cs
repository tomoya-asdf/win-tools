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
    internal static IEnumerable<Tool> Catalog()
    {
        if (!VirtualDesktopControl.IsSupported) yield break;
        foreach (var workspace in Read())
            yield return new Tool(workspace.Name, "Workspace", workspace.Id.ToString(), string.Join(' ', workspace.Targets), workspace.Id.ToString());
    }
    static bool EnsureSupported(Launcher owner)
    {
        bool supported = VirtualDesktopControl.EnsureCompatible();
        owner.RefreshWorkspaceAvailability();
        if (supported) return true;
        MessageBox.Show(owner, VirtualDesktopControl.UnsupportedMessage, "作業ワークスペースの管理",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }
    internal static string Run(Launcher owner, string id)
    {
        if (!EnsureSupported(owner)) return "Cancelled";
        var workspace = Read().Find(item => item.Id == Guid.Parse(id)) ??
            throw new InvalidOperationException("ワークスペースが見つかりません。ツール一覧を更新してください。");
        return WorkspaceCard.Open(owner, workspace) ? "Launched" : "Cancelled";
    }
    static bool IsTarget(string target) => Path.IsPathFullyQualified(target) ||
        (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

    internal static void Manage(Launcher owner)
    {
        if (!EnsureSupported(owner)) return;
        var items = Read();
        using var dialog = new Form { Text = "作業ワークスペースの管理", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(950, 560), MinimumSize = new Size(600, 360), Font = owner.Font };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 6 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var list = new ListBox { Dock = DockStyle.Fill, DisplayMember = nameof(Workspace.Name), IntegralHeight = false };
        var name = new TextBox { Dock = DockStyle.Fill };
        var targets = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false };
        var status = NativeUi.Description("");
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

        list.SelectedIndexChanged += (_, _) => { if (!refreshing) Edit(list.SelectedItem as Workspace); };
        selectionActions.Controls.Add(ActionButton("新規", () => { list.ClearSelected(); Edit(null); name.Focus(); }));
        selectionActions.Controls.Add(ActionButton("削除", () =>
        {
            if (editing is not Guid id || MessageBox.Show(dialog, "このワークスペースを削除しますか？", dialog.Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (WorkspaceCard.IsOpen(id)) throw new InvalidOperationException("先にワークスペースを終了してください。");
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
        editActions.Controls.Add(ActionButton("保存", () =>
        {
            var title = name.Text.Trim();
            var paths = targets.Lines.Select(line => line.Trim()).Where(line => line.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
            if (title.Length == 0 || paths.Length == 0) throw new ArgumentException("名前と起動する項目を入力してください。");
            if (paths.FirstOrDefault(path => !IsTarget(path)) is { } invalid)
                throw new ArgumentException("絶対パスまたは HTTP(S) URL を指定してください。\n" + invalid);
            var id = editing ?? Guid.NewGuid();
            if (WorkspaceCard.IsOpen(id)) throw new InvalidOperationException("編集するには先にワークスペースを終了してください。");
            var current = Read();
            var layout = current.Find(item => item.Id == id)?.Layout?.Where(entry => paths.Contains(entry.Key, StringComparer.Ordinal))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            var updated = current.Where(item => item.Id != id).Append(new Workspace(id, title, paths, layout)).ToList();
            Save(updated, id);
            dialog.Close();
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
        Refresh(items.FirstOrDefault()?.Id);
        owner.Theme(dialog);
        dialog.ShowDialog(owner);
    }
}
