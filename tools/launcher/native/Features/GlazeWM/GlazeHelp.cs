namespace WinTools;

sealed class GlazeHelp : Form
{
    readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, MultiSelect = false, FullRowSelect = true,
        HideSelection = false, HeaderStyle = ColumnHeaderStyle.None, ShowItemToolTips = true
    };
    readonly TextBox search = new() { Dock = DockStyle.Fill, PlaceholderText = "/  キー・操作・コマンドを検索　　Enter で一覧へ" };
    readonly Label position = new() { AutoSize = true, Anchor = AnchorStyles.Right };
    readonly List<ListViewItem> rows = [];
    bool firstG;
    internal int Index => list.SelectedIndices.Count == 0 ? 0 : list.SelectedIndices[0];

    internal GlazeHelp(Launcher owner, GlazeProfile.Binding[] bindings, string style)
    {
        Text = "Win Tools | GlazeWM-Helper — ショートカット一覧";
        Font = owner.Font;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Padding = new Padding(16);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.Controls.Add(NativeUi.Heading("GlazeWM-Helper    /    " + style), 0, 0);
        panel.Controls.Add(position, 1, 0);
        void Row(Control control, int row)
        {
            panel.Controls.Add(control, 0, row);
            panel.SetColumnSpan(control, 2);
        }
        Row(search, 1);
        Row(list, 2);
        var hints = NativeUi.Description("j / k  行移動　 Ctrl+f / b  ページ送り　 Ctrl+d / u  半ページ　 gg / G  先頭・末尾　 /  検索　 Esc  閉じる");
        Row(hints, 3);
        Controls.Add(panel);
        NativeUi.Apply(this, owner.DarkTheme);
        list.Columns.Add("グループ");
        list.Columns.Add("キー");
        list.Columns.Add("操作");
        list.ClientSizeChanged += (_, _) =>
        {
            // Removing the native columns during disposal can change the scrollbar width.
            if (Disposing || list.Disposing || list.Columns.Count < 3) return;
            int width = Math.Max(1, list.ClientSize.Width - 4);
            list.Columns[0].Width = width / 5;
            list.Columns[1].Width = width * 3 / 10;
            list.Columns[2].Width = width / 2;
            hints.MaximumSize = new Size(width, 0);
        };

        void Add(string group, string keys, string label, string command = "")
        {
            if (keys == "") return;
            var row = new ListViewItem(new[] { group, keys, label })
            {
                UseItemStyleForSubItems = false, ToolTipText = keys + "    " + label + (command == "" ? "" : "\n" + command)
            };
            row.SubItems[1].ForeColor = NativeUi.Accent(owner.DarkTheme);
            rows.Add(row);
        }
        ForeColorChanged += (_, _) =>
        {
            foreach (var row in rows) row.SubItems[1].ForeColor = NativeUi.Accent(owner.DarkTheme);
        };
        foreach (var (key, label) in GlazeShortcuts.Extras)
            Add("補助操作", key == GlazeShortcuts.Help ? "Alt+?  (Alt+Shift+/)" : ShortcutSettings.Format(key), label);
        if (owner.Settings.Bool("AltLeftMove", true)) Add("Win Tools", "Alt+左ドラッグ", "窓を移動");
        if (owner.Settings.Bool("AltRightResize", true)) Add("Win Tools", "Alt+右ドラッグ", "サイズ変更");
        if (owner.Settings.Bool("AltMiddleClose", true)) Add("Win Tools", "Alt+中クリック", "窓を閉じる");
        foreach (var item in ShortcutSettings.Bindings.Where(b => b.Global))
            Add("Win Tools", owner.Shortcuts.Text(item.Id), item.Label +
                (item.Id == ShortcutSettings.Id.PaletteGlobal && bindings.Any(row =>
                    GlazeShortcuts.Shared(GlazeShortcuts.SharedPalette, row, owner.Shortcuts) &&
                    row.Keys.Any(key => GlazeShortcuts.TryParse(key) == GlazeShortcuts.SharedPalette))
                    ? "（管理対象外の窓）" : ""));
        foreach (var row in bindings)
            Add(GlazeShortcuts.Helper(row) ? "補助操作" : row.Mode == "" ? "GlazeWM 本体" : row.Mode, string.Join(", ", row.Keys.Select(GlazeShortcuts.Display)),
                GlazeShortcuts.Describe(row), string.Join(", ", row.Commands));
        list.SelectedIndexChanged += (_, _) => position.Text = $"{(list.SelectedIndices.Count == 0 ? 0 : Index + 1)} / {list.Items.Count}";
        search.TextChanged += (_, _) => Filter();
        Shown += (_, _) => { list.Focus(); SelectRow(0); };
        Filter();
    }

    internal void Open()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = new Size(1000, 660);
        LauncherWindow.Place(this, area, null, size);
        Show();
        LauncherWindow.Place(this, area, null, size);
        Activate();
        list.Focus();
    }

    void Filter()
    {
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange(rows.Where(r => r.Text.Contains(search.Text, StringComparison.OrdinalIgnoreCase) ||
            r.ToolTipText.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray());
        list.EndUpdate();
        if (list.Items.Count == 0) position.Text = "0 / 0";
        else SelectRow(0);
    }

    void SelectRow(int index)
    {
        if (list.Items.Count == 0) return;
        var item = list.Items[Math.Clamp(index, 0, list.Items.Count - 1)];
        item.Selected = item.Focused = true;
        item.EnsureVisible();
    }

    void ScrollRows(int distance)
    {
        if (list.Items.Count == 0) return;
        int next = Index + distance;
        int top = (list.TopItem?.Index ?? 0) + distance;
        list.TopItem = list.Items[Math.Clamp(top, 0, list.Items.Count - 1)];
        SelectRow(next);
    }

    internal bool Navigate(Keys key)
    {
        bool gg = firstG && key == Keys.G;
        firstG = key == Keys.G && !gg;
        int page = list.Items.Count == 0 ? 1 : Math.Max(1, list.ClientSize.Height / Math.Max(1, list.Items[0].Bounds.Height));
        int half = Math.Max(1, page / 2);
        switch (key)
        {
            case Keys.G: if (gg) SelectRow(0); break;
            case Keys.Shift | Keys.G: SelectRow(list.Items.Count - 1); break;
            case Keys.J: SelectRow(Index + 1); break;
            case Keys.K: SelectRow(Index - 1); break;
            case Keys.Control | Keys.D: ScrollRows(half); break;
            case Keys.Control | Keys.U: ScrollRows(-half); break;
            case Keys.Control | Keys.F: case Keys.PageDown: case Keys.Space: ScrollRows(page); break;
            case Keys.Control | Keys.B: case Keys.PageUp: ScrollRows(-page); break;
            case Keys.OemQuestion: search.Focus(); search.SelectAll(); break;
            case Keys.Q: Close(); break;
            default: return false;
        }
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Escape or GlazeShortcuts.Help) { Close(); return true; }
        if (search.Focused)
        {
            if (keyData == Keys.Enter) { list.Focus(); return true; }
        }
        else if (Navigate(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
