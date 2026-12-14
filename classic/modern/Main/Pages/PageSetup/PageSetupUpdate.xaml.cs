using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Text.RegularExpressions;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCL;

public partial class PageSetupUpdate : MyPageRight
{
    private bool refreshing;
    private int revision;
    private int headerLayout = -1;
    private bool catalogLoaded;
    private List<JObject> catalog = new List<JObject>();
    private string catalogError;
    internal JObject LatestUpdateRelease { get; private set; }
    internal bool HasCheckedForUpdates => catalogLoaded;
    internal Func<ModLauncherUpdate.UpdateSource, ModLauncherUpdate.UpdateChannel, List<JObject>> ReadReleases =
        (source, channel) => ModLauncherUpdate.GetPageReleases(source, channel);
    internal Action<JObject> UpdateRelease = release => ModLauncherUpdate.RequestSelectedUpdate(release, ModLauncherUpdate.PreferredUpdateSource());
    internal Action ShowCurrentUpdateLog = () => ModMain.FrmMain?.ShowUpdateLog();
    private readonly LauncherUpdateCardBackground cardBackground = new();
    private readonly Border statusPill = new() { CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 3, 11, 4), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Ellipse statusDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
    private MyCard releaseCard;
    private readonly TextBlock releaseMeta = new() { FontSize = 12.5, Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel releaseNotes = new() { Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBlock releaseMore = new() { FontSize = 12, Margin = new Thickness(16, 8, 0, 0) };

    public PageSetupUpdate()
    {
        InitializeComponent();
        CardLauncherUpdate.BorderChild = cardBackground;
        BuildStatusPill();
        BuildReleaseCard();
        ModTheme.WatchTheme(this, ApplyFilters); // the chips and the status pill follow light and dark
        using (Stream icon = System.Windows.Application.GetResourceStream(new Uri(ModBase.PathImage + "Branding/PCL-Blending.ico")).Stream)
        {
            var decoder = new IconBitmapDecoder(icon, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames.OrderByDescending(value => value.PixelWidth * value.PixelHeight).First();
            frame.Freeze(); ImgLauncher.Source = frame;
        }
        HeaderGrid.SizeChanged += (_, args) => RefreshHeaderLayout(args.NewSize.Width);
        RefreshSelection();
        ComboSource.SelectionChanged += (_, _) =>
        {
            if (refreshing || ComboSource.SelectedIndex < 0) return;
            ModLauncherUpdate.ChangeUpdateSource(ComboSource.SelectedIndex);
            if (ModLauncherUpdate.AutomaticCheckEnabled) RefreshReleases();
            else ResetReleaseCatalog();
        };
        ComboChannel.SelectionChanged += (_, _) =>
        {
            if (refreshing || ComboChannel.SelectedIndex < 0) return;
            if (!ModLauncherUpdate.ChangeUpdateChannel(ComboChannel.SelectedIndex, () =>
                ModMain.MyMsgBox("预发布版本可能包含尚未完成验证的改动。确定接收正式版和预发布版更新吗？", "启用预发布更新", "继续开启", "取消", IsWarn: true) == 1))
                RefreshSelection();
            ApplyFilters();
        };
        TextSearchVersion.TextChanged += (_, _) => ApplyFilters();
        BtnRefresh.Click += (_, _) => RefreshReleases();
        BtnReleasePage.Text = "插件管理";
        BtnReleasePage.Click += (_, _) => PCLLF.Classic.ClassicFrontend.OpenPlugins?.Invoke();
        PanUpdateOptions.Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            ModMain.FrmSetupLeft?.ItemUpdate.SetChecked(true, false, false);
            RefreshSelection();
            if (ModLauncherUpdate.AutomaticCheckEnabled) RefreshReleases();
        };
        Unloaded += (_, _) =>
        {
            if (Loading.Visibility == Visibility.Visible) ResetReleaseCatalog();
        };
        ApplyFilters();
    }

    private void RefreshSelection()
    {
        refreshing = true;
        try
        {
            LabCurrentVersion.Text = ModBase.VersionBaseName;
            ComboSource.SelectedIndex = (int)ModLauncherUpdate.PreferredUpdateSource();
            ComboChannel.SelectedIndex = (int)ModLauncherUpdate.PreferredUpdateChannel();
            CheckAutoUpdate.Checked = ModLauncherUpdate.AutomaticCheckEnabled;
        }
        finally { refreshing = false; }
    }

    private void RefreshHeaderLayout(double width)
    {
        if (width <= 0) return;
        int layout = width >= 700 ? 0 : width >= 600 ? 1 : 2;
        if (headerLayout == layout) return;
        headerLayout = layout;
        bool compact = layout != 0;
        bool verticalActions = layout == 2;
        Grid.SetRowSpan(PanIdentity, compact ? 1 : 2);
        Grid.SetColumn(PanUpdateOptions, compact ? 0 : 2);
        Grid.SetRow(PanUpdateOptions, compact ? 1 : 0);
        Grid.SetColumnSpan(PanUpdateOptions, compact ? 3 : 1);
        PanUpdateOptions.Width = compact ? double.NaN : 320;
        PanUpdateOptions.Margin = compact ? new Thickness(0, 18, 0, 0) : new Thickness(0);
        Grid.SetRow(PanUpdateActions, compact ? 0 : 1);
        PanUpdateActions.Margin = compact ? new Thickness(0) : new Thickness(0, 12, 0, 0);
        PanUpdateActions.Orientation = verticalActions ? Orientation.Vertical : Orientation.Horizontal;
        BtnRefresh.Margin = verticalActions ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
    }

    internal void RefreshReleases()
    {
        int current = Interlocked.Increment(ref revision);
        var source = ModLauncherUpdate.PreferredUpdateSource();
        var dispatcher = Dispatcher;
        BtnRefresh.IsEnabled = false; Loading.Visibility = Visibility.Visible;
        catalogLoaded = false; catalog.Clear(); catalogError = null; ApplyFilters();
        Task.Run(() =>
        {
            List<JObject> releases = null; string error = null;
            // Browsing release types does not change the subscribed update channel.
            try { releases = ReadReleases(source, ModLauncherUpdate.UpdateChannel.StableAndPrerelease); }
            catch (Exception failure) { error = PclLogger.ModernizeRuntimeMessage(failure.GetDisplay(false)); }
            dispatcher.InvokeAsync(() =>
            {
                if (current != Volatile.Read(ref revision)) return;
                BtnRefresh.IsEnabled = true; Loading.Visibility = Visibility.Collapsed;
                RenderReleases(releases ?? new List<JObject>(), error);
            });
        });
    }

    private void ResetReleaseCatalog()
    {
        Interlocked.Increment(ref revision);
        BtnRefresh.IsEnabled = true;
        Loading.Visibility = Visibility.Collapsed;
        catalogLoaded = false;
        catalog.Clear();
        catalogError = null;
        ApplyFilters();
    }

    internal void RenderReleases(List<JObject> releases, string error)
    {
        catalog = releases.Select(value => (JObject)value.DeepClone()).ToList();
        catalogError = error; catalogLoaded = true;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        bool loading = Loading.Visibility == Visibility.Visible;
        LatestUpdateRelease = null;
        PanVersions.Children.Clear();
        PanVersions.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        HintStatus.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        LabResultCount.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        LabNoResults.Visibility = Visibility.Collapsed;
        cardBackground.Ambience.Energy = loading ? 1 : 0;
        if (loading)
        {
            LabBuildStatus.Text = "正在检查更新……";
            SetStatusTone(0);
            RefreshReleaseCard();
            return;
        }
        bool development = ModBase.VersionBaseName == "dev_edition";
        int currentType = development ? 3 : ModBase.VersionBaseName.Contains('-') ? 2 : 1;
        var visibleRows = new List<MyListItem>();
        if (MatchesSearch(ModBase.VersionBaseName, "PCL-Blending"))
        {
            var current = new MyListItem { Height = 58, Title = ModBase.VersionBaseName,
                Info = development ? "当前构建 · 本机开发版" : "当前已安装版本", Type = MyListItem.CheckType.Clickable };
            current.Click += (_, _) => ShowCurrentUpdateLog();
            PrepareVersionRow(current, currentType);
            MarkCurrentVersion(current);
            visibleRows.Add(current);
        }
        var channel = ModLauncherUpdate.PreferredUpdateChannel();
        int total = 1;
        foreach (JObject release in catalog.OrderByDescending(value => value["tag_name"]?.ToString(), Comparer<string>.Create(ModLauncherUpdate.CompareReleaseVersions)))
        {
            string tag = release["tag_name"]?.ToString();
            int comparison = ModLauncherUpdate.CompareReleaseVersions(tag, ModBase.VersionBaseName);
            if (!development && comparison == 0) continue;
            total++;
            bool preview = (bool?)release["prerelease"] == true;
            bool outsideChannel = preview && channel == ModLauncherUpdate.UpdateChannel.Stable;
            bool installable = ModLauncherUpdate.CanInstallPageRelease(release);
            bool newer = installable && ModLauncherUpdate.NewerReleaseForChannel(tag, ModBase.VersionBaseName, channel);
            if (newer) LatestUpdateRelease ??= release;
            if (!MatchesSearch(tag, release["name"]?.ToString() ?? "")) continue;
            var row = new MyListItem { Height = 58, Title = tag,
                Info = newer ? "可更新 · 点击下载并更新" : outsideChannel ? "当前更新通道未启用 · 可查看更新说明" : comparison < 0 ? "历史版本 · 可查看更新说明" : "已发布 · 可查看更新说明",
                Type = MyListItem.CheckType.Clickable, Tag = release };
            if (!installable) row.Info = "仅可查看更新说明 · 无自动更新附件";
            PrepareVersionRow(row, preview ? 2 : 1);
            if (newer) AddChip(row, "可更新", Tone(5));
            row.Click += (_, _) =>
            {
                if (newer) UpdateRelease(release);
                else ModMain.MyMsgBoxContent(
                    outsideChannel ? "当前仅接收正式版更新。可在上方更新通道中开启预发布版更新。" : !installable ? "此发布没有可用于自动更新的完整附件。" : "当前没有比此构建更新的版本。",
                    tag + " 更新说明", () => new ReleaseNotesView(release["body"]?.ToString()));
            };
            visibleRows.Add(row);
        }
        foreach (MyListItem row in visibleRows.OrderByDescending(value => value.Title, Comparer<string>.Create(ModLauncherUpdate.CompareReleaseVersions)))
            PanVersions.Children.Add(row);
        LabResultCount.Text = $"共 {total} 个版本，显示 {PanVersions.Children.Count} 个";
        LabNoResults.Visibility = PanVersions.Children.Count == 0 && catalogLoaded && catalogError is null ? Visibility.Visible : Visibility.Collapsed;
        bool anyNewer = LatestUpdateRelease is not null;
        HintStatus.Text = catalogError is not null ? "读取版本列表失败：" + catalogError : !catalogLoaded ? "点击“检查更新”获取完整版本列表。" : anyNewer ? "有可用更新，点击版本下载并更新。" : "当前更新通道没有更新的版本。";
        LabBuildStatus.Text = catalogError is not null ? "检查更新未完成" : !catalogLoaded ? "尚未检查更新" : development ? "本机开发构建" : anyNewer ? "有新版本可用" : "已是最新版本";
        SetStatusTone(catalogError is not null ? 3 : !catalogLoaded || development ? 0 : anyNewer ? 2 : 1);
        cardBackground.Ambience.Energy = anyNewer ? .45 : 0;
        RefreshReleaseCard();
    }

    // ---------- Status pill: the build status with a dot, coloured by what it says ----------

    private void BuildStatusPill()
    {
        if (LabBuildStatus.Parent is not Panel parent) return;
        int index = parent.Children.IndexOf(LabBuildStatus);
        parent.Children.Remove(LabBuildStatus);
        LabBuildStatus.Margin = new Thickness(0);
        LabBuildStatus.FontSize = 12.5;
        LabBuildStatus.FontWeight = FontWeights.SemiBold;
        statusPill.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { statusDot, LabBuildStatus } };
        parent.Children.Insert(index, statusPill);
    }

    // 0 neutral, 1 up to date, 2 update available, 3 failed.
    private void SetStatusTone(int tone)
    {
        Color color = tone switch { 1 => Tone(4).Text, 2 => Tone(5).Text, 3 => Tone(6).Text, _ => Tone(0).Text };
        var text = new SolidColorBrush(color);
        LabBuildStatus.Foreground = text;
        statusDot.Fill = text;
        statusPill.Background = new SolidColorBrush(Color.FromArgb(ModTheme.IsDarkTheme ? (byte)40 : (byte)30, color.R, color.G, color.B));
    }

    // Theme-aware tag colours: 0 neutral, 2 pre-release, 3 development, 4 current (green), 5 update (accent), 6 error.
    private static (Color Text, Color Fill) Tone(int kind)
    {
        bool dark = ModTheme.IsDarkTheme;
        Color text = kind switch {
            2 => dark ? Color.FromRgb(255, 196, 112) : Color.FromRgb(151, 89, 8),
            3 => dark ? Color.FromRgb(204, 174, 255) : Color.FromRgb(112, 68, 165),
            4 => dark ? Color.FromRgb(112, 214, 152) : Color.FromRgb(31, 132, 78),
            5 => dark ? Color.FromRgb(122, 178, 255) : Color.FromRgb(30, 104, 226),
            6 => dark ? Color.FromRgb(255, 134, 124) : Color.FromRgb(196, 58, 48),
            _ => dark ? Color.FromRgb(170, 180, 196) : Color.FromRgb(96, 106, 122)
        };
        return (text, Color.FromArgb(dark ? (byte)42 : (byte)30, text.R, text.G, text.B));
    }

    private static void AddChip(MyListItem row, string text, (Color Text, Color Fill) tone, bool outline = true)
    {
        var chip = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(8, 0, 0, 0), IsHitTestVisible = false,
            Background = new SolidColorBrush(tone.Fill), BorderBrush = new SolidColorBrush(tone.Text), BorderThickness = new Thickness(outline ? 1 : 0),
            Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(tone.Text) } };
        row.Inlines.Add(new InlineUIContainer(chip) { BaselineAlignment = BaselineAlignment.Center });
    }

    // ---------- The new version's notes ----------

    private void BuildReleaseCard()
    {
        releaseCard = new MyCard { Title = "更新内容", Margin = new Thickness(0, 0, 0, 15), Visibility = Visibility.Collapsed };
        releaseCard.BorderChild = new UpdateAmbience { Circuits = false, Density = .5, Radius = 5,
            Ink = () => ModTheme.IsDarkTheme ? Color.FromRgb(226, 236, 255) : Color.FromRgb(26, 54, 104),
            Accent = () => ModTheme.IsDarkTheme ? Color.FromRgb(120, 178, 255) : Color.FromRgb(34, 108, 232),
            AllowsMotion = () => ModAnimation.AniControlEnabled == 0 && ModAnimation.AniSpeed < 200 && SystemParameters.ClientAreaAnimation };
        releaseMeta.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTextSecondary");
        releaseMore.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray3");
        var rule = new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5, HorizontalAlignment = HorizontalAlignment.Left, Opacity = .8 };
        rule.SetResourceReference(Shape.FillProperty, "ColorBrush3");
        var install = new MyButton { Text = "下载并更新", MinWidth = 140, Height = 35, Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(0, 0, 16, 0),
            ColorType = MyButton.ColorState.Highlight };
        install.Click += (_, _) => { if (LatestUpdateRelease is { } release) UpdateRelease(release); };
        var notes = new MyButton { Text = "查看完整更新说明", MinWidth = 140, Height = 35, Padding = new Thickness(13, 0, 13, 0) };
        notes.Click += (_, _) =>
        {
            if (LatestUpdateRelease is not { } release) return;
            ModMain.MyMsgBoxContent("点击“下载并更新”即可下载此版本并更新启动器。", release["tag_name"] + " 更新说明", () => new ReleaseNotesView(release["body"]?.ToString()));
        };
        var body = new StackPanel { Margin = new Thickness(25, 40, 25, 20), Children = {
            releaseMeta,
            new Grid { Children = { rule, releaseNotes } },
            releaseMore,
            new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0), Children = { install, notes } } } };
        releaseCard.Children.Add(body);
        if (CardLauncherUpdate.Parent is Panel page) page.Children.Insert(page.Children.IndexOf(CardLauncherUpdate) + 1, releaseCard);
    }

    private const int NotesShown = 8;

    private void RefreshReleaseCard()
    {
        if (releaseCard is null) return;
        JObject release = Loading.Visibility == Visibility.Visible ? null : LatestUpdateRelease;
        releaseCard.Visibility = release is null ? Visibility.Collapsed : Visibility.Visible;
        if (release is null) return;
        string tag = release["tag_name"]?.ToString() ?? "";
        bool preview = (bool?)release["prerelease"] == true;
        long size = (release["assets"] as JArray)?.OfType<JObject>()
            .Where(asset => asset["name"]?.ToString().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
            .Select(asset => (long?)asset["size"] ?? 0).DefaultIfEmpty(0).Max() ?? 0;
        string date = release["published_at"]?.ToString() is { Length: >= 10 } published ? " · " + published.Substring(0, 10) : "";
        releaseCard.Title = tag + " 更新内容";
        releaseMeta.Text = "新版本 · " + (preview ? "预发布版" : "正式版") + (size > 0 ? " · " + (size >= 1 << 20 ? $"{size / 1048576d:0.#} MB" : $"{Math.Max(1, size / 1024)} KB") : "") + date;
        releaseNotes.Children.Clear();
        List<(bool Bullet, string Text)> lines = NotesLines(release["body"]?.ToString() ?? "");
        foreach (var (bullet, text) in lines.Take(NotesShown))
        {
            var label = new TextBlock { Text = text, FontSize = bullet ? 13.5 : 13, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
            var line = new Grid { Margin = new Thickness(0, releaseNotes.Children.Count == 0 ? 0 : bullet ? 4 : 10, 0, 0) };
            if (bullet)
            {
                var dot = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
                dot.SetResourceReference(Shape.FillProperty, "ColorBrush3");
                line.Children.Add(dot);
                label.Margin = new Thickness(14, 0, 0, 0);
            }
            else { label.FontWeight = FontWeights.SemiBold; label.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTextSecondary"); }
            line.Children.Add(label);
            releaseNotes.Children.Add(line);
        }
        int more = lines.Count - NotesShown;
        releaseMore.Text = more > 0 ? $"还有 {more} 条，查看完整更新说明" : "";
        releaseMore.Visibility = more > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // The notes as plain lines: headings, quote and list marks removed, links reduced to their text; list items marked.
    private static List<(bool Bullet, string Text)> NotesLines(string markdown)
    {
        var lines = new List<(bool, string)>();
        foreach (string raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = Regex.Replace(raw.Trim(), @"^(#{1,6}\s*|[-*+]\s+|\d+\.\s+|>\s*)", "");
            line = Regex.Replace(line, @"\[(.*?)\]\(.*?\)", "$1");
            line = Regex.Replace(line, @"\*\*|__|`", "");
            if (line.Length == 0) continue;
            string start = raw.TrimStart();
            lines.Add((start.StartsWith("-") || start.StartsWith("*") || start.StartsWith("+") || Regex.IsMatch(start, @"^\d+\.\s"), line));
            if (lines.Count >= 40) break;
        }
        if (lines.Count == 0) lines.Add((false, "此版本没有附带更新说明。"));
        return lines;
    }

    private bool MatchesSearch(string tag, string name)
    {
        string query = TextSearchVersion.Text.Trim();
        if (query.Length > 1 && (query[0] == 'v' || query[0] == 'V') && char.IsDigit(query[1])) query = query.Substring(1);
        return (tag + " " + name).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static void MarkCurrentVersion(MyListItem row)
    {
        var (text, fill) = Tone(4);
        var green = new SolidColorBrush(text);
        var frame = new Border { Tag = "current-version-frame", BorderBrush = green, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 1, 0, 1), IsHitTestVisible = false, Opacity = .8 };
        Grid.SetColumnSpan(frame, 5); Grid.SetRowSpan(frame, 4); Panel.SetZIndex(frame, 1); row.Children.Add(frame);
        var badge = new Border { Tag = "current-version-badge", CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(fill), IsHitTestVisible = false,
            Child = new TextBlock { Text = "当前版本", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = green } };
        row.Inlines.InsertBefore(row.Inlines.LastInline, new InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
    }

    private void PrepareVersionRow(MyListItem row, int type)
    {
        row.Logo = ModBase.PathImage + "Branding/PCL-Blending.ico";
        // Reserve a 48 x 48 area inside the native row's logo margins.
        row.ColumnLogo.MinWidth = 55;
        if (row.PathLogo is Canvas canvas)
        {
            canvas.Background = new ImageBrush(ImgLauncher.Source) { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);
        }
        var label = new TextBlock { Text = type == 3 ? "开发版" : type == 2 ? "预发布版" : "正式版", FontSize = 11, FontWeight = FontWeights.SemiBold };
        var badge = new Border { Tag = "release-channel", Child = label, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(8, 0, 0, 0), IsHitTestVisible = false };
        if (type == 1) { label.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush3"); badge.SetResourceReference(Border.BackgroundProperty, "ColorBrush8"); }
        else
        {
            var (text, fill) = Tone(type);
            label.Foreground = new SolidColorBrush(text);
            badge.Background = new SolidColorBrush(fill);
        }
        row.Inlines.Add(new InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
    }
}
