namespace WinTools;

static class ThemeEditor
{
    internal static ThemeSelection? Edit(Form? owner, ThemeSelection initial, bool systemDark)
    {
        using var dialog = new Form
        {
            Text = "テーマの選択・編集", StartPosition = FormStartPosition.CenterParent,
            Font = owner?.Font ?? SystemFonts.MessageBoxFont!, AutoScaleMode = AutoScaleMode.Font
        };
        int line = dialog.Font.Height;
        dialog.ClientSize = new Size(Math.Max(510, line * 26), Math.Max(610, line * 24 + 190));
        dialog.MinimumSize = new Size(Math.Max(410,line*20), Math.Max(380,line*12));
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
        var done = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 3, 10, 8) };
        dialog.Controls.Add(panel);
        dialog.Controls.Add(done);
        panel.SuspendLayout();
        NativeUi.ResponsiveFields(panel);
        var selection = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Math.Max(330,line*18),
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = dialog.Font.Height + 10, AccessibleName = "テーマ" };
        var name = new TextBox { Width = 270 };
        var custom = initial.Custom.ToList();
        var ids = new List<string>();
        var samples = new List<ThemeColors>();
        selection.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= samples.Count) return;
            e.DrawBackground();
            var sample = samples[e.Index];
            int side = Math.Max(8,e.Bounds.Height - 10), right = e.Bounds.Right - 6;
            using var pen = new Pen(Color.FromArgb(90,e.ForeColor));
            foreach (int argb in new[] { sample.Accent, sample.Primary, sample.Surface, sample.Background })
            {
                right -= side + 3;
                var square = new Rectangle(right,e.Bounds.Y + (e.Bounds.Height - side)/2,side,side);
                using var brush = new SolidBrush(Color.FromArgb(argb));
                e.Graphics.FillRectangle(brush,square);
                e.Graphics.DrawRectangle(pen,square);
            }
            var label = new Rectangle(e.Bounds.Left+5,e.Bounds.Top,Math.Max(0,right-e.Bounds.Left-12),e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, selection.Items[e.Index]?.ToString(), selection.Font,label,e.ForeColor,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
        var working = initial.Resolve(systemDark);
        var swatches = new List<Button>();
        var codes = new List<TextBox>();
        var automatic = new CheckBox { AutoSize = true, Text = "Windows がライトのときは「ライト」に切り替える" };
        var contrast = NativeUi.Description("");
        bool previewing = false;
        var captions = new[] { "背景", "入力欄・一覧", "文字", "境界線", "アクセント", "主要ボタン" };
        int captionWidth = Math.Max(120,captions.Max(s=>TextRenderer.MeasureText(s,dialog.Font).Width)+20);
        int codeWidth = Math.Max(105,TextRenderer.MeasureText("#FFFFFF",dialog.Font).Width+24);
        panel.Controls.Add(NativeUi.Heading("テーマ"));
        panel.Controls.Add(selection);
        panel.Controls.Add(automatic);
        panel.Controls.Add(NativeUi.Description("色を選ぶか #RRGGBB を入力し、名前を付けて登録できます。"));
        for (int i = 0; i < captions.Length; i++)
        {
            int index = i;
            var row = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Margin = new Padding(0, 2, 0, 2) };
            row.ColumnStyles.Add(new(SizeType.Absolute, captionWidth));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            row.Controls.Add(new Label { Text = captions[i], AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            var swatch = NativeUi.Button("色を選択");
            var code = new TextBox { Width = codeWidth, Anchor = AnchorStyles.Left, AccessibleName = captions[i] + "のカラーコード" };
            codes.Add(code);
            swatch.Click += (_, _) =>
            {
                using var picker = new ColorDialog { Color = Values()[index], FullOpen = true };
                if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                code.Text = Hex(picker.Color);
            };
            swatches.Add(swatch); row.Controls.Add(swatch, 1, 0); row.Controls.Add(code, 2, 0); panel.Controls.Add(row);
        }
        panel.Controls.Add(contrast);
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
            result = new(automatic.Enabled && automatic.Checked ? "System:" + id : id, custom.ToArray());
            dialog.DialogResult = DialogResult.OK;
        });
        var cancel = NativeUi.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel);
        done.Controls.Add(cancel); done.Controls.Add(apply);
        dialog.CancelButton = cancel;
        dialog.AcceptButton = apply;
        Color[] Values() => new[] { working.Background, working.Surface, working.Text, working.Border, working.Accent, working.Primary }.Select(Color.FromArgb).ToArray();
        static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        void UpdateColors()
        {
            var colors = new int[codes.Count];
            for (int i = 0; i < codes.Count; i++)
            {
                if (!ThemeColors.TryRgb(codes[i].Text, out var value))
                {
                    contrast.Text = captions[i] + "の色を6桁の16進数で入力してください。";
                    apply.Enabled = register.Enabled = false;
                    return;
                }
                colors[i] = value.ToArgb();
            }
            working = new(colors[0],colors[1],colors[2],colors[3],colors[4],colors[5]);
            Preview(false);
        }
        void Preview(bool resetCodes)
        {
            apply.Enabled = register.Enabled = true;
            automatic.Enabled = working.Dark && ids[selection.SelectedIndex] != "System";
            contrast.Text = $"文字の最小コントラスト比  {working.TextContrast:F1} : 1" +
                (working.TextContrast < 4.5 ? "　文字と背景の明暗差を広げてください。" : "");
            NativeUi.Apply(dialog, working);
            var colors = Values();
            previewing = true;
            try
            {
                for (int i = 0; i < swatches.Count; i++)
                {
                    swatches[i].BackColor = colors[i];
                    swatches[i].ForeColor = ThemeColors.Foreground(colors[i]);
                    if (resetCodes) codes[i].Text = Hex(colors[i]);
                }
            }
            finally { previewing = false; }
        }
        void Refresh(string selected)
        {
            selection.BeginUpdate();
            try
            {
                ids.Clear(); samples.Clear(); selection.Items.Clear();
                ids.Add("System"); samples.Add(ThemeSelection.Default.Resolve(systemDark)); selection.Items.Add("システムに従う");
                foreach (var entry in ThemeSelection.Presets.Concat(custom))
                {
                    ids.Add(entry.Id);
                    samples.Add(entry.Colors);
                    selection.Items.Add(entry.Id.StartsWith("Custom:",StringComparison.Ordinal) ? "カスタム: "+entry.Name : entry.Name);
                }
                selection.SelectedIndex = Math.Max(0, ids.IndexOf(selected));
            }
            finally { selection.EndUpdate(); }
        }
        selection.SelectedIndexChanged += (_, _) =>
        {
            if (selection.SelectedIndex < 0) return;
            string id = ids[selection.SelectedIndex];
            working = samples[selection.SelectedIndex];
            var entry = custom.FirstOrDefault(t => t.Id == id);
            name.Text = entry?.Name ?? "";
            delete.Enabled = entry != null;
            Preview(true);
            if (!automatic.Enabled) automatic.Checked = false;
        };
        foreach (var code in codes) code.TextChanged += (_, _) => { if (!previewing) UpdateColors(); };
        Refresh(initial.BaseId);
        automatic.Checked = initial.AutoDark;
        panel.ResumeLayout(true);
        NativeUi.FitToScreen(dialog, owner);
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }
}
