using System.Collections;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Presentation.Mods;

namespace PCLLF.Native.Facade.Tests;
internal static class ResourceUpdateChecks
{
    private static void C(int line,bool value)=>MapInstallSourceChecks.Check("update",line,value);
    private static object Kind(string name)=>Native.Enum("PCL.InstanceResourceKind",name)!;
    private static object? Updates(string method,params object?[] args)=>Native.Static("PCL.InstanceResourceUpdates",method,args);
    private static object? Value(object item,string name)=>item.GetType().GetField(name,Native.Flags) is { } field?field.GetValue(item):Native.Property(item.GetType(),name).GetValue(item);
    private static bool Has(object item)=>(bool)Value(item,"HasUpdate")!;
    private static string Hash(string file)=>Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
    private static Exception Rejected(Action work){try{work();}catch(Exception error){return error;}throw new InvalidOperationException("Actual resource update unexpectedly accepted invalid work.");}
    private static void Zip(string file,string text){Directory.CreateDirectory(Path.GetDirectoryName(file)!);using ZipArchive zip=ZipFile.Open(file,ZipArchiveMode.Create);using StreamWriter writer=new(zip.CreateEntry("pack.mcmeta").Open());writer.Write(text);}
    internal static void Run(FixtureEnvironment environment)
    {
        MapInstallSourceChecks.Reset("update");using MapInstallResourceScope scope=new(environment,"resource-updates");
        string packs=Path.Combine(scope.Root,"resourcepacks"),original=Path.Combine(packs,"My selected pack.zip"),download=Path.Combine(scope.Root,"download","new.zip"),recycle=Path.Combine(scope.Root,"PCL","ResourceRecycle","ResourcePacks");
        Zip(original,"{\"pack\":{\"pack_format\":15,\"description\":\"Original\"}}");Zip(download,"{\"pack\":{\"pack_format\":15,\"description\":\"Updated\"}}");
        string oldHash=Hash(original),newHash=Hash(download);byte[] oldBytes=File.ReadAllBytes(original);long newSize=new FileInfo(download).Length;
        object packKind=Kind("ResourcePacks"),shaderKind=Kind("ShaderPacks");IList items=(IList)Native.Static("PCL.InstanceResourceStore","Scan",packs,packs,packKind,CancellationToken.None)!;
        JObject old=JObject.Parse("""{"id":"old","project_id":"project","name":"Version 1","version_number":"1.0","date_published":"2025-01-01T00:00:00Z","version_type":"release","downloads":1,"game_versions":["1.20.1"],"loaders":["minecraft"],"dependencies":[],"files":[]}""");
        JObject FileData(string name,string hash,long size)=>new(){["filename"]=name,["url"]="https://cdn.modrinth.com/data/project/"+name,["size"]=size,["primary"]=true,["hashes"]=new JObject{["sha1"]=hash}};
        old["files"]=new JArray(FileData("Old.zip",oldHash,oldBytes.Length));JObject candidate=(JObject)old.DeepClone();candidate["id"]="new";candidate["name"]="Version 2";candidate["version_number"]="2.0";candidate["date_published"]="2025-02-01T00:00:00Z";candidate["files"]=new JArray(FileData("New.zip",newHash,newSize));
        JObject cfOld=JObject.Parse("""{"id":1234567,"gameId":432,"modId":42,"displayName":"CF 1","fileName":"Old.zip","fileDate":"2025-01-01T00:00:00Z","releaseType":1,"downloadCount":1,"gameVersions":["1.20.1"],"downloadUrl":"https://edge.forgecdn.net/files/1234/567/Old.zip","fileFingerprint":7,"dependencies":[],"isAvailable":true}""");
        cfOld["fileLength"]=oldBytes.Length;cfOld["hashes"]=new JArray(new JObject{["algo"]=1,["value"]=oldHash});JObject cfNew=(JObject)cfOld.DeepClone();cfNew["id"]=1234568;cfNew["displayName"]="CF 2";cfNew["fileName"]="New.zip";cfNew["fileLength"]=newSize;cfNew["fileDate"]="2025-02-01T00:00:00Z";cfNew["downloadUrl"]="https://edge.forgecdn.net/files/1234/568/New.zip";cfNew["hashes"]=new JArray(new JObject{["algo"]=1,["value"]=newHash});
        string mode="modrinth",projectType="resourcepack";List<string> calls=new();
        Func<string,HttpMethod,string,JToken> request=(url,method,body)=>{
            calls.Add(url);JToken answer;
            if(url=="https://api.modrinth.com/v2/version_files")answer=mode=="modrinth"?new JObject{[oldHash]=old.DeepClone()}:new JObject();
            else if(url.StartsWith("https://api.modrinth.com/v2/projects?",StringComparison.Ordinal))answer=new JArray(new JObject{["id"]="project",["title"]="Matched pack",["project_type"]=projectType});
            else if(url=="https://api.modrinth.com/v2/version_files/update_individual"){C(66,body.Contains("1.20.1",StringComparison.Ordinal)&&body.Contains(projectType=="shader"?"iris":"minecraft",StringComparison.Ordinal)&&body.Contains("version_types",StringComparison.Ordinal));answer=new JObject{[oldHash]=candidate.DeepClone()};}
            else if(url=="https://api.curseforge.com/v1/fingerprints/432"){if(mode=="failure")throw new IOException("Synthetic API outage");answer=new JObject{["data"]=new JObject{["exactMatches"]=mode=="curseforge"?new JArray(new JObject{["id"]=42,["file"]=cfOld.DeepClone()}):new JArray()}};}
            else if(url=="https://api.curseforge.com/v1/mods")answer=JObject.Parse("""{"data":[{"id":42,"name":"CF pack","isAvailable":true,"allowModDistribution":true,"links":{"websiteUrl":"https://www.curseforge.com/minecraft/texture-packs/fixture"}}]}""");
            else if(url.StartsWith("https://api.curseforge.com/v1/mods/42/files?",StringComparison.Ordinal)){C(75,url.Contains("gameVersion=1.20.1",StringComparison.Ordinal));answer=new JObject{["data"]=new JArray(cfNew.DeepClone()),["pagination"]=new JObject{["totalCount"]=1}};}
            else throw new InvalidOperationException("Unexpected controlled API request: "+url);
            return answer;
        };
        Func<string,uint> fingerprint=_=>7;
        IList Check(object? kind=null)=>(IList)Updates("Check",packs,items,kind??packKind,"1.20.1",CancellationToken.None,request,fingerprint)!;
        Action<List<ModNet.NetFile>,CancellationToken> downloader=(files,token)=>{foreach(ModNet.NetFile file in files){token.ThrowIfCancellationRequested();File.Copy(download,file.LocalPath);}};
        void Install(IList infos,Action<List<ModNet.NetFile>,CancellationToken>? transfer=null,CancellationToken token=default)=>Updates("Install",packs,infos,packKind,"1.20.1",token,transfer??downloader);
        IList result=Check();C(82,result.Count==1&&Has(result[0]!)&&(string)Value(Value(result[0]!,"UpdateVersion")!,"Hash")! ==newHash);
        foreach(string field in new[]{"game_versions","loaders","project_id","version_type","date_published"}){JToken saved=candidate[field]!.DeepClone();candidate[field]=field switch{"game_versions"=>new JArray("1.21.1"),"loaders"=>new JArray("fabric"),"project_id"=>new JValue("foreign"),"version_type"=>new JValue("alpha"),_=>new JValue("2024-01-01T00:00:00Z")};C(87,!Has(Check()[0]!));candidate[field]=saved;}
        projectType="mod";C(90,!Has(Check()[0]!));projectType="resourcepack";
        old["files"]![0]!["primary"]=false;((JArray)old["files"]!).Add(new JObject{["filename"]="Primary.zip",["primary"]=true,["hashes"]=new JObject{["sha1"]=new string('a',40)}});C(92,!Has(Check()[0]!));old["files"]=new JArray(old["files"]![0]!.DeepClone());old["files"]![0]!["primary"]=true;
        mode="curseforge";result=Check();C(95,Has(result[0]!)&&(string)Value(Value(result[0]!,"UpdateVersion")!,"Hash")! ==newHash);
        JToken savedHash=cfOld["hashes"]!.DeepClone();cfOld["hashes"]=new JArray(new JObject{["algo"]=1,["value"]=new string('a',40)});C(97,!Has(Check()[0]!));cfOld["hashes"]=savedHash;
        JToken savedUrl=cfNew["downloadUrl"]!.DeepClone();cfNew["downloadUrl"]=null;C(99,!Has(Check()[0]!));cfNew["downloadUrl"]=savedUrl;
        JToken savedGames=cfNew["gameVersions"]!.DeepClone();cfNew["gameVersions"]=new JArray("1.21.1");C(101,!Has(Check()[0]!));cfNew["gameVersions"]=savedGames;
        mode="failure";C(102,((string)Value(Check()[0]!,"Status")!).Contains("CurseForge",StringComparison.Ordinal));
        mode="modrinth";projectType="shader";old["loaders"]=new JArray("iris","optifine");candidate["loaders"]=new JArray("iris","optifine");C(105,Has(Check(shaderKind)[0]!));
        projectType="resourcepack";old["loaders"]=new JArray("minecraft");candidate["loaders"]=new JArray("minecraft");result=Check();
        C(109,(string)Updates("FileHash",download,false)! ==newHash);C(110,(string)Value(Value(result[0]!,"UpdateVersion")!,"Hash")! ==newHash&&Convert.ToInt64(Value(Value(result[0]!,"UpdateVersion")!,"Size"))==newSize);
        Install(result);C(112,Hash(original)==newHash);C(113,!File.Exists(Path.Combine(packs,"New.zip")));
        C(115,!Directory.Exists(recycle));
        File.WriteAllBytes(original,oldBytes);items=(IList)Native.Static("PCL.InstanceResourceStore","Scan",packs,packs,packKind,CancellationToken.None)!;result=Check();
        Action<List<ModNet.NetFile>,CancellationToken> corrupt=(files,_)=>{foreach(ModNet.NetFile file in files)File.WriteAllText(file.LocalPath,"corrupt-download");};C(119,Rejected(()=>Install(result,corrupt)) is not null);C(120,Hash(original)==oldHash);
        IOException sentinel=new("Synthetic download failure");Action<List<ModNet.NetFile>,CancellationToken> failed=(_,_)=>throw sentinel;Exception observed=Rejected(()=>Install(result,failed));C(122,ReferenceEquals(observed,sentinel));
        using(CancellationTokenSource canceled=new()){canceled.Cancel();C(124,Rejected(()=>Install(result,token:canceled.Token)) is OperationCanceledException);}
        File.AppendAllText(original,"changed-after-check");C(126,Rejected(()=>Install(result)) is not null);C(127,!Directory.EnumerateDirectories(packs,".pcl-import-*").Any());
        MapInstallSourceChecks.Complete("update");environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS native resource-updates: real Main MR/CF matching, direct replacement without recycle copies, error/cancel/stale filename preservation; injected transport only, no HTTP.");
        ModUpdateWithNewRequiredDependency(scope.Root);
        ModUpdateRollsBack(scope.Root);
        ModUpdateAcrossDirectories(scope.Root);
        LocalModSortChecks.Run(environment);
    }

