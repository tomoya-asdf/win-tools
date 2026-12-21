using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinTools;

// A transient, cursor-anchored tree, independent of the command palette.
sealed class AppLauncher : Form
{
    readonly Launcher owner;
    readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, ShowLines = false, FullRowSelect = true };
    int revision;
    bool executing;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);

    internal AppLauncher(Launcher owner)
    {
        this.owner = owner;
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
    }

    internal async Task Reveal()
    {
        if (executing || IsDisposed || !owner.CanOpenPalette) return;
        int version = ++revision;
        if (Visible) Hide(); // Always reopen at the current cursor rather than toggling.
        tree.Nodes.Clear();
        tree.Nodes.Add("読み込み中…");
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
        var entries = await LaunchEntries.Read(owner);
        if (IsDisposed || !Visible || version != revision) return;
        tree.BeginUpdate();
        try
        {
            tree.Nodes.Clear();
            foreach (bool apps in new[] { false, true })
            {
                var root = tree.Nodes.Add(apps ? "Windows アプリ" : "Win Tools");
                foreach (var category in entries.Where(e => e.WindowsApp == apps).GroupBy(e => e.Category)
                    .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    var group = root.Nodes.Add(category.Key);
                    foreach (var entry in category.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                        group.Nodes.Add(new TreeNode(entry.Name) { Tag = entry });
                }
                if (root.Nodes.Count == 0) root.Nodes.Add("項目なし");
                root.Expand();
            }
            tree.SelectedNode = tree.Nodes[0];
        }
        finally { tree.EndUpdate(); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        if (keyData == Keys.Enter && tree.SelectedNode is { } node)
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
