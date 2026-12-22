using Microsoft.Win32;

namespace WinTools;

// Stable IDs are independent of labels and tab text. Empty strings explicitly disable bindings.
sealed class ShortcutSettings
{
    internal enum Id { Launch, PaletteGlobal, AppLauncherGlobal, PaletteLocal, Tools, Files, Grep, Clipboard, History, Settings, FocusSearch, Refresh, CopyPath, OpenFolder }
    internal sealed record Binding(Id Id, string Label, string Default, bool Global = false);
    internal static readonly Binding[] Bindings =
    [
        new(Id.Launch, "ランチャーを開く", "", true),
        new(Id.PaletteGlobal, "コマンドパレットを開く", "Ctrl+Shift+Space", true),
        new(Id.AppLauncherGlobal, "アプリランチャーを開く", "Alt+W", true),
        new(Id.PaletteLocal, "コマンドパレットを開く", "Ctrl+Shift+P"),
        new(Id.Tools, "ツール検索", "Ctrl+1"), new(Id.Files, "ファイル検索", "Ctrl+2"),
        new(Id.Grep, "Grep検索", "Ctrl+3"), new(Id.Clipboard, "クリップボード履歴", "Ctrl+4"),
        new(Id.History, "ツール実行履歴", "Ctrl+5"), new(Id.Settings, "設定", "Ctrl+6"),
        new(Id.FocusSearch, "検索欄へ移動", "Ctrl+F"), new(Id.Refresh, "一覧を更新", "F5"),
        new(Id.CopyPath, "選択パスをコピー（検索結果一覧）", "Ctrl+C"),
        new(Id.OpenFolder, "選択項目のフォルダを開く（検索タブ）", "Ctrl+Enter")
    ];
    internal const Keys WinModifier = (Keys)0x80000;
    internal static readonly Id[] Tabs = [Id.Tools, Id.Files, Id.Grep, Id.Clipboard, Id.History, Id.Settings];
    internal static string PathName => Path.Combine(Program.UserDir, "KeyboardShortcuts.json");
    readonly Dictionary<Id, Keys> keys;
    internal IReadOnlyDictionary<string, Keys> TargetKeys { get; }
    const string TargetPrefix = "Target:";
    ShortcutSettings(Dictionary<Id, Keys> keys, Dictionary<string, Keys> targets)
    {
        this.keys = keys;
        TargetKeys = targets;
    }
    internal Keys this[Id id] => keys[id];
    internal bool Matches(Id id, Keys key) => keys[id] != Keys.None && keys[id] == key;
    internal string Text(Id id) => Format(keys[id]);
    internal static ShortcutSettings Defaults() => Create(Bindings.ToDictionary(b => b.Id, b => b.Default));

