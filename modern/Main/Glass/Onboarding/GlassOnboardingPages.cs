// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Kit = PCL.OnboardingKit;
using Path = System.Windows.Shapes.Path;

namespace PCL;

// The guide's pages on the held startup splash: the offer, then step 0 (introduction), 1 (sign in), 2 (install).
internal sealed partial class GlassOnboardingFlow
{
    private static readonly string[] Stages = { "认识", "登录", "安装", "熟悉界面" };
    private static readonly string[] TourStages = { "认识", "界面导览" };
    private CancellationTokenSource? _work;
    private IOnboardingInstall? _install;
    private GlassPageResources? _resources;
    private Grid? _pageRoot;

    private const string MicrosoftGlyph = "M3,3 H11 V11 H3 Z M13,3 H21 V11 H13 Z M3,13 H11 V21 H3 Z M13,13 H21 V21 H13 Z";
    private const string OfflineGlyph = "M12,4 A4,4 0 1 1 11.99,4 M4.5,21 C4.5,16.5 8,14.5 12,14.5 C16,14.5 19.5,16.5 19.5,21";
    private const string ExternalGlyph = "M12,3 A9,9 0 1 1 11.99,3 M3,12 H21 M12,3 C8,7.5 8,16.5 12,21 M12,3 C16,7.5 16,16.5 12,21";
    private const string SearchGlyph = "M9.5,15 A5.5,5.5 0 1 1 9.5,4 A5.5,5.5 0 0 1 9.5,15 M13.5,13.5 L19,19";

    private void CancelWork()
    {
        _work?.Cancel();
        _work = null;
    }

    private CancellationToken NewWork()
    {
        CancelWork();
        _work = new CancellationTokenSource();
        return _work.Token;
    }

    // Each page gets its own root carrying the shared presentation styles, made before its content.
    private Grid NewPageRoot()
    {
        var root = new Grid { MaxWidth = 720, Margin = new Thickness(44, 26, 44, 26), VerticalAlignment = VerticalAlignment.Center };
        root.Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        var resources = _resources = new GlassPageResources(root, _view);
        // The palette follows the workbench's own text colour, which the root can only find once it is in the window.
        root.Loaded += (_, _) => resources.ApplyPalette();
        return root;
    }

    private void ShowStep(OnboardingStep step, int direction)
    {
        CancelWork();
        _pageRoot = NewPageRoot();
        FrameworkElement page = step switch {
            OnboardingStep.Introduction => IntroductionPage(),
            OnboardingStep.SignIn => SignInPage(),
            OnboardingStep.Install => InstallPage(),
            _ => OfferPage()
        };
        _view.ShowSplashPage(page, direction);
    }

    private void Go(OnboardingStep step, int direction)
    {
        Save(step);
        if (step >= OnboardingStep.Tour) { LeaveSetupPages(); return; }
        ShowStep(step, direction);
    }

    // ---------- The offer ----------

