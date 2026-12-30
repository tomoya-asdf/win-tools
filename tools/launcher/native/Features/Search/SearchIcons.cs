using System.Runtime.InteropServices;

namespace WinTools;

// Use the registered file-type icon, never open the indexed path (which may be offline/UNC).
sealed class SearchIcons : IDisposable
{
    internal ImageList Images { get; } = new() { ImageSize=new Size(16,16), ColorDepth=ColorDepth.Depth32Bit };
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfoNative
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string TypeName;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path,uint attributes,out FileInfoNative info,uint size,uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    readonly Dictionary<string,string> keys = new(StringComparer.OrdinalIgnoreCase);
    internal string Key(string? extension,bool folder)
    {
        string key=folder?"folder":string.IsNullOrEmpty(extension)?"file":extension;
        if(keys.TryGetValue(key,out var cached))return cached;
        if(Images.Images.Count>=256 && key!="file")return Key(null,false);
        var result=SHGetFileInfo(folder?"folder":"file"+extension,folder?0x10u:0x80u,out var info,(uint)Marshal.SizeOf<FileInfoNative>(),0x100|0x1|0x10);
        if(result!=IntPtr.Zero && info.Icon!=IntPtr.Zero)
        {
            try { using var icon=(Icon)Icon.FromHandle(info.Icon).Clone();Images.Images.Add(key,icon); }
            finally { DestroyIcon(info.Icon); }
        }
        else Images.Images.Add(key,SystemIcons.Application);
        return keys[key] = key;
    }
    public void Dispose()=>Images.Dispose();
}
