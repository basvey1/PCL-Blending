using System;
using System.Windows;
using System.Windows.Controls;

namespace PCL;

/// <summary>
/// Settings → Java → 下载 Java, shown as a detail page (title bar with a back arrow). The search controls stay on
/// <see cref="PageSetupLaunch"/>; this page shows them in the classic download layout and owns the panel's open state.
/// </summary>
public sealed class PageSetupJavaDownload : MyPageRight
{
    internal PageSetupLaunch Host { get; }

    internal PageSetupJavaDownload(PageSetupLaunch host)
    {
        Host = host;
        var view = new ClassicJavaDownloadView(host);
        Child = view.Root;
        PanScroll = "PanJavaDownloadScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, view.Root);
        PageEntering += host.OpenJavaDownloadPanel;
        PageEntering += view.Start;
        PageLeaving += host.CloseJavaDownloadPanel;
        PageLeaving += view.Stop;
    }
}

// Both routes use the settings shell and their existing Java control owners.
public sealed class PageSetupJava : MyPageRight
{
    public const string Icon = "M3,7 H17 V9 H21 Q23,9 23,12 V13 Q23,16 20,16 H16 Q14,20 9,20 H8 Q3,20 3,15 Z M17,11 V14 H20 Q21,14 21,13 V12 Q21,11 20,11 Z M1,22 H19 V24 H1 Z M7,1 H9 V5 H7 Z M12,0 H14 V5 H12 Z";

    /// <summary>The settings page that owns the controls (global launch settings or an instance).</summary>
    internal FrameworkElement Host { get; }

    /// <summary>An instance's Java card, moved onto its own page as it is.</summary>
    internal PageSetupJava(FrameworkElement host, MyCard card, Action refresh, Action close = null)
        : this(host, Detach(card), refresh, close) { }

    /// <summary>A page whose classic layout was built from the host's controls.</summary>
    internal PageSetupJava(FrameworkElement host, FrameworkElement layout, Action refresh, Action close = null)
    {
        Host = host;
        var content = layout as Panel ?? new StackPanel { Children = { layout } };
        var scroll = new MyScrollViewer {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Child = scroll;
        PanScroll = "PanJavaScroll";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        Loaded += (_, _) => refresh();
        if (close is not null)
        {
            PageExit += () => close();
            Unloaded += (_, _) => close();
        }
    }

    private static FrameworkElement Detach(MyCard card)
    {
        ((Panel)card.Parent).Children.Remove(card);
        return new StackPanel { Margin = new Thickness(25), Children = { card } };
    }
}
