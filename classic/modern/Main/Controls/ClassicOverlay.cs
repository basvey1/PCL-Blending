// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// An in-window modal panel in the classic dialog style (dimmed window, rounded dialog card, accent title rule).
/// It replaces the separate OS windows the classic frontend used to open for workbench features, so they stay
/// inside the launcher's own frame and theme. Message boxes still appear above it.
/// </summary>
internal sealed class ClassicOverlay
{
    private readonly FormMain _owner;
    private readonly Grid _layer;
    private readonly Border _card;
    private readonly FrameworkElement _content;
    private readonly Action? _closed;
    private IInputElement? _restoreFocus;
    private bool _closing;

    private ClassicOverlay(FormMain owner, string? title, FrameworkElement content, bool fill, bool closeButton, Action? closed)
    {
        _owner = owner; _content = content; _closed = closed;
        _layer = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), Opacity = 0 };
        Grid.SetRowSpan(_layer, 2);
        KeyboardNavigation.SetTabNavigation(_layer, KeyboardNavigationMode.Cycle);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = fill ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (!string.IsNullOrEmpty(title)) {
            var heading = new TextBlock { Text = title, FontSize = 20, Margin = new Thickness(4, 0, 0, 8) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2");
            var rule = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -6) };
            rule.SetResourceReference(Shape.FillProperty, "ColorBrush2");
            body.Children.Add(new Grid { Margin = new Thickness(0, 0, 0, 16), Children = { heading, rule } });
        }
        Grid.SetRow(content, 1);
        body.Children.Add(content);
        if (closeButton) {
            var close = new MyButton { Text = "关闭", Height = 35, MinWidth = 100, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 16, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (_, _) => Close();
            Grid.SetRow(close, 2);
            body.Children.Add(close);
        }

        _card = new Border {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(22), Margin = new Thickness(25), Child = body,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform(.96, .96),
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = .45, RenderingBias = RenderingBias.Performance }
        };
        _card.SetResourceReference(Border.BackgroundProperty, "ColorBrushDialog");
        if (fill) {
            // Large viewers take most of the window and follow its size.
            _card.Width = Math.Min(1000, Math.Max(480, owner.PanForm.ActualWidth - 50));
            _card.Height = Math.Min(720, Math.Max(360, owner.PanForm.ActualHeight - 50));
            owner.PanForm.SizeChanged += FitToWindow;
        } else {
            _card.MaxWidth = Math.Max(420, owner.PanForm.ActualWidth - 80);
            _card.MaxHeight = Math.Max(300, owner.PanForm.ActualHeight - 80);
            _card.MinWidth = 400;
        }
        _layer.Children.Add(_card);
        _layer.MouseLeftButtonDown += (_, args) => args.Handled = true;
        _layer.PreviewKeyDown += (_, args) => {
            if (args.Key != Key.Escape || args.Handled) return;
            args.Handled = true;
            Close();
        };
    }

    /// <summary>Shows <paramref name="content"/> in a classic dialog card. Disposable content is disposed on close.</summary>
    internal static ClassicOverlay Show(FormMain owner, string? title, FrameworkElement content, bool fill, bool closeButton = false, Action? closed = null)
    {
        var overlay = new ClassicOverlay(owner, title, content, fill, closeButton, closed);
        overlay.Open();
        return overlay;
    }

    private void Open()
    {
        // Above the pages and title bar, below the message-box layer so prompts from the content stay on top.
        int index = _owner.PanForm.Children.IndexOf(_owner.PanMsg);
        _owner.PanForm.Children.Insert(index < 0 ? _owner.PanForm.Children.Count : index, _layer);
        _restoreFocus = Keyboard.FocusedElement;
        Animate(1, null);
        _layer.Dispatcher.BeginInvoke(new Action(() => _content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    internal void Close()
    {
        if (_closing) return;
        _closing = true;
        _owner.PanForm.SizeChanged -= FitToWindow;
        _layer.IsHitTestVisible = false;
        Animate(0, () => {
            _owner.PanForm.Children.Remove(_layer);
            (_content as IDisposable)?.Dispose();
            if (_restoreFocus is UIElement { IsVisible: true } previous) previous.Focus();
            _closed?.Invoke();
        });
    }

    private void FitToWindow(object sender, SizeChangedEventArgs args)
    {
        _card.Width = Math.Min(1000, Math.Max(480, args.NewSize.Width - 50));
        _card.Height = Math.Min(720, Math.Max(360, args.NewSize.Height - 50));
    }

    private void Animate(double to, Action? completed)
    {
        bool animate = ModAnimation.AniControlEnabled == 0 && SystemParameters.ClientAreaAnimation;
        var duration = new Duration(TimeSpan.FromMilliseconds(animate ? (to > 0 ? 180 : 130) : 0));
        IEasingFunction ease = new CubicEase { EasingMode = to > 0 ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = new DoubleAnimation(to, duration) { EasingFunction = ease };
        if (completed is not null) fade.Completed += (_, _) => completed();
        _layer.BeginAnimation(UIElement.OpacityProperty, fade);
        var scale = new DoubleAnimation(to > 0 ? 1 : .97, duration) { EasingFunction = ease };
        var transform = (ScaleTransform)_card.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
    }

    /// <summary>Opens the 3D schematic viewer inside the classic window; its details open as a nested dialog.</summary>
    internal static void ShowSchematic(FormMain owner, PCLCS.InstanceResourceEntryData entry,
        Func<CancellationToken, Task<SchematicKit.SchematicSession>> load)
    {
        ClassicOverlay? overlay = null;
        var host = new Grid();
        ClassicGlassBridge.Apply(host);
        FrameworkElement preview = PCLLF.Classic.ClassicFrontend.CreateSchematicPreview(entry, load, () => overlay?.Close(),
            makeDetails => Show(owner, "投影详情", Bridged(makeDetails()), fill: false, closeButton: true));
        // The preview writes the workbench palette into its own resources when it loads, so the classic one goes onto it
        // directly. The dialog's padding already frames it.
        ClassicGlassBridge.Adopt(preview);
        preview.Margin = new Thickness(0);
        host.Children.Add(preview);
        overlay = Show(owner, null, new DisposingHost(host, preview as IDisposable), fill: true);
    }

    private static FrameworkElement Bridged(FrameworkElement content)
    {
        var host = new Grid { Children = { content } };
        ClassicGlassBridge.Apply(host);
        return new DisposingHost(host, content as IDisposable);
    }

    /// <summary>Carries the disposable workbench view so closing the overlay releases it.</summary>
    private sealed class DisposingHost : Decorator, IDisposable
    {
        private readonly IDisposable? _owned;
        internal DisposingHost(UIElement child, IDisposable? owned) { Child = child; _owned = owned; }
        public void Dispose() => _owned?.Dispose();
    }
}
