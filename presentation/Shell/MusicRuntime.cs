using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using MeloongCore.Extensions;
using NAudio;
using NAudio.Wave;
using PCLCS;
using PCLLF.Presentation.Controls;

namespace PCLLF.Presentation.Shell;

public enum MusicPlaybackState { Stop, Play, Pause }

/// <summary>LF's public fields remain the single authoritative state, read at their original call sites.</summary>
public sealed class MusicHost {
    public Func<List<string>?> All = null!, Waiting = null!;
    public Action<List<string>?> SetAll = null!, SetWaiting = null!;
    public Func<object?> Playback = null!;
    public Action<object?> SetPlayback = null!;
    public Func<string> BasePath = null!;
    public Func<string, bool> BooleanSetting = null!;
    public Func<string, int> IntegerSetting = null!;
    public Func<int, int, int> RandomInteger = null!;
    public Action<Action> Ui = null!, Thread = null!;
    public Action<Action, string, ThreadPriority> StartThread = null!;
    public Action RefreshSettings = null!;
    public Action<string, int, bool> Hint = null!;
}

// LF ModMusic.vb a3d54c9a898f79609b8715c0c4e4e06937ab974b (LF LICENCE).
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModMusic.cs was compared;
// LF's MediaFoundation fallback, volume timing, long device-failure wait and queue rules remain LF.
public sealed class MusicRuntime {
    private readonly MusicHost host;
    private string current = "";
    public MusicRuntime(MusicHost host) { this.host = host; }
    /// <summary>Name of the track in use (no extension), empty before anything has played.</summary>
    public string CurrentName => string.IsNullOrEmpty(current) ? "" : PathUtils.GetFileNameWithoutExtension(current);
    /// <summary>Playback position of the track in use, 0–1.</summary>
    public double Progress { get; private set; }
    /// <summary>Number of tracks found in PCL\Musics.</summary>
    public int Count => host.All()?.Count ?? 0;
    /// <summary>All tracks (full paths) in their folder order; empty before the list has been read.</summary>
    public IReadOnlyList<string> Tracks { get { lock (startGate) return host.All()?.ToArray() ?? Array.Empty<string>(); } }
    /// <summary>Full path of the track in use (empty before anything has played).</summary>
    public string CurrentPath => current;

    // The reader of the track in use, kept as object so no member touched before playback starts imports NAudio.
    private object? activeReader;
    // The first automatic start can be held (the glass shell holds it until its startup splash has finished).
    private readonly object startGate = new();
    private volatile bool shellAudioActive = true;
    private PlaybackRequest? playbackRequest;
    private Task deviceReleased = Task.CompletedTask;
    private bool startHeld, startPending;

    private sealed class PlaybackRequest(string path, TimeSpan position, TimeSpan duration,
        MusicPlaybackState state, Task previousDevice, Task sourceDevice) {
        internal readonly string Path = path;
        internal readonly TimeSpan Position = position;
        internal readonly TimeSpan Duration = duration;
        internal readonly Task PreviousDevice = previousDevice, SourceDevice = sourceDevice;
        internal readonly TaskCompletionSource<bool> Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MusicPlaybackState State = state;
        internal bool Started;
    }

    public ShellMusicSnapshot CaptureShellAudio() {
        lock (startGate) {
            return new ShellMusicSnapshot(current, Position, Duration, (ShellMusicState)State,
                host.All()?.ToArray() ?? Array.Empty<string>(), host.Waiting()?.ToArray() ?? Array.Empty<string>(),
                history.ToArray(), deviceReleased);
        }
    }

    public void RestoreShellAudio(ShellMusicSnapshot snapshot) {
        lock (startGate) {
            if (!shellAudioActive) return;
            RetirePlayback();
            current = snapshot.Path;
            Progress = 0;
            host.SetAll(snapshot.Tracks.ToList());
            host.SetWaiting(snapshot.Queue.ToList());
            history.Clear();
            history.AddRange(snapshot.History);
            if (snapshot.State != ShellMusicState.Stop && File.Exists(snapshot.Path)) {
                StartPlay(snapshot.Path, remember: false, restore: snapshot);
            }
        }
        RefreshUi();
    }

