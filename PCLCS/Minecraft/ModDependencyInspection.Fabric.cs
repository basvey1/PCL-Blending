// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    private static bool UsesFabricResolver(TContext context) =>
        context.LoaderKnown && context.LoaderVersions.ContainsKey("fabricloader") && !context.LoaderVersions.ContainsKey("quilt_loader");

    private static List<TMod> FilterFabricActiveMods(List<TMod> active) {
        // Discovery only visits a nested archive through a parent available in the current environment.
        if (!active.Any(mod => mod.FabricParentKey is not null)) return active;
        var byKey = active.GroupBy(mod => mod.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return active.Where(mod => IsDiscoveredFabricMod(mod, byKey)).ToList();
    }

    private static bool IsDiscoveredFabricMod(TMod mod, IReadOnlyDictionary<string, TMod> active) {
        int ancestors = 0;
        while (mod.FabricParentKey is { } key) {
            if (!active.TryGetValue(key, out var parent) || ++ancestors > MaxNestedDepth) return false;
            mod = parent;
        }
        return true;
    }

    public static Dictionary<TEdge, List<TMod>> FabricGraphProviderAlternatives(TReport report) {
        var alternatives = new Dictionary<TEdge, List<TMod>>();
        if (!UsesFabricResolver(report.Context)) return alternatives;
        var active = ActiveMods(report);
        var selected = active.Where(mod => !mod.IsCandidate).Select(mod => mod.Key).ToHashSet(StringComparer.Ordinal);
        var withChildren = active.Where(mod => mod.FabricParentKey is not null)
            .Select(mod => mod.FabricParentKey!).ToHashSet(StringComparer.Ordinal);
        // Equal leaf declarations with eligible parents are interchangeable for the graph.
        // The solver's witness remains authoritative for launch and update validation.
        var embedded = active.Where(mod => mod.IsNested && !mod.IsRuntimeCandidate && !withChildren.Contains(mod.Key) &&
                (mod.FabricParentKey is null || selected.Contains(mod.FabricParentKey)))
            .ToLookup(mod => (mod.Id, mod.Version, mod.Format));
        foreach (var edge in report.Edges) {
            if (!edge.Evaluated || edge.ConditionBypassed || edge.StateValue != ModDependencyMatchState.Satisfied ||
                edge.Requirement.KindValue != ModDependencyKind.Required || edge.Providers.Count != 1)
                continue;
            var chosen = edge.Providers[0];
            if (!chosen.IsNested || withChildren.Contains(chosen.Key) || !Simple(chosen)) continue;
            var choices = embedded[(chosen.Id, chosen.Version, chosen.Format)].Where(mod => Simple(mod) &&
                mod.Group == chosen.Group && mod.Side == chosen.Side && mod.FabricSchema == chosen.FabricSchema &&
                mod.Provides.Count == chosen.Provides.Count && mod.Provides.All(pair =>
                    chosen.Provides.TryGetValue(pair.Key, out var version) && version == pair.Value) &&
                Dependencies(mod).SequenceEqual(Dependencies(chosen))).ToList();
            if (choices.Select(mod => FilePathKey(mod.RootPath)).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                alternatives.Add(edge, choices);
        }
        return alternatives;

        static bool Simple(TMod mod) => mod.Dependencies.All(dep => dep.Children.Count == 0 && dep.Unless is null);
        static IEnumerable<string> Dependencies(TMod mod) => mod.Dependencies.Select(dep =>
            Newtonsoft.Json.JsonConvert.SerializeObject(new { dep.KindValue, dep.Id, dep.Versions, dep.Syntax,
                dep.Side, dep.IsUnknown, dep.EnforceWhenPresent })).Order(StringComparer.Ordinal);
    }

    private static Dictionary<TMod, IReadOnlyList<TDependency>> EffectiveFabricDependencies(TReport report, List<TMod> active) {
        Dictionary<TMod, IReadOnlyList<TDependency>> effective = new();
        if (!UsesFabricResolver(report.Context)) return effective;

        var overrides = ReadFabricOverrides(report, active.FirstOrDefault(mod => mod.FabricSchema >= 0));
        var environmentDisabledMods = report.Mods.Where(mod => mod.FabricSchema is 0 or 1 && mod.Enabled &&
            !SideApplies(mod.Side, report.Context)).ToList();
        if (overrides.Count == 0 && environmentDisabledMods.Count == 0) return effective;

        var byKey = active.GroupBy(mod => mod.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var seenIds = active.Concat(report.Builtins).SelectMany(mod => Identities(mod).Keys).ToHashSet(StringComparer.Ordinal);
        var environmentDisabled = environmentDisabledMods.Where(mod => IsDiscoveredFabricMod(mod, byKey))
            .ToLookup(mod => mod.Id, StringComparer.Ordinal);

        foreach (var mod in active.Where(mod => mod.FabricSchema >= 0)) {
            if (!overrides.TryGetValue(mod.Id, out var edits) && environmentDisabled.Count == 0) continue;
            var dependencies = mod.Dependencies.ToList();
            if (edits is not null) {
                foreach (var edit in edits) {
                    if (edit.Replace is not null) {
                        dependencies.RemoveAll(dep => dep.KindValue == edit.Kind);
                        dependencies.AddRange(edit.Replace);
                    } else {
                        if (edit.Remove is not null)
                            dependencies.RemoveAll(dep => dep.KindValue == edit.Kind && edit.Remove.Contains(dep.Id));
                        if (edit.Add is not null) dependencies.AddRange(edit.Add);
                    }
                }
            }
            if (mod.FabricSchema is 0 or 1) {
                for (int i = 0; i < dependencies.Count; i++) {
                    var dep = dependencies[i];
                    if (dep.IsUnknown || dep.KindValue is not (ModDependencyKind.Required or ModDependencyKind.Recommended) ||
                        seenIds.Contains(dep.Id) || !environmentDisabled[dep.Id].Any(provider =>
                            MatchProviderVersion(provider, dep, report.Context) == ModDependencyMatchState.Satisfied))
                        continue;
                    // Fabric relaxes this case only for a matching provider skipped by environment.
                    dependencies[i] = new TDependency { Id = dep.Id, Versions = dep.Versions, Syntax = dep.Syntax,
                        KindValue = ModDependencyKind.Suggested, Side = dep.Side, Reason = dep.Reason };
                }
            }
            effective.Add(mod, dependencies);
        }
        return effective;
    }

    private sealed record FabricOverride(ModDependencyKind Kind, List<TDependency>? Replace, HashSet<string>? Remove, List<TDependency>? Add);

    private static readonly Dictionary<string, ModDependencyKind> FabricOverrideKinds = new(StringComparer.Ordinal) {
        ["depends"] = ModDependencyKind.Required, ["recommends"] = ModDependencyKind.Recommended,
        ["suggests"] = ModDependencyKind.Suggested, ["breaks"] = ModDependencyKind.Incompatible, ["conflicts"] = ModDependencyKind.Conflict
    };

    private static Dictionary<string, List<FabricOverride>> ReadFabricOverrides(TReport report, TMod? owner) {
        var result = new Dictionary<string, List<FabricOverride>>(StringComparer.Ordinal);
        if (report.Context.FabricDependencyOverridesContents is not { } content || owner is null) return result;
        try {
            var json = JObject.Parse(content, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (json.Properties().FirstOrDefault()?.Name != "version" || json["version"]?.Type != JTokenType.Integer ||
                json["version"]!.ToString() != "1" || json.Properties().Any(p => p.Name is not ("version" or "overrides")) ||
                (json["overrides"] is not null && json["overrides"] is not JObject))
                throw new FormatException();
            if (json["overrides"] is not JObject mods) return result;
            foreach (var entry in mods.Properties()) {
                if (entry.Value is not JObject changes) throw new FormatException();
                var entries = new Dictionary<string, List<TDependency>>(StringComparer.Ordinal);
                foreach (var change in changes.Properties()) {
                    string key = change.Name.TrimStart('+', '-');
                    if (!FabricOverrideKinds.TryGetValue(key, out var kind) || change.Name.Length > key.Length + 1 ||
                        change.Value is not JObject values)
                        throw new FormatException();
                    var deps = new List<TDependency>();
                    foreach (var dep in values.Properties()) {
                        if (dep.Value.Type != JTokenType.String && (dep.Value is not JArray array ||
                            array.Any(value => value.Type != JTokenType.String)))
                            throw new FormatException();
                        deps.Add(new TDependency { Id = CanonicalId(dep.Name), Versions = dep.Value.DeepClone(), KindValue = kind });
                    }
                    entries.Add(change.Name, deps);
                }
                var edits = new List<FabricOverride>();
                foreach (var (key, kind) in FabricOverrideKinds) {
                    entries.TryGetValue(key, out var replace);
                    entries.TryGetValue("-" + key, out var remove);
                    entries.TryGetValue("+" + key, out var add);
                    if (replace is not null || remove is not null || add is not null)
                        edits.Add(new FabricOverride(kind, replace, remove?.Select(dep => dep.Id).ToHashSet(StringComparer.Ordinal), add));
                }
                result.Add(entry.Name, edits);
            }
        } catch (Exception error) when (error is Newtonsoft.Json.JsonException or FormatException) {
            report.Issues.Add(new TIssue {
                Owner = owner, RelatedMods = new List<TMod> { owner }, IsError = false,
                KindValue = ModDependencyIssueKind.DependencySelection,
                Requirement = new TDependency { Id = "fabric_loader_dependencies.json", KindValue = ModDependencyKind.Required },
                Message = "无法核对 Fabric 实例的依赖覆盖文件。"
            });
            result.Clear();
        }
        return result;
    }

    private enum FabricSelectionState { Satisfied, Unsatisfied, Uncertain }
    private sealed record FabricSelectionProblem(FabricSelectionState State, TMod[] Related, string[] Choices);
    private sealed record FabricClause(int[] Literals, int[] Related);

    private sealed record FabricSelection(HashSet<TMod> Resolved, HashSet<TMod> Selected,
        HashSet<TMod> UnresolvedAlternatives, List<FabricSelectionProblem> Problems) {
        internal static readonly FabricSelection Unneeded = new([], [], [], []);
        internal bool Includes(TMod mod) => !Resolved.Contains(mod) || Selected.Contains(mod);
        internal bool Requires(TMod mod) => Resolved.Contains(mod) ? Selected.Contains(mod) :
            !UnresolvedAlternatives.Contains(mod) && (!mod.IsNested || mod.JarJarSelected);
    }

    private static FabricSelection SelectFabricMods(TReport report, List<TMod> active,
        Dictionary<TMod, IReadOnlyList<TDependency>> effective, CancellationToken token) {
        if (!UsesFabricResolver(report.Context)) return FabricSelection.Unneeded;
        var candidates = active.Concat(report.Builtins).OrderBy(mod => mod.IsNested).ThenByDescending(mod => mod.IsBuiltin)
            .ThenBy(mod => mod.Id, StringComparer.Ordinal).ThenByDescending(mod => mod.Version, StringComparer.Ordinal)
            .ThenBy(mod => mod.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var domains = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < candidates.Length; i++) {
            token.ThrowIfCancellationRequested();
            foreach (string id in Identities(candidates[i]).Keys) {
                if (!domains.TryGetValue(id, out var providers)) domains.Add(id, providers = new List<int>());
                providers.Add(i + 1); // literal zero is unused
            }
        }
        var choices = domains.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
        if (choices.Length == 0) return FabricSelection.Unneeded;

        var choiceIds = choices.ToHashSet(StringComparer.Ordinal);
        TMod[] related = active.Where(mod => Identities(mod).Keys.Any(choiceIds.Contains) ||
            GetDependencies(mod).Any(dep => dep.KindValue == ModDependencyKind.Required && choiceIds.Contains(dep.Id)))
            .OrderBy(mod => mod.IsNested).ThenBy(mod => mod.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var alternatives = active.Where(mod => choiceIds.Contains(mod.Id)).ToHashSet();
        FabricSelection Uncertain() => new([], [], alternatives,
            [new FabricSelectionProblem(FabricSelectionState.Uncertain, related, choices)]);
        IReadOnlyList<TDependency> GetDependencies(TMod mod) =>
            effective.TryGetValue(mod, out var deps) ? deps : mod.Dependencies;

        const int maxClauses = 64_000;
        if (candidates.Length > 8_192) return Uncertain();
        FabricSelection selection = new([], [], alternatives, []);
        var forced = new bool[candidates.Length + 1];
        for (int i = 0; i < candidates.Length; i++) {
            var mod = candidates[i];
            if (mod.IsBuiltin || !mod.IsNested && domains[mod.Id].Count == 1) {
                forced[i + 1] = true;
                selection.Resolved.Add(mod);
                selection.Selected.Add(mod);
            }
        }
        var clauses = new List<FabricClause>();
        var components = Enumerable.Range(0, candidates.Length + 1).ToArray();
        int Find(int variable) {
            while (components[variable] != variable) {
                components[variable] = components[components[variable]];
                variable = components[variable];
            }
            return variable;
        }
        void AddClause(int[] original, string? uniqueId = null) {
            // Known root selections cannot couple otherwise independent components.
            if (original.Any(item => item > 0 && forced[item])) return;
            int[] literals = original.Where(item => !forced[Math.Abs(item)]).ToArray();
            if (literals.Length == 0) {
                // Ordinary missing/version errors on fixed roots are diagnosed by the resolved edges.
                if (uniqueId is not null)
                    selection.Problems.Add(new(FabricSelectionState.Unsatisfied,
                        original.Select(item => candidates[Math.Abs(item) - 1]).Where(mod => !mod.IsBuiltin).ToArray(), [uniqueId]));
                return;
            }
            foreach (int item in literals.Skip(1))
                components[Find(Math.Abs(item))] = Find(Math.Abs(literals[0]));
            clauses.Add(new FabricClause(literals, original.Select(Math.Abs).Distinct().ToArray()));
        }
        foreach (var (id, providers) in domains) {
            token.ThrowIfCancellationRequested();
            // A required top-level ID may also be provided by an alias or a nested candidate.
            if (providers.Any(i => !candidates[i - 1].IsNested)) AddClause(providers.ToArray());
            long pairs = (long)providers.Count * (providers.Count - 1) / 2;
            if (clauses.Count + pairs > maxClauses) return Uncertain();
            for (int i = 0; i < providers.Count; i++)
                for (int j = i + 1; j < providers.Count; j++)
                    AddClause(new[] { -providers[i], -providers[j] }, id);
        }

        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < candidates.Length; i++) byKey.TryAdd(candidates[i].Key, i + 1);
        for (int i = 0; i < candidates.Length; i++) {
            token.ThrowIfCancellationRequested();
            var mod = candidates[i];
            int literal = i + 1;
            if (mod.FabricParentKey is { } parent && byKey.TryGetValue(parent, out int parentLiteral))
                AddClause(new[] { -literal, parentLiteral });
            foreach (var dep in GetDependencies(mod)) {
                if (dep.IsUnknown || !SideApplies(dep.Side, report.Context) ||
                    dep.Children.Count != 0 || dep.Unless is not null || (report.Context.IgnoreJavaRequirements && dep.Id == "java"))
                    continue;
                if (dep.KindValue == ModDependencyKind.Required) {
                    // An undecidable version remains a possible provider. The normal edge reports its uncertainty.
                    var required = new List<int> { -literal };
                    if (domains.TryGetValue(dep.Id, out var providers))
                        required.AddRange(providers.Where(provider =>
                            MatchProviderVersion(candidates[provider - 1], dep, report.Context) != ModDependencyMatchState.Unsatisfied));
                    AddClause(required.ToArray());
                } else if (dep.KindValue == ModDependencyKind.Incompatible && domains.TryGetValue(dep.Id, out var brokenProviders)) {
                    foreach (int provider in brokenProviders) {
                        if (MatchProviderVersion(candidates[provider - 1], dep, report.Context) == ModDependencyMatchState.Satisfied)
                            AddClause(new[] { -literal, -provider });
                    }
                }
                if (clauses.Count > maxClauses) return Uncertain();
            }
        }

        var selected = new sbyte[candidates.Length + 1];
        int remainingSteps = 2_000_000, remainingBranches = 256;
        foreach (var component in clauses.GroupBy(clause => Find(Math.Abs(clause.Literals[0])))) {
            token.ThrowIfCancellationRequested();
            var local = component.ToArray();
            int[] variables = local.SelectMany(clause => clause.Literals).Select(Math.Abs).Distinct().ToArray();
            var state = Search(local, selected, 0);
            if (state == FabricSelectionState.Satisfied) {
                foreach (int variable in variables) {
                    var mod = candidates[variable - 1];
                    selection.UnresolvedAlternatives.Remove(mod);
                    selection.Resolved.Add(mod);
                    if (selected[variable] > 0) selection.Selected.Add(mod);
                }
            } else {
                var party = local.SelectMany(clause => clause.Related).Distinct()
                    .Select(variable => candidates[variable - 1]).Where(mod => !mod.IsBuiltin)
                    .OrderBy(mod => mod.IsNested).ThenBy(mod => mod.Key, StringComparer.OrdinalIgnoreCase).ToArray();
                var localChoices = variables.SelectMany(variable => Identities(candidates[variable - 1]).Keys).Where(choiceIds.Contains)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                if (localChoices.Length > 0) selection.Problems.Add(new(state, party, localChoices));
            }
            foreach (int variable in variables) selected[variable] = 0;
        }
        return selection;

        FabricSelectionState Search(FabricClause[] local, sbyte[] assignment, int depth) {
            if (depth > 64) return FabricSelectionState.Uncertain;
            int branch;
            bool changed;
            do {
                token.ThrowIfCancellationRequested();
                branch = 0;
                int shortest = int.MaxValue;
                changed = false;
                foreach (var clause in local) {
                    int unresolved = 0, first = 0;
                    bool satisfied = false;
                    foreach (int item in clause.Literals) {
                        if (--remainingSteps < 0) return FabricSelectionState.Uncertain;
                        int value = assignment[Math.Abs(item)] * Math.Sign(item);
                        if (value > 0) { satisfied = true; break; }
                        if (value != 0) continue;
                        if (first == 0) first = item;
                        unresolved++;
                    }
                    if (satisfied) continue;
                    if (unresolved == 0) return FabricSelectionState.Unsatisfied;
                    if (unresolved == 1) {
                        assignment[Math.Abs(first)] = (sbyte)Math.Sign(first);
                        changed = true;
                    } else if (unresolved < shortest) {
                        shortest = unresolved;
                        branch = first;
                    }
                }
            } while (changed);
            if (branch == 0) return FabricSelectionState.Satisfied;
            if (--remainingBranches < 0) return FabricSelectionState.Uncertain;

            var alternative = (sbyte[])assignment.Clone();
            int variable = Math.Abs(branch);
            assignment[variable] = (sbyte)Math.Sign(branch);
            var preferred = Search(local, assignment, depth + 1);
            if (preferred is FabricSelectionState.Satisfied or FabricSelectionState.Uncertain) return preferred;
            alternative[variable] = (sbyte)-Math.Sign(branch);
            var fallback = Search(local, alternative, depth + 1);
            if (fallback == FabricSelectionState.Satisfied) alternative.CopyTo(assignment, 0);
            return fallback;
        }
    }

    private static void ReportFabricSelection(TReport report, FabricSelection selection) {
        foreach (var problem in selection.Problems) {
            if (problem.Related.FirstOrDefault() is not { } owner) continue;
            bool confirmed = problem.State == FabricSelectionState.Unsatisfied && !report.MetadataIncomplete;
            string choices = string.Join("、", problem.Choices.Take(8));
            report.Issues.Add(new TIssue {
                Owner = owner, RelatedMods = problem.Related.ToList(), IsError = confirmed,
                KindValue = ModDependencyIssueKind.DependencySelection,
                Requirement = new TDependency { Id = "fabric", Versions = new JArray(problem.Choices), KindValue = ModDependencyKind.Required },
                Message = confirmed ? $"Fabric 无法为这些模组选择共同的依赖版本：{choices}。"
                    : $"Fabric 的内嵌或替代模组选版需要进一步核对：{choices}。"
            });
        }
    }
}
