#nullable enable
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCL.Core.App.Plugins;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfListBox = System.Windows.Controls.ListBox;
using Dialog = System.Windows.MessageBox;

namespace PCL;

internal sealed class BlendingPluginWindow : Window
{
    private sealed record Item(PluginInstallRecord Record)
    {
        public string Label => $"{Record.PluginId}    {Record.InstalledVersion}    {(Record.Enabled ? "已启用" : "已停用")}";
    }

    private readonly WpfListBox _installed = new() { DisplayMemberPath = nameof(Item.Label), MinHeight = 130 };
    private readonly WpfListBox _market = new() { DisplayMemberPath = nameof(PluginRepositoryEntry.Name), MinHeight = 110 };
    private readonly WpfTextBox _source = new() { MinWidth = 340, Margin = new Thickness(0, 4, 8, 4) };
    private readonly TextBlock _marketEmpty = new() { Text = "点击「加载插件目录」查看可用插件。" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _body = new() { Margin = new Thickness(22) };

    internal BlendingPluginWindow()
    {
        Title = "PCL-Blending · 插件";
        Icon = new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/LivingPCL;component/Images/Branding/PCL-Blending.png"));
        Width = 700;
        Height = 600;
        MinWidth = 600;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _body.Children.Add(new TextBlock { Text = "已安装插件", FontWeight = FontWeights.SemiBold, FontSize = 20, Margin = new Thickness(0, 0, 0, 8) });
        _body.Children.Add(WithEmptyState(_installed, new TextBlock { Text = "暂无已安装插件。" }));
        var actions = new WrapPanel();
        Add(actions, "导入插件包", InstallLocalAsync);
        Add(actions, "启用 / 停用", ToggleAsync);
        Add(actions, "卸载", UninstallAsync);
        Add(actions, "检查插件更新", UpdateAsync);
        _body.Children.Add(actions);
        _body.Children.Add(new TextBlock { Text = "插件包网址、清单或 Git 仓库", Margin = new Thickness(0, 12, 0, 0) });
        System.Windows.Automation.AutomationProperties.SetName(_source, "插件来源");
        var remote = new WrapPanel();
        remote.Children.Add(_source);
        Add(remote, "从链接安装", async () =>
        {
            using var prepared = await PluginRemoteInstallService.PrepareAsync(_source.Text.Trim());
            await InstallAsync(prepared);
        });
        _body.Children.Add(remote);
        _body.Children.Add(new TextBlock { Text = "兼容插件目录", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) });
        _body.Children.Add(WithEmptyState(_market, _marketEmpty));
        var marketActions = new WrapPanel();
        Add(marketActions, "加载插件目录", async () =>
        {
            var result = await PluginMarketplaceService.LoadAsync();
            _market.ItemsSource = result.Entries;
            _marketEmpty.Text = "目录没有返回插件。";
            _status.Text = result.Entries.Count == 0 ? "目录没有返回插件。" : $"已读取 {result.Entries.Count} 个插件。";
        });
        Add(marketActions, "安装所选插件", async () =>
        {
            if (_market.SelectedItem is not PluginRepositoryEntry entry) { _status.Text = "请先选择目录中的插件。"; return; }
            var source = PluginRepositoryService.GetInstallSources(entry).FirstOrDefault();
            if (source is null) { _status.Text = "当前系统没有此插件的安装包。"; return; }
            using var prepared = await PluginRemoteInstallService.PrepareAsync(source);
            await InstallAsync(prepared);
        });
        _body.Children.Add(marketActions);
        _body.Children.Add(_status);
        Loaded += (_, _) =>
        {
            Refresh();
            _status.Text = "插件状态会在重启 PCL-Blending 后生效。";
        };
    }

    private static Grid WithEmptyState(WpfListBox list, TextBlock message)
    {
        var panel = new Grid();
        panel.Children.Add(list);
        message.VerticalAlignment = VerticalAlignment.Center;
        message.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        message.TextWrapping = TextWrapping.Wrap;
        message.Margin = new Thickness(12);
        message.IsHitTestVisible = false;
        message.SetResourceReference(TextBlock.ForegroundProperty, "ToolMutedBrush");
        var style = new Style(typeof(TextBlock));
        var populated = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(ItemsControl.HasItems)) { Source = list }, Value = true };
        populated.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        style.Triggers.Add(populated);
        message.Style = style;
        panel.Children.Add(message);
        return panel;
    }

    private void Add(Panel panel, string title, Func<Task> run)
    {
        var button = new WpfButton { Content = title, Margin = new Thickness(0, 6, 8, 4), Padding = new Thickness(10, 4, 10, 4) };
        button.Click += async (_, _) =>
        {
            _body.IsEnabled = false;
            _status.Text = "正在处理…";
            try { await run(); }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _body.IsEnabled = true; }
        };
        panel.Children.Add(button);
    }

    private void Refresh() => _installed.ItemsSource = PluginInstallService.GetInstalledPlugins()
        .OrderBy(record => record.PluginId).Select(record => new Item(record)).ToArray();

    private async Task InstallLocalAsync()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = Title, Filter = "插件包 (*.pclx;*.zip)|*.pclx;*.zip" };
        if (picker.ShowDialog(this) != true) { _status.Text = "已取消导入。"; return; }
        using var prepared = await PluginLocalInstallService.PrepareZipAsync(picker.FileName);
        await InstallAsync(prepared);
    }

    private async Task InstallAsync(PluginPreparedInstall prepared)
    {
        if (Dialog.Show(this, $"安装 {prepared.Manifest.Name}？\n{prepared.SourceUrl}\n\n插件会在本机执行代码，请确认信任其来源。",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            _status.Text = "已取消安装。";
            return;
        }
        await PluginInstallService.InstallFromDirectoryAsync(prepared.PluginRoot, prepared.Manifest,
            prepared.SourceType, prepared.SourceUrl, installedSha256: prepared.VerifiedSha256);
        Refresh();
        _status.Text = "已安装。重启后生效。";
    }

    private async Task ToggleAsync()
    {
        if (_installed.SelectedItem is not Item item) { _status.Text = "请先选择一个插件。"; return; }
        if (!await PluginInstallService.SetEnabledAsync(item.Record.PluginId, !item.Record.Enabled)) { _status.Text = "插件状态未更改。"; return; }
        Refresh();
        _status.Text = "已保存。重启后生效。";
    }

    private async Task UninstallAsync()
    {
        if (_installed.SelectedItem is not Item item) { _status.Text = "请先选择一个插件。"; return; }
        if (Dialog.Show(this, $"卸载 {item.Record.PluginId}？", Title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) { _status.Text = "已取消卸载。"; return; }
        await PluginInstallService.UninstallAsync(item.Record.PluginId);
        Refresh();
        _status.Text = "已卸载。重启后生效。";
    }

    private async Task UpdateAsync()
    {
        var updates = await PluginUpdateService.CheckForUpdatesAsync();
        var update = _installed.SelectedItem is Item item
            ? updates.FirstOrDefault(candidate => candidate.Installed.PluginId == item.Record.PluginId)
            : updates.FirstOrDefault();
        if (update is null) { _status.Text = "没有可安装的插件更新。"; return; }
        using var prepared = await PluginRemoteInstallService.PrepareAsync(update.Source);
        await InstallAsync(prepared);
    }

    internal static void Open()
    {
        var owner = System.Windows.Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);
        var view = new BlendingPluginWindow();
        if (owner is not null) view.Owner = owner;
        BlendingToolTheme.Apply(view, owner);
        view.ShowDialog();
    }
}
