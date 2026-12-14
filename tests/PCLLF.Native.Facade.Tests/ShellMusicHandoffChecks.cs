extern alias classicPresentation;
using PCLCS;
using PCLLF.Presentation.Shell;
using ClassicMusicHost = classicPresentation::PCLLF.Presentation.Shell.MusicHost;
using ClassicMusicRuntime = classicPresentation::PCLLF.Presentation.Shell.MusicRuntime;

namespace PCLLF.Native.Facade.Tests;

internal static class ShellMusicHandoffChecks {
    internal static void Run(FixtureEnvironment environment) {
        CheckModeButton();
        string path = Path.Combine(environment.Root, "music-handoff.wav");
        File.WriteAllBytes(path, []);
        var (position, duration) = (TimeSpan.FromSeconds(13), TimeSpan.FromSeconds(180));
        string[] tracks = [path, "second.wav", "third.wav"];
        string[] queue = ["third.wav", "second.wav"];
        string[] history = ["second.wav"];
        var saved = new ShellMusicSnapshot(path, position, duration, ShellMusicState.Pause, tracks, queue, history, Task.CompletedTask);
        var modern = new Transport();
        var classic = new Transport();
        bool repeat = true;
        bool Setting(string key) => key == "UiMusicRepeatOne" && repeat;
        var modernRuntime = new MusicRuntime(new MusicHost {
            BooleanSetting = Setting, Hint = (_, _, _) => { },
            All = () => modern.All, SetAll = value => modern.All = value,
            Waiting = () => modern.Queue, SetWaiting = value => modern.Queue = value,
            Playback = () => modern.Player, SetPlayback = value => modern.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => modern.Workers.Enqueue(work)
        });
        var classicRuntime = new ClassicMusicRuntime(new ClassicMusicHost {
            BooleanSetting = Setting, Hint = (_, _, _) => { },
            All = () => classic.All, SetAll = value => classic.All = value,
            Waiting = () => classic.Queue, SetWaiting = value => classic.Queue = value,
            Playback = () => classic.Player, SetPlayback = value => classic.Player = value,
            Ui = _ => { }, Thread = work => work(), StartThread = (work, _, _) => classic.Workers.Enqueue(work)
        });

        modernRuntime.RestoreShellAudio(saved);
        var leaving = modernRuntime.CaptureShellAudio();
        modernRuntime.SetShellAudioActive(false);
        classicRuntime.RestoreShellAudio(leaving);
        var received = classicRuntime.CaptureShellAudio();
        Native.Check(received.Path == path && received.Position == position && received.Duration == duration &&
                     received.State == ShellMusicState.Pause && received.Tracks.SequenceEqual(tracks) &&
                     received.Queue.SequenceEqual(queue) && received.History.SequenceEqual(history),
            "The classic player lost the paused track, its position or its queue during transfer.");
        Native.Check(!ReferenceEquals(classic.Queue, modern.Queue), "The two playback queues share a mutable list.");
        Native.Check(classicRuntime.Resume() && classicRuntime.CaptureShellAudio().State == ShellMusicState.Play,
            "A user resume while the player is still restoring was ignored.");

        // Switch back before the decoded track can open. Retired requests must release their predecessor
        // without opening the fixture as an audio stream or creating any WaveOut device.
        var returning = classicRuntime.CaptureShellAudio();
        classicRuntime.SetShellAudioActive(false);
        modernRuntime.SetShellAudioActive(true);
        modernRuntime.RestoreShellAudio(returning);
        var reopened = modernRuntime.CaptureShellAudio();
        Native.Check(reopened.State == ShellMusicState.Play && reopened.Position == position &&
                     reopened.Queue.SequenceEqual(queue), "Returning to the workbench restarted or reordered the track.");
        modernRuntime.SetShellAudioActive(false);
        using var started = new ManualResetEventSlim();
        Action targetWorker = classic.Workers.Dequeue();
        Task targetTask = Task.Run(() => { started.Set(); targetWorker(); });
        Native.Check(started.Wait(TimeSpan.FromSeconds(5)) && !targetTask.Wait(30),
            "The target audio worker did not wait for its source to release the device.");
        modern.Workers.Dequeue()();
        Native.Check(targetTask.Wait(TimeSpan.FromSeconds(5)),
            "The retired target worker did not finish when its predecessor released.");
        modern.Workers.Dequeue()();
        Native.Check(reopened.DeviceReleased.IsCompleted && modern.Player is null && classic.Player is null,
            "An inactive shell published a player after the switch was superseded.");

        classicRuntime.SetShellAudioActive(true);
        classicRuntime.RestoreShellAudio(saved with { State = ShellMusicState.Stop });
        Native.Check(classic.Workers.Count == 0 && classicRuntime.CaptureShellAudio().State == ShellMusicState.Stop,
            "A stopped source started playing when the replacement interface loaded.");
        modernRuntime.SetShellAudioActive(true);
        CheckRepeat(modernRuntime, modernRuntime.RestoreShellAudio, modernRuntime.CaptureShellAudio, modernRuntime.ControlNext);
        CheckRepeat(classicRuntime, classicRuntime.RestoreShellAudio, classicRuntime.CaptureShellAudio, classicRuntime.ControlNext);

        void CheckRepeat(object runtime, Action<ShellMusicSnapshot> restore, Func<ShellMusicSnapshot> capture, Action next) {
            repeat = true;
            restore(saved with { State = ShellMusicState.Play });
            void Finish(object request) => Native.Call(runtime.GetType(), "AdvanceAfterEnd", runtime, request);
            var original = Native.Get(runtime, "playbackRequest")!;
            Finish(original);
            var replay = capture();
            Native.Check(replay.Path == path && replay.Position == TimeSpan.Zero && replay.State == ShellMusicState.Play &&
                replay.Queue.SequenceEqual(queue) && replay.History.SequenceEqual(history), "Repeat-one consumed the next song or altered history.");
            next();
            Finish(original);
            Native.Check(capture().Path == queue[0], "Manual next or a retired completion unexpectedly repeated the old song.");
            repeat = false;
            restore(saved with { State = ShellMusicState.Play });
            Finish(Native.Get(runtime, "playbackRequest")!);
            Native.Check(capture().Path == queue[0], "Disabling repeat-one did not resume the queue.");
        }
        Console.WriteLine("PASS music mode cycle, natural repeat, manual skip and queue preservation in both players.");
        Console.WriteLine("PASS music handoff: both runtimes preserve track, position and queue, retire stale requests and keep stopped audio stopped.");
    }

