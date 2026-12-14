// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>The guide's building blocks: buttons, a sliding segmented switch, an animated content host, notices.</summary>
internal static class OnboardingKit
{
    internal enum Kind { Primary, Secondary, Quiet }

    private static bool Animate => MotionPreferences.AllowsAnimation;
    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    // ---------- Buttons ----------

    private static readonly Dictionary<Kind, ControlTemplate> Templates = new();

    private static ControlTemplate Template(Kind kind)
    {
        if (Templates.TryGetValue(kind, out ControlTemplate? cached)) return cached;
        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(20));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(kind == Kind.Quiet ? 0 : 1));
        surface.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        surface.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        surface.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        // The application-wide TextBlock style overrides inherited ink on a generated string presenter.
        var label = new FrameworkElementFactory(typeof(TextBlock), "Label");
        label.SetValue(TextBlock.TextProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
        label.SetValue(TextBlock.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        label.SetValue(TextBlock.FontFamilyProperty, new TemplateBindingExtension(Control.FontFamilyProperty));
        label.SetValue(TextBlock.FontSizeProperty, new TemplateBindingExtension(Control.FontSizeProperty));
        label.SetValue(TextBlock.FontWeightProperty, new TemplateBindingExtension(Control.FontWeightProperty));
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        surface.AppendChild(label);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = surface };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        if (kind == Kind.Quiet) hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("GlassPresentationHover"), "Surface"));
        else hover.Setters.Add(new Setter(UIElement.OpacityProperty, .9, "Surface"));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        if (kind != Kind.Quiet) {
            disabled.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("GlassPresentationField"), "Surface"));
            disabled.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("GlassPresentationControlStroke"), "Surface"));
        }
        disabled.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("GlassPresentationSecondary"), "Label"));
        disabled.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Arrow));
        template.Triggers.Add(hover);
        template.Triggers.Add(disabled);
        Templates[kind] = template;
        return template;
    }

    /// <summary>A button whose label always fits: padded round ends, a press that gives a little.</summary>
    internal static Button Button(string text, Kind kind, Action? click = null)
    {
        var scale = new ScaleTransform(1, 1);
        var button = new Button {
            Template = Template(kind), Content = text, Height = 40, MinWidth = kind == Kind.Quiet ? 0 : 92,
            Padding = new Thickness(kind == Kind.Quiet ? 14 : 22, 0, kind == Kind.Quiet ? 14 : 22, 0),
            FontSize = 14, FontWeight = kind == Kind.Quiet ? FontWeights.Normal : FontWeights.SemiBold, Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = scale
        };
        button.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "GlassPresentationFocus");
        button.SetResourceReference(Control.FontFamilyProperty, "GlassPresentationFont");
        switch (kind)
        {
            case Kind.Primary:
                button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationAccent");
                button.SetResourceReference(Control.BorderBrushProperty, "GlassPresentationAccentStroke");
                button.SetResourceReference(Control.ForegroundProperty, "GlassPresentationOnAccent");
                break;
            case Kind.Secondary:
                button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationPrimaryFill");
                button.SetResourceReference(Control.BorderBrushProperty, "GlassPresentationPrimaryEdge");
                button.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
                break;
            default:
                button.Background = Brushes.Transparent;
                button.SetResourceReference(Control.ForegroundProperty, "GlassPresentationSecondary");
                break;
        }
        void Press(double to)
        {
            if (!Animate) { scale.ScaleX = scale.ScaleY = 1; return; }
            var motion = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to < 1 ? 90 : 220)) { EasingFunction = to < 1 ? Out : new BackEase { Amplitude = .5, EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
        }
        button.PreviewMouseLeftButtonDown += (_, _) => Press(.95);
        button.PreviewMouseLeftButtonUp += (_, _) => Press(1);
        button.MouseLeave += (_, _) => Press(1);
        if (click is not null) button.Click += (_, _) => click();
        AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>Changes a button's label (and its accessible name).</summary>
    internal static void Relabel(Button button, string text)
    {
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }

    // ---------- Segmented switch ----------

    /// <summary>A row of options with a highlight that glides to the chosen one.</summary>
    internal sealed class Segmented : Border
    {
        private readonly UniformGrid _cells = new() { Rows = 1 };
        private readonly Border _thumb = new() { CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, BorderThickness = new Thickness(1) };
        private readonly TranslateTransform _shift = new();
        private readonly List<TextBlock> _labels = new();
        internal int Selected { get; private set; } = -1;
        internal event Action<int>? Changed;

        internal Segmented(params string[] options)
        {
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(3);
            BorderThickness = new Thickness(1);
            HorizontalAlignment = HorizontalAlignment.Left;
            SetResourceReference(BackgroundProperty, "GlassPresentationField");
            SetResourceReference(BorderBrushProperty, "GlassPresentationControlStroke");
            _thumb.SetResourceReference(BackgroundProperty, "GlassPresentationSelected");
            _thumb.SetResourceReference(BorderBrushProperty, "GlassPresentationControlStroke");
            _thumb.RenderTransform = _shift;
            for (int index = 0; index < options.Length; index++)
            {
                int at = index;
                var label = new TextBlock { Text = options[index], FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
                _labels.Add(label);
                var cell = new Button { Content = label, Template = PlainTemplate, Padding = new Thickness(18, 7, 18, 7), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                cell.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
                AutomationProperties.SetName(cell, options[index]);
                cell.Click += (_, _) => Select(at);
                _cells.Children.Add(cell);
            }
            Child = new Grid { Children = { _thumb, _cells } };
            _cells.SizeChanged += (_, _) => Place(false);
        }

        internal void Select(int index, bool notify = true)
        {
            if (index == Selected) return;
            Selected = index;
            for (int at = 0; at < _labels.Count; at++)
            {
                _labels[at].SetResourceReference(TextBlock.ForegroundProperty, at == index ? "GlassPresentationText" : "GlassPresentationSecondary");
                _labels[at].FontWeight = at == index ? FontWeights.SemiBold : FontWeights.Normal;
            }
            Place(true);
            if (notify) Changed?.Invoke(index);
        }

        private void Place(bool glide)
        {
            double cell = _cells.ActualWidth / Math.Max(1, _cells.Children.Count);
            if (cell <= 0 || Selected < 0) return;
            _thumb.Width = cell;
            _thumb.Height = _cells.ActualHeight;
            double target = Selected * cell;
            if (!glide || !Animate) { _shift.BeginAnimation(TranslateTransform.XProperty, null); _shift.X = target; return; }
            _shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(300)) { EasingFunction = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut } });
        }
    }

    internal static readonly ControlTemplate PlainTemplate = BuildPlain();
    private static ControlTemplate BuildPlain()
    {
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(presenter);
        return new ControlTemplate(typeof(ButtonBase)) { VisualTree = chrome };
    }

    // ---------- Animated content ----------

    /// <summary>
    /// Holds one piece of content at a time. A new one slides in from the side it comes from while the old one slides
    /// out and fades, and the host's height glides between the two, so the page around it moves smoothly.
    /// </summary>
    internal sealed class SwapHost : Grid
    {
        private FrameworkElement? _current;
        internal FrameworkElement? Current => _current;

        internal void Show(FrameworkElement? next, int direction = 1)
        {
            FrameworkElement? old = _current;
            if (ReferenceEquals(old, next)) return;
            double from = ActualHeight;
            _current = next;
            if (next is not null) Children.Add(next);
            if (!Animate || !IsLoaded)
            {
                if (old is not null) Children.Remove(old);
                return;
            }
            if (old is not null)
            {
                old.IsHitTestVisible = false;
                Move(old, 0, -28 * direction, 1, 0, 180, () => Children.Remove(old));
            }
            if (next is not null) Move(next, 34 * direction, 0, 0, 1, 300, null);
            // The height glides from the old content's to the new one's.
            double width = ActualWidth > 0 ? ActualWidth : double.PositiveInfinity;
            double to = 0;
            if (next is not null) { next.Measure(new Size(width, double.PositiveInfinity)); to = next.DesiredSize.Height; }
            if (Math.Abs(to - from) < 1) return;
            var glide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(320)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop };
            BeginAnimation(HeightProperty, glide);
        }
    }

    internal static void Move(FrameworkElement element, double fromX, double toX, double fromOpacity, double toOpacity, int milliseconds, Action? done)
    {
        var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = shift;
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var fade = new DoubleAnimation(fromOpacity, toOpacity, duration) { EasingFunction = Out };
        if (done is not null) fade.Completed += (_, _) => done();
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, toX, duration) { EasingFunction = Out });
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Brings an element in: a small rise with a fade (used for notices and cards that appear).</summary>
    internal static void Rise(FrameworkElement element, double distance = 10, int milliseconds = 280, int delay = 0)
    {
        if (!Animate) { element.Opacity = 1; return; }
        var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = shift;
        var begin = TimeSpan.FromMilliseconds(delay);
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        element.Opacity = 0;
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0, duration) { EasingFunction = Out, BeginTime = begin });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = Out, BeginTime = begin });
    }

    /// <summary>Elements of a page arriving one after another.</summary>
    internal static void Stagger(IEnumerable<FrameworkElement> elements, int start = 60, int step = 55)
    {
        int delay = start;
        foreach (FrameworkElement element in elements) { Rise(element, 12, 320, delay); delay += step; }
    }

    // ---------- Notices ----------

    internal enum Tone { Info, Success, Error, Busy }

    /// <summary>A one-line notice with an icon; <see cref="Set"/> changes it with a small pop.</summary>
    internal sealed class Notice : Border
    {
        private readonly TextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly Path _icon = new() { Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly BlockCurveLoaderHost _spinner = new();

        internal Notice()
        {
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(12, 9, 14, 9);
            Visibility = Visibility.Collapsed;
            HorizontalAlignment = HorizontalAlignment.Left;
            Child = new DockPanel { Children = { _icon, _spinner, _text } };
            DockPanel.SetDock(_icon, Dock.Left);
            DockPanel.SetDock(_spinner, Dock.Left);
        }

        internal void Hide() => Visibility = Visibility.Collapsed;

        internal void Set(Tone tone, string text)
        {
            bool fresh = Visibility != Visibility.Visible;
            Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            _text.Text = text;
            string brush = tone switch { Tone.Success => "GlassPresentationAccent", Tone.Error => "GlassPresentationDanger", _ => "GlassPresentationSecondary" };
            _text.SetResourceReference(TextBlock.ForegroundProperty, tone == Tone.Error ? "GlassPresentationDanger" : "GlassPresentationText");
            _icon.SetResourceReference(Shape.StrokeProperty, brush);
            _icon.Data = Geometry.Parse(tone switch {
                Tone.Success => "M2,8 L6,12 L14,3",
                Tone.Error => "M8,2 V9 M8,13 V13.2",
                _ => "M8,4 V4.2 M8,7 V13"
            });
            _icon.Visibility = tone == Tone.Busy ? Visibility.Collapsed : Visibility.Visible;
            _spinner.Visibility = tone == Tone.Busy ? Visibility.Visible : Visibility.Collapsed;
            _spinner.Active = tone == Tone.Busy;
            SetResourceReference(BackgroundProperty, tone == Tone.Error ? "GlassPresentationField" : "GlassPresentationSelected");
            if (fresh && Visibility == Visibility.Visible) Rise(this, 6, 220);
        }
    }

    /// <summary>The launcher's block loader at notice size.</summary>
    internal sealed class BlockCurveLoaderHost : Grid
    {
        private readonly PCLLF.Wpf.Glass.BlockCurveLoader _loader = new() { Width = 16, Height = 16 };
        internal BlockCurveLoaderHost()
        {
            Margin = new Thickness(0, 0, 10, 0);
            VerticalAlignment = VerticalAlignment.Center;
            _loader.SetResourceReference(PCLLF.Wpf.Glass.BlockCurveLoader.ForegroundProperty, "GlassPresentationText");
            Children.Add(_loader);
        }
        internal bool Active { set => _loader.IsActive = value; }
    }
}
