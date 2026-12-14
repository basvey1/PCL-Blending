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
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PCL;

/// <summary>
/// Asks, before the first window opens, which interface the launcher should start with: the workbench on the left,
/// the classic window on the right, each with its abstract layout picture. It is shown while the LF registry holds no
/// interface yet (<c>HKCU\Software\PCL Living Fork\UiShellStyle</c>, the value that decides every start and that a
/// switch in 设置 → 个性化 updates). Clicking a tile only selects it; 确定 (or double-clicking a tile) writes the
/// choice. Closing the prompt (its close button or Esc) exits the launcher without starting, and it asks again next time.
/// A small sun/moon button beside the close button switches light and dark at once (both interfaces share it).
/// </summary>
internal sealed class ShellStyleChooser : Window
{
    private const string StyleKey = "UiShellStyle";
    private const string ColorModeKey = "UiLauncherColorMode";
    private const string SunGlyph = "M8,4.8 A3.2,3.2 0 1 1 7.99,4.8 Z M8,0.8 V2.2 M8,13.8 V15.2 M0.8,8 H2.2 M13.8,8 H15.2 M2.9,2.9 L3.9,3.9 M12.1,12.1 L13.1,13.1 M13.1,2.9 L12.1,3.9 M3.9,12.1 L2.9,13.1";
    private const string MoonGlyph = "M13.6,9.6 A6,6 0 1 1 6.4,2.4 A4.7,4.7 0 0 0 13.6,9.6 Z";
    private int? _choice;
    private bool _dark;

    /// <summary>Whether the prompt will be shown at this start.</summary>
    internal static bool IsPending => !HasChosen() && !IsAutomated();

    /// <summary>
    /// The chosen style (0 classic, 1 workbench), or null when the prompt is not shown. <paramref name="cancelled"/>
    /// is set when the prompt was closed without choosing: the launcher then exits, and asks again at the next start.
    /// </summary>
    internal static int? AskOnce(int current, out bool cancelled)
    {
        cancelled = false;
        if (!IsPending) return null;
        var chooser = new ShellStyleChooser(current, Settings.Get<int>(ColorModeKey) == 1);
        chooser.ShowDialog();
        if (chooser._choice is not int style) {
            cancelled = true;
            Logger.Info("未选择界面样式，关闭启动器");
            return null;
        }
        Logger.Info($"首次启动选择界面样式：{(style == 0 ? "经典界面" : "现代工作台")}");
        return style;
    }

    // The interface is chosen once the LF registry holds it.
    private static bool HasChosen()
    {
        try { return Settings.HasSaved(StyleKey); }
        catch (Exception error) {
            Logger.Warn(error, "读取界面样式选择失败");
            return true; // never block startup on an unreadable registry
        }
    }
    // CI and scripted starts (no interactive desktop) open the configured interface directly.
    private static bool IsAutomated() =>
        !Environment.UserInteractive || string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    private ShellStyleChooser(int current, bool dark)
    {
        Title = "PCL-Blending";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Topmost = true;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        _dark = dark;
        ApplyPalette(dark);
        int selected = current;

        // Header: the LF logo and the product name, then the question.
        var logo = new Image { Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        try { logo.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { logo.Visibility = Visibility.Collapsed; }
        var product = Label("PCL-Blending", 19, "ChooserText");
        product.FontWeight = FontWeights.SemiBold;
        var question = Label("选择启动时使用的界面样式", 13, "ChooserSubtle");
        question.Margin = new Thickness(0, 2, 0, 0);
        // Closing without choosing exits the launcher; it asks again next time.
        var close = new Button { Template = CloseTemplate, Width = 32, Height = 32, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -8, -12, 0),
            ToolTip = "关闭启动器（下次启动时仍会询问）" };
        AutomationProperties.SetName(close, "关闭");
        close.Click += (_, _) => Close();
        // Light or dark, right here: the prompt repaints at once and both interfaces start in the chosen mode.
        var themeGlyph = new System.Windows.Shapes.Path { Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        themeGlyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChooserSubtle");
        var theme = new Button { Template = IconTemplate, Content = themeGlyph, Width = 32, Height = 32, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0) };
        void ShowTheme()
        {
            themeGlyph.Data = Geometry.Parse(_dark ? SunGlyph : MoonGlyph);
            string action = _dark ? "切换到浅色模式" : "切换到深色模式";
            theme.ToolTip = action;
            AutomationProperties.SetName(theme, action);
        }
        ShowTheme();
        theme.Click += (_, _) =>
        {
            _dark = !_dark;
            ApplyPalette(_dark);
            ShowTheme();
            try { Settings.Set(ColorModeKey, _dark ? 1 : 0); }
            catch (Exception error) { Logger.Warn(error, "保存深浅色模式失败"); }
        };
        var corner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = close.Margin, Children = { theme, close } };
        close.Margin = new Thickness();
        var header = new Grid { Children = {
            new StackPanel { Orientation = Orientation.Horizontal, Children = { logo, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { product, question } } } },
            corner } };
        var hint = Label("两种界面使用相同的账号与实例，个性化设置各自保存（深浅色模式共用）。之后可以在「设置 → 个性化」中随时切换。", 12.5, "ChooserSubtle");
        hint.Margin = new Thickness(0, 16, 0, 16);

