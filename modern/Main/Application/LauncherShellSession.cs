// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MeloongCore;
using Classic = classic::PCLLF.Classic.ClassicFrontend;
using ClassicToolTips = classicPresentation::MeloongCore.Wpf.ModernTooltipService;

namespace PCL;

internal static class LauncherShellSession
{
    private static Application _application;
    private static ResourceDictionary _modernResources;
    private static ResourceDictionary _classicResources;
    private static bool _switching;
    private static volatile bool _usesClassic;

    // Authored homepage actions can select their host from a worker thread.
    internal static bool UsesClassic => _usesClassic;

    private static void SetMainWindow(Window window)
    {
        _application.MainWindow = window;
        _usesClassic = window is not null and not FormMain;
        PclMicrosoftSyncPrompt.SetWindow(window);
    }

    internal static void Start(Application app)
    {
        _application = app;
        _modernResources = app.Resources;
        if (!AskStyleOnce()) {
            // The prompt was closed without choosing: do not start (it asks again next time).
            FormMain.EndProgramForce(ModBase.ProcessReturnValues.Cancel);
            return;
        }
        bool classicMode = Settings.Get<int>("UiShellStyle") == 0;
        if (!classicMode) ModAnimation.AniControlEnabled++;
        var window = CreateWindow(classicMode, switching: false);
        SetMainWindow(window);
        window.Show();
        OnboardingBackend.RecordShellOpened(classicMode);
        if (classicMode) Classic.SetActive(true);
    }

    // The first start of this version asks which interface to open (once; see ShellStyleChooser). False when the
    // prompt was closed without choosing.
    private static bool AskStyleOnce()
    {
        try {
            if (!ShellStyleChooser.IsPending) return true;
            // Earlier versions kept the style in Setup.ini: the prompt starts on that one.
            int current = ModBase.ReadIni("Setup", "UiShellStyle", "1") == "0" ? 0 : 1;
            ShellStyleChooser.AskOnce(current, out bool cancelled);
            if (cancelled) return false;
        } catch (Exception error) { Logger.Warn(error, "选择启动界面失败，按当前设置启动"); }
        return true;
    }

    internal static void RequestSwitch(int style)
    {
        if (_application is null || _switching || style is not (0 or 1)) return;
        _switching = true;
        _application.Dispatcher.InvokeAsync(() => Switch(style), DispatcherPriority.Background);
    }

    private static async Task Switch(int style)
    {
        var previous = _application.MainWindow;
        var oldResources = _application.Resources;
        bool wasClassic = UsesClassic;
        bool useClassic = style == 0;
        Window replacement = null;
        // Input is blocked with hit testing rather than IsEnabled: a disabled window paints its controls greyed out,
        // which would show for the whole hand-over.
        bool sourceHitTestable = previous?.IsHitTestVisible ?? false;
        bool sourcePaused = false;
        bool sourceHidden = false;
        bool pinnedResources = false;
        bool committed = false;
        PCLCS.ShellMusicSnapshot music = null;
        try {
            if (previous is null || wasClassic == useClassic) return;
            string reason = wasClassic ? Classic.DescribeSwitchBlock(previous) : ((FormMain)previous).DescribeShellSwitchBlock();
            if (reason is null && _application.Windows.OfType<Window>().Any(window => window.Owner == previous && window.IsVisible))
                reason = "请关闭当前弹窗后再切换界面。";
            if (reason is not null) {
                if (wasClassic) Classic.ShowSwitchMessage(reason);
                else ModMain.Hint(reason);
                return;
            }

            var bounds = previous is FormMain workbench ? workbench.ShellSwitchBounds
                : new Rect(previous.Left, previous.Top, previous.ActualWidth, previous.ActualHeight);
            try { music = wasClassic ? Classic.CaptureShellAudio() : ModMusic.CaptureShellAudio(); }
            catch (Exception error) { Logger.Warn(error, "记录切换前的音乐播放状态失败"); }
            sourcePaused = true;
            previous.IsHitTestVisible = false;
            // The other interface is built and loaded first, hidden in depth, so the hand-over has no blank pause. The
            // current window keeps its own theme while the application resources switch underneath it.
            previous.Resources.MergedDictionaries.Add(oldResources);
            pinnedResources = true;
            SetActive(wasClassic, false);
            replacement = CreateWindow(useClassic, switching: true);
            replacement.IsHitTestVisible = false;
            PrepareSwitchEnter(replacement, useClassic);
            replacement.WindowStartupLocation = WindowStartupLocation.Manual;
            if (!useClassic) replacement.MinWidth = 0; // the workbench sets its own minimum (with the rail strip) once loaded
            replacement.Width = Math.Max(replacement.MinWidth, bounds.Width);
            replacement.Height = Math.Max(replacement.MinHeight, bounds.Height);
            replacement.Left = bounds.Left;
            replacement.Top = bounds.Top;
            SetMainWindow(replacement);
            SetActive(useClassic, true);
            replacement.Show();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (!replacement.IsLoaded || !(useClassic ? Classic.IsWindowReady(replacement) : ((FormMain)replacement).IsShellWindowReady))
                throw new InvalidOperationException("切换后的主窗口未完成加载。");

            if (useClassic) Classic.OpenPersonalization(replacement);
            else ((FormMain)replacement).OpenShellPersonalization();
            Settings.Set("UiShellStyle", useClassic ? 0 : 1); // the LF registry decides the interface of the next start
            bool startIntro = OnboardingBackend.RecordShellOpened(useClassic, switchedFromClassic: wasClassic);
            committed = true;
            RestoreShellAudio(useClassic, music);
            // The outer frame starts receding after the top layers (240–280 ms). Start the
            // replacement there so both windows never wait for each other at zero opacity.
            sourceHidden = true;
            try {
                Task leaving = PlaySwitch(previous, wasClassic, entering: false);
                if (!leaving.IsCompleted) await Task.WhenAny(leaving, Task.Delay(wasClassic ? 280 : 240));
                await Task.WhenAll(leaving, PlaySwitch(replacement, useClassic, entering: true));
            }
            catch (Exception error) {
                Logger.Warn(error, "播放界面切换动画失败");
                ResetSwitch(replacement, useClassic);
            }
            finally {
                replacement.IsHitTestVisible = true;
                CloseForSwitch(previous);
                if (replacement is FormMain modernTarget) modernTarget.IsSizeSaveable = true;
                RefreshSwitcher(replacement);
                replacement.Activate();
            }
            if (startIntro && replacement is FormMain modern) modern.ShowClassicSwitchIntroduction();
        } catch (Exception error) {
            Logger.Warn(error, "切换启动器界面失败");
            if (committed) return;
            try {
                if (replacement is not null) {
                    SetActive(useClassic, false);
                    CloseForSwitch(replacement);
                }
            } catch (Exception closeError) { Logger.Warn(closeError, "清理切换失败的窗口时发生错误"); }
            _application.Resources = oldResources;
            SetMainWindow(previous);
            if (previous is FormMain modern) ModMain.FrmMain = modern;
            if (previous is not null && pinnedResources) previous.Resources.MergedDictionaries.Remove(oldResources);
            if (previous is not null && sourcePaused) {
                if (sourceHidden) ResetSwitch(previous, wasClassic);
                SetActive(wasClassic, true);
                RestoreShellAudio(wasClassic, music);
                previous.IsHitTestVisible = sourceHitTestable;
                previous.Activate();
            }
            if (wasClassic) Classic.ShowSwitchMessage("切换界面失败，请查看启动器日志。");
            else ModMain.Hint("切换界面失败，请查看启动器日志。", ModMain.HintType.Red);
        } finally {
            try { if (!committed && previous is not null) RefreshSwitcher(previous); }
            finally { _switching = false; }
        }
    }

