namespace WinTools;

static class DesktopManagement
{
    sealed record Item(Guid Id, string Name, int Index, bool Current)
    { public override string ToString() => $"{Index + 1}: {Name} {(Current ? "(現在)" : "")}  [{Id}]"; }
    internal static Task<bool> Show(Form owner)
    {
        using var dialog = new Form { Text = "仮想デスクトップ・ウィンドウ管理", Font = owner.Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(960, 640), MinimumSize = new Size(600, 400) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        grid.RowStyles.Add(new(SizeType.Percent, 40)); grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Percent, 60)); grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.Absolute, 72));
        var desktops = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        var windows = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, DisplayMember = nameof(WorkspaceDesktop.Window.Caption) };
        var name = new TextBox { Width = 190, PlaceholderText = "デスクトップ名" };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        var windowActions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        var status = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
        var mutation = new List<Button>();
        bool busy = false, available = false, allWindows = false;
        Item Selected() => desktops.SelectedItem as Item ?? throw new InvalidOperationException("デスクトップを選択してください。");
        async Task Refresh()
        {
            var prior = (desktops.SelectedItem as Item)?.Id;
            desktops.Items.Clear(); available = await VirtualDesktopControl.EnsureAsync();
            if (available)
            {
                var ids = await VirtualDesktopControl.ListAsync(); var current = await VirtualDesktopControl.CurrentAsync();
                for (int i = 0; i < ids.Length; i++)
                {
                    string label;
                    try { label = await VirtualDesktopControl.NameAsync(ids[i]); }
                    catch (Exception) { label = "名称未確認"; if (!VirtualDesktopControl.IsSupported) { available = false; break; } }
                    desktops.Items.Add(new Item(ids[i], label, i, ids[i] == current));
                }
                if (desktops.Items.Count > 0) desktops.SelectedIndex = Math.Max(0, desktops.Items.Cast<Item>().ToList().FindIndex(d => d.Id == (prior ?? current)));
            }
            RefreshWindows();
            status.Text = VirtualDesktopControl.Diagnostics;
        }
        void RefreshWindows()
        {
            windows.Items.Clear();
            Guid? id = allWindows ? null : (desktops.SelectedItem as Item)?.Id;
            windows.Items.AddRange(WorkspaceDesktop.Windows(id).Cast<object>().ToArray());
        }
        async Task Run(Func<Task> action)
        {
            if (busy) return; busy = true; actions.Enabled = windowActions.Enabled = desktops.Enabled = windows.Enabled = false;
            try { await action(); }
            catch (Exception e) { if (!dialog.IsDisposed) status.Text = e.Message + "\r\n" + VirtualDesktopControl.Diagnostics; }
            finally { busy = false; if (!dialog.IsDisposed) { actions.Enabled = windowActions.Enabled = desktops.Enabled = windows.Enabled = true; foreach (var button in mutation) button.Enabled = available && VirtualDesktopControl.IsSupported && VirtualDesktopControl.WritesAllowed; } }
        }
        void Add(FlowLayoutPanel panel, string title, Func<Task> action, bool write = false)
        {
            var button = Launcher.Button(title, () => _ = Run(action)); panel.Controls.Add(button); if (write) mutation.Add(button);
        }
        bool Confirm(string message) => MessageBox.Show(dialog, message, dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        actions.Controls.Add(name);
        Add(actions, "再取得", Refresh);
        Add(actions, "再判定", async () => { await VirtualDesktopControl.EnsureAsync(true); await Refresh(); });
        if (VirtualDesktopControl.CanTryUnknown)
            Add(actions, "未登録ビルドを試験", async () =>
            {
                if (!Confirm("未登録の Windows ビルドに既存の Modern ABI を試します。読み取りでも ABI が異なると Explorer の異常や意図しない動作が起こり得ます。作業を保存し、テスト用環境で実行してください。試験しますか？")) return;
                if (!await Task.Run(VirtualDesktopControl.EnableUnknownTrial)) throw new InvalidOperationException("読み取りの互換性を確認できません。診断を確認してください。");
                await Refresh();
            });
        if (DesktopCompatibility.AllowsExperimentalWrites(VirtualDesktopControl.Profile) || VirtualDesktopControl.CanTryUnknown)
        {
            Add(actions, "試験操作を許可", async () =>
            {
                if (!await VirtualDesktopControl.EnsureAsync()) throw new InvalidOperationException("先に読み取りの互換性を確認してください。");
                if (!Confirm("非公開 API の変更操作は未検証のものも含みます。読み取りの成功は安全性を保証しません。許可は同一 OS・シェル・ABI 環境でのみ保存します。試験操作を許可しますか？")) return;
                if (!await Task.Run(VirtualDesktopControl.EnableExperimentalWrites)) throw new InvalidOperationException("互換性を確認できません。");
                await Refresh();
            });
            Add(actions, "試験許可を解除", async () => { await Task.Run(VirtualDesktopControl.DisableTrial); await Refresh(); });
        }
        Add(actions, "作成", async () => { var id = await VirtualDesktopControl.CreateAsync(); if (!string.IsNullOrWhiteSpace(name.Text)) await VirtualDesktopControl.RenameAsync(id, name.Text.Trim()); await Refresh(); }, true);
        Add(actions, "切替", async () =>
        {
            var id = Selected().Id;
            await VirtualDesktopControl.SwitchAsync(id);
            // The modal belongs to the old desktop. Close it instead of leaving the owner blocked behind it.
            busy = false; dialog.DialogResult = DialogResult.OK; dialog.Close();
        }, true);
        Add(actions, "名称変更", async () => { if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("名前を入力してください。"); await VirtualDesktopControl.RenameAsync(Selected().Id, name.Text.Trim()); await Refresh(); }, true);
        Add(actions, "←", async () => { var d = Selected(); if (d.Index > 0) await VirtualDesktopControl.ReorderAsync(d.Id, d.Index - 1); await Refresh(); }, true);
        Add(actions, "→", async () => { var d = Selected(); if (d.Index + 1 < desktops.Items.Count) await VirtualDesktopControl.ReorderAsync(d.Id, d.Index + 1); await Refresh(); }, true);
        Add(actions, "削除", async () => { var d = Selected(); if (Workspaces.ReadDesktops().Values.Any(b => b.Desktop == d.Id)) throw new InvalidOperationException("関連するワークスペースから終了してください。"); if (desktops.Items.Count > 1 && Confirm("選択したデスクトップを削除します。ウィンドウは別のデスクトップへ移ります。")) { await VirtualDesktopControl.RemoveAsync(d.Id, Guid.Empty); await Refresh(); } }, true);
        var showAll = new CheckBox { Text = "全ウィンドウ", AutoSize = true }; showAll.CheckedChanged += (_, _) => { allWindows = showAll.Checked; if (!busy) RefreshWindows(); }; windowActions.Controls.Add(showAll);
        Add(windowActions, "選択デスクトップへ移動", async () => { if (windows.SelectedItem is not WorkspaceDesktop.Window w) throw new InvalidOperationException("ウィンドウを選択してください。"); var d = Selected(); if (Confirm("選択したウィンドウを移動しますか？")) { await VirtualDesktopControl.MoveAsync(w, d.Id); await Refresh(); } }, true);
        Add(windowActions, "診断保存", () =>
        {
            using var picker = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "desktop-diagnostics.txt" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) File.WriteAllText(picker.FileName, VirtualDesktopControl.Diagnostics);
            return Task.CompletedTask;
        });
        Add(windowActions, "診断コピー", () => { Clipboard.SetText(VirtualDesktopControl.Diagnostics); return Task.CompletedTask; });
        desktops.SelectedIndexChanged += (_, _) => { if (!busy) RefreshWindows(); };
        grid.Controls.Add(desktops, 0, 0); grid.Controls.Add(actions, 0, 1); grid.Controls.Add(windows, 0, 2); grid.Controls.Add(windowActions, 0, 3); grid.Controls.Add(status, 0, 4); dialog.Controls.Add(grid);
        NativeUi.Apply(dialog, new Palette().Dark); NativeUi.FitToScreen(dialog, owner);
        dialog.Shown += async (_, _) => await Run(Refresh);
        dialog.FormClosing += (_, e) => { if (busy) e.Cancel = true; };
        bool top = owner.TopMost; owner.TopMost = false;
        try { return Task.FromResult(dialog.ShowDialog(owner) == DialogResult.OK); } finally { if (!owner.IsDisposed) owner.TopMost = top; }
    }
}
