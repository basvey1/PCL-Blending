// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Batch = PCL.GlassFavoriteBatchView;
using Choice = PCL.ModDependencyDownloadChoice;
using Instance = PCL.ModMinecraft.McInstance;
using Plan = PCLCS.ModDownloadDependencyPlan<PCL.ResourceVersion>;
using Tone = PCLCS.ModDependencyTone;

namespace PCL;

internal static partial class ModDownloadInstaller
{
    // The glass shell keeps the whole check in one dialog, like the favorites batch: progress first, then the findings.
    private static void ShowCheck(ModDownloadProgressView panel, bool full, ResourceProjectModelData project, ResourceVersion version,
        Instance owner)
    {
        GlassModDownloadCheckView? view = null;
        int result = ModMain.MyMsgBoxConfirmContent("", "下载 Mod", "跳过兼容性检测",
            () => view = new GlassModDownloadCheckView(panel, full, project, version, owner), CancelText: "取消下载", IsWarn: false);
        view?.Resolve(result);
    }
}

/// <summary>
/// Downloads one Mod in a single dialog. Step 1 hosts the shared check (<see cref="ModDownloadProgressView"/>). If the check
/// leaves anything to decide, step 2 shows the prerequisites and compatibility findings in the same dialog and relabels its
/// buttons with the remaining choices. Otherwise the dialog closes by itself and the download starts.
/// </summary>
internal sealed class GlassModDownloadCheckView : Grid, IGlassDialogContent, IGlassDialogActions, IDownloadCheckDialog
{
    private const double StepTravel = 28;
    private enum Stage { Checking, Review, Done }

