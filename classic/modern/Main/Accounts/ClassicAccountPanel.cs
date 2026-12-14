// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>
/// The launch page's account area, laid out like the original LF login area: the 正版 / 离线 / 外置登录 tabs on top,
/// the skin head with its soft shadow, the player name and method, and the small icon bar under it. The account
/// system behind it is the new one: several saved accounts per method, Yggdrasil sites with characters, and the skin
/// library. The original login pages stay alive in a hidden holder; they own sessions, loaders and skins.
/// </summary>
internal sealed class ClassicAccountPanel : Grid
{
    internal const string WardrobeLogo = "M8,3 L12,5 L16,3 L22,7 L19,12 L17,11 V21 H7 V11 L5,12 L2,7 Z";
    private const string PersonLogo = "M660.338 528.065c63.61-46.825 105.131-121.964 105.131-206.83 0-141.7-115.29-256.987-256.997-256.987-141.706 0-256.998 115.288-256.998 256.987 0 85.901 42.52 161.887 107.456 208.562-152.1 59.92-260.185 207.961-260.185 381.211 0 21.33 17.287 38.618 38.618 38.618 21.33 0 38.618-17.288 38.618-38.618 0-182.3 148.3-330.6 330.6-330.6s330.6 148.3 330.6 330.6c0 21.33 17.287 38.618 38.618 38.618 21.33 0 38.618-17.288 38.618-38.618 0-171.24-105.65-317.93-254.68-379.31zM328.809 321.235c0-99.07 80.58-179.64 179.63-179.64 99.05 0 179.63 80.57 179.63 179.64 0 99.05-80.58 179.62-179.63 179.62-99.05 0-179.63-80.57-179.63-179.62z";

