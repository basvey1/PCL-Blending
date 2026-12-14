// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeloongCore;
using PCLCS;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed class GlassLocalResourceRow : Grid, IResourcePageRow<InstanceResourceEntry, InstanceResourceOnlineInfo>
{
    private readonly InstanceResourceKind _kind;
    private readonly ResourcePageRowActions<InstanceResourceEntry, InstanceResourceOnlineInfo> _actions;
    private readonly CheckBox _check;
    private readonly Image _icon;
    private readonly TextBlock _name, _description;
    private readonly Button _select;
    private readonly Action _queueArtwork;
    private readonly Action<InstanceResourceEntry>? _preview;
    private readonly StackPanel _labels = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly LinearGradientBrush _actionMask = new(Colors.Black, Colors.Transparent, new Point(), new Point(1, 0)) {
        MappingMode = BrushMappingMode.Absolute
    };
    private InstanceResourceOnlineInfo? _online;
    private string? _artworkAddress, _requestedArtwork;
    private ImageSource? _fallback;
    private Button? _update, _favorite, _previewButton;
    public FrameworkElement Element => this;
    public InstanceResourceEntry Entry { get; private set; } = null!;
    public bool Checked
    {
        get => _check.IsChecked == true;
        set
        {
            if (Checked == value) return;
            _check.IsChecked = value;
            if (Entry is not null && _actions.SelectionChanged(this)) _check.IsChecked = !value;
        }
    }

    internal GlassLocalResourceRow(InstanceResourceKind kind, GlassPageResources resources,
        ResourcePageRowActions<InstanceResourceEntry, InstanceResourceOnlineInfo> actions, Action queueArtwork,
        Action<InstanceResourceEntry>? preview = null)
    {
        _kind = kind;
        _actions = actions;
        _queueArtwork = queueArtwork;
        _preview = preview;
        ResourceFavorites.Observe(this, (_, _) => RefreshFavorite());
        MinHeight = GlassPageLayout.CompactResourceRowHeight;
        Background = Brushes.Transparent;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        var band = new Border { IsHitTestVisible = false, Opacity = 0 };
        band.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHoverBand");
        SetColumnSpan(band, 2);
        Children.Add(band);
        var hover = new SpringMotion(this, 0, value => band.Opacity = Math.Clamp(value, 0, 1), new SpringParameters(.18, 1));
        MouseEnter += (_, _) => hover.Retarget(1);
        MouseLeave += (_, _) => hover.Retarget(0);
        _check = new CheckBox { Style = resources.Style("GlassPresentationRowSelector"), Width = 28,
            MinHeight = GlassPageLayout.CompactResourceRowHeight, Margin = new Thickness(0, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _check.Click += (_, _) => { if (_actions.SelectionChanged(this)) _check.IsChecked = !Checked; };
        Children.Add(_check);
        var body = new DockPanel();
        _icon = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        _icon.Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7);
        DockPanel.SetDock(_icon, Dock.Left);
        body.Children.Add(_icon);
        _name = resources.Text("");
        _name.FontSize = 14;
        _name.FontWeight = FontWeights.SemiBold;
        _name.VerticalAlignment = VerticalAlignment.Center;
        _name.TextWrapping = TextWrapping.NoWrap;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _description = resources.Note("", 12);
        _description.TextWrapping = TextWrapping.NoWrap;
        _description.TextTrimming = TextTrimming.CharacterEllipsis;
        // Name with status tags beside it (version, available update), like the mod list.
        var titleLine = new Grid { HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 21 };
        GlassPageLayout.PreserveRowSize(titleLine);
        titleLine.ColumnDefinitions.Add(new ColumnDefinition());
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_chips, 1);
        titleLine.Children.Add(_name);
        titleLine.Children.Add(_chips);
        _labels.Children.Add(titleLine);
        _labels.Children.Add(_description);
        body.Children.Add(_labels);
        _select = new Button { Content = body, Style = resources.Style("GlassPresentationBandRow"),
            MinHeight = GlassPageLayout.CompactResourceRowHeight, Padding = GlassPageLayout.CompactResourceRowPadding,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _select.Click += (_, _) => _actions.Click(this);
        _select.MouseDoubleClick += (_, e) => {
            if (!Entry.IsDirectory || _kind != InstanceResourceKind.Schematics) return;
            e.Handled = true;
            _actions.EnterFolder(Entry);
        };
        _select.PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Enter || !Entry.IsDirectory || _kind != InstanceResourceKind.Schematics) return;
            e.Handled = true;
            _actions.EnterFolder(Entry);
        };
        _select.MouseRightButtonUp += (_, e) => { e.Handled = true; _actions.Details(Entry); };
        Grid.SetColumn(_select, 1);
        Children.Add(_select);
        _tools.Visibility = Visibility.Collapsed;
        // Overlay the row actions at the right without moving its text or thumbnail.
        Grid.SetColumn(_tools, 1);
        Children.Add(_tools);
        _tools.SizeChanged += (_, _) => UpdateActionMask();
        _labels.SizeChanged += (_, _) => UpdateActionMask();
        MouseEnter += (_, _) => ShowActions();
        MouseLeave += (_, _) => { if (!IsKeyboardFocusWithin) HideActions(); };
        IsKeyboardFocusWithinChanged += (_, _) => {
            if (IsKeyboardFocusWithin) ShowActions();
            else if (!IsMouseOver) HideActions();
        };
        var line = new Border { Height = .7, Margin = new Thickness(76, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        Grid.SetColumnSpan(line, 2);
        Children.Add(line);
    }

    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    private void AddChip(string text, string fill, string foreground)
    {
        var label = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
            MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text };
        label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        var chip = new Border { Child = label, CornerRadius = new CornerRadius(10), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center };
        chip.SetResourceReference(Border.BackgroundProperty, fill);
        _chips.Children.Add(chip);
    }

    public void Bind(InstanceResourceEntry entry, InstanceResourceOnlineInfo? online)
    {
        Entry = entry;
        _online = online;
        string localName = entry.IsDirectory ? entry.Name : System.IO.Path.GetFileNameWithoutExtension(entry.Name);
        _name.Text = string.IsNullOrWhiteSpace(online?.ProjectName) ? localName : online.ProjectName;
        _chips.Children.Clear();
        if (online?.CurrentVersion is { } version && (version.Version ?? version.Display) is { Length: > 0 } versionText)
            AddChip(versionText, "GlassPresentationField", "GlassPresentationSecondary");
        if (online?.HasUpdate == true) AddChip("可更新", "GlassPresentationSelected", "GlassPresentationText");
        string description = entry.Description?.ReplaceLineEndings(" ") ?? "";
        _description.Text = localName == _name.Text ? description :
            description.Length == 0 ? localName : $"{localName} · {description}";
        if (!string.Equals(_artworkAddress, online?.IconUrl, StringComparison.Ordinal) || !ReferenceEquals(entry.Icon, _fallback) || _icon.Source is null)
        {
            _artworkAddress = online?.IconUrl;
            _requestedArtwork = null;
            _fallback = entry.Icon;
            _icon.Source = entry.Icon ?? GlassResourceProjectRow.PlaceholderIcon;
        }
        if (_artworkAddress is not null && _requestedArtwork is null) _queueArtwork();
        AutomationProperties.SetName(_check, "选择 " + entry.Name);
        AutomationProperties.SetName(_select, _name.Text);
        _select.ToolTip = entry.Name + "\n" + entry.Description + (string.IsNullOrWhiteSpace(online?.Status) ? "" : "\n" + online.Status);
        RefreshFavorite();
        if (_update is not null) _update.Visibility = online?.HasUpdate == true ? Visibility.Visible : Visibility.Collapsed;
        if (_previewButton is not null) _previewButton.Visibility = entry.IsDirectory ? Visibility.Collapsed : Visibility.Visible;
    }

    internal async void LoadArtwork()
    {
        if (_artworkAddress is not { Length: > 0 } address || _requestedArtwork == address) return;
        _requestedArtwork = address;
        var image = await ResourceThumbnails.ReadLocalResourceAsync(address);
        if (_artworkAddress == address && image is not null) _icon.Source = image;
    }

    private void RefreshFavorite()
    {
        if (_favorite is not null) GlassLocalModRow.SetFavoriteState(_favorite, _online?.Project);
    }

    private void ShowActions()
    {
        if (Entry is null) return;
        _tools.Visibility = Visibility.Visible;
        if (_tools.Children.Count == 0)
        {
            if (_actions.CanPlay()) Add("启动此版本并进入存档", LocalResourceUi.PlayLogo, _actions.Play);
            if (_preview is not null) {
                _previewButton = Add("3D 预览", LocalResourceUi.PlayLogo, _preview);
                _previewButton.Visibility = Entry.IsDirectory ? Visibility.Collapsed : Visibility.Visible;
            }
            _update = Add("更新资源", ModBase.Logo.IconButtonArrowUp, _actions.Update);
            _update.Visibility = _online?.HasUpdate == true ? Visibility.Visible : Visibility.Collapsed;
            _favorite = Add("收藏", ModBase.Logo.IconButtonLikeLine, _ => {
                if (_online?.Project is { } project) ResourceFavorites.Toggle(project, _online.CurrentVersion);
            });
            RefreshFavorite();
            Add("详情", ModBase.Logo.IconButtonInfo, _actions.Details);
            Add("打开文件位置", ModBase.Logo.IconButtonOpen, _actions.Open);
            Add("重命名", ModBase.Logo.IconButtonEdit, _actions.Rename);
            Add("删除", ModBase.Logo.IconButtonDelete, _actions.Delete);
        }
        UpdateActionMask();
    }

    private void HideActions()
    {
        _tools.Visibility = Visibility.Collapsed;
        UpdateActionMask();
    }

    private void UpdateActionMask()
    {
        if (_tools.Visibility != Visibility.Visible || _tools.ActualWidth <= 0) {
            _labels.OpacityMask = null;
            return;
        }
        double fadeEnd = _tools.TranslatePoint(new Point(), _labels).X - 4;
        if (fadeEnd <= 0) {
            _labels.OpacityMask = Brushes.Transparent;
            return;
        }
        _actionMask.StartPoint = new Point(Math.Max(0, fadeEnd - 12), 0);
        _actionMask.EndPoint = new Point(fadeEnd, 0);
        _labels.OpacityMask = _actionMask;
    }

    private Button Add(string text, string icon, Action<InstanceResourceEntry> handler)
    {
        var button = GlassLocalModRow.CreateButton(text, icon);
        button.Click += (_, _) => handler(Entry);
        _tools.Children.Add(button);
        return button;
    }
}

