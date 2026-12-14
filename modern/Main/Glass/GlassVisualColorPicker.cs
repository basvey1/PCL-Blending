// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>
/// A visual colour picker: a saturation (left to right) and brightness (top to bottom) plane in the current hue, and a
/// hue bar under it. The marker is a ring filled with the picked colour that grows a little while it is dragged.
/// <see cref="ColorChanged"/> reports every change made by the user (for a live preview); <see cref="Committed"/>
/// reports the end of a gesture (the pointer released on the plane or the hue bar).
/// </summary>
internal sealed class GlassVisualColorPicker : StackPanel
{
    private const double MarkerRadius = 11, PlaneRadius = 12;
    private static readonly Brush SaturationGradient = Gradient(Colors.White, Colors.Transparent, new Point(1, 0));
    private static readonly Brush BrightnessGradient = Gradient(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0, 1));
    private readonly SolidColorBrush _hueFill = new(Colors.Red);
    private readonly SolidColorBrush _markerFill = new(Colors.Red);
    private readonly TranslateTransform _markerPosition = new();
    private readonly ScaleTransform _markerScale = new(1, 1);
    private readonly Grid _plane = new() { Height = 156, Cursor = Cursors.Cross, Focusable = true };
    private readonly TrackDragSlider _hue;
    private double _saturation = 1, _brightness = 1;
    private bool _settingColor;

    internal Color SelectedColor { get; private set; } = Colors.Red;
    /// <summary>Every change made by the user, as it happens.</summary>
    internal event Action<Color>? ColorChanged;
    /// <summary>The user has finished a drag or a click.</summary>
    internal event Action? Committed;

    internal GlassVisualColorPicker(GlassPageResources resources)
    {
        // The plane: the hue, washed to white towards the left and darkened to black towards the bottom.
        _plane.Children.Add(Layer(_hueFill));
        _plane.Children.Add(Layer(SaturationGradient));
        _plane.Children.Add(Layer(BrightnessGradient));
        var outline = Layer(Brushes.Transparent);
        outline.BorderThickness = new Thickness(1);
        outline.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        outline.IsHitTestVisible = false;
        _plane.Children.Add(outline);

        // The marker: a white ring with a hairline outline, filled with the picked colour, softly shadowed.
        double size = 2 * MarkerRadius;
        var marker = new Grid {
            Width = size, Height = size, RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = new TransformGroup { Children = { _markerScale, _markerPosition } },
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = .35, Color = Colors.Black },
            Children = {
                new Border { CornerRadius = new CornerRadius(MarkerRadius), Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), BorderThickness = new Thickness(1) },
                new Border { Margin = new Thickness(4), CornerRadius = new CornerRadius(MarkerRadius - 4), Background = _markerFill }
            }
        };
        _plane.Children.Add(new Canvas { IsHitTestVisible = false, Children = { marker } });
        _plane.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        KeyboardNavigation.SetIsTabStop(_plane, true);
        AutomationProperties.SetName(_plane, "饱和度和明度");
        AutomationProperties.SetHelpText(_plane, "拖动选色。左右键调整饱和度，上下键调整明度。");
        _plane.MouseLeftButtonDown += (_, e) =>
        {
            _plane.Focus();
            _plane.CaptureMouse();
            Grab(true);
            SelectPoint(e.GetPosition(_plane));
            e.Handled = true;
        };
        _plane.MouseMove += (_, e) =>
        {
            if (_plane.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                SelectPoint(e.GetPosition(_plane));
        };
        _plane.MouseLeftButtonUp += (_, e) =>
        {
            if (!_plane.IsMouseCaptured) return;
            SelectPoint(e.GetPosition(_plane));
            _plane.ReleaseMouseCapture();
            e.Handled = true;
        };
        _plane.LostMouseCapture += (_, _) => { Grab(false); Committed?.Invoke(); };
        _plane.KeyDown += (_, e) =>
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .08 : .02;
            switch (e.Key)
            {
                case Key.Left:  _saturation = Math.Max(0, _saturation - step); break;
                case Key.Right: _saturation = Math.Min(1, _saturation + step); break;
                case Key.Up:    _brightness = Math.Min(1, _brightness + step); break;
                case Key.Down:  _brightness = Math.Max(0, _brightness - step); break;
                default: return;
            }
            e.Handled = true;
            UpdateColor(interactive: true);
        };
        _plane.SizeChanged += (_, _) => PositionMarker();
        // Room around the plane so the marker stays whole at the edges.
        Children.Add(new Border { Padding = new Thickness(MarkerRadius - 2, MarkerRadius - 2, MarkerRadius - 2, 4), Child = _plane });

        _hue = new TrackDragSlider {
            Style = resources.Style("GlassPresentationHueSlider"), Maximum = 360, SmallChange = 1, LargeChange = 15,
            Margin = new Thickness(MarkerRadius - 12, 6, MarkerRadius - 12, 0)
        };
        AutomationProperties.SetName(_hue, "色相");
        _hue.ValueChanged += (_, _) => { if (!_settingColor) UpdateColor(interactive: true); };
        _hue.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Committed?.Invoke()), true);
        _hue.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => Committed?.Invoke()), true);
        Children.Add(_hue);
    }

    internal void SetColor(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), spread = max - min;
        _saturation = max > 0 ? spread / max : 0;
        _brightness = max;
        if (spread > 0)
        {
            double hue = max == r ? (g - b) / spread : max == g ? (b - r) / spread + 2 : (r - g) / spread + 4;
            _settingColor = true;
            try { _hue.Value = (hue * 60 + 360) % 360; }
            finally { _settingColor = false; }
        }
        UpdateColor(interactive: false);
    }

    private void SelectPoint(Point point)
    {
        if (_plane.ActualWidth <= 0 || _plane.ActualHeight <= 0) return;
        _saturation = Math.Clamp(point.X / _plane.ActualWidth, 0, 1);
        _brightness = Math.Clamp(1 - point.Y / _plane.ActualHeight, 0, 1);
        UpdateColor(interactive: true);
    }

    private void UpdateColor(bool interactive)
    {
        Color hue = FromHsv(_hue.Value, 1, 1);
        if (_hueFill.Color != hue) _hueFill.Color = hue;
        SelectedColor = FromHsv(_hue.Value, _saturation, _brightness);
        _markerFill.Color = SelectedColor;
        PositionMarker();
        if (interactive) ColorChanged?.Invoke(SelectedColor);
    }

    private void PositionMarker()
    {
        _markerPosition.X = _saturation * _plane.ActualWidth - MarkerRadius;
        _markerPosition.Y = (1 - _brightness) * _plane.ActualHeight - MarkerRadius;
    }

    // The marker swells a little while held.
    private void Grab(bool held)
    {
        double scale = held ? 1.18 : 1;
        if (!MotionPreferences.AllowsAnimation) { _markerScale.ScaleX = _markerScale.ScaleY = scale; return; }
        var grow = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        _markerScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _markerScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private static Border Layer(Brush fill) => new() { Background = fill, CornerRadius = new CornerRadius(PlaneRadius) };

    private static Brush Gradient(Color start, Color end, Point direction)
    {
        var gradient = new LinearGradientBrush(start, end, new Point(), direction);
        gradient.Freeze();
        return gradient;
    }

    internal static Color FromHsv(double hue, double saturation, double brightness)
    {
        double angle = hue % 360 / 60, chroma = brightness * saturation;
        double x = chroma * (1 - Math.Abs(angle % 2 - 1)), m = brightness - chroma;
        (double r, double g, double b) = angle switch {
            < 1 => (chroma, x, 0d), < 2 => (x, chroma, 0d), < 3 => (0d, chroma, x),
            < 4 => (0d, x, chroma), < 5 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
        return Color.FromRgb(Channel(r + m), Channel(g + m), Channel(b + m));
    }
}
