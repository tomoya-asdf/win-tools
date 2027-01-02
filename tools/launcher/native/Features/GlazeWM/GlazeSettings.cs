namespace WinTools;

static class GlazeSettings
{
    internal static Form? Current { get; private set; }
    internal static bool Busy { get; private set; }
    internal static void Show(Launcher owner)
    {
        if (Current is { IsDisposed: false } existing) { existing.Show(); existing.Activate(); return; }
        var integration = owner.Glaze ?? throw new InvalidOperationException("常駐ランチャーから起動してください。");
        var dialog = new Form
        {
            Text = "Win Tools | GlazeWM-Helper", Font = owner.Font, Icon = Program.AppIcon.Value,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(780, 640),
            MinimumSize = new Size(480, 400)
        };
        dialog.SuspendLayout();
        var tabs = new ThemedTabs { Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, Multiline = true };
        tabs.DrawItem += (_, e) => NativeUi.DrawTab(tabs, e, owner.DarkTheme);
        NativeUi.ConfigureTabMetrics(tabs, 12);
        dialog.Controls.Add(tabs);
        FlowLayoutPanel Page(string title)
        {
            var page = new TabPage(title);
            var content = new FlowLayoutPanel
            {
                Size = dialog.ClientSize, Dock = DockStyle.Fill, AutoScroll = true,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14)
            };
            content.SuspendLayout();
            page.Controls.Add(content);
            tabs.TabPages.Add(page);
            NativeUi.ResponsiveFields(content);
            return content;
        }
        var panel = Page("基本設定");
        var options = integration.Options;
        var status = NativeUi.Description(integration.Status);
        var barStatus = NativeUi.Description("");
        var compatibility = NativeUi.Description("");
        var scopes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 600 };
        status.Dock = DockStyle.Top;
        status.Padding = new Padding(12, 8, 12, 8);
        dialog.ClientSizeChanged += (_, _) => status.MaximumSize = new Size(dialog.ClientSize.Width, 0);
        status.MaximumSize = new Size(dialog.ClientSize.Width, 0);
        dialog.Controls.Add(status);
        bool busy = false;
        CheckBox Check(string caption, bool value)
        {
            var field = new CheckBox { Text = caption, Checked = value, AutoSize = true };
            panel.Controls.Add(field);
            return field;
        }
        NumericUpDown Number(string caption, int value)
        {
            var row = NativeUi.ActionRow(panel);
            row.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) });
            var field = new NumericUpDown { Minimum = 0, Maximum = 100, Value = Math.Clamp(value, 0, 100), Width = 100 };
            row.Controls.Add(field);
            return field;
        }
        void Heading(string caption) => panel.Controls.Add(NativeUi.Heading(caption));
        void Button(Control parent, string caption, Func<Task> action)
        {
            var button = Launcher.Button(caption);
            button.Click += async (_, _) =>
            {
                if (busy) return;
                busy = true; Busy = true; button.Enabled = false;
                try { await action(); }
                catch (Exception e) { if (!dialog.IsDisposed) MessageBox.Show(dialog, e.Message, dialog.Text); }
                finally { busy = false; Busy = false; if (!dialog.IsDisposed) { button.Enabled = true; Refresh(); } }
            };
            parent.Controls.Add(button);
        }

        Heading("ショートカット・除外ルール");
        var priority = Check("Windows 標準より GlazeWM のショートカットを優先する", options.PrioritizeShortcuts);
        panel.Controls.Add(NativeUi.Description("通常モードのキーを Win Tools で先に処理します。Windows の保護された操作は対象外です。"));
        var edit = NativeUi.ActionRow(panel);
        Button(edit, "キー設定", () => { GlazeEditor.Edit(owner, dialog, false); return Task.CompletedTask; });
        Button(edit, "一覧（Alt+?）", () => { integration.ShowHelp(); return Task.CompletedTask; });
        Button(edit, "除外ルール（ignore）", () => { GlazeEditor.Edit(owner, dialog, true); return Task.CompletedTask; });

        Heading("デスクトップの同期");
        var sync = Check("Windows の仮想デスクトップと GlazeWM を同期する", options.SyncDesktops);
        panel.Controls.Add(NativeUi.Description("Windows の各デスクトップに対して、接続モニターごとに GlazeWM のワークスペースを割り当てます。既定では Alt+1〜9 で切替、Alt+Shift+1〜9 で窓を移動します。"));
        var verifyRow = NativeUi.ActionRow(panel);
        Button(verifyRow, "互換性確認・試験操作の許可", async () =>
        {
            if (VirtualDesktopControl.CanTryUnknown && !VirtualDesktopControl.UnknownTrialEnabled)
                await Task.Run(VirtualDesktopControl.EnableUnknownTrial);
            if (!await VirtualDesktopControl.EnsureAsync(true))
                throw new InvalidOperationException(VirtualDesktopControl.UnsupportedMessage);
            if (VirtualDesktopControl.WritesAllowed) return;
            if (DesktopCompatibility.AllowsExperimentalWrites(VirtualDesktopControl.Profile) &&
                MessageBox.Show(dialog, "この Windows ビルドでは専用 API の変更操作が試験扱いです。現在の OS 環境で試験操作を有効にしますか？",
                    dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                if (!await Task.Run(VirtualDesktopControl.EnableExperimentalWrites))
                    throw new InvalidOperationException("仮想デスクトップの変更操作を許可できませんでした。");
                owner.RefreshWorkspaceAvailability();
            }
        });
        panel.Controls.Add(compatibility);

        var files = NativeUi.ActionRow(panel);
        Button(files, "詳細 YAML を編集", () => { integration.OpenConfig(); return Task.CompletedTask; });
        Button(files, "実行中の YAML を開く", () => { integration.OpenActiveConfig(); return Task.CompletedTask; });

        panel = Page("外観・操作");
        Heading("ウィンドウの外観・操作");
        var titles = Check("管理中のウィンドウの標準タイトルバーを非表示にする（アプリ独自のバーは対象外）", options.HideTitleBars);
        var follows = Check("マウス位置にフォーカスを追従する（画面端や窓の間の余白を除く）", options.FocusFollowsCursor);
        var border = Check("フォーカス中のウィンドウにカラー枠を表示する", options.FocusBorder);
        var inner = Number("ウィンドウ間隔 (px)", options.InnerGap);
        var outer = Number("画面端の余白 (px)", options.OuterGap);

        panel = Page("Zebar 連携");
        Heading("GlazeWM-Helperバー");
        var zebar = Check("GlazeWM-Helperバーをすべてのモニターの上端に表示する", options.ZebarEnabled);
        var taskbarRow = NativeUi.ActionRow(panel);
        taskbarRow.Controls.Add(new Label { Text = "連携中の Windows タスクバー", AutoSize = true, Anchor = AnchorStyles.Left });
        var taskbar = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
        taskbar.Items.AddRange(["自動で非表示", "常に表示", "Windows の設定を維持"]);
        taskbar.SelectedIndex = options.ZebarTaskbar switch { "AutoHide" => 0, "Show" => 1, _ => 2 };
        taskbarRow.Controls.Add(taskbar);
        taskbar.Enabled = zebar.Checked;
        zebar.CheckedChanged += (_, _) => taskbar.Enabled = zebar.Checked;
        panel.Controls.Add(barStatus);
        panel.Controls.Add(NativeUi.Description("Zebar 3.3.1 以降が必要です。初回は既存の Zebar をトレイから終了して「適用・起動」を押してください。バーの終了時は元のタスクバー設定に戻します。"));
        panel = Page("配置");
        Heading("モニター・ワークスペース別の配置");
        var autoSave = Check("配置を自動保存する", options.AutoSaveLayouts);
        var autoRestore = Check("ウィンドウの再認識時に保存済み配置を復元する", options.RestoreLayouts);
        panel.Controls.Add(scopes);
        panel.Controls.Add(NativeUi.Description("Ctrl+Space で次の配置、Ctrl+Shift+Space で前の配置へ。Alt+Shift+J/K で主窓数、Alt+Ctrl+H/L で列数を変更します。キー設定の「補助操作」で変更できます。"));
        var layoutSelector = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        layoutSelector.Items.AddRange(GlazeTiling.Styles.Values.ToArray());
        layoutSelector.SelectedIndex = 0;
        var layoutActions = NativeUi.ActionRow(panel);
        layoutActions.Controls.Add(layoutSelector);
        Button(layoutActions, "配置を設定・保存", () => integration.SetLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id,
            GlazeTiling.Styles.Keys.ElementAt(layoutSelector.SelectedIndex)));
        Button(layoutActions, "配置を保存", () => integration.SaveLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id, false));
        Button(layoutActions, "配置を復元", () => integration.SaveLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id, true));

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8) };
        dialog.Controls.Add(actions);
        Button(actions, "適用・起動", async () =>
        {
            var next = new GlazeProfile.Options(sync.Checked, autoSave.Checked, autoRestore.Checked, titles.Checked,
                follows.Checked, border.Checked, (int)inner.Value, (int)outer.Value, priority.Checked,
                zebar.Checked, taskbar.SelectedIndex switch { 0 => "AutoHide", 1 => "Show", _ => "Keep" });
            await integration.Apply(next);
        });
        Button(actions, "連携を停止", integration.Stop);
        actions.Controls.Add(Launcher.Button("閉じる", dialog.Close));

        void Refresh()
        {
            if (dialog.IsDisposed) return;
            barStatus.Text = "Zebar / " + integration.BarStatus;
            status.Text = integration.Status + (scopes.Visible ? $" / 保存済み配置 {integration.SavedLayoutCount} 件" : "");
            compatibility.Text = VirtualDesktopControl.WritesAllowed ? "Windows デスクトップ変更操作: 利用可能" : "Windows デスクトップ変更操作: 未確認または未許可";
            if (!scopes.Visible) return;
            var next = integration.Scopes();
            var previous = scopes.SelectedItem as GlazeIntegration.Scope;
            if (scopes.Items.Cast<object>().OfType<GlazeIntegration.Scope>().SequenceEqual(next)) return;
            scopes.BeginUpdate();
            try
            {
                scopes.Items.Clear();
                scopes.Items.Add("表示中の全モニター");
                scopes.Items.AddRange(next);
                scopes.SelectedIndex = previous == null ? 0 : Math.Max(0, Array.FindIndex(next, s => s.Id == previous.Id) + 1);
            }
            finally { scopes.EndUpdate(); }
        }
        var timer = new System.Windows.Forms.Timer { Interval = 700 };
        timer.Tick += (_, _) => Refresh();
        dialog.FormClosing += (_, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        dialog.Disposed += (_, _) => { timer.Dispose(); if (Current == dialog) Current = null; };
        owner.Theme(dialog);
        scopes.Items.Add("表示中の全モニター");
        scopes.SelectedIndex = 0;
        tabs.SelectedIndexChanged += (_, _) => Refresh();
        Refresh();
        dialog.ResumeLayout(true);
        foreach (TabPage page in tabs.TabPages) page.Controls[0].ResumeLayout(true);
        timer.Start();
        Current = dialog;
        dialog.Show(); dialog.Activate();
    }
}