    private static void ModUpdateAcrossDirectories(string root)
    {
        string fixture = Path.Combine(root, "mod-update-across-directories");
        string mods = Path.Combine(fixture, "mods");
        string versionMods = Path.Combine(mods, "1.12.2");
        string cache = Path.Combine(fixture, "mods-cache");
        Directory.CreateDirectory(versionMods);
        string first = Path.Combine(mods, "shared-1.jar");
        string second = Path.Combine(versionMods, "shared-1.jar");
        ModJar(first, "first", "1");
        ModJar(second, "second", "1");

        var plan = new LegacyLocalModFiles<LocalResourceFile, ResourceProject, ResourceVersion, ModNet.NetFile>(
            [Update(first), Update(second)], () => cache, (version, path) => new ModNet.NetFile(version.DownloadUrls, path));
        try {
            var files = plan.Files.Select(file => file.LocalPath).ToArray();
            Native.Check(files.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2 &&
                files.All(path => Path.GetFileName(path) == "shared-2.jar"),
                "Distinct update destinations need independent downloads that keep their original filenames.");
            Directory.CreateDirectory(Path.GetDirectoryName(files[0])!);
            Directory.CreateDirectory(Path.GetDirectoryName(files[1])!);
            ModJar(files[0], "first", "2");
            ModJar(files[1], "second", "2");
            string firstHash = Hash(files[0]), secondHash = Hash(files[1]);
            plan.Replace(() => { }, () => { }, CancellationToken.None);
            Native.Check(!File.Exists(first) && !File.Exists(second) &&
                Hash(Path.Combine(mods, "shared-2.jar")) == firstHash &&
                Hash(Path.Combine(versionMods, "shared-2.jar")) == secondHash,
                "The batch did not publish each downloaded mod to its own original directory.");
        } finally { plan.Clean(); }
        Native.Check(!Directory.EnumerateFileSystemEntries(Path.Combine(cache, "mods")).Any(),
            "The batch left its download staging directories behind.");

        ModJar(first, "first", "1");
        var collision = Rejected(() => _ = new LegacyLocalModFiles<LocalResourceFile, ResourceProject, ResourceVersion, ModNet.NetFile>(
            [Update(first), Update(Path.Combine(mods, "shared-2.jar"), "shared-2.jar")],
            () => cache, (version, path) => new ModNet.NetFile(version.DownloadUrls, path)));
        Native.Check(collision is IOException && collision.Message.Contains("重复目标文件", StringComparison.Ordinal),
            "Different origin paths with the same final destination must still be rejected.");
        Console.WriteLine("PASS batch mod updates with the same filename in different directories, staging cleanup, and real destination collision.");

        static LocalResourceFile Update(string path, string oldName = "shared-1.jar") => new(path) {
            ProjectVersion = new ResourceVersion { FileName = oldName },
            UpdateFile = new ResourceVersion { FileName = "shared-2.jar", DownloadUrls = ["https://cdn.modrinth.com/data/fixture/version.jar"] }
        };
    }

