// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// A call-to-action strip for the one thing on a resource page that needs attention: available updates. It names the
/// count, offers a primary action and a way to review first, and stays hidden while there is nothing to do.
/// </summary>
internal sealed class GlassUpdateBanner : ContentControl
{
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _wash = new() { IsHitTestVisible = false, CornerRadius = new CornerRadius(14) };

    internal GlassUpdateBanner(Action updateAll, Action review, Action dismiss)
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 0, 0, 12);

        var badge = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var disc = new Ellipse();
        disc.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        var arrow = new Path { Data = Geometry.Parse(ModBase.Logo.IconButtonArrowUp), Width = 12, Height = 12, Stretch = Stretch.Uniform };
        arrow.SetResourceReference(Shape.FillProperty, "GlassPresentationOnAccent");
        badge.Children.Add(disc);
        badge.Children.Add(arrow);

        _title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var reviewButton = new Button { Content = "查看", Style = GlassDialogControls.Style("GlassPresentationButton"), Height = 30, MinWidth = 0,
            Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
        reviewButton.Click += (_, _) => review();
        var updateButton = new Button { Content = "全部更新", Style = GlassDialogControls.Style("GlassPresentationAccentButton"), Height = 30, MinWidth = 0,
            Padding = new Thickness(10, 0, 10, 0) };
        updateButton.Click += (_, _) => updateAll();
        var cross = new Path { Data = Geometry.Parse("M2,2 L10,10 M10,2 L2,10"), Width = 12, Height = 12, Stretch = Stretch.Uniform,
            StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        cross.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var dismissButton = new Button { Content = cross, Width = 30, Height = 30, Margin = new Thickness(4, 0, 0, 0),
            Style = GlassDialogControls.Style("GlassPresentationIconButton"), ToolTip = "关闭模组更新提醒" };
        AutomationProperties.SetName(dismissButton, "关闭模组更新提醒");
        dismissButton.Click += (_, _) => dismiss();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), Children = { reviewButton, updateButton, dismissButton } };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(badge);
        row.Children.Add(_title);
        row.Children.Add(actions);

        var surface = new GlassSurface { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(.7), BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0,
            Child = new Grid { Children = { _wash, new Border { Padding = new Thickness(12, 4, 8, 4), Child = row } } } };
        surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationSelected");
        Content = surface;
        Loaded += (_, _) => PaintWash();
        AutomationProperties.SetName(this, "可用更新");
    }

    internal void Show(int count, string subject)
    {
        Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count <= 0) return;
        _title.Text = $"{count} 个{subject}有可用更新";
        _title.ToolTip = _title.Text;
    }

    private void PaintWash()
    {
        if (TryFindResource("GlassPresentationAccent") is not SolidColorBrush { Color: var accent }) return;
        var wash = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        wash.GradientStops.Add(new GradientStop(Color.FromArgb(46, accent.R, accent.G, accent.B), 0));
        wash.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), .75));
        wash.Freeze();
        _wash.Background = wash;
    }
}
