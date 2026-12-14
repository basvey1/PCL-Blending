// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// The workbench's log window, built like the launcher itself: a header in the rail's material (tinted with the sidebar
/// colour) and, below a transparent gap, a body like the launcher's (its wallpaper, or its glass over the desktop blur)
/// holding the log on the launcher's own card. Both are rounded and the window is cut to them, as the launcher is.
/// Every brush, tint, density and the wallpaper are the launcher's, live: changing the theme settings changes this too.
/// </summary>
internal sealed partial class MinecraftLaunchLogWindow
{
    private const double HeaderHeight = 108, GlassGap = 12, GlassRadius = 12;
    private const double LogBlur = 24;
    private const string TerminalGlyph = "M3,5 L6.5,8 L3,11 M8.5,11.5 H13";
    private const string ExportGlyph = "M8,1.5 V10 M4.5,6.5 L8,10 L11.5,6.5 M1.5,10 V14 H14.5 V10";
    private const string CopyGlyph = "M5.5,5.5 H12.5 A1,1 0 0 1 13.5,6.5 V13.5 A1,1 0 0 1 12.5,14.5 H5.5 A1,1 0 0 1 4.5,13.5 V6.5 A1,1 0 0 1 5.5,5.5 Z M2.5,10.5 V3.5 A1,1 0 0 1 3.5,2.5 H10.5";
    private const string LauncherGlyph = "M2.5,4 A1,1 0 0 1 3.5,3 H12.5 A1,1 0 0 1 13.5,4 V12 A1,1 0 0 1 12.5,13 H3.5 A1,1 0 0 1 2.5,12 Z M2.5,6 H13.5 M6,9.5 H10";
    private const string StopGlyph = "M4.5,4.5 H11.5 V11.5 H4.5 Z";
    private Ellipse? _stateDot;
    private TextBlock? _stateText, _copyText, _stopText;
    private Button? _stopButton;
    private CheckBox? _wrapSwitch;
    private GlassPageResources? _glassResources;
    private GlassSurface? _header;
    private Grid? _bodyFrame;
    private Image? _wallpaper;
    private GlassWindowBackdrop? _backdrop;
    private Border? _allChip;
    private FrameworkElement? _headerContent, _logCard;
    private readonly Dictionary<LaunchLogKind, (Border Chip, TextBlock Count)> _kindChips = new();

