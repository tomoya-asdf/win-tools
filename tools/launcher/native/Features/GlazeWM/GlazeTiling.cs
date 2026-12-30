namespace WinTools;

static class GlazeTiling
{
    internal static readonly Dictionary<string, string> Styles = new()
    {
        ["horizontal"] = "水平タイル", ["vertical"] = "垂直タイル", ["floating"] = "Floating",
        ["left"] = "Tile（主窓左）", ["right"] = "Tile Left（主窓右）",
        ["down"] = "Tile Bottom（主窓下）", ["up"] = "Tile Top（主窓上）"
    };
    static readonly string[] Cycle = ["floating", "left", "right", "down", "up"];
    internal static string Next(string style, int delta)
    {
        int index = Array.IndexOf(Cycle, style);
        if (index < 0) index = style == "vertical" ? 4 : 0;
        return Cycle[(index + delta + Cycle.Length) % Cycle.Length];
    }
    internal static bool Master(string? style) => style is "left" or "right" or "down" or "up";
    internal static string Actual(GlazeWorkspace workspace) =>
        workspace.Windows.Any(w => w.State?.Type == "floating") && !workspace.Windows.Any(w => w.State?.Type == "tiling")
            ? "floating" : workspace.Container.TilingDirection == "vertical" ? "vertical" : "horizontal";

    internal sealed record Settings(int Masters = 1, int Columns = 1, double Ratio = .5)
    {
        internal Settings Change(string? action) => new(
            Math.Clamp(Masters + (action == "masters-more" ? 1 : action == "masters-less" ? -1 : 0), 1, 64),
            Math.Clamp(Columns + (action == "columns-more" ? 1 : action == "columns-less" ? -1 : 0), 1, 16),
            action == "reset" || !double.IsFinite(Ratio) ? .5 : Math.Clamp(Ratio, .05, .95));
    }

    internal sealed record Step(string Id, string Command);
    static GlazeContainer[] Tiles(GlazeContainer node) => node.Children
        .Where(c => c.Type == "split" || c.State?.Type == "tiling").ToArray();

    internal static Settings Measure(GlazeContainer root, string? style, Settings settings)
    {
        var groups = Tiles(root);
        if (!Master(style) || groups.Length < 2) return settings;
        var main = groups[style is "right" or "down" ? ^1 : 0];
        return main.TilingSize is > 0 and < 1 && main.Windows().Count() == settings.Masters
            ? settings with { Ratio = Math.Round(main.TilingSize.Value, 4) } : settings;
    }

    // Logical order starts with the master area, even on the right or bottom.
    internal static string[] Order(GlazeContainer root, string style, Settings settings)
    {
        var ids = root.Windows().Where(w => w.State?.Type == "tiling").Select(w => w.Id).ToArray();
        if (style is not ("right" or "down") || ids.Length <= settings.Masters) return ids;
        return [.. ids[^settings.Masters..], .. ids[..^settings.Masters]];
    }

    internal static bool Swap(string[] ids, string id, string action)
    {
        int i = Array.IndexOf(ids, id);
        if (i < 0 || ids.Length < 2) return false;
        int j = action == "swap-master" ? 0 : (i + (action == "swap-next" ? 1 : ids.Length - 1)) % ids.Length;
        (ids[i], ids[j]) = (ids[j], ids[i]);
        return i != j;
    }

    internal sealed record Target(string Axis, string[][] Groups, int Main, double Ratio);
    internal static Target Layout(string[] ids, string style, Settings settings)
    {
        string axis = style is "left" or "right" or "horizontal" ? "horizontal" : "vertical";
        if (!Master(style)) return new(axis, ids.Select(id => new[] { id }).ToArray(), -1, 0);
        int n = Math.Min(settings.Masters, ids.Length);
        if (n == ids.Length)
            return new(n <= 1 ? axis : Cross(axis), ids.Select(id => new[] { id }).ToArray(), -1, 0);
        var groups = new List<string[]>();
        int columns = Math.Min(settings.Columns, ids.Length - n);
        for (int i = n; columns > 0; columns--)
        {
            int end = i + (ids.Length - i) / columns;
            groups.Add(ids[i..end]);
            i = end;
        }
        int main = style is "left" or "up" ? 0 : groups.Count;
        groups.Insert(main, ids[..n]);
        return new(axis, groups.ToArray(), main, settings.Ratio);
    }
    static string Cross(string axis) => axis == "horizontal" ? "vertical" : "horizontal";
    static Step Back(string id, string axis) => new(id, "move --direction " + (axis == "horizontal" ? "left" : "up"));

