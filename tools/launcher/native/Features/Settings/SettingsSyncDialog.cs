using static WinTools.GitHubSettingsStore;
using System.Text.Json.Nodes;

namespace WinTools;

static class SettingsSyncDialog
{
    internal static bool Resolve(Form parent, Launcher owner, string group, JsonObject local, JsonObject? remote)
    {
        using var dialog = new Form
        {
            Text = "同期する設定を選択　" + group, Font = parent.Font, Icon = Program.AppIcon.Value,
            ClientSize = new Size(800, 430), Padding = new Padding(12), StartPosition = FormStartPosition.CenterParent
        };
        var table = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells
        };
        table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.Columns.Add("key", "異なる項目");
        table.Columns.Add("here", "この PC");
        table.Columns.Add("there", "GitHub");
        foreach (var (key, value) in local)
            if (remote == null || !JsonNode.DeepEquals(value, remote[key]))
                table.Rows.Add(key, value?.ToString() ?? "未指定", remote == null ? "未保存" : remote[key]?.ToString() ?? "未指定");
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var cancel = Launcher.Button("同期を中止", dialog.Close);
        actions.Controls.Add(Launcher.Button("この PC の設定を使う", () => dialog.DialogResult = DialogResult.Yes));
        if (remote != null) actions.Controls.Add(Launcher.Button("GitHub の設定を使う", () => dialog.DialogResult = DialogResult.No));
        actions.Controls.Add(cancel);
        dialog.CancelButton = cancel;
        dialog.Controls.Add(table);
        dialog.Controls.Add(actions);
        NativeUi.Apply(dialog, owner.DarkTheme);
        NativeUi.FitToArea(dialog, Screen.FromControl(parent).WorkingArea);
        return dialog.ShowDialog(parent) switch
        {
            DialogResult.Yes => true, DialogResult.No => false, _ => throw new OperationCanceledException()
        };
    }

    internal static void Show(Launcher owner)
    {
        if (SettingsSync.Running)
        {
            MessageBox.Show(owner.DialogHost, "自動同期を実行中です。少し待ってから開いてください。", "設定の同期");
            return;
        }
        using var dialog = new Form
        {
            Text = "Win Tools | GitHub 設定同期", Font = owner.Font, Icon = Program.AppIcon.Value,
            ClientSize = new Size(720, 740), MinimumSize = new Size(520, 460),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false
        };
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(16)
        };
        dialog.Controls.Add(panel);
        NativeUi.ResponsiveFields(panel);
        panel.Controls.Add(NativeUi.Heading("GitHub アカウント"));
        var status = NativeUi.Description("");
        panel.Controls.Add(status);
        var auth = NativeUi.ActionRow(panel);
        var login = Launcher.Button("GitHub CLI でサインイン");
        var check = Launcher.Button("アカウントを確認");
        auth.Controls.AddRange([login, check, Launcher.Button("GitHub CLI の入手", () => Program.Open("https://cli.github.com/"))]);
        panel.Controls.Add(NativeUi.Description("GitHub CLI の画面に表示されるコードをブラウザーで入力します。\n本人の非公開リポジトリを指定してください。共同編集者も設定を閲覧・変更できるため、個人専用を推奨します。"));
        var repo = new TextBox { Width = 360, Text = DefaultRepo, AccessibleName = "リポジトリ名" };
        var address = NativeUi.ActionRow(panel);
        address.Controls.Add(new Label { Text = "リポジトリ名", AutoSize = true, Anchor = AnchorStyles.Left });
        address.Controls.Add(repo);
        panel.Controls.Add(NativeUi.Heading("この PC で同期する項目"));
        var choices = SettingsFiles.Groups.ToDictionary(group => group,
            group => new CheckBox { Text = group.Label, AutoSize = true });
        foreach (var box in choices.Values) panel.Controls.Add(box);
        panel.Controls.Add(NativeUi.Description("保存済みの設定だけを同期します。対象外にした項目も GitHub の履歴には残ります。\n履歴・検索パス・実行コマンド・認証情報・PC 固有の配置は送信しません。"));
        var auto = new CheckBox { Text = "起動後と常駐中に自動同期（画面を閉じている間、5分ごと）", AutoSize = true };
        panel.Controls.Add(auto);
        var result = NativeUi.Description("");
        panel.Controls.Add(result);
        var actions = NativeUi.ActionRow(panel);
        var sync = Launcher.Button("選択を保存して今すぐ同期");
        var pause = Launcher.Button("自動同期を停止");
        var disconnect = Launcher.Button("同期を解除");
        var close = Launcher.Button("閉じる", dialog.Close);
        actions.Controls.AddRange([sync, pause, disconnect, close]);
        var cancel = Launcher.Button("処理を中止");
        cancel.Visible = false;
        panel.Controls.Add(cancel);
        dialog.CancelButton = close;
        SettingsSync.Profile? profile = null;
        CancellationTokenSource? operation = null;
        bool restart = false;
        void RefreshState()
        {
            profile = null;
            try
            {
                profile = SettingsSync.Load();
                status.Text = profile == null ? "未接続　サインイン済みならそのまま同期できます。" :
                    $"{profile.Remote.Account}/{profile.Remote.Name}　最終同期 {profile.LastSync.LocalDateTime:g}";
                repo.Text = profile?.Remote.Name ?? DefaultRepo;
                repo.ReadOnly = profile != null;
                foreach (var (group, box) in choices) box.Checked = profile?.Baseline.ContainsKey(group.Id) ?? false;
                auto.Checked = profile?.Automatic ?? false;
                pause.Enabled = auto.Checked;
                sync.Enabled = true;
                result.Text = SettingsSync.NeedsRestart ? "受信した設定は Win Tools の再起動後に反映します。" : SettingsSync.LastError ?? "";
            }
            catch (Exception ex) { status.Text = ex.Message; sync.Enabled = pause.Enabled = false; }
        }
        async Task Run(string progress, Func<CancellationToken, Task> action)
        {
            if (operation != null) return;
            using var source = new CancellationTokenSource();
            operation = source;
            result.Text = progress;
            cancel.Visible = true;
            foreach (Control control in panel.Controls) if (control != cancel && control != result) control.Enabled = false;
            try { await action(source.Token); }
            catch (OperationCanceledException) { result.Text = "同期を中止しました。"; }
            catch (Exception e) { result.Text = e.Message; }
            finally
            {
                operation = null;
                cancel.Visible = false;
                foreach (Control control in panel.Controls) control.Enabled = true;
            }
            if (restart) dialog.Close();
        }
        async Task CheckAccount(CancellationToken token) => result.Text = "サインイン中　" + await Account(token);
        check.Click += async (_, _) => await Run("アカウントを確認しています…", CheckAccount);
        login.Click += async (_, _) => await Run("GitHub CLI の画面でサインインを完了してください。", async token =>
        {
            await Login(token);
            await CheckAccount(token);
        });
        cancel.Click += (_, _) => operation?.Cancel();
        dialog.FormClosing += (_, e) =>
        {
            if (operation != null && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; operation.Cancel(); }
        };
        sync.Click += async (_, _) => await Run("同期先を確認しています…", async token =>
        {
            var selected = choices.Where(pair => pair.Value.Checked).Select(pair => pair.Key).ToArray();
            await SettingsSync.Synchronize(owner, repo.Text.Trim(), selected, auto.Checked, dialog, token);
            RefreshState();
            result.Text = "同期が完了しました。";
            if (SettingsSync.NeedsRestart)
            {
                result.Text += "  再起動後に反映します。";
                restart = MessageBox.Show(dialog, "設定を受信しました。今すぐ Win Tools を再起動しますか？",
                    dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }
        });
        pause.Click += async (_, _) => await Run("", _ =>
        {
            if (profile != null) SettingsSync.Save(profile with { Automatic = false });
            RefreshState();
            result.Text = "自動同期を停止しました。";
            return Task.CompletedTask;
        });
        disconnect.Click += async (_, _) => await Run("", _ =>
        {
            if (MessageBox.Show(dialog, "この PC の同期を解除しますか？\n設定ファイル、GitHub 上のデータ、GitHub CLI のログインは維持されます。",
                dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                SettingsSync.Forget();
                RefreshState();
                result.Text = "同期を解除しました。";
            }
            return Task.CompletedTask;
        });
        RefreshState();
        owner.Theme(dialog);
        SettingsSync.Editing = true;
        try { dialog.ShowDialog(owner.DialogHost); }
        finally { SettingsSync.Editing = false; }
        if (restart) owner.RequestRestart();
    }
}
