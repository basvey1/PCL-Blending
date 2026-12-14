using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class ResourceDetailPageController<TProject, TVersion, TCard, TResourceItem, TInstance, TState, TInstanceCard, TLoader, TNetFile, TAnimation> {
    private static string SafeDisplay(string name) => name.Replace("\\", "＼").Replace("/", "／").Replace("|", "｜").Replace(":", "：").Replace("<", "＜").Replace(">", "＞").Replace("*", "＊").Replace("?", "？").Replace("\"", "").Replace("： ", "：");
    public void InstallClick(FrameworkElement sender, EventArgs args) {
        try {
            TVersion file = (TVersion)sender.Tag;
            var project = Project;
            string name = project.Platform + " 整合包下载：" + project.TranslatedName + " ";
            string packName = SafeDisplay(project.TranslatedName!.Replace(".zip", "").Replace(".rar", "").Replace(".mrpack", ""));
            string minecraftFolder = download.MinecraftFolder();
            string versions = Path.Combine(minecraftFolder, "versions");
            DownloadNameValidator validator = download.NameValidator(versions);
            if (!Same(validator.Validate(packName), "")) packName = "";
            string? instanceName = validator.Prompt(packName);
            if (string.IsNullOrEmpty(instanceName)) return;
            string logo = host.HeaderLogo(ResourceItem!);
            var source = new JObject {
                ["platform"] = project.Platform.ToString(), ["project"] = project.Id, ["version"] = file.Id
            };
            string archiveName = project.Platform == ResourcePlatforms.CurseForge ? "modpack.zip" : "modpack.mrpack";
            TLoader prepare = download.Loaders.NewTask<int, string>("下载整合包文件", task => {
                CancellationToken cancellation = task.Cancellation();
                cancellation.ThrowIfCancellationRequested();
                string archive = Path.Combine(download.RequestTempFolder(), archiveName);
                TLoader? installer = null;
                bool handedOff = false;
                try {
                    var fileToDownload = download.NetFile(file, archive, ResourceDownloadReason.Standalone, file.GameVersions.FirstOrDefault(), file.ModLoaders);
                    download.DownloadPackArchive(fileToDownload, cancellation, task.ProgressProvider(0, .99));
                    cancellation.ThrowIfCancellationRequested();
                    download.InstallPack(archive, instanceName, FileUtils.Exists(logo) ? logo : null,
                        source, minecraftFolder, created => installer = created);
                    handedOff = true;
                } finally {
                    // The callback records the installer before it starts, including a partial handoff.
                    try {
                        if (installer is not null && (!handedOff || cancellation.IsCancellationRequested))
                            download.CancelPackInstall(installer);
                    } finally {
                        _ = download.ReleasePackArchive(archive, installer);
                    }
                }
            }, new MinecraftDownloadLoaderSettings());
            // Keep ownership in this worker until the download has finished draining.
            download.InterruptOnCancel(prepare, false);
            TLoader loader = download.Loaders.Combo<string>(name, [prepare], new MinecraftDownloadLoaderSettings());
            download.Loaders.OnStateChanged(loader, current => {
                int state = download.Loaders.State(current);
                if (state == download.States.Failed) download.Hint(download.Loaders.Name(current) + "失败：" + download.Loaders.Error(current)!.GetDisplay(false), 1);
                else if (state == download.States.Canceled) download.Hint(download.Loaders.Name(current) + "已取消！", 0);
            });
            download.Loaders.Start(loader, PathUtils.AddSlashSuffix(Path.Combine(versions, instanceName)));
            download.Loaders.AddTaskbar<string>(loader);
            download.RefreshDownload(); download.TaskManager();
        } catch (Exception error) { Logger.Error(error, "下载资源整合包失败"); }
    }

    private string DownloadFileName(TVersion file) {
        string name = file.FileName!;
        if (Same(Project.TranslatedName, Project.RawName) || string.IsNullOrWhiteSpace(Project.TranslatedName)) return name;
        string chinese = SafeDisplay(Project.TranslatedName.BeforeFirst(" (").BeforeFirst(" - "));
        return download.TranslateSetting() switch {
            0 => "【" + chinese + "】" + name, 1 => "[" + chinese + "] " + name, 2 => chinese + "-" + name,
            3 when file.ResourceType == ResourceTypes.ModPack => name + "-" + chinese,
            3 => Path.GetFileNameWithoutExtension(name) + "-" + chinese + Path.GetExtension(name), _ => name
        };
    }

    public void SaveClick(object sender, EventArgs args) {
        FrameworkElement element = (FrameworkElement)sender;
        var file = (TVersion)(host.IsVersionRow(element) ? element : (FrameworkElement)element.Parent).Tag;
        DownloadResource(file, true);
    }

    private void DownloadResource(TVersion file, bool saveAs) {
        try {
            var type = TargetResourceType is ResourceTypes.ResourcePack or ResourceTypes.Shader or ResourceTypes.ModPack
                ? TargetResourceType : file.ResourceType;
            string kind = type switch {
                ResourceTypes.Map => "地图", ResourceTypes.DataPack => "数据包", ResourceTypes.Shader => "光影包",
                ResourceTypes.ResourcePack => "资源包", ResourceTypes.ModPack => "整合包", ResourceTypes.Mod => "Mod", _ => "资源"
            };
            string name = DownloadFileName(file);
            if (type != ResourceTypes.ModPack) name = name.Replace("~", "-");
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name is "." or ".." || Path.GetFileName(name) != name)
                throw new IOException("下载源提供的文件名无效。");
            var reason = TargetResourceType == ResourceTypes.Any ? ResourceDownloadReason.Dependency : ResourceDownloadReason.Standalone;
            if (saveAs || type is not (ResourceTypes.Mod or ResourceTypes.Map or ResourceTypes.DataPack or ResourceTypes.ResourcePack or ResourceTypes.Shader)) {
                SaveCopy(file, type, kind, name, reason);
                return;
            }

            // Pin the instance before resolving its isolation mode or enumerating worlds.
            var owner = DownloadTargetInstance ?? download.SelectedInstance();
            if (owner is null) {
                download.Hint("请先选择游戏实例，或点击右侧的另存为图标。", 0);
                return;
            }
            if (type == ResourceTypes.Mod) {
                download.InstallMod(Project, file, name, reason, owner);
                return;
            }
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
                download.Hint("该文件不是 ZIP 压缩包，请使用另存为。", 1);
                return;
            }
            download.RunInNewThread(() => {
                try {
                    if (!owner.IsLoaded) owner.Load();
                    string root = owner.PathIndie;
                    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(owner.PathVersion))
                        throw new IOException("所选实例已不可用，请重新选择实例。");
                    string[] worlds = type == ResourceTypes.DataPack ? download.Worlds(owner) : [];
                    download.RunInUi(() => {
                        try { InstallResource(file, type, kind, name, reason, owner, root, worlds); }
                        catch (Exception error) { Logger.Error(error, "安装" + kind + "失败", LogBehavior.Toast); }
                    });
                } catch (Exception error) { Logger.Error(error, "准备下载" + kind + "失败", LogBehavior.Toast); }
            }, "准备下载" + kind);
        } catch (Exception error) { Logger.Error(error, saveAs ? "另存为资源失败" : "准备下载资源失败", LogBehavior.Toast); }
    }

    private void InstallResource(TVersion file, ResourceTypes type, string kind, string name, ResourceDownloadReason reason,
        TInstance owner, string root, string[] worlds) {
        string? saves = null, world = null;
        string folder;
        switch (type) {
            case ResourceTypes.ResourcePack: folder = Path.Combine(root, "resourcepacks"); break;
            case ResourceTypes.Shader: folder = Path.Combine(root, "shaderpacks"); break;
            case ResourceTypes.Map: folder = saves = Path.Combine(root, "saves"); break;
            case ResourceTypes.DataPack:
                if (worlds.Length == 0) {
                    download.Hint("当前实例没有存档，请先创建存档或使用另存为。", 0);
                    return;
                }
                int? choice = worlds.Length == 1 ? 0 : download.ChooseWorld(worlds.Select(path => Path.GetFileName(path)).ToArray());
                if (choice is not int index || (uint)index >= (uint)worlds.Length) return;
                world = worlds[index];
                folder = Path.Combine(world, "datapacks");
                break;
            default: throw new InvalidOperationException("不支持自动安装此资源。");
        }
        var versions = file.ExactGameVersions is { Count: > 0 } exact ? exact : file.GameVersions;
        string game = owner.Version.VanillaName;
        if (owner.Version.Reliable && McVersion.IsStandardFormat(game) && versions.Any(McVersion.IsStandardFormat) &&
            !versions.Contains(game, StringComparer.OrdinalIgnoreCase) && download.ConfirmCompatibility is { } confirm &&
            !confirm($"下载源未标注此文件支持目标实例的 Minecraft {game}。是否继续下载？")) return;

        if (!Directory.Exists(owner.PathVersion) || !PathUtils.IsSame(root, owner.PathIndie))
            throw new IOException("实例目录已变化，请重新下载。");
        if (world is not null && !File.Exists(Path.Combine(world, "level.dat")))
            throw new IOException("所选存档已不存在，请重新选择。");
        InstanceResourcePaths.EnsureWithin(root, folder, false, PathUtils.RemoveExtendedPrefix);
        if (saves is not null) folder = download.MapDownloadFolder(saves);
        else Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, name);
        // There is no SaveFile overwrite prompt on this path. Preserve existing archives.
        for (int i = 2; File.Exists(target) || Directory.Exists(target); i++) {
            if (i > 10000) throw new IOException("找不到可用的文件名，请使用另存为。");
            target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}).zip");
        }
        InstanceResourcePaths.EnsureWithin(root, target, false, PathUtils.RemoveExtendedPrefix);
        StartFile(file, target, reason, kind, false, saves);
    }

    private void SaveCopy(TVersion file, ResourceTypes type, string kind, string name, ResourceDownloadReason reason) {
        bool pack = type == ResourceTypes.ModPack;
        var selected = type == ResourceTypes.Mod ? download.SelectedInstance() : null;
        string extension = Path.GetExtension(file.FileName!).TrimStart('.');
        if (pack && !extension.Equals("mrpack", StringComparison.OrdinalIgnoreCase)) extension = "zip";
        string? target = download.SaveFile(name, pack ? null : download.CachedFolders.Get(type), extension, kind + "文件");
        if (string.IsNullOrWhiteSpace(target)) return;
        if (type == ResourceTypes.Mod) {
            foreach (var instance in new[] { DownloadTargetInstance, selected, download.SelectedInstance() }.OfType<TInstance>().Distinct()) {
                if (ResourceDownloadFolderHistory.IsModDestination(target, ChooseModDownloadFolder(instance, null)!)) {
                    download.Hint("另存为不能选择当前实例的 mods 文件夹或其子目录。请直接点击版本行安装。", 1);
                    return;
                }
            }
        }
        if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("请另选普通文件，不能覆盖文件链接。");
        if (!pack) download.CachedFolders.Remember(type, PathUtils.RemoveLastPart(target));
        StartFile(file, target, reason, kind, true, null);
    }

    private void StartFile(TVersion file, string target, ResourceDownloadReason reason, string kind, bool saveAs, string? saves) {
        List<TLoader> tasks = [download.Loaders.Download("下载文件", new() { download.NetFile(file, target, reason, null, ModLoaders.None) },
            new MinecraftDownloadLoaderSettings { ProgressWeight = 6, Block = true })];
        if (saves is not null) tasks.Add(CreateMapInstallLoader(download, target, saves));
        bool pack = file.ResourceType == ResourceTypes.ModPack;
        string name = pack ? "整合包下载：" + Path.GetFileNameWithoutExtension(target) + " " :
            kind + (saveAs ? "另存为：" : "下载：") + Path.GetFileName(target) + " ";
        TLoader loader = download.Loaders.Combo<int>(name, tasks, new MinecraftDownloadLoaderSettings());
        download.Loaders.OnStateChanged(loader, current => {
            download.StateHint(current);
            if (download.Loaders.State(current) != download.States.Finished) return;
            if (pack) download.Explorer(target);
            else if (!saveAs && saves is null) download.RefreshCurrentResources();
        });
        download.Loaders.Start(loader, 1);
        download.Loaders.AddTaskbar<int>(loader);
        if (!pack) download.Hint((saveAs ? "开始另存为：" : "开始下载" + kind + "：") + Path.GetFileName(target), 0);
        download.RefreshDownload();
        download.RibbleDownload();
    }

    public static TLoader CreateMapInstallLoader(ResourceDetailDownloadHost<TLoader, TNetFile, TVersion, TInstance> download, string target, string savesFolder) {
        TLoader loader = download.Loaders.NewTask<int, string>("解压安装地图存档", task => {
            try { task.Output = download.InstallMap(target, savesFolder, task.Cancellation()); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { throw new IOException("地图已下载，但自动解压安装失败，原 ZIP 已保留：" + target + "\r\n" + error.Message, error); }
        }, new MinecraftDownloadLoaderSettings { ProgressWeight = 2 });
        download.InterruptOnCancel(loader, false);
        download.Loaders.OnStateChanged(loader, current => {
            if (download.Loaders.State(current) != download.States.Finished) return;
            download.Hint("地图已解压安装：" + Path.GetFileName(download.Loaders.WrapTask<int, string>(loader).Output), 2); download.RefreshCurrentResources();
        });
        return loader;
    }
}
