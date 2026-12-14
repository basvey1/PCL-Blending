using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;

namespace PCL;

// Local project data source for the original PageResource controls and native handlers.
// The online controller, loader and typed field shape remain unchanged.
public partial class PageResource {
    private ResourceFavoriteStore FavoriteStore;
    private Action FavoriteReload;
    private ResourceTypes? FavoriteCategory;
    private IReadOnlyList<ResourceFavorite> FavoriteEntries;
    private Exception FavoriteError;
    private ResourceFavoriteFilter FavoriteQuery = new();
    private TextBlock FavoriteStatus;
    private bool FavoriteLoading, FavoriteRebuilding;
    private bool favoriteCategorySwitching;
    private ResourceTypes? requestedFavoriteCategory;
    private DispatcherOperation favoriteCategoryRender;
    private readonly string favoriteCategoryAnimation = "Favorite Category " + Guid.NewGuid().ToString("N");
    private MyButton favoriteNotesButton;
    private bool showNotes = true;
    private const double FavoriteSelectionColumnWidth = 34;
    // Every favorite has a checkbox. Ticking one starts a selection; while anything is selected a row click toggles it.
    private readonly HashSet<ResourceFavoriteIdentity> selectedFavorites = new();
    private readonly Dictionary<ResourceFavoriteIdentity, MyCheckBox> favoriteChecks = new();
    // The same floating card as multi-select in instance resource management, laid over the page by PageFavorites.
    private MyCard favoriteBar;
    private TranslateTransform favoriteBarShift;
    private int favoriteBarCount;
    private TextBlock favoriteSelectionCount;
    private MyIconTextButton selectFavoritePage, clearFavoriteSelection, downloadFavorites, removeFavorites;
    internal FrameworkElement FavoriteSelectionBar => favoriteBar;
    private const string DownloadLogo = "M955 610h-59c-15 0-29 13-29 29v196c0 15-13 29-29 29h-649c-15 0-29-13-29-29v-196c0-15-13-29-29-29h-59c-15 0-29 13-29 29V905c0 43 35 78 78 78h787c43 0 78-35 78-78V640c0-15-13-29-29-29zM492 740c11 11 29 11 41 0l265-265c11-11 11-29 0-41l-41-41c-11-11-29-11-41 0l-110 110c-11 11-33 3-33-13V68C571 53 555 39 541 39h-59c-15 0-29 13-29 29v417c0 17-21 25-33 13l-110-110c-11-11-29-11-41 0L226 433c-11 11-11 29 0 41L492 740z";
    private bool favoriteBatchBusy;
    private bool SelectingFavorites => selectedFavorites.Count > 0;
    private static readonly ResourceTypes[] BatchTypes =
        [ResourceTypes.Mod, ResourceTypes.ResourcePack, ResourceTypes.Shader, ResourceTypes.DataPack, ResourceTypes.Map];

    internal void UseFavorites(ResourceFavoriteStore store, Action reload) {
        if (IsLoaded) throw new InvalidOperationException("收藏数据源必须在页面加载前设置。");
        FavoriteStore = store; FavoriteReload = reload;
        FavoriteCategory = ResourceTypes.Mod;
        FavoriteStatus = new TextBlock { Name = "FavoriteStatus", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(15) };
        FavoriteStatus.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray3");
        BtnSearchInstallModPack.Visibility = Visibility.Collapsed;
        favoriteNotesButton = new MyButton { Text = "收起备注", Visibility = Visibility.Collapsed,
            Height = BtnSearchRun.Height, MinWidth = BtnSearchRun.MinWidth, Margin = BtnSearchRun.Margin };
        Grid.SetColumn(favoriteNotesButton, Grid.GetColumn(BtnSearchInstallModPack));
        ((Grid)BtnSearchInstallModPack.Parent).Children.Add(favoriteNotesButton);
        favoriteNotesButton.Click += (_, _) => {
            showNotes = !showNotes;
            favoriteNotesButton.Text = showNotes ? "收起备注" : "展开备注";
            RenderFavorites();
        };
        BuildFavoriteActions();
        TextSearchVersion.ToolTip = "按已缓存的项目兼容信息筛选；未知信息不匹配，具体文件以详情为准。";
        ComboSearchLoader.ToolTip = TextSearchVersion.ToolTip;
        Load.AutoRun = false; Load.ShowProgress = false;
        Load.State = new MyLoadingStateSimulator { LoadingState = MyLoading.MyLoadingState.Stop };
        PanLoad.Visibility = Visibility.Collapsed; PanContent.Visibility = Visibility.Visible;
        FavoritesChanged(true);
    }
    internal void ChooseFavoriteCategory(ResourceTypes? category) {
        if (FavoriteCategory == category) return;
        FavoriteCategory = category; Page = 0;
        selectedFavorites.Clear();
        RebuildFavoriteChoices(); ApplyFavoriteSearch();
    }

