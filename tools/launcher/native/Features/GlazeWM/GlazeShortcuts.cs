namespace WinTools;

static class GlazeShortcuts
{
    internal const Keys Help = Keys.Alt | Keys.Shift | Keys.OemQuestion;
    internal const Keys Next = Keys.Control | Keys.Space;
    internal const Keys Previous = Keys.Alt | Keys.Shift | Keys.Space;
    internal const Keys Reset = Keys.Alt | Keys.Control | Keys.Shift | Keys.R;
    internal static readonly Dictionary<Keys, string> Extras = new()
    {
        [Help] = "ショートカット一覧を開く・閉じる",
        [Next] = "次の配置", [Previous] = "前の配置", [Reset] = "主窓左にリセット",
        [ShortcutSettings.WinModifier | Keys.J] = "次の窓", [ShortcutSettings.WinModifier | Keys.K] = "前の窓",
        [Keys.Alt | Keys.Control | Keys.J] = "次のモニター", [Keys.Alt | Keys.Control | Keys.K] = "前のモニター",
        [Keys.Alt | Keys.Shift | Keys.N] = "直前に最小化した窓を復元", [Keys.Alt | Keys.T] = "最前面切替",
        [Keys.Alt | Keys.Control | Keys.M] = "縦方向に最大化", [Keys.Alt | Keys.Shift | Keys.M] = "横方向に最大化"
    };
    static readonly Dictionary<Keys, string> Names = new()
    {
        [Keys.Back] = "backspace", [Keys.PageUp] = "page_up", [Keys.PageDown] = "page_down",
        [Keys.PrintScreen] = "print_screen", [Keys.Oemplus] = "oem_plus", [Keys.OemMinus] = "oem_minus",
        [Keys.Oemcomma] = "oem_comma", [Keys.OemPeriod] = "oem_period", [Keys.OemQuestion] = "oem_question",
        [Keys.OemSemicolon] = "oem_semicolon", [Keys.OemQuotes] = "oem_quotes", [Keys.OemPipe] = "oem_pipe",
        [Keys.OemOpenBrackets] = "oem_open_brackets", [Keys.OemCloseBrackets] = "oem_close_brackets",
        [Keys.Oemtilde] = "oem_tilde", [Keys.OemBackslash] = "oem_102"
    };

    internal static Keys Parse(string text)
    {
        var parts = text.Trim().ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries);
        var name = parts[^1];
        var special = Names.FirstOrDefault(p => p.Value == name).Key;
        parts[^1] = special != Keys.None ? special.ToString() : name switch
        {
            "/" => "OemQuestion", "return" => "Enter",
            _ when name.StartsWith("numpad_") => name[7..],
            _ => name
        };
        var chord = ShortcutSettings.Parse(string.Join("+", parts), true, ShortcutSettings.Id.Launch);
        if ((chord & Keys.KeyCode) is Keys.None or Keys.Pause or Keys.Apps)
            throw new ArgumentException("GlazeWM が認識できるキーを指定してください。");
        return chord;
    }
    internal static string Format(Keys chord)
    {
        var parts = ShortcutSettings.Format(chord).ToLowerInvariant().Split('+');
        if (Names.TryGetValue(chord & Keys.KeyCode, out var name)) parts[^1] = name;
        return string.Join("+", parts);
    }
    internal static Keys TryParse(string text)
    {
        try { return Parse(text); }
        catch (ArgumentException) { return Keys.None; } // Keep custom native bindings intact.
    }
    internal static string Display(string text) => TryParse(text) is var key && key != Keys.None
        ? ShortcutSettings.Format(key).Replace("OemQuestion", "/").Replace("Oem2", "/") : text;

    internal static Dictionary<Keys, string[]> Map(GlazeProfile.Binding[] bindings, bool sync, bool priority)
    {
        var map = new Dictionary<Keys, string[]>();
        foreach (var row in bindings)
        {
            if (row.Mode != "" || row.Commands.Length == 0 || row.Commands.Contains("wm-toggle-pause")) continue;
            if (!priority && !(sync && row.Commands.Any(GlazeProfile.IsWorkspaceCommand))) continue;
            foreach (var text in row.Keys)
                if (TryParse(text) is var chord && chord != Keys.None && !Extras.ContainsKey(chord))
                    map.TryAdd(chord, row.Commands);
        }
        return map;
    }

    internal static string Describe(GlazeProfile.Binding row)
    {
        string Caption(string command) => command.Split(' ', StringSplitOptions.RemoveEmptyEntries) switch
        {
            ["focus", "--workspace", var target] => "ワークスペース " + target + " へ切替",
            ["move", "--workspace", var target] => "窓をワークスペース " + target + " へ移動",
            ["focus", "--direction", var side] => "フォーカス移動  " + side,
            ["move", "--direction", var side] => "窓を移動  " + side,
            ["focus", "--prev-workspace"] => "前のワークスペース",
            ["focus", "--next-workspace"] => "次のワークスペース",
            ["focus", "--recent-workspace"] => "直前のワークスペース",
            ["focus", "--prev-active-workspace-on-monitor"] => "使用中の前のワークスペース",
            ["focus", "--next-active-workspace-on-monitor"] => "使用中の次のワークスペース",
            ["set-minimized"] => "最小化", ["close"] => "窓を閉じる",
            ["wm-toggle-pause"] => "一時停止・再開", ["wm-exit"] => "GlazeWM を終了",
            ["wm-reload-config"] => "設定を再読み込み",
            ["toggle-fullscreen", "--maximized=true"] => "最大化切替",
            ["toggle-fullscreen", "--maximized=false"] => "全画面切替",
            ["toggle-floating", ..] => "フロート切替",
            ["wm-enable-binding-mode", "--name", var mode] => mode + " モードに入る",
            ["wm-disable-binding-mode", "--name", var mode] => mode + " モードを終了",
            _ => command
        };
        return string.Join(" → ", row.Commands.Select(Caption));
    }
}
