using System.Diagnostics;
using static WinTools.WorkspaceTargets;
namespace WinTools;

// Keep existing Targets strings and layout keys compatible. Only the explicit cmd: prefix invokes a shell.
static class WorkspaceTargetsView
{
    internal static void AddButtons(Form dialog, FlowLayoutPanel bar, TextBox targets, Func<string, Action, Button> button)
    {
        void Append(IEnumerable<string> paths)
        {
            targets.Lines = targets.Lines.Concat(paths).Select(line => line.Trim()).Where(line => line.Length != 0).ToArray();
            targets.SelectionStart = targets.TextLength;
            targets.ScrollToCaret();
        }
        bar.Controls.Add(button("アプリ・ファイルを追加", () =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, Filter = "すべてのファイル|*.*" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append(picker.FileNames);
        }));
        bar.Controls.Add(button("フォルダを追加", () =>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append([picker.SelectedPath]);
        }));
        bar.Controls.Add(button("コマンドを追加", () =>
        {
            using var prompt = new Form { Text = "コマンドを追加", Font = dialog.Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(640, 220), MinimizeBox = false, MaximizeBox = false };
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
            prompt.Controls.Add(panel); NativeUi.ResponsiveFields(panel);
            panel.Controls.Add(NativeUi.Description("cmd.exe で実行するコマンドを入力してください。例: start notepad.exe"));
            panel.Controls.Add(NativeUi.Description(CommandHint));
            var input = new TextBox { MaxLength = 8000, AccessibleName = "コマンド" };
            panel.Controls.Add(input);
            var actions = NativeUi.ActionRow(panel);
            var add = Launcher.Button("追加", () =>
            {
                var target = "cmd: " + input.Text.Trim();
                if (!IsValid(target)) { MessageBox.Show(prompt, "コマンドを 1 行で入力してください。", prompt.Text); return; }
                Append([target]); prompt.DialogResult = DialogResult.OK;
            });
            var cancel = Launcher.Button("キャンセル", () => prompt.DialogResult = DialogResult.Cancel);
            actions.Controls.AddRange([add, cancel]); prompt.AcceptButton = add; prompt.CancelButton = cancel;
            NativeUi.Apply(prompt, new Palette().Dark); NativeUi.FitToScreen(prompt, dialog); prompt.ShowDialog(dialog);
        }));
    }

    internal static bool EditIcons(Form owner, string[] lines, Dictionary<string, string>? current, bool dark,
        out Dictionary<string, string>? updated)
    {
        updated = current;
        var paths = Parse(lines);
        // Keep assignments for temporarily removed lines until the outer editor saves.
        var draft = current == null ? new Dictionary<string, string>(StringComparer.Ordinal) : new(current, StringComparer.Ordinal);
        using var renderer = new ToolIcons.Renderer();
        using var dialog = new Form { Text = "登録項目のアイコン", Font = owner.Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(780, 400), MinimizeBox = false };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowItemToolTips = true, OwnerDraw = true, AccessibleName = "登録項目" };
        list.Columns.Add("登録項目");
        void Fit() => list.Columns[0].Width = Math.Max(40, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        list.ClientSizeChanged += (_, _) => Fit();
        foreach (var target in paths) list.Items.Add(new ListViewItem(target) { Tag = target, ToolTipText = target });
        list.DrawItem += (_, e) => e.DrawDefault = false;
        list.DrawSubItem += (_, e) => WorkspaceStatusDrawing.Draw(list, e, (g, bounds, row, color) =>
        {
            if (row.Tag is string target) renderer.Draw(g, bounds, draft.GetValueOrDefault(target), ToolIcons.TargetDefault(target), color);
        });
        void Pick()
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not string target) return;
            if (!ToolIcons.Pick(dialog, draft.GetValueOrDefault(target), ToolIcons.TargetDefault(target), dark, out var id)) return;
            if (id == null) draft.Remove(target); else draft[target] = id;
            renderer.Clear(); list.Invalidate();
        }
        list.ItemActivate += (_, _) => Pick();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var choose = Launcher.Button("選択項目のアイコンを設定…", Pick);
        list.SelectedIndexChanged += (_, _) => choose.Enabled = list.SelectedItems.Count == 1;
        actions.Controls.Add(choose);
        actions.Controls.Add(Launcher.Button("適用", () => dialog.DialogResult = DialogResult.OK));
        var cancel = Launcher.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel);
        actions.Controls.Add(cancel); dialog.CancelButton = cancel;
        grid.Controls.Add(NativeUi.Description("項目ごとにアイコンを選択します。登録画面の「保存」で確定します。"), 0, 0);
        grid.Controls.Add(list, 0, 1); grid.Controls.Add(actions, 0, 2); dialog.Controls.Add(grid);
        NativeUi.Apply(dialog, dark); NativeUi.FitToScreen(dialog, owner); Fit();
        list.Items[0].Selected = true; choose.Enabled = true;
        if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
        updated = draft.Count == 0 ? null : draft; return true;
    }
}
