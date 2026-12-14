using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MeloongCore;
using PCLCS;

namespace PCL;

// Uses the very same PageResource BAML as the online download pages.
public partial class PageFavorites : MyPageRight, IRefreshable {
    private bool reading;
    public PageFavorites() {
        InitializeComponent();
        Content.UseFavorites(ResourceFavorites.Store, Refresh);
        // Lay the multi-select card over the list, at the bottom like the instance pages' selection card.
        var list = Content;
        Child = null;
        Child = new Grid { Children = { list, list.FavoriteSelectionBar } };
        // Page transitions reset every card's translate; the selection card keeps its own position, as on the instance pages.
        DisabledPageAnimControls.Add(list.FavoriteSelectionBar);
        ResourceFavorites.Observe(this, (_, _) => Content.FavoritesChanged());
        ResourceNotes.Observe(this, Content.FavoriteNotesChanged);
        Loaded += (_, _) => Refresh();
        PageLeaving += list.SettleFavoriteCategory;
        Unloaded += (_, _) => list.SettleFavoriteCategory();
    }
    internal void ChooseCategory(ResourceTypes? value) {
        if (IsLoaded && IsVisible && PageState is (PageStates.ContentEnter or PageStates.ContentStay) &&
            SystemParameters.ClientAreaAnimation && ModAnimation.AniControlEnabled == 0) {
            Content.AnimateFavoriteCategory(value);
        } else {
            Content.SettleFavoriteCategory();
            Content.ChooseFavoriteCategory(value);
        }
    }
    public async void Refresh() {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        if (reading) return;
        reading = true; Content.SetFavoritesLoading(true);
        try {
            await Task.Run(() => {
                var store = ResourceFavorites.Store;
                if (!store.Reload() || !store.TryGetCachedSnapshot(out var entries, out _) || entries.Count == 0) return;
                ResourceNoteStore.LauncherWide.WarmCache();
                if (entries.Any(entry => (entry.Types & ResourceTypes.ModOrDataPack) != 0)) {
                    try { ResourceWikiIdentity.WarmCache(); }
                    catch (Exception error) { Logger.Warn(error, "预读收藏的百科索引失败"); }
                }
            }).ConfigureAwait(false);
        } finally {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => {
                    reading = false;
                    Content.SetFavoritesLoading(false);
                    if (IsLoaded) Content.FavoritesChanged();
                });
        }
    }
}