    public void SetShellAudioActive(bool active) {
        lock (startGate) {
            if (shellAudioActive == active) return;
            shellAudioActive = active;
            if (!active) {
                startHeld = false;
                RetirePlayback();
            }
        }
    }

    private void RetirePlayback() {
        playbackRequest = null;
        startPending = false;
        var playback = host.Playback();
        host.SetPlayback(null);
        activeReader = null;
        if (playback is not null) {
            try { StopPlayback(playback); }
            catch (Exception error) { Logger.Warn(error, "停止背景音乐失败"); }
        }
    }
    /// <summary>Holds the first automatic start (the track loads paused) until <see cref="ReleaseStart"/>.</summary>
    public void HoldStart() { lock (startGate) startHeld = true; }
    /// <summary>Releases a held first start: a track that was held back starts playing now.</summary>
    public void ReleaseStart() {
        lock (startGate) {
            if (!startHeld) return;
            startHeld = false;
            if (!startPending) return;
            startPending = false;
            if (playbackRequest is { } request) {
                request.State = MusicPlaybackState.Play;
                if (host.Playback() is { } playback) {
                    PlayPlayback(playback);
                    request.Started = true;
                }
            }
        }
        RefreshUi();
    }
    /// <summary>The most recent samples sent to the audio device (mono), for visualisation.</summary>
    public MusicSampleTap Samples { get; } = new();
    private readonly List<string> history = new();

    /// <summary>Elapsed and total time of the track in use (zero while nothing is loaded).</summary>
    public TimeSpan Position { get { lock (startGate) return activeReader is { } reader
        ? ReaderPosition(reader) : playbackRequest?.Position ?? TimeSpan.Zero; } }
    public TimeSpan Duration { get { lock (startGate) return activeReader is { } reader
        ? ReaderDuration(reader) : playbackRequest?.Duration ?? TimeSpan.Zero; } }
    [MethodImpl(MethodImplOptions.NoInlining)] private static TimeSpan ReaderPosition(object reader) => ((WaveStream)reader).CurrentTime;
    [MethodImpl(MethodImplOptions.NoInlining)] private static TimeSpan ReaderDuration(object reader) => ((WaveStream)reader).TotalTime;
    [MethodImpl(MethodImplOptions.NoInlining)] private static void ReaderSeek(object reader, double fraction) {
        var stream = (WaveStream)reader;
        stream.CurrentTime = TimeSpan.FromMilliseconds(stream.TotalTime.TotalMilliseconds * Math.Clamp(fraction, 0, 1));
    }

    /// <summary>Moves the track in use to <paramref name="fraction"/> of its length.</summary>
    public void Seek(double fraction) {
        lock (startGate) {
            if (activeReader is not { } reader) return;
            try { ReaderSeek(reader, fraction); Progress = Math.Clamp(fraction, 0, 1); }
            catch (Exception ex) { Logger.Warn(ex, "调整音乐播放进度失败"); }
        }
    }

    /// <summary>Like a player's "previous": back to the start after the first seconds, otherwise the track before.</summary>
    public void ControlPrevious() {
        lock (startGate) {
            while (Position.TotalSeconds <= 3 && history.Count > 0) {
                string previous = history[^1];
                history.RemoveAt(history.Count - 1);
                if (!File.Exists(previous)) continue;
                if (!string.IsNullOrEmpty(current)) Waiting.Insert(0, current);
                StartPlay(previous, remember: false);
                Hint("正在播放：" + PathUtils.GetLastPart(previous), 1);
                RefreshUi();
                return;
            }
            Seek(0);
            if (State == MusicPlaybackState.Pause) Resume();
        }
    }

    /// <summary>Plays <paramref name="path"/> from the list right away.</summary>
    public void PlayTrack(string path) {
        lock (startGate) {
            if (string.IsNullOrEmpty(path) || host.All() is null || !All.Contains(path)) return;
            Waiting.Remove(path);
            StartPlay(path);
        }
        RefreshUi();
    }

