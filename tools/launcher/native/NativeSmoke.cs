namespace WinTools;
static class NativeSmoke
{
    internal static bool Run(List<Tool> tools)
    {
        string[] kinds=["FolderCompare","WorkLogs","FolderLogs","TemporaryCopy","TemporaryClear","FileMonitor","FileInventory","SheetInventory"];
        if(!kinds.All(k=>tools.Any(t=>t.Kind==k)))return false;
        if(tools.Any(t=>t.Kind is "TemporaryWatch" or "ClipboardHistory" or "ExecutionHistory"))return false;
        var migrated=Palette.ParseLegacy("@{\nSchemaVersion = 2\nTheme = 'Dark'\nShowInTaskbar = $true\nWindowWidth = 900\n}");
        var parsed=Palette.Parse(Palette.Serialize(migrated));
        if(!Equals(parsed["Theme"],"Dark")||!Equals(parsed["ShowInTaskbar"],true)||!Equals(parsed["WindowWidth"],900))return false;
        var sample = System.Text.Encoding.Unicode.GetBytes("WinTools smoke test 定型文");
        var encrypted = UserDataProtection.Transform(sample, true);
        if (sample.SequenceEqual(encrypted) || !sample.SequenceEqual(UserDataProtection.Transform(encrypted, false))) return false;
        using var list = new ListView { View = View.Details };
        list.Columns.Add("Duration");
        var sorter = new TableSort(list, (row, _) => (IComparable?)TableSort.Number(row.Text));
        var two = new ListViewItem("2"); var ten = new ListViewItem("10");
        sorter.Set(0, false);
        if(sorter.Compare(two, ten) >= 0)return false;
        sorter.Toggle(0);
        if(sorter.Compare(two, ten) <= 0)return false;
        if(!(TableSort.Timestamp("2026-12-09T10:00:00+09:00") < TableSort.Timestamp("2026-12-09T02:00:00+00:00")))return false;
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
            return !string.Equals(copied,again,StringComparison.OrdinalIgnoreCase)&&File.Exists(copied)&&File.Exists(again)&&NativeInventory.Smoke(root)&&UpdateRollback(root);
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    static bool UpdateRollback(string root)
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        var backup = Path.Combine(root, "backup");
        const string launcher = "WinTools.Launcher.exe";
        const string search = "WinTools.Search.exe";
        const string catalog = "WinTools.Builtins.json";
        foreach (var name in new[] { launcher, search, catalog }) File.WriteAllText(Path.Combine(bin, name), "old");
        File.WriteAllText(Path.Combine(stage, launcher), "new");
        try { ReleaseUpdate.ReplaceFiles(bin, stage, backup); return false; }
        catch (FileNotFoundException) { }
        if (File.ReadAllText(Path.Combine(bin, launcher)) != "old") return false;
        foreach (var name in new[] { launcher, search, catalog }) File.WriteAllText(Path.Combine(stage, name), "new");
        ReleaseUpdate.ReplaceFiles(bin, stage, backup);
        return new[] { launcher, search, catalog }.All(name => File.ReadAllText(Path.Combine(bin, name)) == "new");
    }
}
