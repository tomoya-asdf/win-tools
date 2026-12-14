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
            Text = "キー名を文字で入力してください（例: Ctrl+Alt+W、Ctrl+Shift+Space、F5）。空欄は無効。グローバルは修飾キー2個以上、ランチャー内は Ctrl/Alt または Fキー。Enter・Esc・矢印などの基本操作は固定です。" }, 0, 0);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        layout.Controls.Add(scroll, 0, 1);
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Padding = new Padding(0, 4, 0, 4) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        scroll.Controls.Add(fields);
        var inputs = new Dictionary<Id, TextBox>();
        var labels = new Dictionary<Id, Label>();
        int row = 0;
        void Heading(string text)
        {
            var label = NativeUi.Heading(text); fields.Controls.Add(label, 0, row++); fields.SetColumnSpan(label, 3);
        }
        foreach (var binding in ShortcutSettings.Bindings)
        {
            if (binding.Id == Id.Launch) Heading("グローバル（常駐中）");
            if (binding.Id == Id.PaletteLocal) Heading("ランチャー内");
            var label = new Label { Text = binding.Label, AutoSize = true, Anchor = AnchorStyles.Left };
            var input = new TextBox { Text = owner.Shortcuts.Text(binding.Id), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            labels.Add(binding.Id, label); inputs.Add(binding.Id, input);
            fields.Controls.Add(label, 0, row); fields.Controls.Add(input, 1, row);
            fields.Controls.Add(Launcher.Button("解除", () => input.Clear()), 2, row++);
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
                var next = ShortcutSettings.Create(inputs.ToDictionary(x => x.Key, x => x.Value.Text));
                if (owner.ChangeShortcuts is not { } change) throw new InvalidOperationException("常駐ランチャーから設定してください。");
                change(next);
                dialog.Close();
            }
            catch (Exception e) { RegistrationStatus(); MessageBox.Show(dialog, e.Message, "ショートカットキー設定", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }));
        footer.Controls.Add(Launcher.Button("既定値に戻す", () =>
        {
            var defaults = ShortcutSettings.Defaults();
            foreach (var (id, input) in inputs) input.Text = defaults.Text(id);
        }));
        footer.Controls.Add(Launcher.Button("キャンセル", dialog.Close));
        owner.Theme(dialog);
        dialog.ShowDialog(owner);
    }
}
