using System.Text.Json;

namespace WinTools;

sealed record WorkspaceDisplayStyle(string Font, float Size, int? Color, int? Background, int Opacity)
{
    internal WorkspaceDisplayStyle Normalize() => this with { Font = string.IsNullOrWhiteSpace(Font) ? "Yu Gothic UI" : Font, Size = Math.Clamp(Size,10,40), Opacity = Math.Clamp(Opacity,50,100) };
}

sealed record WorkspaceAppearance(string Corner = "TL", bool TopMost = true, int Width = 600, int Height = 460,
    string NameFont = "Yu Gothic UI", float NameSize = 17, int? NameColor = null, bool SaveLayoutOnExit = false, string Monitor = "Cursor", bool EnableWindows10WallpaperFallback = false, string? DefaultWallpaper = null,
    bool FullWidthBanner = false, bool ClickThroughBanner = true, int? NameBackground = null, WorkspaceDisplayStyle? CompactStyle = null)
{
    internal static WorkspaceAppearance Read()
    {
        var a = AppSettings.Read(Program.UserDir, AppSettings.Workspace) is string text ? JsonSerializer.Deserialize<WorkspaceAppearance>(text) ?? new() : new();
        return a with { Width = Math.Clamp(a.Width, 320, 1000), Height = Math.Clamp(a.Height, 240, 800), NameSize = Math.Clamp(a.NameSize, 10, 40) };
    }
    void Save(int opacity)
    {
        AppSettings.Update(Program.UserDir, document =>
        {
            AppSettings.Set(document, AppSettings.Workspace, JsonSerializer.Serialize(this));
            document[AppSettings.Workspace]!["WorkspaceOpacityPercent"] = Math.Clamp(opacity, 50, 100);
        });
    }
    internal WorkspaceDisplayStyle Style(bool compact, int defaultOpacity)
    {
        var detailed = new WorkspaceDisplayStyle(NameFont,NameSize,NameColor,NameBackground,defaultOpacity).Normalize();
        return compact ? (CompactStyle ?? detailed).Normalize() : detailed;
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
        void Row(string name, Control field)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = name, AutoSize = true, MinimumSize = new Size(180, 0), TextAlign = ContentAlignment.MiddleLeft }); row.Controls.Add(field); p.Controls.Add(row);
        }
        Row("表示モニター",display); Row("表示位置",corner); p.Controls.Add(top); p.Controls.Add(autoSave); p.Controls.Add(wallpaperFallback); Row("既定の壁紙", defaultWallpaper); p.Controls.Add(browseWallpaper); Row("幅 (px)",width); Row("高さ (px)",height);
        int defaultOpacity = new Palette().Int("WorkspaceOpacityPercent",96,50,100);
        Func<WorkspaceDisplayStyle> EditStyle(string title, WorkspaceDisplayStyle saved)
        {
            p.Controls.Add(NativeUi.Heading(title));
            var opacity = new NumericUpDown { Minimum=50, Maximum=100, Increment=5, Value=saved.Opacity, Width=120 };
            Row("不透明度 (%)",opacity);
            string family = saved.Font; float size = saved.Size;
            var font = Launcher.Button($"{family} / {size:g} pt");
            font.Click += (_,_) =>
            {
                using var current = new Font(family,size,FontStyle.Bold);
                using var picker = new FontDialog { Font=current, MinSize=10, MaxSize=40, FontMustExist=true };
                if (picker.ShowDialog(d)==DialogResult.OK) { family=picker.Font.Name; size=picker.Font.Size; font.Text=$"{family} / {size:g} pt"; }
            };
            Row("名前のフォント・サイズ",font);
            Func<int?> ColorField(string label,int? initial,Color fallback)
            {
                int? value=initial;
                var buttons=new FlowLayoutPanel { AutoSize=true, WrapContents=false };
                var paint=Launcher.Button(value.HasValue?Color.FromArgb(value.Value).Name:"テーマ既定");
                paint.Click+=(_,_)=>{using var picker=new ColorDialog{Color=value.HasValue?Color.FromArgb(value.Value):fallback};if(picker.ShowDialog(d)==DialogResult.OK){value=picker.Color.ToArgb();paint.Text=picker.Color.Name;}};
                buttons.Controls.Add(paint);buttons.Controls.Add(Launcher.Button("既定",()=>{value=null;paint.Text="テーマ既定";})); Row(label,buttons);
                return ()=>value;
            }
            var textColor=ColorField("名前の色",saved.Color,NativeUi.Accent(new Palette().Dark));
            var background=ColorField("名前の背景色",saved.Background,NativeUi.Background(new Palette().Dark));
            return ()=>new WorkspaceDisplayStyle(family,size,textColor(),background(),(int)opacity.Value);
        }
        var detail=EditStyle("詳細表示",a.Style(false,defaultOpacity));
        var compact=EditStyle("縮小表示",a.Style(true,defaultOpacity));
        p.Controls.Add(fullWidth); p.Controls.Add(clickThrough);
        p.Controls.Add(Launcher.Button("保存", () =>
        {
            try { var style=detail(); new WorkspaceAppearance(values[corner.SelectedIndex],top.Checked,(int)width.Value,(int)height.Value,style.Font,style.Size,style.Color,autoSave.Checked,screens[display.SelectedIndex].Id,wallpaperFallback.Checked,string.IsNullOrWhiteSpace(defaultWallpaper.Text) ? null : Path.GetFullPath(defaultWallpaper.Text),fullWidth.Checked,clickThrough.Checked,style.Background,compact()).Save(style.Opacity); apply(); d.Close(); }
            catch (Exception e) { MessageBox.Show(d,e.Message,d.Text); }
        }));
        NativeUi.Apply(d,new Palette().Dark); NativeUi.FitToScreen(d,owner);
        bool wasTop = owner.TopMost; owner.TopMost = false;
        try { d.ShowDialog(owner); } finally { if (!owner.IsDisposed) owner.TopMost = wasTop; }
    }
}
