using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
namespace WinTools;
static class NativeSetup
{
    static string Shortcut=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"Win Tools.lnk");
    static string Exe=>Path.Combine(AppContext.BaseDirectory,"WinTools.Launcher.exe");
    static string[] CopyKeys=>[ @"Software\Classes\*\shell\CopyToSelfFolder", @"Software\Classes\Directory\shell\CopyToSelfFolder" ];
    static string[] ExcelKeys=>new[]{".xlsx",".xlsm",".xls",".xlsb",".csv"}.Select(x=>@"Software\Classes\SystemFileAssociations\"+x+@"\shell\OpenReadOnly").ToArray();
    internal static string CopyFolder(){foreach(var key in CopyKeys){using var k=Registry.CurrentUser.OpenSubKey(key+@"\command");var text=k?.GetValue(null) as string??"";var m=Regex.Match(text,"(?:--folder|-FolderPath)\\s+\"([^\"]+)\"");if(m.Success)return m.Groups[1].Value;}return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"一時保存フォルダ");}
    static string Quote(string s)=>"\""+s+"\"";
    static void Register(string[] keys,string label,string command){foreach(var name in keys){using var k=Registry.CurrentUser.CreateSubKey(name);k.SetValue("",label);using var c=k.CreateSubKey("command");c.SetValue("",command);}}
    static void Remove(string[] keys){foreach(var key in keys)Registry.CurrentUser.DeleteSubKeyTree(key,false);}
    static string FindExcel(){foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})foreach(var key in new[]{@"Software\Microsoft\Windows\CurrentVersion\App Paths\excel.exe",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\excel.exe"}){using var k=hive.OpenSubKey(key);if(k?.GetValue(null) is string p&&File.Exists(p.Trim('"')))return p.Trim('"');}throw new FileNotFoundException("デスクトップ版 Excel が見つかりません。");}
    static string ReadHotkey(){if(!File.Exists(Shortcut))return "CTRL+ALT+W";object? shell=null,link=null;try{shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;dynamic s=shell;link=s.CreateShortcut(Shortcut);dynamic l=link;string key=l.Hotkey;return key;}catch{return "CTRL+ALT+W";}finally{if(link!=null)Marshal.FinalReleaseComObject(link);if(shell!=null)Marshal.FinalReleaseComObject(shell);}}
    static void RegisterShortcut(string hotkey){Directory.CreateDirectory(Path.GetDirectoryName(Shortcut)!);object shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;object? link=null;try{dynamic s=shell;link=s.CreateShortcut(Shortcut);dynamic l=link;l.TargetPath=Exe;l.Arguments="";l.WorkingDirectory=Program.Root;l.Hotkey=hotkey;l.IconLocation=Exe+",0";l.Save();}finally{if(link!=null)Marshal.FinalReleaseComObject(link);Marshal.FinalReleaseComObject(shell);}}
    static void ConfigureShortcut(Launcher owner, string hotkey)
    {
        bool existed = File.Exists(Shortcut);
        var previous = existed ? ReadHotkey() : "";
        RegisterShortcut("");
        try { owner.ChangeLaunchHotkey?.Invoke(hotkey); }
        catch
        {
            if (existed) RegisterShortcut(previous);
            else File.Delete(Shortcut);
            throw;
        }
    }

    internal static Action Build(Launcher owner, FlowLayoutPanel panel, Action addRetention)
    {
        static string CurrentHotkey() => LaunchHotkey.Saved ?? (ReadHotkey() is { Length: > 0 } legacy ? legacy : "CTRL+ALT+W");
        void Act(FlowLayoutPanel row, Label status, string name, Action action) =>
            row.Controls.Add(Launcher.Button(name, () =>
            {
                try { action(); status.Text = "完了 " + name; }
                catch (Exception e) { status.Text = e.Message; }
            }));

        panel.Controls.Add(NativeUi.Heading("スタートメニュー・起動キー"));
        panel.Controls.Add(NativeUi.Description("常駐中に起動キーで表示します。"));
        var hotkey = new TextBox { Text = CurrentHotkey() };
        panel.Controls.Add(hotkey);
        var shortcutActions = NativeUi.ActionRow(panel);
        var shortcutStatus = NativeUi.Description("");
        Act(shortcutActions, shortcutStatus, "ショートカット登録・更新", () => ConfigureShortcut(owner, hotkey.Text));
        Act(shortcutActions, shortcutStatus, "ショートカット解除", () => { owner.ChangeLaunchHotkey?.Invoke(null); File.Delete(Shortcut); });
        panel.Controls.Add(shortcutStatus);

        panel.Controls.Add(NativeUi.Heading("右クリックで一時保存"));
        panel.Controls.Add(NativeUi.Description("コピー先を指定し、エクスプローラーの右クリックメニューを登録します。"));
        var folder = new TextBox { Text = CopyFolder() };
        panel.Controls.Add(folder);
        var folderActions = NativeUi.ActionRow(panel);
        var folderStatus = NativeUi.Description("");
        Act(folderActions, folderStatus, "一時保存メニュー登録", () =>
        {
            var dest = NativeTemporary.ValidateFolder(folder.Text);
            Register(CopyKeys, "コピーして開く（一時保存）", Quote(Exe) + " --temporary-copy \"%1\" --folder " + Quote(dest));
        });
        Act(folderActions, folderStatus, "一時保存メニュー解除", () => Remove(CopyKeys));
        folderActions.Controls.Add(Launcher.Button("参照", () =>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(owner) == DialogResult.OK) folder.Text = picker.SelectedPath;
        }));
        panel.Controls.Add(folderStatus);
        addRetention();

        panel.Controls.Add(NativeUi.Heading("Excel 読み取り専用"));
        panel.Controls.Add(NativeUi.Description("Excel ファイルを読み取り専用で開くメニューを登録します。"));
        var excelActions = NativeUi.ActionRow(panel);
        var excelStatus = NativeUi.Description("");
        Act(excelActions, excelStatus, "Excel メニュー登録", () => Register(ExcelKeys, "Excel(読み取り専用)で開く", Quote(FindExcel()) + " /r \"%1\""));
        Act(excelActions, excelStatus, "Excel メニュー解除", () => Remove(ExcelKeys));
        panel.Controls.Add(excelStatus);
        return () =>
        {
            hotkey.Text = CurrentHotkey();
            folder.Text = CopyFolder();
        };
    }
}
