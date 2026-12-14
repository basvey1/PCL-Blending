// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Instance = PCL.ModMinecraft.McInstance;
using Path = System.Windows.Shapes.Path;
using Tone = PCLCS.ModDependencyTone;

namespace PCL;

/// <summary>
/// Batch download of favorites in two steps inside one dialog: choose the target instance from the current game
/// folder (the selected instance first), then — only after confirming it — match each favorite to that instance's
/// game version and loaders and resolve required prerequisites with the single-download resolver
/// (<see cref="FavoriteModBatch.Preview"/>). Nothing is written until the final confirmation.
/// </summary>
internal sealed class GlassFavoriteBatchView : Grid, IGlassDialogContent, IGlassDialogFlow {
    private const double StepTravel = 28;
    private static readonly ControlTemplate PlainRadio = CreatePlainRadio();

    private readonly ResourceFavorite[] _entries;
    private readonly ResourceTypes _type;
    private readonly string _kind;
    private readonly Dictionary<Instance, ImageSource?> _icons = new();
    private readonly Dictionary<Instance, (Image Icon, TextBlock Count)> _details = new();
    private readonly CancellationTokenSource _picker = new();
    private readonly StackPanel _instances = new();
    private readonly TextBlock _readingMore = Text("正在读取其他实例……", 12, FontWeights.Normal, "GlassPresentationSecondary", top: 4);
    private FrameworkElement? _search;
    // Built-in (pack) instance icons convert through System.Drawing; decode each once per session on the UI thread.
    private static readonly Dictionary<string, ImageSource?> PackIcons = new(StringComparer.OrdinalIgnoreCase);
    private static ImageSource? _noIcon;
    private readonly Instance? _current;
    private readonly StepMarker _pickMarker, _checkMarker;
    private readonly Border _connector = new() { Height = 1.4, Width = 26, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _stepHost = new();
    private readonly TranslateTransform _stepShift = new();
    private readonly SpringMotion _stepMotion;
    private readonly Grid _pickPage = new(), _checkPage;
    private readonly List<(RadioButton Radio, Instance Instance)> _cards = new();
    private ComboBox? _worlds;
    private readonly ContentControl _checkTarget = new() { Focusable = false };
    private readonly ContentControl _checkBody = new() { Focusable = false };
    private ProgressBar? _progress;
    private TextBlock? _progressText;
    private string[] _worldPaths = [];
    private Instance? _target;
    private CancellationTokenSource? _work;
    private int _step = 1, _revision, _direction = 1;
    private bool _closed;

    public double PreferredWidth => 660;
    public bool CanConfirm => _step == 1 ? _target is not null && (_worlds is null || SelectedWorld is not null) : Preview is { CanStart: true };
    public string ConfirmText => _step == 1 ? "开始检测" : "下载并安装";
    public bool CanGoBack => _step == 2;
    public event EventHandler? ConfirmationChanged;
    internal FavoriteBatchPreview? Preview { get; private set; }
    private string? SelectedWorld => _worlds is { SelectedIndex: >= 0 } worlds && worlds.SelectedIndex < _worldPaths.Length ? _worldPaths[worlds.SelectedIndex] : null;

    internal static async Task RunAsync(IReadOnlyList<ResourceFavorite> favorites, ResourceTypes type, Action? installed)
    {
        string kind = FavoriteModBatch.KindName(type);
        var entries = FavoriteModBatch.Selected(favorites, type);
        if (entries.Length == 0) return;
        try {
            if (type == ResourceTypes.Mod && !ModModpackMode.ConfirmModAction("批量安装收藏 Mod")) return;
            await Task.Yield();
            GlassFavoriteBatchView? view = null;
            int result;
            try {
                result = ModMain.MyMsgBoxConfirmContent("", "批量下载收藏的" + Spaced(kind), "开始检测",
                    () => view = new GlassFavoriteBatchView(entries, type),
                    CancelText: "取消", ThirdText: "上一步", IsWarn: false);
            } finally { view?.Close(); }
            if (result != 1 || view?.Preview is not { CanStart: true } preview) return;
            FavoriteModBatch.Start(preview, installed);
            ModMain.Hint($"已开始下载 {CountText(preview.Count, kind)}" + (preview.DependencyCount > 0 ? $"和 {preview.DependencyCount} 个前置" : "") +
                $"到 {preview.Target.Name}。", ModMain.HintType.Green);
        } catch (Exception error) {
            MeloongCore.Logger.Warn(error, "无法开始批量下载收藏" + kind);
            ModMain.MyMsgBox(error.Message, "批量下载收藏", "确定", IsWarn: true);
        }
    }


    private static bool IsPackIcon(string? address) => address is not null &&
        (address.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("/LivingPCL;component/", StringComparison.OrdinalIgnoreCase));

    // File icons decode into frozen bitmaps, which is safe on a worker thread; pack icons wait for the UI thread.
    private static ImageSource? PreloadIcon(Instance instance)
    {
        try { return IsPackIcon(instance.Logo) ? null : GlassShellRuntime.LoadInstanceIcon(instance.Logo, instance.PathVersion); }
        catch (Exception) { return null; }
    }

    private ImageSource? IconOf(Instance instance)
    {
        if (_icons.TryGetValue(instance, out var icon) && icon is not null) return icon;
        if (!IsPackIcon(instance.Logo)) return null;
        if (!PackIcons.TryGetValue(instance.Logo!, out icon)) PackIcons[instance.Logo!] = icon = GlassShellRuntime.LoadInstanceIcon(instance.Logo, instance.PathVersion);
        return icon;
    }

    internal static ImageSource NoIcon()
    {
        if (_noIcon is not null) return _noIcon;
        ImageSource image = new MyBitmap(ModBase.PathImage + "Icons/NoIcon.png");
        if (image.CanFreeze) image.Freeze();
        return _noIcon = image;
    }

    private static string Spaced(string kind) => kind == "Mod" ? " Mod" : kind;
    private static string CountText(int count, string kind) => $"{count} 个{Spaced(kind)}";

    internal GlassFavoriteBatchView(ResourceFavorite[] entries, ResourceTypes type)
    {
        _entries = entries;
        _type = type;
        _kind = FavoriteModBatch.KindName(type);
        _current = ModMinecraft.McInstanceSelected;
        Height = 500;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        // Header: what is being installed, and where the flow is.
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16), LastChildFill = true };
        _pickMarker = new StepMarker(1, "选择实例");
        _checkMarker = new StepMarker(2, "检查兼容");
        var steps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { _pickMarker.Element, _connector, _checkMarker.Element } };
        DockPanel.SetDock(steps, Dock.Right);
        header.Children.Add(steps);
        header.Children.Add(SelectionStrip());
        Children.Add(header);

        _stepHost.RenderTransform = _stepShift;
        SetRow(_stepHost, 1);
        Children.Add(_stepHost);
        // Building a step can hold the UI thread for a frame or two; cap each frame's advance so the slide is still seen.
        _stepMotion = new SpringMotion(_stepHost, 1, ApplyStepPose, MotionTokens.Reveal) { MaxFrameSeconds = 1 / 60d };

        _checkPage = BuildCheckPage();
        _stepHost.Children.Add(_pickPage);
        UpdateMarkers();
        var loading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        loading.Children.Add(LoadingIcon());
        loading.Children.Add(PickMessage("正在读取游戏实例……"));
        _pickPage.Children.Add(loading);
        Loaded += LoadTargets;
        Unloaded += (_, _) => Close();

        async void LoadTargets(object sender, RoutedEventArgs args) {
            Loaded -= LoadTargets;
            if (_closed) return;
            var token = _picker.Token;
            try {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
                await FavoriteModBatch.ReadTargetsAsync(type, _current, AppendTargets, token);
                if (_closed) return;
                if (_cards.Count == 0) {
                    _pickPage.Children.Clear();
                    _pickPage.Children.Add(PickMessage(FavoriteModBatch.NoTargets(type)));
                    return;
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            } catch (Exception error) {
                if (_closed) return;
                MeloongCore.Logger.Warn(error, "读取批量下载实例失败");
                if (_cards.Count > 0) { ModMain.Hint("部分实例读取失败，仍可使用已列出的实例。"); return; }
                _pickPage.Children.Clear();
                _pickPage.Children.Add(PickMessage("读取实例失败：" + error.Message));
            } finally {
                _readingMore.Visibility = Visibility.Collapsed;
                if (_search is not null && _cards.Count > 6) _search.Visibility = Visibility.Visible;
            }
        }
    }

    private static TextBlock PickMessage(string message) {
        var text = Text(message, 15, FontWeights.SemiBold, "GlassPresentationText", top: 14);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextAlignment = TextAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        return text;
    }

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        _picker.Cancel();
        Stop();
        _stepMotion.Dispose();
    }

    private void Stop()
    {
        _work?.Cancel();
        _work = null;
    }

    private void Changed() => ConfirmationChanged?.Invoke(this, EventArgs.Empty);

    #region Flow

    public bool Advance()
    {
        if (_step == 2) return Preview is { CanStart: true };
        if (!CanConfirm) return false;
        Show(2);
        StartCheck();
        return false;
    }

    public void GoBack()
    {
        if (_step != 2) return;
        Stop();
        _revision++;
        Preview = null;
        Show(1);
    }

    private void Show(int step)
    {
        _direction = step > _step ? 1 : -1;
        _step = step;
        _stepHost.Children.Clear();
        _stepHost.Children.Add(step == 1 ? _pickPage : _checkPage);
        UpdateMarkers();
        _stepMotion.Snap(0);
        _stepMotion.Retarget(1, MotionPreferences.Suppressed);
        Changed();
    }

    private void ApplyStepPose(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        _stepHost.Opacity = p;
        _stepShift.X = _direction * StepTravel * (1 - p);
    }

    private void UpdateMarkers()
    {
        _pickMarker.Apply(_step == 1 ? StepState.Active : StepState.Done);
        _checkMarker.Apply(_step == 2 ? StepState.Active : StepState.Pending);
        _connector.SetResourceReference(Border.BackgroundProperty, _step == 2 ? "GlassPresentationAccent" : "GlassPresentationSeparator");
    }

    #endregion

    #region Header

    private FrameworkElement SelectionStrip()
    {
        var icons = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var shown = _entries.Take(5).ToArray();
        for (int index = 0; index < shown.Length; index++) {
            var image = new Image { Width = 26, Height = 26, Stretch = Stretch.UniformToFill,
                Source = NoIcon(), Clip = new RectangleGeometry(new Rect(0, 0, 26, 26), 7, 7) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var ring = new Border { Child = image, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(index * 19, 0, 0, 0) };
            ring.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationDialogFill");
            ring.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
            SetZIndex(ring, shown.Length - index);
            icons.Children.Add(ring);
            LoadThumbnail(image, new ResourceProject(shown[index].ProjectJson));
        }
        var title = new TextBlock { Text = "已选 " + CountText(_entries.Length, _kind), FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        string names = string.Join("、", _entries.Take(3).Select(entry => entry.Name)) + (_entries.Length > 3 ? " 等" : "");
        var subtitle = new TextBlock { Text = names, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var strip = new DockPanel();
        DockPanel.SetDock(icons, Dock.Left);
        strip.Children.Add(icons);
        strip.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitle } });
        return strip;
    }

    private static async void LoadThumbnail(Image image, ResourceProject project)
    {
        try {
            if (await ResourceThumbnails.ReadAsync(project) is { } source) image.Source = source;
        } catch (Exception error) { MeloongCore.Logger.Warn(error, "加载收藏图标失败"); }
    }

    internal enum StepState { Pending, Active, Done }

    internal sealed class StepMarker
    {
        private readonly Border _badge = new() { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.2) };
        private readonly TextBlock _number, _label;
        private readonly Path _check = new() { Data = Geometry.Parse("M5.5,10.2 L8.6,13.2 L14.5,7"), StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 20, Height = 20, Margin = new Thickness(-1.2) };
        internal FrameworkElement Element { get; }

        internal StepMarker(int number, string label)
        {
            _number = new TextBlock { Text = number.ToString(), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _check.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
            _badge.Child = new Grid { Children = { _number, _check } };
            _label = new TextBlock { Text = label, FontSize = 12.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Element = new StackPanel { Orientation = Orientation.Horizontal, Children = { _badge, _label } };
        }

        internal void Apply(StepState state)
        {
            bool lit = state != StepState.Pending;
            _badge.SetResourceReference(Border.BackgroundProperty, lit ? "GlassPresentationAccent" : "GlassPresentationField");
            _badge.SetResourceReference(Border.BorderBrushProperty, lit ? "GlassPresentationAccent" : "GlassPresentationControlStroke");
            _number.SetResourceReference(TextBlock.ForegroundProperty, lit ? "GlassPresentationOnAccent" : "GlassPresentationSecondary");
            _number.Visibility = state == StepState.Done ? Visibility.Collapsed : Visibility.Visible;
            _check.Visibility = state == StepState.Done ? Visibility.Visible : Visibility.Collapsed;
            _label.FontWeight = state == StepState.Active ? FontWeights.SemiBold : FontWeights.Normal;
            _label.SetResourceReference(TextBlock.ForegroundProperty, state == StepState.Active ? "GlassPresentationText" : "GlassPresentationSecondary");
        }
    }

    #endregion

    #region Step 1: choose the instance

    private void AppendTargets(Instance[] instances)
    {
        if (_closed) return;
        if (_cards.Count == 0) {
            _pickPage.Children.Clear();
            _pickPage.Children.Add(BuildPickPage(out _worlds));
        }
        string group = "FavoriteBatchTarget" + GetHashCode();
        foreach (var instance in instances) {
            var radio = InstanceCard(instance, group);
            _cards.Add((radio, instance));
            _instances.Children.Add(radio);
            if (_cards.Count == 1) radio.IsChecked = true;
        }
        LoadDetails(instances, _picker.Token);
    }

    private async void LoadDetails(Instance[] instances, CancellationToken token)
    {
        try {
            var details = await Task.Run(() => instances.Select(instance => {
                token.ThrowIfCancellationRequested();
                return (instance, icon: PreloadIcon(instance), mods: _type == ResourceTypes.Mod ? FavoriteModBatch.CountMods(instance, token) : -1);
            }).ToArray(), token);
            if (_closed) return;
            foreach (var (instance, icon, mods) in details) {
                var controls = _details[instance];
                if (icon is not null) controls.Icon.Source = _icons[instance] = icon;
                if (mods < 0) continue;
                controls.Count.Text = mods == 0 ? "还没有 Mod" : $"已有 {mods} 个 Mod";
                controls.Count.Visibility = Visibility.Visible;
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { MeloongCore.Logger.Warn(error, "读取实例图标和 Mod 数量失败"); }
    }

    private Grid BuildPickPage(out ComboBox? worlds)
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lead = new StackPanel { Margin = new Thickness(2, 0, 0, 12) };
        lead.Children.Add(Text("安装到哪个实例？", 15, FontWeights.SemiBold, "GlassPresentationText"));
        lead.Children.Add(Text(_type == ResourceTypes.Mod
            ? "只列出当前游戏文件夹中装有模组加载器的实例。确认后会按它的游戏版本和加载器挑选版本，并检查必需前置。"
            : _type == ResourceTypes.DataPack ? "数据包不需要模组加载器，装在存档里：选好实例后再选一个存档。确认后会按游戏版本挑选文件。"
            : $"{Spaced(_kind).Trim()}不需要模组加载器，当前游戏文件夹里的实例都可以选。确认后会按它的游戏版本挑选合适的文件。", 12.5, FontWeights.Normal, "GlassPresentationSecondary", top: 3));
        page.Children.Add(lead);

        var filter = GlassDialogControls.TextBox();
        filter.TextChanged += (_, _) => {
            string query = filter.Text.Trim();
            foreach (var (radio, instance) in _cards)
                radio.Visibility = query.Length == 0 || instance.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    Environment(instance).Contains(query, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        };
        _search = GlassDialogControls.WithPlaceholder(filter, "搜索实例名称或版本");
        _search.Visibility = Visibility.Collapsed;
        _search.Margin = new Thickness(0, 0, 4, 10);
        SetRow(_search, 1);
        page.Children.Add(_search);
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = new StackPanel { Children = { _instances, _readingMore } };
        SetRow(scroll, 2);
        page.Children.Add(scroll);

        worlds = null;
        if (_type == ResourceTypes.DataPack) {
            worlds = new ComboBox { Style = GlassDialogControls.Style("GlassPresentationComboBox") };
            AutomationProperties.SetName(worlds, "安装数据包的存档");
            worlds.SelectionChanged += (_, _) => Changed();
            var label = Text("存档", 13, FontWeights.SemiBold, "GlassPresentationSecondary");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(2, 0, 14, 0);
            var row = new DockPanel { Margin = new Thickness(0, 10, 4, 0) };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            row.Children.Add(worlds);
            SetRow(row, 3);
            page.Children.Add(row);
        }
        return page;
    }

    private RadioButton InstanceCard(Instance instance, string group)
    {
        var icon = new Image { Width = 34, Height = 34, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Source = IconOf(instance) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = Text(instance.Name, 14.5, FontWeights.SemiBold, "GlassPresentationText");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        var environment = Text(Environment(instance), 12.5, FontWeights.Normal, "GlassPresentationSecondary", top: 2);
        environment.TextTrimming = TextTrimming.CharacterEllipsis;
        environment.TextWrapping = TextWrapping.NoWrap;
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Children = { name, environment } };

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        if (ReferenceEquals(instance, _current)) {
            var badge = ModDependencyVisuals.Chip("当前实例", Tone.Accent);
            badge.Margin = new Thickness(0);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            meta.Children.Add(badge);
        }
        var count = Text("", 12, FontWeights.Normal, "GlassPresentationSecondary", top: meta.Children.Count > 0 ? 4 : 0);
        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.Visibility = Visibility.Collapsed;
        meta.Children.Add(count);
        _details.Add(instance, (icon, count));

        var tick = new Path { Data = Geometry.Parse("M5.5,10.2 L8.6,13.2 L14.5,7"), StrokeThickness = 1.9, Width = 20, Height = 20,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(-1.4) };
        tick.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
        var mark = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.4),
            VerticalAlignment = VerticalAlignment.Center, Child = tick };

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(icon);
        SetColumn(labels, 1); layout.Children.Add(labels);
        SetColumn(meta, 2); layout.Children.Add(meta);
        SetColumn(mark, 3); layout.Children.Add(mark);
        var card = Frosted(layout, new Thickness(12, 10, 14, 10), 1);
        var radio = new RadioButton { GroupName = group, Template = PlainRadio, Content = card, Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 4, 8), FocusVisualStyle = GlassDialogControls.Style("GlassPresentationFocus") };
        AutomationProperties.SetName(radio, $"{instance.Name}，{Environment(instance)}");
        void Paint()
        {
            bool chosen = radio.IsChecked == true;
            card.SetResourceReference(Border.BackgroundProperty, chosen ? "GlassPresentationSelected" : radio.IsMouseOver ? "GlassPresentationHover" : "GlassPresentationField");
            card.SetResourceReference(Border.BorderBrushProperty, chosen ? "GlassPresentationAccentStroke" : "GlassPresentationControlStroke");
            mark.SetResourceReference(Border.BackgroundProperty, chosen ? "GlassPresentationAccent" : "GlassPresentationField");
            mark.SetResourceReference(Border.BorderBrushProperty, chosen ? "GlassPresentationAccent" : "GlassPresentationControlStroke");
            tick.Visibility = chosen ? Visibility.Visible : Visibility.Hidden;
        }
        radio.Checked += (_, _) => { Paint(); Choose(instance); };
        radio.Unchecked += (_, _) => Paint();
        radio.MouseEnter += (_, _) => Paint();
        radio.MouseLeave += (_, _) => Paint();
        Paint();
        return radio;
    }

    private static ControlTemplate CreatePlainRadio()
    {
        var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }

    private void Choose(Instance instance)
    {
        _target = instance;
        if (_worlds is { } worlds) {
            _worldPaths = FavoriteModBatch.Worlds(instance);
            worlds.ItemsSource = _worldPaths.Length > 0 ? _worldPaths.Select(System.IO.Path.GetFileName).ToArray() : new[] { "这个实例还没有存档" };
            worlds.IsEnabled = _worldPaths.Length > 0;
            worlds.SelectedIndex = _worldPaths.Length > 0 ? 0 : -1;
        }
        Changed();
    }

    internal static string Environment(Instance instance)
    {
        var loaders = instance.Version.ModLoaderVersions
            .Select(pair => pair.Value is { Length: > 0 } version && version != "未知版本" ? $"{pair.Key} {version}" : pair.Key.ToString()).ToArray();
        return instance.Version.VanillaName + " · " + (loaders.Length == 0 ? "原版" : string.Join(" · ", loaders));
    }

    #endregion

    #region Step 2: check compatibility

    private Grid BuildCheckPage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        _checkTarget.Margin = new Thickness(0, 0, 4, 12);
        page.Children.Add(_checkTarget);
        SetRow(_checkBody, 1);
        page.Children.Add(_checkBody);
        return page;
    }

    private void StartCheck()
    {
        if (_target is not { } target) return;
        Stop();
        Preview = null;
        int revision = ++_revision;
        string? world = SelectedWorld;
        _checkTarget.Content = TargetSummary(target, world);
        ShowLoading(target);
        var work = _work = new CancellationTokenSource();
        var entries = _entries;
        var type = _type;
        void Report(int done, string text) => Dispatcher.InvokeAsync(() => {
            if (revision != _revision || _progress is null || _progressText is null) return;
            _progress.Value = done;
            _progressText.Text = text;
        });
        Task.Run(() => FavoriteModBatch.Preview(entries, type, target, world, work.Token, Report), work.Token).ContinueWith(task => {
            if (revision != _revision || _closed || task.IsCanceled) return;
            if (task.Exception is { } error) ShowNotice(error.GetBaseException().Message);
            else {
                Preview = task.Result;
                Render(task.Result);
            }
            Changed();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        Changed();
    }

    private Border TargetSummary(Instance target, string? world)
    {
        var icon = new Image { Width = 30, Height = 30, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Source = IconOf(target) };
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
        var name = Text("安装到 " + target.Name, 13.5, FontWeights.SemiBold, "GlassPresentationText");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        labels.Children.Add(name);
        labels.Children.Add(Text(Environment(target) + (world is null ? "" : " · 存档 " + System.IO.Path.GetFileName(world)),
            12, FontWeights.Normal, "GlassPresentationSecondary", top: 2));
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(labels);
        var card = Frosted(row, new Thickness(12, 9, 12, 9), .8);
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return card;
    }

    private static BlockCurveLoader LoadingIcon()
    {
        var loader = new BlockCurveLoader { Width = 40, Height = 40, IsActive = true, HorizontalAlignment = HorizontalAlignment.Center };
        loader.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationAccent");
        return loader;
    }

    private void ShowLoading(Instance target)
    {
        var loader = LoadingIcon();
        var title = Text("正在检查兼容性", 15, FontWeights.SemiBold, "GlassPresentationText", top: 14);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var detail = Text(_type == ResourceTypes.Mod
            ? $"按 {Environment(target)} 挑选版本，并检查必需前置和已启用的 Mod"
            : $"按 Minecraft {target.Version.VanillaName} 挑选每个{_kind}的文件", 12.5, FontWeights.Normal, "GlassPresentationSecondary", top: 4);
        detail.HorizontalAlignment = HorizontalAlignment.Center;
        detail.TextAlignment = TextAlignment.Center;
        detail.TextWrapping = TextWrapping.Wrap;
        _progress = new ProgressBar { Width = 240, Height = 3, Maximum = Math.Max(1, _entries.Length), Margin = new Thickness(0, 18, 0, 0),
            BorderThickness = new Thickness(), HorizontalAlignment = HorizontalAlignment.Center };
        _progress.SetResourceReference(Control.ForegroundProperty, "GlassPresentationAccent");
        _progress.SetResourceReference(Control.BackgroundProperty, "GlassPresentationTrack");
        _progressText = Text("正在读取下载源……", 12, FontWeights.Normal, "GlassPresentationSecondary", top: 8);
        _progressText.HorizontalAlignment = HorizontalAlignment.Center;
        _progressText.TextTrimming = TextTrimming.CharacterEllipsis;
        _progressText.TextWrapping = TextWrapping.NoWrap;
        _progressText.MaxWidth = 420;
        _checkBody.Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 24),
            Children = { loader, title, detail, _progress, _progressText } };
    }

    private void ShowNotice(string text)
    {
        _progress = null;
        _progressText = null;
        _checkBody.Content = new StackPanel { Children = { GlassDialogControls.Notice(text, DialogTone.Warning),
            Text("可以返回上一步换一个实例，或稍后重试。", 12.5, FontWeights.Normal, "GlassPresentationSecondary", top: 2) } };
    }

    private void Render(FavoriteBatchPreview preview)
    {
        _progress = null;
        _progressText = null;
        if (preview.Error is { } problem) { ShowNotice(problem); return; }
        int count = preview.Count, dependencies = preview.DependencyCount, present = preview.InstalledDependencies.Count, skipped = preview.Skipped.Count;
        var rows = new StackPanel();
        var chips = new List<Border>();
        if (count > 0) chips.Add(ModDependencyVisuals.Chip("下载 " + CountText(count, _kind), Tone.Accent));
        if (dependencies > 0) chips.Add(ModDependencyVisuals.Chip($"补齐 {dependencies} 个前置", Tone.Accent));
        if (present > 0) chips.Add(ModDependencyVisuals.Chip($"已有 {present} 个前置", Tone.Neutral));
        if (skipped > 0) chips.Add(ModDependencyVisuals.Chip($"跳过 {skipped} 个", Tone.Danger));
        string title = count == 0 ? $"没有能装进 {preview.Target.Name} 的{Spaced(_kind)}。"
            : skipped == 0 ? $"全部 {CountText(count, _kind)}都有适用的版本" + (dependencies > 0 ? "，缺少的前置会一起补齐。" : "，可以直接下载。")
            : $"{CountText(count, _kind)}可以安装" + (dependencies > 0 ? "，缺少的前置会一起补齐" : "") + $"。将跳过 {skipped} 个项目。";
        var lead = ModDependencyVisuals.Lead(count == 0 ? "!" : skipped > 0 ? "+" : "✓",
            count == 0 ? Tone.Danger : skipped > 0 ? Tone.Caution : Tone.Accent, title, chips,
            count == 0 ? "可以返回上一步换一个实例。" : null);
        lead.Margin = new Thickness(0, 0, 4, 14);
        rows.Children.Add(lead);
        if (preview.CompatibilityNote is { } note) rows.Children.Add(GlassDialogControls.Notice(note, DialogTone.Warning));
        Section(rows, "有冲突，已跳过", preview.Skipped.Where(item => item.Conflict).Select(item =>
            ModDownloadDependencies.Card(item.Project, item.Project.TranslatedName, item.Reason, "冲突", Tone.Danger)));

        if (preview.Type == ResourceTypes.Mod) {
            var primaries = preview.Mods.Where(file => !file.Dependency).ToArray();
            Section(rows, "将安装", primaries.Select(file => Card(file.Project, file.Version, "将安装", Tone.Accent)));
            Section(rows, "补齐前置", preview.Mods.Where(file => file.Dependency).Select(file => Card(file.Project, file.Version, "补齐前置", Tone.Accent)));
            Section(rows, "已有前置", preview.InstalledDependencies.Select(item => ModDownloadDependencies.Card(item.Project!, item.Name,
                item.Version?.Display ?? item.Version?.FileName ?? "", "已安装", Tone.Neutral)));
        } else Section(rows, "将下载", preview.Resources.Select(file => Card(file.Project, file.Version, "将下载", Tone.Accent)));
        Section(rows, "跳过", preview.Skipped.Where(item => !item.Conflict).Select(item =>
            ModDownloadDependencies.Card(item.Project, item.Project.TranslatedName, item.Reason, "跳过", Tone.Danger)));

        var scroll = GlassDialogControls.Scroll();
        scroll.Content = rows;
        _checkBody.Content = scroll;
    }

    private static Border Card(ResourceProjectModelData project, ResourceVersion version, string status, Tone tone) =>
        ModDownloadDependencies.Card(project, project.TranslatedName,
            string.Join(" · ", new[] { version.Display, version.FileName }.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct()), status, tone);

    private static void Section(Panel rows, string title, IEnumerable<Border> cards)
    {
        var items = cards.ToArray();
        if (items.Length == 0) return;
        rows.Children.Add(Text($"{title}（{items.Length}）", 13, FontWeights.SemiBold, "GlassPresentationSecondary", top: rows.Children.Count > 1 ? 6 : 0, bottom: 8));
        foreach (var card in items) rows.Children.Add(card);
    }

    #endregion

    /// <summary>A card of the same frosted material as page cards (shared blur radius, so it reuses the cached blurred wallpaper).</summary>
    internal static GlassSurface Frosted(UIElement child, Thickness padding, double border) => new() {
        Child = child, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(border), Padding = padding,
        BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0
    };

    internal static TextBlock Text(string text, double size, FontWeight weight, string brush, double top = 0, double bottom = 0)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, bottom) };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }
}
