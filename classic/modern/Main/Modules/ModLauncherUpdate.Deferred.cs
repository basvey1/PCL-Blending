// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCL;

public static partial class ModLauncherUpdate {
    private const string IgnoredUpdateTagKey = "ToolLauncherUpdateIgnoredTag";
    private static LauncherDeferredUpdateSession.Policy DeferredUpdatePolicy() =>
        new(FormMain.CurrentUpdateLogIdentity, (int)PreferredUpdateChannel(), (int)PreferredUpdateSource());

    internal static LauncherDeferredUpdateSession.Check CaptureDeferredUpdateCheck() =>
        LauncherDeferredUpdateSession.Capture(DeferredUpdatePolicy());

    private static bool IsCurrentDeferredCheck(LauncherDeferredUpdateSession.Check check) =>
        LauncherDeferredUpdateSession.IsCurrent(check, DeferredUpdatePolicy());

    internal static string DeferredUpdateTag() {
        var policy = DeferredUpdatePolicy();
        string tag = LauncherDeferredUpdateSession.CheckedTag(policy) ?? Settings.Get<string>(IgnoredUpdateTagKey);
        return NewerReleaseForChannel(tag, ModBase.VersionBaseName, (UpdateChannel)policy.Channel) ? tag : "";
    }
    internal static LauncherDeferredUpdateSession.Offer ReadDeferredUpdate() {
        var policy = DeferredUpdatePolicy();
        var offer = LauncherDeferredUpdateSession.ReadOffer(policy);
        return offer is not null && NewerReleaseForChannel(offer.Release["tag_name"]?.ToString(),
            ModBase.VersionBaseName, (UpdateChannel)policy.Channel) ? offer : null;
    }
    internal static void RememberDeferredUpdate(LauncherDeferredUpdateSession.Check check, JObject release, UpdateSource source) {
        if (IsCurrentDeferredCheck(check) && LauncherDeferredUpdateSession.Complete(check, release, (int)source))
            RefreshDeferredUpdateIndicator();
    }
    internal static void ClearDeferredUpdate(LauncherDeferredUpdateSession.Check check) =>
        RememberDeferredUpdate(check, null, (UpdateSource)check.Policy.PreferredSource);

    internal static void ResetDeferredUpdateIndicator() {
        LauncherDeferredUpdateSession.Invalidate();
        RefreshDeferredUpdateIndicator();
    }
    private static void RefreshDeferredUpdateIndicator() => ModBase.RunInUi(() => {
        if (ModMain.FrmMain?.BtnTitleUpdate is MyIconButton button) FormMain.RefreshDeferredUpdateButton(button);
    });
    internal static void ReopenDeferredUpdate() {
        var pending = ReadDeferredUpdate();
        if (pending is not null)
            RequestSelectedUpdate(pending.Release, (UpdateSource)pending.Source);
        else CheckForUpdates(false); // A saved ignored tag may predate this process's catalogue.
    }
}