        var tiles = new StackPanel { Orientation = Orientation.Horizontal };
        var paints = new List<Action>();
        RadioButton? first = null;
        foreach (var (id, title, note) in new[] { (1, "现代工作台", "窄导航栏、磨砂面板与分栏布局"), (0, "经典界面", "顶部标题栏、左侧栏与卡片布局") })
        {
            int value = id;
            RadioButton tile = Tile(id == 0, title, note, current == id, () => selected == value, paints);
            tile.Margin = new Thickness(id == 1 ? 0 : 7, 0, id == 1 ? 7 : 0, 0);
            tile.IsChecked = current == id;
            tile.Checked += (_, _) => { selected = value; paints.ForEach(paint => paint()); };
            // Double-clicking a tile is the same as choosing it and confirming.
            tile.MouseDoubleClick += (_, _) => Confirm();
            tiles.Children.Add(tile);
            if (current == id) first = tile; // focus starts on the style in use
        }
        paints.ForEach(paint => paint());

        var confirm = new Button { Template = ConfirmTemplate, Content = "确定", IsDefault = true, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), MinWidth = 104, Height = 36 };
        AutomationProperties.SetName(confirm, "确定");
        confirm.Click += (_, _) => Confirm();
        void Confirm()
        {
            // The default style also needs a registry entry once it has been explicitly chosen.
            _choice = selected;
            try { Settings.SaveInitialShellStyle(selected); }
            catch (Exception error) { Logger.Warn(error, "记录界面样式选择失败"); }
            Close();
        }

        var card = new Border {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(26, 22, 26, 22), Margin = new Thickness(24),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = .35, Color = Colors.Black },
            Child = new StackPanel { Children = { header, hint, tiles, confirm } }
        };
        card.SetResourceReference(Border.BackgroundProperty, "ChooserWindow");
        card.SetResourceReference(Border.BorderBrushProperty, "ChooserEdge");
        card.MouseLeftButtonDown += (_, args) => { if (args.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Content = card;
        KeyDown += (_, args) => { if (args.Key == Key.Escape) Close(); };
        Loaded += (_, _) => first?.Focus();
    }
    private void ApplyPalette(bool dark)
    {
        void Brush(string key, string color) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Brush("ChooserWindow", dark ? "#FF1F2026" : "#FFF7F8FA");
        Brush("ChooserEdge", dark ? "#33FFFFFF" : "#1A000000");
        Brush("ChooserTile", dark ? "#FF2A2C33" : "#FFFFFFFF");
        Brush("ChooserTileHover", dark ? "#FF32353D" : "#FFF0F3F8");
        Brush("ChooserText", dark ? "#FFF2F3F5" : "#FF1C1D21");
        Resources["GlassTextBrush"] = Resources["ChooserText"]; // the LF logo is drawn in the text colour
        Brush("ChooserSubtle", dark ? "#FFA4A8B2" : "#FF6B707A");
        Brush("ChooserAccent", "#FF5B8DEF");
        Brush("ChooserAccentHover", "#FF4A7BDB");
        // The layout pictures.
        Brush("ChooserPanel", dark ? "#FF3A3D46" : "#FFDCE1EA");
        Brush("ChooserBlock", dark ? "#FF4A4E59" : "#FFC6CDD9");
        Brush("ChooserSoft", dark ? "#FF6E7380" : "#FFA9B1BF");
    }

    private static TextBlock Label(string text, double size, string brush)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }

    private static ControlTemplate Template(string target, string body) => (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate TargetType=\"{target}\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">{body}</ControlTemplate>");

    private static readonly ControlTemplate TileTemplate = Template("RadioButton", "<ContentPresenter />");

    private static readonly ControlTemplate CloseTemplate = Template("Button",
        "<Border x:Name=\"Back\" CornerRadius=\"8\" Background=\"Transparent\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
        "<Path x:Name=\"Glyph\" Data=\"M0,0 L10,10 M10,0 L0,10\" Stroke=\"{DynamicResource ChooserSubtle}\" StrokeThickness=\"1.5\" " +
        "StrokeStartLineCap=\"Round\" StrokeEndLineCap=\"Round\" Width=\"10\" Height=\"10\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" /></Border>" +
        "<ControlTemplate.Triggers>" +
        "<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Background\" Value=\"{DynamicResource ChooserTileHover}\" />" +
        "<Setter TargetName=\"Glyph\" Property=\"Stroke\" Value=\"{DynamicResource ChooserText}\" /></Trigger>" +
        "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Background\" Value=\"{DynamicResource ChooserTileHover}\" /></Trigger>" +
        "</ControlTemplate.Triggers>");

    // A quiet round icon button (the theme switch): its glyph lights up under the pointer.
    private static readonly ControlTemplate IconTemplate = Template("Button",
        "<Border x:Name=\"Back\" CornerRadius=\"8\" Background=\"Transparent\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
        "<ContentPresenter HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" /></Border>" +
        "<ControlTemplate.Triggers>" +
        "<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Background\" Value=\"{DynamicResource ChooserTileHover}\" /></Trigger>" +
        "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Background\" Value=\"{DynamicResource ChooserTileHover}\" /></Trigger>" +
        "</ControlTemplate.Triggers>");

    private static readonly ControlTemplate ConfirmTemplate = Template("Button",
        "<Border x:Name=\"Back\" CornerRadius=\"8\" Background=\"{DynamicResource ChooserAccent}\" Padding=\"20,0\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
        "<TextBlock Text=\"{TemplateBinding Content}\" Foreground=\"White\" FontSize=\"14\" FontWeight=\"SemiBold\" " +
        "HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" /></Border>" +
        "<ControlTemplate.Triggers>" +
        "<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Background\" Value=\"{DynamicResource ChooserAccentHover}\" /></Trigger>" +
        "<Trigger Property=\"IsPressed\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"Opacity\" Value=\".85\" /></Trigger>" +
        "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Back\" Property=\"BorderBrush\" Value=\"{DynamicResource ChooserText}\" />" +
        "<Setter TargetName=\"Back\" Property=\"BorderThickness\" Value=\"1.5\" /></Trigger>" +
        "</ControlTemplate.Triggers>");

    // A selectable layout tile: outlined in the accent colour while selected, lighter under the pointer.
    private static RadioButton Tile(bool classic, string title, string note, bool current, Func<bool> isSelected, List<Action> paints)
    {
        FrameworkElement picture = ShellStyleThumbnail.Build(classic, new ShellStylePalette("ChooserPanel", "ChooserBlock", "ChooserAccent", "ChooserSoft"));
        picture.Height = 116;
        var name = Label(title, 15, "ChooserText");
        name.FontWeight = FontWeights.SemiBold;
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 14, 0, 0), Children = { name } };
        if (current)
        {
            var badgeText = Label("当前", 11, "ChooserAccent");
            var badge = new Border { Child = badgeText, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 1, 8, 2),
                BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BorderBrushProperty, "ChooserAccent");
            heading.Children.Add(badge);
        }
        var caption = Label(note, 12, "ChooserSubtle");
        caption.Margin = new Thickness(2, 3, 0, 0);
        var frame = new Border {
            Width = 268, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), Padding = new Thickness(16, 16, 16, 14),
            Child = new StackPanel { Children = { picture, heading, caption } }
        };
        var tile = new RadioButton { Template = TileTemplate, Content = frame, GroupName = "ShellStyle", Cursor = Cursors.Hand, FocusVisualStyle = null };
        AutomationProperties.SetName(tile, title);
        AutomationProperties.SetHelpText(tile, note);
        void Paint()
        {
            bool selected = isSelected(), lit = tile.IsMouseOver || tile.IsKeyboardFocused;
            frame.SetResourceReference(Border.BackgroundProperty, lit || selected ? "ChooserTileHover" : "ChooserTile");
            frame.SetResourceReference(Border.BorderBrushProperty, selected ? "ChooserAccent" : lit ? "ChooserSoft" : "ChooserEdge");
        }
        tile.MouseEnter += (_, _) => Paint();
        tile.MouseLeave += (_, _) => Paint();
        tile.GotKeyboardFocus += (_, _) => Paint();
        tile.LostKeyboardFocus += (_, _) => Paint();
        paints.Add(Paint);
        return tile;
    }
}