    internal void AnimateFavoriteCategory(ResourceTypes? category) {
        if (!favoriteCategorySwitching && FavoriteCategory == category) return;
        requestedFavoriteCategory = category;
        if (favoriteCategorySwitching) return;

        ModAnimation.AniStop(favoriteCategoryAnimation + " Enter");
        favoriteCategorySwitching = true;
        PanContent.IsHitTestVisible = false;
        UpdateFavoriteActions();
        ModAnimation.AniStart(new[] {
            ModAnimation.AaOpacity(PanContent, -PanContent.Opacity, 70),
            ModAnimation.AaTranslateY(PanContent, -6, 70),
            ModAnimation.AaCode(ShowFavoriteCategoryLoading, After: true)
        }, favoriteCategoryAnimation);
    }

    private void ShowFavoriteCategoryLoading() {
        PanContent.Visibility = Visibility.Collapsed;
        PanLoad.Opacity = 1;
        PanLoad.Visibility = Visibility.Visible;
        Load.Text = "正在读取收藏……";
        Load.State.LoadingState = MyLoading.MyLoadingState.Run;
        QueueFavoriteCategoryRender();
    }

    private void QueueFavoriteCategoryRender() {
        if (!favoriteCategorySwitching || PanLoad.Visibility != Visibility.Visible || favoriteCategoryRender is not null ||
            (FavoriteLoading && FavoriteEntries is null)) return;
        // Let WPF present the local loading card before replacing the result rows.
        favoriteCategoryRender = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
            favoriteCategoryRender = null;
            if (!favoriteCategorySwitching) return;
            ApplyPendingFavoriteCategory();
            PanContent.Opacity = 0;
            PanContent.RenderTransform = new TranslateTransform(0, -16);
            ModAnimation.AniStart(new[] {
                ModAnimation.AaOpacity(PanContent, 1, 100, Ease: new ModAnimation.AniEaseOutFluent(ModAnimation.AniEasePower.Weak)),
                ModAnimation.AaTranslateY(PanContent, 5, 250, Ease: new ModAnimation.AniEaseOutFluent()),
                ModAnimation.AaTranslateY(PanContent, 11, 350, Ease: new ModAnimation.AniEaseOutBack())
            }, favoriteCategoryAnimation + " Enter");
        }));
    }

    internal void SettleFavoriteCategory() {
        ModAnimation.AniStop(favoriteCategoryAnimation);
        ModAnimation.AniStop(favoriteCategoryAnimation + " Enter");
        favoriteCategoryRender?.Abort();
        favoriteCategoryRender = null;
        ApplyPendingFavoriteCategory();
    }

    private void ApplyPendingFavoriteCategory() {
        bool pending = favoriteCategorySwitching;
        favoriteCategorySwitching = false;
        PanLoad.Visibility = Visibility.Collapsed;
        Load.State.LoadingState = MyLoading.MyLoadingState.Stop;
        PanContent.Visibility = Visibility.Visible;
        PanContent.IsHitTestVisible = true;
        PanContent.Opacity = 1;
        PanContent.RenderTransform = Transform.Identity;
        if (pending) ChooseFavoriteCategory(requestedFavoriteCategory);
        UpdateFavoriteActions();
    }

    internal void SetFavoritesLoading(bool value) {
        FavoriteLoading = value;
        // PageOnEnter only restores the opacity of visible cards. Keep the cached results in
        // the visual tree while the store reloads, including when WPF reattaches this page.
        UpdateFavoriteActions();
        if (!value) QueueFavoriteCategoryRender();
    }
    internal void FavoritesChanged(bool force = false) {
        if (FavoriteStore is null || FavoriteLoading) return;
        if (!FavoriteStore.TryGetCachedSnapshot(out var entries, out var error)) {
            if (force) PresentFavoriteEntries();
            return;
        }
        if (!force && ReferenceEquals(entries, FavoriteEntries) && ReferenceEquals(error, FavoriteError)) return;
        FavoriteEntries = entries; FavoriteError = error;
        if (selectedFavorites.Count > 0)
            selectedFavorites.IntersectWith(entries.Where(IsSelectableFavorite).Select(entry => entry.Identity));
        PresentFavoriteEntries();
    }
    private void PresentFavoriteEntries() {
        RebuildFavoriteChoices(); FavoriteQuery = ReadFavoriteQuery(); RenderFavorites();
    }
    internal void FavoriteNotesChanged() => RenderFavorites();
    private void RebuildFavoriteChoices() {
        string version = FavoriteVersion(), tag = FavoriteTag(); int loader = ComboSearchLoader.SelectedIndex;
        FavoriteRebuilding = true;
        try {
            string title = FavoriteCategory switch {
                ResourceTypes.Mod => "收藏的 Mod", ResourceTypes.ModPack => "收藏的整合包", ResourceTypes.Map => "收藏的地图",
                ResourceTypes.DataPack => "收藏的数据包", ResourceTypes.ResourcePack => "收藏的资源包", ResourceTypes.Shader => "收藏的光影包", _ => "全部收藏"
            };
            PanAlways.Title = "搜索" + title;
            var scope = (FavoriteEntries ?? Array.Empty<ResourceFavorite>()).Where(entry => entry.Matches(FavoriteCategory, null)).ToArray();
            ComboSearchTag.Items.Clear(); ComboSearchTag.Items.Add(new MyComboBoxItem { Content = "全部", Tag = "" });
            foreach (string value in scope.SelectMany(entry => entry.Tags).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal))
                ComboSearchTag.Items.Add(new MyComboBoxItem { Content = value, Tag = value });
            ComboSearchTag.SelectedItem = ComboSearchTag.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == tag) ?? ComboSearchTag.Items[0];
            TextSearchVersion.Items.Clear(); TextSearchVersion.Items.Add(new MyComboBoxItem { Content = "全部 (也可自行输入)" });
            foreach (string value in scope.SelectMany(entry => entry.KnownGameVersions).Distinct(StringComparer.Ordinal).OrderByDescending(value => value, Comparer<string>.Create(McUtils.CompareVersion)))
                TextSearchVersion.Items.Add(new MyComboBoxItem { Content = value });
            TextSearchVersion.SelectedIndex = 0;
            if (version is not null) TextSearchVersion.Text = version;
            ComboSearchLoader.SelectedIndex = Math.Max(0, loader);
        } finally { FavoriteRebuilding = false; }
        FavoriteLoaderVisibility();
    }
    private string FavoriteVersion() {
        string value = TextSearchVersion.Text?.Trim();
        return string.IsNullOrEmpty(value) || value == "全部 (也可自行输入)" ? null : value;
    }
    private string FavoriteTag() => (ComboSearchTag.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    private ResourceFavoriteFilter ReadFavoriteQuery() => new() {
        Category = FavoriteCategory, Name = TextSearchName.Text, GameVersion = FavoriteVersion(), Tag = FavoriteTag(),
        Source = (ResourcePlatforms)Convert.ToInt32((ComboSearchSource.SelectedItem as ComboBoxItem)?.Tag ?? (int)ResourcePlatforms.Any, CultureInfo.InvariantCulture),
        Loader = ComboSearchLoader.Visibility == Visibility.Visible ? (ModLoaders)Convert.ToInt32((ComboSearchLoader.SelectedItem as ComboBoxItem)?.Tag ?? 0, CultureInfo.InvariantCulture) : ModLoaders.None
    };
    private void ApplyFavoriteSearch() {
        if (FavoriteStore is null || FavoriteRebuilding) return;
        Page = 0; FavoriteQuery = ReadFavoriteQuery(); RenderFavorites(); ScrollToHome();
    }
    private void ResetFavoriteFilter() {
        FavoriteRebuilding = true;
        try {
            TextSearchName.Text = ""; TextSearchVersion.SelectedIndex = 0; TextSearchVersion.Text = "全部 (也可自行输入)"; ComboSearchSource.SelectedIndex = 0;
            ComboSearchTag.SelectedIndex = 0; ComboSearchLoader.SelectedIndex = 0;
        } finally { FavoriteRebuilding = false; }
        FavoriteLoaderVisibility(); ApplyFavoriteSearch();
    }
    private void FavoriteLoaderVisibility() {
        if (FavoriteRebuilding) return;
        bool show = FavoriteCategory == ResourceTypes.Mod && FavoriteVersion() is { } value && (value.Contains('.') || value.Contains('w'));
        ComboSearchLoader.Visibility = show ? Visibility.Visible : Visibility.Collapsed; Grid.SetColumnSpan(TextSearchVersion, show ? 1 : 2);
        if (!show) ComboSearchLoader.SelectedIndex = 0;
    }
    private void ChangeFavoritePage(int page) { Page = page; RenderFavorites(); ScrollToHome(); }

    // Favorites share the downloads pages' "items per page"; keep the first favorite of the current page in view.
    private void ResizeFavoritePage(int size) {
        int first = Page * resultPageSize;
        resultPageSize = size;
        Page = first / size;
        RenderFavorites(); ScrollToHome();
    }

    private bool IsSelectableFavorite(ResourceFavorite entry) => FavoriteCategory is not { } type || (entry.Types & type) != 0;

    private ResourceFavorite[] SelectedFavoriteEntries() =>
        (FavoriteEntries ?? Array.Empty<ResourceFavorite>()).Where(entry => selectedFavorites.Contains(entry.Identity)).ToArray();

    // Modpacks each install as a whole instance, so they are never downloaded together; a mixed selection
    // (only possible under "全部收藏") is downloaded from its own category.
    private ResourceTypes? FavoriteBatchType() {
        if (FavoriteCategory is { } category) return FavoriteModBatch.CanBatchDownload(category) ? category : null;
        var items = SelectedFavoriteEntries();
        return items.Length == 0 ? null : BatchTypes.Cast<ResourceTypes?>().FirstOrDefault(type => items.All(entry => (entry.Types & type!.Value) != 0));
    }

    private void BuildFavoriteActions() {
        MyIconTextButton Command(string name, string text, string logo, double scale) => new() { Name = name, Text = text, Logo = logo, LogoScale = scale };
        selectFavoritePage = Command("SelectFavoritePage", "全选本页", ModBase.Logo.IconButtonCheck, 1);
        downloadFavorites = Command("DownloadSelectedFavorites", "批量下载", DownloadLogo, 0.92);
        removeFavorites = Command("RemoveSelectedFavorites", "移出收藏", ModBase.Logo.IconButtonDelete, 0.96);
        clearFavoriteSelection = Command("ClearFavoriteSelection", "取消选择", ModBase.Logo.IconButtonCross, 0.8);
        favoriteSelectionCount = new TextBlock { Name = "FavoriteSelectionCount", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(9) };
        favoriteSelectionCount.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2");
        favoriteBarShift = new TranslateTransform { Y = -10 };
        favoriteBar = new MyCard { Name = "FavoriteSelectionBar", Visibility = Visibility.Collapsed, Opacity = 0, UseAnimation = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(25, 25, 25, 0),
            RenderTransform = favoriteBarShift };
        favoriteBar.Children.Add(favoriteSelectionCount);
        favoriteBar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 28, 5, 5),
            Children = { selectFavoritePage, downloadFavorites, removeFavorites, clearFavoriteSelection } });
        selectFavoritePage.Click += (_, _) => {
            selectedFavorites.UnionWith(favoriteChecks.Keys);
            UpdateFavoriteActions();
        };
        clearFavoriteSelection.Click += (_, _) => {
            selectedFavorites.Clear();
            UpdateFavoriteActions();
        };
        downloadFavorites.Click += async (_, _) => {
            if (FavoriteBatchType() is { } type) await RunFavoriteBatch(items => ClassicFavoriteBatch.RunAsync(items, type));
        };
        removeFavorites.Click += async (_, _) => await RunFavoriteBatch(items => FavoriteModBatch.RemoveAsync(items, FavoriteStore));
    }

    private async Task RunFavoriteBatch(Func<IReadOnlyList<ResourceFavorite>, Task> action) {
        if (FavoriteLoading || favoriteCategorySwitching || favoriteBatchBusy || selectedFavorites.Count == 0) return;
        var items = SelectedFavoriteEntries();
        if (items.Length == 0) return;
        favoriteBatchBusy = true;
        UpdateFavoriteActions();
        try { await action(items); }
        catch (Exception error) { Logger.Error(error, "收藏批量操作失败", LogBehavior.Toast); }
        finally {
            favoriteBatchBusy = false;
            UpdateFavoriteActions();
        }
    }

    private void ToggleFavorite(ResourceFavoriteIdentity identity, bool selected) {
        if (favoriteBatchBusy || FavoriteLoading || favoriteCategorySwitching) return;
        if (selected) selectedFavorites.Add(identity);
        else selectedFavorites.Remove(identity);
        UpdateFavoriteActions();
    }

    private void UpdateFavoriteActions() {
        if (favoriteBar is null) return;
        BtnSearchRun.IsEnabled = BtnSearchReset.IsEnabled = !FavoriteLoading && !favoriteCategorySwitching;
        bool enabled = BtnSearchRun.IsEnabled && !favoriteBatchBusy;
        int count = selectedFavorites.Count;
        // Pops up from the bottom like the instance pages' selection card; the list keeps room for it while it is shown.
        if (count > 0) favoriteSelectionCount.Text = $"已选择 {count} 项";
        // The pop-up moves the card relative to this transform; if anything replaced it, reattach so the offset cannot accumulate.
        if (!ReferenceEquals(favoriteBar.RenderTransform, favoriteBarShift)) {
            favoriteBarShift = new TranslateTransform { Y = count > 0 && favoriteBarCount > 0 ? -25 : -10 };
            favoriteBar.RenderTransform = favoriteBarShift;
        }
        LocalResourceUi.RefreshSelectionBar(favoriteBar, favoriteBarShift, count, ref favoriteBarCount, "Favorite Selection Bar", IsLoaded);
        if (Content is FrameworkElement root) root.Margin = new Thickness(25, 25, 25, count > 0 ? 100 : 25);
        selectFavoritePage.IsEnabled = enabled && favoriteChecks.Keys.Any(identity => !selectedFavorites.Contains(identity));
        var type = FavoriteBatchType();
        downloadFavorites.Visibility = FavoriteCategory == ResourceTypes.ModPack ? Visibility.Collapsed : Visibility.Visible;
        downloadFavorites.IsEnabled = enabled && count > 0 && type is not null;
        removeFavorites.IsEnabled = clearFavoriteSelection.IsEnabled = enabled && count > 0;
        foreach (var (identity, check) in favoriteChecks) {
            check.IsEnabled = enabled;
            check.Checked = selectedFavorites.Contains(identity);
        }
    }

    private FrameworkElement FavoriteRow(ResourceFavorite entry, FrameworkElement row) {
        var grid = new Grid { Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FavoriteSelectionColumnWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        // The virtualizing item replaces itself in its parent when displayed. Keep the column on a stable host.
        var rowHost = new StackPanel { Children = { row } };
        Grid.SetColumn(rowHost, 1);
        grid.Children.Add(rowHost);
        if (!IsSelectableFavorite(entry)) return grid;
        var check = new MyCheckBox { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Width = 28, Height = 28, Checked = selectedFavorites.Contains(entry.Identity), IsEnabled = !favoriteBatchBusy };
        AutomationProperties.SetName(check, "选择 " + entry.Name);
        favoriteChecks.TryAdd(entry.Identity, check);
        check.Change += (_, user) => { if (user) ToggleFavorite(entry.Identity, check.Checked); };
        grid.Children.Add(check);
        // While selecting, a click anywhere on the row (including its buttons) toggles it instead of opening the project.
        grid.PreviewMouseLeftButtonDown += (_, args) => {
            if (!SelectingFavorites || favoriteBatchBusy || FavoriteLoading || favoriteCategorySwitching || check.IsMouseOver || !rowHost.IsMouseOver) return;
            args.Handled = true;
            ToggleFavorite(entry.Identity, !selectedFavorites.Contains(entry.Identity));
        };
        return grid;
    }

    private void RenderFavorites() {
        var all = FavoriteEntries ?? Array.Empty<ResourceFavorite>();
        var shown = all.Where(entry => FavoriteQuery.Matches(entry)).ToArray();
        int size = resultPageSize;
        int pages = Math.Max(1, (shown.Length + size - 1) / size); Page = Math.Clamp(Page, 0, pages - 1);
        PanProjects.Children.Clear();
        favoriteChecks.Clear();
        var projects = shown.Skip(Page * size).Take(size)
            .Select(entry => (Entry: entry, Project: new ResourceProject(entry.ProjectJson))).ToArray();
        favoriteNotesButton.Visibility = projects.Length > 0 && ResourceNotes.HasAny(projects.Select(item => item.Project)) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (entry, project) in projects) {
            var row = project.ToResourceItem(FavoriteQuery.GameVersion is null, FavoriteQuery.Loader == ModLoaders.None,
                FavoriteCategory, ShowStatistics: false);
            PanProjects.Children.Add(FavoriteRow(entry, row));
            if (showNotes && ResourceNotes.Get(project) is { } note) {
                PanProjects.Children.Add(new TextBlock { Text = ResourceNotes.Quote(note), Margin = new Thickness(48 + FavoriteSelectionColumnWidth, 0, 16, 6),
                    TextWrapping = TextWrapping.Wrap, ToolTip = note });
            }
        }
        if (shown.Length == 0) {
            FavoriteStatus.Text = FavoriteEntries is null ? "正在读取收藏……" :
                FavoriteError is not null && all.Count == 0 ? "收藏暂时不可用。修复收藏文件后点击搜索重试。" :
                all.Count == 0 ? "还没有收藏。点击资源项目旁的收藏按钮即可添加。" : "没有符合当前条件的收藏；未知版本信息不会计入版本筛选。";
            PanProjects.Children.Add(FavoriteStatus);
        }
        HintError.Visibility = FavoriteError is null ? Visibility.Collapsed : Visibility.Visible;
        HintError.Text = "无法读取或保存收藏，原文件已保留。点击搜索可重试。" + (FavoriteError is null ? "" : "\n" + FavoriteError.Message);
        // Same pager and page size as the downloads pages, shown whenever there is a list.
        CardPages.Visibility = ComboResultPageSize.Visibility = shown.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LabPage.Text = (Page + 1).ToString(CultureInfo.InvariantCulture);
        BtnPageFirst.IsEnabled = BtnPageLeft.IsEnabled = Page > 0; BtnPageFirst.Opacity = BtnPageLeft.Opacity = Page > 0 ? 1 : 0.2;
        BtnPageRight.IsEnabled = Page + 1 < pages; BtnPageRight.Opacity = BtnPageRight.IsEnabled ? 1 : 0.2;
        UpdateFavoriteActions();
        NotifyResultsChanged();
    }
}
