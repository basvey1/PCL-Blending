// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PCLCS;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// 更多 → 日志 of the classic interface, opened as a detail page: the last game run (how it ended, when, and its files)
/// and the launcher's own logs, each exportable as a redacted zip, in classic cards and list rows.
/// Reads through <see cref="LogExportServices.Backend"/>, the same back end as the workbench page.
/// </summary>
internal sealed class ClassicLogsPage : MyPageRight
{
    internal const string Title = "日志";
    internal const string Glyph = "M2,0 H10 L14,4 V16 H2 Z M3.5,1.5 V14.5 H12.5 V5.2 H8.8 V1.5 Z M5,7.4 H11 V8.7 H5 Z M5,10.4 H11 V11.7 H5 Z M5,4.4 H7.4 V5.7 H5 Z";
    private const string FolderGlyph = "M1,3 H6 L8,5 H15 V14 H1 Z";

    private static ClassicLogsPage? _current;
    private readonly FormMain _owner;
    private readonly StackPanel _content = new() { Margin = new Thickness(25, 10, 25, 25) };
    private CancellationTokenSource? _reading;
    private bool _exporting;

    private ClassicLogsPage(FormMain owner)
    {
        _owner = owner;
        var scroll = new MyScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Child = scroll;
        PanScroll = "PanLogsScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        PageEntering += Reload;
        owner.Closed += (_, _) => { _reading?.Cancel(); if (ReferenceEquals(_current, this)) _current = null; };
    }

