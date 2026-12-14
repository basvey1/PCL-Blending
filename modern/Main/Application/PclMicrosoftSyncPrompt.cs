// SPDX-License-Identifier: MPL-2.0
#nullable enable
extern alias classic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using MeloongCore;
using Classic = classic::PCLLF.Classic.ClassicFrontend;

namespace PCL;

internal static class PclMicrosoftSyncPrompt
{
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private static Window? _window;
    private static Border? _card;
    private static Button? _accept, _ignore;
    private static TextBlock? _status;
    private static CancellationTokenSource? _connection;
    private static Guid _offeredUuid;
    private static bool _finished;

    static PclMicrosoftSyncPrompt() => Timer.Tick += (_, _) => CheckWindow();

    internal static void SetWindow(Window? window)
    {
        Timer.Stop();
        if (_window is not null) _window.Closed -= WindowClosed;
        RemoveCard();
        _window = window;
        if (window is null || _finished) return;
        window.Closed += WindowClosed;
        Timer.Start();
    }

    private static void WindowClosed(object? sender, EventArgs e)
    {
        _connection?.Cancel();
        SetWindow(null);
    }

    private static bool HasAccount() => _window is FormMain ? LauncherAccountSession.MicrosoftSignedIn : Classic.MicrosoftSignedIn;

    private static bool AccountBusy() => _window is FormMain
        ? LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive()
        : Classic.AccountBusy;

    private static void CheckWindow()
    {
        if (_window is not { IsLoaded: true, IsVisible: true, IsHitTestVisible: true } owner ||
            !(owner is FormMain modern ? modern.IsShellWindowReady : Classic.IsWindowReady(owner))) return;
        try
        {
            if (HasAccount()) { Finish(); return; }
            if (_card is not null || _connection is not null) return;
            if (Settings.ReadOfficialMicrosoftSession() is not { } source) { Finish(); return; }
            if (owner.Content is not Grid root) return;
            if (owner is FormMain)
            {
                if (root.Children.Count == 0 || root.Children[0] is not Grid glass) return;
                root = glass;
            }
            _offeredUuid = source.Uuid;
            _card = CreateCard(owner);
            Panel.SetZIndex(_card, 21);
            root.Children.Add(_card);
        }
        catch (Exception error)
        {
            Logger.Warn($"检查 PCL 正版账号缓存失败（{error.GetType().Name}）");
            Finish();
        }
    }

    private static Border CreateCard(Window owner)
    {
        var card = new Border
        {
            Width = 345, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 33, 83), Padding = new Thickness(16, 12, 16, 13)
        };
        BlendingToolTheme.ApplyResources(card, owner);
        card.SetResourceReference(Border.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.WindowBrushKey : "ToolWindowBrush");
        card.SetResourceReference(Border.BorderBrushProperty, SystemParameters.HighContrast ? SystemColors.WindowTextBrushKey : "ToolBorderBrush");
        var title = new TextBlock
        {
            Text = "识别到你在 PCL 已登录正版账号，是否同步？",
            FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemParameters.HighContrast ? SystemColors.WindowTextBrushKey : "ToolTextBrush");
        _status = new TextBlock { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        _status.SetResourceReference(TextBlock.ForegroundProperty, SystemParameters.HighContrast ? SystemColors.WindowTextBrushKey : "ToolMutedBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _ignore = new Button { Content = "忽略", MinWidth = 60, Margin = new Thickness(0, 0, 8, 0) };
        _accept = new Button { Content = "立即同步", MinWidth = 86 };
        _accept.Click += async (_, _) => await SynchronizeAsync();
        _ignore.Click += (_, _) => Finish();
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0), Children = { _ignore, _accept }
        };
        card.Child = new StackPanel { Children = { title, _status, actions } };
        return card;
    }

    private static async Task SynchronizeAsync()
    {
        if (_finished || _connection is not null || _window is null) return;
        if (HasAccount()) { Finish(); return; }
        if (AccountBusy()) { SetStatus("启动器正在处理账号或启动游戏，请稍后再试。"); return; }
        var uuid = _offeredUuid;
        using var connection = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _connection = connection;
        SetStatus("正在验证 Minecraft 正版账号…");
        _accept!.IsEnabled = _ignore!.IsEnabled = false;
        try
        {
            var session = await Task.Run(() =>
            {
                var source = Settings.ReadOfficialMicrosoftSession(includeCredentials: true);
                if (source?.Uuid != uuid)
                    throw new OnboardingBackend.OnboardingSignInFailure("原 PCL 的登录已变更。请重新启动 PCL-Blending 后再试。");
                return OnboardingBackend.VerifyPclMicrosoftSession(source, connection.Token);
            }, connection.Token);
            if (_finished || _window is null) return;
            connection.Token.ThrowIfCancellationRequested();
            if (HasAccount()) { Finish(); return; }
            if (AccountBusy()) { SetStatus("启动器正在处理账号或启动游戏，请稍后再试。"); return; }
            session["LoginType"] = ModLaunch.McLoginType.Ms;
            Settings.SaveMicrosoftSession(session!, null, () => connection.IsCancellationRequested);
            Finish();
            if (_window is FormMain modern)
            {
                LauncherAccountSession.SelectPrimary(ModLaunch.McLoginType.Ms);
                modern.RefreshGlassShell();
                ModMain.Hint("正版账号已同步。", ModMain.HintType.Green);
            }
            else
            {
                Classic.RefreshSyncedMicrosoftAccount(_window);
            }
        }
        catch (OnboardingBackend.OnboardingSignInFailure error)
        {
            SetStatus(error.Message);
        }
        catch (OperationCanceledException)
        {
            SetStatus("同步已超时，请重试。");
        }
        catch (Exception error)
        {
            Logger.Warn($"同步 PCL 正版账号失败（{error.GetType().Name}）");
            SetStatus("同步失败。请检查网络，或在原 PCL 重新登录后重试。");
        }
        finally
        {
            _connection = null;
            if (_accept is not null) _accept.IsEnabled = true;
            if (_ignore is not null) _ignore.IsEnabled = true;
        }
    }

    private static void SetStatus(string message)
    {
        if (_status is null) return;
        _status.Text = message;
        _status.Visibility = Visibility.Visible;
        UIElementAutomationPeer.FromElement(_status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static void Finish()
    {
        _finished = true;
        _connection?.Cancel();
        Timer.Stop();
        RemoveCard();
    }

    private static void RemoveCard()
    {
        if (_card?.Parent is Panel parent) parent.Children.Remove(_card);
        _card = null;
        _accept = _ignore = null;
        _status = null;
    }
}
