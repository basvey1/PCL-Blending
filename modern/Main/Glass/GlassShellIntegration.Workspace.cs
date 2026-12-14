// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using Page = PCL.FormMain.PageType;
using Route = PCL.FormMain.PageSubType;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private GlassWorkspacePage? _activeWorkspacePage;
    private GlassLaunchOptionsPage? _globalLaunchOptions;
    internal bool HasOpenNativeDialog => _directMessage is IGlassModalState { IsModalOpen: true };

    internal bool IsCurrentWorkspacePage(FrameworkElement page) =>
        ReferenceEquals(_activeWorkspacePage, page) &&
        _directPage is { } route && route.Page == _owner.PageCurrent.Page && route.SubPage == _owner.PageCurrentSub;

    private bool IsWorkspaceRoute(Page page, Route route) => page switch {
        Page.Download => route == Route.DownloadInstall,
        Page.Setup => route is Route.SetupLaunch or Route.SetupSystem or Route.SetupDownload or Route.SetupBackup or Route.SetupPersonal,
        Page.Other => route == Route.OtherTest,
        Page.InstanceSetup => route is Route.InstanceOverall or Route.InstanceSetup or Route.InstanceModify or Route.InstancePersonal or Route.InstancePackUpdate or Route.InstanceKeybindings or Route.InstanceClone or Route.InstanceRestorePoints or Route.InstanceExport or Route.InstanceMod or Route.InstanceModDisabled ||
            route is Route.InstanceMmcMove or Route.InstanceMmcPlatformOrigin &&
            _owner.GlassInstanceNavigation.Context.IsMmcFamily,
        _ => false
    };

    private GlassWorkspacePage GetWorkspacePage(Page page, Route route) => (page, route) switch {
        (Page.Download, Route.DownloadInstall) => ModMain.FrmDownloadInstall ??= new PageDownloadInstall(),
        (Page.Setup, Route.SetupLaunch) => GlobalLaunchOptions,
        (Page.Setup, Route.SetupSystem) => SystemSection((GlassWorkspacePage)ModModpackMode.LauncherSettingsPage(), Route.SetupSystem),
        (Page.Setup, Route.SetupDownload) => SystemSection(_downloadSettings ??= new PageSetupSystem(), Route.SetupDownload),
        (Page.Setup, Route.SetupBackup) => SystemSection(_backupSettings ??= new PageSetupSystem(), Route.SetupBackup),
        (Page.Setup, Route.SetupPersonal) => ModMain.FrmSetupPersonal ??= new PageSetupPersonal(),
        (Page.Other, Route.OtherTest) => ModMain.FrmOtherTest ??= new PageOtherTest(),
        _ => (GlassWorkspacePage)_owner.GlassInstanceNavigation.GetPage(route)
    };

    // 下载与资源, 备份与还原 and 通用 are sections of the launcher settings page, each on its own page instance (a page
    // cannot stand in for itself during a page transition). The modpack mode's compact page has no sections.
    private PageSetupSystem? _downloadSettings, _backupSettings;
    private static GlassWorkspacePage SystemSection(GlassWorkspacePage page, Route section)
    {
        if (page is PageSetupSystem settings) settings.ShowSection(section);
        return page;
    }

    internal void ResetSystemSection(Route section)
    {
        if (IsWorkspaceRoute(Page.Setup, section) && GetWorkspacePage(Page.Setup, section) is PageSetupSystem settings) settings.Reset();
    }

    private GlassLaunchOptionsPage GlobalLaunchOptions => _globalLaunchOptions ??= new GlassLaunchOptionsPage(_owner);
    internal void PrepareWorkspacePage(Page page)
    {
        if (page == Page.Download) GetWorkspacePage(page, Route.DownloadInstall);
        else if (page == Page.Setup) GetWorkspacePage(page, Route.SetupLaunch);
    }
    internal void ResetGlobalLaunchOptions() => GlobalLaunchOptions.Reset();

    private ScrollViewer? ActiveWorkspaceScroll => _activeWorkspacePage?.Scroll;

    private void RefreshWorkspacePalette() => _activeWorkspacePage?.RefreshPalette();

    internal PageInstanceKeybindings? ActiveKeybindings =>
        _activeWorkspacePage is PageInstanceKeybindings keys && IsCurrentWorkspacePage(keys) ? keys : null;
}
