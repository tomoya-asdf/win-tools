using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

// A transient, cursor-anchored tree, independent of the command palette.
sealed class AppLauncher : Form
{
    readonly Launcher owner;
    readonly LaunchEntries catalog;
    readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, ShowLines = false, FullRowSelect = true };
    readonly ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit };
    readonly ToolIcons.Renderer renderer = new();
    bool executing;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    internal AppLauncher(Launcher owner, LaunchEntries catalog)
    {
        this.owner = owner;
        this.catalog = catalog;
        Text = "Win Tools | アプリランチャー";
        Icon = Program.AppIcon.Value;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(420, 480);
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        panel.Controls.Add(tree); Controls.Add(panel);
        owner.StyleCommandPalette(this);
        tree.BackColor = BackColor; tree.ForeColor = ForeColor;
        images.ImageSize = new Size(20 * DeviceDpi / 96, 20 * DeviceDpi / 96);
        tree.ImageList = images;
        _ = images.Handle;
        DpiChanged += (_, _) =>
        {
            images.ImageSize = new Size(20 * DeviceDpi / 96, 20 * DeviceDpi / 96);
            Populate();
        };
        catalog.LocalChanged += Populate;
        Disposed += (_, _) => { catalog.LocalChanged -= Populate; images.Dispose(); renderer.Dispose(); };
        Populate();
        Deactivate += (_, _) => Hide();
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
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
        if (Visible) Hide(); // Always reopen at the current cursor rather than toggling.
        var cursor = Cursor.Position;
        var area = Screen.FromPoint(cursor).WorkingArea;
        ClientSize = new Size(Math.Min(area.Width, 420 * DeviceDpi / 96), Math.Min(area.Height, 480 * DeviceDpi / 96));
        NativeUi.FitToArea(this, area);
        Location = new Point(Math.Clamp(cursor.X, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(cursor.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        // Move before showing if the reusable handle belongs to a different desktop.
        try { if (!WorkspaceDesktop.IsCurrent(Handle)) WorkspaceDesktop.MoveOwnWindow(Handle, WorkspaceDesktop.Current()); }
        catch (Exception e) { Trace.WriteLine(e.Message); }
        Show(); Activate(); SetForegroundWindow(Handle); tree.Focus();
    }
    void Populate()
    {
        if (IsDisposed) return;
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
