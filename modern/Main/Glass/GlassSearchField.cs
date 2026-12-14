// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal sealed class GlassSearchField : Grid
{
    private const double ClearWidth = 28;
    private const double SearchWidth = 52;
    private const double ActionInset = 2;
    private readonly TextBox _input;
    private readonly TextBlock _hint;

    internal GlassSearchField(TextBox input, string placeholder, Action search, bool frosted = false, Action? afterClear = null)
    {
        _input = input;
        GlassPageLayout.PreserveRowSize(this);
        var resources = GlassPageResources.GetSharedResources();
        input.Style = (Style)resources["GlassPresentationSearchBox"];
        input.Padding = new Thickness(32, 0, ClearWidth + SearchWidth + ActionInset + 4, 0);

        if (frosted)
        {
            var frost = new GlassSurface {
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(), BlurRadius = 24,
                TintOpacity = 1, HighlightOpacity = 0, IsHitTestVisible = false
            };
            frost.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
            Children.Add(frost);
        }

        var magnifier = new Path {
            Data = Geometry.Parse("M7,2 A5,5 0 1 1 6.99,2 M11,11 L16,16"), Width = 14, Height = 14,
            Stretch = Stretch.Uniform, StrokeThickness = 1.4, Margin = new Thickness(10, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        magnifier.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        _hint = new TextBlock {
            Style = (Style)resources["GlassPresentationTextStyle"], TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(33, 0, input.Padding.Right, 0)
        };
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        SetPlaceholder(placeholder);
        GlassPageResources.BindTextPlaceholder(input, _hint);

        var cross = new Path {
            Data = Geometry.Parse("M2,2 L12,12 M2,12 L12,2"), Width = 11, Height = 11,
            Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        cross.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var buttonStyle = (Style)resources["GlassPresentationIconButton"];
        var clear = new Button { Content = cross, Style = buttonStyle, Width = ClearWidth, Height = ClearWidth, ToolTip = "清空搜索" };
        AutomationProperties.SetName(clear, "清空搜索");
        var submit = new Button {
            Content = "搜索", Style = buttonStyle, Width = SearchWidth, Height = ClearWidth, FontSize = 13,
            ToolTip = "搜索（Enter）"
        };
        AutomationProperties.SetName(submit, "搜索");

        void UpdateClear() => clear.Visibility = input.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateClear();
        input.TextChanged += (_, _) => UpdateClear();
        clear.Click += (_, _) =>
        {
            if (!input.IsEnabled || input.IsReadOnly || input.Text.Length == 0) return;
            input.Clear();
            input.Focus();
            afterClear?.Invoke();
        };
        submit.Click += (_, _) => { if (input.IsEnabled) search(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !input.IsEnabled) return;
            e.Handled = true;
            search();
        };

        Children.Add(input);
        Children.Add(magnifier);
        Children.Add(_hint);
        Children.Add(new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, ActionInset, 0),
            Children = { clear, submit }
        });
    }

    internal void SetPlaceholder(string text)
    {
        _hint.Text = text;
        AutomationProperties.SetName(_input, text);
    }
}
