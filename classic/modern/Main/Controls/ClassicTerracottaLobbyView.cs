// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PCL;

/// <summary>
/// 陶瓦联机 drawn with the classic LF controls. It shows the same states and actions as the workbench lobby
/// (status, room code or join field, the host/join steps, members, the component page), but as classic cards,
/// buttons and hints. All state is read from <see cref="TerracottaLobbyController"/> and every action goes back
/// through it, so the two frontends cannot drift apart in behaviour.
/// </summary>
internal sealed class ClassicTerracottaLobbyView : IDisposable
{
    private readonly TerracottaLobbyController _page;
    private readonly DispatcherTimer _poll;
    private bool _refreshQueued, _disposed;
    internal MyScrollViewer Root { get; }
    private readonly StackPanel _lobby = new() { Margin = new Thickness(25, 10, 25, 25) };
    private readonly StackPanel _updates = new() { Margin = new Thickness(25, 10, 25, 25) };

    // ---- Status card ----
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = Secondary("", 12);
    private readonly TextBlock _headline = new() { FontSize = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _detail = Secondary("", 13);
    private readonly MyHint _error = new() { Theme = MyHint.Themes.Red, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly MyLoading _busy = Spinner();

    // ---- Room code to share, or the field to paste one ----
    private readonly Border _ticket = new() { BorderThickness = new Thickness(1), Padding = new Thickness(16, 10, 10, 10), Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _shareLabel = Secondary("", 12);
    private readonly TextBlock _shareText = new() { FontSize = 19, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI") };
    private readonly MyButton _copy;
    private DateTime _copiedAt = DateTime.MinValue;
    private readonly Grid _codeRow = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly MyTextBox _codeBox = new() { Height = 35, MaxLength = 512, HintText = "粘贴房主分享的 U/ 开头房间码", FontSize = 14 };
    private readonly MyButton _paste;

    // ---- Actions ----
    private readonly WrapPanel _actions = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly MyButton _enable, _create, _join, _back, _launchGuest, _cancel, _leave;

    // ---- Steps and members ----
    private readonly MyCard _hostGuide, _joinGuide, _membersCard;
    private readonly StepRow[] _hostSteps, _joinSteps;
    private readonly StackPanel _members = new();
    private string _membersSignature = "";

    // ---- Footer ----
    private readonly MyTextButton _uninstall;
    private readonly TextBlock _uninstallDot = Secondary(" · ", 12);

    // ---- Component page ----
    private readonly MyHint _updateError = new() { Theme = MyHint.Themes.Red, Margin = new Thickness(0, 15, 0, 0) };
    private readonly MyHint _updateNotice = new() { Theme = MyHint.Themes.Blue, Margin = new Thickness(0, 15, 0, 0) };
    private readonly TextBlock _version = new() { FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _origin = new() { FontSize = 12, Margin = new Thickness(12, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _healthDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _health = Secondary("", 13);
    private readonly MyLoading _work = Spinner();
    private readonly MyButton _verify, _repair, _bundled, _check, _install, _releasePage;
    private readonly MyLoading _checking = Spinner("正在查询 GitHub…");
    private readonly StackPanel _result = new() { Margin = new Thickness(0, 12, 0, 0) }, _newer = new();
    private readonly TextBlock _resultTitle = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _resultMeta = Secondary("", 12);
    private readonly TextBlock _notes = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20, MaxHeight = 200, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 10, 0, 0) };
    private readonly MyHint _unavailable = new() { Theme = MyHint.Themes.Red, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _checkedAt = Secondary("", 12);
    private TerracottaUpstream? _shownUpstream;

    internal ClassicTerracottaLobbyView(TerracottaLobbyController page)
    {
        _page = page;
        Root = new MyScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _lobby };

        // ---------- Status ----------
        _headline.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2");
        _detail.Margin = new Thickness(0, 4, 0, 0);
        var status = new StackPanel { Orientation = Orientation.Horizontal, Children = { _statusDot, _statusText } };
        _ticket.SetResourceReference(Border.BorderBrushProperty, "ColorBrush6");
        _ticket.SetResourceReference(Border.BackgroundProperty, "ColorBrush7");
        _ticket.CornerRadius = new CornerRadius(PCLLF.Presentation.Controls.ClassicTheme.ControlRadius);
        _copy = Button("复制", () => { if (_page.CopyShare()) { _copiedAt = DateTime.UtcNow; Refresh(); } });
        _copy.Width = 80; _copy.VerticalAlignment = VerticalAlignment.Center; _copy.Margin = new Thickness(12, 0, 0, 0);
        var ticket = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        ticket.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _shareLabel, _shareText } });
        Grid.SetColumn(_copy, 1); ticket.Children.Add(_copy);
        _ticket.Child = ticket;

        AutomationProperties.SetName(_codeBox, "房间码");
        _codeRow.ColumnDefinitions.Add(new ColumnDefinition());
        _codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _codeBox.TextChanged += (_, _) => { if (_page.Code == _codeBox.Text) return; _page.Code = _codeBox.Text; Refresh(); };
        _codeBox.KeyDown += (_, args) => {
            if (args.Key != Key.Enter || !_join!.IsEnabled) return;
            args.Handled = true;
            _ = _page.JoinAsync();
        };
        _paste = Button("粘贴", _page.PasteCode);
        _paste.Width = 80; _paste.Margin = new Thickness(10, 0, 0, 0);
        _codeRow.Children.Add(_codeBox);
        Grid.SetColumn(_paste, 1); _codeRow.Children.Add(_paste);

        _enable = Button("下载并启用", () => _ = _page.EnableAsync(), primary: true);
        _create = Button("创建房间", () => _ = _page.CreateAsync(), primary: true);
        _join = Button("加入房间", () => _ = _page.JoinAsync(), primary: true);
        _back = Button("返回大厅", () => _ = _page.LeaveAsync(), primary: true);
        _launchGuest = Button("启动游戏", _page.LaunchGame, primary: true);
        _cancel = Button("取消连接", () => _ = _page.LeaveAsync());
        _leave = Button("退出房间", () => _ = _page.LeaveAsync(), danger: true);
        foreach (MyButton action in new[] { _enable, _create, _join, _back, _launchGuest, _cancel, _leave }) _actions.Children.Add(action);

        var (statusCard, statusBody) = Card("陶瓦联机");
        foreach (UIElement part in new UIElement[] { status, _headline, _detail, _busy, _error, _ticket, _codeRow, _actions }) statusBody.Children.Add(part);
        _lobby.Children.Add(statusCard);

        // ---------- Steps ----------
        _hostSteps = [
            new StepRow(1, "选择游戏实例", Button("选择实例", _page.ChooseInstance)),
            new StepRow(2, "进入存档并对局域网开放", Button("启动游戏", _page.LaunchGame)),
            new StepRow(3, "创建房间并分享房间码", null)
        ];
        _hostGuide = GuideCard("开房准备", "按顺序完成，陶瓦会自动找到你对局域网开放的世界。", _hostSteps);
        _joinSteps = [
            new StepRow(1, "获取房间码", null),
            new StepRow(2, "粘贴并加入", null),
            new StepRow(3, "进入多人游戏", Button("启动游戏", _page.LaunchGame))
        ];
        _joinGuide = GuideCard("加入好友的房间", "支持独立陶瓦、HMCL 与 PCL CE 创建的标准 U/ 房间码。", _joinSteps);
        (_membersCard, StackPanel membersBody) = Card("房间成员");
        membersBody.Children.Add(_members);
        _lobby.Children.Add(_hostGuide); _lobby.Children.Add(_joinGuide); _lobby.Children.Add(_membersCard);

        // ---------- Footer ----------
        _uninstall = Link("卸载组件", () => _ = _page.RequestUninstallAsync());
        var attribution = Secondary(TerracottaLobbyController.Attribution, 12);
        attribution.HorizontalAlignment = HorizontalAlignment.Center;
        var links = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0),
            Children = { Link("联机帮助", TerracottaLobbyController.OpenHelp), Secondary(" · ", 12), Link("项目与许可", TerracottaLobbyController.OpenLicense), _uninstallDot, _uninstall } };
        _lobby.Children.Add(new StackPanel { Margin = new Thickness(0, 18, 0, 0), Children = { attribution, links } });

        // ---------- Component page ----------
        _verify = Button("校验文件", () => _ = _page.VerifyComponentAsync());
        _repair = Button("修复组件", () => _ = _page.RepairComponentAsync(), primary: true);
        _bundled = Button("", () => _ = _page.UseBundledAsync());
        _check = Button("检查更新", () => _ = _page.CheckUpdatesAsync(), primary: true);
        _install = Button("安装并使用", () => _ = _page.InstallUpstreamAsync(), primary: true);
        _releasePage = Button("查看发布页", () => { if (_page.Upstream is { } release) ModBase.OpenWebsite(release.Page); });
        _updates.Children.Add(_updateError); _updates.Children.Add(_updateNotice);

        var (componentCard, component) = Card("陶瓦联机组件");
        component.Children.Add(Secondary("联机由陶瓦联机组件完成；启动器默认使用经过适配验证的版本。", 13));
        _version.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2");
        component.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { _version, _origin } });
        component.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { _healthDot, _health } });
        component.Children.Add(_work);
        component.Children.Add(Row(_repair, _verify, _bundled, Button("返回联机大厅", () => _page.ShowSection(TerracottaLobbyController.LobbySection.Lobby))));
        _updates.Children.Add(componentCard);

        var (upstreamCard, upstream) = Card("上游更新");
        upstream.Children.Add(Secondary("查询陶瓦联机在 GitHub 上的最新发布。", 13));
        upstream.Children.Add(Row(_check));
        upstream.Children.Add(_checking);
        _result.Children.Add(_resultTitle); _result.Children.Add(_resultMeta);
        _newer.Children.Add(_notes);
        _newer.Children.Add(new MyHint { Theme = MyHint.Themes.Yellow, Margin = new Thickness(0, 12, 0, 0),
            Text = $"这个版本尚未由启动器适配。安装包会按上游提供的 SHA-256 校验；如果安装后无法正常启动，会自动改回 {TerracottaComponent.Version}。" });
        _newer.Children.Add(_unavailable);
        _newer.Children.Add(Row(_install, _releasePage));
        _result.Children.Add(_newer);
        upstream.Children.Add(_result);
        _checkedAt.Margin = new Thickness(0, 10, 0, 0);
        upstream.Children.Add(_checkedAt);
        _updates.Children.Add(upstreamCard);

        // Live launcher state (selected instance, a running game) changes without a controller event.
        _poll = new DispatcherTimer(DispatcherPriority.Background, Root.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _poll.Tick += (_, _) => Refresh();
        _page.Changed += QueueRefresh;
        Refresh();
    }

    internal void Start() { if (!_disposed) { _poll.Start(); Refresh(); } }
    internal void Stop() => _poll.Stop();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop();
        _page.Changed -= QueueRefresh;
    }

    private void QueueRefresh()
    {
        if (_disposed || _refreshQueued) return;
        _refreshQueued = true;
        Root.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { _refreshQueued = false; Refresh(); }));
    }

    // ---------- Reading the controller ----------

    private void Refresh()
    {
        if (_disposed) return;
        bool updates = _page.Section == TerracottaLobbyController.LobbySection.Updates;
        StackPanel content = updates ? _updates : _lobby;
        if (!ReferenceEquals(Root.Content, content)) { Root.Content = content; Root.ScrollToTop(); }
        if (updates) RefreshUpdates();
        else RefreshLobby();
    }

    private void RefreshLobby()
    {
        TerracottaLobbyController.LobbyStage stage = _page.Stage;
        TerracottaLobbyController.LobbyFlow flow = _page.Flow;
        bool lobby = stage == TerracottaLobbyController.LobbyStage.Lobby, room = stage == TerracottaLobbyController.LobbyStage.Room;
        bool connecting = stage == TerracottaLobbyController.LobbyStage.Connecting, failed = stage == TerracottaLobbyController.LobbyStage.Failed;
        bool joinFlow = lobby && flow == TerracottaLobbyController.LobbyFlow.Join, createFlow = lobby && flow == TerracottaLobbyController.LobbyFlow.Create;
        bool idle = _page.IsIdle, host = _page.IsHost;
        string? activity = _page.ActivityLabel, error = _page.ErrorText, share = _page.ShareValue;
        int players = _page.Players.Count;

        _headline.Text = activity is not null && stage == TerracottaLobbyController.LobbyStage.Setup ? "正在准备陶瓦联机" : stage switch {
            TerracottaLobbyController.LobbyStage.Setup => "和好友一起联机",
            TerracottaLobbyController.LobbyStage.Lobby => joinFlow ? "加入好友的世界" : "邀请好友来你的世界",
            TerracottaLobbyController.LobbyStage.Connecting => host ? "正在开设房间" : "正在连接房主",
            TerracottaLobbyController.LobbyStage.Room => host ? "房间已就绪" : "已加入房间",
            _ => "联机已中断"
        };
        _headline.SetResourceReference(TextBlock.ForegroundProperty, failed ? "ColorBrushDangerText" : "ColorBrush2");
        _detail.Text = activity ?? (lobby
            ? joinFlow ? "粘贴房主分享的房间码，即可加入对方的世界。" : "在游戏中对局域网开放存档后创建房间，再把房间码发给好友。"
            : _page.StatusText);
        _statusText.Text = stage switch {
            TerracottaLobbyController.LobbyStage.Setup => "未启用",
            TerracottaLobbyController.LobbyStage.Lobby => "陶瓦联机已就绪",
            TerracottaLobbyController.LobbyStage.Connecting => "连接中",
            TerracottaLobbyController.LobbyStage.Room => players > 0 ? $"在线 · {players} 人" : "在线",
            _ => "已中断"
        };
        _statusDot.SetResourceReference(Shape.FillProperty, failed ? "ColorBrushDangerText" :
            room ? "ColorBrushSuccessText" : lobby ? "ColorBrush3" : "ColorBrushGray4");
        SetHint(_error, error);
        Show(_busy, activity is not null || connecting);

        Show(_ticket, room && share is not null);
        _shareLabel.Text = host ? "房间码" : "直连地址";
        _shareText.Text = share ?? "";
        _copy.Text = DateTime.UtcNow - _copiedAt < TimeSpan.FromSeconds(1.6) ? "已复制" : "复制";
        _copy.IsEnabled = idle && share is not null;

        Show(_codeRow, joinFlow);
        if (_codeBox.Text != _page.Code) { _codeBox.Text = _page.Code; _codeBox.CaretIndex = _codeBox.Text.Length; }
        _codeBox.IsEnabled = _paste.IsEnabled = joinFlow && idle;

        Show(_enable, stage == TerracottaLobbyController.LobbyStage.Setup);
        _enable.Text = _page.ComponentCached ? "启用陶瓦联机" : "下载并启用";
        _enable.IsEnabled = idle;
        Show(_create, createFlow); _create.IsEnabled = idle;
        Show(_join, joinFlow); _join.IsEnabled = idle && !string.IsNullOrWhiteSpace(_page.Code);
        Show(_cancel, connecting); _cancel.IsEnabled = idle;
        Show(_back, failed); _back.IsEnabled = idle;
        Show(_launchGuest, room && !host && !_page.GameRunning); _launchGuest.IsEnabled = idle && _page.CanLaunch;
        Show(_leave, room); _leave.IsEnabled = idle;
        Show(_actions, _actions.Children.Cast<UIElement>().Any(action => action.Visibility == Visibility.Visible));

        bool hostGuide = createFlow || connecting && host, joinGuide = joinFlow || connecting && !host;
        Show(_hostGuide, hostGuide);
        if (hostGuide) UpdateHostSteps(idle, connecting);
        Show(_joinGuide, joinGuide);
        if (joinGuide) UpdateJoinSteps(idle, connecting);
        Show(_membersCard, room && players > 0);
        if (room) UpdateMembers();

        Show(_uninstall, _page.ComponentCached);
        Show(_uninstallDot, _page.ComponentCached);
        _uninstall.IsEnabled = idle;
    }

    private void UpdateHostSteps(bool idle, bool scanning)
    {
        string? instance = _page.InstanceName;
        bool running = _page.GameRunning, chosen = instance is not null;
        int current = scanning ? 3 : !chosen ? 1 : !running ? 2 : 3;
        _hostSteps[0].Show(chosen ? StepState.Done : StepState.Current, chosen ? "当前实例 · " + instance : "尚未选择游戏实例", true, idle && _page.CanChooseInstance);
        _hostSteps[1].Show(running ? StepState.Done : current == 2 ? StepState.Current : StepState.Pending,
            running ? "游戏运行中 · 进入存档后按 Esc，选择「对局域网开放」" : "启动游戏，进入存档后按 Esc，选择「对局域网开放」", !running, idle && _page.CanLaunch);
        _hostSteps[2].Show(current == 3 ? StepState.Current : StepState.Pending,
            scanning ? _page.StatusText : "点击上方“创建房间”，陶瓦会生成房间码", false, false);
    }

    private void UpdateJoinSteps(bool idle, bool connecting)
    {
        bool hasCode = !string.IsNullOrWhiteSpace(_page.Code), running = _page.GameRunning;
        _joinSteps[0].Show(hasCode || connecting ? StepState.Done : StepState.Current, "向房主索要以 U/ 开头的房间码", false, false);
        _joinSteps[1].Show(connecting || hasCode ? StepState.Current : StepState.Pending,
            connecting ? _page.StatusText : "粘贴到上方输入框，点击“加入房间”", false, false);
        _joinSteps[2].Show(running ? StepState.Done : StepState.Pending,
            running ? "游戏运行中 · 加入后在多人游戏列表中进入房间" : "加入后启动游戏，在多人游戏列表中进入房间", !running, idle && _page.CanLaunch);
    }

    private void UpdateMembers()
    {
        IReadOnlyList<TerracottaPlayer> players = _page.Players;
        _membersCard.Title = $"房间成员 · {players.Count} 人";
        string signature = string.Join("\n", players.Select(player => player.Name + "\t" + player.Kind + "\t" + player.Vendor));
        if (signature == _membersSignature) return;
        _membersSignature = signature;
        _members.Children.Clear();
        foreach (TerracottaPlayer player in players) _members.Children.Add(MemberRow(player));
    }

    private static FrameworkElement MemberRow(TerracottaPlayer player)
    {
        string name = string.IsNullOrWhiteSpace(player.Name) ? "玩家" : player.Name.Trim();
        bool hostRow = player.Kind == "HOST";
        var row = new Grid { MinHeight = 44, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var avatar = new Grid { Width = 30, Height = 30, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var disc = new Ellipse();
        disc.SetResourceReference(Shape.FillProperty, hostRow ? "ColorBrush6" : "ColorBrushBg1");
        var initial = new TextBlock { Text = StringInfo.GetNextTextElement(name).ToUpperInvariant(), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        initial.SetResourceReference(TextBlock.ForegroundProperty, hostRow ? "ColorBrush2" : "ColorBrush1");
        avatar.Children.Add(disc); avatar.Children.Add(initial);
        row.Children.Add(avatar);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis } } };
        if (!string.IsNullOrWhiteSpace(player.Vendor)) text.Children.Add(Secondary(player.Vendor, 12));
        Grid.SetColumn(text, 1); row.Children.Add(text);
        var tag = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = hostRow ? "房主" : player.Kind == "LOCAL" ? "本机" : "成员", FontSize = 12 } };
        tag.SetResourceReference(Border.BackgroundProperty, hostRow ? "ColorBrush6" : "ColorBrushBg1");
        Grid.SetColumn(tag, 2); row.Children.Add(tag);
        return row;
    }

    private void RefreshUpdates()
    {
        TerracottaLobbyController page = _page;
        bool idle = page.IsIdle, checking = page.CheckingUpdates, working = !idle && !checking, canChange = page.CanChangeComponent;
        TerracottaRelease selected = page.SelectedRelease;

        _version.Text = "v" + selected.Version;
        _origin.Text = selected.IsBundled ? "启动器适配版本" : "手动安装的版本";
        _origin.SetResourceReference(TextBlock.ForegroundProperty, selected.IsBundled ? "ColorBrush3" : "ColorBrushWarningText");
        TerracottaHealth? health = page.Health;
        _health.Text = health switch {
            TerracottaHealth.Intact => "组件文件完好，SHA-256 校验通过",
            TerracottaHealth.Damaged => "组件文件与记录的 SHA-256 不符，建议修复",
            TerracottaHealth.Missing => "组件尚未下载，启用联机或点击下载时安装",
            _ => "尚未校验组件文件"
        };
        _healthDot.SetResourceReference(Shape.FillProperty, health switch {
            TerracottaHealth.Intact => "ColorBrushSuccessText",
            TerracottaHealth.Damaged => "ColorBrushDangerText",
            _ => "ColorBrushGray4"
        });
        _work.Text = page.ActivityLabel ?? "";
        Show(_work, working);
        _repair.Text = health == TerracottaHealth.Missing ? "下载组件" : "修复组件";
        Show(_repair, health is TerracottaHealth.Damaged or TerracottaHealth.Missing);
        _repair.IsEnabled = canChange;
        _repair.ToolTip = canChange ? null : "请先退出房间";
        _verify.IsEnabled = idle;
        _bundled.Text = $"改回 {TerracottaComponent.Version}";
        Show(_bundled, !selected.IsBundled);
        _bundled.IsEnabled = canChange;

        Show(_checking, checking);
        _check.IsEnabled = idle;
        _check.Text = page.Upstream is null ? "检查更新" : "重新检查";
        TerracottaUpstream? upstream = page.Upstream;
        Show(_result, upstream is not null && !checking);
        if (upstream is not null) {
            bool newer = upstream.IsNewerThan(selected.Version);
            string date = upstream.Published is { } published ? " · 发布于 " + published.LocalDateTime.ToString("yyyy-MM-dd") : "";
            _resultTitle.Text = newer ? $"发现新版本 v{upstream.Version}" : selected.Version == upstream.Version ? "已在使用最新版本" : "当前版本不低于上游最新版";
            _resultTitle.SetResourceReference(TextBlock.ForegroundProperty, newer ? "ColorBrush2" : "ColorBrush1");
            _resultMeta.Text = $"上游最新 v{upstream.Version}{date} · 当前使用 v{selected.Version}";
            Show(_newer, newer);
            if (!ReferenceEquals(_shownUpstream, upstream)) {
                _shownUpstream = upstream;
                _notes.Text = GlassPresentationSession.ReleaseNotesPreview(upstream.Notes);
            }
            SetHint(_unavailable, upstream.Unavailable);
            Show(_install, upstream.Package is not null);
            _install.IsEnabled = canChange;
            _install.ToolTip = canChange ? null : "请先退出房间";
        }
        _checkedAt.Text = page.CheckedAt is { } at ? "上次检查 · " + at.ToString("HH:mm") : "";
        Show(_checkedAt, page.CheckedAt is not null && !checking);
        SetHint(_updateError, page.UpdateError);
        SetHint(_updateNotice, page.UpdateNotice);
    }

    // ---------- Classic building blocks ----------

    private static (MyCard Card, StackPanel Body) Card(string title)
    {
        var body = new StackPanel { Margin = new Thickness(20, 40, 20, 18) };
        var card = new MyCard { Title = title, Margin = new Thickness(0, 15, 0, 0) };
        card.Children.Add(body);
        return (card, body);
    }

    private static MyCard GuideCard(string title, string caption, StepRow[] steps)
    {
        var (card, body) = Card(title);
        body.Children.Add(Secondary(caption, 13));
        foreach (StepRow step in steps) body.Children.Add(step.View);
        return card;
    }

    private static MyButton Button(string text, Action action, bool primary = false, bool danger = false)
    {
        var button = new MyButton { Text = text, Height = 35, MinWidth = 110, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 10, 8),
            ColorType = danger ? MyButton.ColorState.Red : primary ? MyButton.ColorState.Highlight : MyButton.ColorState.Normal };
        button.Click += (_, _) => action();
        return button;
    }

    private static MyTextButton Link(string text, Action action)
    {
        var link = new MyTextButton { Text = text, FontSize = 12, Padding = new Thickness(2, 0, 2, 0) };
        link.Click += (_, _) => action();
        return link;
    }

    private static WrapPanel Row(params UIElement[] children)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        foreach (UIElement child in children) row.Children.Add(child);
        return row;
    }

    private static TextBlock Secondary(string text, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTextSecondary");
        return block;
    }

    private static MyLoading Spinner(string text = "") => new() {
        Text = text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4), Visibility = Visibility.Collapsed,
        State = new MyLoadingStateSimulator { LoadingState = MyLoading.MyLoadingState.Run }
    };

    private static void SetHint(MyHint hint, string? text)
    {
        if (hint.Text != (text ?? "")) hint.Text = text ?? "";
        Show(hint, !string.IsNullOrEmpty(text));
    }

    private static void Show(UIElement element, bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != visibility) element.Visibility = visibility;
    }

    private enum StepState { Pending, Current, Done }

    /// <summary>One numbered step: a classic circle badge, a title, a live caption and an optional action.</summary>
    private sealed class StepRow
    {
        private readonly Ellipse _badge = new() { Width = 26, Height = 26, StrokeThickness = 1.5 };
        private readonly TextBlock _number = new() { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _title = new() { FontSize = 14 };
        private readonly TextBlock _caption = Secondary("", 12);
        private readonly MyButton? _action;
        private readonly string _index;
        internal Grid View { get; } = new() { Margin = new Thickness(0, 14, 0, 0) };

        internal StepRow(int index, string title, MyButton? action)
        {
            _index = index.ToString(CultureInfo.InvariantCulture);
            _title.Text = title;
            _action = action;
            View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            View.ColumnDefinitions.Add(new ColumnDefinition());
            View.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var badge = new Grid { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _badge, _number } };
            View.Children.Add(badge);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _caption } };
            Grid.SetColumn(text, 1); View.Children.Add(text);
            if (action is null) return;
            action.Margin = new Thickness(12, 0, 0, 0);
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 2); View.Children.Add(action);
        }

        internal void Show(StepState state, string caption, bool showAction, bool actionEnabled)
        {
            _caption.Text = caption;
            _number.Text = state == StepState.Done ? "✓" : _index;
            _badge.SetResourceReference(Shape.StrokeProperty, state == StepState.Pending ? "ColorBrushGray5" : "ColorBrush3");
            _badge.SetResourceReference(Shape.FillProperty, state == StepState.Done ? "ColorBrush3" : state == StepState.Current ? "ColorBrush7" : "ColorBrushTransparent");
            _number.SetResourceReference(TextBlock.ForegroundProperty, state switch {
                StepState.Done => "ColorBrushOnAccent", StepState.Current => "ColorBrush2", _ => "ColorBrushGray4"
            });
            _title.SetResourceReference(TextBlock.ForegroundProperty, state == StepState.Pending ? "ColorBrushGray3" : "ColorBrush1");
            if (_action is null) return;
            ClassicTerracottaLobbyView.Show(_action, showAction);
            _action.IsEnabled = actionEnabled;
        }
    }
}

public sealed partial class GlassPresentationSession
{
    /// <summary>The plain-text release-notes preview shared with the classic lobby's component page.</summary>
    internal static string ReleaseNotesPreview(string markdown) => LauncherUpdateView.Preview(markdown);
}
