using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace WinTools;

// A narrow read-only elevated helper allows the folder log view to stay in a normal
// launcher tab. The pipe is private to the current user and exists only for the session.
sealed class FolderLogSession : IDisposable
{
    const string Prefix="WinTools.FolderLog.";
    sealed record Request(string Drive,DateTime Start,int Limit,string Term,UsnJournal.Position? Position);
    sealed record Reply(FolderChange[]? Rows,UsnJournal.Position Next,string? Error);
    readonly NamedPipeServerStream pipe;
    readonly StreamReader reader;
    readonly StreamWriter writer;
    FolderLogSession(NamedPipeServerStream pipe)
    {
        this.pipe=pipe;
        reader=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
        writer=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
    }
    internal static async Task<FolderLogSession> Connect(CancellationToken token)
    {
        string name=Prefix+Guid.NewGuid().ToString("N");
        var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
            start.ArgumentList.Add("--folder-logs-worker");start.ArgumentList.Add(name);
            using var process=Process.Start(start)??throw new IOException("フォルダログのヘルパーを起動できません。");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try{await pipe.WaitForConnectionAsync(timeout.Token);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new IOException("管理者ヘルパーと接続できませんでした。同じユーザーで昇格してください。");}
            return new(pipe);
        }
        catch{pipe.Dispose();throw;}
    }
    internal async Task<(FolderChange[] Rows,UsnJournal.Position Next)> Read(string drive,DateTime start,int limit,string term,UsnJournal.Position? position,CancellationToken token)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(new Request(drive,start,limit,term,position)).AsMemory(),token);
        string line=await reader.ReadLineAsync(token)??throw new IOException("フォルダログのヘルパーが終了しました。");
        var reply=JsonSerializer.Deserialize<Reply>(line)??throw new IOException("フォルダログの応答を確認できません。");
        if(reply.Error!=null)throw new IOException(reply.Error);
        return (reply.Rows??[],reply.Next);
    }
    internal static int Run(string name)
    {
        if(!name.StartsWith(Prefix,StringComparison.Ordinal)||!Guid.TryParseExact(name[Prefix.Length..],"N",out _)||!ToolCommandRunner.IsAdministrator())return 1;
        try{return RunAsync(name).GetAwaiter().GetResult();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or JsonException){return 1;}
    }
    static async Task<int> RunAsync(string name)
    {
        using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20)))await pipe.ConnectAsync(timeout.Token);
        using var reader=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
        using var writer=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
        Task<string?> incoming=reader.ReadLineAsync();
        while(await incoming is string line)
        {
            var request=JsonSerializer.Deserialize<Request>(line)??throw new JsonException("Invalid request");
            if(request.Limit is <1 or >100000||request.Term.Length>4096)return 1;
            using var stop=new CancellationTokenSource();
            var work=Task.Run(()=>UsnJournal.Read(request.Drive,request.Start,DateTime.MaxValue,request.Limit,request.Term,request.Position,stop.Token));
            incoming=reader.ReadLineAsync();
            if(await Task.WhenAny(work,incoming)==incoming){stop.Cancel();try{await work;}catch(Exception){}return 0;}
            Reply reply;
            try{var result=await work;reply=new(result.Rows,result.Next,null);}
            catch(Exception e){reply=new(null,default,e.Message);}
            await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
        }
        return 0;
    }
    public void Dispose(){pipe.Dispose();reader.Dispose();try{writer.Dispose();}catch(IOException){}catch(ObjectDisposedException){}}
}
