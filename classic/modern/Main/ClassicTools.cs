// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;

namespace PCL;

internal static class ClassicTools
{
    internal static void AddEntries(Panel menu)
    {
        // Scales even out the glyphs' own padding so they read as large as the circled icons above (help, about).
        Add("投影管理", ModBase.Logo.IconButtonOpen, ChooseSchematicInstance, .76);
        Add("账号与皮肤库", ModBase.Logo.IconButtonEdit, OpenAccounts, .78);
        Add("日志", ClassicLogsPage.Glyph, () => ClassicLogsPage.Open(ModMain.FrmMain), .86);

        void Add(string title, string icon, Action action, double scale)
        {
            var item = new MyListItem { Title = title, Logo = icon, LogoScale = scale, Height = 36, MinPaddingRight = 35,
                IsScaleAnimationEnabled = false, Type = MyListItem.CheckType.Clickable };
            item.Click += (_, _) => action();
            menu.Children.Add(item);
        }
    }

    internal static void OpenHelp(string location) => ModBase.RunInThread(() =>
    {
        try {
            ModMain.HelpEntry entry;
            if (LauncherContentActions.RemoteHelpAddress(location) is { } address) {
                var markup = new UriBuilder(address) { Path = address.AbsolutePath[..^5] + ".xaml" };
                entry = new ModMain.HelpEntry(address.AbsoluteUri,
                    () => LauncherContentDownload.FetchTextAsync(address.AbsoluteUri, LauncherContentDownload.HelpMetadataBytes).GetAwaiter().GetResult(),
                    () => LauncherContentDownload.FetchTextAsync(markup.Uri.AbsoluteUri, LauncherContentDownload.MarkupBytes).GetAwaiter().GetResult());
                if (entry.IsEvent) throw new InvalidDataException("联网帮助链接需要指向一个帮助页面。");
            } else {
                string name = LauncherContentActions.LocalHelpName(location) ?? throw new InvalidDataException("帮助地址无效。");
                if (ModMain.HelpLoader.State != ModBase.LoadState.Finished) ModMain.HelpLoader.WaitForExit(ModBase.GetUuid());
                entry = ModMain.HelpLoader.Output.FirstOrDefault(item => MatchesHelpName(item, name)) ??
                    throw new FileNotFoundException("没有找到已加载的帮助条目。");
            }
            if (!entry.IsEvent || entry.EventType != CustomEvent.EventType.打开帮助) PageOtherHelp.OnItemClick(entry);
        } catch (Exception error) { Logger.Warn(error, "无法打开自定义帮助条目", LogBehavior.Toast); }
    });

    private static bool MatchesHelpName(ModMain.HelpEntry entry, string name) => new[] {
        Path.Combine(Paths.Base, "PCL", "Help"), Path.Combine(ModBase.PathTemp, "Help")
    }.Any(root => string.Equals(Path.GetRelativePath(root, entry.RawPath), name, StringComparison.OrdinalIgnoreCase));

    private static void ChooseSchematicInstance()
    {
        var instances = LauncherSchematicApplication.Instances();
        if (instances.Length == 0) { ModMain.Hint("当前没有可用的游戏实例。"); return; }
        int index = 0;
        if (instances.Length > 1) {
            int? selected = ModMain.MyMsgBoxSelect(instances.Select(instance => (IMyRadio)new MyRadioBox {
                Text = instance.Name, Checked = ReferenceEquals(instance, ModMinecraft.McInstanceSelected)
            }), "选择投影所在的实例", "打开", "取消");
            if (selected is not int result || result < 0 || result >= instances.Length) return;
            index = result;
        }
        if (ModMinecraft.McInstanceLock.BlocksNavigation(instances[index])) return;
        PageInstanceLeft.Instance = instances[index];
        ModMain.FrmMain.PageChange(FormMain.PageType.InstanceSetup, FormMain.PageSubType.InstanceSchematics);
    }

    private static void OpenAccounts() => ClassicAccountsPage.Open(ModMain.FrmMain);
}


internal static class LauncherMarkup
{
    internal static System.Xml.Linq.XElement PrepareFragment(string text) => PCLLF.Classic.ClassicFrontend.PrepareMarkup(text);
    internal static UIElement LoadFragment(System.Xml.Linq.XElement root) => PCLLF.Classic.ClassicFrontend.LoadMarkup(root);
    internal static UIElement ParseFragment(string text) => PCLLF.Classic.ClassicFrontend.RenderCustomContent(text);
    internal static string ExpandPublicTokens(string text, Func<string, string> escape) => PCLLF.Classic.ClassicFrontend.ExpandTokens(text, escape);
}
