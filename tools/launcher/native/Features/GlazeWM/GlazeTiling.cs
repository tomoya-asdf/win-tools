namespace WinTools;

static class GlazeTiling
{
    internal static readonly Dictionary<string, string> Styles = new()
    {
        ["horizontal"] = "水平タイル", ["vertical"] = "垂直タイル", ["floating"] = "フロート",
        ["left"] = "主窓左（左に1枚）", ["right"] = "主窓右（右に1枚）",
        ["down"] = "主窓下（下に1枚）", ["up"] = "主窓上（上に1枚）"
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

    internal sealed record Step(string Id, string Command);
    static GlazeContainer[] Tiles(GlazeContainer node) => node.Children
        .Where(c => c.Type == "split" || c.State?.Type == "tiling").ToArray();

    // Plan just one edit, then read the actual tree again. GlazeWM can collapse
    // split nodes on any move and a move past the workspace edge changes monitors.
    internal static Step? Plan(GlazeContainer root, string style)
    {
        var tiles = Tiles(root);
        var axis = style is "left" or "right" or "horizontal" ? "horizontal" : "vertical";
        var stack = axis == "horizontal" ? "vertical" : "horizontal";
        Step? Orient(string direction) => root.TilingDirection == direction ? null :
            new(root.Id, "set-tiling-direction " + direction);
        if (tiles.Length == 0) return Orient(axis);
        bool first = style is "left" or "up";
        // A new window opened beside the master can join the existing
        // stack directly, preserving the sizes and order of its siblings.
        if (Master(style) && tiles.Length == 3 && root.TilingDirection == axis &&
            tiles[first ? 0 : 2].Type == "window" && tiles[1].Type == "window" &&
            tiles[first ? 2 : 0] is { Type: "split" } existing && existing.TilingDirection == stack)
        {
            string towardStack = style switch { "left" => "right", "right" => "left", "up" => "down", _ => "up" };
            return new(tiles[1].Id, "move --direction " + towardStack);
        }
        if (Master(style) && tiles.Length == 2)
        {
            var master = tiles[first ? 0 : 1];
            var other = tiles[first ? 1 : 0];
            if (master.Type == "window" && (other.Type == "window" ||
                other.TilingDirection == stack && Tiles(other).All(w => w.Type == "window")))
                return Orient(axis);
        }

        // Lift one leaf at a time into an ancestor on the perpendicular
        // axis. A singleton split can be removed directly by toggling it.
        if (tiles.FirstOrDefault(t => t.Type == "split") is { } split)
        {
            while (Tiles(split).FirstOrDefault(t => t.Type == "split") is { } nested) split = nested;
            var children = Tiles(split);
            if (children.Length == 0) return null;
            if (children.Length == 1) return new(children[0].Id, "toggle-tiling-direction");
            var liftAxis = split.TilingDirection == "vertical" ? "horizontal" : "vertical";
            return Orient(liftAxis) ?? new(children[0].Id, liftAxis == "horizontal" ? "move --direction left" : "move --direction up");
        }
        if (!Master(style) || tiles.Length <= 2) return Orient(axis);

        // Moving a direct child perpendicular to a flat workspace wraps all
        // its siblings in a single split. Never do this with a lone window.
        return Orient(stack) ?? new(tiles[first ? 0 : ^1].Id, "move --direction " + style);
    }

    internal static async Task Arrange(GlazeClient client, GlazeWorkspace workspace, string style)
    {
        var root = workspace.Container;
        int limit = 8 + 4 * workspace.Windows.Count();
        Step? last = null;
        while (Plan(root, style) is { } step)
        {
            if (step == last || --limit < 0)
                throw new InvalidOperationException("分割構成を変更できませんでした。");
            if (root.Windows().Any(w => w.ActiveDrag != null)) return;
            await client.Command(step.Command, step.Id);
            last = step;
            var current = (await client.Snapshot()).Displayed.FirstOrDefault(w => w.Container.Id == root.Id);
            if (current == null) return;
            root = current.Container;
        }
        if (last != null) await client.Command("wm-redraw");
    }
}
