using Newtonsoft.Json.Linq;
using PCLCS;
using Inspector = PCLCS.ModDependencyInspection<ModDependencyInspectorPipelineTests.Context, ModDependencyInspectorPipelineTests.Mod, ModDependencyInspectorPipelineTests.Dependency, ModDependencyInspectorPipelineTests.Edge, ModDependencyInspectorPipelineTests.Issue, ModDependencyInspectorPipelineTests.Impact, ModDependencyInspectorPipelineTests.Report, ModDependencyInspectorPipelineTests.OnlineProject, ModDependencyInspectorPipelineTests.OnlineDependency, ModDependencyInspectorPipelineTests.OnlineFile>;

internal static partial class ModDependencyInspectorPipelineTests {
    private static void FabricEmbeddedSelection() {
        using Fixture fixture = new();
        var context = EnvironmentFor("fabricloader", "0.19.3");
        string disjoint = fixture.Folder("disjoint");
        NestedParent(fixture, disjoint, "parent_one", "1.5.0", ">=1 <2");
        NestedParent(fixture, disjoint, "parent_two", "2.5.0", ">=2 <3");
        fixture.Fabric(disjoint, "unrelated.jar", "unrelated", extra: new JObject { ["depends"] = new JObject { ["absent"] = "*" } });
        var conflicting = Inspector.ScanRaw(disjoint, context, CancellationToken.None);
        True(conflicting.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.DependencySelection),
            "No single embedded version meets both forced parents' requirements.");

        string replaceStandalone = fixture.Folder("embedded-replaces-standalone");
        NestedParent(fixture, replaceStandalone, "parent", "2.5.0", ">=2");
        fixture.Fabric(replaceStandalone, "standalone.jar", "shared_library", "1.5.0");
        var resolved = Inspector.ScanRaw(replaceStandalone, context, CancellationToken.None);
        Equal(false, resolved.HasErrors);
        var edge = resolved.Edges.Single(item => item.Owner.Id == "parent");
        Equal(ModDependencyMatchState.Satisfied, edge.StateValue);
        Equal("2.5.0", edge.Providers.Single().Version);
        True(edge.Providers.Single().IsNested, "Fabric must select the embedded version over an incompatible standalone version.");
        fixture.Fabric(replaceStandalone, "unrelated.jar", "unrelated", extra: new JObject { ["depends"] = new JObject { ["absent"] = "*" } });
        var partiallyResolved = Inspector.ScanRaw(replaceStandalone, context, CancellationToken.None);
        True(partiallyResolved.Issues.Any(issue => issue.Owner.Id == "unrelated" && issue.IsError),
            "The existing hard error should stay attributable to its own root.");
        Equal("2.5.0", partiallyResolved.Edges.Single(item => item.Owner.Id == "parent").Providers.Single().Version);

        string installed = fixture.Folder("independent-installed");
        string staged = fixture.Folder("independent-staged");
        fixture.Fabric(installed, "legacy.jar", "legacy", extra: new JObject { ["depends"] = new JObject {
            ["absent"] = "*", ["fabricloader"] = ">=0.16"
        } });
        string originalBundle = MakeBundle(installed, requireMissingChildren: false);
        string stagedBundle = MakeBundle(staged, requireMissingChildren: true);
        var installedReport = Inspector.ScanRaw(installed, context, CancellationToken.None);
        Equal("legacy", installedReport.Issues.Single(issue => issue.IsError).Owner.Id);
        var projectedReport = Inspector.InspectReplacementSet(installed, context,
            new Dictionary<string, string> { [originalBundle] = stagedBundle }, CancellationToken.None, out _);
        var problem = projectedReport.Issues.Single(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.DependencySelection);
        Equal("modern_bundle", problem.Owner.Id);
        True(problem.RelatedMods.All(mod => mod.Id != "legacy"), "An unrelated existing error must not own the new selection conflict.");

