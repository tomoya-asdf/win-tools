namespace WinTools;
static class NativeTemporary
{
    internal static string ValidateFolder(string folder){if(!Path.IsPathFullyQualified(folder))throw new ArgumentException("絶対パスを指定してください。");var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));if(string.Equals(full,Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!),StringComparison.OrdinalIgnoreCase)||File.Exists(full))throw new ArgumentException("無効な保存先です。");return full;}
    static void Check(FileSystemInfo f){if((f.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクを含む項目は処理できません: "+f.FullName);if(f is DirectoryInfo d)foreach(var c in d.EnumerateFileSystemInfos())Check(c);}
    static string Name(string original,bool directory,int sequence){var prefix="【一時保存】＜"+DateTime.Now.ToString("yyyyMMddHHmmss")+"＞"+(sequence==0?"":$"({sequence})");var ext=directory?"":Path.GetExtension(original);if(prefix.Length+original.Length<=255)return prefix+original;if(ext.Length>=255-prefix.Length)ext="";int n=255-prefix.Length-ext.Length;if(char.IsHighSurrogate(original[n-1]))n--;return prefix+original[..n]+ext;}
    static void CopyTree(DirectoryInfo source,string target){if((source.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクはコピーしません。");Directory.CreateDirectory(target);foreach(var item in source.EnumerateFileSystemInfos()){if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("リンクはコピーしません。");var path=Path.Combine(target,item.Name);if(item is DirectoryInfo d)CopyTree(d,path);else File.Copy(item.FullName,path,false);}}
    internal static string Copy(string source,string? folder=null){var dest=ValidateFolder(folder??NativeSetup.CopyFolder());source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));bool dir=Directory.Exists(source);FileSystemInfo info=dir?new DirectoryInfo(source):new FileInfo(source);if(!info.Exists)throw new FileNotFoundException(source);if(dir&&(dest.Equals(source,StringComparison.OrdinalIgnoreCase)||dest.StartsWith(source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))throw new IOException("コピー元の配下に保存できません。");Check(info);Directory.CreateDirectory(dest);for(int i=0;;i++){var path=Path.Combine(dest,Name(info.Name,dir,i));if(File.Exists(path)||Directory.Exists(path))continue;if(!dir){File.Copy(source,path,false);return path;}var stage=Path.Combine(dest,"~"+Guid.NewGuid().ToString("N"));try{CopyTree((DirectoryInfo)info,stage);Directory.Move(stage,path);return path;}finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}}}

    static void CheckAncestors(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("リンクを経由する保存先は処理できません: " + dir.FullName);
    }

    internal static bool Clear(string folder, IWin32Window? owner = null)
    {
        folder = ValidateFolder(folder);
        var configured = ValidateFolder(NativeSetup.CopyFolder());
        if (!folder.Equals(configured, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("セットアップで登録した一時保存フォルダのみ空にできます。");
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        if (drive.DriveType != DriveType.Fixed || folder.StartsWith(@"\\"))
            throw new IOException("空にできるのはローカル固定ドライブの一時保存フォルダだけです。");
        static bool ContainsPath(string parent, string child) => parent.Equals(child, StringComparison.OrdinalIgnoreCase) ||
            child.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var protectedPaths = new[] { Program.Root, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
        if (protectedPaths.Where(p => !string.IsNullOrEmpty(p)).Any(p => ContainsPath(folder,p)) ||
            protectedPaths.Skip(4).Prepend(Program.Root).Where(p => !string.IsNullOrEmpty(p)).Any(p => ContainsPath(p,folder)))
            throw new IOException("システム・アプリ・ユーザーの主要フォルダは空にできません。");
        if (!Directory.Exists(folder)) { MessageBox.Show(owner, "一時保存フォルダはまだありません。", "一時保存"); return true; }
        CheckAncestors(folder);
        var items = new DirectoryInfo(folder).GetFileSystemInfos();
        if (items.Length == 0) { MessageBox.Show(owner, "一時保存フォルダは空です。", "一時保存"); return true; }
        if (MessageBox.Show(owner, $"{folder}\n\n直下の {items.Length} 項目とその配下を完全に削除します。通常のファイルも対象です。フォルダ自体は残します。\n\n削除しますか？",
            "一時保存フォルダを空にする", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        var errors = new List<string>();
        foreach (var item in items)
        {
            try
            {
                CheckAncestors(folder);
                Check(item);
                if (item is DirectoryInfo dir) dir.Delete(true); else item.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(item.Name + ": " + e.Message); }
        }
        if (errors.Count != 0) throw new IOException($"{errors.Count} 項目を削除できませんでした。\n" + string.Join("\n", errors.Take(10)));
        return true;
    }
}
