// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// The classic launcher's log window, shaped like the launcher: a rounded frame with its soft shadow, its theme-coloured
/// title bar with the same white window buttons, and frosted cards over its wallpaper for the gauges and actions, and
/// for the coloured log with its kind filter.
/// </summary>
internal sealed partial class MinecraftLaunchLogWindow
{
    private const string ClassicCloseLogo = "F1 M2,0 L0,2 8,10 0,18 2,20 10,12 18,20 20,18 12,10 20,2 18,0 10,8 2,0Z";
    private const string ClassicMinimizeLogo = "F1 M0,0 h15 v2 h-15 v-2 Z";
    private Ellipse? _stateDot;
    private TextBlock? _stateText;
    private MyButton? _stopButton, _copyButton;
    private MyCheckBox? _wrapCheck;
    private readonly Dictionary<LaunchLogKind, MyCheckBox> _kindChecks = new();
    private bool _syncingKinds;
    // The launcher's frame: its corner radius, and the margin its shadow falls in.
    private const double ClassicRadius = 6, ClassicShadow = 8, CaptionHeight = 48;

    private partial UIElement BuildContent()
    {
        // A transparent window, so the frame can be rounded and cast the launcher's shadow.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowChrome.GetWindowChrome(this).CaptionHeight = CaptionHeight + ClassicShadow;
        var root = _entranceHost = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.SetResourceReference(Panel.BackgroundProperty, "ColorBrushBackground");
        var frameClip = new RectangleGeometry { RadiusX = ClassicRadius, RadiusY = ClassicRadius };
        root.Clip = frameClip;
        root.SizeChanged += (_, args) => frameClip.Rect = new Rect(args.NewSize);
        root.Children.Add(BuildClassicCaption());

        var wallpaper = new Canvas { IsHitTestVisible = false };
        wallpaper.SetBinding(Panel.BackgroundProperty, new Binding("Background") { Source = _launcher.ImgBack });
        wallpaper.SetBinding(OpacityProperty, new Binding("Opacity") { Source = _launcher.ImgBack });
        wallpaper.SetBinding(EffectProperty, new Binding("Effect") { Source = _launcher.ImgBack });
        Grid.SetRow(wallpaper, 1);
        root.Children.Add(wallpaper);
        ClassicFrost.SetBackdrop(root, wallpaper);
        _wallpaperCanvas = wallpaper;

        var body = new Grid { Margin = new Thickness(20, 16, 20, 20) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        _classicBody = body;

        var toolbar = new DockPanel();
        FrameworkElement actions = BuildClassicActions();
        DockPanel.SetDock(actions, Dock.Right);
        toolbar.Children.Add(actions);
        toolbar.Children.Add(BuildMeters(ClassicMeter));
        var toolbarCard = ClassicCard(toolbar, new Thickness(18, 10, 14, 10));
        toolbarCard.Margin = new Thickness(0, 0, 0, 12);
        body.Children.Add(toolbarCard);

        _output.ItemContainerStyle = LineStyle("ColorBrushBg1", "ColorBrush7", 4);
        _output.SetResourceReference(ForegroundProperty, "ColorBrush1");
        var logCard = ClassicCard(BuildClassicLog(), new Thickness(4, 4, 2, 4));
        Grid.SetRow(logCard, 1);
        body.Children.Add(logCard);

        // After the launcher has taken a new theme or colour: its brushes then hold the colours to read.
        ModTheme.WatchTheme(root, () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
            if (!_closed) ApplyClassicPalette(root);
        }));
        ApplyClassicPalette(root);

