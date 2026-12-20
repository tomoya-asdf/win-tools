using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace WinTools;

// A single UI process owns workspace dialogs, cards and memo writes. The launcher sends
// requests rather than sharing live Forms or modifying the workspace store itself.
static class WorkspaceApplication
{
    static readonly string PipeName = GetPipeName();
    static string GetPipeName(){using var process=Process.GetCurrentProcess();return "WinTools.Workspace."+process.SessionId;}
    internal static bool IsHost { get; private set; }
    internal static string Launch(string command, string? id = null)
    {
        string executable = Path.Combine(Program.SupportDir,"WinTools.Workspace.exe");
        if(!File.Exists(executable))throw new FileNotFoundException("専用 EXE がありません。完全な配布 ZIP を展開するか、更新の確認から配布ファイルを補完してください。",executable);
        var start=new ProcessStartInfo(executable){UseShellExecute=false};
        start.ArgumentList.Add("--workspace"); start.ArgumentList.Add(command);
        if(id!=null) start.ArgumentList.Add(id);
        using var process=Process.Start(start)??throw new IOException("ワークスペースを起動できません。");
        return "Launched";
    }
    internal static int Run(string command, string? id)
    {
        if(command is not ("manage" or "run" or "capture" or "restore" or "exit") || (command=="run"&&!Guid.TryParse(id,out _))) throw new ArgumentException("無効なワークスペース要求です。");
        string request=command+(id==null?"":" "+id);
        using var mutex=new Mutex(false,@"Local\WinTools.Workspace.Host");
        bool acquired;
        try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
        if(!acquired)
        {
            using var client=new NamedPipeClientStream(".",PipeName,PipeDirection.Out);
            client.Connect(5000);
            using var writer=new StreamWriter(client,new UTF8Encoding(false)){AutoFlush=true};writer.WriteLine(request);
            return 0;
        }
        if(command=="exit"){mutex.ReleaseMutex();return 0;}
        try { IsHost=true; return Host(request); }
        finally { IsHost=false; mutex.ReleaseMutex(); }
    }
    static int Host(string initial)
    {
        using var owner=new Launcher();
        _=owner.Handle; // hidden owner, on the same STA thread as the workspace windows
        using var context=new ApplicationContext();
        using var stop=new CancellationTokenSource();
        using var menu=new ContextMenuStrip();
        using var tray=new NotifyIcon{Icon=Program.AppIcon.Value,Text="Win Tools ワークスペース",ContextMenuStrip=menu,Visible=true};
        var pending=new Queue<string>(); bool busy=false;
        async void Dispatch(string request)
        {
            pending.Enqueue(request);if(busy)return;busy=true;
            try
            {
                while(pending.Count>0&&!stop.IsCancellationRequested)
                {
                    var args=pending.Dequeue().Split(' ',2);
                    try
                    {
                        if(args[0] is "manage" or "capture" or "run")
                        {
                            // Dialog owners must be on the desktop from which the request is made.
                            try{if(!WorkspaceDesktop.IsCurrent(owner.Handle))WorkspaceDesktop.MoveOwnWindow(owner.Handle,WorkspaceDesktop.Current());}
                            catch(Exception e){Trace.WriteLine(e.Message);}
                        }
                        switch(args[0])
                        {
                            case "manage": await Workspaces.Manage(owner);break;
                            case "capture": WorkspaceCapture.Show(owner);break;
                            case "run" when args.Length==2&&Guid.TryParse(args[1],out _): await Workspaces.Run(owner,args[1]);break;
                            case "exit": if(WorkspaceMemoWindow.PrepareExit()){stop.Cancel();context.ExitThread();}break;
                        }
                    }
                    catch(Exception e){MessageBox.Show(e.Message,"作業ワークスペース",MessageBoxButtons.OK,MessageBoxIcon.Error);}
                }
            }
            finally{busy=false;}
        }
        menu.Items.Add("管理",null,(_,_)=>Dispatch("manage"));
        menu.Items.Add("終了（メモを保存）",null,(_,_)=>Dispatch("exit"));
        tray.DoubleClick+=(_,_)=>Dispatch("manage");
        var server=Task.Run(async()=>{
            while(!stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe=new NamedPipeServerStream(PipeName,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(stop.Token);
                    using var reader=new StreamReader(pipe,Encoding.UTF8);
                    var line=await reader.ReadLineAsync(stop.Token);
                    if(line!=null&&line.Length<=64&&!owner.IsDisposed)owner.BeginInvoke((Action)(()=>Dispatch(line)));
                }
                catch(OperationCanceledException){break;}
                catch(Exception e){Trace.WriteLine(e.Message);if(!stop.IsCancellationRequested)await Task.Delay(100);}
            }
        });
        owner.BeginInvoke((Action)(()=>{try{WorkspaceMemoWindow.Restore();}catch(Exception e){Trace.WriteLine(e.Message);}Dispatch(initial);}));
        try{Application.Run(context);return 0;}
        finally{tray.Visible=false;stop.Cancel();WorkspaceCard.DisposeAll();server.GetAwaiter().GetResult();}
    }
}