        string MakeBundle(string folder, bool requireMissingChildren) {
            const string first = "META-INF/jars/shared-one.jar";
            const string second = "META-INF/jars/shared-two.jar";
            var metadata = Fabric("modern_bundle", extra: new JObject {
                ["depends"] = new JObject { ["shared_library"] = "*", ["fabricloader"] = ">=0.16" },
                ["jars"] = new JArray(new JObject { ["file"] = first }, new JObject { ["file"] = second })
            });
            var missing = requireMissingChildren ? new JObject { ["depends"] = new JObject { ["absent_child"] = "*" } } : null;
            return fixture.Jar(folder, "modern_bundle.jar", new Dictionary<string, byte[]> {
                ["fabric.mod.json"] = Json(metadata),
                [first] = JarBytes(Fabric("shared_library", "1.5.0", extra: missing)),
                [second] = JarBytes(Fabric("shared_library", "2.5.0", extra: missing))
            });
        }

        string replaceAlias = fixture.Folder("alias-replaces-broken-root");
        fixture.Fabric(replaceAlias, "replacement.jar", "replacement", extra: new JObject { ["provides"] = new JArray("original") });
        fixture.Fabric(replaceAlias, "original.jar", "original", extra: new JObject { ["depends"] = new JObject { ["missing"] = "*" } });
        var aliased = Inspector.ScanRaw(replaceAlias, context, CancellationToken.None);
        Equal(false, aliased.HasErrors);
        Equal(false, aliased.Edges.Single(item => item.Owner.Id == "original").Evaluated);

