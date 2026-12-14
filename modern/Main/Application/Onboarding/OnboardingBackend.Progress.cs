// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows.Media;
using MeloongCore;
using PCLCS.Applications;
using PCLLF.Presentation.Launch;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    private const string OnboardingStepSetting = "UiOnboardingStep";
    private const string OnboardingTourSetting = "UiOnboardingTour";
    private const string OnboardingShellHistorySetting = "UiOnboardingShellHistory";
    private static readonly object OnboardingProgressSync = new();

    [Flags]
    private enum ShellHistory { Classic = 1, Modern = 2, InterfaceTourOnly = 4 }

    /// <summary>Records a successfully opened shell and returns whether this switch should present the short guide.</summary>
    internal static bool RecordShellOpened(bool classic, bool switchedFromClassic = false)
    {
        try
        {
            lock (OnboardingProgressSync)
            {
                var history = (ShellHistory)Settings.Get<int>(OnboardingShellHistorySetting);
                // The source window already proves classic use, including installs that predate shell history.
                bool startTour = !classic && switchedFromClassic &&
                    !history.HasFlag(ShellHistory.Modern) &&
                    Settings.Get<int>(OnboardingStepSetting) == (int)OnboardingStep.NotOffered;
                var updated = history | (classic ? ShellHistory.Classic : ShellHistory.Modern);
                if (switchedFromClassic) updated |= ShellHistory.Classic;
                if (startTour) updated |= ShellHistory.InterfaceTourOnly;
                if (updated != history) SaveOnboardingSetting(OnboardingShellHistorySetting, (int)updated);
                return startTour;
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "保存启动器界面使用记录失败");
            return false;
        }
    }

    public OnboardingProgress ReadProgress()
    {
        try
        {
            lock (OnboardingProgressSync)
            {
                var step = (OnboardingStep)Settings.Get<int>(OnboardingStepSetting);
                if (!Enum.IsDefined(step)) step = OnboardingStep.NotOffered;
                var history = (ShellHistory)Settings.Get<int>(OnboardingShellHistorySetting);
                bool interfaceTourOnly = history.HasFlag(ShellHistory.InterfaceTourOnly);
                if (interfaceTourOnly && step < OnboardingStep.Tour) step = OnboardingStep.Introduction;
                return new(step, Settings.Get<int>(OnboardingTourSetting), interfaceTourOnly);
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取新手引导进度失败");
            return new(OnboardingStep.NotOffered);
        }
    }

    public void SaveProgress(OnboardingProgress progress)
    {
        try
        {
            lock (OnboardingProgressSync)
            {
                SaveOnboardingSetting(OnboardingTourSetting, progress.TourIndex);
                SaveOnboardingSetting(OnboardingStepSetting, (int)progress.Step);
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "保存新手引导进度失败");
        }
    }

    private static void SaveOnboardingSetting(string key, int value)
    {
        // Set writes changes synchronously. An equal cached value can also be
        // a default or the result of a failed write, so save it explicitly.
        bool matchesCache = Settings.Get<int>(key) == value;
        Settings.Set(key, value);
        if (matchesCache)
            Settings.Entries[key].Save();
    }

    public OnboardingAccount ReadAccount()
    {
        try
        {
            if (GlassSkinSites.RoleSelectionPending)
                return new(false, "", "外置登录", null);

            var account = LauncherApplicationServices.Accounts.ReadSnapshot();
            var (kind, method) = account.Provider switch
            {
                AccountProvider.Microsoft => ("Ms", "正版登录"),
                AccountProvider.Nide => ("Nide", "统一通行证"),
                AccountProvider.Auth => ("Auth", ReadOnboardingExternalServerName()),
                _ => ("Legacy", "离线登录")
            };
            if (kind != "Legacy" && !account.Authenticated)
                return new(false, "", method, null);

            var skins = LauncherSkinSessions.Skins;
            LegacySkinRequest? request = kind == "Legacy" ? null : skins.Input(kind);
            string name = request is { } input ? input.Name : skins.OfflineAccountName();
            if (string.IsNullOrWhiteSpace(name))
                return new(false, "", method, null);

            ImageSource? avatar = null;
            try { avatar = LauncherSkinSessions.Avatar(kind, request ?? skins.Input(kind)); }
            catch (Exception error) { Logger.Warn(error, "读取新手引导账号头像失败"); }

            return new(true, FormatOnboardingAccountText(name, 100), method, avatar);
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取新手引导账号失败");
            return new(false, "", "", null);
        }
    }

    private static string ReadOnboardingExternalServerName()
    {
        try
        {
            string? name = GlassSkinSites.CurrentForLaunch()?.Site.Name;
            if (!string.IsNullOrWhiteSpace(name))
                return FormatOnboardingAccountText(name, 60);
        }
        catch (Exception error)
        {
            Logger.Warn(error, "读取外置登录服务器名称失败");
        }
        return "外置登录";
    }

    private static string FormatOnboardingAccountText(string text, int maxLength)
    {
        string line = text.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        return line.Length <= maxLength ? line : line[..maxLength];
    }
}
