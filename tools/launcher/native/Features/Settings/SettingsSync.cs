using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static WinTools.GitHubSettingsStore;

namespace WinTools;

static class SettingsSync
{
    internal sealed record Profile(Repository Remote, bool Automatic, Dictionary<string, string> Baseline,
        DateTimeOffset LastSync, int Version = 1);
    static string Store => Path.Combine(Program.UserDir, "SettingsSync.json");
    internal static Profile? Load()
    {
        if (!File.Exists(Store)) return null;
        var state = JsonSerializer.Deserialize<Profile>(File.ReadAllText(Store));
        if (state is not { Version: 1, Remote.Id: > 0, Baseline.Count: > 0 } ||
            state.Baseline.Keys.Any(id => !SettingsFiles.Groups.Any(g => g.Id == id)))
            throw new InvalidDataException("同期設定を読み込めません。「同期を解除」から再設定してください。");
        return state;
    }
    internal static void Forget()
    {
        File.Delete(Store);
        LastError = null;
    }
    internal static void Save(Profile profile) =>
        AtomicFile.Write(Store, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));

    internal sealed record Plan(SettingsFiles Local, Document Document, Dictionary<string, string> Baseline,
        List<string> Upload, List<string> Download);
    static string Digest(JsonObject data) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToJsonString())));

    // A common ancestor per group lets unrelated edits travel in opposite directions.
    internal static Plan Compare(string root, IEnumerable<SettingsFiles.Group> selected, Profile? profile,
        Document document, Func<SettingsFiles.Group, JsonObject, JsonObject?, bool>? useLocal)
    {
        var files = new SettingsFiles(root);
        var plan = new Plan(files, new(document.Sha, document.Groups.DeepClone().AsObject()), new(), [], []);
        foreach (var group in selected)
        {
            var local = files.Export(group);
            var previous = profile?.Baseline.GetValueOrDefault(group.Id);
            var remote = document.Groups.TryGetPropertyValue(group.Id, out var item)
                ? SettingsFiles.Validate(group, item?.AsObject() ?? throw new InvalidDataException(group.Label)) : null;
            string here = Digest(local);
            string? there = remote == null ? null : Digest(remote);
            plan.Baseline[group.Id] = here;
            if (here == there) continue;

            bool send;
            if (previous == null && remote == null) send = true;
            else if (previous != null && previous == there) send = true;
            else if (remote != null && (previous == here || previous == null && JsonNode.DeepEquals(local, group.Defaults))) send = false;
            else if (useLocal == null) throw new InvalidOperationException($"「{group.Label}」が競合しています。設定から手動で同期してください。");
            else send = useLocal(group, local, remote);
            if (send)
            {
                plan.Document.Groups[group.Id] = local;
                plan.Upload.Add(group.Label);
            }
            else
            {
                if (remote == null) throw new InvalidOperationException("GitHub 側に設定がありません。再送信するか同期を解除してください。");
                files.Import(group, remote);
                plan.Baseline[group.Id] = there!;
                plan.Download.Add(group.Label);
            }
        }
        return plan;
    }

    internal static async Task<Profile> Apply(Repository repo, bool auto, Plan plan, CancellationToken token)
    {
        plan.Local.CheckUnchanged();
        if (plan.Upload.Count != 0) await Write(repo, plan.Document, token);
        token.ThrowIfCancellationRequested();
        plan.Local.Commit();
        var profile = new Profile(repo, auto, plan.Baseline, DateTimeOffset.Now);
        Save(profile);
        return profile;
    }

    internal static bool Running { get; private set; }
    internal static bool Editing { get; set; }
    internal static string? LastError { get; private set; }
    internal static bool NeedsRestart { get; private set; }

    internal static async Task Synchronize(Launcher owner, string name, SettingsFiles.Group[] selected,
        bool auto, Form? dialog, CancellationToken token)
    {
        if (Running) throw new InvalidOperationException("同期を実行中です。");
        if (owner.HasUnsavedSettings?.Invoke() == true)
            throw new InvalidOperationException("編集中の設定を保存するか、リセットしてから同期してください。");
        if (selected.Length == 0) throw new InvalidOperationException("同期する項目を選択してください。");
        Running = true;
        try
        {
            var saved = Load();
            var account = saved?.Remote.Account ?? await Account(token);
            if (saved != null && saved.Remote.Name != name) throw new InvalidOperationException("同期先を変更するには一度解除してください。");
            bool Create() => dialog != null && MessageBox.Show(dialog,
                $"GitHub に非公開リポジトリ {account}/{name} を作成しますか？", "同期先の作成",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            var repo = await Connect(account, name, saved?.Remote.Id, Create, token);
            var document = await Read(repo, token);
            bool Resolve(SettingsFiles.Group group, JsonObject local, JsonObject? remote) =>
                SettingsSyncDialog.Resolve(dialog!, owner, group.Label, local, remote);
            var plan = Compare(Program.UserDir, selected, saved, document, dialog == null ? null : Resolve);
            static string Names(List<string> list) => list.Count == 0 ? "なし" : string.Join("、", list);
            if (dialog != null && (plan.Upload.Count != 0 || plan.Download.Count != 0))
            {
                string preview = $"同期先　{account}/{name}\n\nこの PC → GitHub\n{Names(plan.Upload)}\n\nGitHub → この PC\n{Names(plan.Download)}\n\n受信前に変更対象の既存ファイルをバックアップします。同期しますか？";
                if (MessageBox.Show(dialog, preview, "設定の同期", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) throw new OperationCanceledException();
            }
            if (owner.IsDisposed || dialog == null && !CanSync(owner))
                throw new OperationCanceledException();
            await Apply(repo, auto, plan, token);
            LastError = null;
            if (plan.Download.Count != 0)
            {
                NeedsRestart = true;
                owner.RefreshSyncedSettings();
            }
        }
        finally { Running = false; }
    }

    static bool CanSync(Launcher owner) => !Editing && !owner.Visible && GlazeSettings.Current == null &&
        owner.CanOpenPalette && !NeedsRestart && owner.HasUnsavedSettings?.Invoke() != true &&
        !Application.OpenForms.Cast<Form>().Any(f => f.Visible);

    internal static async Task Automatic(Launcher owner, NotifyIcon tray, CancellationToken token)
    {
        try
        {
            if (Running || Load() is not { Automatic: true } saved || !CanSync(owner)) return;
            var selected = SettingsFiles.Groups.Where(g => saved.Baseline.ContainsKey(g.Id)).ToArray();
            await Synchronize(owner, saved.Remote.Name, selected, true, null, token);
            if (NeedsRestart && !token.IsCancellationRequested)
                tray.ShowBalloonTip(5000, "Win Tools", "GitHub から設定を受信しました。再起動で反映します。", ToolTipIcon.Info);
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