    /// <summary>Re-deals the queue after the shuffle setting changed (the track in use keeps playing).</summary>
    public void Reshuffle() {
        lock (startGate) {
            if (host.All() is null) return;
            if (host.BooleanSetting("UiMusicRandom")) {
                ListInit(false, current);
                Waiting.Remove(current);
            } else {
                // Resume folder order after this track, including manual skips in repeat-one mode.
                host.SetWaiting(All.Skip(All.IndexOf(current) + 1).ToList());
            }
        }
    }
    private List<string> All => host.All()!;
    private List<string> Waiting => host.Waiting()!;
    private void Hint(string text, int type, bool log = true) => host.Hint(text, type, log);

    private void ListInit(bool forceReload, string? preventFirst = null) {
        if (forceReload) host.SetAll(null);
        try {
            if (host.All() is null) {
                host.SetAll(new List<string>());
                DirectoryUtils.Create(host.BasePath() + "PCL\\Musics\\");
                foreach (string file in DirectoryUtils.EnumerateFiles(host.BasePath() + "PCL\\Musics\\", true)) {
                    if (new[] { "ini", "jpg", "txt", "cfg", "lrc", "db", "png" }.Contains(PathUtils.GetExtension(file))) continue;
                    All.Add(file);
                }
            }
            host.SetWaiting(host.BooleanSetting("UiMusicRandom")
                ? LegacyBaseOperations.Shuffle(new List<string>(All), host.RandomInteger).ToList()
                : new List<string>(All));
            // VB binary string equality treats Nothing as ""; preventFirst itself must still be non-null.
            if (preventFirst is not null && (Waiting.FirstOrDefault() ?? "") == preventFirst) {
                Waiting.RemoveAt(0); Waiting.Add(preventFirst);
            }
        } catch (Exception ex) { Logger.Error(ex, "初始化音乐列表失败"); }
    }
    private string? Dequeue() {
        string? result;
        if (host.All() is null || !All.Any() || !Waiting.Any()) ListInit(false);
        if (Waiting.Any()) { result = Waiting[0]; Waiting.RemoveAt(0); }
        else result = null;
        if (!Waiting.Any()) ListInit(false, result);
        return result;
    }
    private void RefreshUi() => host.Ui(() => {
        if (!shellAudioActive) return;
        try {
            host.RefreshSettings();
        } catch (Exception ex) { Logger.Error(ex, "刷新背景音乐 UI 失败"); }
    });

    public void ControlPause() {
        switch (State) {
            case MusicPlaybackState.Pause: Resume(); break;
            case MusicPlaybackState.Play: Pause(); break;
            default: Hint("音乐播放尚未开始！", 2); break;
        }
    }
    public void ControlNext() {
        lock (startGate) {
            if (host.All().IsSingle()) {
                StartPlay(current);
                Hint("重新播放：" + PathUtils.GetLastPart(current), 1);
            } else {
                string? address = Dequeue();
                if (address is null) Hint("没有可以播放的音乐！", 2);
                else { StartPlay(address); Hint("正在播放：" + PathUtils.GetLastPart(address), 1); }
            }
        }
        RefreshUi();
    }

    // A paused handoff can keep an initialized reader without briefly playing a sample.
    public MusicPlaybackState State {
        get { lock (startGate) return playbackRequest is { } request && !request.Released.Task.IsCompleted
            ? request.State : MusicPlaybackState.Stop; }
    }

