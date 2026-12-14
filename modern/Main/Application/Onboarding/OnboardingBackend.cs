// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
namespace PCL;

/// <summary>
/// The first-run guide's back end (contract: OnboardingContracts.cs), one area per file:
/// OnboardingBackend.Progress.cs — the saved position and the account in use;
/// OnboardingBackend.SignIn.cs — Microsoft, offline and external sign-in;
/// OnboardingBackend.Install.cs — version and modpack lists and their installations.
/// </summary>
internal sealed partial class OnboardingBackend : IOnboardingBackend
{
    internal OnboardingBackend() { }
}