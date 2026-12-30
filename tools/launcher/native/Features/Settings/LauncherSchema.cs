using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinTools;

static class LauncherSchema
{
    internal static readonly SettingsFiles.Group[] Groups = SettingsFiles.Schema(
        ShortcutSettings.Bindings.ToDictionary(b => b.Id.ToString(), b => b.Default),
        ToolTabs.DefaultKinds, Verify, () => ShortcutSettings.Load().Serialize());

    static void Verify(SettingsFiles.Group group, JsonObject result)
    {
        InvalidDataException Invalid() => new($"「{group.Label}」の設定形式が不正です。");
        switch (group.Id)
        {
            case "appearance":
                var themes = result["CustomThemes"]!.GetValue<string>();
                var selected = result["Theme"]!.GetValue<string>();
                var theme = ThemeSelection.Read(selected, themes);
                if (theme.Selected != selected || theme.Custom.Length != JsonNode.Parse(themes)!.AsArray().Count) throw Invalid();
                result["CustomThemes"] = theme.SerializeCustom();
                break;
            case "workspace":
                var style = result.Deserialize<WorkspaceAppearance>()!;
                if (style.Width is < 320 or > 1000 || style.Height is < 240 or > 800 || style.NameSize is < 10 or > 40 ||
                    style.Corner is not ("TL" or "TR" or "BL" or "BR") || string.IsNullOrWhiteSpace(style.NameFont)) throw Invalid();
                result["CompactStyle"] = JsonSerializer.SerializeToNode(style.CompactStyle?.Normalize());
                break;
            case "keys":
                var keys = result.DeepClone().AsObject();
                keys["SchemaVersion"] = 1;
                _ = ShortcutSettings.Read(keys.ToJsonString());
                break;
            case "tabs":
                var pinned = result["Pinned"]!.Deserialize<string[]>()!;
                if (!ToolTabs.Normalize(pinned).SequenceEqual(pinned)) throw Invalid();
                break;
        }
    }
}
