// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using Instance = PCL.ModMinecraft.McInstance;

namespace PCL;

/// <summary>A favorite that a batch download leaves out, with the reason shown to the user.</summary>
internal sealed record FavoriteBatchSkip(ResourceProject Project, string Reason, bool Conflict = false);

/// <summary>
/// The matched files for one target instance, computed before anything is downloaded.
/// Mods carry their resolved prerequisites; other resource types carry one archive each.
/// </summary>
internal sealed class FavoriteBatchPreview {
    internal required Instance Target { get; init; }
    internal required ResourceTypes Type { get; init; }
    internal required string Game { get; init; }
    internal required ModLoaders Loaders { get; init; }
    internal required string Folder { get; init; }
    internal string Saves => Path.Combine(Target.PathIndie, "saves");
    internal List<ModDownloadInstaller.PreparedFile> Mods { get; } = new();
    internal List<ModDownloadDependency<ResourceVersion>> InstalledDependencies { get; } = new();
    internal List<(ResourceProject Project, ResourceVersion Version, string Target)> Resources { get; } = new();
    internal List<FavoriteBatchSkip> Skipped { get; } = new();
    internal string? CompatibilityNote { get; set; }
    internal Func<IReadOnlyList<ModDownloadInstaller.StagedFile>, CancellationToken, IReadOnlySet<string>>? VerifyMods { get; set; }
    internal string? Error { get; set; }
    internal int Count => Type == ResourceTypes.Mod ? Mods.Count(file => !file.Dependency) : Resources.Count;
    internal int DependencyCount => Mods.Count(file => file.Dependency);
    internal bool CanStart => Error is null && Count > 0;
}

internal static class FavoriteModBatch {
    internal static async Task<bool> RemoveAsync(IReadOnlyList<ResourceFavorite> entries, ResourceFavoriteStore store) {
        var selected = entries.Select(entry => entry.Identity).Distinct().ToArray();
        // Removing a favorite only edits the list (instance files stay), so it goes straight through without a confirmation.
        if (selected.Length == 0) return false;
        var result = await Task.Run(() => {
            bool success = store.TryRemove(selected, out int count, out Exception? error);
            return (success, count, error);
        });
        if (!result.success) {
            Logger.Warn(result.error!, "批量移出收藏失败");
            ModMain.Hint("移出收藏失败，原收藏已保留。", ModMain.HintType.Red);
            return false;
        }
        ModMain.Hint($"已移出 {result.count} 个收藏。", ModMain.HintType.Green);
        return true;
    }

    // Resource packs, shaders, data packs and maps: no loaders or dependencies, one compatible archive per favorite.
    // Modpacks each install as a whole instance, so they are never downloaded together.
    internal static bool CanBatchDownload(ResourceTypes type) =>
        type is ResourceTypes.Mod or ResourceTypes.ResourcePack or ResourceTypes.Shader or ResourceTypes.DataPack or ResourceTypes.Map;

    internal static string KindName(ResourceTypes type) => type switch {
        ResourceTypes.ResourcePack => "资源包", ResourceTypes.Shader => "光影包", ResourceTypes.DataPack => "数据包",
        ResourceTypes.Map => "地图", ResourceTypes.ModPack => "整合包", _ => "Mod"
    };

    internal static ResourceFavorite[] Selected(IEnumerable<ResourceFavorite> entries, ResourceTypes type) =>
        Enumerable.DistinctBy(entries.Where(entry => (entry.Types & type) != 0), entry => entry.Identity).ToArray();

    /// <summary>
    /// Instances in the current game folder that can receive this resource type, the selected instance first.
    /// Mods need an installed loader. Reads the instance list from disk when it has not loaded yet; call off the UI thread.
    /// </summary>
    internal static Instance[] Candidates(ResourceTypes type) =>
        Snapshot(CancellationToken.None).Where(instance => Eligible(instance, type, CancellationToken.None)).ToArray();

