// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PCL;

/// <summary>
/// 账号与皮肤库 as a classic detail page: a sidebar of sections (正版账号, 离线账号, 外置登录, 皮肤库, 披风) and classic cards
/// and list rows on the right. It offers everything the workbench account page does — several saved accounts per
/// method, Yggdrasil sites and their characters, and the skin library — through <see cref="ClassicAccountOps"/>.
/// </summary>
internal sealed class ClassicAccountsPage : MyPageRight
{
    internal enum Section { Microsoft, Offline, External, Skins, Capes }
    internal const string Title = "账号与皮肤库";
    private const string PlusLogo = "M11,4 H13 V11 H20 V13 H13 V20 H11 V13 H4 V11 H11 Z";
    private const string CapeLogo = "M6,3 H18 L20,21 L12,18 L4,21 Z";
    private const string PersonLogo = "M12,12 A4.5,4.5 0 1 0 12,3 A4.5,4.5 0 1 0 12,12 Z M3,21 C3,16 7,14 12,14 C17,14 21,16 21,21 Z";

    private static ClassicAccountsPage? _current;
    private readonly FormMain _owner;
    private readonly PageLaunchLeft _source;
    internal MyPageLeft Navigation { get; }
    private readonly Dictionary<Section, MyListItem> _items = new();
    private readonly MyScrollViewer _scroll;
    private readonly StackPanel _content = new() { Margin = new Thickness(25, 10, 25, 25) };
    private readonly DispatcherTimer _poll;
    private Section _section = Section.Microsoft;
    private ISectionView? _view;
    private string? _pendingExternalServer;
    private bool _disposed, _selecting;

    internal interface ISectionView
    {
        IEnumerable<FrameworkElement> Cards { get; }
        void Refresh();
        void Leave();
    }

