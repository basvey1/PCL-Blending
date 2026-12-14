// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using MeloongCore;
using PCLCS;

namespace PCL;

/// <summary>
/// Personal notes on resource projects (issue #62): what the user remembers about a mod, its compatibility quirks and so
/// on. Keyed by platform project, like favorites, but stored on their own so a note survives un-favoriting and the
/// favorites file keeps its format. Shown on the project's detail page and under its row on the favorites page.
/// </summary>
internal static class ResourceNotes
{
    internal const int MaxLength = ResourceNoteStore.MaxLength;
    private static ResourceNoteStore Store => ResourceNoteStore.LauncherWide;

    internal static bool CanNote(ResourceProject? project) =>
        TryIdentity(project, out _);

    /// <summary>The note on a project, or null when there is none.</summary>
    internal static string? Get(ResourceProject? project) =>
        TryIdentity(project, out var identity) ? Store.Get(identity) : null;

    internal static bool HasAny(IEnumerable<ResourceProject> projects) => Store.HasAny(GetIdentities(projects));

    /// <summary>Saves the note (blank removes it). False, with a hint already shown, when it could not be written.</summary>
    internal static bool Set(ResourceProject project, string? text)
    {
        if (!TryIdentity(project, out var identity)) return false;
        if (Store.TrySet(identity, text, out var error)) return true;
        Logger.Warn(error!, "保存资源备注失败，已保留原备注文件", LogBehavior.None);
        ModMain.Hint("备注保存失败：" + error!.Message, ModMain.HintType.Red, false);
        return false;
    }

    /// <summary>A note as it is shown everywhere: wrapped in Chinese quotation marks.</summary>
    internal static string Quote(string note) => "“" + note + "”";

    private static bool TryIdentity(ResourceProject? project, out ResourceFavoriteIdentity identity)
    {
        identity = default;
        return project is not null && ResourceFavoriteIdentity.TryCreate(project.Platform, project.Id, out identity);
    }

    private static IEnumerable<ResourceFavoriteIdentity> GetIdentities(IEnumerable<ResourceProject> projects)
    {
        foreach (var project in projects)
            if (TryIdentity(project, out var identity)) yield return identity;
    }

    internal static void Observe(FrameworkElement owner, Action refresh)
    {
        bool attached = false;
        EventHandler<EventArgs> changed = (_, _) => {
            if (owner.Dispatcher.HasShutdownStarted) return;
            if (owner.Dispatcher.CheckAccess()) {
                if (attached) refresh();
            } else _ = owner.Dispatcher.BeginInvoke(new Action(() => { if (attached) refresh(); }));
        };
        owner.Loaded += (_, _) => {
            if (attached) return;
            attached = true;
            WeakEventManager<ResourceNoteStore, EventArgs>.AddHandler(Store, nameof(ResourceNoteStore.Changed), changed);
        };
        owner.Unloaded += (_, _) => {
            if (!attached) return;
            attached = false;
            WeakEventManager<ResourceNoteStore, EventArgs>.RemoveHandler(Store, nameof(ResourceNoteStore.Changed), changed);
        };
    }
}