    private readonly PageLaunchLeft _source;
    private readonly MyRadioButton _tabMicrosoft, _tabOffline, _tabExternal;
    /// <summary>The method tabs; the launch page places them at the top of its left column, like the original login tabs.</summary>
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(20, 22, 20, 0) };
    private readonly Grid _head = new() { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center,
        Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "管理账号" };
    private readonly DropShadowEffect _headShadow = new() { BlurRadius = 10, ShadowDepth = 0, Opacity = .2 };
    private readonly Image _avatar = new() { Width = 56, Height = 56, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Path _placeholder = new() { Data = Geometry.Parse(PersonLogo), Width = 40, Stretch = Stretch.Uniform, Opacity = .7 };
    private const string SwitchLogo = "M7,7 H17 V4 L21,8 L17,12 V9 H7 Z M17,17 H7 V20 L3,16 L7,12 V15 H17 Z";
    private readonly TextBlock _name = new() { FontSize = 17, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 12, 8, 0) };
    private readonly TextBlock _method = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 8, 8, 0) };
    private readonly TextBlock _progress = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly MyButton _primary = new() { Height = 32, MinWidth = 150, Padding = new Thickness(14, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 14, 0, 0), ColorType = MyButton.ColorState.Highlight };
    private readonly MyIconButton _skin, _edit, _switch;
    private Action? _primaryAction;
    private readonly DispatcherTimer _poll;
    private string? _shownKey;
    private bool _syncingTabs;
    // The account block is centred on the whole launch column (not only the space between the tabs and the launch
    // options), shifted as far as the row allows so it never overlaps either. When the row is shorter than the block
    // (a small window with 启动前检查 open), the block scales down to fit, as the workbench does with its instance block
    // and as the original login area did with its Viewbox, instead of running under the tabs or the options.
    private readonly StackPanel _stack = new();
    private readonly Viewbox _fit = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _shift = new();

    private void Recenter()
    {
        if (Parent is not FrameworkElement column || !IsLoaded || ActualHeight <= 0 || _fit.ActualHeight <= 0) return;
        double rowTop = TranslatePoint(new Point(0, 0), column).Y;
        double slack = Math.Max(0, (ActualHeight - _fit.ActualHeight) / 2);
        double wanted = column.ActualHeight / 2 - (rowTop + ActualHeight / 2);
        _shift.Y = Math.Round(Math.Clamp(wanted, -slack, slack));
    }

    private ClassicAccountPanel(PageLaunchLeft source)
    {
        _source = source;
        Margin = new Thickness(20, 0, 20, 6);
        var stack = _stack;

        // ---------- Method tabs (the original PanType look) ----------
        _tabMicrosoft = Tab("正版", source.RadioLoginType5.Logo, 1, AccountMethod.Microsoft);
        _tabOffline = Tab("离线", source.RadioLoginType0.Logo, .85, AccountMethod.Offline);
        _tabExternal = Tab("外置", ModBase.Logo.IconButtonServer, .95, AccountMethod.External);
        foreach (MyRadioButton tab in new[] { _tabMicrosoft, _tabOffline, _tabExternal }) _tabs.Children.Add(tab);

        // ---------- Skin head (the original MySkin look) ----------
        _head.SetResourceReference(BackgroundProperty, "ColorBrushSemiTransparent");
        _head.Effect = _headShadow;
        RenderOptions.SetBitmapScalingMode(_avatar, BitmapScalingMode.NearestNeighbor);
        _placeholder.SetResourceReference(Shape.FillProperty, "ColorBrush2");
        _head.Children.Add(_placeholder);
        _head.Children.Add(_avatar);
        AutomationProperties.SetName(_head, "管理账号");
        _head.MouseLeftButtonUp += (_, args) => { args.Handled = true; OpenPage(); };
        ClassicControlAccess.Attach(_head, OpenPage, 4);
        stack.Children.Add(_head);

        _name.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1");
        _method.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray3");
        _progress.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush3");
        stack.Children.Add(_name);

        // ---------- Icon capsule right under the name (the original PanButtons) ----------
        // 皮肤: the skin library plus the account's own skin menu; 修改信息: Microsoft only; 切换账号: saved accounts.
        _skin = IconButton(WardrobeLogo, "皮肤与披风", .9, () => ClassicAccountMenu.BuildSkinMenu(_source).IsOpenAt(_skin!));
        _edit = IconButton(ModBase.Logo.IconButtonEdit, "修改信息", 1, () => { if (ClassicAccountOps.EditMenu(_source) is { } menu) ClassicAccountOps.ShowMenu(menu, _edit!); });
        _switch = IconButton(SwitchLogo, "切换账号", .85, () => ClassicAccountMenu.Build(_source, Refresh).IsOpenAt(_switch!));
        var capsule = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 3, 1, 3), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _skin, _edit, _switch } } };
        capsule.SetResourceReference(Border.BackgroundProperty, "ColorBrush8");
        stack.Children.Add(capsule);
        stack.Children.Add(_method);
        stack.Children.Add(_progress);
        _primary.Click += (_, _) => _primaryAction?.Invoke();
        stack.Children.Add(_primary);

        _fit.Child = stack;
        _fit.RenderTransform = _shift;
        Children.Add(_fit);
        SizeChanged += (_, _) => Recenter();
        _fit.SizeChanged += (_, _) => Recenter();
        bool watchingColumn = false;
        Loaded += (_, _) => {
            if (!watchingColumn && Parent is FrameworkElement column) { watchingColumn = true; column.SizeChanged += (_, _) => Recenter(); }
            Recenter();
        };

        ModTheme.WatchTheme(this, () => _headShadow.Color = ModTheme.ThemeBrush("ColorBrush2").Color);
        // Login loaders and skin downloads finish without events this view can hook; poll only while it is shown.
        _poll = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _poll.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => { if (IsVisible) { Refresh(); _poll.Start(); } else _poll.Stop(); };
        Unloaded += (_, _) => _poll.Stop();
    }

    /// <summary>Replaces the launch page's original login tabs and forms with the account panel.</summary>
    internal static void Install(PageLaunchLeft page)
    {
        // Keep the original parts measured and alive but invisible; they are the state owners of every login method.
        var holder = new Canvas { Visibility = Visibility.Hidden, IsHitTestVisible = false, ClipToBounds = true, Width = 0, Height = 0 };
        var loginHost = (UIElement)LogicalTreeHelper.GetParent(page.PanLogin);
        foreach (UIElement part in new[] { page.PanTypeOne, page.PanType, loginHost }) {
            page.PanInput.Children.Remove(part);
            holder.Children.Add(part);
        }
        page.PanInput.Children.Add(holder);
        var panel = new ClassicAccountPanel(page);
        // Tabs in the top row where the original login tabs were; the account itself centred in the space below.
        Grid.SetColumnSpan(panel._tabs, 5);
        page.PanInput.Children.Add(panel._tabs);
        Grid.SetRow(panel, 1);
        Grid.SetColumnSpan(panel, 5);
        page.PanInput.Children.Add(panel);
    }

    internal void Refresh()
    {
        if (ModMain.FrmLaunchLeft is null) return;
        AccountIdentity identity;
        try { identity = ClassicAccountOps.ReadIdentity(_source); }
        catch (Exception error) { Logger.Warn(error, "读取当前账号失败"); return; }
        AccountMethod method = ClassicAccountOps.CurrentMethod(_source);
        SyncTabs(method);

        if (!ReferenceEquals(_avatar.Source, identity.Avatar)) _avatar.Source = identity.Avatar;
        _placeholder.Visibility = identity.Avatar is null ? Visibility.Visible : Visibility.Collapsed;
        double? progress = method == AccountMethod.Microsoft ? ClassicAccountOps.MicrosoftLoginProgress() : null;
        _progress.Text = progress is { } value ? $"正在登录 Microsoft 账号… {value:P0}" : "";
        _progress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;

        // Signed out: one clear next step where the original page had its login form.
        (string? label, Action? action) = identity.SignedIn ? (null, null) : method switch {
            AccountMethod.Microsoft => ("登录正版账号", () => ClassicAccountOps.AddMicrosoft(_source, Refresh)),
            AccountMethod.Offline => ("添加离线账号", (Action)(() => ClassicAccountMenu.AddOffline(_source, Refresh))),
            _ => ("选择外置登录角色", (Action)(() => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.External)))
        };
        _primaryAction = action;
        _primary.Visibility = label is null || progress is not null ? Visibility.Collapsed : Visibility.Visible;
        if (label is not null && _primary.Text != label) _primary.Text = label;
        _edit.Visibility = ClassicAccountOps.EditMenu(_source) is null ? Visibility.Collapsed : Visibility.Visible;

        if (_shownKey == identity.Key) return;
        _shownKey = identity.Key;
        _name.Text = identity.Name;
        _method.Text = identity.Method;
        AutomationProperties.SetName(_head, "管理账号：" + identity.Name);
    }

    private void SyncTabs(AccountMethod method)
    {
        _syncingTabs = true;
        try {
            MyRadioButton current = method switch { AccountMethod.Microsoft => _tabMicrosoft, AccountMethod.Offline => _tabOffline, _ => _tabExternal };
            if (!current.Checked) current.Checked = true;
        }
        finally { _syncingTabs = false; }
    }

    private MyRadioButton Tab(string text, string logo, double scale, AccountMethod method)
    {
        var tab = new MyRadioButton { Text = text, Logo = logo, LogoScale = scale, ColorType = MyRadioButton.ColorState.Highlight, Margin = new Thickness(4, 0, 4, 0) };
        tab.Check += (_, user) => {
            if (_syncingTabs || !user) return;
            if (method != AccountMethod.External) ClassicAccountOps.UseMethod(_source, method);
            else ClassicAccountMenu.UseExternal(_source, Refresh);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Refresh));
        };
        return tab;
    }

    private static MyIconButton IconButton(string logo, string tip, double scale, Action click)
    {
        var button = new MyIconButton { Logo = logo, LogoScale = scale, Height = 24, Width = 24, Margin = new Thickness(0, 0, 9, 0), ToolTip = tip };
        ToolTipService.SetInitialShowDelay(button, 50);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private void OpenPage()
    {
        ClassicAccountsPage.Section section = ClassicAccountOps.CurrentMethod(_source) switch {
            AccountMethod.Microsoft => ClassicAccountsPage.Section.Microsoft,
            AccountMethod.Offline => ClassicAccountsPage.Section.Offline,
            _ => ClassicAccountsPage.Section.External
        };
        ClassicAccountsPage.Open(ModMain.FrmMain, section);
    }
}

