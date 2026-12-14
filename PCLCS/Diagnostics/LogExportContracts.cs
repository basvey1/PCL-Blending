// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PCLCS;

// The contract between the log pages of both shells (更多 → 日志 in the workbench and the classic interface; the
// front ends) and the log back end (LogExportBackend*.cs, shared by both shells). The front ends only talk to
// ILogExportBackend through LogExportServices.Backend.

/// <summary>How the last game run ended.</summary>
public enum GameRunOutcome
{
    /// <summary>No game run has been recorded yet.</summary>
    None = 0,
    /// <summary>The game is still running.</summary>
    Running = 1,
    /// <summary>The game was closed normally (exit code 0, no crash report).</summary>
    Normal = 2,
    /// <summary>The game crashed (a crash report, a JVM fatal error log, or the launcher's crash detection).</summary>
    Crashed = 3,
    /// <summary>
    /// The game ended unexpectedly without a crash report: killed, a non-zero exit without a report, or the launcher
    /// itself was closed or crashed while the game ran so the end was never seen.
    /// </summary>
    Abnormal = 4
}

/// <summary>One log file that would go into an export.</summary>
/// <param name="Kind">What it is, in Chinese: "启动器日志", "游戏日志", "崩溃报告", "JVM 错误日志", "启动脚本", "游戏输出" …</param>
public sealed record LogFileInfo(string Name, string FullPath, long Size, DateTime Modified, string Kind);

/// <summary>The launcher's own logs.</summary>
/// <param name="Summary">One line, e.g. "本次运行日志与 4 份历史日志，共 1.2 MB".</param>
public sealed record LauncherLogInfo(IReadOnlyList<LogFileInfo> Files, string Summary);

/// <summary>The last game run the launcher started.</summary>
/// <param name="InstanceName">The instance's name ("" when Outcome is None).</param>
/// <param name="GameVersion">e.g. "1.21.11 · Fabric 0.16.9", may be "".</param>
/// <param name="Summary">One Chinese sentence about the outcome, e.g. "游戏在运行 42 分钟后崩溃，已找到崩溃报告。"</param>
public sealed record GameRunInfo(GameRunOutcome Outcome, string InstanceName, string GameVersion,
    DateTime? StartedAt, DateTime? EndedAt, int? ExitCode, string Summary, IReadOnlyList<LogFileInfo> Files);

/// <summary>The outcome of an export. <paramref name="Message"/> is shown as is (Chinese, one sentence).</summary>
public sealed record LogExportResult(bool Success, string Message, string? FilePath);

/// <summary>Everything the log pages need.</summary>
public interface ILogExportBackend
{
    /// <summary>The launcher's log files (newest first). Never throws (empty list on failure).</summary>
    LauncherLogInfo ReadLauncherLogs();
    /// <summary>The last game run and its log files. Never throws (Outcome None when nothing is recorded).</summary>
    GameRunInfo ReadLastGameRun();
    /// <summary>A file name for the export zip, e.g. "PCLLF-启动器日志-20261203-153000.zip".</summary>
    string SuggestFileName(bool game);
    /// <summary>Writes the launcher's logs and an environment summary into a zip; secrets are redacted.</summary>
    Task<LogExportResult> ExportLauncherLogsAsync(string zipPath, CancellationToken cancellation);
    /// <summary>Writes the last game run's logs (and its launch details) into a zip; secrets are redacted.</summary>
    Task<LogExportResult> ExportLastGameLogsAsync(string zipPath, CancellationToken cancellation);
    /// <summary>Opens the folder holding the launcher's logs, or the last game's logs, in the file manager.</summary>
    void OpenLogFolder(bool game);
}

/// <summary>Where the front ends find the back end (replaceable in tests).</summary>
public static class LogExportServices
{
    private static ILogExportBackend? _backend;
    public static ILogExportBackend Backend
    {
        get => _backend ??= new LogExportBackend();
        set => _backend = value;
    }
}
