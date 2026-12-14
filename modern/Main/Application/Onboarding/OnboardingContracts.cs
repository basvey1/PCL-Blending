// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace PCL;

// The contract between the first-run guide's interface (Glass/Onboarding, the front end) and its back end
// (Application/Onboarding/OnboardingBackend.cs). The front end only talks to IOnboardingBackend through
// OnboardingServices.Backend; it never reads settings, accounts or downloads directly.

/// <summary>Where the guide stands. Saved after every step so that a launcher closed half-way resumes there.</summary>
internal enum OnboardingStep
{
    /// <summary>Never offered: after the next startup loading, ask whether to start the guide.</summary>
    NotOffered = 0,
    /// <summary>Step 0: the launcher introduces itself (startup splash pages).</summary>
    Introduction = 1,
    /// <summary>Step 1: signing in (startup splash pages).</summary>
    SignIn = 2,
    /// <summary>Step 2: installing a game version or a modpack, or skipping it (startup splash pages).</summary>
    Install = 3,
    /// <summary>Step 3: a tour of the real pages; <see cref="OnboardingProgress.TourIndex"/> is the stop reached.</summary>
    Tour = 4,
    /// <summary>Step 4: the farewell greeting before the main interface.</summary>
    Farewell = 5,
    /// <summary>Finished: never shown again.</summary>
    Completed = 6,
    /// <summary>Declined at the offer: never shown again.</summary>
    Skipped = 7
}

/// <summary>The guide's saved position.</summary>
internal sealed record OnboardingProgress(OnboardingStep Step, int TourIndex = 0, bool InterfaceTourOnly = false)
{
    /// <summary>The guide still has something to show (it was never offered, or it was left half-way).</summary>
    public bool Pending => Step is not (OnboardingStep.Completed or OnboardingStep.Skipped);
    public OnboardingStep StepAfterIntroduction => InterfaceTourOnly ? OnboardingStep.Tour : OnboardingStep.SignIn;
}

/// <summary>The account in use, for the sign-in step and the greeting.</summary>
/// <param name="Method">"正版登录", "离线登录", "统一通行证" or the external server's name.</param>
internal sealed record OnboardingAccount(bool SignedIn, string Name, string Method, ImageSource? Avatar);

/// <summary>A code the player enters on the Microsoft device-login page.</summary>
internal sealed record OnboardingDeviceCode(string UserCode, string VerificationUri, DateTimeOffset ExpiresAt);

/// <summary>The outcome of a sign-in. <paramref name="Message"/> is shown to the player as is (Chinese, one sentence).</summary>
internal sealed record OnboardingResult(bool Success, string Message);

/// <summary>A Minecraft version offered for installation.</summary>
/// <param name="Id">The version id, e.g. "1.21.11".</param>
/// <param name="Title">What the row shows, e.g. "1.21.11".</param>
/// <param name="Detail">One line, e.g. "最新正式版 · 2026-11-20".</param>
internal sealed record OnboardingGameVersion(string Id, string Title, string Detail, bool IsRelease);

/// <summary>A modpack offered for installation.</summary>
/// <param name="Detail">One line, e.g. "Modrinth · 1.21.11 · Fabric".</param>
/// <param name="IconUrl">An image URL for the row, or null.</param>
internal sealed record OnboardingModpack(string Id, string Title, string Description, string Detail, string? IconUrl);

/// <summary>A mod loader the guide can install with a game version.</summary>
internal enum OnboardingLoader { None = 0, Fabric = 1, Forge = 2, NeoForge = 3, Quilt = 4 }

/// <summary>One version of a mod loader for a given game version.</summary>
/// <param name="Version">The loader's own version, e.g. "0.16.9" (Fabric) or "21.1.77" (NeoForge).</param>
/// <param name="Recommended">The version the launcher would pick by default (latest stable / Forge "recommended").</param>
/// <param name="Detail">One short line, e.g. "推荐 · 稳定版" or "测试版", may be empty.</param>
internal sealed record OnboardingLoaderVersion(OnboardingLoader Loader, string Version, bool Recommended, string Detail);

