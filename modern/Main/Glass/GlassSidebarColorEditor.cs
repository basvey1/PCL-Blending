// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// A colour setting (the navigation rail's tint, or the audio spectrum's colour) in three parts:
/// <list type="bullet">
/// <item>a preview of the result — a small interface with the tinted rail, or a spectrum — beside the name and value
/// of the choice, a one-line explanation and an undo button;</item>
/// <item>a three-way switch for the mode: 跟随壁纸, 主题原色 or 指定颜色;</item>
/// <item>the colours, each applied with one click: the wallpaper's colours, twelve presets and the player's own
/// colours, ending in a "+" tile that unfolds a picker. A colour being picked is a draft (shown on the "+" tile and
/// the picker's sample) until "保存并应用"; leaving the page drops it.</item>
/// </list>
/// Both editors (rail and spectrum) share the player's own colours.
/// </summary>
internal sealed class GlassSidebarColorEditor : StackPanel
{
    /// <summary>What the editor colours.</summary>
    internal enum Use { Sidebar, Visualizer }
    private const string SparkGlyph = "M8,0 L9.7,6.3 L16,8 L9.7,9.7 L8,16 L6.3,9.7 L0,8 L6.3,6.3 Z";
    private const string ThemeGlyph = "M8,1 A7,7 0 1 1 7.99,1 Z M8,2.6 A5.4,5.4 0 0 0 8,13.4 Z";
    private const string DotGlyph = "M8,3 A5,5 0 1 1 7.99,3 Z";
    private static readonly (Color Color, string Name)[] Presets = [
        (Color.FromRgb(227, 89, 108), "珊瑚红"), (Color.FromRgb(232, 129, 74), "落日橙"), (Color.FromRgb(207, 135, 53), "琥珀"),
        (Color.FromRgb(91, 155, 82), "草绿"), (Color.FromRgb(47, 163, 122), "青翠"), (Color.FromRgb(36, 147, 151), "湖青"),
        (Color.FromRgb(58, 154, 217), "天蓝"), (Color.FromRgb(73, 125, 220), "钴蓝"), (Color.FromRgb(110, 106, 216), "靛紫"),
        (Color.FromRgb(151, 97, 218), "紫罗兰"), (Color.FromRgb(210, 96, 158), "玫粉"), (Color.FromRgb(107, 114, 128), "石墨")
    ];
    private static readonly Color DefaultDraft = Presets[7].Color;
    private const double SwatchSize = 34;
    // Custom colours the player made, newest first, kept in the LF registry key (HKCU\Software\PCL Living Fork).
    internal const string SavedColorsSetting = "UiGlassSidebarCustomColors";
    private const int SavedColorsLimit = 12;
    private readonly List<Color> _saved = LoadSaved();

    private readonly GlassPageResources _resources;
    private readonly Use _use;
    private readonly string _target;
    private readonly Action<string> _choose;
    private readonly string _group = Guid.NewGuid().ToString("N"), _modeGroup = Guid.NewGuid().ToString("N");

    // Summary
    private readonly TextBlock _title, _value, _detail;
    private readonly Border _valueDot;
    private readonly Button _undo;
    private readonly List<Border> _spectrumBars = new();
    private bool? _previewDark;

    // Mode switch
    private readonly RadioButton _modeFollow, _modePlain, _modeChosen;

    // Colours
    private readonly WrapPanel _suggestions = new(), _colors = new(), _recent = new();
    private readonly TextBlock _wallpaperHint;
    private readonly Button _newTile;
    private readonly Border _newFace;
    private readonly Path _newPlus;

    // Picker
    private readonly Border _panel;
    private readonly TranslateTransform _panelShift = new();
    private readonly Grid _body = new();
    private readonly StackPanel _pickerArea = new(), _tools = new();
    private readonly GlassVisualColorPicker _picker;
    private readonly TextBox _hex;
    private readonly TextBlock _status;
    private readonly SolidColorBrush _draftFill = new(DefaultDraft);
    private readonly Button _apply;