    private static void ModUpdateRollsBack(string root)
    {
        string fixture = Path.Combine(root, "mod-update-rollback");
        string mods = Path.Combine(fixture, "game", "mods");
        Directory.CreateDirectory(mods);
        string first = Path.Combine(mods, "provider-1.jar");
        string second = Path.Combine(mods, "sample-disabled.jar.disabled");
        ModJar(first, "provider", "1");
        ModJar(second, "sample", "1");
        string firstHash = Hash(first), secondHash = Hash(second);
        var plan = new LegacyLocalModFiles<LocalResourceFile, ResourceProject, ResourceVersion, ModNet.NetFile>(
            [Entry(first, "provider-1.jar", "provider-2.jar"), Entry(second, "sample-disabled.jar", "sample-enabled.jar")],
            () => fixture, (version, path) => new ModNet.NetFile(version.DownloadUrls, path));
        try {
            string firstDownload = plan.Files[0].LocalPath;
            string secondDownload = plan.Files[1].LocalPath;
            Directory.CreateDirectory(Path.GetDirectoryName(firstDownload)!);
            Directory.CreateDirectory(Path.GetDirectoryName(secondDownload)!);
            ModJar(firstDownload, "provider", "2");
            ModJar(secondDownload, "sample", "2");
            Native.Check(Path.GetFileName(secondDownload) == "sample-enabled.jar.disabled",
                "A changed filename token also replaced the disabled marker.");
            using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                Native.Check(Rejected(() => plan.Replace(() => { }, () => { }, CancellationToken.None)) is IOException,
                    "The locked second mod did not stop the transaction.");
            }
            Native.Check(Hash(first) == firstHash && Hash(second) == secondHash &&
                Directory.GetFiles(mods).Length == 2 && Directory.GetDirectories(mods).Length == 0 &&
                plan.FinishedFileNames.Count == 0,
                "A failed batch did not restore the first mod or clean its temporary copies.");

            Exception altered = Rejected(() => plan.Replace(() => { },
                () => File.AppendAllText(firstDownload, "changed after dependency check"), CancellationToken.None));
            Native.Check(altered is IOException && altered.Message.Contains("下载文件发生变化", StringComparison.Ordinal) &&
                Hash(first) == firstHash && Hash(second) == secondHash &&
                Directory.GetFiles(mods).Length == 2 && Directory.GetDirectories(mods).Length == 0,
                "A staged candidate changed after inspection and reached the installed files.");
        } finally { plan.Clean(); }
        Console.WriteLine("PASS native Mod update transaction: disabled suffix preserved, a locked second mod rolls back the batch, and changed checked downloads cannot replace originals.");

