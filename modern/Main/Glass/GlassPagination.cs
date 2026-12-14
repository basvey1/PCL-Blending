// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal sealed class GlassPagination : WrapPanel
{
    private bool _selectingSize;
    internal ComboBox SizeChoice { get; }
    internal Button FirstButton { get; }
    internal Button PreviousButton { get; }
    internal Button NextButton { get; }
    internal TextBlock Number { get; }

    internal GlassPagination(GlassPageResources resources, Action first, Action previous, Action next, Action<int>? resize)
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        Margin = new Thickness(8, 13, 4, 8);
        SizeChoice = new ComboBox {
            Style = resources.Style("GlassPresentationComboBox"),
            IsTextSearchEnabled = false,
            Width = 106,
            Margin = new Thickness(0, 0, 10, 0),
            Visibility = resize is null ? Visibility.Collapsed : Visibility.Visible
        };
        GlassPageLayout.SetKeepWidth(SizeChoice, true);
        AutomationProperties.SetName(SizeChoice, "每页条数");
        foreach (int size in LauncherResourceBrowser.PageSizes)
            SizeChoice.Items.Add(new ComboBoxItem { Content = $"{size} 条/页", Tag = size });
        SizeChoice.SelectionChanged += (_, _) =>
        {
            if (!_selectingSize && SizeChoice.SelectedItem is ComboBoxItem { Tag: int size })
                resize?.Invoke(size);
        };
        FirstButton = CreateButton("M8,2 L3,8 8,14 M14,2 L9,8 14,14", "第一页", first);
        PreviousButton = CreateButton("M10,2 L4,8 10,14", "上一页", previous);
        Number = resources.Text("1");
        Number.MinWidth = 34;
        Number.TextAlignment = TextAlignment.Center;
        Number.VerticalAlignment = VerticalAlignment.Center;
        NextButton = CreateButton("M5,2 L11,8 5,14", "下一页", next);
        foreach (UIElement child in new UIElement[] { SizeChoice, FirstButton, PreviousButton, Number, NextButton })
            Children.Add(child);

        Button CreateButton(string geometry, string label, Action navigate)
        {
            var icon = new Path { Data = Geometry.Parse(geometry), Height = 14, Width = 14, Stretch = Stretch.Uniform,
                StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            icon.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
            var button = new Button { Content = icon, ToolTip = label, Width = 38, Height = 34,
                Style = resources.Style("GlassPresentationIconButton") };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => navigate();
            return button;
        }
    }

    internal void SelectSize(int value)
    {
        _selectingSize = true;
        try { SizeChoice.SelectedItem = SizeChoice.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, value)); }
        finally { _selectingSize = false; }
    }

    internal void UpdateNavigation(int index, bool canPrevious, bool canNext, bool visible)
    {
        Number.Text = (index + 1).ToString(CultureInfo.InvariantCulture);
        FirstButton.IsEnabled = canPrevious && index > 1;
        PreviousButton.IsEnabled = canPrevious;
        NextButton.IsEnabled = canNext;
        Number.Visibility = FirstButton.Visibility = PreviousButton.Visibility = NextButton.Visibility =
            visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
