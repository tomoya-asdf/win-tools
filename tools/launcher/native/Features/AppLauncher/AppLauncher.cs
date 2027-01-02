namespace WinTools;

sealed class AppLauncher : LauncherWindow
{
    readonly Launcher owner;
    readonly LaunchEntries catalog;
    readonly ListBox categories = Column(), apps = Column();
    readonly ToolIcons.Renderer renderer = new();
    Dictionary<string, LaunchEntry[]> groups = [];
    bool executing, ready, expanded;

    static ListBox Column() => new()
    {
        IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed
    };

    internal AppLauncher(Launcher owner, LaunchEntries catalog) : base(owner)
    {
        this.owner = owner;
        this.catalog = catalog;
        Text = "Win Tools | アプリランチャー";
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(10);
        apps.Dock = DockStyle.Fill;
        apps.Visible = false;
        categories.Dock = DockStyle.Left;
        Controls.AddRange([apps, categories]);
        foreach (var column in new[] { categories, apps })
        {
            column.DrawItem += DrawRow;
            column.FontChanged += (_, _) => Metrics();
            column.DpiChangedAfterParent += (_, _) => Metrics();
            column.MouseClick += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || column.IndexFromPoint(e.Location) < 0) return;
                if (column == categories) OpenCategory();
                else _ = Execute();
            };
        }
        categories.SelectedIndexChanged += (_, _) => { if (expanded) Populate(); };
        ClientSizeChanged += (_, _) => FitColumns();
        catalog.LocalChanged += RefreshMenu;
        Disposed += (_, _) => { catalog.LocalChanged -= RefreshMenu; renderer.Dispose(); };
        owner.StylePopup(this);
        Metrics();
    }

    void DrawRow(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ListBox column || e.Index < 0 || e.Index >= column.Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected ? NativeUi.Primary(owner.DarkTheme) : column.BackColor;
        Color ink = selected ? ThemeColors.Foreground(background) : column.ForeColor;
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.Bounds);
        var bounds = e.Bounds;
        int pad = LogicalToDeviceUnits(6), side = bounds.Height - pad;
        var icon = new Rectangle(bounds.Left + pad, bounds.Top + pad / 2, side, side);
        string text;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        if (column.Items[e.Index] is LaunchEntry entry)
        {
            text = entry.Name;
            renderer.DrawEntry(e.Graphics, icon, entry, ink);
        }
        else
        {
            text = (string)column.Items[e.Index];
            renderer.Draw(e.Graphics, icon, null, "folder", ink);
            bounds.Width -= pad;
            TextRenderer.DrawText(e.Graphics, "›", Font, bounds, ink, flags | TextFormatFlags.Right);
            bounds.Width -= side;
        }
        var label = Rectangle.FromLTRB(icon.Right + pad, bounds.Top, bounds.Right - pad, bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, text, Font, label, ink, flags | TextFormatFlags.EndEllipsis);
    }

    void Metrics()
    {
        categories.ItemHeight = apps.ItemHeight = Math.Max(LogicalToDeviceUnits(26), Font.Height + LogicalToDeviceUnits(6));
        FitColumns();
    }
    void FitColumns()
    {
        int available = Math.Max(1, ClientSize.Width - Padding.Horizontal);
        categories.Width = expanded ? Math.Min(LogicalToDeviceUnits(220), available * 2 / 5) : available;
    }
    Size MenuSize()
    {
        int rows = Math.Max(categories.Items.Count, expanded ? apps.Items.Count : 0);
        int height = (int)Math.Ceiling(categories.ItemHeight * 96d / DeviceDpi);
        return new(expanded ? 556 : 240, Math.Clamp(rows, 1, 18) * height + 22);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(nint window, System.Text.StringBuilder title, int count);

    // A click on the bar can transfer focus before the WebSocket toggle arrives.
    protected override bool KeepOpenFor(nint foreground)
    {
        var title = new System.Text.StringBuilder(96);
        return GetWindowText(foreground, title, title.Capacity) > 0 &&
            title.ToString() == $"Zebar - {ZebarSession.Pack} / bar";
    }

    internal void Reveal()
    {
        if (executing || IsDisposed || !owner.CanOpenPalette) return;
        Warm();
        Collapse();
        Present(categories, MenuSize());
    }
    void RefreshMenu()
    {
        ready = false;
        apps.Items.Clear();
        if (Visible) { Collapse(); Warm(); ResizeMenu(); }
    }
    internal void Warm()
    {
        if (ready || IsDisposed) return;
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        groups = catalog.Local.GroupBy(e => e.Category, comparer).OrderBy(g => g.Key, comparer)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Name, comparer).ToArray(), comparer);
        categories.BeginUpdate();
        try
        {
            categories.Items.Clear();
            categories.Items.AddRange(groups.Keys.ToArray());
            if (categories.Items.Count > 0) categories.SelectedIndex = 0;
        }
        finally { categories.EndUpdate(); }
        ready = true;
    }
    void Populate()
    {
        if (categories.SelectedItem is not string name) return;
        apps.BeginUpdate();
        try
        {
            apps.Items.Clear();
            apps.Items.AddRange(groups[name]);
            apps.SelectedIndex = 0;
        }
        finally { apps.EndUpdate(); }
    }
    internal void OpenCategory()
    {
        if (categories.SelectedItem == null) return;
        expanded = true;
        Populate();
        apps.Visible = true;
        ResizeMenu();
        apps.Focus();
    }
    internal void Collapse()
    {
        expanded = false;
        apps.Visible = false;
        if (Visible) { ResizeMenu(); categories.Focus(); }
    }
    void ResizeMenu()
    {
        Place(this, Screen.FromControl(this).WorkingArea, Location, MenuSize());
        FitColumns();
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (keyData == Keys.Left && expanded) { Collapse(); return true; }
        if (keyData is Keys.Enter or Keys.Right)
        {
            if (apps.Focused) _ = Execute();
            else OpenCategory();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    async Task Execute()
    {
        if (executing || !owner.CanOpenPalette || apps.SelectedItem is not LaunchEntry entry) return;
        executing = true;
        Hide();
        try { await entry.Run(); }
        catch (Exception e) { MessageBox.Show(e.Message, "Win Tools | アプリランチャー"); }
        finally { executing = false; }
    }
}
