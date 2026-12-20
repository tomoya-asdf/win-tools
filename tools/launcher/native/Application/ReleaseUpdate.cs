using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace WinTools;

sealed class ReleaseUpdate(Launcher owner, NotifyIcon tray, Action exit) : IDisposable
{
    const string Repository = "tomoya-asdf/win-tools";
    const string AssetName = "WinTools-win-x64.zip";
    const string LauncherName = "WinTools.Launcher.exe";
    static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version!;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    static readonly string[] Files = [LauncherName, "WinTools.Search.exe", "WinTools.Explorer.exe", "WinTools.Workspace.exe", "wintools-cli.exe", "wintools-mcp.exe", "WinTools.Builtins.json"];
    internal static IReadOnlyList<string> RequiredFiles => Array.AsReadOnly(Files);
    static readonly string[] OptionalFiles = ["Everything64.dll","LICENSE-Everything.txt"];
    const string StagingPrefix = ".wintools-update-";
    const string HelperPrefix = "WinTools.Updater-";
    static string HelperPath(string id)=>Path.Combine(Program.UserDir,HelperPrefix+id+".exe");
    readonly CancellationTokenSource stop = new();
    Release? available;
    bool busy;

    sealed record Release(string Tag, string Digest)
    {
        internal Uri Download => new($"https://github.com/{Repository}/releases/download/{Tag}/{AssetName}");
    }

    static ReleaseUpdate() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("WinTools/" + Current);

