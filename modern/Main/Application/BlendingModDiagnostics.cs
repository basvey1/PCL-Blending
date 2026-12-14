#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PCL.Core.Minecraft;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace PCL;

internal sealed class BlendingModDiagnostics : Window
{
    private readonly TextBlock _folder = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    private readonly TextBox _report = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12) };
    private readonly Button _scan = new() { Content = "开始扫描" };
    private readonly Button _pick = new() { Content = "选择 mods 文件夹" };
    private readonly Button _copy = new() { Content = "复制报告", IsEnabled = false };
    private string? _modsFolder;

    private BlendingModDiagnostics(string? gameFolder, string? instance)
    {
        Title = "PCL-Blending · 模组诊断";
        Width = 690;
        Height = 490;
        MinWidth = 510;
        MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/LivingPCL;component/Images/Branding/PCL-Blending.png"));
        var panel = new DockPanel { Margin = new Thickness(22) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "模组诊断", FontSize = 23, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "检查缺失前置、重复模组和无法识别的 JAR。", Margin = new Thickness(0, 6, 0, 0) });
        header.Children.Add(_folder);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var button in new[] { _scan, _pick, _copy })
        {
            button.Padding = new Thickness(12, 6, 12, 6);
            button.Margin = new Thickness(0, 0, 10, 0);
            actions.Children.Add(button);
        }
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        System.Windows.Automation.AutomationProperties.SetName(_report, "模组诊断报告");
        panel.Children.Add(_report);
        Content = panel;
        SetFolder(string.IsNullOrWhiteSpace(gameFolder) ? null : Path.Combine(gameFolder, "mods"), instance);
        _scan.Click += async (_, _) => await ScanAsync();
        _pick.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = Title };
            if (picker.ShowDialog(this) == true) SetFolder(picker.FolderName, null);
        };
        _copy.Click += (_, _) => ModBase.ClipboardSet(_report.Text);
    }

    private void SetFolder(string? folder, string? instance)
    {
        _modsFolder = folder;
        _folder.Text = string.IsNullOrWhiteSpace(instance) ? folder ?? "请选择要扫描的 mods 文件夹。" : $"{instance}  ·  {folder}";
        _scan.IsEnabled = folder is not null && Directory.Exists(folder);
        _copy.IsEnabled = false;
        _report.Text = _scan.IsEnabled ? "点击「开始扫描」查看报告。" : "未找到 mods 文件夹。";
    }

    private async Task ScanAsync()
    {
        if (_modsFolder is not string folder) return;
        _scan.IsEnabled = _pick.IsEnabled = _copy.IsEnabled = false;
        _report.Text = "正在读取模组元数据…";
        try
        {
            _report.Text = await Task.Run(() =>
            {
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("mods 文件夹已移走或删除。");
                return ModModPatch.FormatReport(ModModPatch.Scan(folder, loader: ""));
            });
            _copy.IsEnabled = true;
        }
        catch (Exception error) { _report.Text = $"扫描失败：{error.Message}"; }
        finally { _pick.IsEnabled = true; _scan.IsEnabled = Directory.Exists(folder); }
    }

    internal static void Open(string? gameFolder, string? instance)
    {
        var window = new BlendingModDiagnostics(gameFolder, instance);
        var owner = System.Windows.Application.Current.Windows.OfType<Window>().FirstOrDefault(item => item.IsActive);
        if (owner is not null) window.Owner = owner;
        BlendingToolTheme.Apply(window, owner);
        window.ShowDialog();
    }
}
