using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinTools;

// One local document for launcher preferences. Credentials, runtime state and catalog data stay separate.
static class AppSettings
{
    internal const string FileName = "WinToolsSettings.json";
    internal const string Launcher = "Launcher", Keys = "Shortcuts", Tabs = "Tabs", Glaze = "GlazeWM", Workspace = "Workspace";
    internal static bool IsSection(string name) => name is Launcher or Keys or Tabs or Glaze or Workspace;
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    static readonly string[] CardFields = ["WorkspaceCornerRadius", "WorkspaceOpacityPercent"];

    static string? ReadFile(string root, string file)
    {
        string path = Path.Combine(root, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    internal static JsonObject Parse(string? text)
    {
        if (text == null) return new() { ["SchemaVersion"] = 1 };
        if (JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false }) is not JsonObject document ||
            document["SchemaVersion"] is not JsonValue version || !version.TryGetValue<int>(out int number) || number != 1)
            throw new InvalidDataException($"未対応の設定形式です ({FileName})。");
        return document;
    }

    // The editor handles the launcher and the two card fields together.
    internal static string? Get(JsonObject document, string section)
    {
        if (!document.TryGetPropertyValue(section, out var node))
        {
            if (section != Launcher || document[Workspace] is not JsonObject workspace || !CardFields.Any(workspace.ContainsKey))
                return null;
            node = new JsonObject();
        }
        if (section == Tabs && node is JsonArray tabs) return tabs.ToJsonString();
        if (section == Tabs || node is not JsonObject data) throw new InvalidDataException($"設定形式が不正です ({section})。");
        if (section is not (Launcher or Keys)) return data.ToJsonString();
        var flat = data.DeepClone().AsObject();
        if (section == Launcher)
        {
            if (flat["CustomThemes"] is JsonArray themes) flat["CustomThemes"] = themes.ToJsonString();
            if (document[Workspace] is JsonObject card)
                foreach (var key in CardFields)
                    if (card.ContainsKey(key)) flat[key] = card[key]?.DeepClone();
        }
        flat["SchemaVersion"] = 1;
        return flat.ToJsonString();
    }

    internal static void Set(JsonObject document, string section, string text)
    {
        if (!IsSection(section)) throw new ArgumentException(nameof(section));
        var value = JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false });
        if (value == null || (section == Tabs ? value is not JsonArray : value is not JsonObject))
            throw new InvalidDataException($"設定形式が不正です ({section})。");
        if (section is Launcher or Keys)
        {
            _ = SettingsFormat.Parse(text);
            value.AsObject().Remove("SchemaVersion");
        }
        if (section == Launcher)
        {
            if (value["CustomThemes"] is JsonValue themes && JsonNode.Parse(themes.GetValue<string>()) is JsonArray entries)
                value["CustomThemes"] = entries;
            foreach (var key in CardFields)
            {
                if (value.AsObject().Remove(key, out var field))
                    (document[Workspace] ??= new JsonObject())[key] = field;
                else document[Workspace]?.AsObject().Remove(key);
            }
        }
        // Card fields are edited by the launcher. A style-only save must preserve their latest values.
        if (section == Workspace && document[Workspace] is JsonObject previous)
        {
            foreach (var key in CardFields)
            {
                if (previous.ContainsKey(key)) value[key] = previous[key]?.DeepClone();
                else value.AsObject().Remove(key);
            }
        }
        document[section] = value;
    }

    internal static string? Read(string root, string section) =>
        Get(Parse(ReadFile(root, FileName)), section);

    internal static string ExportLauncher(string text)
    {
        var document = Parse(null);
        Set(document, Launcher, text);
        return document.ToJsonString(Pretty);
    }

    // Also shared by the workspace process. Hold only across the local read/modify/write.
    internal static FileStream WriteLock(string root)
    {
        Directory.CreateDirectory(root);
        for (int attempt = 0; ; attempt++)
        {
            try { return new(Path.Combine(root, FileName + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt < 40) { Thread.Sleep(25); }
        }
    }

    internal static void Update(string root, Action<JsonObject> edit)
    {
        using var guard = WriteLock(root);
        var data = Parse(ReadFile(root, FileName));
        edit(data);
        AtomicFile.Write(Path.Combine(root, FileName), data.ToJsonString(Pretty));
    }

    internal static void Save(string root, string section, string text) =>
        Update(root, data => Set(data, section, text));
}
