using System.Text.Json;

namespace WinTools;

sealed record WorkspaceAppearance(string Corner = "TL", bool TopMost = true, int Width = 600, int Height = 460,
    string NameFont = "Yu Gothic UI", float NameSize = 17, int? NameColor = null, bool SaveLayoutOnExit = false, string Monitor = "Cursor", bool EnableWindows10WallpaperFallback = false, string? DefaultWallpaper = null,
    bool FullWidthBanner = false, bool ClickThroughBanner = true)
{
    static string Store => Path.Combine(Program.UserDir, "WorkspaceAppearance.json");
    internal static WorkspaceAppearance Read()
    {
        var a = File.Exists(Store) ? JsonSerializer.Deserialize<WorkspaceAppearance>(File.ReadAllText(Store)) ?? new() : new();
        return a with { Width = Math.Clamp(a.Width, 320, 1000), Height = Math.Clamp(a.Height, 240, 800), NameSize = Math.Clamp(a.NameSize, 10, 40) };
    }
    internal static void Edit(Form owner, Action apply)
    {
        var a = Read();
        using var d = new Form { Text = "ワークスペース操作画面の設定", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(640, 580), Font = owner.Font };
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        d.Controls.Add(p);
        var corner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        string[] values = ["TL", "TR", "BL", "BR"];
        corner.Items.AddRange(["左上", "右上", "左下", "右下"]); corner.SelectedIndex = Math.Max(0, Array.IndexOf(values,a.Corner));
        var display = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=240 };
        var screens = new List<(string Id,string Name)>{("Cursor","起動時のモニター"),("Primary","メインモニター")};
        screens.AddRange(Screen.AllScreens.Select(s=>(s.DeviceName,$"{s.DeviceName} ({s.Bounds.Width}×{s.Bounds.Height})")));
        if(!screens.Any(s=>s.Id==a.Monitor))screens.Add((a.Monitor,a.Monitor+" (未接続)"));
        display.Items.AddRange(screens.Select(s=>s.Name).ToArray());display.SelectedIndex=Math.Max(0,screens.FindIndex(s=>s.Id==a.Monitor));
        var autoSave = new CheckBox { Text = "終了・再起動前に承認済みウィンドウの配置を自動保存", Checked = a.SaveLayoutOnExit, AutoSize = true };
        var wallpaperFallback = new CheckBox { Text = "Windows 10でデスクトップ切替時に壁紙を切り替える（遅延・ちらつきの可能性あり）", Checked = a.EnableWindows10WallpaperFallback, AutoSize = true };
        var defaultWallpaper = new TextBox { Width = 300, Text = a.DefaultWallpaper ?? "" };
        var browseWallpaper = Launcher.Button("画像を選択…", () =>
        {
            using var picker = new OpenFileDialog { Filter = "画像|*.png;*.jpg;*.jpeg;*.bmp" };
            if (picker.ShowDialog(d) == DialogResult.OK) defaultWallpaper.Text = picker.FileName;
        });
        var top = new CheckBox { Text = "常に最前面", Checked = a.TopMost, AutoSize = true };
        var fullWidth = new CheckBox { Text = "縮小時にモニターの幅いっぱいに帯表示", Checked = a.FullWidthBanner, AutoSize = true };
        var clickThrough = new CheckBox { Text = "縮小時はクリック透過（Ctrl を押しながら詳細を開く）", Checked = a.ClickThroughBanner, AutoSize = true };
        var width = new NumericUpDown { Minimum = 320, Maximum = 1000, Value = a.Width };
        var height = new NumericUpDown { Minimum = 240, Maximum = 800, Value = a.Height };
        double originalOpacity = owner.Opacity;
        bool savedOpacity = false;
        var opacity = new NumericUpDown { Minimum = 50, Maximum = 100, Increment = 5, Value = new Palette().Int("WorkspaceOpacityPercent", 96, 50, 100), Width = 120 };
        opacity.ValueChanged += (_, _) => owner.Opacity = (double)opacity.Value / 100;
        Font selected = new(a.NameFont,a.NameSize,FontStyle.Bold);
        int? color = a.NameColor;
        void Row(string name, Control field)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = name, AutoSize = true, MinimumSize = new Size(180, 0), TextAlign = ContentAlignment.MiddleLeft }); row.Controls.Add(field); p.Controls.Add(row);
        }
        Row("表示モニター",display); Row("表示位置",corner); p.Controls.Add(top); p.Controls.Add(fullWidth); p.Controls.Add(clickThrough); p.Controls.Add(autoSave); p.Controls.Add(wallpaperFallback); Row("既定の壁紙", defaultWallpaper); p.Controls.Add(browseWallpaper); Row("幅 (px)",width); Row("高さ (px)",height); Row("不透明度 (%) 100=不透明", opacity);
        var font = Launcher.Button($"{selected.Name} / {selected.Size:g} pt");
        font.Click += (_,_) => { using var picker = new FontDialog { Font = selected, MinSize = 10, MaxSize = 40, FontMustExist = true };
            if (picker.ShowDialog(d) == DialogResult.OK) { var old = selected; selected = (Font)picker.Font.Clone(); old.Dispose(); font.Text = $"{selected.Name} / {selected.Size:g} pt"; } };
        Row("名前のフォント・サイズ",font);
        var paint = Launcher.Button(color.HasValue ? Color.FromArgb(color.Value).Name : "テーマ既定");
        paint.Click += (_,_) => { using var picker = new ColorDialog { Color = color.HasValue ? Color.FromArgb(color.Value) : NativeUi.Accent(new Palette().Dark) };
            if (picker.ShowDialog(d) == DialogResult.OK) { color = picker.Color.ToArgb(); paint.Text = picker.Color.Name; } };
        Row("名前の色",paint);
        p.Controls.Add(Launcher.Button("色を既定に戻す", () => { color = null; paint.Text = "テーマ既定"; }));
        p.Controls.Add(Launcher.Button("保存", () =>
        {
            try { Palette.SaveWorkspaceOpacity((int)opacity.Value); NativeSettings.Atomic(Store,JsonSerializer.Serialize(new WorkspaceAppearance(values[corner.SelectedIndex],top.Checked,(int)width.Value,(int)height.Value,selected.Name,selected.Size,color,autoSave.Checked,screens[display.SelectedIndex].Id,wallpaperFallback.Checked,string.IsNullOrWhiteSpace(defaultWallpaper.Text) ? null : Path.GetFullPath(defaultWallpaper.Text),fullWidth.Checked,clickThrough.Checked))); savedOpacity = true; apply(); d.Close(); }
            catch (Exception e) { MessageBox.Show(d,e.Message,d.Text); }
        }));
        NativeUi.Apply(d,new Palette().Dark); NativeUi.FitToScreen(d,owner);
        bool wasTop = owner.TopMost; owner.TopMost = false;
        try { d.ShowDialog(owner); } finally { if (!owner.IsDisposed) { owner.TopMost = wasTop; if (!savedOpacity) owner.Opacity = originalOpacity; } selected.Dispose(); }
    }
}
