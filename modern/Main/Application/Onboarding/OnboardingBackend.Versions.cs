// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PCLCS;
using static PCL.ModDownload;
using InstallLoader = PCL.ModLoader.LoaderCombo<string>;
using LoadState = PCL.ModBase.LoadState;
using InstallPage = PCLCS.DownloadInstallPageController<PCL.ModDownload.DlOptiFineListEntry, PCL.ModDownload.DlForgelikeEntry, PCL.ModDownload.DlForgeVersionEntry, PCL.ModDownload.DlNeoForgeListEntry, PCL.ModDownload.DlLiteLoaderListEntry, PCL.ResourceVersion, PCL.ModDownloadLib.McInstallRequest, PCL.ModAnimation.AniData>;
using InstallSelection = PCLCS.DownloadInstallSelection<PCL.ModDownload.DlOptiFineListEntry, PCL.ModDownload.DlForgeVersionEntry, PCL.ModDownload.DlNeoForgeListEntry, PCL.ModDownload.DlLiteLoaderListEntry, PCL.ResourceVersion>;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    // Keep the exact installer metadata for a presented choice while the guide holds that choice.
    private readonly ConditionalWeakTable<OnboardingLoaderVersion, DlForgelikeEntry> _onboardingLoaderEntries = new();

    public Task<IReadOnlyList<OnboardingGameVersion>> SearchGameVersionsAsync(
        string query, bool includeSnapshots, CancellationToken cancellation)
    {
        string term = query.Trim();
        if (term.Length > 1 && (term[0] is 'v' or 'V') && char.IsAsciiDigit(term[1]))
            term = term[1..];
        if (term.Length == 0) return ListGameVersionsAsync(cancellation);

        return ReadInstallOptionsAsync(token => ReadOnboardingGameVersions(ReadOnboardingManifest(token), term, includeSnapshots, 60),
            "新手引导搜索游戏版本失败", cancellation);
    }

    public Task<IReadOnlyList<OnboardingLoaderVersion>> ListLoaderVersionsAsync(
        OnboardingLoader loader, string gameVersion, CancellationToken cancellation) =>
        ReadInstallOptionsAsync<OnboardingLoaderVersion>(token =>
        {
            var builds = ReadOnboardingLoaderBuilds(loader, gameVersion, token)
                .DistinctBy(build => build.Version, StringComparer.Ordinal).ToArray();
            var recommended = loader == OnboardingLoader.Forge
                ? builds.FirstOrDefault(build => build.Entry is DlForgeVersionEntry { IsRecommended: true }) ?? builds.FirstOrDefault()
                : builds.FirstOrDefault(build => !build.Preview);

            return builds.OrderByDescending(build => ReferenceEquals(build, recommended)).Take(30).Select(build =>
            {
                bool isRecommended = ReferenceEquals(build, recommended);
                var option = new OnboardingLoaderVersion(loader, build.Version, isRecommended,
                    isRecommended ? "推荐" : build.Preview ? "测试版" : "");
                if (build.Entry is { } entry) _onboardingLoaderEntries.Add(option, entry);
                return option;
            }).ToArray();
        }, $"新手引导读取 {loader} 版本列表失败", cancellation);

    public IOnboardingInstall InstallGame(OnboardingGameVersion version, OnboardingLoaderVersion? loader, string? instanceName) =>
        new OnboardingInstall(async (job, token) =>
        {
            if (loader?.Loader == OnboardingLoader.Quilt)
                throw new OnboardingInstallFailure("当前启动器不支持安装 Quilt。");

            JObject manifest = ReadOnboardingManifest(token);
            string? url = (string?)OnboardingManifestVersions(manifest, includeSnapshots: true)
                .FirstOrDefault(entry => (string?)entry["id"] == version.Id)?["url"];
            if (string.IsNullOrWhiteSpace(url)) throw new OnboardingInstallFailure("找不到这个游戏版本的下载地址。");

            DlForgelikeEntry? loaderEntry = null;
            if (loader is { Loader: not OnboardingLoader.None })
            {
                if (!_onboardingLoaderEntries.TryGetValue(loader, out loaderEntry) || loaderEntry.Inherit != version.Id)
                {
                    var build = ReadOnboardingLoaderBuilds(loader.Loader, version.Id, token)
                        .FirstOrDefault(build => build.Version == loader.Version);
                    if (build is null) throw new OnboardingInstallFailure("这个游戏版本不支持所选加载器版本。");
                    loaderEntry = build.Entry;
                }
            }

            var selection = new OnboardingGameSelection(version.Id, loader, loaderEntry);
            var page = CreateOnboardingInstallPage(selection);
            string name = instanceName ?? page.GetSelectName()!;
            await WithOnboardingInstallTargetAsync(name, token, async (root, folder) =>
            {
                var request = new ModDownloadLib.McInstallRequest
                {
                    NewInstanceName = name,
                    InstanceFolder = folder,
                    MinecraftFolder = root,
                    MinecraftJson = url,
                    Components = page.GetSelectedComponents(),
                    ForgeEntry = selection.SelectedForge,
                    NeoForgeEntry = selection.SelectedNeoForge
                };
                // McInstallStart returns a bool. Use its plan and task setup to retain the actual loader.
                var task = new InstallLoader(name + " 安装", ModDownloadLib.McInstallLoadersGet(request));
                task.OnStateChanged = ModDownloadLib.McInstallState;
                token.ThrowIfCancellationRequested();
                StartOnboardingInstallTask(task, folder);
                await job.WatchAsync(task, "正在下载并安装游戏。", "游戏安装失败，请在任务管理器查看详情。").ConfigureAwait(false);
            }).ConfigureAwait(false);
        });

    public string SuggestInstanceName(OnboardingGameVersion version, OnboardingLoaderVersion? loader)
    {
        DlForgelikeEntry? entry = null;
        if (loader is not null && (!_onboardingLoaderEntries.TryGetValue(loader, out entry) || entry.Inherit != version.Id))
        {
            // Naming only reads VersionName, so a choice can also be supplied by value.
            entry = loader.Loader switch
            {
                OnboardingLoader.Forge => new DlForgeVersionEntry(loader.Version, null, version.Id),
                OnboardingLoader.NeoForge => new DlNeoForgeListEntry(
                    version.Id == "1.20.1" ? "1.20.1-" + loader.Version : loader.Version),
                _ => null
            };
        }
        return CreateOnboardingInstallPage(new OnboardingGameSelection(version.Id, loader, entry)).GetSelectName()!;
    }

    private static IReadOnlyList<OnboardingGameVersion> ReadOnboardingGameVersions(
        JObject manifest, string query, bool includeSnapshots, int limit)
    {
        var versions = OnboardingManifestVersions(manifest, includeSnapshots)
            .Select(entry => (Id: (string)entry["id"]!, Title: (string?)entry["title"] ?? (string)entry["id"]!,
                Released: (DateTimeOffset?)entry["releaseTime"], IsRelease: (string?)entry["type"] == "release"))
            .OrderByDescending(version => version.Released).DistinctBy(version => version.Id, StringComparer.Ordinal);
        string? latest = (string?)manifest["latest"]?["release"] ?? versions.FirstOrDefault(version => version.IsRelease).Id;
        return versions.Where(version => version.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                version.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(limit).Select(version =>
            {
                string detail = version.IsRelease ? (version.Id == latest ? "最新正式版" : "正式版")
                    : (version.Id.Contains("pre", StringComparison.OrdinalIgnoreCase) ||
                       version.Id.Contains("rc", StringComparison.OrdinalIgnoreCase)) ? "预发布" : "快照";
                if (version.Released is { } released)
                    detail += " · " + released.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return new OnboardingGameVersion(version.Id, version.Title, detail, version.IsRelease);
            }).ToArray();
    }

    private static JObject ReadOnboardingManifest(CancellationToken cancellation) =>
        ReadSharedOnboardingCatalog(DlClientListLoader, cancellation).Value ?? throw new IOException("游戏版本列表为空。");

    private static IEnumerable<JObject> OnboardingManifestVersions(JObject manifest, bool includeSnapshots) =>
        (manifest["versions"] as JArray ?? throw new IOException("游戏版本列表格式无效。"))
        .OfType<JObject>().Where(entry => (string?)entry["id"] is { Length: > 0 } &&
            ((string?)entry["type"] == "release" || includeSnapshots && (string?)entry["type"] == "snapshot"));

    private static IEnumerable<OnboardingLoaderBuild> ReadOnboardingLoaderBuilds(
        OnboardingLoader loader, string gameVersion, CancellationToken cancellation) => loader switch
    {
        OnboardingLoader.Fabric => ReadOnboardingFabricBuilds(gameVersion, cancellation),
        OnboardingLoader.Forge => ReadOnboardingForgeBuilds(gameVersion, cancellation)
            .Select(entry => new OnboardingLoaderBuild(entry.VersionName, Preview: false, entry)),
        OnboardingLoader.NeoForge => (ReadSharedOnboardingCatalog(DlNeoForgeListLoader, cancellation).Value
                ?? throw new IOException("NeoForge 版本列表为空。"))
            .Where(entry => entry.Inherit == gameVersion).OrderByDescending(entry => entry)
            .Select(entry => new OnboardingLoaderBuild(entry.VersionName, entry.IsBeta, entry)),
        // The download page has no Quilt catalog or installer.
        _ => []
    };

    private static IEnumerable<OnboardingLoaderBuild> ReadOnboardingFabricBuilds(string gameVersion, CancellationToken cancellation)
    {
        if (McVersion.VersionToDrop(gameVersion) <= 130) return [];
        JObject catalog = ReadSharedOnboardingCatalog(DlFabricListLoader, cancellation).Value
            ?? throw new IOException("Fabric 版本列表为空。");
        if (catalog["game"] is not JArray games || catalog["loader"] is not JArray loaders)
            throw new IOException("Fabric 版本列表格式无效。");

        string normalized = gameVersion.Replace("∞", "infinite").Replace("Combat Test 7c", "1.16_combat-3");
        if (!games.OfType<JObject>().Any(game => (string?)game["version"] == normalized)) return [];
        return loaders.OfType<JObject>()
            .Where(entry => (string?)entry["version"] is { Length: > 0 })
            .Select(entry => new OnboardingLoaderBuild((string)entry["version"]!, Preview: (bool?)entry["stable"] != true))
            .OrderByDescending(build => build.Version, Comparer<string>.Create(McUtils.CompareVersion));
    }

    private static IEnumerable<DlForgeVersionEntry> ReadOnboardingForgeBuilds(string gameVersion, CancellationToken cancellation)
    {
        if (!McVersion.IsStandardFormat(gameVersion) ||
            McUtils.CompareVersionGE("1.5.1", gameVersion) && McUtils.CompareVersionGE(gameVersion, "1.1")) return [];

        cancellation.ThrowIfCancellationRequested();
        ModDownloadLib.McDownloadForgeRecommendedRefresh();
        var loader = new ModLoader.LoaderTask<string, List<DlForgeVersionEntry>>("DlForgeVersion " + gameVersion, DlForgeVersionMain);
        try
        {
            loader.WaitForExit(gameVersion, c: cancellation);
            return loader.Output.Where(entry => entry.Inherit == gameVersion && entry.Category == "installer")
                .OrderByDescending(entry => entry);
        }
        catch (Exception error) when (error.Message == "无")
        {
            return [];
        }
        finally
        {
            if (cancellation.IsCancellationRequested) loader.Cancel();
        }
    }

    private static TOutput ReadSharedOnboardingCatalog<TInput, TOutput>(
        ModLoader.LoaderTask<TInput, TOutput> loader, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // These loaders also serve the download page; canceling the guide only stops its own wait.
        lock (loader.LockState)
        {
            if (loader.State is not (LoadState.Loading or LoadState.Finished)) loader.Start();
        }
        loader.WaitForExit(c: cancellation, StartIfNeeded: false);
        cancellation.ThrowIfCancellationRequested();
        return loader.Output;
    }

    private static InstallPage CreateOnboardingInstallPage(OnboardingGameSelection selection) =>
        new(new() { State = selection }, new());

    private sealed record OnboardingLoaderBuild(string Version, bool Preview, DlForgelikeEntry? Entry = null);

    // The controller can compute a name and components from selection state alone.
    private sealed class OnboardingGameSelection(
        string gameVersion, OnboardingLoaderVersion? loader, DlForgelikeEntry? entry) : InstallSelection
    {
        public override string? VanillaName { get; set; } = gameVersion;
        public override string? SelectedFabric { get; set; } = loader?.Loader == OnboardingLoader.Fabric ? loader.Version : null;
        public override DlForgeVersionEntry? SelectedForge { get; set; } = entry as DlForgeVersionEntry;
        public override DlNeoForgeListEntry? SelectedNeoForge { get; set; } = entry as DlNeoForgeListEntry;
        public override bool IsInSelectPage { get; set; }
        public override JObject? VanillaData { get; set; }
        public override string? VanillaIcon { get; set; }
        public override DlOptiFineListEntry? SelectedOptiFine { get; set; }
        public override DlLiteLoaderListEntry? SelectedLiteLoader { get; set; }
        public override ResourceVersion? SelectedFabricApi { get; set; }
        public override ResourceVersion? SelectedOptiFabric { get; set; }
        public override bool IsSelectNameEdited { get; set; }
        public override JArray? MinecraftVersions { get; set; }
        public override string? VersionWaitingSelect { get; set; }
        public override bool AutoSelectedFabricApi { get; set; }
        public override bool AutoSelectedOptiFabric { get; set; }
    }
}