    internal static void Open(FormMain? owner)
    {
        if (owner is null) return;
        if (_current is null || !ReferenceEquals(_current._owner, owner)) _current = new ClassicLogsPage(owner);
        if (ReferenceEquals(owner.PageRight, _current)) { _current.Reload(); return; }
        owner.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.HelpDetail, Additional = new object[] { Title, _current } });
    }

    private async void Reload()
    {
        if (_exporting) return;
        _reading?.Cancel();
        var reading = _reading = new CancellationTokenSource();
        if (_content.Children.Count == 0) _content.Children.Add(Card("日志", Secondary("正在读取日志…", 13)));
        (GameRunInfo Game, LauncherLogInfo Launcher)? read = null;
        try
        {
            read = await Task.Run(() => {
                ILogExportBackend backend = LogExportServices.Backend;
                return (backend.ReadLastGameRun(), backend.ReadLauncherLogs());
            });
        }
        catch (Exception error) { Logger.Warn(error, "读取日志信息失败"); }
        if (reading.IsCancellationRequested || _exporting) return;
        _content.Children.Clear();
        if (read is not { } data) { _content.Children.Add(Card("日志", Secondary("无法读取日志信息。", 13))); return; }
        _content.Children.Add(GameCard(data.Game));
        _content.Children.Add(LauncherCard(data.Launcher));
    }

    // ---------- The last game run ----------

    private FrameworkElement GameCard(GameRunInfo run)
    {
        (int tone, string title, string glyph, bool filled) = run.Outcome switch {
            GameRunOutcome.Normal => (4, "正常关闭", "M5.5,12.5 L10,17 L18.5,7.5", false),
            GameRunOutcome.Crashed => (6, "游戏崩溃", "M7.5,7.5 L16.5,16.5 M16.5,7.5 L7.5,16.5", false),
            GameRunOutcome.Abnormal => (2, "非正常关闭", "M12,5.5 V13.5 M12,17.5 V17.7", false),
            GameRunOutcome.Running => (5, "正在运行", "M9,6.5 L17.5,12 L9,17.5 Z", true),
            _ => (0, "暂无记录", "M7,12 H17", false)
        };
        var (ink, fill) = Tone(tone);
        var body = new StackPanel();

        // The outcome: a tinted badge, the outcome in its colour, the instance, and the duration on the right.
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(fill),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, ink.R, ink.G, ink.B)), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath { Data = Geometry.Parse(glyph), Width = 24, Height = 24, Stroke = new SolidColorBrush(ink), StrokeThickness = 2.4,
                Fill = filled ? new SolidColorBrush(ink) : null, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        if (run.Outcome == GameRunOutcome.Running && ModAnimation.AniControlEnabled == 0 && SystemParameters.ClientAreaAnimation)
            badge.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .55, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        head.Children.Add(badge);
        var heading = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(ink) };
        string identity = run.Outcome == GameRunOutcome.None ? "启动一次游戏后，这里会记录它的结局与日志。" :
            string.Join(" · ", new[] { run.InstanceName, run.GameVersion }.Where(part => part.Length > 0));
        var instance = Secondary(identity, 12.5);
        instance.Margin = new Thickness(0, 3, 0, 0);
        var titles = new StackPanel { Margin = new Thickness(14, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { heading, instance } };
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        if (Duration(run) is { } span)
        {
            var chip = Chip(span, Tone(tone));
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 2);
            head.Children.Add(chip);
        }
        body.Children.Add(head);

        if (run.Outcome != GameRunOutcome.None)
        {
            body.Children.Add(new TextBlock { Text = run.Summary, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) });
            body.Children.Add(Timeline(run, ink));
        }
        if (run.Files.Count > 0) body.Children.Add(Files(run.Files));

        var export = Button("导出游戏日志", primary: true);
        export.IsEnabled = run.Outcome != GameRunOutcome.None && run.Files.Count > 0;
        var folder = Button("打开日志文件夹", primary: false);
        folder.IsEnabled = run.Outcome != GameRunOutcome.None;
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: true);
        var actions = Actions(export, folder);
        export.Click += (_, _) => Export(game: true, export, actions);
        body.Children.Add(actions);
        return Card("上一次游戏运行", body);
    }

    private static string? Duration(GameRunInfo run)
    {
        if (run.StartedAt is not { } start) return null;
        TimeSpan span = (run.EndedAt ?? (run.Outcome == GameRunOutcome.Running ? DateTime.Now : start)) - start;
        if (span <= TimeSpan.Zero) return null;
        return span.TotalMinutes < 1 ? $"运行 {Math.Max(1, (int)span.TotalSeconds)} 秒" :
            span.TotalHours < 1 ? $"运行 {(int)span.TotalMinutes} 分钟" : $"运行 {(int)span.TotalHours} 小时 {span.Minutes} 分钟";
    }

    // 启动 ●──────● 结束   退出码 n
    private FrameworkElement Timeline(GameRunInfo run, Color ink)
    {
        bool ended = run.Outcome != GameRunOutcome.Running;
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Stop("启动", run.StartedAt is { } start ? Stamp(start) : "未知", TextAlignment.Left));
        var line = new Grid { Height = 10, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var rule = new Rectangle { Height = 2, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Center, Opacity = ended ? .7 : .35 };
        rule.SetResourceReference(Shape.FillProperty, "ColorBrush3");
        line.Children.Add(rule);
        line.Children.Add(Dot(HorizontalAlignment.Left, null));
        if (ended) line.Children.Add(Dot(HorizontalAlignment.Right, ink));
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        var end = Stop(ended ? "结束" : "仍在运行", run.EndedAt is { } stop ? Stamp(stop) : ended ? "未记录" : "—", TextAlignment.Right);
        Grid.SetColumn(end, 2);
        grid.Children.Add(end);
        if (run.ExitCode is { } code)
        {
            var chip = Chip($"退出码 {code}", Tone(code == 0 ? 0 : 6));
            chip.Margin = new Thickness(12, 0, 0, 0);
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 3);
            grid.Children.Add(chip);
        }
        return grid;

        FrameworkElement Stop(string label, string time, TextAlignment align)
        {
            var caption = Secondary(label, 11.5);
            caption.TextAlignment = align;
            return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
                caption, new TextBlock { Text = time, FontSize = 13, FontWeight = FontWeights.SemiBold, TextAlignment = align } } };
        }

        static Ellipse Dot(HorizontalAlignment align, Color? color)
        {
            var dot = new Ellipse { Width = 9, Height = 9, HorizontalAlignment = align };
            if (color is { } fill) dot.Fill = new SolidColorBrush(fill);
            else dot.SetResourceReference(Shape.FillProperty, "ColorBrush3");
            return dot;
        }
    }

    // ---------- The launcher's logs ----------

    private FrameworkElement LauncherCard(LauncherLogInfo info)
    {
        var body = new StackPanel();
        var summary = new TextBlock { Text = info.Summary, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var hint = Secondary("反馈问题时请附上导出的压缩包。导出时会自动隐去登录令牌、密码与用户名等隐私信息。", 12.5);
        hint.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(summary);
        body.Children.Add(hint);
        if (info.Files.Count > 0) body.Children.Add(Files(info.Files));
        var export = Button("导出启动器日志", primary: true);
        export.IsEnabled = info.Files.Count > 0;
        var folder = Button("打开日志文件夹", primary: false);
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: false);
        var actions = Actions(export, folder);
        export.Click += (_, _) => Export(game: false, export, actions);
        body.Children.Add(actions);
        return Card("PCLLF 启动器日志", body);
    }

    // ---------- Shared pieces ----------

    private static MyCard Card(string title, UIElement body)
    {
        var card = new MyCard { Title = title, Margin = new Thickness(0, 0, 0, 15) };
        card.Children.Add(new Border { Margin = new Thickness(25, 40, 25, 20), Child = body });
        return card;
    }

    // Files as classic list rows; clicking one shows it in the file manager. Long lists fold after five.
    private FrameworkElement Files(IReadOnlyList<LogFileInfo> files)
    {
        var list = new StackPanel { Margin = new Thickness(-10, 12, -10, 0) };
        const int Folded = 5;
        foreach (LogFileInfo file in files.Take(Folded)) list.Children.Add(Row(file));
        if (files.Count > Folded)
        {
            var more = new MyListItem { Title = $"展开其余 {files.Count - Folded} 个文件", Logo = ModBase.Logo.IconButtonOpen, LogoScale = .8, Height = 36,
                Type = MyListItem.CheckType.Clickable, IsScaleAnimationEnabled = false };
            more.Click += (_, _) => {
                list.Children.Remove(more);
                foreach (LogFileInfo file in files.Skip(Folded)) list.Children.Add(Row(file));
            };
            list.Children.Add(more);
        }
        return list;

        MyListItem Row(LogFileInfo file)
        {
            var row = new MyListItem { Title = file.Name, Info = $"{file.Kind} · {Size(file.Size)} · {Stamp(file.Modified)}", Logo = Glyph, LogoScale = .8,
                Height = 42, Type = MyListItem.CheckType.Clickable, IsScaleAnimationEnabled = false, ToolTip = "在文件夹中显示：" + file.FullPath };
            row.Click += (_, _) => Reveal(file.FullPath);
            return row;
        }
    }

    private static MyButton Button(string text, bool primary) => new() {
        Text = text, MinWidth = 140, Height = 35, Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(0, 0, 16, 0),
        ColorType = primary ? MyButton.ColorState.Highlight : MyButton.ColorState.Normal
    };

    private static WrapPanel Actions(params MyButton[] buttons)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (MyButton button in buttons) panel.Children.Add(button);
        return panel;
    }

    private static TextBlock Secondary(string text, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushTextSecondary");
        return block;
    }

    private static Border Chip(string text, (Color Text, Color Fill) tone) => new() {
        CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Background = new SolidColorBrush(tone.Fill),
        BorderBrush = new SolidColorBrush(Color.FromArgb(110, tone.Text.R, tone.Text.G, tone.Text.B)), BorderThickness = new Thickness(1),
        Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(tone.Text) }
    };

    // Theme-aware tones (as on the update page): 0 neutral, 2 amber, 4 green, 5 blue, 6 red.
    private static (Color Text, Color Fill) Tone(int kind)
    {
        bool dark = ModTheme.IsDarkTheme;
        Color text = kind switch {
            2 => dark ? Color.FromRgb(255, 196, 112) : Color.FromRgb(171, 101, 8),
            4 => dark ? Color.FromRgb(112, 214, 152) : Color.FromRgb(31, 132, 78),
            5 => dark ? Color.FromRgb(122, 178, 255) : Color.FromRgb(30, 104, 226),
            6 => dark ? Color.FromRgb(255, 134, 124) : Color.FromRgb(196, 58, 48),
            _ => dark ? Color.FromRgb(170, 180, 196) : Color.FromRgb(96, 106, 122)
        };
        return (text, Color.FromArgb(dark ? (byte)42 : (byte)30, text.R, text.G, text.B));
    }

    private static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B" :
        bytes < 1024 * 1024 ? $"{bytes / 1024d:0.#} KB" :
        bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024:0.#} MB" : $"{bytes / 1024d / 1024 / 1024:0.##} GB";

    private static string Stamp(DateTime time) =>
        time.Date == DateTime.Today ? $"今天 {time:HH:mm}" :
        time.Date == DateTime.Today.AddDays(-1) ? $"昨天 {time:HH:mm}" :
        time.Year == DateTime.Now.Year ? $"{time:M月d日 HH:mm}" : $"{time:yyyy年M月d日 HH:mm}";

    private static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) { Logger.Warn(error, "无法在文件夹中显示日志文件"); }
    }

    // ---------- Export ----------

    private async void Export(bool game, MyButton button, WrapPanel actions)
    {
        if (_exporting) return;
        ILogExportBackend backend = LogExportServices.Backend;
        string? path;
        try
        {
            path = MeloongCore.Wpf.Dialogs.SaveFile(game ? "导出游戏日志" : "导出启动器日志", backend.SuggestFileName(game),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), new[] { ("zip", "压缩包") });
        }
        catch (Exception error) { Logger.Warn(error, "无法打开保存对话框"); return; }
        if (path is null) return;

        _exporting = true;
        string label = button.Text;
        button.IsEnabled = false;
        button.Text = "正在导出…";
        foreach (var old in actions.Children.OfType<MyButton>().Where(item => Equals(item.Tag, "reveal")).ToList()) actions.Children.Remove(old);
        LogExportResult result;
        try { result = await (game ? backend.ExportLastGameLogsAsync(path, CancellationToken.None) : backend.ExportLauncherLogsAsync(path, CancellationToken.None)); }
        catch (Exception error)
        {
            Logger.Warn(error, "导出日志失败");
            result = new LogExportResult(false, "导出失败，请查看启动器日志了解原因。", null);
        }
        finally
        {
            _exporting = false;
            button.Text = label;
            button.IsEnabled = true;
        }
        ModMain.Hint(result.Message, result.Success ? ModMain.HintType.Green : ModMain.HintType.Red);
        if (result.Success && result.FilePath is { } file && File.Exists(file))
        {
            var reveal = Button("在文件夹中显示", primary: false);
            reveal.Tag = "reveal";
            reveal.Click += (_, _) => Reveal(file);
            actions.Children.Add(reveal);
        }
    }
}