/// <summary>A running installation. Raise <see cref="Changed"/> on any thread; the front end marshals to the UI.</summary>
internal interface IOnboardingInstall
{
    /// <summary>0..1, or NaN while unknown.</summary>
    double Progress { get; }
    /// <summary>One line describing the current stage, in Chinese.</summary>
    string Status { get; }
    bool IsFinished { get; }
    bool Succeeded { get; }
    /// <summary>A short reason when it failed, in Chinese; null otherwise.</summary>
    string? Error { get; }
    event Action? Changed;
    void Cancel();
}

/// <summary>Everything the guide needs from the launcher.</summary>
internal interface IOnboardingBackend
{
    /// <summary>The saved position (LF registry); <see cref="OnboardingStep.NotOffered"/> when there is none.</summary>
    OnboardingProgress ReadProgress();
    /// <summary>Saves the position at once (LF registry).</summary>
    void SaveProgress(OnboardingProgress progress);

    /// <summary>The account in use; never throws.</summary>
    OnboardingAccount ReadAccount();
    /// <summary>Microsoft sign-in. Calls <paramref name="showCode"/> (any thread) when a device code must be shown.</summary>
    Task<OnboardingResult> SignInMicrosoftAsync(Action<OnboardingDeviceCode> showCode, CancellationToken cancellation);
    Task<OnboardingResult> SignInOfflineAsync(string playerName, CancellationToken cancellation);
    /// <summary>External (authlib-injector / Yggdrasil) sign-in; the server is saved like the account page does.</summary>
    Task<OnboardingResult> SignInExternalAsync(string server, string username, string password, CancellationToken cancellation);

    /// <summary>A few versions worth installing first: the latest release first, then recent releases.</summary>
    Task<IReadOnlyList<OnboardingGameVersion>> ListGameVersionsAsync(CancellationToken cancellation);
    /// <summary>A short list of well-known modpacks.</summary>
    Task<IReadOnlyList<OnboardingModpack>> ListModpacksAsync(CancellationToken cancellation);
    IOnboardingInstall InstallGame(OnboardingGameVersion version);
    IOnboardingInstall InstallModpack(OnboardingModpack modpack);

    /// <summary>
    /// Versions matching <paramref name="query"/> (case-insensitive, by id or title; empty: the same list as
    /// ListGameVersionsAsync), releases only unless <paramref name="includeSnapshots"/>; newest first, at most 60.
    /// Network failure: an empty list.
    /// </summary>
    Task<IReadOnlyList<OnboardingGameVersion>> SearchGameVersionsAsync(string query, bool includeSnapshots, CancellationToken cancellation);
    /// <summary>
    /// The versions of <paramref name="loader"/> available for <paramref name="gameVersion"/>, the recommended one
    /// first (empty when the loader does not support that game version). Network failure: an empty list.
    /// </summary>
    Task<IReadOnlyList<OnboardingLoaderVersion>> ListLoaderVersionsAsync(OnboardingLoader loader, string gameVersion, CancellationToken cancellation);
    /// <summary>
    /// Installs the game version with the given loader (null or <see cref="OnboardingLoader.None"/>: vanilla), as the
    /// download page does, under <paramref name="instanceName"/> (null: the name the launcher would choose).
    /// </summary>
    IOnboardingInstall InstallGame(OnboardingGameVersion version, OnboardingLoaderVersion? loader, string? instanceName);
    /// <summary>The name the launcher would give that installation (to prefill the name box).</summary>
    string SuggestInstanceName(OnboardingGameVersion version, OnboardingLoaderVersion? loader);
    /// <summary>Modpacks matching <paramref name="query"/> (empty: the same list as ListModpacksAsync), at most 30.</summary>
    Task<IReadOnlyList<OnboardingModpack>> SearchModpacksAsync(string query, CancellationToken cancellation);
}

/// <summary>Where the front end finds the back end (replaceable in tests).</summary>
internal static class OnboardingServices
{
    private static IOnboardingBackend? _backend;
    internal static IOnboardingBackend Backend
    {
        get => _backend ??= new OnboardingBackend();
        set => _backend = value;
    }
}