    private static void CheckModeButton() {
        var random = PCL.Settings.Get<bool>("UiMusicRandom");
        var repeat = PCL.Settings.Get<bool>("UiMusicRepeatOne");
        try {
            PCL.Settings.Set("UiMusicRandom", false);
            PCL.Settings.Set("UiMusicRepeatOne", false);
            using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
            var player = new PCL.GlassMusicPlayer(view);
            var button = (System.Windows.Controls.Button)Native.Get(player, "_modeButton")!;
            var icons = new HashSet<string>();
            void CheckMode(string label, bool shuffle, bool loop) {
                Native.Check(button.ToolTip.ToString()!.StartsWith(label, StringComparison.Ordinal) &&
                    PCL.Settings.Get<bool>("UiMusicRandom") == shuffle && PCL.Settings.Get<bool>("UiMusicRepeatOne") == loop,
                    "Playback mode did not match its button: " + label);
                icons.Add(((System.Windows.Shapes.Path)button.Content).Data.ToString());
            }
            void Click() => button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckMode("顺序播放", false, false);
            Click(); CheckMode("随机播放", true, false);
            Click(); CheckMode("单曲循环", false, true);
            Click(); CheckMode("顺序播放", false, false);
            Native.Check(icons.Count == 3, "Each playback mode needs a distinct icon.");
        } finally {
            PCL.Settings.Set("UiMusicRandom", random);
            PCL.Settings.Set("UiMusicRepeatOne", repeat);
        }
    }

    private sealed class Transport {
        internal List<string>? All, Queue;
        internal object? Player;
        internal readonly Queue<Action> Workers = new();
    }
}
