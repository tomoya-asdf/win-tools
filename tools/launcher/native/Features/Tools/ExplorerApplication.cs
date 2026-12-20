using System.Text.Json;

namespace WinTools;

sealed record ExplorerSession(string Mode = "none", Rectangle? Bounds = null, bool Maximized = false)
{
    static string PathName => Path.Combine(Program.UserDir, "SplitExplorerSession.json");
    internal static ExplorerSession Read()
    {
        try { return File.Exists(PathName) ? JsonSerializer.Deserialize<ExplorerSession>(File.ReadAllText(PathName)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal void Save() => AtomicFile.Write(PathName, JsonSerializer.Serialize(this));
}

static class ExplorerApplication
{
    static string ThemePath => Path.Combine(Program.UserDir, "SplitExplorerTheme.json");

    internal static int Run()
    {
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WinTools.SplitExplorer.Activate");
        using var gate = new Mutex(false, @"Local\WinTools.SplitExplorer");
        try
        {
            if (!gate.WaitOne(0)) { wake.Set(); return 0; }
        }
        catch (AbandonedMutexException) { }
        try { return RunWindow(wake); }
        finally { gate.ReleaseMutex(); }
    }

    static int RunWindow(EventWaitHandle wake)
    {
        var palette = new Palette();
        ThemeSelection? selection = null;
        try
        {
            if (File.Exists(ThemePath) && JsonSerializer.Deserialize<ThemeSelection>(File.ReadAllText(ThemePath)) is { Custom: not null } stored)
                selection = ThemeSelection.Read(stored.Selected, stored.SerializeCustom());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.WriteLine(e.Message); }
        NativeUi.ActiveTheme = (selection ?? palette.Theme).Resolve(Palette.SystemDark);
        using var font = new Font("Yu Gothic UI", palette.Int("FontSize", 10, 9, 18));
        using var form = new Form
        {
            Text = "分割エクスプローラ", Font = font, Icon = Program.AppIcon.Value, AutoScaleMode = AutoScaleMode.Font,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(1280, 820), MinimumSize = new Size(640, 440)
        };
        SplitExplorerPanel? panel = null;
        void ApplyTheme()
        {
            NativeUi.ActiveTheme = (selection ?? new Palette().Theme).Resolve(Palette.SystemDark);
            NativeUi.Apply(form, NativeUi.ActiveTheme);
            panel?.RefreshTheme();
        }
        void EditTheme()
        {
            if (ThemeEditor.Edit(form, selection ?? new Palette().Theme, Palette.SystemDark) is not { } next) return;
            try
            {
                AtomicFile.Write(ThemePath, JsonSerializer.Serialize(next)); selection = next; ApplyTheme();
            }
            catch (Exception e) { MessageBox.Show(form, e.Message, form.Text); }
        }
        void FollowTheme()
        {
            try { File.Delete(ThemePath); selection = null; ApplyTheme(); }
            catch (Exception e) { MessageBox.Show(form, e.Message, form.Text); }
        }
        using var context=new ApplicationContext();
        var windows=new HashSet<Form>();
        void Track(Form window){windows.Add(window);window.FormClosed+=(_,_)=>{windows.Remove(window);if(windows.Count==0)context.ExitThread();};}
        void OpenAdditional(ExplorerLayout layout)
        {
            var path=Path.Combine(Program.UserDir,"ExplorerWindows",Guid.NewGuid().ToString("N")+".json");
            new ExplorerStore(layout,ExplorerStore.Read().Favorites).Save(path);
            var extra=new Form {Text="分割エクスプローラ",Font=font,Icon=Program.AppIcon.Value,ClientSize=new Size(1280,820),MinimumSize=new Size(640,440),StartPosition=FormStartPosition.CenterScreen};
            SplitExplorerPanel? extraPanel=null;
            void RefreshExtra(){NativeUi.Apply(extra,NativeUi.ActiveTheme??palette.Colors);extraPanel?.RefreshTheme();}
            extraPanel=new SplitExplorerPanel(()=>{if(ThemeEditor.Edit(extra,selection??palette.Theme,Palette.SystemDark) is { } next){AtomicFile.Write(ThemePath,JsonSerializer.Serialize(next));selection=next;NativeUi.ActiveTheme=next.Resolve(Palette.SystemDark);RefreshExtra();}},()=>{File.Delete(ThemePath);selection=null;NativeUi.ActiveTheme=palette.Theme.Resolve(Palette.SystemDark);RefreshExtra();},path,()=>OpenAdditional(extraPanel!.CurrentLayout()));
            extra.Controls.Add(extraPanel);RefreshExtra();NativeUi.FitToScreen(extra);NativeUi.RememberWindow(extra,"SplitExplorer.Secondary");Track(extra);
            extra.FormClosed+=(_,_)=>{extra.Dispose();try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}};
            extra.Show();
        }
        Track(form);
        panel = new SplitExplorerPanel(EditTheme, FollowTheme, newWindow: () => OpenAdditional(panel!.CurrentLayout()));
        form.Controls.Add(panel);
        ApplyTheme();
        var previous = ExplorerSession.Read();
        NativeUi.FitToScreen(form);
        if (previous.Bounds is { Width: >= 520, Height: >= 360 } bounds)
        {
            form.Bounds = bounds;
            NativeUi.KeepInArea(form, Screen.FromRectangle(bounds).WorkingArea);
            if (previous.Maximized) form.WindowState = FormWindowState.Maximized;
        }
        void Save(string mode)
        {
            if (form.WindowState != FormWindowState.Minimized)
                previous = new(mode, form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds, form.WindowState == FormWindowState.Maximized);
            else previous = previous with { Mode = mode };
            try { previous.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e.Message); }
        }
        using var timer = new System.Windows.Forms.Timer { Interval = 250 };
        timer.Tick += (_, _) =>
        {
            if (!wake.WaitOne(0)) return;
            var target=windows.FirstOrDefault(w=>!w.IsDisposed);if(target==null)return;
            if (target.WindowState == FormWindowState.Minimized) target.WindowState = FormWindowState.Normal;
            target.Activate();
        };
        using var geometry = new System.Windows.Forms.Timer { Interval = 500 };
        geometry.Tick += (_, _) => { geometry.Stop(); Save("window"); };
        void QueueSave() { geometry.Stop(); geometry.Start(); }
        form.Shown += (_, _) => { Save("window"); timer.Start(); };
        form.Activated += (_, _) =>
        {
            var colors=(selection??new Palette().Theme).Resolve(Palette.SystemDark);
            if(colors!=NativeUi.ActiveTheme)ApplyTheme();
        };
        form.Resize += (_, _) => QueueSave();
        form.Move += (_, _) => QueueSave();
        form.FormClosed += (_, _) => { geometry.Stop(); Save("none"); };
        form.Show();
        Application.Run(context);
        timer.Stop();
        return 0;
    }
}