    private IReadOnlyList<Color>? _wallpaperColors;
    private string? _selection, _undoValue;
    private Color? _draft, _custom;
    private bool _syncing, _syncingText;

    internal GlassSidebarColorEditor(GlassPageResources resources, Action<string> choose, Action<string>? preview = null, Use use = Use.Sidebar)
    {
        _resources = resources;
        _use = use;
        _target = use == Use.Visualizer ? "音频可视化" : "导航栏";
        AutomationProperties.SetName(this, _target + "配色");
        _choose = choose;
        // A colour being picked stays a draft until "保存并应用"; leaving the page drops it.
        Unloaded += (_, _) => Discard();

        // ---------- Summary: the preview, the choice, undo ----------
        FrameworkElement picture = use == Use.Visualizer ? SpectrumPreview() : InterfacePreview();
        _title = resources.Text("");
        _title.FontSize = 16;
        _title.FontWeight = FontWeights.SemiBold;
        _valueDot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        _valueDot.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        _value = resources.Note("", 12);
        _value.FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI");
        _value.VerticalAlignment = VerticalAlignment.Center;
        var valueChip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 10, 3), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _valueDot, _value } } };
        valueChip.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        valueChip.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        _detail = resources.Note("", 12);
        _detail.Margin = new Thickness(0, 8, 0, 0);
        _detail.TextWrapping = TextWrapping.Wrap;
        _undo = new Button { Content = "撤销", Style = resources.Style("GlassPresentationButton"), Padding = new Thickness(12, 0, 12, 0),
            MinHeight = 30, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            ToolTip = "回到这次调整之前的配色" };
        AutomationProperties.SetName(_undo, "撤销更改");
        _undo.Click += (_, _) => Undo();
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 12, 0), Children = { _title, valueChip, _detail } };
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.ColumnDefinitions.Add(new ColumnDefinition());
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_undo, 2);
        summary.Children.Add(picture);
        summary.Children.Add(words);
        summary.Children.Add(_undo);
        Children.Add(summary);

        // ---------- Mode ----------
        _modeFollow = Mode("跟随壁纸", SparkGlyph, filled: true, "自动取壁纸的主色，换壁纸时一起变化");
        _modePlain = Mode("主题原色", ThemeGlyph, filled: true, "使用浅色或深色主题本来的颜色");
        _modeChosen = Mode("指定颜色", DotGlyph, filled: true, "从下面的颜色中选一个，或者自己调一个");
        _modeFollow.Checked += (_, _) => { if (!_syncing) { Discard(); ShowPanel(false); Choose(GlassSidebarPalette.FollowWallpaper); } };
        _modePlain.Checked += (_, _) => { if (!_syncing) { Discard(); ShowPanel(false); Choose(GlassSidebarPalette.Default); } };
        // Choosing a colour by mode alone takes the player's latest own colour, else the wallpaper's, else a preset.
        _modeChosen.Checked += (_, _) =>
        {
            if (_syncing) return;
            Color color = _custom ?? (_saved.Count > 0 ? _saved[0]
                : _wallpaperColors is { Count: > 0 } wallpaper ? wallpaper[0] : DefaultDraft);
            Choose(GlassSidebarPalette.Hex(color));
        };
        var modes = new UniformGrid { Rows = 1, Children = { _modeFollow, _modePlain, _modeChosen } };
        var modeBar = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(3), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 390, Margin = new Thickness(0, 18, 0, 0), Child = modes };
        modeBar.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        modeBar.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        Children.Add(modeBar);

        // ---------- Colours ----------
        _wallpaperHint = resources.Note("设置背景图片后，这里会列出壁纸里的颜色。", 12);
        _wallpaperHint.VerticalAlignment = VerticalAlignment.Center;
        _wallpaperHint.Margin = new Thickness(2, 0, 0, 8);
        Children.Add(Section("壁纸取色", new StackPanel { Children = { _wallpaperHint, _suggestions } }));
        foreach (var (color, name) in Presets) _colors.Children.Add(Swatch(color, name));
        Children.Add(Section("预设", _colors));
        (_newTile, _newFace, _newPlus) = NewTile();
        Children.Add(Section("我的颜色", _recent));

        // ---------- The picker, unfolding below ----------
        _picker = new GlassVisualColorPicker(resources);
        _picker.ColorChanged += color => Draft(color);
        _pickerArea.Children.Add(_picker);
        _hex = GlassDialogControls.TextBox();
        _hex.Width = 116;
        _hex.MaxLength = 7;
        _hex.FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI");
        var input = GlassDialogControls.WithPlaceholder(_hex, "#RRGGBB");
        if (input is FrameworkElement field) field.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_hex, "自定义颜色色值");
        _hex.ToolTip = "输入六位十六进制色值，回车保存并应用。";
        _hex.TextChanged += (_, _) =>
        {
            if (_syncingText || !GlassSidebarPalette.TryParse(_hex.Text, out Color color)) return;
            _picker.SetColor(color);
            Draft(color, typed: true);
        };
        _hex.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        var sample = new Border { Height = 64, Background = _draftFill, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 10) };
        sample.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        _status = resources.Note("拖动色板或输入色值调出颜色，点「保存并应用」后生效。", 11.5);
        _status.Margin = new Thickness(2, 8, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        // The pill draws its Content as text (a TextBlock there shows nothing) and has no padding of its own: its width
        // gives the label room inside the round ends.
        _apply = GlassPageResources.Pill("保存并应用", primary: true, readableWhenDisabled: true);
        _apply.MinWidth = 132;
        _apply.Height = 36;
        _apply.FontSize = 13.5;
        _apply.HorizontalAlignment = HorizontalAlignment.Left;
        _apply.Margin = new Thickness(0, 12, 0, 0);
        _apply.IsEnabled = false;
        _apply.Click += (_, _) => Commit();
        _tools.Children.Add(sample);
        _tools.Children.Add(input);
        _tools.Children.Add(_apply);
        _tools.Children.Add(_status);
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        GlassPageLayout.PreserveRowSize(_body);
        _body.Children.Add(_pickerArea);
        _body.Children.Add(_tools);
        _body.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeTools(); };
        _panel = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(12, 12, 16, 14),
            Margin = new Thickness(0, 6, 0, 0), Child = _body, Visibility = Visibility.Collapsed, RenderTransform = _panelShift };
        _panel.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        _panel.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        Children.Add(_panel);
        RefreshRecent();
    }

    // ---------- Previews ----------

    // A small interface: the rail in the rail's own (live, tinted) brush beside a page of skeleton cards.
    private static FrameworkElement InterfacePreview()
    {
        var frame = new Border { Width = 208, Height = 116, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), ClipToBounds = true };
        frame.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        frame.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var rail = new Border { Width = 34, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(9) };
        rail.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
        rail.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var icons = new StackPanel { Margin = new Thickness(0, 9, 0, 0) };
        for (int index = 0; index < 5; index++)
        {
            bool logo = index == 0, selected = index == 1;
            var icon = new Border {
                Width = logo ? 13 : selected ? 22 : 12, Height = logo ? 13 : selected ? 14 : 5,
                CornerRadius = new CornerRadius(logo ? 6.5 : selected ? 5 : 2.5),
                Margin = new Thickness(0, logo ? 0 : index == 1 ? 11 : 8, 0, 0), Opacity = logo ? .9 : selected ? .3 : .5 };
            icon.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
            icons.Children.Add(icon);
        }
        rail.Child = icons;
        var page = new StackPanel { Margin = new Thickness(0, 11, 11, 0) };
        foreach (var (width, height, opacity) in new[] { (70d, 7d, .5), (double.NaN, 30d, .22), (double.NaN, 22d, .22) })
        {
            var block = new Border { Height = height, Width = width, CornerRadius = new CornerRadius(height > 10 ? 7 : 3.5), Opacity = opacity,
                HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 7) };
            block.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
            page.Children.Add(block);
        }
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(page, 1);
        layout.Children.Add(rail);
        layout.Children.Add(page);
        frame.Child = layout;
        return frame;
    }

    // A spectrum across a small field, painted in the colour the spectrum will use.
    private FrameworkElement SpectrumPreview()
    {
        var frame = new Border { Width = 208, Height = 116, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), ClipToBounds = true,
            Padding = new Thickness(12, 12, 12, 12) };
        frame.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        frame.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var bars = new UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Bottom, Height = 90 };
        for (int index = 0; index < 22; index++)
        {
            // A plausible spectrum: strong lows, a bump in the mids, falling highs.
            double t = index / 21d;
            double level = .25 + .55 * Math.Exp(-t * 2.2) + .28 * Math.Exp(-Math.Pow((t - .45) / .12, 2)) + .08 * Math.Sin(index * 1.7);
            var bar = new Border { Height = Math.Clamp(level, .08, 1) * 88, CornerRadius = new CornerRadius(2), Margin = new Thickness(1.6, 0, 1.6, 0),
                VerticalAlignment = VerticalAlignment.Bottom };
            _spectrumBars.Add(bar);
            bars.Children.Add(bar);
        }
        frame.Child = bars;
        PaintSpectrum(null);
        return frame;
    }

    private void PaintSpectrum(Color? color)
    {
        foreach (Border bar in _spectrumBars)
        {
            if (color is Color fill)
                bar.Background = new LinearGradientBrush(fill, Color.FromArgb(150, fill.R, fill.G, fill.B), 90);
            else bar.SetResourceReference(Border.BackgroundProperty, "GlassPresentationText");
        }
    }

    // Side by side when there is room: the picker on the left, the sample and value on the right.
    private void ArrangeTools()
    {
        bool wide = _body.ActualWidth >= 480;
        _body.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
        _body.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(_tools, wide ? 1 : 0);
        Grid.SetRow(_tools, wide ? 0 : 1);
        _tools.Margin = wide ? new Thickness(18, 8, 0, 0) : new Thickness(8, 12, 8, 0);
    }

    // ---------- State ----------

    internal void Refresh(string value, IReadOnlyList<Color> colors)
    {
        string selection = GlassSidebarPalette.TryParse(value, out Color parsed) ? GlassSidebarPalette.Hex(parsed) :
            string.Equals(value, GlassSidebarPalette.Default, StringComparison.OrdinalIgnoreCase)
                ? GlassSidebarPalette.Default : GlassSidebarPalette.FollowWallpaper;
        // The other editor may have saved or removed a custom colour: keep the custom row in step.
        List<Color> saved = LoadSaved();
        if (!saved.SequenceEqual(_saved)) { _saved.Clear(); _saved.AddRange(saved); RefreshRecent(); }
        // The previews' tones depend on light or dark as well.
        bool dark = ModTheme.IsDarkTheme;
        if (ReferenceEquals(colors, _wallpaperColors) && _selection == selection && _previewDark == dark) return;
        _previewDark = dark;
        _syncing = true;
        try
        {
            if (!ReferenceEquals(colors, _wallpaperColors))
            {
                _wallpaperColors = colors;
                _suggestions.Children.Clear();
                for (int index = 0; index < colors.Count; index++) _suggestions.Children.Add(Swatch(colors[index], index == 0 ? "壁纸主色" : "壁纸配色"));
                _wallpaperHint.Visibility = colors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            _selection = selection;
            bool chosen = selection.StartsWith('#');
            _modeFollow.IsChecked = selection == GlassSidebarPalette.FollowWallpaper;
            _modePlain.IsChecked = selection == GlassSidebarPalette.Default;
            _modeChosen.IsChecked = chosen;
            RadioButton? match = chosen ? Swatches().FirstOrDefault(swatch => Equals(swatch.Tag, selection)) : null;
            foreach (RadioButton swatch in Swatches()) swatch.IsChecked = ReferenceEquals(swatch, match);
            if (chosen && GlassSidebarPalette.TryParse(selection, out Color own)) _custom = own;
            // A draft still being picked stays in the picker.
            if (_draft is null)
            {
                _picker.SetColor(PickerColor());
                ShowText(_picker.SelectedColor);
            }
            Describe(selection, match, colors.Count > 0);
        }
        finally { _syncing = false; }
    }

    private void Describe(string selection, RadioButton? match, bool wallpaper)
    {
        bool follow = selection == GlassSidebarPalette.FollowWallpaper, plain = selection == GlassSidebarPalette.Default;
        _title.Text = follow ? "跟随壁纸" : plain ? "主题原色" : match?.ToolTip is string tip ? tip.Split(' ')[0] : "自选颜色";
        // The colour actually shown: the spectrum tones the wallpaper's colour; the rail tints only over a wallpaper.
        Color? shown = _use == Use.Visualizer
            ? GlassVisualizerPalette.Resolve(selection, _wallpaperColors ?? [], ModTheme.IsDarkTheme)
            : GlassSidebarPalette.Resolve(selection, _wallpaperColors ?? []);
        if (_use == Use.Visualizer) PaintSpectrum(shown);
        if (shown is Color color)
        {
            _valueDot.Background = new SolidColorBrush(color);
            _value.Text = GlassSidebarPalette.Hex(color);
        }
        else
        {
            _valueDot.SetResourceReference(Border.BackgroundProperty, _use == Use.Visualizer ? "GlassPresentationText" : "GlassPresentationTrack");
            _value.Text = plain ? "主题颜色" : "未取到颜色";
        }
        _detail.Text = _use == Use.Visualizer
            ? follow ? wallpaper ? "取壁纸的主色，调成在背景上醒目的明暗；换壁纸时一起变化。" : "还没有背景图片，暂时使用主题原色。"
                : plain ? "使用当前浅色或深色主题的文字颜色。"
                : "频谱按这个颜色绘制。"
            : !wallpaper && !plain ? "设置背景图片后，导航栏才会显示这个配色。"
                : follow ? "取壁纸的主色，换壁纸时一起变化。"
                : plain ? "导航栏使用当前浅色或深色主题本来的颜色。"
                : "导航栏按下方「染色强度」混入这个颜色。";
    }

    private IEnumerable<RadioButton> Swatches() =>
        _suggestions.Children.OfType<RadioButton>().Concat(_colors.Children.OfType<RadioButton>()).Concat(_recent.Children.OfType<RadioButton>());

    // ---------- Choosing ----------

    private void Choose(string value)
    {
        _draft = null;
        if (value == _selection) return;
        _undoValue ??= _selection;
        _choose(value);
        _undo.Visibility = _undoValue is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Undo()
    {
        if (_undoValue is not { } previous) return;
        Discard();
        _undoValue = null;
        _undo.Visibility = Visibility.Collapsed;
        _choose(previous);
    }

    // The picker or the value box changed: a draft, shown on the sample and the "+" tile only, until it is saved.
    private void Draft(Color color, bool typed = false)
    {
        if (_syncing) return;
        _draft = color;
        if (!typed) ShowText(color);
        _draftFill.Color = color;
        ShowDraftTile(color);
        bool changed = GlassSidebarPalette.Hex(color) != _selection;
        _apply.IsEnabled = changed;
        _status.Text = changed ? $"还没有保存，点「保存并应用」后{_target}才会换成这个颜色。" : "这就是现在的颜色。";
    }

    // "保存并应用": the draft becomes the colour in use and joins the player's own colours.
    private void Commit()
    {
        if (_draft is not Color color || GlassSidebarPalette.Hex(color) == _selection) return;
        _draft = null;
        _custom = color;
        Remember(color);
        ShowDraftTile(null);
        Choose(GlassSidebarPalette.Hex(color));
        _apply.IsEnabled = false;
        _status.Text = "已保存并应用。";
    }

    // An unsaved draft is dropped: the picker and the "+" tile go back to the colour in use.
    private void Discard()
    {
        if (_draft is null) return;
        _draft = null;
        _apply.IsEnabled = false;
        Color back = PickerColor();
        bool syncing = _syncing;
        _syncing = true;
        try { _picker.SetColor(back); ShowText(back); ShowDraftTile(null); }
        finally { _syncing = syncing; }
        _status.Text = "拖动色板或输入色值调出颜色，点「保存并应用」后生效。";
    }

    private Color PickerColor() => (_use == Use.Visualizer
        ? GlassVisualizerPalette.Resolve(_selection, _wallpaperColors ?? [], ModTheme.IsDarkTheme)
        : GlassSidebarPalette.Resolve(_selection, _wallpaperColors ?? [])) ?? DefaultDraft;

    private void ShowText(Color color)
    {
        _syncingText = true;
        try
        {
            string hex = GlassSidebarPalette.Hex(color);
            if (_hex.Text != hex) _hex.Text = hex;
            _draftFill.Color = color;
        }
        finally { _syncingText = false; }
    }

    private void ShowPanel(bool open)
    {
        if (open == (_panel.Visibility == Visibility.Visible)) return;
        AutomationProperties.SetName(_newTile, open ? "收起调色" : "新建颜色");
        if (!open) { _panel.Visibility = Visibility.Collapsed; return; }
        _panel.Visibility = Visibility.Visible;
        ArrangeTools();
        if (!MotionPreferences.AllowsAnimation) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _panelShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    // A colour made in the picker joins the player's own colours (unless it is already a preset or a wallpaper colour).
    private void Remember(Color color)
    {
        if (Presets.Any(preset => preset.Color == color) || _wallpaperColors?.Contains(color) == true) return;
        _saved.Remove(color);
        _saved.Insert(0, color);
        if (_saved.Count > SavedColorsLimit) _saved.RemoveAt(_saved.Count - 1);
        StoreSaved(_saved);
        RefreshRecent();
    }

    private void Forget(Color color)
    {
        if (!_saved.Remove(color)) return;
        StoreSaved(_saved);
        RefreshRecent();
    }

    // The player's own colours (each with a small cross on hover to delete it), then the "+" tile.
    private void RefreshRecent()
    {
        bool syncing = _syncing;
        _syncing = true;
        try
        {
            _recent.Children.Clear();
            foreach (Color color in _saved) _recent.Children.Add(SavedSwatch(color));
            _recent.Children.Add(_newTile);
            if (_selection is null) return;
            foreach (RadioButton swatch in _recent.Children.OfType<RadioButton>()) swatch.IsChecked = Equals(swatch.Tag, _selection);
        }
        finally { _syncing = syncing; }
    }

    private RadioButton SavedSwatch(Color color)
    {
        RadioButton swatch = Swatch(color, "我的颜色");
        var cross = new Button { Width = 18, Height = 18, Padding = new Thickness(0), Cursor = Cursors.Hand, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -6, 0),
            Opacity = 0, IsHitTestVisible = false, ToolTip = "删除这个颜色", Template = CrossTemplate };
        AutomationProperties.SetName(cross, "删除颜色 " + GlassSidebarPalette.Hex(color));
        cross.Click += (_, e) => { e.Handled = true; Forget(color); };
        if (swatch.Content is Grid face) face.Children.Add(cross);
        void Show(bool on)
        {
            cross.IsHitTestVisible = on;
            if (!MotionPreferences.AllowsAnimation) { cross.BeginAnimation(OpacityProperty, null); cross.Opacity = on ? 1 : 0; return; }
            cross.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(120)));
        }
        swatch.MouseEnter += (_, _) => Show(true);
        swatch.MouseLeave += (_, _) => Show(false);
        return swatch;
    }

    private static readonly ControlTemplate CrossTemplate = BuildCrossTemplate();
    private static ControlTemplate BuildCrossTemplate()
    {
        // A drawn circle (an ellipse stays round at any pixel position) with the cross stretched into its middle.
        var root = new FrameworkElementFactory(typeof(Grid));
        var disc = new FrameworkElementFactory(typeof(Ellipse), "Chrome");
        disc.SetValue(Shape.StrokeThicknessProperty, 1.0);
        disc.SetResourceReference(Shape.FillProperty, "GlassPresentationField");
        disc.SetResourceReference(Shape.StrokeProperty, "GlassPresentationControlStroke");
        var glyph = new FrameworkElementFactory(typeof(Path), "Glyph");
        glyph.SetValue(Path.DataProperty, Geometry.Parse("M0,0 L6,6 M6,0 L0,6"));
        glyph.SetValue(Path.StretchProperty, Stretch.Uniform);
        glyph.SetValue(WidthProperty, 7.0);
        glyph.SetValue(HeightProperty, 7.0);
        glyph.SetValue(Path.StrokeThicknessProperty, 1.6);
        glyph.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
        glyph.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
        glyph.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetResourceReference(Path.StrokeProperty, "GlassPresentationText");
        root.AppendChild(disc);
        root.AppendChild(glyph);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Shape.FillProperty, new DynamicResourceExtension("GlassPresentationDanger"), "Chrome"));
        hover.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "Glyph"));
        template.Triggers.Add(hover);
        return template;
    }

    private static List<Color> LoadSaved()
    {
        try
        {
            string text = Settings.Get<string>(SavedColorsSetting);
            return text.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => GlassSidebarPalette.TryParse(value, out Color color) ? color : (Color?)null)
                .OfType<Color>().Distinct().Take(SavedColorsLimit).ToList();
        }
        catch (Exception error) { Logger.Warn(error, "读取自定义颜色失败"); return new(); }
    }

    private static void StoreSaved(List<Color> colors)
    {
        try
        {
            Settings.Set(SavedColorsSetting, string.Join(",", colors.Select(GlassSidebarPalette.Hex)));
        }
        catch (Exception error) { Logger.Warn(error, "保存自定义颜色失败"); }
    }

    // ---------- Building blocks ----------

    // A labelled row of colours: the caption on the left, the colours wrapping on the right.
    private FrameworkElement Section(string caption, FrameworkElement content)
    {
        var label = _resources.Note(caption, 12);
        label.FontWeight = FontWeights.SemiBold;
        label.Width = 72;
        label.Margin = new Thickness(2, 9, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = true };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(content);
        return row;
    }

    private static readonly ControlTemplate PlainTemplate = BuildPlainTemplate();
    private static ControlTemplate BuildPlainTemplate()
    {
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        chrome.AppendChild(presenter);
        return new ControlTemplate(typeof(ButtonBase)) { VisualTree = chrome };
    }

    // One segment of the mode switch: a glyph and a word; the chosen one sits on a raised plate.
    private RadioButton Mode(string text, string glyph, bool filled, string tip)
    {
        var mark = new Path { Data = Geometry.Parse(glyph), Width = 13, Height = 13, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var plate = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 7, 14, 7), BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { mark, label } } };
        var button = new RadioButton { GroupName = _modeGroup, Content = plate, Template = PlainTemplate, Cursor = Cursors.Hand, ToolTip = tip,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        AutomationProperties.SetName(button, text);
        void Paint()
        {
            bool on = button.IsChecked == true, hover = button.IsMouseOver;
            if (on)
            {
                plate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
                plate.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
            }
            else
            {
                if (hover) plate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover"); else plate.Background = Brushes.Transparent;
                plate.BorderBrush = Brushes.Transparent;
            }
            string ink = on ? "GlassPresentationText" : "GlassPresentationSecondary";
            label.SetResourceReference(TextBlock.ForegroundProperty, ink);
            label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            if (filled) mark.SetResourceReference(Shape.FillProperty, ink); else mark.SetResourceReference(Shape.StrokeProperty, ink);
        }
        button.Checked += (_, _) => Paint();
        button.Unchecked += (_, _) => Paint();
        button.MouseEnter += (_, _) => Paint();
        button.MouseLeave += (_, _) => Paint();
        Paint();
        return button;
    }

    // A colour swatch: a rounded square; chosen, it carries an outer ring and a tick. One click applies it.
    private RadioButton Swatch(Color color, string name)
    {
        string hex = GlassSidebarPalette.Hex(color);
        var ring = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Margin = new Thickness(-4), Opacity = 0 };
        ring.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationText");
        var chip = new Border { CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(color), BorderThickness = new Thickness(1) };
        chip.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        var check = new Path {
            Data = Geometry.Parse("M2,8 L6,12 L14,3"), Width = 13, Height = 10, StrokeThickness = 2.2, Stretch = Stretch.Uniform,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Stroke = .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB > .18 ? Brushes.Black : Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var grow = new ScaleTransform(1, 1);
        var face = new Grid { Width = SwatchSize, Height = SwatchSize, RenderTransformOrigin = new Point(.5, .5), RenderTransform = grow, Children = { ring, chip, check } };
        var swatch = new RadioButton { GroupName = _group, Tag = hex, Content = face, Template = PlainTemplate, Margin = new Thickness(0, 0, 10, 10),
            Cursor = Cursors.Hand, ToolTip = $"{name} {hex}" };
        swatch.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        AutomationProperties.SetName(swatch, $"选择颜色 {hex}");
        check.SetBinding(VisibilityProperty, new Binding(nameof(RadioButton.IsChecked)) { Source = swatch, Converter = new BooleanToVisibilityConverter() });
        ring.SetBinding(OpacityProperty, new Binding(nameof(RadioButton.IsChecked)) { Source = swatch, Converter = CheckedOpacity.Instance });
        swatch.MouseEnter += (_, _) => Swell(grow, 1.08);
        swatch.MouseLeave += (_, _) => Swell(grow, 1);
        swatch.Checked += (_, _) =>
        {
            if (_syncing) return;
            Discard();
            ShowPanel(false);
            Choose(hex);
        };
        return swatch;
    }

    // The "+" tile at the end of the player's colours: a dashed square that unfolds the picker; while a colour is being
    // picked it shows that colour.
    private (Button Tile, Border Face, Path Plus) NewTile()
    {
        var dashes = new Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 1.4, StrokeDashArray = new DoubleCollection { 3, 2.5 } };
        dashes.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        var face = new Border { CornerRadius = new CornerRadius(9), Margin = new Thickness(3), Visibility = Visibility.Collapsed };
        var plus = new Path { Data = Geometry.Parse("M8,2 V14 M2,8 H14"), Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        plus.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var grow = new ScaleTransform(1, 1);
        var content = new Grid { Width = SwatchSize, Height = SwatchSize, RenderTransformOrigin = new Point(.5, .5), RenderTransform = grow,
            Background = Brushes.Transparent, Children = { dashes, face, plus } };
        var tile = new Button { Content = content, Template = PlainTemplate, Margin = new Thickness(0, 0, 10, 10), Cursor = Cursors.Hand,
            ToolTip = "新建颜色：调一个自己的颜色" };
        tile.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        AutomationProperties.SetName(tile, "新建颜色");
        tile.MouseEnter += (_, _) => Swell(grow, 1.08);
        tile.MouseLeave += (_, _) => Swell(grow, 1);
        tile.Click += (_, _) =>
        {
            bool open = _panel.Visibility != Visibility.Visible;
            if (!open) Discard();
            ShowPanel(open);
        };
        return (tile, face, plus);
    }

    private void ShowDraftTile(Color? color)
    {
        _newFace.Visibility = color is null ? Visibility.Collapsed : Visibility.Visible;
        if (color is not Color draft) { _newPlus.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText"); return; }
        _newFace.Background = new SolidColorBrush(draft);
        _newPlus.Stroke = .2126 * draft.ScR + .7152 * draft.ScG + .0722 * draft.ScB > .18 ? Brushes.Black : Brushes.White;
    }

    private static void Swell(ScaleTransform grow, double to)
    {
        if (!MotionPreferences.AllowsAnimation)
        {
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            grow.ScaleX = grow.ScaleY = to;
            return;
        }
        var motion = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
    }

    private sealed class CheckedOpacity : IValueConverter
    {
        internal static readonly CheckedOpacity Instance = new();
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is true ? 1d : 0d;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }
}