/// <summary>The classic 切换账号 menu: the saved accounts of the method in use, adding one, and the account page.</summary>
internal static class ClassicAccountMenu
{
    private const string CheckIcon = "M5,12 L10,17 L19,7 L17.5,5.5 L10,14 L6.5,10.5 Z";
    private const string PlusIcon = "M11,4 H13 V11 H20 V13 H13 V20 H11 V13 H4 V11 H11 Z";

    internal static ContextMenu Build(PageLaunchLeft source, Action refresh)
    {
        var menu = new ContextMenu();
        AccountIdentity identity = ClassicAccountOps.ReadIdentity(source);
        switch (ClassicAccountOps.CurrentMethod(source)) {
            case AccountMethod.Microsoft:
                foreach (string name in ClassicAccountOps.SavedMicrosoftAccounts()) {
                    bool current = identity.SignedIn && string.Equals(identity.RawName, name, StringComparison.OrdinalIgnoreCase);
                    menu.Items.Add(Item(name, current ? CheckIcon : null, current ? null : () => ClassicAccountOps.UseMicrosoft(source, name, refresh)));
                }
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                menu.Items.Add(Item("添加正版账号", PlusIcon, () => ClassicAccountOps.AddMicrosoft(source, refresh)));
                menu.Items.Add(Item("管理正版账号…", null, () => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.Microsoft)));
                break;
            case AccountMethod.Offline:
                foreach (string name in ClassicAccountOps.OfflinePlayers()) {
                    bool current = string.Equals(identity.RawName, name, StringComparison.OrdinalIgnoreCase);
                    menu.Items.Add(Item(name, current ? CheckIcon : null, current ? null : () => { ClassicAccountOps.UseOffline(source, name); refresh(); }));
                }
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                menu.Items.Add(Item("添加离线账号…", PlusIcon, () => AddOffline(source, refresh)));
                menu.Items.Add(Item("管理离线账号…", null, () => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.Offline)));
                break;
            default:
                foreach (SkinSite site in GlassSkinSites.Load())
                    foreach (SkinSiteCharacter character in GlassSkinSites.Characters(site)) {
                        bool current = identity.Site is { } active && GlassSkinSites.SameCharacter(active, character);
                        string label = character.Profile.Name + (site.Name.Length > 0 ? " · " + site.Name : "");
                        menu.Items.Add(Item(label, current ? CheckIcon : null, current ? null : () => _ = UseCharacter(source, character, refresh)));
                    }
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                menu.Items.Add(Item("管理外置登录…", null, () => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.External)));
                break;
        }
        return menu;
    }

    internal static void IsOpenAt(this ContextMenu menu, UIElement anchor) => ClassicAccountOps.ShowMenu(menu, anchor);

    /// <summary>
    /// The 皮肤与披风 menu: the skin library and capes, then whatever the account's own skin menu still offers
    /// (refresh, the CDKEY page, …). Those entries invoke the original menu items, so their handlers run unchanged.
    /// </summary>
    internal static ContextMenu BuildSkinMenu(PageLaunchLeft source)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("皮肤库…", ClassicAccountPanel.WardrobeLogo, () => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.Skins)));
        menu.Items.Add(Item("披风…", "M6,3 H18 L20,21 L12,18 L4,21 Z", () => ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.Capes)));
        if (ClassicAccountOps.SkinMenu(source) is not { } original) return menu;
        var entries = original.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible && item.Header is string).ToList();
        if (entries.Count > 0) menu.Items.Add(new Separator());
        foreach (MenuItem entry in entries)
        {
            MenuItem target = entry;
            menu.Items.Add(Item((string)entry.Header, entry.Icon as string, () => target.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, target))));
        }
        return menu;
    }

    /// <summary>Asks for an offline name with the original input dialog, then uses it.</summary>
    internal static void AddOffline(PageLaunchLeft source, Action refresh)
    {
        string? name = ModMain.MyMsgBoxInput("添加离线账号", "输入游戏用户名。建议只使用英文、数字和下划线，最长 16 个字符。", "", HintText: "游戏用户名");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (ClassicAccountOps.OfflineNameError(name) is { } error) { ModMain.Hint(error, ModMain.HintType.Red); return; }
        if (ClassicAccountOps.OfflineNameWarning(name) is { } warning) ModMain.Hint(warning, ModMain.HintType.Red);
        ClassicAccountOps.UseOffline(source, name);
        refresh();
    }

    /// <summary>The 外置 tab: back to the character last used when there is one, otherwise the account page.</summary>
    internal static void UseExternal(PageLaunchLeft source, Action refresh)
    {
        if (GlassSkinSites.Current(GlassSkinSites.Load()) is { } last) _ = UseCharacter(source, last, refresh);
        else ClassicAccountsPage.Open(ModMain.FrmMain, ClassicAccountsPage.Section.External);
    }

    private static async Task UseCharacter(PageLaunchLeft source, SkinSiteCharacter character, Action refresh)
    {
        await ClassicAccountOps.UseCharacterAsync(source, character);
        refresh();
    }

    private static MyMenuItem Item(string header, string? icon, Action? click)
    {
        var item = new MyMenuItem { Header = header, Icon = icon, IsEnabled = true };
        if (click is null) item.IsHitTestVisible = icon is null;
        else item.Click += (_, _) => click();
        return item;
    }
}
