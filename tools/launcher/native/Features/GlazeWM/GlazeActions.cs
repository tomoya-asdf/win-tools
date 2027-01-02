using System.Runtime.InteropServices;

namespace WinTools;

sealed partial class GlazeIntegration
{
    readonly HashSet<string> pinned = [], mouseFloats = [];
    bool mouseMode;

    // Choose by stable device identity for cycling. Directional moves prefer
    // the nearest overlapping edge, then the closest diagonal in that half-plane.
    internal static GlazeWorkspace? Destination(GlazeSnapshot snapshot, GlazeWorkspace from, string direction)
    {
        var screens = snapshot.Displayed.Where(w => w.Monitor.Width > 0 && w.Monitor.Height > 0)
            .OrderBy(w => w.Monitor.MonitorKey, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Monitor.Id).ToArray();
        int index = Array.FindIndex(screens, w => w.Monitor == from.Monitor);
        if (index < 0 || screens.Length < 2) return null;
        if (direction is "next" or "prev")
            return screens[(index + (direction == "next" ? 1 : screens.Length - 1)) % screens.Length];
        bool horizontal = direction is "left" or "right";
        (double Axis, double Side, double Radius, double Span) Project(Rectangle b)
        {
            double x = b.Left + b.Width / 2d, y = b.Top + b.Height / 2d;
            return horizontal ? (x, y, b.Width / 2d, b.Height / 2d) : (y, x, b.Height / 2d, b.Width / 2d);
        }
        var a = Project(from.Monitor.Bounds);
        return screens.Where(w => w.Monitor != from.Monitor).Select(w =>
        {
            var b = Project(w.Monitor.Bounds);
            double axis = (b.Axis - a.Axis) * (direction is "left" or "up" ? -1 : 1);
            double offset = Math.Abs(a.Side - b.Side);
            double gap = offset - a.Span - b.Span;
            return new { Screen = w, Axis = axis, Overlap = gap < 0, Distance = Math.Max(0, axis - a.Radius - b.Radius) +
                2 * Math.Max(0, gap), Offset = offset };
        }).Where(s => s.Axis > 0 && (s.Overlap || s.Axis >= a.Radius))
            .OrderByDescending(s => s.Overlap).ThenBy(s => s.Distance).ThenBy(s => s.Offset)
            .Select(s => s.Screen).FirstOrDefault();
    }

    internal static bool CanMove(GlazeContainer w) =>
        w.ActiveDrag == null && w.State?.Type is "tiling" or "floating" or "fullscreen";

    static string WorkspaceArgument(string name)
    {
        if (name.Length == 0 || name.StartsWith('-') || name.Any(c => char.IsControl(c) || c is '"' or '\'' or '\\'))
            throw new InvalidOperationException("このワークスペース名は IPC で指定できません。");
        return name.Any(char.IsWhiteSpace) ? "\"" + name + "\"" : name;
    }

    async Task MonitorAction(GlazeClient client, GlazeSnapshot snapshot, GlazeWorkspace from, GlazeContainer? window, string action)
    {
        var target = Destination(snapshot, from, action.Split('-')[1]);
        if (target == null || syncConfigured && (!syncReady ||
            Target(synchronizedDesktop, target.Monitor.MonitorDevice)?.Name != target.Name ||
            Target(synchronizedDesktop, from.Monitor.MonitorDevice)?.Name != from.Name ||
            await Task.Run(WorkspaceDesktop.Current) != synchronizedDesktop)) return;
        if (action.StartsWith("focus-"))
        {
            await client.Command("focus --container-id " + target.Container.Id);
            return;
        }
        if (window == null || !CanMove(window)) return;
        // The WM migrates floating placement, DPI and fullscreen state.
        await client.Command("move --workspace " + WorkspaceArgument(target.Name), window.Id);
        var after = await client.Snapshot();
        if (!after.Displayed.Any(w => w.Container.Id == target.Container.Id && w.Windows.Any(c => c.Id == window.Id))) return;
        await client.Command("focus --container-id " + window.Id);
        nextArrange = DateTime.MinValue;
        Invalidate();
    }

    static async Task Float(GlazeClient client, GlazeContainer w, HashSet<string> changed)
    {
        await client.Command($"set-floating --centered=false --x-pos {w.X} --y-pos {w.Y} --width {w.Width}px --height {w.Height}px", w.Id);
        changed.Add(w.Id);
    }