        string copies = fixture.Folder("equivalent-embedded");
        NestedParent(fixture, copies, "bundle_one", "1.5.0", ">=1");
        NestedParent(fixture, copies, "bundle_two", "1.5.0", ">=1");
        fixture.Fabric(copies, "external.jar", "external", extra: new JObject { ["depends"] = new JObject { ["shared_library"] = ">=1" } });
        var bundled = Inspector.ScanRaw(copies, context, CancellationToken.None);
        var external = bundled.Edges.Single(item => item.Owner.Id == "external");
        Equal(1, external.Providers.Count);
        var alternatives = Inspector.FabricGraphProviderAlternatives(bundled);
        Equal(2, alternatives[external].Count);
        foreach (var choice in alternatives[external])
            Equal(ModDependencyFileProviderKind.Possible, Inspector.GraphFileProviderRelation(bundled, external, choice.RootPath, alternatives));
    }

    private static void FabricSelectionBudget() {
        using Fixture fixture = new();
        var context = EnvironmentFor("fabricloader", "0.19.3");
        string folder = fixture.Folder("selection-budget");
        // 360 versions for one identity exceed the pairwise exclusion budget.
        fixture.Fabric(folder, "duplicate-broken.jar", "large_domain", "1.0.0", extra: new JObject {
            ["depends"] = new JObject { ["missing_from_alternative"] = "*" }
        });
        for (int version = 2; version <= 360; version++)
            fixture.Fabric(folder, $"duplicate-{version}.jar", "large_domain", $"{version}.0.0");
        fixture.Fabric(folder, "standalone.jar", "shared_library", "1.5.0");
        NestedParent(fixture, folder, "parent", "2.5.0", ">=2");

        var report = Inspector.ScanRaw(folder, context, CancellationToken.None);
        True(report.Issues.Any(issue => issue.KindValue == ModDependencyIssueKind.DependencySelection && !issue.IsError),
            "The fixture must reach the bounded selection fallback.");
        Equal(false, report.HasErrors);
        Equal(false, report.Edges.Single(edge => edge.Owner.Id == "large_domain").Evaluated);
        var embedded = report.Edges.Single(edge => edge.Owner.Id == "parent");
        Equal(ModDependencyMatchState.Unknown, embedded.StateValue);
        Equal(2, embedded.Providers.Count);
        True(embedded.Providers.Any(mod => mod.IsNested && mod.Version == "2.5.0"), "The embedded alternative was discarded.");

        fixture.Fabric(folder, "missing.jar", "forced_missing", extra: new JObject {
            ["depends"] = new JObject { ["definitely_missing"] = "*" }
        });
        fixture.Fabric(folder, "mismatch.jar", "forced_mismatch", extra: new JObject {
            ["depends"] = new JObject { ["shared_library"] = ">=3" }
        });
        var definite = Inspector.ScanRaw(folder, context, CancellationToken.None);
        Equal("forced_missing", definite.Issues.Single(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.MissingRequired).Owner.Id);
        Equal("forced_mismatch", definite.Issues.Single(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.VersionMismatch).Owner.Id);
    }

    private static void FabricEnvironmentAndOverrides() {
        using Fixture fixture = new();
        var context = EnvironmentFor("fabricloader", "0.19.3");
        string folder = fixture.Folder("nested-environment");
        NestedParent(fixture, folder, "server_parent", "1.0.0", "*", side: "server");
        fixture.Fabric(folder, "consumer.jar", "consumer", extra: new JObject {
            ["depends"] = new JObject { ["shared_library"] = "*", ["server_parent"] = ">=1" }
        });
        var client = Inspector.ScanRaw(folder, context, CancellationToken.None);
        var missing = client.Issues.Single(issue => issue.KindValue == ModDependencyIssueKind.MissingRequired);
        Equal("shared_library", missing.Requirement.Id);
        Equal(ModDependencyKind.Suggested, client.Edges.Single(edge => edge.Owner.Id == "consumer" && edge.Requirement.Id == "server_parent").Requirement.KindValue);
        context.Side = "server";
        Inspector.Reevaluate(client, context, CancellationToken.None);
        Equal(false, client.HasErrors);

        context.Side = "client";
        const string overrides = """
            {
              "version": 1,
              "overrides": {
                "consumer": {
                  "-depends": { "shared_library": "*" },
                  "+depends": { "new_library": "*" }
                }
              }
            }
            """;
        context.FabricDependencyOverridesContents = overrides;
        Inspector.Reevaluate(client, context, CancellationToken.None);
        Equal("new_library", client.Issues.Single(issue => issue.KindValue == ModDependencyIssueKind.MissingRequired).Requirement.Id);
        context.FabricDependencyOverridesContents = null;
        Inspector.Reevaluate(client, context, CancellationToken.None);
        Equal("shared_library", client.Issues.Single(issue => issue.KindValue == ModDependencyIssueKind.MissingRequired).Requirement.Id);

        string impactFolder = fixture.Folder("dependency-override-removal-impacts");
        fixture.Fabric(impactFolder, "consumer.jar", "consumer", extra: new JObject {
            ["depends"] = new JObject { ["shared_library"] = "*" }
        });
        string removedByOverride = fixture.Fabric(impactFolder, "old.jar", "shared_library");
        string addedByOverride = fixture.Fabric(impactFolder, "new.jar", "new_library");
        context.FabricDependencyOverridesContents = overrides;
        var impacts = Inspector.ScanRaw(impactFolder, context, CancellationToken.None);
        Equal(0, Inspector.GetImpacts(impacts, new[] { removedByOverride }).Count);
        Equal("consumer", Inspector.GetImpacts(impacts, new[] { addedByOverride }).Single().Mod.Id);
    }

    private static void NestedParent(Fixture fixture, string folder, string parent, string version, string requirement, string side = "*") {
        const string path = "META-INF/jars/shared.jar";
        var metadata = Fabric(parent, extra: new JObject {
            ["environment"] = side, ["depends"] = new JObject { ["shared_library"] = requirement },
            ["jars"] = new JArray(new JObject { ["file"] = path })
        });
        fixture.Jar(folder, parent + ".jar", new Dictionary<string, byte[]> {
            ["fabric.mod.json"] = Json(metadata), [path] = JarBytes(Fabric("shared_library", version))
        });
    }
}
