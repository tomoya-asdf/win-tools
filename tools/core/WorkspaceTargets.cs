using System.Diagnostics;
namespace WinTools;

// Keep existing Targets strings and layout keys compatible. Only the explicit cmd: prefix invokes a shell.
static class WorkspaceTargets
{
    const string CommandPrefix = "cmd:";
    internal const string InputHint = "1 行に 1 件：アプリ・ファイル・フォルダの絶対パス、HTTP(S) URL、または cmd: コマンド（instance:番号| は個別ウィンドウ用）";
    internal const string CommandHint = "コマンドは起動・再起動・個別の「開く」で実行します。信頼できる内容のみ登録し、パスワードなどは入力しないでください。";
    internal static string LaunchValue(string target)
    {
        int separator = target.IndexOf('|');
        return target.StartsWith("instance:", StringComparison.Ordinal) && separator > 9 && int.TryParse(target.AsSpan(9,separator-9),out int number) && number > 0
            ? target[(separator+1)..] : target;
    }
    internal static bool IsCommand(string target) => LaunchValue(target).StartsWith(CommandPrefix, StringComparison.OrdinalIgnoreCase);
    internal static string CommandBody(string target) => LaunchValue(target)[CommandPrefix.Length..].Trim();
    internal static bool IsValid(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.IndexOfAny(['\0', '\r', '\n']) >= 0) return false;
        string value = LaunchValue(target);
        return IsCommand(target) ? CommandBody(target).Length is > 0 and <= 8000 : Path.IsPathFullyQualified(value) ||
            (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");
    }

    internal static string[] Parse(IEnumerable<string> lines)
    {
        var values = new List<string>();
        int lineNumber = 0;
        foreach (var line in lines)
        {
            lineNumber++;
            var value = line.Trim();
            if (value.Length == 0) continue;
            if (!IsValid(value)) throw new ArgumentException($"{lineNumber} 行目の登録内容を確認してください。\n{InputHint}\nコマンドは空欄不可、最大 8000 文字です。");
            values.Add(value);
        }
        if (values.Count == 0) throw new ArgumentException("起動する項目を 1 件以上登録してください。");
        return values.Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static ProcessStartInfo CommandStartInfo(string target)
    {
        if (!IsCommand(target) || !IsValid(target)) throw new ArgumentException("登録コマンドが不正です。");
        // /d disables AutoRun. /s strips the outer pair of quotes, leaving the user's command intact.
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Arguments = "/d /s /c \"" + CommandBody(target) + "\""
        };
    }

    internal static Dictionary<string, string>? RetainIcons(IEnumerable<string> targets, IReadOnlyDictionary<string, string>? icons)
    {
        if (icons == null || icons.Count == 0) return null;
        var retained = targets.Where(t => icons.TryGetValue(t, out var id) && !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal).ToDictionary(t => t, t => icons[t], StringComparer.Ordinal);
        return retained.Count == 0 ? null : retained;
    }
    internal static bool SameIcons(IReadOnlyDictionary<string, string>? left, IReadOnlyDictionary<string, string>? right) =>
        (left?.Count ?? 0) == (right?.Count ?? 0) &&
        (left == null || left.All(pair => right != null && right.TryGetValue(pair.Key, out var id) && id == pair.Value));

    internal static string FailureLabel(string target) => IsCommand(target) ? "登録コマンド" : target;
}
