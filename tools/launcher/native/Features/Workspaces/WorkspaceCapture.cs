namespace WinTools;

static class WorkspaceCapture
{
    internal static bool Show(Launcher owner)
    {
        if(!WorkspaceApplication.IsHost){WorkspaceApplication.Launch("capture");return true;}
        Guid desktop = WorkspaceDesktop.Current();
        var windows = WorkspaceDesktop.Windows(desktop);
        var folders = WorkspaceDesktop.ExplorerFolders();
        using var dialog = new Form { Text = "現在デスクトップをワークスペースに登録", Font = owner.Font,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(920, 610), MinimumSize = new Size(520, 380) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent,100));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        var name = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "ワークスペース名", Text = "作業ワークスペース " + DateTime.Now.ToString("MM-dd HH:mm") };
        var description = NativeUi.Description("登録するウィンドウを選択し、起動用パス・cmd: コマンドを編集してください。起動先が取得できない行も手入力できます。");
        grid.Controls.Add(name,0,0); grid.Controls.Add(description,0,1);
        var table = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, EditMode = DataGridViewEditMode.EditOnEnter };
        table.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "登録", FillWeight = 13, MinimumWidth = 48 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "ウィンドウ", ReadOnly = true, FillWeight = 38 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "起動用パス・コマンド", FillWeight = 74 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "モニター", ReadOnly = true, FillWeight = 22 });
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "アイコン", ReadOnly = true, FillWeight = 20 });
        var rowIcons = new Dictionary<DataGridViewRow,string>();
        foreach (var window in windows)
        {
            string? executable = WorkspaceDesktop.Executable(window);
            string? target = folders.GetValueOrDefault(window.Handle) ?? executable;
            if (folders.GetValueOrDefault(window.Handle) == null && string.Equals(Path.GetFileName(executable), "explorer.exe", StringComparison.OrdinalIgnoreCase)) target = null;
            WorkspaceStore.Placement? placement = null;
            try { placement = WorkspaceDesktop.Capture(window,desktop) with { TitleHint = window.Title, ExecutableHint = executable }; }
            catch (InvalidOperationException) { }
            int index = table.Rows.Add(!string.IsNullOrEmpty(target), window.Title, target ?? "", placement?.Monitor ?? "未取得", "既定");
            table.Rows[index].Tag = placement;
        }
        grid.Controls.Add(table,0,2);
        string? icon = null, background = null;
        int? color = null;
        var appearance = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var iconButton = Launcher.Button("ワークスペースのアイコン…", () => { if (ToolIcons.Pick(dialog,icon,"workspace",owner.DarkTheme,out var chosen)) icon = chosen; });
        appearance.Controls.Add(iconButton);
        appearance.Controls.Add(Launcher.Button("項目のアイコン…", () =>
        {
            if (table.CurrentRow is not { } row) return;
            table.EndEdit();
            string target = Convert.ToString(row.Cells[2].Value) ?? "";
            if (!ToolIcons.Pick(dialog,rowIcons.GetValueOrDefault(row),ToolIcons.TargetDefault(target),owner.DarkTheme,out var chosen)) return;
            if (chosen == null) rowIcons.Remove(row); else rowIcons[row] = chosen;
            row.Cells[4].Value = chosen == null ? "既定" : "設定済み";
        }));
        var themeLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = "テーマ：既定" };
        appearance.Controls.Add(Launcher.Button("テーマ色…", () =>
        {
            using var picker = new ColorDialog { Color = color is int argb ? Color.FromArgb(argb) : Color.FromArgb(32,48,72) };
            if (picker.ShowDialog(dialog) == DialogResult.OK) { color = picker.Color.ToArgb(); background = null; themeLabel.Text = "テーマ：" + picker.Color.Name; }
        }));
        appearance.Controls.Add(Launcher.Button("背景画像…", () =>
        {
            using var picker = new OpenFileDialog { Filter = "画像|*.png;*.jpg;*.jpeg;*.bmp" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) { background = picker.FileName; color = null; themeLabel.Text = "背景：" + Path.GetFileName(background); }
        }));
        appearance.Controls.Add(Launcher.Button("既定に戻す", () => { background = null; color = null; themeLabel.Text = "テーマ：既定"; }));
        appearance.Controls.Add(themeLabel);
        grid.Controls.Add(appearance,0,3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = Launcher.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel);
        var save = Launcher.Button("登録", () =>
        {
            try
            {
                table.EndEdit();
                string title = name.Text.Trim();
                if (title.Length == 0) throw new ArgumentException("ワークスペース名を入力してください。");
                var targets = new List<string>();
                var layout = new Dictionary<string,WorkspaceStore.Placement>(StringComparer.Ordinal);
                var icons = new Dictionary<string,string>(StringComparer.Ordinal);
                foreach (DataGridViewRow row in table.Rows)
                {
                    if (row.Cells[0].Value is not true) continue;
                    string value = (Convert.ToString(row.Cells[2].Value) ?? "").Trim();
                    if (!WorkspaceTargets.IsValid(value)) throw new ArgumentException($"{row.Cells[1].Value} の起動先を確認してください。");
                    string target = value;
                    for (int i = 2; targets.Contains(target,StringComparer.Ordinal); i++) target = $"instance:{i}|{value}";
                    targets.Add(target);
                    if (row.Tag is WorkspaceStore.Placement placement) layout[target] = placement;
                    if (rowIcons.TryGetValue(row,out var itemIcon)) icons[target] = itemIcon;
                }
                var paths = WorkspaceTargets.Parse(targets);
                var items = WorkspaceStore.Read();
                items.Add(new WorkspaceStore.Workspace(Guid.NewGuid(),title,paths,layout,TargetIcons:icons,ThemeColor:color,ThemeImage:background,IconId:icon));
                WorkspaceStore.SaveAll(items);
                owner.ReloadCatalog();
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception e) { MessageBox.Show(dialog,e.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        });
        actions.Controls.AddRange([cancel,save]); dialog.CancelButton = cancel;
        grid.Controls.Add(actions,0,4); dialog.Controls.Add(grid); owner.Theme(dialog);
        table.BackgroundColor = NativeUi.Surface(owner.DarkTheme);
        table.DefaultCellStyle.BackColor = NativeUi.Surface(owner.DarkTheme);
        table.DefaultCellStyle.ForeColor = NativeUi.Text(owner.DarkTheme);
        table.EnableHeadersVisualStyles = false;
        table.ColumnHeadersDefaultCellStyle.BackColor = NativeUi.Background(owner.DarkTheme);
        table.ColumnHeadersDefaultCellStyle.ForeColor = NativeUi.Text(owner.DarkTheme);
        NativeUi.FitToScreen(dialog,owner);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}
