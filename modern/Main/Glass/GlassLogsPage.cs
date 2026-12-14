// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// 更多 → 日志 of the workbench: the last game run (how it ended, its timeline and files) and the launcher's own logs,
/// each exportable as a redacted zip. Reads through <see cref="LogExportServices.Backend"/>.
/// </summary>
internal sealed class GlassLogsPage : ContentControl
{
    private const string DocumentGlyph = "M7,3 H14 L19,8 V21 H7 Z M14,3 V8 H19 M10,12 H16 M10,15.5 H16 M10,19 H13.5";
    private const string GameGlyph = "M4,9 H20 V18 H4 Z M8,11.5 V15.5 M6,13.5 H10 M15,12.5 V12.6 M17,14.5 V14.6";

    private readonly GlassPageResources _resources;
    private readonly StackPanel _stack;
    private CancellationTokenSource? _reading;
    private bool _exporting;
    internal ScrollViewer Scroll { get; }

    internal GlassLogsPage()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        _stack = new StackPanel { Margin = new Thickness(0, 10, 0, 10) };
        Scroll = new ScrollViewer { Content = _stack, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly };
        SmoothScroll.SetIsEnabled(Scroll, true);
        Content = new ScrollEdgeFade(Scroll);
        Loaded += (_, _) => _resources.ApplyPalette();
    }

    internal void Open()
    {
        _resources.ApplyPalette();
        Scroll.ScrollToTop();
        Reload();
    }

    /// <summary>Reads both sources again (off the UI thread) and rebuilds the cards; an export in progress is kept.</summary>
    internal async void Reload()
    {
        if (_exporting) return;
        _reading?.Cancel();
        var reading = _reading = new CancellationTokenSource();
        if (_stack.Children.Count == 0) _stack.Children.Add(GlassPageResources.Card(Busy("正在读取日志…"), GlassPageLayout.CardRole.Content));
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
        _stack.Children.Clear();
        if (read is not { } data)
        {
            _stack.Children.Add(GlassPageResources.Card(_resources.Note("无法读取日志信息。", 13), GlassPageLayout.CardRole.Content));
            return;
        }
        var cards = new FrameworkElement[] { GameCard(data.Game), LauncherCard(data.Launcher) };
        for (int i = 0; i < cards.Length; i++)
        {
            _stack.Children.Add(cards[i]);
            Rise(cards[i], i * 70);
        }
    }

    // ---- the last game run ----

    private FrameworkElement GameCard(GameRunInfo run)
    {
        (Color tone, string title, string glyph, bool filled) = run.Outcome switch {
            GameRunOutcome.Normal => (Color.FromRgb(63, 185, 80), "正常关闭", "M6.5,12.5 L10.5,16.5 L17.5,8.5", false),
            GameRunOutcome.Crashed => (Color.FromRgb(240, 82, 79), "游戏崩溃", "M8,8 L16,16 M16,8 L8,16", false),
            GameRunOutcome.Abnormal => (Color.FromRgb(227, 163, 59), "非正常关闭", "M12,6.5 V13.5 M12,17.2 V17.4", false),
            GameRunOutcome.Running => (Color.FromRgb(76, 155, 240), "正在运行", "M9.5,7.5 L17,12 L9.5,16.5 Z", true),
            _ => (Color.FromRgb(140, 140, 140), "暂无记录", "M7.5,12 H16.5", false)
        };
        var body = new StackPanel();

        // Head: the outcome disc, the outcome, the instance and the duration.
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(OutcomeDisc(tone, glyph, filled, pulse: run.Outcome == GameRunOutcome.Running));
        var eyebrow = _resources.Note("上一次游戏运行", 12);
        var heading = _resources.Text(title);
        heading.FontSize = 20;
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new Thickness(0, 1, 0, 1);
        string identity = run.Outcome == GameRunOutcome.None ? "启动一次游戏后，这里会记录它的结局与日志。" :
            string.Join(" · ", new[] { run.InstanceName, run.GameVersion }.Where(part => part.Length > 0));
        var instance = _resources.Note(identity, 12.5);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0), Children = { eyebrow, heading, instance } };
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        if (Duration(run) is { } span)
        {
            var duration = Chip(span, tone);
            duration.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(duration, 2);
            head.Children.Add(duration);
        }
        body.Children.Add(head);

        if (run.Outcome != GameRunOutcome.None)
        {
            var summary = _resources.Text(run.Summary);
            summary.FontSize = 13;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.Margin = new Thickness(0, 16, 0, 0);
            body.Children.Add(summary);
            body.Children.Add(Timeline(run, tone));
        }
        if (run.Files.Count > 0) body.Children.Add(FileList(run.Files));

        var status = new ContentControl { Focusable = false };
        var export = Action("导出游戏日志", primary: true);
        export.IsEnabled = run.Outcome != GameRunOutcome.None && run.Files.Count > 0;
        export.Click += (_, _) => Export(game: true, export, status);
        var folder = Action("打开日志文件夹", primary: false);
        folder.IsEnabled = run.Outcome != GameRunOutcome.None;
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: true);
        body.Children.Add(Actions(export, folder));
        body.Children.Add(status);
        return GlassPageResources.Card(body, GlassPageLayout.CardRole.Content);
    }

    private static string? Duration(GameRunInfo run)
    {
        if (run.StartedAt is not { } start) return null;
        TimeSpan span = (run.EndedAt ?? (run.Outcome == GameRunOutcome.Running ? DateTime.Now : start)) - start;
        if (span <= TimeSpan.Zero) return null;
        return span.TotalMinutes < 1 ? $"{Math.Max(1, (int)span.TotalSeconds)} 秒" :
            span.TotalHours < 1 ? $"{(int)span.TotalMinutes} 分钟" :
            $"{(int)span.TotalHours} 小时 {span.Minutes} 分钟";
    }

    private FrameworkElement OutcomeDisc(Color tone, string glyph, bool filled, bool pulse)
    {
        var halo = new Ellipse { Width = 58, Height = 58, Fill = new SolidColorBrush(Color.FromArgb(46, tone.R, tone.G, tone.B)),
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform(1, 1) };
        var disc = new Ellipse { Width = 44, Height = 44, Fill = new LinearGradientBrush(Lighten(tone, .18), tone, 50) };
        var mark = new WpfPath {
            Data = Geometry.Parse(glyph), Stretch = Stretch.None, Width = 24, Height = 24,
            Stroke = Brushes.White, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, Fill = filled ? Brushes.White : null,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var host = new Grid { Width = 58, Height = 58, VerticalAlignment = VerticalAlignment.Center, Children = { halo, disc, mark } };
        if (pulse && MotionPreferences.AllowsAnimation)
        {
            var breathe = new DoubleAnimation(1, 1.22, TimeSpan.FromSeconds(1.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            ((ScaleTransform)halo.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
            ((ScaleTransform)halo.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, breathe);
            halo.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .35, TimeSpan.FromSeconds(1.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
        return host;
    }

    // 启动 ●────────● 结束, with the exit code at the end.
    private FrameworkElement Timeline(GameRunInfo run, Color tone)
    {
        var grid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Stop("启动", run.StartedAt is { } start ? Stamp(start) : "未知", HorizontalAlignment.Left));

        bool ended = run.Outcome != GameRunOutcome.Running;
        var line = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0), Height = 10 };
        var rail = new Border { Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush(Color.FromArgb(150, tone.R, tone.G, tone.B), Color.FromArgb(ended ? (byte)150 : (byte)20, tone.R, tone.G, tone.B), 0) };
        line.Children.Add(rail);
        line.Children.Add(Dot(tone, HorizontalAlignment.Left));
        if (ended) line.Children.Add(Dot(tone, HorizontalAlignment.Right));
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);

        var end = Stop(ended ? "结束" : "仍在运行", run.EndedAt is { } stop ? Stamp(stop) : ended ? "未记录" : "—", HorizontalAlignment.Right);
        Grid.SetColumn(end, 2);
        grid.Children.Add(end);
        if (run.ExitCode is { } code)
        {
            var exit = Chip($"退出码 {code}", code == 0 ? (Color?)null : tone);
            exit.Margin = new Thickness(14, 0, 0, 0);
            exit.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(exit, 3);
            grid.Children.Add(exit);
        }
        return grid;

        FrameworkElement Stop(string label, string time, HorizontalAlignment align)
        {
            var caption = _resources.Note(label, 11);
            var value = _resources.Text(time);
            value.FontSize = 13;
            value.FontWeight = FontWeights.SemiBold;
            caption.TextAlignment = value.TextAlignment = align == HorizontalAlignment.Left ? TextAlignment.Left : TextAlignment.Right;
            return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { caption, value } };
        }

        static Ellipse Dot(Color tone, HorizontalAlignment align) => new() {
            Width = 10, Height = 10, Fill = new SolidColorBrush(tone), HorizontalAlignment = align,
            Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), StrokeThickness = 1.5
        };
    }

    private static string Stamp(DateTime time) =>
        time.Date == DateTime.Today ? $"今天 {time:HH:mm}" :
        time.Date == DateTime.Today.AddDays(-1) ? $"昨天 {time:HH:mm}" :
        time.Year == DateTime.Now.Year ? $"{time:M月d日 HH:mm}" : $"{time:yyyy年M月d日 HH:mm}";

    // ---- the launcher's logs ----

    private FrameworkElement LauncherCard(LauncherLogInfo info)
    {
        var body = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(Tile(DocumentGlyph));
        var heading = _resources.Text("PCLLF 启动器日志");
        heading.FontSize = 16;
        heading.FontWeight = FontWeights.SemiBold;
        var summary = _resources.Note(info.Summary, 12.5);
        summary.Margin = new Thickness(0, 3, 0, 0);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { heading, summary } };
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        body.Children.Add(head);

        var hint = _resources.Note("反馈问题时请附上导出的压缩包。导出时会自动隐去登录令牌、密码与用户名等隐私信息。", 12);
        hint.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(hint);
        if (info.Files.Count > 0) body.Children.Add(FileList(info.Files));

        var status = new ContentControl { Focusable = false };
        var export = Action("导出启动器日志", primary: true);
        export.IsEnabled = info.Files.Count > 0;
        export.Click += (_, _) => Export(game: false, export, status);
        var folder = Action("打开日志文件夹", primary: false);
        folder.Click += (_, _) => LogExportServices.Backend.OpenLogFolder(game: false);
        body.Children.Add(Actions(export, folder));
        body.Children.Add(status);
        return GlassPageResources.Card(body, GlassPageLayout.CardRole.Content);
    }

    private FrameworkElement Tile(string glyph)
    {
        var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center };
        tile.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        tile.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        var mark = new WpfPath { Data = Geometry.Parse(glyph), Width = 24, Height = 24, Stretch = Stretch.None, StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        mark.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        tile.Child = mark;
        return tile;
    }

    // ---- shared pieces ----

    // The files an export would take: kind, name, size and time. Long lists fold after five rows.
    private FrameworkElement FileList(IReadOnlyList<LogFileInfo> files)
    {
        var list = new Border { Margin = new Thickness(0, 16, 0, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Padding = new Thickness(4) };
        list.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        list.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        var rows = new StackPanel();
        list.Child = rows;
        const int Folded = 5;
        for (int i = 0; i < files.Count && i < Folded; i++) rows.Children.Add(FileRow(files[i]));
        if (files.Count > Folded)
        {
            var more = new Button { Content = $"展开其余 {files.Count - Folded} 个文件", Style = _resources.Style("GlassPresentationButton"),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 4, 0, 4) };
            more.Click += (_, _) => {
                rows.Children.Remove(more);
                for (int i = Folded; i < files.Count; i++) { var row = FileRow(files[i]); rows.Children.Add(row); Rise(row, (i - Folded) * 25); }
            };
            rows.Children.Add(more);
        }
        return list;
    }

    private FrameworkElement FileRow(LogFileInfo file)
    {
        var row = new Grid { Margin = new Thickness(8, 6, 10, 6), ToolTip = file.FullPath };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var kind = Chip(file.Kind, KindTone(file.Kind));
        kind.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(kind);
        var name = _resources.Text(file.Name);
        name.FontSize = 13;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(6, 0, 12, 0);
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        var meta = _resources.Note($"{Size(file.Size)} · {Stamp(file.Modified)}", 12);
        meta.TextWrapping = TextWrapping.NoWrap;
        meta.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(meta, 2);
        row.Children.Add(meta);
        return row;
    }

    private static Color? KindTone(string kind) =>
        kind.Contains("崩溃") || kind.Contains("错误") ? Color.FromRgb(240, 82, 79) :
        kind.Contains("脚本") ? Color.FromRgb(227, 163, 59) :
        kind.Contains("本次") ? Color.FromRgb(76, 155, 240) : null;

    internal static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B" :
        bytes < 1024 * 1024 ? $"{bytes / 1024d:0.#} KB" :
        bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024:0.#} MB" : $"{bytes / 1024d / 1024 / 1024:0.##} GB";

    // A small rounded label; tinted when a tone is given, else neutral.
    private Border Chip(string text, Color? tone)
    {
        var label = new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2.5, 8, 3), BorderThickness = new Thickness(1), Child = label };
        if (tone is { } color)
        {
            chip.Background = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B));
            chip.BorderBrush = new SolidColorBrush(Color.FromArgb(90, color.R, color.G, color.B));
            label.Foreground = new SolidColorBrush(color);
            label.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            chip.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover");
            chip.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
            label.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        }
        return chip;
    }

    private Button Action(string text, bool primary) => new() {
        Content = text, Style = _resources.Style(primary ? "GlassPresentationAccentButton" : "GlassPresentationButton"),
        Margin = new Thickness(0, 0, 8, 0), MinWidth = 104
    };

    private static FrameworkElement Actions(params Button[] buttons)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (Button button in buttons) panel.Children.Add(button);
        return panel;
    }

    private FrameworkElement Busy(string text)
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        dot.SetResourceReference(Shape.FillProperty, "GlassPresentationText");
        if (MotionPreferences.AllowsAnimation)
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .2, TimeSpan.FromSeconds(.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, _resources.Note(text, 13) } };
    }

    // ---- export ----

    private async void Export(bool game, Button button, ContentControl status)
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
        object label = button.Content;
        button.IsEnabled = false;
        button.Content = "正在导出…";
        status.Content = Status(Busy("正在收集并打包日志…"));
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
            button.Content = label;
            button.IsEnabled = true;
        }
        status.Content = Status(Outcome(result));
        Rise((FrameworkElement)status.Content, 0);
    }

    private static FrameworkElement Status(UIElement child) => new Border { Margin = new Thickness(0, 12, 0, 0), Child = child };

    private FrameworkElement Outcome(LogExportResult result)
    {
        Color tone = result.Success ? Color.FromRgb(63, 185, 80) : Color.FromRgb(240, 82, 79);
        var bar = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 8, 8),
            Background = new SolidColorBrush(Color.FromArgb(30, tone.R, tone.G, tone.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, tone.R, tone.G, tone.B)) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mark = new WpfPath { Data = Geometry.Parse(result.Success ? "M3,8.5 L6.5,12 L13,4.5" : "M4,4 L12,12 M12,4 L4,12"),
            Width = 16, Height = 16, Stroke = new SolidColorBrush(tone), StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(mark);
        var text = _resources.Text(result.Message);
        text.FontSize = 13;
        text.TextWrapping = TextWrapping.Wrap;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(10, 0, 10, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (result.Success && result.FilePath is { } file && File.Exists(file))
        {
            var reveal = new Button { Content = "在文件夹中显示", Style = _resources.Style("GlassPresentationButton") };
            reveal.Click += (_, _) => {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true })?.Dispose(); }
                catch (Exception error) { Logger.Warn(error, "无法在文件夹中显示导出的日志"); }
            };
            Grid.SetColumn(reveal, 2);
            grid.Children.Add(reveal);
        }
        bar.Child = grid;
        return bar;
    }

    // ---- motion ----

    private static void Rise(FrameworkElement element, int delayMs)
    {
        if (!MotionPreferences.AllowsAnimation) return;
        var shift = new TranslateTransform(0, 14);
        element.RenderTransform = shift;
        element.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(340)) { BeginTime = begin, EasingFunction = ease });
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = begin, EasingFunction = ease });
    }

    private static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)(color.R + (255 - color.R) * amount), (byte)(color.G + (255 - color.G) * amount), (byte)(color.B + (255 - color.B) * amount));
}