        static LocalResourceFile Entry(string path, string oldName, string newName) => new(path) {
            ProjectVersion = new ResourceVersion { FileName = oldName },
            UpdateFile = new ResourceVersion { FileName = newName, DownloadUrls = ["https://cdn.modrinth.com/data/fixture/version.jar"] }
        };
    }

    private static void ModUpdateWithNewRequiredDependency(string root)
    {
        string fixture = Path.Combine(root, "mod-update-required-dependency");
        var owner = BackupResourceChecks.Instance(Path.Combine(fixture, "game", "versions", "neoforge-fixture"));
        owner.Version = new McVersion("1.21.1", true);
        owner.Version.ModLoaderVersions[ModLoaders.NeoForge] = "21.1.265";
        string mods = Path.Combine(owner.PathIndie, "mods");
        Directory.CreateDirectory(mods);
        string old = Path.Combine(mods, "beyonddimensions-0.7.30.jar");
        string candidate = Path.Combine(fixture, "beyonddimensions-0.8.10.jar");
        ModJar(old, "beyonddimensions", "0.7.30");
        ModJar(candidate, "beyonddimensions", "0.8.10", """
            [[dependencies.beyonddimensions]]
            modId="compixel"
            type="required"
            versionRange="[0.1.12,0.2)"
            side="BOTH"
            """);
        string originalHash = Hash(old);
        var selected = new LocalResourceFile(old) {
            ProjectVersion = new ResourceVersion { FileName = Path.GetFileName(old) },
            UpdateFile = new ResourceVersion {
                FileName = Path.GetFileName(candidate), Size = (int)new FileInfo(candidate).Length,
                Hash = Hash(candidate), DownloadUrls = ["https://cdn.modrinth.com/data/fixture/version.jar"]
            }
        };
        var previousInstance = LauncherInstanceContext.Instance;
        var profileRoot = Native.Property(Native.Type("PCL.LocalGameData"), "TestRoot");
        object? previousProfile = profileRoot.GetValue(null);
        try {
            profileRoot.SetValue(null, Path.Combine(fixture, "profile"));
            LauncherInstanceContext.Instance = owner;
            var page = new PageInstanceMod();
            object host = Native.Get(Native.Get(page, "Native")!, "host")!;
            Action<CancellationToken>? replace = null;
            Action<LegacyModUpdateJob>? onStateChanged = null;
            string? dialogue = null;
            string? hint = null;
            int captures = 0;
            var reachedCapture = new InvalidOperationException("Reached history capture");
            Native.Set(host, "HistoryBusy", new Func<bool>(() => false));
            Native.Set(host, "ModpackMode", new Func<bool>(() => false));
            Native.Set(host, "ReadBoolean", new Func<string, bool>(_ => true));
            Native.Set(host, "TempPath", new Func<string>(() => fixture + Path.DirectorySeparatorChar));
            Native.Set(host, "UpdatingFolders", new Func<List<string>>(() => []));
            Native.Set(host, "LoaderRun", new Func<int, bool>(_ => false));
            Native.Set(host, "RefreshDownloadButton", new Action(() => { }));
            Native.Set(host, "RibbleDownloadButton", new Action(() => { }));
            Native.Set(host, "Background", new Action<Action, string, ThreadPriority>((_, _, _) => { }));
            Native.Set(host, "Hint", new Action<string, int, bool>((message, _, _) => hint = message));
            Native.Set(host, "Message", new Func<string, string, string, string, bool, int>((body, title, _, _, _) => {
                Native.Check(title is "Mod 更新需要核对" or "核对新版必需前置", "A blocked update did not show its dependency dialog.");
                dialogue = body;
                return 1;
            }));
            Native.Set(host, "CaptureHistory", new Action<ModMinecraft.McInstance, string, CancellationToken>((_, _, _) => {
                captures++;
                throw reachedCapture;
            }));
            Native.Set(host, "CreateUpdateJob", new Func<Func<string>, List<ModNet.NetFile>, double, Action<CancellationToken>, LegacyModUpdateJob>((_, files, _, apply) => {
                string staged = files.Single().LocalPath;
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                File.Copy(candidate, staged, true);
                replace = apply;
                return new LegacyModUpdateJob { Start = () => { }, AddTaskbar = () => { }, SetOnStateChanged = changed => onStateChanged = changed };
            }));
            // Replay a restart after a failed session write. No launcher watcher
            // survives, but both a damaged journal and an old PID are still on disk.
            string sessions = Directory.CreateDirectory(Path.Combine(fixture, "profile", "world-backup-sessions")).FullName;
            string damaged = Path.Combine(sessions, "interrupted.json");
            File.WriteAllText(damaged, "{");
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            long started = current.StartTime.ToUniversalTime().Ticks;
            string journal = Path.Combine(sessions, "record.json");
            var record = new JObject { ["gameFolder"] = owner.PathIndie, ["pid"] = current.Id,
                ["started"] = started - 1, ["legacyJavaLaunch"] = new JObject() };
            File.WriteAllText(journal, record.ToString());
            page.UpdateMods([selected, selected]);
            Native.Check(replace is null && hint?.Contains(Path.Combine(mods, Path.GetFileName(candidate)), StringComparison.OrdinalIgnoreCase) == true,
                "A genuinely conflicting update plan must show the destination before any download. Hint: " + hint);
            page.UpdateMods([selected]);
            Native.Check(replace is not null, "The real bulk update entry did not plan a downloaded replacement.");
            record["started"] = started;
            File.WriteAllText(journal, record.ToString());
            Native.Check(Rejected(() => replace!(CancellationToken.None)).Message.Contains("PID") &&
                captures == 0 && Hash(old) == originalHash, "A running instance was missed between download and replacement.");
            record["started"] = started - 1;
            File.WriteAllText(journal, record.ToString());
            Native.Check(File.ReadAllText(damaged) == "{", "The updater must not remove or rewrite recovery journals.");
            Exception failure = Rejected(() => replace!(CancellationToken.None));
            Native.Check(captures == 0 && failure.Message.Contains("compixel", StringComparison.Ordinal) &&
                failure.Message.Contains("[0.1.12,0.2)", StringComparison.Ordinal),
                "The bulk update should stop before replacing a Mod with a newly missing required dependency: " + failure.Message);
            Native.Check(File.Exists(old) && Hash(old) == originalHash && Directory.GetFiles(mods).Length == 1,
                "Rejected Mod update changed the installed files.");
            onStateChanged!(new LegacyModUpdateJob { State = () => 3, Error = () => new Exception("Replace failed", failure) });
            Native.Check(dialogue?.Contains("compixel", StringComparison.Ordinal) == true,
                "The real Mod update page did not explain the missing dependency.");

            string disabled = Path.Combine(mods, "compixel.jar.disabled");
            ModJar(disabled, "compixel", "0.1.18");
            Native.Check(Rejected(() => replace!(CancellationToken.None)).Message.Contains("compixel", StringComparison.Ordinal),
                "A disabled dependency satisfied the proposed enabled configuration.");

            string enabled = Path.Combine(mods, "compixel.jar");
            ModJar(enabled, "compixel", "0.2.1");
            Native.Check(Rejected(() => replace!(CancellationToken.None)).Message.Contains("版本不匹配", StringComparison.Ordinal),
                "The real update entry accepted an out-of-range dependency.");
            File.Delete(enabled);
            File.Move(disabled, enabled);
            ModJar(Path.Combine(mods, "unrelated.jar"), "unrelated", "1.0.0", """
                [[dependencies.unrelated]]
                modId="already_missing"
                type="required"
                versionRange="*"
                side="BOTH"
                """);
            Native.Check(ReferenceEquals(Rejected(() => replace!(CancellationToken.None)), reachedCapture) && captures == 1,
                "A compatible enabled dependency or an unrelated pre-existing issue blocked the update.");
            Native.Check(Rejected(() => replace!(new CancellationToken(true))) is OperationCanceledException && captures == 1,
                "Cancellation was not observed before the update reached history capture.");
            File.Delete(enabled);
            File.WriteAllText(Path.Combine(mods, "unreadable.jar"), "Incomplete inventory fixture");
            dialogue = null;
            Native.Check(Rejected(() => replace!(CancellationToken.None)) is OperationCanceledException && captures == 1 &&
                dialogue?.Contains("compixel", StringComparison.Ordinal) == true && !dialogue.Contains("already_missing", StringComparison.Ordinal),
                "An incomplete inventory must prompt for the changed declaration only and allow canceling before history capture.");

            // The pack is recognized from its imported source markers with launcher-wide pack mode off.
            File.WriteAllText(Path.Combine(owner.PathVersion, "modrinth.index.json"), "{}");
            dialogue = null;
            Exception packFailure = Rejected(() => replace!(CancellationToken.None));
            Native.Check(packFailure is IOException && packFailure.Message.Contains("整合包", StringComparison.Ordinal) &&
                packFailure.Message.Contains("compixel", StringComparison.Ordinal) &&
                !packFailure.Message.Contains("already_missing", StringComparison.Ordinal) &&
                captures == 1 && dialogue is null && Hash(old) == originalHash,
                "A pack update must fail closed for the new prerequisite and stay silent about the original combination.");
            ModJar(enabled, "compixel", "0.1.18");
            Native.Check(ReferenceEquals(Rejected(() => replace!(CancellationToken.None)), reachedCapture) && captures == 2,
                "An unchanged issue or unreadable mod in the original pack should not block a compatible update.");

            string peer = Path.Combine(mods, "peer.jar");
            ModJar(peer, "peer", "1.0", """
                [[dependencies.peer]]
                modId="beyonddimensions"
                type="required"
                versionRange="[0.7,0.8)"
                side="BOTH"
                """);
            var context = ModDependencyInspector.ContextForInstance(owner);
            var changes = new Dictionary<string, string> { [old] = candidate };
            var reverse = ModDependencyInspector.CheckPackUpdate(mods, context, changes, CancellationToken.None);
            Native.Check(reverse.Count == 1 && reverse[0].Confirmed && reverse[0].Message.Contains("peer", StringComparison.Ordinal),
                "A mod update must detect an existing pack mod's reverse version constraint.");
            string upgradedPeer = Path.Combine(fixture, "peer-2.jar");
            ModJar(upgradedPeer, "peer", "2.0", """
                [[dependencies.peer]]
                modId="beyonddimensions"
                type="required"
                versionRange="[0.8,0.9)"
                side="BOTH"
                """);
            changes.Add(peer, upgradedPeer);
            Native.Check(ModDependencyInspector.CheckPackUpdate(mods, context, changes, CancellationToken.None).Count == 0,
                "Compatible coordinated updates must be evaluated together.");
            string conflictingPeer = Path.Combine(fixture, "peer-conflict.jar");
            ModJar(conflictingPeer, "peer", "3.0", """
                [[dependencies.peer]]
                modId="compixel"
                type="incompatible"
                versionRange="*"
                side="BOTH"
                """);
            changes[peer] = conflictingPeer;
            Native.Check(ModDependencyInspector.CheckPackUpdate(mods, context, changes, CancellationToken.None)
                .Any(finding => finding.Confirmed && finding.Message.Contains("已声明不兼容", StringComparison.Ordinal)),
                "The pack checker accepted a newly declared incompatibility.");
            string duplicate = Path.Combine(fixture, "duplicate.jar");
            ModJar(duplicate, "compixel", "0.1.18");
            changes[peer] = duplicate;
            Native.Check(ModDependencyInspector.CheckPackUpdate(mods, context, changes, CancellationToken.None)
                .Any(finding => finding.Confirmed && finding.Message.Contains("重复模组 ID", StringComparison.Ordinal)),
                "The pack checker accepted a new duplicate mod ID.");
            File.WriteAllText(duplicate, "Unreadable staged archive");
            Native.Check(ModDependencyInspector.CheckPackUpdate(mods, context, changes, CancellationToken.None)
                .Any(finding => finding.Message.Contains("无法完整核对新版模组", StringComparison.Ordinal)),
                "The pack checker accepted a new archive whose metadata could not be read.");
            CheckQualifiedMavenPackUpdate(fixture, context);
            CheckJarJarSeverityChange(fixture, context);
            // Restore the compatible fixture. A game starting during history
            // capture must stop the commit, while a stale record must not.
            File.Delete(peer);
            Native.Set(host, "CaptureHistory", new Action<ModMinecraft.McInstance, string, CancellationToken>((_, _, _) => {
                record["started"] = started;
                File.WriteAllText(journal, record.ToString());
            }));
            Native.Check(Rejected(() => replace!(CancellationToken.None)).Message.Contains("PID") && Hash(old) == originalHash,
                "A game starting during history capture did not prevent replacement.");
            Native.Set(host, "CaptureHistory", new Action<ModMinecraft.McInstance, string, CancellationToken>((_, _, _) => { }));
            record["started"] = started - 1;
            File.WriteAllText(journal, record.ToString());
            replace!(CancellationToken.None);
            Native.Check(!File.Exists(old) && Hash(Path.Combine(mods, Path.GetFileName(candidate))) == Hash(candidate) &&
                File.ReadAllText(damaged) == "{" && File.Exists(journal), "Stale journals blocked the file commit or were modified.");
            Console.WriteLine("PASS real Mod replacement after stale/damaged journals, with live-process guards before and after history capture.");
            Console.WriteLine("PASS pack mod updates: baseline findings stay silent, new reverse constraints and duplicate IDs block, and coordinated candidates are checked together.");
            Console.WriteLine("PASS native Mod update: new missing, disabled and out-of-range NeoForge prerequisites are blocked before replacement, with an actionable dialog. Compatible files and unrelated baseline issues preserve the update path.");
        } finally {
            profileRoot.SetValue(null, previousProfile);
            LauncherInstanceContext.Instance = previousInstance;
        }
    }

    private static void CheckJarJarSeverityChange(string fixture, ModDependencyInspector.InspectionContext context)
    {
        string mods = Path.Combine(fixture, "jarjar-severity-mods");
        Directory.CreateDirectory(mods);
        string first = Path.Combine(mods, "first.jar");
        string second = Path.Combine(mods, "second.jar");
        string candidate = Path.Combine(fixture, "jarjar-severity-candidate.jar");
        Host(first, "first_host", "1.5", "[1,3)");
        Host(second, "second_host", "2.5", "[1,3)");
        Host(candidate, "second_host", "2.5", "[4,5)");
        var failures = ModDependencyInspector.CheckPackUpdate(mods, context,
            new Dictionary<string, string> { [second] = candidate }, CancellationToken.None);
        Native.Check(failures.Any(item => item.Confirmed && item.Message.Contains("example:shared", StringComparison.Ordinal)),
            "A previous JarJar selection warning masked a new unsatisfiable version intersection.");

        void Host(string path, string id, string version, string range) {
            string nested = Path.Combine(fixture, id + "-inner.jar");
            if (File.Exists(nested)) File.Delete(nested);
            ModJar(nested, "embedded", version);
            ModJar(path, id, "1");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
            const string inside = "META-INF/jarjar/nested.jar";
            var metadata = new JObject {
                ["jars"] = new JArray(new JObject {
                    ["identifier"] = new JObject { ["group"] = "example", ["artifact"] = "shared" },
                    ["version"] = new JObject { ["range"] = range, ["artifactVersion"] = version },
                    ["path"] = inside
                })
            };
            using (var writer = new StreamWriter(archive.CreateEntry("META-INF/jarjar/metadata.json").Open()))
                writer.Write(metadata);
            using var output = archive.CreateEntry(inside).Open();
            output.Write(File.ReadAllBytes(nested));
        }
    }

    private static void CheckQualifiedMavenPackUpdate(string fixture, ModDependencyInspector.InspectionContext context)
    {
        string mods = Path.Combine(fixture, "qualified-maven-mods");
        Directory.CreateDirectory(mods);
        string consumer = Path.Combine(mods, "consumer.jar");
        string provider = Path.Combine(mods, "provider.jar");
        string candidate = Path.Combine(fixture, "qualified-provider.jar");
        ModJar(consumer, "consumer", "1.0", """
            [[dependencies.consumer]]
            modId="provider"
            type="optional"
            versionRange="[0,)"
            side="BOTH"
            """);
        ModJar(provider, "provider", "1.2.1");
        var replacements = new Dictionary<string, string> { [provider] = candidate };

        ModJar(candidate, "provider", "1.3.0+alpha");
        var compatible = ModDependencyInspector.CheckPackUpdate(mods, context, replacements, CancellationToken.None);
        Native.Check(compatible.Count == 0,
            "A qualified Maven version above zero falsely blocked a pack update: " + string.Join(", ", compatible.Select(item => item.Message)));

        File.Delete(candidate);
        ModJar(candidate, "provider", "0-alpha");
        var incompatible = ModDependencyInspector.CheckPackUpdate(mods, context, replacements, CancellationToken.None);
        Native.Check(incompatible.Any(item => item.Confirmed && item.Message.Contains("provider", StringComparison.Ordinal)),
            "The range [0,) must still reject Maven prereleases below zero.");

        File.Delete(candidate);
        ModJar(candidate, "provider", "${version}");
        var unknown = ModDependencyInspector.CheckPackUpdate(mods, context, replacements, CancellationToken.None);
        Native.Check(unknown.Any(item => !item.Confirmed && item.Message.Contains("无法核对", StringComparison.Ordinal)),
            "An unresolved version must still require verification when introduced by an update.");

        File.Delete(provider);
        ModJar(provider, "provider", "${previous}");
        var changedProvider = ModDependencyInspector.CheckPackUpdate(mods, context, replacements, CancellationToken.None);
        Native.Check(changedProvider.Any(item => !item.Advisory && item.Message.Contains("${previous}", StringComparison.Ordinal)
            && item.Message.Contains("${version}", StringComparison.Ordinal)),
            "A replaced provider was waived because its consumer's unresolved declaration was already present.");

        File.Delete(provider);
        ModJar(provider, "provider", "1.2.1");
        File.Delete(consumer);
        ModJar(consumer, "consumer", "1.0");
        File.Delete(candidate);
        ModJar(candidate, "consumer", "2.0", """
            [[dependencies.consumer]]
            modId="provider"
            type="discouraged"
            versionRange="[0,)"
            """);
        var warning = ModDependencyInspector.CheckPackUpdate(mods, context,
            new Dictionary<string, string> { [consumer] = candidate }, CancellationToken.None);
        Native.Check(warning.Count == 1 && warning[0].Advisory && !warning[0].Confirmed,
            "A NeoForge discouraged declaration must be kept as an advisory for a pack update.");
    }

    private static void ModJar(string path, string id, string version, string dependencies = "")
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(jar.CreateEntry("META-INF/neoforge.mods.toml").Open());
        writer.WriteLine($"""
            modLoader="javafml"
            loaderVersion="[4,)"
            license="MIT"
            [[mods]]
            modId="{id}"
            version="{version}"
            displayName="{id}"
            """);
        writer.WriteLine(dependencies);
    }
}