    public void RefreshPlay(bool showHint, bool isFirstLoad = false) {
        try {
            lock (startGate) {
                if (!shellAudioActive) return;
                ListInit(true);
                if (!All.Any()) {
                    if (playbackRequest is null) { if (showHint) Hint("未检测到可用的背景音乐！", 2); }
                    else { RetirePlayback(); if (showHint) Hint("背景音乐已清除！", 1); }
                } else {
                    string? address = Dequeue();
                    if (address is null) { if (showHint) Hint("没有可以播放的音乐！", 2); }
                    else {
                        StartPlay(address, isFirstLoad);
                        if (showHint) Hint("背景音乐已刷新：" + PathUtils.GetLastPart(address), 1, false);
                    }
                }
            }
            RefreshUi();
        } catch (Exception ex) { Logger.Error(ex, "刷新背景音乐播放失败"); }
    }
    // Call with startGate held so playback, the queue and switch snapshots are coherent.
    private void StartPlay(string? address, bool isFirstLoad = false, bool remember = true, ShellMusicSnapshot? restore = null) {
        if (string.IsNullOrEmpty(address) || !shellAudioActive) return;
        RetirePlayback();
        Logger.Info($"播放开始：{address}");
        // The track left behind becomes "previous" (a short history, like a player's back button).
        if (remember && !string.IsNullOrEmpty(current) && current != address) {
            history.Add(current);
            if (history.Count > 50) history.RemoveAt(0);
        }
        current = address;
        bool autoStart = !isFirstLoad || host.BooleanSetting("UiMusicAuto");
        startPending = isFirstLoad && autoStart && startHeld;
        var state = restore is not null ? (MusicPlaybackState)restore.State :
            autoStart && !startPending ? MusicPlaybackState.Play : MusicPlaybackState.Pause;
        var position = restore?.Position ?? TimeSpan.Zero;
        var duration = restore?.Duration ?? TimeSpan.Zero;
        Progress = Fraction(position, duration);
        var predecessor = deviceReleased;
        var request = new PlaybackRequest(address, position, duration, state, predecessor, restore?.DeviceReleased ?? Task.CompletedTask);
        playbackRequest = request;
        deviceReleased = request.Released.Task;
        try { host.StartThread(() => Loop(request), "Music", ThreadPriority.BelowNormal); }
        catch {
            deviceReleased = predecessor;
            playbackRequest = null;
            request.Released.TrySetResult(true);
            throw;
        }
    }
    public bool Pause() => SetPaused(true);
    public bool Resume() => SetPaused(false);

