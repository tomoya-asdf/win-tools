using System.Drawing.Drawing2D;

namespace WinTools;

static class WorkspaceStatusDrawing
{
    internal static Color? MarkerColor(string key) => key switch
    {
        "running" => Color.FromArgb(32, 166, 80),
        "stopped" => Color.FromArgb(234, 179, 8),
        "unknown" => Color.Gray,
        _ => null
    };
    internal static void Draw(ListView list, DrawListViewSubItemEventArgs e)
    {
        // Do not use the native selected ImageList rendering (ILD_BLEND50).
        // Keep the selection background and marker independent for all redraw paths.
        // Draw events may not provide a subitem or column header. Skip incomplete cells.
        var item = e.Item;
        var subItem = e.SubItem;
        var header = e.Header;
        if (item is null || subItem is null || header is null) return;
        bool selected = item.Selected && (list.Focused || !list.HideSelection);
        var background = selected ? SystemColors.Highlight : subItem.BackColor;
        var foreground = selected ? SystemColors.HighlightText : subItem.ForeColor;
        var cell = e.Bounds;
        // The native first-subitem rectangle can span the full row in Details view.
        cell.Width = Math.Min(cell.Width, header.Width);
        if (cell.Width <= 0) return;
        using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, cell);
        var text = cell;
        int padding = Math.Max(3, (int)Math.Round(4 * list.DeviceDpi / 96.0));
        text.X += padding; text.Width -= 2 * padding;
        if (e.ColumnIndex == 0)
        {
            int slot = Math.Max(16, (int)Math.Round(18 * list.DeviceDpi / 96.0));
            if (MarkerColor(item.ImageKey) is { } color)
            {
                int diameter = Math.Max(6, Math.Min(cell.Height - 4, (int)Math.Round(10 * list.DeviceDpi / 96.0)));
                var state = e.Graphics.Save();
                try
                {
                    e.Graphics.SetClip(cell, CombineMode.Intersect);
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using var marker = new SolidBrush(color);
                    e.Graphics.FillEllipse(marker, text.X + (slot - diameter) / 2, cell.Y + (cell.Height - diameter) / 2, diameter, diameter);
                }
                finally { e.Graphics.Restore(state); }
            }
            text.X += slot; text.Width -= slot;
        }
        if (text.Width > 0)
        {
            var alignment = header.TextAlign switch { HorizontalAlignment.Right => TextFormatFlags.Right, HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter, _ => TextFormatFlags.Left };
            TextRenderer.DrawText(e.Graphics, subItem.Text, subItem.Font, text, foreground,
                alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }
        if (list.Focused && item.Focused && e.ColumnIndex == list.Columns.Count - 1)
        {
            var bounds = item.Bounds;
            bounds.Width = Math.Min(bounds.Width, list.ClientSize.Width - bounds.Left);
            if (bounds.Width > 2) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -1, -1), foreground, background);
        }
    }
}
