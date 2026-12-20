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
    sealed record WindowState(ExplorerLayout Layout,Rectangle Bounds,bool Maximized);
    static string ThemePath => Path.Combine(Program.UserDir, "SplitExplorerTheme.json");
    static string WindowsPath => Path.Combine(Program.UserDir,"SplitExplorerWindows.json");
    static WindowState[] ReadWindows()
    {
        try{return File.Exists(WindowsPath)?JsonSerializer.Deserialize<WindowState[]>(File.ReadAllText(WindowsPath),Program.Json)??[]:[];}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){System.Diagnostics.Trace.WriteLine(e.Message);return [];}
    }
    internal static int Run()
    {
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WinTools.SplitExplorer.Activate");
        using var gate = new Mutex(false, @"Local\WinTools.SplitExplorer");
        try { if (!gate.WaitOne(0)) { wake.Set(); return 0; } }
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
        using var context=new ApplicationContext();
        var windows=new Dictionary<Form,SplitExplorerPanel>();
        bool starting=true, closingAll=false;
        string? lastJson=null;ExplorerSession? lastSession=null;Form? active=null;
        WindowState Capture(Form form,SplitExplorerPanel panel)=>new(panel.CurrentLayout(),form.WindowState==FormWindowState.Normal?form.Bounds:form.RestoreBounds,form.WindowState==FormWindowState.Maximized);
        bool Save(string mode)
        {
            if(starting||windows.Count==0)return true;
            try
            {
                var states=windows.Select(x=>Capture(x.Key,x.Value)).ToArray();
                string json=JsonSerializer.Serialize(states);
                if(json!=lastJson){AtomicFile.Write(WindowsPath,json);lastJson=json;}
                var primary=states[0];
                // A secondary window can be the final window. Keep the compatibility store in sync
                // when explicitly ending a session, independently from named saved layouts.
                if(mode=="none"){
                    string favoritesPath=Path.Combine(Program.UserDir,"SplitExplorerFavorites.json");
                    new ExplorerStore(primary.Layout,ExplorerStore.Read(File.Exists(favoritesPath)?favoritesPath:null).Favorites).Save();
                }
                var session=new ExplorerSession(mode,primary.Bounds,primary.Maximized);
                if(lastSession!=session){session.Save();lastSession=session;}
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);return false;}
        }
        void CloseAll()
        {
            if(!Save("none")){MessageBox.Show("配置を保存できないため終了を中止しました。","分割エクスプローラ");return;}
            closingAll=true;foreach(var window in windows.Keys.ToArray())window.Close();
        }
        void ApplyTheme()
        {
            NativeUi.ActiveTheme = (selection ?? new Palette().Theme).Resolve(Palette.SystemDark);
            foreach(var (window,panel) in windows){NativeUi.Apply(window,NativeUi.ActiveTheme);panel.RefreshTheme();}
        }
        void OpenWindow(ExplorerLayout layout,WindowState? state=null,bool primary=false)
        {
            string? path=primary?null:Path.Combine(Program.UserDir,"ExplorerWindows",Guid.NewGuid().ToString("N")+".json");
            // Keep the old primary layout file for compatibility, and seed each other window independently.
            var favorites=ExplorerStore.Read().Favorites;
            new ExplorerStore(layout,favorites).Save(path);
            var form=new Form{Text="分割エクスプローラ",Font=font,Icon=Program.AppIcon.Value,AutoScaleMode=AutoScaleMode.Font,
                ClientSize=new Size(1280,820),MinimumSize=new Size(640,440),StartPosition=FormStartPosition.CenterScreen};
            SplitExplorerPanel? panel=null;
            void EditTheme()
            {
                if(ThemeEditor.Edit(form,selection??new Palette().Theme,Palette.SystemDark) is not { } next)return;
                try{AtomicFile.Write(ThemePath,JsonSerializer.Serialize(next));selection=next;ApplyTheme();}
                catch(Exception e){MessageBox.Show(form,e.Message,form.Text);}
            }
            void FollowTheme()
            {
                try{File.Delete(ThemePath);selection=null;ApplyTheme();}
                catch(Exception e){MessageBox.Show(form,e.Message,form.Text);}
            }
            panel=new SplitExplorerPanel(EditTheme,FollowTheme,path,()=>OpenWindow(panel!.CurrentLayout()),CloseAll);
            form.Controls.Add(panel);windows.Add(form,panel);NativeUi.Apply(form,NativeUi.ActiveTheme!);panel.RefreshTheme();NativeUi.FitToScreen(form);
            if(state is { Bounds: { Width: >= 520, Height: >= 360 } bounds })
            {
                form.StartPosition=FormStartPosition.Manual;form.Bounds=bounds;NativeUi.KeepInArea(form,Screen.FromRectangle(bounds).WorkingArea);
                if(state.Maximized)form.WindowState=FormWindowState.Maximized;
            }
            form.Activated+=(_,_)=>{active=form;var colors=(selection??new Palette().Theme).Resolve(Palette.SystemDark);if(colors!=NativeUi.ActiveTheme)ApplyTheme();};
            form.FormClosing+=(_,e)=>{
                if(closingAll)return;
                if(e.CloseReason is CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall)
                {if(!Save("window")){e.Cancel=true;return;}closingAll=true;return;}
                if(!Save(windows.Count==1?"none":"window")){e.Cancel=true;MessageBox.Show(form,"配置を保存できませんでした。","分割エクスプローラ");}
            };
            form.FormClosed+=(_,_)=>{
                windows.Remove(form);if(active==form)active=null;
                // Closing one of several windows removes just that one from the next session.
                // Closing all through the explicit menu keeps the full pre-close snapshot.
                if(!closingAll&&windows.Count>0)Save("window");
                form.Dispose();if(path!=null)try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
                if(windows.Count==0)context.ExitThread();
            };
            form.Show();if(!starting)Save("window");
        }
        var previous=ReadWindows();
        if(previous.Length==0)
        {
            var legacy=ExplorerSession.Read();var layout=ExplorerStore.Read().Last;
            OpenWindow(layout,legacy.Bounds is Rectangle b?new WindowState(layout,b,legacy.Maximized):null,true);
        }
        else foreach(var state in previous.Where(x=>x?.Layout!=null))OpenWindow(state.Layout,state,windows.Count==0);
        if(windows.Count==0)OpenWindow(ExplorerStore.Read().Last,null,true);
        starting=false;Save("window");
        using var timer=new System.Windows.Forms.Timer{Interval=250};int ticks=0;
        timer.Tick+=(_,_)=>{
            if(++ticks%4==0&&!closingAll)Save("window");
            if(!wake.WaitOne(0))return;
            var target=active??windows.Keys.FirstOrDefault();if(target==null||target.IsDisposed)return;
            if(target.WindowState==FormWindowState.Minimized)target.WindowState=FormWindowState.Normal;target.Activate();
        };
        timer.Start();Application.Run(context);timer.Stop();return 0;
    }
}
