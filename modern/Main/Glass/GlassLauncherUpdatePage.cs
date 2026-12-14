// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Newtonsoft.Json.Linq;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Launcher updates and history backed by the release catalog and launcher settings.</summary>
internal sealed class GlassLauncherUpdatePage : ContentControl, IDisposable
{
    internal LauncherReleaseCatalog Catalog { get; } = new();
    private readonly GlassPageResources _resources;
    private readonly LauncherUpdateView _view;
    private bool _active, _refreshing, _disposed;

    internal GlassLauncherUpdatePage()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        _view = new LauncherUpdateView(this);
        Content = new ScrollEdgeFade(_view.Root);
        Catalog.Changed += Refresh;
        Loaded += (_, _) => Refresh();
    }

    internal ScrollViewer Scroll => _view.Root;

    internal void Open()
    {
        _active = true;
        Scroll.ScrollToTop();
        if (ModLauncherUpdate.AutomaticCheckEnabled) _ = Catalog.CheckAsync();
        Refresh();
    }

    internal void Leave()
    {
        _active = false;
        if (Catalog.IsChecking) Catalog.Reset();
    }

    internal void CheckNow() => ModMain.Hint("PCL-Blending 当前为本地构建。");
    internal void RefreshPalette() => _resources.ApplyPalette();
    internal void Refresh()
    {
        if (!_active || _disposed || _refreshing) return;
        _refreshing = true;
        try
        {
            RefreshPalette();
            _view.Pull();
        }
        finally { _refreshing = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Catalog.Changed -= Refresh;
        Leave();
        _disposed = true;
        _view.Dispose();
    }

    private bool Live(FrameworkElement _) => _active && !_disposed;
    private Style StyleOf(string key) => _resources.Style(key);
    private TextBlock PlainText(string text) => _resources.Text(text);

    private sealed class LauncherUpdateView : IDisposable
    {
        private const string CheckGlyph = "M6.5,12.5 L10.5,16.5 L17.5,8";
        private const string ArrowGlyph = "M12,17.5 V6.5 M7,11.5 L12,6.5 L17,11.5";
        private const string AlertGlyph = "M12,6.5 V13 M12,17 V17.1";
        private const double Halo = 176, Ring = Halo / 2 - 14, Logo = 104;

        private readonly GlassLauncherUpdatePage _owner;
        private readonly LauncherReleaseCatalog _catalog;
        internal ScrollViewer Root { get; }
        private readonly StackPanel _stack = new() { Margin = new Thickness(0, 6, 0, 18) };

        // ---- Hero ----
        private readonly Grid _halo = new() { Width = Halo, Height = Halo, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        private readonly Ellipse _glow = new() { IsHitTestVisible = false };
        private readonly ScaleTransform _glowScale = new(1, 1);
        private readonly Ellipse[] _ripples = { new() { IsHitTestVisible = false }, new() { IsHitTestVisible = false } };
        private readonly Path _arc = new() { StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false, Opacity = 0 };
        private readonly RotateTransform _arcTurn = new();
        private readonly ContentControl _logo = new() { Width = Logo, Height = Logo, Focusable = false, IsTabStop = false, IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5) };
        private readonly ScaleTransform _logoScale = new(1, 1);
        private readonly Grid _badge = new() { Width = 38, Height = 38, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 26, 26), IsHitTestVisible = false };
        private readonly Ellipse _badgeFace = new() { StrokeThickness = 3 };
        private readonly Path _badgeGlyph = new() { Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        private readonly ScaleTransform _badgeScale = new(0, 0);
        private readonly Grid _headline = new() { ClipToBounds = false, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 14, 0, 0) };
        private readonly TextBlock[] _titles = new TextBlock[2];
        private readonly TranslateTransform[] _titleShift = { new(), new() };
        private readonly ScaleTransform[] _titleScale = { new(1, 1), new(1, 1) };
        private readonly ScaleTransform _heroScale = new(1, 1);
        private readonly TranslateTransform _heroShift = new();
        private readonly ScaleTransform _notesScale = new(1, 1);
        private int _titleFront;
        private readonly TextBlock _product, _subtitle, _detail, _checkedAt;
        private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
        private readonly Button _check, _install;

        // ---- Idle backdrops: circuits, pulses, stars and dust under the hero; stars and dust under the notes ----
        private readonly UpdateAmbience _heroAmbience = new() { AllowsMotion = () => MotionPreferences.AllowsAnimation, Margin = new Thickness(-24, -20, -24, -22) };
        private readonly UpdateAmbience _notesAmbience = new() { AllowsMotion = () => MotionPreferences.AllowsAnimation, Circuits = false, Density = .55, Margin = new Thickness(-24, -20, -24, -22) };

        // ---- Notes ----
        private readonly FrameworkElement _notesCard;
        private readonly TranslateTransform _notesRise = new();
        private readonly TextBlock _notesTitle, _notesMore;
        private readonly StackPanel _notesList = new() { Margin = new Thickness(16, 0, 0, 0) };
        private readonly WrapPanel _notesMeta = new() { Margin = new Thickness(0, 8, 0, 0) };
        private readonly Button _fullNotes;

        // ---- Settings and history ----
        private readonly StackPanel _settings = new();
        private readonly TextBlock _count, _empty, _listLoading;
        private readonly ContentControl _search = new() { Focusable = false, IsTabStop = false, Margin = new Thickness(0, 0, 0, 12) };
        private readonly ContentControl _rows = new() { Focusable = false, IsTabStop = false };
        private readonly StackPanel _history = new();
        private readonly TextBox _searchInput;
        private readonly ComboBox _updateSource, _updateChannel;
        private readonly CheckBox _automatic;
        private bool _syncingSettings;
        private (int Revision, string Query)? _shownHistory;
        private static readonly Lazy<ImageSource> LegacyIcon = new(() =>
        {
            using Stream stream = System.Windows.Application.GetResourceStream(new Uri(ModBase.PathImage + "Branding/PCL-Blending.ico")).Stream;
            BitmapFrame frame = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.OrderByDescending(icon => icon.PixelWidth * icon.PixelHeight).First();
            frame.Freeze();
            return frame;
        });

        // ---- Motion ----
        private readonly SpringMotion _sweep, _arcPresence, _badgeMotion, _titleMotion, _notesMotion, _logoMotion, _installMotion, _heroMotion;
        private readonly ScaleTransform _installScale = new(1, 1);
        private double _spinSpeed, _breath, _breathAmount;
        private TimeSpan? _lastFrame;
        private bool _hooked, _settling;

        private enum State { Unchecked, Checking, Latest, Available, Failed, Development }
        private State? _state;
        private bool _wasLoading, _primed, _disposed;
        private DateTime? _checkedTime;
        private JObject? _newest;
        private string _markVersion = "";

        internal LauncherUpdateView(GlassLauncherUpdatePage owner)
        {
            _owner = owner; _catalog = owner.Catalog;
            Root = new ScrollViewer { Content = _stack, Style = owner.StyleOf("GlassPresentationScrollViewer"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            SmoothScroll.SetIsEnabled(Root, true);
            GlassPageLayout.AlignSettingsColumn(_stack, Root);
            _searchInput = new TextBox();
            _search.Content = new GlassSearchField(_searchInput, "搜索版本", owner.Refresh);
            _searchInput.TextChanged += (_, _) => owner.Refresh();
            _rows.Content = _history;
            _updateSource = UpdatePicker("更新源", "CNB（国内）", "GitHub Releases");
            _updateChannel = UpdatePicker("更新通道", "仅接收正式版", "接收正式版和预发布版");
            _automatic = new CheckBox { Style = owner.StyleOf("GlassPresentationSwitch") };
            AutomationProperties.SetName(_automatic, "自动检查更新");
            _updateSource.SelectionChanged += (_, _) =>
            {
                if (_syncingSettings || !_owner.Live(_updateSource) || _updateSource.SelectedIndex < 0) return;
                ModLauncherUpdate.ChangeUpdateSource(_updateSource.SelectedIndex);
                _catalog.Reset();
                if (ModLauncherUpdate.AutomaticCheckEnabled) _owner.CheckNow();
            };
            _updateChannel.SelectionChanged += (_, _) =>
            {
                if (_syncingSettings || !_owner.Live(_updateChannel) || _updateChannel.SelectedIndex < 0) return;
                if (ModLauncherUpdate.ChangeUpdateChannel(_updateChannel.SelectedIndex, () =>
                    ModMain.MyMsgBox("预发布版本可能包含尚未完成验证的改动。确定接收正式版和预发布版更新吗？",
                        "启用预发布更新", "继续开启", "取消", IsWarn: true) == 1)) _catalog.ApplyChannel();
                owner.Refresh();
            };
            _automatic.Checked += ChangeAutomaticCheck;
            _automatic.Unchecked += ChangeAutomaticCheck;

            // ---------- Hero ----------
            // Soft glow: the accent colour fading out from the centre, breathing while the check runs.
            _glow.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
            _glow.OpacityMask = new RadialGradientBrush { GradientStops = { new GradientStop(Color.FromArgb(150, 0, 0, 0), 0), new GradientStop(Color.FromArgb(60, 0, 0, 0), .55), new GradientStop(Colors.Transparent, 1) } };
            _glow.RenderTransformOrigin = new Point(.5, .5); _glow.RenderTransform = _glowScale;
            _halo.Children.Add(_glow);
            foreach (Ellipse ripple in _ripples)
            {
                ripple.Width = ripple.Height = Ring * 2; ripple.StrokeThickness = 2; ripple.Opacity = 0;
                ripple.SetResourceReference(Shape.StrokeProperty, "GlassPresentationAccent");
                ripple.RenderTransformOrigin = new Point(.5, .5); ripple.RenderTransform = new ScaleTransform(1, 1);
                _halo.Children.Add(ripple);
            }
            var track = new Ellipse { Width = Ring * 2, Height = Ring * 2, StrokeThickness = 4, Opacity = .55, IsHitTestVisible = false };
            track.SetResourceReference(Shape.StrokeProperty, "GlassPresentationTrack");
            _halo.Children.Add(track);
            _arc.SetResourceReference(Shape.StrokeProperty, "GlassPresentationAccent");
            _arc.RenderTransformOrigin = new Point(.5, .5); _arc.RenderTransform = _arcTurn;
            _halo.Children.Add(_arc);
            _logo.RenderTransform = _logoScale;
            _halo.Children.Add(_logo);
            _badgeFace.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
            _badgeFace.SetResourceReference(Shape.StrokeProperty, "GlassPresentationFill");
            _badgeGlyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
            _badge.Children.Add(_badgeFace); _badge.Children.Add(_badgeGlyph);
            _badge.RenderTransformOrigin = new Point(.5, .5); _badge.RenderTransform = _badgeScale;
            _halo.Children.Add(_badge);
            _halo.ToolTip = "查看当前版本的更新说明";
            _halo.MouseLeftButtonUp += (_, _) => { if (owner.Live(_halo)) ModMain.FrmMain?.ShowUpdateLog(); };
            AutomationProperties.SetName(_halo, "当前版本更新说明");

            for (int index = 0; index < 2; index++)
            {
                TextBlock title = owner.PlainText("");
                title.FontSize = 16.5; title.FontWeight = FontWeights.SemiBold; title.TextAlignment = TextAlignment.Center; title.TextWrapping = TextWrapping.Wrap;
                title.RenderTransformOrigin = new Point(.5, .5);
                title.RenderTransform = new TransformGroup { Children = { _titleScale[index], _titleShift[index] } }; title.Opacity = index == 0 ? 1 : 0;
                _titles[index] = title; _headline.Children.Add(title);
            }
            _product = owner.PlainText("PCL-Blending"); _product.FontSize = 30; _product.FontWeight = FontWeights.Bold; _product.HorizontalAlignment = HorizontalAlignment.Center;
            _product.Margin = new Thickness(0, 18, 0, 0); _product.SetResourceReference(TextBlock.FontFamilyProperty, "GlassPresentationDisplayFont");
            _subtitle = owner.PlainText(""); _subtitle.FontSize = 20; _subtitle.FontWeight = FontWeights.SemiBold; _subtitle.HorizontalAlignment = HorizontalAlignment.Center; _subtitle.Margin = new Thickness(0, 2, 0, 0);
            _subtitle.SetResourceReference(TextBlock.FontFamilyProperty, "GlassPresentationDisplayFont");
            _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            _detail = owner.PlainText(""); _detail.FontSize = 13; _detail.HorizontalAlignment = HorizontalAlignment.Center; _detail.TextAlignment = TextAlignment.Center; _detail.TextWrapping = TextWrapping.Wrap;
            _detail.Margin = new Thickness(32, 4, 32, 0); _detail.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");

            _install = Pill("下载并更新", primary: true);
            _install.RenderTransform = new TransformGroup { Children = { _installScale, (Transform)_install.RenderTransform } };
            _install.Visibility = Visibility.Collapsed; _install.Margin = new Thickness(0, 0, 12, 0);
            _install.Click += (_, _) =>
            {
                if (!owner.Live(_install) || _newest is null || !ReferenceEquals(_newest, _catalog.LatestUpdateRelease)) return;
                _catalog.RequestUpdate(_newest);
                owner.Refresh();
            };
            _check = Pill("检查更新", primary: false);
            _check.Click += (_, _) => { if (!owner.Live(_check)) return; _owner.CheckNow(); owner.Refresh(); };
            _actions.Children.Add(_install); _actions.Children.Add(_check);
            _checkedAt = owner.PlainText(""); _checkedAt.FontSize = 11.5; _checkedAt.HorizontalAlignment = HorizontalAlignment.Center; _checkedAt.Margin = new Thickness(0, 12, 0, 0);
            _checkedAt.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary"); _checkedAt.Opacity = .8;

            var hero = new StackPanel { Margin = new Thickness(0, 22, 0, 26) };
            hero.Children.Add(_halo); hero.Children.Add(_product); hero.Children.Add(_subtitle); hero.Children.Add(_headline); hero.Children.Add(_detail); hero.Children.Add(_actions); hero.Children.Add(_checkedAt);
            hero.RenderTransformOrigin = new Point(.5, .3);
            hero.RenderTransform = new TransformGroup { Children = { _heroScale, _heroShift } };
            // The backdrop spans the whole card (under its padding) behind the hero.
            FrameworkElement heroPlate = Plate(new Grid { Children = { _heroAmbience, hero } }, new Thickness(0, 0, 0, 14));

            // ---------- Notes of the new version ----------
            // An accent eyebrow over the title, the release's facts as chips, then the notes as a list along an
            // accent rule: bullets as dotted lines, other lines as small headings.
            var notes = new StackPanel();
            var eyebrow = owner.PlainText("新版本"); eyebrow.FontSize = 12; eyebrow.FontWeight = FontWeights.SemiBold;
            eyebrow.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationAccent");
            notes.Children.Add(eyebrow);
            _notesTitle = owner.PlainText("更新内容"); _notesTitle.FontSize = 18; _notesTitle.FontWeight = FontWeights.SemiBold; _notesTitle.Margin = new Thickness(0, 2, 0, 0);
            _notesTitle.SetResourceReference(TextBlock.FontFamilyProperty, "GlassPresentationDisplayFont");
            notes.Children.Add(_notesTitle);
            notes.Children.Add(_notesMeta);
            var rule = new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5, HorizontalAlignment = HorizontalAlignment.Left, Opacity = .75 };
            rule.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
            notes.Children.Add(new Grid { Margin = new Thickness(0, 16, 0, 0), Children = { rule, _notesList } });
            _notesMore = owner.PlainText(""); _notesMore.FontSize = 12; _notesMore.Margin = new Thickness(16, 8, 0, 0);
            _notesMore.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            notes.Children.Add(_notesMore);
            _fullNotes = new Button { Content = "查看完整更新说明", Style = owner.StyleOf("GlassPresentationButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(14, 0, 14, 0) };
            _fullNotes.Click += (_, _) => { if (owner.Live(_fullNotes)) ShowNotes(); };
            notes.Children.Add(_fullNotes);
            var notesPlate = Plate(new Grid { Children = { _notesAmbience, notes } }, new Thickness(0, 0, 0, 14));
            notesPlate.RenderTransformOrigin = new Point(.5, 0);
            notesPlate.RenderTransform = new TransformGroup { Children = { _notesScale, _notesRise } }; notesPlate.Visibility = Visibility.Collapsed;
            _notesCard = notesPlate;

            // ---------- Settings ----------
            var settingsPlate = (GlassSurface)Plate(_settings, new Thickness(0, 0, 0, 14));
            settingsPlate.Padding = new Thickness(22, 6, 22, 6);

            // ---------- History ----------
            var history = new StackPanel();
            var header = new Grid { Margin = new Thickness(2, 0, 2, 12) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var historyTitle = owner.PlainText("版本历史"); historyTitle.FontSize = 16; historyTitle.FontWeight = FontWeights.SemiBold;
            _count = owner.PlainText(""); _count.FontSize = 12; _count.VerticalAlignment = VerticalAlignment.Center;
            _count.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            header.Children.Add(historyTitle); Grid.SetColumn(_count, 1); header.Children.Add(_count);
            _listLoading = owner.PlainText("正在读取版本列表…"); _listLoading.FontSize = 12.5; _listLoading.Margin = new Thickness(4, 6, 4, 10);
            _listLoading.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            _empty = owner.PlainText(""); _empty.FontSize = 12.5; _empty.TextWrapping = TextWrapping.Wrap; _empty.Margin = new Thickness(4, 6, 4, 10);
            _empty.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            history.Children.Add(header); history.Children.Add(_search); history.Children.Add(_listLoading); history.Children.Add(_rows); history.Children.Add(_empty);
            FrameworkElement historyPlate = Plate(history, new Thickness(0));

            _stack.Children.Add(heroPlate); _stack.Children.Add(_notesCard); _stack.Children.Add(settingsPlate); _stack.Children.Add(historyPlate);

            // ---------- Motion ----------
            bool snap() => !MotionPreferences.AllowsAnimation;
            // The arc's length: short while it orbits, closing into a full ring when the result lands.
            _sweep = new SpringMotion(_arc, .08, value =>
            {
                _arc.Data = Arc(Math.Clamp(value, .02, .9999));
                if (_settling && value > .985)
                {
                    _settling = false;
                    _arcPresence!.Retarget(0, snap());
                    Celebrate();
                }
            }, new SpringParameters(.55, .86));
            _arcPresence = new SpringMotion(_arc, 0, value => _arc.Opacity = Math.Clamp(value, 0, 1), new SpringParameters(.4, 1));
            _badgeMotion = new SpringMotion(_badge, 0, value => _badgeScale.ScaleX = _badgeScale.ScaleY = Math.Max(0, value), new SpringParameters(.46, .52));
            _titleMotion = new SpringMotion(_headline, 1, value =>
            {
                double v = Math.Clamp(value, 0, 1.2), p = Math.Clamp(value, 0, 1);
                int f = _titleFront, b = 1 - _titleFront;
                _titles[f].Opacity = p;
                _titleShift[f].Y = 18 * (1 - v);
                _titleScale[f].ScaleX = _titleScale[f].ScaleY = .82 + .18 * v;
                _titles[b].Opacity = Math.Clamp(1 - value * 1.6, 0, 1);
                _titleShift[b].Y = -14 * p;
                _titleScale[b].ScaleX = _titleScale[b].ScaleY = 1 + .1 * p;
            }, new SpringParameters(.48, .74));
            _notesMotion = new SpringMotion(notesPlate, 0, value =>
            {
                double v = Math.Clamp(value, 0, 1);
                notesPlate.Opacity = v;
                _notesRise.Y = 36 * (1 - value);
                _notesScale.ScaleX = _notesScale.ScaleY = .95 + .05 * Math.Clamp(value, 0, 1.05);
                notesPlate.Visibility = v < .01 && _state != State.Available ? Visibility.Collapsed : Visibility.Visible;
            }, new SpringParameters(.5, .78));
            _heroMotion = new SpringMotion(hero, 1, value =>
            {
                _heroScale.ScaleX = _heroScale.ScaleY = value;
                _heroShift.Y = 40 * (1 - value);
            }, new SpringParameters(.5, .6));
            _logoMotion = new SpringMotion(_logo, .55, value => _logoScale.ScaleX = _logoScale.ScaleY = value, new SpringParameters(.6, .62));
            _installMotion = new SpringMotion(_install, 0, value =>
            {
                double v = Math.Clamp(value, 0, 1);
                _install.Opacity = v;
                _installScale.ScaleX = _installScale.ScaleY = .7 + .3 * Math.Clamp(value, 0, 1.1);
                _install.Visibility = v < .01 && _state != State.Available ? Visibility.Collapsed : Visibility.Visible;
            }, new SpringParameters(.42, .66));

            Root.Loaded += (_, _) =>
            {
                if (_primed) return;
                _primed = true;
                // Entrance: the mark drops into its halo, the blocks rise in turn.
                _logoMotion.Snap(.55); _logoMotion.Retarget(1, snap());
                _heroMotion.Snap(.94); _heroMotion.Retarget(1, snap());
                StaggeredEntrance.Play(_stack.Children.Cast<UIElement>().Concat(hero.Children.Cast<UIElement>().Skip(1)));
                UpdateFrames();
            };
            Root.IsVisibleChanged += (_, _) => UpdateFrames();
        }

        // Reads the original page every refresh.
        internal void Pull()
        {
            if (_disposed) return;
            string version = ModBase.VersionBaseName;

            FillSettings();
            FillHistory();

            bool loading = _catalog.IsChecking;
            if (_wasLoading && !loading) _checkedTime = DateTime.Now;
            _wasLoading = loading;
            JObject? newest = _catalog.LatestUpdateRelease;
            string tag = newest?["tag_name"]?.ToString() ?? "";
            if (!ReferenceEquals(_newest, newest))
            {
                _newest = newest;
                if (newest is not null) ShowRelease(newest, tag);
            }
            bool failed = !loading && _catalog.Error is not null;
            State state = loading ? State.Checking : failed ? State.Failed : _newest is not null ? State.Available
                : !_catalog.HasChecked ? State.Unchecked
                : version == "dev_edition" ? State.Development : State.Latest;

            _check.IsEnabled = !loading;
            _check.Content = loading ? "正在检查…" : state == State.Available ? "重新检查" : "检查更新";
            _checkedAt.Text = _checkedTime is { } at ? "上次检查 · 今天 " + at.ToString("HH:mm") : "";
            _count.Text = loading ? "" : $"共 {_catalog.Count} 个版本，显示 {_history.Children.Count} 个";
            _listLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            _empty.Text = "没有找到匹配的版本，试试其他版本号或发布名称。";
            _empty.Visibility = (!loading && _catalog.HasChecked && _catalog.Error is null && _history.Children.Count == 0) ? Visibility.Visible : Visibility.Collapsed;

            // The halo shows the mark of the version about to arrive, otherwise the installed one.
            string markFor = state == State.Available ? tag : version;
            if (markFor != _markVersion) { _markVersion = markFor; _logo.Content = Mark(markFor, Logo); }
            ApplyState(state, version);
        }

        private void ApplyState(State state, string version)
        {
            _subtitle.Text = version;
            _detail.Text = state switch
            {
                State.Unchecked => "点击“检查更新”获取可用版本和版本历史",
                State.Checking => "正在连接更新源",
                State.Available => _newestMeta,
                State.Failed => "读取版本列表失败：" + _catalog.Error,
                State.Development => "开发构建不会自动更新，可在版本历史中选择正式发布",
                _ => "当前更新通道没有更新的版本",
            };
            // Pulses run more often while checking, and a little when a new version is waiting.
            _heroAmbience.Energy = state == State.Checking ? 1 : state == State.Available ? .45 : 0;
            if (_state == state) return;
            bool first = _state is null;
            State? previous = _state;
            _state = state;
            bool snap = !MotionPreferences.AllowsAnimation;

            string headline = state switch
            {
                State.Unchecked => "尚未检查更新",
                State.Checking => "正在检查更新",
                State.Available => "发现新版本",
                State.Failed => "检查更新未完成",
                State.Development => "本机开发构建",
                _ => "已是最新版本",
            };
            // Headline: the old one lifts away, the new one springs up from below.
            if (first) { _titles[_titleFront].Text = headline; _titleMotion.Snap(1); }
            else
            {
                _titleFront = 1 - _titleFront;
                _titles[_titleFront].Text = headline;
                _titleMotion.Snap(0); _titleMotion.Retarget(1, snap);
            }
            _titles[_titleFront].SetResourceReference(TextBlock.ForegroundProperty, state == State.Failed ? "GlassPresentationDanger" : "GlassPresentationText");

            if (state == State.Checking)
            {
                // An arc orbits the mark and the glow breathes until the result lands.
                _settling = false;
                _badgeMotion.Retarget(0, snap);
                _sweep.Snap(.04); _sweep.Retarget(.28, snap);
                _arcPresence.Retarget(1, snap);
                _breathAmount = 1;
            }
            else
            {
                _breathAmount = 0;
                SetBadge(state);
                if (previous == State.Checking && !snap)
                {
                    // The orbiting arc closes into a full ring, then hands over to the badge and a ripple.
                    _settling = true;
                    _sweep.Retarget(1);
                }
                else
                {
                    _arcPresence.Retarget(0, snap);
                    if (HasBadge(state)) { _badgeMotion.Snap(snap ? 1 : 0); _badgeMotion.Retarget(1, snap); }
                }
            }
            bool available = state == State.Available;
            if (available) _install.Visibility = Visibility.Visible;
            _installMotion.Retarget(available ? 1 : 0, snap);
            if (available) _notesCard.Visibility = Visibility.Visible;
            _notesMotion.Retarget(available ? 1 : 0, snap);
            UpdateFrames();
        }

        private static bool HasBadge(State state) => state is State.Latest or State.Available or State.Failed;

        private void SetBadge(State state)
        {
            string? glyph = state switch { State.Latest => CheckGlyph, State.Available => ArrowGlyph, State.Failed => AlertGlyph, _ => null };
            if (glyph is null) { _badgeMotion.Retarget(0, !MotionPreferences.AllowsAnimation); return; }
            _badgeGlyph.Data = Geometry.Parse(glyph);
            _badgeFace.SetResourceReference(Shape.FillProperty, state == State.Failed ? "GlassPresentationDanger" : "GlassPresentationAccent");
        }

        // The ring is complete: the badge pops, two ripples spread and the glow blooms once.
        private void Celebrate()
        {
            if (_state is not { } state || !HasBadge(state)) return;
            _badgeMotion.Snap(0); _badgeMotion.Retarget(1);
            for (int index = 0; index < _ripples.Length; index++)
            {
                Ellipse ripple = _ripples[index];
                var delay = TimeSpan.FromMilliseconds(index * 180);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var grow = new DoubleAnimation(1, 1.32, TimeSpan.FromMilliseconds(900)) { BeginTime = delay, EasingFunction = ease };
                var fade = new DoubleAnimation(.55, 0, TimeSpan.FromMilliseconds(900)) { BeginTime = delay, EasingFunction = ease };
                var scale = (ScaleTransform)ripple.RenderTransform;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                ripple.BeginAnimation(UIElement.OpacityProperty, fade);
            }
            _logoMotion.Snap(.94); _logoMotion.Retarget(1);
            _heroMotion.Snap(.975); _heroMotion.Retarget(1);
        }

        // ---------- Frame loop: orbit and breathing ----------

        private void UpdateFrames()
        {
            bool want = !_disposed && Root.IsVisible && MotionPreferences.AllowsAnimation && (_state == State.Checking || _spinSpeed > 1 || _breath > .002);
            if (want == _hooked) return;
            _hooked = want;
            _lastFrame = null;
            if (want) CompositionTarget.Rendering += OnFrame;
            else CompositionTarget.Rendering -= OnFrame;
        }

        private void OnFrame(object? sender, EventArgs args)
        {
            if (args is not RenderingEventArgs frame) return;
            if (_lastFrame == frame.RenderingTime) return;
            double dt = _lastFrame is { } last ? Math.Clamp((frame.RenderingTime - last).TotalSeconds, 0, .05) : 1 / 60d;
            _lastFrame = frame.RenderingTime;
            bool checking = _state == State.Checking;
            // The orbit eases up to speed and, when the check ends, glides to a stop as the ring closes.
            double targetSpeed = checking ? 320 : 0;
            _spinSpeed += (targetSpeed - _spinSpeed) * (1 - Math.Exp(-dt / (checking ? .35 : .45)));
            _arcTurn.Angle = (_arcTurn.Angle + _spinSpeed * dt) % 360;
            _breath += (_breathAmount - _breath) * (1 - Math.Exp(-dt / .4));
            double pulse = Math.Sin(frame.RenderingTime.TotalSeconds * Math.PI / 1.3);
            _glowScale.ScaleX = _glowScale.ScaleY = 1 + .06 * _breath * pulse;
            _glow.Opacity = .55 + .25 * _breath * (.5 + .5 * pulse);
            if (!checking && _spinSpeed < 1 && _breath < .002) { _spinSpeed = 0; _breath = 0; _glowScale.ScaleX = _glowScale.ScaleY = 1; _glow.Opacity = .55; UpdateFrames(); }
        }

        // ---------- Content ----------

        private string _newestMeta = "";

        private void ShowRelease(JObject release, string tag)
        {
            string body = release["body"]?.ToString() ?? "";
            long size = (release["assets"] as JArray)?.OfType<JObject>()
                .Where(asset => asset["name"]?.ToString().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
                .Select(asset => (long?)asset["size"] ?? 0).DefaultIfEmpty(0).Max() ?? 0;
            bool preview = (bool?)release["prerelease"] == true;
            string date = release["published_at"]?.ToString() is { Length: >= 10 } published ? " · " + published.Substring(0, 10) : "";
            _newestMeta = "新版本 " + tag + " · " + (preview ? "预发布版" : "正式版") + (size > 0 ? " · " + Size(size) : "") + date;
            _notesTitle.Text = tag + " 更新内容";
            _notesMeta.Children.Clear();
            _notesMeta.Children.Add(Chip(preview ? "预发布版" : "正式版", preview ? "GlassPresentationAccent" : "GlassPresentationSecondary", null, preview ? "GlassPresentationAccent" : "GlassPresentationEdge", first: true));
            if (size > 0) _notesMeta.Children.Add(Chip(Size(size), "GlassPresentationSecondary", "GlassPresentationTrack", null));
            if (date.Length > 0) _notesMeta.Children.Add(Chip(date[3..], "GlassPresentationSecondary", "GlassPresentationTrack", null));
            FillNotes(Preview(body));
            _install.ToolTip = "下载 " + tag + " 并更新启动器";
        }

        private const int NotesShown = 8;

        // The notes preview as a list: lines that were list items get a small accent dot, the others read as headings.
        private void FillNotes(string preview)
        {
            _notesList.Children.Clear();
            string[] lines = preview.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines.Take(NotesShown))
            {
                bool bullet = raw.StartsWith("·", StringComparison.Ordinal);
                var text = _owner.PlainText(bullet ? raw.TrimStart('·', ' ') : raw);
                text.FontSize = bullet ? 13.5 : 13; text.TextWrapping = TextWrapping.Wrap; text.LineHeight = 21;
                if (!bullet) { text.FontWeight = FontWeights.SemiBold; text.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary"); }
                var line = new Grid { Margin = new Thickness(0, _notesList.Children.Count == 0 ? 0 : bullet ? 4 : 10, 0, 0) };
                if (bullet)
                {
                    var dot = new Ellipse { Width = 5, Height = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
                    dot.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
                    line.Children.Add(dot);
                    text.Margin = new Thickness(14, 0, 0, 0);
                }
                line.Children.Add(text);
                _notesList.Children.Add(line);
            }
            int more = lines.Length - NotesShown;
            _notesMore.Text = more > 0 ? $"还有 {more} 条，查看完整更新说明" : "";
            _notesMore.Visibility = more > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // A small rounded tag: text colour, optional fill and outline (theme resource keys).
        private Border Chip(string text, string foreground, string? background, string? outline, bool first = false)
        {
            var label = _owner.PlainText(text); label.FontSize = 11; label.FontWeight = FontWeights.SemiBold;
            label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            var chip = new Border { Child = label, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2),
                Margin = new Thickness(first ? 0 : 6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(outline is null ? 0 : 1) };
            if (background is not null) chip.SetResourceReference(Border.BackgroundProperty, background);
            if (outline is not null) chip.SetResourceReference(Border.BorderBrushProperty, outline);
            return chip;
        }

        private void ShowNotes()
        {
            if (_newest is not JObject release || !ReferenceEquals(release, _catalog.LatestUpdateRelease)) return;
            ModMain.MyMsgBoxContent("点击“下载并更新”即可下载此版本并更新启动器。", release["tag_name"] + " 更新说明", () => new ReleaseNotesView(release["body"]?.ToString()));
        }

        private void FillSettings()
        {
            _syncingSettings = true;
            try
            {
                _updateSource.SelectedIndex = (int)ModLauncherUpdate.PreferredUpdateSource();
                _updateChannel.SelectedIndex = (int)ModLauncherUpdate.PreferredUpdateChannel();
                _automatic.IsChecked = ModLauncherUpdate.AutomaticCheckEnabled;
            }
            finally { _syncingSettings = false; }
            if (_settings.Children.Count > 0) return;
            var open = new Button { Content = "插件管理", Style = _owner.StyleOf("GlassPresentationButton"), MinWidth = 96, Padding = new Thickness(14, 0, 14, 0) };
            open.Click += (_, _) =>
            {
                if (_owner.Live(open)) BlendingPluginWindow.Open();
            };
            AutomationProperties.SetName(open, "插件管理");
            _settings.Children.Add(SettingRow("插件", "安装、更新及管理启动器插件", open));
        }

        private ComboBox UpdatePicker(string name, params string[] options)
        {
            var picker = new ComboBox { Style = _owner.StyleOf("GlassPresentationComboBox"), ItemsSource = options };
            AutomationProperties.SetName(picker, name);
            return picker;
        }

        private void ChangeAutomaticCheck(object sender, RoutedEventArgs args)
        {
            if (!_syncingSettings && _owner.Live(_automatic))
                Settings.Set("ToolLauncherUpdateAutoCheck", _automatic.IsChecked == true);
        }

        // The history as a timeline: a line runs down the left through one node per version (the installed one a
        // filled accent node with a halo, versions it can update to an accent ring, the rest small dots); each row
        // shows the version's mark, its channel and status as chips, and an arrow that leans in under the pointer.
        private void FillHistory()
        {
            var key = (_catalog.DisplayRevision, _searchInput.Text);
            if (_shownHistory == key) return;
            _shownHistory = key;
            _history.Children.Clear();
            if (_catalog.IsChecking) return;
            List<LauncherReleaseEntry> releases = _catalog.Filter(key.Text).ToList();
            ModLauncherUpdate.UpdateChannel channel = ModLauncherUpdate.PreferredUpdateChannel();
            for (int index = 0; index < releases.Count; index++)
            {
                LauncherReleaseEntry release = releases[index];
                bool current = release.Release is null;
                bool newer = !current && release.CanInstall && ModLauncherUpdate.NewerReleaseForChannel(release.Version, ModBase.VersionBaseName, channel);
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(TimelineLane(index == 0, index == releases.Count - 1, current, newer));

                var mark = Mark(release.Version, 30);
                mark.Margin = new Thickness(6, 0, 14, 0);
                mark.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(mark, 1);
                row.Children.Add(mark);

                var heading = new StackPanel { Orientation = Orientation.Horizontal };
                var title = _owner.PlainText(release.Version);
                title.FontWeight = FontWeights.SemiBold;
                title.TextWrapping = TextWrapping.NoWrap;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.VerticalAlignment = VerticalAlignment.Center;
                heading.Children.Add(title);
                heading.Children.Add(release.IsDevelopment ? Chip("开发版", "GlassPresentationSecondary", "GlassPresentationTrack", null)
                    : release.IsPrerelease ? Chip("预发布版", "GlassPresentationAccent", null, "GlassPresentationAccent")
                    : Chip("正式版", "GlassPresentationSecondary", null, "GlassPresentationEdge"));
                if (current) heading.Children.Add(Chip("当前", "GlassPresentationOnAccent", "GlassPresentationAccent", null));
                else if (newer) heading.Children.Add(Chip("可更新", "GlassPresentationAccent", "GlassPresentationSelected", null));
                var info = _owner._resources.Note(release.Info, 12);
                info.Margin = new Thickness(0, 3, 0, 0);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, info } };
                Grid.SetColumn(text, 2);
                row.Children.Add(text);

                var lean = new TranslateTransform();
                var arrow = new Path { Data = Geometry.Parse("M1,1 L6,6 L1,11"), Width = 7, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0), Opacity = .45, RenderTransform = lean };
                arrow.SetResourceReference(Shape.StrokeProperty, newer ? "GlassPresentationAccent" : "GlassPresentationSecondary");
                Grid.SetColumn(arrow, 3);
                row.Children.Add(arrow);

                var surface = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(4, 4, 8, 4), Background = Brushes.Transparent, Child = row };
                var button = new Button { Style = _owner.StyleOf("GlassPresentationBandRow"), Content = surface, ToolTip = release.Version };
                AutomationProperties.SetName(button, release.Version);
                void Hover(bool over)
                {
                    if (over) surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationHover");
                    else surface.Background = Brushes.Transparent;
                    bool animate = MotionPreferences.AllowsAnimation;
                    lean.BeginAnimation(TranslateTransform.XProperty, animate ? new DoubleAnimation(over ? 3 : 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase() } : null);
                    if (!animate) lean.X = over ? 3 : 0;
                    arrow.Opacity = over ? .9 : .45;
                }
                button.MouseEnter += (_, _) => Hover(true);
                button.MouseLeave += (_, _) => Hover(false);
                button.Click += (_, _) =>
                {
                    if (!_owner.Live(button)) return;
                    if (release.Release is null) ModMain.FrmMain?.ShowUpdateLog();
                    else if (release.CanInstall) _catalog.RequestUpdate(release.Release);
                    else ModMain.MyMsgBoxContent(release.NotesReason, release.Version + " 更新说明",
                        () => new ReleaseNotesView(release.Release["body"]?.ToString()));
                };
                _history.Children.Add(button);
            }
        }

        // The timeline through one row: the line above and below its node (reaching across the row padding so the
        // rows join into one line), and the node itself.
        private static FrameworkElement TimelineLane(bool first, bool last, bool current, bool newer)
        {
            var lane = new Grid();
            lane.RowDefinitions.Add(new RowDefinition());
            lane.RowDefinitions.Add(new RowDefinition());
            Rectangle Line(int row, Thickness margin)
            {
                var line = new Rectangle { Width = 2, RadiusX = 1, RadiusY = 1, HorizontalAlignment = HorizontalAlignment.Center, Margin = margin };
                line.SetResourceReference(Shape.FillProperty, "GlassPresentationSeparator");
                Grid.SetRow(line, row);
                return line;
            }
            if (!first) lane.Children.Add(Line(0, new Thickness(0, -10, 0, 0)));
            if (!last) lane.Children.Add(Line(1, new Thickness(0, 0, 0, -10)));
            var node = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRowSpan(node, 2);
            if (current)
            {
                var halo = new Ellipse { Width = 18, Height = 18, Opacity = .25 };
                halo.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
                var core = new Ellipse { Width = 10, Height = 10 };
                core.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
                node.Children.Add(halo); node.Children.Add(core);
            }
            else if (newer)
            {
                var ring = new Ellipse { Width = 11, Height = 11, StrokeThickness = 2 };
                ring.SetResourceReference(Shape.StrokeProperty, "GlassPresentationAccent");
                ring.SetResourceReference(Shape.FillProperty, "GlassPresentationFill");
                node.Children.Add(ring);
            }
            else
            {
                var dot = new Ellipse { Width = 7, Height = 7, Opacity = .7 };
                dot.SetResourceReference(Shape.FillProperty, "GlassPresentationSecondary");
                node.Children.Add(dot);
            }
            lane.Children.Add(node);
            return lane;
        }
        private FrameworkElement SettingRow(string title, string hint, UIElement? editor)
        {
            var row = new Grid { MinHeight = 60 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 16, 8) };
            var label = _owner.PlainText(title); label.FontSize = 14;
            var note = _owner.PlainText(hint); note.FontSize = 12; note.Margin = new Thickness(0, 2, 0, 0); note.TextWrapping = TextWrapping.Wrap;
            note.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            text.Children.Add(label); text.Children.Add(note);
            row.Children.Add(text);
            if (editor is FrameworkElement element)
            {
                if (element.Parent is Panel previous) previous.Children.Remove(element);
                else if (element.Parent is ContentControl holder) holder.Content = null;
                element.Margin = new Thickness(0);
                element.VerticalAlignment = VerticalAlignment.Center;
                if (element is ComboBox) element.Width = 220;
                Grid.SetColumn(element, 1); row.Children.Add(element);
            }
            return row;
        }

        private static Border Divider()
        {
            var line = new Border { Height = 1 };
            line.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
            return line;
        }

        public void Dispose()
        {
            _disposed = true;
            UpdateFrames();
            foreach (SpringMotion motion in new[] { _sweep, _arcPresence, _badgeMotion, _titleMotion, _notesMotion, _logoMotion, _installMotion, _heroMotion }) motion.Dispose();
        }

        // ---------- Building blocks ----------

        private static FrameworkElement Plate(UIElement child, Thickness margin)
        {
            GlassSurface plate = GlassPageResources.Plate(child, margin);
            plate.CornerRadius = new CornerRadius(20);
            plate.Padding = new Thickness(24, 20, 24, 22);
            return plate;
        }

        // The launcher's mark for a version: the WPF edition's mark in the theme's text colour, or the classic icon.
        private FrameworkElement Mark(string version, double size)
        {
            if (LauncherEdition.IsWpf(version) && LauncherEdition.WpfMark is { } mark)
            {
                var path = new Path { Data = mark, Stretch = Stretch.Uniform, Width = size, Height = size };
                path.SetResourceReference(Shape.FillProperty, "GlassPresentationText");
                return path;
            }
            var image = new Image { Source = LegacyIcon.Value, Width = size, Height = size, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        // Rounded pill button that gives a little under the finger (spring).
        internal static Button Pill(string text, bool primary, bool readableWhenDisabled = false)
            => GlassPageResources.Pill(text, primary, readableWhenDisabled);
        private static Geometry Arc(double share)
        {
            double angle = share * 2 * Math.PI, centre = Halo / 2;
            var figure = new PathFigure { StartPoint = new Point(centre, centre - Ring) };
            figure.Segments.Add(new ArcSegment(new Point(centre + Ring * Math.Sin(angle), centre - Ring * Math.Cos(angle)), new Size(Ring, Ring), 0, angle > Math.PI, SweepDirection.Clockwise, true));
            // Keep the full halo square as the bounds so the arc sits on the ring.
            var group = new GeometryGroup { Children = { new LineGeometry(new Point(0, 0), new Point(0, 0)), new LineGeometry(new Point(Halo, Halo), new Point(Halo, Halo)), new PathGeometry(new[] { figure }) } };
            group.Freeze();
            return group;
        }

        private static string Size(long bytes) => bytes >= 1 << 20 ? $"{bytes / 1048576d:0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";

        // A plain-text preview of the Markdown notes: headings and list marks removed, the first lines kept.
        internal static string Preview(string markdown) => GlassPageResources.Preview(markdown);
    }
}
