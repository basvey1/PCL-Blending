using System;
using System.Collections.Generic;
using System.Threading;

namespace PCLLF.Presentation.Animation;

// LF Modules/Base/ModAnimation.vb: same clock, foreground worker and synchronous UI cadence.
public sealed partial class AnimationEngine<TData, TGroup>
    where TData : struct, IAnimationData where TGroup : class, IAnimationGroup<TData> {
    private int fpsCounter;
    private long fpsTimer;
    private int controlEnabled;
    private readonly object controlEnabledLock = new();
    private readonly AutoResetEvent animationQueued = new(false);
    private const int MinimumFrameInterval = 8;
    private CancellationTokenSource? lifetime;

    public double AniSpeed {
        get {
            int setting = host.AnimationSetting();
            return setting >= 30 ? 200 : AnimationMath.Clamp(setting * 0.1 + 0.1, 0.1, 3);
        }
    }
    public int AniControlEnabled {
        get => controlEnabled;
        set { lock (controlEnabledLock) controlEnabled = value; }
    }

    public void AniStart() {
        if (lifetime is not null) return;
        var run = lifetime = new CancellationTokenSource();
        host.WriteLastTick(host.Clock());
        fpsTimer = host.ReadLastTick();
        host.WriteRunning(true);
        host.StartThread(() => {
            try {
                host.Info("动画线程开始");
                var signals = new WaitHandle[] { run.Token.WaitHandle, animationQueued };
                bool hasGroups = true;
                while (!run.IsCancellationRequested) {
                    if (!hasGroups) {
                        if (WaitHandle.WaitAny(signals) != 1 || run.IsCancellationRequested) return;
                        host.WriteLastTick(host.Clock());
                        fpsTimer = host.ReadLastTick();
                        fpsCounter = 0;
                        hasGroups = true;
                    }
                    long now = host.Clock();
                    long deltaTime = AnimationMath.Clamp(checked(now - host.ReadLastTick()), 0L, 100000L);
                    if (deltaTime < MinimumFrameInterval) {
                        host.Sleep(MinimumFrameInterval - (int)deltaTime);
                        continue;
                    }
                    host.WriteLastTick(now);
                    if (host.DebugMode()) {
                        if (now - fpsTimer >= 500) {
                            host.WriteFps(fpsCounter);
                            fpsCounter = 0;
                            fpsTimer = now;
                        }
                        fpsCounter = checked(fpsCounter + 2);
                    }
                    host.UiWait(() => {
                        if (run.IsCancellationRequested) return;
                        if (groups().Count == 0) { hasGroups = false; return; }
                        frameCount = 0;
                        AniTimer(deltaTime * AniSpeed);
                        hasGroups = groups().Count != 0;
                        if (host.RandomInteger(0, 64 * (host.DebugMode() ? 5 : 30)) == 0 &&
                            ((host.ReadFps() < 62 && host.ReadFps() > 0) || frameCount > 4 || host.DownloadRemaining() != 0))
                            host.ReportDiagnostics(host.ReadFps(), frameCount);
                    });
                }
            } catch (Exception error) { host.Fatal(error, "动画帧执行失败"); }
        }, "Animation", ThreadPriority.Normal);
    }

    public void PauseShellAnimations() {
        Interlocked.Exchange(ref lifetime, null)?.Cancel();
        host.WriteRunning(false);
    }
}
