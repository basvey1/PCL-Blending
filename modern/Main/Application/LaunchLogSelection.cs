// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCL;

internal sealed partial class MinecraftLaunchLogWindow
{
    private long _sequence;
    private LogTextSelection _selection;
    private bool _dragging;
    private DispatcherTimer? _dragScroll;

    private void EnableTextSelection(ListBox list)
    {
        list.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, e) => { CopyLines(selectedOnly: true); e.Handled = true; },
            (_, e) => { e.CanExecute = !_selection.IsEmpty; e.Handled = true; }));
        list.PreviewKeyDown += (_, e) => {
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) {
                if (_lines.Count > 0) SelectRange(new(_lines[0].Sequence, 0), new(_lines[^1].Sequence, _lines[^1].Text.Length));
                e.Handled = true;
            } else if (e.Key == Key.Escape && !_selection.IsEmpty) {
                ClearSelection();
                e.Handled = true;
            }
        };
        list.PreviewMouseLeftButtonDown += (_, e) => {
            if (FindVisual<ScrollContentPresenter>(list) is not { } viewport ||
                !new Rect(viewport.RenderSize).Contains(e.GetPosition(viewport))) return;
            e.Handled = true;
            list.Focus();
            if (PositionAt(e.GetPosition(list)) is not { } at) { ClearSelection(); return; }
            bool extend = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _selection.Anchor.Row > 0;
            SelectRange(extend ? _selection.Anchor : at, at);
            _dragging = list.CaptureMouse();
        };
        list.PreviewMouseMove += (_, e) => {
            if (!_dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
            DragTo(e.GetPosition(list));
            e.Handled = true;
        };
        list.PreviewMouseLeftButtonUp += (_, e) => {
            if (!_dragging) return;
            DragTo(e.GetPosition(list));
            EndDrag();
            e.Handled = true;
        };
        list.LostMouseCapture += (_, _) => EndDrag();
    }

    private void EndDrag()
    {
        _dragScroll?.Stop();
        if (!_dragging) return;
        _dragging = false;
        if (_output.IsMouseCaptured) _output.ReleaseMouseCapture();
    }

    private void DragTo(Point point)
    {
        if (PositionAt(point) is { } at) SelectRange(_selection.Anchor, at);
        if (new Rect(_output.RenderSize).Contains(point)) { _dragScroll?.Stop(); return; }
        if (_dragScroll is null) {
            _dragScroll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(45) };
            _dragScroll.Tick += (_, _) => {
                if (!_dragging || Mouse.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
                Point p = Mouse.GetPosition(_output);
                if (Scroller() is { } scroll) {
                    if (p.Y < 0) scroll.LineUp();
                    if (p.Y > _output.ActualHeight) scroll.LineDown();
                    if (p.X < 0) scroll.LineLeft();
                    if (p.X > _output.ActualWidth) scroll.LineRight();
                }
                DragTo(p);
            };
        }
        _dragScroll.Start();
    }

    // Only walk realised rows. Clamp a drag outside the viewport to the nearest visible line.
    private LogPosition? PositionAt(Point point)
    {
        if (FindVisual<VirtualizingStackPanel>(_output) is not { } panel) return null;
        var local = _output.TranslatePoint(point, panel);
        double y = Math.Clamp(local.Y, 0, Math.Max(0, panel.ActualHeight - 1));
        LaunchLogLineView? target = null;
        double distance = double.PositiveInfinity;
        foreach (UIElement child in panel.Children) {
            if (child is not ListBoxItem { IsVisible: true, Content: LaunchLogLine } item) continue;
            double top = item.TranslatePoint(default, panel).Y;
            double bottom = top + item.ActualHeight;
            if (bottom <= 0 || top >= panel.ActualHeight) continue;
            double gap = Math.Max(top - y, y - bottom);
            if (gap >= distance) continue;
            target = FindVisual<LaunchLogLineView>(item);
            distance = gap;
            if (gap <= 0) break;
        }
        if (target?.DataContext is not LaunchLogLine line) return null;
        var hit = _output.TranslatePoint(point, target);
        if (hit.Y > target.ActualHeight + 2) return new(line.Sequence, line.Text.Length);
        if (hit.Y < -2) return new(line.Sequence, 0);
        return target.PositionAt(hit);
    }

    private static T? FindVisual<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private void SelectRange(LogPosition anchor, LogPosition caret)
    {
        var next = new LogTextSelection(anchor, caret);
        if (_selection == next) return;
        _selection = next;
        LaunchLogLineView.SetSelection(_output, next);
    }

    private void ClearSelection()
    {
        EndDrag();
        SelectRange(default, default);
    }

    private void TrimSelection()
    {
        if (_selection.Anchor.Row == 0) return;
        if (_lines.Count == 0 || _selection.End.Row < _lines[0].Sequence) { ClearSelection(); return; }
        long first = _lines[0].Sequence;
        LogPosition Clamp(LogPosition position) => position.Row < first ? new(first, 0) : position;
        SelectRange(Clamp(_selection.Anchor), Clamp(_selection.Caret));
    }

    private string CopyText(bool selectedOnly)
    {
        if (!selectedOnly) return string.Join(Environment.NewLine, _all.Select(line => line.Text));
        if (_selection.IsEmpty) return "";
        var text = new StringBuilder();
        foreach (var line in _lines) {
            if (line.Sequence < _selection.Start.Row) continue;
            if (line.Sequence > _selection.End.Row) break;
            if (line.Sequence != _selection.Start.Row) text.AppendLine();
            var (start, end) = _selection.Slice(line);
            text.Append(line.Text, start, end - start);
        }
        return text.ToString();
    }
}
