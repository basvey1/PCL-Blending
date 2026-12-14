// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using PCLLF.Wpf.Glass;
using static PCL.FormMain.PageSubType;

namespace PCL;

/// <summary>
/// The settings sidebar, in three groups, each named after what its settings are about:
/// 游戏 (启动选项, Java, 游戏设置同步), 资源与存档 (下载与资源, 备份与还原) and 启动器 (个性化, 通用, 更新).
/// The modpack mode keeps a short list: its launcher page holds everything it allows.
/// </summary>
internal static class GlassSettingsSidebar {
    internal static IReadOnlyList<GlassSidebarItem> Build(FormMain window) {
        bool pack = ModModpackMode.Enabled;
        var choices = new List<GlassSidebarItem> {
            Header("游戏"),
            Item("启动选项", SetupLaunch, GlassSidebarIcons.Launch, reset: !pack),
            Item("Java", SetupJava, GlassJavaGraphics.Icon),
            Item("游戏设置同步", SetupPersonal, ModBase.Logo.IconButtonPersonalSettings)
        };
        if (!pack) {
            choices.Add(Header("资源与存档"));
            choices.Add(Item("下载与资源", SetupDownload, GlassSidebarIcons.Download, reset: true));
            choices.Add(Item("备份与还原", SetupBackup, ModBase.Logo.IconButtonSave, reset: true));
        }
        choices.Add(Header("启动器"));
        if (!pack) choices.Add(Item("个性化", SetupUI, GlassSidebarIcons.Personalization, reset: true));
        choices.Add(Item(pack ? "启动器" : "通用", SetupSystem, GlassSidebarIcons.System, reset: !pack));
        choices.Add(Item("更新", SetupUpdate, ModBase.Logo.IconButtonRefresh));
        return choices;

        static GlassSidebarItem Header(string text) => new() { Label = text, IsHeader = true };

        GlassSidebarItem Item(string text, FormMain.PageSubType route, string icon, bool reset = false) => new() {
            Label = text,
            IconData = icon,
            IsSelected = window.GlassSettingsSubPage == route,
            Invoked = () => window.PageChange(FormMain.PageType.Setup, route),
            Actions = reset ? [new GlassSidebarAction {
                ToolTip = "初始化本页设置", IconData = ModBase.Logo.IconButtonRefresh,
                Invoked = () => Reset(window, route, text)
            }] : Array.Empty<GlassSidebarAction>()
        };
    }

    private static void Reset(FormMain window, FormMain.PageSubType route, string label) {
        if (route == SetupUI) {
            window.PageChange(FormMain.PageType.Setup, SetupUI);
            window.ResetGlassPersonalization();
            return;
        }
        if (ModMain.MyMsgBox($"是否要初始化「{label}」中的所有设置？该操作不可撤销。",
            "初始化确认", "初始化", "取消", IsWarn: true) != 1) return;
        if (route == SetupLaunch) window.ResetGlassLaunchOptions();
        else window.ResetGlassSystemSection(route);
        window.PageChange(FormMain.PageType.Setup, route);
    }
}
