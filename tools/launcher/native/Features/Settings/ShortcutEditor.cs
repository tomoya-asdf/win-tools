using Id = WinTools.ShortcutSettings.Id;

namespace WinTools;

static class ShortcutEditor
{
    internal static void Show(Launcher owner)
    {
        using var dialog = new Form { Text = "ショートカットキー設定", Size = new Size(760, 690),
            MinimumSize = new Size(480, 350), StartPosition = FormStartPosition.CenterParent };
        dialog.SuspendLayout();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(layout);
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(650, 0),
            Text = "「キー登録」を押して実際のキーを入力、または文字で指定できます。空欄は無効。グローバルは修飾キーなしでも登録可能（通常入力を奪うので注意）。ランチャー内の基本操作は固定です。" }, 0, 0);
        // A single editor is shared by all rows, even for large tool catalogs.
        var table = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
            EditMode = DataGridViewEditMode.EditOnEnter, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
        };
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "対象", ReadOnly = true, FillWeight = 30 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "操作", ReadOnly = true, FillWeight = 70 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ショートカットキー", FillWeight = 55 });
        foreach (string caption in new[] { "キー登録", "解除" })
            table.Columns.Add(new DataGridViewButtonColumn { Text = caption, UseColumnTextForButtonValue = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = TextRenderer.MeasureText(caption, table.Font).Width + 24 });
        foreach (DataGridViewColumn column in table.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        table.RowTemplate.Height = table.Font.Height + 14;
        layout.Controls.Add(table, 0, 1);
        DataGridViewCell Add(string scope, ShortcutSettings.Binding binding, string text)
        {
            var row = table.Rows[table.Rows.Add(scope, binding.Label, text)];
            row.Tag = binding;
            return row.Cells[2];
        }
        table.CellContentClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 3) return;
            var row = table.Rows[e.RowIndex];
            table.EndEdit();
            if (e.ColumnIndex == 3) Capture(owner, dialog, (ShortcutSettings.Binding)row.Tag!, text => row.Cells[2].Value = text);
            else row.Cells[2].Value = "";
        };
        var inputs = ShortcutSettings.Bindings.ToDictionary(b => b.Id,
            b => Add(b.Global ? "グローバル" : "ランチャー内", b, owner.Shortcuts.Text(b.Id)));
        var targetInputs = new Dictionary<string, DataGridViewCell>(StringComparer.OrdinalIgnoreCase);
        var loading = Task.Run(() => Catalog.Read(null).Select(t => (Id: LaunchEntries.ToolId(t), Label: $"{t.Category} / {t.Name}"))
            .Concat(CommandRegistry.Gui.Where(g => g.Route is "refresh" or "custom-manage" or "workspace-manage")
                .Select(g => (Id: "manage:" + g.Route, Label: "管理 / " + g.Name)))
            .DistinctBy(t => t.Id, StringComparer.OrdinalIgnoreCase).OrderBy(t => t.Label).ToList());
        void AddTargets(List<(string Id, string Label)> choices)
        {
            foreach (var id in owner.Shortcuts.TargetKeys.Keys.Where(id => !choices.Any(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
                choices.Add((id, "登録先なし / " + id));
            foreach (var choice in choices)
            {
                var binding = new ShortcutSettings.Binding(Id.Launch, choice.Label, "", true);
                targetInputs.Add(choice.Id, Add("グローバル", binding,
                    ShortcutSettings.Format(owner.Shortcuts.TargetKeys.GetValueOrDefault(choice.Id))));
            }
        }
        void RegistrationStatus()
        {
            foreach (var binding in ShortcutSettings.Bindings.Where(b => b.Global))
                inputs[binding.Id].OwningRow!.Cells[1].Value = binding.Label + (owner.Shortcuts[binding.Id] != Keys.None && owner.IsGlobalShortcutRegistered?.Invoke(binding.Id) == false ? "（未登録・競合）" : "");
        }
        RegistrationStatus();
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        layout.Controls.Add(footer, 0, 2);
        footer.Controls.Add(Launcher.Button("保存", () =>
        {
            try
            {
                table.EndEdit();
                var next = ShortcutSettings.Create(inputs.ToDictionary(x => x.Key, x => x.Value.Value?.ToString() ?? ""),
                    targetInputs.ToDictionary(x => x.Key, x => x.Value.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase));
                if (owner.ChangeShortcuts is not { } change) throw new InvalidOperationException("常駐ランチャーから設定してください。");
                if (ShortcutSettings.Bindings.Any(b => b.Global && next[b.Id] != Keys.None && next[b.Id] != owner.Shortcuts[b.Id] &&
                    (next[b.Id] & ~Keys.KeyCode) == Keys.None) ||
                    next.TargetKeys.Any(pair => pair.Value != owner.Shortcuts.TargetKeys.GetValueOrDefault(pair.Key) &&
                        (pair.Value & ~Keys.KeyCode) == Keys.None))
                {
                    if (
                    MessageBox.Show(dialog, "修飾キーのないグローバルキーは通常の文字入力や操作を無効にします。保存しますか？", "確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                owner.Glaze?.ValidateGlobals(next);
                change(next);
                dialog.Close();
            }
            catch (Exception e) { RegistrationStatus(); MessageBox.Show(dialog, e.Message, "ショートカットキー設定", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }));
        footer.Controls.Add(Launcher.Button("既定値に戻す", () =>
        {
            table.EndEdit();
            var defaults = ShortcutSettings.Defaults();
            foreach (var (id, input) in inputs) input.Value = defaults.Text(id);
            foreach (var input in targetInputs.Values) input.Value = "";
        }));
        footer.Controls.Add(Launcher.Button("キャンセル", dialog.Close));
        footer.Controls[0].Enabled = footer.Controls[1].Enabled = false;
        dialog.Shown += async (_, _) =>
        {
            try
            {
                var choices = await loading;
                if (dialog.IsDisposed) return;
                AddTargets(choices);
                footer.Controls[0].Enabled = footer.Controls[1].Enabled = true;
            }
            catch (Exception e) { if (!dialog.IsDisposed) MessageBox.Show(dialog, e.Message, dialog.Text); }
        };
        owner.Theme(dialog);
        dialog.ResumeLayout(true);
        var hotkeys = owner.GlobalHotkeys;
        if (hotkeys != null) hotkeys.Paused = true;
        try { dialog.ShowDialog(owner); }
        finally { if (hotkeys != null) hotkeys.Paused = false; }
    }
    internal static void Capture(Launcher owner, Form parent, ShortcutSettings.Binding binding, TextBox input) =>
        Capture(owner, parent, binding, text => input.Text = text);

    static void Capture(Launcher owner, Form parent, ShortcutSettings.Binding binding, Action<string> assign)
    {
        if (owner.GlobalHotkeys is not { } hotkeys)
        { MessageBox.Show(parent, "常駐ランチャーでキー登録を実行してください。"); return; }
        using var prompt = new Form { Text = "キー登録", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ClientSize = new Size(430, 145), ShowInTaskbar = false };
        var caption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Text = "登録したいキーを押してください。\nEsc 単独またはキャンセルで中止します。" };
        var cancel = Launcher.Button("キャンセル", () => prompt.DialogResult = DialogResult.Cancel);
        cancel.Dock = DockStyle.Bottom;
        prompt.Controls.Add(caption); prompt.Controls.Add(cancel);
        prompt.Shown += (_, _) =>
        {
            try
            {
                hotkeys.BeginCapture(prompt.Handle, hotkeyReceiver);
            }
            catch (Exception e) { MessageBox.Show(prompt, e.Message); prompt.DialogResult = DialogResult.Cancel; }
        };
        void hotkeyReceiver(Keys key)
        {
            if (key == Keys.Escape) { prompt.DialogResult = DialogResult.Cancel; return; }
            try
            {
                string text = ShortcutSettings.Format(key);
                ShortcutSettings.Parse(text, binding.Global, binding.Id);
                assign(text);
                prompt.DialogResult = DialogResult.OK;
            }
            catch (ArgumentException e)
            {
                caption.Text = e.Message + "\n別のキーを入力してください。";
                hotkeys.BeginCapture(prompt.Handle, hotkeyReceiver);
            }
        }
        owner.Theme(prompt);
        try { prompt.ShowDialog(parent); }
        finally { hotkeys.EndCapture(); }
    }
}
