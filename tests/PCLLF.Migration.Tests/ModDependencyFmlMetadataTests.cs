// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public License,
// v. 2.0. If a copy of the MPL was not distributed with this file, you can obtain
// one at https://mozilla.org/MPL/2.0/.
using System.IO.Compression;
using System.Text;
using PCLCS;
using Context = ModDependencyInspectorPipelineTests.Context;
using Local = PCLCS.ModDependencyInspection<ModDependencyInspectorPipelineTests.Context, ModDependencyInspectorPipelineTests.Mod, ModDependencyInspectorPipelineTests.Dependency, ModDependencyInspectorPipelineTests.Edge, ModDependencyInspectorPipelineTests.Issue, ModDependencyInspectorPipelineTests.Impact, ModDependencyInspectorPipelineTests.Report, ModDependencyInspectorPipelineTests.OnlineProject, ModDependencyInspectorPipelineTests.OnlineDependency, ModDependencyInspectorPipelineTests.OnlineFile>;

internal static partial class ModDependencyOnlinePipelineTests {
    private static void FmlUniversalLoaderEntrypoints() {
        using Fixture fixture = new();
        string shared = fixture.Folder("universal-entrypoints");
        UniversalJar(shared);

        // Each instance sees the entrypoint its own loader discovers, not the other loaders' metadata.
        foreach (var context in new[] {
            FmlContext("1.6.4", "forge", "9.11.1.965"), FmlContext("1.12.2", "forge", "14.23.5.2860"),
            FmlContext("1.13.2", "forge", "25.0.223"), FmlContext("1.16.5", "forge", "36.2.42"),
            FmlContext("1.20.1", "forge", "47.4.0"), FmlContext("1.21.10", "forge", "60.0.0"),
            FmlContext("1.20.4", "neoforge", "20.4.251"), FmlContext("1.21.8", "neoforge", "21.8.57"),
            FmlContext("", "neoforge", "21.8.57")
        }) {
            var report = Local.Inspect(shared, context);
            Equal(false, report.HasErrors);
            Equal(false, report.MetadataIncomplete);
            True(report.Edges.All(edge => edge.Requirement.Id != "fabric_only"), "An FML instance evaluated the Fabric descriptor's dependency.");
            True(report.Mods.All(mod => mod.IsMetadataOnly || (mod.Id != "universal_fixture" && !mod.Provides.ContainsKey("fabric_alias"))),
                "An FML runtime service must not provide the Fabric mod ID or alias.");
        }

        foreach (var context in new[] { FmlContext("1.20.1", "fabricloader", "0.19.3"), FmlContext("1.20.1", "quilt_loader", "0.29.0") }) {
            var fabric = Local.Inspect(shared, context);
            Equal("universal_fixture", fabric.Mods.Single(mod => !mod.IsMetadataOnly).Id);
            True(fabric.Mods.Single(mod => !mod.IsMetadataOnly).Provides.ContainsKey("fabric_alias"), "The Fabric descriptor dropped a declared alias.");
            True(fabric.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.MissingRequired),
                "Fabric and Quilt must still check required dependencies when they load the Fabric descriptor.");
        }
        foreach (var context in new[] { FmlContext("1.21.9", "neoforge", "21.9.0-beta"),
            FmlContext("", "neoforge", "21.9.0-beta"), FmlContext("26.1", "neoforge", "26.1.0.1-beta"),
            FmlContext("1.12.2", "liteloader", "1.12.2") }) {
            var incompatible = Local.Inspect(shared, context);
            True(incompatible.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.LoaderMismatch),
                "An unavailable ModLauncher service must not suppress a loader mismatch.");
        }

        string invalid = fixture.Folder("universal-invalid-providers");
        UniversalJar(invalid, providerClass: [0, 0, 0, 0], legacy: false);
        var forge = FmlContext("1.20.1", "forge", "47.4.0");
        True(Local.Inspect(invalid, forge).Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.LoaderMismatch),
            "A service resource pointing to non-class content must not suppress a loader mismatch.");

        string missing = fixture.Folder("universal-missing-providers");
        UniversalJar(missing, providerPresent: false, legacy: false);
        True(Local.Inspect(missing, forge).Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.LoaderMismatch),
            "A stale service file with no implementation must not suppress a loader mismatch.");

        string withToml = fixture.Folder("universal-current-descriptor");
        UniversalJar(withToml, descriptor: "META-INF/mods.toml");
        var fromToml = Local.Inspect(withToml, forge);
        True(fromToml.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.MissingRequired && issue.Requirement?.Id == "fml_only"),
            "A service declaration must not hide dependencies in the current Forge descriptor.");

        string withNeoToml = fixture.Folder("universal-current-neo-descriptor");
        UniversalJar(withNeoToml, descriptor: "META-INF/neoforge.mods.toml");
        var fromNeoToml = Local.Inspect(withNeoToml, FmlContext("1.21.9", "neoforge", "21.9.0-beta"));
        True(fromNeoToml.Issues.All(issue => issue.KindValue != ModDependencyIssueKind.LoaderMismatch) &&
            fromNeoToml.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.MissingRequired && issue.Requirement?.Id == "fml_only"),
            "NeoForge 1.21.9 must still read its own descriptor inside a universal JAR.");

        string requiredAlias = fixture.Folder("universal-forge-consumer");
        UniversalJar(requiredAlias);
        WriteFmlJar(requiredAlias, "forge_consumer", "META-INF/mods.toml", "version=\"1\"",
            "[[dependencies.forge_consumer]]\nmodId=\"fabric_alias\"\nmandatory=true\nversionRange=\"[1,)\"\nside=\"BOTH\"\nordering=\"NONE\"");
        var missingAlias = Local.Inspect(requiredAlias, forge);
        True(missingAlias.Issues.Any(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.MissingRequired && issue.Requirement?.Id == "fabric_alias"),
            "A Fabric-side alias is unavailable to an unrelated Forge dependency.");

        static void UniversalJar(string folder, byte[]? providerClass = null, bool providerPresent = true, bool legacy = true,
            string? descriptor = null) {
            using var archive = ZipFile.Open(Path.Combine(folder, "universal.jar"), ZipArchiveMode.Create);
            TextEntry("fabric.mod.json", """
                {"schemaVersion":1,"id":"universal_fixture","version":"1.0","provides":["fabric_alias"],"depends":{"fabric_only":"*"}}
                """);
            TextEntry("META-INF/services/cpw.mods.modlauncher.api.ITransformationService", "# loader service\nfixture.Bootstrap\n");
            if (providerPresent) Entry("fixture/Bootstrap.class", providerClass ?? EmptyClass("fixture/Bootstrap"));
            if (legacy) {
                TextEntry("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nTweakClass: fixture.LegacyBootstrap\r\n\r\n");
                Entry("fixture/LegacyBootstrap.class", EmptyClass("fixture/LegacyBootstrap"));
            }
            if (descriptor is not null) TextEntry(descriptor, """
                modLoader="javafml"
                loaderVersion="*"
                license="MIT"
                [[mods]]
                modId="fml_universal"
                version="1"
                [[dependencies.fml_universal]]
                modId="fml_only"
                mandatory=true
                type="required"
                versionRange="[1,)"
                side="BOTH"
                ordering="NONE"
                """);

            void Entry(string name, byte[] data) {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(data);
            }
            void TextEntry(string name, string text) => Entry(name, Encoding.UTF8.GetBytes(text));
        }

        static byte[] EmptyClass(string name) {
            using var stream = new MemoryStream();
            stream.Write([0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 52, 0, 5]);
            // This Class, then its superclass (constant pool entries 1–4).
            Utf8(name);
            stream.Write([7, 0, 1]);
            Utf8("java/lang/Object");
            stream.Write([7, 0, 3]);
            stream.Write([0, 0x21, 0, 2, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0]);
            return stream.ToArray();

            void Utf8(string value) {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                stream.Write([1, 0, (byte)bytes.Length]);
                stream.Write(bytes);
            }
        }
    }

    private static void FmlDependencyDialects() {
        using Fixture fixture = new();
        var cases = new (string Game, string Loader, string LoaderVersion, string Text, bool Unknown, ModDependencyKind Kind)[] {
            ("1.20.1", "forge", "47.4.0", "type=\"optional\"", true, ModDependencyKind.Required),
            ("1.20.1", "forge", "47.4.0", "mandatory=false\ntype=\"required\"", false, ModDependencyKind.Optional),
            ("1.20.2", "neoforge", "20.2.93", "type=\"optional\"", true, ModDependencyKind.Required),
            ("1.20.4", "neoforge", "20.4.200", "type=\"OPTIONAL\"\nmandatory=true", false, ModDependencyKind.Optional),
            ("1.20.4", "neoforge", "20.4.200", "mandatory=false", false, ModDependencyKind.Optional),
            ("1.20.5", "neoforge", "20.5.21-beta", "mandatory=false", false, ModDependencyKind.Optional),
            ("1.20.6", "neoforge", "20.6.119", "mandatory=false", false, ModDependencyKind.Required),
            ("1.21.1", "neoforge", "21.1.216", "type=\"OPTIONAL\"", false, ModDependencyKind.Optional),
            ("1.21.1", "neoforge", "21.1.216", "type=\"unrecognized\"\nmandatory=false", true, ModDependencyKind.Required),
            ("1.21.1", "neoforge", "21.1.216", "type=\"optional\"\nordering=\"after\"", true, ModDependencyKind.Optional)
        };
        for (int index = 0; index < cases.Length; index++) {
            var test = cases[index];
            string folder = fixture.Folder("fml-dialect-" + index);
            string descriptor = test.Loader == "neoforge" && System.Version.Parse(test.Game) >= new System.Version(1, 20, 5)
                ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml";
            string ordering = test.Text.Contains("ordering", StringComparison.Ordinal) ? "" : "ordering=\"AFTER\"\n";
            WriteFmlJar(folder, "fml_owner", descriptor, "version=\"2.0\"",
                "[[dependencies.fml_owner]]\nmodId=\"absent\"\nversionRange=\"[0,)\"\n" + ordering + test.Text);
            var report = Local.Inspect(folder, FmlContext(test.Game, test.Loader, test.LoaderVersion));
            var edge = report.Edges.Single(entry => entry.Requirement.Id == "absent");
            Equal(test.Kind, edge.Requirement.KindValue);
            Equal(test.Unknown, edge.Requirement.IsUnknown);
            Equal(test.Unknown, report.MetadataIncomplete);
            Equal(test.Unknown ? null : "AFTER", edge.Requirement.Ordering);
            Equal(!test.Unknown && test.Kind == ModDependencyKind.Required, report.HasErrors);
        }
        foreach (bool neo in new[] { false, true }) {
            string folder = fixture.Folder(neo ? "neo-client-flag" : "forge-client-flag");
            var context = neo ? FmlContext("1.21.1", "neoforge", "21.1.216") : FmlContext("1.20.1", "forge", "47.4.0");
            context.Side = "server";
            DescriptorJar(folder, "side.jar", neo ? "META-INF/neoforge.mods.toml" : "META-INF/mods.toml", """
                modLoader="javafml"
                loaderVersion="*"
                license="MIT"
                clientSideOnly=true
                [[mods]]
                modId="side_owner"
                version="1"
                """);
            Equal(neo ? "*" : "client", Local.Inspect(folder, context).Mods.Single().Side);
        }
    }

    private static void FmlVersionsAndManifest() {
        using Fixture fixture = new();
        const string descriptor = "META-INF/neoforge.mods.toml";
        string folder = fixture.Folder("fml-versions");
        WriteFmlJar(folder, "implicit_version", descriptor, "");
        WriteFmlJar(folder, "main_manifest", descriptor, "version=\"${file.jarVersion}\"",
            manifest: "Manifest-Version: 1.0\r\nimplementation-version: 1.3.0\r\n\r\nName: other.class\r\nImplementation-Version: 9.0\r\n\r\n");
        WriteFmlJar(folder, "no_main_version", descriptor, "version=\"${file.jarVersion}\"",
            manifest: "Manifest-Version: 1.0\r\n\r\nName: other.class\r\nImplementation-Version: 9.0\r\n\r\n");
        WriteFmlJar(folder, "version_consumer", descriptor, "version=\"${global.neoForgeVersion}\"",
            "[[dependencies.version_consumer]]\nmodId=\"no_main_version\"\nversionRange=\"[999,1000)\"");
        var context = FmlContext("1.21.1", "neoforge", "21.1.216");
        var report = Local.Inspect(folder, context);
        Equal("1", report.Mods.Single(mod => mod.Id == "implicit_version").Version);
        Equal("1.3.0", report.Mods.Single(mod => mod.Id == "main_manifest").Version);
        Equal("0.0NONE", report.Mods.Single(mod => mod.Id == "no_main_version").Version);
        Equal("21.1.216", report.Mods.Single(mod => mod.Id == "version_consumer").Version);
        Equal(ModDependencyMatchState.Satisfied, report.Edges.Single(edge => edge.Requirement.Id == "no_main_version").StateValue);
        Equal(false, report.MetadataIncomplete);

        var newerLoader = Local.Inspect(folder, FmlContext("1.21.1", "neoforge", "21.1.217"));
        Equal("21.1.217", newerLoader.Mods.Single(mod => mod.Id == "version_consumer").Version);

        string earlyNeo = fixture.Folder("early-neo-version-key");
        WriteFmlJar(earlyNeo, "early_neo", "META-INF/mods.toml", "version=\"${global.forgeVersion}\"");
        Equal("47.1.106", Local.Inspect(earlyNeo, FmlContext("1.20.1", "neoforge", "47.1.106")).Mods.Single().Version);

        string invalidFolder = fixture.Folder("fml-invalid-versions");
        WriteFmlJar(invalidFolder, "explicit_empty", descriptor, "version=\"\"");
        WriteFmlJar(invalidFolder, "unresolved_token", descriptor, "version=\"${global.unknownVersion}\"");
        var invalid = Local.Inspect(invalidFolder, context);
        Equal(true, invalid.MetadataIncomplete);
        True(invalid.Mods.All(mod => mod.Version != "1"), "Only an omitted version may use the FML default.");
    }

    private static Context FmlContext(string game, string loader, string version) {
        var result = new Context { MinecraftVersion = game, JavaVersion = "21", LoaderKnown = true };
        result.LoaderVersions[loader] = version;
        result.AdditionalBuiltins["javafml"] = "4.0.45";
        return result;
    }

    private static void WriteFmlJar(string folder, string id, string descriptor, string version,
        string dependencies = "", string? manifest = null) {
        using var archive = ZipFile.Open(Path.Combine(folder, id + ".jar"), ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(descriptor).Open()))
            writer.Write($"modLoader=\"javafml\"\nloaderVersion=\"*\"\nlicense=\"MIT\"\n[[mods]]\nmodId=\"{id}\"\n{version}\n{dependencies}");
        if (manifest is not null) {
            using var writer = new StreamWriter(archive.CreateEntry("META-INF/MANIFEST.MF").Open());
            writer.Write(manifest);
        }
    }
}
