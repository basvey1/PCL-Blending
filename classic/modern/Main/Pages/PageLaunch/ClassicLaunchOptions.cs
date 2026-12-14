// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// Replaces the classic 更多设置 switch with the workbench interaction, in the classic launch column: the last world
/// sits right above 启动游戏 as a 继续游玩 row, and the + button beside it opens 启动前检查 (the mod dependency
/// switches) as a card inside the column, directly above that row. Like the workbench's options card, it is part of the
/// layout rather than a floating popup: it unfolds in place and the account area above re-centres to make room; the
/// + turns into × while it is open. Both step aside while a game is launching or running.
/// The rows are the original controls of <see cref="PageLaunchRight"/>, moved over with their settings bindings and
/// click handling, so the recent-world service and the dependency settings keep working unchanged.
/// </summary>
internal sealed class ClassicLaunchOptions
{
    private const string PlusLogo = "M11,4 H13 V11 H20 V13 H13 V20 H11 V13 H4 V11 H11 Z";
    private readonly StackPanel _root = new();
    private readonly Grid _row = new() { Margin = new Thickness(20, 0, 20, 10) };
    private readonly StackPanel _recent = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0) };
    private readonly MyIconButton _plus = new() { Logo = PlusLogo, LogoScale = .8, Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "启动选项", Margin = new Thickness(0, 0, 0, 8) };
    private readonly RotateTransform _plusTurn = new();
    private readonly Border _card;
    private readonly ScaleTransform _unfold = new(1, 0);
    private readonly StackPanel _checks = new() { Margin = new Thickness(14, 6, 14, 12) };
    private readonly DispatcherTimer _poll;
    private PageLaunchRight? _right;
    private bool _open;

    private ClassicLaunchOptions()
    {
        // ---------- 启动前检查 (inline card, unfolds upwards from the + row) ----------
        var title = new TextBlock { Text = "启动前检查", FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(14, 12, 14, 4) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2");
        _card = new Border {
            CornerRadius = new CornerRadius(ClassicTheme.CardRadius), BorderThickness = new Thickness(1), Margin = new Thickness(20, 0, 20, 10),
            Child = new StackPanel { Children = { title, _checks } }, Visibility = Visibility.Collapsed, Opacity = 0,
            LayoutTransform = _unfold
        };
        _card.SetResourceReference(Border.BackgroundProperty, "ColorBrush8");
        _card.SetResourceReference(Border.BorderBrushProperty, "ColorBrush6");
        _root.Children.Add(_card);

        // ---------- 继续游玩 and the + button ----------
        _row.ColumnDefinitions.Add(new ColumnDefinition());
        _row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _recent.Children.Add(new TextBlock { Text = "继续游玩", FontSize = 12, Opacity = .6, Margin = new Thickness(4, 0, 0, 2) });
        _row.Children.Add(_recent);
        AutomationProperties.SetName(_plus, "启动选项");
        _plus.RenderTransformOrigin = new Point(.5, .5);
        _plus.RenderTransform = _plusTurn;
        _plus.Click += (_, _) => SetOpen(!_open);
        Grid.SetColumn(_plus, 1);
        _row.Children.Add(_plus);
        _root.Children.Add(_row);

        _poll = new DispatcherTimer(DispatcherPriority.Background, _root.Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        _poll.Tick += (_, _) => Refresh();
        _root.IsVisibleChanged += (_, _) => { if (_root.IsVisible) { Adopt(); Refresh(); _poll.Start(); } else _poll.Stop(); };
    }

    /// <summary>Puts the launch options where the 更多设置 switch was.</summary>
    internal static void Install(PageLaunchLeft left)
    {
        var options = new ClassicLaunchOptions();
        left.CheckMoreSettings.Visibility = Visibility.Collapsed;
        Grid.SetRow(options._root, Grid.GetRow(left.CheckMoreSettings));
        Grid.SetColumnSpan(options._root, 5);
        left.PanInput.Children.Add(options._root);
    }

    // The right page is built after the launch column; its rows move over the first time this column shows.
    private void Adopt()
    {
        if (_right is not null || ModMain.FrmLaunchRight is not PageLaunchRight right) return;
        _right = right;
        MyListItem recent = ClassicJavaParts.Take(right.ItemRecentWorld);
        recent.ToolTip = "继续游玩这个世界";
        _recent.Children.Add(recent);
        _recent.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(UIElement.Visibility)) { Source = right.CardRecentWorlds });
        foreach (MyCheckBox check in new[] { right.CheckModDependencies, right.CheckAutoFillDependencies, right.CheckLaunchLog })
            _checks.Children.Add(ClassicJavaParts.Take(check));
    }

    private void Refresh()
    {
        if (_right is null) return;
        bool busy = ModWatcher.HasRunningMinecraft || _right.MoreSettingsLaunchLoading();
        _plus.Visibility = busy ? Visibility.Hidden : Visibility.Visible;
        if (busy && _open) SetOpen(false);
    }

    private void SetOpen(bool open)
    {
        if (_open == open) return;
        if (open) {
            ModAnimation.AniControlEnabled++;
            try { SettingService.RefreshSettings(_checks); }
            finally { ModAnimation.AniControlEnabled--; }
        }
        _open = open;
        AutomationProperties.SetName(_plus, open ? "收起启动选项" : "启动选项");
        bool animate = ModAnimation.AniControlEnabled == 0 && SystemParameters.ClientAreaAnimation && _root.IsLoaded;
        var duration = new Duration(TimeSpan.FromMilliseconds(animate ? (open ? 240 : 170) : 0));
        IEasingFunction ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        if (open) _card.Visibility = Visibility.Visible;
        var unfold = new DoubleAnimation(open ? 1 : 0, duration) { EasingFunction = ease };
        if (!open) unfold.Completed += (_, _) => { if (!_open) _card.Visibility = Visibility.Collapsed; };
        _unfold.BeginAnimation(ScaleTransform.ScaleYProperty, unfold);
        _card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(open ? 1 : 0, duration) { EasingFunction = ease });
        _plusTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 45 : 0, duration) { EasingFunction = ease });
    }
}
