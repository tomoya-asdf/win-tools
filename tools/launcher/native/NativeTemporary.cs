using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
namespace WinTools;
static class NativeTemporary
{
    internal static string ValidateFolder(string folder){if(!Path.IsPathFullyQualified(folder))throw new ArgumentException("絶対パスを指定してください。");var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));if(string.Equals(full,Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!),StringComparison.OrdinalIgnoreCase)||File.Exists(full))throw new ArgumentException("無効な保存先です。");return full;}
    static void Check(FileSystemInfo f){if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクを含む項目は処理できません: "+f.FullName);if(f is DirectoryInfo d)foreach(var c in d.EnumerateFileSystemInfos())Check(c);}
    static string Name(string original,bool directory,int sequence){var prefix="【一時保存】＜"+DateTime.Now.ToString("yyyyMMddHHmmss")+"＞"+(sequence==0?"":$"({sequence})");var ext=directory?"":Path.GetExtension(original);if(prefix.Length+original.Length<=255)return prefix+original;if(ext.Length>=255-prefix.Length)ext="";int n=255-prefix.Length-ext.Length;if(char.IsHighSurrogate(original[n-1]))n--;return prefix+original[..n]+ext;}
    static void CopyTree(DirectoryInfo source,string target){if((source.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクはコピーしません。");Directory.CreateDirectory(target);foreach(var item in source.EnumerateFileSystemInfos()){if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクはコピーしません。");var path=Path.Combine(target,item.Name);if(item is DirectoryInfo d)CopyTree(d,path);else File.Copy(item.FullName,path,false);}}
    internal static string Copy(string source,string? folder=null){var dest=ValidateFolder(folder??NativeSetup.CopyFolder());source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));bool dir=Directory.Exists(source);FileSystemInfo info=dir?new DirectoryInfo(source):new FileInfo(source);if(!info.Exists)throw new FileNotFoundException(source);if(dir&&(dest.Equals(source,StringComparison.OrdinalIgnoreCase)||dest.StartsWith(source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))throw new IOException("コピー元の配下に保存できません。");Check(info);Directory.CreateDirectory(dest);for(int i=0;;i++){var path=Path.Combine(dest,Name(info.Name,dir,i));if(File.Exists(path)||Directory.Exists(path))continue;if(!dir){File.Copy(source,path,false);return path;}var stage=Path.Combine(dest,"~"+Guid.NewGuid().ToString("N"));try{CopyTree((DirectoryInfo)info,stage);Directory.Move(stage,path);return path;}finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}}}
    internal static void Clear(string folder){folder=ValidateFolder(folder);if(!Directory.Exists(folder))return;foreach(var item in new DirectoryInfo(folder).EnumerateFileSystemInfos()){if(!Regex.IsMatch(item.Name,@"^【一時保存】＜\d{8}(?:\d{6}|_\d{6}_\d{3})?＞"))continue;Check(item);if(MessageBox.Show(item.FullName+" を削除しますか？","一時保存",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)continue;if(item is DirectoryInfo d)d.Delete(true);else item.Delete();}}
    internal static void Watch(string folder)
    {
        folder=ValidateFolder(folder);Directory.CreateDirectory(folder);
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())));
        using var mutex=new Mutex(true,"Local\\WinTools.Temporary."+key,out bool created);if(!created)return;
        using var context=new ApplicationContext();using var menu=new ContextMenuStrip();using var icon=new NotifyIcon{Icon=SystemIcons.Application,Text="WinTools Temporary Save",ContextMenuStrip=menu,Visible=true};
        menu.Items.Add(folder).Enabled=false;menu.Items.Add("Exit",null,(_,_)=>context.ExitThread());
        using var watcher=new FileSystemWatcher(folder){IncludeSubdirectories=false,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName};
        var incoming=new ConcurrentQueue<string>();var pending=new Dictionary<string,(DateTime Due,int Attempts)>(StringComparer.OrdinalIgnoreCase);
        watcher.Created+=(_,e)=>{if(incoming.Count<10000)incoming.Enqueue(e.FullPath);};
        watcher.Error+=(_,e)=>System.Diagnostics.Trace.WriteLine(e.GetException().Message);
        using var timer=new System.Windows.Forms.Timer{Interval=250};timer.Tick+=(_,_)=>{
            for(int i=0;i<300&&incoming.TryDequeue(out var path);i++)pending[path]=(DateTime.Now.AddSeconds(1),0);
            foreach(var (path,entry) in pending.ToArray()){if(entry.Due>DateTime.Now)continue;try{var name=Path.GetFileName(path);if(Regex.IsMatch(name,@"^(~|\d{3}_|【一時保存】)")){pending.Remove(path);continue;}bool dir=Directory.Exists(path);if(!dir&&!File.Exists(path)){pending.Remove(path);continue;}for(int i=0;;i++){var dst=Path.Combine(folder,Name(name,dir,i));if(File.Exists(dst)||Directory.Exists(dst))continue;if(dir)Directory.Move(path,dst);else File.Move(path,dst);break;}pending.Remove(path);}catch(Exception e){if(entry.Attempts>=4){pending.Remove(path);icon.ShowBalloonTip(3000,"一時保存",e.Message,ToolTipIcon.Warning);}else pending[path]=(DateTime.Now.AddSeconds(1),entry.Attempts+1);}}
        };watcher.EnableRaisingEvents=true;timer.Start();Application.Run(context);timer.Stop();icon.Visible=false;
    }
}