    private bool SetPaused(bool paused) {
        var state = paused ? MusicPlaybackState.Pause : MusicPlaybackState.Play;
        PlaybackRequest request;
        lock (startGate) {
            if (playbackRequest is not { } currentRequest || currentRequest.Released.Task.IsCompleted ||
                currentRequest.State == state) return false;
            request = currentRequest;
            request.State = state;
            startPending = false;
        }
        host.Thread(() => {
            lock (startGate) {
                if (!ReferenceEquals(playbackRequest, request) || request.State != state) return;
                if (host.Playback() is { } playback) {
                    if (paused) PausePlayback(playback);
                    else {
                        try { PlayPlayback(playback); }
                        catch { StopPlayback(playback); PlayPlayback(playback); }
                        request.Started = true;
                    }
                }
            }
            RefreshUi();
        });
        return true;
    }
    private static double Fraction(TimeSpan position, TimeSpan duration) =>
        duration > TimeSpan.Zero ? Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0, 1) : 0;
    [MethodImpl(MethodImplOptions.NoInlining)] private static void PausePlayback(object playback) => ((WaveOutEvent)playback).Pause();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void PlayPlayback(object playback) => ((WaveOutEvent)playback).Play();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void StopPlayback(object playback) => ((WaveOutEvent)playback).Stop();

    // Passes samples through unchanged, copying them into the tap (only constructed inside Loop, after NAudio is loaded).
    private sealed class TapProvider : ISampleProvider {
        private readonly ISampleProvider source;
        private readonly MusicSampleTap tap;
        private readonly int generation;
        public TapProvider(ISampleProvider source, MusicSampleTap tap, int generation) { this.source = source; this.tap = tap; this.generation = generation; }
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(float[] buffer, int offset, int count) {
            int read = source.Read(buffer, offset, count);
            // A player that is shutting down may still pull a buffer; its generation keeps those samples out of the new track.
            if (read > 0) tap.Write(generation, buffer, offset, read, source.WaveFormat.Channels);
            return read;
        }
    }
    // Frames the device has actually played (its position counts bytes of the stream it was given).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long PlayedFrames(object playback, int blockAlign) => ((WaveOutEvent)playback).GetPosition() / Math.Max(1, blockAlign);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Loop(PlaybackRequest request) {
        WaveOutEvent? wave = null;
        WaveStream? reader = null;
        Exception? failure = null;
        bool ended = false;
        try {
            request.PreviousDevice.GetAwaiter().GetResult();
            request.SourceDevice.GetAwaiter().GetResult();
            if (!IsCurrent(request)) return;

            wave = new WaveOutEvent { DeviceNumber = -1 };
            try { reader = new AudioFileReader(request.Path); }
            catch (Exception ex) {
                Logger.Warn(ex, "使用 AudioFileReader 加载音频文件失败，换用 MediaFoundationReader 重试");
                reader = new MediaFoundationReader(request.Path);
            }
            reader.CurrentTime = TimeSpan.FromTicks(Math.Clamp(request.Position.Ticks, 0L, reader.TotalTime.Ticks));
            ISampleProvider source = reader.ToSampleProvider();
            int sampleGeneration = Samples.Reset(source.WaveFormat.SampleRate);
            wave.Init(new TapProvider(source, Samples, sampleGeneration), false);
            int blockAlign = wave.OutputWaveFormat.BlockAlign;
            Samples.SetClock(sampleGeneration, () => PlayedFrames(wave, blockAlign));
            int previousVolume = Math.Clamp(host.IntegerSetting("UiMusicVolume"), 0, 1000);
#pragma warning disable CS0612, CS0618
            wave.Volume = previousVolume / 1000f;
#pragma warning restore CS0612, CS0618
            lock (startGate) {
                if (!ReferenceEquals(playbackRequest, request)) return;
                activeReader = reader;
                host.SetPlayback(wave);
                if (request.State == MusicPlaybackState.Play) {
                    wave.Play();
                    request.Started = true;
                }
            }
            RefreshUi();
            while (true) {
                lock (startGate) {
                    if (!ReferenceEquals(playbackRequest, request) || !ReferenceEquals(host.Playback(), wave)) break;
                    if (request.Started && request.State == MusicPlaybackState.Play && wave.PlaybackState == PlaybackState.Stopped) {
                        ended = true;
                        break;
                    }
                }
                int volume = Math.Clamp(host.IntegerSetting("UiMusicVolume"), 0, 1000);
                if (volume != previousVolume) {
                    previousVolume = volume;
#pragma warning disable CS0612, CS0618
                    wave.Volume = volume / 1000f;
#pragma warning restore CS0612, CS0618
                }
                double progress;
                lock (startGate) {
                    if (!ReferenceEquals(playbackRequest, request)) break;
                    progress = Fraction(reader.CurrentTime, reader.TotalTime);
                    Progress = progress;
                }
                Thread.Sleep(100);
            }
        } catch (Exception ex) { failure = ex; }
        finally {
            lock (startGate) {
                if (ReferenceEquals(host.Playback(), wave)) host.SetPlayback(null);
                if (ReferenceEquals(activeReader, reader)) activeReader = null;
            }
            try { wave?.Dispose(); }
            catch (Exception error) { Logger.Warn(error, "释放背景音乐设备失败"); }
            try { reader?.Dispose(); }
            catch (Exception error) { Logger.Warn(error, "释放背景音乐文件失败"); }
            finally { request.Released.TrySetResult(true); }
        }

        if (!IsCurrent(request)) return;
        if (failure is not null) HandlePlaybackFailure(request, failure);
        else {
            if (ended) AdvanceAfterEnd(request);
            RefreshUi();
        }
    }

    private void AdvanceAfterEnd(PlaybackRequest request) {
        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request) || Count == 0) return;
            if (host.BooleanSetting("UiMusicRepeatOne") && !host.BooleanSetting("UiMusicRandom") && File.Exists(request.Path))
                StartPlay(request.Path, remember: false);
            else StartPlay(Dequeue());
        }
    }

    private bool IsCurrent(PlaybackRequest request) {
        lock (startGate) return ReferenceEquals(playbackRequest, request);
    }

    private void HandlePlaybackFailure(PlaybackRequest request, Exception error) {
        Logger.Warn(error, $"播放音乐出现内部错误（{request.Path}）");
        RefreshUi();
        if (error is MmException && error.Message.Contains("AlreadyAllocated")) {
            Hint("你的音频设备正被其他程序占用。请在关闭占用的程序后重启 PCL，才能恢复音乐播放功能！", 2);
            return;
        }
        if (error is MmException && (error.Message.Contains("NoDriver") || error.Message.Contains("BadDeviceId"))) {
            Hint("由于音频设备变更，音乐播放功能在重启 PCL 后才能恢复！", 2);
            return;
        }
        if (!new[] { "wav", "mp3", "flac" }.Contains(PathUtils.GetExtension(request.Path)) || error.Message.Contains("0xC00D36C4"))
            Hint("播放音乐失败（" + PathUtils.GetLastPart(request.Path) + "）：PCL 可能不支持此音乐格式，请将格式转换为 .wav、.mp3 或 .flac 后再试", 2);
        else Logger.Error(error, $"播放音乐失败（{PathUtils.GetLastPart(request.Path)}）", LogBehavior.Toast);

        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request)) return;
            All.Remove(request.Path);
            Waiting.Remove(request.Path);
        }
        Thread.Sleep(2000);
        lock (startGate) {
            if (!ReferenceEquals(playbackRequest, request)) return;
            if (error is FileNotFoundException) RefreshPlay(true);
            else StartPlay(Dequeue());
        }
    }
}

