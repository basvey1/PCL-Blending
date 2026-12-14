// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Microsoft.Win32;
using PCLCS.Applications;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// 皮肤库 / 披风 in the classic account page. A preview card (in 3D the selected skin, or the player in their current skin
/// wearing the cape; its name, model and the account it applies to) above a card of tiles with import tools; tiles take
/// right-click actions like other classic lists.
/// Applying follows the account: offline characters use the local texture service, Microsoft accounts upload (capes:
/// one the account owns), third-party logins open the site's wardrobe. Files and account operations go through
/// <see cref="SkinLibraryApplicationService"/>, the same as the workbench skin library.
/// </summary>
internal sealed class ClassicSkinLibraryView : ClassicAccountsPage.ISectionView
{
    private readonly SkinLibraryApplicationService _library = LauncherApplicationServices.SkinLibrary;
    private readonly Func<PageLaunchLeft> _source;
    private readonly SkinTextureKind _kind;
    private readonly GlassSkinViewer _viewer = new() { Height = 240, Width = 190 };
    private readonly TextBlock _name = new() { FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _meta = new() { FontSize = 12, Opacity = .6, Margin = new Thickness(0, 3, 0, 14) };
    private readonly Grid _modelRow, _roleRow;
    private readonly MyRadioBox _classic = new() { Text = "经典（Steve）", Margin = new Thickness(0, 0, 18, 0) };
    private readonly MyRadioBox _slim = new() { Text = "纤细（Alex）" };
    private readonly MyComboBox _role = new() { Height = 30 };
    private readonly TextBlock _target = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _targetRow;
    private readonly MyButton _apply, _reset;
    private readonly TextBlock _applyNote = new() { FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly MyCard _gridCard;
    private readonly WrapPanel _grid = new() { Margin = new Thickness(13, 6, 0, 4) };
    private readonly StackPanel _empty = new() { Margin = new Thickness(13, 6, 13, 8), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, (uint[] Pixels, BitmapSource Texture, SkinModel Model)> _skins = new();
    private readonly Dictionary<string, BitmapSource> _capes = new();
    // The skin the cape page dresses: read once per source (see SkinLibraryApplicationService.WornSkinSource).
    private (string Source, uint[]? Pixels, SkinModel Model)? _worn;
    private readonly HashSet<string> _preloading = new();
    private static readonly HttpClient CapeHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Dictionary<Uri, BitmapSource> RemoteCapes = new();
    private IReadOnlyList<SkinLibraryEntry> _entries = Array.Empty<SkinLibraryEntry>();
    private IReadOnlyList<MicrosoftCape>? _microsoftCapes;
    private SkinLibraryAccount _account = new(null, null, false, new(), null);
    private string? _selectedSkin, _selectedCape, _offlinePlayer;
    private string _accountKey = "";
    private CancellationTokenSource? _work;
    private bool _busy, _capesRequested, _syncing, _opened;

    internal ClassicSkinLibraryView(bool capes, Func<PageLaunchLeft> source)
    {
        _kind = capes ? SkinTextureKind.Cape : SkinTextureKind.Skin;
        _source = source;
        string noun = capes ? "披风" : "皮肤";

        // ---------- Preview ----------
        var (previewCard, preview) = ClassicAccountsPage.Card(capes ? "披风预览" : "皮肤预览");
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var floor = new Ellipse { Width = 140, Height = 22, Margin = new Thickness(0, -22, 0, 0), IsHitTestVisible = false,
            Fill = new RadialGradientBrush(Color.FromArgb(60, 0, 0, 0), Colors.Transparent) };
        var stage = new StackPanel { Margin = new Thickness(0, 0, 25, 0), Children = { _viewer, floor } };
        ToolTipService.SetToolTip(_viewer, "拖动可以旋转模型");
        // A cape hangs behind the player: start from a three-quarter view of the back.
        if (capes) _viewer.TurnTo(156);
        layout.Children.Add(stage);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(_name);
        details.Children.Add(_meta);
        _classic.Check += (_, _) => { if (!_syncing && SelectedEntry is { } entry) SetModel(entry, SkinModel.Classic); };
        _slim.Check += (_, _) => { if (!_syncing && SelectedEntry is { } entry) SetModel(entry, SkinModel.Slim); };
        _modelRow = ClassicAccountsPage.FormRow("模型", new StackPanel { Orientation = Orientation.Horizontal, Children = { _classic, _slim } });
        _modelRow.ColumnDefinitions[0].Width = new GridLength(80);
        details.Children.Add(_modelRow);
        AutomationProperties.SetName(_role, "离线角色");
        _role.SelectionChanged += (_, _) => {
            if (_syncing || _role.SelectedItem is not MyComboBoxItem { Content: string player }) return;
            _offlinePlayer = player;
            RefreshAccount();
        };
        _roleRow = ClassicAccountsPage.FormRow("离线角色", _role);
        _roleRow.ColumnDefinitions[0].Width = new GridLength(80);
        details.Children.Add(_roleRow);
        _targetRow = ClassicAccountsPage.FormRow("应用到", _target);
        _targetRow.ColumnDefinitions[0].Width = new GridLength(80);
        details.Children.Add(_targetRow);
        _apply = ClassicAccountsPage.Button("应用到账号", () => _ = ApplyAsync(), primary: true);
        _reset = ClassicAccountsPage.Button("恢复默认皮肤", ResetOfflineSkin);
        details.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { _apply, _reset } });
        details.Children.Add(_applyNote);
        Grid.SetColumn(details, 1);
        layout.Children.Add(details);
        preview.Children.Add(layout);

        // ---------- Library ----------
        StackPanel library;
        (_gridCard, library) = ClassicAccountsPage.Card(noun + "库", list: true);
        var tools = new WrapPanel { Margin = new Thickness(13, 0, 0, 8) };
        tools.Children.Add(ClassicAccountsPage.Button("导入" + noun, Import, primary: true));
        if (!capes) tools.Children.Add(ClassicAccountsPage.Button("导入当前账号的皮肤", ImportCurrent));
        tools.Children.Add(ClassicAccountsPage.Button("打开文件夹", () => ModBase.OpenExplorer(_library.DirectoryFor(_kind))));
        tools.Children.Add(ClassicAccountsPage.Button("刷新", () => Reload(refreshMicrosoftCapes: true)));
        library.Children.Add(tools);
        library.Children.Add(_empty);
        library.Children.Add(_grid);
        // Files dropped on the library are imported.
        _gridCard.AllowDrop = true;
        _gridCard.Drop += (_, args) => { if (args.Data.GetData(DataFormats.FileDrop) is string[] files) ImportFiles(files); };

        var hint = new MyHint { Theme = MyHint.Themes.Blue, Margin = new Thickness(0, 0, 0, 15), Text = capes
            ? "导入 64×32（或其整数倍）的 PNG 披风。正版账号只能使用账号自己拥有的披风；离线角色的披风在启动游戏后生效。"
            : "导入 64×64 或 64×32 的 PNG 皮肤，也可以把文件拖到上面的卡片里。离线角色的皮肤在启动游戏后生效。" };
        Cards = [previewCard, _gridCard, hint];
    }

    public IEnumerable<FrameworkElement> Cards { get; }

    // ---------- State ----------

    public void Refresh()
    {
        if (!_opened) { _opened = true; RefreshAccount(updateContent: false); Reload(); return; }
        RefreshAccount();
        // The account's own skin can finish loading after the page opened; the cape preview is dressed in it.
        if (_kind == SkinTextureKind.Cape && _worn is { } worn && WornSource() is { } source && source != worn.Source) RefreshViewer();
    }

    public void Leave() => _work?.Cancel();

    private void RefreshAccount(bool updateContent = true)
    {
        SkinLibraryTarget? previous = _account.Target;
        try { _account = _library.ReadAccount(_offlinePlayer); }
        catch (Exception error) { Logger.Warn(error, "读取皮肤库账号失败"); return; }
        if (_account.Target is not { Provider: AccountProvider.Offline } role || role.Name != _offlinePlayer) _offlinePlayer = null;
        bool offlineChanged = previous != _account.Target &&
            (previous?.Provider == AccountProvider.Offline || _account.Target?.Provider == AccountProvider.Offline);
        if (offlineChanged)
        {
            _selectedSkin = _account.OfflineAppearance.SkinId;
            _selectedCape = _account.OfflineAppearance.CapeId;
        }
        string key = _account.Target is { } target ? target.Provider + "|" + target.Name + "|" + target.ProfileId : "";
        if (key == _accountKey) return;
        _accountKey = key;
        _microsoftCapes = null; _capesRequested = false;
        _work?.Cancel();
        if (!updateContent) return;
        if (offlineChanged || _kind == SkinTextureKind.Cape) Reload(); else RefreshSide();
    }

    private bool MicrosoftCapes => _kind == SkinTextureKind.Cape && _account.Target?.Provider == AccountProvider.Microsoft;

    private void Reload(bool refreshMicrosoftCapes = false)
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
        CancellationToken token = _work.Token;
        if (MicrosoftCapes) { _ = LoadMicrosoftCapes(token, refreshMicrosoftCapes); return; }
        try { _entries = _library.List(_kind); }
        catch (Exception error) { Logger.Warn(error, "读取皮肤库失败"); _entries = Array.Empty<SkinLibraryEntry>(); }
        if (_kind == SkinTextureKind.Skin && (_selectedSkin is null || _entries.All(entry => entry.Id != _selectedSkin)))
            _selectedSkin = _account.OfflineAppearance.SkinId is { } used && _entries.Any(entry => entry.Id == used) ? used : _entries.FirstOrDefault()?.Id;
        if (_kind == SkinTextureKind.Cape && _selectedCape is not null && _entries.All(entry => entry.Id != _selectedCape)) _selectedCape = null;
        BuildTiles(token);
        RefreshSide();
    }

