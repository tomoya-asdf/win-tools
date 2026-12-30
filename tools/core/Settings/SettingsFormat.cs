using System.Text.Json;

namespace WinTools;

static class SettingsFormat
{
    internal static Dictionary<string, object> Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("SchemaVersion", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1)
            throw new InvalidDataException("未対応の設定形式またはバージョンです。");
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.EnumerateObject())
        {
            object value = p.Value.ValueKind switch {
                JsonValueKind.String => p.Value.GetString()!, JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Number when p.Value.TryGetInt32(out int number) => number,
                _ => throw new InvalidDataException("設定値が不正です: " + p.Name)
            };
            if (!result.TryAdd(p.Name, value)) throw new InvalidDataException("設定項目が重複しています: " + p.Name);
        }
        return result;
    }

}
