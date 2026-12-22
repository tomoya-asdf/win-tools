using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinTools;

// Persist stable preset IDs or a content-addressed PNG, never the source path.
static class ToolIcons
{
    sealed record Preset(string Id, string Name, string Glyph);
    static readonly Preset[] Presets =
    [
        new("app", "アプリ", "\uE71D"), new("file", "ファイル", "\uE8A5"),
        new("folder", "フォルダ", "\uE8B7"), new("web", "Web", "\uE774"),
        new("terminal", "コマンド", "\uE756"), new("list", "一覧", "\uE8FD"),
        new("table", "表", "\uE80A"), new("compare", "比較", "\uE8AB"),
        new("log", "ログ", "\uE9D9"), new("copy", "コピー", "\uE8C8"),
        new("delete", "削除", "\uE74D"), new("watch", "監視", "\uE7F4"),
        new("image", "画像", "\uEB9F"), new("star", "お気に入り", "\uE734"),
        new("workspace", "ワークスペース", "\uE7C4"),
        new("mono-window", "白黒・ウィンドウ", "\uE737"),
        new("mono-search", "白黒・検索", "\uE721"),
        new("mono-grid", "白黒・グリッド", "\uE80A"),
        new("mono-code", "白黒・コード", "\uE943"),
        new("mono-cloud", "白黒・クラウド", "\uE753"),
        new("mono-shield", "白黒・セキュリティ", "\uE72E"),
        new("mono-settings", "白黒・設定", "\uE713"),
        new("mono-bolt", "白黒・クイック起動", "\uE945"),
        new("mono-archive", "Archive", "\uE7B8"), new("mono-bell", "Notifications", "\uEA8F"),
        new("mono-palette", "Theme", "\uE790"), new("mono-desktop", "Desktop", "\uE7F4")
    ];
    static readonly Dictionary<string, Preset> ById = Presets.ToDictionary(p => p.Id, StringComparer.Ordinal);
    static string DirectoryPath => Path.Combine(Program.UserDir, "Icons");
    static string OverridePath => Path.Combine(Program.UserDir, "ToolIcons.json");
    const int MaxImport = 4 * 1024 * 1024;
    const int MaxStored = 64 * 1024;

