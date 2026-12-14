using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceSidebarChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        using var files = new FileTaskScope(environment);
        var main = FileTaskShell.Install();
        string root = Path.Combine(files.Root, "sidebar", "versions", "fixture");
        Directory.CreateDirectory(root);
        var owner = new ModMinecraft.McInstance(root);
        LauncherInstanceContext.Instance = owner;
        owner.Load();
        owner.DisplayType = ModMinecraft.McInstanceCardType.API;
        main.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceKeybindings);
        var items = main.GlassInstanceNavigation.Sidebar();
        Native.Check(items.Any(item => item.Label == "按键管理" && item.IsSelected && item.IconData.Length > 0),
            "The native sidebar lost the selected keybinding route or its icon.");
        var modRefresh = items.Single(item => item.Label == "模组").Actions.Single();
        var screenshotRefresh = items.Single(item => item.Label == "截图").Actions.Single();
        Native.Check(modRefresh.ToolTip == screenshotRefresh.ToolTip && modRefresh.IconData == screenshotRefresh.IconData,
            "The mod sidebar row does not use the shared resource refresh action.");
        Native.Check(main.GlassInstanceNavigation.GetPage(FormMain.PageSubType.InstanceKeybindings) is PageInstanceKeybindings,
            "The sidebar does not mount the native keybinding page.");
        environment.AssertNoForbiddenIo();
    }
}
