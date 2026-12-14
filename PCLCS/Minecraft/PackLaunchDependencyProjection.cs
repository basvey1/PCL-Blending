// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    private static readonly StringComparer LaunchPaths = StringComparer.OrdinalIgnoreCase;

    /// <summary>Shows problems caused by changes to the author's mod set while retaining the actual graph for repair.</summary>
    public static TReport ProjectPackLaunch(TReport report, CancellationToken token = default,
        Func<PackDependencyFile, string?>? findOriginal = null) {
        if (report.PackOrigin is not { IsPack: true } origin) return report;

        var result = new TReport {
            Context = report.Context, Builtins = report.Builtins, Mods = report.Mods,
            Edges = report.Edges, ReverseDependencies = report.ReverseDependencies, PackOrigin = origin,
            OnlineFiles = report.OnlineFiles, OnlineAttempted = report.OnlineAttempted,
            OnlineCheckedAtUtc = report.OnlineCheckedAtUtc, OnlineRequests = report.OnlineRequests
        };
        var actualByPath = report.Mods.Where(mod => !string.IsNullOrEmpty(mod.RootPath))
            .ToLookup(mod => FilePathKey(mod.RootPath), LaunchPaths);
        var actualFiles = origin.Files.Where(file => file.LocalRelative is not null)
            .ToLookup(file => FilePathKey(origin.FullPathForLaunch(file.LocalRelative!)), LaunchPaths);
        var changedPaths = actualFiles.Where(group => group.Count() == 1 && origin.ChangedForLaunch(group.First()))
            .Select(group => group.Key).ToHashSet(LaunchPaths);
        if (changedPaths.Count == 0 && !origin.Files.Any(file => origin.ChangedForLaunch(file) || file.Role == PackDependencyFileRole.Ambiguous))
            return result;
        bool complete = origin.Complete;
        var originalPaths = new HashSet<string>(LaunchPaths);
        var baseline = new TReport { Context = report.Context, Builtins = report.Builtins };
        foreach (PackDependencyFile file in origin.Files.Where(origin.AuthorEnabledForLaunch)) {
            token.ThrowIfCancellationRequested();
            string expectedPath = FilePathKey(origin.FullPathForLaunch(file.Relative));
            string? source = origin.VerifiedOriginalForLaunch(file, findOriginal, token);
            if (source is null) {
                complete = false;
                continue;
            }

            string sourcePath = FilePathKey(source);
            IEnumerable<TMod> originals = actualByPath[sourcePath];
            if (!actualByPath.Contains(sourcePath)) {
                var archive = ReadSingleArchive(source, report.Context, token);
                originals = archive.Mods;
                if (archive.MetadataIncomplete) complete = false;
            }
            var modules = originals.ToArray();
            if (modules.Length == 0) {
                complete = false;
                continue;
            }
            originalPaths.Add(expectedPath);
            foreach (TMod original in modules) {
                TMod copy = original.CopyWithEnabled(true);
                copy.RootPath = expectedPath;
                baseline.Mods.Add(copy);
            }
        }
        BuildReport(baseline, token);
        var existingIssues = baseline.Issues.ToLookup(issue => IssueKey(issue, false));
        var unmet = baseline.Edges.Where(edge => edge.Evaluated && edge.StateValue == ModDependencyMatchState.Unsatisfied &&
            edge.Requirement.KindValue is ModDependencyKind.Required or ModDependencyKind.Optional)
            .Select(edge => RequirementKey(edge.Owner, edge.Requirement, false)).ToHashSet();
        var duplicateCounts = baseline.Issues.Where(issue => issue.KindValue == ModDependencyIssueKind.DuplicateId)
            .ToLookup(issue => issue.Owner.Id, StringComparer.Ordinal);
        var satisfied = baseline.Edges.Where(edge => edge.Evaluated && edge.StateValue == ModDependencyMatchState.Satisfied)
            .Select(edge => RequirementKey(edge.Owner, edge.Requirement, false)).ToHashSet();
        var oldUnknown = baseline.Edges.Where(Unverified)
            .Select(edge => RequirementKey(edge.Owner, edge.Requirement, false)).ToHashSet();
        foreach (TIssue issue in report.Issues) {
            token.ThrowIfCancellationRequested();
            if (issue.KindValue == ModDependencyIssueKind.Recommendation) continue;
            if (issue.KindValue == ModDependencyIssueKind.DuplicateId) {
                int originalCount = duplicateCounts[issue.Owner.Id].Where(old => old.IsError || !issue.IsError)
                    .Select(old => old.RelatedMods.Count).DefaultIfEmpty(0).Max();
                if (issue.RelatedMods.Count > Math.Max(1, originalCount) &&
                    (complete || issue.RelatedMods.Any(IsChanged))) result.Issues.Add(issue);
                continue;
            }
            if (existingIssues[IssueKey(issue, true)].Any(old => old.IsError || !issue.IsError)) continue;
            // The same requirement was already unmet even if its diagnosis changed from missing to wrong version.
            if (issue.Requirement is not null && unmet.Contains(RequirementKey(issue.Owner, issue.Requirement, true))) continue;
            if (complete || IsNewOwner(issue.Owner) ||
                (issue.Requirement is not null && satisfied.Contains(RequirementKey(issue.Owner, issue.Requirement, true))) ||
                (issue.KindValue is ModDependencyIssueKind.VersionMismatch or ModDependencyIssueKind.Incompatible or
                    ModDependencyIssueKind.DependencySelection or ModDependencyIssueKind.LoadOrderCycle && issue.RelatedMods.Any(IsChanged)))
                result.Issues.Add(issue);
        }
        foreach (TEdge edge in report.Edges.Where(Unverified)) {
            token.ThrowIfCancellationRequested();
            var key = RequirementKey(edge.Owner, edge.Requirement, true);
            bool changedProvider = edge.Providers.Any(IsChanged);
            if ((!oldUnknown.Contains(key) || changedProvider) &&
                (complete || IsNewOwner(edge.Owner) || changedProvider || satisfied.Contains(key)))
                result.Notices.Add($"无法核对 {edge.Owner.Display} 的兼容性声明：{edge.Requirement.Display}");
        }
        if (report.MetadataIncomplete) {
            foreach (string path in changedPaths) {
                token.ThrowIfCancellationRequested();
                if (actualFiles[path].First().Disabled || !ReadSingleArchive(path, report.Context, token).MetadataIncomplete) continue;
                result.Notices.Add("无法完整读取已添加或更改模组的声明：" + Path.GetFileName(path));
                result.MetadataIncomplete = true;
            }
        }
        return result;

        (string Path, string Id, ModDependencyIssueKind Kind, ModDependencyKind? Relation, string Requirement) IssueKey(TIssue issue, bool installed) =>
            (PathKey(issue.Owner, installed), issue.Owner.Id, issue.KindValue, issue.Requirement?.KindValue, issue.Requirement?.Display ?? "");

        (string Path, string Id, ModDependencyKind Relation, string Requirement) RequirementKey(TMod owner, TDependency requirement, bool installed) =>
            (PathKey(owner, installed), owner.Id, requirement.KindValue, requirement.Display);

        string PathKey(TMod mod, bool installed) {
            string path = FilePathKey(mod.RootPath);
            if (installed && actualFiles[path].Count() == 1) {
                PackDependencyFile file = actualFiles[path].First();
                if (file.AuthorDeclared) path = FilePathKey(origin.FullPathForLaunch(file.Relative));
            }
            return path.ToUpperInvariant();
        }

        bool IsChanged(TMod mod) =>
            !mod.IsBuiltin && !string.IsNullOrEmpty(mod.RootPath) && changedPaths.Contains(FilePathKey(mod.RootPath));

        bool IsNewOwner(TMod mod) {
            if (!IsChanged(mod)) return false;
            PackDependencyFile file = actualFiles[FilePathKey(mod.RootPath)].First();
            return file.Role == PackDependencyFileRole.PersonalAdded || !file.AuthorDeclared || !origin.AuthorEnabledForLaunch(file) ||
                originalPaths.Contains(FilePathKey(origin.FullPathForLaunch(file.Relative)));
        }

        static bool Unverified(TEdge edge) =>
            edge.Evaluated && !edge.ConditionBypassed && edge.StateValue == ModDependencyMatchState.Unknown &&
            (edge.Requirement.KindValue is ModDependencyKind.Required or ModDependencyKind.Incompatible or ModDependencyKind.Conflict ||
                edge.Requirement.KindValue == ModDependencyKind.Optional && edge.Requirement.EnforceWhenPresent);
    }
}
