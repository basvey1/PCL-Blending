using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact>
    where TMod : LocalResourceFileData<TProject,TVersion> where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData
    where TItem : FrameworkElement where TInstance : class where TDownload : class where TButton : FrameworkElement where TImpact : ModDependencyImpactItemData {
    public void UpdateMods(IEnumerable<TMod> mods, bool ModeConfirmed = false) {
        if (!AllowModWrite(host)) return;
        if (host.HistoryBusy()) { host.Hint("请等待环境还原操作完成。", 0, true); return; }
        TInstance? snapshot = host.Instance();
        if (snapshot is null) return;
        if (host.GameBlockReason(snapshot) is { } blocked) { host.Hint(blocked, 1, true); return; }
        if (host.UpdateRefusal(snapshot) is { } refusal) { host.Hint(refusal, 1, true); return; }
        var selected = mods.ToList();
        string gameFolder = host.GameFolder(snapshot);
        string pathMods = Path.Combine(gameFolder, "mods") + Path.DirectorySeparatorChar;
        if (host.UpdatingFolders().Contains(pathMods, StringComparer.OrdinalIgnoreCase)) {
            host.Hint("此实例正在更新 Mod，请稍候。", 0, true);
            return;
        }
        if (host.ModpackMode()) {
            if (!ModeConfirmed && !host.ConfirmMode("更新 Mod")) return;
        } else if (!host.ReadBoolean("HintUpdateMod") || selected.Count >= 15) {
            if (host.Message("新版本 Mod 可能不兼容旧存档或者其他 Mod，这可能导致游戏崩溃，甚至永久损坏存档！\r\n如果你在游玩整合包，请千万不要自行更新 Mod！\r\n\r\n在更新前，请先备份存档，并检查 Mod 的更新日志。\r\n如果更新后出现问题，你也可以在回收站找回更新前的 Mod。", "Mod 更新警告", "我已了解风险，继续更新", "取消", true) != 1)
                return;
            host.WriteSetting("HintUpdateMod", true);
        }
        try {
            var plan = new LegacyLocalModFiles<TMod,TProject,TVersion,TDownload>(selected, host.TempPath, host.ToNetFile);
            if (plan.Files.Count == 0) return;
            LegacyModUpdateJob loader = host.CreateUpdateJob(() => "Mod 更新：" + host.InstanceName(snapshot), plan.Files, plan.Files.Count * 1.5,
                token => host.WithUpdateLock(snapshot, () => {
                    EnsureUpdateAllowed();
                    if (!PathUtils.IsSame(gameFolder, host.GameFolder(snapshot)))
                        throw new IOException("游戏目录已变化，请重新检查更新。");
                    string stamp = DependencyStamp(gameFolder);
                    PackDependencyOrigin? origin = null;
                    plan.Replace(() => {
                        if (plan.EnabledReplacements.Count == 0) return;
                        origin = host.ReadPackOrigin(snapshot, token);
                        var problems = host.CheckUpdateDependencies(snapshot, plan.EnabledReplacements, origin.IsPack, token);
                        if (problems.Count == 0) return;
                        if (origin.IsPack) {
                            var blocking = problems.Where(problem => !problem.Advisory)
                                .OrderByDescending(problem => problem.Confirmed).ToArray();
                            if (blocking.Length > 0)
                                throw new ModUpdateDependencyException(
                                    "这次模组更新会影响整合包当前的组合，已保留原有 Mod。请按下列结果调整更新选择，或通过「整合包更新」使用作者提供的版本。\r\n\r\n" +
                                    DependencyDetails(blocking));
                            token.ThrowIfCancellationRequested();
                            if (host.Message("本次更新会产生以下加载器警告。请核对后再继续。\r\n\r\n" +
                                DependencyDetails(problems), "Mod 更新警告", "取消更新", "仍然更新", true) != 2)
                                throw new OperationCanceledException();
                            return;
                        }
                        var confirmed = problems.Where(problem => problem.Confirmed).ToArray();
                        if (confirmed.Length > 0)
                            throw new ModUpdateDependencyException(
                                "本次更新会引入下列模组加载问题。已保留原有 Mod，请调整更新选择或补齐兼容前置。\r\n\r\n" +
                                DependencyDetails(confirmed));
                        token.ThrowIfCancellationRequested();
                        if (host.Message("以下模组依赖或加载规则需要进一步核对。\r\n\r\n" +
                            DependencyDetails(problems), "核对新版必需前置", "取消更新", "仍然更新", true) != 2)
                            throw new OperationCanceledException();
                    }, () => {
                        host.CaptureHistory(snapshot, "更新模组前", token);
                        if (!PathUtils.IsSame(gameFolder, host.GameFolder(snapshot)) || DependencyStamp(gameFolder) != stamp ||
                            origin?.IsPack == true && origin.Refresh(token).Fingerprint != origin.Fingerprint)
                            throw new IOException("检查期间 Mod 文件或游戏目录已变化，请重新检查更新。");
                        EnsureUpdateAllowed();
                    }, token);
                }));
            void EnsureUpdateAllowed() {
                if (host.GameBlockReason(snapshot) is { } reason) throw new IOException(reason + "已保留原有 Mod。");
                if (host.HistoryBusy()) throw new IOException("正在还原实例，已保留原有 Mod。");
            }
            loader.SetOnStateChanged(Finished);
            Logger.Info($"开始更新 {plan.Files.Count} 个 Mod：{string.Join("，", selected.Select(mod => mod.File.Name))}");
            host.UpdatingFolders().Add(pathMods);
            try { loader.Start(); }
            catch { host.UpdatingFolders().Remove(pathMods); throw; }
            loader.AddTaskbar();
            host.RefreshDownloadButton();
            host.RibbleDownloadButton();
            ReloadModList(true);

            void Finished(LegacyModUpdateJob job) {
                int state = job.State();
                if (state is not (2 or 3 or 4)) return;
                Logger.Info($"已从正在进行 Mod 更新的文件夹列表移除：{pathMods}");
                host.UpdatingFolders().Remove(pathMods);
                host.Background(plan.Clean, "Clean Mod Update Cache", ThreadPriority.BelowNormal);
                switch (state) {
                    case 2 when plan.FinishedFileNames.Count == 1:
                        host.Hint($"已成功更新 {plan.FinishedFileNames[0]}！", 2, true);
                        break;
                    case 2 when plan.FinishedFileNames.Count > 1:
                        host.Hint($"已成功更新 {plan.FinishedFileNames.Count} 个 Mod！", 2, true);
                        break;
                    case 3:
                        Exception? error = job.Error();
                        if (error?.GetBaseException() is ModUpdateDependencyException dependency)
                            host.Message(dependency.Message, "Mod 更新需要核对", "知道了", "", true);
                        else
                            host.Hint("Mod 更新失败：" + error.GetDisplay(false), 1, true);
                        break;
                    case 4:
                        host.Hint("Mod 更新已中止！", 3, true);
                        break;
                }
            }
        } catch (IOException error) {
            Logger.Warn(error, "初始化 Mod 更新失败", LogBehavior.None);
            host.Hint("Mod 更新失败：" + error.Message, 1, true);
        } catch (Exception error) { Logger.Warn(error, "初始化 Mod 更新失败"); }
    }

    private static string DependencyDetails(IReadOnlyList<ModUpdateDependencyFinding> problems) {
        string details = string.Join("\r\n\r\n", problems.Take(8).Select(problem => problem.Message));
        return problems.Count > 8 ? details + $"\r\n\r\n还有 {problems.Count - 8} 项问题。" : details;
    }
}
