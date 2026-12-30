namespace WinTools;

sealed class AppLauncher : LauncherWindow
{
    readonly Launcher owner;
    readonly LaunchEntries catalog;
    readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, ShowLines = false, FullRowSelect = true };
    readonly ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit };
    readonly ToolIcons.Renderer renderer = new();
    bool executing, ready;

    internal AppLauncher(Launcher owner, LaunchEntries catalog) : base(owner)
    {
        this.owner = owner;
        this.catalog = catalog;
        Text = "Win Tools | アプリランチャー";
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(420, 480);
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        panel.Controls.Add(tree); Controls.Add(panel);
        owner.StylePopup(this);
        tree.ForeColorChanged += (_, _) => RefreshTree();
        images.ImageSize = new Size(20 * DeviceDpi / 96, 20 * DeviceDpi / 96);
        tree.ImageList = images;
        _ = images.Handle;
        DpiChanged += (_, _) =>
        {
            images.ImageSize = new Size(20 * DeviceDpi / 96, 20 * DeviceDpi / 96);
            RefreshTree();
        };
        catalog.LocalChanged += RefreshTree;
        Disposed += (_, _) => { catalog.LocalChanged -= RefreshTree; images.Dispose(); renderer.Dispose(); };
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Node is not { } node) return;
            var hit = tree.HitTest(e.Location);
            if (hit.Location is TreeViewHitTestLocations.PlusMinus or TreeViewHitTestLocations.Indent) return;
            tree.SelectedNode = node;
            if (node.Tag is LaunchEntry) _ = Execute(node);
            else if (node.IsExpanded) node.Collapse(); else node.Expand();
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Right && tree.SelectedNode is { Tag: LaunchEntry } node)
            {
                e.SuppressKeyPress = true;
                _ = Execute(node);
            }
        };
    }

    internal void Reveal()
    {
        if (executing || IsDisposed || !owner.CanOpenPalette) return;
        Warm();
        Present(tree, new Size(420, 480));
    }
    void RefreshTree()
    {
        if (!ready) return;
        ready = false;
        Warm();
    }
    internal void Warm()
    {
        if (IsDisposed || ready) return;
        ready = true;
        string? selected = (tree.SelectedNode?.Tag as LaunchEntry)?.Id;
        var expanded = tree.Nodes.Cast<TreeNode>().SelectMany(root => root.Nodes.Cast<TreeNode>())
            .Where(node => node.IsExpanded).Select(node => node.Text).ToHashSet();
        tree.BeginUpdate();
        try
        {
            tree.Nodes.Clear();
            images.Images.Clear();
            _ = images.Handle;
            int IconFor(LaunchEntry entry)
            {
                using var image = new Bitmap(images.ImageSize.Width, images.ImageSize.Height);
                using var graphics = Graphics.FromImage(image);
                renderer.DrawEntry(graphics, new Rectangle(Point.Empty, image.Size), entry, tree.ForeColor);
                images.Images.Add(image);
                return images.Images.Count - 1;
            }
            int groupIcon = IconFor(new LaunchEntry("", "", "", "", null, "folder", null, () => Task.CompletedTask));
            var root = new TreeNode("Win Tools", groupIcon, groupIcon);
            TreeNode? selectedNode = null;
            tree.Nodes.Add(root);
            foreach (var category in catalog.Local.GroupBy(e => e.Category).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var group = new TreeNode(category.Key, groupIcon, groupIcon);
                root.Nodes.Add(group);
                foreach (var entry in category.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    int index = IconFor(entry);
                    var node = new TreeNode(entry.Name, index, index) { Tag = entry };
                    group.Nodes.Add(node);
                    if (entry.Id == selected) selectedNode = node;
                }
                if (expanded.Contains(group.Text)) group.Expand();
            }
            root.Expand();
            tree.SelectedNode = selectedNode ?? root;
        }
        finally { tree.EndUpdate(); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (tree.SelectedNode is { } node &&
            (keyData == Keys.Enter || keyData == Keys.Right && node.Tag is LaunchEntry))
        {
            if (node.Tag is LaunchEntry) _ = Execute(node);
            else if (node.IsExpanded) node.Collapse(); else node.Expand();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    async Task Execute(TreeNode node)
    {
        if (executing || !owner.CanOpenPalette || node.Tag is not LaunchEntry entry) return;
        executing = true;
        Hide();
        try { await entry.Run(); }
        catch (Exception e) { MessageBox.Show(e.Message, "Win Tools | アプリランチャー"); }
        finally { executing = false; }
    }
}
