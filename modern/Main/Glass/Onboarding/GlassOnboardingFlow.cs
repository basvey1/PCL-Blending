// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>
/// The first-run guide of the workbench (front end; the back end is <see cref="IOnboardingBackend"/>).
/// When the startup splash has finished loading it holds, and its pages ask whether to take the guide; then:
/// 0 the launcher introduces itself, 1 signing in, 2 installing a version or a modpack (or not) — all on the splash —
/// then the splash leaves and 3 a tour walks through the real pages, and 4 a greeting hands over to the main
/// interface, where the usual after-startup dialogs (release notes, update prompt) open.
/// The position is saved after every step: a launcher closed half-way comes back to the same step after the next
/// startup loading. Declining or finishing is saved too, and the guide is not shown again.
/// </summary>
internal sealed partial class GlassOnboardingFlow : IDisposable
{
    private readonly FormMain _owner;
    private readonly GlassLauncherView _view;
    private readonly IOnboardingBackend _backend;
    private OnboardingProgress _progress;
    private (Border Scrim, GlassSurface Card)? _workspaceIntroduction;
    private bool _pagesShown, _running = true, _disposed;

    /// <summary>The guide is over (finished, declined, or postponed to the next start); the after-startup flow may go on.</summary>
    internal event Action? Finished;
    internal bool IsRunning => _running && !_disposed;

    /// <summary>The guide for this start, or null when there is nothing to show.</summary>
    internal static GlassOnboardingFlow? Create(FormMain owner, GlassLauncherView view)
    {
        try
        {
            IOnboardingBackend backend = OnboardingServices.Backend;
            OnboardingProgress progress = backend.ReadProgress();
            if (!progress.Pending) return null;
            Logger.Info($"新手引导：从 {progress.Step}（{progress.TourIndex}）开始");
            return new GlassOnboardingFlow(owner, view, backend, progress);
        }
        catch (Exception error)
        {
            Logger.Warn(error, "无法准备新手引导");
            return null;
        }
    }

    private GlassOnboardingFlow(FormMain owner, GlassLauncherView view, IOnboardingBackend backend, OnboardingProgress progress)
    {
        _owner = owner;
        _view = view;
        _backend = backend;
        _progress = progress;
        // The splash holds only for the pages drawn on it (the offer and steps 0 to 2).
        _view.SplashHold = () => IsRunning && _progress.Step < OnboardingStep.Tour;
        _view.SplashHeld += OnSplashHeld;
        // Light and dark can change while the guide is open: keep its pages and cards on the current palette
        // (ApplyPalette returns at once while nothing has changed).
        _theme = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _theme.Tick += (_, _) => { if (!IsRunning) { _theme.Stop(); return; } _resources?.ApplyPalette(); _tourResources?.ApplyPalette(); };
        _theme.Start();
    }

    private readonly DispatcherTimer _theme;

    private void Save(OnboardingStep step, int tour = 0)
    {
        _progress = _progress with { Step = step, TourIndex = tour };
        try { _backend.SaveProgress(_progress); }
        catch (Exception error) { Logger.Warn(error, "保存新手引导进度失败"); }
    }

    private void OnSplashHeld(object? sender, EventArgs args)
    {
        if (!IsRunning) return;
        _pagesShown = true;
        try { ShowStep(_progress.Step, direction: 0); }
        catch (Exception error)
        {
            Logger.Warn(error, "无法显示新手引导");
            LeaveSetupPages();
        }
    }

    /// <summary>The splash has gone (or there was none): the tour, the greeting, or the end.</summary>
    internal void OnInterfaceShown()
    {
        if (!IsRunning) return;
        try
        {
            switch (_progress.Step)
            {
                case OnboardingStep.Tour: StartTour(_progress.TourIndex); return;
                case OnboardingStep.Farewell: ShowFarewell(); return;
                case OnboardingStep.Introduction when _progress.InterfaceTourOnly && !_pagesShown:
                    ShowWorkspaceIntroduction();
                    return;
                default:
                    // Without a splash (reduced motion) the first steps cannot be shown: try again next time.
                    if (!_pagesShown) Logger.Info("新手引导：本次启动没有加载页，留到下次");
                    End();
                    return;
            }
        }
        catch (Exception error)
        {
            Logger.Warn(error, "新手引导出错，已结束");
            End();
        }
    }

    // A live switch has finished its own transition. The introduction opens over the workbench body.
    private void ShowWorkspaceIntroduction()
    {
        if (_workspaceIntroduction is not null) return;
        _pageRoot = NewPageRoot();
        var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(112, 0, 0, 0)) };
        var card = new GlassSurface {
            Child = IntroductionPage(), Focusable = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20), CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(1), BlurRadius = 36
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, args) => {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            Decline();
        };
        Panel.SetZIndex(scrim, 90);
        Panel.SetZIndex(card, 91);
        Grid.SetColumnSpan(scrim, _view.WorkspaceGrid.ColumnDefinitions.Count);
        Grid.SetColumn(card, Grid.GetColumn(_view.BodyPresentation));
        _workspaceIntroduction = (scrim, card);
        _view.WorkspaceGrid.Children.Add(scrim);
        _view.WorkspaceGrid.Children.Add(card);
        card.Focus();
    }

    private void CloseWorkspaceIntroduction()
    {
        if (_workspaceIntroduction is not { } intro) return;
        _view.WorkspaceGrid.Children.Remove(intro.Card);
        _view.WorkspaceGrid.Children.Remove(intro.Scrim);
        _workspaceIntroduction = null;
    }

    private void LeaveSetupPages()
    {
        if (_workspaceIntroduction is null) { _view.ReleaseSplash(); return; }
        CloseWorkspaceIntroduction();
        OnInterfaceShown();
    }

    private void Decline()
    {
        Save(OnboardingStep.Skipped);
        LeaveSetupPages();
    }

    private void End()
    {
        if (!_running) return;
        _running = false;
        _theme.Stop();
        CloseWorkspaceIntroduction();
        CloseTour();
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Finished?.Invoke()));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.SplashHeld -= OnSplashHeld;
        _theme.Stop();
        CancelWork();
        CloseWorkspaceIntroduction();
        CloseTour();
    }
}