    private partial UIElement BuildContent()
    {
        var view = _launcher.GlassView;
        // Per-pixel alpha keeps curved edges smooth and lets the native blur follow two separate surfaces.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowChrome.GetWindowChrome(this).CaptionHeight = HeaderHeight;
        var root = _entranceHost = new Grid { UseLayoutRounding = true };
        // The launcher's live palette, tints, button styles and icons: a change of theme or of the sidebar colour
        // reaches this window as it happens.
        root.Resources.MergedDictionaries.Add(view.Resources);
        _glassResources = new GlassPageResources(root);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GlassGap) });
        root.RowDefinitions.Add(new RowDefinition());

        // The header is the rail's own material (its tint and fallback colour), kept see-through: the desktop shows
        // through it frosted, as through the rail when no wallpaper fills the launcher.
        _header = new GlassSurface {
            CornerRadius = new CornerRadius(GlassRadius), BorderThickness = new Thickness(1), HighlightOpacity = 0,
            IsBackdropSurface = true, Child = _headerContent = BuildGlassHeader(root)
        };
        _header.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
        _header.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        // A detached rail looks through to the desktop, never into the body's custom wallpaper.
        foreach (var property in new[] { GlassSurface.TintOpacityProperty, GlassMaterial.FallbackColorProperty,
                     GlassMaterial.FallbackBrushProperty, GlassMaterial.MinimumBackdropOpacityProperty })
            _header.SetBinding(property, From(view.NavigationSurface, property));
        _header.PaintsWallpaper = false;
        GlassMaterial.SetWallpaperSource(_header, null);
        GlassMaterial.SetWallpaperHost(_header, null);
        root.Children.Add(_header);

        // The body is the launcher's body: its glass over the desktop blur, its wallpaper over that, and its card.
        _bodyFrame = new Grid();
        Grid.SetRow(_bodyFrame, 2);
        // The launcher's body keeps no base under a wallpaper of its own; over the desktop blur it keeps the shell's.
        _bodyFrame.SetBinding(GlassMaterial.MinimumBackdropOpacityProperty, From(view.BodyFrame, GlassMaterial.MinimumBackdropOpacityProperty));
        _bodyFrame.SetBinding(GlassMaterial.AlphaFallbackProperty, From(view.BodyFrame, GlassMaterial.AlphaFallbackProperty));
        _bodyFrame.SetBinding(Panel.BackgroundProperty, From(view.BodyFrame, Border.BackgroundProperty));
        var bodyClip = new RectangleGeometry { RadiusX = GlassRadius, RadiusY = GlassRadius };
        _bodyFrame.Clip = bodyClip;
        _bodyFrame.SizeChanged += (_, args) => bodyClip.Rect = new Rect(args.NewSize);
        var bodyGlass = new GlassSurface { CornerRadius = new CornerRadius(GlassRadius), HighlightOpacity = 0, IsBackdropSurface = true, IsHitTestVisible = false };
        bodyGlass.SetResourceReference(Border.BackgroundProperty, "GlassMainBrush");
        bodyGlass.SetBinding(GlassSurface.TintOpacityProperty, From(view.ApplicationBackdrop, GlassSurface.TintOpacityProperty));
        bodyGlass.SetBinding(GlassSurface.PaintsWallpaperProperty, From(view.ApplicationBackdrop, GlassSurface.PaintsWallpaperProperty));
        bodyGlass.SetBinding(GlassSurface.BlurRadiusProperty, From(view.ApplicationBackdrop, GlassSurface.BlurRadiusProperty));
        bodyGlass.SetBinding(VisibilityProperty, From(view.ApplicationBackdrop, VisibilityProperty));
        _wallpaper = new Image { IsHitTestVisible = false, Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _wallpaper.SetBinding(Image.SourceProperty, From(view.WallpaperImage, Image.SourceProperty));
        _wallpaper.SetBinding(OpacityProperty, From(view.WallpaperImage, OpacityProperty));
        _wallpaper.SetBinding(EffectProperty, From(view.WallpaperImage, EffectProperty));
        _wallpaper.SetBinding(VisibilityProperty, From(view.WallpaperImage, VisibilityProperty));
        // The card of the launcher's pages: see-through frosted glass over the wallpaper, with the slight share of the
        // sidebar colour the pages' cards take.
        var card = new GlassSurface {
            CornerRadius = new CornerRadius(GlassRadius), BorderThickness = new Thickness(1), HighlightOpacity = 0,
            BlurRadius = LogBlur, TintOpacity = 1, Margin = new Thickness(12), Child = BuildGlassLogCard()
        };
        _logCard = card;
        // GlassCardBrush already includes panel density. Protect small, coloured log text on bright wallpaper
        // even when the user has turned the shared tint down to zero.
        card.SetResourceReference(Border.BackgroundProperty, "GlassCardBrush");
        GlassMaterial.SetOpacityMultiplier(card, 1);
        GlassMaterial.SetMinimumBackdropOpacity(card, .74);
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        var outline = new Border { CornerRadius = new CornerRadius(GlassRadius), BorderThickness = new Thickness(1), IsHitTestVisible = false };
        outline.SetResourceReference(Border.BorderBrushProperty, "GlassOutlineBrush");
        _bodyFrame.Children.Add(_wallpaper);
        _bodyFrame.Children.Add(bodyGlass);
        _bodyFrame.Children.Add(card);
        _bodyFrame.Children.Add(outline);
        root.Children.Add(_bodyFrame);

        // The material follows the launcher's: the wallpaper the cards frost, the panel density (opacity setting), the
        // fallback colour and the transparency rules.
        foreach (DependencyProperty property in new[] { GlassMaterial.WallpaperSourceProperty, GlassMaterial.OpacityMultiplierProperty,
                     GlassMaterial.MinimumBackdropOpacityProperty, GlassMaterial.FallbackColorProperty, GlassMaterial.FallbackBrushProperty,
                     GlassMaterial.AlphaFallbackProperty })
            root.SetBinding(property, From(view.ShellRoot, property));
        GlassMaterial.SetIsEnabled(root, true);
        GlassMaterial.SetWallpaperHost(root, _wallpaper);
        _output.ItemContainerStyle = LineStyle("GlassPresentationHover", "GlassPresentationSelected", 6);
        _output.SetResourceReference(ForegroundProperty, "GlassPresentationText");

        // Only clip the native companion. An integer HWND region would cut off WPF's antialiased edge pixels.
        SizeChanged += (_, _) => QueueGlassRegions();
        StateChanged += (_, _) => QueueGlassRegions();
        DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image)).AddValueChanged(_wallpaper, OnWallpaperChanged);
        Closed += (_, _) => {
            DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image)).RemoveValueChanged(_wallpaper, OnWallpaperChanged);
            _backdrop?.Dispose();
            _backdrop = null;
        };
        PCLLF.Presentation.Foundation.LegacyThemePalette.Watch(root, () => {
            RefreshGlassBackdrop();
            // After the launcher has taken the new theme: its brushes then hold the colours to read.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncGlassTheme(root, force: true));
        });
        // The sidebar colour, its strength, the panel density and the wallpaper's brightness change the launcher's
        // palette without a theme change: follow it while the window is up (each pass is a cheap comparison).
        var themeSync = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
        themeSync.Tick += (_, _) => { if (WindowState != WindowState.Minimized) SyncGlassTheme(root, force: false); };
        Loaded += (_, _) => themeSync.Start();
        Closed += (_, _) => themeSync.Stop();
        ApplyGlassPalette(root);
        return root;

        static Binding From(DependencyObject source, DependencyProperty property) =>
            new() { Source = source, Path = new PropertyPath(property), Mode = BindingMode.OneWay };
    }

    // ---------- Window shape and desktop blur ----------

    private void OnWallpaperChanged(object? sender, EventArgs args)
    {
        UpdateDesktopBackdropFlags();
        QueueGlassRegions();
    }

    // The launcher's rule: native blur behind the glass unless performance mode is on; the body takes it only when no
    // wallpaper covers it.
    private void RefreshGlassBackdrop()
    {
        if (_closed) return;
        if (_launcher.GlassView.PerformanceMode) {
            _backdrop?.Dispose();
            _backdrop = null;
        } else if (_backdrop is null) {
            GlassMaterial.SetDesktopBackdropEnabled(this, true);
            _backdrop = GlassWindowBackdrop.Attach(this, new GlassBackdropOptions {
                UseDarkTheme = ModTheme.IsDarkTheme, ManageWindowRegion = false, EnableExperimentalWin10Backdrop = true,
                DarkFallbackColor = Color.FromRgb(24, 24, 24), RegionsForClientSize = _ => BackdropRegions()
            });
            _backdrop.StatusChanged += (_, _) => {
                if (_backdrop is { } backdrop) MeloongCore.Logger.Info($"游戏日志窗口背景材质：{backdrop.Status}; {backdrop.DiagnosticMessage}");
                UpdateDesktopBackdropFlags();
            };
        }
        _backdrop?.SetDarkTheme(ModTheme.IsDarkTheme);
        UpdateDesktopBackdropFlags();
        QueueGlassRegions();
    }

    private void UpdateDesktopBackdropFlags()
    {
        if (Content is not FrameworkElement root || _bodyFrame is null || _wallpaper is null) return;
        bool active = _backdrop?.HasDesktopBackdrop == true;
        GlassMaterial.SetDesktopBackdropEnabled(root, active);
        GlassMaterial.SetDesktopBackdropEnabled(_bodyFrame, active && _wallpaper.Source is null);
    }

    private void QueueGlassRegions() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SyncGlassRegions);

    private void SyncGlassRegions()
    {
        if (_closed || !IsLoaded) return;
        _backdrop?.SetRegions(BackdropRegions());
    }

    private GlassWindowRegion[] SurfaceRegions()
    {
        if (_header is not { ActualWidth: > 0, ActualHeight: > 0 } header || _bodyFrame is not { ActualWidth: > 0, ActualHeight: > 0 } body) return [];
        const double radius = GlassRadius;
        try {
            return [
                new GlassWindowRegion(header.TransformToAncestor(this).TransformBounds(new Rect(header.RenderSize)), radius),
                new GlassWindowRegion(body.TransformToAncestor(this).TransformBounds(new Rect(body.RenderSize)), radius)
            ];
        }
        catch (InvalidOperationException) { return []; }
    }

    private IReadOnlyList<GlassWindowRegion> BackdropRegions()
    {
        GlassWindowRegion[] shape = SurfaceRegions();
        if (shape.Length == 0) return shape;
        return _wallpaper?.Source is null ? shape : [shape[0]];
    }

    // ---------- Header ----------

    // Title, state and the window buttons above; the gauges and the actions below.
    private FrameworkElement BuildGlassHeader(FrameworkElement root)
    {
        var header = new Grid { Margin = new Thickness(14, 8, 10, 10) };
        header.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        header.RowDefinitions.Add(new RowDefinition());

        var top = new DockPanel { LastChildFill = false };
        var minimize = WindowButton(root, "最小化", () => WindowState = WindowState.Minimized);
        var dash = new Border { Width = 14, Height = 1.5 };
        dash.SetBinding(Border.BackgroundProperty, new Binding("Foreground") { Source = minimize });
        minimize.Content = dash;
        minimize.Margin = new Thickness(0, 0, 4, 0);
        var close = WindowButton(root, "关闭", Close);
        close.Content = new Path { Style = (Style)root.FindResource("GlassPath"), Data = (Geometry)root.FindResource("IconClose"), Width = 14, Height = 14 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { minimize, close } };
        WindowChrome.SetIsHitTestVisibleInChrome(buttons, true);
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);

        var glyph = GlyphPath(TerminalGlyph, 16);
        glyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var badge = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Child = glyph,
            VerticalAlignment = VerticalAlignment.Center };
        Field(badge);
        var title = new TextBlock { FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        title.Inlines.Add(new System.Windows.Documents.Run("游戏日志") { FontWeight = FontWeights.SemiBold });
        var instance = new System.Windows.Documents.Run("   " + _instance) { FontSize = 13 };
        instance.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "GlassPresentationSecondary");
        title.Inlines.Add(instance);
        _stateDot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        _stateText = new TextBlock { FontSize = 12, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _stateText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 4, 11, 4), BorderThickness = new Thickness(1),
            Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _stateDot, _stateText } } };
        Field(pill);
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { badge, title, pill } });
        header.Children.Add(top);

        var bottom = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement actions = BuildGlassActions(root);
        DockPanel.SetDock(actions, Dock.Right);
        bottom.Children.Add(actions);
        bottom.Children.Add(BuildMeters(GlassMeter));
        Grid.SetRow(bottom, 1);
        header.Children.Add(bottom);
        return header;
    }

    private static Button WindowButton(FrameworkElement root, string name, Action click)
    {
        var button = new Button { Style = (Style)root.FindResource("GlassCircleButton"), ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    // A gauge on a small plate: its name and value, and the trend of the last readings beside them.
    private static Border GlassMeter(UsageMeter meter)
    {
        meter.Label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        meter.Value.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        meter.Value.FontSize = 15;
        meter.Value.MinWidth = 60;
        var numbers = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { meter.Label, meter.Value } };
        var trend = new Grid { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { meter.Area, meter.Trend } };
        var plate = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 0, 8, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { numbers, trend } } };
        Field(plate);
        plate.SizeChanged += (_, e) => trend.Visibility = e.NewSize.Width >= 154 ? Visibility.Visible : Visibility.Collapsed;
        return plate;
    }

    // Game and file actions. Reading preferences live next to the log filters.
    private FrameworkElement BuildGlassActions(FrameworkElement root)
    {
        var export = ActionButton(root, ExportGlyph, ExportLabel, ExportTip, out var caption);
        export.Click += (_, _) => ExportStack();
        _exportButton = export;
        _setExportText = text => caption.Text = text;

        Button copy = ActionButton(root, CopyGlyph, "复制", "复制全部保留的日志，包含已筛掉的内容。按 Ctrl+C 复制选中文字。", out _copyText);
        copy.Click += (_, _) => CopyLines();
        Button launcher = ActionButton(root, LauncherGlyph, "显示启动器", "将启动器窗口调至前台", out _);
        launcher.Click += (_, _) => BringLauncherToFront();
        _stopButton = ActionButton(root, StopGlyph, "结束游戏", "强制结束正在运行的游戏，未保存的进度会丢失", out _stopText);
        _stopButton.Margin = new Thickness(0);
        _stopButton.Click += (_, _) => StopGame();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { export, copy, launcher, _stopButton } };
        WindowChrome.SetIsHitTestVisibleInChrome(actions, true);
        return actions;
    }

    private static Border LogSwitch(string name, string tip, bool initial, Action<bool> change, out CheckBox control)
    {
        var label = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var toggle = control = new CheckBox { Style = GlassDialogControls.Style("GlassPresentationSwitch"),
            VerticalAlignment = VerticalAlignment.Center, IsChecked = initial };
        System.Windows.Automation.AutomationProperties.SetName(toggle, name);
        toggle.Checked += (_, _) => change(true);
        toggle.Unchecked += (_, _) => change(false);
        var pill = new Border { Padding = new Thickness(12, 0, 8, 0), Height = 36, CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = tip,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, toggle } } };
        Field(pill);
        pill.MouseEnter += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover");
        pill.MouseLeave += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        pill.MouseLeftButtonUp += (_, args) => { if (!toggle.IsMouseOver) toggle.IsChecked = toggle.IsChecked != true; args.Handled = true; };
        return pill;
    }

    private static Button ActionButton(FrameworkElement root, string glyph, string text, string tip, out TextBlock caption)
    {
        // The workbench pages' own button: its translucent field, state layer and press feedback.
        var button = new Button { Style = GlassDialogControls.Style("GlassPresentationButton"), Padding = new Thickness(12, 0, 14, 0), Height = 36,
            FontSize = 13, Margin = new Thickness(0, 0, 8, 0), ToolTip = tip };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.SetResourceReference(ForegroundProperty, "GlassPresentationText");
        caption = new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        caption.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        Path icon = GlyphPath(glyph, 15);
        icon.Style = (Style)root.FindResource("GlassPath");
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, caption } };
        return button;
    }

    private static Path GlyphPath(string data, double size) => new() {
        Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        VerticalAlignment = VerticalAlignment.Center
    };

    // ---------- Log card ----------

    // The kinds to show above the log, then the log.
    private FrameworkElement BuildGlassLogCard()
    {
        var card = new Grid();
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition());
        var filters = new WrapPanel { Margin = new Thickness(12, 10, 12, 8) };
        _allChip = KindChip("全部", null, out _);
        _allChip.MouseLeftButtonUp += (_, args) => { SetShownKinds(LaunchLogKind.All); args.Handled = true; };
        filters.Children.Add(_allChip);
        foreach (LaunchLogKind kind in Kinds) {
            Border chip = KindChip(KindName(kind), KindBrush(kind), out TextBlock count);
            LaunchLogKind chosen = kind;
            // From "all", a kind is picked on its own; after that each press adds or removes it.
            chip.MouseLeftButtonUp += (_, args) => {
                LaunchLogKind next = _shownKinds == LaunchLogKind.All ? chosen : _shownKinds ^ chosen;
                SetShownKinds(next == LaunchLogKind.None ? LaunchLogKind.All : next);
                args.Handled = true;
            };
            _kindChips[kind] = (chip, count);
            filters.Children.Add(chip);
        }
        var row = new DockPanel();
        var follow = LogSwitch("自动滚动", "跟随最新日志，上翻时暂停，回到底部后恢复", _autoScroll, SetAutoScroll, out _);
        follow.Margin = new Thickness(4, 6, 12, 6);
        DockPanel.SetDock(follow, Dock.Right);
        row.Children.Add(follow);
        var wrap = LogSwitch("自动换行", "长行在窗口宽度处换行，续行与正文对齐", _wrap,
            value => { if (_wrap != value) SetWrap(value); }, out _wrapSwitch);
        wrap.Margin = new Thickness(4, 6, 4, 6);
        DockPanel.SetDock(wrap, Dock.Right);
        row.Children.Add(wrap);
        row.Children.Add(filters);
        card.Children.Add(row);
        var rule = new Border { Height = 1, Margin = new Thickness(12, 0, 12, 0), Opacity = .7 };
        rule.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        Grid.SetRow(rule, 1);
        card.Children.Add(rule);
        _output.Margin = new Thickness(2, 2, 2, 2);
        Grid.SetRow(_output, 2);
        card.Children.Add(_output);
        ShowShownKinds(_shownKinds);
        return card;
    }

    private static Border KindChip(string name, Brush? dot, out TextBlock count)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (dot is not null) content.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = dot, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        content.Children.Add(label);
        count = new TextBlock { FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        count.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        content.Children.Add(count);
        var chip = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Child = content };
        System.Windows.Automation.AutomationProperties.SetName(chip, "筛选：" + name);
        chip.MouseEnter += (_, _) => { if (chip.Tag is not true) chip.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover"); };
        chip.MouseLeave += (_, _) => { if (chip.Tag is not true) chip.Background = Brushes.Transparent; };
        return chip;
    }

    private static void MarkChip(Border chip, bool selected)
    {
        chip.Tag = selected;
        if (selected) {
            chip.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
            chip.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        } else {
            if (chip.IsMouseOver) chip.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover");
            else chip.Background = Brushes.Transparent;
            chip.BorderBrush = Brushes.Transparent;
        }
    }

    private partial void ShowShownKinds(LaunchLogKind kinds)
    {
        if (_allChip is not null) MarkChip(_allChip, kinds == LaunchLogKind.All);
        foreach ((LaunchLogKind kind, (Border chip, _)) in _kindChips) MarkChip(chip, kinds != LaunchLogKind.All && (kinds & kind) != 0);
    }

    private partial void ShowKindCounts()
    {
        foreach ((LaunchLogKind kind, (_, TextBlock count)) in _kindChips) {
            string text = KindCount(kind).ToString();
            if (count.Text != text) count.Text = text;
        }
    }

    // ---------- Opening ----------

    partial void AddEntranceBackdrop(Grid overlay, DoubleAnimation fade)
    {
        // Centre inside the wallpaper, leaving the transparent gap and the header independent.
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GlassGap) });
        overlay.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(overlay.Children[0], 2);
        var frost = new GlassSurface {
            CornerRadius = new CornerRadius(GlassRadius), HighlightOpacity = 0, BlurRadius = LogBlur,
            TintOpacity = 1, IsBackdropSurface = true, IsHitTestVisible = false
        };
        // The header carries the sidebar hue. Keep the logo on a neutral black/white theme base.
        frost.SetResourceReference(Border.BackgroundProperty, "GlassSplashBrush");
        GlassMaterial.SetOpacityMultiplier(frost, 1);
        GlassMaterial.SetMinimumBackdropOpacity(frost, .86);
        Grid.SetRow(frost, 2);
        overlay.Children.Insert(0, frost);
        frost.BeginAnimation(OpacityProperty, fade);
        overlay.Children.Add(WelcomeTitle(fade.BeginTime!.Value.TotalMilliseconds, "GlassTextBrush", 23, "GlassBrandFont"));
    }

    // The launcher's own motion setting; performance mode keeps the window still, as it keeps the launcher.
    private partial bool EntranceAllowed() => PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation && !_launcher.GlassView.PerformanceMode;

    // The glass stays in place (it is the window's shape); what it holds rises in.
    private partial FrameworkElement[] EntranceLayers() => _headerContent is null || _logCard is null ? [] : [_headerContent, _logCard];

    private partial string EntranceLogoBrushKey => "GlassTextBrush";
    private partial string EntranceTextBrushKey => "GlassPresentationText";

    // ---------- Colours and state ----------

    private (int Revision, Color Text, bool Performance)? _glassTheme;

    private void SyncGlassTheme(FrameworkElement root, bool force)
    {
        if (_closed || _glassResources is null) return;
        var view = _launcher.GlassView;
        Color text = root.TryFindResource("GlassTextBrush") is Brush brush ? ThemeTransition.PaletteTarget(brush) ?? default : default;
        var theme = (view.PanelTintRevision, text, view.PerformanceMode);
        if (!force && _glassTheme == theme) return;
        bool performanceChanged = _glassTheme is { } previous && previous.Performance != theme.PerformanceMode;
        _glassTheme = theme;
        // The pages' card fill takes the panel tint and density; the log's colours follow the text colour.
        _glassResources.ApplyPalette();
        ApplyGlassPalette(root);
        if (performanceChanged) RefreshGlassBackdrop();
    }

    // The log's colours and the gauges' hues follow the launcher's text colours (light or dark).
    private void ApplyGlassPalette(FrameworkElement root)
    {
        Color text = Target(root, "GlassTextBrush") ?? Color.FromRgb(244, 244, 244);
        Color secondary = Target(root, "GlassSecondaryTextBrush") ?? Color.FromRgb(184, 184, 184);
        bool dark = text.R + text.G + text.B > 480;
        _palette.Apply(dark, text, secondary, dark ? Color.FromRgb(0x8A, 0xB4, 0xF8) : Color.FromRgb(0x25, 0x63, 0xEB));
        Tint(_cpuMeter, dark ? Color.FromRgb(0x5A, 0xAE, 0xFA) : Color.FromRgb(0x1F, 0x7A, 0xE0));
        Tint(_gpuMeter, dark ? Color.FromRgb(0xB3, 0x96, 0xFB) : Color.FromRgb(0x7C, 0x5C, 0xE0));
        Tint(_memoryMeter, dark ? Color.FromRgb(0x4C, 0xCB, 0x94) : Color.FromRgb(0x18, 0x9C, 0x6A));
        ShowStopArmed(_stopArmed);

        static Color? Target(FrameworkElement root, string key) =>
            root.TryFindResource(key) is Brush brush ? ThemeTransition.PaletteTarget(brush) : null;
        static void Tint(UsageMeter meter, Color color) {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            meter.Trend.Stroke = brush;
            meter.Area.Fill = brush;
        }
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

    // Armed: the pages' danger fill asking for the second press. Otherwise the danger colour on the ordinary field.
    private partial void ShowStopArmed(bool armed)
    {
        if (_stopButton is null || _stopText is null) return;
        _stopText.Text = armed ? "再按一次结束" : "结束游戏";
        if (armed) {
            _stopButton.SetResourceReference(BackgroundProperty, "GlassPresentationDanger");
            _stopButton.Foreground = Brushes.White;
            _stopButton.BorderBrush = Brushes.Transparent;
        } else {
            _stopButton.ClearValue(BackgroundProperty);
            _stopButton.ClearValue(BorderBrushProperty);
            _stopButton.SetResourceReference(ForegroundProperty, "GlassPresentationDanger");
        }
    }

    // The pages' control field: a translucent fill and its fine outline.
    private static void Field(Border border)
    {
        border.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        border.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
    }

    private partial void ShowWrap(bool wrap)
    {
        if (_wrapSwitch is not null && _wrapSwitch.IsChecked != wrap) _wrapSwitch.IsChecked = wrap;
    }

    private partial void ShowCopied(bool copied)
    {
        if (_copyText is not null) _copyText.Text = copied ? "已复制" : "复制";
    }
}
