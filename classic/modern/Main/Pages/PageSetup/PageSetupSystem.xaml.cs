using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCLCS;

namespace PCL
{
    // Original LF XAML fields/Handles and public entry points remain typed; business lives in C#.
    public partial class PageSetupSystem
    {
        internal Func<bool> ConfirmPrereleaseUpdates = () => ModMain.MyMsgBox(
            "预发布版本可能存在尚未发现的问题，稳定性不及正式发布版。\r\n\r\n启用后将同时接收正式发布版和预发布版的启动器更新。是否继续？",
            "接收预发布版更新", "启用预发布更新", "取消", IsWarn: true) == 1;
        private LegacyPageSetupSystemController _controller;
        internal LegacyPageSetupSystemController Controller
        {
            get
            {
                if (_controller is null)
                {
                    _controller = new LegacyPageSetupSystemController(SetupPageRuntime.SystemHost, new LegacyPageSetupSystemView() { UpdatesOnSeparatePage = true, Page = new Func<DependencyObject>(() => this), ComboLauncherUpdateSource = () => ComboLauncherUpdateSource, ComboLauncherUpdateChannel = () => ComboLauncherUpdateChannel, ConfirmPrereleaseUpdates = () => ConfirmPrereleaseUpdates, PanBack = new Func<ScrollViewer>(() => this.PanBack), PanMain = new Func<StackPanel>(() => this.PanMain), ComboDownloadSource = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboDownloadSource), ComboDownloadVersion = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboDownloadVersion), SliderDownloadThread = new Func<PCLLF.Presentation.Controls.MySliderView>(() => this.SliderDownloadThread), SliderDownloadSpeed = new Func<PCLLF.Presentation.Controls.MySliderView>(() => this.SliderDownloadSpeed), ComboDownloadMod = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboDownloadMod), ComboDownloadTranslateV2 = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboDownloadTranslateV2), ComboModLocalNameStyle = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboModLocalNameStyle), CheckHelpChinese = new Func<PCLLF.Presentation.Controls.MyCheckBoxView>(() => this.CheckHelpChinese), LabLauncherVersion = new Func<TextBlock>(() => this.LabLauncherVersion), ComboSystemActivity = new Func<PCLLF.Presentation.Controls.MyComboBoxView>(() => this.ComboSystemActivity), TextSystemCache = new Func<PCLLF.Presentation.Controls.MyTextBoxView>(() => this.TextSystemCache), BtnSystemUpdate = new Func<PCLLF.Presentation.Controls.MyButtonView>(() => this.BtnSystemUpdate), BtnSystemSettingExp = new Func<PCLLF.Presentation.Controls.MyButtonView>(() => this.BtnSystemSettingExp), BtnSystemSettingImp = new Func<PCLLF.Presentation.Controls.MyButtonView>(() => this.BtnSystemSettingImp), LabModpackMode = new Func<TextBlock>(() => this.LabModpackMode), CheckModpackMode = new Func<PCLLF.Presentation.Controls.MyCheckBoxView>(() => this.CheckModpackMode), CardDebug = new Func<PCLLF.Presentation.Controls.MyCardView>(() => this.CardDebug), PanDebugAnim = new Func<Grid>(() => this.PanDebugAnim), SliderDebugAnim = new Func<PCLLF.Presentation.Controls.MySliderView>(() => this.SliderDebugAnim), CheckDebugSkipCopy = new Func<PCLLF.Presentation.Controls.MyCheckBoxView>(() => this.CheckDebugSkipCopy), CheckDebugMode = new Func<PCLLF.Presentation.Controls.MyCheckBoxView>(() => this.CheckDebugMode), CheckDebugDelay = new Func<PCLLF.Presentation.Controls.MyCheckBoxView>(() => this.CheckDebugDelay) });
                }

                return _controller;
            }
        }

        public PageSetupSystem()
        {
            Initialized += InitLauncherUpdateSource;
            __LfAttachOwnHandles();
            this.InitializeComponent();
            RefreshBackupRetention();
            Loaded += (_, _) => { RefreshBackupStorage(); RefreshBackupRetention(); };
        }

        private void InitLauncherUpdateSource(object sender, EventArgs e) => Controller.InitializeLauncherUpdates();
        private void RefreshUpdateChannel() => Controller.RefreshUpdateChannel();
        private void UpdateChannelChanged(object sender, SelectionChangedEventArgs e) => Controller.UpdateChannelChanged();

        private void PageSetupSystem_Loaded(object sender, RoutedEventArgs e)
        {
            Controller.Loaded();
        }

        public void Reload()
        {
            Controller.Reload();
            RefreshBackupRetention();
        }

        internal void RefreshModpackSwitch()
        {
            Controller.RefreshModpackSwitch();
        }

        private void ModpackModeChanged(object sender, bool User)
        {
            Controller.ModpackModeChanged(sender, User);
        }

        public void Reset()
        {
            Settings.Reset("LaunchWorldBackupKeepAll");
            Settings.Reset("LaunchEnvironmentHistoryAutoCleanup");
            Controller.Reset();
            RefreshBackupRetention();
        }

        // ---------- Sections ----------
        // The settings sidebar shows this page as three entries, each with its own cards:
        // 下载与资源 (下载, 社区资源), 备份与还原 (世界备份与环境还原点) and 通用 (辅助功能, 启动器, 调试选项).
        private FormMain.PageSubType? _section;

        private FrameworkElement[] SectionCards(FormMain.PageSubType? section) => section switch
        {
            FormMain.PageSubType.SetupDownload => new FrameworkElement[] { CardDownloadSettings, CardCommunity },
            FormMain.PageSubType.SetupBackup => new FrameworkElement[] { CardBackupSettings },
            FormMain.PageSubType.SetupSystem => new FrameworkElement[] { CardAccessibility, CardLauncherSettings, CardDebug },
            _ => new FrameworkElement[] { CardDownloadSettings, CardBackupSettings, CardCommunity, CardAccessibility, CardLauncherSettings, CardDebug }
        };

        /// <summary>Shows only the cards of <paramref name="section"/> (SetupDownload, SetupBackup or SetupSystem).</summary>
        internal void ShowSection(FormMain.PageSubType section)
        {
            if (_section == section) return;
            _section = section;
            FrameworkElement[] shown = SectionCards(section);
            bool first = true;
            foreach (FrameworkElement card in SectionCards(null))
            {
                bool visible = Array.IndexOf(shown, card) >= 0;
                card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (!visible) continue;
                // The first card keeps the page's top spacing.
                card.Margin = new Thickness(card.Margin.Left, first ? 15 : 0, card.Margin.Right, 15);
                first = false;
            }
        }

        /// <summary>Resets the settings of the cards shown (the whole page without a section).</summary>
        internal void ResetSection()
        {
            if (_section is not { } section) { Reset(); return; }
            string name = section switch
            {
                FormMain.PageSubType.SetupDownload => "下载与资源",
                FormMain.PageSubType.SetupBackup => "备份与还原",
                _ => "通用"
            };
            try
            {
                if (section == FormMain.PageSubType.SetupBackup)
                {
                    Settings.Reset("LaunchWorldBackupKeepAll");
                    Settings.Reset("LaunchEnvironmentHistoryAutoCleanup");
                }
                foreach (FrameworkElement card in SectionCards(section)) SetupPageRuntime.Common.ResetSettings(card);
                Logger.Info($"已初始化{name}设置");
                ModMain.Hint($"已初始化{name}设置！", ModMain.HintType.Green);
            }
            catch (Exception error) { Logger.Error(error, $"初始化{name}设置失败", LogBehavior.Alert); }
            Reload();
        }

        private void SliderLoad()
        {
            Controller.SliderLoad();
        }

        private void SliderDownloadThread_PreviewChange(object sender, ModBase.RouteEventArgs e)
        {
            Controller.DownloadThreadPreview();
        }

        private void CheckDebugMode_Change()
        {
            Controller.DebugModeChanged();
        }

        private void BtnSystemUpdate_Click(object sender, EventArgs e)
        {
            Controller.CheckUpdate();
        }

        private void BtnSystemSettingExp_Click(object sender, MouseButtonEventArgs e)
        {
            Controller.ExportSettings();
        }

        private void BtnSystemSettingImp_Click(object sender, MouseButtonEventArgs e)
        {
            Controller.ImportSettings();
        }
    }
}
