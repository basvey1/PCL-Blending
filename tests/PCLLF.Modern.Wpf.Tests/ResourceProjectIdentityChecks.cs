using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Modern.Wpf.Tests;

internal static class ResourceProjectIdentityChecks {
    internal static void Run() {
        ResourceWikiIdentityChecks.Run();
        var projects = new Dictionary<string, ResourceProjectModel>();
        var versions = new ResourceVersionListCache<ResourceVersionModel>();
        var requests = new List<string>();
        var versionServices = new ResourceVersionServices { MirrorUrl = value => value, DebugMode = () => false, ImageRoot = () => "" };
        ResourceVersionModel Version() => new(versionServices);
        bool expandedResponse = false;
        bool evictDuringDependencyLoad = false;
        var services = new ResourceProjectServices {
            ReadVersion = (json, type) => ResourceVersionRules.FromPlatformJson(json, type, Version),
            StoreCache = project => projects[ResourceProjectKey.Get(project.Platform, project.Id)] = (ResourceProjectModel)project,
            MirrorUrl = value => value, AllDrops = () => new List<int>(), ImageRoot = () => "", Info = _ => { }
        };
        ResourceProjectModel Create(JObject json) => new(json, services);
        var pipeline = new ResourceCatalogPipeline<ResourceProjectModel, ResourceVersionModel>(new() {
            ProjectCache = () => projects, VersionCache = () => versions, CreateProject = Create, CreateVersion = Version, Info = _ => { }, Warn = _ => { },
            Request = (url, method, body, _) => {
                requests.Add(url);
                bool cf = url.Contains("curseforge.com");
                if (url.Contains("/files?")) return new JObject { ["pagination"] = new JObject { ["resultCount"] = 1, ["totalCount"] = 1 }, ["data"] = new JArray(CfVersion()) };
                if (url.Contains("/version?")) {
                    var version = MrVersion();
                    if (!expandedResponse) return new JArray(version);
                    version["dependencies"] = new JArray(new JObject { ["dependency_type"] = "required", ["project_id"] = "Dependency1" });
                    var second = MrVersion();
                    second["id"] = "MrV54321";
                    return new JArray(version, second);
                }
                if (cf) return new JObject { ["data"] = method is null ? Metadata(ResourcePlatforms.CurseForge) : new JArray(Metadata(ResourcePlatforms.CurseForge)) };
                if (url.Contains("Dependency1")) {
                    if (evictDuringDependencyLoad) versions.Store("other-project", new() { Version() });
                    var dependency = Metadata(ResourcePlatforms.Modrinth);
                    dependency["Id"] = "Dependency1";
                    return new JArray(dependency);
                }
                return url.Contains("/projects?") ? new JArray(Metadata(ResourcePlatforms.Modrinth)) : Metadata(ResourcePlatforms.Modrinth);
            }
        });
        var cf = pipeline.FromProjectId("123", ResourcePlatforms.CurseForge);
        var mr = pipeline.FromProjectId("123", ResourcePlatforms.Modrinth);
        Check(cf.Platform == ResourcePlatforms.CurseForge && mr.Platform == ResourcePlatforms.Modrinth && !cf.Equals(mr) && !cf.IsLike(mr), "Same ID merged two providers");
        Check(new HashSet<ResourceProjectModel> { cf, mr, Create(Metadata(ResourcePlatforms.CurseForge)) }.Count == 2, "Project equality/hash lost platform identity");
        var cfVersions = pipeline.VersionsFromProjectId("123", ResourcePlatforms.CurseForge);
        var mrVersions = pipeline.VersionsFromProjectId("123", ResourcePlatforms.Modrinth);
        Check(cfVersions.Single().Id == "9001" && mrVersions.Single().Id == "MrV12345", "Version cache returned the other provider's file");
        Check(ReferenceEquals(cfVersions, pipeline.VersionsFromProjectId("123", ResourcePlatforms.CurseForge)) && requests.Count == 4, "Repeated query did not use the correct provider cache");
        Check(pipeline.FromProjectIds(new[] { "123" }, ResourcePlatforms.CurseForge).Single().Platform == ResourcePlatforms.CurseForge &&
            pipeline.FromProjectIds(new[] { "123" }, ResourcePlatforms.Modrinth).Single().Platform == ResourcePlatforms.Modrinth && requests.Count == 4, "Batch cache lookup crossed providers");
        projects.Clear();
        Check(pipeline.FromProjectIds(new[] { "123" }, ResourcePlatforms.CurseForge).Single().Platform == ResourcePlatforms.CurseForge &&
            pipeline.FromProjectIds(new[] { "123" }, ResourcePlatforms.Modrinth).Single().Platform == ResourcePlatforms.Modrinth, "Batch platform response was mis-cached");
        projects[ResourceProjectKey.Get(ResourcePlatforms.CurseForge, "123")] = mr;
        Check(pipeline.FromProjectId("123", ResourcePlatforms.CurseForge).Platform == ResourcePlatforms.CurseForge, "A cache hit with mismatched platform was trusted");
        versions.Store("123", new()); versions.InvalidateProject("123"); Check(versions.Snapshot().Length == 0, "Invalidation left a raw or provider-specific stale version list");
        Check(pipeline.VersionsFromProjectId("123", ResourcePlatforms.Modrinth).Single().Id == "MrV12345" && pipeline.VersionsFromProjectId("123", ResourcePlatforms.CurseForge).Single().Id == "9001", "Invalidated providers did not re-fetch their own versions");
        CheckVersionCacheBounds(Version);
        expandedResponse = true;
        versions = new ResourceVersionListCache<ResourceVersionModel>(maxProjects: 1, maxVersions: 1);
        var oversized = pipeline.VersionsFromProjectId("123", ResourcePlatforms.Modrinth);
        Check(oversized.Count == 2 && oversized[0].Dependencies.SequenceEqual(new[] { "Dependency1" }) &&
            versions.Snapshot().Length == 0, "An oversized version response must remain complete and resolve dependencies without being cached");
        projects.Remove(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "Dependency1"));
        versions = new ResourceVersionListCache<ResourceVersionModel>(maxProjects: 1, maxVersions: 2);
        evictDuringDependencyLoad = true;
        var evicted = pipeline.VersionsFromProjectId("123", ResourcePlatforms.Modrinth);
        Check(evicted.Count == 2 && evicted[0].Dependencies.SequenceEqual(new[] { "Dependency1" }) &&
            versions.Snapshot().Single().Key == "other-project", "Evicting an in-use version list must not interrupt dependency resolution");
        Check(ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "AbCd1234") != ResourceProjectKey.Get(ResourcePlatforms.Modrinth, "abcd1234"), "Cache key lowercased Modrinth IDs");
        var rawMr = new JObject { ["id"] = "Exact123", ["slug"] = "fixture", ["title"] = "Compatibility fixture", ["description"] = "fixture", ["updated"] = new DateTime(2024, 1, 1),
            ["downloads"] = 0, ["project_type"] = "mod", ["categories"] = new JArray("fabric"), ["versions"] = new JArray("AbCd1234") };
        Check(Create(rawMr).KnownGameVersions.Count == 0, "Modrinth /project version IDs became game compatibility");
        rawMr["versions"] = new JArray("1.20.1", "AbCd1234");
        Check(Create(rawMr).KnownGameVersions.SequenceEqual(new[] { "1.20.1" }), "Validated game labels in search-hit versions were discarded or mixed with version IDs");
        rawMr["game_versions"] = new JArray("1.21.1", "1.21.11");
        var known = Create(rawMr); var restored = Create(known.ToJson());
        Check(restored.KnownGameVersions.SequenceEqual(new[] { "1.21.1", "1.21.11" }) && McVersion.VersionToDrop("1.21.1") == McVersion.VersionToDrop("1.21.11"), "Exact compatibility was lost to a coarse Drop during cache serialization");
        Console.WriteLine("PASS resource catalog identity: real project/batch/version pipeline with synthetic CF/MR responses for the same ID, platform-aware equality/hash, correct cached re-query, mismatched-hit rejection and all-provider invalidation.");
    }

    private static void CheckVersionCacheBounds(Func<ResourceVersionModel> createVersion) {
        var cache = new ResourceVersionListCache<ResourceVersionModel>(maxProjects: 2, maxVersions: 5);
        List<ResourceVersionModel> Versions(int count) => Enumerable.Range(0, count).Select(_ => createVersion()).ToList();
        var retained = Versions(2);
        cache.Store("first", retained);
        cache.Store("old", Versions(2));
        Check(cache.TryGetValue("first", out var used) && ReferenceEquals(used, retained), "Cache lookup must keep the same list");
        cache.Store("latest", Versions(1));
        Check(!cache.TryGetValue("old", out _) && cache.Snapshot().Length == 2, "Project limit did not evict the least recently used list");
        cache.Store("large", Versions(5));
        Check(cache.Snapshot().Single().Key == "large" && retained.Count == 2, "The total version limit must evict old lists without changing them");
        cache.Store("large", Versions(6));
        Check(cache.Snapshot().Length == 0, "An oversized replacement must not retain the stale cached list");
        Parallel.For(0, 128, index => {
            string key = index.ToString();
            cache.Store(key, Versions(index % 5 + 1));
            cache.TryGetValue(key, out _);
        });
        var entries = cache.Snapshot();
        Check(entries.Length is > 0 and <= 2 && entries.Sum(entry => entry.Value.Count) <= 5,
            "Concurrent writes exceeded the resource version cache budget");
        cache.Clear();
        Check(cache.Snapshot().Length == 0, "Cache clear left resource version lists");
        Console.WriteLine("PASS resource version cache count, total entries, LRU, oversized lists and concurrent eviction.");
    }
    private static JObject Metadata(ResourcePlatforms platform) => new() {
        ["Platform"] = (int)platform, ["Types"] = (int)ResourceTypes.Mod, ["Id"] = "123", ["Slug"] = "same-slug", ["RawName"] = "Same display name",
        ["Description"] = "Synthetic platform project", ["LastUpdate"] = new DateTime(2024, 1, 1), ["DownloadCount"] = 0, ["Tags"] = new JArray("fixture"), ["Drops"] = new JArray()
    };
    private static JObject CfVersion() => new() {
        ["gameId"] = 432, ["id"] = 9001, ["displayName"] = "CF fixture", ["fileDate"] = new DateTime(2024, 1, 1), ["releaseType"] = 1, ["downloadCount"] = 0,
        ["fileName"] = "cf.jar", ["fileLength"] = 1, ["hashes"] = new JArray(), ["downloadUrl"] = "https://example.invalid/cf.jar", ["dependencies"] = new JArray(), ["gameVersions"] = new JArray("1.21.1", "fabric")
    };
    private static JObject MrVersion() => new() {
        ["id"] = "MrV12345", ["name"] = "MR fixture", ["version_number"] = "1", ["date_published"] = new DateTime(2024, 1, 1), ["version_type"] = "release", ["downloads"] = 0,
        ["files"] = new JArray(new JObject { ["filename"] = "mr.jar", ["url"] = "https://example.invalid/mr.jar", ["size"] = 1, ["hashes"] = new JObject() }),
        ["loaders"] = new JArray("fabric"), ["game_versions"] = new JArray("1.21.1"), ["dependencies"] = new JArray()
    };
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
