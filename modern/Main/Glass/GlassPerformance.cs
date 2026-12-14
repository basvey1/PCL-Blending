// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
namespace PCL;

/// <summary>
/// Whether the workbench runs in performance mode (set by <see cref="GlassShellIntegration"/>), for parts that live
/// outside the view: live frost samples turn off, and progress that would animate smoothly steps at a low frame rate.
/// </summary>
internal static class GlassPerformance
{
    internal static bool Enabled { get; set; }

    /// <summary>The frame interval of low-frame-rate motion in performance mode (10 frames a second).</summary>
    internal static readonly System.TimeSpan FrameInterval = System.TimeSpan.FromMilliseconds(100);
}
