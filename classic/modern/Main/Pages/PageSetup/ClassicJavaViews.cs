// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PCLCS;

namespace PCL;

/// <summary>
/// 设置 → Java in the classic layout. A 启动优先级 card holds the original priority list; a 本机 Java card holds the
/// filter and the refresh / import / download buttons; then one card per Java major version (newest first) lists each
/// runtime as a classic row with its distribution mark, version, package, architecture, VM and where it came from.
/// The original controls on <see cref="PageSetupLaunch"/> keep their state and actions; this view only lays them out.
/// </summary>
internal sealed class ClassicJavaManagementView
{
    private readonly PageSetupLaunch _page;
    internal StackPanel Root { get; } = new() { Margin = new Thickness(25, 10, 25, 25) };
    private readonly MyCard _installedCard;
    private readonly StackPanel _groups = new();
    private readonly MyLoading _searching = ClassicJavaParts.Spinner("正在搜索本机 Java…");
    private readonly Dictionary<string, bool> _jdk = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _poll;
    private bool _queued;
    private string _signature = "";

    internal ClassicJavaManagementView(PageSetupLaunch page)
    {
        _page = page;
        // The original card stays behind on 设置 → 启动; its controls move into the cards below.
        ClassicJavaParts.Take(page.CardJavaManagement);

        // ---------- 启动优先级 ----------
        var (priorityCard, priority) = ClassicAccountsPage.Card("启动优先级");
        priority.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = .7, Margin = new Thickness(0, 0, 0, 10),
            Text = "启动游戏时，会使用列表中第一个兼容当前 Minecraft 的 Java。展开列表后可以用右侧的箭头调整顺序；若要让某个版本固定使用指定的 Java，请在版本设置的 Java 页中修改。" });
        priority.Children.Add(ClassicJavaParts.Take(page.PanAdvanceJava));
        Root.Children.Add(priorityCard);

        // ---------- 本机 Java: tools, filter, status ----------
        StackPanel installed;
        (_installedCard, installed) = ClassicAccountsPage.Card("本机 Java", list: true);
        var tools = new Grid { Margin = new Thickness(13, 0, 13, 4) };
        tools.ColumnDefinitions.Add(new ColumnDefinition());
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var filter = ClassicJavaParts.Take(page.TextJavaFilter);
        filter.Margin = new Thickness(0, 0, 10, 0);
        filter.Height = 30;
        filter.VerticalAlignment = VerticalAlignment.Center;
        tools.Children.Add(filter);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (MyButton button in new[] { page.BtnRefreshJavaManagement, page.BtnImportJavaManagement, page.BtnToggleJavaDownload })
        {
            ClassicJavaParts.Take(button);
            button.Height = 30; button.MinWidth = 72; button.Margin = new Thickness(0, 0, button == page.BtnToggleJavaDownload ? 0 : 8, 0);
            buttons.Children.Add(button);
        }
        page.BtnToggleJavaDownload.ColorType = MyButton.ColorState.Highlight;
        Grid.SetColumn(buttons, 1);
        tools.Children.Add(buttons);
        installed.Children.Add(tools);
        var status = ClassicJavaParts.Take(page.LabJavaManagementStatus);
        status.Margin = new Thickness(13, 6, 13, 2);
        status.Opacity = .7;
        installed.Children.Add(status);
        installed.Children.Add(_searching);
        Root.Children.Add(_installedCard);
        Root.Children.Add(_groups);

        page.JavaViewsChanged += Queue;
        // The search worker reports only its finish; follow its running state while the page is shown.
        _poll = new DispatcherTimer(DispatcherPriority.Background, Root.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _poll.Tick += (_, _) => Refresh();
        Root.IsVisibleChanged += (_, _) => { if (Root.IsVisible) { Refresh(); _poll.Start(); } else _poll.Stop(); };
    }

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Root.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { _queued = false; Refresh(); }));
    }

    private void Refresh()
    {
        bool searching = ModJava.JavaListRefreshWorker.Running;
        _searching.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        _page.LabJavaManagementStatus.Visibility = !searching && _page.LabJavaManagementStatus.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        _groups.Opacity = searching ? .5 : 1;
        _groups.IsHitTestVisible = !searching;

        // The original rows carry each Java and the filter result.
        List<Java> shown = _page.PanJavaRows.Children.OfType<MyListItem>()
            .Where(row => row.Visibility == Visibility.Visible && row.Tag is Java).Select(row => (Java)row.Tag).ToList();
        int total = _page.PanJavaRows.Children.Count;
        _installedCard.Title = total == 0 ? "本机 Java" : shown.Count == total ? $"本机 Java ({total})" : $"本机 Java ({shown.Count} / {total})";
        string signature = string.Join("|", shown.Select(java => java.JavaExePath + ":" + java.Version + ":" + JavaRuntimeDownloads.IsManaged(java)));
        if (signature == _signature) return;
        _signature = signature;
        _groups.Children.Clear();
        foreach (var group in shown.GroupBy(java => GlassPresentationSession.ClassicJavaMajor(java.Version)).OrderByDescending(group => group.Key ?? -1))
            _groups.Children.Add(GroupCard(group.Key, group.ToList()));
    }

    private MyCard GroupCard(int? major, IReadOnlyList<Java> javas)
    {
        string range = GlassPresentationSession.ClassicMinecraftRange(major);
        string title = (major is { } value ? "Java " + value.ToString(CultureInfo.InvariantCulture) : "版本待检测") +
            (range.Length > 0 ? " · 适用于 " + range : "") + $" ({javas.Count})";
        var (card, body) = ClassicAccountsPage.Card(title, list: true);
        foreach (Java java in javas) body.Children.Add(Row(java));
        return card;
    }

    private MyListItem Row(Java java)
    {
        var (vendorName, logo) = GlassPresentationSession.ClassicJavaVendor(java.Distribution);
        bool managed = JavaRuntimeDownloads.IsManaged(java);
        string version = java.RuntimeVersion ?? java.Version?.ToString() ?? "版本待检测";
        var facts = new List<string>();
        if (java.PackageType is { } packageType) facts.Add(packageType.ToUpperInvariant());
        else if (IsJdk(java) is { } jdk) facts.Add(jdk ? "JDK" : "JRE");
        if (GlassPresentationSession.ClassicArchitectureLabel(java.Architecture) is { Length: > 0 } architecture) facts.Add(architecture);
        if (!string.IsNullOrWhiteSpace(java.VirtualMachine)) facts.Add(java.VirtualMachine!);
        if (managed) facts.Add("启动器安装");
        facts.Add(java.Folder.TrimEnd('\\'));

        var open = ClassicAccountsPage.RowButton(ModBase.Logo.IconButtonOpen, "打开 Java 所在文件夹", () => ModBase.OpenExplorer(java.Folder));
        var actions = new List<MyIconButton> { open };
        if (managed) actions.Add(ClassicAccountsPage.RowButton(ModBase.Logo.IconButtonDelete, "卸载此 Java", () => JavaRuntimeDownloads.StartUninstall(java)));
        string title = vendorName + " " + version;
        MyListItem row = ClassicAccountsPage.Row(title, string.Join(" · ", facts),
            () => ModMain.MyMsgBox($"{title}\n{string.Join(" · ", facts.Take(facts.Count - 1))}\n\n{java.JavaExePath}", "Java 详情"));
        ClassicJavaParts.SetLogo(row, logo);
        row.Buttons = actions;
        row.ToolTip = GlassPresentationSession.ClassicIs32Bit(java.Architecture)
            ? java.JavaExePath + $"\n32 位 Java 的启动堆内存上限为 {Java.X86MaxHeapMiB} MiB，只适用于支持 x86 的游戏版本。"
            : java.JavaExePath;
        return row;
    }

    // A JDK ships the compiler next to java.exe; cached per folder so refreshes do not touch the disk again.
    private bool? IsJdk(Java java)
    {
        if (_jdk.TryGetValue(java.Folder, out bool known)) return known;
        try { return _jdk[java.Folder] = File.Exists(Path.Combine(java.Folder, "javac.exe")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}

/// <summary>
/// 设置 → Java → 下载 Java in the classic layout: a 版本 card (the common major versions as selectable rows plus any
/// other version), a 筛选 card (distribution, architecture and package as a classic form) and a results card. Results
/// refresh shortly after the filters change. The original search controls and catalogue request stay on
/// <see cref="PageSetupLaunch"/>.
/// </summary>
internal sealed class ClassicJavaDownloadView
{
    private static readonly (string Major, string Note)[] Majors = {
        ("8", "Minecraft 1.16.5 及更早"), ("17", "Minecraft 1.18 – 1.20.4"), ("21", "Minecraft 1.20.5 及以上"), ("25", "最新的长期支持版")
    };

    private readonly PageSetupLaunch _page;
    internal MyScrollViewer Root { get; }
    private readonly StackPanel _stack = new() { Margin = new Thickness(25, 10, 25, 25) };
    private readonly List<(MyListItem Row, string Major)> _majors = new();
    private readonly StackPanel _architectures = new() { Orientation = Orientation.Horizontal }, _types = new() { Orientation = Orientation.Horizontal };
    private readonly MyCard _resultsCard;
    private readonly StackPanel _results = new();
    private readonly MyLoading _searching = ClassicJavaParts.Spinner("正在搜索可下载的 Java…");
    private readonly MyButton _retry;
    private readonly DispatcherTimer _debounce;
    private string _resultSignature = "", _searched = "", _pending = "";
    private bool _syncing, _active;

    internal ClassicJavaDownloadView(PageSetupLaunch page)
    {
        _page = page;
        Root = new MyScrollViewer { Content = _stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        // ---------- 版本 ----------
        var (versionCard, version) = ClassicAccountsPage.Card("Java 版本", list: true);
        version.Children.Add(ClassicAccountsPage.Note("不同版本的 Minecraft 需要不同的 Java，选择与游戏对应的主版本。"));
        var majors = new UniformGrid { Columns = Majors.Length, Margin = new Thickness(0, 0, 0, 4) };
        foreach ((string major, string note) in Majors)
        {
            var row = new MyListItem { Title = "Java " + major, Info = note, Height = 42, Type = MyListItem.CheckType.RadioBox, IsScaleAnimationEnabled = true,
                Logo = PageSetupJava.Icon, LogoScale = .8 };
            string chosen = major;
            row.Check += (_, _) => { if (!_syncing) _page.TextJavaDownloadMajor.Text = chosen; };
            _majors.Add((row, major));
            majors.Children.Add(row);
        }
        version.Children.Add(majors);
        var other = ClassicJavaParts.Take(page.TextJavaDownloadMajor);
        other.Height = 30; other.Width = 120; other.HorizontalAlignment = HorizontalAlignment.Left;
        Grid otherRow = ClassicAccountsPage.FormRow("其他主版本", other, top: 6);
        otherRow.Margin = new Thickness(13, 6, 13, 6);
        version.Children.Add(otherRow);
        _stack.Children.Add(versionCard);

        // ---------- 筛选 ----------
        var (filterCard, filters) = ClassicAccountsPage.Card("筛选");
        var distribution = ClassicJavaParts.Take(page.ComboJavaDownloadDistribution);
        distribution.Height = 30;
        filters.Children.Add(ClassicAccountsPage.FormRow("发行版", distribution));
        filters.Children.Add(ClassicAccountsPage.FormRow("架构", _architectures));
        filters.Children.Add(ClassicAccountsPage.FormRow("包类型", _types));
        filters.Children.Add(new TextBlock { Text = "各发行版都基于 OpenJDK，运行 Minecraft 没有明显差别；只玩游戏选择 JRE 即可，JDK 额外包含开发工具，体积更大。",
            TextWrapping = TextWrapping.Wrap, Opacity = .6, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        _stack.Children.Add(filterCard);

        // ---------- 结果 ----------
        StackPanel results;
        (_resultsCard, results) = ClassicAccountsPage.Card("可下载的安装包", list: true);
        var header = new Grid { Margin = new Thickness(13, 0, 13, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = ClassicJavaParts.Take(page.LabJavaDownloadStatus);
        status.Opacity = .7; status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(0);
        header.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _retry = ClassicAccountsPage.Button("重新搜索", () => { _searched = Filters(); _ = _page.SearchJavaDownloadCatalogAsync(JavaRuntimeDownloads.SearchAsync); });
        _retry.Height = 30; _retry.Margin = new Thickness(0);
        var cancel = ClassicJavaParts.Take(page.BtnCancelJavaDownloadSearch);
        cancel.Height = 30; cancel.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(_retry); actions.Children.Add(cancel);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        results.Children.Add(header);
        results.Children.Add(_searching);
        results.Children.Add(_results);
        _stack.Children.Add(_resultsCard);
        ClassicJavaParts.Take(page.BtnSearchJavaDownload);

        // Search again a moment after the filters settle, so several quick choices make one request.
        _debounce = new DispatcherTimer(DispatcherPriority.Background, Root.Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            if (!_active || _pending.Length == 0) return;
            _searched = _pending;
            _ = _page.SearchJavaDownloadCatalogAsync(JavaRuntimeDownloads.SearchAsync);
        };
        page.JavaViewsChanged += () => { if (_active) Refresh(); };
    }

    internal void Start() { _active = true; Root.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Refresh)); }
    internal void Stop() { _active = false; _debounce.Stop(); _searched = _pending = ""; }

    private string Filters() => string.Join("|", _page.TextJavaDownloadMajor.Text.Trim(), _page.ComboJavaDownloadDistribution.SelectedIndex,
        _page.ComboJavaDownloadArchitecture.SelectedIndex, _page.ComboJavaDownloadType.SelectedIndex);

    private bool Searching => _page.BtnCancelJavaDownloadSearch.Visibility == Visibility.Visible && _page.PanJavaDownloadResults.Children.Count == 0;

    private void Refresh()
    {
        if (!_active) return;
        _syncing = true;
        try
        {
            string major = _page.TextJavaDownloadMajor.Text.Trim();
            foreach ((MyListItem row, string value) in _majors) if (row.Checked != (value == major)) row.Checked = value == major;
            SyncChoices(_architectures, _page.ComboJavaDownloadArchitecture);
            SyncChoices(_types, _page.ComboJavaDownloadType);
        }
        finally { _syncing = false; }

        bool searching = Searching;
        _searching.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        _retry.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        _retry.IsEnabled = _page.BtnSearchJavaDownload.IsEnabled;
        var packages = _page.PanJavaDownloadResults.Children.OfType<MyListItem>().Select(row => row.Tag).OfType<JavaRuntimePackage>().ToList();
        _resultsCard.Title = packages.Count == 0 ? "可下载的安装包" : $"可下载的安装包 ({packages.Count})";
        Java[] runtimes = packages.Count == 0 ? [] : Configs.JavaList.Get()?.ToArray() ?? [];
        string signature = string.Join("|", packages.Select(package => package.FileName)) + "#" + string.Join("|", runtimes.Select(java => java.JavaExePath));
        if (signature != _resultSignature)
        {
            _resultSignature = signature;
            var installations = runtimes.Select(java => (Runtime: java,
                Package: ManagedJavaRuntimeStore.GetInstalledPackage(ManagedJavaRuntimeStore.DefaultRoot, java))).ToArray();
            _results.Children.Clear();
            foreach (JavaRuntimePackage package in packages)
            {
                string? installed = installations.Any(entry => entry.Package?.IsSameArchive(package) == true) ? "本机已有" :
                    installations.Any(entry => entry.Package is null && JavaRuntimeCatalog.MatchesLocalRuntime(package, entry.Runtime)) ? "本机已有同版本" : null;
                _results.Children.Add(PackageRow(package, installed));
            }
        }

        // Filters changed since the last search: search again once they settle.
        string filters = Filters();
        if (_page.PanJavaDownload.Visibility == Visibility.Visible && _page.BtnSearchJavaDownload.IsEnabled && filters != _searched && filters != _pending)
        {
            _pending = filters;
            _debounce.Stop(); _debounce.Start();
        }
    }

    private void SyncChoices(StackPanel panel, ComboBox combo)
    {
        string[] labels = combo.Items.OfType<ComboBoxItem>().Select(item => item.Content?.ToString() ?? "").ToArray();
        string signature = string.Join("|", labels);
        if (panel.Tag as string != signature)
        {
            panel.Tag = signature;
            panel.Children.Clear();
            for (int index = 0; index < labels.Length; index++)
            {
                int target = index;
                string label = labels[index] is "x64" or "arm64" or "x86" ? GlassPresentationSession.ClassicArchitectureLabel(labels[index]) : labels[index];
                var radio = new MyRadioBox { Text = label, Margin = new Thickness(0, 0, 22, 0) };
                radio.Check += (_, _) => { if (!_syncing && target < combo.Items.Count) combo.SelectedIndex = target; };
                panel.Children.Add(radio);
            }
            if (labels.Length == 0) panel.Children.Add(new TextBlock { Text = "当前系统暂无可选项", Opacity = .6 });
        }
        for (int index = 0; index < panel.Children.Count; index++)
            if (panel.Children[index] is MyRadioBox radio && radio.Checked != (combo.SelectedIndex == index)) radio.Checked = combo.SelectedIndex == index;
    }

    private MyListItem PackageRow(JavaRuntimePackage package, string? installed)
    {
        var (vendorName, logo) = GlassPresentationSession.ClassicJavaVendor(package.Distribution);
        if (JavaRuntimeCatalog.Distributions.TryGetValue(package.Distribution, out string? name)) vendorName = name;
        var facts = new List<string> { package.PackageType.ToUpperInvariant() };
        if (GlassPresentationSession.ClassicArchitectureLabel(package.Architecture) is { Length: > 0 } architecture) facts.Add(architecture);
        facts.Add(package.Size > 0 ? StringUtils.FormatByteSize(package.Size) : "大小未知");
        if (installed is not null) facts.Add(installed);
        string title = $"{vendorName} · Java {package.Version}";
        void Install()
        {
            if (ModMain.MyMsgBox($"要下载并安装 {title} 吗？\n{string.Join(" · ", facts)}\n\n安装完成后会出现在本机 Java 列表中。", "下载 Java", "下载", "取消") != 1) return;
            // Same guard as the original row: only a result still on the open panel installs.
            if (_page.PanJavaDownload.Visibility == Visibility.Visible) JavaRuntimeDownloads.StartInstall(package);
        }
        MyListItem row = ClassicAccountsPage.Row(title, string.Join(" · ", facts), Install);
        ClassicJavaParts.SetLogo(row, logo);
        row.ToolTip = package.FileName;
        row.Buttons = [ClassicAccountsPage.RowButton(ModBase.Logo.IconButtonSave, "下载此 Java", Install)];
        return row;
    }
}

internal static class ClassicJavaParts
{
    /// <summary>Moves one of the host page's original controls into a classic layout.</summary>
    internal static T Take<T>(T element) where T : FrameworkElement
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentControl control: control.Content = null; break;
        }
        return element;
    }

    internal static MyLoading Spinner(string text) => new() {
        Text = text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 6), Visibility = Visibility.Collapsed,
        State = new MyLoadingStateSimulator { LoadingState = MyLoading.MyLoadingState.Run }
    };

    /// <summary>The distribution's own mark, or the classic Java icon (in the theme's text colour) for unknown builds.</summary>
    internal static void SetLogo(MyListItem row, ImageSource? mark)
    {
        if (mark is not null) { row.LogoImage = mark; return; }
        row.Logo = PageSetupJava.Icon;
        row.LogoScale = .8;
    }
}

public sealed partial class GlassPresentationSession
{
    /// <summary>A distribution's display name and colour mark; the mark is null for unknown builds and in high contrast.</summary>
    internal static (string Name, ImageSource? Logo) ClassicJavaVendor(string? identity)
    {
        JavaVendor vendor = VendorOf(identity);
        return (vendor.Name, vendor.Key.Length == 0 || SystemParameters.HighContrast ? null : vendor.Logo);
    }

    internal static int? ClassicJavaMajor(Version? version) => JavaMajor(version);
    internal static string ClassicMinecraftRange(int? major) => MinecraftRange(major);
    internal static string ClassicArchitectureLabel(string? architecture) => ArchitectureLabel(architecture);
    internal static bool ClassicIs32Bit(string? architecture) => Is32Bit(architecture);
}
