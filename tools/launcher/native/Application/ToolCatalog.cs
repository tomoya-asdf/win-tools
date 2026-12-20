namespace WinTools;

// Only icon decoration is UI-specific; catalog definitions and discovery are shared.
static class Catalog
{
    internal static Tool[] Builtins() => ToolCatalog.Builtins().ToArray();
    public static List<Tool> Read(string? folder)
    {
        var overrides=ToolIcons.Overrides();
        Tool WithIcon(Tool tool) => tool with { IconId=overrides.GetValueOrDefault(ToolIcons.OverrideKey(tool)) };
        if(folder!=null)return ToolCatalog.Apps(folder).Select(WithIcon).ToList();
        return ToolCatalog.Builtins().Concat(ToolCatalog.Apps(CorePaths.UserTools)).Select(WithIcon)
            .Concat(ToolCatalog.Custom()).Concat(WorkspaceStore.Catalog()).ToList();
    }
}
