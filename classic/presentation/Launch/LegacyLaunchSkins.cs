using System;
using System.Threading;
using System.IO;
using MeloongCore;
using MeloongCore.Extensions;

namespace PCLLF.Presentation.Launch;

public readonly record struct LegacySkinRequest(string Name, string Id, string Server = "", bool UsesSkinSite = false);

// LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 PageLaunchLeft.xaml.vb;
// PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8 is the source baseline.
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 Pages/PageLaunch/PageLaunchLeft.xaml.cs
// and PageLaunchRight.xaml.cs were reviewed for C# structure (CE Apache LICENSE /
// PCL LICENCE). CE profiles, localization, custom-home live watchers and revised
// decisions are not imported. LF repository LICENCE applies.
public sealed class LegacyLaunchSkinHost<TTask> {
    public Func<string, string> ReadString = null!;
    public Func<bool> OfflinePageReloaded = null!;
    public Func<string> OfflineName = null!;
    public Func<string, string?>? OfflineLibrarySkin;
    public Func<string, LegacySkinRequest> AccountInput = null!;
    public Func<TTask, LegacySkinRequest> Input = null!;
    public Action<TTask> ResetInput = null!;
    public Action<TTask, string> Output = null!;
    public Func<TTask, Thread, bool> Canceled = null!;
    public Action<Action> Dispatch = null!;
    public Action<string> ClearSkin = null!;
    public Func<string, bool> PageExists = null!;
    public Action<string, LegacySkinRequest, string, bool> RenderSkin = null!;
    public Func<string> ImagePath = null!;
    public Func<string, string> OfflineUuid = null!, SkinSex = null!, DownloadSkin = null!;
    public Func<string, LegacySkinRequest, string> SkinAddress = null!;
}
public sealed class LegacyLaunchSkins<TTask> {
    private readonly LegacyLaunchSkinHost<TTask> host;
    public LegacyLaunchSkins(LegacyLaunchSkinHost<TTask> host) => this.host = host;
    public LegacySkinRequest Input(string Kind) => Kind == "Legacy" ? OfflineInput() : host.AccountInput(Kind);
    public string OfflineAccountName() => (host.OfflinePageReloaded() ? host.OfflineName() : host.ReadString("LoginLegacyName").BeforeFirst("¨")).Replace("¨", "").Trim();
    private LegacySkinRequest OfflineInput() {
        string player = OfflineAccountName();
        return host.OfflineLibrarySkin?.Invoke(player) is { } file ? new("4", file) : new("0", player);
    }
    public string OfflineDefaultSkin(string player) => host.ImagePath() + "Skins/" + host.SkinSex(host.OfflineUuid(player)) + ".png";
    public void Official(TTask Data, string Kind) {
        Thread worker = Thread.CurrentThread;
        LegacySkinRequest request = host.Input(Data);
        ClearWhileCurrent(Data, Kind, request, worker);
        string user = request.Name;
        string fallback = Kind == "Auth" ? host.ImagePath() + "Skins/Steve.png" : OfflineDefaultSkin(user);
        string path;
        bool fetched = false;
        string description = Kind == "Ms" ? "微软正版" : Kind == "Nide" ? "统一通行证" : " Authlib-Injector";
        if (string.IsNullOrEmpty(user)) {
            Logger.Info("获取" + description + "皮肤失败，ID 为空");
            Finish(Data, Kind, request, fallback, worker);
            return;
        }
        try {
            string address = host.SkinAddress(Kind, request);
            if (!IsCurrent(Data, request, worker)) return;
            path = host.DownloadSkin(address);
            fetched = true;
        } catch (Exception error) {
            if (error.IsCanceled() || !IsCurrent(Data, request, worker)) return;
            path = Kind == "Ms" ? fallback : host.ImagePath() + "Skins/Steve.png";
            if (error.GetDisplay(false).Contains("(429)")) {
                Logger.Error("获取" + (Kind == "Ms" ? "正版" : description) + $"皮肤失败（{user}）：获取皮肤太过频繁，请 5 分钟后再试！", LogBehavior.Toast);
            } else if (error.GetDisplay(false).Contains("未设置自定义皮肤")) {
                Logger.Info("用户未设置自定义皮肤，跳过皮肤加载");
            } else Logger.Error(error, "获取" + description + $"皮肤失败（{user}）", LogBehavior.Toast);
        }
        Finish(Data, Kind, request, path, worker, fetched);
    }

    private bool IsCurrent(TTask task, LegacySkinRequest request, Thread worker) => !host.Canceled(task, worker) && host.Input(task) == request;

    private void ClearWhileCurrent(TTask task, string kind, LegacySkinRequest request, Thread worker) => host.Dispatch(() => {
        if (IsCurrent(task, request, worker)) host.ClearSkin(kind);
    });

    private void Finish(TTask task, string kind, LegacySkinRequest request, string path, Thread worker, bool fetched = false) {
        if (!IsCurrent(task, request, worker)) return;
        host.Output(task, path);
        host.Dispatch(() => {
            if (!IsCurrent(task, request, worker)) return;
            if (host.PageExists(kind)) host.RenderSkin(kind, request, path, fetched);
            else host.ResetInput(task);
        });
    }
    public void Offline(TTask data) {
        Thread worker = Thread.CurrentThread;
        LegacySkinRequest request = host.Input(data);
        ClearWhileCurrent(data, "Legacy", request, worker);
        string path = request.Name == "4" && !string.IsNullOrEmpty(request.Id) && File.Exists(request.Id)
            ? request.Id
            : OfflineDefaultSkin(request.Name == "0" ? request.Id : OfflineAccountName());
        Finish(data, "Legacy", request, path, worker);
    }
}