    private ClassicAccountsPage(FormMain owner)
    {
        _owner = owner;
        _source = ModMain.FrmLaunchLeft;
        // ---------- Sidebar ----------
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 12), MinWidth = 152 };
        list.Children.Add(Caption("账号", first: true));
        list.Children.Add(NavItem(Section.Microsoft, "正版账号", _source.RadioLoginType5.Logo, 1));
        list.Children.Add(NavItem(Section.Offline, "离线账号", _source.RadioLoginType0.Logo, .85));
        list.Children.Add(NavItem(Section.External, "外置登录", ModBase.Logo.IconButtonServer, .9));
        list.Children.Add(Caption("外观"));
        list.Children.Add(NavItem(Section.Skins, "皮肤库", ClassicAccountPanel.WardrobeLogo, .8));
        list.Children.Add(NavItem(Section.Capes, "披风", CapeLogo, .75));
        Navigation = new MyPageLeft { Children = { list } };

        // ---------- Content ----------
        _scroll = new MyScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Child = _scroll;
        PanScroll = "PanAccountsScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, _scroll);

        // Login loaders and skin downloads change without events; follow them only while the page is shown.
        _poll = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _poll.Tick += (_, _) => _view?.Refresh();
        PageEntering += () => { if (_disposed) return; Show(_section, animate: false); _poll.Start(); };
        PageLeaving += () => { _poll.Stop(); _view?.Leave(); };
        owner.Closed += (_, _) => Dispose();
    }

    /// <summary>Opens the page on <paramref name="section"/>; the page is built once per window.</summary>
    internal static void Open(FormMain? owner, Section section = Section.Microsoft, string? externalServer = null)
    {
        if (owner is null) return;
        if (_current is null || _current._disposed || !ReferenceEquals(_current._owner, owner)) _current = new ClassicAccountsPage(owner);
        ClassicAccountsPage page = _current;
        if (externalServer is not null && page._view is ExternalView { IsBusy: true })
        {
            ModMain.Hint("请等当前外置登录操作完成后再拖入验证服务器。", ModMain.HintType.Red);
            return;
        }
        page._section = section;
        page._pendingExternalServer = externalServer;
        if (ReferenceEquals(owner.PageRight, page))
        {
            // PageRight is assigned before its enter animation finishes.
            if (externalServer is null || page._poll.IsEnabled) page.Show(section, animate: true);
            return;
        }
        owner.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.HelpDetail, Additional = new object[] { Title, page, page.Navigation } });
        if (!ReferenceEquals(owner.PageRight, page)) page._pendingExternalServer = null;
    }

    private void Show(Section section, bool animate)
    {
        _view?.Leave();
        _section = section;
        string? externalServer = _pendingExternalServer;
        _pendingExternalServer = null;
        _selecting = true;
        try { if (!_items[section].Checked) _items[section].Checked = true; }
        finally { _selecting = false; }
        _view = section switch {
            Section.Microsoft => new MicrosoftView(this),
            Section.Offline => new OfflineView(this),
            Section.External => new ExternalView(this, externalServer),
            _ => new ClassicSkinLibraryView(section == Section.Capes, () => _source)
        };
        _content.Children.Clear();
        foreach (FrameworkElement card in _view.Cards) _content.Children.Add(card);
        _view.Refresh();
        _scroll.ScrollToTop();
        if (animate) PlaySectionEnter();
    }

    // A section switch inside the page: the cards rise and fade in. The page's own enter animation is not reused, since it
    // drives the page state machine and must only run when the whole page enters.
    private void PlaySectionEnter()
    {
        if (ModAnimation.AniControlEnabled != 0 || !SystemParameters.ClientAreaAnimation) return;
        var duration = new Duration(TimeSpan.FromMilliseconds(220));
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var lift = new TranslateTransform(0, 14);
        _content.RenderTransform = lift;
        lift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(0, duration) { EasingFunction = ease });
        _content.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, duration) { EasingFunction = ease });
    }

    private void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop();
        _view?.Leave();
        if (ReferenceEquals(_current, this)) _current = null;
    }

    // ---------- Sidebar pieces (the PageDownloadLeft look) ----------

    private static TextBlock Caption(string text, bool first = false) =>
        new() { Text = text, Margin = new Thickness(13, first ? 12 : 20, 5, 4), Opacity = .6, FontSize = 12 };

    private MyListItem NavItem(Section section, string title, string logo, double scale)
    {
        var item = new MyListItem { Title = title, Logo = logo, LogoScale = scale, Type = MyListItem.CheckType.RadioBox,
            Height = 36, MinPaddingRight = 35, IsScaleAnimationEnabled = false };
        item.Check += (_, _) => { if (!_selecting && _section != section) Show(section, animate: true); };
        _items[section] = item;
        return item;
    }

    // ---------- Shared classic building blocks ----------

    internal static (MyCard Card, StackPanel Body) Card(string title, bool list = false)
    {
        var body = new StackPanel { Margin = list ? new Thickness(12, 38, 12, 12) : new Thickness(25, 40, 25, 18) };
        var card = new MyCard { Title = title, Margin = new Thickness(0, 0, 0, 15) };
        card.Children.Add(body);
        return (card, body);
    }

    internal static MyButton Button(string text, Action click, bool primary = false, double width = double.NaN)
    {
        var button = new MyButton { Text = text, Height = 35, MinWidth = 100, Width = width, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 10, 0),
            ColorType = primary ? MyButton.ColorState.Highlight : MyButton.ColorState.Normal };
        button.Click += (_, _) => click();
        return button;
    }

    internal static MyIconButton RowButton(string logo, string tip, Action click)
    {
        var button = new MyIconButton { Logo = logo, ToolTip = tip, Width = 25, Height = 25 };
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    internal static MyListItem Row(string title, string info, Action? click)
    {
        var row = new MyListItem { Title = title, Info = info, Height = 42, MinPaddingRight = 35, IsScaleAnimationEnabled = true,
            Type = click is null ? MyListItem.CheckType.None : MyListItem.CheckType.Clickable };
        if (click is not null) row.Click += (_, _) => click();
        return row;
    }

    internal static TextBlock Note(string text) =>
        new() { Text = text, FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(13, 4, 8, 6) };

    /// <summary>A form row: a fixed label column and the control, like the settings pages.</summary>
    internal static Grid FormRow(string label, UIElement control, double top = 0)
    {
        var row = new Grid { Margin = new Thickness(0, top, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    internal static bool Confirm(string text, string title, string action) =>
        ModMain.MyMsgBox(text, title, action, "取消", IsWarn: true) == 1;

    /// <summary>Loads a head into a row's logo once it is available; rows dropped meanwhile are left alone.</summary>
    internal static async void ShowHead(MyListItem row, Task<BitmapSource?> head)
    {
        try { if (await head is { } image) row.LogoImage = image; }
        catch (Exception error) { Logger.Info(error, "读取头像失败"); }
    }

    // ---------- 正版账号 ----------

    private sealed class MicrosoftView : ISectionView
    {
        private readonly ClassicAccountsPage _page;
        private readonly MyCard _currentCard, _savedCard;
        private readonly StackPanel _saved;
        private readonly Image _head = new() { Width = 48, Height = 48 };
        private readonly TextBlock _name = new() { FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _method = new() { FontSize = 12, Opacity = .6, Margin = new Thickness(0, 3, 0, 0) };
        private readonly MyHint _progress = new() { Theme = MyHint.Themes.Blue, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        private readonly MyButton _login, _skin, _edit, _signOut;
        private string _signature = "";

        internal MicrosoftView(ClassicAccountsPage page)
        {
            _page = page;
            PageLaunchLeft source = page._source;
            StackPanel body;
            (_currentCard, body) = Card("当前正版账号");
            RenderOptions.SetBitmapScalingMode(_head, BitmapScalingMode.NearestNeighbor);
            var identity = new Grid();
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            identity.ColumnDefinitions.Add(new ColumnDefinition());
            identity.Children.Add(_head);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Children = { _name, _method } };
            Grid.SetColumn(text, 1); identity.Children.Add(text);
            body.Children.Add(identity);
            body.Children.Add(_progress);
            _login = Button("登录正版账号", () => ClassicAccountOps.AddMicrosoft(source, Refresh), primary: true);
            _skin = Button("皮肤与披风", () => { if (ClassicAccountOps.SkinMenu(source) is { } menu) ClassicAccountOps.ShowMenu(menu, _skin!); });
            _edit = Button("修改信息", () => { if (ClassicAccountOps.EditMenu(source) is { } menu) ClassicAccountOps.ShowMenu(menu, _edit!); });
            _signOut = Button("退出登录", () => { ClassicAccountOps.SignOutMicrosoft(source); Refresh(); });
            foreach (MyButton button in new[] { _login, _skin, _edit, _signOut }) _actions.Children.Add(button);
            body.Children.Add(_actions);

            (_savedCard, _saved) = Card("已保存的正版账号", list: true);
            var links = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Opacity = .5, Margin = new Thickness(0, 0, 0, 15) };
            links.Children.Add(Link("»  购买正版", "https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj"));
            links.Children.Add(new Border { Width = 30 });
            links.Children.Add(Link("»  前往官网", "https://www.minecraft.net/zh-hans"));
            Cards = [_currentCard, _savedCard, links];
        }

        public IEnumerable<FrameworkElement> Cards { get; }

        private static MyTextButton Link(string text, string url)
        {
            var link = new MyTextButton { Text = text };
            link.Click += (_, _) => ModBase.OpenWebsite(url);
            return link;
        }

        public void Refresh()
        {
            PageLaunchLeft source = _page._source;
            bool microsoft = ClassicAccountOps.CurrentMethod(source) == AccountMethod.Microsoft;
            bool signedIn = microsoft && ClassicAccountOps.MicrosoftSignedIn(source);
            AccountIdentity identity = ClassicAccountOps.ReadIdentity(source);
            _head.Source = signedIn ? identity.Avatar : null;
            _head.Visibility = signedIn && identity.Avatar is not null ? Visibility.Visible : Visibility.Collapsed;
            _name.Text = signedIn ? identity.Name : microsoft ? "未登录" : "当前使用的不是正版账号";
            _method.Text = signedIn ? "Microsoft 账号 · 启动游戏时使用此账号" : "登录后即可使用正版账号启动游戏，已登录的账号会保存在下方。";
            double? progress = ClassicAccountOps.MicrosoftLoginProgress();
            _progress.Text = progress is { } value ? $"正在登录 Microsoft 账号… {value:P0}" : "";
            _progress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
            Visible(_login, !signedIn && progress is null);
            Visible(_skin, ClassicAccountOps.SkinMenu(source) is not null && signedIn);
            Visible(_edit, ClassicAccountOps.EditMenu(source) is not null);
            Visible(_signOut, signedIn);

            IReadOnlyList<string> accounts = ClassicAccountOps.SavedMicrosoftAccounts();
            string current = signedIn ? identity.RawName : "";
            string signature = current + "|" + string.Join("|", accounts) + "|" + (identity.Avatar?.GetHashCode() ?? 0);
            if (signature == _signature) return;
            _signature = signature;
            _savedCard.Title = accounts.Count == 0 ? "已保存的正版账号" : $"已保存的正版账号 ({accounts.Count})";
            _saved.Children.Clear();
            foreach (string name in accounts)
            {
                bool inUse = string.Equals(name, current, StringComparison.OrdinalIgnoreCase);
                MyListItem row = Row(name, inUse ? "正在使用" : "点击切换到此账号", inUse ? null : () => ClassicAccountOps.UseMicrosoft(source, name, Refresh));
                if (inUse && identity.Avatar is not null) row.LogoImage = identity.Avatar; else { row.Logo = PersonLogo; row.LogoScale = .7; }
                string chosen = name;
                row.Buttons = [RowButton(ModBase.Logo.IconButtonDelete, "删除此账号", () => {
                    if (!Confirm($"要从启动器中删除正版账号 {chosen} 吗？\n删除后再次使用需要重新登录。", "删除账号", "删除")) return;
                    if (inUse) ClassicAccountOps.SignOutMicrosoft(source);
                    ClassicAccountOps.DeleteAccount(chosen, microsoft: true);
                    Refresh();
                })];
                _saved.Children.Add(row);
            }
            MyListItem add = Row("添加正版账号", "使用 Microsoft 账号登录，登录完成后会出现在这里", () => ClassicAccountOps.AddMicrosoft(source, Refresh));
            add.Logo = PlusLogo; add.LogoScale = .7;
            _saved.Children.Add(add);
        }

        public void Leave() { }
    }

    // ---------- 离线账号 ----------

    private sealed class OfflineView : ISectionView
    {
        private readonly ClassicAccountsPage _page;
        private readonly MyCard _listCard;
        private readonly StackPanel _list;
        private readonly MyTextBox _name = new() { Height = 35, MaxLength = 16, HintText = "游戏用户名", ShowValidateResult = false };
        private readonly MyHint _warning = new() { Theme = MyHint.Themes.Red, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        private readonly Dictionary<string, Task<BitmapSource?>> _heads = new(StringComparer.OrdinalIgnoreCase);
        private string _signature = "";

        internal OfflineView(ClassicAccountsPage page)
        {
            _page = page;
            (_listCard, _list) = Card("离线账号", list: true);
            var (addCard, add) = Card("添加离线账号");
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AutomationProperties.SetName(_name, "离线账号的游戏用户名");
            row.Children.Add(_name);
            MyButton submit = Button("添加并使用", Add, primary: true);
            submit.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(submit, 1); row.Children.Add(submit);
            add.Children.Add(row);
            add.Children.Add(_warning);
            _name.TextChanged += (_, _) => {
                string? warning = _name.Text.Trim().Length == 0 ? null : ClassicAccountOps.OfflineNameWarning(_name.Text);
                _warning.Text = warning ?? "";
                _warning.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
            };
            _name.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Add(); } };
            var hint = new MyHint { Theme = MyHint.Themes.Blue, Margin = new Thickness(0, 0, 0, 15),
                Text = "离线账号可以在「皮肤库」中更换皮肤和披风，启动游戏后生效。点击这里打开皮肤库。" };
            hint.Click += (_, _) => page.Show(Section.Skins, animate: true);
            Cards = [_listCard, addCard, hint];
        }

        public IEnumerable<FrameworkElement> Cards { get; }

        private void Add()
        {
            string name = _name.Text.Trim();
            if (ClassicAccountOps.OfflineNameError(name) is { } error) { ModMain.Hint(error, ModMain.HintType.Red); return; }
            ClassicAccountOps.UseOffline(_page._source, name);
            _name.Text = "";
            ModMain.Hint("已切换到离线账号 " + name, ModMain.HintType.Green);
            Refresh();
        }

        public void Refresh()
        {
            PageLaunchLeft source = _page._source;
            bool offline = ClassicAccountOps.CurrentMethod(source) == AccountMethod.Offline;
            string current = offline ? ClassicAccountOps.ReadIdentity(source).RawName : "";
            string[] players = ClassicAccountOps.OfflinePlayers();
            string signature = current + "|" + string.Join("|", players);
            if (signature == _signature) return;
            _signature = signature;
            _listCard.Title = players.Length == 0 ? "离线账号" : $"离线账号 ({players.Length})";
            _list.Children.Clear();
            if (players.Length == 0) _list.Children.Add(Note("还没有离线账号，在下方输入游戏用户名即可添加。"));
            foreach (string player in players)
            {
                bool inUse = string.Equals(player, current, StringComparison.OrdinalIgnoreCase);
                string chosen = player;
                MyListItem row = Row(player, inUse ? "正在使用" : "点击切换到此账号", inUse ? null : () => { ClassicAccountOps.UseOffline(source, chosen); Refresh(); });
                row.Logo = PersonLogo; row.LogoScale = .7;
                if (!_heads.TryGetValue(player, out var head)) _heads[player] = head = LauncherApplicationServices.SkinLibrary.ReadOfflineAvatarAsync(player);
                ShowHead(row, head);
                row.Buttons = [RowButton(ModBase.Logo.IconButtonDelete, "删除此账号", () => {
                    if (!Confirm($"要删除离线账号 {chosen} 吗？", "删除账号", "删除")) return;
                    ClassicAccountOps.DeleteAccount(chosen, microsoft: false);
                    source.RefreshPage(false, false);
                    Refresh();
                })];
                _list.Children.Add(row);
            }
        }

        public void Leave() { }
    }

    // ---------- 外置登录 ----------

    private sealed class ExternalView : ISectionView
    {
        private readonly ClassicAccountsPage _page;
        private readonly MyCard _sitesCard, _charactersCard, _formCard;
        private readonly StackPanel _sites, _characters;
        private readonly MyTextBox _siteName = new() { Height = 30, HintText = "可选，如 LittleSkin", ShowValidateResult = false };
        private readonly MyTextBox _server = new() { Height = 30, HintText = "Yggdrasil 验证服务器地址，如 littleskin.cn", ShowValidateResult = false };
        private readonly MyTextBox _user = new() { Height = 30, HintText = "账号或邮箱", ShowValidateResult = false };
        private readonly PasswordBox _password = new() { Height = 30, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly MyCheckBox _remember = new() { Text = "记住密码", Margin = new Thickness(0, 2, 0, 0) };
        private readonly MyHint _error = new() { Theme = MyHint.Themes.Red, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        private readonly TextBlock _status = new() { FontSize = 12, Opacity = .7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        private readonly MyButton _submit;
        private SkinSite? _selected;
        private SkinSiteAccount? _choosingAccount;
        private bool _busy, _choosing;
        private string _sitesSignature = "", _charactersSignature = "";
        private CancellationTokenSource _heads = new();

        internal ExternalView(ClassicAccountsPage page, string? externalServer)
        {
            _page = page;
            (_sitesCard, _sites) = Card("验证服务器", list: true);
            (_charactersCard, _characters) = Card("选择角色", list: true);
            StackPanel form;
            (_formCard, form) = Card("添加验证服务器");
            form.Children.Add(FormRow("名称", _siteName));
            form.Children.Add(FormRow("验证服务器", _server));
            form.Children.Add(FormRow("账号", _user));
            AutomationProperties.SetName(_password, "密码");
            form.Children.Add(FormRow("密码", _password));
            form.Children.Add(FormRow("", _remember));
            form.Children.Add(_error);
            _submit = Button("登录", () => _ = SubmitAsync(), primary: true, width: 120);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(110, 10, 0, 0), Children = { _submit, _status } };
            form.Children.Add(actions);
            foreach (Control box in new Control[] { _siteName, _server, _user, _password })
                box.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; _ = SubmitAsync(); } };
            var hint = new MyHint { Theme = MyHint.Themes.Blue, Margin = new Thickness(0, 0, 0, 15),
                Text = "外置登录使用 Yggdrasil 协议（如 LittleSkin、BlessingSkin 站点）。账号和密码只发送给你填写的验证服务器。" };
            Cards = [_sitesCard, _charactersCard, _formCard, hint];
            List<SkinSite> sites = GlassSkinSites.Load();
            if (externalServer is not null)
            {
                _server.Text = externalServer;
                _siteName.Text = sites.FirstOrDefault(site => GlassSkinSites.SameServer(site.Server, externalServer))?.Name ?? "";
            }
            else
            {
                _selected = GlassSkinSites.Current(sites)?.Site;
                if (_selected is not null) _server.Text = _selected.Server;
            }
        }

        internal bool IsBusy => _busy;
        public IEnumerable<FrameworkElement> Cards { get; }

        public void Refresh()
        {
            List<SkinSite> sites = GlassSkinSites.Load();
            SkinSiteCharacter? active = ClassicAccountOps.SiteMode ? GlassSkinSites.Current(sites) : null;
            if (_selected is not null) _selected = sites.FirstOrDefault(site => GlassSkinSites.SameServer(site.Server, _selected.Server));
            RefreshSites(sites, active);
            RefreshCharacters(active);
            _formCard.Title = _selected is null ? "添加验证服务器" : $"登录 {SiteLabel(_selected)} 的其他账号";
            _submit.IsEnabled = !_busy;
        }

        private static string SiteLabel(SkinSite site) => site.Name.Length > 0 ? site.Name : ClassicAccountOps.SiteHost(site);

        private void RefreshSites(List<SkinSite> sites, SkinSiteCharacter? active)
        {
            string signature = string.Join("|", sites.Select(site => site.Server + ":" + site.Name + ":" + GlassSkinSites.Characters(site).Count())) +
                "#" + active?.Site.Server + "#" + _selected?.Server;
            if (signature == _sitesSignature) return;
            _sitesSignature = signature;
            _sitesCard.Title = sites.Count == 0 ? "验证服务器" : $"验证服务器 ({sites.Count})";
            _sites.Children.Clear();
            if (sites.Count == 0) _sites.Children.Add(Note("还没有添加验证服务器，在下方填写地址并登录即可添加。"));
            foreach (SkinSite site in sites)
            {
                SkinSite chosen = site;
                int count = GlassSkinSites.Characters(site).Count();
                bool inUse = active is not null && GlassSkinSites.SameServer(active.Site.Server, site.Server);
                string info = ClassicAccountOps.SiteHost(site) + (count > 0 ? $" · {count} 个角色" : "") + (inUse ? " · 正在使用" : "");
                MyListItem row = Row(SiteLabel(site), info, () => Select(chosen));
                row.Type = MyListItem.CheckType.RadioBox;
                row.Checked = _selected is not null && GlassSkinSites.SameServer(_selected.Server, site.Server);
                row.Logo = ModBase.Logo.IconButtonServer; row.LogoScale = .8;
                row.Buttons = [RowButton(ModBase.Logo.IconButtonDelete, "删除此验证服务器", () => {
                    if (_busy || !Confirm($"要删除验证服务器 {SiteLabel(chosen)} 以及在其中保存的账号和角色吗？", "删除验证服务器", "删除")) return;
                    ClassicAccountOps.DeleteSite(_page._source, chosen);
                    if (_selected is not null && GlassSkinSites.SameServer(_selected.Server, chosen.Server)) { _selected = null; _server.Text = ""; }
                    EndChoosing();
                    Refresh();
                })];
                _sites.Children.Add(row);
            }
        }

        private void Select(SkinSite site)
        {
            if (_busy) return;
            EndChoosing();
            _selected = site;
            _server.Text = site.Server;
            _siteName.Text = site.Name;
            Refresh();
        }

        private void RefreshCharacters(SkinSiteCharacter? active)
        {
            List<SkinSiteCharacter> characters = _selected is null ? new() : _choosingAccount is { } account
                ? account.Profiles.Select(profile => new SkinSiteCharacter(_selected, account, profile)).ToList()
                : GlassSkinSites.Characters(_selected).ToList();
            _charactersCard.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
            string signature = string.Join("|", characters.Select(character => character.Key)) + "#" + active?.Key + "#" + _choosing;
            if (signature == _charactersSignature) return;
            _charactersSignature = signature;
            _heads.Cancel();
            _heads = new CancellationTokenSource();
            CancellationToken token = _heads.Token;
            _charactersCard.Title = _selected is null ? "选择角色" : _choosing ? $"选择要使用的角色 · {SiteLabel(_selected)}" : $"角色 · {SiteLabel(_selected)}";
            _characters.Children.Clear();
            if (characters.Count == 0)
                _characters.Children.Add(Note("这个验证服务器还没有可用的角色，在下方登录账号后选择角色。"));
            foreach (SkinSiteCharacter character in characters)
            {
                bool inUse = active is not null && GlassSkinSites.SameCharacter(active, character);
                SkinSiteCharacter chosen = character;
                MyListItem row = Row(character.Profile.Name, character.Account.Username + (inUse ? " · 正在使用" : ""), inUse ? null : () => _ = UseAsync(chosen));
                row.Logo = PersonLogo; row.LogoScale = .7;
                ShowHead(row, GlassSkinSites.Head(character.Site.Server, character.Profile.Id, token));
                _characters.Children.Add(row);
            }
        }

        private async Task UseAsync(SkinSiteCharacter character)
        {
            if (_busy) return;
            SetBusy(true, "正在切换到 " + character.Profile.Name + "…");
            bool used = await ClassicAccountOps.UseCharacterAsync(_page._source, character);
            SetBusy(false);
            if (used) {
                EndChoosing();
                ModMain.Hint("已切换到外置登录角色 " + character.Profile.Name, ModMain.HintType.Green);
            }
            Refresh();
        }

        private async Task SubmitAsync()
        {
            if (_busy) return;
            _error.Visibility = Visibility.Collapsed;
            string address = _server.Text.Trim(), user = _user.Text.Trim(), password = _password.Password, typedName = _siteName.Text.Trim();
            if (address.Length == 0) { ShowError("请填写验证服务器地址。"); return; }
            if (user.Length == 0 || password.Length == 0) { ShowError("请填写账号和密码。"); return; }
            SetBusy(true, "正在连接验证服务器…");
            try
            {
                var result = await GlassSkinSites.SignIn(address, user, password, _remember.Checked,
                    (original, destination) => ModMain.MyMsgBox($"验证地址：{original.GetLeftPart(UriPartial.Authority)}\n密码实际将发送到：{destination.GetLeftPart(UriPartial.Authority)}",
                        "确认外置登录接收方", "取消", "继续登录", IsWarn: true) == 2);
                if (result is null || _page._disposed) return;
                var (server, metaName, register, account) = result.Value;
                SkinSite saved = ClassicAccountOps.SaveSiteAccount(server, typedName, metaName, register, account);
                _password.Clear();
                _selected = saved;
                // The account is signed in; its character is chosen next, in the list above the form.
                GlassSkinSites.BeginRoleSelection(this);
                _choosing = true;
                _choosingAccount = account;
                ModMain.Hint(account.Profiles.Count == 0 ? "登录成功，但这个账号还没有角色，请先在网站上创建角色。" : "登录成功，请选择要使用的角色。", ModMain.HintType.Green);
            }
            catch (SkinSiteException failure) { ShowError(failure.Message); }
            catch (Exception failure) { Logger.Warn(failure, "外置登录登录失败"); ShowError("登录失败：" + failure.Message); }
            finally { SetBusy(false); Refresh(); }
        }

        private void ShowError(string message)
        {
            _error.Text = message;
            _error.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy, string status = "")
        {
            _busy = busy;
            _status.Text = status;
            _submit.IsEnabled = !busy;
            _sites.IsEnabled = _characters.IsEnabled = !busy;
        }

        private void EndChoosing()
        {
            if (!_choosing) return;
            _choosing = false;
            _choosingAccount = null;
            GlassSkinSites.EndRoleSelection(this);
        }

        public void Leave()
        {
            _heads.Cancel();
            EndChoosing();
        }
    }

    private static void Visible(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
}
