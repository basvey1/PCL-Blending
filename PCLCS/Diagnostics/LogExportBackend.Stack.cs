// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Text;
using System.Text.RegularExpressions;
using static PCLCS.GameRunJournal;

namespace PCLCS;

public sealed partial class LogExportBackend
{
    internal static Task<LogExportResult> ExportStackAsync(string path, LaunchStackRecording.Snapshot snapshot,
        Guid? runId, string? dump, string status, CancellationToken token)
    {
        var files = new List<ArchiveEntry> { new("运行输出.log") { Recording = snapshot } };
        if (dump is not null) files.Add(new("JVM线程栈.txt", Text: dump));
        // A second game can take over latest.log while the first log window remains open.
        if (runId.HasValue && Read(reconcile: false) is { } run && run.Id == runId)
        {
            var (report, errors) = FindCrashFiles(run);
            foreach (string leaf in new[] { "latest.log", "debug.log" })
            {
                var file = GetRunFile(run, Path.Combine(run.GameFolder, "logs", leaf), GameLogKind, sinceStart: true);
                if (file is not null) files.Add(new("logs/" + leaf, Source: file.FullPath) { FullRun = run.Id });
            }
            if (report is not null) files.Add(new("crash-reports/" + report.Name, Source: report.FullPath) { FullRun = run.Id });
            for (int i = 0; i < errors.Length; i++)
                files.Add(new($"jvm/{i + 1}-{errors[i].Name}", Source: errors[i].FullPath) { FullRun = run.Id });
        }
        files.Add(new("说明.txt", Text: $"导出时间 {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n{status}\n" +
            "运行输出来自本次日志窗口，包含筛选前的启动器与游戏输出。线程栈仅代表采集时刻。\n" +
            "已隐藏常见凭据和用户路径，分享前请检查聊天、服务器地址及其他隐私信息。"));
        return WriteArchiveAsync(path, files, "运行栈已导出。" + status, token);
    }

    // Redact before writing even the temporary recording. A folded Authorization
    // value can continue on one or more indented lines in a later read.
    [GeneratedRegex("""(?<![\w-])""" + LogCredentialName + """["']?[ \t]*[:=：][ \t]*$""",
        LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex SplitCredential();

    internal sealed class LineSanitizer
    {
        private bool header, pendingValue;
        internal string Clean(string line)
        {
            if (line.AsSpan().IndexOfAny('\r', '\n') >= 0)
                return string.Join(Environment.NewLine, line.ReplaceLineEndings("\n").Split('\n').Select(Clean));
            if (pendingValue && !string.IsNullOrWhiteSpace(line))
            {
                pendingValue = false;
                return HiddenCredential;
            }
            if (header && line.Length > 0 && line[0] is ' ' or '\t') return HiddenCredential;
            header = line.Contains("authorization", StringComparison.OrdinalIgnoreCase) && LogCredentialHeader().IsMatch(line);
            if (line.AsSpan().TrimEnd() is [.., ':' or '=' or '：']) pendingValue = SplitCredential().IsMatch(line);
            return RedactSecrets(line);
        }
    }

    // Stop at the length observed on open, even if Minecraft is still logging.
    private sealed class SnapshotReader(string path) : FileStream(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan)
    {
        internal long End { get; set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..(int)Math.Clamp(End - Position, 0, buffer.Length)], token);
    }

    private static async Task CopyRunFileAsync(string path, Stream destination, Guid id, CancellationToken token)
    {
        using var output = new StreamWriter(destination, new UTF8Encoding(false), 32768, leaveOpen: true);
        SnapshotReader input;
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            input = new SnapshotReader(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output.WriteLine("［文件已移动或无法读取，请参阅运行输出.log。］");
            return;
        }
        using (input)
        {
            if (Read(reconcile: false)?.Id != id)
            {
                output.WriteLine("［已切换游戏，未读取其他运行的文件。］");
                return;
            }
            input.End = input.Length;
            using var reader = new StreamReader(input, Encoding.UTF8, true, 32768);
            var sanitizer = new LineSanitizer();
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                token.ThrowIfCancellationRequested();
                await output.WriteLineAsync(sanitizer.Clean(line).AsMemory(), token).ConfigureAwait(false);
            }
        }
    }
}
