namespace WinTools;

static class ThemeEditor
{
    internal static ThemeSelection? Edit(Form? owner, ThemeSelection initial, bool systemDark)
    {
        using var dialog = new Form
        {
            Text = "テーマの選択・編集", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(540, 560), MinimumSize = new Size(420, 400),
            Font = owner?.Font ?? SystemFonts.MessageBoxFont!, AutoScaleMode = AutoScaleMode.Font
        };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
        dialog.Controls.Add(panel);
        NativeUi.ResponsiveFields(panel);
        var selection = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
        var name = new TextBox { Width = 270 };
        var custom = initial.Custom.ToList();
        var ids = new List<string>();
        var working = initial.Resolve(systemDark);
        var swatches = new List<Button>();
        var captions = new[] { "背景", "入力欄・一覧", "文字", "境界線", "アクセント", "主要ボタン" };
        panel.Controls.Add(NativeUi.Heading("テーマ"));
        panel.Controls.Add(selection);
        panel.Controls.Add(NativeUi.Description("配色を変更して名前を付けると、テーマとして登録できます。"));
        for (int i = 0; i < captions.Length; i++)
        {
            int index = i;
            var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 2, 0, 2) };
            row.ColumnStyles.Add(new(SizeType.Absolute, Math.Max(170,TextRenderer.MeasureText(captions[i],dialog.Font).Width+20)));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            row.Controls.Add(new Label { Text = captions[i], AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            var swatch = NativeUi.Button("色を選択");
            swatch.Click += (_, _) =>
            {
                using var picker = new ColorDialog { Color = Values()[index], FullOpen = true };
                if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                var colors = Values();
                colors[index] = picker.Color;
                working = new(colors[0].ToArgb(), colors[1].ToArgb(), colors[2].ToArgb(), colors[3].ToArgb(), colors[4].ToArgb(), colors[5].ToArgb());
                Preview();
            };
            swatches.Add(swatch); row.Controls.Add(swatch, 1, 0); panel.Controls.Add(row);
        }
        panel.Controls.Add(NativeUi.Description("登録名")); panel.Controls.Add(name);
        var actions = NativeUi.ActionRow(panel);
        var register = NativeUi.Button("テーマを登録・更新", () =>
        {
            string title = name.Text.Trim();
            if (title.Length == 0) { MessageBox.Show(dialog, "テーマ名を入力してください。"); return; }
            var existing = custom.FirstOrDefault(item => item.Name.Equals(title, StringComparison.OrdinalIgnoreCase));
            var entry = new ThemeEntry(existing?.Id ?? "Custom:" + Guid.NewGuid().ToString("N"), title, working);
            if (existing != null) custom[custom.IndexOf(existing)] = entry; else custom.Add(entry);
            Refresh(entry.Id);
        });
        actions.Controls.Add(register);
        var delete = NativeUi.Button("登録テーマを削除", () =>
        {
            if (selection.SelectedIndex < 0) return;
            custom.RemoveAll(t => t.Id == ids[selection.SelectedIndex]);
            Refresh("System");
        });
        actions.Controls.Add(delete);
        var done = NativeUi.ActionRow(panel);
        ThemeSelection? result = null;
        var apply = NativeUi.Button("適用", () =>
        {
            if (selection.SelectedIndex < 0) return;
            string id = ids[selection.SelectedIndex];
            if (working != new ThemeSelection(id, custom.ToArray()).Resolve(systemDark))
            {
                MessageBox.Show(dialog, "変更した配色を「テーマを登録・更新」で登録してください。");
                return;
            }
            result = new(id, custom.ToArray());
            dialog.DialogResult = DialogResult.OK;
        });
        done.Controls.Add(apply); done.Controls.Add(NativeUi.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel));
        dialog.AcceptButton = apply;
        Color[] Values() => new[] { working.Background, working.Surface, working.Text, working.Border, working.Accent, working.Primary }.Select(Color.FromArgb).ToArray();
        void Preview()
        {
            NativeUi.Apply(dialog, working);
            var colors = Values();
            for (int i = 0; i < swatches.Count; i++)
            {
                swatches[i].BackColor = colors[i];
                swatches[i].ForeColor = ThemeColors.Foreground(colors[i]);
                swatches[i].Text = $"#{colors[i].R:X2}{colors[i].G:X2}{colors[i].B:X2}";
            }
        }
        void Refresh(string selected)
        {
            ids.Clear(); selection.Items.Clear();
            ids.Add("System"); selection.Items.Add("システムに従う");
            foreach (var entry in ThemeSelection.Presets) { ids.Add(entry.Id); selection.Items.Add(entry.Name); }
            foreach (var entry in custom) { ids.Add(entry.Id); selection.Items.Add("カスタム: "+entry.Name); }
            selection.SelectedIndex = Math.Max(0, ids.IndexOf(selected));
        }
        selection.SelectedIndexChanged += (_, _) =>
        {
            if (selection.SelectedIndex < 0) return;
            string id = ids[selection.SelectedIndex];
            working = new ThemeSelection(id, custom.ToArray()).Resolve(systemDark);
            var entry = custom.FirstOrDefault(t => t.Id == id);
            name.Text = entry?.Name ?? "";
            delete.Enabled = entry != null;
            Preview();
        };
        Refresh(initial.Selected);
        NativeUi.FitToScreen(dialog, owner);
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }
}