    internal static ShortcutSettings Load()
    {
        if (File.Exists(PathName)) return Read(File.ReadAllText(PathName));
        // Preserve the registered launcher key from previous versions. Missing registry value means disabled.
        using var registry = Registry.CurrentUser.OpenSubKey(@"Software\WinTools");
        var values = Bindings.ToDictionary(b => b.Id, b => b.Default);
        values[Id.Launch] = registry?.GetValue("LaunchHotkey") as string ?? "";
        // A previously configured launcher key may equal a newly introduced default local binding.
        // Preserve the existing global registration instead of discarding all settings.
        var launch = Parse(values[Id.Launch], true, Id.Launch);
        if (launch != Keys.None)
            foreach (var b in Bindings.Where(b => b.Id != Id.Launch))
                if (Parse(values[b.Id], b.Global, b.Id) == launch) values[b.Id] = "";
        return Create(values);
    }
    internal static ShortcutSettings Read(string json)
    {
        var data = Palette.Parse(json);
        if (data.TryGetValue("SchemaVersion", out var schema) && !Equals(schema, 1))
            throw new InvalidDataException("未対応のショートカット設定バージョンです。");
        var values = Bindings.ToDictionary(b => b.Id, b => data.TryGetValue(b.Id.ToString(), out var v)
            ? v as string ?? throw new InvalidDataException("ショートカット設定値が不正です: " + b.Id) : b.Default);
        if (!data.ContainsKey(nameof(Id.AppLauncherGlobal)))
        {
            var proposed = Parse(values[Id.AppLauncherGlobal], true, Id.AppLauncherGlobal);
            if (Bindings.Any(b => b.Id != Id.AppLauncherGlobal && Parse(values[b.Id], b.Global, b.Id) == proposed))
                values[Id.AppLauncherGlobal] = "";
        }
        var targets = data.Where(pair => pair.Key.StartsWith(TargetPrefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key[TargetPrefix.Length..], pair => pair.Value as string
                ?? throw new InvalidDataException("ツールのショートカット設定値が不正です。"), StringComparer.OrdinalIgnoreCase);
        return Create(values, targets);
    }
    // The smoke test uses the same serialization path as Save().
    internal string Serialize()
    {
        var data = Bindings.ToDictionary(b => b.Id.ToString(), b => (object)Text(b.Id));
        foreach (var (id, key) in TargetKeys) data[TargetPrefix + id] = Format(key);
        data["SchemaVersion"] = 1;
        return Palette.Serialize(data);
    }
    internal void Save()
    {
        if (File.Exists(PathName))
        {
            try { Read(File.ReadAllText(PathName)); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or ArgumentException)
            { File.Copy(PathName, PathName + ".invalid-" + Guid.NewGuid().ToString("N") + ".bak"); }
        }
        NativeSettings.Atomic(PathName, Serialize());
    }
    internal static ShortcutSettings Create(IReadOnlyDictionary<Id, string> values, IReadOnlyDictionary<string, string>? targets = null)
    {
        var result = new Dictionary<Id, Keys>();
        var used = new Dictionary<Keys, string>();
        foreach (var b in Bindings)
        {
            Keys key;
            try { key = Parse(values.TryGetValue(b.Id, out var text) ? text : b.Default, b.Global, b.Id); }
            catch (ArgumentException e) { throw new ArgumentException(b.Label + ": " + e.Message, e); }
            if (key != Keys.None)
            {
                if (used.TryGetValue(key, out var other))
                    throw new ArgumentException($"{Format(key)} が重複しています: {other} / {Scope(b)} {b.Label}");
                used.Add(key, $"{Scope(b)} {b.Label}");
            }
            result.Add(b.Id, key);
        }
        var targetKeys = new Dictionary<string, Keys>(StringComparer.OrdinalIgnoreCase);
        if (targets != null)
            foreach (var (id, text) in targets)
            {
                var key = Parse(text, true, Id.Launch);
                if (key == Keys.None) continue;
                if (used.TryGetValue(key, out var other))
                    throw new ArgumentException($"{Format(key)} が重複しています: {other} / {id}");
                used.Add(key, id);
                targetKeys.Add(id, key);
            }
        return new(result, targetKeys);
    }
    internal static string Scope(Binding b) => b.Global ? "[グローバル]" : "[ランチャー内]";
    internal static Keys Parse(string text, bool global, Id id)
    {
        text = text.Replace(" ", "").Trim().ToUpperInvariant();
        if (text.Length == 0) return Keys.None;
        var parts = text.Split('+');
        Keys modifiers = Keys.None;
        foreach (var part in parts.SkipLast(1))
        {
            Keys flag = part switch { "CTRL" or "CONTROL" => Keys.Control, "SHIFT" => Keys.Shift, "ALT" => Keys.Alt, "WIN" or "WINDOWS" when global => WinModifier, _ => Keys.None };
            if (flag == Keys.None || (modifiers & flag) != 0) throw new ArgumentException("修飾キーは Ctrl / Alt / Shift（グローバルのみ Win）を重複せず指定してください。");
            modifiers |= flag;
        }
        string last = parts[^1];
        Keys key;
        if (last.Length == 1 && (last[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) key = (Keys)last[0];
        else if (last == "SPACE") key = Keys.Space;
        else if (last == "ENTER") key = Keys.Enter;
        else if (last.Length > 0 && char.IsLetter(last[0]) && last.All(char.IsLetterOrDigit) && Enum.TryParse<Keys>(last, true, out var named) && SupportedKey(named, global)) key = named;
        else throw new ArgumentException("対応する英数字・Fキー・Space・Enter 等を指定してください。");
        bool function = (int)key >= (int)Keys.F1 && (int)key <= (int)Keys.F12;
        if (!global && !function && (modifiers & (Keys.Control | Keys.Alt)) == 0) throw new ArgumentException("英数字・Space・Enter には Ctrl または Alt が必要です。");
        var combined = modifiers | key;
        if (global && (combined == (Keys.Control | Keys.Alt | Keys.Delete) || combined == (WinModifier | Keys.L)))
            throw new ArgumentException("Windows のセキュリティ操作は割り当てできません。");
        if (!global && (combined == (Keys.Alt | Keys.F4) || combined == (Keys.Shift | Keys.F10) || combined == (Keys.Control | Keys.Alt | Keys.Enter)))
            throw new ArgumentException("Windows または標準操作用の予約キーです。");
        if (!global && modifiers == Keys.Control && (key is Keys.A or Keys.V or Keys.X or Keys.Z or Keys.Y || key == Keys.C && id != Id.CopyPath))
            throw new ArgumentException("標準のテキスト編集キーは割り当てできません（パスコピーの Ctrl+C を除く）。");
        return combined;
    }
    static bool SupportedKey(Keys key, bool global)
    {
        int code = (int)key;
        if (code >= (int)Keys.A && code <= (int)Keys.Z || code >= (int)Keys.D0 && code <= (int)Keys.D9 ||
            code >= (int)Keys.F1 && code <= (int)(global ? Keys.F24 : Keys.F12) || key is Keys.Space or Keys.Enter)
            return true;
        if (!global) return false;
        return key is Keys.Tab or Keys.Escape or Keys.Back or Keys.Delete or Keys.Insert or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown or Keys.Left or Keys.Right or Keys.Up or Keys.Down
            or Keys.PrintScreen or Keys.Pause or Keys.Apps or Keys.Oemplus or Keys.OemMinus or Keys.Oemcomma
            or Keys.OemPeriod or Keys.OemQuestion or Keys.OemSemicolon or Keys.OemQuotes or Keys.OemOpenBrackets
            or Keys.OemCloseBrackets or Keys.OemPipe or Keys.Oemtilde or Keys.OemBackslash
            or Keys.Add or Keys.Subtract or Keys.Multiply or Keys.Divide or Keys.Decimal
            || code >= (int)Keys.NumPad0 && code <= (int)Keys.NumPad9;
    }
    internal static string Format(Keys value)
    {
        if (value == Keys.None) return "";
        var parts = new List<string>();
        if ((value & Keys.Control) != 0) parts.Add("Ctrl");
        if ((value & Keys.Alt) != 0) parts.Add("Alt");
        if ((value & Keys.Shift) != 0) parts.Add("Shift");
        if ((value & WinModifier) != 0) parts.Add("Win");
        var key = value & Keys.KeyCode;
        parts.Add(key == Keys.Space ? "Space" : key == Keys.Enter ? "Enter" : (int)key >= '0' && (int)key <= '9' ? ((char)(int)key).ToString() : key.ToString());
        return string.Join("+", parts);
    }
}
