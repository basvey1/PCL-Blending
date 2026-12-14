// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using static PCLCS.GameRunJournal;

namespace PCLCS;

public sealed partial class LogExportBackend
{
    private static readonly GameRunInfo NoGameRun = new(GameRunOutcome.None, "", "", null, null, null,
        "还没有通过启动器运行过游戏。", []);

    public GameRunInfo ReadLastGameRun()
    {
        try { return GameRunJournal.Read() is { } run ? DescribeRun(run) : NoGameRun; }
        catch (Exception error)
        {
            GameRunJournal.LogFailure(error, "读取最近一次游戏运行失败");
            return NoGameRun;
        }
    }

    public Task<LogExportResult> ExportLastGameLogsAsync(string zipPath, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (GameRunJournal.Read() is not { } run) return new LogExportResult(false, "还没有可导出的游戏日志。", null);
                var info = DescribeRun(run);
                var entries = new List<ArchiveEntry> { new("运行概况.txt", Text: RunOverview(run, info, cancellation)) };
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { entries[0].EntryName };
                foreach (var file in info.Files)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = file.Kind switch
                    {
                        GameLogKind => "logs/" + file.Name,
                        CrashReportKind => "crash-reports/" + file.Name,
                        _ => file.Name
                    };
                    string uniqueName = name;
                    for (int duplicate = 2; !names.Add(uniqueName); duplicate++)
                        uniqueName = $"{name[..^Path.GetExtension(name).Length]}-{duplicate}{Path.GetExtension(name)}";
                    entries.Add(new(uniqueName, Source: file.FullPath));
                }
                return await WriteArchiveAsync(zipPath, entries, "游戏日志已导出。", cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return new LogExportResult(false, "已取消导出游戏日志。", null);
            }
            catch (Exception error)
            {
                GameRunJournal.LogFailure(error, "导出游戏日志失败");
                return new LogExportResult(false, "无法导出游戏日志。", null);
            }
        });

    internal string? GameLogFolder()
    {
        try
        {
            if (GameRunJournal.Read(reconcile: false) is not { } run) return null;
            string logs = Path.Combine(run.GameFolder, "logs");
            return Directory.Exists(logs) ? logs : run.GameFolder;
        }
        catch (Exception error)
        {
            GameRunJournal.LogFailure(error, "查找游戏日志文件夹失败");
            return null;
        }
    }

    private static GameRunInfo DescribeRun(Run run)
    {
        string logs = Path.Combine(run.GameFolder, "logs");
        var (report, jvmErrors) = FindCrashFiles(run);
        var files = new[]
        {
            GetRunFile(run, Path.Combine(logs, "latest.log"), GameLogKind),
            GetRunFile(run, Path.Combine(logs, "debug.log"), GameLogKind, sinceStart: true),
            report
        }.OfType<LogFileInfo>().Concat(jvmErrors).Concat(new[]
        {
            GetRunFile(run, run.LaunchScriptPath, ScriptKind),
            GetRunFile(run, OutputPath(run), OutputKind, displayName: "游戏输出.log")
        }.OfType<LogFileInfo>()).ToArray();

        return new(run.Outcome, run.InstanceName, run.GameVersion, run.StartedAt.ToLocalTime(),
            run.EndedAt?.ToLocalTime(), run.ExitCode, RunSummary(run, report is not null, jvmErrors.Length != 0), files);
    }

    private static string RunSummary(Run run, bool hasCrashReport, bool hasJvmError)
    {
        DateTime? through = run.Outcome == GameRunOutcome.Running ? DateTime.UtcNow : run.EndedAt;
        string? duration = through is DateTime measured && measured >= run.StartedAt
            ? FormatRunDuration(measured - run.StartedAt) : null;
        string after = duration is null ? "" : $"在运行 {(run.Recovered ? "约 " : "")}{duration}后";
        string evidence = (hasCrashReport, hasJvmError) switch
        {
            (true, true) => "已找到崩溃报告和 JVM 错误日志",
            (true, false) => "已找到崩溃报告",
            (false, true) => "已找到 JVM 错误日志",
            _ => "没有找到崩溃报告"
        };
        return run.Outcome switch
        {
            GameRunOutcome.Running => duration is null ? "游戏正在运行。" : $"游戏已运行 {duration}，目前仍在运行。",
            GameRunOutcome.Normal => $"游戏{after}正常关闭。",
            GameRunOutcome.Crashed => $"游戏{after}崩溃，{evidence}。",
            GameRunOutcome.Abnormal when run.ManuallyStopped => $"游戏{after}被手动结束。",
            GameRunOutcome.Abnormal when run.Recovered => duration is null
                ? "启动器未能记录游戏如何结束。"
                : $"启动器未能记录游戏如何结束，最后一次日志更新距启动约 {duration}。",
            _ => $"游戏{after}{(run.ExitCode is int code ? $"以退出码 {code} " : "")}意外结束，{evidence}。"
        };
    }

    private static string FormatRunDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1) return $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分钟";
        if (duration.TotalMinutes >= 1) return $"{(int)duration.TotalMinutes} 分钟";
        return duration.TotalSeconds >= 1 ? $"{(int)duration.TotalSeconds} 秒" : "不到 1 秒";
    }

    private static string RunOverview(Run run, GameRunInfo info, CancellationToken cancellation)
    {
        static string TimeText(DateTime? time) => time?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "未知";
        string outcome = run.Outcome switch
        {
            GameRunOutcome.Running => "运行中",
            GameRunOutcome.Normal => "正常关闭",
            GameRunOutcome.Crashed => "崩溃",
            _ => "非正常关闭"
        };
        var lines = new List<string>
        {
            $"实例  {run.InstanceName}",
            $"实例文件夹  {run.InstanceFolder}",
            $"游戏文件夹  {run.GameFolder}",
            $"游戏版本  {run.GameVersion}",
            $"Java 路径  {run.JavaPath}",
            $"开始时间  {TimeText(info.StartedAt)}",
            $"结束时间{(run.Recovered && info.EndedAt is not null ? "（估计）" : "")}  {TimeText(info.EndedAt)}",
            $"退出码  {run.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "未知"}",
            $"运行结果  {outcome}",
            info.Summary
        };
        if (run.Outcome == GameRunOutcome.Crashed && ReadCrashCause(info.Files, cancellation) is { } cause)
            lines.Add($"崩溃线索  {cause}");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string? ReadCrashCause(IReadOnlyList<LogFileInfo> files, CancellationToken cancellation)
    {
        // Read only the diagnostic headers. The legacy analyzer's detailed result is presented by its crash dialog.
        foreach (var file in files.Where(file => file.Kind is CrashReportKind or JvmErrorKind))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var header = new char[8192];
                int count = reader.ReadBlock(header, 0, header.Length);
                using var lines = new StringReader(new string(header, 0, count));
                while (lines.ReadLine() is { } line)
                {
                    const string description = "Description:";
                    if (line.StartsWith(description, StringComparison.Ordinal)) return line[description.Length..].Trim();
                    if (line.StartsWith("#  EXCEPTION_", StringComparison.Ordinal) || line.StartsWith("#  SIG", StringComparison.Ordinal) ||
                        line.StartsWith("# Native memory allocation", StringComparison.Ordinal)) return line.TrimStart('#', ' ');
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GameRunJournal.LogFailure(error, "读取崩溃原因失败");
            }
        }
        return null;
    }
}
