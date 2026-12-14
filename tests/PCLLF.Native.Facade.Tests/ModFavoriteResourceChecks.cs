extern alias classic;
using System.Collections;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static partial class ModFavoriteChecks {
    private static bool HasStatistics(GlassResourceProjectRow row) {
        var content = row.Children.OfType<Button>().Select(button => button.Content).OfType<Grid>().Single();
        var labels = content.Children.OfType<StackPanel>().Single(panel => Grid.GetColumn(panel) == 1);
        var metadata = labels.Children.OfType<TextBlock>().Last();
        Native.Check(metadata.Text.Contains(row.Project.Platform.ToString()), "Resource source label was lost.");
        return content.Children.OfType<StackPanel>().Any(panel => Grid.GetColumn(panel) == 2);
    }

    private static void CheckListStatistics(ResourceProject project, GlassResourceBrowserPage page) {
        Native.Check(HasStatistics(new GlassResourceProjectRow(project, new GlassPageResources(page), true, true, () => { })),
            "Online search rows lost their download statistics.");
        var resources = Application.Current.Resources;
        try {
            Application.Current.Resources = new classic::PCL.ClassicApplicationResources();
            var item = new classic::PCL.ResourceProject(project.ToJson());
            var online = item.ToResourceItem(true, true).Init();
            Native.Check(online.LabDownload.Parent is Grid && online.LabTime.Parent is Grid,
                "Classic online search rows lost their download statistics.");
            foreach (bool showVersion in new[] { true, false }) {
                var saved = item.ToResourceItem(showVersion, showVersion, ShowStatistics: false).Init();
                Native.Check(saved.LabDownload.Parent is null && saved.LabTime.Parent is null &&
                    saved.PathDownload.Parent is null && saved.PathTime.Parent is null &&
                    saved.LabSource.Text == item.Platform.ToString() && saved.LabSource.Parent is Grid &&
                    (saved.LabVersion.Parent is not null) == showVersion, "Classic favorite metadata layout is incorrect.");
            }
        } finally { Application.Current.Resources = resources; }
    }

    internal static void BrowseManyFavorites(FixtureEnvironment environment) {
        using var scope = new Scope(environment);
        // This scroll test needs all 24 fixtures on one page, regardless of the user default.
        int pageSize = Settings.Get<int>(LauncherResourceBrowser.PageSizeSetting);
        Native.Cache(LauncherResourceBrowser.PageSizeSetting, 30);
        using var page = new GlassResourceBrowserPage(null!, null);
        var window = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false,
            Width = 620, Height = 380, Left = -26000, Top = -26000 };
        var projects = Enumerable.Range(0, 24).Select(index => index % 2 == 0
            ? Project("Bulk" + index) : Project((100 + index).ToString(), platform: ResourcePlatforms.CurseForge)).ToArray();
        var rows = (StackPanel)Native.Get(page, "_rows")!;
        var viewportTimer = (System.Windows.Threading.DispatcherTimer)Native.Get(page, "_viewportTimer")!;
        try {
            window.Show();
            page.Open(null, null);
            foreach (var project in projects) ResourceFavorites.Toggle(project);
            Wait(() => Pending == 0 && rows.Children.Count == scope.Store.Snapshot.Count && rows.Children.Count >= projects.Length &&
                page.Scroll.ViewportHeight > 0);
            Native.Check(projects.All(ResourceFavorites.IsFavorite), "Rapid favorites were lost before the view read them.");
            CheckListStatistics(projects[0], page);

            var realized = new HashSet<string>(StringComparer.Ordinal);
            double step = Math.Max(1, page.Scroll.ViewportHeight / 2);
            for (double offset = 0; ; offset += step) {
                double position = Math.Min(offset, page.Scroll.ScrollableHeight);
                page.Scroll.ScrollToVerticalOffset(position);
                Wait(() => Math.Abs(page.Scroll.VerticalOffset - position) < 1 && !viewportTimer.IsEnabled);
                foreach (var slot in rows.Children.OfType<Grid>())
                    if (slot.Children[0] is GlassResourceProjectRow row) {
                        Native.Check(!HasStatistics(row), "A saved project displayed stale download statistics.");
                        realized.Add(row.Project.Id!);
                    }
                if (position >= page.Scroll.ScrollableHeight - 1) break;
            }
            Native.Check(projects.All(project => realized.Contains(project.Id!)), "Scrolling the favorites page left saved projects as placeholders.");
            int RealizedRows() => rows.Children.OfType<Grid>().Count(slot => slot.Children[0] is GlassResourceProjectRow);
            var icons = rows.Children.OfType<Grid>().Select(slot => slot.Children[0]).OfType<GlassResourceProjectRow>()
                .Select(row => ((Image)Native.Get(row, "_image")!).Source).ToArray();
            Native.Check(icons.Length == projects.Length && icons[0] is { IsFrozen: true } &&
                icons.All(icon => ReferenceEquals(icon, icons[0])), "Resource placeholders decoded a separate bitmap for each row.");

            var filterButton = (Button)Native.Get(page, "_filter")!;
            var filters = (FrameworkElement)Native.Get(page, "_filterPlate")!;
            Native.Check(filters.Visibility == Visibility.Collapsed, "The first favorites visit must start with the filter settings closed.");
            filterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => filters.Visibility == Visibility.Visible && filters.Opacity > .999 && filters.ActualHeight > 0);
            double savedOffset = page.Scroll.ScrollableHeight / 2;
            page.Scroll.ScrollToVerticalOffset(savedOffset);
            Wait(() => Math.Abs(page.Scroll.VerticalOffset - savedOffset) < 1);
            var beforeDetail = scope.Store.Snapshot.Select(entry => entry.Identity).ToArray();
            page.Leave();
            Native.Check(RealizedRows() == icons.Length, "Leaving removed the rows before the outgoing page was detached.");
            window.Content = new Border(); // Show another route before returning to the cached list.
            Drain();
            Native.Check(rows.Children.Count == icons.Length && RealizedRows() == 0,
                "An inactive browser retained the realized row controls and their thumbnails.");
            Console.WriteLine($"PASS browser releases all {icons.Length} realized rows after detach and shares one frozen placeholder.");
            page.Open(null, null);
            window.Content = page;
            Wait(() => page.IsLoaded && Native.Get(page, "_readingFavorites") is false &&
                ReferenceEquals(scope.Store.Snapshot, Native.Get(page, "_favorites")) &&
                ReferenceEquals(Native.Get(page, "_displayed"), Native.Get(page, "_pending")));
            Native.Check(scope.Store.Snapshot.Select(entry => entry.Identity).SequenceEqual(beforeDetail),
                "Returning from a detail changed the favorite list or its ordering.");
            window.UpdateLayout();
            Native.Check(Math.Abs(page.Scroll.VerticalOffset - savedOffset) < 1,
                $"Returning from a detail must keep the favorites scroll position. Expected {savedOffset:0.0}, got {page.Scroll.VerticalOffset:0.0}.");
            Wait(() => RealizedRows() > 0);
            Native.Check(filters.Visibility == Visibility.Visible && filters.Opacity == 1,
                "Returning must respect a manually expanded filter panel.");

            var source = (ComboBox)Native.Get(page, "_source")!;
            source.SelectedIndex = 1; // Edit the source without applying the filter.
            ResourceFavorites.Toggle(Project("BulkLater"));
            Wait(() => Pending == 0 && ReferenceEquals(Native.Get(page, "_favorites"), scope.Store.Snapshot));
            Native.Check(((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Length == scope.Store.Snapshot.Count,
                "Saving a favorite silently applied the draft filter and hid other saved projects.");

            var query = (TextBox)Native.Get(page, "_query")!;
            var search = (GlassSearchField)query.Parent;
            Button ActionButton(string name) => ((Panel)search.Children[^1]).Children.OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == name);
            query.Text = "unmatched favorites fixture";
            ActionButton("搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(((ResourceFavorite[])Native.Get(page, "_filteredFavorites")!).Length == 0,
                "The favorites Search button did not apply the current keyword.");
            ActionButton("清空搜索").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = (ResourceFavorite[])Native.Get(page, "_filteredFavorites")!;
            Native.Check(query.Text.Length == 0 && result.Length == 12 && result.All(entry => entry.Identity.Platform == ResourcePlatforms.CurseForge),
                "Clearing the favorites search did not restore all matches for the selected source.");
        } finally {
            Native.Cache(LauncherResourceBrowser.PageSizeSetting, pageSize);
            window.Content = null;
            window.Close();
            Drain();
        }
    }

    private static void ResourceRows(Scope s) {
        foreach (ResourcePlatforms platform in new[] { ResourcePlatforms.Modrinth, ResourcePlatforms.CurseForge })
        foreach (string kindName in new[] { "ResourcePacks", "ShaderPacks" }) {
            bool shader = kindName == "ShaderPacks";
            object kind = Native.Enum("PCL.InstanceResourceKind", kindName)!;
            string root = Path.Combine(s.Root, "resource-" + platform + "-" + kindName);
            Directory.CreateDirectory(root);
            var files = new List<string>();
            for (int i = 0; i < 3; i++) {
                string file = Path.Combine(root, "Different filename " + i + ".zip");
                using (ZipArchive zip = ZipFile.Open(file, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(zip.CreateEntry(shader ? "shaders/fixture.glsl" : "pack.mcmeta").Open()))
                    writer.Write(shader ? "// " + i : "{\"pack\":{\"pack_format\":15,\"description\":\"Fixture " + i + "\"}}");
                files.Add(file); s.ModBytes.Add(file, File.ReadAllBytes(file));
            }
            string id = platform == ResourcePlatforms.Modrinth ? shader ? "Shader123" : "Pack123" : shader ? "43" : "42";
            string[] hashes = files.Select(file => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file))).ToLowerInvariant()).ToArray();
            JObject project = platform == ResourcePlatforms.Modrinth
                ? new JObject { ["id"] = id, ["slug"] = "fixture", ["title"] = "Matched resource", ["description"] = "An authoritative fixture", ["project_type"] = shader ? "shader" : "resourcepack", ["date_modified"] = "2025-01-01T00:00:00Z", ["downloads"] = 7, ["categories"] = new JArray(), ["game_versions"] = new JArray("1.20.1") }
                : new JObject { ["id"] = int.Parse(id), ["slug"] = "fixture", ["name"] = "Matched resource", ["summary"] = "An authoritative fixture", ["isAvailable"] = true, ["links"] = new JObject { ["websiteUrl"] = "https://www.curseforge.com/minecraft/" + (shader ? "shaders" : "texture-packs") + "/fixture" }, ["dateReleased"] = "2025-01-01T00:00:00Z", ["downloadCount"] = 7, ["logo"] = new JObject(), ["categories"] = new JArray() };
            bool wrongIdentity = false;
            JObject Version(int i) => platform == ResourcePlatforms.Modrinth
                ? new JObject { ["id"] = "File" + i, ["project_id"] = id, ["name"] = "Version " + i, ["version_number"] = i + ".0", ["date_published"] = "2025-01-01T00:00:00Z", ["version_type"] = "release", ["downloads"] = 1, ["game_versions"] = new JArray("1.20.1"), ["loaders"] = new JArray(shader ? "iris" : "minecraft"), ["dependencies"] = new JArray(), ["files"] = new JArray(new JObject { ["filename"] = "Author " + i + ".zip", ["url"] = "https://cdn.modrinth.com/data/" + id + "/author.zip", ["size"] = new FileInfo(files[i]).Length, ["primary"] = true, ["hashes"] = new JObject { ["sha1"] = hashes[i] } }) }
                : new JObject { ["id"] = 1234567 + i, ["gameId"] = 432, ["modId"] = wrongIdentity ? 999 : int.Parse(id), ["displayName"] = "Version " + i, ["fileName"] = "Author " + i + ".zip", ["fileDate"] = "2025-01-01T00:00:00Z", ["releaseType"] = 1, ["downloadCount"] = 1, ["gameVersions"] = new JArray("1.20.1"), ["downloadUrl"] = "https://edge.forgecdn.net/files/1234/567/author.zip", ["fileFingerprint"] = 11 + i, ["dependencies"] = new JArray(), ["isAvailable"] = true, ["fileLength"] = new FileInfo(files[i]).Length, ["hashes"] = new JArray(new JObject { ["algo"] = 1, ["value"] = hashes[i] }) };
            int requests = 0;
            Func<string,HttpMethod,string,JToken> request = (url, _, _) => {
                requests++;
                if (url == "https://api.modrinth.com/v2/version_files") return platform == ResourcePlatforms.Modrinth ? new JObject { [hashes[0]] = Version(0), [hashes[1]] = Version(1) } : new JObject();
                if (url.StartsWith("https://api.modrinth.com/v2/projects?", StringComparison.Ordinal)) return new JArray(project);
                if (url == "https://api.modrinth.com/v2/version_files/update_individual") return new JObject();
                if (url == "https://api.curseforge.com/v1/fingerprints/432") return new JObject { ["data"] = new JObject { ["exactMatches"] = platform == ResourcePlatforms.CurseForge ? new JArray(Enumerable.Range(0,2).Select(i => new JObject { ["id"] = int.Parse(id), ["file"] = Version(i) })) : new JArray() } };
                if (url == "https://api.curseforge.com/v1/mods") return new JObject { ["data"] = new JArray(project) };
                if (url.StartsWith("https://api.curseforge.com/v1/mods/" + id + "/files?", StringComparison.Ordinal)) return new JObject { ["data"] = new JArray(), ["pagination"] = new JObject { ["totalCount"] = 0 } };
                throw new InvalidOperationException("Unexpected resource matching request: " + url);
            };
            var items = (IList)Native.Static("PCL.InstanceResourceStore", "Scan", root, root, kind, CancellationToken.None)!;
            IList Check() => (IList)Native.Static("PCL.InstanceResourceUpdates", "Check", root, items, kind, "1.20.1", CancellationToken.None, request,
                new Func<string,uint>(file => (uint)(Array.IndexOf(files.ToArray(),file)+11)))!;
            IList infos = Check();
            var matched = infos.Cast<object>().Where(info => Native.Get(info,"Project") is ResourceProject).ToArray();
            Native.Check(matched.Length == 2 && infos.Count == 3, "Exact resource matcher did not retain both recognized project copies and the unmatched entry.");
            var resourceProject = (ResourceProject)Native.Get(matched[0],"Project")!;
            Native.Check(resourceProject.Platform == platform && resourceProject.Id == id && !ReferenceEquals(Native.Get(matched[0],"ProjectMetadata"),project), "Matched project lost provider identity or kept a shared response object.");
            Native.Check(matched.All(info => !((bool)Native.Property(info.GetType(),"HasUpdate").GetValue(info)!)), "No-update fixture unexpectedly gained an update.");
        }
    }
}