    internal async Task Check(bool interactive)
    {
        if (busy)
        {
            if (interactive) MessageBox.Show(owner.DialogHost, "アップデートを確認中です。少し待ってから再度お試しください。", "アップデートの確認");
            return;
        }
        busy = true;
        var token = stop.Token;
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
            var root = json.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            available = null;
            bool repair = !File.Exists(Path.Combine(Program.SupportDir,"WinTools.Explorer.exe")) || !File.Exists(Path.Combine(Program.SupportDir,"WinTools.Workspace.exe")) || !File.Exists(Path.Combine(Program.SupportDir,"wintools-cli.exe")) || !File.Exists(Path.Combine(Program.SupportDir,"wintools-mcp.exe"));
            if (tag.StartsWith('v') && Version.TryParse(tag[1..], out var version) &&
                (new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision)) > Current ||
                 repair && version.ToString(3) == Current.ToString(3)))
            {
                foreach (var asset in root.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() != AssetName) continue;
                    if (asset.TryGetProperty("digest", out var value) && value.GetString() is { } digest &&
                        digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length == 71)
                        available = new(tag, digest[7..]);
                    break;
                }
                if (available == null) throw new IOException("リリースの配布 ZIP または SHA-256 が見つかりません。");
            }
            if (token.IsCancellationRequested) return;
            if (interactive)
            {
                if (available == null) MessageBox.Show(owner.DialogHost, $"現在のバージョン v{Current.ToString(3)}\n最新版を使用しています。", "アップデートの確認");
                else await Offer(available, token);
            }
            else if (available != null)
                tray.ShowBalloonTip(5000, "Win Tools", available.Tag=="v"+Current.ToString(3)
                    ? "分割エクスプローラ・ワークスペース・CLI・MCP の配布ファイルを補完できます。通知領域メニューから更新してください。"
                    : $"{available.Tag} を利用できます。通知領域メニューから更新できます。", ToolTipIcon.Info);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (interactive && !token.IsCancellationRequested)
                MessageBox.Show(owner.DialogHost, e.Message, "Win Tools の更新", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { busy = false; }
    }

    async Task Offer(Release release, CancellationToken token)
    {
        string description=release.Tag=="v"+Current.ToString(3)
            ? $"現在のバージョン {release.Tag}\n分割エクスプローラ・ワークスペース・CLI・MCP の配布ファイルが不足しています。\n\n配布ファイルを補完して再起動しますか？"
            : $"現在のバージョン v{Current.ToString(3)}\n新しいバージョン {release.Tag}\n\nダウンロードして再起動しますか？";
        if (MessageBox.Show(owner.DialogHost, description,
            "Win Tools の更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        string id=Guid.NewGuid().ToString("N");
        var staging = Path.Combine(Program.Root, StagingPrefix + id);
        string helper=HelperPath(id);
        bool handedOff = false;
        try
        {
            var bin = Path.Combine(Program.Root, "bin");
            bool legacy = Program.Base.Equals(bin, StringComparison.OrdinalIgnoreCase);
            if (!Program.SupportDir.Equals(bin, StringComparison.OrdinalIgnoreCase) ||
                Environment.ProcessPath is not { } source || !Path.GetFileName(source).Equals(LauncherName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("更新するには配布 ZIP を展開し、WinTools.Launcher.exe から起動してください。");
            tray.ShowBalloonTip(5000, "Win Tools", $"{release.Tag} をダウンロードしています。", ToolTipIcon.Info);
            await Task.Run(() => Stage(release, staging, token), token);
            token.ThrowIfCancellationRequested();
            if (!owner.Enabled || owner.OwnedForms.Any(form => form.Visible))
                throw new IOException("開いているダイアログを閉じてから再度更新してください。");
            if (!owner.ReadyToCloseTools()) throw new IOException("ツールの処理を中止しています。完了後にもう一度更新してください。");
            Directory.CreateDirectory(Program.UserDir);
            File.Copy(source, helper);
            var start = new ProcessStartInfo(helper) { UseShellExecute = false };
            foreach (var arg in new[] { "--apply-update", staging, Environment.ProcessId.ToString(), release.Tag, legacy ? "bin" : "root" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("更新プログラムを起動できません。");
            handedOff = true;
            exit();
        }
        finally
        {
            if (!handedOff) { Clean(staging);TryDelete(helper); }
        }
    }

    static async Task Stage(Release release, string staging, CancellationToken token)
    {
        Directory.CreateDirectory(staging);
        var zip = Path.Combine(staging, AssetName);
        await using (var download = await Http.GetStreamAsync(release.Download, token))
        await using (var file = File.Create(zip))
            await download.CopyToAsync(file, token);
        await using (var file = File.OpenRead(zip))
        {
            if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException("配布 ZIP の SHA-256 が一致しません。");
        }
        var target = Path.Combine(staging, "bin");
        Directory.CreateDirectory(target);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var name in Files.Concat(OptionalFiles))
        {
            token.ThrowIfCancellationRequested();
            var entry = (name == LauncherName ? archive.GetEntry(name) : null) ?? archive.GetEntry("bin/" + name);
            if(entry==null){if(OptionalFiles.Contains(name))continue;throw new IOException($"配布 ZIP に {name} がありません。");}
            entry.ExtractToFile(Path.Combine(target, name));
        }
        File.Delete(zip);
    }

    internal static int Apply(string staging, int parentPid, string tag, string layout)
    {
        staging = Path.GetFullPath(staging);
        var name = Path.GetFileName(staging);
        if (!name.StartsWith(StagingPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[StagingPrefix.Length..], "N", out _) ||
            !string.Equals(Environment.ProcessPath,HelperPath(name[StagingPrefix.Length..]),StringComparison.OrdinalIgnoreCase) ||
            !tag.StartsWith('v') || !Version.TryParse(tag[1..], out _) || layout is not ("bin" or "root"))
            throw new ArgumentException("更新プログラムの引数が無効です。");

        using var parent = GetParent(parentPid);
        if (parent != null && !parent.WaitForExit(30000)) throw new IOException("Win Tools が終了しなかったため更新を中止しました。");

        var root = Path.GetDirectoryName(staging)!;
        var bin = Path.Combine(root, "bin");
        var launcherDir = layout == "bin" ? bin : root;
        var source = Path.Combine(staging, "bin");
        var backup = Path.Combine(staging, "previous-bin");
        var launcher = Path.Combine(launcherDir, LauncherName);
        using var gate = new Mutex(false, Resident.MutexName);
        try { if (!gate.WaitOne(10000)) throw new IOException("Win Tools を終了してから再度更新してください。"); }
        catch (AbandonedMutexException) { }

        ProcessStartInfo StartLauncher() => new(launcher) { UseShellExecute = false, WorkingDirectory = root };
        using var indexer = new IndexerPause(Path.Combine(bin,"WinTools.Search.exe"));
        try
        {
            if (FileVersionInfo.GetVersionInfo(Path.Combine(source, LauncherName)).ProductVersion?.Split('+')[0] != tag[1..])
                throw new IOException("配布 ZIP のバージョンがリリースと一致しません。");
            indexer.Stop();
            // The workspace host can have unsaved memo text. Ask it to flush and exit, never kill it.
            var workspaceExe=Path.Combine(bin,"WinTools.Workspace.exe");
            bool workspaceRunning=false;
            foreach(var process in Process.GetProcessesByName("WinTools.Workspace"))using(process)
                if(!process.HasExited&&string.Equals(ImagePath(process),workspaceExe,StringComparison.OrdinalIgnoreCase))workspaceRunning=true;
            if(workspaceRunning&&File.Exists(workspaceExe))
            {
                using var request=Process.Start(new ProcessStartInfo(workspaceExe,"--workspace exit"){UseShellExecute=false});
                if(request!=null&&!request.WaitForExit(6000))throw new IOException("ワークスペースを終了してから更新してください。");
                foreach(var process in Process.GetProcessesByName("WinTools.Workspace"))using(process)
                    if(!process.HasExited&&string.Equals(ImagePath(process),workspaceExe,StringComparison.OrdinalIgnoreCase)&&!process.WaitForExit(10000))throw new IOException("ワークスペースを終了してから更新してください。");
            }
            foreach(var executable in new[]{"wintools-cli.exe","wintools-mcp.exe"})
                foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
                    using(process)
                        if(!process.HasExited && string.Equals(ImagePath(process),Path.Combine(bin,executable),StringComparison.OrdinalIgnoreCase))
                            throw new IOException("CLI / MCPクライアントを終了してから更新してください。");
            CloseInstallationProcesses(launcher,Path.Combine(bin,"WinTools.Search.exe"),Path.Combine(bin,"WinTools.Explorer.exe"));
            ReplaceFiles(launcherDir, bin, source, backup);
        }
        catch (Exception e)
        {
            gate.ReleaseMutex();
            if (e is not AggregateException && File.Exists(launcher))
            {
                indexer.Resume();
                using var previous = Process.Start(StartLauncher());
                Clean(staging);
            }
            throw;
        }
        gate.ReleaseMutex();
        indexer.Resume();
        using var next = Process.Start(StartLauncher()) ?? throw new IOException($"Win Tools を再起動できません。旧版の保存先: {backup}");
        Clean(staging);
        return 0;
    }

    internal static void ReplaceFiles(string launcherDir, string bin, string source, string backup)
    {
        Directory.CreateDirectory(backup);
        foreach(string name in Files)if(!File.Exists(Path.Combine(source,name)))throw new FileNotFoundException("更新ファイルがありません。",name);
        var replaced = new Stack<(string Name, string Destination,bool Existed)>();
        try
        {
            foreach (var name in Files.Concat(OptionalFiles.Where(name=>File.Exists(Path.Combine(source,name)))))
            {
                string destination = Path.Combine(name == LauncherName ? launcherDir : bin, name);
                bool exists=File.Exists(destination);
                RetryReplace(() =>
                {
                    if(exists)File.Replace(Path.Combine(source,name),destination,Path.Combine(backup,name));
                    else File.Move(Path.Combine(source,name),destination);
                },destination);
                replaced.Push((name,destination,exists));
            }
        }
        catch (Exception updateError)
        {
            var errors = new List<Exception> { updateError };
            while (replaced.TryPop(out var file))
            {
                try { RetryReplace(()=>{if(file.Existed)File.Replace(Path.Combine(backup,file.Name),file.Destination,null);else File.Delete(file.Destination);},file.Destination); }
                catch (Exception rollbackError) { errors.Add(rollbackError); }
            }
            if (errors.Count > 1) throw new AggregateException($"更新を復元できません。旧版の保存先: {backup}", errors);
            throw;
        }
    }

    static void RetryReplace(Action action,string path)
    {
        for(int attempt=0;;attempt++)
        {
            try{action();return;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                if(attempt>=15)throw new IOException($"更新ファイルを置き換えられません: {path}\nWin Tools の別ウィンドウや検索エンジンが実行中でないか確認してください。\n{e.Message}",e);
                if(e is FileNotFoundException or DirectoryNotFoundException)throw;
                Thread.Sleep(200);
            }
        }
    }

    // Only processes executing this installation's exact binaries are affected.
    // Close standalone tool windows first, so their existing cancellation logic runs.
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool QueryFullProcessImageName(nint process,uint flags,StringBuilder path,ref uint length);
    static string? ImagePath(Process process)
    {
        using var handle=OpenProcess(0x1000,false,process.Id); // PROCESS_QUERY_LIMITED_INFORMATION
        if(handle.IsInvalid)return null;
        var path=new StringBuilder(32768);uint length=(uint)path.Capacity;
        return QueryFullProcessImageName(handle.DangerousGetHandle(),0,path,ref length)?path.ToString():null;
    }
    internal static void CloseInstallationProcesses(string launcher,string search,string? explorer=null)
    {
        void Close(string executable,bool background)
        {
            foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            using(process)
            {
                try
                {
                    if(process.Id==Environment.ProcessId||process.HasExited||
                        !string.Equals(ImagePath(process),executable,StringComparison.OrdinalIgnoreCase))continue;
                    if(!background)
                    {
                        process.CloseMainWindow();
                        if(!process.WaitForExit(5000))throw new IOException("Win Tools の別ウィンドウを閉じてから更新してください。");
                    }
                    else if(!process.WaitForExit(1200))
                    {
                        process.Kill(); // SQLite rolls back an interrupted index transaction.
                        if(!process.WaitForExit(5000))throw new IOException("検索エンジンを停止できませんでした。");
                    }
                }
                catch(InvalidOperationException) when(process.HasExited){}
                catch(System.ComponentModel.Win32Exception e) when(process.HasExited){System.Diagnostics.Trace.WriteLine(e.Message);}
                catch(System.ComponentModel.Win32Exception e){throw new IOException($"Win Tools のプロセスを停止できませんでした（PID {process.Id}）。\n{executable}\n{e.Message}",e);}
            }
        }
        Close(launcher,false);if(explorer!=null)Close(explorer,false);Close(search,true);
    }

    sealed class IndexerPause(string engine) : IDisposable
    {
        object? service,folder,task,definition,actions,action;
        bool resume;
        static void Release(object? value){if(value!=null&&Marshal.IsComObject(value))try{Marshal.ReleaseComObject(value);}catch(InvalidComObjectException){}}
        internal void Stop()
        {
            try
            {
                service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!);
                ((dynamic)service!).Connect();
                folder=((dynamic)service!).GetFolder("\\");
                using var identity=WindowsIdentity.GetCurrent();
                task=((dynamic)folder!).GetTask("WinTools-Search-"+identity.User!.Value);
                definition=((dynamic)task!).Definition;actions=((dynamic)definition!).Actions;
                if((int)((dynamic)actions!).Count!=1)return;
                action=((dynamic)actions!).Item(1);
                if(!string.Equals((string)((dynamic)action!).Path,engine,StringComparison.OrdinalIgnoreCase)||
                   !((string)((dynamic)action!).Arguments).StartsWith("loop ",StringComparison.Ordinal))return;
                if((int)((dynamic)task!).State==4){resume=true;((dynamic)task!).Stop(0);}
            }
            catch(COMException e) when((uint)e.HResult==0x80070002||(uint)e.HResult==0x8004130f){/* task not registered */}
            catch(Exception e) when(e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){System.Diagnostics.Trace.WriteLine(e.Message);}
        }
        internal void Resume()
        {
            if(!resume||task==null)return;resume=false;
            try{object? running=((dynamic)task).Run(null);Release(running);}
            catch(Exception e) when(e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){MessageBox.Show("検索の自動更新を再開できませんでした。設定から登録済みの自動更新を再実行してください。\n"+e.Message,"Win Tools の更新");}
        }
        public void Dispose(){Release(action);Release(actions);Release(definition);Release(task);Release(folder);Release(service);}
    }

    internal static void CleanOldHelpers()
    {
        try
        {
            if(!Directory.Exists(Program.UserDir))return;
            foreach(string file in Directory.EnumerateFiles(Program.UserDir,HelperPrefix+"*.exe"))
            {
                string name=Path.GetFileNameWithoutExtension(file);
                if(Guid.TryParseExact(name[HelperPrefix.Length..],"N",out _)&&DateTime.UtcNow-File.GetLastWriteTimeUtc(file)>TimeSpan.FromMinutes(1))TryDelete(file);
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void TryDelete(string file){try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}}

    static Process? GetParent(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
    }

    static void Clean(string path)
    {
        try { Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
