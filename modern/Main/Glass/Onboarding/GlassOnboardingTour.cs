// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Kit = PCL.OnboardingKit;
using Path = System.Windows.Shapes.Path;

namespace PCL;

// Step 3, the tour: the real pages, one stop at a time. The window dims; a spotlight opens round the part being
// explained, framed by four breathing corner brackets, and glides from stop to stop following the page as it moves.
// A frosted card beside it (the interface behind it, blurred) says what it is, joined to the spotlight by a fine line.
// Step 4, the farewell: a frosted greeting with the player's name, then the main interface.
internal sealed partial class GlassOnboardingFlow
{
    // Keep saved IDs stable when inserting a stop so an unfinished tour resumes at the same control.
    private sealed record Stop(int SavedIndex, FormMain.PageType Page, Func<FrameworkElement?> Target, string Glyph, string Title, string Text);

    private Stop[]? _stops;
    private Stop[] Stops => _stops ??= new Stop[] {
        new(0, FormMain.PageType.Launch, () => _view.PrimaryCard, "M8,5 L19,12 L8,19 Z", "主页", "这里是当前的实例。点「启动游戏」就能开玩，启动的进度也会显示在这里。"),
        new(8, FormMain.PageType.Launch, () => _view.ExpandButton, "M12,4 V20 M4,12 H20", "更多启动选项", "游戏启动前，点主页右上角的「＋」展开启动选项。你可以在这里检查模组依赖，也可以开启自动补全依赖。"),
        new(1, FormMain.PageType.Launch, () => _view.SelectInstanceButton, "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z", "切换实例", "在这里挑选或管理实例；右边的齿轮是这个实例自己的设置。"),
        new(2, FormMain.PageType.Launch, () => _view.HomeIdentityElement, OfflineGlyph, "你的账号", "头像、名字和登录方式都在这里，点它可以管理账号、皮肤和披风。"),
        new(3, FormMain.PageType.Download, () => _view.NavDownload, "M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "下载", "资源中心：游戏版本、模组、整合包、资源包和光影，都在这里搜索和安装。"),
        new(4, FormMain.PageType.Favorites, () => _view.NavFavorites, "M12,20 C5,15 3,11 3,8 A4.5,4.5 0 0 1 12,6 A4.5,4.5 0 0 1 21,8 C21,11 19,15 12,20 Z", "收藏", "喜欢的模组和资源收藏起来，下次一下就能找到。"),
        new(5, FormMain.PageType.Link, () => _view.NavLink, "M10,14 L14,10 M8.5,11.5 L6.5,13.5 A3.2,3.2 0 0 0 11,18 L13,16 M15.5,12.5 L17.5,10.5 A3.2,3.2 0 0 0 13,6 L11,8", "联机", "陶瓦联机：创建或加入房间，和朋友一起玩。"),
        new(6, FormMain.PageType.Setup, () => _view.NavSettings, "M12,9 A3,3 0 1 1 11.99,9 M12,2.5 V5 M12,19 V21.5 M2.5,12 H5 M19,12 H21.5 M5.3,5.3 L7,7 M17,17 L18.7,18.7 M5.3,18.7 L7,17 M17,7 L18.7,5.3", "设置", "启动、Java、个性化和更新，启动器的设置都在这里。"),
        new(7, FormMain.PageType.Other, () => _view.NavOther, "M6,12 H6.01 M12,12 H12.01 M18,12 H18.01", "更多", "帮助文档、关于和一些实用小工具。")
    };

    private Grid? _tourLayer;
    private Path? _scrim, _brackets, _connector;
    private Border? _card;
    private Canvas? _cardHost;
    private TextBlock? _cardCount, _cardTitle, _cardText;
    private Border? _cardBadge;
    private Path? _cardGlyph;
    private StackPanel? _cardDots;
    private Button? _cardBack, _cardNext;
    private int _stop;
    private Rect _hole = Rect.Empty;
    private Point _cardAt = new(double.NaN, double.NaN);
    private TimeSpan? _lastFrame;
    private double _clock;
    private GlassPageResources? _tourResources;
    private readonly List<(FrameworkElement Host, VisualBrush Brush)> _frosts = new();

    private void StartTour(int index)
    {
        EnsureTourLayer();
        int position = Array.FindIndex(Stops, stop => stop.SavedIndex == index);
        ShowStop(position >= 0 ? position : Math.Clamp(index, 0, Stops.Length - 1));
    }

    private void ShowStop(int index)
    {
        Stop[] stops = Stops;
        if (index >= stops.Length) { Save(OnboardingStep.Farewell); ShowFarewell(); return; }
        _stop = Math.Max(0, index);
        Stop stop = stops[_stop];
        Save(OnboardingStep.Tour, stop.SavedIndex);
        try { _owner.PageChange(stop.Page, FormMain.PageSubType.Default); }
        catch (Exception error) { Logger.Warn(error, "新手引导切换页面失败"); }
        _cardCount!.Text = $"熟悉界面 · {_stop + 1} / {stops.Length}";
        _cardTitle!.Text = stop.Title;
        _cardText!.Text = stop.Text;
        _cardGlyph!.Data = Geometry.Parse(stop.Glyph);
        _cardGlyph.StrokeThickness = stop.Title == "更多" ? 3.2 : 1.9;
        _cardBack!.Visibility = _stop == 0 ? Visibility.Collapsed : Visibility.Visible;
        Kit.Relabel(_cardNext!, _stop == stops.Length - 1 ? "完成" : "下一步");
        PaintDots();
        AutomationProperties.SetName(_card!, stop.Title + "：" + stop.Text);
        foreach (FrameworkElement part in new FrameworkElement[] { _cardBadge!, _cardTitle, _cardText })
            Kit.Rise(part, 8, 260, part == _cardBadge ? 0 : part == _cardTitle ? 40 : 80);
        _tourLayer!.Focus();
    }

    // The dots under the text: the current stop a long accent pill, the stops behind solid, the rest faint.
    private void PaintDots()
    {
        if (_cardDots is null) return;
        for (int index = 0; index < _cardDots.Children.Count; index++)
        {
            if (_cardDots.Children[index] is not Border dot) continue;
            bool current = index == _stop;
            dot.SetResourceReference(Border.BackgroundProperty, current ? "GlassPresentationAccent" : index < _stop ? "GlassPresentationText" : "GlassPresentationTrack");
            dot.Opacity = current ? 1 : index < _stop ? .45 : 1;
            double width = current ? 20 : 6;
            if (MotionPreferences.AllowsAnimation) dot.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else dot.Width = width;
        }
    }

    private void EnsureTourLayer()
    {
        if (_tourLayer is not null) return;
        _tourLayer = new Grid { Focusable = true, FocusVisualStyle = null };
        Grid.SetColumnSpan(_tourLayer, 99);
        Grid.SetRowSpan(_tourLayer, 99);
        Panel.SetZIndex(_tourLayer, 900);
        _tourLayer.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _tourResources = new GlassPageResources(_tourLayer, _view); // its palette is applied once the layer is in the window
        _scrim = new Path { Fill = new SolidColorBrush(Color.FromArgb(150, 6, 6, 10)) };
        _brackets = new Path { StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = .6, Color = Colors.White } };
        // The frame and the line lie on the dimmed window in both themes, so they are drawn light.
        var light = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
        light.Freeze();
        _brackets.Stroke = light;
        _connector = new Path { StrokeThickness = 1.4, IsHitTestVisible = false, Opacity = .85, Stroke = light, Fill = light };
        _cardHost = new Canvas();
        _card = BuildCard();
        _cardHost.Children.Add(_card);
        _tourLayer.Children.Add(_scrim);
        _tourLayer.Children.Add(_brackets);
        _tourLayer.Children.Add(_connector);
        _tourLayer.Children.Add(_cardHost);
        _tourLayer.KeyDown += (_, e) =>
        {
            if (_farewell is not null) return;
            if (e.Key is Key.Right or Key.Enter or Key.Space) { e.Handled = true; ShowStop(_stop + 1); }
            else if (e.Key == Key.Left && _stop > 0) { e.Handled = true; ShowStop(_stop - 1); }
            else if (e.Key == Key.Escape) { e.Handled = true; Save(OnboardingStep.Farewell); ShowFarewell(); }
        };
        _view.ShellRoot.Children.Add(_tourLayer);
        _tourResources.ApplyPalette();
        _tourLayer.Opacity = 0;
        Fade(_tourLayer, 1, 300, null);
        CompositionTarget.Rendering += OnTourFrame;
    }

