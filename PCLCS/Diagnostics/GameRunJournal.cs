// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeloongCore;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace PCLCS;

/// <summary>Persists the latest game run for both launcher shells.</summary>
public static class GameRunJournal
{
    internal sealed record Run(Guid Id, string InstanceName, string InstanceFolder, string GameFolder,
        string GameVersion, string JavaPath, int ProcessId, DateTime ProcessStartUtc, DateTime StartedAt)
    {
        public GameRunOutcome Outcome { get; init; } = GameRunOutcome.Running;
        public DateTime? EndedAt { get; init; }
        public int? ExitCode { get; init; }
        public string? LaunchScriptPath { get; init; }
        public DateTime? LaunchScriptModifiedUtc { get; init; }
        public string? CrashReportPath { get; init; }
        public string? JvmErrorPath { get; init; }
        public bool ManuallyStopped { get; init; }
        public bool Recovered { get; init; }
        public DateTime? FilesThroughUtc { get; init; }
    }

    internal const string GameLogKind = "游戏日志", CrashReportKind = "崩溃报告", JvmErrorKind = "JVM 错误日志",
        ScriptKind = "启动脚本", OutputKind = "游戏输出";

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<GameRunOutcome>() }
    };
    private static Run? latest;
    private static WeakReference<Process>? entryProcess;
    private static bool watching;
    private static long lastOutputAttempt;

    private static string DataFolder => LauncherRuntimePaths.DataFolder(Paths.Base);
    private static string JournalPath => Path.Combine(DataFolder, "LastGameRun.json");
    internal static string OutputPath(Run run) => Path.Combine(DataFolder, $"LastGameOutput-{run.Id:N}.log");

    public static Guid? RecordStarted<TInstance, TState, TCard>(Process process,
        LegacyMcInstance<TInstance, TState, TCard> instance, string? javaPath = null, string? gameFolder = null,
        string? launchScriptPath = null)
        where TInstance : LegacyMcInstance<TInstance, TState, TCard>
        where TState : struct, Enum where TCard : struct, Enum
    {
        try
        {
            DateTime startedAt = process.StartTime.ToUniversalTime();
            string version = instance.VersionDisplayName().Replace(", ", " · ", StringComparison.Ordinal);
            const string releasePrefix = "正式版 ";
            if (version.StartsWith(releasePrefix, StringComparison.Ordinal)) version = version[releasePrefix.Length..];
            var run = new Run(Guid.NewGuid(), instance.Name, instance.PathVersion, gameFolder ?? instance.PathIndie,
                version, javaPath ?? ReadJavaPath(process), process.Id, startedAt, startedAt)
            {
                LaunchScriptPath = launchScriptPath,
                LaunchScriptModifiedUtc = launchScriptPath is null ? null : File.GetLastWriteTimeUtc(launchScriptPath)
            };

            lock (Gate)
            {
                if (entryProcess?.TryGetTarget(out var previousProcess) == true && ReferenceEquals(previousProcess, process))
                    return latest!.Id;
                if (latest is not null && latest.StartedAt > startedAt) return null;
                var previous = ReadFromDisk();
                latest = run;
                entryProcess = new(process);
                watching = false;
                lastOutputAttempt = 0;
                if (Save(run) && previous is not null) FileUtils.Delete(OutputPath(previous));
                return run.Id;
            }
        }
        catch (Exception error)
        {
            LogFailure(error, "记录游戏启动失败");
            return null;
        }
    }

    internal static Guid? AttachWatcher(Process process)
    {
        lock (Gate)
        {
            if (entryProcess?.TryGetTarget(out var entry) != true || !ReferenceEquals(entry, process)) return null;
            watching = true;
            return latest?.Id;
        }
    }

    internal static void DetachWatcher(Guid? id)
    {
        lock (Gate)
        {
            if (id.HasValue && latest?.Id == id) watching = false;
        }
    }

    internal static void FollowProcess(Guid? id, Process process) => Update(id, run => run with
    {
        ProcessId = process.Id,
        ProcessStartUtc = process.StartTime.ToUniversalTime(),
        JavaPath = ReadJavaPath(process) is { Length: > 0 } javaPath ? javaPath : run.JavaPath
    });

    internal static void MarkCrash(Guid? id) => Update(id, run => run.ManuallyStopped
        ? run : run with { Outcome = GameRunOutcome.Crashed });

    internal static void MarkManualStop(Guid? id, Process process) => Update(id, run =>
        run.Outcome == GameRunOutcome.Running && !process.HasExited ? run with { ManuallyStopped = true } : run);

    internal static void RecordEnded(Guid? id, Process process, IEnumerable<string> output)
    {
        RecordOutput(id, output, force: true);
        Update(id, run => Conclude(run, process.ExitTime.ToUniversalTime(), process.ExitCode, recovered: false));
    }

    private static void Update(Guid? id, Func<Run, Run> change)
    {
        if (!id.HasValue) return;
        try
        {
            lock (Gate)
            {
                if (latest is not { } run || run.Id != id || (run.EndedAt.HasValue && !run.Recovered)) return;
                var updated = change(run);
                if (updated == run) return;
                latest = updated;
                Save(updated);
            }
        }
        catch (Exception error) { LogFailure(error, "更新游戏运行记录失败"); }
    }

    internal static bool RecordOutput(Guid? id, IEnumerable<string> output, bool force = false)
    {
        if (!id.HasValue) return true;
        try
        {
            lock (Gate)
            {
                if (latest is not { } run || run.Id != id) return true;
                if (!force && lastOutputAttempt != 0 && Stopwatch.GetElapsedTime(lastOutputAttempt) < TimeSpan.FromSeconds(2))
                    return false;
                lastOutputAttempt = Stopwatch.GetTimestamp();
                string text = string.Join(Environment.NewLine, output);
                if (text.Length > 0) FileUtils.WriteAtomic(OutputPath(run), text);
                return true;
            }
        }
        catch (Exception error)
        {
            LogFailure(error, "保存游戏输出失败");
            return false;
        }
    }

    internal static Run? Read(bool reconcile = true)
    {
        lock (Gate)
        {
            var run = latest ?? ReadFromDisk();
            if (run is null || !reconcile || watching || run.Recovered || run.EndedAt.HasValue ||
                run.Outcome is not (GameRunOutcome.Running or GameRunOutcome.Crashed) || IsProcessAlive(run)) return run;

            var completed = Conclude(run, endedAt: null, exitCode: null, recovered: true);
            if (Save(completed) || latest is not null) latest = completed;
            return completed;
        }
    }

    private static Run Conclude(Run run, DateTime? endedAt, int? exitCode, bool recovered)
    {
        run = run with { FilesThroughUtc = DateTime.UtcNow };
        var (crashReport, jvmErrors) = FindCrashFiles(run);
        var jvmError = jvmErrors.FirstOrDefault();
        var outcome = GameRunOutcome.Abnormal;
        if (!run.ManuallyStopped)
        {
            if (run.Outcome == GameRunOutcome.Crashed || crashReport is not null || jvmError is not null)
                outcome = GameRunOutcome.Crashed;
            else if (exitCode == 0) outcome = GameRunOutcome.Normal;
        }

        if (recovered)
        {
            var latestLog = GetRunFile(run, Path.Combine(run.GameFolder, "logs", "latest.log"), GameLogKind, sinceStart: true);
            // The latest artifact is an estimate of when activity stopped.
            endedAt = new[] { crashReport, jvmError, latestLog }.Max(file => file?.Modified.ToUniversalTime());
        }

        return run with
        {
            EndedAt = endedAt,
            ExitCode = exitCode,
            Outcome = outcome,
            Recovered = recovered,
            CrashReportPath = crashReport?.FullPath,
            JvmErrorPath = jvmError?.FullPath
        };
    }

    internal static (LogFileInfo? CrashReport, LogFileInfo[] JvmErrors) FindCrashFiles(Run run)
    {
        var crashReport = FindFiles(run, Path.Combine(run.GameFolder, "crash-reports"), "*.txt", CrashReportKind)
            .OrderByDescending(file => file.Modified).FirstOrDefault();
        var jvmErrors = new[] { run.GameFolder, run.InstanceFolder }.Select(Path.TrimEndingDirectorySeparator)
            .Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(folder => FindFiles(run, folder, "hs_err_pid*.log", JvmErrorKind));
        // HotSpot falls back to the system temp folder when it cannot write in the working directory.
        var tempError = GetRunFile(run, Path.Combine(Path.GetTempPath(), $"hs_err_pid{run.ProcessId}.log"), JvmErrorKind, sinceStart: true);
        if (tempError is not null) jvmErrors = jvmErrors.Append(tempError);
        return (crashReport, jvmErrors.DistinctBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(file => file.Modified).ToArray());
    }

    private static IEnumerable<LogFileInfo> FindFiles(Run run, string folder, string pattern, string kind)
    {
        try
        {
            if (!DirectoryUtils.Exists(folder)) return [];
            return DirectoryUtils.EnumerateFiles(folder, searchPattern: pattern)
                .Select(path => GetRunFile(run, path, kind, sinceStart: true)).OfType<LogFileInfo>().ToArray();
        }
        catch (Exception error)
        {
            LogFailure(error, "查找游戏崩溃文件失败");
            return [];
        }
    }

    internal static LogFileInfo? GetRunFile(Run run, string? path, string kind, bool sinceStart = false,
        string? displayName = null)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var info = FileUtils.GetInfo(path);
            if (!info.Exists) return null;
            DateTime modified = info.LastWriteTimeUtc;
            DateTime earliest = sinceStart ? run.StartedAt : run.StartedAt.AddMinutes(-1);
            if (modified < earliest || (run.FilesThroughUtc is DateTime until && modified > until) ||
                (kind == ScriptKind && modified != run.LaunchScriptModifiedUtc)) return null;
            return new(displayName ?? info.Name, path, info.Length, modified.ToLocalTime(), kind);
        }
        catch (Exception error)
        {
            LogFailure(error, "读取游戏日志文件信息失败");
            return null;
        }
    }

    private static bool IsProcessAlive(Run run)
    {
        try
        {
            using var process = Process.GetProcessById(run.ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime() == run.ProcessStartUtc;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception error)
        {
            LogFailure(error, "无法确认游戏进程状态");
            return true;
        }
    }

    private static string ReadJavaPath(Process process)
    {
        try
        {
            string path = process.StartInfo.FileName;
            return string.IsNullOrEmpty(path) ? process.MainModule?.FileName ?? "" : path;
        }
        catch (Exception error)
        {
            LogFailure(error, "读取游戏 Java 路径失败");
            return "";
        }
    }

    private static Run? ReadFromDisk()
    {
        try
        {
            using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var run = JsonSerializer.Deserialize<Run>(stream, JsonOptions);
            if (run is null || run.Id == Guid.Empty || run.ProcessId <= 0 || run.ProcessStartUtc == default ||
                run.StartedAt <= DateTime.MinValue.AddMinutes(1) || string.IsNullOrWhiteSpace(run.InstanceFolder) ||
                string.IsNullOrWhiteSpace(run.GameFolder) || !Enum.IsDefined(run.Outcome) || run.Outcome == GameRunOutcome.None)
                throw new InvalidDataException("游戏运行记录无效。");
            return run;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error)
        {
            LogFailure(error, "读取游戏运行记录失败");
            return null;
        }
    }

    private static bool Save(Run run)
    {
        try
        {
            FileUtils.WriteAtomic(JournalPath, JsonSerializer.SerializeToUtf8Bytes(run, JsonOptions));
            return true;
        }
        catch (Exception error)
        {
            LogFailure(error, "保存游戏运行记录失败");
            return false;
        }
    }

    internal static void LogFailure(Exception error, string message)
    {
        try { Logger.Warn(error, message, LogBehavior.None); }
        catch (Exception) { Debug.WriteLine($"{message} {error}"); }
    }
}
