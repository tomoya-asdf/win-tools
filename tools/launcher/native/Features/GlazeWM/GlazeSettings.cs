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
            Text = "Win Tools | GlazeWM", Font = owner.Font, Icon = Program.AppIcon.Value,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(780, 640),
            MinimumSize = new Size(480, 400)
        };
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(14)
        };
        dialog.Controls.Add(panel);
        NativeUi.ResponsiveFields(panel);
        var options = integration.Options;
        var status = NativeUi.Description(integration.Status);
        var compatibility = NativeUi.Description("");
        var scopes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 600 };
        panel.Controls.Add(status);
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

        Heading("ウィンドウの外観・操作");
        var titles = Check("管理中のウィンドウの標準タイトルバーを非表示にする（アプリ独自のバーは対象外）", options.HideTitleBars);
        var follows = Check("マウス位置にフォーカスを追従する（画面端や窓の間の余白を除く）", options.FocusFollowsCursor);
        var border = Check("フォーカス中のウィンドウにカラー枠を表示する", options.FocusBorder);
        var inner = Number("ウィンドウ間隔 (px)", options.InnerGap);
        var outer = Number("画面端の余白 (px)", options.OuterGap);
        panel.Controls.Add(NativeUi.Description("Alt+左ドラッグで窓を移動、Alt+右ドラッグでサイズ調整。タイル窓は移動開始時にフロートになります。"));

        Heading("モニター・ワークスペース別の配置");
        var autoSave = Check("配置を自動保存する", options.AutoSaveLayouts);
        var autoRestore = Check("ウィンドウの再認識時に保存済み配置を復元する", options.RestoreLayouts);
        panel.Controls.Add(scopes);
        panel.Controls.Add(NativeUi.Description("主窓の配置は窓が増減しても維持します。Ctrl+Space で次へ、Alt+Shift+Space で前へ。現在の配置は通知領域の Win Tools メニューでも確認できます。"));
        var layoutSelector = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        layoutSelector.Items.AddRange(GlazeTiling.Styles.Values.ToArray());
        layoutSelector.SelectedIndex = 0;
        var layoutActions = NativeUi.ActionRow(panel);
        layoutActions.Controls.Add(layoutSelector);
        Button(layoutActions, "配置を設定・保存", () => integration.SetLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id,
            GlazeTiling.Styles.Keys.ElementAt(layoutSelector.SelectedIndex)));
        Button(layoutActions, "配置を保存", () => integration.SaveLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id, false));
        Button(layoutActions, "配置を復元", () => integration.SaveLayout((scopes.SelectedItem as GlazeIntegration.Scope)?.Id, true));

        Heading("設定・起動");
        var actions = NativeUi.ActionRow(panel);
        Button(actions, "適用・起動", async () =>
        {
            var next = new GlazeProfile.Options(sync.Checked, autoSave.Checked, autoRestore.Checked, titles.Checked,
                follows.Checked, border.Checked, (int)inner.Value, (int)outer.Value, priority.Checked);
            await integration.Apply(next);
        });
        Button(actions, "連携を停止", integration.Stop);
        Button(actions, "詳細 YAML を編集", () => { integration.OpenConfig(); return Task.CompletedTask; });
        Button(actions, "実行中の YAML を開く", () => { integration.OpenActiveConfig(); return Task.CompletedTask; });
        actions.Controls.Add(Launcher.Button("閉じる", dialog.Close));

        void Refresh()
        {
            if (dialog.IsDisposed) return;
            status.Text = integration.Status + $" / 保存済み配置 {integration.SavedLayoutCount} 件";
            compatibility.Text = VirtualDesktopControl.WritesAllowed ? "Windows デスクトップ変更操作: 利用可能" : "Windows デスクトップ変更操作: 未確認または未許可";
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
        Refresh(); if (scopes.Items.Count == 0) { scopes.Items.Add("表示中の全モニター"); scopes.SelectedIndex = 0; }
        timer.Start();
        Current = dialog;
        dialog.Show(); dialog.Activate();
    }
}
