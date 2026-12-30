using Id = WinTools.ShortcutSettings.Id;

namespace WinTools;

static class ShortcutEditor
{
    internal static void Show(Launcher owner)
    {
        using var dialog = new Form { Text = "ショートカットキー設定", Size = new Size(760, 690),
            MinimumSize = new Size(480, 350), StartPosition = FormStartPosition.CenterParent };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(layout);
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(650, 0),
            Text = "「キー登録」を押して実際のキーを入力、または文字で指定できます。空欄は無効。グローバルは修飾キーなしでも登録可能（通常入力を奪うので注意）。ランチャー内の基本操作は固定です。" }, 0, 0);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        layout.Controls.Add(scroll, 0, 1);
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 4, Padding = new Padding(0, 4, 0, 4) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        scroll.Controls.Add(fields);
        var inputs = new Dictionary<Id, TextBox>();
        var labels = new Dictionary<Id, Label>();
        int row = 0;
        void Heading(string text)
        {
            var label = NativeUi.Heading(text); fields.Controls.Add(label, 0, row++); fields.SetColumnSpan(label, 4);
        }
        foreach (var binding in ShortcutSettings.Bindings)
        {
            if (binding.Id == Id.Launch) Heading("グローバル（常駐中）");
            if (binding.Id == Id.PaletteLocal) Heading("ランチャー内");
            var label = new Label { Text = binding.Label, AutoSize = true, Anchor = AnchorStyles.Left };
            var input = new TextBox { Text = owner.Shortcuts.Text(binding.Id), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            labels.Add(binding.Id, label); inputs.Add(binding.Id, input);
            fields.Controls.Add(label, 0, row); fields.Controls.Add(input, 1, row);
            fields.Controls.Add(Launcher.Button("キー登録", () => Capture(owner, dialog, binding, input)), 2, row);
            fields.Controls.Add(Launcher.Button("解除", () => input.Clear()), 3, row++);
        }
        Heading("ツール・ワークスペース（グローバル）");
        var targetInputs = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        var choices = Catalog.Read(null).Select(t => (Id: LaunchEntries.ToolId(t), Label: $"{t.Category} / {t.Name}"))
            .Concat(CommandRegistry.Gui.Where(g => g.Route is "refresh" or "custom-manage" or "workspace-manage")
                .Select(g => (Id: "manage:" + g.Route, Label: "管理 / " + g.Name)))
            .DistinctBy(t => t.Id, StringComparer.OrdinalIgnoreCase).OrderBy(t => t.Label).ToList();
        foreach (var id in owner.Shortcuts.TargetKeys.Keys.Where(id => !choices.Any(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
            choices.Add((id, "登録先なし / " + id));
        foreach (var choice in choices)
        {
            var binding = new ShortcutSettings.Binding(Id.Launch, choice.Label, "", true);
            var label = new Label { Text = choice.Label, AutoSize = true, MaximumSize = new Size(340, 0), Anchor = AnchorStyles.Left };
            var input = new TextBox { Text = ShortcutSettings.Format(owner.Shortcuts.TargetKeys.GetValueOrDefault(choice.Id)), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            targetInputs.Add(choice.Id, input);
            fields.Controls.Add(label, 0, row); fields.Controls.Add(input, 1, row);
            fields.Controls.Add(Launcher.Button("キー登録", () => Capture(owner, dialog, binding, input)), 2, row);
            fields.Controls.Add(Launcher.Button("解除", () => input.Clear()), 3, row++);
        }
        void RegistrationStatus()
        {
            foreach (var binding in ShortcutSettings.Bindings.Where(b => b.Global))
                labels[binding.Id].Text = binding.Label + (owner.Shortcuts[binding.Id] != Keys.None && owner.IsGlobalShortcutRegistered?.Invoke(binding.Id) == false ? "（未登録・競合）" : "");
        }
        RegistrationStatus();
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        layout.Controls.Add(footer, 0, 2);
        footer.Controls.Add(Launcher.Button("保存", () =>
        {
            try
            {
                var next = ShortcutSettings.Create(inputs.ToDictionary(x => x.Key, x => x.Value.Text),
                    targetInputs.ToDictionary(x => x.Key, x => x.Value.Text, StringComparer.OrdinalIgnoreCase));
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
            var defaults = ShortcutSettings.Defaults();
            foreach (var (id, input) in inputs) input.Text = defaults.Text(id);
            foreach (var input in targetInputs.Values) input.Clear();
        }));
        footer.Controls.Add(Launcher.Button("キャンセル", dialog.Close));
        owner.Theme(dialog);
        var hotkeys = owner.GlobalHotkeys;
        if (hotkeys != null) hotkeys.Paused = true;
        try { dialog.ShowDialog(owner); }
        finally { if (hotkeys != null) hotkeys.Paused = false; }
    }
    internal static void Capture(Launcher owner, Form parent, ShortcutSettings.Binding binding, TextBox input)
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
                input.Text = text;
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
