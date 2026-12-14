using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text.Json;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class LegacyMinecraftService<TInstance, TFolder, TLibrary, TNetFile, TState, TCard, TFolderKind>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TFolder : LegacyMinecraftFolder<TFolderKind>, new() where TLibrary : LegacyMinecraftLibrary, new()
    where TNetFile : class where TState : struct, Enum where TCard : struct, Enum where TFolderKind : struct, Enum {
    public JToken McAssetsGetIndex(TInstance instance, bool returnLegacyOnError = false, bool checkUrlEmpty = false) {
        string? assetsName = null;
        try {
            while (true) {
                JToken? index = instance.JsonObject["assetIndex"];
                if (index != null && index["id"] != null) return index;
                if (instance.JsonObject["assets"] != null) assetsName = instance.JsonObject["assets"]!.ToString();
                if (checkUrlEmpty && index!["url"] != null) return index;
                if (string.IsNullOrEmpty(instance.InheritName)) break;
                instance = host.Instance.CreateInstance(McFolderSelected + "versions\\" + instance.InheritName);
            }
        } catch { }
        if (returnLegacyOnError) {
            Logger.Info("无法获取资源文件索引下载地址，使用默认的 legacy 下载地址");
            return "{\n \"id\":\"legacy\",\n \"sha1\":\"c0fd82e8ce9fbc93119e40d96d5a4e62cfa3f729\",\n \"size\":134284,\n \"url\":\"https://launchermeta.mojang.com/mc-staging/assets/legacy/c0fd82e8ce9fbc93119e40d96d5a4e62cfa3f729/legacy.json\",\n \"totalSize\":111220701\n}".DeserializeJson()!;
        }
        throw new Exception("该版本不存在资源文件索引信息");
    }

    public string McAssetsGetIndexName(TInstance instance, string? minecraftFolder = null) {
        try {
            while (true) {
                if (instance.JsonObject["assetIndex"] != null && instance.JsonObject["assetIndex"]!["id"] != null)
                    return instance.JsonObject["assetIndex"]!["id"]!.ToString();
                if (instance.JsonObject["assets"] != null) return instance.JsonObject["assets"]!.ToString();
                if (string.IsNullOrEmpty(instance.InheritName)) break;
                instance = host.Instance.CreateInstance(Path.Combine(minecraftFolder ?? McFolderSelected, "versions", instance.InheritName));
            }
        } catch (Exception ex) { Logger.Warn(ex, "获取资源文件索引名失败"); }
        return "legacy";
    }

    private readonly record struct McAssetsToken(string Hash, long Size, string? MappedPath);

    private static JsonDocument ReadAssetIndex(string path) {
        string text = FileUtils.ReadAsString(path);
        try {
            return JsonDocument.Parse(text, new JsonDocumentOptions {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
            });
        } catch (System.Text.Json.JsonException) {
            // Preserve older indexes using Newtonsoft's more permissive syntax.
            return JsonDocument.Parse(text.DeserializeJson<JObject>()!.ToString(Newtonsoft.Json.Formatting.None));
        }
    }

    private List<McAssetsToken> McAssetsListGet(TInstance instance, string minecraftFolder) {
        string indexName = McAssetsGetIndexName(instance, minecraftFolder);
        try {
            string indexPath = Path.Combine(minecraftFolder, "assets", "indexes") + "\\" + indexName + ".json";
            if (!FileUtils.Exists(indexPath)) throw new FileNotFoundException("未找到 Asset Index", indexPath);
            using var document = ReadAssetIndex(indexPath);
            JsonElement json = document.RootElement;
            bool Flag(string key) => json.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null &&
                Conversions.ToBoolean(value.ToString());
            string? mappedRoot = Flag("map_to_resources") ? Path.Combine(instance.ResolveGameDirectory(minecraftFolder), "resources")
                : Flag("virtual") ? Path.Combine(minecraftFolder, "assets", "virtual", "legacy") : null;
            JsonElement objects = json.GetProperty("objects");
            var result = new List<McAssetsToken>(objects.GetPropertyCount());
            foreach (var file in objects.EnumerateObject()) {
                string hash = file.Value.GetProperty("hash").ToString();
                var size = file.Value.GetProperty("size");
                long length = size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes)
                    ? bytes : Conversions.ToLong(size.ToString());
                string? mapped = mappedRoot is null ? null : (mappedRoot + "\\" + file.Name).Replace('/', '\\');
                result.Add(new(hash, length, mapped));
            }
            return result;
        } catch (Exception ex) {
            Logger.Warn(ex, $"获取资源文件列表失败：{indexName}");
            throw;
        }
    }

    public List<TNetFile> McAssetsFixList(TInstance instance, bool checkHash, Action<double>? progressFeed = null, string? minecraftFolder = null) {
        minecraftFolder ??= McFolderSelected;
        string root = Path.Combine(minecraftFolder, "assets", "objects").Replace('/', '\\');
        string LocalPath(McAssetsToken asset) => asset.MappedPath ?? root + "\\" + Strings.Left(asset.Hash, 2) + "\\" + asset.Hash;
        TNetFile Download(McAssetsToken asset, string path) => host.CreateNetFile(
            host.AssetSources($"https://resources.download.minecraft.net/{Strings.Left(asset.Hash, 2)}/{asset.Hash}"), path,
            new FileChecker { ActualSize = asset.Size == 0 ? -1 : asset.Size, Hash = asset.Hash });
        if (checkHash) return McAssetsListGet(instance, minecraftFolder).Select(asset => Download(asset, LocalPath(asset))).ToList();
        List<TNetFile> result = [];
        try {
            List<McAssetsToken> assetsList = McAssetsListGet(instance, minecraftFolder);
            progressFeed?.Invoke(0.04);
            var sizes = ReadObjectSizes(root, assetsList);
            int interval = Math.Max(1, (assetsList.Count + 63) / 64);
            for (int i = 0; i < assetsList.Count; i++) {
                McAssetsToken token = assetsList[i];
                if (i % interval == 0) progressFeed?.Invoke(0.05 + 0.94 * i / assetsList.Count);
                if (sizes is not null && sizes.TryGetValue(token.Hash, out long length) && length >= 0 &&
                    (token.Size == 0 || token.Size == length)) continue;
                string path = LocalPath(token);
                FileInfo file = FileUtils.GetInfo(path);
                if (file.Exists && (token.Size == 0 || token.Size == file.Length)) continue;
                result.Add(Download(token, path));
            }
        } catch (Exception ex) { Logger.Warn(ex, "获取版本缺失的资源文件下载列表失败"); }
        progressFeed?.Invoke(0.99);
        return result;
    }

    // Directory enumeration already returns file sizes on Windows. Use that information
    // for this scan only. Uncertain or missing entries still take the exact-path check.
    private static Dictionary<string, long>? ReadObjectSizes(string root, List<McAssetsToken> assets) {
        if (!OperatingSystem.IsWindows() || assets.Count < 512 || assets[0].MappedPath is not null) return null;
        var groups = new Dictionary<string, int>(256, StringComparer.Ordinal);
        var sizes = new Dictionary<string, long>(assets.Count, StringComparer.Ordinal);
        foreach (var asset in assets) {
            if (asset.Hash.Length != 40 || !Uri.IsHexDigit(asset.Hash[0]) || !Uri.IsHexDigit(asset.Hash[1])) continue;
            if (!sizes.TryAdd(asset.Hash, -1)) continue;
            string prefix = asset.Hash[..2];
            groups[prefix] = groups.GetValueOrDefault(prefix) + 1;
        }
        var options = new EnumerationOptions {
            IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Directory | FileAttributes.ReparsePoint
        };
        foreach (var (prefix, count) in groups) {
            if (count < 4) continue;
            try {
                string folder = PathUtils.ForApi(Path.Combine(root, prefix));
                var files = new FileSystemEnumerable<(string Name, long Size)>(folder,
                    static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.Length), options);
                int inspected = 0;
                foreach (var file in files) {
                    if (++inspected > count * 4 + 64) break;
                    if (file.Name.StartsWith(prefix, StringComparison.Ordinal) && sizes.ContainsKey(file.Name))
                        sizes[file.Name] = file.Size;
                }
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                // Fall through to FileInfo for the remainder of this bucket.
            }
        }
        return sizes;
    }
}
