// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using PCLCS;

namespace PCL;

internal enum LaunchLogGameState { Starting, Running, Exited, NotStarted }

/// <summary>
/// The live Minecraft log in a window of its own, beside the launcher. This part reads and shows the log, samples the
/// game's resource use and carries the actions (wrap, copy, show the launcher, end the game); each shell
/// (MinecraftLaunchLogWindow.Modern / .Classic) dresses it in its own look.
/// </summary>
internal sealed partial class MinecraftLaunchLogWindow : Window
{
    // Characters and lines kept on screen; beyond either, the oldest third goes.
    private const int DisplayLimit = 384 * 1024;
    private const int LineLimit = 6000;
    private const string WrapSetting = "LaunchLogWrap";
    private const string AutoScrollSetting = "LaunchLogAutoScroll";
    private readonly MinecraftLaunchLog _log = new(recordForExport: true);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
    // Every line kept (bounded) and, in the list, those the filter lets through.
    private readonly List<LaunchLogLine> _all = new();
    private ObservableCollection<LaunchLogLine> _lines = new();
    private readonly int[] _kindCounts = new int[5];
    private LaunchLogKind _shownKinds = LaunchLogKind.All, _lastGameKind = LaunchLogKind.Info;
    private readonly ListBox _output;
    private const string ExportLabel = "导出运行栈";
    private const string ExportTip = "保存本次启动和游戏输出。运行时尝试采集 JVM 线程栈，退出后保留最近一次成功采集的快照。";
    private FrameworkElement _exportButton = null!;
    private Action<string> _setExportText = null!;
    private readonly LaunchLogPalette _palette = new();
    private readonly FormMain _launcher;
    private readonly string _instance;
    private readonly UsageMeter _cpuMeter = new("CPU"), _gpuMeter = new("GPU"), _memoryMeter = new("内存");
    private GameResourceMonitor? _monitor;
    private DispatcherTimer? _stopDisarm, _copiedReset, _entranceDone;
    private DateTime? _runningSince;
    private LaunchLogGameState _state = LaunchLogGameState.Starting;
    private int _displayedCharacters;
    private bool _closed, _wrap, _stopArmed, _autoScroll;

    internal static MinecraftLaunchLog? Open(string instance)
    {
        if (!Settings.Get<bool>("LaunchShowLog") || ModMain.FrmMain is not { } launcher) return null;
        var window = new MinecraftLaunchLogWindow(launcher, instance);
        try { window.ShowForLaunch(); }
        catch { window.Close(); throw; }
        return window._log;
    }

