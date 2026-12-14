// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class OrdinaryLaunchAssetChecks {
    internal static void Run(FixtureEnvironment environment) {
        using var scope = new FileTaskScope(environment);
        string game = Path.Combine(scope.Root, "ordinary");
        scope.SelectMinecraft(game);
        string version = Directory.CreateDirectory(Path.Combine(game, "versions", "fixture")).FullName;
        File.WriteAllText(Path.Combine(version, "fixture.json"),
            """{"id":"fixture","type":"release","mainClass":"fixture.Main","assetIndex":{"id":"fixture"},"libraries":[]}""");
        var instance = new ModMinecraft.McInstance(version) { IsLoaded = true, Version = new McVersion("1.21.1", true) };
        FileTaskScope.CacheInstance(instance);
        string index = Path.Combine(Directory.CreateDirectory(Path.Combine(game, "assets", "indexes")).FullName, "fixture.json");
        var objects = new JObject();
        var files = new List<string>();
        for (int i = 0; i < 3072; i++) {
            byte[] payload = Encoding.UTF8.GetBytes($"asset-{i:D5}");
            string hash = Convert.ToHexStringLower(SHA1.HashData(payload));
            string folder = Path.Combine(game, "assets", "objects", hash[..2]);
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, hash);
            File.WriteAllBytes(path, payload);
            files.Add(path);
            objects.Add($"minecraft/sounds/test-{i}.ogg", new JObject { ["hash"] = hash, ["size"] = payload.Length });
        }
        File.WriteAllText(index, new JObject { ["objects"] = objects }.ToString(Newtonsoft.Json.Formatting.None));
        var service = Native.Field(typeof(ModMinecraft), "Service").GetValue(null)!;
        var method = Native.Method(service.GetType(), "McAssetsFixList");
        int reports = 0;
        double progress = 0;
        List<ModNet.NetFile> Scan(bool strict = false) {
            reports = 0;
            progress = 0;
            Action<double> report = value => {
                Native.Check(value >= progress, "Asset progress went backwards.");
                progress = value;
                reports++;
            };
            return (List<ModNet.NetFile>)method.Invoke(service, [instance, strict, report, game])!;
        }
        for (int pass = 0; pass < 6; pass++) {
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            var clock = Stopwatch.StartNew();
            var missing = Scan();
            clock.Stop();
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            Native.Check(missing.Count == 0 && progress == .99, "Complete assets were queued for download.");
            Native.Check(reports <= 66, "The launch scan reported progress per file.");
            Console.WriteLine($"Asset scan {pass}: {clock.Elapsed.TotalMilliseconds:F2} ms, {allocated} allocated bytes, {reports} progress updates.");
        }
        File.Delete(files[0]);
        File.WriteAllText(files[^1], "short");
        objects.Properties().First().Value["size"] = 0;
        File.WriteAllText(index, new JObject { ["objects"] = objects }.ToString(Newtonsoft.Json.Formatting.None));
        var repair = Scan();
        Native.Check(repair.Select(item => Native.Full(item.LocalPath)).SequenceEqual(new[] { Native.Full(files[0]), Native.Full(files[^1]) }),
            "Missing or resized assets were skipped, or the manifest order changed.");
        Native.Check(Scan(true).Count == files.Count, "The explicit hash check omitted assets.");
        var entry = objects.Properties().First();
        var legacy = new JObject { ["virtual"] = true, ["objects"] = new JObject { [entry.Name] = entry.Value.DeepClone() } };
        File.WriteAllText(index, legacy.ToString());
        string virtualFile = Path.Combine(game, "assets", "virtual", "legacy", entry.Name);
        Native.Check(Native.Full(Scan().Single().LocalPath) == Native.Full(virtualFile), "Virtual assets lost their logical names.");
        legacy["map_to_resources"] = true;
        File.WriteAllText(index, legacy.ToString());
        string mapped = Path.Combine(instance.ResolveGameDirectory(game), "resources", entry.Name);
        Native.Check(Native.Full(Scan().Single().LocalPath) == Native.Full(mapped), "Mapped resources must take precedence over virtual assets.");
        Directory.CreateDirectory(Path.GetDirectoryName(mapped)!);
        File.WriteAllBytes(mapped, new byte[10]);
        legacy["objects"]![entry.Name]!["size"] = "0";
        File.WriteAllText(index, legacy.ToString());
        Native.Check(Scan().Count == 0, "A legacy zero-size entry should only require file presence.");
        environment.AssertNoForbiddenIo();
    }
}
