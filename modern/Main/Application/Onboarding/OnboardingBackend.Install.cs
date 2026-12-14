// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using LoadState = PCL.ModBase.LoadState;
using InstallLoader = PCL.ModLoader.LoaderCombo<string>;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    private const ModLoaders OnboardingPackLoaders = ModLoaders.Fabric | ModLoaders.Forge | ModLoaders.NeoForge;
    private static readonly ConcurrentDictionary<string, byte> OnboardingInstallTargets = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<OnboardingGameVersion>> ListGameVersionsAsync(CancellationToken cancellation) =>
        ReadInstallOptionsAsync(token => ReadOnboardingGameVersions(ReadOnboardingManifest(token), "", false, 6),
            "新手引导读取游戏版本列表失败", cancellation);

    public Task<IReadOnlyList<OnboardingModpack>> ListModpacksAsync(CancellationToken cancellation) =>
        ReadInstallOptionsAsync<OnboardingModpack>(ReadOnboardingModpacks, "新手引导读取整合包列表失败", cancellation);

    public IOnboardingInstall InstallGame(OnboardingGameVersion version) => InstallGame(version, null, null);

    public IOnboardingInstall InstallModpack(OnboardingModpack modpack)
    {
        string selectedRoot = ModMinecraft.McFolderSelected;
        return new OnboardingInstall((job, token) => InstallModpackAsync(modpack, selectedRoot, job, token));
    }

    private static async Task InstallModpackAsync(OnboardingModpack modpack, string selectedRoot, OnboardingInstall job, CancellationToken token)
    {
        string[] identity = modpack.Id.Split(':', 2);
        if (identity.Length != 2 || !Enum.TryParse(identity[0], out ResourcePlatforms platform) ||
            platform is not (ResourcePlatforms.Modrinth or ResourcePlatforms.CurseForge) ||
            identity[1].Length == 0 || !identity[1].All(char.IsAsciiLetterOrDigit))
            throw new OnboardingInstallFailure("无法识别这个整合包。");

        ResourceProject project = ResourceProject.FromProjectId(identity[1], platform);
        token.ThrowIfCancellationRequested();
        ResourceVersion file = LatestOnboardingPackFile(project)
            ?? throw new OnboardingInstallFailure("没有找到可安装的整合包版本。");
        string name = OnboardingPackInstanceName(project.TranslatedName ?? project.RawName ?? modpack.Title);

        await WithOnboardingInstallTargetAsync(name, token, async (root, folder) =>
        {
            // The Modrinth installer must create and claim its own instance directory.
            string staging = ModMain.RequestTaskTempFolder();
            string archive = Path.Combine(staging, "modpack" + OnboardingPackExtension(platform));
            var netFile = file.ToNetFile(archive, ResourceVersion.DownloadReason.Standalone, file.GameVersions[0], file.ModLoaders);
            var download = new InstallLoader($"{platform} 整合包下载：{name} ",
                [new ModNet.LoaderDownload("下载整合包文件", [netFile])]);
            download.OnStateChanged = ModDownloadLib.LoaderStateChangedHintOnly;
            ModLoader.LoaderBase? installer = null;
            try
            {
                token.ThrowIfCancellationRequested();
                StartOnboardingInstallTask(download, staging);
                await job.WatchAsync(download, "正在下载整合包文件。", "整合包文件下载失败，请稍后重试。", to: 0.35).ConfigureAwait(false);

                token.ThrowIfCancellationRequested();
                job.Report(0.35, "正在准备安装整合包。");
                ValidateOnboardingInstallTarget(Path.Combine(root, "versions"), name, folder);
                var source = new JObject { ["platform"] = platform.ToString(), ["project"] = project.Id, ["version"] = file.Id };
                token.ThrowIfCancellationRequested();
                InstallLoader started = ModModpack.ModpackInstall(archive, name, Source: source, MinecraftFolder: root,
                    OwnsArchive: true, OnInstallerCreated: loader => installer = loader);
                await job.WatchAsync(started, "正在安装整合包。", "整合包安装失败，请在任务管理器查看详情。", from: 0.35).ConfigureAwait(false);
            }
            finally
            {
                if (download.State == LoadState.Loading) download.Cancel();
                if (installer?.State is LoadState.Waiting or LoadState.Loading) installer.Cancel();
                await ModDownloadLib.ReleasePackArchiveAsync(archive, download, installer).ConfigureAwait(false);
            }
        }, selectedRoot).ConfigureAwait(false);
    }

    private static Task<IReadOnlyList<T>> ReadInstallOptionsAsync<T>(
        Func<CancellationToken, IReadOnlyList<T>> read, string warning, CancellationToken cancellation) =>
        Task.Run(() =>
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                IReadOnlyList<T> result = read(cancellation);
                cancellation.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception error)
            {
                cancellation.ThrowIfCancellationRequested();
                Logger.Warn(error, warning);
                return Array.Empty<T>();
            }
        }, cancellation).WaitAsync(cancellation);

    private static IReadOnlyList<OnboardingModpack> ReadOnboardingModpacks(CancellationToken cancellation)
    {
        var search = ResourceSearcher.GetLoader(null);
        var request = new ResourceSearcher.SearchRequest(ResourceTypes.ModPack, new(), 15);
        search.Start(request);
        try { search.WaitForExit(c: cancellation, StartIfNeeded: false); }
        finally { if (cancellation.IsCancellationRequested) search.Cancel(); }

        // Rows come from the search result alone (see OnboardingPackItem): no extra request per pack.
        List<OnboardingModpack> result = new();
        var validateName = new ValidateFolderName();
        foreach (ResourceProject project in request.Storage.Results)
        {
            cancellation.ThrowIfCancellationRequested();
            if (OnboardingPackItem(project, validateName) is not { } item) continue;
            result.Add(item);
            if (result.Count == 12) break;
        }
        return result;
    }

    private static ResourceVersion? LatestOnboardingPackFile(ResourceProject project)
    {
        if (project.Types != ResourceTypes.ModPack || string.IsNullOrEmpty(project.Id)) return null;
        string extension = OnboardingPackExtension(project.Platform);
        var files = ResourceVersion.FromProjectId(project.Id, project.Platform, LoadDependencies: false)
            .Where(file => file.Id is { Length: > 0 } && file.DownloadUrls is { Count: > 0 } &&
                string.Equals(Path.GetExtension(file.FileName), extension, StringComparison.OrdinalIgnoreCase) &&
                Version.TryParse(file.GameVersions.FirstOrDefault(), out _) &&
                (file.ModLoaders & ~OnboardingPackLoaders) == 0 &&
                (file.ModLoaders != ModLoaders.None || project.Platform == ResourcePlatforms.CurseForge));
        return Enumerable.MaxBy(files, file => file.ReleaseDate);
    }

    private static string OnboardingPackExtension(ResourcePlatforms platform) =>
        platform == ResourcePlatforms.Modrinth ? ".mrpack" : ".zip";

    private static string SingleLine(string? value) => value is null ? "" :
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string OnboardingPackInstanceName(string title)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string name = string.Concat(SingleLine(title).Select(c => invalid.Contains(c) || c is '!' or ';' ? '_' : c));
        if (Path.GetExtension(name) is ".zip" or ".rar" or ".mrpack") name = Path.GetFileNameWithoutExtension(name);
        return name.Trim(' ', '.');
    }

    private static async Task WithOnboardingInstallTargetAsync(string name, CancellationToken cancellation,
        Func<string, string, Task> install, string? selectedRoot = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string root = selectedRoot ?? ModMinecraft.McFolderSelected;
        if (string.IsNullOrWhiteSpace(root)) throw new OnboardingInstallFailure("请先选择游戏文件夹。");
        root = PathUtils.AddSlashSuffix(Path.GetFullPath(root));
        string versions = Path.Combine(root, "versions");
        if (!string.IsNullOrEmpty(new ValidateFolderName().Validate(name)))
            throw new OnboardingInstallFailure("默认实例名称无效，请在下载页选择安装名称。");
        string folder = PathUtils.AddSlashSuffix(Path.Combine(versions, name));
        if (!OnboardingInstallTargets.TryAdd(folder, 0)) throw new OnboardingInstallFailure("这个实例正在安装。");
        try
        {
            ValidateOnboardingInstallTarget(versions, name, folder);
            await install(root, folder).ConfigureAwait(false);
        }
        finally { OnboardingInstallTargets.TryRemove(folder, out _); }
    }

    private static void ValidateOnboardingInstallTarget(string versions, string name, string folder)
    {
        if (ModLoader.LoaderTaskbar.OfType<InstallLoader>().Any(loader => (loader.State == LoadState.Loading || loader.HasActiveWorkload == true) &&
            !string.IsNullOrEmpty(loader.Input) && PathUtils.IsSame(loader.Input, folder)))
            throw new OnboardingInstallFailure("这个实例正在安装。");
        if (Directory.Exists(folder) || File.Exists(Path.TrimEndingDirectorySeparator(folder)) ||
            !string.IsNullOrEmpty(new ValidateFolderName(versions).Validate(name)))
            throw new OnboardingInstallFailure("已有同名实例，请在下载页选择安装名称。");
    }

    private static void StartOnboardingInstallTask(InstallLoader loader, string input)
    {
        try
        {
            loader.Start(input);
            ModLoader.LoaderTaskbarAdd(loader);
            ModMain.FrmMain?.RefreshTaskButton(pulse: true);
        }
        catch
        {
            loader.Cancel();
            throw;
        }
    }

    private sealed class OnboardingInstallFailure(string message, Exception? inner = null) : Exception(message, inner);

    private sealed class OnboardingInstall : IOnboardingInstall
    {
        private sealed record Snapshot(double Progress, string Status, bool IsFinished = false, bool Succeeded = false, string? Error = null);

        private readonly CancellationTokenSource _cancellation = new();
        private Snapshot _snapshot = new(double.NaN, "正在准备安装。");

        internal OnboardingInstall(Func<OnboardingInstall, CancellationToken, Task> work) => _ = Task.Run(() => RunAsync(work));

        public double Progress => Volatile.Read(ref _snapshot).Progress;
        public string Status => Volatile.Read(ref _snapshot).Status;
        public bool IsFinished => Volatile.Read(ref _snapshot).IsFinished;
        public bool Succeeded => Volatile.Read(ref _snapshot).Succeeded;
        public string? Error => Volatile.Read(ref _snapshot).Error;
        public event Action? Changed;

        public void Cancel() => _cancellation.Cancel();

        internal void Report(double progress, string status) => Publish(new(progress, status));

        internal async Task WatchAsync(InstallLoader loader, string status, string failure, double from = 0, double to = 1)
        {
            while (loader.State is LoadState.Waiting or LoadState.Loading)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    loader.Cancel();
                    break;
                }
                double value = loader.Progress;
                Report(double.IsFinite(value) ? from + (to - from) * Math.Clamp(value, 0, 1) : double.NaN, status);
                await Task.Delay(250).ConfigureAwait(false);
            }

            if (loader.State == LoadState.Canceled) throw new OperationCanceledException();
            if (loader.State != LoadState.Finished) throw new OnboardingInstallFailure(failure, loader.Error);
        }

        private async Task RunAsync(Func<OnboardingInstall, CancellationToken, Task> work)
        {
            try
            {
                _cancellation.Token.ThrowIfCancellationRequested();
                await work(this, _cancellation.Token).ConfigureAwait(false);
                Publish(new(1, "安装完成。", IsFinished: true, Succeeded: true));
            }
            catch (OperationCanceledException)
            {
                Publish(new(Progress, "安装已取消。", IsFinished: true, Error: "安装已取消。"));
            }
            catch (Exception error)
            {
                Logger.Warn(error, "新手引导安装失败");
                string reason = error is OnboardingInstallFailure ? error.Message : "安装失败，请稍后重试。";
                Publish(new(Progress, "安装失败。", IsFinished: true, Error: reason));
            }
        }

        private void Publish(Snapshot next)
        {
            if (next == _snapshot) return;
            Volatile.Write(ref _snapshot, next);
            try { Changed?.Invoke(); }
            catch (Exception error) { Logger.Warn(error, "新手引导通知安装状态失败"); }
        }
    }
}
