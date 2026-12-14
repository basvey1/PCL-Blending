// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PCLCS;

public enum ShellMusicState { Stop, Play, Pause }

/// <summary>The playback and queue that survive a switch between the two launcher interfaces.</summary>
public sealed record ShellMusicSnapshot(
    string Path, TimeSpan Position, TimeSpan Duration, ShellMusicState State,
    IReadOnlyList<string> Tracks, IReadOnlyList<string> Queue, IReadOnlyList<string> History, Task DeviceReleased);