    async Task MouseWindows(GlazeClient client, GlazeSnapshot snapshot, bool enable)
    {
        var windows = snapshot.Workspaces.SelectMany(w => w.Windows).ToArray();
        mouseFloats.IntersectWith(windows.Select(w => w.Id));
        foreach (var w in windows)
        {
            if (w.ActiveDrag != null) continue;
            if (enable && w.State?.Type == "tiling") await Float(client, w, mouseFloats);
            if (!enable && mouseFloats.Contains(w.Id) && w.State?.Type == "floating")
                await client.Command("set-tiling", w.Id);
        }
    }

    async Task ToggleMouse(GlazeClient client, GlazeSnapshot snapshot)
    {
        bool enable = !mouseMode;
        if (enable) mouseMode = true;
        await MouseWindows(client, snapshot, enable);
        mouseMode = enable;
        if (!enable) mouseFloats.Clear();
        titleAttempts.Clear();
        nextTitleCheck = nextArrange = DateTime.MinValue;
        await UpdateTitleBars(client, snapshot);
        LayoutChanged?.Invoke(mouseMode ? "マウス操作" : "タイル操作");
        Invalidate();
    }

    string? AskName(string name)
    {
        using var dialog = new Form { Text = "Win Tools | GlazeWM ワークスペース名", TopMost = true,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, ClientSize = new(386, 94) };
        var input = new TextBox { Text = name, Left = 12, Top = 12, Width = 362, MaxLength = 80 };
        var ok = new Button { Text = "変更", Left = 212, Top = 50, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "キャンセル", Left = 299, Top = 50, Height = 30, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange([input, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        owner.Theme(dialog);
        return dialog.ShowDialog() == DialogResult.OK && input.Text.Trim().Length > 0 ? input.Text.Trim() : null;
    }

    static bool ConfirmDelete(string subject) => MessageBox.Show(subject + " を削除しますか？",
        "Win Tools | GlazeWM", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    async Task WorkspaceAction(GlazeClient client, GlazeSnapshot snapshot, GlazeWorkspace workspace, string action)
    {
        if (Options.SyncDesktops && !syncConfigured)
            throw new InvalidOperationException("同期設定を確認してください。");
        if (syncConfigured)
        {
            var native = await ReadDesktops(true);
            var id = native.Current;
            if (!syncReady || id != synchronizedDesktop || !VirtualDesktopControl.WritesAllowed) return;
            if (action == "create")
            {
                var created = await VirtualDesktopControl.CreateAsync();
                await VirtualDesktopControl.SwitchAsync(created);
            }
            else if (action == "rename")
            {
                if (!VirtualDesktopControl.SupportsDesktopNames) throw new InvalidOperationException("この Windows では名前を変更できません。");
                if (AskName(await VirtualDesktopControl.NameAsync(id)) is not { } name) return;
                await VirtualDesktopControl.RenameAsync(id, name);
            }
            else
            {
                if (native.Desktops.Length < 2 || WorkspaceStore.ReadDesktops().Values.Any(r => r.Desktop == id))
                    throw new InvalidOperationException("最後のデスクトップまたは Workspace に登録済みのデスクトップは削除できません。");
                int index = Array.IndexOf(native.Desktops, id);
                if (!ConfirmDelete($"Windows デスクトップ {index + 1}（窓は隣へ移動）")) return;
                if ((await ReadDesktops(true)).Current != id || WorkspaceStore.ReadDesktops().Values.Any(r => r.Desktop == id)) return;
                await VirtualDesktopControl.RemoveAsync(id, native.Desktops[index == 0 ? 1 : index - 1]);
            }
            (latest, _) = await Synchronize(client, await client.Snapshot(), await ReadDesktops(true));
            Invalidate();
            return;
        }
        string source = ReadProfile();
        var editor = new GlazeProfile.Editor(source);
        string? caption = null;
        if (action == "rename" && (caption = AskName(workspace.Container.DisplayName ?? workspace.Name)) == null) return;
        if (action == "delete")
        {
            if (workspace.Windows.Any()) throw new InvalidOperationException("空のワークスペースだけ削除できます。");
            if (!ConfirmDelete("ワークスペース " + workspace.Name)) return;
            snapshot = await client.Snapshot();
            if (snapshot.Focused?.Container.Id != workspace.Container.Id || snapshot.Focused.Windows.Any()) return;
        }
        string key = editor.EditWorkspace(action == "create" ? null : workspace.Name, caption, snapshot.Monitors.Length);
        SaveProfile(source, editor.Save());
        WriteConfig(Options, null);
        await client.Command("wm-reload-config");
        if (action == "create") await client.Command("focus --workspace " + key);
        Invalidate();
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    async Task RunAction(GlazeClient client, string action)
    {
        if (action == "run") { OpenRun?.Invoke(); return; }
        if (action == "palette") { owner.ShowCommandPalette?.Invoke(); return; }
        if (action == "windows")
        {
            // Wait for modifiers to be released before sending Win+Tab.
            for (int i = 0; i < 100; i++)
            {
                if (GetAsyncKeyState(18) >= 0 && GetAsyncKeyState(17) >= 0 && GetAsyncKeyState(16) >= 0 &&
                    GetAsyncKeyState(91) >= 0 && GetAsyncKeyState(92) >= 0) { WorkspaceDesktop.OpenTaskView(); return; }
                await Task.Delay(15);
            }
            return;
        }
        var snapshot = await client.Snapshot();
        if (action == "mouse") { await ToggleMouse(client, snapshot); return; }
        if (snapshot.Focused is not { } workspace) return;
        if (action is "create" or "rename" or "delete")
        {
            await WorkspaceAction(client, snapshot, workspace, action);
            return;
        }
        var window = workspace.Windows.FirstOrDefault(w => w.HasFocus && (nint)w.Handle == WorkspaceDesktop.Foreground);
        if (action.StartsWith("focus-") || action.StartsWith("monitor-"))
        {
            await MonitorAction(client, snapshot, workspace, window, action);
            return;
        }
        if (window == null || window.ActiveDrag != null) return;
        if (action == "pin")
        {
            var identity = WorkspaceDesktop.Identity((nint)window.Handle);
            if (identity == null || !WorkspaceDesktop.IsVisibleRoot(identity)) return;
            if (!await VirtualDesktopControl.EnsureAsync() || !VirtualDesktopControl.WritesAllowed)
                throw new InvalidOperationException("Win+Tab の右クリックメニューから全デスクトップへの表示を切り替えてください。");
            bool active = await VirtualDesktopControl.TogglePinAsync(identity);
            if (active) pinned.Add(window.Id); else pinned.Remove(window.Id);
            observed.Remove(window.Id);
            LayoutChanged?.Invoke(active ? "全デスクトップに表示" : "ピン留め解除");
            return;
        }
        var style = Style(workspace);
        if (action.StartsWith("resize-"))
        {
            string side = action[7..];
            bool width = side is "left" or "right";
            bool positive = side is "left" or "down";
            if (window.State?.Type == "tiling" && GlazeTiling.Master(style))
            {
                if (width == (style is "left" or "right"))
                {
                    var settings = (layouts.Find(workspace, mapping)?.Tile ?? new()).Change(null);
                    var order = GlazeTiling.Order(workspace.Container, style, settings);
                    if (order.Length <= settings.Masters) return;
                    await client.Command($"resize --{(width ? "width" : "height")} {(positive == (style is "right" or "down") ? "+" : "-")}5%", order[0]);
                    var actual = await client.Snapshot();
                    var selected = actual.Displayed.FirstOrDefault(w => w.Container.Id == workspace.Container.Id);
                    if (selected != null)
                    {
                        var tile = GlazeTiling.Measure(selected.Container, style, settings);
                        layouts.Capture([selected], mapping, mapping.Count > 0 ? await NativeIds(actual) : new Dictionary<nint, Guid>(),
                            automatic: true, style: style, tile: tile);
                    }
                    return;
                }
                positive = !positive;
            }
            await client.Command($"resize --{(width ? "width" : "height")} {(positive ? "+" : "-")}5%", window.Id);
            return;
        }
        if (action is "layout-next" or "layout-prev") style = GlazeTiling.Next(style, action == "layout-next" ? 1 : -1);
        else if (action.StartsWith("masters-") || action.StartsWith("columns-"))
        {
            if (!GlazeTiling.Master(style)) style = "left";
        }
        else if (action == "reset")
        {
            if (style == "floating") return;
        }
        else if (!action.StartsWith("swap-")) return;
        await ChangeLayout(client, snapshot, workspace.Container.Id, style, true, action, window.Id);
    }
}
