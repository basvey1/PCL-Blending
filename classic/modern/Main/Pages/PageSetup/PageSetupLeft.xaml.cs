using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS;
using PCLLF.Presentation.Controls;

namespace PCL
{
    // Only LF original XAML/type/Handles/model identity adapters; all workflows are C#.
    public partial class PageSetupLeft
    {
        public PCL.FormMain.PageSubType PageID;
        private LegacyAuxiliaryNavigationController _controller;
        internal LegacyAuxiliaryNavigationController Controller
        {
            get
            {
                if (_controller is null)
                {
                    _controller = new LegacyAuxiliaryNavigationController(AuxiliaryPageRuntime.NavigationHost(() => (int)PageID, Value => PageID = (PCL.FormMain.PageSubType)Value), new LegacyAuxiliaryNavigationView() { Launch = new Func<MyListItemView>(() => this.ItemLaunch), UI = new Func<MyListItemView>(() => this.ItemUI), Link = new Func<MyListItemView>(() => this.ItemLink), System = new Func<MyListItemView>(() => this.ItemSystem) }, true);
                }

                return _controller;
            }
        }

        private void PageSetupLeft_Loaded(object sender, RoutedEventArgs e)
        {
            Controller.Loaded();
        }

        private void PageOtherLeft_Unloaded(object sender, RoutedEventArgs e)
        {
            Controller.Unloaded();
        }

        public PageSetupLeft()
        {
            __LfAttachOwnHandles();
            this.InitializeComponent();
            ItemJava.Check += (sender, args) => PageCheck((MyListItem)sender, args);
            ItemUpdate.Logo = ModBase.Logo.IconButtonRefresh;
            ItemUpdate.Check += (sender, args) => PageCheck((MyListItem)sender, args);
            ItemPersonal.Logo = ModBase.Logo.IconButtonPersonalSettings;
            ItemPersonal.Check += (sender, args) => PageCheck((MyListItem)sender, args);
            ArrangeGroups();
            Controller.InitializePageId();
        }

        // ---------- Groups ----------
        // The settings in three groups, each named after what its settings are about (as in the workbench):
        // 游戏 (启动选项, Java, 游戏设置同步), 资源与存档 (下载与资源, 备份与还原) and 启动器 (个性化, 通用, 更新).
        // 下载与资源 and 备份与还原 are sections of the launcher settings page (通用 shows the rest).
        internal MyListItem ItemDownload { get; private set; }
        internal MyListItem ItemBackup { get; private set; }
        private TextBlock _resourcesCaption;
        private const string DownloadLogo = "M955 610h-59c-15 0-29 13-29 29v196c0 15-13 29-29 29h-649c-15 0-29-13-29-29v-196c0-15-13-29-29-29h-59c-15 0-29 13-29 29V905c0 43 35 78 78 78h787c43 0 78-35 78-78V640c0-15-13-29-29-29zM492 740c11 11 29 11 41 0l265-265c11-11 11-29 0-41l-41-41c-11-11-29-11-41 0l-110 110c-11 11-33 3-33-13V68C571 53 555 39 541 39h-59c-15 0-29 13-29 29v417c0 17-21 25-33 13l-110-110c-11-11-29-11-41 0L226 433c-11 11-11 29 0 41L492 740z";

        private void ArrangeGroups()
        {
            ItemLaunch.Title = "启动选项";
            ItemSystem.Title = "通用";
            ItemDownload = SectionItem("下载与资源", FormMain.PageSubType.SetupDownload, DownloadLogo, .8);
            ItemBackup = SectionItem("备份与还原", FormMain.PageSubType.SetupBackup, ModBase.Logo.IconButtonSave, .85);
            _resourcesCaption = Caption("资源与存档", first: false);
            PanItem.Children.Clear();
            foreach (UIElement element in new UIElement[] {
                Caption("游戏", first: true), ItemLaunch, ItemJava, ItemPersonal, ItemLink,
                _resourcesCaption, ItemDownload, ItemBackup,
                Caption("启动器", first: false), ItemUI, ItemSystem, ItemUpdate })
                PanItem.Children.Add(element);
            // The two sections follow the launcher settings entry (hidden with it, and in the modpack mode).
            var visibility = global::System.ComponentModel.DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(UIElement));
            visibility.AddValueChanged(ItemSystem, (_, _) => RefreshSections());
            visibility.AddValueChanged(ItemUI, (_, _) => RefreshSections());
            RefreshSections();
        }

        private void RefreshSections()
        {
            var shown = !ModModpackMode.Enabled && ItemSystem.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            ItemDownload.Visibility = ItemBackup.Visibility = _resourcesCaption.Visibility = shown;
        }

        private MyListItem SectionItem(string title, FormMain.PageSubType route, string logo, double scale)
        {
            var reset = new MyIconButton { Tag = (int)route, ToolTip = "初始化本页设置", Logo = ModBase.Logo.IconButtonRefresh, LogoScale = .9 };
            ToolTipService.SetInitialShowDelay(reset, 200);
            reset.Click += Reset;
            var item = new MyListItem { Title = title, Tag = (int)route, Logo = logo, LogoScale = scale, Height = 36, MinPaddingRight = 35,
                IsScaleAnimationEnabled = false, Type = MyListItem.CheckType.RadioBox, VerticalAlignment = VerticalAlignment.Top,
                Buttons = new[] { reset } };
            item.Check += (sender, args) => PageCheck((MyListItem)sender, args);
            return item;
        }

        // A small group caption, as in the download sidebar.
        private static TextBlock Caption(string text, bool first) =>
            new TextBlock { Text = text, Margin = new Thickness(13, first ? 2 : 16, 5, 4), Opacity = .6, FontSize = 12, IsHitTestVisible = false };

        private void PageCheck(PCL.MyListItem sender, EventArgs e)
        {
            Controller.PageCheck(sender);
        }

        public object PageGet(PCL.FormMain.PageSubType ID = (PCL.FormMain.PageSubType)(-1))
        {
            return (PCL.MyPageRight)Controller.PageGet((int)ID);
        }

        public void PageChange(PCL.FormMain.PageSubType ID, bool Force = false)
        {
            Controller.PageChange((int)ID, Force);
        }

        private static void PageChangeRun(PCL.MyPageRight Target)
        {
            LegacyAuxiliaryNavigationController.PageChangeRun(AuxiliaryPageRuntime.NavigationHost(null, null), Target);
        }

        public void Reset(object sender, EventArgs e)
        {
            Controller.Reset(sender);
        }
    }
}
