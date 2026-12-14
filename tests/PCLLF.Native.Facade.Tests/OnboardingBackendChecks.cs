// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class OnboardingBackendChecks
{
    private const string StepKey = "UiOnboardingStep";
    private const string TourKey = "UiOnboardingTour";
    private const string HistoryKey = "UiOnboardingShellHistory";
    private const string RegistryPath = @"HKEY_CURRENT_USER\Software\PCL Living Fork";

    internal static void Run(FixtureEnvironment environment)
    {
        var stepCache = Settings.Entries[StepKey].ValueCache;
        var tourCache = Settings.Entries[TourKey].ValueCache;
        var historyCache = Settings.Entries[HistoryKey].ValueCache;
        stepCache.TryGetValue("", out var previousStep);
        tourCache.TryGetValue("", out var previousTour);
        historyCache.TryGetValue("", out var previousHistory);

        object settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object host = Native.Get(settings, "host")!;
        var read = (Func<string, string, string?, string?>)Native.Get(host, "ReadRegistry")!;
        var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
        var registry = new Dictionary<(string Path, string Key), string?>();
        bool failTourWrite = false;

        try
        {
            // Stub the onboarding registry values at the platform boundary, keeping the
            // real settings engine, schema and the fixture's other guards.
            Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((path, key, fallback) =>
                key is StepKey or TourKey or HistoryKey ? registry.GetValueOrDefault((path, key), fallback) : read(path, key, fallback)));
            Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) =>
            {
                if (key is StepKey or TourKey or HistoryKey)
                {
                    if (key == TourKey && failTourWrite)
                        throw new IOException("Synthetic onboarding registry write failure.");
                    registry[(path, key)] = value;
                }
                else
                    write(path, key, value);
            }));

            ClearProgressCache();
            IOnboardingBackend backend = new OnboardingBackend();
            Native.Check(backend.ReadProgress() == new OnboardingProgress(OnboardingStep.NotOffered),
                "An empty registry must start the guide at NotOffered.");

            foreach (OnboardingStep step in Enum.GetValues<OnboardingStep>())
            {
                var progress = new OnboardingProgress(step, (int)step + 1);
                backend.SaveProgress(progress);
                VerifySavedProgress(progress);
            }

            var retry = new OnboardingProgress(OnboardingStep.Tour, 3);
            failTourWrite = true;
            backend.SaveProgress(retry);
            failTourWrite = false;
            backend.SaveProgress(retry);
            VerifySavedProgress(retry);

            foreach (string invalid in new[] { StoredInteger(-1), StoredInteger(int.MaxValue), "invalid" })
            {
                registry[(RegistryPath, StepKey)] = invalid;
                ClearProgressCache();
                Native.Check(backend.ReadProgress().Step == OnboardingStep.NotOffered,
                    $"An invalid stored onboarding step ({invalid}) must fall back to NotOffered.");
            }

            registry.Clear();
            ClearProgressCache();
            Native.Check(!OnboardingBackend.RecordShellOpened(classic: true), "Opening the classic shell must not start onboarding.");
            ClearProgressCache();
            Native.Check(OnboardingBackend.RecordShellOpened(classic: false, switchedFromClassic: true),
                "Using only the classic shell before a live switch must offer the short introduction.");
            ClearProgressCache();
            var switched = new OnboardingBackend().ReadProgress();
            Native.Check(switched == new OnboardingProgress(OnboardingStep.Introduction, InterfaceTourOnly: true) &&
                switched.StepAfterIntroduction == OnboardingStep.Tour,
                "The registry must retain a route from the introduction directly into the interface tour.");
            backend.SaveProgress(switched with { Step = OnboardingStep.Tour, TourIndex = 2 });
            ClearProgressCache();
            Native.Check(!OnboardingBackend.RecordShellOpened(classic: true) &&
                !OnboardingBackend.RecordShellOpened(classic: false, switchedFromClassic: true) &&
                backend.ReadProgress() == new OnboardingProgress(OnboardingStep.Tour, 2, InterfaceTourOnly: true),
                "Later switches must not start the introduction again or reset the saved tour.");

            registry.Clear();
            ClearProgressCache();
            Native.Check(!OnboardingBackend.RecordShellOpened(classic: false) &&
                !OnboardingBackend.RecordShellOpened(classic: true), "Ordinary launches must only record the shell used.");
            ClearProgressCache();
            Native.Check(!OnboardingBackend.RecordShellOpened(classic: false, switchedFromClassic: true) &&
                backend.ReadProgress().StepAfterIntroduction == OnboardingStep.SignIn,
                "An account that already used the modern shell must keep the normal route, even before starting its guide.");

            registry.Clear();
            ClearProgressCache();
            Native.Check(OnboardingBackend.RecordShellOpened(classic: false, switchedFromClassic: true),
                "A live switch from the classic window must offer the guide even without older shell history.");
            ClearProgressCache();
            Native.Check(backend.ReadProgress() == new OnboardingProgress(OnboardingStep.Introduction, InterfaceTourOnly: true),
                "The first switch from an older classic installation must retain the direct tour route.");

            registry.Clear();
            ClearProgressCache();
            backend.SaveProgress(new(OnboardingStep.SignIn));
            OnboardingBackend.RecordShellOpened(classic: true);
            Native.Check(!OnboardingBackend.RecordShellOpened(classic: false, switchedFromClassic: true) &&
                backend.ReadProgress() == new OnboardingProgress(OnboardingStep.SignIn),
                "Existing modern guide progress must prevent a short introduction during migration.");
            Console.WriteLine("PASS classic-only shell history, one-time switch introduction, and persisted direct tour route.");
        }
        finally
        {
            Native.Set(host, "ReadRegistry", read);
            Native.Set(host, "WriteRegistry", write);
            ClearProgressCache();
            if (previousStep is not null)
                stepCache[""] = previousStep;
            if (previousTour is not null)
                tourCache[""] = previousTour;
            if (previousHistory is not null)
                historyCache[""] = previousHistory;
        }

        void ClearProgressCache()
        {
            stepCache.TryRemove("", out _);
            tourCache.TryRemove("", out _);
            historyCache.TryRemove("", out _);
        }

        void VerifySavedProgress(OnboardingProgress progress)
        {
            Native.Check(registry.GetValueOrDefault((RegistryPath, StepKey)) == StoredInteger((int)progress.Step) &&
                         registry.GetValueOrDefault((RegistryPath, TourKey)) == StoredInteger(progress.TourIndex),
                $"Progress for {progress.Step} must be written to the LF registry before SaveProgress returns.");
            ClearProgressCache();
            Native.Check(new OnboardingBackend().ReadProgress() == progress,
                $"Progress for {progress.Step} must round-trip after the settings cache is cleared.");
        }
    }

    private static string StoredInteger(int value) => value.ToString(CultureInfo.CurrentCulture);
}
