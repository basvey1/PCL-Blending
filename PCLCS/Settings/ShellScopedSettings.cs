// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;

namespace PCLCS;

/// <summary>
/// Personalisation settings each interface keeps for itself, so adjusting one never changes the other. The classic
/// interface keeps the original keys; the workbench reads and writes its own copy, named <see cref="WorkbenchKey"/>
/// (its <c>Settings</c> facade maps the original names, so its code keeps using them). The initial copy is taken before
/// either shell opens. Light and dark (UiLauncherColorMode) stay shared on purpose.
/// </summary>
public static class ShellScopedSettings
{
    public const string WorkbenchPrefix = "Glass";

    /// <summary>The appearance and home display preferences that each interface can control independently.</summary>
    public static readonly IReadOnlyList<string> Keys = [
        "UiPanelOpacity", "UiLauncherTheme", "UiLauncherTransparent",
        "UiBackgroundMode", "UiBackgroundColorful", "UiBackgroundOpacity", "UiBackgroundBlur", "UiBackgroundSuit",
        "UiCustomType", "UiCustomPreset", "UiCustomNet", "LaunchRecentWorlds",
        "UiMusicVolume", "UiMusicRandom", "UiMusicRepeatOne", "UiMusicAuto", "UiMusicStart", "UiMusicStop",
        "UiMusicVisualizerEnabled", "UiMusicVisualizerStyle"
    ];

    private static readonly HashSet<string> Scoped = new(Keys, StringComparer.Ordinal);

    public static bool IsScoped(string key) => Scoped.Contains(key);

    /// <summary>The workbench's own copy of <paramref name="key"/>.</summary>
    public static string WorkbenchKey(string key) => WorkbenchPrefix + key;
}
