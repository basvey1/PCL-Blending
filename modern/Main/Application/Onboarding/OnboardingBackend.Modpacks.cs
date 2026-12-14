// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PCLCS;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    public Task<IReadOnlyList<OnboardingModpack>> SearchModpacksAsync(string query, CancellationToken cancellation) =>
        string.IsNullOrWhiteSpace(query)
            ? ListModpacksAsync(cancellation)
            : ReadInstallOptionsAsync<OnboardingModpack>(token => ReadMatchingOnboardingModpacks(query, token),
                "新手引导搜索整合包失败", cancellation);

    private static IReadOnlyList<OnboardingModpack> ReadMatchingOnboardingModpacks(string query, CancellationToken cancellation)
    {
        const int limit = 30;
        // The download page's searcher owns keyword normalization and ranking.
        var request = new ResourceSearcher.SearchRequest(ResourceTypes.ModPack, new(), limit) { SearchText = query };
        var search = ResourceSearcher.GetLoader(null);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            search.Start(request);
            search.WaitForExit(c: cancellation, StartIfNeeded: false);
        }
        finally
        {
            if (cancellation.IsCancellationRequested) search.Cancel();
        }

        // The search engine logs provider failures before returning partial results.
        if (request.Storage.ErrorMessage is not null) return [];

        var results = new List<OnboardingModpack>();
        var validateName = new ValidateFolderName();
        foreach (ResourceProject project in request.Storage.Results)
        {
            cancellation.ThrowIfCancellationRequested();
            if (OnboardingPackItem(project, validateName) is not { } item) continue;
            results.Add(item);
            if (results.Count == limit) break;
        }
        return results;
    }

    // A modpack row from the search result alone. Looking up each project's files here made every search wait for
    // one more request per result; the installable file is chosen when the pack is installed (InstallModpack).
    private static OnboardingModpack? OnboardingPackItem(ResourceProject project, ValidateFolderName validateName)
    {
        if (project.Types != ResourceTypes.ModPack || project.Platform is not (ResourcePlatforms.Modrinth or ResourcePlatforms.CurseForge) ||
            project.Id is not { Length: > 0 } id || !id.All(char.IsAsciiLetterOrDigit)) return null;
        string title = SingleLine(project.TranslatedName ?? project.RawName);
        if (title.Length == 0 || !string.IsNullOrEmpty(validateName.Validate(OnboardingPackInstanceName(title)))) return null;
        string description = SingleLine(project.Description);
        if (description.Length == 0) description = "社区制作的 Minecraft 整合包。";
        string? game = project.KnownGameVersions
            .Select(value => (Text: value, Parsed: Version.TryParse(value, out Version? parsed) ? parsed : null))
            .Where(value => value.Parsed is not null).OrderByDescending(value => value.Parsed).Select(value => value.Text).FirstOrDefault();
        ModLoaders known = project.ModLoaders & (ModLoaders.Fabric | ModLoaders.Forge | ModLoaders.NeoForge);
        string loaders = known == ModLoaders.None ? "" : " · " + known.ToString().Replace(", ", " / ");
        string downloads = project.DownloadCount >= 1_000_000 ? $" · {project.DownloadCount / 1_000_000d:0.#}M 次下载"
            : project.DownloadCount >= 1_000 ? $" · {project.DownloadCount / 1_000d:0.#}K 次下载" : "";
        return new(ResourceProjectKey.Get(project.Platform, id), title, description,
            $"{project.Platform}{(game is null ? "" : " · " + game)}{loaders}{downloads}", project.LogoUrl);
    }
}