    private readonly ModDownloadProgressView _panel;
    private readonly bool _full;
    private readonly ResourceProjectModelData _project;
    private readonly ResourceVersion _version;
    private readonly Instance _owner;
    private readonly Batch.StepMarker _checkMarker = new(1, "检查兼容"), _confirmMarker = new(2, "确认下载");
    private readonly Border _connector = new() { Height = 1.4, Width = 26, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _target = new() { Focusable = false, Margin = new Thickness(0, 0, 4, 12) };
    private readonly ContentControl _body = new() { Focusable = false };
    private readonly TranslateTransform _shift = new();
    private readonly SpringMotion _motion;
    private Stage _stage;
    private bool _skipped, _failed;
    private Choice? _confirm, _third;
    private string _confirmText = "", _cancelText = "取消下载", _thirdText = "";

    public double PreferredWidth => 660;
    public bool CanConfirm => _stage == Stage.Checking ? _full && !_skipped : _stage == Stage.Review && _confirm is not null;
    public string ConfirmText => _stage == Stage.Checking ? _full ? "跳过兼容性检测" : "" : _confirmText;
    public string CancelText => _cancelText;
    public string ThirdText => _thirdText;
    public event EventHandler? ConfirmationChanged;
    public Action? CompleteDialog { get; set; }
    internal bool IsReviewing => _stage == Stage.Review;

    internal GlassModDownloadCheckView(ModDownloadProgressView panel, bool full, ResourceProjectModelData project, ResourceVersion version,
        Instance owner)
    {
        _panel = panel;
        _full = full;
        _project = project;
        _version = version;
        _owner = owner;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        // Header: the Mod being installed, and where the flow is.
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16), LastChildFill = true };
        var steps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { _checkMarker.Element, _connector, _confirmMarker.Element } };
        DockPanel.SetDock(steps, Dock.Right);
        header.Children.Add(steps);
        header.Children.Add(ProjectStrip());
        Children.Add(header);
        SetRow(_target, 1);
        Children.Add(_target);
        RefreshTarget();

        _body.RenderTransform = _shift;
        SetRow(_body, 2);
        Children.Add(_body);
        _motion = new SpringMotion(_body, 1, ApplyPose, MotionTokens.Reveal) { MaxFrameSeconds = 1 / 60d };

        panel.Heading = full ? "正在检查兼容性" : "正在检查 Mod";
        panel.VerticalAlignment = VerticalAlignment.Center;
        panel.Margin = new Thickness(0, 6, 0, 18);
        panel.CompleteDialog = OnChecked;
        _body.Content = panel;
        UpdateMarkers();
        Unloaded += (_, _) => _motion.Dispose();
    }

    public bool SkipCompatibility()
    {
        if (_stage != Stage.Checking || !_panel.SkipCompatibility()) return false;
        _skipped = true;
        Changed();
        return true;
    }

    /// <summary>Records the button the dialog closed with. Only step 2 asks; a closed check is decided already or canceled.</summary>
    internal void Resolve(int result)
    {
        if (_stage != Stage.Review) return;
        _stage = Stage.Done;
        _panel.Decision = (result == 1 ? _confirm : result == 3 ? _third : null) ?? Choice.Cancel;
    }

    private void Changed() => ConfirmationChanged?.Invoke(this, EventArgs.Empty);

    #region Steps

    private void OnChecked()
    {
        if (_stage != Stage.Checking) return;
        RefreshTarget();
        if (_panel.Failure is { } error) { ShowFailure(error.Message); return; }
        var plan = _panel.Plan;
        // Settled without asking: nothing to choose, and the review (if it ran) found nothing for that choice.
        var preset = plan is null ? Choice.PrimaryOnly : ModDownloadDependencies.Preset(plan);
        if (preset is { } chosen && (chosen == Choice.Cancel || (Blocker(chosen) is null && !Unverified(chosen)))) {
            _panel.Decision = chosen;
            _stage = Stage.Done;
            CompleteDialog?.Invoke();
            return;
        }
        ShowReview(plan);
    }

    private void Show(UIElement content)
    {
        _stage = Stage.Review;
        _body.Content = content;
        UpdateMarkers();
        _motion.Snap(0);
        _motion.Retarget(1, MotionPreferences.Suppressed);
        Changed();
    }

    private void ApplyPose(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        _body.Opacity = p;
        _shift.X = StepTravel * (1 - p);
    }

    private void UpdateMarkers()
    {
        // A failed check stays on its own step.
        bool review = _stage != Stage.Checking && !_failed;
        _checkMarker.Apply(review ? Batch.StepState.Done : Batch.StepState.Active);
        _confirmMarker.Apply(review ? Batch.StepState.Active : Batch.StepState.Pending);
        _connector.SetResourceReference(Border.BackgroundProperty, review ? "GlassPresentationAccent" : "GlassPresentationSeparator");
    }

    #endregion

    #region Header

    private FrameworkElement ProjectStrip()
    {
        var icon = new Image { Width = 30, Height = 30, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Center,
            Source = Batch.NoIcon(), Clip = new RectangleGeometry(new Rect(0, 0, 30, 30), 8, 8), Margin = new Thickness(0, 0, 11, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        if (_project is ResourceProject resource) LoadThumbnail(icon, resource);
        var title = Batch.Text(_project.TranslatedName ?? _version.FileName ?? "", 14.5, FontWeights.SemiBold, "GlassPresentationText");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        var subtitle = Batch.Text(VersionText(_version), 12, FontWeights.Normal, "GlassPresentationSecondary", top: 2);
        subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        subtitle.TextWrapping = TextWrapping.NoWrap;
        var strip = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        strip.Children.Add(icon);
        strip.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Children = { title, subtitle } });
        return strip;
    }

    private static async void LoadThumbnail(Image image, ResourceProject project)
    {
        try {
            if (await ResourceThumbnails.ReadAsync(project) is { } source) image.Source = source;
        } catch (Exception error) { MeloongCore.Logger.Warn(error, "加载 Mod 图标失败"); }
    }

    // The check loads the instance off the UI thread. Until then the card shows only its name.
    private void RefreshTarget()
    {
        bool loaded = _owner.IsLoaded;
        ImageSource? source = null;
        if (loaded) {
            try { source = GlassShellRuntime.LoadInstanceIcon(_owner.Logo, _owner.PathVersion); }
            catch (Exception error) { MeloongCore.Logger.Warn(error, "加载实例图标失败"); }
        }
        var icon = new Image { Width = 30, Height = 30, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Source = source ?? Batch.NoIcon() };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = Batch.Text("安装到 " + _owner.Name, 13.5, FontWeights.SemiBold, "GlassPresentationText");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0), Children = { name } };
        if (loaded) labels.Children.Add(Batch.Text(Batch.Environment(_owner), 12, FontWeights.Normal, "GlassPresentationSecondary", top: 2));
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(labels);
        var card = Batch.Frosted(row, new Thickness(12, 9, 12, 9), .8);
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        _target.Content = card;
    }

    #endregion

    #region Step 2: findings

    // A confirmed conflict rules a choice out. A review that did not finish rules it out too.
    private string? Blocker(Choice choice) => !_panel.Reviewed ? null
        : _panel.ReviewFor(choice) is { } review ? review.Conflict : "未完成 Mod 兼容性检测，请重新下载。";

    private bool Unverified(Choice choice) => _panel.Reviewed && _panel.ReviewFor(choice)?.Unverified == true;

    private void ShowFailure(string message)
    {
        _panel.Decision = Choice.Cancel;
        _failed = true;
        _confirm = _third = null;
        _confirmText = _thirdText = "";
        _cancelText = "关闭";
        var lead = ModDependencyVisuals.Lead("!", Tone.Danger, "无法安装这个 Mod", [], "可以换一个版本，或使用另存为。");
        lead.Margin = new Thickness(0, 0, 4, 4);
        var notice = GlassDialogControls.Notice(message, DialogTone.Warning);
        notice.Margin = new Thickness(0, 8, 4, 0);
        Show(new StackPanel { Children = { lead, notice } });
    }

    private void ShowReview(Plan? plan)
    {
        // The choices this download offers, best first, then those a conflict leaves open.
        var options = new List<(Choice Choice, string Label)>();
        bool missing = plan?.Dependencies.Any(item => !item.Installed) == true;
        if (plan is null) options.Add((Choice.PrimaryOnly, "继续下载"));
        else {
            if (plan.CanInstall) options.Add((Choice.WithDependencies, missing ? "安装并补全" : "下载此模组"));
            if (!plan.CanInstall || missing) options.Add((Choice.PrimaryOnly, "仅下载此模组"));
        }
        var open = options.Where(option => Blocker(option.Choice) is null).ToArray();
        string? conflict = options.Select(option => Blocker(option.Choice)).FirstOrDefault(text => text is not null);
        bool unverified = open.Any(option => Unverified(option.Choice));
        _confirm = open.Length > 0 ? open[0].Choice : null;
        _confirmText = open.Length > 0 ? open[0].Label : "";
        _third = open.Length > 1 ? open[1].Choice : null;
        _thirdText = open.Length > 1 ? open[1].Label : "";
        _cancelText = open.Length > 0 ? "取消" : "关闭";

        int install = plan?.Dependencies.Count(item => item.Failure is null && !item.Installed) ?? 0;
        int present = plan?.Dependencies.Count(item => item.Failure is null && item.Installed) ?? 0;
        int manual = plan?.Dependencies.Count(item => item.Failure is not null) ?? 0;
        var chips = new List<Border>();
        if (install > 0) chips.Add(ModDependencyVisuals.Chip($"补齐 {install} 个前置", Tone.Accent));
        if (present > 0) chips.Add(ModDependencyVisuals.Chip($"已有 {present} 个前置", Tone.Neutral));
        if (manual > 0) chips.Add(ModDependencyVisuals.Chip($"需手动核对 {manual} 个", Tone.Danger));
        if (_full) chips.Add(!_panel.Reviewed ? ModDependencyVisuals.Chip("已跳过兼容性检测", Tone.Neutral)
            : conflict is not null ? ModDependencyVisuals.Chip("发现冲突", Tone.Danger)
            : unverified ? ModDependencyVisuals.Chip("下载后复核", Tone.Caution)
            : ModDependencyVisuals.Chip("未发现冲突", Tone.Accent));

        Border lead;
        if (open.Length == 0)
            lead = ModDependencyVisuals.Lead("!", Tone.Danger, "这个 Mod 会与实例中已启用的 Mod 冲突。", chips, "可以取消，或换一个版本。");
        else if (conflict is not null)
            lead = ModDependencyVisuals.Lead("!", Tone.Caution, "补齐前置会引入冲突，可以仅下载此模组。", chips, "需要的前置请之后手动处理。");
        else if (plan is not null)
            lead = ModDependencyVisuals.Lead(!plan.CanInstall ? "!" : install > 0 ? "+" : "✓",
                !plan.CanInstall ? Tone.Danger : unverified ? Tone.Caution : install > 0 ? Tone.Accent : Tone.Neutral,
                ModDownloadDependencies.Summary(plan), chips);
        else lead = ModDependencyVisuals.Lead("!", Tone.Caution, "没有发现冲突，部分声明要等下载后核对。", chips);
        lead.Margin = new Thickness(0, 0, 4, 10);

        var rows = new StackPanel();
        if (conflict is not null) rows.Children.Add(Notice(conflict, DialogTone.Error));
        if (unverified) rows.Children.Add(Notice(
            "部分 Mod 的声明要等下载后核对，确认有冲突的文件不会写入实例。", DialogTone.Information));
        Section(rows, "将安装", [ModDownloadDependencies.Card(_project, _project.TranslatedName, VersionText(_version), "当前模组", Tone.Accent)]);
        if (plan is not null) {
            Section(rows, "需要的前置", plan.Dependencies.Select(item => ModDownloadDependencies.Card(item.Project, item.Name,
                item.Failure ?? item.Version?.Display ?? item.Version?.FileName ?? "未找到兼容版本",
                item.Failure is not null ? "需手动核对" : item.Installed ? "已安装" : "将安装",
                item.Failure is not null ? Tone.Danger : item.Installed ? Tone.Neutral : Tone.Accent)));
            foreach (string problem in plan.Problems) rows.Children.Add(Notice(problem, DialogTone.Warning));
        }
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = rows;

        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.Children.Add(lead);
        SetRow(scroll, 1);
        page.Children.Add(scroll);
        if (plan is not null) {
            var prompt = GlassDialogControls.Check("以后下载时检查必需前置", Settings.Get<bool>("ToolDownloadModDependencies"));
            prompt.Margin = new Thickness(0, 10, 0, 0);
            prompt.Click += (_, _) => Settings.Set("ToolDownloadModDependencies", prompt.IsChecked == true);
            SetRow(prompt, 2);
            page.Children.Add(prompt);
        }
        Show(page);
    }

    // Notices line up with the cards, clear of the scroll bar.
    private static Border Notice(string text, DialogTone tone)
    {
        var notice = GlassDialogControls.Notice(text, tone);
        notice.Margin = new Thickness(0, 0, 4, 10);
        return notice;
    }

    private static void Section(Panel rows, string title, IEnumerable<Border> cards)
    {
        var items = cards.ToArray();
        if (items.Length == 0) return;
        rows.Children.Add(Batch.Text($"{title}（{items.Length}）", 13, FontWeights.SemiBold, "GlassPresentationSecondary",
            top: rows.Children.Count > 0 ? 6 : 0, bottom: 8));
        foreach (var card in items) rows.Children.Add(card);
    }

    private static string VersionText(ResourceVersion version) =>
        string.Join(" · ", new[] { version.Display, version.FileName }.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct());

    #endregion
}