    private FrameworkElement OfferPage()
    {
        var logo = new Image { Width = 76, Height = 76, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 20) };
        try { logo.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { logo.Visibility = Visibility.Collapsed; }
        var points = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 0, -5, 0) };
        points.Children.Add(Tile("M8,5 L19,12 L8,19 Z", "认识启动器", "它能帮你做什么"));
        points.Children.Add(Tile(OfflineGlyph, "登录账号", "正版、离线或外置"));
        points.Children.Add(Tile("M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "装好游戏", "版本、模组加载器或整合包"));
        points.Children.Add(Tile("M4,6 H20 M4,12 H20 M4,18 H14", "熟悉界面", "一页页带你看过去"));
        return Frame(-1, "欢迎来到新界面", "第一次来到 PCL-Blending 的工作台？跟着引导花一两分钟，把一切准备好。", points,
            new[] { Kit.Button("跳过", Kit.Kind.Quiet, Decline) },
            new[] { Kit.Button("开始引导", Kit.Kind.Primary, () => Go(OnboardingStep.Introduction, +1)) }, logo);
    }

    // ---------- Step 0: the introduction ----------

    private FrameworkElement IntroductionPage()
    {
        var cards = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 0) };
        cards.Children.Add(Feature("M8,5 L19,12 L8,19 Z", "一键启动", "管理多个实例，选好就能开玩，启动前会自动检查并补全依赖。"));
        cards.Children.Add(Feature("M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "资源中心", "游戏版本、模组、整合包、资源包和光影，在一处搜索与安装。"));
        cards.Children.Add(Feature("M7,12 A3,3 0 1 1 7,12.01 M17,7 A3,3 0 1 1 17,7.01 M17,17 A3,3 0 1 1 17,17.01 M9.6,10.6 L14.4,8.4 M9.6,13.4 L14.4,15.6", "联机与个性化", "陶瓦联机和朋友同玩；壁纸、配色和主页都能按你的喜好来。"));
        bool tourOnly = _progress.InterfaceTourOnly;
        var next = Kit.Button(tourOnly ? "开始界面导览" : "下一步", Kit.Kind.Primary, () => Go(_progress.StepAfterIntroduction, +1));
        var actions = tourOnly ? new[] { next } :
            new[] { Kit.Button("上一步", Kit.Kind.Secondary, () => Go(OnboardingStep.NotOffered, -1)), next };
        return Frame(0, "你好，我是 PCL-Blending",
            tourOnly ? "一个为 Minecraft Java 版打造的启动器。接下来看看新版界面的常用操作。"
                : "一个为 Minecraft Java 版打造的启动器。接下来几步，带你把它用起来。", cards,
            new[] { Kit.Button("跳过引导", Kit.Kind.Quiet, Decline) },
            actions);
    }

    // ---------- Step 1: signing in ----------

    private FrameworkElement SignInPage()
    {
        OnboardingAccount account = SafeAccount();
        var body = new StackPanel();
        var notice = new Kit.Notice { Margin = new Thickness(0, 14, 0, 0) };
        Button next = Kit.Button(account.SignedIn ? "下一步" : "跳过登录", Kit.Kind.Primary, () => Go(OnboardingStep.Install, +1));

        // The account in use, swapped with a small rise when it changes.
        var current = new Kit.SwapHost { Margin = new Thickness(0, 0, 0, 18) };
        void ShowAccount(OnboardingAccount who)
        {
            current.Show(who.SignedIn ? Identity(who) : null, 1);
            Kit.Relabel(next, who.SignedIn ? "下一步" : "跳过登录");
        }
        current.Show(account.SignedIn ? Identity(account) : null);
        body.Children.Add(current);

        var form = new Kit.SwapHost { Margin = new Thickness(0, 14, 0, 0) };
        async Task Run(Button action, string busy, Func<CancellationToken, Task<OnboardingResult>> signIn)
        {
            CancellationToken token = NewWork();
            action.IsEnabled = false;
            notice.Set(Kit.Tone.Busy, busy);
            OnboardingResult result;
            try { result = await signIn(token); }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { Logger.Warn(error, "新手引导登录失败"); result = new OnboardingResult(false, "登录没有完成，请稍后再试。"); }
            if (token.IsCancellationRequested) return;
            action.IsEnabled = true;
            notice.Set(result.Success ? Kit.Tone.Success : Kit.Tone.Error, result.Message);
            if (result.Success) ShowAccount(SafeAccount());
        }

        FrameworkElement Microsoft()
        {
            var code = new Kit.SwapHost();
            Button login = Kit.Button("登录 Microsoft 账号", Kit.Kind.Primary);
            login.HorizontalAlignment = HorizontalAlignment.Left;
            login.Margin = new Thickness(0, 16, 0, 0);
            login.Click += async (_, _) => await Run(login, "正在向 Microsoft 请求登录代码…", token => _backend.SignInMicrosoftAsync(device => _owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                code.Show(DeviceCode(device), 1);
                notice.Set(Kit.Tone.Busy, "等你在网页上完成登录，完成后这里会自动继续…");
            })), token));
            var intro = new StackPanel { Children = {
                Heading("Microsoft 账号"),
                Point("需要购买了 Minecraft Java 版的账号"),
                Point("登录在浏览器里完成，启动器不会接触你的密码"),
                login } };
            return FormCard(new StackPanel { Children = { intro, code } });
        }
        FrameworkElement Offline()
        {
            var name = GlassDialogControls.TextBox();
            name.MaxLength = 16;
            AutomationProperties.SetName(name, "玩家名");
            Button use = Kit.Button("使用这个名字", Kit.Kind.Primary);
            use.IsEnabled = false;
            use.Margin = new Thickness(10, 0, 0, 0);
            var hint = Note("3 到 16 个字符，建议只用英文字母、数字和下划线。");
            hint.Margin = new Thickness(2, 8, 0, 0);
            name.TextChanged += (_, _) =>
            {
                string value = name.Text.Trim();
                bool ascii = value.All(ch => ch < 128 && (char.IsLetterOrDigit(ch) || ch == '_'));
                use.IsEnabled = value.Length >= 3;
                hint.Text = value.Length is > 0 and < 3 ? "名字至少要 3 个字符。"
                    : value.Length > 0 && !ascii ? "含有中文或特殊字符的名字，在部分服务器上可能无法使用。"
                    : "3 到 16 个字符，建议只用英文字母、数字和下划线。";
                hint.SetResourceReference(TextBlock.ForegroundProperty, value.Length is > 0 and < 3 || value.Length > 0 && !ascii ? "GlassPresentationDanger" : "GlassPresentationSecondary");
            };
            use.Click += async (_, _) => await Run(use, "正在设置离线账号…", token => _backend.SignInOfflineAsync(name.Text.Trim(), token));
            name.KeyDown += async (_, e) => { if (e.Key == Key.Enter && use.IsEnabled) await Run(use, "正在设置离线账号…", token => _backend.SignInOfflineAsync(name.Text.Trim(), token)); };
            var row = new DockPanel { Children = { use, GlassDialogControls.WithPlaceholder(name, "玩家名") } };
            DockPanel.SetDock(use, Dock.Right);
            return FormCard(new StackPanel { Children = { Heading("离线账号"), Note("不需要联网和正版，只能进入单人游戏和离线服务器。"), Spaced(row, 14), hint } });
        }
        FrameworkElement External()
        {
            var server = GlassDialogControls.TextBox();
            var user = GlassDialogControls.TextBox();
            var password = new PasswordBox { Height = 36 };
            if (GlassDialogControls.Style("GlassPresentationPasswordBox") is { } passwordStyle) password.Style = passwordStyle;
            AutomationProperties.SetName(server, "验证服务器地址");
            AutomationProperties.SetName(user, "账号");
            AutomationProperties.SetName(password, "密码");
            Button login = Kit.Button("登录", Kit.Kind.Primary);
            login.HorizontalAlignment = HorizontalAlignment.Left;
            login.Margin = new Thickness(0, 14, 0, 0);
            login.Click += async (_, _) => await Run(login, "正在连接验证服务器…", token => _backend.SignInExternalAsync(server.Text.Trim(), user.Text.Trim(), password.Password, token));
            var pair = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            var userBox = GlassDialogControls.WithPlaceholder(user, "账号或邮箱");
            userBox.Margin = new Thickness(0, 0, 5, 0);
            password.Margin = new Thickness(5, 0, 0, 0);
            pair.Children.Add(userBox);
            pair.Children.Add(password);
            return FormCard(new StackPanel { Children = {
                Heading("外置登录"),
                Note("使用皮肤站等 Yggdrasil 验证服务器上的账号。"),
                Spaced(GlassDialogControls.WithPlaceholder(server, "验证服务器地址，例如 https://littleskin.cn/api/yggdrasil"), 14),
                pair, login } });
        }

        var methods = new UniformGrid { Columns = 3, Margin = new Thickness(-5, 0, -5, 0) };
        var cards = new List<(Border Card, Border Badge, Path Icon)>();
        Func<FrameworkElement>[] forms = { Microsoft, Offline, External };
        int chosen = -1;
        void Choose(int index)
        {
            if (index == chosen) return;
            int direction = index > chosen ? 1 : -1;
            chosen = index;
            CancelWork();
            notice.Hide();
            for (int at = 0; at < cards.Count; at++) PaintMethod(cards[at], at == index);
            form.Show(forms[index](), chosen < 0 ? 0 : direction);
        }
        foreach (var (glyph, title, caption, filled) in new[] {
            (MicrosoftGlyph, "正版", "Microsoft 账号", true), (OfflineGlyph, "离线", "无需联网", false), (ExternalGlyph, "外置", "皮肤站账号", false) })
        {
            int at = cards.Count;
            var (button, card, badge, icon) = MethodCard(glyph, title, caption, filled);
            button.Click += (_, _) => Choose(at);
            cards.Add((card, badge, icon));
            methods.Children.Add(button);
        }
        body.Children.Add(Label(account.SignedIn ? "换个账号" : "选择登录方式"));
        body.Children.Add(methods);
        body.Children.Add(form);
        body.Children.Add(notice);
        if (!account.SignedIn) Choose(0);
        return Frame(1, account.SignedIn ? "你已经登录了" : "先登录你的账号", account.SignedIn
                ? "可以直接继续，也可以在下面换一个账号。" : "正版、离线或外置登录都可以，之后随时能在左下角的头像里管理账号。", body,
            new[] { Kit.Button("跳过引导", Kit.Kind.Quiet, Decline) },
            new[] { Kit.Button("上一步", Kit.Kind.Secondary, () => Go(OnboardingStep.Introduction, -1)), next });
    }

    // The device code, one box per character, with copy and open actions.
    private FrameworkElement DeviceCode(OnboardingDeviceCode device)
    {
        var boxes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (char ch in device.UserCode)
        {
            if (ch == '-') { boxes.Children.Add(new Border { Width = 10 }); continue; }
            var letter = Text(ch.ToString(), 22, FontWeights.Bold);
            letter.FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI");
            letter.HorizontalAlignment = HorizontalAlignment.Center;
            letter.VerticalAlignment = VerticalAlignment.Center;
            var box = new Border { Width = 34, Height = 44, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1), Child = letter };
            box.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
            box.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
            boxes.Children.Add(box);
        }
        Kit.Stagger(boxes.Children.OfType<FrameworkElement>(), 0, 35);
        Button copy = Kit.Button("复制代码", Kit.Kind.Secondary, () => { try { Clipboard.SetText(device.UserCode); } catch (Exception) { } });
        Button open = Kit.Button("打开登录网页", Kit.Kind.Primary, () => ModBase.OpenWebsite(device.VerificationUri));
        open.Margin = new Thickness(8, 0, 0, 0);
        var where = Note($"在浏览器打开 {device.VerificationUri}，输入下面的代码：");
        return new StackPanel { Margin = new Thickness(0, 16, 0, 0), Children = {
            where, boxes, new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), Children = { copy, open } } } };
    }

    private (Button Button, Border Card, Border Badge, Path Icon) MethodCard(string glyph, string title, string caption, bool filled)
    {
        var icon = new Path { Data = Geometry.Parse(glyph), Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = filled ? 0 : 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        var badge = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        var name = Text(title, 15, FontWeights.SemiBold);
        name.Margin = new Thickness(0, 12, 0, 0);
        var card = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 14, 14, 14), BorderThickness = new Thickness(1.5),
            Child = new StackPanel { Children = { badge, name, Note(caption) } } };
        var lift = new TranslateTransform();
        var button = new Button { Content = card, Template = Kit.PlainTemplate, Background = Brushes.Transparent, Margin = new Thickness(5, 0, 5, 0), Cursor = Cursors.Hand, RenderTransform = lift };
        button.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "GlassPresentationFocus");
        AutomationProperties.SetName(button, title + "登录");
        button.Tag = false;
        void Hover(bool over)
        {
            bool selected = button.Tag is true;
            if (!selected) card.SetResourceReference(Border.BackgroundProperty, over ? "GlassPresentationHover" : "GlassPresentationField");
            if (MotionPreferences.AllowsAnimation) lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(over ? -2 : 0, TimeSpan.FromMilliseconds(160)));
        }
        button.MouseEnter += (_, _) => Hover(true);
        button.MouseLeave += (_, _) => Hover(false);
        PaintMethod((card, badge, icon), false);
        return (button, card, badge, icon);
    }

    // A chosen method card: accent outline, the icon on an accent tile; otherwise quiet.
    private static void PaintMethod((Border Card, Border Badge, Path Icon) method, bool selected)
    {
        method.Card.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationSelected" : "GlassPresentationField");
        method.Card.SetResourceReference(Border.BorderBrushProperty, selected ? "GlassPresentationAccent" : "GlassPresentationControlStroke");
        method.Badge.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationAccent" : "GlassPresentationSelected");
        string ink = selected ? "GlassPresentationOnAccent" : "GlassPresentationText";
        method.Icon.SetResourceReference(Shape.FillProperty, method.Icon.StrokeThickness == 0 ? ink : "Transparent");
        if (method.Icon.StrokeThickness == 0) method.Icon.ClearValue(Shape.StrokeProperty);
        else { method.Icon.Fill = null; method.Icon.SetResourceReference(Shape.StrokeProperty, ink); }
        if (method.Card.Parent is Button button) button.Tag = selected;
        if (selected && MotionPreferences.AllowsAnimation && method.Card.Parent is Button host)
        {
            var scale = new ScaleTransform(1, 1);
            method.Card.RenderTransformOrigin = new Point(.5, .5);
            method.Card.RenderTransform = scale;
            var pop = new DoubleAnimation(.97, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = .5, EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
    }

    // ---------- Step 2: installing ----------

    private static readonly (OnboardingLoader Loader, string Name, string Tag, string Text, string Fits)[] Loaders = {
        (OnboardingLoader.None, "原版", "V", "官方原汁原味的游戏，不能安装模组。", "先体验游戏，或者去玩不需要模组的服务器。"),
        (OnboardingLoader.Fabric, "Fabric", "F", "轻量、更新快，新版本上的模组最多。", "性能优化（如钠、Iris 光影）和各种小而美的模组。"),
        (OnboardingLoader.Forge, "Forge", "Fo", "历史最久的加载器，许多老牌大型模组只支持它。", "1.12.2、1.16.5、1.20.1 等经典版本的大型模组。"),
        (OnboardingLoader.NeoForge, "NeoForge", "N", "Forge 的继任者，社区主力已经迁移到这里。", "1.20.2 之后的新版本大型模组和整合包。")
        // Quilt is left out: the launcher's download page cannot install it.
    };

    private FrameworkElement InstallPage()
    {
        var body = new StackPanel();
        var tabs = new Kit.Segmented("游戏版本", "整合包");
        var content = new Kit.SwapHost { Margin = new Thickness(0, 16, 0, 0) };
        var notice = new Kit.Notice { Margin = new Thickness(0, 12, 0, 0) };
        Button next = Kit.Button("跳过这一步", Kit.Kind.Primary, () => Go(OnboardingStep.Tour, +1));
        Button install = Kit.Button("安装", Kit.Kind.Primary);
        install.IsEnabled = false;
        install.HorizontalAlignment = HorizontalAlignment.Left;
        var progress = new Kit.SwapHost { Margin = new Thickness(0, 14, 0, 0) };
        Func<IOnboardingInstall?>? startInstall = null;
        string installing = "";

        // ---- The installation in progress ----
        void Track(IOnboardingInstall job)
        {
            var fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            fill.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
            var bar = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 10, 0, 8), Child = fill };
            bar.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
            var title = Text("正在安装 " + installing, 14, FontWeights.SemiBold);
            var percent = Note("");
            var status = Note("");
            Button cancel = Kit.Button("取消安装", Kit.Kind.Quiet, () => job.Cancel());
            cancel.Height = 32;
            var head = new DockPanel { Children = { percent, title } };
            DockPanel.SetDock(percent, Dock.Right);
            var card = FormCard(new StackPanel { Children = { head, bar, new DockPanel { Children = { cancel, status } } } });
            DockPanel.SetDock(cancel, Dock.Right);
            void Update()
            {
                double value = job.Progress;
                double width = bar.ActualWidth * (double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0);
                if (MotionPreferences.AllowsAnimation && bar.ActualWidth > 0) fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                else fill.Width = width;
                percent.Text = double.IsFinite(value) ? $"{value:P0}" : "";
                status.Text = job.Status;
                if (!job.IsFinished) return;
                cancel.Visibility = Visibility.Collapsed;
                title.Text = (job.Succeeded ? "已安装 " : "没有装好 ") + installing;
                notice.Set(job.Succeeded ? Kit.Tone.Success : Kit.Tone.Error, job.Succeeded ? "装好了，进入主界面后就能启动。" : job.Error ?? "安装没有完成，可以稍后在「下载」页重试。");
                install.IsEnabled = startInstall is not null;
                Kit.Relabel(next, "下一步");
            }
            bar.SizeChanged += (_, _) => Update();
            job.Changed += () => _owner.Dispatcher.BeginInvoke(new Action(Update));
            progress.Show(card);
            Update();
            Kit.Relabel(next, "让它在后台装，下一步");
        }
        install.Click += (_, _) =>
        {
            if (startInstall is null || _install is { IsFinished: false }) return;
            try { _install = startInstall(); }
            catch (Exception error) { Logger.Warn(error, "新手引导安装失败"); notice.Set(Kit.Tone.Error, "没能开始安装，请稍后再试。"); return; }
            if (_install is not { } job) return;
            install.IsEnabled = false;
            notice.Hide();
            Track(job);
        };
        void Offer(string label, Func<IOnboardingInstall?>? start)
        {
            startInstall = start;
            Kit.Relabel(install, label);
            install.IsEnabled = start is not null && _install is not { IsFinished: false };
        }

        // ---- Game versions with a loader ----
        FrameworkElement Versions()
        {
            var (searchBox, search) = SearchField("搜索版本号，例如 1.20.1");
            var snapshots = new CheckBox { Style = GlassDialogControls.Style("GlassPresentationSwitch"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            AutomationProperties.SetName(snapshots, "显示快照");
            var snapshotLabel = Note("快照");
            snapshotLabel.VerticalAlignment = VerticalAlignment.Center;
            snapshotLabel.Margin = new Thickness(6, 0, 0, 0);
            var searchRow = new DockPanel { Children = { snapshotLabel, snapshots, searchBox } };
            DockPanel.SetDock(snapshotLabel, Dock.Right);
            DockPanel.SetDock(snapshots, Dock.Right);
            var list = new StackPanel();
            var listNote = Note("");
            var scroll = Scroll(list, 252);

            OnboardingGameVersion? version = null;
            OnboardingLoader loader = OnboardingLoader.None;
            OnboardingLoaderVersion? loaderVersion = null;
            bool nameEdited = false;
            var name = GlassDialogControls.TextBox();
            AutomationProperties.SetName(name, "实例名称");
            name.TextChanged += (_, _) => { if (name.IsKeyboardFocusWithin) nameEdited = true; };
            var loaderVersions = new ComboBox { Height = 36, MaxDropDownHeight = 240 };
            if (GlassDialogControls.Style("GlassPresentationComboBox") is { } comboStyle) loaderVersions.Style = comboStyle;
            AutomationProperties.SetName(loaderVersions, "加载器版本");
            var loaderNote = Note("");
            var loaderRow = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Label("加载器版本"), loaderVersions, loaderNote } };
            var intro = new Kit.SwapHost();

            void Refresh()
            {
                if (version is null) { Offer("安装", null); return; }
                if (!nameEdited) { try { name.Text = _backend.SuggestInstanceName(version, loaderVersion); } catch (Exception) { name.Text = version.Id; } }
                bool ready = loader == OnboardingLoader.None || loaderVersion is not null;
                OnboardingGameVersion chosenVersion = version;
                OnboardingLoaderVersion? chosenLoader = loader == OnboardingLoader.None ? null : loaderVersion;
                installing = chosenVersion.Title + (chosenLoader is null ? "" : $" · {Loaders.First(item => item.Loader == loader).Name} {chosenLoader.Version}");
                Offer("安装 " + installing, ready ? () => _backend.InstallGame(chosenVersion, chosenLoader, string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim()) : null);
            }
            async Task LoadLoaderVersions()
            {
                loaderVersion = null;
                loaderVersions.Items.Clear();
                loaderRow.Visibility = loader == OnboardingLoader.None ? Visibility.Collapsed : Visibility.Visible;
                Refresh();
                if (loader == OnboardingLoader.None || version is null) return;
                OnboardingLoader wanted = loader;
                string game = version.Id;
                loaderNote.Text = "正在读取可用的版本…";
                loaderVersions.IsEnabled = false;
                IReadOnlyList<OnboardingLoaderVersion> found;
                try { found = await _backend.ListLoaderVersionsAsync(wanted, game, _work?.Token ?? CancellationToken.None); }
                catch (OperationCanceledException) { return; }
                catch (Exception error) { Logger.Warn(error, "新手引导读取加载器版本失败"); found = Array.Empty<OnboardingLoaderVersion>(); }
                if (wanted != loader || version?.Id != game) return;
                loaderVersions.IsEnabled = found.Count > 0;
                foreach (OnboardingLoaderVersion item in found)
                    loaderVersions.Items.Add(new ComboBoxItem { Content = item.Version + (string.IsNullOrEmpty(item.Detail) ? "" : " · " + item.Detail), Tag = item });
                loaderNote.Text = found.Count == 0 ? $"{Loaders.First(item => item.Loader == wanted).Name} 还不支持 {game}，换个版本或加载器试试。" : "";
                loaderNote.SetResourceReference(TextBlock.ForegroundProperty, found.Count == 0 ? "GlassPresentationDanger" : "GlassPresentationSecondary");
                if (found.Count > 0) loaderVersions.SelectedIndex = 0;
                else Refresh();
            }
            loaderVersions.SelectionChanged += (_, _) =>
            {
                loaderVersion = (loaderVersions.SelectedItem as ComboBoxItem)?.Tag as OnboardingLoaderVersion;
                Refresh();
            };

            // The loader chips and the description of the chosen one.
            var chips = new WrapPanel();
            var chipFaces = new List<Border>();
            void ChooseLoader(int index)
            {
                loader = Loaders[index].Loader;
                for (int at = 0; at < chipFaces.Count; at++)
                {
                    chipFaces[at].SetResourceReference(Border.BackgroundProperty, at == index ? "GlassPresentationAccent" : "GlassPresentationField");
                    chipFaces[at].SetResourceReference(Border.BorderBrushProperty, at == index ? "GlassPresentationAccent" : "GlassPresentationControlStroke");
                    if (chipFaces[at].Child is TextBlock label) label.SetResourceReference(TextBlock.ForegroundProperty, at == index ? "GlassPresentationOnAccent" : "GlassPresentationText");
                }
                var (_, title, _, text, fits) = Loaders[index];
                var card = new StackPanel { Children = { Text(title, 14, FontWeights.SemiBold), Spaced(Note(text), 4), Spaced(Note("适合：" + fits), 4) } };
                intro.Show(card, 1);
                _ = LoadLoaderVersions();
            }
            for (int index = 0; index < Loaders.Length; index++)
            {
                int at = index;
                var label = Text(Loaders[index].Name, 13, FontWeights.SemiBold);
                var face = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(13, 6, 13, 7), BorderThickness = new Thickness(1), Child = label };
                chipFaces.Add(face);
                var chip = new Button { Content = face, Template = Kit.PlainTemplate, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand };
                chip.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "GlassPresentationFocus");
                AutomationProperties.SetName(chip, Loaders[index].Name);
                chip.Click += (_, _) => ChooseLoader(at);
                chips.Children.Add(chip);
            }
            var introCard = FormCard(intro);
            introCard.Margin = new Thickness(0, 4, 0, 0);
            var side = new StackPanel { Children = { Label("模组加载器", top: 0), chips, introCard, loaderRow, Label("实例名称"), name } };

            // The version list, searched as you type.
            var rows = new List<(Border Surface, OnboardingGameVersion Item)>();
            async Task Load()
            {
                CancellationToken token = NewWork();
                listNote.Text = "正在读取游戏版本…";
                listNote.Visibility = Visibility.Visible;
                IReadOnlyList<OnboardingGameVersion> items;
                try { items = await _backend.SearchGameVersionsAsync(search.Text.Trim(), snapshots.IsChecked == true, token); }
                catch (OperationCanceledException) { return; }
                catch (Exception error) { Logger.Warn(error, "新手引导读取版本失败"); items = Array.Empty<OnboardingGameVersion>(); }
                if (token.IsCancellationRequested) return;
                list.Children.Clear();
                rows.Clear();
                listNote.Text = items.Count == 0 ? (search.Text.Trim().Length > 0 ? "没有找到这个版本。" : "版本列表没有读出来，检查网络后再试，或者先跳过。") : "";
                listNote.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                foreach (OnboardingGameVersion item in items)
                {
                    var (row, surface) = Choice(item.Title, item.Detail, null, item.IsRelease ? "M8,5 L19,12 L8,19 Z" : "M12,3 L14,9 L20,9 L15,13 L17,20 L12,16 L7,20 L9,13 L4,9 L10,9 Z");
                    rows.Add((surface, item));
                    row.Click += (_, _) => Select(item);
                    list.Children.Add(row);
                }
                Kit.Stagger(list.Children.OfType<FrameworkElement>().Take(8), 0, 30);
                Select(items.FirstOrDefault(item => item.Id == version?.Id) ?? items.FirstOrDefault());
            }
            void Select(OnboardingGameVersion? item)
            {
                bool changed = item?.Id != version?.Id;
                version = item;
                foreach (var (surface, candidate) in rows) Highlight(surface, candidate.Id == item?.Id);
                if (changed) { nameEdited = false; _ = LoadLoaderVersions(); }
                else Refresh();
            }
            Debounce(search, () => _ = Load());
            snapshots.Checked += (_, _) => _ = Load();
            snapshots.Unchecked += (_, _) => _ = Load();

            var left = new StackPanel { Children = { searchRow, Spaced(listNote, 10), Spaced(scroll, 10) } };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
            Grid.SetColumn(side, 2);
            grid.Children.Add(left);
            grid.Children.Add(side);
            ChooseLoader(0);
            _ = Load();
            return grid;
        }

        // ---- Modpacks ----
        FrameworkElement Modpacks()
        {
            var (searchBox, search) = SearchField("搜索整合包，例如 优化、科技、RLCraft");
            var list = new StackPanel();
            var listNote = Note("");
            var rows = new List<(Border Surface, OnboardingModpack Item)>();
            async Task Load()
            {
                CancellationToken token = NewWork();
                listNote.Text = search.Text.Trim().Length > 0 ? "正在搜索…" : "正在寻找热门整合包…";
                listNote.Visibility = Visibility.Visible;
                IReadOnlyList<OnboardingModpack> items;
                try { items = await _backend.SearchModpacksAsync(search.Text.Trim(), token); }
                catch (OperationCanceledException) { return; }
                catch (Exception error) { Logger.Warn(error, "新手引导搜索整合包失败"); items = Array.Empty<OnboardingModpack>(); }
                if (token.IsCancellationRequested) return;
                list.Children.Clear();
                rows.Clear();
                Offer("安装整合包", null);
                listNote.Text = items.Count == 0 ? (search.Text.Trim().Length > 0 ? "没有找到相关的整合包，换个关键词试试。" : "整合包列表没有读出来，检查网络后再试，或者先跳过。") : "";
                listNote.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                foreach (OnboardingModpack item in items)
                {
                    string detail = item.Detail + (string.IsNullOrWhiteSpace(item.Description) ? "" : "\n" + item.Description);
                    var (row, surface) = Choice(item.Title, detail, item.IconUrl, null);
                    rows.Add((surface, item));
                    row.Click += (_, _) =>
                    {
                        foreach (var (other, candidate) in rows) Highlight(other, ReferenceEquals(candidate, item));
                        installing = item.Title;
                        Offer("安装 " + item.Title, () => _backend.InstallModpack(item));
                    };
                    list.Children.Add(row);
                }
                Kit.Stagger(list.Children.OfType<FrameworkElement>().Take(8), 0, 30);
            }
            Debounce(search, () => _ = Load());
            _ = Load();
            return new StackPanel { Children = { searchBox, Spaced(listNote, 10), Spaced(Scroll(list, 300), 10) } };
        }

        tabs.Changed += index => content.Show(index == 0 ? Versions() : Modpacks(), index == 0 ? -1 : 1);
        body.Children.Add(tabs);
        body.Children.Add(content);
        body.Children.Add(Spaced(install, 16));
        body.Children.Add(progress);
        body.Children.Add(notice);
        tabs.Select(0, notify: false);
        content.Show(Versions());
        return Frame(2, "装一个游戏吧", "挑一个版本，需要模组就再选个加载器；也可以直接装整合包。安装在后台进行，也能先跳过。", body,
            new[] { Kit.Button("跳过引导", Kit.Kind.Quiet, Decline) },
            new[] { Kit.Button("上一步", Kit.Kind.Secondary, () => Go(OnboardingStep.SignIn, -1)), next });
    }

    // ---------- Building blocks ----------

    // The page frame: the step indicator, the title and its line, the body and the buttons; the parts arrive in turn.
    private FrameworkElement Frame(int stage, string title, string subtitle, UIElement body, IEnumerable<Button> left, IEnumerable<Button> right, UIElement? header = null)
    {
        Grid root = _pageRoot ?? NewPageRoot();
        var column = new StackPanel();
        if (stage >= 0) column.Children.Add(Steps(stage));
        if (header is not null) column.Children.Add(header);
        var heading = Text(title, 30, FontWeights.SemiBold);
        if (_view.TryFindResource("GlassDisplayFont") is FontFamily display) heading.FontFamily = display;
        heading.Margin = new Thickness(0, stage >= 0 ? 20 : 0, 0, 0);
        column.Children.Add(heading);
        var line = Note(subtitle);
        line.FontSize = 14;
        line.Margin = new Thickness(0, 6, 0, 24);
        column.Children.Add(line);
        if (body is FrameworkElement content) column.Children.Add(content);
        var footer = new DockPanel { Margin = new Thickness(0, 28, 0, 0), LastChildFill = false };
        foreach (Button button in left) { DockPanel.SetDock(button, Dock.Left); button.Margin = new Thickness(0, 0, 8, 0); footer.Children.Add(button); }
        foreach (Button button in right.Reverse()) { DockPanel.SetDock(button, Dock.Right); button.Margin = new Thickness(8, 0, 0, 0); footer.Children.Add(button); }
        column.Children.Add(footer);
        var scroll = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        if (GlassDialogControls.Style("GlassPresentationScrollViewer") is { } scrollStyle) scroll.Style = scrollStyle;
        root.Children.Add(scroll);
        Kit.Stagger(column.Children.OfType<FrameworkElement>(), 80, 60);
        return root;
    }

    // Four segments: done ones filled softly, the current one in the accent (it grows in), the rest as tracks.
    private FrameworkElement Steps(int stage)
    {
        string[] stages = _progress.InterfaceTourOnly ? TourStages : Stages;
        var row = new UniformGrid { Rows = 1 };
        for (int index = 0; index < stages.Length; index++)
        {
            var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 7) };
            track.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
            var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Opacity = index < stage ? .6 : 1 };
            fill.SetResourceReference(Border.BackgroundProperty, index == stage ? "GlassPresentationAccent" : "GlassPresentationText");
            track.Child = fill;
            if (index < stage) fill.Width = double.NaN;
            else if (index == stage)
            {
                fill.HorizontalAlignment = HorizontalAlignment.Stretch;
                var grow = new ScaleTransform(MotionPreferences.AllowsAnimation ? 0 : 1, 1);
                fill.RenderTransform = grow;
                if (MotionPreferences.AllowsAnimation) grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else fill.Visibility = Visibility.Collapsed;
            if (index < stage) fill.HorizontalAlignment = HorizontalAlignment.Stretch;
            var label = Note($"{index + 1}  {stages[index]}");
            label.FontSize = 11.5;
            if (index == stage) { label.FontWeight = FontWeights.SemiBold; label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText"); }
            row.Children.Add(new StackPanel { Children = { track, label } });
        }
        AutomationProperties.SetName(row, $"新手引导第 {stage + 1} 步，共 {stages.Length} 步：{stages[stage]}");
        return row;
    }

    private FrameworkElement Tile(string glyph, string title, string caption)
    {
        var icon = Glyph(glyph, 16);
        var badge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Child = icon, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(title, 14, FontWeights.SemiBold), Note(caption) } };
        var card = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 11, 12, 11), Margin = new Thickness(5), BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { badge, words } } };
        DockPanel.SetDock(badge, Dock.Left);
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        return card;
    }

    private FrameworkElement Feature(string glyph, string title, string text)
    {
        var icon = Glyph(glyph, 20);
        var badge = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(12), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        var heading = Text(title, 16, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 16, 0, 6);
        var card = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(18, 18, 18, 20), Margin = new Thickness(6, 0, 6, 0), BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { badge, heading, Note(text) } } };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        return card;
    }

    private static Path Glyph(string data, double size)
    {
        var icon = new Path { Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Shape.StrokeProperty, "GlassPresentationAccent");
        return icon;
    }

    private FrameworkElement Point(string text)
    {
        var dot = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        var label = Note(text);
        label.FontSize = 13;
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { dot, label } };
    }

    // The account in use: the head as is (square, pixel for pixel), the name, how it signs in, and a "当前" mark.
    private FrameworkElement Identity(OnboardingAccount account)
    {
        var head = new Image { Source = account.Avatar, Width = 48, Height = 48, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 14, 0) };
        RenderOptions.SetBitmapScalingMode(head, BitmapScalingMode.NearestNeighbor);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(account.Name, 18, FontWeights.SemiBold), Note(account.Method) } };
        var mark = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1), Child = Text("当前账号", 11.5, FontWeights.SemiBold) };
        mark.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationAccent");
        if (mark.Child is TextBlock markText) markText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationAccent");
        var row = new DockPanel { Children = { mark, head, words } };
        DockPanel.SetDock(mark, Dock.Right);
        DockPanel.SetDock(head, Dock.Left);
        var card = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 16, 12), BorderThickness = new Thickness(1), Child = row };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        return card;
    }

    private static Border FormCard(UIElement child)
    {
        var card = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 16, 18, 18), BorderThickness = new Thickness(1), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        return card;
    }

    // A selectable row of a list: an icon (an image URL or a glyph), a title and a detail line.
    private (Button Row, Border Surface) Choice(string title, string detail, string? image, string? glyph)
    {
        var content = new DockPanel();
        FrameworkElement icon;
        if (glyph is not null)
        {
            var badge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Child = Glyph(glyph, 14) };
            badge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
            icon = badge;
        }
        else
        {
            var picture = new Image { Width = 40, Height = 40, Stretch = Stretch.UniformToFill };
            if (!string.IsNullOrWhiteSpace(image)) { try { picture.Source = new BitmapImage(new Uri(image!)) { DecodePixelWidth = 80 }; } catch (Exception) { } }
            icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = picture,
                Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 10, 10) };
            ((Border)icon).SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        }
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, Dock.Left);
        content.Children.Add(icon);
        var line = Note(detail);
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        line.MaxHeight = 36;
        content.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(title, 14, FontWeights.SemiBold), line } });
        var surface = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 12, 8), Margin = new Thickness(0, 0, 0, 4), BorderThickness = new Thickness(1.5), Child = content };
        Highlight(surface, false);
        var row = new Button { Content = surface, Template = Kit.PlainTemplate, Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        row.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "GlassPresentationFocus");
        row.MouseEnter += (_, _) => { if (surface.Tag is not true) surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover"); };
        row.MouseLeave += (_, _) => { if (surface.Tag is not true) surface.Background = Brushes.Transparent; };
        AutomationProperties.SetName(row, title);
        return (row, surface);
    }

    private static void Highlight(Border surface, bool selected)
    {
        surface.Tag = selected;
        if (selected)
        {
            surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
            surface.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationAccent");
        }
        else
        {
            surface.Background = Brushes.Transparent;
            surface.BorderBrush = Brushes.Transparent;
        }
    }

    private (FrameworkElement Box, TextBox Input) SearchField(string placeholder)
    {
        var input = new TextBox { Height = 38 };
        if (GlassDialogControls.Style("GlassPresentationSearchBox") is { } searchStyle) input.Style = searchStyle;
        AutomationProperties.SetName(input, placeholder);
        var hint = Note(placeholder);
        hint.Margin = new Thickness(34, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        GlassPageResources.BindTextPlaceholder(input, hint);
        var icon = new Path { Data = Geometry.Parse(SearchGlyph), Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsHitTestVisible = false };
        icon.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        return (new Grid { Children = { input, hint, icon } }, input);
    }

    private static ScrollViewer Scroll(UIElement content, double height)
    {
        var scroll = new ScrollViewer { Content = content, MaxHeight = height, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (GlassDialogControls.Style("GlassPresentationScrollViewer") is { } scrollStyle) scroll.Style = scrollStyle;
        return scroll;
    }

    // Runs the action a moment after the last keystroke.
    private void Debounce(TextBox input, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        input.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { timer.Stop(); action(); } };
    }

    private TextBlock Heading(string text)
    {
        TextBlock heading = Text(text, 15, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 4);
        return heading;
    }

    private TextBlock Label(string text, double top = 16)
    {
        TextBlock label = Note(text);
        label.FontWeight = FontWeights.SemiBold;
        label.FontSize = 12.5;
        label.Margin = new Thickness(0, top, 0, 8);
        return label;
    }

    private TextBlock Text(string text, double size, FontWeight weight)
    {
        TextBlock block = _resources?.Text(text) ?? new TextBlock { Text = text };
        block.FontSize = size;
        block.FontWeight = weight;
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private TextBlock Note(string text)
    {
        TextBlock block = _resources?.Note(text, 12.5) ?? new TextBlock { Text = text };
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static T Spaced<T>(T element, double top) where T : FrameworkElement
    {
        element.Margin = new Thickness(element.Margin.Left, top, element.Margin.Right, element.Margin.Bottom);
        return element;
    }

    private OnboardingAccount SafeAccount()
    {
        try { return _backend.ReadAccount(); }
        catch (Exception error) { Logger.Warn(error, "新手引导读取账号失败"); return new OnboardingAccount(false, "", "", null); }
    }
}
