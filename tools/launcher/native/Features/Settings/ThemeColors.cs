using System.Text.Json;

namespace WinTools;

sealed record ThemeColors(int Background, int Surface, int Text, int Border, int Accent, int Primary)
{
    internal static ThemeColors Create(string background, string surface, string text, string border, string accent, string primary) =>
        new(Rgb(background), Rgb(surface), Rgb(text), Rgb(border), Rgb(accent), Rgb(primary));
    static int Rgb(string value) => ColorTranslator.FromHtml(value).ToArgb();
    internal bool Dark => Luminance(Color.FromArgb(Background)) < .18;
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
        new("Midnight", "ミッドナイト", ThemeColors.Create("#18233A", "#263552", "#E5EEFF", "#50648A", "#AFCAFF", "#3E609B"))
    ];
    internal static ThemeSelection Default => new("System", []);
    internal static ThemeSelection Read(string selected, string serialized)
    {
        ThemeEntry[] custom = [];
        try
        {
            custom = (JsonSerializer.Deserialize<ThemeEntry[]>(serialized) ?? [])
                .Where(t => t?.Colors is { Valid: true } && t.Id?.StartsWith("Custom:", StringComparison.Ordinal) == true && !string.IsNullOrWhiteSpace(t.Name))
                .DistinctBy(t => t.Id).ToArray();
        }
        catch (JsonException) { }
        return new(selected == "System" || Presets.Concat(custom).Any(t => t.Id == selected) ? selected : "System", custom);
    }
    internal string SerializeCustom() => JsonSerializer.Serialize(Custom);
    internal string Name => Selected == "System" ? "システムに従う" : Presets.Concat(Custom).FirstOrDefault(t => t.Id == Selected)?.Name ?? "システムに従う";
    internal ThemeColors Resolve(bool systemDark) =>
        Presets.Concat(Custom).FirstOrDefault(t => t.Id == Selected)?.Colors ?? Presets[systemDark ? 1 : 0].Colors;
}
