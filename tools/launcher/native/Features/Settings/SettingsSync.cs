using System.Text.Json.Nodes;
using Group = WinTools.SettingsFiles.Group;

namespace WinTools;

static class SettingsSync
{
    static string Root => Program.UserDir;
    internal static bool Running { get; private set; }
    internal static bool Editing { get; set; }
    internal static string? LastError { get; private set; }
    internal static SyncState Load() => SyncState.Load(Root, LauncherSchema.Groups);
    internal static FileStream Lock() => SettingsFiles.Lock(Root, LauncherSchema.Groups);
    internal static bool Idle(Launcher owner) => !Editing && !owner.Visible && GlazeSettings.Current == null &&
        owner.CanOpenPalette && owner.HasUnsavedSettings?.Invoke() != true &&
        !Application.OpenForms.Cast<Form>().Any(f => f.Visible);

    internal static void Check(Launcher owner)
    {
        if (owner.HasUnsavedSettings?.Invoke() == true || GlazeSettings.Current != null)
            throw new InvalidOperationException("編集中の設定を保存するかリセットし、GlazeWM-Helper の設定画面を閉じてください。");
    }

    internal static async Task Synchronize(Launcher owner, SyncEndpoint remote, Group[] selected,
        bool auto, Form? dialog, string device, CancellationToken token)
    {
        if (Running) throw new InvalidOperationException("同期を実行中です。");
        Check(owner);
        if (selected.Length == 0) throw new InvalidOperationException("同期する項目を選択してください。");
        using var gate = Lock();
        Running = true;
        try
        {
            var state = Load();
            if (state.Connection != null && remote != state.Connection.Remote)
                throw new InvalidOperationException("同期先を変更するには一度解除してください。");
            state.DeviceName = device;
            var repo = await SyncStore.Connect(remote, token);
            bool Resolve(Group group, JsonObject local, JsonObject? other) =>
                SettingsSyncDialog.Resolve(dialog!, owner, group.Label, local, other);
            void Preview(SettingsMerge.Plan plan) => SettingsSyncDialog.Preview(dialog!, owner, state, repo, plan);
            void Ready()
            {
                if (owner.IsDisposed || dialog == null && !Idle(owner)) throw new OperationCanceledException();
                Check(owner);
            }
            var result = await SettingsMerge.Run(Root, state, repo, selected, auto,
                dialog == null ? null : Resolve, dialog == null ? null : Preview, Ready, token);
            LastError = null;
            if (result.Download.Count > 0) await owner.RefreshSyncedSettings(result.Download);
        }
        finally { Running = false; }
    }

    internal static async Task Automatic(Launcher owner, NotifyIcon tray, CancellationToken token)
    {
        try
        {
            if (Running || !Idle(owner)) return;
            var state = Load();
            if (state.Connection is not { Automatic: true } saved) return;
            var selected = LauncherSchema.Groups.Where(g => saved.Ancestor.ContainsKey(g.Id)).ToArray();
            await Synchronize(owner, saved.Remote, selected, true, null, state.DeviceName, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested && LastError != e.Message)
                tray.ShowBalloonTip(5000, "Win Tools | 設定の同期", e.Message, ToolTipIcon.Warning);
            LastError = e.Message;
        }
    }
}
