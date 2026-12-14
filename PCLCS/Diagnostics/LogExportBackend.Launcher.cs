// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using MeloongCore;

namespace PCLCS;

public sealed partial class LogExportBackend
{
    public LauncherLogInfo ReadLauncherLogs()
    {
        try
        {
            string? folder = LauncherLogFolder();
            if (folder is null) return new([], "暂无启动器日志");

            // Shared's FileLogger rotates the current log through slots 2 to 5.
            List<LogFileInfo> files = [];
            bool hasCurrentLog = false;
            for (int slot = 1; slot <= 5; slot++)
            {
                var file = new FileInfo(Path.Combine(folder, $"{LauncherRuntimePaths.LogFilePrefix}{slot}.txt"));
                if (!file.Exists) continue;
                bool isCurrent = slot == 1;
                hasCurrentLog |= isCurrent;
                files.Add(new(file.Name, file.FullName, file.Length, file.LastWriteTime, isCurrent ? "本次运行" : "启动器日志"));
            }

            if (files.Count == 0) return new([], "暂无启动器日志");
            string size = InstanceResourceDetailsRules.FormatSize(files.Sum(file => file.Size));
            string summary = hasCurrentLog
                ? files.Count == 1 ? "本次运行日志" : $"本次运行日志与 {files.Count - 1} 份历史日志"
                : $"{files.Count} 份历史日志";
            return new(files.AsReadOnly(), $"{summary}，共 {size}");
        }
        catch (Exception error)
        {
            LogExportWarning("读取启动器日志列表失败", error);
            return new([], "暂无启动器日志");
        }
    }

    public Task<LogExportResult> ExportLauncherLogsAsync(string zipPath, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                LauncherLogInfo logs = ReadLauncherLogs();
                if (logs.Files.Count == 0) return new LogExportResult(false, "没有可导出的启动器日志。", null);

                string? currentLog = logs.Files.FirstOrDefault(file =>
                    file.Name.Equals(LauncherRuntimePaths.LatestLogName, StringComparison.OrdinalIgnoreCase))?.FullPath;
                string environment = await BuildLauncherEnvironmentAsync(currentLog, cancellation).ConfigureAwait(false);
                List<ArchiveEntry> entries = logs.Files.Select(file => new ArchiveEntry(file.Name, Source: file.FullPath)).ToList();
                entries.Add(new("环境信息.txt", Text: environment));
                return await WriteArchiveAsync(zipPath, entries, $"已导出 {logs.Files.Count} 份启动器日志。", cancellation)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return new LogExportResult(false, "已取消日志导出。", null);
            }
            catch (Exception error)
            {
                return ArchiveFailure(error);
            }
        });

    internal string? LauncherLogFolder()
    {
        try
        {
            return LauncherRuntimePaths.DataFolder(Paths.Base);
        }
        catch (Exception error)
        {
            LogExportWarning("读取启动器日志目录失败", error);
            return null;
        }
    }

    private static async Task<string> BuildLauncherEnvironmentAsync(string? currentLog, CancellationToken cancellation)
    {
        Assembly? launcher = Assembly.GetEntryAssembly();
        string? version = launcher?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? launcher?.GetName().Version?.ToString();
        // Both hosts publish this constant. Reading metadata avoids initializing the desktop type.
        string? channel = launcher?.GetType("PCL.ModBase")?.GetField("BuildTypeDisplay")?.GetRawConstantValue() as string;
        var environment = new StringBuilder()
            .AppendLine($"启动器版本：{version ?? "未知"}")
            .AppendLine($"版本通道：{channel ?? "未知"}");
        if (OperatingSystem.IsWindows())
        {
            string? shell = RegistryUtils.TryRead($@"HKEY_CURRENT_USER\Software\{LfRegistryStorage.Folder}", "UiShellStyle", 1)
                ?.ToString() switch
            {
                "0" => "经典界面",
                "1" => "现代工作台",
                _ => null
            };
            if (shell is not null) environment.AppendLine($"界面：{shell}");
        }

        environment
            .AppendLine($"操作系统：{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})")
            .AppendLine($".NET：{RuntimeInformation.FrameworkDescription}")
            .AppendLine($"逻辑处理器：{Environment.ProcessorCount}");
        if (OperatingSystem.IsWindows() && GetPhysicallyInstalledSystemMemory(out ulong memoryKb))
            environment.AppendLine($"物理内存：{InstanceResourceDetailsRules.FormatSize((long)memoryKb * 1024)}");
        else
            environment.AppendLine($"运行时可用内存：{InstanceResourceDetailsRules.FormatSize(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)}");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
        {
            uint dpi = GetDpiForSystem();
            if (dpi != 0) environment.AppendLine($"系统 DPI：{dpi}");
        }
        environment.AppendLine($"启动器目录：{Paths.Base}");
        if (currentLog is not null)
        {
            // Reuse the launch engine's selection message from this session's log.
            try
            {
                const string javaPrefix = "] 选择的 Java：";
                var (tail, _) = await ReadLogExportTextAsync(currentLog, 128 * 1024, cancellation).ConfigureAwait(false);
                int index = tail.LastIndexOf(javaPrefix, StringComparison.Ordinal);
                if (index >= 0)
                {
                    ReadOnlySpan<char> java = tail.AsSpan(index + javaPrefix.Length);
                    int lineEnd = java.IndexOfAny('\r', '\n');
                    if (lineEnd >= 0) java = java[..lineEnd];
                    if (!java.IsWhiteSpace()) environment.AppendLine($"本次运行所选 Java：{java.ToString()}");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogExportWarning("读取本次运行所选 Java 失败", error);
            }
        }
        return environment.ToString();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForSystem();
}
