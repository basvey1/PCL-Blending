#nullable disable
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;
public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
    public void McLaunchNatives(LegacyLaunchTask<int, int> Loader) => ExtractNatives(Loader, SelectedJavaLibraries(true));

    private void ExtractNatives(LegacyLaunchTask<int, int> loader, IEnumerable<LegacyMinecraftLibrary> libraries)
    {

        // 创建文件夹
        string Target = GetNativesFolder();
        DirectoryUtils.Create(Target);

        // 解压文件
        McLaunchLog("正在解压 Natives 文件");
        var ExistFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (LegacyMinecraftLibrary Native in libraries)
        {
            if (loader.IsCanceled) throw new OperationCanceledException();
            if (!Native.IsNatives)
                continue;
            ZipArchive Zip;
            try
            {
                Zip = FileUtils.OpenZip(Native.LocalPath);
            }
            catch (InvalidDataException ex)
            {
                Logger.Warn(ex, $"打开 Natives 文件失败（{Native.LocalPath}）");
                FileUtils.Delete(Native.LocalPath);
                throw new Exception("无法打开 Natives 文件（" + Native.LocalPath + "），该文件可能已损坏，请重新尝试启动游戏");
            }
            using var archive = Zip;
            foreach (var Entry in archive.Entries)
            {
                if (loader.IsCanceled) throw new OperationCanceledException();
                string FileName = Entry.FullName;
                if (PathUtils.GetExtension(FileName) == "dll")
                {
                    // 实际解压文件的步骤
                    string FilePath = Target + FileName;
                    ExistFiles.Add(FilePath);
                    var OriginalFile = FileUtils.GetInfo(FilePath);
                    if (OriginalFile.Exists)
                    {
                        if (OriginalFile.Length == Entry.Length)
                        {
                            if (host.Debug())
                                McLaunchLog("无需解压：" + FilePath);
                            continue;
                        }
                        // 删除原文件
                        try
                        {
                            FileUtils.Delete(FilePath);
                        }
                        catch (UnauthorizedAccessException ex)
                        {
                            McLaunchLog("删除原 dll 访问被拒绝，这通常代表有一个 MC 正在运行，跳过解压：" + FilePath);
                            McLaunchLog("实际的错误信息：" + ex.GetDisplay(true));
                            break;
                        }
                    }
                    // 解压新文件
                    using var data = Entry.Open();
                    FileUtils.Write(FilePath, data);
                    McLaunchLog("已解压：" + FilePath);
                }
            }
        }

        // 删除多余文件
        foreach (string FileName in DirectoryUtils.EnumerateFiles(Target))
        {
            if (loader.IsCanceled) throw new OperationCanceledException();
            if (ExistFiles.Contains(FileName))
                continue;
            try
            {
                McLaunchLog("删除：" + FileName);
                FileUtils.Delete(FileName);
            }
            catch (UnauthorizedAccessException ex)
            {
                McLaunchLog("删除多余文件访问被拒绝，跳过删除步骤");
                McLaunchLog("实际的错误信息：" + ex.GetDisplay(true));
                return;
            }
        }

    }


public string GetNativesFolder(TInstance Instance = null)
    {
        bool x86 = McLaunchJavaSelected?.Is32Bit == true && (Instance is null || ReferenceEquals(Instance, McInstanceSelected));
        if (Instance is null)
            Instance = McInstanceSelected;
        string suffix = x86 ? "-natives-x86-lf" : "-natives-lf";
        string Result = PathUtils.AddSlashSuffix(PathUtils.ToShortPath(Instance.PathVersion)) + Instance.Name + suffix + @"\";
        if (!(host.IsGbkEncoding() || Result.IsAsciiOnly()))
        {
            string fallback = PathUtils.ForCompare(Instance.PathVersion).GetStableHashCode().ToString("X") + suffix;
            Result = Path.Combine(LauncherRuntimePaths.RoamingFolder, "Natives", fallback);
            if (!Result.IsAsciiOnly())
            {
                Result = Path.Combine(LauncherRuntimePaths.SystemFolder(host.OsDrive()), "Natives", fallback);
            }
        }
        DirectoryUtils.Create(Result); // 提前创建，这样 DirectoryUtils.Shorten 才有结果（否则在长路径下首次启动 Forge 会崩溃）
        return PathUtils.AddSlashSuffix(PathUtils.ToShortPath(Result));
    }


