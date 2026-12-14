// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace PCLLF.Wpf.Glass;

/// <summary>A presentation snapshot. The shell never reads launcher settings or game data.</summary>
public sealed record GlassLauncherViewState
{
    public bool IsHome { get; init; } = true;
    public int SelectedNavigationId { get; init; }
    public string PageTitle { get; init; } = string.Empty;
    public bool IsResourceList { get; init; }
    public bool CanGoBack { get; init; }
    public string AccountName { get; init; } = "未登录";
    public ImageSource AccountAvatar { get; init; }
    /// <summary>How the account signs in: 正版登录, 离线登录, or the external server's name.</summary>
    public string AccountMethod { get; init; } = "";
    internal string AccountPictureKey { get; init; }
    internal string AccountUuid { get; init; }
    public bool HasInstance { get; init; }
    public string InstanceName { get; init; } = "选择实例";
    public string InstanceDescription { get; init; } = string.Empty;
    public ImageSource InstanceIcon { get; init; }
    public bool CanLaunch { get; init; }
    public bool IsLaunching { get; init; }
    public bool LaunchOptionsAvailable { get; init; } = true;
    public string LaunchText { get; init; } = "启动游戏";
    public string LaunchStatus { get; init; } = string.Empty;
    public double? LaunchProgress { get; init; }
    public bool DependencyCheckEnabled { get; init; } = true;
    public bool AutoFillEnabled { get; init; } = true;
    public bool ShowLaunchLog { get; init; }
    public bool RecentWorldAvailable { get; init; }
    public string RecentWorldName { get; init; } = string.Empty;
    public string RecentWorldDetail { get; init; } = string.Empty;
    public ImageSource RecentWorldIcon { get; init; }
    public bool UseDarkText { get; init; }
    public bool ReduceMotion { get; init; }
}

/// <summary>A contextual navigation action supplied by the page adapter.</summary>
public sealed class GlassSidebarItem
{
    public string Label { get; init; } = string.Empty;
    public string ToolTip { get; init; }
    public string IconData { get; init; }
    public ImageSource Image { get; init; }
    public bool IsSelected { get; init; }
    public bool IsEnabled { get; init; } = true;
    public Action Invoked { get; init; }
    /// <summary>A small category caption (for example 社区资源) rather than a selectable row.</summary>
    public bool IsHeader { get; init; }
    /// <summary>A one-shot command row (for example 添加已有文件夹) that never shows a selected state.</summary>
    public bool IsCommand { get; init; }
    /// <summary>Row accessories from the original page (refresh, configure) shown while the row is hovered or focused.</summary>
    public IReadOnlyList<GlassSidebarAction> Actions { get; init; } = Array.Empty<GlassSidebarAction>();
    /// <summary>Opens the original row's context menu at the projected row, when it has one.</summary>
    public Action<FrameworkElement> ContextRequested { get; init; }
    /// <summary>The original navigation row; adapters use it to map back to a page.</summary>
    public object Source { get; init; }
}

/// <summary>An accessory button of a sidebar row.</summary>
public sealed class GlassSidebarAction
{
    public string ToolTip { get; init; } = string.Empty;
    public string IconData { get; init; }
    public Action Invoked { get; init; }
    public Action<FrameworkElement> TargetInvoked { get; init; }
}
