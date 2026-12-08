namespace WinTools;
static class NativeSmoke
{
    internal static bool Run(List<Tool> tools)
    {
        string[] kinds=["FolderCompare","WorkLogs","FolderLogs","TemporaryCopy","TemporaryClear","TemporaryWatch","ExecutionHistory","ClipboardHistory","FileMonitor"];
        if(!kinds.All(k=>tools.Any(t=>t.Kind==k)))return false;
        if(!new[]{"FileInventory.xltm","SheetInventory.xltm"}.All(n=>tools.Any(t=>t.Kind=="ExcelMacro"&&Path.GetFileName(t.Path)==n)))return false;
        var root=Path.Combine(Path.GetTempPath(),"WinToolsNativeSmoke-"+Guid.NewGuid().ToString("N"));
        try{
            var left=Directory.CreateDirectory(Path.Combine(root,"left")).FullName;
            var right=Directory.CreateDirectory(Path.Combine(root,"right")).FullName;
            var src=Path.Combine(left,"test.txt");File.WriteAllText(src,"abc");File.WriteAllText(Path.Combine(right,"test.txt"),"xyz");
            if(NativeTools.CompareCore(left,right,false).Count!=0)return false;
            if(NativeTools.CompareCore(left,right,true).Single()[0]!="DifferentContent")return false;
            var copied=NativeTemporary.Copy(src,Path.Combine(root,"temp"));
            if(File.ReadAllText(copied)!="abc"||!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(copied),@"^【一時保存】＜\d{14}＞"))return false;
            var again=NativeTemporary.Copy(src,Path.Combine(root,"temp"));
            return !string.Equals(copied,again,StringComparison.OrdinalIgnoreCase)&&File.Exists(copied)&&File.Exists(again);
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
