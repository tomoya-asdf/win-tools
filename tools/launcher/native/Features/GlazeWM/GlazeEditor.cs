namespace WinTools;

static class GlazeEditor
{
    static Form? help;
    internal static void CloseHelp() => help?.Close();

    static (Form Dialog, ListView List, FlowLayoutPanel Actions) Window(Launcher owner, string title, string hint)
    {
        var dialog = new Form
        {
            Text = "Win Tools | GlazeWM — " + title, Font = owner.Font, Icon = Program.AppIcon.Value,
            ClientSize = new Size(880, 610), MinimumSize = new Size(560, 380), KeyPreview = true,
            StartPosition = FormStartPosition.CenterScreen, Padding = new Padding(12)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var list = new ListView { Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, View = View.Details, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        layout.Controls.Add(new Label { Text = hint, AutoSize = true, Margin = new Padding(3, 4, 3, 10) }, 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        dialog.Controls.Add(layout);
        dialog.KeyDown += (_, e) => { if (e.KeyData == Keys.Escape) { e.SuppressKeyPress = true; dialog.Close(); } };
        return (dialog, list, actions);
    }
    static void Columns(ListView list)
    {
        list.Columns.Add("グループ", 120);
        list.Columns.Add("ショートカット", 250);
        list.Columns.Add("操作", 460);
        list.Resize += (_, _) => list.Columns[2].Width = Math.Max(300, list.ClientSize.Width - 375);
    }
    internal static void ToggleHelp(Launcher owner, GlazeProfile.Binding[] bindings, string style)
    {
        if (help is { IsDisposed: false }) { CloseHelp(); return; }
        var (dialog, list, actions) = Window(owner, "ショートカット一覧", $"現在の配置　{style}　　　Alt+?（Alt+Shift+/）または Esc で閉じる");
        help = dialog;
        dialog.FormClosed += (_, _) => help = null;
        Columns(list);
        var search = new TextBox { PlaceholderText = "キー・操作・コマンドで検索", Width = 360 };
        var rows = new List<ListViewItem>();
        void Add(string group, string keys, string label, string command = "")
        {
            if (keys != "") rows.Add(new ListViewItem(new[] { group, keys, label }) { ToolTipText = command });
        }
        foreach (var (key, label) in GlazeShortcuts.Extras)
            Add("補助操作", key == GlazeShortcuts.Help ? "Alt+?  (Alt+Shift+/)" : ShortcutSettings.Format(key), label);
        Add("マウス", "Alt+左 / 右ドラッグ", "移動 / サイズ変更");
        Add("マウス", "Alt+中クリック", "窓を閉じる");
        foreach (var item in ShortcutSettings.Bindings.Where(b => b.Global))
            Add("Win Tools", owner.Shortcuts.Text(item.Id), item.Label);
        foreach (var row in bindings)
            Add(row.Mode == "" ? "GlazeWM" : row.Mode, string.Join(", ", row.Keys.Select(GlazeShortcuts.Display)),
                GlazeShortcuts.Describe(row), string.Join(", ", row.Commands));
        void Filter()
        {
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(rows.Where(r => r.SubItems.Cast<ListViewItem.ListViewSubItem>()
                .Any(s => s.Text.Contains(search.Text, StringComparison.OrdinalIgnoreCase)) ||
                r.ToolTipText.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray());
            list.EndUpdate();
        }
        search.TextChanged += (_, _) => Filter();
        actions.Controls.Add(search);
        actions.Controls.Add(Launcher.Button("閉じる", dialog.Close));
        Filter();
        owner.Theme(dialog);
        dialog.TopMost = true;
        dialog.Show();
        dialog.Activate();
        search.Focus();
    }

    internal static void Edit(Launcher owner, Form parent, bool rules)
    {
        var source = GlazeIntegration.ReadProfile();
        var editor = new GlazeProfile.Editor(source);
        var (dialog, list, actions) = Window(owner, rules ? "除外ルール" : "ショートカットキー設定",
            (rules ? "ignore の条件を行ごとに編集します。複数の条件がある行はまとめて削除されます。" :
            "行を選び「キー登録」または直接入力。複数キーはカンマ区切り、空欄で解除。通常キーの単独登録は文字入力にも影響します。") +
            "\n保存後は「適用・起動」で反映します。元の YAML は .bak に退避し、保存時にコメントと書式が変わります。");
        using (dialog)
        {
            void Guard(Action action)
            {
                try { action(); }
                catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
            Action validate = () => { };
            if (rules)
            {
                list.Columns.Add("除外条件（同じ行の条件はすべて一致）", 820);
                void Refresh()
                {
                    list.Items.Clear();
                    foreach (var label in editor.IgnoreLabels) list.Items.Add(new ListViewItem(label) { ToolTipText = label });
                    list.AutoResizeColumn(0, ColumnHeaderAutoResizeStyle.ColumnContent);
                    list.Columns[0].Width = Math.Max(list.Columns[0].Width, 600);
                }
                ComboBox Choice(params string[] choices)
                {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 148 };
                    combo.Items.AddRange(choices);
                    combo.SelectedIndex = 0;
                    actions.Controls.Add(combo);
                    return combo;
                }
                var field = Choice("プロセス名", "タイトル", "クラス名");
                var match = Choice("完全一致", "部分一致", "正規表現");
                var value = new TextBox { Width = 240, PlaceholderText = "例　notepad" };
                actions.Controls.Add(value);
                actions.Controls.Add(Launcher.Button("追加", () => Guard(() =>
                {
                    string text = value.Text.Trim();
                    if (field.SelectedIndex == 0 && match.SelectedIndex == 0 && text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        text = text[..^4];
                    editor.AddIgnore(new[] { "window_process", "window_title", "window_class" }[field.SelectedIndex],
                        new[] { "equals", "includes", "regex" }[match.SelectedIndex], text);
                    Refresh();
                    value.Clear();
                    list.Items[^1].EnsureVisible();
                })));
                actions.Controls.Add(Launcher.Button("選択行を削除", () =>
                {
                    if (list.SelectedIndices.Count == 0) return;
                    editor.RemoveIgnore(list.SelectedIndices[0]);
                    Refresh();
                }));
                Refresh();
            }
            else
            {
                Columns(list);
                var rows = editor.Bindings;
                foreach (var row in rows)
                    list.Items.Add(new ListViewItem(new[] { row.Mode == "" ? "通常" : row.Mode,
                        string.Join(", ", row.Keys), string.Join(" → ", row.Commands) }) { ToolTipText = GlazeShortcuts.Describe(row) });
                var input = new TextBox { Width = 295, PlaceholderText = "例　alt+h, win+left" };
                int selected = -1;
                list.SelectedIndexChanged += (_, _) =>
                {
                    selected = list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0];
                    input.Enabled = selected >= 0;
                    input.Text = selected < 0 ? "" : list.Items[selected].SubItems[1].Text;
                };
                input.TextChanged += (_, _) => { if (selected >= 0) list.Items[selected].SubItems[1].Text = input.Text; };
                void Capture()
                {
                    if (selected < 0) return;
                    ShortcutEditor.Capture(owner, dialog, new(ShortcutSettings.Id.Launch, "", "", true), input);
                }
                list.DoubleClick += (_, _) => Capture();
                actions.Controls.Add(input);
                actions.Controls.Add(Launcher.Button("キー登録", Capture));
                actions.Controls.Add(Launcher.Button("解除", input.Clear));
                dialog.Shown += (_, _) => { if (list.Items.Count > 0) list.Items[0].Selected = true; };
                validate = () =>
                {
                    var reserved = ShortcutSettings.Bindings.Where(b => b.Global).Select(b => owner.Shortcuts[b.Id])
                        .Concat(owner.Shortcuts.TargetKeys.Values).Concat(GlazeShortcuts.Extras.Keys).ToHashSet();
                    var used = new HashSet<(string, Keys)>();
                    var edits = new Dictionary<int, string[]>();
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var row = rows[i];
                        string text = list.Items[i].SubItems[1].Text;
                        bool changed = text != string.Join(", ", row.Keys);
                        var keys = changed ? text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : row.Keys;
                        for (int k = 0; k < keys.Length; k++)
                        {
                            var key = changed ? GlazeShortcuts.Parse(keys[k]) : GlazeShortcuts.TryParse(keys[k]);
                            if (key == Keys.None) continue;
                            if (!used.Add((row.Mode, key)) || changed && reserved.Contains(key))
                                throw new ArgumentException($"{keys[k]} は別の操作で使用中です。");
                            if (changed) keys[k] = GlazeShortcuts.Format(key);
                        }
                        if (changed) edits.Add(i, keys);
                    }
                    foreach (var (index, keys) in edits) editor.SetKeys(index, keys);
                };
            }
            actions.SetFlowBreak(actions.Controls[^1], true);
            actions.Controls.Add(Launcher.Button("YAML に保存", () => Guard(() =>
            {
                validate();
                GlazeIntegration.SaveProfile(source, editor.Save());
                dialog.Close();
            })));
            actions.Controls.Add(Launcher.Button("キャンセル", dialog.Close));
            owner.Theme(dialog);
            dialog.ShowDialog(parent);
        }
    }
}
