using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace WinTools;

sealed class WorkspaceCard : Form
{
    static readonly Dictionary<Guid, WorkspaceCard> Active = new();
    static readonly StringComparer TargetKey = StringComparer.Ordinal;
    readonly Guid desktop, origin;
    readonly Launcher owner;
    readonly System.Windows.Forms.Timer monitor = new() { Interval = 1500 };
    readonly ListView targets = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    readonly Label nameLabel = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly TableLayoutPanel stack = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
    Font? nameFont;
    WorkspaceAppearance appearance = new();
    readonly string monitorName;
    readonly Dictionary<string, (uint Pid, long Started)> pending = new(TargetKey);
    readonly HashSet<string> previouslyConfirmed = new(TargetKey);
    bool stale;
    Workspaces.Workspace workspace;
    readonly Dictionary<string, WorkspaceDesktop.Window> windows = new(TargetKey);
    readonly HashSet<string> closeApproved = new(TargetKey);
    readonly CancellationTokenSource lifetime = new();
    readonly FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill };
    readonly Label status = new() { AutoSize = true, MaximumSize = new Size(410, 0), Margin = new Padding(3) };
    bool busy, allowClose;
    internal static void DisposeAll()
    {
        foreach (var card in Active.Values.ToArray()) card.Dispose();
        Active.Clear();
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !allowClose) e.Cancel = true;
        base.OnFormClosing(e);
    }
    internal static bool IsOpen(Guid id)
    {
        if(Active.TryGetValue(id,out var card) && !card.stale) return true;
        return Workspaces.ReadDesktops().TryGetValue(id,out var binding) && VirtualDesktopControl.List().Contains(binding.Desktop);
    }
    protected override bool ShowWithoutActivation => true;

    internal static bool Open(Launcher owner, Workspaces.Workspace workspace)
    {
        if (!VirtualDesktopControl.EnsureCompatible())
        { owner.RefreshWorkspaceAvailability(); throw new InvalidOperationException(VirtualDesktopControl.UnsupportedMessage); }
        var origin = VirtualDesktopControl.Current();
        var ids = VirtualDesktopControl.List();
        foreach (var old in Active.Values.ToArray())
            if (!ids.Contains(old.desktop)) { Active.Remove(old.workspace.Id); old.Dispose(); }
        if (Active.TryGetValue(workspace.Id, out var existing))
        {
            VirtualDesktopControl.Rename(existing.desktop,workspace.Name);
            VirtualDesktopControl.Switch(existing.desktop);
            existing.Activate(); return true;
        }
        var bindings=Workspaces.ReadDesktops();
        bool reuse=bindings.TryGetValue(workspace.Id,out var binding) && ids.Contains(binding.Desktop);
        Guid desktop;
        if(reuse)
        {
            desktop=binding!.Desktop; origin=binding.Origin;
            VirtualDesktopControl.Rename(desktop,workspace.Name); VirtualDesktopControl.Switch(desktop);
        }
        else desktop=VirtualDesktopControl.Create(workspace.Name);
        WorkspaceCard? card = null;
        try
        {
            card = new WorkspaceCard(owner, desktop, origin, workspace);
            card.Show();
            if (WorkspaceDesktop.Id(card.Handle) != desktop) WorkspaceDesktop.MoveOwnWindow(card.Handle, desktop);
            Workspaces.BindDesktop(workspace.Id,new(desktop,origin));
            Active.Add(workspace.Id, card);
            card.monitor.Start();
            if(!reuse) _ = card.Perform(async () => { await card.WaitForDesktop(); await card.LaunchTargets(); });
            else { card.status.Text="既存デスクトップを復元しました。必要な項目のみ開いてください。"; card.MonitorTargets(true); }
            return true;
        }
        catch
        {
            card?.Dispose(); Active.Remove(workspace.Id);
            if(!reuse) { try { VirtualDesktopControl.Remove(desktop,origin); } catch (Exception) { } }
            throw;
        }
    }

    WorkspaceCard(Launcher owner, Guid desktop, Guid origin, Workspaces.Workspace workspace)
    {
        this.owner = owner; this.desktop = desktop; this.origin = origin; this.workspace = workspace;
        var palette = new Palette();
        Text = "Win Tools | " + workspace.Name; Font = owner.Font; ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Padding = new Padding(10);
        Opacity = palette.Int("WorkspaceOpacityPercent", 96, 50, 100) / 100d;
        monitorName = Screen.FromPoint(Cursor.Position).DeviceName;
        stack.RowStyles.Add(new(SizeType.AutoSize)); stack.RowStyles.Add(new(SizeType.Absolute, 44));
        stack.RowStyles.Add(new(SizeType.AutoSize)); stack.RowStyles.Add(new(SizeType.Percent, 100)); stack.RowStyles.Add(new(SizeType.AutoSize));
        stack.Controls.Add(NativeUi.Heading("● WIN TOOLS  /  作業ワークスペース"), 0, 0);
        nameLabel.Text = workspace.Name; nameLabel.AccessibleName = "現在のワークスペース名: " + workspace.Name;
        stack.Controls.Add(nameLabel, 0, 1);
        buttons.Controls.AddRange([
            Launcher.Button("一覧・移動", () => _ = Perform(Browse)),
            Launcher.Button("設定", () => _ = Perform(() => { WorkspaceAppearance.Edit(this, () => { foreach(var card in Active.Values.ToArray()) card.ApplyAppearance(); }); return Task.CompletedTask; })),
            Launcher.Button("終了", () => _ = Perform(() => StopOrRestart(false))),
            Launcher.Button("再起動", () => _ = Perform(() => StopOrRestart(true))),
            Launcher.Button("配置・関連付け", () => _ = Perform(() => { SaveLayout(); return Task.CompletedTask; })),
            Launcher.Button("開く", () => _ = Perform(OpenSelected)),
            Launcher.Button("閉じる", () => _ = Perform(CloseSelected))]);
        stack.Controls.Add(buttons, 0, 2);
        targets.Columns.Add("登録項目", 260); targets.Columns.Add("状態", 115);
        foreach (var target in workspace.Targets)
            targets.Items.Add(new ListViewItem([target,"未確認"]) { Tag = target, ToolTipText = target });
        targets.ShowItemToolTips = true;
        stack.Controls.Add(targets, 0, 3); stack.Controls.Add(status, 0, 4); Controls.Add(stack);
        NativeUi.Apply(this, palette.Dark);
        monitor.Tick += (_,_) => MonitorTargets();
        Shown += (_,_) => PositionCard(); SizeChanged += (_,_) => PositionCard();
        FormClosed += (_,_) => Active.Remove(workspace.Id);
        ApplyAppearance();
    }
    void ApplyAppearance()
    {
        appearance = WorkspaceAppearance.Read(); TopMost = appearance.TopMost;
        var area = Screen.AllScreens.FirstOrDefault(x => x.DeviceName == monitorName)?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(appearance.Width, Math.Max(100,area.Width-24)),Math.Min(appearance.Height,Math.Max(100,area.Height-24)));
        buttons.MaximumSize = new Size(Math.Max(100,ClientSize.Width-Padding.Horizontal),0);
        status.MaximumSize = new Size(Math.Max(100,ClientSize.Width-Padding.Horizontal),0);
        var font = new Font(appearance.NameFont,appearance.NameSize,FontStyle.Bold);
        nameLabel.Font = font; nameFont?.Dispose(); nameFont = font;
        nameLabel.ForeColor = appearance.NameColor is int color ? Color.FromArgb(color) : NativeUi.Accent(new Palette().Dark);
        stack.RowStyles[1].Height = Math.Max(40,font.Height+10);
        targets.Columns[0].Width = Math.Max(100,ClientSize.Width-155); targets.Columns[1].Width = 105;
        PositionCard();
    }
    void PositionCard()
    {
        var area = Screen.AllScreens.FirstOrDefault(x => x.DeviceName == monitorName)?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(appearance.Corner.EndsWith("R") ? Math.Max(area.Left,area.Right-Width-12) : area.Left+12,
            appearance.Corner.StartsWith("B") ? Math.Max(area.Top,area.Bottom-Height-12) : area.Top+12);
        int d = Math.Min(new Palette().Int("WorkspaceCornerRadius",16,0,32)*DeviceDpi/96*2,Math.Min(Width,Height));
        var old = Region;
        if (d <= 0) Region = null;
        else
        {
            using var path = new GraphicsPath();
            path.AddArc(0,0,d,d,180,90); path.AddArc(Width-d,0,d,d,270,90); path.AddArc(Width-d,Height-d,d,d,0,90); path.AddArc(0,Height-d,d,d,90,90);
            path.CloseFigure(); Region = new Region(path);
        }
        old?.Dispose();
    }
    async Task WaitForDesktop()
    {
        for (int i=0;i<40;i++) { if (WorkspaceDesktop.Id(Handle)==desktop && WorkspaceDesktop.IsCurrent(Handle)) return; await Task.Delay(100,lifetime.Token); }
        throw new InvalidOperationException("仮想デスクトップへの移動を確認できませんでした。");
    }
    string? SelectedTarget => targets.SelectedItems.Count == 1 ? targets.SelectedItems[0].Tag as string : null;
    async Task OpenSelected()
    {
        if (SelectedTarget is not string target) throw new InvalidOperationException("登録項目を選択してください。");
        MonitorTargets(true);
        if (windows.ContainsKey(target) || pending.ContainsKey(target)) { status.Text = "すでに起動中、または起動確認中です。"; return; }
        await LaunchTargets([target]);
    }
    async Task CloseSelected()
    {
        CheckDesktop();
        MonitorTargets(true);
        if (SelectedTarget is not string target || !windows.TryGetValue(target,out var w))
            throw new InvalidOperationException("終了できる関連付け済みウィンドウを選択してください。未確認の場合は「配置・関連付け」で指定してください。");
        if (MessageBox.Show(this,(closeApproved.Contains(target) ? "選択したウィンドウを閉じますか？" : $"候補ウィンドウ「{w.Title}」を閉じますか？\n登録項目と一致することを確認してください。共有タブも閉じる場合があります。"),Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        MonitorTargets(true);
        if (!windows.TryGetValue(target,out var confirmed) || confirmed.Handle!=w.Handle || confirmed.Pid!=w.Pid || confirmed.Started!=w.Started || !WorkspaceDesktop.RequestClose(w,desktop)) throw new InvalidOperationException("終了要求に失敗しました。");
        for(int i=0;i<40 && WorkspaceDesktop.Same(w);i++) await Task.Delay(250,lifetime.Token);
        MonitorTargets(true);
        if (WorkspaceDesktop.Same(w)) status.Text = "アプリの保存確認などを完了してください。";
    }
    void MonitorTargets(bool force = false)
    {
        if (IsDisposed || (busy && !force)) return;
        try
        {
            if (WorkspaceDesktop.Id(Handle)!=desktop)
            {
                stale = true; status.Text = "仮想デスクトップが削除されました。終了して開き直してください。";
                return;
            }
            foreach(var pair in windows.ToArray())
                if (!WorkspaceDesktop.InDesktop(pair.Value,desktop) || !closeApproved.Contains(pair.Key)) { windows.Remove(pair.Key); closeApproved.Remove(pair.Key); }
            foreach(var pair in pending.ToArray()) if(!WorkspaceDesktop.IsProcess(pair.Value.Pid,pair.Value.Started)) pending.Remove(pair.Key);
            if (workspace.Targets.Any(t=>!windows.ContainsKey(t)))
            {
                var candidates = WorkspaceDesktop.Windows(desktop);
                foreach(var pair in pending.ToArray())
                {
                    var matches = candidates.Where(w => w.Pid==pair.Value.Pid && w.Started==pair.Value.Started && windows.Values.All(old=>old.Handle!=w.Handle)).Take(2).ToArray();
                    if (matches.Length==1 && pending.Values.Count(x=>x==pair.Value)==1)
                    { windows[pair.Key]=matches[0]; closeApproved.Add(pair.Key); pending.Remove(pair.Key); }
                }
            }
            // Exact executable or previously saved executable+title may be discovered later or opened manually.
            // These associations are advisory only: bulk shutdown never closes them without approval.
            if (workspace.Targets.Any(t=>!windows.ContainsKey(t)&&!pending.ContainsKey(t)))
            {
                var candidates = WorkspaceDesktop.Windows(desktop);
                var exe = candidates.ToDictionary(w=>w.Handle,WorkspaceDesktop.Executable);
                var folders = WorkspaceDesktop.ExplorerFolders();
                foreach(var target in workspace.Targets.Where(t=>!windows.ContainsKey(t)&&!pending.ContainsKey(t)))
                {
                    var saved = workspace.Layout?.GetValueOrDefault(target);
                    bool isExe = Path.GetExtension(target).Equals(".exe",StringComparison.OrdinalIgnoreCase);
                    var matches = candidates.Where(w=>windows.Values.All(old=>old.Handle!=w.Handle) && (
                        isExe && StringComparer.OrdinalIgnoreCase.Equals(exe[w.Handle],target) ||
                        folders.TryGetValue(w.Handle,out var folder) && StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(folder),Path.TrimEndingDirectorySeparator(target)) ||
                        saved?.ExecutableHint is string executable && saved.TitleHint is string title && w.Title==title && StringComparer.OrdinalIgnoreCase.Equals(exe[w.Handle],executable))).Take(2).ToArray();
                    if(matches.Length==1) windows[target]=matches[0];
                }
            }
            foreach(var key in windows.Keys) previouslyConfirmed.Add(key);
            foreach(ListViewItem item in targets.Items)
            {
                string target = (string)item.Tag!;
                string text = windows.ContainsKey(target) ? closeApproved.Contains(target) ? "起動中" : "関連付け未承認" : pending.ContainsKey(target) ? "起動確認中" : previouslyConfirmed.Contains(target) ? "終了" : "未確認";
                if(item.SubItems[1].Text!=text) item.SubItems[1].Text=text;
            }
        }
        catch(Exception e) { status.Text = "監視: " + e.Message; }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { monitor.Stop(); monitor.Dispose(); lifetime.Cancel(); lifetime.Dispose(); nameFont?.Dispose(); }
        base.Dispose(disposing);
    }
    async Task Perform(Func<Task> action)
    {
        if (busy || IsDisposed) return;
        busy = true; buttons.Enabled = false;
        try
        {
            if (!VirtualDesktopControl.EnsureCompatible()) throw new InvalidOperationException(VirtualDesktopControl.UnsupportedMessage);
            await action();
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!owner.IsDisposed) owner.RefreshWorkspaceAvailability(); if (!IsDisposed) { busy = false; buttons.Enabled = true; } }
    }
    void CheckDesktop()
    {
        if (!WorkspaceDesktop.IsCurrent(Handle) || WorkspaceDesktop.Id(Handle) != desktop)
            throw new InvalidOperationException("元の仮想デスクトップに戻って操作してください。デスクトップを削除した場合は Win Tools を再起動してください。");
    }
    static Process? Launch(string target)
    {
        var start = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!(Uri.TryCreate(target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"))
        {
            if (!Path.IsPathFullyQualified(target) || !Path.Exists(target)) throw new FileNotFoundException("登録項目が見つかりません。", target);
            if (Path.GetExtension(target).Equals(".ps1", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("PowerShell スクリプトの直接起動には対応していません。");
            start.WorkingDirectory = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
        }
        return Process.Start(start);
    }
    async Task LaunchTargets(string[]? selected = null)
    {
        var token = lifetime.Token;
        var attempts = new List<(string Target, int? Pid, long Started)>();
        var failures = new List<string>();
        CheckDesktop();
        var before = WorkspaceDesktop.Windows(desktop).Select(w => w.Handle).ToHashSet();
        status.Text = "登録項目を起動中…";
        foreach (var target in selected ?? workspace.Targets)
        {
            token.ThrowIfCancellationRequested();
            CheckDesktop();
            try
            {
                long requested = DateTime.UtcNow.AddSeconds(-1).Ticks; // Allow for Windows process timestamp granularity.
                using var process = Launch(target);
                long started = 0;
                if (process != null)
                {
                    try { started = process.StartTime.ToUniversalTime().Ticks; }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
                attempts.Add((target, process?.Id, started >= requested ? started : 0));
                if (process != null && started >= requested) pending[target] = ((uint)process.Id,started);
            }
            catch (Exception e) { failures.Add(target + ": " + e.Message); }
        }
        var placements = workspace.Layout == null ? new Dictionary<string, WorkspaceDesktop.Placement>(TargetKey) : new Dictionary<string, WorkspaceDesktop.Placement>(workspace.Layout, TargetKey);
        var deadline = Stopwatch.StartNew();
        while (attempts.Count > 0 && deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(350, token);
            if (!WorkspaceDesktop.IsCurrent(Handle)) continue;
            var available = WorkspaceDesktop.Windows(desktop).Where(w => !before.Contains(w.Handle) && windows.Values.All(old => old.Handle != w.Handle)).ToArray();
            for (int i = attempts.Count - 1; i >= 0; i--)
            {
                var (target, pid, started) = attempts[i];
                placements.TryGetValue(target, out var saved);
                bool uniquePid = pid.HasValue && started != 0 && attempts.Count(a => a.Pid == pid) == 1;
                var matches = available.Where(w => windows.Values.All(old => old.Handle != w.Handle) &&
                    (uniquePid && w.Pid == (uint)pid!.Value && w.Started == started ||
                     !string.IsNullOrEmpty(saved?.TitleHint) && !string.IsNullOrEmpty(saved.ExecutableHint) &&
                     w.Title == saved.TitleHint && StringComparer.OrdinalIgnoreCase.Equals(WorkspaceDesktop.Executable(w), saved.ExecutableHint))).Take(2).ToArray();
                if (matches.Length != 1) continue;
                var window = matches[0]; windows[target] = window; pending.Remove(target); attempts.RemoveAt(i);
                if (uniquePid && window.Pid == (uint)pid!.Value && window.Started == started) closeApproved.Add(target);
                if (saved != null)
                {
                    try { WorkspaceDesktop.Restore(window, desktop, saved); }
                    catch (Exception e) { failures.Add(target + ": " + e.Message); }
                }
            }
        }
        MonitorTargets(true);
        status.Text = $"関連付け {windows.Count}/{workspace.Targets.Length} 件" + (attempts.Count > 0 ? "。未関連付けは「現在状態を保存」で選択できます。" : "。");
        if (failures.Count > 0)
        {
            status.Text += $" 起動・復元エラー {failures.Count} 件。";
            if (WorkspaceDesktop.IsCurrent(Handle)) MessageBox.Show(this, string.Join("\n", failures.Take(10)), workspace.Name);
        }
    }

    void SaveLayout()
    {
        CheckDesktop();
        var candidates = WorkspaceDesktop.Windows(desktop);
        using var dialog = new Form { Text = "現在状態を保存", Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(760, 500) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        var note = NativeUi.Description("登録項目と現在のウィンドウを対応付けます。未選択の項目の保存済み配置は変更しません。\n他の作業で使っている共有ウィンドウは選ばないでください。");
        grid.Controls.Add(note, 0, 0);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        grid.Controls.Add(fields, 0, 1);
        var selectors = new Dictionary<string, ComboBox>(TargetKey);
        foreach (var target in workspace.Targets.Distinct(TargetKey))
        {
            var label = NativeUi.Description(target); label.MaximumSize = new Size(660, 0); fields.Controls.Add(label);
            var field = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 620, AccessibleName = target };
            field.Items.Add("未選択"); field.Items.AddRange(candidates.Select(w => (object)w.Caption).ToArray());
            field.SelectedIndex = windows.TryGetValue(target, out var window) ? 1 + candidates.FindIndex(w => w.Handle == window.Handle && w.Pid == window.Pid && w.Started == window.Started) : 0;
            selectors.Add(target, field); fields.Controls.Add(field);
        }
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        grid.Controls.Add(actions, 0, 2);
        var close = Launcher.Button("閉じる", dialog.Close); dialog.CancelButton = close;
        actions.Controls.Add(Launcher.Button("選択したウィンドウに保存済み配置を適用", () => Apply(false)));
        actions.Controls.Add(Launcher.Button("保存", () => Apply(true))); actions.Controls.Add(close);
        void Apply(bool save)
        {
            try
            {
                CheckDesktop();
                var selected = selectors.Where(x => x.Value.SelectedIndex > 0).ToDictionary(x => x.Key, x => candidates[x.Value.SelectedIndex - 1], TargetKey);
                if (selected.Count == 0 || selected.Values.Select(w => w.Handle).Distinct().Count() != selected.Count)
                    throw new InvalidOperationException("少なくとも 1 件を選び、同じウィンドウを複数の項目に割り当てないでください。");
                var layout = workspace.Layout == null ? new Dictionary<string, WorkspaceDesktop.Placement>(TargetKey) : new Dictionary<string, WorkspaceDesktop.Placement>(workspace.Layout, TargetKey);
                if (save)
                {
                    foreach (var (target, w) in selected) layout[target] = WorkspaceDesktop.Capture(w, desktop) with { TitleHint = w.Title, ExecutableHint = WorkspaceDesktop.Executable(w) };
                    var updated = workspace with { Layout = layout };
                    var all = Workspaces.Read();
                    int index = all.FindIndex(x => x.Id == workspace.Id);
                    if (index < 0) throw new InvalidOperationException("登録が見つかりません。");
                    all[index] = updated; Workspaces.SaveAll(all); workspace = updated;
                }
                else
                {
                    int count = 0;
                    foreach (var (target, w) in selected)
                        if (layout.TryGetValue(target, out var saved)) { WorkspaceDesktop.Restore(w, desktop, saved); count++; }
                    if (count == 0) throw new InvalidOperationException("選択項目に保存済み配置がありません。");
                }
                foreach (var (target, w) in selected)
                {
                    foreach(var former in windows.Where(x=>x.Key!=target && x.Value.Handle==w.Handle).Select(x=>x.Key).ToArray()) { windows.Remove(former); closeApproved.Remove(former); }
                    windows[target] = w; closeApproved.Add(target); pending.Remove(target);
                }
                MonitorTargets(true);
                status.Text = save ? $"{selected.Count} 件の配置を保存しました。" : "保存済みの配置を適用しました。";
                dialog.Close();
            }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text); }
        }
        dialog.Controls.Add(grid); NativeUi.Apply(dialog, new Palette().Dark); NativeUi.FitToScreen(dialog, this); dialog.ShowDialog(this);
    }

    async Task Browse()
    {
        using var dialog = new Form { Text = "ワークスペース一覧・管理", Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(570, 380) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent,100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.Controls.Add(NativeUi.Description("登録済みワークスペースを選択してください。未起動の場合は新規デスクトップを作成します。"),0,0);
        var list = new ListBox { Dock = DockStyle.Fill };
        var all = Workspaces.Read().OrderBy(w=>w.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var ids = VirtualDesktopControl.List(); var current = VirtualDesktopControl.Current(); var bindings=Workspaces.ReadDesktops();
        list.Items.AddRange(all.Select(w=>(object)(w.Name+(bindings.TryGetValue(w.Id,out var binding)&&ids.Contains(binding.Desktop) ? binding.Desktop==current ? "（現在）" : "（実行中）" : "（未起動）"))).ToArray());
        grid.Controls.Add(list,0,1); list.SelectedIndex=Array.FindIndex(all,w=>w.Id==workspace.Id);
        bool stop = false;
        void Select(bool close) { if(list.SelectedIndex>=0) { stop=close; dialog.DialogResult=DialogResult.OK; } }
        list.DoubleClick += (_,_) => Select(false);
        var actions = new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Fill };
        actions.Controls.Add(Launcher.Button("移動 / 作成",()=>Select(false))); actions.Controls.Add(Launcher.Button("選択を終了",()=>Select(true)));
        actions.Controls.Add(Launcher.Button("タスクビュー",()=> { dialog.DialogResult=DialogResult.Ignore; }));
        actions.Controls.Add(Launcher.Button("キャンセル",dialog.Close));
        grid.Controls.Add(actions,0,2); dialog.Controls.Add(grid); NativeUi.Apply(dialog,new Palette().Dark); NativeUi.FitToScreen(dialog,this);
        var answer = dialog.ShowDialog(this);
        if(answer==DialogResult.Ignore) { WorkspaceDesktop.OpenTaskView(); return; }
        if(answer!=DialogResult.OK || list.SelectedIndex<0) return;
        var selected=all[list.SelectedIndex];
        if(!stop) { Open(owner,selected); return; }
        if(!bindings.TryGetValue(selected.Id,out var selectedBinding) || !ids.Contains(selectedBinding.Desktop)) { status.Text="選択したワークスペースは起動していません。"; return; }
        if(!Active.TryGetValue(selected.Id,out var target)) { Open(owner,selected); target=Active[selected.Id]; }
        if(target==this) { await StopOrRestart(false); return; }
        VirtualDesktopControl.Switch(target.desktop);
        await target.Perform(async()=>{ await target.WaitForDesktop(); await target.StopOrRestart(false); });
    }

    async Task StopOrRestart(bool restart)
    {
        if (stale) { Workspaces.BindDesktop(workspace.Id,null); allowClose = true; Close(); return; }
        CheckDesktop();
        var tracked = windows.Where(pair => closeApproved.Contains(pair.Key)).Select(pair => pair.Value)
            .Where(w => WorkspaceDesktop.InDesktop(w, desktop)).DistinctBy(w => w.Handle).ToArray();
        string action = restart ? "再起動" : "終了";
        if (MessageBox.Show(this, $"「{workspace.Name}」を{action}しますか？\n関連付け済みの {tracked.Length} 個のウィンドウに通常の終了を要求します。\n手動選択した窓と、新規起動を確認できた窓だけが対象です。終了時は仮想デスクトップも削除します。未関連付けのウィンドウは Windows により別のデスクトップに移されます。",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        CheckDesktop();
        foreach (var w in tracked) WorkspaceDesktop.RequestClose(w, desktop);
        var timer = Stopwatch.StartNew();
        var token = lifetime.Token;
        while (tracked.Any(WorkspaceDesktop.Same) && timer.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(250, token);
        if (tracked.Any(WorkspaceDesktop.Same))
            throw new InvalidOperationException("閉じていないウィンドウがあります。アプリ側の保存確認を済ませてから、もう一度実行してください。");
        windows.Clear(); closeApproved.Clear(); pending.Clear();
        if (restart) await LaunchTargets(); else { VirtualDesktopControl.Remove(desktop,origin); Workspaces.BindDesktop(workspace.Id,null); allowClose = true; Close(); }
    }
}
