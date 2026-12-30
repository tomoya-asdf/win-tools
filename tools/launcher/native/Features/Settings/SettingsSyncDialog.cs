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
        table.Columns.Add("there", "同期先");
        foreach (var (key, value) in local)
            if (remote == null || !JsonNode.DeepEquals(value, remote[key]))
                table.Rows.Add(key, value?.ToString() ?? "未指定", remote == null ? "未保存" : remote[key]?.ToString() ?? "未指定");
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var cancel = Launcher.Button("同期を中止", dialog.Close);
        actions.Controls.Add(Launcher.Button("この PC の設定を使う", () => dialog.DialogResult = DialogResult.Yes));
        if (remote != null) actions.Controls.Add(Launcher.Button("同期先 の設定を使う", () => dialog.DialogResult = DialogResult.No));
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

    static void Confirm(Form parent, Launcher owner, string text, string caption)
    {
        using var form = new Form { Text = caption, Font = parent.Font, ClientSize = new(760, 540),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Padding = new(12) };
        var details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, Dock = DockStyle.Fill, Text = text.ReplaceLineEndings() };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var cancel = Launcher.Button("キャンセル", form.Close);
        bar.Controls.AddRange([cancel, Launcher.Button(caption, () => form.DialogResult = DialogResult.OK)]);
        form.CancelButton = cancel;
        form.Controls.Add(details);
        form.Controls.Add(bar);
        NativeUi.Apply(form, owner.DarkTheme);
        NativeUi.FitToArea(form, Screen.FromControl(parent).WorkingArea);
        if (form.ShowDialog(parent) != DialogResult.OK) throw new OperationCanceledException();
    }

    internal static void Preview(Form dialog, Launcher owner, SyncState state, SyncEndpoint remote, SettingsMerge.Plan plan)
    {
        static string Names(List<SettingsFiles.Group> list) => list.Count == 0 ? "なし" : string.Join("、", list.Select(g => g.Label));
        string text = $"{remote.Provider}　{remote.Account}　{remote.Name}\nプロファイル　{state.Active}　デバイス　{state.DeviceName}\n" +
            $"この PC → 同期先　{Names(plan.Upload)}\n同期先 → この PC　{Names(plan.Download)}\n" +
            "デバイス名と利用日時も記録します。変更前の共通設定をこの PC に保存します。";
        foreach (var g in plan.Upload.Union(plan.Download).Where(g => g.Catalog))
            text += $"\n\n【{g.Label}】\n起動先と削除内容を確認し、信頼できる場合のみ続行してください。\n" +
                $"この PC の変更前\n{plan.Before[g.Id]}\n同期後の一覧\n{plan.After[g.Id]}";
        Confirm(dialog, owner, text, "同期する");
    }

    internal static void Show(Launcher owner)
    {
        if (SettingsSync.Running)
        {
            MessageBox.Show(owner.DialogHost, "同期を実行中です。少し待ってから開いてください。", "設定の同期");
            return;
        }
        using var dialog = new Form
        {
            Text = "Win Tools | 設定の同期", Font = owner.Font, Icon = Program.AppIcon.Value,
            ClientSize = new(800, 710), MinimumSize = new(540, 470),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Padding = new(12)
        };
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        dialog.Controls.Add(tabs);
        dialog.Controls.Add(footer);
        NativeUi.ResponsiveFields(footer);
        FlowLayoutPanel Page(string name)
        {
            var page = new TabPage(name);
            tabs.TabPages.Add(page);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new(12) };
            page.Controls.Add(panel);
            NativeUi.ResponsiveFields(panel);
            return panel;
        }
        var connection = Page("同期先");
        var items = Page("同期する設定");
        var manage = Page("プロファイル・履歴");
        var status = NativeUi.Description("");
        connection.Controls.Add(status);
        var provider = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        provider.Items.AddRange([SyncStore.GitHub, SyncStore.Folder, SyncStore.Dav]);
        connection.Controls.Add(provider);
        var hint = NativeUi.Description("");
        var address = new TextBox { AccessibleName = "同期先" };
        var browse = Launcher.Button("同期フォルダーを選択…", () =>
        {
            using var pick = new FolderBrowserDialog();
            if (pick.ShowDialog(dialog) == DialogResult.OK) address.Text = pick.SelectedPath;
        });
        var user = new TextBox { PlaceholderText = "WebDAV ユーザー名", AccessibleName = "WebDAV ユーザー名" };
        var secret = new TextBox { UseSystemPasswordChar = true, AccessibleName = "トークンまたはパスワード" };
        connection.Controls.AddRange([hint, address, browse, user, secret]);
        var tokenHelp = Launcher.Button("GitHub でトークンを作成…", () => Program.Open("https://github.com/settings/personal-access-tokens/new"));
        connection.Controls.Add(tokenHelp);
        connection.Controls.Add(NativeUi.Heading("デバイス"));
        connection.Controls.Add(NativeUi.Description("この PC の表示名を指定します。名前と利用日時が同期先に保存されます。"));
        var device = new TextBox { MaxLength = 64, AccessibleName = "この PC の名前" };
        var devices = Launcher.Button("デバイス一覧・停止と再開…");
        connection.Controls.AddRange([device, devices]);
        var auto = new CheckBox { Text = "設定を保存したときと常駐中に自動同期する", AutoSize = true };
        connection.Controls.Add(auto);
        connection.Controls.Add(NativeUi.Description("同期先には平文の JSON が残ります。個人専用の保存先を使い、秘密情報を含めないでください。"));
        var pause = Launcher.Button("自動同期を停止");
        var disconnect = Launcher.Button("同期を解除");
        NativeUi.ActionRow(connection).Controls.AddRange([pause, disconnect]);
        items.Controls.Add(NativeUi.Heading("他の PC と共有する設定"));
        items.Controls.Add(NativeUi.Description("チェックを外した項目はこの PC の値を使います。同期先の既存データは残ります。"));
        var choices = LauncherSchema.Groups.ToDictionary(group => group, group => new CheckBox { Text = group.Label, AutoSize = true });
        NativeUi.ActionRow(items).Controls.AddRange([
            Launcher.Button("起動先を除いて選択", () =>
            {
                foreach (var (group, box) in choices) box.Checked = !group.Catalog;
            }),
            Launcher.Button("すべて外す", () =>
            {
                foreach (var box in choices.Values) box.Checked = false;
            })
        ]);
        foreach (var (group, box) in choices)
        {
            if (group.Id == "workspaces") items.Controls.Add(NativeUi.Heading("起動先を含む登録（変更時に手動確認）"));
            items.Controls.Add(box);
        }
        items.Controls.Add(NativeUi.Description("名前・パス・URL・キーワードも送信されます。コマンド、共有パス、クエリ付き URL などを含む登録は PC に残します。"));
        items.Controls.Add(NativeUi.Heading("この PC のみに保存"));
        items.Controls.Add(NativeUi.Description("メモ、配置、壁紙、個別のキー、検索パス、クリップボード、実行履歴、認証情報、MCP 権限、GlazeWM YAML"));
        SettingsFiles.Group[] Selected() => choices.Where(p => p.Value.Checked).Select(p => p.Key).ToArray();

        manage.Controls.Add(NativeUi.Heading("設定プロファイル"));
        var current = NativeUi.Description("");
        manage.Controls.Add(current);
        manage.Controls.Add(NativeUi.Description("新しい名前を入力して現在の選択項目を複製するか、保存済みの名前を選んで切り替えます。"));
        var names = new ComboBox { Width = 350, MaxLength = 64 };
        manage.Controls.Add(names);
        var create = Launcher.Button("複製して切替");
        var activate = Launcher.Button("切替");
        var delete = Launcher.Button("削除");
        NativeUi.ActionRow(manage).Controls.AddRange([create, activate, delete]);
        manage.Controls.Add(NativeUi.Heading("この PC の設定履歴"));
        manage.Controls.Add(NativeUi.Description("「同期する設定」で選択した項目を保存・復元します。復元すると自動同期を一時停止します。"));
        var history = new ListBox { Height = 190 };
        manage.Controls.Add(history);
        var save = Launcher.Button("現在の設定を記録");
        var restore = Launcher.Button("選択した履歴から復元…");
        NativeUi.ActionRow(manage).Controls.AddRange([save, restore]);

        var result = NativeUi.Description("");
        footer.Controls.Add(result);
        var actions = NativeUi.ActionRow(footer);
        var sync = Launcher.Button("選択を保存して今すぐ同期");
        var cancel = Launcher.Button("処理を中止");
        var close = Launcher.Button("閉じる", dialog.Close);
        actions.Controls.AddRange([sync, close, cancel]);
        cancel.Visible = false;
        dialog.CancelButton = close;
        SyncState state = new();
        CancellationTokenSource? operation = null;
        string Provider() => (string)provider.SelectedItem!;
        void Configure()
        {
            string kind = Provider();
            bool edit = state.Connection == null;
            address.ReadOnly = !edit;
            provider.Enabled = browse.Enabled = edit;
            user.Visible = kind == SyncStore.Dav;
            user.ReadOnly = !edit;
            secret.Visible = edit && kind is SyncStore.GitHub or SyncStore.Dav;
            secret.PlaceholderText = kind == SyncStore.Dav ? "WebDAV アプリパスワード" : "Fine-grained personal access token";
            secret.Clear();
            browse.Visible = kind == SyncStore.Folder;
            tokenHelp.Visible = kind == SyncStore.GitHub && edit;
            hint.Text = kind switch
            {
                SyncStore.Folder => "OneDrive アプリで同期している専用フォルダーを選択してください。",
                SyncStore.Dav => "WebDAV の既存フォルダー URL（HTTPS、Basic 認証、強い ETag が必要）",
                _ => "本人所有の非公開リポジトリ名。事前に作成し、対象に Contents の読み書きを許可したトークンを入力してください。"
            };
            address.Text = state.Connection?.Remote.Name ?? (kind == SyncStore.GitHub ? GitHubSettingsStore.DefaultRepo :
                kind == SyncStore.Folder ? Environment.GetEnvironmentVariable("OneDrive") ?? "" : "");
        }
        provider.SelectedIndexChanged += (_, _) => Configure();
        void RefreshState()
        {
            state = SettingsSync.Load();
            var saved = state.Connection;
            current.Text = "使用中　" + state.Active;
            status.Text = current.Text + (saved == null ? "　未接続" : $"　{saved.Remote.Account}　最終同期 {saved.LastSync.LocalDateTime:g}");
            provider.SelectedItem = saved?.Remote.Provider ?? SyncStore.GitHub;
            Configure();
            user.Text = saved?.Remote.Account ?? "";
            device.Text = state.DeviceName;
            auto.Checked = saved?.Automatic ?? false;
            devices.Enabled = disconnect.Enabled = saved != null;
            pause.Enabled = auto.Checked;
            foreach (var (g, box) in choices) box.Checked = saved?.Ancestor.ContainsKey(g.Id) ?? state.Current.Snapshot.ContainsKey(g.Id);
            names.Items.Clear();
            names.Items.AddRange(state.Profiles.Keys.ToArray());
            names.Text = state.Active;
            history.DataSource = SyncState.HistoryList(Program.UserDir, state.Active).ToList();
            result.Text = SettingsSync.LastError ?? "";
        }
        async Task Run(Func<CancellationToken, Task> action)
        {
            if (operation != null) return;
            using var source = new CancellationTokenSource();
            operation = source;
            result.Text = "処理中…";
            cancel.Visible = true;
            tabs.Enabled = sync.Enabled = close.Enabled = false;
            try
            {
                await action(source.Token);
                if (result.Text == "処理中…") result.Text = "完了しました。";
            }
            catch (OperationCanceledException) { result.Text = source.IsCancellationRequested ? "中止しました。" : "中止またはタイムアウトしました。"; }
            catch (Exception e) { result.Text = e.Message; }
            finally
            {
                operation = null;
                cancel.Visible = false;
                tabs.Enabled = sync.Enabled = close.Enabled = true;
            }
        }
        cancel.Click += (_, _) => operation?.Cancel();
        dialog.FormClosing += (_, e) =>
        {
            if (operation != null && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; operation.Cancel(); }
        };
        sync.Click += async (_, _) => await Run(async token =>
        {
            var groups = Selected();
            if (groups.Length == 0) throw new InvalidOperationException("「同期する設定」タブで項目を選択してください。");
            var remote = state.Connection?.Remote ?? new SyncEndpoint(user.Text.Trim(), address.Text.Trim(), 0,
                Provider(), Provider() is SyncStore.GitHub or SyncStore.Dav ? SyncStore.Protect(secret.Text) : null);
            await SettingsSync.Synchronize(owner, remote, groups, auto.Checked, dialog, device.Text.Trim(), token);
            RefreshState();
            result.Text = "同期が完了しました。";
        });
        void Local(Button button, Action<SyncState, SettingsFiles> edit)
        {
            button.Click += async (_, _) => await Run(_ =>
            {
                using var gate = SettingsSync.Lock();
                var local = SettingsSync.Load();
                var files = new SettingsFiles(Program.UserDir);
                edit(local, files);
                files.Commit(local);
                RefreshState();
                result.Text = "保存しました。";
                return Task.CompletedTask;
            });
        }
        Local(pause, (local, _) => local.Pause());
        Local(disconnect, (local, _) =>
        {
            Confirm(dialog, owner, "このプロファイルの接続と自動同期を解除します。\nローカル設定・履歴・同期先の内容は残ります。", "同期を解除");
            local.Update(null);
        });
        Local(save, (local, files) =>
        {
            SettingsSync.Check(owner);
            var snapshot = SyncState.Capture(files, Selected());
            local.Remember(Program.UserDir, "手動保存", snapshot);
            local.SaveActive(files, LauncherSchema.Groups, snapshot);
        });
        Local(delete, (local, _) =>
        {
            string name = names.Text.Trim();
            if (!local.Profiles.ContainsKey(name) || name == local.Active || name == SyncState.Default)
                throw new InvalidOperationException("使用中と Default 以外のプロファイルを選択してください。");
            Confirm(dialog, owner, $"「{name}」のローカルプロファイルを削除します。履歴と同期先の内容は残ります。", "削除する");
            local.Profiles.Remove(name);
        });
        Local(create, (local, files) =>
        {
            SettingsSync.Check(owner);
            string name = names.Text.Trim();
            if (name.Length is 0 or > 64 || local.Profiles.ContainsKey(name)) throw new ArgumentException("新しいプロファイル名を入力してください。");
            var snapshot = SyncState.Capture(files, Selected());
            local.SaveActive(files, LauncherSchema.Groups, snapshot);
            local.Profiles.Add(name, new(snapshot, null));
            local.Active = name;
        });
        async Task ApplySnapshot(bool switching)
        {
            SettingsSync.Check(owner);
            using var gate = SettingsSync.Lock();
            var local = SettingsSync.Load();
            var files = new SettingsFiles(Program.UserDir);
            string name = names.Text.Trim();
            JsonObject data;
            if (switching)
            {
                if (!local.Profiles.TryGetValue(name, out var profile) || local.Active == name)
                    throw new InvalidOperationException("切り替えるプロファイルを選択してください。");
                data = profile.Snapshot;
            }
            else data = (history.SelectedItem as SyncState.History)?.Data ?? throw new InvalidOperationException("履歴を選択してください。");
            var groups = (switching ? LauncherSchema.Groups : Selected()).Where(g => data.ContainsKey(g.Id)).ToArray();
            var before = SyncState.Capture(files, groups);
            if (switching) local.SaveActive(files, LauncherSchema.Groups, before);
            var after = new JsonObject();
            foreach (var g in groups)
            {
                after[g.Id] = data[g.Id]!.DeepClone();
                files.Import(g, data[g.Id]!.AsObject());
            }
            Confirm(dialog, owner, $"自動同期を停止し、次の項目を反映します。\n{string.Join("、", groups.Select(g => g.Label))}\n\n現在\n{before}\n\n変更後\n{after}",
                switching ? "切り替える" : "復元する");
            local.Remember(Program.UserDir, switching ? "切替前" : "復元前", before);
            if (switching) local.Active = name;
            local.Pause();
            files.Commit(local);
            RefreshState();
            await owner.RefreshSyncedSettings(groups);
            result.Text = "設定を反映しました。";
        }
        activate.Click += async (_, _) => await Run(_ => ApplySnapshot(true));
        restore.Click += async (_, _) => await Run(_ => ApplySnapshot(false));
        devices.Click += async (_, _) => await Run(async token =>
        {
            using var gate = SettingsSync.Lock();
            var local = SettingsSync.Load();
            var remote = await SyncStore.Connect(local.Connection!.Remote, token);
            var store = new SyncStore(remote, local.Active);
            var doc = await store.Read(token);
            var list = doc.Devices ?? [];
            var rows = list.OrderByDescending(p => p.Value.Seen).ToArray();
            using var form = new Form { Text = "デバイス管理", Font = dialog.Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new(700, 420), Padding = new(12) };
            var view = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
            foreach (var (id, info) in rows)
                view.Items.Add($"{info.Name}　{info.Seen.LocalDateTime:g}　{(info.Paused ? "停止中" : "有効")}　{id.ToString("N")[..8]}{(id == local.DeviceId ? "（この PC）" : "")}");
            var change = Launcher.Button("選択した PC の停止／再開", () => form.DialogResult = DialogResult.OK);
            change.Dock = DockStyle.Bottom;
            change.Enabled = false;
            view.SelectedIndexChanged += (_, _) => change.Enabled = view.SelectedIndex >= 0 && rows[view.SelectedIndex].Key != local.DeviceId;
            form.Controls.Add(view);
            form.Controls.Add(change);
            owner.Theme(form);
            if (form.ShowDialog(dialog) != DialogResult.OK) { result.Text = ""; return; }
            var (key, item) = rows[view.SelectedIndex];
            Confirm(dialog, owner, $"{item.Name} のこのプロファイルの同期を変更します。\n同期先のアクセス権や認証情報は変わりません。",
                item.Paused ? "再開する" : "停止する");
            list[key] = item with { Paused = !item.Paused };
            await store.Write(doc, token);
        });
        RefreshState();
        owner.Theme(dialog);
        SettingsSync.Editing = true;
        try { dialog.ShowDialog(owner.DialogHost); }
        finally { SettingsSync.Editing = false; }
    }

}