internal sealed class GlassResourceScreenshot : Grid, IResourcePageThumbnail<InstanceResourceEntry>
{
    private readonly CheckBox _check;
    private readonly ResourceThumbnailController _thumbnail;
    public FrameworkElement Element => this;
    public InstanceResourceEntry Entry { get; private set; } = null!;
    public bool Checked { get => _thumbnail.Checked; set => _thumbnail.Checked = value; }

    internal GlassResourceScreenshot(GlassPageResources resources, Action<IResourcePageThumbnail<InstanceResourceEntry>> changed,
        Action<InstanceResourceEntry, int> activate)
    {
        MinHeight = GlassPageLayout.CompactResourceRowHeight;
        Focusable = true;
        Background = Brushes.Transparent;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        var band = new Border { IsHitTestVisible = false, Opacity = 0 };
        SetColumnSpan(band, 2);
        Children.Add(band);
        var hoverMotion = new SpringMotion(this, 0, value => band.Opacity = Math.Clamp(value, 0, 1), new SpringParameters(.18, 1));

        var image = new Image { Stretch = Stretch.Uniform, Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var preview = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(7), ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Child = image };
        preview.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        DockPanel.SetDock(preview, Dock.Left);

        var name = resources.Text("");
        name.FontSize = 14;
        name.FontWeight = FontWeights.SemiBold;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var description = resources.Note("", 12);
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.TextWrapping = TextWrapping.NoWrap;
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { new Grid { MinHeight = 21, Children = { name } }, description } };
        var content = new DockPanel { Margin = GlassPageLayout.CompactResourceRowPadding, Children = { preview, labels } };
        SetColumn(content, 1);
        Children.Add(content);
        _check = new CheckBox { Style = resources.Style("GlassPresentationRowSelector"), Width = 28,
            MinHeight = GlassPageLayout.CompactResourceRowHeight, Margin = new Thickness(0, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Children.Add(_check);
        var line = new Border { Height = .7, Margin = new Thickness(76, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        SetColumnSpan(line, 2);
        Children.Add(line);

        void AnimateBand(Border surface, bool hovered, bool selected, bool pressed)
        {
            surface.RenderTransform = Transform.Identity;
            surface.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationSelected" : "GlassPresentationHoverBand");
            hoverMotion.Retarget(selected || hovered || pressed ? 1 : 0);
        }
        _check.Checked += (_, _) => AnimateBand(band, IsMouseOver, true, false);
        _check.Unchecked += (_, _) => AnimateBand(band, IsMouseOver, false, false);
        _thumbnail = new ResourceThumbnailController(new ResourceThumbnailController.View(this, image, name, description, band, _check,
            () => _check.IsChecked == true, value => _check.IsChecked = value, () => Entry, entry => Entry = (InstanceResourceEntry)entry),
            new ResourceThumbnailController.Host((path, _) => InstanceResourceStore.LoadImage(path, 128),
                work => ModBase.RunInUi(work), (error, message) => Logger.Warn(error, message), AnimateBand,
                () => true, () => { }));
        _check.Click += (_, _) => _thumbnail.CheckChanged();
        _thumbnail.Changed += () => changed(this);
        _thumbnail.ClickRequested += count => activate(Entry, count);
        PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Enter || e.OriginalSource is CheckBox) return;
            _thumbnail.Activate(2);
            e.Handled = true;
        };
    }
    public void Bind(InstanceResourceEntry entry)
    {
        _thumbnail.Bind(entry);
        AutomationProperties.SetName(_check, "选择截图 " + entry.Name);
        AutomationProperties.SetName(this, entry.Name);
        ToolTip = entry.Name + "\n" + entry.Description;
    }
    public void UpdateViewport(FrameworkElement viewport) => _thumbnail.UpdateViewport(viewport);
    public void ReleaseThumbnail() => _thumbnail.ReleaseThumbnail();
}
