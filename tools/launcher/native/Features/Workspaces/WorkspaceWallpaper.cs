using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace WinTools;

static class WorkspaceWallpaper
{
    const uint SpiSetDesktopWallpaper = 0x0014;
    const uint SpifUpdateIniFile = 0x01;
    const uint SpifSendChange = 0x02;
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint parameter, string value, uint flags);

    internal static string? Create(WorkspaceStore.Workspace workspace)
    {
        if (!string.IsNullOrWhiteSpace(workspace.ThemeImage) && File.Exists(workspace.ThemeImage)) return workspace.ThemeImage;
        if (workspace.ThemeColor is not int argb)
        {
            var fallback = WorkspaceAppearance.Read().DefaultWallpaper;
            return !string.IsNullOrWhiteSpace(fallback) && File.Exists(fallback) ? fallback : null;
        }
        var directory = Path.Combine(Program.UserDir, "WorkspaceWallpapers");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, workspace.Id.ToString("N") + ".png");
        using var bitmap = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var brush = new LinearGradientBrush(new Rectangle(0, 0, bitmap.Width, bitmap.Height), Color.FromArgb(argb), ControlPaint.Dark(Color.FromArgb(argb), .45f), 35f))
        using (var font = new Font("Yu Gothic UI", 48, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var textBrush = new SolidBrush(Color.FromArgb(210, Color.White)))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.FillRectangle(brush, 0, 0, bitmap.Width, bitmap.Height);
            graphics.DrawString(workspace.Name, font, textBrush, new RectangleF(90, 820, 1740, 150));
        }
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return path;
    }

    internal static bool Apply(WorkspaceStore.Workspace workspace)
    {
        var path = Create(workspace);
        if (path == null) return false;
        if (!SystemParametersInfo(SpiSetDesktopWallpaper, 0, path, SpifUpdateIniFile | SpifSendChange))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return true;
    }
}
