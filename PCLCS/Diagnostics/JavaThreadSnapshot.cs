// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;

namespace PCLCS;

internal static class JavaThreadSnapshot
{
    internal static async Task<(string? Text, string Status)> CaptureAsync(MinecraftLaunchLog log, CancellationToken token)
    {
        try
        {
            var game = log.GameProcess;
            if (game is null || game.HasExited || !LegacyJavaProcessGroup.IsJava(game.ProcessName))
                return (null, "当前没有可采集的游戏 JVM。");
            // Only the primary JVM identified by this launch's watcher. Never
            // enumerate unrelated Java processes or use a shell / PATH lookup.
            int pid = game.Id;
            string? tool = FindTool(game.MainModule?.FileName);
            if (tool is null) return (null, "未找到 JDK 的 jcmd 或 jstack，已保留游戏日志。");
            var start = new ProcessStartInfo(tool)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(tool)!
            };
            foreach (string name in new[] { "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH" })
                start.Environment.Remove(name);
            if (Path.GetFileNameWithoutExtension(tool).Equals("jcmd", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                start.ArgumentList.Add("Thread.print");
                start.ArgumentList.Add("-l");
            }
            else
            {
                start.ArgumentList.Add("-l");
                start.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var when = DateTimeOffset.Now;
            token.ThrowIfCancellationRequested();
            if (game.HasExited || !ReferenceEquals(game, log.GameProcess))
                return (null, "游戏进程已切换，未采集新的线程栈。");
            using var command = Process.Start(start) ?? throw new IOException("无法启动 Java 诊断工具。");
            try
            {
                var stdout = command.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = command.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                await Task.WhenAll(stdout, stderr, command.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
                string text = await stdout.ConfigureAwait(false);
                if (command.ExitCode != 0 || !(text.Contains("Full thread dump", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("java.lang.Thread.State:", StringComparison.Ordinal)))
                    return (null, "JVM 未返回线程栈，可能不支持附加诊断。");
                return (LogExportBackend.RedactSecrets($"采集时间 {when:yyyy-MM-dd HH:mm:ss zzz} · PID {pid}\n{text}"),
                    "已包含本次 JVM 线程快照。");
            }
            finally
            {
                if (!command.HasExited) command.Kill();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return (null, "JVM 采集超时，已保留游戏日志。");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            GameRunJournal.LogFailure(error, "采集 Minecraft 线程栈失败");
            return (null, "未能采集 JVM 线程栈，已保留游戏日志。");
        }
    }

    private static string? FindTool(string? gameExecutable)
    {
        var bins = new List<string>();
        foreach (string key in new[] { "JAVA_HOME", "JDK_HOME", "JAVA_HOME_21_X64", "JAVA_HOME_17_X64", "JAVA_HOME_8_X64" })
            if (Environment.GetEnvironmentVariable(key) is { Length: > 0 } home && Path.IsPathFullyQualified(home))
                bins.Add(Path.Combine(home, "bin"));
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (Path.IsPathFullyQualified(programs))
            foreach (string vendor in new[] { "Java", "Microsoft", "Eclipse Adoptium", "Amazon Corretto", "Zulu" })
            {
                string root = Path.Combine(programs, vendor);
                if (Directory.Exists(root))
                    bins.AddRange(Directory.EnumerateDirectories(root).Select(home => Path.Combine(home, "bin")));
            }
        string? preferred = Path.GetDirectoryName(gameExecutable);
        foreach (string bin in bins.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(dir => string.Equals(dir, preferred, StringComparison.OrdinalIgnoreCase)))
            foreach (string executable in new[] { "jcmd.exe", "jstack.exe" })
                if (File.Exists(Path.Combine(bin, executable))) return Path.Combine(bin, executable);
        return null;
    }
}