    // Only move toward a known sibling or lift a split's first leaf into
    // its parent. A move beyond a flat workspace could cross monitors.
    internal static Step? Plan(GlazeContainer root, Target target)
    {
        if (root.TilingDirection != target.Axis) return new(root.Id, "set-tiling-direction " + target.Axis);
        var nodes = Tiles(root);
        string cross = Cross(target.Axis);
        for (int i = 0; i < target.Groups.Length; i++)
        {
            var group = target.Groups[i];
            var node = nodes[i];
            var children = Tiles(node);
            if (node.Type == "split" && node.TilingDirection == cross && group.Length > 1 &&
                children.Length <= group.Length && children.All(c => group.Contains(c.Id)))
            {
                if (children.Length == group.Length)
                {
                    for (int j = 0; j < children.Length; j++)
                        if (children[j].Id != group[j]) return Back(group[j], cross);
                    continue;
                }
                if (i + 1 < nodes.Length && group.Contains(nodes[i + 1].Id)) return Back(nodes[i + 1].Id, target.Axis);
            }
            if (node.Id == group[0] && group.Length == 1) continue;

            // Preserve completed groups. Flatten only the unfinished suffix,
            // then gather the next group in place before wrapping its leader.
            if (nodes.Skip(i).FirstOrDefault(c => c.Type == "split") is { } split)
            {
                string parentAxis = target.Axis;
                while (Tiles(split).FirstOrDefault(c => c.Type == "split") is { } nested)
                {
                    parentAxis = split.TilingDirection!;
                    split = nested;
                }
                var leaves = Tiles(split);
                return leaves.Length switch
                {
                    0 => throw new InvalidOperationException("空の分割です。"),
                    1 => new(leaves[0].Id, "toggle-tiling-direction"),
                    _ => Back(leaves[0].Id, parentAxis)
                };
            }
            for (int j = 0; j < group.Length; j++)
                if (nodes[i + j].Id != group[j]) return Back(group[j], target.Axis);
            return new(node.Id, "toggle-tiling-direction");
        }
        return null;
    }

    // A workspace that was merely hidden retains its live split proportions.
    internal static bool NeedsRatio(GlazeContainer root, Target target, GlazeContainer? before, HashSet<string> fresh)
    {
        if (target.Main < 0) return false;
        var nodes = Tiles(root);
        if (nodes.Length == target.Groups.Length && nodes[target.Main].TilingSize is double actual &&
            Math.Abs(actual - target.Ratio) < .0005) return false;
        if (before is { IsDisplayed: false } && root.IsDisplayed && nodes.Length == target.Groups.Length)
        {
            var previous = Tiles(before);
            if (previous.Length == nodes.Length && previous[target.Main].TilingSize != nodes[target.Main].TilingSize) return true;
        }
        return before == null || target.Groups.SelectMany(g => g).Any(fresh.Contains) ||
            before.Windows().Count(w => w.State?.Type == "tiling") != target.Groups.Sum(g => g.Length);
    }

    // Glaze redistributes the remainder proportionally. A second pass
    // reduces rounding and redistribution error when there are 3+ siblings.
    static async Task Sizes(GlazeClient client, GlazeContainer root, Target target)
    {
        async Task Set(GlazeContainer parent, string axis, int main = -1)
        {
            var nodes = Tiles(parent);
            if (nodes.Length < 2) return;
            string dimension = axis == "horizontal" ? "width" : "height";
            double share = main < 0 ? 1d / nodes.Length : (1 - target.Ratio) / (nodes.Length - 1);
            if (nodes.Select((node, i) => node.TilingSize is double current &&
                Math.Abs(current - (i == main ? target.Ratio : share)) < .0005).All(matches => matches)) return;
            for (int pass = 0; pass < (nodes.Length > 2 ? 2 : 1); pass++)
            {
                foreach (var i in Enumerable.Range(0, nodes.Length).OrderBy(i => i == main))
                {
                    if (nodes.Length == 2 && i != (main < 0 ? 0 : main)) continue;
                    double percent = (i == main ? target.Ratio : share) * 100;
                    await client.Command(FormattableString.Invariant($"size --{dimension} {percent:0.###}%"), nodes[i].Windows().First().Id);
                }
            }
        }
        foreach (var group in Tiles(root).Where(c => c.Type == "split")) await Set(group, Cross(target.Axis));
        await Set(root, target.Axis, target.Main);
    }

    internal static async Task<bool> Arrange(GlazeClient client, GlazeWorkspace workspace, Target target, bool reset = false)
    {
        var root = workspace.Container;
        var ids = target.Groups.SelectMany(g => g).ToHashSet();
        int limit = 12 + ids.Count * (ids.Count + 6);
        bool changed = false;
        var seen = new HashSet<string>();
        static string Tree(GlazeContainer node) => node.Type == "window" ? node.Id :
            node.TilingDirection + "(" + string.Join(",", Tiles(node).Select(Tree)) + ")";
        while (true)
        {
            if (root.Windows().Any(w => w.ActiveDrag != null) ||
                !ids.SetEquals(root.Windows().Where(w => w.State?.Type == "tiling").Select(w => w.Id))) return changed;
            if (Plan(root, target) is not { } step) break;
            if (--limit < 0 || !seen.Add(Tree(root)))
                throw new InvalidOperationException("分割構成を変更できませんでした。");
            await client.Command(step.Command, step.Id);
            changed = true;
            var current = (await client.Snapshot()).Workspaces.FirstOrDefault(w => w.Container.Id == root.Id &&
                w.Container.IsDisplayed == workspace.Container.IsDisplayed);
            if (current == null) return true;
            root = current.Container;
        }
        if (reset || changed && target.Main >= 0) await Sizes(client, root, target);
        if (changed && root.IsDisplayed) await client.Command("wm-redraw");
        return changed || reset;
    }
}
