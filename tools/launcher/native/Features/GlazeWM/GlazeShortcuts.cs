namespace WinTools;

static class GlazeShortcuts
{
    internal const Keys Help = Keys.Alt | Keys.Shift | Keys.OemQuestion;
    internal const Keys SharedPalette = Keys.Control | Keys.Shift | Keys.Space;
    static readonly Dictionary<string, (string Label, string[] Keys)> Actions = new()
    {
        ["wt-resize-left"] = ("横の分割調整 ←", ["alt+shift+left"]),
        ["wt-resize-right"] = ("横の分割調整 →", ["alt+shift+right"]),
        ["wt-resize-up"] = ("縦の分割調整 ↑", ["alt+shift+up"]),
        ["wt-resize-down"] = ("縦の分割調整 ↓", ["alt+shift+down"]),
        ["wt-monitor-next"] = ("次のモニターへ移動", ["alt+o"]),
        ["wt-monitor-prev"] = ("前のモニターへ移動", ["alt+shift+o"]),
        ["wt-focus-next"] = ("次のモニターへフォーカス", ["ctrl+alt+j"]),
        ["wt-focus-prev"] = ("前のモニターへフォーカス", ["ctrl+alt+k"]),
        ["wt-monitor-left"] = ("左のモニターへ移動", ["ctrl+alt+shift+h"]),
        ["wt-monitor-down"] = ("下のモニターへ移動", ["ctrl+alt+shift+j"]),
        ["wt-monitor-up"] = ("上のモニターへ移動", ["ctrl+alt+shift+k"]),
        ["wt-monitor-right"] = ("右のモニターへ移動", ["ctrl+alt+shift+l"]),
        ["wt-swap-next"] = ("次の窓と交換", ["alt+shift+h"]),
        ["wt-swap-prev"] = ("前の窓と交換", ["alt+shift+l"]),
        ["wt-masters-more"] = ("主窓を増やす", ["alt+shift+j"]),
        ["wt-masters-less"] = ("主窓を減らす", ["alt+shift+k"]),
        ["wt-columns-more"] = ("スタックの列を増やす", ["ctrl+alt+h"]),
        ["wt-columns-less"] = ("スタックの列を減らす", ["ctrl+alt+l"]),
        ["wt-swap-master"] = ("主窓と交換", ["ctrl+alt+enter"]),
        ["wt-layout-next"] = ("次の配置", ["ctrl+space"]),
        ["wt-layout-prev"] = ("前の配置", ["ctrl+shift+space","alt+shift+space"]),
        ["wt-reset"] = ("分割比率をリセット", ["ctrl+alt+shift+r"]),
        ["wt-windows"] = ("ウィンドウ一覧", ["alt+a"]),
        ["wt-pin"] = ("全仮想デスクトップに表示・解除", ["alt+s"]),
        ["wt-create"] = ("ワークスペースを作成", ["ctrl+alt+n"]),
        ["wt-rename"] = ("ワークスペースの名前を変更", ["alt+shift+r"]),
        ["wt-delete"] = ("ワークスペースを削除", ["alt+shift+d"]),
        ["wt-mouse"] = ("タイル／マウスモード切替", ["ctrl+alt+shift+enter"]),
        ["wt-run"] = ("コマンド実行", ["alt+r"]),
        ["wt-palette"] = ("コマンドパレット", ["ctrl+alt+p"]),
    };

    // Only exact single-key defaults from the original distribution migrate.
    // An explicit empty binding stays empty on subsequent loads.
    static readonly (string Command, string Old, string Alternate)[] Legacy =
    [
        ("resize --width +5%", "alt+shift+left", "alt+win+left"),
        ("resize --width -5%", "alt+shift+right", "alt+win+right"),
        ("resize --height -5%", "alt+shift+up", "alt+win+up"),
        ("resize --height +5%", "alt+shift+down", "alt+win+down"),
        ("move --direction left", "alt+shift+l", "ctrl+alt+shift+left"),
        ("move --direction down", "alt+shift+j", "ctrl+alt+shift+down"),
        ("move --direction up", "alt+shift+k", "ctrl+alt+shift+up"),
        ("move --direction right", "alt+shift+h", "ctrl+alt+shift+right"),
        ("set-tiling-direction horizontal", "alt+ctrl+h", "alt+shift+x"),
        ("set-tiling-direction vertical", "alt+ctrl+l", "alt+shift+v"),
        ("move --workspace-in-direction right", "alt+o", "alt+ctrl+o"),
        ("move --direction left", "alt+ctrl+enter", "alt+ctrl+left"),
        ("wm-toggle-pause", "alt+ctrl+shift+enter", "alt+ctrl+shift+p"),
    ];
    internal static bool Helper(GlazeProfile.Binding row) =>
        row.Commands is [var name] && Actions.ContainsKey(name);
    internal static bool Shared(Keys key, GlazeProfile.Binding row, ShortcutSettings settings) =>
        key == SharedPalette && row.Commands is ["wt-layout-prev"] && settings[ShortcutSettings.Id.PaletteGlobal] == key;

    internal static GlazeProfile.Editor Prepare(string source, ShortcutSettings settings)
    {
        var editor = new GlazeProfile.Editor(source);
        var rows = editor.Bindings;
        var used = rows.Where(r => r.Mode == "").SelectMany(r => r.Keys).Select(TryParse).ToHashSet();
        var reserved = ShortcutSettings.Bindings.Where(b => b.Global).Select(b => settings[b.Id])
            .Concat(settings.TargetKeys.Values).Concat(Extras.Keys).ToHashSet();
        if (!editor.Migrated)
            foreach (var (command, old, alternate) in Legacy)
            {
                int index = Array.FindIndex(rows, r => r.Mode == "" && r.Commands is [var cmd] &&
                    cmd == command && r.Keys is [var key] && key == old);
                var next = Parse(alternate);
                if (index < 0 || reserved.Contains(next) || !used.Add(next)) continue;
                editor.SetKeys(index, [alternate]);
                if (rows.Count(r => r.Mode == "" && r.Keys.Any(k => TryParse(k) == Parse(old))) == 1)
                    used.Remove(Parse(old));
            }
        foreach (var (command, action) in Actions)
        {
            if (rows.Any(r => r.Commands is [var cmd] && command == cmd)) continue;
            var keys = action.Keys.Where(text =>
            {
                var key = Parse(text);
                return (!reserved.Contains(key) || Shared(key, new("", [command], []), settings)) && used.Add(key);
            }).ToArray();
            editor.AddAction(command, keys);
        }
        return editor;
    }
    internal static readonly Dictionary<Keys, string> Extras = new()
    {
        [Help] = "ショートカット一覧を開く・閉じる",
        [ShortcutSettings.WinModifier | Keys.J] = "次の窓", [ShortcutSettings.WinModifier | Keys.K] = "前の窓",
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
            if (!Helper(row) && !priority && !(sync && row.Commands.Any(GlazeProfile.IsWorkspaceCommand))) continue;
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
            _ => Actions.TryGetValue(command, out var action) ? action.Label : command
        };
        return string.Join(" → ", row.Commands.Select(Caption));
    }
}
