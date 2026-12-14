// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;
using Instance = PCL.ModMinecraft.McInstance;
using Plan = PCLCS.ModDownloadDependencyPlan<PCL.ResourceVersion>;

namespace PCL;

internal sealed class ModDownloadProgressView : ModDownloadDependencyView, IDownloadCheckDialog
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock heading;
    private readonly CancellationTokenSource cancel = new(), skip = new();
    private readonly bool full;
    private readonly bool dependencies;
    private readonly Func<ModDownloadProgressView, Task> inspect;
    private bool started;
    public Action? CompleteDialog { get; set; }
    internal CancellationToken Cancellation => cancel.Token;
    internal CancellationToken Compatibility => skip.Token;
    internal bool Completed { get; private set; }
    internal Exception? Failure { get; private set; }
    internal Plan? Plan { get; set; }
    internal ModDownloadInstaller.Review? Primary { get; set; }
    internal ModDownloadInstaller.Review? Combined { get; set; }
    /// <summary>True when the compatibility review ran to the end. After Skip the download is not reviewed again.</summary>
    internal bool Reviewed => full && !skip.IsCancellationRequested;
    /// <summary>Set by a shell that shows the outcome inside the check dialog. The user has already chosen there.</summary>
    internal ModDependencyDownloadChoice? Decision { get; set; }
    internal string Heading { set => heading.Text = value; }

    internal ModDownloadProgressView(string name, bool full, bool dependencies, Func<ModDownloadProgressView, Task> inspect)
    {
        this.full = full;
        this.dependencies = dependencies;
        this.inspect = inspect;
        var loader = CreateCheckLoader();
        loader.HorizontalAlignment = HorizontalAlignment.Center;
        loader.Margin = new Thickness(0, 4, 0, 12);
        Children.Add(loader);
        Children.Add(heading = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 6) });
        status.TextAlignment = TextAlignment.Center;
        status.Text = "正在核对 Minecraft 版本和模组加载器……";
        Children.Add(status);
        if (full) Children.Add(new TextBlock {
            Text = dependencies ? "跳过兼容性检测后，仍会核对版本、加载器并查找必需前置。" : "跳过兼容性检测后，仍会核对版本和加载器。",
            Opacity = .8, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 4)
        });
        Loaded += Run;
    }

    internal void Report(string message) => status.Text = message;

    /// <summary>The review that applies to the user's choice: dependencies are only reviewed when they are installed too.</summary>
    internal ModDownloadInstaller.Review? ReviewFor(ModDependencyDownloadChoice choice) =>
        choice == ModDependencyDownloadChoice.WithDependencies ? Combined : Primary;

    public bool SkipCompatibility()
    {
        if (!full) return false;
        if (!skip.IsCancellationRequested) {
            skip.Cancel();
            Report(dependencies ? "已跳过兼容性检测，正在完成版本和必需前置检查……" : "已跳过兼容性检测，正在完成版本检查……");
        }
        return true;
    }

    private async void Run(object sender, RoutedEventArgs args)
    {
        if (started) return;
        started = true;
        try {
            await Dispatcher.Yield(DispatcherPriority.Background);
            Cancellation.ThrowIfCancellationRequested();
            await inspect(this);
        } catch (Exception error) { Failure = error; }
        if (cancel.IsCancellationRequested) return;
        Completed = true;
        CompleteDialog?.Invoke();
    }

    internal void Detach()
    {
        CompleteDialog = null;
        if (!Completed) { cancel.Cancel(); skip.Cancel(); }
    }
}

internal static partial class ModDownloadInstaller
{
    internal static void Start(ResourceProjectModelData project, ResourceVersion version, string fileName,
        ResourceDownloadReason reason, Instance? owner)
    {
        if (!ModModpackMode.ConfirmModAction("安装 Mod")) return;
        if (owner is null) { ModMain.Hint("请先选择游戏实例。", ModMain.HintType.Red); return; }
        // Each shell presents the check in its own modal (ShowCheck).
        PrepareAndStart(project, version, fileName, reason, owner, (panel, full) => ShowCheck(panel, full, project, version, owner));
    }

    internal sealed record Review(string? Conflict, bool Unverified);

    internal static bool MatchesEnvironment(ResourceVersion version, string minecraft, ModLoaders loaders,
        ModLoaders projectLoaders = ModLoaders.None)
    {
        var games = version.ExactGameVersions is { Count: > 0 } exact ? exact : version.GameVersions;
        var allowed = version.ModLoaders == ModLoaders.None ? projectLoaders : version.ModLoaders;
        return (games is not { Count: > 0 } || games.Contains(minecraft, StringComparer.OrdinalIgnoreCase))
            && (allowed == ModLoaders.None || (allowed & loaders) != 0);
    }

