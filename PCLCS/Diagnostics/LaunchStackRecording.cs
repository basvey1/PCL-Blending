// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

/// <summary>Per-window output. A flush marker in the same queue establishes a stable export boundary.</summary>
internal sealed class LaunchStackRecording
{
    // Bound only the backlog, not the length of the file. Never block a game pipe or the dispatcher.
    private const int BacklogLimit = 16 * 1024 * 1024;
    private readonly Channel<object> queue = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly CancellationTokenSource closing = new();
    private long backlog;
    private int dropped, exporting;
    private string? lastDump;

    internal LaunchStackRecording() => _ = Task.Run(RecordAsync);

    internal void Append(string line)
    {
        long cost = line.Length + 64L;
        if (Interlocked.Add(ref backlog, cost) > BacklogLimit || !queue.Writer.TryWrite(line))
        {
            Interlocked.Add(ref backlog, -cost);
            Interlocked.Increment(ref dropped);
        }
    }

    private async Task RecordAsync()
    {
        try
        {
            using var file = new FileStream(Path.Combine(Path.GetTempPath(), $"PCLLF-{Guid.NewGuid():N}.log"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            var handle = file.SafeFileHandle;
            using var output = new StreamWriter(file, new UTF8Encoding(false), 32768, leaveOpen: true);
            var sanitizer = new LogExportBackend.LineSanitizer();
            await foreach (object item in queue.Reader.ReadAllAsync(closing.Token))
            {
                if (item is string line)
                {
                    Interlocked.Add(ref backlog, -(line.Length + 64));
                    output.WriteLine(sanitizer.Clean(line));
                }
                else if (item is TaskCompletionSource<Snapshot> barrier)
                {
                    try
                    {
                        output.Flush();
                        barrier.TrySetResult(new Snapshot(handle, file.Position, Volatile.Read(ref dropped)));
                    }
                    catch (Exception error) { barrier.TrySetException(error); throw; }
                }
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error) { GameRunJournal.LogFailure(error, "记录游戏运行栈失败"); }
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var pending))
                if (pending is TaskCompletionSource<Snapshot> barrier)
                    barrier.TrySetException(new IOException("运行日志记录已停止。"));
        }
    }

    internal sealed record Snapshot(SafeFileHandle Handle, long Length, int Dropped)
    {
        internal async Task CopyToAsync(Stream output, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            for (long offset = 0; offset < Length;)
            {
                int size = (int)Math.Min(buffer.Length, Length - offset);
                int count = await RandomAccess.ReadAsync(Handle, buffer.AsMemory(0, size), offset, token);
                if (count == 0) throw new EndOfStreamException();
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                offset += count;
            }
        }
    }

    internal Task<LogExportResult> ExportAsync(MinecraftLaunchLog log, string path, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            if (Interlocked.Exchange(ref exporting, 1) != 0)
                return new LogExportResult(false, "正在导出本次运行栈。", null);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, closing.Token);
                var token = linked.Token;
                token.ThrowIfCancellationRequested();
                var dump = await JavaThreadSnapshot.CaptureAsync(log, token);
                if (dump.Text is not null) lastDump = dump.Text;
                string status = dump.Status;
                if (dump.Text is null && lastDump is not null) status += " 已附上本窗口先前采集的快照。";
                var barrier = new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!queue.Writer.TryWrite(barrier)) throw new IOException("运行日志记录已停止。");
                Snapshot snapshot = await barrier.Task.WaitAsync(token);
                if (snapshot.Dropped != 0) status += $" 写入积压，缺少 {snapshot.Dropped} 条输出。";
                return await LogExportBackend.ExportStackAsync(path, snapshot, log.RunId, lastDump, status, token);
            }
            catch (OperationCanceledException) { return new LogExportResult(false, "已取消导出运行栈。", null); }
            catch (Exception error)
            {
                GameRunJournal.LogFailure(error, "导出运行栈失败");
                return new LogExportResult(false, "导出运行栈失败，请检查临时目录和磁盘空间。", null);
            }
            finally { Volatile.Write(ref exporting, 0); }
        });

    internal void Close()
    {
        closing.Cancel();
        queue.Writer.TryComplete();
        lastDump = null;
    }

}
