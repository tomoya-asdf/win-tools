using System.Text.Json;

namespace WinTools;

sealed record ThemeColors(int Background, int Surface, int Text, int Border, int Accent, int Primary)
{
    internal static ThemeColors Create(string background, string surface, string text, string border, string accent, string primary) =>
        new(Rgb(background), Rgb(surface), Rgb(text), Rgb(border), Rgb(accent), Rgb(primary));
    static int Rgb(string value) => ColorTranslator.FromHtml(value).ToArgb();
    internal static bool TryRgb(string text, out Color color)
    {
        color = default;
        var hex = text.Trim().AsSpan();
        if (hex.StartsWith("#")) hex = hex[1..];
        if (hex.Length != 6 || !int.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out int rgb)) return false;
        color = Color.FromArgb(unchecked((int)0xFF000000) | rgb);
        return true;
    }
    internal double TextContrast
    {
        get
        {
            double text = Luminance(Color.FromArgb(Text)) + .05;
            double Ratio(int argb)
            {
                double other = Luminance(Color.FromArgb(argb)) + .05;
                return Math.Max(text, other) / Math.Min(text, other);
            }
            return Math.Min(Ratio(Background), Ratio(Surface));
        }
    }
    internal static bool IsDark(Color color) => Luminance(color) < .18;
    internal bool Dark => IsDark(Color.FromArgb(Background));
    internal bool Valid => new[] { Background, Surface, Text, Border, Accent, Primary }.All(c => Color.FromArgb(c).A == 255);
    internal static Color Foreground(Color background) => Luminance(background) < .179 ? Color.White : Color.Black;
    static double Luminance(Color color)
    {
        static double Linear(int channel)
        {
            double value=channel/255d;
            return value<=.04045?value/12.92:Math.Pow((value+.055)/1.055,2.4);
        }
        return .2126*Linear(color.R)+.7152*Linear(color.G)+.0722*Linear(color.B);
    }
}

sealed record ThemeEntry(string Id, string Name, ThemeColors Colors);

sealed record ThemeSelection(string Selected, ThemeEntry[] Custom)
{
    internal static readonly ThemeEntry[] Presets =
    [
        new("Light", "ライト", ThemeColors.Create("#F2F5F9", "#FFFFFF", "#202B3C", "#CBD5E1", "#245CA8", "#245CA8")),
        new("Dark", "ダーク", ThemeColors.Create("#171B23", "#242B36", "#E8EDF4", "#465267", "#9FC5FF", "#315D98")),
        new("Ocean", "オーシャン", ThemeColors.Create("#E4F0F5", "#F8FCFE", "#183749", "#8CB3C5", "#166B91", "#166B91")),
        new("Forest", "フォレスト", ThemeColors.Create("#E9F0E8", "#FAFCF7", "#263D30", "#9BB39D", "#306B46", "#306B46")),
        new("Sand", "サンド", ThemeColors.Create("#F4EDE1", "#FFFCF6", "#43382D", "#C8B49A", "#885A30", "#885A30")),
        new("Midnight", "ミッドナイト", ThemeColors.Create("#18233A", "#263552", "#E5EEFF", "#50648A", "#AFCAFF", "#3E609B")),
        new("Graphite", "グラファイト", ThemeColors.Create("#111214", "#202226", "#F0F1F4", "#50545B", "#CBD3E2", "#566171")),
        new("Lagoon", "深海", ThemeColors.Create("#0B1B25", "#112D3B", "#E0F4FC", "#36596D", "#6CD9F5", "#146781")),
        new("Pine", "常磐", ThemeColors.Create("#101E1C", "#1B302C", "#E2F4EC", "#42645B", "#80E0B6", "#24684F")),
        new("Iris", "藤夜", ThemeColors.Create("#1B1829", "#2A263E", "#F1EBFF", "#574E75", "#C9AEFF", "#70539E")),
        new("Ember", "残照", ThemeColors.Create("#211916", "#342824", "#FFF0E3", "#6C5145", "#FFB581", "#914725"))
    ];
    internal static ThemeSelection Default => new("System", []);
    internal static ThemeSelection Read(string selected, string serialized)
    {
        ThemeEntry[] custom = [];
        try
        {
            if (serialized != "[]") custom = (JsonSerializer.Deserialize<ThemeEntry[]>(serialized) ?? [])
                .Where(t => t?.Colors is { Valid: true } && t.Id?.StartsWith("Custom:", StringComparison.Ordinal) == true && !string.IsNullOrWhiteSpace(t.Name))
                .DistinctBy(t => t.Id).ToArray();
        }
        catch (JsonException) { }
        var choice = new ThemeSelection(selected ?? "System", custom);
        return choice.Selected == "System" || choice.Entry is { } entry && (!choice.AutoDark || entry.Colors.Dark)
            ? choice : new("System", custom);
    }
    internal string SerializeCustom() => JsonSerializer.Serialize(Custom);
    // Keep automatic dark variants in the existing Theme field for settings sync.
    internal bool AutoDark => Selected.StartsWith("System:", StringComparison.Ordinal);
    internal string BaseId => AutoDark ? Selected[7..] : Selected;
    ThemeEntry? Entry
    {
        get
        {
            string id = BaseId;
            foreach (var entry in Presets) if (entry.Id == id) return entry;
            foreach (var entry in Custom) if (entry.Id == id) return entry;
            return null;
        }
    }
    internal ThemeColors CurrentColors() => Resolve((Selected == "System" || AutoDark) && Palette.SystemDark);
    internal string Name => AutoDark ? $"システムに従う（ダーク時は{Entry?.Name}）" : Entry?.Name ?? "システムに従う";
    internal ThemeColors Resolve(bool systemDark) => AutoDark && !systemDark
        ? Presets[0].Colors : Entry?.Colors ?? Presets[systemDark ? 1 : 0].Colors;
}