    internal static string ModTarget(string folder, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !(fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".litemod", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Mod 文件名无效，请使用另存为。");
        return Path.Combine(folder, fileName);
    }

    internal static void PrepareAndStart(ResourceProjectModelData project, ResourceVersion version, string fileName,
        ResourceDownloadReason reason, Instance owner, Action<ModDownloadProgressView, bool> showCheck)
    {
        bool dependencies = Settings.Get<bool>("ToolDownloadModDependencies");
        bool full = ModDownloadCompatibility.Enabled;
        string target = "";
        var panel = new ModDownloadProgressView(project.TranslatedName ?? fileName, full, dependencies, async view => {
            var token = view.Cancellation;
            target = await Task.Run(() => {
                if (!owner.IsLoaded) owner.Load();
                token.ThrowIfCancellationRequested();
                if (!owner.Version.Reliable || !Directory.Exists(owner.PathVersion))
                    throw new IOException("无法确认所选实例的版本，请重新选择实例或使用另存为。");
                if (!MatchesEnvironment(version, owner.Version.VanillaName, owner.Version.ModLoaders, project.ModLoaders))
                    throw new IOException($"这个文件不支持 {owner.Name} 的 Minecraft {owner.Version.VanillaName} 或模组加载器。");
                return ModTarget(Path.Combine(owner.PathIndie, "mods"), fileName);
            }, token);
            token.ThrowIfCancellationRequested();
            if (dependencies) {
                view.Report("正在查找并核对必需前置……");
                view.Plan = await Task.Run(() => ModDownloadDependencies.Prepare(project, version, target, owner, token), token);
            }
            token.ThrowIfCancellationRequested();
            var compatibility = view.Compatibility;
            if (!full || compatibility.IsCancellationRequested) return;
            view.Report("正在检查与实例中已启用 Mod 的兼容性……");
            // The worker is read-only. Skip can finish the dialog without waiting for
            // a slow range request. Only the UI continuation can submit a download.
            var proposal = view.Plan;
            try {
                (view.Primary, view.Combined) = await Task.Run(() => ReviewDownloads(project, version, target, owner, proposal, compatibility),
                    compatibility).WaitAsync(compatibility);
            } catch (OperationCanceledException) when (compatibility.IsCancellationRequested) { }
        });
        try { showCheck(panel, full); } finally { panel.Detach(); }
        if (!panel.Completed) return;
        if (panel.Failure is { } error) {
            // A shell that shows the outcome inside the check dialog has reported the error there.
            if (panel.Decision is null) ModMain.MyMsgBox(error.Message, "无法安装 Mod", "确定", IsWarn: true);
            return;
        }
        full = panel.Reviewed;

        // Without a decision from the check dialog, ask in follow-up dialogs.
        var plan = panel.Plan;
        var choice = panel.Decision ?? (plan is null ? ModDependencyDownloadChoice.PrimaryOnly : ModDownloadDependencies.Confirm(plan));
        if (choice == ModDependencyDownloadChoice.Cancel) return;
        if (choice != ModDependencyDownloadChoice.WithDependencies) plan = null;
        if (full && panel.Decision is null) {
            var review = panel.ReviewFor(choice) ?? throw new IOException("未完成 Mod 兼容性检测。");
            if (review.Conflict is not null) {
                ModMain.MyMsgBox(review.Conflict, "模组安装会引入冲突", "确定", IsWarn: true);
                return;
            }
            if (review.Unverified && ModMain.MyMsgBox(
                "部分 Mod 的声明只能在下载后核对。可以继续下载，已确认有冲突的文件会在写入实例前拦下。",
                "模组兼容性待复核", "继续下载", "取消") != 1) return;
        }
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        if (!PathUtils.IsSame(folder, Path.Combine(owner.PathIndie, "mods")))
            throw new IOException("实例目录已变化，请重新下载。");
        Directory.CreateDirectory(folder);
        var items = PrepareFiles(project, version, target, plan);
        IReadOnlySet<string> Verify(IReadOnlyList<StagedFile> staged, CancellationToken token) {
            var current = new ModDownloadCompatibility(folder, owner, token);
            if (current.FindConflict(items, current.ReadDownloaded(staged, token), token, downloaded: true, allowMissingForNew: plan is null) is { } problem)
                throw new IOException("未安装 Mod，下载后复核发现冲突：" + problem.Message);
            return items.Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        StartPreparedFiles("Mod 下载：" + project.TranslatedName + " ", items,
            plan?.Dependencies.Where(item => item.Installed).ToArray() ?? [], reason, owner,
            plan?.MinecraftVersion, plan?.Loader ?? ModLoaders.None, full ? Verify : null);
    }

    private static void TrackDownload(ModLoader.LoaderCombo<string> loader, Action refresh, int count, string fileName)
    {
        // The worker starts asynchronously. The taskbar retires Waiting entries on every refresh.
        loader.OnStateChangedUi += (current, state, previous) => {
            if (state == ModBase.LoadState.Loading && previous == ModBase.LoadState.Waiting) {
                ModLoader.LoaderTaskbarAdd(loader);
                refresh();
                ModMain.Hint(count == 1 ? "开始下载 Mod：" + fileName : $"开始下载 {count} 个 Mod 文件。");
            } else if (state == current.State) {
                ModDownloadLib.LoaderStateChangedHintOnly(current);
            }
        };
    }

    private static (Review Primary, Review Combined) ReviewDownloads(ResourceProjectModelData project, ResourceVersion version,
        string target, Instance owner, Plan? plan, CancellationToken token)
    {
        var items = PrepareFiles(project, version, target, plan?.CanInstall == true ? plan : null);
        var check = new ModDownloadCompatibility(Path.GetDirectoryName(target)!, owner, token);
        var declarations = check.ReadOnline(items, token);
        Review Evaluate(IReadOnlyList<PreparedFile> files, bool primaryOnly) =>
            new(check.FindConflict(files, declarations, token, allowMissingForNew: primaryOnly)?.Message,
                check.InstalledMetadataIncomplete || files.Any(item => ModDownloadCompatibility.IsUnverified(declarations[ModDownloadCompatibility.ProjectKey(item)])));
        var primary = Evaluate([items[^1]], true);
        return (primary, plan?.CanInstall == true ? Evaluate(items, false) : primary);
    }
}
