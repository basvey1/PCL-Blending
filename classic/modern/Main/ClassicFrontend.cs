// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCL;

namespace PCLLF.Classic;

/// <summary>Hosts the classic LF window on the launcher's STA thread.</summary>
public static class ClassicFrontend
{
    public static Action OpenPlugins { get; set; }
    public static Action<string, string> OpenModDiagnostics { get; set; }
    public static bool MicrosoftSignedIn => !string.IsNullOrEmpty(Settings.Get<string>("CacheMsV2OAuthRefresh"));
    public static bool AccountBusy => LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive();

    public static void RefreshSyncedMicrosoftAccount(Window window)
    {
        Settings.InvalidateShellCaches();
        GlassSkinSites.Deactivate();
        ModMain.FrmLaunchLeft?.RefreshPage(false, true);
        ((FormMain)window).RefreshGlassShell();
        ModMain.Hint("正版账号已同步。", ModMain.HintType.Green);
    }

    private static Action<int> RequestSwitch { get; set; }
    /// <summary>Builds the workbench 3D schematic viewer (entry, loader, close, open details); the classic window hosts it in-window.</summary>
    internal static Func<InstanceResourceEntryData, Func<CancellationToken, Task<SchematicKit.SchematicSession>>, Action, Action<Func<FrameworkElement>>, FrameworkElement> CreateSchematicPreview { get; private set; }
    internal static Func<string, System.Xml.Linq.XElement> PrepareMarkup { get; private set; }
    private static Func<System.Xml.Linq.XElement, UIElement> SharedMarkupLoader { get; set; }
    internal static Func<string, Func<string, string>, string> ExpandTokens { get; private set; }
    internal static Action PrepareSharedWebP { get; private set; }
    private static bool _wpfInitialized;
    internal static bool IsActive { get; private set; }
    internal static bool HasLiveSwitch => RequestSwitch is not null;
    internal static UIElement RenderCustomContent(string text) => LoadMarkup(PrepareMarkup(text));
    internal static string ExpandContentTokens(string text) => ExpandTokens(text, System.Net.WebUtility.HtmlEncode);

    internal static UIElement LoadMarkup(System.Xml.Linq.XElement markup)
    {
        var view = SharedMarkupLoader(markup);
        if (view is FrameworkElement root) ClassicGlassBridge.Apply(root);
        return view;
    }

    public static void Dispatch(string type, string argument)
    {
        if (Enum.TryParse<PCL.CustomEvent.EventType>(type, out var action)) PCL.CustomEvent.Raise(action, argument);
    }

    public static void Configure(Func<InstanceResourceEntryData, Func<CancellationToken, Task<SchematicKit.SchematicSession>>, Action, Action<Func<FrameworkElement>>, FrameworkElement> createSchematicPreview,
        Func<string, System.Xml.Linq.XElement> prepareMarkup, Func<System.Xml.Linq.XElement, UIElement> loadMarkup,
        Func<string, Func<string, string>, string> expandTokens, Action prepareWebP = null)
    {
        CreateSchematicPreview = createSchematicPreview;
        PrepareMarkup = prepareMarkup;
        SharedMarkupLoader = loadMarkup;
        ExpandTokens = expandTokens;
        PrepareSharedWebP = prepareWebP;
    }

    public static Window CreateWindow(Action<int> requestSwitch, bool switching)
    {
        System.Windows.Application.Current.Dispatcher.VerifyAccess();
        if (!_wpfInitialized) {
            MeloongCore.Wpf.Main.Init();
            _wpfInitialized = true;
        }
        RequestSwitch = requestSwitch;
        Settings.InvalidateShellCaches();
        LauncherApplicationServices.SelectionOwner.Runtime.FolderCache = null;
        if (!switching) ModAnimation.AniControlEnabled++;
        try {
            var window = new FormMain(switching);
            if (!switching) ClassicStartupSplash.Attach(window); // a shell switch has its own depth motion
            return window;
        }
        catch {
            if (!switching) ModAnimation.AniControlEnabled--;
            throw;
        }
    }

    public static void CloseForSwitch(Window window) => ((FormMain)window).CloseForShellSwitch();

    /// <summary>Prepares the transparent classic frame before showing the replacement window.</summary>
    public static void PrepareSwitchEnter(Window window) => ClassicShellFade.PrepareEnter((FormMain)window);

    /// <summary>Plays the classic frame's entrance or exit.</summary>
    public static Task PlaySwitch(Window window, bool entering) => ClassicShellFade.Play((FormMain)window, entering);

    /// <summary>Shows the classic window again after a cancelled shell switch.</summary>
    public static void ResetSwitch(Window window) => ClassicShellFade.Reset((FormMain)window);

    public static bool IsWindowReady(Window window) => ((FormMain)window).IsShellWindowReady;

    public static string DescribeSwitchBlock(Window window) => ((FormMain)window).DescribeShellSwitchBlock();

    public static void ShowSwitchMessage(string message) => ModMain.Hint(message, ModMain.HintType.Red);

    public static void RefreshSwitcher(Window window)
    {
        Settings.Entries["UiShellStyle"].ValueCache.Clear();
        ModBase.IniClearCache("Setup");
        ModMain.FrmSetupUI?.RefreshShellStyleSelector();
    }

    public static void OpenPersonalization(Window window) => ((FormMain)window).OpenShellPersonalization();

    public static ShellMusicSnapshot CaptureShellAudio() => ModMusic.CaptureShellAudio();
    public static void RestoreShellAudio(ShellMusicSnapshot snapshot) => ModMusic.RestoreShellAudio(snapshot);

    public static void SetActive(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        ModMusic.SetShellAudioActive(active);
        if (active && ModMain.FrmMain is not null) {
            ModMain.TimerMainStart();
            ModAnimation.AniStart();
        } else if (!active) {
            ModMain.StopShellTimer();
            ModAnimation.PauseShellAnimations();
        }
    }

    public static void EndSession(Window window) => ((FormMain)window).EndProgram(false);

    public static bool HandleDispatcherException(Window window, DispatcherUnhandledExceptionEventArgs args)
    {
        if (window is not FormMain main) return false;
        if (main.PageLeft is IDispatcherUnhandledException left) left.DispatcherUnhandledException(main, args);
        if (!args.Handled && main.PageRight is IDispatcherUnhandledException right) right.DispatcherUnhandledException(main, args);
        return args.Handled;
    }

    internal static bool TryRequestStyle(string value)
    {
        if (RequestSwitch is not { } request) return false;
        if (value == "1") request(1);
        return true;
    }
}