    internal static string Default(Tool tool) => CommandRegistry.FindGui(tool.Kind)?.Icon is { Length: >0 } icon
        ? icon : TargetDefault(tool.Path);
    internal static string TargetDefault(string target) => WorkspaceTargets.IsCommand(target) ? "terminal"
        : Uri.TryCreate(WorkspaceTargets.LaunchValue(target), UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? "web"
        : Path.GetExtension(WorkspaceTargets.LaunchValue(target)).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? "app" : "file";
    static string? ImportedPath(string? id)
    {
        if (id is not { Length: 68 } || !id.StartsWith("png:", StringComparison.Ordinal)) return null;
        var hash = id[4..];
        return hash.All(Uri.IsHexDigit) ? Path.Combine(DirectoryPath, hash + ".png") : null;
    }
    static Bitmap Decode(string path, int maxBytes, int maxSide, bool ico)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 || stream.Length > maxBytes) throw new InvalidDataException("画像ファイルのサイズが上限を超えています。");
        if (ico)
        {
            using var icon = new Icon(stream, new Size(64, 64));
            return icon.ToBitmap();
        }
        // Check the PNG header before handing data to GDI+ to bound decoded dimensions.
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8) ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) is 0 ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) is 0 ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) > (uint)maxSide ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) > (uint)maxSide)
            throw new InvalidDataException($"有効な PNG（各辺 {maxSide} px 以下）を選択してください。");
        stream.Position = 0;
        using var image = Image.FromStream(stream, false, true);
        var bitmap = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(image, Fit(image.Size, new Rectangle(0, 0, 64, 64)));
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }
    static Rectangle Fit(Size source, Rectangle box)
    {
        double scale = Math.Min((double)box.Width / source.Width, (double)box.Height / source.Height);
        int width = Math.Max(1, (int)Math.Round(source.Width * scale)), height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return new(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }
    static bool ImageError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException or NotSupportedException;
    static string Import(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".ico")) throw new InvalidDataException("PNG または ICO を選択してください。");
        using var image = Decode(path, MaxImport, 1024, ext == ".ico");
        return Store(image);
    }
    static string Store(Bitmap image)
    {
        using var png = new MemoryStream();
        // ICO images are also normalized to a 64 px canvas.
        using (var normalized = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(normalized))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(image, Fit(image.Size, new Rectangle(0, 0, 64, 64)));
            }
            normalized.Save(png, ImageFormat.Png);
        }
        var bytes = png.ToArray();
        string id = "png:" + Convert.ToHexString(SHA256.HashData(bytes));
        var destination = ImportedPath(id)!;
        Directory.CreateDirectory(DirectoryPath);
        if (!File.Exists(destination))
        {
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, bytes); File.Move(temp, destination, true); }
            finally { File.Delete(temp); }
        }
        return id;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellFileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr binding, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    internal static Bitmap? ShellBitmap(string target, bool shellApp = false)
    {
        try
        {
            var value = WorkspaceTargets.LaunchValue(target);
            if (WorkspaceTargets.IsCommand(target)) return null;
            ShellFileInfo info;
            uint size = (uint)Marshal.SizeOf<ShellFileInfo>();
            if (shellApp && !Path.IsPathFullyQualified(value))
            {
                string name = value.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("::{")
                    ? value : @"shell:AppsFolder\" + value;
                if (SHParseDisplayName(name, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
                try { SHGetFileInfoPidl(pidl, 0, out info, size, 0x100 | 0x8); }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            else
            {
                if (!Path.IsPathFullyQualified(value) || (!File.Exists(value) && !Directory.Exists(value))) return null;
                SHGetFileInfo(value, 0, out info, size, 0x100);
            }
            if (info.Icon == IntPtr.Zero) return null;
            try { using var icon = (Icon)Icon.FromHandle(info.Icon).Clone(); return icon.ToBitmap(); }
            finally { DestroyIcon(info.Icon); }
        }
        catch (Exception e) when (ImageError(e)) { return null; }
    }
    internal static string? Automatic(string target)
    {
        using var icon = ShellBitmap(target);
        try { return icon == null ? null : Store(icon); }
        catch (Exception e) when (ImageError(e)) { return null; }
    }
    internal static Bitmap? StoredBitmap(string? id)
    {
        if (ImportedPath(id) is not { } path) return null;
        try { return Decode(path, MaxStored, 64, false); }
        catch (Exception e) when (ImageError(e)) { return null; }
    }
    internal static string OverrideKey(Tool tool) => ExecutionHistoryPanel.LegacyKey(tool.Kind, tool.Path, tool.Name);
    static Dictionary<string, string> ReadOverrides() => File.Exists(OverridePath)
        ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(OverridePath)) ?? throw new InvalidDataException("アイコン設定が空です。")
        : new(StringComparer.Ordinal);
    internal static Dictionary<string, string> Overrides()
    {
        try { return ReadOverrides(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Trace.WriteLine(e.Message); return new(StringComparer.Ordinal); }
    }
    internal static void SaveOverride(Tool tool, string? id)
    {
        var data = ReadOverrides();
        if (id == null) data.Remove(OverrideKey(tool)); else data[OverrideKey(tool)] = id;
        NativeSettings.Atomic(OverridePath, JsonSerializer.Serialize(data));
    }

    internal sealed class Renderer : IDisposable
    {
        readonly Dictionary<string, Bitmap?> images = new(StringComparer.Ordinal);
        readonly Dictionary<int, Font> fonts = new();
        Bitmap? ImageFor(string id, string path)
        {
            if (images.TryGetValue(id, out var cached)) return cached;
            if (images.Count >= 256) Clear();
            Bitmap? bitmap = null;
            try { bitmap = Decode(path, MaxStored, 64, false); }
            catch (Exception e) when (ImageError(e)) { }
            return images[id] = bitmap;
        }
        internal void Draw(Graphics g, Rectangle box, string? id, string fallback, Color color)
        {
            if (box.Width <= 0 || box.Height <= 0) return;
            if (ImportedPath(id) is { } path && ImageFor(id!, path) is { } image)
            {
                var state = g.Save();
                try { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(image, Fit(image.Size, box)); }
                finally { g.Restore(state); }
                return;
            }
            var preset = ById.GetValueOrDefault(id ?? fallback) ?? ById[fallback];
            int size = Math.Min(box.Width, box.Height);
            if (!fonts.TryGetValue(size, out var font))
                fonts[size] = font = new Font("Segoe MDL2 Assets", size * .85f, FontStyle.Regular, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, preset.Glyph, font, box, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
        }
        internal void DrawEntry(Graphics g, Rectangle box, LaunchEntry entry, Color color)
        {
            if (entry.AppIcon != null) g.DrawImage(entry.AppIcon, Fit(entry.AppIcon.Size, box));
            else Draw(g, box, entry.IconId, entry.FallbackIcon, color);
        }
        internal void Clear() { foreach (var image in images.Values) image?.Dispose(); images.Clear(); }
        public void Dispose() { Clear(); foreach (var font in fonts.Values) font.Dispose(); fonts.Clear(); }
    }

    sealed record Choice(string? Id, string Name) { public override string ToString() => Name; }
    internal static bool Pick(Form owner, string? current, string fallback, bool dark, out string? selected)
    {
        selected = current;
        using var renderer = new Renderer();
        using var dialog = new Form { Text = "アイコンを設定", Font = owner.Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(490, 400), MinimizeBox = false, MaximizeBox = false };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        var choices = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "アイコン候補" };
        choices.Items.Add(new Choice(null, "既定のアイコン"));
        choices.Items.AddRange(Presets.Select(p => new Choice(p.Id, p.Name)).ToArray());
        if (current != null && !ById.ContainsKey(current)) choices.Items.Add(new Choice(current, "現在のカスタムアイコン"));
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                int number = 0;
                foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.png").Order(StringComparer.Ordinal).Take(256))
                {
                    var id = "png:" + Path.GetFileNameWithoutExtension(file);
                    if (id != current && ImportedPath(id) != null) choices.Items.Add(new Choice(id, $"追加画像 {++number}"));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e.Message); }
        int index = choices.Items.Cast<Choice>().ToList().FindIndex(c => c.Id == current);
        choices.SelectedIndex = Math.Max(0, index);
        void Metrics() => choices.ItemHeight = Math.Max(choices.Font.Height + 6, 24 * choices.DeviceDpi / 96);
        choices.HandleCreated += (_, _) => Metrics(); choices.DpiChangedAfterParent += (_, _) => Metrics();
        choices.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= choices.Items.Count || choices.Items[e.Index] is not Choice choice) return;
            e.DrawBackground();
            int side = Math.Max(1, e.Bounds.Height - 4);
            renderer.Draw(e.Graphics, new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 2, side, side), choice.Id, fallback, e.ForeColor);
            var text = new Rectangle(e.Bounds.X + side + 10, e.Bounds.Y, Math.Max(1, e.Bounds.Width - side - 10), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, choice.Name, choices.Font, text, e.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var import = Launcher.Button("画像を追加…", () =>
        {
            using var picker = new OpenFileDialog { Filter = "アイコン画像 (*.png;*.ico)|*.png;*.ico", RestoreDirectory = true };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            try
            {
                var id = Import(picker.FileName);
                var existing = choices.Items.Cast<Choice>().FirstOrDefault(c => c.Id == id);
                if (existing == null) { existing = new(id, Path.GetFileName(picker.FileName)); choices.Items.Add(existing); }
                renderer.Clear(); choices.SelectedItem = existing; choices.Invalidate();
            }
            catch (Exception e) when (ImageError(e)) { MessageBox.Show(dialog, "アイコンを追加できません。\n" + e.Message, dialog.Text); }
        });
        var ok = Launcher.Button("適用", () => dialog.DialogResult = DialogResult.OK);
        var cancel = Launcher.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel);
        actions.Controls.AddRange([import, ok, cancel]); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        grid.Controls.Add(NativeUi.Description("組み込み・追加済みのアイコン、または PNG / ICO（最大 4 MB）を選択できます。"), 0, 0);
        grid.Controls.Add(choices, 0, 1); grid.Controls.Add(actions, 0, 2); dialog.Controls.Add(grid);
        NativeUi.Apply(dialog, dark); NativeUi.FitToScreen(dialog, owner);
        if (dialog.ShowDialog(owner) != DialogResult.OK || choices.SelectedItem is not Choice choice) return false;
        selected = choice.Id; return true;
    }
}
