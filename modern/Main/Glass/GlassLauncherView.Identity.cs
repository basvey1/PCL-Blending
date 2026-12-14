// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

/// <summary>
/// The player on the home page and on the rail: the home sidebar's title shows the account's head, name and sign-in
/// method (the external server's name for external accounts) and opens the account like the rail's avatar; the rail's
/// account label carries the method as a second, smaller line.
/// While a game launches the title glides to the top centre of the sidebar card, above the launch tide, and becomes a
/// floating, non-interactive plate naming the account this game uses (本次游戏使用); afterwards it glides back.
/// </summary>
public partial class GlassLauncherView
{
    private Button? _homeIdentity;
    private Image? _homeAvatar;
    private Border? _homeFallback;
    private TextBlock? _homeName, _homeMethod, _homeCaption;
    private ImageSource? _homePicture;
    private Border? _homePictureFill;
    private RectangleGeometry? _homePictureClip;
    private FrameworkElement? _homeEyebrow;
    private Ellipse? _homeEyebrowDot;
    private readonly TranslateTransform _homeGlide = new();
    private const string LaunchTag = "launch";
    private static readonly Thickness RestingMargin = new(2, 12, 46, 0), LaunchMargin = new(0, 14, 0, 0);

    private Button HomeIdentity => _homeIdentity ??= BuildHomeIdentity();
    /// <summary>The home sidebar's player header (a stop of the first-run tour).</summary>
    internal FrameworkElement HomeIdentityElement => HomeIdentity;

    private void ShowAccountLabel(string name, string method)
    {
        AccountNameText.Inlines.Clear();
        AccountNameText.Inlines.Add(new Run(name));
        if (method.Length > 0)
        {
            AccountNameText.Inlines.Add(new LineBreak());
            AccountNameText.Inlines.Add(new Run(method) { FontSize = 11.5, FontWeight = FontWeights.Normal });
        }
        ApplyAccountCardTone();
    }

