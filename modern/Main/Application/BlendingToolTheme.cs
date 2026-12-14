using System.Windows;
using System.Windows.Media;

namespace PCL;

internal static class BlendingToolTheme
{
    internal static void Apply(Window window, Window owner)
    {
        ApplyResources(window, owner);
        if (SystemParameters.HighContrast) return;
        window.SetResourceReference(Window.BackgroundProperty, "ToolWindowBrush");
        window.SetResourceReference(Window.ForegroundProperty, "ToolTextBrush");
    }

    internal static void ApplyResources(FrameworkElement view, Window owner)
    {
        // The active shell owns its palette, including when the classic shell is active.
        var background = owner?.TryFindResource("ColorBrushWhite") as SolidColorBrush;
        bool dark = background is not null
            ? (background.Color.R + background.Color.G + background.Color.B) / 3 < 128
            : ModTheme.IsDarkTheme;

        if (SystemParameters.HighContrast)
            return;

        var resources = view.Resources;
        void Set(string key, uint darkRgb, uint lightRgb)
        {
            uint rgb = dark ? darkRgb : lightRgb;
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)((rgb >> 16) & 0xff), (byte)((rgb >> 8) & 0xff), (byte)(rgb & 0xff)));
            brush.Freeze();
            resources[key] = brush;
        }

        Set("ToolWindowBrush", 0x111D34, 0xF4F7FD);
        Set("ToolSurfaceBrush", 0x182B48, 0xFFFFFF);
        Set("ToolTextBrush", 0xF4F7FF, 0x172C4A);
        Set("ToolMutedBrush", 0xA4B5D0, 0x546882);
        Set("ToolBorderBrush", 0x526B92, 0xA0AFC6);
        Set("ToolActionBrush", 0x254777, 0xE5EDFA);
        Set("ToolHoverBrush", 0x32578B, 0xD6E5FC);
        Set("ToolSelectedBrush", 0x3B5F9C, 0xC8DDFA);
        Set("ToolFocusBrush", 0x89C4FF, 0x2D63AA);
        resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/LivingPCL;component/Application/BlendingToolStyles.xaml", UriKind.Relative)
        });
    }
}