    internal MinecraftLaunchLogWindow(FormMain launcher, string instance)
    {
        _launcher = launcher;
        _instance = instance;
        Title = "Minecraft 启动日志 · " + instance;
        Width = 980;
        Height = 620;
        MinWidth = 720;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            CaptionHeight = 48, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0)
        });
        StateChanged += (_, _) => Padding = WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        _wrap = ReadOption(WrapSetting, false);
        _autoScroll = ReadOption(AutoScrollSetting, true);
        _output = CreateOutput();
        Content = BuildContent();
        SetWrap(_wrap, save: false);
        ShowGameState(_state, null);
        _log.Write("正在启动 " + instance + " …");
        _timer.Tick += ReadOutput;
        Loaded += (_, _) => {
            PlayEntrance();
            // A non-owned window stays available when the launcher hides or minimizes after launch.
            launcher.Closed += OnLauncherClosed;
            _monitor ??= new GameResourceMonitor(() => _log.GameProcessIds,
                sample => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => OnSample(sample)));
            StateChanged += (_, _) => UpdateSampling();
            UpdateSampling();
        };
    }

    // The log stays independent when the launcher hides. An owned WPF window would always be above it.
    private void ShowForLaunch()
    {
        var launcher = new WindowInteropHelper(_launcher).Handle;
        var area = System.Windows.Forms.Screen.FromHandle(launcher).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(_launcher);
        ShowBehindLauncher(launcher, new Int32Rect(area.X, area.Y, area.Width, area.Height), dpi);
    }

    private void ShowBehindLauncher(nint launcher, Int32Rect work, DpiScale dpi)
    {
        var bounds = LogBounds(work, dpi);
        MinWidth = Math.Min(MinWidth, bounds.Width / dpi.DpiScaleX);
        MinHeight = Math.Min(MinHeight, bounds.Height / dpi.DpiScaleY);
        Width = bounds.Width / dpi.DpiScaleX;
        Height = bounds.Height / dpi.DpiScaleY;
        // Resolve the launcher's blur companions before the log can create its own.
        nint after = _launcher.Topmost ? -2 : BehindLauncher(launcher);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        const uint noActivate = 0x0010, noOwnerOrder = 0x0200, noZOrder = 0x0004;
        SetWindowPos(handle, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, noActivate | noOwnerOrder | noZOrder);
        Show();
        // Show can change the z-order. Apply it once, after the handle has moved to the intended DPI.
        if (SetWindowPos(handle, after, bounds.X, bounds.Y, bounds.Width, bounds.Height, noActivate | noOwnerOrder) == 0)
            MeloongCore.Logger.Warn(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()), "定位游戏日志窗口失败");
    }

    private static Int32Rect LogBounds(Int32Rect work, DpiScale dpi)
    {
        int marginX = Math.Max(0, Math.Min((int)Math.Round(16 * dpi.DpiScaleX), (work.Width - (int)Math.Ceiling(720 * dpi.DpiScaleX)) / 2));
        int marginY = Math.Max(0, Math.Min((int)Math.Round(16 * dpi.DpiScaleY), (work.Height - (int)Math.Ceiling(400 * dpi.DpiScaleY)) / 2));
        int width = Math.Min((int)Math.Round(980 * dpi.DpiScaleX), work.Width - 2 * marginX);
        int height = Math.Min((int)Math.Round(620 * dpi.DpiScaleY), work.Height - 2 * marginY);
        return new Int32Rect(work.X + work.Width - width - marginX, work.Y + work.Height - height - marginY, width, height);
    }

    private static unsafe nint BehindLauncher(nint launcher)
    {
        // Keep the desktop blur companion(s) between the launcher and the new window.
        char* name = stackalloc char[80];
        nint after = launcher;
        for (int i = 0; i < 32; i++) {
            nint next = GetWindow(after, 2); // GW_HWNDNEXT
            if (next == 0) break;
            int length = GetClassName(next, name, 80);
            if (!new ReadOnlySpan<char>(name, length).StartsWith("PCLLF.Glass.", StringComparison.Ordinal)) break;
            after = next;
        }
        return after;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint hwnd, char* name, int capacity);

    private FrameworkElement BuildMeters(Func<UsageMeter, FrameworkElement> build)
    {
        var strip = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Center };
        foreach (var meter in new[] { _cpuMeter, _gpuMeter, _memoryMeter }) strip.Children.Add(build(meter));
        return strip;
    }

    private void UpdateSampling()
    {
        if (_closed) return;
        bool paused = WindowState == WindowState.Minimized;
        _monitor?.SetPaused(paused);
        if (paused) _timer.Stop();
        else if (!_log.IsComplete && !_reading) _timer.Start();
    }

    // ---------- Output ----------

    private ListBox CreateOutput()
    {
        var list = new ListBox {
            Name = "GameOutput", ItemsSource = _lines,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6, 8, 4, 8),
            FontFamily = LaunchLogLineView.LogFont, FontSize = LaunchLogLineView.LogFontSize,
            FocusVisualStyle = null, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OutputScrolled));
        TextOptions.SetTextFormattingMode(list, TextFormattingMode.Display);
        LaunchLogLineView.SetPalette(list, _palette);
        System.Windows.Automation.AutomationProperties.SetName(list, "Minecraft 实时日志");
        list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(LaunchLogLineView)) };
        EnableTextSelection(list);
        return list;
    }

    /// <summary>Lines are a row each: hover and selection tint them with the shell's brushes.</summary>
    private Style LineStyle(string hoverKey, string selectedKey, double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Row");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.PaddingProperty, new Thickness(8, 1, 8, 1));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(hoverKey), "Row"));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(selectedKey), "Row"));
        template.Triggers.Add(hover);
        template.Triggers.Add(selected);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        return style;
    }

    private ScrollViewer? Scroller() =>
        VisualTreeHelper.GetChildrenCount(_output) > 0 && VisualTreeHelper.GetChild(_output, 0) is Border { Child: ScrollViewer scroller } ? scroller : FindScroller(_output);

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is ScrollViewer scroller) return scroller;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    private bool _reading;
    private bool _atTail = true;
    private DispatcherOperation? _tailRefresh;
    private int _tailRetries;
    private bool CanFollow => _autoScroll && _atTail && !_dragging && _selection.IsEmpty;

    private void OutputScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (_closed || e.OriginalSource is not ScrollViewer scroll || !ReferenceEquals(Scroller(), scroll)) return;
        if (scroll.VerticalOffset >= scroll.ScrollableHeight - .5) {
            _atTail = true;
            return;
        }
        bool resized = e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0;
        // A wrapped row can grow during a second layout pass, after ScrollToBottom has run.
        // Only a scroll away from the tail should suspend following.
        // VirtualizingStackPanel can change its extent estimate during the same event as a
        // user scroll. Track the distance from the end, not just the absolute offset.
        double gapChange = e.ExtentHeightChange - e.ViewportHeightChange - e.VerticalChange;
        if (!resized && e.VerticalChange != 0 && gapChange > .5 && _tailRefresh is null)
            _atTail = false;
        if (!_wrap || !CanFollow) return;
        if (resized) _tailRetries = 3;
        if ((resized || e.ExtentHeightChange != 0) && _tailRetries > 0 && _tailRefresh is null) {
            _tailRetries--;
            QueueTail();
        }
    }

    private void QueueTail()
    {
        if (_tailRefresh is not null || _closed) return;
        _tailRefresh = Dispatcher.InvokeAsync(() => {
            _tailRefresh = null;
            if (!_closed && CanFollow) Scroller()?.ScrollToBottom();
        }, DispatcherPriority.Loaded);
    }

    private void FollowTail()
    {
        _atTail = true;
        _tailRetries = 3;
        if (_wrap) QueueTail();
        else Scroller()?.ScrollToBottom();
    }

    private async void ReadOutput(object? sender, EventArgs args)
    {
        if (_closed || WindowState == WindowState.Minimized) return;
        if (!_log.HasOutput) {
            if (_log.IsComplete) _timer.Stop();
            return;
        }
        _timer.Stop();
        _reading = true;
        try {
            // Reading, redacting and splitting into coloured parts all happen off the UI thread.
            LaunchLogKind last = _lastGameKind;
            (LaunchLogLine[] batch, LaunchLogKind next) = await Task.Run(() => {
                LaunchLogKind kind = last;
                LaunchLogLine[] parsed = LaunchLogParser.ParseBatch(_log.ReadBatch(), ref kind);
                return (parsed, kind);
            });
            if (_closed) return;
            _lastGameKind = next;
            Append(batch);
        }
        catch (Exception error) {
            MeloongCore.Logger.Warn(error, "刷新 Minecraft 启动日志窗口失败");
            if (!_closed) Close();
        }
        finally {
            _reading = false;
            if (!_closed && WindowState != WindowState.Minimized && !_log.IsComplete) _timer.Start();
        }
    }

    private void Append(IReadOnlyList<LaunchLogLine> batch)
    {
        if (batch.Count == 0) return;
        ScrollViewer? scroller = Scroller();
        // Follow new output while the newest line is in view; reading further up keeps the place.
        double offset = scroller?.VerticalOffset ?? 0;
        bool atTail = scroller is null || offset >= scroller.ScrollableHeight - .5;
        bool follow = _autoScroll && (_wrap ? _atTail : atTail) && !_dragging && _selection.IsEmpty;
        long entrance = EntranceAllowed() && WindowState != WindowState.Minimized ? Environment.TickCount64 : 0;
        foreach (LaunchLogLine line in batch) {
            line.Sequence = ++_sequence;
            _all.Add(line);
            _kindCounts[KindIndex(line.Kind)]++;
            _displayedCharacters += line.Text.Length + 1;
            if ((line.Kind & _shownKinds) != 0) line.ArrivedAt = entrance;
        }
        // Rebuild once for a burst at the tail. Keep incremental notifications while reading or selecting text,
        // since replacing ItemsSource would lose the selection and horizontal position.
        bool trim = _all.Count > LineLimit || _displayedCharacters > DisplayLimit;
        bool replaceTail = (trim || batch.Count >= 128) && follow && scroller?.HorizontalOffset == 0;
        if (!replaceTail) {
            foreach (LaunchLogLine line in batch)
                if ((line.Kind & _shownKinds) != 0) _lines.Add(line);
        }
        if (trim) {
            int remove = 0, characters = _displayedCharacters;
            while (remove < _all.Count - 1 && (_all.Count - remove > LineLimit * 2 / 3 || characters > DisplayLimit * 2 / 3)) {
                characters -= _all[remove].Text.Length + 1;
                remove++;
            }
            int shownRemoved = 0;
            for (int index = 0; index < remove; index++) {
                LaunchLogLine line = _all[index];
                _displayedCharacters -= line.Text.Length + 1;
                _kindCounts[KindIndex(line.Kind)]--;
                // The list keeps the log's order, so the lines it loses are at its start.
                if (!replaceTail && _lines.Count > 0 && ReferenceEquals(_lines[0], line)) {
                    _lines.RemoveAt(0);
                    shownRemoved++;
                }
            }
            _all.RemoveRange(0, remove);
            TrimSelection();
            // Reading older lines: stay on the same line although the ones above it are gone.
            if (!_wrap) offset = Math.Max(0, offset - shownRemoved);
        }
        if (replaceTail) RebuildVisibleLines();
        ShowKindCounts();
        if (follow) FollowTail();
        else if (atTail || trim && !_wrap) scroller?.ScrollToVerticalOffset(offset);
    }

    /// <summary>The text on screen (for copying all and for checks).</summary>
    internal string DisplayedText => string.Join("\n", _lines.Select(line => line.Text));

    // ---------- Filter ----------

    private static readonly LaunchLogKind[] Kinds = [LaunchLogKind.Info, LaunchLogKind.Warn, LaunchLogKind.Error, LaunchLogKind.Debug, LaunchLogKind.Launcher];

    private static int KindIndex(LaunchLogKind kind) => kind switch {
        LaunchLogKind.Warn => 1, LaunchLogKind.Error => 2, LaunchLogKind.Debug => 3, LaunchLogKind.Launcher => 4, _ => 0
    };

    private static string KindName(LaunchLogKind kind) => kind switch {
        LaunchLogKind.Warn => "警告", LaunchLogKind.Error => "错误", LaunchLogKind.Debug => "调试", LaunchLogKind.Launcher => "启动器", _ => "信息"
    };

    private int KindCount(LaunchLogKind kind) => _kindCounts[KindIndex(kind)];

    /// <summary>The level colour that marks a kind in the filter (the palette's level label colours).</summary>
    private Brush KindBrush(LaunchLogKind kind) => _palette[kind switch {
        LaunchLogKind.Warn => LaunchLogTone.LevelWarn, LaunchLogKind.Error => LaunchLogTone.LevelError,
        LaunchLogKind.Debug => LaunchLogTone.LevelDebug, LaunchLogKind.Launcher => LaunchLogTone.Launcher, _ => LaunchLogTone.LevelInfo
    }];

    /// <summary>Shows only lines of the given kinds; the list is rebuilt once and the newest line comes into view.</summary>
    private void SetShownKinds(LaunchLogKind kinds)
    {
        if (kinds == _shownKinds) return;
        ClearSelection();
        _shownKinds = kinds;
        RebuildVisibleLines();
        ShowShownKinds(kinds);
        if (_autoScroll) { _atTail = true; _tailRetries = 3; QueueTail(); }
    }

    private void RebuildVisibleLines()
    {
        _lines = new ObservableCollection<LaunchLogLine>(_all.Where(line => (line.Kind & _shownKinds) != 0));
        _output.ItemsSource = _lines;
    }

    // ---------- Actions ----------

    private void SetAutoScroll(bool enabled)
    {
        if (enabled == _autoScroll) return;
        _autoScroll = enabled;
        if (Scroller() is { } scroller) {
            if (enabled) FollowTail();
            // ScrollToBottom requests infinity. Replace that request with a finite line offset before appending.
            else scroller.ScrollToVerticalOffset(scroller.VerticalOffset);
        }
        Settings.Set(AutoScrollSetting, enabled);
    }

    private static bool ReadOption(string key, bool fallback)
    {
        try { return Settings.Get<bool>(key); }
        catch (Exception error) {
            MeloongCore.Logger.Warn(error, "读取日志设置失败 " + key);
            return fallback;
        }
    }

    private void SetWrap(bool wrap, bool save = true)
    {
        bool follow = CanFollow && IsLoaded;
        _wrap = wrap;
        // An individual wrapped line can exceed the viewport. Item scrolling cannot show its last pixels.
        VirtualizingPanel.SetScrollUnit(_output, wrap ? ScrollUnit.Pixel : ScrollUnit.Item);
        LaunchLogLineView.SetWrap(_output, wrap);
        // Wrapped lines take the width of the pane; unwrapped ones scroll sideways.
        ScrollViewer.SetHorizontalScrollBarVisibility(_output, wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        if (follow) { _tailRetries = 3; QueueTail(); }
        if (save) Settings.Set(WrapSetting, wrap);
        ShowWrap(wrap);
    }

    /// <summary>The toolbar always copies the full retained, redacted history. Ctrl+C copies visible selected text.</summary>
    private void CopyLines(bool selectedOnly = false)
    {
        string text = CopyText(selectedOnly);
        if (text.Length == 0) return;
        try { ModBase.ClipboardSet(text, false); }
        catch (Exception error) {
            MeloongCore.Logger.Warn(error, "复制 Minecraft 日志失败");
            return;
        }
        if (selectedOnly) return;
        ShowCopied(true);
        _copiedReset ??= CreateTimer(TimeSpan.FromSeconds(1.6), () => ShowCopied(false));
        _copiedReset.Stop();
        _copiedReset.Start();
    }

    private void BringLauncherToFront()
    {
        try { _launcher.ShowWindowToTop(); }
        catch (Exception error) { MeloongCore.Logger.Warn(error, "从日志窗口显示启动器失败"); }
    }

    private async void ExportStack()
    {
        if (_closed || !_exportButton.IsEnabled) return;
        _exportButton.IsEnabled = false;
        try {
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Title = ExportLabel, Filter = "ZIP 压缩包|*.zip", DefaultExt = ".zip",
                FileName = $"PCL-Blending-运行栈-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                AddExtension = true, OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true || _closed) return;
            _setExportText("正在导出…");
            LogExportResult result = await _log.ExportStackAsync(dialog.FileName);
            if (_closed) return;
            Append([new LaunchLogLine(result.Message, [], 0, result.Success ? LaunchLogKind.Launcher : LaunchLogKind.Error)]);
            _exportButton.ToolTip = result.Message + Environment.NewLine + ExportTip;
            _setExportText(result.Success ? "导出成功" : "导出失败");
            await Task.Delay(1800);
        } catch (Exception error) {
            MeloongCore.Logger.Warn(error, "导出游戏运行栈失败");
            if (!_closed) ModMain.Hint("无法导出运行栈，请检查保存位置。", ModMain.HintType.Red);
        } finally {
            if (!_closed) {
                _setExportText(ExportLabel);
                _exportButton.IsEnabled = true;
            }
        }
    }

    /// <summary>The first press arms the button for a few seconds; the second ends the game.</summary>
    private void StopGame()
    {
        if (_state != LaunchLogGameState.Running) return;
        if (!_stopArmed) {
            _stopArmed = true;
            ShowStopArmed(true);
            _stopDisarm ??= CreateTimer(TimeSpan.FromSeconds(3), DisarmStop);
            _stopDisarm.Stop();
            _stopDisarm.Start();
            return;
        }
        DisarmStop();
        try { _log.StopGame(); }
        catch (Exception error) { MeloongCore.Logger.Warn(error, "从日志窗口结束游戏失败"); }
    }

    private void DisarmStop()
    {
        _stopDisarm?.Stop();
        if (!_stopArmed) return;
        _stopArmed = false;
        ShowStopArmed(false);
    }

    private DispatcherTimer CreateTimer(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) => {
            timer.Stop();
            if (!_closed) tick();
        };
        return timer;
    }

    // ---------- Game state ----------

    private void OnSample(GameResourceSample sample)
    {
        if (_closed || WindowState == WindowState.Minimized) return;
        LaunchLogGameState state = sample.State switch {
            GameProcessState.Running => LaunchLogGameState.Running,
            GameProcessState.Exited => LaunchLogGameState.Exited,
            _ => _log.IsLaunchFinished ? LaunchLogGameState.NotStarted : LaunchLogGameState.Starting
        };
        // An empty relay process group may still be replaced until the watcher has finished.
        if (state is LaunchLogGameState.Exited or LaunchLogGameState.NotStarted && _log.IsComplete) {
            _monitor?.Dispose();
            _monitor = null;
        }
        if (state != LaunchLogGameState.Running && state == _state) return;
        if (state == LaunchLogGameState.Running) _runningSince ??= DateTime.Now;
        if (state != _state) {
            _state = state;
            if (state != LaunchLogGameState.Running) DisarmStop();
        }
        ShowGameState(state, state == LaunchLogGameState.Running && _runningSince is { } since ? DateTime.Now - since : null);
        if (state == LaunchLogGameState.Running) {
            _cpuMeter.Push(sample.Cpu, UsageMeter.Percent(sample.Cpu));
            _gpuMeter.Push(sample.Gpu, UsageMeter.Percent(sample.Gpu));
            _memoryMeter.Push(sample.MemoryShare, UsageMeter.Bytes(sample.Memory));
        } else {
            _cpuMeter.Reset();
            _gpuMeter.Reset();
            _memoryMeter.Reset();
        }
    }

    /// <summary>The state line beside the title: "正在启动", "运行中 · 12:34", "已退出" or "未启动".</summary>
    private static string StateText(LaunchLogGameState state, TimeSpan? uptime) => state switch {
        LaunchLogGameState.Running => uptime is { } time
            ? "运行中 · " + (time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}")
            : "运行中",
        LaunchLogGameState.Exited => "游戏已退出",
        LaunchLogGameState.NotStarted => "未启动",
        _ => "正在启动"
    };

    private static Color StateColor(LaunchLogGameState state) => state switch {
        LaunchLogGameState.Running => Color.FromRgb(0x3F, 0xC2, 0x6B),
        LaunchLogGameState.Starting => Color.FromRgb(0xF2, 0xB2, 0x3C),
        _ => Color.FromRgb(0x9A, 0x9A, 0xA0)
    };

    private bool CanStopGame => _state == LaunchLogGameState.Running;

    // ---------- Entrance ----------

    private Grid? _entranceHost;

    private static FrameworkElement WelcomeTitle(double controlsStart, string foregroundKey, double fontSize, string? brandFontKey = null)
    {
        var depth = new ScaleTransform();
        var title = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, RenderTransform = depth, RenderTransformOrigin = new Point(.5, .5) };
        const string message = "欢迎使用 PCL-Blending";
        System.Windows.Automation.AutomationProperties.SetName(title, message);
        static DoubleAnimation Tween(double from, double to, double at, double duration) =>
            new(from, to, TimeSpan.FromMilliseconds(duration)) { BeginTime = TimeSpan.FromMilliseconds(at),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        for (int i = 0; i < message.Length; i++) {
            if (message[i] == ' ') { title.Children.Add(new Border { Width = 10 }); continue; }
            var shift = new TranslateTransform();
            var scale = new ScaleTransform();
            var glyph = new TextBlock { Text = message[i].ToString(), FontSize = fontSize, Opacity = 0,
                FontWeight = i < 4 ? FontWeights.Medium : FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new TransformGroup { Children = { scale, shift } } };
            if (i > 4 && brandFontKey is not null) glyph.SetResourceReference(TextBlock.FontFamilyProperty, brandFontKey);
            glyph.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
            double start = 40 + 41 * i;
            glyph.BeginAnimation(OpacityProperty, Tween(0, 1, start, 250));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(.76, 1, start, 350));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(.76, 1, start, 350));
            shift.BeginAnimation(TranslateTransform.XProperty, Tween(-10, 0, start, 350));
            title.Children.Add(glyph);
        }
        double exit = controlsStart - 170;
        title.BeginAnimation(OpacityProperty, Tween(1, 0, exit, 265));
        depth.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(1, 1.14, exit, 320));
        depth.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(1, 1.14, exit, 320));
        return title;
    }

    /// <summary>
    /// Opening, like the launcher's own start: its logo grows in at the centre with the window's name beneath, holds a
    /// moment, then swells and fades while the interface rises into place behind it.
    /// </summary>
    private void PlayEntrance()
    {
        if (_entranceHost is not { } root || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        FrameworkElement[] layers = EntranceLayers();
        ImageSource logo;
        try { logo = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { return; }

        var overlay = new Grid { IsHitTestVisible = false };
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));
        Panel.SetZIndex(overlay, 100);
        // The logo's drawing paints with this key; each look says which of its brushes the logo wears.
        if (root.TryFindResource(EntranceLogoBrushKey) is Brush logoBrush) overlay.Resources["GlassTextBrush"] = logoBrush;
        var logoScale = new ScaleTransform(.6, .6);
        var image = new Image { Source = logo, Width = 92, Height = 92, Opacity = 0, RenderTransformOrigin = new Point(.5, .5), RenderTransform = logoScale };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var name = new TextBlock { Text = "游戏日志", FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var detail = new TextBlock { Text = _instance, FontSize = 12.5, Opacity = .72, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, EntranceTextBrushKey);
        detail.SetResourceReference(TextBlock.ForegroundProperty, EntranceTextBrushKey);
        var captionShift = new TranslateTransform(0, 14);
        var caption = new StackPanel { Margin = new Thickness(0, 16, 0, 0), Opacity = 0, RenderTransform = captionShift, Children = { name, detail } };
        overlay.Children.Add(new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { image, caption } });

        // The interface waits, slightly sunk, until the logo gives way.
        var depths = new ScaleTransform[layers.Length];
        for (int index = 0; index < layers.Length; index++) {
            FrameworkElement layer = layers[index];
            layer.Opacity = 0;
            layer.RenderTransformOrigin = new Point(.5, .5);
            layer.RenderTransform = depths[index] = new ScaleTransform(.97, .97);
        }

        static DoubleAnimation Tween(double from, double to, double start, double length, IEasingFunction ease) =>
            new(from, to, TimeSpan.FromMilliseconds(length)) { BeginTime = TimeSpan.FromMilliseconds(start), EasingFunction = ease };
        // One timeline per property: in, hold, out (two animations on one property would replace each other).
        static DoubleAnimationUsingKeyFrames Keys(params (double At, double Value, IEasingFunction? Ease)[] keys) {
            var animation = new DoubleAnimationUsingKeyFrames();
            foreach ((double at, double value, IEasingFunction? ease) in keys)
                animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at)), ease));
            return animation;
        }
        var settle = new CubicEase { EasingMode = EasingMode.EaseOut };
        var swell = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var arrive = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .3 };
        const double exit = 1000;
        AddEntranceBackdrop(overlay, Tween(1, 0, exit + 160, 420, settle));
        root.Children.Add(overlay);
        // The logo grows in from 0.6 with a soft overshoot, holds, then swells into depth and fades.
        image.BeginAnimation(OpacityProperty, Keys((0, 0, null), (380, 1, settle), (exit + 100, 1, null), (exit + 520, 0, settle)));
        var scale = Keys((0, .6, null), (520, 1, arrive), (exit, 1, null), (exit + 520, 1.68, swell));
        logoScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        logoScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        // The name follows it up, and leaves first.
        caption.BeginAnimation(OpacityProperty, Keys((0, 0, null), (200, 0, null), (560, 1, settle), (exit, 1, null), (exit + 240, 0, settle)));
        captionShift.BeginAnimation(TranslateTransform.YProperty, Keys((0, 14, null), (200, 14, null), (620, 0, settle)));
        // The interface rises in behind it, one layer after another.
        for (int index = 0; index < layers.Length; index++) {
            double start = exit + 160 + index * 90;
            layers[index].BeginAnimation(OpacityProperty, Tween(0, 1, start, 420, settle));
            depths[index].BeginAnimation(ScaleTransform.ScaleXProperty, Tween(.97, 1, start, 520, settle));
            depths[index].BeginAnimation(ScaleTransform.ScaleYProperty, Tween(.97, 1, start, 520, settle));
        }
        _entranceDone = CreateTimer(TimeSpan.FromMilliseconds(exit + 160 + layers.Length * 90 + 560), () => {
            _entranceDone = null;
            root.Children.Remove(overlay);
            foreach (FrameworkElement layer in layers) {
                layer.BeginAnimation(OpacityProperty, null);
                layer.Opacity = 1;
                layer.RenderTransform = Transform.Identity;
            }
        });
        _entranceDone.Start();
    }

    // ---------- Shell look (MinecraftLaunchLogWindow.Modern / .Classic) ----------

    partial void AddEntranceBackdrop(Grid overlay, DoubleAnimation fade);

    /// <summary>Builds the window's content around <see cref="_output"/> and the meters.</summary>
    private partial UIElement BuildContent();
    private partial void ShowGameState(LaunchLogGameState state, TimeSpan? uptime);
    private partial void ShowStopArmed(bool armed);
    private partial void ShowWrap(bool wrap);
    private partial void ShowCopied(bool copied);
    /// <summary>The filter's state (which kinds are shown).</summary>
    private partial void ShowShownKinds(LaunchLogKind kinds);
    /// <summary>The number of lines of each kind kept.</summary>
    private partial void ShowKindCounts();
    /// <summary>Whether the opening may animate (the look's own motion setting).</summary>
    private partial bool EntranceAllowed();
    /// <summary>The parts of the interface that rise in after the logo, in order.</summary>
    private partial FrameworkElement[] EntranceLayers();
    /// <summary>The resource keys of the logo's colour and of the name beneath it.</summary>
    private partial string EntranceLogoBrushKey { get; }
    private partial string EntranceTextBrushKey { get; }

    // ---------- Lifetime ----------

    private void OnLauncherClosed(object? sender, EventArgs args) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _tailRefresh?.Abort();
        _tailRefresh = null;
        EndDrag();
        _launcher.Closed -= OnLauncherClosed;
        _timer.Stop();
        _timer.Tick -= ReadOutput;
        _stopDisarm?.Stop();
        _copiedReset?.Stop();
        _entranceDone?.Stop();
        _entranceDone = null;
        _monitor?.Dispose();
        _monitor = null;
        _log.Close();
        base.OnClosed(e);
    }
}
