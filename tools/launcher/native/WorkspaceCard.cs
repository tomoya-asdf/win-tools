using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace WinTools;

sealed class WorkspaceCard : Form
{
    static readonly Dictionary<Guid, WorkspaceCard> Active = new();
    static readonly StringComparer TargetKey = StringComparer.Ordinal;
    readonly Guid desktop;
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
    internal static bool IsOpen(Guid id) => Active.ContainsKey(id);
    protected override bool ShowWithoutActivation => true;

    internal static bool Open(Launcher owner, Workspaces.Workspace workspace)
    {
        var desktop = WorkspaceDesktop.Current();
        foreach (var staleCard in Active.Values.ToArray())
        {
            try { if (WorkspaceDesktop.Id(staleCard.Handle) == staleCard.desktop) continue; }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            Active.Remove(staleCard.workspace.Id); staleCard.Dispose();
        }
        if (Active.TryGetValue(workspace.Id, out var existing))
        {
            if (existing.desktop == desktop) { existing.Activate(); return true; }
            if (MessageBox.Show(owner, $"「{workspace.Name}」は別の仮想デスクトップで実行中です。\nタスクビューを開きますか？",
                "ワークスペース", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                WorkspaceDesktop.OpenTaskView();
            return false;
        }
        if (Active.Values.Any(x => x.desktop == desktop))
            throw new InvalidOperationException("この仮想デスクトップでは別のワークスペースが実行中です。Win+Tab で別のデスクトップを選んでください。");
        var card = new WorkspaceCard(owner, desktop, workspace);
        try
        {
            card.Show();
            if (WorkspaceDesktop.Id(card.Handle) != desktop) WorkspaceDesktop.MoveOwnWindow(card.Handle, desktop);
            Active.Add(workspace.Id, card);
            _ = card.Perform(card.LaunchTargets);
            return true;
        }
        catch { card.Dispose(); throw; }
    }

    WorkspaceCard(Launcher owner, Guid desktop, Workspaces.Workspace workspace)
    {
        this.desktop = desktop; this.workspace = workspace;
        var palette = new Palette();
        Text = workspace.Name; Font = owner.Font; TopMost = true; ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(10);
        Opacity = palette.Int("WorkspaceOpacityPercent", 96, 50, 100) / 100d;
        var screen = Screen.FromPoint(Cursor.Position);
        var stack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, AutoSize = true };
        stack.Controls.Add(new Label { Text = workspace.Name, AutoSize = true, MaximumSize = new Size(410, 0), AccessibleName = "ワークスペース名" }, 0, 0);
        buttons.MaximumSize = new Size(Math.Max(180, Math.Min(420, screen.WorkingArea.Width - 40)), 0);
        buttons.Controls.AddRange([
            Launcher.Button("終了", () => _ = Perform(() => StopOrRestart(false))),
            Launcher.Button("一覧・移動", () => _ = Perform(() => { Browse(); return Task.CompletedTask; })),
            Launcher.Button("再起動", () => _ = Perform(() => StopOrRestart(true))),
            Launcher.Button("現在状態を保存", () => _ = Perform(() => { SaveLayout(); return Task.CompletedTask; }))]);
        stack.Controls.Add(buttons, 0, 1); stack.Controls.Add(status, 0, 2); Controls.Add(stack);
        NativeUi.Apply(this, palette.Dark);
        void PositionCard()
        {
            var area = Screen.AllScreens.FirstOrDefault(x => x.DeviceName == screen.DeviceName)?.WorkingArea ?? Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 12), area.Top + 12);
            int d = Math.Min(palette.Int("WorkspaceCornerRadius", 16, 0, 32) * DeviceDpi / 96 * 2, Math.Min(Width, Height));
            var old = Region;
            if (d == 0) Region = null;
            else
            {
                using var path = new GraphicsPath();
                path.AddArc(0, 0, d, d, 180, 90); path.AddArc(Width - d, 0, d, d, 270, 90);
                path.AddArc(Width - d, Height - d, d, d, 0, 90); path.AddArc(0, Height - d, d, d, 90, 90);
                path.CloseFigure(); Region = new Region(path);
            }
            old?.Dispose();
        }
        Shown += (_, _) => PositionCard(); SizeChanged += (_, _) => PositionCard();
        FormClosed += (_, _) => Active.Remove(workspace.Id);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { lifetime.Cancel(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
    async Task Perform(Func<Task> action)
    {
        if (busy || IsDisposed) return;
        busy = true; buttons.Enabled = false;
        try { await action(); }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!IsDisposed) { busy = false; buttons.Enabled = true; } }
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
    async Task LaunchTargets()
    {
        var token = lifetime.Token;
        var attempts = new List<(string Target, int? Pid, long Started)>();
        var failures = new List<string>();
        CheckDesktop();
        var before = WorkspaceDesktop.Windows(desktop).Select(w => w.Handle).ToHashSet();
        status.Text = "登録項目を起動中…";
        foreach (var target in workspace.Targets)
        {
            token.ThrowIfCancellationRequested();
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
                var window = matches[0]; windows[target] = window; attempts.RemoveAt(i);
                if (uniquePid && window.Pid == (uint)pid!.Value && window.Started == started) closeApproved.Add(target);
                if (saved != null)
                {
                    try { WorkspaceDesktop.Restore(window, desktop, saved); }
                    catch (Exception e) { failures.Add(target + ": " + e.Message); }
                }
            }
        }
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
                windows.Clear(); closeApproved.Clear();
                foreach (var (target, w) in selected) { windows[target] = w; closeApproved.Add(target); }
                status.Text = save ? $"{selected.Count} 件の配置を保存しました。" : "保存済みの配置を適用しました。";
                dialog.Close();
            }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text); }
        }
        dialog.Controls.Add(grid); NativeUi.Apply(dialog, new Palette().Dark); NativeUi.FitToScreen(dialog, this); dialog.ShowDialog(this);
    }

    void Browse()
    {
        using var dialog = new Form { Text = "ワークスペース一覧・移動", Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(530, 380) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.Controls.Add(NativeUi.Description("別のデスクトップへの移動はタスクビューで行います。\nWindows 側でもデスクトップに同じ名前を付けておくと見つけやすくなります。"), 0, 0);
        var list = new ListBox { Dock = DockStyle.Fill };
        var all = Workspaces.Read().OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        list.Items.AddRange(all.Select(w => (object)(w.Name + (w.Id == workspace.Id ? "（現在）" : IsOpen(w.Id) ? "（実行中）" : "（未起動）"))).ToArray());
        grid.Controls.Add(list, 0, 1);
        list.SelectedIndex = Array.FindIndex(all, w => w.Id == workspace.Id);
        list.DoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dialog.DialogResult = DialogResult.OK; };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var close = Launcher.Button("閉じる", dialog.Close); dialog.CancelButton = close;
        actions.Controls.Add(Launcher.Button("タスクビューを開く", () => dialog.DialogResult = DialogResult.OK)); actions.Controls.Add(close);
        grid.Controls.Add(actions, 0, 2); dialog.Controls.Add(grid);
        NativeUi.Apply(dialog, new Palette().Dark); NativeUi.FitToScreen(dialog, this);
        if (dialog.ShowDialog(this) == DialogResult.OK) WorkspaceDesktop.OpenTaskView();
    }

    async Task StopOrRestart(bool restart)
    {
        CheckDesktop();
        var tracked = windows.Where(pair => closeApproved.Contains(pair.Key)).Select(pair => pair.Value)
            .Where(w => WorkspaceDesktop.InDesktop(w, desktop)).DistinctBy(w => w.Handle).ToArray();
        string action = restart ? "再起動" : "終了";
        if (MessageBox.Show(this, $"「{workspace.Name}」を{action}しますか？\n関連付け済みの {tracked.Length} 個のウィンドウに通常の終了を要求します。\n手動選択した窓と、新規起動を確認できた窓だけが対象です。仮想デスクトップは閉じません。",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        CheckDesktop();
        foreach (var w in tracked) WorkspaceDesktop.RequestClose(w, desktop);
        var timer = Stopwatch.StartNew();
        var token = lifetime.Token;
        while (tracked.Any(WorkspaceDesktop.Same) && timer.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(250, token);
        if (tracked.Any(WorkspaceDesktop.Same))
            throw new InvalidOperationException("閉じていないウィンドウがあります。アプリ側の保存確認を済ませてから、もう一度実行してください。");
        windows.Clear(); closeApproved.Clear();
        if (restart) await LaunchTargets(); else { allowClose = true; Close(); }
    }
}
