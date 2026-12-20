using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace WinTools;

sealed class WorkspaceCard : Form
{
    static readonly Dictionary<Guid, WorkspaceCard> Active = new();
    static readonly SemaphoreSlim OpenGate = new(1, 1);
    static readonly StringComparer TargetKey = StringComparer.Ordinal;
    readonly Guid desktop, origin;
    readonly Launcher owner;
    readonly System.Windows.Forms.Timer monitor = new() { Interval = 1500 };
    readonly System.Windows.Forms.Timer bannerInput = new() { Interval = 50 };
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint window,int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(nint window,int index,int value);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint window,uint color,byte alpha,uint flags);
    readonly ListView targets = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    readonly ToolIcons.Renderer targetIcons = new();
    readonly Label nameLabel = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly TableLayoutPanel stack = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
    readonly Label heading = NativeUi.Heading("● WIN TOOLS  /  作業ワークスペース");
    readonly Button toggle = Launcher.Button("縮小 ▲");
    readonly TableLayoutPanel nameRow = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
    bool compact;
    Font? nameFont;
    WorkspaceAppearance appearance = new();
    readonly string monitorName;
    readonly Panel viewport = new(){Dock=DockStyle.Fill,AutoScroll=true};
    Rectangle lastArea;
    int lastDpi;
    bool applyingAppearance;
    Screen CardScreen() => appearance.Monitor == "Primary" ? Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position) :
        Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==(appearance.Monitor=="Cursor"?monitorName:appearance.Monitor)) ?? Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
    readonly Dictionary<string, (uint Pid, long Started)> pending = new(TargetKey);
    readonly HashSet<string> previouslyConfirmed = new(TargetKey);
    WorkspaceStore.Workspace workspace;
    readonly Dictionary<string, WorkspaceDesktop.Window> windows = new(TargetKey);
    readonly HashSet<string> closeApproved = new(TargetKey);
    readonly HashSet<string> explorerAutoApproved = new(TargetKey);
    readonly CancellationTokenSource lifetime = new();
    readonly TableLayoutPanel buttons = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
    readonly FlowLayoutPanel workspaceActions = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly FlowLayoutPanel layoutActions = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly FlowLayoutPanel itemActions = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
    readonly HashSet<string> requestedCommands = new(TargetKey);
    readonly TextBox status = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, TabStop = false, Margin = new Padding(3) };
    bool busy, allowClose;
    internal static void DisposeAll()
    {
        foreach (var card in Active.Values.ToArray()) card.Dispose();
        Active.Clear();
    }
    internal static Guid? MemoDesktop(Guid id)=>Active.TryGetValue(id,out var card)&&!card.IsDisposed?card.desktop:null;
    internal static void RefreshAppearance()
    {
        foreach (var card in Active.Values.ToArray()) card.ApplyAppearance();
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !allowClose)
        {
            e.Cancel = true;
            if (!busy) { compact = true; ApplyAppearance(); }
        }
        base.OnFormClosing(e);
    }
    internal static async Task<bool> IsOpen(Guid id)
    {
        if(Active.ContainsKey(id)) return true;
        if (!WorkspaceStore.ReadDesktops().TryGetValue(id, out var binding)) return false;
        if (binding.Desktop == Guid.Empty || !VirtualDesktopControl.IsSupported) return true;
        return (await VirtualDesktopControl.ListAsync()).Contains(binding.Desktop);
    }
    protected override bool ShowWithoutActivation => true;

    internal static async Task<bool> Open(Launcher owner, WorkspaceStore.Workspace workspace)
    {
        await OpenGate.WaitAsync();
        try { return await OpenCore(owner, workspace); }
        finally { OpenGate.Release(); }
    }
    static async Task<bool> OpenCore(Launcher owner, WorkspaceStore.Workspace workspace)
    {
        if (!await VirtualDesktopControl.EnsureAsync())
        { owner.RefreshWorkspaceAvailability(); throw new InvalidOperationException(VirtualDesktopControl.UnsupportedMessage); }
        if (!VirtualDesktopControl.WritesAllowed) throw new InvalidOperationException("変更操作は未許可です。「作業ワークスペースの管理」で試験操作を許可してください。");
        var origin = await VirtualDesktopControl.CurrentAsync();
        var ids = await VirtualDesktopControl.ListAsync();
        foreach (var old in Active.Values.ToArray())
            if (!ids.Contains(old.desktop)) { WorkspaceMemoWindow.Suspend(old.workspace.Id); Active.Remove(old.workspace.Id); old.Dispose(); }
        if (Active.TryGetValue(workspace.Id, out var existing))
        {
            await VirtualDesktopControl.SwitchAsync(existing.desktop);
            existing.compact = false; existing.ApplyAppearance(); existing.Activate(); return true;
        }
        var bindings=WorkspaceStore.ReadDesktops();
        bool reuse=bindings.TryGetValue(workspace.Id,out var binding) && ids.Contains(binding.Desktop);
        if (binding?.Desktop == Guid.Empty) throw new InvalidOperationException("前回の作成結果が不明です。Win+Tab で確認し、ワークスペース管理から関連付けを解除してください。");
        if (reuse && bindings.Any(pair => pair.Key != workspace.Id && pair.Value.Desktop == binding!.Desktop))
            throw new InvalidOperationException("デスクトップ GUID の関連付けが重複しています。");
        Guid desktop;
        if(reuse)
        {
            desktop=binding!.Desktop; origin=binding.Origin;
            await VirtualDesktopControl.SwitchAsync(desktop);
        }
        else
        {
            if (await VirtualDesktopControl.CurrentAsync() != origin) throw new InvalidOperationException("操作中にデスクトップが変更されました。再度実行してください。");
            WorkspaceStore.BindDesktop(workspace.Id, new(Guid.Empty, origin));
            desktop = await VirtualDesktopControl.CreateAsync();
            if (desktop == Guid.Empty) throw new InvalidOperationException("作成した GUID を確認できません。");
            // Persist immediately, even if naming, switching or card creation later fails.
            WorkspaceStore.BindDesktop(workspace.Id, new(desktop, origin));
            await VirtualDesktopControl.RenameAsync(desktop, workspace.Name);
            if (await VirtualDesktopControl.CurrentAsync() != origin) throw new InvalidOperationException("デスクトップを作成しましたが、手動切替を検出したため移動しませんでした。");
            await VirtualDesktopControl.SwitchAsync(desktop);
        }
        WorkspaceCard? card = null;
        try
        {
            card = new WorkspaceCard(owner, desktop, origin, workspace);
            card.Show();
            // Shell registration is asynchronous; Guid.Empty immediately after Show is not deletion.
            await card.WaitForDesktop(moveOwn: true);
            WorkspaceStore.BindDesktop(workspace.Id,new(desktop,origin));
            Active.Add(workspace.Id, card);
            card.monitor.Start();
            try { await WorkspaceMemoWindow.Restore(workspace.Id,desktop); }
            catch(Exception e) { card.status.Text="メモの復元: "+e.Message; card.ShowMessage(e.Message,"メモの復元"); }
            if(!reuse) _ = card.Perform(async () => { await card.WaitForDesktop(); await card.LaunchTargets(); });
            else { card.status.Text="既存デスクトップを復元しました。必要な項目のみ開いてください。"; card.MonitorTargets(true); }
            return true;
        }
        catch
        {
            card?.Dispose(); Active.Remove(workspace.Id);
            // Never delete a desktop as compensation: another application may have appeared there.
            throw;
        }
    }

    WorkspaceCard(Launcher owner, Guid desktop, Guid origin, WorkspaceStore.Workspace workspace)
    {
        this.owner = owner; this.desktop = desktop; this.origin = origin; this.workspace = workspace;
        var palette = new Palette();
        Text = "Win Tools | " + workspace.Name; Font = owner.Font; AutoScaleMode = AutoScaleMode.Font; ShowInTaskbar = true; // Shell must register a normal top-level window for the official desktop API.
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Padding = new Padding(10);
        monitorName = Screen.FromPoint(Cursor.Position).DeviceName;
        stack.ColumnStyles.Add(new(SizeType.Percent,100));
        for (int i = 0; i < stack.RowCount; i++) stack.RowStyles.Add(new(SizeType.Absolute, 0));
        stack.Controls.Add(heading, 0, 0);
        nameLabel.Text = workspace.Name; nameLabel.AccessibleName = "現在のワークスペース名: " + workspace.Name;
        nameRow.ColumnStyles.Add(new(SizeType.Percent, 100)); nameRow.ColumnStyles.Add(new(SizeType.AutoSize));
        nameRow.RowStyles.Add(new(SizeType.Percent, 100));
        toggle.Anchor = AnchorStyles.Right; toggle.AccessibleName = "詳細表示と名前のみの表示を切り替え";
        toggle.Click += (_, _) => { if (!busy) { compact = !compact; ApplyAppearance(); } };
        nameRow.Controls.Add(nameLabel, 0, 0); nameRow.Controls.Add(toggle, 1, 0);
        stack.Controls.Add(nameRow, 0, 1);
        workspaceActions.Controls.AddRange([
            NativeUi.MenuButton("ワークスペース",
            Launcher.Button("登録項目を編集", () => _ = Perform(() => { EditTargets(); return Task.CompletedTask; }, requiresDesktop: false)),
            Launcher.Button("メモ", () => _ = Perform(() => { status.Text = Workspaces.EditMemo(this, workspace.Id) ? "メモを開きました（自動保存）。" : "メモは開いていません。"; return Task.CompletedTask; }, requiresDesktop: false)),
            Launcher.Button("表示設定", () => _ = Perform(() => { WorkspaceAppearance.Edit(this, () => { foreach(var card in Active.Values.ToArray()) card.ApplyAppearance(); owner.NotifyWorkspaceOpacityChanged(); }); return Task.CompletedTask; }, requiresDesktop: false))),
            NativeUi.MenuButton("配置",
            Launcher.Button("配置保存", () => _ = Perform(() => { SaveApprovedLayout(); return Task.CompletedTask; })),
            Launcher.Button("再配置", () => _ = Perform(() => { RestoreApprovedLayout(); return Task.CompletedTask; })),
            Launcher.Button("配置・関連付け", () => _ = Perform(() => { SaveLayout(); return Task.CompletedTask; }))),
            Launcher.Button("一覧・移動", () => _ = Perform(Browse)),
            NativeUi.MenuButton("終了・再起動",
            Launcher.Button("再起動", () => _ = Perform(() => StopOrRestart(true))),
            Launcher.Button("終了", () => _ = Perform(() => StopOrRestart(false))))]);
        itemActions.Controls.AddRange([
            Launcher.Button("開く", () => _ = Perform(OpenSelected)),
            Launcher.Button("閉じる", () => _ = Perform(CloseSelected))]);
        buttons.ColumnStyles.Add(new(SizeType.Percent, 100));
        buttons.RowStyles.Add(new(SizeType.Absolute, 0)); buttons.RowStyles.Add(new(SizeType.Absolute, 0));
        buttons.Controls.Add(workspaceActions, 0, 0); buttons.Controls.Add(layoutActions, 0, 1);
        stack.Controls.Add(buttons, 0, 2);
        targets.Columns.Add("登録項目", 260); targets.Columns.Add("状態", 115);
        targets.OwnerDraw = true;
        targets.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        targets.DrawItem += (_, e) => e.DrawDefault = false;
        targets.DrawSubItem += (_, e) => WorkspaceStatusDrawing.Draw(targets, e, (g, bounds, row, color) =>
        {
            if (row.Tag is string target)
                targetIcons.Draw(g, bounds, workspace.TargetIcons?.GetValueOrDefault(target), ToolIcons.TargetDefault(target), color);
        });
        RefreshTargetRows();
        targets.ShowItemToolTips = true;
        targets.DoubleClick += (_, _) => { if (!busy) _ = Perform(OpenSelected); };
        var targetMenu = new ContextMenuStrip();
        targetMenu.Items.Add("開く", null, (_, _) => _ = Perform(OpenSelected));
        targetMenu.Items.Add("閉じる", null, (_, _) => _ = Perform(CloseSelected));
        targetMenu.Items.Add("登録内容を表示", null, (_, _) => { if (SelectedTarget is string target) ShowMessage(WorkspaceTargets.LaunchValue(target), "登録項目"); });
        targetMenu.Opening += (_, e) => e.Cancel = busy || SelectedTarget == null;
        targets.MouseDown += (_, e) => { if (e.Button == MouseButtons.Right) { targets.SelectedItems.Clear(); if (targets.GetItemAt(e.X,e.Y) is { } item) item.Selected = item.Focused = true; } };
        targets.ContextMenuStrip = targetMenu; targets.Disposed += (_, _) => targetMenu.Dispose();
        stack.Controls.Add(targets, 0, 3); stack.Controls.Add(itemActions, 0, 4); stack.Controls.Add(status, 0, 5); stack.Dock=DockStyle.None;stack.Location=Point.Empty;viewport.Controls.Add(stack);Controls.Add(viewport);
        NativeUi.Apply(this, palette.Dark);
        monitor.Tick += (_,_) => { if(!busy&&(CardScreen().WorkingArea!=lastArea||lastDpi!=DeviceDpi))ApplyAppearance();MonitorTargets(); };
        bannerInput.Tick += (_, _) => UpdateBannerInput();
        Shown += (_,_) => ApplyAppearance();
        FormClosed += (_,_) => Active.Remove(workspace.Id);
        ApplyAppearance();
    }
    void UpdateBannerInput()
    {
        if (!IsHandleCreated || IsDisposed) return;
        const int transparent = 0x20, layered = 0x80000;
        bool passThrough = compact && appearance.ClickThroughBanner && (ModifierKeys & Keys.Control) == 0;
        int style = GetWindowLongW(Handle,-20);
        int desired = passThrough ? style | transparent | layered : style & ~transparent;
        if (desired == style) return;
        SetWindowLongW(Handle,-20,desired);
        if (passThrough && (style & layered) == 0) SetLayeredWindowAttributes(Handle,0,(byte)Math.Round(Opacity*255),2);
    }
    void ApplyAppearance()
    {
        if(applyingAppearance||IsDisposed)return;
        applyingAppearance=true;
        try { LayoutCard(); }
        finally { applyingAppearance=false; }
    }
    void LayoutCard()
    {
        appearance = WorkspaceAppearance.Read(); TopMost = !busy && appearance.TopMost;
        var palette = new Palette();
        var style = appearance.Style(compact,palette.Int("WorkspaceOpacityPercent",96,50,100));
        Opacity = style.Opacity / 100d;
        var area = CardScreen().WorkingArea;lastArea=area;lastDpi=DeviceDpi;
        var scale = DeviceDpi / 96f;
        toggle.Text = compact ? appearance.ClickThroughBanner ? "Ctrl + 詳細 ▼" : "詳細 ▼" : "縮小 ▲";
        if (compact && appearance.ClickThroughBanner) bannerInput.Start(); else bannerInput.Stop();
        UpdateBannerInput();
        var font = new Font(style.Font,style.Size,FontStyle.Bold);
        nameLabel.Font = font; nameFont?.Dispose(); nameFont = font;
        nameLabel.ForeColor = style.Color is int color ? Color.FromArgb(color) : NativeUi.Accent(palette.Dark);
        nameLabel.BackColor = nameRow.BackColor = style.Background is int background ? Color.FromArgb(background) : NativeUi.Background(palette.Dark);
        var measured = TextRenderer.MeasureText(workspace.Name, font);
        int headerHeight = Math.Max((int)(40 * scale), Math.Max(measured.Height + (int)(12 * scale), toggle.GetPreferredSize(Size.Empty).Height + toggle.Margin.Vertical));
        viewport.SuspendLayout();
        stack.SuspendLayout();
        try
        {
            viewport.AutoScrollPosition = Point.Empty;
            viewport.AutoScrollMinSize = Size.Empty;
            viewport.AutoScroll = !compact;
            heading.Visible = buttons.Visible = targets.Visible = itemActions.Visible = status.Visible = !compact;
            stack.Location = Point.Empty;
            stack.RowStyles[1].Height = headerHeight;
            if (compact)
            {
                foreach (int row in new[] { 0, 2, 3, 4, 5 }) stack.RowStyles[row].Height = 0;
                int desired = measured.Width + toggle.GetPreferredSize(Size.Empty).Width + toggle.Margin.Horizontal + nameLabel.Margin.Horizontal + Padding.Horizontal + 12;
                ClientSize = new Size(appearance.FullWidthBanner ? area.Width : Math.Min(Math.Max((int)(220 * scale), desired), Math.Max(100, area.Width - 24)),
                    Math.Min(headerHeight + Padding.Vertical, Math.Max(40, area.Height - 24)));
                stack.Size = new Size(Math.Max(1, ClientSize.Width - Padding.Horizontal), Math.Max(1, ClientSize.Height - Padding.Vertical));
            }
            else
            {
                int width = Math.Min(Math.Max((int)(appearance.Width * scale), (int)(560 * scale)), Math.Max(100, area.Width - 24));
                int maxHeight = Math.Max(100, area.Height - 24);
                int contentWidth = Math.Max(1, width - Padding.Horizontal);
                int headingHeight = heading.GetPreferredSize(new Size(contentWidth, 0)).Height + heading.Margin.Vertical;
                int statusHeight = Math.Max((int)(64 * scale), Font.Height * 3 + status.Margin.Vertical);
                int listMinimum = Math.Max((int)(120 * scale), Font.Height * 4 + targets.Margin.Vertical);
                int MeasureActions(FlowLayoutPanel row, int available)
                {
                    var size = new Size(Math.Max(1, available - row.Margin.Horizontal), 0);
                    row.MaximumSize = size;
                    return row.GetPreferredSize(size).Height + row.Margin.Vertical;
                }
                int workspaceHeight = 0, layoutHeight = 0, itemHeight = 0;
                int MeasureFixedRows(int available)
                {
                    workspaceHeight = MeasureActions(workspaceActions, available);
                    layoutHeight = MeasureActions(layoutActions, available);
                    itemHeight = MeasureActions(itemActions, available);
                    return headingHeight + headerHeight + workspaceHeight + layoutHeight + itemHeight + statusHeight;
                }
                // Reserve the list height before fitting the card; scroll the outer host on small screens.
                int fixedHeight = MeasureFixedRows(contentWidth);
                if (fixedHeight + listMinimum + Padding.Vertical > maxHeight)
                {
                    contentWidth = Math.Max(1, contentWidth - SystemInformation.VerticalScrollBarWidth);
                    fixedHeight = MeasureFixedRows(contentWidth);
                }
                int needed = fixedHeight + listMinimum + Padding.Vertical;
                ClientSize = new Size(width, Math.Min(Math.Max((int)(appearance.Height * scale), needed), maxHeight));
                int contentHeight = Math.Max(ClientSize.Height - Padding.Vertical, fixedHeight + listMinimum);
                buttons.RowStyles[0].Height = workspaceHeight;
                buttons.RowStyles[1].Height = layoutHeight;
                stack.RowStyles[0].Height = headingHeight;
                stack.RowStyles[2].Height = workspaceHeight + layoutHeight;
                stack.RowStyles[3].Height = contentHeight - fixedHeight;
                stack.RowStyles[4].Height = itemHeight;
                stack.RowStyles[5].Height = statusHeight;
                stack.Size = new Size(contentWidth, contentHeight);
                viewport.AutoScrollMinSize = new Size(0, contentHeight);
            }
        }
        finally { viewport.ResumeLayout(true); stack.ResumeLayout(true); }
        if (compact) { PositionCard(); return; }
        targets.Columns[1].Width = Math.Max(TextRenderer.MeasureText("関連付け未承認", Font).Width, TextRenderer.MeasureText("実行要求済み", Font).Width) + 24;
        targets.Columns[0].Width = Math.Max(100, targets.ClientSize.Width - targets.Columns[1].Width - SystemInformation.VerticalScrollBarWidth - 8);
        PositionCard();
    }
    void PositionCard()
    {
        var area = CardScreen().WorkingArea;
        Location = new Point(compact && appearance.FullWidthBanner ? area.Left : appearance.Corner.EndsWith("R") ? Math.Max(area.Left,area.Right-Width-12) : area.Left+12,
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
    async Task WaitForDesktop(bool moveOwn = false)
    {
        bool moved = false;
        for (int i=0;i<40;i++)
        {
            if (WorkspaceDesktop.TryId(Handle, out var id))
            {
                if (id == desktop && WorkspaceDesktop.IsCurrent(Handle)) return;
                if (moveOwn && !moved && id != desktop && await VirtualDesktopControl.CurrentAsync() == desktop)
                { WorkspaceDesktop.MoveOwnWindow(Handle, desktop); moved = true; }
            }
            await Task.Delay(100,lifetime.Token);
        }
        throw new InvalidOperationException("仮想デスクトップへの移動を確認できませんでした。");
    }
    string? SelectedTarget => targets.SelectedItems.Count == 1 ? targets.SelectedItems[0].Tag as string : null;
    void RefreshTargetRows()
    {
        var selected = SelectedTarget;
        targetIcons.Clear();
        targets.BeginUpdate();
        try
        {
            targets.Items.Clear();
            foreach (var target in workspace.Targets)
            {
                string caption = workspace.Layout?.GetValueOrDefault(target)?.TitleHint ?? WorkspaceTargets.LaunchValue(target);
                var row = new ListViewItem([caption, "未確認"]) { Tag = target, ToolTipText = WorkspaceTargets.LaunchValue(target) };
                targets.Items.Add(row);
                if (TargetKey.Equals(target, selected)) row.Selected = true;
            }
        }
        finally { targets.EndUpdate(); }
    }

    void EditTargets()
    {
        var initial = WorkspaceStore.Read().Find(item => item.Id == workspace.Id)
            ?? throw new InvalidOperationException("ワークスペースの登録が見つかりません。");
        using var dialog = new Form { Text = $"登録項目を編集: {initial.Name}", Font = Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(800, 490), MinimumSize = new Size(430, 300), MinimizeBox = false };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        var note = NativeUi.Description(WorkspaceTargets.InputHint + "\n保存しても項目を自動で開いたり、削除した項目のウィンドウを閉じたりしません。\n" + WorkspaceTargets.CommandHint);
        grid.ClientSizeChanged += (_, _) => note.MaximumSize = new Size(Math.Max(120, grid.ClientSize.Width - 30), 0);
        var input = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Lines = initial.Targets, AccessibleName = "登録項目（1 行に 1 件）" };
        var add = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        WorkspaceTargetsView.AddButtons(dialog, add, input, (label, action) => Launcher.Button(label, action));
        var icons = initial.TargetIcons;
        add.Controls.Add(Launcher.Button("項目のアイコンを設定…", () =>
        {
            try { if (WorkspaceTargetsView.EditIcons(dialog, input.Lines, icons, owner.DarkTheme, out var next)) icons = next; }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text); }
        }));
        var cancel = Launcher.Button("キャンセル", () => dialog.DialogResult = DialogResult.Cancel);
        var save = Launcher.Button("保存", () =>
        {
            try
            {
                var next = WorkspaceTargets.Parse(input.Lines);
                var all = WorkspaceStore.Read();
                int index = all.FindIndex(item => item.Id == workspace.Id);
                if (index < 0 || !all[index].Targets.SequenceEqual(initial.Targets, TargetKey) ||
                    !WorkspaceTargets.SameIcons(all[index].TargetIcons, initial.TargetIcons))
                    throw new InvalidOperationException("登録内容が変更されました。この画面を閉じて開き直してください。");
                var updated = WorkspaceStore.WithTargets(all[index] with { TargetIcons = icons }, next);
                if (!next.SequenceEqual(initial.Targets, TargetKey) || !WorkspaceTargets.SameIcons(updated.TargetIcons, initial.TargetIcons))
                {
                    all[index] = updated;
                    WorkspaceStore.SaveAll(all);
                    workspace = updated;
                    var retained = next.ToHashSet(TargetKey);
                    foreach (var key in windows.Keys.Where(key => !retained.Contains(key)).ToArray()) windows.Remove(key);
                    foreach (var key in pending.Keys.Where(key => !retained.Contains(key)).ToArray()) pending.Remove(key);
                    closeApproved.IntersectWith(retained); explorerAutoApproved.IntersectWith(retained);
                    previouslyConfirmed.IntersectWith(retained);
                    requestedCommands.IntersectWith(retained);
                    RefreshTargetRows();
                    MonitorTargets(true);
                    owner.ReloadCatalog();
                }
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception e) { MessageBox.Show(dialog, e.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        });
        footer.Controls.AddRange([cancel, save]); dialog.CancelButton = cancel;
        grid.Controls.Add(note, 0, 0); grid.Controls.Add(input, 0, 1); grid.Controls.Add(add, 0, 2); grid.Controls.Add(footer, 0, 3);
        dialog.Controls.Add(grid); NativeUi.Apply(dialog, new Palette().Dark); NativeUi.FitToScreen(dialog, this);
        status.Text = dialog.ShowDialog(this) == DialogResult.OK ? "登録項目を保存しました。新しい項目は「開く」で実行できます。" : "登録項目は変更していません。";
    }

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
    bool FolderMatch(string target,WorkspaceDesktop.Window window,IReadOnlyDictionary<nint,string> folders)
    {
        if(WorkspaceTargets.IsCommand(target)||!folders.TryGetValue(window.Handle,out var folder)||!WorkspaceDesktop.IsFileExplorer(window))return false;
        var launch=WorkspaceTargets.LaunchValue(target);
        if(!Path.IsPathFullyQualified(launch))return false;
        var normalized=Path.TrimEndingDirectorySeparator(launch);
        return StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(folder),normalized)&&
            workspace.Targets.Count(t=>!WorkspaceTargets.IsCommand(t)&&StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(WorkspaceTargets.LaunchValue(t)),normalized))==1;
    }
    void MonitorTargets(bool force = false)
    {
        if (IsDisposed || (busy && !force)) return;
        try
        {
            if (!WorkspaceDesktop.TryId(Handle, out var actual))
            { status.Text = "デスクトップの所属を確認中…"; return; }
            if (actual != desktop)
            {
                status.Text = "カードの所属が変わりました。一覧で確認してください。";
                return;
            }
            foreach(var pair in windows.ToArray())
                if (!WorkspaceDesktop.InDesktop(pair.Value,desktop)) { windows.Remove(pair.Key); closeApproved.Remove(pair.Key); explorerAutoApproved.Remove(pair.Key); }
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
            // Auto-approve only a unique Windows File Explorer HWND with an exact registered folder.
            // Revalidate auto approvals on every scan: a navigated or ambiguous window is advisory only.
            var needsDiscovery=explorerAutoApproved.Count>0||workspace.Targets.Any(t=>!closeApproved.Contains(t));
            var folders=needsDiscovery?WorkspaceDesktop.ExplorerFolders():new Dictionary<nint,string>();
            var candidatesForFolders=needsDiscovery?WorkspaceDesktop.Windows(desktop):new List<WorkspaceDesktop.Window>();
            foreach(var key in explorerAutoApproved.ToArray())
            {
                var matches=candidatesForFolders.Where(w=>FolderMatch(key,w,folders)).Take(2).ToArray();
                if(matches.Length!=1||!windows.TryGetValue(key,out var old)||matches[0].Handle!=old.Handle)
                { explorerAutoApproved.Remove(key);closeApproved.Remove(key);windows.Remove(key); }
            }
            if(needsDiscovery)
            {
                var candidates=candidatesForFolders;
                foreach(var target in workspace.Targets.Where(t=>!closeApproved.Contains(t)&&!pending.ContainsKey(t)))
                {
                    var matches=candidates.Where(w=>FolderMatch(target,w,folders)).Take(2).ToArray();
                    if(matches.Length!=1||windows.Any(p=>p.Key!=target&&p.Value.Handle==matches[0].Handle))continue;
                    windows[target]=matches[0];closeApproved.Add(target);explorerAutoApproved.Add(target);
                }
            }
            // Exact executable or previously saved executable+title may be discovered later or opened manually.
            // These associations are advisory only: bulk shutdown never closes them without approval.
            if (workspace.Targets.Any(t=>!windows.ContainsKey(t)&&!pending.ContainsKey(t)))
            {
                var candidates = candidatesForFolders;
                var exe = candidates.ToDictionary(w=>w.Handle,WorkspaceDesktop.Executable);
                foreach(var target in workspace.Targets.Where(t=>!windows.ContainsKey(t)&&!pending.ContainsKey(t)))
                {
                    var saved = workspace.Layout?.GetValueOrDefault(target);
                    var available = candidates.Where(w=>windows.Values.All(old=>old.Handle!=w.Handle)).ToArray();
                    var exact = available.Where(w=>saved?.ExecutableHint is string executable && saved.TitleHint is string title && w.Title==title && StringComparer.OrdinalIgnoreCase.Equals(exe[w.Handle],executable)).Take(2).ToArray();
                    if (exact.Length == 1) { windows[target] = exact[0]; continue; }
                    if (WorkspaceTargets.IsCommand(target)) continue;
                    string launch = WorkspaceTargets.LaunchValue(target);
                    if (workspace.Targets.Count(t => StringComparer.OrdinalIgnoreCase.Equals(WorkspaceTargets.LaunchValue(t),launch)) > 1) continue;
                    bool isExe = Path.GetExtension(launch).Equals(".exe",StringComparison.OrdinalIgnoreCase);
                    var matches = available.Where(w => isExe && StringComparer.OrdinalIgnoreCase.Equals(exe[w.Handle],launch) ||
                        folders.TryGetValue(w.Handle,out var folder) && StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(folder),Path.TrimEndingDirectorySeparator(launch))).Take(2).ToArray();
                    if(matches.Length==1) windows[target]=matches[0];
                }
            }
            foreach(var key in windows.Keys) previouslyConfirmed.Add(key);
            foreach(ListViewItem item in targets.Items)
            {
                string target = (string)item.Tag!;
                string text = windows.ContainsKey(target) ? closeApproved.Contains(target) ? "起動中" : "関連付け未承認" : pending.ContainsKey(target) ? "起動確認中" : previouslyConfirmed.Contains(target) ? "終了" : requestedCommands.Contains(target) ? "実行要求済み" : "未確認";
                if(item.SubItems[1].Text!=text) item.SubItems[1].Text=text;
            }
        }
        catch(Exception e) { status.Text = "監視: " + e.Message; }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { bannerInput.Stop(); bannerInput.Dispose(); monitor.Stop(); monitor.Dispose(); lifetime.Cancel(); lifetime.Dispose(); nameFont?.Dispose(); targetIcons.Dispose(); }
        base.Dispose(disposing);
    }
    async Task Perform(Func<Task> action, bool requiresDesktop = true)
    {
        if (busy || IsDisposed) return;
        busy = true; buttons.Enabled = itemActions.Enabled = false; toggle.Enabled = false; TopMost = false; status.Text = "処理中…";
        try
        {
            if (requiresDesktop && !await VirtualDesktopControl.EnsureAsync()) throw new InvalidOperationException(VirtualDesktopControl.UnsupportedMessage);
            await action();
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!owner.IsDisposed) owner.RefreshWorkspaceAvailability(); if (!IsDisposed) { busy = false; buttons.Enabled = itemActions.Enabled = true; toggle.Enabled = true; TopMost = appearance.TopMost; } }
    }
    void CheckDesktop()
    {
        if (!WorkspaceDesktop.IsCurrent(Handle) || !WorkspaceDesktop.TryId(Handle, out var actual) || actual != desktop)
            throw new InvalidOperationException("元の仮想デスクトップに戻って操作してください。デスクトップを削除した場合は Win Tools を再起動してください。");
    }
    internal static Process? Launch(string target)
    {
        if (WorkspaceTargets.IsCommand(target)) return Process.Start(WorkspaceTargets.CommandStartInfo(target));
        target = WorkspaceTargets.LaunchValue(target);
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
        int commandRequests = 0;
        CheckDesktop();
        MonitorTargets(true);
        var before = WorkspaceDesktop.Windows(desktop).Select(w => w.Handle).ToHashSet();
        status.Text = "登録項目を起動中…";
        foreach (var target in selected ?? workspace.Targets)
        {
            token.ThrowIfCancellationRequested();
            CheckDesktop();
            try
            {
                if (windows.TryGetValue(target, out var existing))
                {
                    if (workspace.Layout?.GetValueOrDefault(target) is { } placement) WorkspaceDesktop.Restore(existing, desktop, placement);
                    continue;
                }
                if (pending.ContainsKey(target)) continue;
                if (WorkspaceTargets.IsCommand(target))
                {
                    // A shell may exit immediately or spawn another process. Do not infer window ownership from its PID.
                    using var command = Launch(target);
                    requestedCommands.Add(target);
                    commandRequests++;
                    if (workspace.Layout?.GetValueOrDefault(target)?.TitleHint != null) attempts.Add((target,null,0));
                    continue;
                }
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
            catch (Exception e) { failures.Add(WorkspaceTargets.FailureLabel(target) + ": " + e.Message); }
        }
        var placements = workspace.Layout == null ? new Dictionary<string, WorkspaceStore.Placement>(TargetKey) : new Dictionary<string, WorkspaceStore.Placement>(workspace.Layout, TargetKey);
        var deadline = Stopwatch.StartNew();
        while (attempts.Count > 0 && deadline.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(350, token);
            if (!WorkspaceDesktop.IsCurrent(Handle)) continue;
            var candidates = WorkspaceDesktop.Windows(desktop);
            var available = candidates.Where(w => !before.Contains(w.Handle) && windows.Values.All(old => old.Handle != w.Handle)).ToArray();
            var folders = WorkspaceDesktop.ExplorerFolders();
            for (int i = attempts.Count - 1; i >= 0; i--)
            {
                var (target, pid, started) = attempts[i];
                placements.TryGetValue(target, out var saved);
                bool uniquePid = pid.HasValue && started != 0 && attempts.Count(a => a.Pid == pid) == 1;
                var exactFolders=candidates.Where(w=>FolderMatch(target,w,folders)).Take(2).ToArray();
                bool folderMatch=exactFolders.Length==1&&available.Any(w=>w.Handle==exactFolders[0].Handle)&&windows.Values.All(w=>w.Handle!=exactFolders[0].Handle);
                var matches = folderMatch?exactFolders:available.Where(w => windows.Values.All(old => old.Handle != w.Handle) &&
                    (uniquePid && w.Pid == (uint)pid!.Value && w.Started == started ||
                     !string.IsNullOrEmpty(saved?.TitleHint) && !string.IsNullOrEmpty(saved.ExecutableHint) &&
                     w.Title == saved.TitleHint && StringComparer.OrdinalIgnoreCase.Equals(WorkspaceDesktop.Executable(w), saved.ExecutableHint))).Take(2).ToArray();
                if (matches.Length != 1) continue;
                var window = matches[0]; windows[target] = window; pending.Remove(target); attempts.RemoveAt(i);
                if(folderMatch){closeApproved.Add(target);explorerAutoApproved.Add(target);}
                else if (uniquePid && window.Pid == (uint)pid!.Value && window.Started == started) closeApproved.Add(target);
                if (saved != null)
                {
                    try { WorkspaceDesktop.Restore(window, desktop, saved); }
                    catch (Exception e) { failures.Add(target + ": " + e.Message); }
                }
            }
        }
        MonitorTargets(true);
        status.Text = $"関連付け {windows.Count}/{workspace.Targets.Length} 件。" +
            (commandRequests > 0 ? $" コマンド実行要求 {commandRequests} 件（完了・終了コードは未確認）。" : "") +
            (attempts.Count > 0 ? " 未関連付けの項目は「配置・関連付け」で指定できます。" : "");
        if (failures.Count > 0)
        {
            status.Text += $" 起動・復元エラー {failures.Count} 件。";
            if (WorkspaceDesktop.IsCurrent(Handle)) ShowMessage(string.Join("\n", failures.Take(10)), workspace.Name);
        }
    }

    void ShowMessage(string message, string title)
    {
        bool top = TopMost; TopMost = false;
        try { MessageBox.Show(this, message, title); } finally { if (!IsDisposed) TopMost = top; }
    }
    void PersistLayout(IReadOnlyDictionary<string, WorkspaceStore.Placement> captured)
    {
        if (captured.Count == 0) return;
        var all = WorkspaceStore.Read();
        int index = all.FindIndex(x => x.Id == workspace.Id);
        if (index < 0) throw new InvalidOperationException("登録が見つかりません。");
        var updated = WorkspaceStore.MergeLayout(all[index], captured);
        all[index] = updated; WorkspaceStore.SaveAll(all); workspace = updated;
    }
    WorkspaceStore.Placement CapturePlacement(WorkspaceDesktop.Window w) =>
        WorkspaceDesktop.Capture(w, desktop) with { TitleHint = w.Title, ExecutableHint = WorkspaceDesktop.Executable(w) };

    (int Saved, int Skipped, List<string> Failures) CaptureApprovedLayout()
    {
        CheckDesktop(); MonitorTargets(true);
        var captured = new Dictionary<string, WorkspaceStore.Placement>(TargetKey);
        var failures = new List<string>();
        int skipped = 0;
        var seen = new HashSet<nint>();
        foreach (var target in workspace.Targets.Distinct(TargetKey))
        {
            if (!closeApproved.Contains(target) || !windows.TryGetValue(target, out var w) || !seen.Add(w.Handle)) { skipped++; continue; }
            try { captured[target] = CapturePlacement(w); }
            catch (Exception e) { failures.Add(target + ": " + e.Message); }
        }
        PersistLayout(captured);
        return (captured.Count, skipped, failures);
    }
    void SaveApprovedLayout()
    {
        var result = CaptureApprovedLayout();
        status.Text = $"配置保存: {result.Saved} 件 / 対象外 {result.Skipped} 件 / 失敗 {result.Failures.Count} 件。未保存の項目は「配置・関連付け」で指定できます。";
        if (result.Failures.Count > 0) ShowMessage(status.Text + "\n" + string.Join("\n", result.Failures), "配置保存");
    }
    void RestoreApprovedLayout()
    {
        CheckDesktop(); MonitorTargets(true);
        int restored = 0, skipped = 0;
        var failures = new List<string>(); var seen = new HashSet<nint>();
        foreach (var target in workspace.Targets.Distinct(TargetKey))
        {
            if (!closeApproved.Contains(target) || !windows.TryGetValue(target, out var w) ||
                workspace.Layout?.GetValueOrDefault(target) is not { } saved || !seen.Add(w.Handle)) { skipped++; continue; }
            try { WorkspaceDesktop.Restore(w, desktop, saved); restored++; }
            catch (Exception e) { failures.Add(target + ": " + e.Message); }
        }
        status.Text = $"再配置要求: {restored} 件 / 対象外 {skipped} 件 / 失敗 {failures.Count} 件。未関連付けの項目は「配置・関連付け」で指定してください。";
        if (failures.Count > 0) ShowMessage(status.Text + "\n" + string.Join("\n", failures), "再配置");
    }
    void SaveLayout()
    {
        CheckDesktop();
        var candidates = WorkspaceDesktop.Windows(desktop);
        using var dialog = new Form { Text = "現在状態を保存", Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(880, 620) };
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
                var layout = workspace.Layout == null ? new Dictionary<string, WorkspaceStore.Placement>(TargetKey) : new Dictionary<string, WorkspaceStore.Placement>(workspace.Layout, TargetKey);
                if (save)
                {
                    var captured = selected.ToDictionary(pair => pair.Key, pair => CapturePlacement(pair.Value), TargetKey);
                    PersistLayout(captured);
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
                    foreach(var former in windows.Where(x=>x.Key!=target && x.Value.Handle==w.Handle).Select(x=>x.Key).ToArray()) { windows.Remove(former); closeApproved.Remove(former); explorerAutoApproved.Remove(former); }
                    windows[target] = w; closeApproved.Add(target); explorerAutoApproved.Remove(target); pending.Remove(target);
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
        using var dialog = new Form { Text = "ワークスペース一覧・管理", Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(780, 520) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent,100)); grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.Controls.Add(NativeUi.Description("登録済みワークスペースを選択してください。未起動の場合は新規デスクトップを作成します。"),0,0);
        var list = new ListBox { Dock = DockStyle.Fill };
        var all = WorkspaceStore.Read().OrderBy(w=>w.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var ids = await VirtualDesktopControl.ListAsync(); var current = await VirtualDesktopControl.CurrentAsync(); var bindings=WorkspaceStore.ReadDesktops();
        list.Items.AddRange(all.Select(w=>(object)(w.Name+(bindings.TryGetValue(w.Id,out var binding) ? binding.Desktop == Guid.Empty ? "（作成結果不明）" : ids.Contains(binding.Desktop) ? binding.Desktop==current ? "（現在）" : "（実行中）" : "（未起動）" : "（未起動）"))).ToArray());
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
        if(!stop) { await Open(owner,selected); return; }
        if(!bindings.TryGetValue(selected.Id,out var selectedBinding) || !ids.Contains(selectedBinding.Desktop)) { status.Text="選択したワークスペースは起動していません。"; return; }
        if(!Active.TryGetValue(selected.Id,out var target)) { await Open(owner,selected); if (!Active.TryGetValue(selected.Id,out target)) return; }
        if(target==this) { await StopOrRestart(false); return; }
        await VirtualDesktopControl.SwitchAsync(target.desktop);
        await target.Perform(async()=>{ await target.WaitForDesktop(); await target.StopOrRestart(false); });
    }

    async Task StopOrRestart(bool restart)
    {
        if (!(await VirtualDesktopControl.ListAsync()).Contains(desktop)) { WorkspaceMemoWindow.Suspend(workspace.Id); WorkspaceStore.BindDesktop(workspace.Id,null); allowClose = true; Close(); return; }
        CheckDesktop();
        if (!VirtualDesktopControl.WritesAllowed) throw new InvalidOperationException("変更操作は未許可です。");
        var bindings = WorkspaceStore.ReadDesktops();
        if (!bindings.TryGetValue(workspace.Id, out var binding) || binding.Desktop != desktop || bindings.Any(b => b.Key != workspace.Id && b.Value.Desktop == desktop))
            throw new InvalidOperationException("専用デスクトップの関連付けを確認できません。");
        if (!restart && (await VirtualDesktopControl.ListAsync()).Length <= 1) throw new InvalidOperationException("最後の仮想デスクトップは削除できません。");
        MonitorTargets(true);
        var tracked = windows.Where(pair => closeApproved.Contains(pair.Key)).Select(pair => pair.Value)
            .Where(w => WorkspaceDesktop.InDesktop(w, desktop)).DistinctBy(w => w.Handle).ToArray();
        string action = restart ? "再起動" : "終了";
        bool saveOnExit = WorkspaceAppearance.Read().SaveLayoutOnExit;
        string commandNote = restart && workspace.Targets.Any(WorkspaceTargets.IsCommand) ? "\n登録コマンドも再実行します。" : "";
        string saveNote = saveOnExit ? "\n終了要求の前に承認済みウィンドウの配置を保存します。" : "";
        if (MessageBox.Show(this, $"「{workspace.Name}」を{action}しますか？\n関連付け済みの {tracked.Length} 個のウィンドウに通常の終了を要求します。\n手動選択した窓、新規起動を確認できた窓、一意に一致したエクスプローラの窓が対象です。メモは保存して閉じます。終了時は仮想デスクトップも削除します。未関連付けのウィンドウは Windows により別のデスクトップに移されます。{saveNote}{commandNote}",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        CheckDesktop();
        if (saveOnExit)
        {
            var result = CaptureApprovedLayout();
            if (result.Failures.Count > 0 && MessageBox.Show(this,
                $"配置を {result.Saved} 件保存しましたが、{result.Failures.Count} 件は取得できませんでした。以前の配置は保持します。\n" +
                string.Join("\n", result.Failures.Take(10)) + "\nこのまま続行しますか？", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            CheckDesktop();
        }
        MonitorTargets(true);
        var stillApproved=windows.Where(pair=>closeApproved.Contains(pair.Key)).Select(pair=>pair.Value).ToArray();
        tracked=tracked.Where(w=>stillApproved.Any(a=>a.Handle==w.Handle&&a.Pid==w.Pid&&a.Started==w.Started)).ToArray();
        if(explorerAutoApproved.Count>0)
        {
            var folders=WorkspaceDesktop.ExplorerFolders();var candidates=WorkspaceDesktop.Windows(desktop);
            var invalid=explorerAutoApproved.Where(key=>!windows.TryGetValue(key,out var w)||!FolderMatch(key,w,folders)||candidates.Count(c=>FolderMatch(key,c,folders))!=1).ToArray();
            var unsafeHandles=invalid.Where(windows.ContainsKey).Select(key=>windows[key].Handle).ToHashSet();
            tracked=tracked.Where(w=>!unsafeHandles.Contains(w.Handle)).ToArray();
        }
        WorkspaceMemoWindow.Checkpoint(workspace.Id);
        foreach (var w in tracked) WorkspaceDesktop.RequestClose(w, desktop);
        var timer = Stopwatch.StartNew();
        var token = lifetime.Token;
        while (tracked.Any(WorkspaceDesktop.Same) && timer.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(250, token);
        if (tracked.Any(WorkspaceDesktop.Same))
            throw new InvalidOperationException("閉じていないウィンドウがあります。アプリ側の保存確認を済ませてから、もう一度実行してください。");
        windows.Clear(); closeApproved.Clear(); explorerAutoApproved.Clear(); pending.Clear(); requestedCommands.Clear();
        WorkspaceMemoWindow.Suspend(workspace.Id);
        if (restart) { await WorkspaceMemoWindow.Restore(workspace.Id,desktop); await LaunchTargets(); }
        else {
            try { await VirtualDesktopControl.RemoveAsync(desktop,origin); }
            catch { if ((await VirtualDesktopControl.ListAsync()).Contains(desktop)) await WorkspaceMemoWindow.Restore(workspace.Id,desktop); throw; }
            WorkspaceStore.BindDesktop(workspace.Id,null); allowClose = true; Close();
        }
    }
}