/// <summary>
/// A ring of the latest mono samples handed to the audio device, read at the device's playhead. Written on the audio
/// thread, read on the UI thread. Free of NAudio types so the UI can hold it before any playback starts.
/// </summary>
public sealed class MusicSampleTap {
    private readonly float[] ring = new float[1 << 16]; // ~1.4 s at 44.1 kHz: device buffer plus the longest analysis window
    private readonly object gate = new();
    // Frames handed to the device since the track started; counted even while nobody captures, so it stays aligned
    // with the device position. Ring contents are only valid from `capturedFrom` on.
    private long handed, capturedFrom;
    private int generation;
    private Func<long>? clock;
    private volatile bool captureEnabled;

    public bool CaptureEnabled {
        get => captureEnabled;
        set {
            if (captureEnabled == value) return;
            lock (gate) {
                captureEnabled = value;
                capturedFrom = handed;
            }
        }
    }

    /// <summary>Sample rate of the track in use.</summary>
    public int SampleRate { get; private set; } = 44100;

    /// <summary>Starts a new track; returns its generation, which tags its writes and clock.</summary>
    internal int Reset(int sampleRate) {
        lock (gate) {
            Array.Clear(ring); handed = 0; capturedFrom = 0; clock = null; generation++;
            SampleRate = sampleRate > 0 ? sampleRate : 44100;
            return generation;
        }
    }

    /// <summary>Gives the frames the device has played for the track of <paramref name="owner"/>.</summary>
    internal void SetClock(int owner, Func<long> playedFrames) {
        lock (gate) { if (owner == generation) clock = playedFrames; }
    }

    internal void Write(int owner, float[] buffer, int offset, int count, int channels) {
        channels = Math.Max(1, channels);
        lock (gate) {
            if (owner != generation) return;
            int frames = count / channels;
            if (!captureEnabled) { handed += frames; return; }
            int mask = ring.Length - 1;
            for (int index = offset; index + channels <= offset + count; index += channels) {
                float sum = 0;
                for (int channel = 0; channel < channels; channel++) sum += buffer[index + channel];
                ring[(int)(handed++ & mask)] = sum / channels;
            }
        }
    }

    /// <summary>
    /// Copies the <paramref name="destination"/>.Length samples that end <paramref name="lead"/> samples after the
    /// device's playhead (the sound being heard now), so a window can be centred on it. Without a device clock it falls
    /// back to <paramref name="lagSeconds"/> behind the newest sample. False while those samples are not available.
    /// </summary>
    public bool Snapshot(float[] destination, double lagSeconds, int lead = 0) {
        Func<long>? played;
        lock (gate) { if (!captureEnabled) return false; played = clock; }
        long playhead = -1;
        if (played is not null) {
            try { playhead = played(); } catch { playhead = -1; } // the device may be closing between tracks
        }
        lock (gate) {
            if (!captureEnabled) return false;
            long heard = playhead >= 0 ? playhead : handed - (long)(Math.Max(0, lagSeconds) * SampleRate);
            long end = Math.Min(heard + Math.Max(0, lead), handed);
            int length = destination.Length;
            if (length > ring.Length || end - length < capturedFrom || handed - (end - length) > ring.Length) return false;
            int mask = ring.Length - 1;
            for (int index = 0; index < length; index++) destination[index] = ring[(int)((end - length + index) & mask)];
            return true;
        }
    }
}
