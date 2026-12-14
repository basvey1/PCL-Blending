// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace PCLCS;

/// <summary>One bounded display queue per launch, independent from its optional archive writer.</summary>
public sealed class MinecraftLaunchLog
{
    private readonly LaunchStackRecording? recording;
    private Guid? runId;
    internal Guid? RunId {
        get { lock (pending) return runId; }
        set { lock (pending) runId = value; }
    }

    public MinecraftLaunchLog() { }
    public MinecraftLaunchLog(bool recordForExport)
    {
        if (recordForExport) recording = new LaunchStackRecording();
    }

    public Task<LogExportResult> ExportStackAsync(string destination, CancellationToken cancellation = default) =>
        recording?.ExportAsync(this, destination, cancellation)
        ?? Task.FromResult(new LogExportResult(false, "本次启动未开启日志记录。", null));

    private readonly Queue<string> pending = new();
    private int characters, skipped;
    private bool closed, launchFinished, watching;
    private string? gameDirectory;
    private Func<Process?>? gameProcess;
    private Func<IReadOnlyList<int>>? gameProcessIds;
    private Action? stopGame;

    /// <summary>
    /// The watcher hands over the running game: where to find its process (a relaunch may replace it), the ids of all
    /// of its processes when it runs as a group (a Java launcher relaying to the real JVM), and how to end it the way
    /// the launcher itself does.
    /// </summary>
    public void AttachGame(Func<Process?> process, Action stop, Func<IReadOnlyList<int>>? processIds = null)
    {
        lock (pending) {
            if (closed) return;
            gameProcess = process;
            gameProcessIds = processIds;
            stopGame = stop;
        }
    }

    /// <summary>
    /// The ids of the game's live processes: null before the game has started, empty once it has exited.
    /// </summary>
    public IReadOnlyList<int>? GameProcessIds {
        get {
            Func<Process?>? main;
            Func<IReadOnlyList<int>>? group;
            lock (pending) {
                if (closed) return null;
                main = gameProcess;
                group = gameProcessIds;
            }
            if (main is null) return null;
            try {
                if (group?.Invoke() is { Count: > 0 } ids) return ids;
            }
            catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try {
                if (main() is { } process && !process.HasExited) return [process.Id];
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return [];
        }
    }

    /// <summary>The game's current process; null before the game has started or once the log is closed.</summary>
    public Process? GameProcess {
        get {
            Func<Process?>? source;
            lock (pending) source = closed ? null : gameProcess;
            try { return source?.Invoke(); }
            catch (InvalidOperationException) { return null; }
        }
    }

    /// <summary>Whether the launch itself has ended (successfully, failed or cancelled).</summary>
    public bool IsLaunchFinished { get { lock (pending) return launchFinished; } }

    /// <summary>Ends the attached game; false when no game is attached.</summary>
    public bool StopGame()
    {
        Action? stop;
        lock (pending) stop = closed ? null : stopGame;
        if (stop is null) return false;
        stop();
        return true;
    }

    public void Write(string line)
    {
        lock (pending) {
            if (closed || line is null) return;
            recording?.Append(line);
            if (line.Length == 0) return;
            if (line.Length > 8192) line = line[..8192] + "…";
            while (pending.Count >= 1500 || characters + line.Length > 256 * 1024) {
                characters -= pending.Dequeue().Length;
                skipped++;
            }
            pending.Enqueue(line);
            characters += line.Length;
        }
    }

    // Pin the directory for this launch. The selected instance may change while its log stays open.
    internal void WatchStarted(string? directory) {
        lock (pending) {
            if (closed) return;
            gameDirectory = directory;
            watching = true;
        }
    }

    public string? ExitedGameDirectory {
        get { lock (pending) return closed || watching ? null : gameDirectory; }
    }
    internal void WatchFinished() {
        lock (pending) {
            Write("Minecraft 日志监控已结束。");
            watching = false;
        }
    }
    internal void LaunchFinished(string status) {
        lock (pending) {
            Write(status);
            launchFinished = true;
        }
    }

    public bool IsComplete { get { lock (pending) return launchFinished && !watching && pending.Count == 0; } }
    public bool HasOutput { get { lock (pending) return pending.Count > 0; } }

    public string ReadBatch()
    {
        var batch = new StringBuilder();
        lock (pending) {
            if (skipped != 0) {
                batch.AppendLine($"［输出过快，已略过 {skipped} 条较早的日志］");
                skipped = 0;
            }
            while (pending.Count > 0 && batch.Length < 32768) {
                string line = pending.Dequeue();
                characters -= line.Length;
                batch.AppendLine(line);
            }
        }
        return LogExportBackend.RedactSecrets(batch.ToString());
    }

    public void Close()
    {
        lock (pending) {
            closed = true;
            gameDirectory = null;
            pending.Clear();
            skipped = characters = 0;
            gameProcess = null;
            gameProcessIds = null;
            stopGame = null;
        }
        recording?.Close();
    }
}
