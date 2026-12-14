// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    private static bool UsesModernFml(TContext context) => context.LoaderKnown && !IsLegacyForge(context) &&
        (context.LoaderVersions.ContainsKey("forge") || context.LoaderVersions.ContainsKey("neoforge"));

    private static void ApplyJarJarSelection(TReport report, CancellationToken token) {
        foreach (var mod in report.Mods) mod.JarJarSelected = mod.JarJarSuppressed = mod.JarJarAmbiguous = false;
        if (!UsesModernFml(report.Context)) return;

        var nested = report.Mods.Where(mod => mod.IsNested && !mod.IsMetadataOnly && mod.JarJarArchive.Length > 0)
            .ToLookup(mod => (FilePathKey(mod.RootPath).ToUpperInvariant(), mod.JarJarArchive));
        var sourceIds = report.Mods.Where(mod => mod.Enabled && !mod.IsNested && !mod.IsMetadataOnly &&
                !mod.IncompatibleLoader && SideApplies(mod.Side, report.Context))
            .GroupBy(mod => FilePathKey(mod.RootPath), StringComparer.OrdinalIgnoreCase)
            .Select(Identification).ToHashSet(StringComparer.Ordinal);
        // FML resolves coordinates first, then drops selected nested archives whose mod IDs identify a source archive.
        var shadowed = nested.Where(archive => sourceIds.Contains(Identification(archive))).Select(archive => archive.Key).ToHashSet();
        var requests = report.Mods.Where(mod => mod.Enabled && !mod.IncompatibleLoader &&
                SideApplies(mod.Side, report.Context) && mod.JarJarDeclarations is { Count: > 0 })
            .SelectMany(mod => mod.JarJarDeclarations!.Select(declaration => (Owner: mod, Declaration: declaration)))
            .GroupBy(request => (request.Declaration.Group, request.Declaration.Artifact));
        foreach (var group in requests) {
            token.ThrowIfCancellationRequested();
            string coordinate = group.Key.Group + ":" + group.Key.Artifact;
            // JarJar de-duplicates declarations, then intersects all requested ranges for a coordinate.
            // A lone descriptor uses the selector's shortcut. A tie in source copies has no guaranteed order.
            var descriptors = group.GroupBy(request => request.Declaration with { Present = true }).ToArray();
            string[] ranges = descriptors.Select(descriptor => descriptor.Key.Range).Distinct(StringComparer.Ordinal).ToArray();
            bool validRanges = ranges.All(ModDependencyVersions.IsMavenRangeValid);
            var choices = descriptors.Select(descriptor => {
                var state = !validRanges ? ModDependencyMatchState.Unknown :
                    descriptors.Length == 1 ? ModDependencyMatchState.Satisfied :
                    ModDependencyVersions.Combine(ranges.Select(range => ModDependencyVersions.MatchVersion(descriptor.Key.Version, range, "maven")), true);
                var archives = descriptor.Select(request => (
                    FilePathKey(request.Owner.RootPath).ToUpperInvariant(),
                    request.Owner.JarJarArchive + request.Declaration.Path + "!"
                )).Distinct().ToArray();
                return (State: state, Archives: archives, Present: descriptor.All(request => request.Declaration.Present));
            }).ToArray();
            var possible = choices.Where(choice => choice.State != ModDependencyMatchState.Unsatisfied).ToArray();
            bool hasUncertainty = possible.Any(choice => choice.State == ModDependencyMatchState.Unknown || !choice.Present);
            var possibleArchives = possible.SelectMany(choice => choice.Archives).Distinct().ToArray();
            var knownArchives = possibleArchives.Where(key => nested.Contains(key) && !shadowed.Contains(key)).ToArray();
            bool equivalent = knownArchives.Length == 0 || possibleArchives.All(key =>
                !shadowed.Contains(key) && SameJarJarModules(nested[knownArchives[0]], nested[key]));
            bool ambiguous = hasUncertainty || !equivalent;
            if (possible.Length == 0 || ambiguous) {
                var owners = group.Select(request => request.Owner).Distinct().OrderBy(mod => mod.RootPath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(mod => mod.Key, StringComparer.Ordinal).ToList();
                string details = string.Join("、", ranges.Take(8));
                report.Issues.Add(new TIssue {
                    KindValue = ModDependencyIssueKind.DependencySelection,
                    Owner = owners[0], RelatedMods = owners,
                    Requirement = new TDependency { Id = coordinate },
                    IsError = possible.Length == 0,
                    Message = possible.Length == 0
                        ? $"内嵌库 {coordinate} 没有满足全部声明的版本（{details}）。"
                        : $"无法核对加载器会选用的内嵌库 {coordinate}（{details}）。"
                });
            }

            var chosen = !ambiguous && knownArchives.Length > 0 ? knownArchives[0] : default;
            var allowed = possibleArchives.ToHashSet();
            foreach (var key in choices.SelectMany(choice => choice.Archives).Distinct()) {
                foreach (var mod in nested[key]) {
                    mod.JarJarSelected |= key == chosen;
                    mod.JarJarAmbiguous |= ambiguous && allowed.Contains(key);
                    mod.JarJarSuppressed |= !allowed.Contains(key) || (!ambiguous && key != chosen);
                }
            }
        }
        foreach (var mod in report.Mods.Where(mod => mod.JarJarSelected || mod.JarJarAmbiguous))
            mod.JarJarSuppressed = false;
        foreach (var key in shadowed)
            foreach (var mod in nested[key]) mod.JarJarSuppressed = true;

        static string Identification(IEnumerable<TMod> mods) => string.Concat(mods.Select(mod => mod.Id));
    }

    private static bool SameJarJarModules(IEnumerable<TMod> first, IEnumerable<TMod> second) {
        static IEnumerable<string> Signature(IEnumerable<TMod> mods) => mods.Select(mod =>
            mod.Id + "\n" + mod.Version + "\n" + mod.Side + "\n" + string.Join("\n", mod.Dependencies
                .Select(dependency => dependency.KindValue + ":" + dependency.Side + ":" + dependency.Ordering + ":" + dependency.Display)
                .Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal);
        return Signature(first).SequenceEqual(Signature(second), StringComparer.Ordinal);
    }

    private static void ApplyFmlLoadOrdering(TReport report, List<TMod> active, CancellationToken token) {
        if (!UsesModernFml(report.Context)) return;
        // Forge and older NeoForge sort archives. NeoForge since 1.20.6 sorts individual mod declarations.
        bool byMod = report.Context.LoaderVersions.ContainsKey("neoforge") &&
            Version.TryParse(report.Context.MinecraftVersion, out var minecraft) && minecraft >= new Version(1, 20, 6);
        string Unit(TMod mod) => byMod ? mod.Key : FilePathKey(mod.RootPath).ToUpperInvariant() + "!" + mod.JarJarArchive;
        var owners = new Dictionary<string, TMod>(StringComparer.Ordinal);
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var participants = active.Where(mod => !mod.IsCandidate).ToLookup(mod => mod.Id, StringComparer.Ordinal);
        foreach (var mod in participants.SelectMany(group => group)) {
            foreach (var dependency in mod.Dependencies) {
                token.ThrowIfCancellationRequested();
                if (dependency.IsUnknown || dependency.Ordering is not ("BEFORE" or "AFTER")) continue;
                // FML checks dependency side for version validation. Sorting uses every declared ordering.
                var targets = participants[dependency.Id];
                if (targets.Take(2).Count() != 1) continue;
                var target = targets.First();
                string owner = Unit(mod), peer = Unit(target);
                if (owner == peer) continue;
                owners.TryAdd(owner, mod);
                owners.TryAdd(peer, target);
                string from = dependency.Ordering == "BEFORE" ? owner : peer;
                string to = dependency.Ordering == "BEFORE" ? peer : owner;
                AddEdge(graph, from, to);
                AddEdge(reverse, to, from);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var finished = new Stack<string>();
        var stack = new Stack<(string Id, bool Exit)>();
        foreach (string root in owners.Keys) {
            stack.Push((root, false));
            while (stack.TryPop(out var node)) {
                token.ThrowIfCancellationRequested();
                if (node.Exit) { finished.Push(node.Id); continue; }
                if (!seen.Add(node.Id)) continue;
                stack.Push((node.Id, true));
                if (graph.TryGetValue(node.Id, out var next))
                    foreach (string id in next) stack.Push((id, false));
            }
        }
        seen.Clear();
        var pending = new Stack<string>();
        while (finished.TryPop(out string? root)) {
            if (!seen.Add(root)) continue;
            var members = new List<TMod>();
            pending.Push(root);
            while (pending.TryPop(out string? id)) {
                token.ThrowIfCancellationRequested();
                members.Add(owners[id]);
                if (reverse.TryGetValue(id, out var predecessors))
                    foreach (string parent in predecessors)
                        if (seen.Add(parent)) pending.Push(parent);
            }
            if (members.Count < 2) continue;
            members.Sort((a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
            report.Issues.Add(new TIssue {
                KindValue = ModDependencyIssueKind.LoadOrderCycle,
                Owner = members[0], RelatedMods = members, IsError = true,
                Message = "模组加载顺序存在循环：" + string.Join("、", members.Take(8).Select(mod => mod.Display))
            });
        }

        static void AddEdge(Dictionary<string, HashSet<string>> edges, string from, string to) {
            if (!edges.TryGetValue(from, out var targets)) edges.Add(from, targets = new(StringComparer.Ordinal));
            targets.Add(to);
        }
    }
}
