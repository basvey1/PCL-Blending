using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

// Genuine Main page, filter controls and mod rows with an isolated loader snapshot.
internal static class LocalModSortChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string root = Path.Combine(environment.Root, "local-mod-sort");
        Directory.CreateDirectory(root);
        // HasUpdate reads a genuine instance-scoped setting even when no
        // update exists. Supply its owner while keeping loader ports isolated.
        ModMinecraft.McInstance? previous = LauncherInstanceContext.Instance;
        string instanceRoot = Path.Combine(root, "instance"); Directory.CreateDirectory(instanceRoot);
        ModMinecraft.McInstance owner = new(instanceRoot);
        Native.Check(owner.Config.ContextStamp.Kind == MmcConfigurationContextKind.Unmanaged, "The ordinary mod-sort owner did not attach to its existing fixture directory.");
        IDictionary cache = (IDictionary)Native.Get(Native.Entries["VersionAdvanceDisableModUpdate"]!, "ValueCache")!;
        bool existed = cache.Contains(owner.PathVersion);
        object? oldValue = cache[owner.PathVersion];
        try
        {
            cache[owner.PathVersion] = false;
            LauncherInstanceContext.Instance = owner;
            RunPage(environment, root);
        }
        finally
        {
            LauncherInstanceContext.Instance = previous;
            if (existed) cache[owner.PathVersion] = oldValue;
            else cache.Remove(owner.PathVersion);
        }
    }

    private static void RunPage(FixtureEnvironment environment, string root)
    {
        var page = new PageInstanceMod();
        Native.Check(page.FindName("BtnSort") is Button, "The native mod list lost the sort command.");
        var controller = Native.Get(page, "Native")!;
        var host = Native.Get(controller, "host")!;
        var entries = new List<LocalResourceFile>();
        string mods = Path.Combine(root, "mods");
        Directory.CreateDirectory(mods);
        LocalResourceFile Create(string name) {
            string path = Path.Combine(mods, name);
            File.WriteAllText(path, "fixture mod");
            return new LocalResourceFile(path);
        }
        for (int i = 0; i < 429; i++) entries.Add(Create($"Fixture{i:D3}.jar"));
        var current = Create("CustomSkinLoader_Universal-15.1.jar");
        current.ProjectVersion = new ResourceVersion { Version = "15.1", ReleaseDate = new DateTime(2026, 1, 1) };
        current.UpdateFile = new ResourceVersion { Version = "15.2", ReleaseDate = new DateTime(2026, 2, 1) };
        Native.Set(host, "Output", (Func<List<LocalResourceFile>>)(() => entries));
        Native.Set(host, "Instance", (Func<ModMinecraft.McInstance?>)(() => null));
        Native.Set(host, "LoaderRun", (Func<int, bool>)(_ => false));
        var list = (ItemsControl)page.FindName("PanList");
        var search = (TextBox)page.FindName("SearchBox");
        var all = (RadioButton)page.FindName("BtnFilterAll");
        var enabled = (RadioButton)page.FindName("BtnFilterEnabled");
        var updates = (RadioButton)page.FindName("BtnFilterCanUpdate");
        GlassPageLayout.Attach(page);
        var layout = (Grid)page.Child;
        page.Child = null;
        layout.Resources.MergedDictionaries.Add(page.Resources);
        var window = new Window {
            Content = layout, Width = 980, Height = 680,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false
        };
        try {
            Native.Call(controller.GetType(), "LoadUI", controller);
            window.Show(); window.UpdateLayout(); VisualAssetChecks.Drain();
            page.InitializeNativeLoader();
            var pager = (GlassPagination)((ContentControl)page.FindName("ModPager")).Content;
            var next = pager.NextButton;
            var previous = pager.PreviousButton;
            Native.Check(list.Items.Count == 30 && page.ModItems.Count == 30 && pager.Number.Text == "1" &&
                !previous.IsEnabled && next.IsEnabled, "A large mod list did not limit materialized rows to the first page.");
            Native.Check(next.Content is System.Windows.Shapes.Path &&
                pager.SizeChoice.Items.OfType<ComboBoxItem>().Select(item => (int)item.Tag).SequenceEqual(LauncherResourceBrowser.PageSizes),
                "The mod pager did not reuse the resource browser's arrows and page sizes.");
            Native.Check(Math.Abs(pager.SizeChoice.ActualWidth - 106) < 1,
                $"The mod layout expanded the page size selector to {pager.SizeChoice.ActualWidth:0.#} DIP.");
            var first = (GlassLocalModRow)list.Items[0];
            string firstKey = first.Entry.StorageKey;
            first.Checked = true;
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
            Native.Check(pager.Number.Text == "2" && list.Items.Count == 30 && page.ModItems.Count == 30 &&
                !page.ModItems.ContainsKey(firstKey) && page.SelectedMods.Contains(firstKey),
                "Changing pages did not recycle previous rows or retain the selection.");
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, previous));
            Native.Check(page.ModItems[firstKey].Checked, "Returning to a previous page lost its selected row.");
            page.ModItems[firstKey].Checked = false;
            void ChooseSize(int size) => pager.SizeChoice.SelectedItem = pager.SizeChoice.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, size));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
            ChooseSize(15);
            Native.Check(pager.Number.Text == "1" && list.Items.Count == 15 && page.ModItems.Count == 15 &&
                Settings.Get<int>(PageInstanceMod.PageSizeSetting) == 15 && Settings.Get<int>(LauncherResourceBrowser.PageSizeSetting) == 15,
                "Changing the mod page size did not apply independently and return to the first page.");
            ChooseSize(30);
            Native.Check(list.Items.Count == 30 && Settings.Get<int>(PageInstanceMod.PageSizeSetting) == 30,
                "Returning to 30 mods per page did not restore the list.");
            int listChanges = 0;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, _) => listChanges++;
            ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged += changed;
            try { page.RefreshUI(); }
            finally { ((System.Collections.Specialized.INotifyCollectionChanged)list.Items).CollectionChanged -= changed; }
            Native.Check(listChanges == 0, $"Returning to the same ordered mod rows invalidated the virtual list {listChanges} times.");
            CheckManageActions(window, page);
            var scroll = (ScrollViewer)Native.Get(page, "_rowsScroll")!;
            window.Width = 560;
            window.Height = 480;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            GlassPageLayout.Apply(layout, GlassPageLayout.Mode.Settings);
            window.UpdateLayout();
            var viewport = (FrameworkElement)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var content = (FrameworkElement)page.FindName("PanBack");
            double contentRight = content.TranslatePoint(new Point(content.ActualWidth, 0), viewport).X;
            Native.Check(contentRight <= viewport.ActualWidth + .5,
                $"The workbench layout clipped {contentRight - viewport.ActualWidth:0.#} DIP off the right side of the mod page.");
            Native.Check(pager.TranslatePoint(new Point(pager.ActualWidth, 0), viewport).X <= viewport.ActualWidth + .5,
                "The resource-style mod pager overflowed the narrow viewport.");
            var compactRow = (GlassLocalModRow)list.Items[0];
            var nextRow = (GlassLocalModRow)list.Items[1];
            string longDescription = string.Concat(Enumerable.Repeat("模组说明 Fixture description. ", 24)).TrimEnd();
            compactRow.Entry.Description = longDescription;
            compactRow.Refresh();
            window.UpdateLayout();
            var subtitle = (TextBlock)Native.Get(compactRow, "_subtitle")!;
            var body = (Button)Native.Get(compactRow, "_body")!;
            double rowHeight = compactRow.ActualHeight;
            double subtitleWidth = subtitle.ActualWidth;
            Native.Check(Math.Abs(rowHeight - 44) < 1 && Math.Abs(nextRow.ActualHeight - rowHeight) < 1 &&
                Math.Abs(all.ActualHeight - 30) < 1 &&
                subtitle.TextWrapping == TextWrapping.NoWrap && subtitle.TextTrimming == TextTrimming.CharacterEllipsis &&
                body.ToolTip is string tooltip && tooltip.Contains(longDescription),
                $"The narrow mod list lost its compact rows or full descriptions. Row height was {rowHeight:F1} DIP.");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", compactRow, true);
            window.UpdateLayout();
            var actions = (StackPanel)Native.Get(compactRow, "_actions")!;
            Native.Check(actions.IsVisible && actions.ActualWidth > 0 &&
                Math.Abs(compactRow.ActualHeight - rowHeight) < 1 && Math.Abs(subtitle.ActualWidth - subtitleWidth) < 1,
                "Revealing mod row actions reflowed the compact row.");
            Native.Call(typeof(GlassLocalModRow), "RefreshActionVisibility", compactRow, false);
            scroll.ScrollToVerticalOffset(620);
            window.UpdateLayout(); VisualAssetChecks.Drain();
            var bar = (System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var track = (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
            Native.Check(track.Thumb.ActualHeight >= 28 && scroll.VerticalOffset >= 610 &&
                ((FrameworkElement)page.FindName("PanMain")).TranslatePoint(new Point(), scroll).Y < 0,
                "The compact mod viewport lost its usable scroll thumb or could not scroll past the header.");
            var longListBar = new System.Windows.Controls.Primitives.ScrollBar {
                Style = bar.Style, Orientation = Orientation.Vertical, Maximum = 50000, ViewportSize = 300
            };
            longListBar.Measure(new Size(12, 260));
            longListBar.Arrange(new Rect(0, 0, 12, 260));
            var longListTrack = (System.Windows.Controls.Primitives.Track)longListBar.Template.FindName("PART_Track", longListBar);
            Native.Check(longListTrack.Thumb.ActualHeight >= 28, "The shared scroll style made a short viewport's thumb too small to drag.");
            page.RememberDetailsPosition();
            object position = Native.Get(page, "_detailsPosition")!;
            string key = (string)Native.Property(position.GetType(), "FileKey").GetValue(position)!;
            double savedTop = (double)Native.Property(position.GetType(), "Top").GetValue(position)!;
            var anchor = page.ModItems[key];
            var resized = list.Items.Cast<GlassLocalModRow>().Take(list.Items.IndexOf(anchor)).Where((_, i) => i % 2 == 0).ToArray();
            foreach (var mod in resized) mod.Height = 96;
            scroll.ScrollToTop();
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Call(typeof(PageInstanceMod), "RestoreDetailsPosition", page, position);
            VisualAssetChecks.Drain(); window.UpdateLayout();
            double restoredTop = anchor.TranslatePoint(new Point(), viewport).Y;
            Native.Check(Math.Abs(savedTop - restoredTop) < 1.5,
                $"Returning after row heights changed moved the visible mod from {savedTop:F1} to {restoredTop:F1}.");
            foreach (var mod in resized) mod.ClearValue(FrameworkElement.HeightProperty);
            window.Content = null;
            entries.Add(current);
            Native.Call(controller.GetType(), "LoadUI", controller);
            window.Content = layout;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            search.Text = "CustomSkinLoader";
            Native.Check(pager.SizeChoice.Visibility == Visibility.Visible && pager.NextButton.Visibility == Visibility.Collapsed,
                "Changing the page size should remain possible when a search fits on one page.");
            var row = page.ModItems[current.StorageKey];
            row.Checked = true;
            window.Content = null;
            VisualAssetChecks.Drain();
            window.Content = layout;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            page.RefreshUI();
            for (int i = 0; i < 8; i++) {
                updates.IsChecked = true;
                Native.Check(list.Items.Count == 1 && ReferenceEquals(list.Items[0], row), "The update filter lost the searched mod.");
                enabled.IsChecked = true;
                all.IsChecked = true;
                window.UpdateLayout(); VisualAssetChecks.Drain();
                Native.Check(page.SelectedMods.SequenceEqual(new[] { current.StorageKey }), "Returning or filtering dropped the visible selection.");
            }
            Console.WriteLine("PASS local mod page search, selection, details round trip and filter switches.");

            var disabled = Create("CustomSkinLoader_Universal-15.1.jar.disabled");
            entries.Add(disabled);
            Native.Call(controller.GetType(), "LoadUI", controller);
            search.Text = "CustomSkinLoader";
            var targetRow = page.ModItems[current.StorageKey];
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.EnabledName == current.EnabledName) == 2,
                "The two separate files must have independent rows before the move.");
            page.ModItems[disabled.StorageKey].Checked = true;
            var enable = (Button)Native.Get(page, "BtnSelectEnable")!;
            Native.Check(enable.IsEnabled, "The disabled fixture row did not enable its selection command.");
            enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, enable));
            enabled.IsChecked = true;
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.StorageKey == current.StorageKey) == 1,
                "Enabling an identical disabled copy left two rows for one file.");
            Native.Check(entries.Count == 430 && entries.Count(mod => mod.StorageKey == current.StorageKey) == 1 &&
                !File.Exists(disabled.File.FullName) && File.ReadAllText(current.File.FullName) == "fixture mod",
                "The move did not reconcile the loader snapshot with the files.");
            updates.IsChecked = true;
            Native.Check(list.Items.Count == 1 && ReferenceEquals(list.Items[0], targetRow),
                "The existing identical file lost its update metadata or row.");
            Native.Check(page.SelectedMods.Count == 0, "The selection command left an orphaned selection.");
            Console.WriteLine("PASS local mod move onto an identical file followed by the real enabled filter.");

            entries.Add(new LocalResourceFile(current.StorageKey));
            search.Clear();
            search.Text = "CustomSkinLoader";
            enabled.IsChecked = true;
            Native.Check(list.Items.OfType<GlassLocalModRow>().Count(row => row.Entry.StorageKey == current.StorageKey) == 1,
                "A repeated file in the loader output was attached to the list twice.");
        } finally {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
        environment.AssertNoForbiddenIo();
    }

    private static void CheckManageActions(Window window, PageInstanceMod page)
    {
        var toolbar = (Panel)page.FindName("ManageActions");
        var buttons = toolbar.Children.OfType<Button>().ToArray();
        var index = (Button)page.FindName("BtnManageIndex");
        var icon = (DataTemplate)toolbar.FindResource("GlassResourceCommandIcon");
        double startingWidth = window.Width;
        try
        {
            foreach (int width in new[] { 740, 560, 370, 270, 740 })
            {
                window.Width = width;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                double right = 0;
                double top = buttons[0].TranslatePoint(new Point(), toolbar).Y;
                foreach (var button in buttons)
                {
                    Point p = button.TranslatePoint(new Point(), toolbar);
                    Native.Check(button.IsVisible && button.ActualWidth >= 24 &&
                        p.X >= right - .5 && Math.Abs(p.Y - top) < .5 && p.X + button.ActualWidth <= toolbar.ActualWidth + .5,
                        $"The mod toolbar command {button.Name} did not fit on the same row at width {width}.");
                    Native.Check(ReferenceEquals(button.ContentTemplate, icon) == (width < 400) &&
                        !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && button.ToolTip is string,
                        $"The mod toolbar lost its compact representation or command label at width {width}.");
                    right = p.X + button.ActualWidth;
                }
                if (width == 270)
                {
                    Native.Call(typeof(PageInstanceMod), "SetIndexCaption", page, "读取声明 19/120");
                    Native.Check(Equals(index.ToolTip, "读取声明 19/120") && ReferenceEquals(index.ContentTemplate, icon),
                        "Index progress was lost while the mod toolbar showed icons.");
                }
            }
        }
        finally
        {
            Native.Call(typeof(PageInstanceMod), "SetIndexCaption", page, "更新依赖索引");
            window.Width = startingWidth;
        }
    }
}