    private static Instance[] Snapshot(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var loader = ModMinecraft.McInstanceListLoader;
        // A scan belongs to the whole launcher. Join it without restarting or cancelling it.
        if (loader.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Finished))
            loader.Start(ModMinecraft.McFolderSelected);
        loader.WaitForExit(c: token, StartIfNeeded: false);
        token.ThrowIfCancellationRequested();
        Instance? current = ModMinecraft.McInstanceSelected;
        var groups = ModMinecraft.McInstanceList
            .Where(pair => pair.Key is not (ModMinecraft.McInstanceCardType.Error or ModMinecraft.McInstanceCardType.Hidden))
            .SelectMany(pair => pair.Value);
        return new[] { current }.OfType<Instance>().Concat(groups)
            .DistinctBy(instance => instance.PathVersion, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool Eligible(Instance instance, ResourceTypes type, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        try {
            if (!instance.IsLoaded) instance.Load();
            return instance.Version.Reliable && (type != ResourceTypes.Mod || instance.Version.ModLoaders != ModLoaders.None) &&
                ModModpackMode.AllowsInstance(instance.PathVersion) && Directory.Exists(instance.PathVersion);
        } catch (Exception error) {
            Logger.Warn(error, "无法读取批量下载的候选实例");
            return false;
        }
    }

    internal static async Task ReadTargetsAsync(ResourceTypes type, Instance? preferred, Action<Instance[]> append, CancellationToken token) {
        if (preferred is not null && await Task.Run(() => Eligible(preferred, type, token), token)) {
            token.ThrowIfCancellationRequested();
            append([preferred]);
        } else preferred = null;
        var snapshot = await Task.Run(() => Snapshot(token), token);
        foreach (var batch in snapshot.Where(instance => !instance.Equals(preferred)).Chunk(10)) {
            var eligible = await Task.Run(() => batch.Where(instance => Eligible(instance, type, token)).ToArray(), token);
            if (eligible.Length == 0) continue;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            append(eligible);
        }
    }

    internal static int CountMods(Instance instance, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        try {
            string mods = Path.Combine(instance.PathIndie, "mods");
            if (!Directory.Exists(mods)) return 0;
            int count = 0;
            foreach (var path in Directory.EnumerateFiles(mods, "*.jar")) {
                token.ThrowIfCancellationRequested();
                count++;
            }
            return count;
        } catch (Exception error) when (error is not OperationCanceledException) { return -1; }
    }

    internal static string NoTargets(ResourceTypes type) => type == ResourceTypes.Mod
        ? "当前游戏文件夹里没有装了模组加载器的实例。" : "当前游戏文件夹里没有可用的实例。";

    /// <summary>Worlds of an instance, most recently played first; data packs install into one of them.</summary>
    internal static string[] Worlds(Instance target) {
        string saves = Path.Combine(target.PathIndie, "saves");
        return Directory.Exists(saves)
            ? Directory.GetDirectories(saves).Where(world => File.Exists(Path.Combine(world, "level.dat")))
                .OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray()
            : [];
    }

    /// <summary>
    /// Match every favorite against the target's game version and loaders and, for mods, resolve required
    /// prerequisites with the same resolver as single downloads. Runs off the UI thread; does not write anything.
    /// </summary>
    internal static FavoriteBatchPreview Preview(ResourceFavorite[] entries, ResourceTypes type, Instance target, string? world,
        CancellationToken token, Action<int, string>? progress = null) {
        string folder = type switch {
            ResourceTypes.Mod => Path.Combine(target.PathIndie, "mods"),
            ResourceTypes.Shader => Path.Combine(target.PathIndie, "shaderpacks"),
            ResourceTypes.ResourcePack => Path.Combine(target.PathIndie, "resourcepacks"),
            ResourceTypes.DataPack => Path.Combine(world ?? throw new ArgumentNullException(nameof(world)), "datapacks"),
            ResourceTypes.Map => MapDownloadInstaller.GetDownloadFolder(Path.Combine(target.PathIndie, "saves")),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var preview = new FavoriteBatchPreview { Target = target, Type = type, Game = target.Version.VanillaName,
            Loaders = target.Version.ModLoaders, Folder = folder };
        try {
            var capability = MmcInstanceCapabilities.LegacyOperation(target.PathVersion, "批量下载收藏");
            if (!capability.Allowed) { preview.Error = capability.RefusalReason; return preview; }
            if (type == ResourceTypes.Mod) PrepareMods(preview, entries, Settings.Get<bool>("ToolDownloadModDependencies"), token, progress);
            else PrepareResources(preview, entries, token, progress);
        } catch (OperationCanceledException) { throw; }
        catch (Exception error) {
            Logger.Warn(error, "无法核对批量下载的收藏版本");
            preview.Error = error.Message;
        }
        return preview;
    }

    /// <summary>Start downloading a confirmed preview. Rechecks that the instance still matches what was shown.</summary>
    internal static void Start(FavoriteBatchPreview preview, Action? installed = null) {
        if (!preview.CanStart) throw new InvalidOperationException("没有可下载的项目。");
        Instance target = preview.Target;
        string kind = KindName(preview.Type);
        MmcInstanceCapabilities.RequireLegacy(target.PathVersion, "批量下载收藏" + kind);
        if (!Directory.Exists(target.PathVersion) || !Directory.Exists(target.PathIndie) ||
            preview.Game != target.Version.VanillaName || preview.Loaders != target.Version.ModLoaders)
            throw new IOException("目标实例的版本或目录已变化，请重新选择。");
        if (preview.Type == ResourceTypes.Mod) {
            Directory.CreateDirectory(preview.Folder);
            ModDownloadInstaller.StartPreparedFiles($"收藏 Mod 下载：{target.Name}（{preview.Count} 个）", preview.Mods,
                preview.InstalledDependencies, ResourceDownloadReason.Standalone, target, preview.Game, preview.Loaders, preview.VerifyMods);
            return;
        }
        Directory.CreateDirectory(preview.Folder);
        var files = preview.Resources;
        var tasks = new List<ModLoader.LoaderBase> {
            new ModNet.LoaderDownload($"下载{kind}", files.Select(file =>
                file.Version.ToNetFile(file.Target, ResourceVersion.DownloadReason.Standalone, preview.Game)).ToList()) { ProgressWeight = 6, Block = true }
        };
        if (preview.Type == ResourceTypes.Map)
            tasks.Add(new ModLoader.LoaderTask<int, int>("解压安装地图存档", task => {
                foreach (var file in files) {
                    try { MapDownloadInstaller.Install(file.Target, preview.Saves, task.CreateCancellationToken()); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { throw new IOException("地图已下载，但自动解压安装失败，原 ZIP 已保留：" + file.Target + "\r\n" + error.Message, error); }
                }
            }) { ProgressWeight = 2, InterruptOnCancel = false });
        var loader = new ModLoader.LoaderCombo<int>($"收藏{kind}下载：{target.Name}（{files.Count} 个）", tasks) {
            OnStateChanged = current => {
                ModDownloadLib.LoaderStateChangedHintOnly(current);
                if (current.State == ModBase.LoadState.Finished && installed is not null) ModBase.RunInUi(installed);
            }
        };
        loader.Start(1);
        ModLoader.LoaderTaskbarAdd(loader);
        ModMain.FrmMain?.RefreshTaskButton(pulse: true);
    }

    /// <summary>The message-box flow used by the classic frontend.</summary>
    internal static async Task<bool> DownloadAsync(IReadOnlyList<ResourceFavorite> entries,
        Func<IReadOnlyList<Instance>, int?> selectInstance) {
        ResourceFavorite[] selected = Selected(entries, ResourceTypes.Mod);
        if (selected.Length == 0) return false;
        try {
            var instances = await Task.Run(() => Candidates(ResourceTypes.Mod));
            if (instances.Length == 0) {
                ModMain.Hint("没有可用于安装 Mod 的实例。请先安装带模组加载器的游戏实例。", ModMain.HintType.Red);
                return false;
            }
            if (selectInstance(instances) is not int index || index < 0 || index >= instances.Length) return false;
            Instance target = instances[index];
            if (!ModModpackMode.ConfirmModAction("批量安装收藏 Mod")) return false;
            ModMain.Hint($"正在为 {target.Name} 核对 {selected.Length} 个 Mod 的版本……");
            var plan = await Task.Run(() => Preview(selected, ResourceTypes.Mod, target, null, CancellationToken.None));
            if (plan.Error is { } problem) throw new IOException(problem);
            string skipped = DescribeSkipped(plan.Skipped);
            if (plan.Count == 0) {
                ModMain.MyMsgBox("没有找到可安装的 Mod。" + skipped, "批量下载收藏", "确定");
                return false;
            }
            int primary = plan.Count, dependencies = plan.DependencyCount;
            string description = $"安装到 {target.Name}（Minecraft {plan.Game}）\n{plan.Folder}\n\n" +
                $"已匹配 {primary} 个 Mod" + (dependencies > 0 ? $"，需要补齐 {dependencies} 个前置" : "") + "。\n" +
                string.Join("\n", plan.Mods.Where(file => !file.Dependency).Take(12).Select(file => "• " + file.Project.TranslatedName)) +
                (primary > 12 ? $"\n还有 {primary - 12} 个 Mod" : "") + skipped;
            if (ModMain.MyMsgBox(description, "批量下载收藏", "下载并安装", "取消") != 1) return false;
            Start(plan);
            return true;
        } catch (Exception error) {
            Logger.Warn(error, "无法开始批量下载收藏 Mod");
            ModMain.MyMsgBox(error.Message, "批量下载收藏", "确定", IsWarn: true);
            return false;
        }
    }

    internal static ResourceVersion? CompatibleFile(IEnumerable<ResourceVersion> files, ResourceFavoriteIdentity project, string game, ModLoaders loaders) =>
        files.Where(file => file.DownloadAvailable && file.DownloadUrls is { Count: > 0 } && !string.IsNullOrEmpty(file.Id) &&
                (file.ResourceType & ResourceTypes.Mod) != 0 &&
                (file.ProjectId is null || file.ProjectId == project.ProjectId) && (file.ModLoaders & loaders) != 0 &&
                (file.ExactGameVersions ?? file.GameVersions)?.Contains(game, StringComparer.Ordinal) == true && ValidFileName(file.FileName))
            .OrderBy(file => file.ReleaseTypeCode == 1 ? 0 : 1).ThenByDescending(file => file.ReleaseDate).FirstOrDefault();

    private static bool ValidFileName(string? name) => name is not null && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".litemod", StringComparison.OrdinalIgnoreCase));

    // A batch check asks each platform for version lists already narrowed to the target's game version and loader:
    // popular mods publish thousands of files, and fetching every full list one after another is what made it slow.
    // Projects are checked in parallel, and the narrowed lists are reused for a while (returning to a step is instant).
    private const int Parallelism = 6;
    private static readonly TimeSpan VersionListLifetime = TimeSpan.FromMinutes(10);
    private sealed record CachedVersions(DateTime Created, Lazy<IReadOnlyList<ResourceVersion>> List);
    private static readonly ConcurrentDictionary<string, CachedVersions> VersionLists = new(StringComparer.Ordinal);

    private static IReadOnlyList<ResourceVersion> FilteredVersions(ResourcePlatforms platform, string projectId, ResourceTypes types,
        string? game, ModLoaders loaders) {
        string key = $"{platform}|{projectId}|{(int)types}|{game}|{(int)loaders}";
        DateTime now = DateTime.UtcNow;
        CachedVersions Create() => new(now, new Lazy<IReadOnlyList<ResourceVersion>>(
            () => RequestVersions(platform, projectId, types, game, loaders), LazyThreadSafetyMode.ExecutionAndPublication));
        var cached = VersionLists.AddOrUpdate(key, _ => Create(), (_, old) => now - old.Created > VersionListLifetime ? Create() : old);
        try { return cached.List.Value; }
        catch {
            VersionLists.TryRemove(new KeyValuePair<string, CachedVersions>(key, cached));
            throw;
        }
    }

    private static IReadOnlyList<ResourceVersion> RequestVersions(ResourcePlatforms platform, string projectId, ResourceTypes types,
        string? game, ModLoaders loaders) {
        string id = Uri.EscapeDataString(projectId);
        JArray items;
        if (platform == ResourcePlatforms.CurseForge) {
            string query = "pageSize=50";
            if (game is not null) query += "&gameVersion=" + Uri.EscapeDataString(game);
            int? loader = loaders switch { ModLoaders.Forge => 1, ModLoaders.LiteLoader => 3, ModLoaders.Fabric => 4, ModLoaders.NeoForge => 6, _ => null };
            if (loader is { } value) query += "&modLoaderType=" + value;
            items = (JArray)ModDownload.DlModRequest($"https://api.curseforge.com/v1/mods/{id}/files?{query}")["data"]!;
        } else {
            string query = "include_changelog=false";
            if (game is not null) query += "&game_versions=" + Uri.EscapeDataString(new JArray(game).ToString(Formatting.None));
            if (loaders != ModLoaders.None)
                query += "&loaders=" + Uri.EscapeDataString(new JArray(loaders.Flags().Select(flag => flag.ToString().ToLowerInvariant()).ToArray()).ToString(Formatting.None));
            items = (JArray)ModDownload.DlModRequest($"https://api.modrinth.com/v2/project/{id}/version?{query}");
        }
        var seen = new HashSet<string?>(StringComparer.Ordinal);
        return items.OfType<JObject>().Select(item => ResourceVersion.FromPlatformJson(item, types))
            .Where(version => version.DownloadAvailable && seen.Add(version.Id)).ToList();
    }

    private static void RunParallel(int count, CancellationToken token, Action<int> body) {
        try {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = token }, body);
        } catch (AggregateException error) when (error.InnerExceptions.All(inner => inner is OperationCanceledException)) {
            throw new OperationCanceledException(token);
        }
    }

    private static ModLoaders LoaderOf(string name) => name switch {
        "fabricloader" => ModLoaders.Fabric, "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge, _ => ModLoaders.None
    };

    private static void PrepareMods(FavoriteBatchPreview preview, ResourceFavorite[] entries, bool checkDependencies, CancellationToken token,
        Action<int, string>? progress) {
        Instance target = preview.Target;
        string mods = preview.Folder, game = preview.Game;
        ModLoaders loaders = preview.Loaders;
        // Index the instance's jars by hash in the background while the version lists download.
        var installedHashes = new ModDownloadDependencies.InstalledHashes(mods);
        var hashGate = new object();
        bool Installed(ResourceVersion version, CancellationToken cancel) { lock (hashGate) return installedHashes.Contains(version, cancel); }
        _ = Task.Run(() => {
            try { Installed(new ResourceVersion { Hash = new string('0', 40) }, token); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }, CancellationToken.None);

        // 1. Pick each favorite's newest compatible file, several projects at a time.
        var found = new (ResourceProject Project, ResourceVersion? Version, string? Skip)[entries.Length];
        int done = 0;
        RunParallel(entries.Length, token, index => {
            var entry = entries[index];
            var project = new ResourceProject(entry.ProjectJson);
            try {
                var version = CompatibleFile(FilteredVersions(entry.Identity.Platform, entry.Identity.ProjectId, entry.Types, game, loaders),
                    entry.Identity, game, loaders);
                found[index] = version is null ? (project, null, $"没有适用于 {game} · {LoaderName(loaders)} 的版本")
                    : Installed(version, token) ? (project, null, "实例中已有此版本") : (project, version, null);
            } catch (OperationCanceledException) { throw; }
            catch (Exception error) {
                Logger.Warn(error, "无法读取收藏 Mod 的兼容版本");
                found[index] = (project, null, "无法读取下载源的版本信息");
            }
            int count = Interlocked.Increment(ref done);
            progress?.Invoke(count, $"已核对 {count} / {entries.Length} · {project.TranslatedName}");
        });
        token.ThrowIfCancellationRequested();
        foreach (var item in found) if (item.Skip is { } reason) preview.Skipped.Add(new(item.Project, reason));
        var matched = found.Where(item => item.Version is not null).Select(item => (item.Project, Version: item.Version!)).ToArray();

        // 2. Resolve required prerequisites with the single-download resolver, fed by prefetched, narrowed data.
        var selected = new List<(ResourceProject Project, ResourceVersion Version, ModDownloadDependencyPlan<ResourceVersion>? Plan)>();
        string Key(ResourceProjectModelData project) => ResourceProjectKey.Get(project.Platform, project.Id);
        static string? Problem(ModDownloadDependencyPlan<ResourceVersion> plan) =>
            plan.Problems.FirstOrDefault() ?? plan.Dependencies.FirstOrDefault(item => item.Failure is not null)?.Failure;
        if (checkDependencies && matched.Length > 0) {
            var context = ModDependencyInspector.ContextForInstance(target);
            string minecraft = context.MinecraftVersion;
            ModLoaders available = context.LoaderVersions.Keys.Aggregate(ModLoaders.None, (all, name) => all | LoaderOf(name));
            // Versions already settled by the selection or an earlier mod's prerequisites. An unpinned requirement reuses
            // them when compatible, so mods that share a prerequisite agree on one version instead of each taking the newest.
            var decided = new Dictionary<string, ResourceVersion>(StringComparer.Ordinal);
            foreach (var (project, version) in matched) decided.TryAdd(Key(project), version);
            ModDownloadDependencyPlan<ResourceVersion> Resolve(ResourceProject project, ResourceVersion version) {
                ModLoaders loader = version.ModLoaders & available;
                var plan = new ModDownloadDependencyResolver<ResourceVersion> {
                    Project = ModDownloadDependencies.ReadProject, ExactVersion = ModDownloadDependencies.ReadVersion,
                    Versions = (platform, id, _) => {
                        var list = FilteredVersions(platform, id, ResourceTypes.Mod, minecraft, loader);
                        return decided.TryGetValue(ResourceProjectKey.Get(platform, id), out var chosen) &&
                            list.FirstOrDefault(item => item.Id == chosen.Id) is { } same ? [same] : list;
                    },
                    Installed = Installed
                }.Resolve(project, version, minecraft, loader, token);
                if (plan.CanInstall)
                    foreach (var item in plan.Dependencies)
                        if (item.Project is not null && item.Version is not null) decided.TryAdd(Key(item.Project), item.Version);
                return plan;
            }
            progress?.Invoke(entries.Length, "正在读取前置信息……");
            PrefetchDependencies(matched, minecraft, available, token);
            for (int index = 0; index < matched.Length; index++) {
                token.ThrowIfCancellationRequested();
                var (project, version) = matched[index];
                progress?.Invoke(entries.Length, $"正在解析前置 {index + 1} / {matched.Length} · {project.TranslatedName}");
                var plan = Resolve(project, version);
                if (!plan.CanInstall) { preview.Skipped.Add(new(project, Problem(plan) ?? "无法核对必需前置")); continue; }
                selected.Add((project, version, plan));
            }

            // 3. A selected mod that another selected mod requires takes the version that mod needs (authors pin some
            //    prerequisites exactly, e.g. Iris → Sodium), and its own prerequisites are resolved again for that version.
            var demanded = new Dictionary<string, (ResourceVersion Version, bool Installed, string By)>(StringComparer.Ordinal);
            foreach (var entry in selected)
                foreach (var item in entry.Plan?.Dependencies ?? [])
                    if (item.Project is not null && item.Version is not null)
                        demanded.TryAdd(Key(item.Project), (item.Version, item.Installed, entry.Project.TranslatedName));
            for (int index = 0; index < selected.Count; index++) {
                var (project, version, _) = selected[index];
                if (!demanded.TryGetValue(Key(project), out var required) || required.Version.Id == version.Id) continue;
                token.ThrowIfCancellationRequested();
                if (required.Installed) {
                    preview.Skipped.Add(new(project, $"实例中已有 {required.By} 需要的版本"));
                    selected.RemoveAt(index--);
                    continue;
                }
                progress?.Invoke(entries.Length, $"正在按 {required.By} 的要求调整 · {project.TranslatedName}");
                decided[Key(project)] = required.Version;
                var plan = Resolve(project, required.Version);
                if (!plan.CanInstall) {
                    preview.Skipped.Add(new(project, $"{required.By} 需要的版本无法安装：" + (Problem(plan) ?? "无法核对必需前置")));
                    selected.RemoveAt(index--);
                    continue;
                }
                selected[index] = (project, required.Version, plan);
            }
        } else selected.AddRange(matched.Select(item => (item.Project, item.Version, (ModDownloadDependencyPlan<ResourceVersion>?)null)));

        // 4. Accept mods in order. One whose prerequisites need a different version of something already planned is
        //    skipped with the reason, instead of failing the whole batch.
        var planned = new Dictionary<string, (ResourceVersion Version, string Name, string Owner)>(StringComparer.Ordinal);
        var accepted = new List<ModSelection>();
        foreach (var (project, version, plan) in selected) {
            var needs = new List<(string Key, ResourceVersion Version, string Name)> { (Key(project), version, project.TranslatedName) };
            needs.AddRange((plan?.Dependencies ?? []).Where(item => item.Project is not null && item.Version is not null)
                .Select(item => (Key(item.Project!), item.Version!, item.Name)));
            var clash = needs.FirstOrDefault(need => planned.TryGetValue(need.Key, out var other) && other.Version.Id != need.Version.Id);
            if (clash.Key is not null) {
                var other = planned[clash.Key];
                preview.Skipped.Add(new(project, clash.Key == Key(project)
                    ? $"{other.Owner} 需要它的另一个版本"
                    : $"需要的 {clash.Name} 版本与 {other.Owner} 需要的不同", Conflict: true));
                continue;
            }
            foreach (var need in needs) planned.TryAdd(need.Key, (need.Version, need.Name, project.TranslatedName));
            accepted.Add(new(project, version, plan));
        }
        ApplyCompatibility(preview, accepted, checkDependencies, token,
            () => progress?.Invoke(entries.Length, "正在和实例中已启用的 Mod 核对冲突……"));
    }

    internal static void ApplyCompatibility(FavoriteBatchPreview preview, List<ModSelection> accepted, bool checkDependencies,
        CancellationToken token, Action? progress = null) {
        if (accepted.Count == 0) return;
        string mods = preview.Folder;
        Instance target = preview.Target;
        var candidates = DownloadsFor(accepted, mods, out var installed);
        if (!ModDownloadCompatibility.Enabled) {
            var collision = candidates.GroupBy(file => file.Target, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
            if (collision is not null) throw new IOException($"选中的 Mod 或前置使用相同文件名 {Path.GetFileName(collision.Key)}，请分开选择。");
            preview.Mods.AddRange(candidates);
            preview.InstalledDependencies.AddRange(installed);
            return;
        }
        progress?.Invoke();
        var compatibility = new ModDownloadCompatibility(mods, target, token);
        var declarations = compatibility.ReadOnline(candidates, token);
        preview.Skipped.AddRange(RemoveConflicts(accepted, compatibility, declarations, mods, token, allowMissingForNew: !checkDependencies));
        preview.Mods.AddRange(DownloadsFor(accepted, mods, out installed));
        preview.InstalledDependencies.AddRange(installed);
        var uncheckedFiles = preview.Mods.Where(file => ModDownloadCompatibility.IsUnverified(
            declarations[ModDownloadCompatibility.ProjectKey(file)])).Select(file => file.Version.FileName).ToArray();
        if (uncheckedFiles.Length > 0 || compatibility.InstalledMetadataIncomplete) {
            string candidateNote = uncheckedFiles.Length == 0 ? "" : $"尚未完整读取 {uncheckedFiles.Length} 个候选文件的声明（" +
                string.Join("、", uncheckedFiles.Take(3)) + (uncheckedFiles.Length > 3 ? " 等" : "") + "）。";
            preview.CompatibilityNote = (compatibility.InstalledMetadataIncomplete ? "实例中有 Mod 的声明未能完整读取。" : "") +
                candidateNote + "下载后会再核对一次，发现冲突的项目会跳过。";
        }
        preview.VerifyMods = (staged, cancel) => {
            var current = new ModDownloadCompatibility(mods, target, cancel);
            var remaining = new List<ModSelection>(accepted);
            var stagedFiles = staged.ToDictionary(file => ModDownloadCompatibility.ProjectKey(file.Item), file => file.Item, StringComparer.Ordinal);
            var lateSkips = RemoveConflicts(remaining, current, current.ReadDownloaded(staged, cancel), mods, cancel,
                allowMissingForNew: !checkDependencies, stagedFiles);
            if (lateSkips.Count > 0) {
                string reasons = string.Join("\r\n", lateSkips.Take(3).Select(skip => skip.Project.TranslatedName + " · " + skip.Reason));
                if (remaining.Count == 0) throw new IOException("下载后复核发现冲突，已跳过所有选中的 Mod。\r\n" + reasons);
                ModBase.RunInUi(() => ModMain.Hint($"下载后复核跳过了 {lateSkips.Count} 个有冲突的 Mod。\r\n" + reasons, ModMain.HintType.Red));
            }
            return DownloadsFor(remaining, mods, out _).Select(file => file.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        };
    }

    internal sealed record ModSelection(ResourceProject Project, ResourceVersion Version, ModDownloadDependencyPlan<ResourceVersion>? Plan) {
        internal string Key => ResourceProjectKey.Get(Project.Platform, Project.Id!);
        internal IEnumerable<ModDownloadDependency<ResourceVersion>> Dependencies =>
            (Plan?.Dependencies ?? []).Where(item => item.Project is not null && item.Version is not null);
        internal bool Uses(string key) => Key == key ||
            Dependencies.Any(item => !item.Installed && ResourceProjectKey.Get(item.Project!.Platform, item.Project.Id!) == key);
    }

    internal static ModDownloadInstaller.PreparedFile[] DownloadsFor(IReadOnlyList<ModSelection> selected, string mods,
        out ModDownloadDependency<ResourceVersion>[] present) {
        var primaries = selected.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal);
        var installed = new Dictionary<string, ModDownloadDependency<ResourceVersion>>(StringComparer.Ordinal);
        var downloads = new Dictionary<string, ModDownloadInstaller.PreparedFile>(StringComparer.Ordinal);
        var dependencies = selected.SelectMany(item => item.Dependencies);
        foreach (var item in dependencies) {
            string key = ResourceProjectKey.Get(item.Project!.Platform, item.Project.Id!);
            if (primaries.Contains(key)) { if (!item.Installed) required.Add(key); continue; }
            if (item.Installed) installed.TryAdd(key, item);
            else downloads.TryAdd(key, new(item.Project!, item.Version!, Path.Combine(mods, item.Version!.FileName!), true));
        }
        present = installed.Where(pair => !downloads.ContainsKey(pair.Key)).Select(pair => pair.Value).ToArray();
        return [.. downloads.Values, .. selected.Select(item => new ModDownloadInstaller.PreparedFile(item.Project, item.Version,
            Path.Combine(mods, item.Version.FileName!), false) { RequiredForBatch = required.Contains(item.Key) })];
    }

    internal static List<FavoriteBatchSkip> RemoveConflicts(List<ModSelection> accepted, ModDownloadCompatibility compatibility,
        IReadOnlyDictionary<string, ModDependencyInspector.InspectionReport?> declarations, string mods, CancellationToken token,
        bool allowMissingForNew, IReadOnlyDictionary<string, ModDownloadInstaller.PreparedFile>? staged = null) {
        var skipped = new List<FavoriteBatchSkip>();
        while (accepted.Count > 0) {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<ModDownloadInstaller.PreparedFile> files = DownloadsFor(accepted, mods, out _);
            if (staged is not null) files = files.Select(file => staged[ModDownloadCompatibility.ProjectKey(file)]).ToArray();
            var conflict = compatibility.FindConflict(files, declarations, token, downloaded: staged is not null, allowMissingForNew);
            if (conflict is null) break;
            // Keep earlier selections when both sides are new. Remove all selections
            // that require the file being skipped, then check the new final combination.
            var skip = conflict.Files.Select(file => (
                    File: file,
                    Owners: accepted.Where(item => item.Uses(ModDownloadCompatibility.ProjectKey(file))).ToArray()))
                .Where(entry => entry.Owners.Length > 0)
                .OrderByDescending(entry => accepted.IndexOf(entry.Owners[0])).ThenBy(entry => entry.Owners.Length).First();
            foreach (var owner in skip.Owners) {
                string reason = owner.Key == ModDownloadCompatibility.ProjectKey(skip.File) ? conflict.Message
                    : $"前置 {skip.File.Project.TranslatedName} 有冲突 · {conflict.Message}";
                skipped.Add(new(owner.Project, reason, Conflict: true));
                accepted.Remove(owner);
            }
        }
        return skipped;
    }

    /// <summary>
    /// Warm the caches the resolver reads from: one bulk request for the direct prerequisites' project details,
    /// and their narrowed version lists in parallel. Failures are left for the resolver to report per project.
    /// </summary>
    private static void PrefetchDependencies((ResourceProject Project, ResourceVersion Version)[] matched, string minecraft,
        ModLoaders loaders, CancellationToken token) {
        var primaries = matched.Select(item => item.Project.Id).ToHashSet(StringComparer.Ordinal);
        var references = matched.SelectMany(item => (item.Version.RequiredDependencyReferences ?? [])
                .Where(reference => !string.IsNullOrWhiteSpace(reference.ProjectId) && !primaries.Contains(reference.ProjectId!))
                .Select(reference => (item.Project.Platform, Id: reference.ProjectId!)))
            .Distinct().ToArray();
        if (references.Length == 0) return;
        foreach (var group in references.GroupBy(reference => reference.Platform)) {
            token.ThrowIfCancellationRequested();
            try { _ = ResourceProject.FromProjectIds(group.Select(reference => reference.Id).ToArray(), group.Key).ToList(); }
            catch (Exception error) when (error is not OperationCanceledException) { Logger.Warn(error, "批量读取前置项目信息失败"); }
        }
        // The resolver needs exactly one loader; with several installed it narrows per mod and fetches on demand.
        if (loaders == ModLoaders.None || ((int)loaders & ((int)loaders - 1)) != 0) return;
        RunParallel(references.Length, token, index => {
            try { FilteredVersions(references[index].Platform, references[index].Id, ResourceTypes.Mod, minecraft, loaders); }
            catch (Exception error) when (error is not OperationCanceledException) { Logger.Warn(error, "预取前置版本列表失败"); }
        });
    }

    private static void PrepareResources(FavoriteBatchPreview preview, ResourceFavorite[] entries, CancellationToken token,
        Action<int, string>? progress) {
        ResourceTypes type = preview.Type;
        // Resource packs and shaders usually work across versions, so fall back to the newest file when none names this one.
        bool loose = type is ResourceTypes.ResourcePack or ResourceTypes.Shader;
        ResourceVersion? Pick(IEnumerable<ResourceVersion> files, string projectId, bool requireGame) => files
            .Where(file => file.DownloadAvailable && file.DownloadUrls is { Count: > 0 } && !string.IsNullOrEmpty(file.Id) &&
                (file.ResourceType & type) != 0 && (file.ProjectId is null || file.ProjectId == projectId) &&
                file.FileName is { } name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                (!requireGame || (file.ExactGameVersions ?? file.GameVersions)?.Contains(preview.Game, StringComparer.Ordinal) == true))
            .OrderBy(file => file.ReleaseTypeCode == 1 ? 0 : 1).ThenByDescending(file => file.ReleaseDate).FirstOrDefault();

        var found = new (ResourceProject Project, ResourceVersion? Version, string? Skip)[entries.Length];
        int done = 0;
        RunParallel(entries.Length, token, index => {
            var entry = entries[index];
            var project = new ResourceProject(entry.ProjectJson);
            var (platform, id) = (entry.Identity.Platform, entry.Identity.ProjectId);
            try {
                var version = Pick(FilteredVersions(platform, id, entry.Types, preview.Game, ModLoaders.None), id, true) ??
                    (loose ? Pick(FilteredVersions(platform, id, entry.Types, null, ModLoaders.None), id, false) : null);
                found[index] = version is null ? (project, null, $"没有适用于 {preview.Game} 的版本") : (project, version, null);
            } catch (OperationCanceledException) { throw; }
            catch (Exception error) {
                Logger.Warn(error, "无法读取收藏资源的兼容版本");
                found[index] = (project, null, "无法读取下载源的版本信息");
            }
            int count = Interlocked.Increment(ref done);
            progress?.Invoke(count, $"已核对 {count} / {entries.Length} · {project.TranslatedName}");
        });
        token.ThrowIfCancellationRequested();

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (project, version, skip) in found) {
            if (version is null) { preview.Skipped.Add(new(project, skip ?? "没有匹配的可下载版本")); continue; }
            string path = Path.Combine(preview.Folder, version.FileName!);
            if (File.Exists(path)) { preview.Skipped.Add(new(project, "实例中已有同名文件")); continue; }
            if (!targets.Add(path)) { preview.Skipped.Add(new(project, "与其他所选项目文件名相同")); continue; }
            preview.Resources.Add((project, version, path));
        }
    }

    internal static string LoaderName(ModLoaders loaders) =>
        loaders == ModLoaders.None ? "原版" : string.Join(" / ", loaders.Flags().Select(loader => loader.ToString()));

    private static string DescribeSkipped(IReadOnlyList<FavoriteBatchSkip> skipped) => skipped.Count == 0 ? "" :
        $"\n\n跳过 {skipped.Count} 项\n" + string.Join("\n", skipped.Take(8).Select(item => item.Project.TranslatedName + "：" + item.Reason)) +
        (skipped.Count > 8 ? $"\n另有 {skipped.Count - 8} 项" : "");
}