    // ---------- Tiles ----------

    private void BuildTiles(CancellationToken token)
    {
        string noun = _kind == SkinTextureKind.Skin ? "皮肤" : "披风";
        _gridCard.Title = _entries.Count == 0 ? noun + "库" : $"{noun}库 ({_entries.Count})";
        _grid.Children.Clear();
        _empty.Children.Clear();
        _empty.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_entries.Count == 0)
        {
            _empty.Children.Add(new TextBlock { Text = _kind == SkinTextureKind.Skin ? "皮肤库是空的。导入 PNG 皮肤后会显示在这里。" : "还没有披风。导入 PNG 披风后会显示在这里。",
                Opacity = .6, TextWrapping = TextWrapping.Wrap });
            if (_kind == SkinTextureKind.Cape && _account.Target?.Provider == AccountProvider.Offline)
                _grid.Children.Add(NoCapeTile(_account.OfflineAppearance.CapeId is null, () => ApplyOfflineCape(null)));
            return;
        }
        if (_kind == SkinTextureKind.Cape && _account.Target?.Provider == AccountProvider.Offline)
            _grid.Children.Add(NoCapeTile(_account.OfflineAppearance.CapeId is null, () => ApplyOfflineCape(null)));
        foreach (SkinLibraryEntry entry in _entries) _grid.Children.Add(EntryTile(entry, token));
    }

    private FrameworkElement EntryTile(SkinLibraryEntry entry, CancellationToken token)
    {
        bool skin = entry.Kind == SkinTextureKind.Skin;
        bool inUse = skin ? _account.OfflineAppearance.SkinId == entry.Id : _account.OfflineAppearance.CapeId == entry.Id;
        bool selected = skin ? _selectedSkin == entry.Id : _selectedCape == entry.Id;
        var picture = new Image { Width = skin ? 62 : 60, Height = skin ? 120 : 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(picture, skin ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
        _ = LoadTilePicture(entry, picture, token);
        string detail = skin ? (entry.Model == SkinModel.Slim ? "纤细" : "经典") + " · " + entry.Width + "×" + entry.Height : entry.Width + "×" + entry.Height;
        Border tile = Tile(picture, entry.Name, inUse ? "使用中 · " + detail : detail, selected, () => Select(entry));
        var menu = new ContextMenu();
        menu.Items.Add(MenuItem("重命名", ModBase.Logo.IconButtonEdit, () => Rename(entry)));
        if (skin) menu.Items.Add(MenuItem(entry.Model == SkinModel.Slim ? "改为经典模型" : "改为纤细模型", ModBase.Logo.IconButtonUser,
            () => SetModel(entry, entry.Model == SkinModel.Slim ? SkinModel.Classic : SkinModel.Slim)));
        menu.Items.Add(MenuItem("打开文件夹", ModBase.Logo.IconButtonOpen, () => ModBase.OpenExplorer(_library.DirectoryFor(entry.Kind))));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("删除", ModBase.Logo.IconButtonDelete, () => Remove(entry)));
        tile.ContextMenu = menu;
        return tile;
    }

    private static MyMenuItem MenuItem(string header, string icon, Action click)
    {
        var item = new MyMenuItem { Header = header, Icon = icon };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A classic tile: list-row colours (hover and selected fills), accent edge when selected, keyboard reachable.</summary>
    private static Border Tile(UIElement picture, string name, string meta, bool selected, Action click)
    {
        var title = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        var detail = new TextBlock { Text = meta, FontSize = 11, Opacity = .6, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var tile = new Border {
            Width = 124, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 12, 10, 10), CornerRadius = new CornerRadius(ClassicTheme.ControlRadius),
            BorderThickness = new Thickness(selected ? 1.5 : 1), Cursor = Cursors.Hand,
            Child = new StackPanel { Children = { picture, title, detail } }
        };
        tile.SetResourceReference(Border.BorderBrushProperty, selected ? "ColorBrush3" : "ColorBrushTransparent");
        string idle = selected ? "ColorBrush7" : "ColorBrushSemiTransparent";
        tile.SetResourceReference(Border.BackgroundProperty, idle);
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, selected ? "ColorBrush7" : "ColorBrushBg1");
        tile.MouseLeave += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, idle);
        tile.MouseLeftButtonUp += (_, args) => { args.Handled = true; click(); };
        ClassicControlAccess.Attach(tile, click, ClassicTheme.ControlRadius);
        AutomationProperties.SetName(tile, name);
        return tile;
    }

    private Border NoCapeTile(bool active, Action choose)
    {
        var slot = new Border { Width = 60, Height = 96, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.2), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Path { Data = Geometry.Parse(ModBase.Logo.IconButtonCross), Width = 18, Height = 18, Stretch = Stretch.Uniform, Opacity = .5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        slot.SetResourceReference(Border.BorderBrushProperty, "ColorBrushGray5");
        ((Path)slot.Child).SetResourceReference(Shape.FillProperty, "ColorBrush1");
        return Tile(slot, "不显示披风", active ? "使用中" : "隐藏披风", active, choose);
    }

    private async Task LoadTilePicture(SkinLibraryEntry entry, Image picture, CancellationToken token)
    {
        try
        {
            var (image, cape) = await Task.Run<(BitmapSource Image, BitmapSource? Cape)>(() =>
            {
                SkinLibraryPreview preview = _library.LoadPreview(entry.Id, entry.Kind);
                if (entry.Kind == SkinTextureKind.Cape) return (GlassSkinTexture.CapeFront(preview.Texture), preview.Texture);
                uint[] pixels = GlassSkinTexture.Normalise(preview.Texture);
                lock (_skins) _skins[entry.Id] = (pixels, preview.Texture, preview.Model);
                return (GlassSkinTexture.FrontViewLayered(pixels, preview.Model), null);
            }, token);
            if (token.IsCancellationRequested) return;
            if (cape is not null) _capes[entry.Id] = cape;
            picture.Source = image;
            if (entry.Id == _selectedSkin || entry.Id == _selectedCape) RefreshViewer();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Logger.Info(error, "读取皮肤预览失败：" + entry.Name); }
    }

    // Microsoft capes come from the account itself: one tile per cape it owns, plus "不显示披风".
    private async Task LoadMicrosoftCapes(CancellationToken token, bool refresh)
    {
        _grid.Children.Clear();
        _empty.Visibility = Visibility.Collapsed;
        _gridCard.Title = "正版披风";
        RefreshSide();
        if (_account.Target is not { } target) return;
        try
        {
            IReadOnlyList<MicrosoftCape>? capes = _microsoftCapes;
            if (refresh || capes is null) capes = await _library.GetMicrosoftCapesAsync(target, token);
            if (token.IsCancellationRequested || _account.Target != target) return;
            _microsoftCapes = capes;
            ShowMicrosoftCapes(target, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && _account.Target == target) ModMain.Hint("读取正版披风失败：" + error.Message, ModMain.HintType.Red);
        }
    }

    private void ShowMicrosoftCapes(SkinLibraryTarget target, CancellationToken token)
    {
        _grid.Children.Clear();
        IReadOnlyList<MicrosoftCape> capes = _microsoftCapes ?? Array.Empty<MicrosoftCape>();
        _gridCard.Title = $"正版披风 ({capes.Count})";
        _grid.Children.Add(NoCapeTile(capes.All(cape => !cape.Active), () => _ = ApplyMicrosoftCape(target, null)));
        foreach (MicrosoftCape cape in capes)
        {
            var picture = new Image { Width = 60, Height = 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            if (cape.Texture is { } uri) _ = LoadRemoteCape(uri, picture, token);
            MicrosoftCape chosen = cape;
            _grid.Children.Add(Tile(picture, cape.Name, cape.Active ? "使用中" : "正版披风", cape.Active, () => _ = ApplyMicrosoftCape(target, chosen.Id)));
        }
        RefreshSide();
    }

    private async Task LoadRemoteCape(Uri uri, Image? picture, CancellationToken token)
    {
        try
        {
            if (!RemoteCapes.TryGetValue(uri, out BitmapSource? image))
            {
                byte[] bytes = await CapeHttp.GetByteArrayAsync(uri, token);
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = new System.IO.MemoryStream(bytes); bitmap.EndInit(); bitmap.Freeze();
                RemoteCapes[uri] = image = bitmap;
            }
            if (picture is not null) picture.Source = GlassSkinTexture.CapeFront(image);
            RefreshViewer();
        }
        catch (Exception error) { Logger.Info(error, "读取正版披风图片失败"); }
    }

    // ---------- Preview card ----------

    private void Select(SkinLibraryEntry entry)
    {
        if (entry.Kind == SkinTextureKind.Skin) _selectedSkin = entry.Id; else _selectedCape = entry.Id;
        BuildTiles(_work?.Token ?? CancellationToken.None);
        RefreshSide();
    }

    private SkinLibraryEntry? SelectedEntry =>
        _entries.FirstOrDefault(entry => entry.Id == (_kind == SkinTextureKind.Skin ? _selectedSkin : _selectedCape));

    private static string ProviderLabel(AccountProvider provider) => provider switch {
        AccountProvider.Offline => "离线", AccountProvider.Microsoft => "正版", AccountProvider.Auth => "外置登录", AccountProvider.Nide => "统一通行证", _ => ""
    };

    private void RefreshSide()
    {
        SkinLibraryEntry? entry = SelectedEntry;
        RefreshViewer();
        bool skin = _kind == SkinTextureKind.Skin;
        if (entry is not null) {
            _name.Text = entry.Name;
            _meta.Text = (skin ? "皮肤" : "披风") + " · " + entry.Width + "×" + entry.Height +
                ((skin ? _account.OfflineAppearance.SkinId : _account.OfflineAppearance.CapeId) == entry.Id ? " · 使用中" : "");
        } else if (MicrosoftCapes) { _name.Text = "正版披风"; _meta.Text = "在下方选择要显示的披风"; }
        else { _name.Text = _entries.Count == 0 ? "还没有" + (skin ? "皮肤" : "披风") : "选择一个" + (skin ? "皮肤" : "披风"); _meta.Text = ""; }

        _syncing = true;
        try {
            _modelRow.Visibility = skin && entry is not null ? Visibility.Visible : Visibility.Collapsed;
            if (skin && entry is not null) {
                if (_classic.Checked != (entry.Model != SkinModel.Slim)) _classic.Checked = entry.Model != SkinModel.Slim;
                if (_slim.Checked != (entry.Model == SkinModel.Slim)) _slim.Checked = entry.Model == SkinModel.Slim;
            }
            SkinLibraryTarget? target = _account.Target;
            bool offline = target?.Provider == AccountProvider.Offline;
            string[] players = SkinLibraryApplicationService.ReadOfflinePlayers();
            bool rolePicker = offline || target is null && players.Length > 0;
            _roleRow.Visibility = rolePicker ? Visibility.Visible : Visibility.Collapsed;
            if (rolePicker && !_role.Items.OfType<MyComboBoxItem>().Select(item => item.Content as string).SequenceEqual(players)) {
                _role.Items.Clear();
                foreach (string player in players) _role.Items.Add(new MyComboBoxItem { Content = player });
            }
            if (rolePicker) _role.SelectedItem = _role.Items.OfType<MyComboBoxItem>().FirstOrDefault(item => item.Content as string == target?.Name);
            _targetRow.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
            _target.Text = target is null ? "当前没有可以应用的角色" : target.Name + " · " + ProviderLabel(target.Provider);

            _apply.Text = _busy ? "正在应用…" : target?.Provider switch {
                AccountProvider.Auth => "在网站衣柜中上传",
                AccountProvider.Nide => "由统一通行证网站管理",
                AccountProvider.Microsoft when !skin => "在下方选择正版披风",
                AccountProvider.Microsoft => "上传到正版账号",
                AccountProvider.Offline => "应用到此角色",
                _ => "应用到账号"
            };
            _apply.IsEnabled = !_busy && target is not null && target.Provider != AccountProvider.Nide && !MicrosoftCapes &&
                (target.Provider == AccountProvider.Auth || entry is not null);
            _reset.Visibility = skin && offline && _account.OfflineAppearance.SkinId is not null ? Visibility.Visible : Visibility.Collapsed;
            _reset.IsEnabled = !_busy;
            _applyNote.Text = target?.Provider switch {
                AccountProvider.Offline => "离线角色的" + (skin ? "皮肤" : "披风") + "保存在本机，启动游戏后生效。",
                AccountProvider.Microsoft when skin => "上传会替换这个正版账号现在的皮肤，上传前会再次确认。",
                AccountProvider.Microsoft => "正版账号只能显示自己拥有的披风。",
                AccountProvider.Auth => "外置登录的" + (skin ? "皮肤" : "披风") + "由验证服务器的网站管理，会打开网站衣柜。",
                _ => ""
            };
            _applyNote.Visibility = _applyNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _syncing = false; }
    }

    private void RefreshViewer()
    {
        (uint[] Pixels, SkinModel Model)? skin = _kind == SkinTextureKind.Skin ? LibrarySkin(_selectedSkin ?? _account.OfflineAppearance.SkinId) : WornSkin();
        if (skin is { } shown) _viewer.Show(shown.Pixels, shown.Model, ViewerCape());
        else _viewer.Show(null, SkinModel.Classic, ViewerCape());
    }

    private (uint[] Pixels, SkinModel Model)? LibrarySkin(string? id)
    {
        if (id is null) return null;
        lock (_skins) { if (_skins.TryGetValue(id, out var skin)) return (skin.Pixels, skin.Model); }
        _ = PreloadSkin(id);
        return null;
    }

    // The cape page has no skin selection of its own (its library lists capes): capes are shown on the player as they look
    // now, the role's or account's current skin, else the default one.
    private (uint[] Pixels, SkinModel Model)? WornSkin()
    {
        if (WornSource() is { } source && _worn?.Source != source)
        {
            _worn = (source, null, SkinModel.Classic);
            try
            {
                SkinLibraryPreview skin = _library.ReadWornSkin(_account.Target, source);
                _worn = (source, GlassSkinTexture.Normalise(skin.Texture), skin.Model);
            }
            catch (Exception error) { Logger.Info(error, "读取角色当前皮肤失败"); }
        }
        return _worn is { Pixels: { } pixels } worn ? (pixels, worn.Model) : null;
    }

    // Account reads can fail while the login settings change; the page's own account refresh reports that.
    private string? WornSource()
    {
        try { return _library.WornSkinSource(_account.Target); }
        catch (Exception) { return null; }
    }

    // Microsoft previews mirror the account's equipped cape. Local cape previews can also show a library selection.
    private BitmapSource? ViewerCape()
    {
        bool capePage = _kind == SkinTextureKind.Cape;
        if (_account.Target?.Provider == AccountProvider.Microsoft)
        {
            if (_microsoftCapes is null) {
                if (!MicrosoftCapes && _account.Target is { } target) _ = PreloadMicrosoftCapes(target);
                return null;
            }
            if (_microsoftCapes.FirstOrDefault(cape => cape.Active)?.Texture is not { } uri) return null;
            if (RemoteCapes.TryGetValue(uri, out BitmapSource? remote)) return remote;
            _ = LoadRemoteCape(uri, null, CancellationToken.None);
            return null;
        }
        if (capePage && _selectedCape is { } picked && _capes.TryGetValue(picked, out BitmapSource? chosen)) return chosen;
        if (_account.OfflineAppearance.CapeId is { } worn)
        {
            if (_capes.TryGetValue(worn, out BitmapSource? cape)) return cape;
            _ = PreloadCape(worn);
        }
        return null;
    }

    private async Task PreloadMicrosoftCapes(SkinLibraryTarget target)
    {
        if (_capesRequested) return;
        _capesRequested = true;
        try
        {
            var capes = await _library.GetMicrosoftCapesAsync(target, CancellationToken.None);
            if (_account.Target != target || _microsoftCapes is not null) return;
            _microsoftCapes = capes;
            RefreshViewer();
        }
        catch (Exception error) { Logger.Info(error, "读取正版披风失败"); }
    }

    private async Task PreloadCape(string id)
    {
        if (!_preloading.Add("cape:" + id)) return;
        try
        {
            _capes[id] = await Task.Run(() => _library.LoadPreview(id, SkinTextureKind.Cape).Texture);
            RefreshViewer();
        }
        catch (Exception) { }
        finally { _preloading.Remove("cape:" + id); }
    }

    private async Task PreloadSkin(string id)
    {
        if (!_preloading.Add(id)) return;
        try
        {
            await Task.Run(() =>
            {
                SkinLibraryPreview preview = _library.LoadPreview(id, SkinTextureKind.Skin);
                uint[] pixels = GlassSkinTexture.Normalise(preview.Texture);
                lock (_skins) _skins[id] = (pixels, preview.Texture, preview.Model);
            });
            RefreshViewer();
        }
        catch (Exception) { }
        finally { _preloading.Remove(id); }
    }

    private void SetModel(SkinLibraryEntry entry, SkinModel model)
    {
        if (entry.Model == model) return;
        try { _library.SetModel(entry.Id, model); }
        catch (Exception error) { ModMain.Hint("切换模型失败：" + error.Message, ModMain.HintType.Red); return; }
        lock (_skins) _skins.Remove(entry.Id);
        Reload();
    }

    // ---------- Library actions ----------

    private void Rename(SkinLibraryEntry entry)
    {
        string? value = ModMain.MyMsgBoxInput("重命名", "输入新的名称。", entry.Name, HintText: "名称");
        if (string.IsNullOrWhiteSpace(value) || value.Trim() == entry.Name) return;
        try
        {
            SkinLibraryEntry renamed = _library.Rename(entry.Id, value.Trim(), entry.Kind);
            if (_selectedSkin == entry.Id) _selectedSkin = renamed.Id;
            if (_selectedCape == entry.Id) _selectedCape = renamed.Id;
            _accountKey = ""; RefreshAccount(updateContent: false); Reload();
        }
        catch (Exception error) { ModMain.Hint("重命名失败：" + error.Message, ModMain.HintType.Red); }
    }

    private void Remove(SkinLibraryEntry entry)
    {
        if (!ClassicAccountsPage.Confirm($"要从{(entry.Kind == SkinTextureKind.Skin ? "皮肤" : "披风")}库中删除「{entry.Name}」吗？", "删除", "删除")) return;
        try { _library.Remove(entry.Id, entry.Kind); }
        catch (Exception error) { ModMain.Hint("删除失败：" + error.Message, ModMain.HintType.Red); return; }
        if (_selectedSkin == entry.Id) _selectedSkin = null;
        if (_selectedCape == entry.Id) _selectedCape = null;
        _accountKey = ""; RefreshAccount(updateContent: false); Reload();
    }

    private void Import()
    {
        var picker = new OpenFileDialog { Title = _kind == SkinTextureKind.Skin ? "导入皮肤" : "导入披风", Filter = "PNG 图片|*.png", Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(ModMain.FrmMain) == true) ImportFiles(picker.FileNames);
    }

    private void ImportFiles(IEnumerable<string> files)
    {
        try
        {
            SkinImportResult result = _library.Import(files, _kind);
            if (result.Entries.Count > 0)
            {
                if (_kind == SkinTextureKind.Skin) _selectedSkin = result.Entries[^1].Id; else _selectedCape = result.Entries[^1].Id;
                ModMain.Hint("已导入 " + result.Entries.Count + " 个" + (_kind == SkinTextureKind.Skin ? "皮肤" : "披风"), ModMain.HintType.Green);
            }
            foreach (SkinImportError error in result.Errors.Take(3))
                ModMain.Hint(System.IO.Path.GetFileName(error.File) + "：" + error.Message, ModMain.HintType.Red);
        }
        catch (Exception error) { ModMain.Hint("导入失败：" + error.Message, ModMain.HintType.Red); }
        Reload();
    }

    private void ImportCurrent()
    {
        if (_account.Target is not { } target || !_account.CanImportCurrent)
        {
            ModMain.Hint("当前账号的皮肤还没有加载，或者没有可以导入的皮肤", ModMain.HintType.Red);
            return;
        }
        try
        {
            SkinLibraryEntry entry = _library.ImportCurrent(target, target.Name);
            // The account's own skin keeps its arm width: slim (Alex) skins leave the outer arm columns empty.
            try
            {
                uint[] pixels = GlassSkinTexture.Normalise(_library.LoadPreview(entry.Id).Texture);
                if (GlassSkinTexture.LooksSlim(pixels) && entry.Model != SkinModel.Slim) entry = _library.SetModel(entry.Id, SkinModel.Slim);
            }
            catch (Exception error) { Logger.Info(error, "判断皮肤模型失败"); }
            _selectedSkin = entry.Id;
            ModMain.Hint("已把 " + target.Name + " 的皮肤导入皮肤库", ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint("导入失败：" + error.Message, ModMain.HintType.Red); }
        Reload();
    }

    // ---------- Applying ----------

    private async Task ApplyAsync()
    {
        if (_busy || _account.Target is not { } target) return;
        SkinLibraryEntry? entry = SelectedEntry;
        try
        {
            if (target.Provider == AccountProvider.Offline)
            {
                if (entry is null) return;
                _library.SetOfflineTexture(target, _kind, entry.Id);
                RefreshAccountSkin(target.Provider);
                ModMain.Hint("已应用到 " + target.Name + "，启动游戏后生效", ModMain.HintType.Green);
            }
            else if (target.Provider == AccountProvider.Auth && _kind == SkinTextureKind.Cape)
            {
                if (_account.Wardrobe is { } wardrobe) { ModBase.OpenWebsite(wardrobe.AbsoluteUri); ModMain.Hint("请在网站的衣柜中更换披风"); }
            }
            else
            {
                if (entry is null && target.Provider != AccountProvider.Auth) return;
                // Uploading replaces the skin on the real Microsoft account: always ask first.
                if (target.Provider == AccountProvider.Microsoft && entry is not null &&
                    ModMain.MyMsgBox($"要把「{entry.Name}」上传为正版账号 {target.Name} 的皮肤吗？" + Environment.NewLine + "上传后会替换这个账号现在的皮肤。", "上传皮肤", "上传", "取消") != 1)
                    return;
                SetBusy(true);
                using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                Uri? wardrobe = entry is null ? _account.Wardrobe : await _library.ApplySkinAsync(target, entry.Id, cancel.Token);
                if (wardrobe is not null)
                {
                    ModBase.OpenWebsite(wardrobe.AbsoluteUri);
                    if (entry is not null) ModBase.OpenExplorer(_library.DirectoryFor(SkinTextureKind.Skin));
                    ModMain.Hint("已打开网站衣柜，请在那里上传这个皮肤（皮肤文件夹也已打开）");
                }
                else { RefreshAccountSkin(target.Provider); ModMain.Hint("皮肤已上传到正版账号", ModMain.HintType.Green); }
            }
        }
        catch (OperationCanceledException) { ModMain.Hint("应用超时，请稍后再试", ModMain.HintType.Red); }
        catch (Exception error) { ModMain.Hint("应用失败：" + error.Message, ModMain.HintType.Red); }
        finally { SetBusy(false); }
        _accountKey = ""; RefreshAccount(updateContent: false); Reload();
    }

    private void ResetOfflineSkin()
    {
        if (_busy || _kind != SkinTextureKind.Skin || _account.Target is not { Provider: AccountProvider.Offline } target) return;
        try
        {
            _library.SetOfflineTexture(target, SkinTextureKind.Skin, null);
            _selectedSkin = null;
            RefreshAccountSkin(target.Provider);
            ModMain.Hint("已恢复 " + target.Name + " 的默认皮肤", ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint("恢复失败：" + error.Message, ModMain.HintType.Red); }
        _accountKey = ""; RefreshAccount(updateContent: false); Reload();
    }

    private void ApplyOfflineCape(string? id)
    {
        if (_account.Target is not { Provider: AccountProvider.Offline } target) return;
        try
        {
            _library.SetOfflineTexture(target, SkinTextureKind.Cape, id);
            ModMain.Hint(id is null ? "已隐藏 " + target.Name + " 的披风" : "已应用披风，启动游戏后生效", ModMain.HintType.Green);
        }
        catch (Exception error) { ModMain.Hint("应用失败：" + error.Message, ModMain.HintType.Red); }
        _accountKey = ""; RefreshAccount(updateContent: false); Reload();
    }

    private async Task ApplyMicrosoftCape(SkinLibraryTarget target, string? capeId)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            _microsoftCapes = await _library.ApplyMicrosoftCapeAsync(target, capeId, cancel.Token);
            RefreshAccountSkin(target.Provider);
            ModMain.Hint(capeId is null ? "已隐藏正版披风" : "已更换正版披风", ModMain.HintType.Green);
            ShowMicrosoftCapes(target, CancellationToken.None);
        }
        catch (Exception error) { ModMain.Hint("更换披风失败：" + error.Message, ModMain.HintType.Red); }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy) { _busy = busy; RefreshSide(); }

    // The account head (launch page, account page) reloads from the changed skin right away.
    private static void RefreshAccountSkin(AccountProvider provider)
    {
        try
        {
            switch (provider)
            {
                case AccountProvider.Offline: PageLaunchLeft.SkinLegacy.Start(IsForceRestart: true); break;
                case AccountProvider.Microsoft: PageLaunchLeft.SkinMs.Start(IsForceRestart: true); break;
            }
        }
        catch (Exception error) { Logger.Info(error, "刷新账号皮肤失败"); }
    }
}
