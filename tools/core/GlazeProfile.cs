using System.Security.Cryptography;
using System.Text;
using YamlDotNet.RepresentationModel;

namespace WinTools;

internal static class GlazeProfile
{
    internal sealed record Options(bool SyncDesktops = true, bool AutoSaveLayouts = true,
        bool RestoreLayouts = true, bool HideTitleBars = false, bool FocusFollowsCursor = true,
        bool FocusBorder = true, int InnerGap = 6, int OuterGap = 6, bool PrioritizeShortcuts = false,
        bool ZebarEnabled = false, string ZebarTaskbar = "AutoHide");
    internal sealed record Monitor(string Device, int Index);
    internal sealed record Workspace(Guid Desktop, string Monitor, int Index, string Name, string Caption);

    internal static Workspace[] Workspaces(IReadOnlyList<Guid> desktops, IReadOnlyList<Monitor> monitors)
    {
        return desktops.SelectMany((desktop, index) => monitors.Select(monitor =>
            new Workspace(desktop, monitor.Device, monitor.Index,
                $"wt-{desktop:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(monitor.Device.ToUpperInvariant())))[..8].ToLowerInvariant()}",
                $"{index + 1} / {monitor.Device.Replace(@"\\.\", "")}"))).ToArray();
    }
    internal static bool FollowGlazeMove(Guid native, Guid target, Guid previousNative, Guid previousGlaze, bool desktopChanged) =>
        !desktopChanged && native != target && previousNative == native && previousGlaze == native;

    static YamlMappingNode Mapping(YamlMappingNode parent, string name)
    {
        if (parent.Children.TryGetValue(new YamlScalarNode(name), out var node) && node is YamlMappingNode map) return map;
        var result = new YamlMappingNode();
        parent.Children[new YamlScalarNode(name)] = result;
        return result;
    }