    // A frosted surface: the interface behind it, blurred, under a translucent card tint, with rounded corners.
    private Grid Frosted(UIElement content, double radius, double width)
    {
        var brush = new VisualBrush(_view.WorkspaceGrid) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        var sample = new Rectangle { Fill = brush, Margin = new Thickness(-28), IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 32, RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian } };
        var tint = new Border { CornerRadius = new CornerRadius(radius), Opacity = .78, IsHitTestVisible = false };
        tint.SetResourceReference(Border.BackgroundProperty, "GlassCardBrush");
        var edge = new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), IsHitTestVisible = false };
        edge.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        var surface = new Grid { Width = width, Children = { sample, tint, content, edge } };
        surface.SizeChanged += (_, args) => surface.Clip = new RectangleGeometry(new Rect(args.NewSize), radius, radius);
        _frosts.Add((surface, brush));
        return surface;
    }

    private Border BuildCard()
    {
        _cardCount = TourText("", 11.5, FontWeights.SemiBold, "GlassPresentationAccent");
        _cardTitle = TourText("", 19, FontWeights.SemiBold, "GlassPresentationText");
        _cardTitle.Margin = new Thickness(0, 2, 0, 0);
        if (_view.TryFindResource("GlassDisplayFont") is FontFamily display) _cardTitle.FontFamily = display;
        _cardGlyph = new Path { Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 1.9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        _cardGlyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
        _cardBadge = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Child = _cardGlyph, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        _cardBadge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        var head = new DockPanel { Children = { _cardBadge, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _cardCount, _cardTitle } } } };
        DockPanel.SetDock(_cardBadge, Dock.Left);
        _cardText = TourText("", 13.5, FontWeights.Normal, "GlassPresentationText");
        _cardText.Margin = new Thickness(0, 14, 0, 0);
        _cardText.LineHeight = 21;
        _cardText.Opacity = .9;
        _cardDots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        for (int index = 0; index < Stops.Length; index++)
            _cardDots.Children.Add(new Border { Height = 6, Width = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0) });
        Button finish = Kit.Button("结束引导", Kit.Kind.Quiet, () => { Save(OnboardingStep.Farewell); ShowFarewell(); });
        finish.Height = 34;
        _cardBack = Kit.Button("上一步", Kit.Kind.Secondary, () => ShowStop(_stop - 1));
        _cardBack.Height = 34; _cardBack.MinWidth = 0; _cardBack.Margin = new Thickness(0, 0, 8, 0);
        _cardNext = Kit.Button("下一步", Kit.Kind.Primary, () => ShowStop(_stop + 1));
        _cardNext.Height = 34; _cardNext.MinWidth = 0;
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(finish, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _cardBack, _cardNext } };
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(finish);
        footer.Children.Add(right);
        var content = new StackPanel { Margin = new Thickness(20, 18, 20, 16), Children = { head, _cardText, _cardDots, footer } };
        var card = new Border { RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform(1, 1),
            Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 10, Opacity = .38, Color = Colors.Black },
            Child = Frosted(content, 20, 350) };
        return card;
    }

    // Every frame: follow the current target (pages move while they change), glide the spotlight, its frame, the line
    // and the card, and refresh what the frosted surfaces show behind them.
    private void OnTourFrame(object? sender, EventArgs args)
    {
        if (_tourLayer is null || _scrim is null || _brackets is null || _connector is null || _card is null) return;
        double width = _tourLayer.ActualWidth, height = _tourLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;
        double step = 1 / 60d;
        if (args is RenderingEventArgs frame)
        {
            if (_lastFrame == frame.RenderingTime) return;
            if (_lastFrame is { } last) step = Math.Clamp((frame.RenderingTime - last).TotalSeconds, 0, .05);
            _lastFrame = frame.RenderingTime;
        }
        _clock += step;
        Rect target = Rect.Empty;
        if (_farewell is null && _stop < Stops.Length && Stops[_stop].Target() is { IsVisible: true, ActualWidth: > 0 } element)
        {
            try
            {
                target = element.TransformToVisual(_tourLayer).TransformBounds(new Rect(element.RenderSize));
                target.Inflate(8, 8);
            }
            catch (InvalidOperationException) { target = Rect.Empty; }
        }
        double ease = MotionPreferences.AllowsAnimation ? 1 - Math.Exp(-step * 11) : 1;
        if (target.IsEmpty) _hole = Rect.Empty;
        else if (_hole.IsEmpty) _hole = new Rect(target.X + target.Width / 2, target.Y + target.Height / 2, 0, 0);
        if (!target.IsEmpty)
            _hole = new Rect(Lerp(_hole.X, target.X, ease), Lerp(_hole.Y, target.Y, ease), Lerp(_hole.Width, target.Width, ease), Lerp(_hole.Height, target.Height, ease));
        bool spot = !_hole.IsEmpty && _hole.Width >= 1;
        Geometry outside = new RectangleGeometry(new Rect(0, 0, width, height));
        _scrim.Data = spot ? new CombinedGeometry(GeometryCombineMode.Exclude, outside, new RectangleGeometry(_hole, 14, 14)) : outside;
        _brackets.Visibility = _connector.Visibility = spot && _farewell is null ? Visibility.Visible : Visibility.Collapsed;
        if (spot) _brackets.Data = Brackets(_hole, 5 + 2.5 * Math.Sin(_clock * 2.4));
        UpdateFrosts();
        if (_farewell is not null) { CentreFarewell(width, height); return; }

        // The card sits beside the spotlight: to its right when there is room, else to its left, else below it.
        Size card = new(_card.ActualWidth > 0 ? _card.ActualWidth : 350, _card.ActualHeight > 0 ? _card.ActualHeight : 200);
        Point goal;
        int side; // 0 right of the spotlight, 1 left of it, 2 below it, 3 no spotlight
        if (!spot) { goal = new Point((width - card.Width) / 2, (height - card.Height) / 2); side = 3; }
        else if (_hole.Right + 34 + card.Width <= width - 16) { goal = new Point(_hole.Right + 34, _hole.Top + _hole.Height / 2 - card.Height / 2); side = 0; }
        else if (_hole.Left - 34 - card.Width >= 16) { goal = new Point(_hole.Left - 34 - card.Width, _hole.Top + _hole.Height / 2 - card.Height / 2); side = 1; }
        else { goal = new Point(_hole.Left, _hole.Bottom + 30); side = 2; }
        goal = new Point(Math.Clamp(goal.X, 16, Math.Max(16, width - card.Width - 16)), Math.Clamp(goal.Y, 16, Math.Max(16, height - card.Height - 16)));
        _cardAt = double.IsNaN(_cardAt.X) ? goal : new Point(Lerp(_cardAt.X, goal.X, ease), Lerp(_cardAt.Y, goal.Y, ease));
        Canvas.SetLeft(_card, _cardAt.X);
        Canvas.SetTop(_card, _cardAt.Y);
        if (spot && side < 3) _connector.Data = Connector(side, new Rect(_cardAt, card), _hole);
    }

    // The greeting sits in the middle of the main interface (the body), not of the whole window with its rail space.
    private void CentreFarewell(double width, double height)
    {
        if (_farewell is null || _tourLayer is null) return;
        Rect area = new(0, 0, width, height);
        try { if (_view.BodyFrame.ActualWidth > 0) area = _view.BodyFrame.TransformToVisual(_tourLayer).TransformBounds(new Rect(_view.BodyFrame.RenderSize)); }
        catch (InvalidOperationException) { }
        double cardWidth = _farewell.ActualWidth > 0 ? _farewell.ActualWidth : 440, cardHeight = _farewell.ActualHeight > 0 ? _farewell.ActualHeight : 320;
        Canvas.SetLeft(_farewell, Math.Max(16, area.Left + (area.Width - cardWidth) / 2));
        Canvas.SetTop(_farewell, Math.Max(16, area.Top + (area.Height - cardHeight) / 2));
    }

    // Four corner brackets just outside the spotlight, a little apart from it.
    private static Geometry Brackets(Rect hole, double gap)
    {
        Rect frame = hole;
        frame.Inflate(gap, gap);
        double arm = Math.Min(16, Math.Min(frame.Width, frame.Height) / 3);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            void Corner(Point corner, double dx, double dy)
            {
                context.BeginFigure(new Point(corner.X + dx * arm, corner.Y), false, false);
                context.LineTo(corner, true, true);
                context.LineTo(new Point(corner.X, corner.Y + dy * arm), true, true);
            }
            Corner(frame.TopLeft, 1, 1);
            Corner(frame.TopRight, -1, 1);
            Corner(frame.BottomLeft, 1, -1);
            Corner(frame.BottomRight, -1, -1);
        }
        geometry.Freeze();
        return geometry;
    }

    // A fine line from the card's near edge to the spotlight's frame, ending in a small dot.
    private static Geometry Connector(int side, Rect card, Rect hole)
    {
        // The animated spotlight grows from zero, so its two corner insets can overlap.
        static double EdgePoint(double preferred, double start, double length) =>
            length <= 20 ? start + length / 2 : Math.Clamp(preferred, start + 10, start + length - 10);
        Point from, to;
        if (side == 2)
        {
            double x = EdgePoint(card.Left + 30, hole.Left, hole.Width);
            from = new Point(x, card.Top);
            to = new Point(x, hole.Bottom + 10);
        }
        else
        {
            double y = EdgePoint(card.Top + 32, hole.Top, hole.Height);
            from = new Point(side == 0 ? card.Left : card.Right, y);
            to = new Point(side == 0 ? hole.Right + 10 : hole.Left - 10, y);
        }
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(from, to));
        group.Children.Add(new EllipseGeometry(to, 3, 3));
        group.Freeze();
        return group;
    }

    // Each frosted surface shows the part of the interface right behind it (with room for the blur's edge).
    private void UpdateFrosts()
    {
        foreach (var (host, brush) in _frosts)
        {
            if (!host.IsVisible || host.ActualWidth <= 0) continue;
            try
            {
                Rect behind = host.TransformToVisual(_view.WorkspaceGrid).TransformBounds(new Rect(host.RenderSize));
                behind.Inflate(28, 28);
                brush.Viewbox = behind;
            }
            catch (InvalidOperationException) { }
        }
    }

    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;

    // ---------- Step 4: the greeting ----------

    private Border? _farewell;

    private void ShowFarewell()
    {
        EnsureTourLayer();
        _owner.PageChange(FormMain.PageType.Launch, FormMain.PageSubType.Default);
        _card!.Visibility = Visibility.Collapsed;
        _hole = Rect.Empty;
        OnboardingAccount account = SafeAccount();
        int hour = DateTime.Now.Hour;
        string greeting = hour < 5 ? "夜深了" : hour < 11 ? "早上好" : hour < 13 ? "中午好" : hour < 18 ? "下午好" : "晚上好";
        string name = account.SignedIn && !string.IsNullOrWhiteSpace(account.Name) ? account.Name : "";
        var head = new Image { Source = account.Avatar, Width = 72, Height = 72, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 0, 20),
            Visibility = account.Avatar is null ? Visibility.Collapsed : Visibility.Visible, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(head, BitmapScalingMode.NearestNeighbor);
        var title = TourText(name.Length == 0 ? greeting + "！" : $"{greeting}，{name}！", 28, FontWeights.SemiBold, "GlassPresentationText");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        if (_view.TryFindResource("GlassDisplayFont") is FontFamily display) title.FontFamily = display;
        var line = TourText("一切准备就绪，祝你玩得开心。\n之后想调整什么，都可以在「设置」里找到。", 14, FontWeights.Normal, "GlassPresentationSecondary");
        line.HorizontalAlignment = HorizontalAlignment.Center;
        line.TextAlignment = TextAlignment.Center;
        line.Margin = new Thickness(0, 10, 0, 26);
        Button enter = Kit.Button("进入主界面", Kit.Kind.Primary, Complete);
        enter.Height = 42;
        enter.HorizontalAlignment = HorizontalAlignment.Center;
        var content = new StackPanel { Margin = new Thickness(30, 32, 30, 28), Children = { head, title, line, enter } };
        _farewell = new Border {
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform(1, 1),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = .4, Color = Colors.Black },
            Child = Frosted(content, 24, 440) };
        AutomationProperties.SetName(_farewell, title.Text);
        _cardHost!.Children.Add(_farewell); // placed in the middle of the main interface every frame (see OnTourFrame)
        Pop(_farewell);
        Kit.Stagger(new FrameworkElement[] { head, title, line, enter }, 120, 70);
        enter.Focus();
    }

    private void Complete()
    {
        Save(OnboardingStep.Completed);
        Logger.Info("新手引导已完成");
        _owner.PageChange(FormMain.PageType.Launch, FormMain.PageSubType.Default);
        if (_tourLayer is { } layer) { layer.IsHitTestVisible = false; Fade(layer, 0, 320, End); }
        else End();
    }

    private void CloseTour()
    {
        CompositionTarget.Rendering -= OnTourFrame;
        if (_tourLayer is not null) _view.ShellRoot.Children.Remove(_tourLayer);
        _tourLayer = null;
        _farewell = null;
        _frosts.Clear();
    }

    // ---------- Building blocks ----------

    private TextBlock TourText(string text, double size, FontWeight weight, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    // A card arriving: a little grow and fade.
    private static void Pop(FrameworkElement element)
    {
        if (!MotionPreferences.AllowsAnimation || element.RenderTransform is not ScaleTransform scale) return;
        var ease = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(.94, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    private static void Fade(UIElement element, double to, int milliseconds, Action? done)
    {
        if (!MotionPreferences.AllowsAnimation) { element.Opacity = to; done?.Invoke(); return; }
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds));
        if (done is not null) fade.Completed += (_, _) => done();
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
