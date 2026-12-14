// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;

namespace PCL;

/// <summary>
/// The background picture bound to each account or character: shown on the rail's account card for the account in
/// use and on that account's card in the account switcher. Keys combine the sign-in kind with the account's own
/// identity ("ms:" + Microsoft name, "offline:" + player name, "site:" + skin-site character key).
/// Pictures are copied under the launcher's data folder, so the original file may be moved or deleted.
/// </summary>
internal static class AccountCardPictures
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);
    private const int CacheLimit = 12;
    private static readonly LinkedList<string> Recent = new();
    private static void Remember(string key, ImageSource? picture)
    {
        Recent.Remove(key);
        Recent.AddFirst(key);
        Cache[key] = picture;
        if (Recent.Count <= CacheLimit) return;
        Cache.Remove(Recent.Last!.Value);
        Recent.RemoveLast();
    }
    private static string Folder => Path.Combine(MeloongCore.Paths.Base, "PCL", "AccountCards");
    // Before pictures were bound to accounts there was one card picture; it moves to the first account that shows it.
    private static string LegacyPath => Path.Combine(MeloongCore.Paths.Base, "PCL", "AccountCardBackground");

    /// <summary>Raised on the UI thread with the binding key whose picture was set or cleared.</summary>
    internal static event Action<string>? Changed;

    internal static string KeyFor(string kind, string identity) => kind + ":" + identity;


    /// <summary>The UUID an offline player launches with.</summary>
    internal static string? OfflineUuid(string? player) => string.IsNullOrWhiteSpace(player) ? null :
        global::Microsoft.VisualBasic.CompilerServices.Conversions.ToString(ModLaunch.McLoginLegacyUuid(player));

    /// <summary>The first and last four characters of a UUID, the middle elided: "a1b2....9f0e".</summary>
    internal static string? ShortUuid(string? uuid)
    {
        string compact = (uuid ?? string.Empty).Replace("-", string.Empty).Trim();
        if (compact.Length == 0) return null;
        return compact.Length <= 8 ? compact : compact[..4] + "...." + compact[^4..];
    }

    private static string PathFor(string key) =>
        Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant());

    internal static bool TryGetCached(string key, out ImageSource? picture)
    {
        if (!Cache.TryGetValue(key, out picture)) return false;
        if (Recent.First?.Value != key && Recent.Find(key) is { } entry) {
            Recent.Remove(entry);
            Recent.AddFirst(entry);
        }
        return true;
    }

    /// <summary>Reads (and caches) the picture bound to <paramref name="key"/>; null when there is none.</summary>
    internal static async Task<ImageSource?> LoadAsync(string key, bool adoptLegacy = false)
    {
        if (TryGetCached(key, out var cached)) return cached;
        string path = PathFor(key);
        ImageSource? picture = null;
        try
        {
            picture = await Task.Run(() =>
            {
                if (adoptLegacy && !File.Exists(path) && File.Exists(LegacyPath))
                {
                    Directory.CreateDirectory(Folder);
                    File.Move(LegacyPath, path);
                }
                return File.Exists(path) ? (ImageSource)InstanceResourceStore.LoadImage(path, 720) : null;
            });
        }
        catch (Exception error)
        {
            MeloongCore.Logger.Warn(error, "读取账号卡片背景失败");
        }
        if (TryGetCached(key, out var newer)) return newer;
        Remember(key, picture);
        return picture;
    }

    /// <summary>Lets the player pick a picture for <paramref name="key"/>; it replaces any picture bound before.</summary>
    internal static async Task ChooseAsync(string key, string accountName)
    {
        try
        {
            string? source = MeloongCore.Wpf.Dialogs.SelectFile("为 " + accountName + " 选择账号卡片背景", false,
                filter: new[] { (new[] { "png", "jpg", "jpeg", "bmp", "webp", "gif" }, "图片文件") }).FirstOrDefault();
            if (string.IsNullOrEmpty(source)) return;
            // Decode first, so an unreadable file never replaces the current picture.
            ImageSource picture = await Task.Run(() => (ImageSource)InstanceResourceStore.LoadImage(source, 720));
            Directory.CreateDirectory(Folder);
            File.Copy(source, PathFor(key), overwrite: true);
            Remember(key, picture);
            Changed?.Invoke(key);
        }
        catch (Exception error)
        {
            MeloongCore.Logger.Warn(error, "更换账号卡片背景失败");
            ModMain.Hint("无法使用这张图片：" + error.Message, ModMain.HintType.Red);
        }
    }

    /// <summary>Removes the picture bound to <paramref name="key"/>; the card returns to plain frosted glass.</summary>
    internal static void Clear(string key)
    {
        try
        {
            string path = PathFor(key);
            if (File.Exists(path)) File.Delete(path);
            Remember(key, null);
            Changed?.Invoke(key);
        }
        catch (Exception error)
        {
            MeloongCore.Logger.Warn(error, "去掉账号卡片背景失败");
            ModMain.Hint("无法去掉卡片背景：" + error.Message, ModMain.HintType.Red);
        }
    }
}