    static YamlStream Parse(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode)
            throw new InvalidDataException("GlazeWM の YAML 設定が不正です。");
        return stream;
    }

    static string? Scalar(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value : null;
    static bool Bool(YamlMappingNode map, string key, bool fallback) =>
        bool.TryParse(Scalar(map, key), out bool result) ? result : fallback;
    static int Gap(YamlMappingNode map, string key, int fallback) =>
        Scalar(map, key) is { } value && value.EndsWith("px", StringComparison.Ordinal) &&
        int.TryParse(value[..^2], out int result) ? Math.Clamp(result, 0, 100) : fallback;

    internal static Options Defaults(string yaml)
    {
        var root = (YamlMappingNode)Parse(yaml).Documents[0].RootNode;
        var effects = Mapping(Mapping(root, "window_effects"), "focused_window");
        var gaps = Mapping(root, "gaps");
        return new(HideTitleBars: Bool(Mapping(effects, "hide_title_bar"), "enabled", false),
            FocusFollowsCursor: Bool(Mapping(root, "general"), "focus_follows_cursor", true),
            FocusBorder: Bool(Mapping(effects, "border"), "enabled", true),
            InnerGap: Gap(gaps, "inner_gap", 6), OuterGap: Gap(Mapping(gaps, "outer_gap"), "top", 6));
    }

    static YamlSequenceNode? Sequence(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value as YamlSequenceNode : null;

    internal sealed record Binding(string Mode, string[] Commands, string[] Keys);

    internal sealed class Editor
    {
        readonly YamlStream stream;
        readonly YamlMappingNode root;
        readonly List<(string Mode, YamlMappingNode Node)> bindings = [];
        public Editor(string yaml)
        {
            stream = Parse(yaml);
            root = (YamlMappingNode)stream.Documents[0].RootNode;
            void Read(string mode, YamlMappingNode group)
            {
                if (Sequence(group, "keybindings") is not { } list) return;
                foreach (var binding in list.Children.OfType<YamlMappingNode>())
                    if (Sequence(binding, "commands") != null && Sequence(binding, "bindings") != null)
                        bindings.Add((mode, binding));
            }
            Read("", root);
            if (root.Children.TryGetValue(new YamlScalarNode("win_tools"), out var extra))
            {
                if (extra is not YamlMappingNode helper) throw new InvalidDataException("win_tools の形式が不正です。");
                Read("", helper);
            }
            if (Sequence(root, "binding_modes") is { } modes)
                foreach (var mode in modes.Children.OfType<YamlMappingNode>())
                    Read(Scalar(mode, "name") ?? "?", mode);
        }
        internal string[] WorkspaceNames => Sequence(root, "workspaces")?.Children.OfType<YamlMappingNode>()
            .Select(w => Scalar(w, "name")).OfType<string>().ToArray() ?? [];
        public bool Migrated => root.Children.ContainsKey(new YamlScalarNode("win_tools"));
        public void AddAction(string command, string[] keys)
        {
            var helper = Mapping(root, "win_tools");
            if (Sequence(helper, "keybindings") is not { } rows)
            {
                rows = new();
                helper.Add("keybindings", rows);
            }
            var node = new YamlMappingNode
            {
                { "commands", new YamlSequenceNode(Quoted(command)) },
                { "bindings", new YamlSequenceNode(keys.Select(Quoted)) }
            };
            rows.Add(node);
            bindings.Add(("", node));
        }
        public string EditWorkspace(string? name, string? caption, int monitorCount)
        {
            var rows = Sequence(root, "workspaces") ?? throw new InvalidDataException("workspaces がありません。");
            var items = rows.Children.OfType<YamlMappingNode>().ToArray();
            if (name == null)
            {
                int i = 1;
                while (items.Any(w => Scalar(w, "name") == i.ToString())) i++;
                name = i.ToString();
                rows.Add(new YamlMappingNode { { "name", Quoted(name) }, { "keep_alive", "true" } });
                return name;
            }
            var target = items.Single(w => Scalar(w, "name") == name);
            if (caption != null)
            {
                target.Children[new YamlScalarNode("display_name")] = Quoted(caption);
                return name;
            }
            if (items.Length <= Math.Max(1, monitorCount))
                throw new InvalidOperationException("モニター数以上のワークスペースが必要です。");
            rows.Children.Remove(target);
            return name;
        }

        static string[] Strings(YamlMappingNode node, string key) => Sequence(node, key)?.Children
            .OfType<YamlScalarNode>().Select(s => s.Value ?? "").ToArray() ?? [];
        public Binding[] Bindings => bindings.Select(b =>
            new Binding(b.Mode, Strings(b.Node, "commands"), Strings(b.Node, "bindings"))).ToArray();
        public void SetKeys(int index, string[] keys)
        {
            var values = Sequence(bindings[index].Node, "bindings")!;
            values.Children.Clear();
            foreach (string key in keys) values.Add(Quoted(key));
        }
        static YamlScalarNode Quoted(string value) => new(value) { Style = YamlDotNet.Core.ScalarStyle.SingleQuoted };

        IEnumerable<(YamlMappingNode Rule, YamlSequenceNode Matches, YamlMappingNode Item)> Ignores()
        {
            if (Sequence(root, "window_rules") is not { } rules) yield break;
            foreach (var rule in rules.Children.OfType<YamlMappingNode>())
                if (Strings(rule, "commands") is ["ignore"] && Sequence(rule, "match") is { } matches)
                    foreach (var item in matches.Children.OfType<YamlMappingNode>())
                        yield return (rule, matches, item);
        }
        public string[] IgnoreLabels => Ignores().Select(row => string.Join("  /  ", row.Item.Children
            .SelectMany(entry => entry.Value is YamlMappingNode conditions
                ? conditions.Children.Select(c => $"{entry.Key} {c.Key} {c.Value}")
                : [$"{entry.Key} {entry.Value}"]))).ToArray();

        public void AddIgnore(string field, string comparison, string value)
        {
            if (field is not ("window_process" or "window_class" or "window_title") ||
                comparison is not ("equals" or "includes" or "regex") || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("除外条件を指定してください。");
            if (Sequence(root, "window_rules") is not { } rules)
            {
                rules = new YamlSequenceNode();
                root.Add("window_rules", rules);
            }
            var item = new YamlMappingNode { { field, new YamlMappingNode { { comparison, Quoted(value) } } } };
            if (Ignores().Any(i => i.Item.Equals(item))) throw new ArgumentException("同じ除外条件が登録されています。");
            rules.Add(new YamlMappingNode
            {
                { "commands", new YamlSequenceNode(Quoted("ignore")) },
                { "match", new YamlSequenceNode(item) }
            });
        }
        public void RemoveIgnore(int index)
        {
            var (rule, matches, item) = Ignores().ElementAt(index);
            matches.Children.Remove(item);
            if (matches.Children.Count == 0) Sequence(root, "window_rules")!.Children.Remove(rule);
        }
        public string Save() => Serialize(stream);
        // Render a prepared profile once, without serializing and parsing the YAML again.
        internal string RenderActive(Options options, IReadOnlyList<Workspace>? workspaces, int barInset) =>
            Render(stream, options, workspaces, true, barInset);
    }

    internal static string Render(string yaml, Options options, IReadOnlyList<Workspace>? workspaces, bool useHelper = true, int barInset = 0) =>
        Render(Parse(yaml), options, workspaces, useHelper, barInset);

    static string Render(YamlStream stream, Options options, IReadOnlyList<Workspace>? workspaces, bool useHelper, int barInset)
    {
        var root = (YamlMappingNode)stream.Documents[0].RootNode;
        root.Children.Remove(new YamlScalarNode("win_tools"));
        var general = Mapping(root, "general");
        // While integrated, the helper checks visible bounds before focusing a window.
        general.Children[new YamlScalarNode("focus_follows_cursor")] = new YamlScalarNode(!useHelper && options.FocusFollowsCursor ? "true" : "false");
        var effects = Mapping(root, "window_effects");
        foreach (string name in new[] { "focused_window", "other_windows" })
        {
            var window = Mapping(effects, name);
            Mapping(window, "hide_title_bar").Children[new YamlScalarNode("enabled")] = new YamlScalarNode(options.HideTitleBars ? "true" : "false");
            if (name == "focused_window") Mapping(window, "border").Children[new YamlScalarNode("enabled")] = new YamlScalarNode(options.FocusBorder ? "true" : "false");
        }
        var gaps = Mapping(root, "gaps");
        gaps.Children[new YamlScalarNode("inner_gap")] = new YamlScalarNode($"{Math.Clamp(options.InnerGap, 0, 100)}px");
        var outer = Mapping(gaps, "outer_gap");
        foreach (string side in new[] { "top", "right", "bottom", "left" })
            outer.Children[new YamlScalarNode(side)] = new YamlScalarNode($"{Math.Clamp(options.OuterGap, 0, 100)}px");
        // A docked bar already reserves the Windows work area.
        if (useHelper && options.ZebarEnabled && barInset > 0)
        {
            gaps.Children[new YamlScalarNode("scale_with_dpi")] = new YamlScalarNode("true");
            outer.Children[new YamlScalarNode("top")] = new YamlScalarNode($"{Math.Clamp(options.OuterGap, 0, 100) + barInset}px");
        }
        // Ignore the transient popups and dedicated settings window even for
        // profiles copied before their ignore rule was introduced.
        if (!root.Children.TryGetValue(new YamlScalarNode("window_rules"), out var rulesNode) || rulesNode is not YamlSequenceNode rules)
        {
            rules = new YamlSequenceNode();
            root.Children[new YamlScalarNode("window_rules")] = rules;
        }
        rules.Children.Insert(0, new YamlMappingNode
        {
            { "commands", new YamlSequenceNode(new YamlScalarNode("ignore")) },
            { "match", new YamlSequenceNode(new YamlMappingNode
                {
                    { "window_process", new YamlMappingNode { { "equals", "WinTools.Launcher" } } },
                    { "window_title", new YamlMappingNode { { "regex", @"^Win Tools(?: \| (?:アプリランチャー|コマンドパレット|カレンダー|GlazeWM.*))?$" } } }
                }) }
        });
        if (useHelper && options.ZebarEnabled)
            rules.Children.Insert(0, new YamlMappingNode
            {
                { "commands", new YamlSequenceNode(new YamlScalarNode("ignore")) },
                { "match", new YamlSequenceNode(new YamlMappingNode
                    { { "window_process", new YamlMappingNode { { "equals", "zebar" } } } }) }
            });
        if (workspaces is { Count: > 0 })
        {
            general.Children[new YamlScalarNode("hide_method")] = new YamlScalarNode("cloak");
            // Windows itself controls which taskbar windows belong to the current desktop.
            general.Children[new YamlScalarNode("show_all_in_taskbar")] = new YamlScalarNode("true");
            root.Children[new YamlScalarNode("workspaces")] = new YamlSequenceNode(workspaces.Select(w => new YamlMappingNode
            {
                { "name", w.Name }, { "display_name", w.Caption }, { "bind_to_monitor", w.Index.ToString() }, { "keep_alive", "true" }
            }));
            if (root.Children.TryGetValue(new YamlScalarNode("keybindings"), out var bindingsNode) && bindingsNode is YamlSequenceNode bindings)
                for (int i = bindings.Children.Count - 1; i >= 0; i--)
                {
                    if (bindings.Children[i] is not YamlMappingNode binding ||
                        !binding.Children.TryGetValue(new YamlScalarNode("commands"), out var commandsNode) || commandsNode is not YamlSequenceNode commands) continue;
                    if (commands.Children.OfType<YamlScalarNode>().Any(c => IsWorkspaceCommand(c.Value))) bindings.Children.RemoveAt(i);
                }
            // A legacy rule may target a numbered Glaze workspace that no
            // longer exists in synchronized mode. Native membership is the
            // source for initial placement; retain the rule's other effects.
            for (int i = rules.Children.Count - 1; i >= 0; i--)
            {
                if (rules.Children[i] is not YamlMappingNode rule ||
                    !rule.Children.TryGetValue(new YamlScalarNode("commands"), out var commandsNode) || commandsNode is not YamlSequenceNode commands) continue;
                for (int j = commands.Children.Count - 1; j >= 0; j--)
                    if (commands.Children[j] is YamlScalarNode command && IsWorkspaceCommand(command.Value)) commands.Children.RemoveAt(j);
                if (commands.Children.Count == 0) rules.Children.RemoveAt(i);
            }
        }
        return Serialize(stream);
    }

    static string Serialize(YamlStream stream)
    {
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    internal static bool IsWorkspaceCommand(string? command)
    {
        if (command == null) return false;
        var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && words[0] is "focus" or "move" &&
            (words[1] == "--workspace" || words[1].Contains("workspace", StringComparison.Ordinal) && words[1] != "--workspace-in-direction");
    }
}