        // The frame's shadow, as under the launcher's own frame; maximized, the frame fills the screen without it.
        var shadow = new Border { CornerRadius = new CornerRadius(ClassicRadius), Background = Brushes.Black, IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = .22, RenderingBias = RenderingBias.Performance } };
        shadow.SetResourceReference(Border.BackgroundProperty, "ColorBrushBackground");
        var frame = new Grid { Margin = new Thickness(ClassicShadow), Children = { shadow, root } };
        StateChanged += (_, _) => {
            bool maximized = WindowState == WindowState.Maximized;
            frame.Margin = new Thickness(maximized ? 0 : ClassicShadow);
            shadow.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            frameClip.RadiusX = frameClip.RadiusY = maximized ? 0 : ClassicRadius;
            WindowChrome.GetWindowChrome(this).CaptionHeight = CaptionHeight + (maximized ? 0 : ClassicShadow);
        };
        var content = new Grid { Children = { frame } };
        ClassicFrost.SetBackdrop(content, _wallpaperCanvas!);
        return content;
    }

    private Canvas? _wallpaperCanvas;
    private FrameworkElement[] _classicCaptionParts = [];
    private FrameworkElement? _classicBody;

    partial void AddEntranceBackdrop(Grid overlay, DoubleAnimation fade)
    {
        // Stay inside the rounded frame, including while its shadow inset changes on maximise.
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CaptionHeight) });
        overlay.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(overlay.Children[0], 1);
        var tint = new Border { Opacity = .86 };
        tint.SetResourceReference(Border.BackgroundProperty, "ColorBrushBackground");
        var backing = new Grid { Children = { new ClassicFrost(), tint } };
        Grid.SetRow(backing, 1);
        overlay.Children.Insert(0, backing);
        backing.BeginAnimation(OpacityProperty, fade);
        overlay.Children.Add(WelcomeTitle(fade.BeginTime!.Value.TotalMilliseconds, "ColorBrushTitleForeground", 18));
    }

    private partial bool EntranceAllowed() => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    // The title bar keeps its colour; its words and buttons, then the cards, rise in after the logo.
    private partial FrameworkElement[] EntranceLayers() => _classicBody is null ? _classicCaptionParts : [.. _classicCaptionParts, _classicBody];

    // The logo in the theme colour, its name in the text colour.
    private partial string EntranceLogoBrushKey => "ColorBrush3";
    private partial string EntranceTextBrushKey => "ColorBrush1";

    // The kinds to show above the log (the launcher's check boxes, with their counts), then the log.
    private FrameworkElement BuildClassicLog()
    {
        var log = new Grid();
        log.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        log.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        log.RowDefinitions.Add(new RowDefinition());
        var filters = new WrapPanel { Margin = new Thickness(14, 8, 10, 6) };
        foreach (LaunchLogKind kind in Kinds) {
            var check = new MyCheckBox { Text = KindName(kind), Height = 26, Margin = new Thickness(0, 0, 18, 0), Checked = true,
                ToolTip = "显示" + KindName(kind) + "类日志" };
            check.Change += (_, _) => {
                if (_syncingKinds) return;
                LaunchLogKind shown = LaunchLogKind.None;
                foreach ((LaunchLogKind each, MyCheckBox box) in _kindChecks) if (box.Checked) shown |= each;
                SetShownKinds(shown);
            };
            _kindChecks[kind] = check;
            filters.Children.Add(check);
        }
        var follow = new MyCheckBox { Text = "自动滚动", Checked = _autoScroll, Height = 26,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 6, 14, 6),
            ToolTip = "跟随最新日志，上翻时暂停，回到底部后恢复" };
        follow.Change += (_, _) => SetAutoScroll(follow.Checked);
        var row = new DockPanel();
        DockPanel.SetDock(follow, Dock.Right);
        row.Children.Add(follow);
        _wrapCheck = new MyCheckBox { Text = "自动换行", Height = 26, Margin = new Thickness(4, 6, 14, 6),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "长行在窗口宽度处换行" };
        _wrapCheck.Change += (_, _) => { if (_wrapCheck.Checked != _wrap) SetWrap(_wrapCheck.Checked); };
        DockPanel.SetDock(_wrapCheck, Dock.Right);
        row.Children.Add(_wrapCheck);
        row.Children.Add(filters);
        log.Children.Add(row);
        var rule = new Border { Height = 1, Margin = new Thickness(12, 0, 12, 2), Opacity = .5 };
        rule.SetResourceReference(Border.BackgroundProperty, "ColorBrush6");
        Grid.SetRow(rule, 1);
        log.Children.Add(rule);
        Grid.SetRow(_output, 2);
        log.Children.Add(_output);
        return log;
    }

    private partial void ShowShownKinds(LaunchLogKind kinds)
    {
        _syncingKinds = true;
        try {
            foreach ((LaunchLogKind kind, MyCheckBox box) in _kindChecks) {
                bool shown = (kinds & kind) != 0;
                if (box.Checked != shown) box.Checked = shown;
            }
        }
        finally { _syncingKinds = false; }
    }

    private partial void ShowKindCounts()
    {
        foreach ((LaunchLogKind kind, MyCheckBox box) in _kindChecks) {
            string text = KindName(kind) + "  " + KindCount(kind);
            if (box.Text != text) box.Text = text;
        }
    }

    // The launcher's title bar: its theme gradient, the title and the game's state, and its white window buttons.
    private FrameworkElement BuildClassicCaption()
    {
        var caption = new Grid { Height = CaptionHeight };
        caption.SetBinding(Panel.BackgroundProperty, new Binding("Background") { Source = _launcher.PanTitle });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        caption.ColumnDefinitions.Add(new ColumnDefinition());
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock { FontSize = 15, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTitleForeground");
        title.Inlines.Add(new Run("游戏日志") { FontWeight = FontWeights.SemiBold });
        title.Inlines.Add(new Run("   " + _instance) { FontSize = 13 });
        ((Run)title.Inlines.LastInline).SetBinding(TextElement.ForegroundProperty, new Binding("Foreground") { Source = title, Converter = new FadeBrush(.8) });
        caption.Children.Add(title);

        _stateDot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Stroke = Brushes.White, StrokeThickness = 1 };
        _stateText = new TextBlock { FontSize = 12, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _stateText.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTitleForeground");
        var pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 11, 3), Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _stateDot, _stateText } } };
        Grid.SetColumn(pill, 1);
        caption.Children.Add(pill);

        var minimize = TitleButton("最小化", ClassicMinimizeLogo, () => WindowState = WindowState.Minimized);
        minimize.Margin = new Thickness(0, 0, 4, 0);
        var close = TitleButton("关闭", ClassicCloseLogo, Close);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { minimize, close } };
        WindowChrome.SetIsHitTestVisibleInChrome(buttons, true);
        Grid.SetColumn(buttons, 3);
        caption.Children.Add(buttons);
        _classicCaptionParts = [title, pill, buttons];
        return caption;
    }

    private static MyIconButton TitleButton(string name, string logo, Action click)
    {
        var button = new MyIconButton { Logo = logo, LogoScale = .72, Width = 28, Height = 28, Theme = MyIconButton.Themes.White, ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += (_, _) => click();
        return button;
    }

    // A frosted card like the launcher's: frost over the wallpaper and the theme's card tint.
    private static Grid ClassicCard(UIElement content, Thickness padding)
    {
        var frost = new ClassicFrost { CornerRadius = new CornerRadius(ClassicTheme.CardRadius) };
        var tint = new Border { CornerRadius = frost.CornerRadius };
        tint.SetResourceReference(Border.BackgroundProperty, "ColorBrushCard");
        tint.SetBinding(OpacityProperty, new Binding(nameof(ClassicFrost.TintOpacity)) { Source = frost });
        return new Grid { Children = { frost, tint, new Border { Padding = padding, Child = content } } };
    }

    // A gauge: its name over its value, and the trend of the last readings in the theme colour.
    private static FrameworkElement ClassicMeter(UsageMeter meter)
    {
        meter.Label.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
        meter.Label.Opacity = .62;
        meter.Value.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
        meter.Value.MinWidth = 62;
        meter.Trend.SetResourceReference(Shape.StrokeProperty, "ColorBrush3");
        meter.Area.SetResourceReference(Shape.FillProperty, "ColorBrush3");
        var numbers = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { meter.Label, meter.Value } };
        var trend = new Grid { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { meter.Area, meter.Trend } };
        var meterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0), Children = { numbers, trend } };
        meterRow.SizeChanged += (_, e) => trend.Visibility = e.NewSize.Width >= 145 ? Visibility.Visible : Visibility.Collapsed;
        return meterRow;
    }

    // Game and file actions in the classic toolbar.
    private FrameworkElement BuildClassicActions()
    {
        var export = ClassicAction(ExportLabel, ExportTip, MyButton.ColorState.Normal);
        export.Click += (_, _) => ExportStack();
        _exportButton = export;
        _setExportText = text => export.Text = text;
        _copyButton = ClassicAction("复制日志", "复制全部保留的日志，包含已筛掉的内容。按 Ctrl+C 复制选中文字。", MyButton.ColorState.Normal);
        _copyButton.Click += (_, _) => CopyLines();
        MyButton launcher = ClassicAction("显示启动器", "将启动器窗口调至前台", MyButton.ColorState.Highlight);
        launcher.Click += (_, _) => BringLauncherToFront();
        _stopButton = ClassicAction("结束游戏", "强制结束正在运行的游戏，未保存的进度会丢失", MyButton.ColorState.Red);
        _stopButton.Margin = new Thickness(0);
        _stopButton.Click += (_, _) => StopGame();
        return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { export, _copyButton, launcher, _stopButton } };
    }

    private static MyButton ClassicAction(string text, string tip, MyButton.ColorState color) => new() {
        Text = text, Height = 32, MinWidth = 96, Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(0, 0, 10, 0),
        ColorType = color, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center
    };

    // The log's colours follow the classic theme: its text colour, and its theme colour for the launcher's own lines.
    private void ApplyClassicPalette(FrameworkElement root)
    {
        bool dark = ModTheme.IsDarkTheme;
        Color text = Target(root, "ColorBrush1") ?? (dark ? Color.FromRgb(230, 232, 236) : Color.FromRgb(52, 61, 74));
        Color accent = Target(root, "ColorBrush3") ?? Color.FromRgb(52, 136, 230);
        _palette.Apply(dark, text, Color.FromArgb(0xA6, text.R, text.G, text.B), accent);

        static Color? Target(FrameworkElement root, string key) =>
            root.TryFindResource(key) is Brush brush ? ThemeTransition.PaletteTarget(brush) : null;
    }

    private partial void ShowGameState(LaunchLogGameState state, TimeSpan? uptime)
    {
        if (_stateText is null || _stateDot is null) return;
        _stateText.Text = StateText(state, uptime);
        Color color = StateColor(state);
        if (_stateDot.Fill is not SolidColorBrush { IsFrozen: false } dot) _stateDot.Fill = dot = new SolidColorBrush(color);
        dot.Color = color;
        if (_stopButton is not null) _stopButton.IsEnabled = CanStopGame;
    }

    private partial void ShowStopArmed(bool armed)
    {
        if (_stopButton is not null) _stopButton.Text = armed ? "再按一次结束" : "结束游戏";
    }

    private partial void ShowWrap(bool wrap)
    {
        if (_wrapCheck is not null && _wrapCheck.Checked != wrap) _wrapCheck.Checked = wrap;
    }

    private partial void ShowCopied(bool copied)
    {
        if (_copyButton is not null) _copyButton.Text = copied ? "已复制" : "复制日志";
    }

    /// <summary>The title's colour, fainter, for the instance name beside it.</summary>
    private sealed class FadeBrush(double opacity) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            if (value is not SolidColorBrush brush) return value;
            var faded = new SolidColorBrush(brush.Color) { Opacity = opacity };
            faded.Freeze();
            return faded;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
