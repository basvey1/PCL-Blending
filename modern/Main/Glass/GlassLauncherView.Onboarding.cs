// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// The startup splash can hold for the first-run guide: when loading has finished and <see cref="SplashHold"/> says
/// so, the splash stays instead of leaving, its logo and loader give way to the guide's pages (each sliding in from
/// the side it comes from), and <see cref="ReleaseSplash"/> lets it leave as usual afterwards.
/// </summary>
public partial class GlassLauncherView
{
    /// <summary>Asked once, when the splash would leave: true keeps it for the guide's pages.</summary>
    internal Func<bool>? SplashHold { get; set; }
    /// <summary>Raised when the splash has been held (loading has finished).</summary>
    internal event EventHandler? SplashHeld;
    private bool _splashHeld, _splashReleased;
    private Grid? _splashPages;
    private FrameworkElement? _splashPage;

    /// <summary>The splash is held and showing the guide.</summary>
    internal bool IsSplashHeld => _splashHeld && !_splashReleased;

    // Called by the splash at the moment it would leave; true while it must stay.
    private bool HoldSplash()
    {
        if (_splashReleased) return false;
        if (!_splashHeld)
        {
            bool hold;
            try { hold = SplashHold?.Invoke() == true; }
            catch (Exception) { hold = false; }
            if (!hold) return false;
            _splashHeld = true;
            SplashHeld?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    private FrameworkElement SplashCentre => (FrameworkElement)SplashLogo.Parent;

    /// <summary>Shows a page of the guide on the held splash; <paramref name="direction"/> is +1 forward, -1 back.</summary>
    internal void ShowSplashPage(FrameworkElement page, int direction)
    {
        if (!_splashHeld || _splashReleased) return;
        if (_splashPages is null)
        {
            _splashPages = new Grid { ClipToBounds = true };
            SplashLayer.Children.Add(_splashPages);
            Fade(SplashCentre, 0, 220);
        }
        bool animate = MotionPreferences.AllowsAnimation;
        if (_splashPage is { } old)
        {
            old.IsHitTestVisible = false;
            if (animate)
            {
                Slide(old, 0, -36 * direction, 1, 0, 200, () => _splashPages?.Children.Remove(old));
            }
            else _splashPages.Children.Remove(old);
        }
        _splashPage = page;
        _splashPages.Children.Add(page);
        if (animate) Slide(page, 44 * (direction == 0 ? 0 : direction), 0, 0, 1, 320, null, direction == 0 ? 18 : 0);
    }

    /// <summary>Lets the held splash leave: the page fades, the logo comes back, and the usual exit plays.</summary>
    internal void ReleaseSplash()
    {
        if (!_splashHeld || _splashReleased) return;
        if (_splashPage is { } page) { page.IsHitTestVisible = false; Fade(page, 0, 200); }
        Fade(SplashCentre, 1, 220);
        var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MotionPreferences.AllowsAnimation ? 240 : 0) };
        later.Tick += (_, _) =>
        {
            later.Stop();
            _splashReleased = true;
            if (_splashPages is not null) { SplashLayer.Children.Remove(_splashPages); _splashPages = null; _splashPage = null; }
        };
        later.Start();
    }

    private static void Fade(UIElement element, double to, int milliseconds)
    {
        if (!MotionPreferences.AllowsAnimation) { element.BeginAnimation(OpacityProperty, null); element.Opacity = to; return; }
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // Moves a page horizontally (or up, for the first one) while fading it.
    private static void Slide(FrameworkElement element, double fromX, double toX, double fromOpacity, double toOpacity, int milliseconds, Action? done, double fromY = 0)
    {
        var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = shift;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var move = new DoubleAnimation(fromX, toX, duration) { EasingFunction = ease };
        var rise = new DoubleAnimation(fromY, 0, duration) { EasingFunction = ease };
        var fade = new DoubleAnimation(fromOpacity, toOpacity, duration) { EasingFunction = ease };
        if (done is not null) fade.Completed += (_, _) => done();
        shift.BeginAnimation(TranslateTransform.XProperty, move);
        shift.BeginAnimation(TranslateTransform.YProperty, rise);
        element.BeginAnimation(OpacityProperty, fade);
    }
}