public void McLaunchPrerun()
    {

        // 使用高性能显卡
        if (Setting<bool>("LaunchAdvanceGraphicCard"))
        {
            try
            {
                host.SetGpuPreference(McLaunchJavaSelected.JavaExePath);
                host.SetGpuPreference(host.ExecutablePath());
            }
            catch (Exception ex)
            {
                if (host.IsAdmin())
                {
                    Logger.Warn(ex, "直接调整显卡设置失败");
                }
                else
                {
                    Logger.Warn(ex, "直接调整显卡设置失败，将以管理员权限重启 PCL 再次尝试");
                    try
                    {
                        if (host.RunAdminTaskDone($"--gpu \"{McLaunchJavaSelected.JavaExePath}\""))
                        {
                            McLaunchLog("以管理员权限重启 PCL 并调整显卡设置成功");
                        }
                        else
                        {
                            throw new Exception("调整过程中出现异常");
                        }
                    }
                    catch (Exception exx)
                    {
                        Logger.Error(exx, "调整显卡设置失败，Minecraft 可能会使用默认显卡运行", LogBehavior.Toast);
                    }
                }
            }
        }

        // 更新 launcher_profiles.json
        do
        {
            try
            {
                // 确保可用
                if (!(McLoginLoader.Output.Type == "Microsoft"))
                    break;
                host.CreateLauncherProfiles(host.SelectedFolder());
                // 构建需要替换的 Json 对象
                string ReplaceJsonString = "\n            {\n              \"authenticationDatabase\": {\n                \"00000111112222233333444445555566\": {\n                  \"username\": \"" + McLoginLoader.Output.Name.Replace("\"", "-") + "\",\n                  \"profiles\": {\n                    \"66666555554444433333222221111100\": {\n                        \"displayName\": \"" + McLoginLoader.Output.Name + "\"\n                    }\n                  }\n                }\n              },\n              \"clientToken\": \"" + McLoginLoader.Output.ClientToken + "\",\n              \"selectedUser\": {\n                \"account\": \"00000111112222233333444445555566\", \n                \"profile\": \"66666555554444433333222221111100\"\n              }\n            }";
                JObject ReplaceJson = (JObject)ReplaceJsonString.DeserializeJson();
                // 更新文件
                JObject Profiles = (JObject)FileUtils.ReadAsJson(host.SelectedFolder() + "launcher_profiles.json");
                Profiles.Merge(ReplaceJson);
                FileUtils.Write(host.SelectedFolder() + "launcher_profiles.json", Profiles.ToString(), encoding: LegacyEncoding("GB18030"));
                McLaunchLog("已更新 launcher_profiles.json");
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "更新 launcher_profiles.json 失败，将在删除文件后重试");
                try
                {
                    FileUtils.Delete(host.SelectedFolder() + "launcher_profiles.json");
                    host.CreateLauncherProfiles(host.SelectedFolder());
                    // 构建需要替换的 Json 对象
                    string ReplaceJsonString = "\n                    {\n                      \"authenticationDatabase\": {\n                        \"00000111112222233333444445555566\": {\n                          \"username\": \"" + McLoginLoader.Output.Name.Replace("\"", "-") + "\",\n                          \"profiles\": {\n                            \"66666555554444433333222221111100\": {\n                                \"displayName\": \"" + McLoginLoader.Output.Name + "\"\n                            }\n                          }\n                        }\n                      },\n                      \"clientToken\": \"" + McLoginLoader.Output.ClientToken + "\",\n                      \"selectedUser\": {\n                        \"account\": \"00000111112222233333444445555566\", \n                        \"profile\": \"66666555554444433333222221111100\"\n                      }\n                    }";
                    JObject ReplaceJson = (JObject)ReplaceJsonString.DeserializeJson();
                    // 更新文件
                    JObject Profiles = (JObject)FileUtils.ReadAsJson(host.SelectedFolder() + "launcher_profiles.json");
                    Profiles.Merge(ReplaceJson);
                    FileUtils.Write(host.SelectedFolder() + "launcher_profiles.json", Profiles.ToString(), encoding: LegacyEncoding("GB18030"));
                    McLaunchLog("已在删除后更新 launcher_profiles.json");
                }
                catch (Exception exx)
                {
                    Logger.Error(exx, "更新 launcher_profiles.json 失败");
                }
            }
        }
        while (false);

        // 更新 options.txt
        string gameRoot = McInstanceSelected.PathIndie;
        try
        {
            string SetupFileAddress = PersonalOptionsFiles.ApplyDefaultLanguage(gameRoot, Setting<bool>("ToolHelpChinese"),
                McInstanceSelected.Version, host.ClearIniCache,
                () => (int?)McInstanceSelected.JsonVersion?["world_version"]);
            // 窗口
            switch (Setting<int>("LaunchArgumentWindowType"))
            {
                case 0: // 全屏
                    {
                        host.WriteIni(SetupFileAddress, "fullscreen", "true");
                        break;
                    }
                case 1: // 默认
                        // 其他
                    {
                        break;
                    }

                default:
                    {
                        host.WriteIni(SetupFileAddress, "fullscreen", "false");
                        break;
                    }
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "更新 options.txt 失败", LogBehavior.Toast);
        }
        if (CurrentLaunchOptions.SaveBatch is null)
        {
            CurrentLaunchOptions.PersonalOptions = null;
            try
            {
                CurrentLaunchOptions.PersonalOptions = host.PreparePersonal(McInstanceSelected);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "个人游戏设置同步未完成，保留现有游戏配置");
            }
        }
    }

}
