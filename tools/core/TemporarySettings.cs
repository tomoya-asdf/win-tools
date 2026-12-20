using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace WinTools;
internal static class TemporarySettings
{
    internal static string[] CopyKeys=>[ @"Software\Classes\*\shell\CopyToSelfFolder", @"Software\Classes\Directory\shell\CopyToSelfFolder" ];
    internal static string CopyFolder(){foreach(var key in CopyKeys){using var k=Registry.CurrentUser.OpenSubKey(key+@"\command");var text=k?.GetValue(null) as string??"";var m=Regex.Match(text,"(?:--folder|-FolderPath)\\s+\"([^\"]+)\"");if(m.Success)return m.Groups[1].Value;}return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"一時保存フォルダ");}
}