    private void ShowHomeIdentity(string name, string method, ImageSource? avatar, bool launching)
    {
        Button identity = HomeIdentity;
        bool wasLaunching = Equals(identity.Tag, LaunchTag), changed = launching != wasLaunching;
        bool animate = changed && !ShouldSnapMotion && MotionPreferences.AllowsAnimation;
        // Where it is on screen now (mid-glide included), before anything about it changes.
        Point? from = animate ? IdentityOrigin(identity) : null;

        _homeName!.Text = name;
        _homeMethod!.Text = method;
        _homeMethod.Visibility = method.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _homeAvatar!.Source = avatar;
        _homeFallback!.Visibility = avatar is null ? Visibility.Visible : Visibility.Collapsed;
        // During a launch the account cannot change: the title only states who plays, and takes no input.
        identity.ToolTip = launching ? null : method.Length == 0 ? name : name + "\n" + method;
        AutomationProperties.SetName(identity, (launching ? "本次游戏使用：" : "当前账户：") + name + (method.Length == 0 ? "" : "，" + method));
        if (!changed) return;

        identity.Tag = launching ? LaunchTag : null;
        identity.IsHitTestVisible = !launching;
        identity.Focusable = !launching;
        identity.Cursor = launching ? null : Cursors.Hand;
        identity.HorizontalAlignment = launching ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        identity.Margin = launching ? LaunchMargin : RestingMargin;
        // The picture fades in with the floating plate (and out with it), never popping in on its own.
        ApplyHomeIdentityPicture(_homePicture, animate);
        _homeEyebrow!.Visibility = launching ? Visibility.Visible : Visibility.Collapsed;
        Breathe(launching && MotionPreferences.AllowsAnimation);

        // The floating plate fades in under the glide (and out on the way back).
        identity.ApplyTemplate();
        if (identity.Template.FindName("Plate", identity) is UIElement plate)
        {
            if (animate) plate.BeginAnimation(OpacityProperty, new DoubleAnimation(launching ? 1 : 0, TimeSpan.FromMilliseconds(launching ? 360 : 220)));
            else { plate.BeginAnimation(OpacityProperty, null); plate.Opacity = launching ? 1 : 0; }
        }
        if (animate && launching)
            _homeEyebrow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(160) });
        Glide(identity, from);
    }

    // FLIP: lay the title out where it now belongs, then start it from where it was and let it travel there.
    private void Glide(FrameworkElement identity, Point? from)
    {
        _homeGlide.BeginAnimation(TranslateTransform.XProperty, null);
        _homeGlide.BeginAnimation(TranslateTransform.YProperty, null);
        _homeGlide.X = _homeGlide.Y = 0;
        if (from is not { } start) return;
        UpdateLayout();
        if (IdentityOrigin(identity) is not { } end) return;
        double dx = start.X - end.X, dy = start.Y - end.Y;
        if (Math.Abs(dx) < .5 && Math.Abs(dy) < .5) return;
        var duration = TimeSpan.FromMilliseconds(560);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .28 };
        _homeGlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, duration) { EasingFunction = ease });
        _homeGlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, duration) { EasingFunction = ease });
    }

    private Point? IdentityOrigin(FrameworkElement identity)
    {
        if (!identity.IsLoaded || !identity.IsVisible || !SecondaryContent.IsAncestorOf(identity)) return null;
        try { return identity.TransformToAncestor(SecondaryContent).Transform(new Point()); }
        catch (InvalidOperationException) { return null; }
    }

    // The launch dot breathes while the game is starting.
    private void Breathe(bool on)
    {
        if (_homeEyebrowDot is null) return;
        _homeEyebrowDot.BeginAnimation(OpacityProperty, on
            ? new DoubleAnimation(1, .25, TimeSpan.FromSeconds(.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null);
    }

    private Button BuildHomeIdentity()
    {
        _homeAvatar = new Image { Stretch = Stretch.UniformToFill, SnapsToDevicePixels = true, UseLayoutRounding = true };
        RenderOptions.SetBitmapScalingMode(_homeAvatar, BitmapScalingMode.NearestNeighbor);
        var glyph = new TextBlock { Text = "?", FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        _homeFallback = new Border { CornerRadius = new CornerRadius(8), Child = glyph };
        _homeFallback.SetResourceReference(Border.BackgroundProperty, "GlassSelectedBrush");
        var head = new Grid { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center,
            Children = { _homeFallback, _homeAvatar } };
        _homeName = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _homeName.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextBrush");
        if (TryFindResource("GlassDisplayFont") is FontFamily display) _homeName.FontFamily = display;
        _homeMethod = new TextBlock { FontSize = 12, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _homeMethod.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");

        // 本次游戏使用, shown only while a game launches: a breathing accent dot and a caption above the name.
        _homeEyebrowDot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(1, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _homeEyebrowDot.SetResourceReference(Shape.FillProperty, "GlassAccentBrush");
        var caption = _homeCaption = new TextBlock { Text = "本次游戏使用", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        _homeEyebrow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3), Visibility = Visibility.Collapsed,
            Children = { _homeEyebrowDot, caption } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0), Children = { _homeEyebrow, _homeName, _homeMethod } };
        var row = new DockPanel { Children = { head, words } };
        DockPanel.SetDock(head, Dock.Left);

        var button = new Button { Template = IdentityTemplate(), Content = row, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = RestingMargin, Focusable = true, Visibility = Visibility.Collapsed,
            RenderTransform = _homeGlide };
        if (TryFindResource("GlassFocusVisual") is Style focus) button.FocusVisualStyle = focus;
        button.Click += (sender, args) => AccountButton_Click(sender, args);
        // Over the whole sidebar card rather than inside its 70 px title row, so the taller launch plate is never cut,
        // and above the launch tide (z 3), whose water rises under it. At rest it sits exactly where the title row puts it.
        Grid.SetRowSpan(button, Math.Max(1, SecondaryContent.RowDefinitions.Count));
        Panel.SetZIndex(button, 4);
        SecondaryContent.Children.Add(button);
        return button;
    }

    /// <summary>
    /// The account's own picture (bound in the account switcher) shows behind the title while the pointer rests on it,
    /// and on the floating plate for as long as a game launches: frosted, shaded towards the words, which turn white
    /// with it. The title keeps its size either way.
    /// </summary>
    private void ApplyHomeIdentityPicture(ImageSource? picture, bool animate = false)
    {
        _homePicture = picture;
        if (_homeIdentity is not { } identity) return;
        identity.ApplyTemplate();
        if (identity.Template.FindName("Picture", identity) is not Grid layer) return;
        if (_homePictureFill is null)
        {
            // Painted with a brush: an Image would ask for the picture's own proportions and stretch the title to the
            // full height of the sidebar card. A brush takes no part in layout, so the title keeps its size.
            _homePictureFill = new Border { Margin = new Thickness(-14),
                Effect = new BlurEffect { Radius = 6, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
                CacheMode = new BitmapCache() };
            RenderOptions.SetBitmapScalingMode(_homePictureFill, BitmapScalingMode.HighQuality);
            var shade = new Border { Background = new LinearGradientBrush(new GradientStopCollection {
                new GradientStop(Color.FromArgb(0xB3, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0x66, 0, 0, 0), .6), new GradientStop(Color.FromArgb(0x33, 0, 0, 0), 1) },
                new Point(0, .5), new Point(1, .5)) };
            layer.Children.Add(_homePictureFill);
            layer.Children.Add(shade);
            layer.Clip = _homePictureClip = new RectangleGeometry { RadiusX = 12, RadiusY = 12 };
            layer.SizeChanged += (_, args) => _homePictureClip.Rect = new Rect(args.NewSize);
            layer.Opacity = 0;
            identity.MouseEnter += (_, _) => ShowHomePicture(true);
            identity.MouseLeave += (_, _) => ShowHomePicture(false);
        }
        _homePictureFill.Background = picture is null ? null : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        layer.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
        ShowHomePicture(identity.IsMouseOver, instant: !animate);
    }

    private void ShowHomePicture(bool hover, bool instant = false)
    {
        if (_homeIdentity is not { } identity || identity.Template?.FindName("Picture", identity) is not Grid layer) return;
        bool launching = Equals(identity.Tag, LaunchTag);
        bool shown = _homePicture is not null && (launching || hover);
        if (_homePictureClip is { } clip) clip.RadiusX = clip.RadiusY = launching ? 16 : 12;
        bool animate = !instant && MotionPreferences.AllowsAnimation;
        // At a launch the picture comes with the plate (same pace); under the pointer it answers quicker.
        TimeSpan duration = TimeSpan.FromMilliseconds(launching ? shown ? 360 : 220 : shown ? 200 : 160);
        if (!animate) { layer.BeginAnimation(OpacityProperty, null); layer.Opacity = shown ? 1 : 0; }
        else layer.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        // The words turn white over the picture and back to the theme's colours without it, at the picture's pace.
        Color soft = Color.FromArgb(0xD9, 255, 255, 255);
        TintHomeWords(_homeName!, shown ? Colors.White : null, "GlassTextBrush", duration, animate);
        TintHomeWords(_homeMethod!, shown ? soft : null, "GlassSecondaryTextBrush", duration, animate);
        TintHomeWords(_homeCaption!, shown ? soft : null, "GlassSecondaryTextBrush", duration, animate);
        _homeName!.Effect = shown
            ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = .5, Color = Colors.Black, RenderingBias = RenderingBias.Performance }
            : null;
    }

    // Moves a word's colour to `colour`, or back to the theme's `resource` (which it then follows again) when null.
    private void TintHomeWords(TextBlock block, Color? colour, string resource, TimeSpan duration, bool animate)
    {
        Color target = colour ?? (TryFindResource(resource) as SolidColorBrush)?.Color ?? Colors.Gray;
        Color from = (block.Foreground as SolidColorBrush)?.Color ?? target;
        if (!animate || from == target)
        {
            if (colour is { } fixedColour) block.Foreground = new SolidColorBrush(fixedColour);
            else block.SetResourceReference(TextBlock.ForegroundProperty, resource);
            return;
        }
        var brush = new SolidColorBrush(from);
        block.Foreground = brush;
        var fade = new ColorAnimation(target, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (colour is null)
            fade.Completed += (_, _) => { if (ReferenceEquals(block.Foreground, brush)) block.SetResourceReference(TextBlock.ForegroundProperty, resource); };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
    }

    // A quiet button at rest (the row lights up under the pointer and gives a little when pressed); while a game
    // launches, a floating plate with a soft shadow and roomier padding.
    private static ControlTemplate IdentityTemplate()
    {
        var root = new FrameworkElementFactory(typeof(Grid), "Root");
        var hover = new FrameworkElementFactory(typeof(Border), "Hover");
        hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var plate = new FrameworkElementFactory(typeof(Border), "Plate");
        plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        plate.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        plate.SetResourceReference(Border.BackgroundProperty, "GlassFloatingBrush");
        plate.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        plate.SetValue(UIElement.OpacityProperty, 0d);
        plate.SetValue(UIElement.IsHitTestVisibleProperty, false);
        var shadow = new DropShadowEffect { Color = Colors.Black, Opacity = .26, BlurRadius = 22, ShadowDepth = 4, Direction = 270 };
        shadow.Freeze();
        plate.SetValue(UIElement.EffectProperty, shadow);
        // The account's picture, filled in from code (ApplyHomeIdentityPicture); collapsed without one.
        var picture = new FrameworkElementFactory(typeof(Grid), "Picture");
        picture.SetValue(UIElement.IsHitTestVisibleProperty, false);
        picture.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "Presenter");
        presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 5, 10, 5));
        root.AppendChild(hover);
        root.AppendChild(plate);
        root.AppendChild(picture);
        root.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("GlassSelectedBrush"), "Hover"));
        var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(OpacityProperty, .8, "Root"));
        var launch = new Trigger { Property = TagProperty, Value = LaunchTag };
        launch.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(12, 10, 22, 10), "Presenter"));
        template.Triggers.Add(over);
        template.Triggers.Add(press);
        template.Triggers.Add(launch);
        return template;
    }
}