    private static Window CreateWindow(bool classicMode, bool switching)
    {
        if (classicMode) {
            LauncherEntryPoint.ConfigureClassic();
            _classicResources ??= new ResourceDictionary {
                Source = new Uri("/PCLLF.Classic;component/ApplicationResources.xaml", UriKind.Relative)
            };
            _application.Resources = _classicResources;
            return Classic.CreateWindow(RequestSwitch, switching);
        }
        _application.Resources = _modernResources;
        if (switching) {
            ModBase.IniClearCache("Setup");
            foreach (var setting in Settings.Entries.Values) setting.ValueCache.Clear();
            LauncherApplicationServices.SelectionOwner.Runtime.FolderCache = null;
        }
        var window = new FormMain(null, switching);
        ClassicToolTips.SetUseModernTooltip(window, false);
        return window;
    }

    private static Task PlaySwitch(Window window, bool classicMode, bool entering) =>
        classicMode ? Classic.PlaySwitch(window, entering) : ((FormMain)window).PlayShellSwitch(entering);

    private static void PrepareSwitchEnter(Window window, bool classicMode)
    {
        if (classicMode) Classic.PrepareSwitchEnter(window);
        else ((FormMain)window).PrepareShellSwitchEnter();
    }

    private static void ResetSwitch(Window window, bool classicMode)
    {
        if (classicMode) Classic.ResetSwitch(window);
        else ((FormMain)window).ResetShellSwitch();
    }

    private static void SetActive(bool classicMode, bool active)
    {
        if (classicMode) {
            Classic.SetActive(active);
            return;
        }
        if (active) {
            ModMusic.SetShellAudioActive(true);
            ModMain.TimerMainStart();
            ModAnimation.AniStart();
        } else {
            ModMain.TimerMainStop();
            ModAnimation.PauseShellAnimations();
            ModMusic.SetShellAudioActive(false);
        }
    }

    private static void RefreshSwitcher(Window window)
    {
        if (window is FormMain modern) {
            Settings.Entries["UiShellStyle"].ValueCache.Clear();
            ModBase.IniClearCache("Setup");
            modern.RefreshShellSwitcher();
        } else Classic.RefreshSwitcher(window);
    }

    private static void RestoreShellAudio(bool classicMode, PCLCS.ShellMusicSnapshot music)
    {
        if (music is null) return;
        try {
            if (classicMode) Classic.RestoreShellAudio(music);
            else ModMusic.RestoreShellAudio(music);
        } catch (Exception error) { Logger.Warn(error, "恢复切换前的音乐播放状态失败"); }
    }

    private static void CloseForSwitch(Window window)
    {
        if (window is FormMain modern) modern.CloseForShellSwitch();
        else Classic.CloseForSwitch(window);
    }

    internal static bool HandleClassicException(DispatcherUnhandledExceptionEventArgs args)
        => UsesClassic && Classic.HandleDispatcherException(_application.MainWindow, args);

    internal static bool EndClassicSession() {
        if (!UsesClassic) return false;
        Classic.EndSession(_application.MainWindow);
        return true;
    }
}
