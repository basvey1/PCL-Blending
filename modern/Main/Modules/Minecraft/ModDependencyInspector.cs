// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using InspectionCore = PCLCS.ModDependencyInspection<PCL.ModDependencyInspector.InspectionContext, PCL.ModDependencyInspector.ModInfo, PCL.ModDependencyInspector.Dependency, PCL.ModDependencyInspector.DependencyEdge, PCL.ModDependencyInspector.InspectionIssue, PCL.ModDependencyInspector.RemovalImpact, PCL.ModDependencyInspector.InspectionReport, PCL.ModDependencyInspector.OnlineProjectInfo, PCL.ModDependencyInspector.OnlineDependency, PCL.ModDependencyInspector.OnlineFileInfo>;

namespace PCL
{

    // 原 LF 本地依赖类型与调用入口；声明解析、图、可靠度及版本规则由 C# 维护。
    internal sealed class ModDependencyInspector
    {
        private ModDependencyInspector()
        {
        }

        internal enum MatchState
        {
            Unknown,
            Satisfied,
            Unsatisfied
        }

        internal enum FileProviderKind
        {
            None,
            Required,
            Possible
        }

        internal enum DependencyKind
        {
            Required,
            Optional,
            Recommended,
            Suggested,
            Incompatible,
            Conflict
        }

        internal enum IssueKind
        {
            MissingRequired,
            DuplicateId,
            VersionMismatch,
            Incompatible,
            Recommendation,
            LoaderMismatch,
            DependencySelection,
            LoadOrderCycle
        }

        internal class InspectionContext : InspectionCore.ContextData
        {
        }

        internal class ModInfo : InspectionCore.ModData
        {
        }

        internal class Dependency : InspectionCore.DependencyData
        {

            public DependencyKind Kind;
            [JsonIgnore]
            public override ModDependencyKind KindValue
            {
                get
                {
                    return (ModDependencyKind)(int)Kind;
                }
                set
                {
                    Kind = (DependencyKind)(int)value;
                }
            }
        }

        internal class DependencyEdge : InspectionCore.EdgeData
        {

            public MatchState State;
            [JsonIgnore]
            public override ModDependencyMatchState StateValue
            {
                get
                {
                    return (ModDependencyMatchState)(int)State;
                }
                set
                {
                    State = (MatchState)(int)value;
                }
            }
        }

        internal class InspectionIssue : InspectionCore.IssueData
        {

            public IssueKind Kind;
            [JsonIgnore]
            public override ModDependencyIssueKind KindValue
            {
                get
                {
                    return (ModDependencyIssueKind)(int)Kind;
                }
                set
                {
                    Kind = (IssueKind)(int)value;
                }
            }
        }

        internal class RemovalImpact : InspectionCore.ImpactData
        {
        }

        internal class InspectionReport : InspectionCore.ReportData
        {
        }

        internal class OnlineProjectInfo : InspectionCore.OnlineProjectData
        {
        }

        internal class OnlineDependency : InspectionCore.OnlineDependencyData
        {
        }

        internal class OnlineFileInfo : InspectionCore.OnlineFileData
        {
        }

        private static readonly ModDependencyInstanceHost<PCL.ModMinecraft.McInstance> InstanceHost = new ModDependencyInstanceHost<PCL.ModMinecraft.McInstance>()
        {
            Reliable = new Func<PCL.ModMinecraft.McInstance, bool>(Instance => Instance.Version.Reliable),
            VanillaName = new Func<PCL.ModMinecraft.McInstance, string>(Instance => Instance.Version.VanillaName),
            ModLoaderVersions = new Func<PCL.ModMinecraft.McInstance, IEnumerable<KeyValuePair<string, string>>>(Instance => Instance.Version.ModLoaderVersions.Select(Pair => new KeyValuePair<string, string>(Pair.Key.ToString(), Pair.Value))),
            JsonObject = new Func<PCL.ModMinecraft.McInstance, JObject>(Instance => Instance.JsonObject),
            HasOptiFine = new Func<PCL.ModMinecraft.McInstance, bool>(Instance => Instance.Version.HasOptiFine),
            OptiFineAsMod = new Func<PCL.ModMinecraft.McInstance, bool>(Instance => Instance.Version.OptiFineAsMod),
            OptiFine = new Func<PCL.ModMinecraft.McInstance, string>(Instance => Instance.Version.OptiFine)
        };

        internal static InspectionContext ContextForInstance(PCL.ModMinecraft.McInstance Instance, string JavaVersion = null)
        {
            var context = InspectionCore.ContextForInstance(Instance, InstanceHost, JavaVersion);
            context.IgnoreJavaRequirements = true;
            if (context.LoaderVersions.ContainsKey("fabricloader") && !context.LoaderVersions.ContainsKey("quilt_loader")) {
                context.FabricDependencyOverridesPath = FabricDependencyOverrideFile.PathIn(Instance.PathIndie);
                context.FabricDependencyOverridesContents = FabricDependencyOverrideFile.Read(context.FabricDependencyOverridesPath);
            }
            return context;
        }
        internal static string FilePathKey(string FullPath)
        {
            return InspectionCore.FilePathKey(FullPath);
        }
        internal static bool SameFilePath(string First, string Second)
        {
            return InspectionCore.SameFilePath(First, Second);
        }
        internal static InspectionReport Inspect(string ModsFolder, InspectionContext Context = null, CancellationToken Token = default)
        {
            return InspectionCore.Inspect(ModsFolder, Context, Token);
        }

        internal static IReadOnlyList<ModUpdateDependencyFinding> FindNewUpdateProblems(string modsFolder, InspectionContext context,
            IReadOnlyDictionary<string, string> replacements, CancellationToken token)
        {
            var before = Inspect(modsFolder, context, token);
            var replaced = replacements.Keys.Select(FilePathKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var originalByStagedPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var after = new InspectionReport {
                Context = context, Builtins = before.Builtins, MetadataIncomplete = before.MetadataIncomplete
            };
            after.Mods.AddRange(before.Mods.Where(mod => !replaced.Contains(FilePathKey(mod.RootPath)))
                .Select(mod => mod.CopyWithEnabled(mod.Enabled)));
            foreach (var (original, staged) in replacements) {
                token.ThrowIfCancellationRequested();
                var stagedReport = ReadSingleArchive(staged, context, token);
                originalByStagedPath.Add(FilePathKey(staged), FilePathKey(original));
                after.Mods.AddRange(stagedReport.Mods);
                after.MetadataIncomplete |= stagedReport.MetadataIncomplete;
            }
            BuildReport(after, token);

            static bool IsUpdateProblem(InspectionIssue issue) =>
                issue.KindValue is ModDependencyIssueKind.DependencySelection or ModDependencyIssueKind.LoadOrderCycle ||
                issue.IsError && issue.KindValue is ModDependencyIssueKind.LoaderMismatch or ModDependencyIssueKind.DuplicateId ||
                issue.Requirement?.KindValue == ModDependencyKind.Incompatible && issue.KindValue == ModDependencyIssueKind.Incompatible ||
                issue.Requirement?.KindValue is ModDependencyKind.Required or ModDependencyKind.Optional &&
                issue.KindValue is ModDependencyIssueKind.MissingRequired or ModDependencyIssueKind.VersionMismatch;
            var previous = before.Issues.Where(IsUpdateProblem).ToLookup(issue => Key(issue, false));
            return after.Issues.Where(issue => IsUpdateProblem(issue) &&
                    !previous[Key(issue, true)].Any(old => old.IsError || !issue.IsError))
                // With incomplete metadata, only surface a new requirement on
                // an updated top-level mod. A partially read peer may provide it.
                .Where(issue => issue.IsError || !issue.Owner.IsNested && originalByStagedPath.ContainsKey(FilePathKey(issue.Owner.RootPath)))
                .Select(issue => new ModUpdateDependencyFinding(issue.Message, issue.IsError)).Distinct().ToList();

            (string Path, string ModId, ModDependencyIssueKind Kind, string Requirement) Key(InspectionIssue issue, bool staged)
            {
                string path = FilePathKey(issue.Owner.RootPath);
                if (staged && originalByStagedPath.TryGetValue(path, out string original)) path = original;
                return (path.ToUpperInvariant(), issue.Owner.Id, issue.KindValue, issue.Requirement?.Display ?? "");
            }
        }

        internal static void WithUpdateLock(ModMinecraft.McInstance instance, Action update)
        {
            string versionFolder = instance.PathVersion;
            // The LoaderTask owns cancellation. This worker identifies the synchronous instance lease.
            var leaseOwner = new RedoableWorker(() => { });
            if (!ModMinecraft.McInstanceLock.TryAcquire(leaseOwner, versionFolder))
                throw new IOException("实例正在执行其他文件操作，已保留原有 Mod。");
            try
            {
                MmcInstanceCapabilities.RequireLegacy(versionFolder, "更新 Mod");
                update();
            }
            finally { ModMinecraft.McInstanceLock.Release(leaseOwner, versionFolder); }
        }

        internal static InspectionReport ProjectLaunchReport(InspectionReport report, CancellationToken token)
        {
            if (report.PackOrigin is not { IsPack: true } origin) return report;
            var projected = InspectionCore.ProjectPackLaunch(report, token,
                file => EnvironmentHistory.Service.FindArchiveObject(origin.VersionFolder, file.ExpectedHash));
            projected.PackLaunchProjected = true;
            projected.LaunchPlatformFilter = (file, dependency) =>
            {
                if (origin.FindLocal(file.FullPath) is { } source && origin.ChangedForLaunch(source)) return true;
                if (dependency.Kind == "incompatible")
                    return dependency.EnabledPaths.Any(path => origin.FindLocal(path) is { } match && origin.ChangedForLaunch(match));
                // A declaration on an unchanged mod matters when a known author provider was changed.
                return dependency.Kind == "required" && origin.Files.Any(provider =>
                    (provider.Role is PackDependencyFileRole.AuthorDisabled or PackDependencyFileRole.AuthorModified) &&
                    provider.ExpectedHash is not null && origin.ChangedForLaunch(provider) &&
                    MatchesPlatformIdentity(provider.Identity, dependency.Platform, dependency.ProjectId) &&
                    (string.IsNullOrEmpty(dependency.VersionId) || MatchesPlatformIdentity(provider.FileIdentity, dependency.Platform, dependency.VersionId)));
            };
            return projected;

            static bool MatchesPlatformIdentity(string identity, string platform, string id)
            {
                string prefix = platform + ":";
                return !string.IsNullOrEmpty(identity) && identity.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    identity.AsSpan(prefix.Length).SequenceEqual(id.AsSpan());
            }
        }

        internal static bool CanOfferLaunchRepair(InspectionReport report, InspectionReport shown, ModDependencyAutoFill.Plan plan)
        {
            if (!shown.PackLaunchProjected || !plan.Items.Any(item => item.Replacement is not null)) return true;
            // Author replacement requires full validation. Keep the normal launch choice when
            // pre-existing findings would prevent the repair from being committed.
            return !report.MetadataIncomplete &&
                !report.Issues.Except(shown.Issues).Any(issue => issue.IsError) &&
                !report.Edges.Any(edge => edge.Evaluated && edge.Requirement.KindValue == ModDependencyKind.Required &&
                    edge.StateValue == ModDependencyMatchState.Unknown);
        }

        internal static IReadOnlyList<ModUpdateDependencyFinding> CheckPackUpdate(string modsFolder, InspectionContext context,
            IReadOnlyDictionary<string, string> replacements, CancellationToken token)
        {
            var before = ScanRaw(modsFolder, context, token, true);
            var after = InspectionCore.InspectReplacementSet(modsFolder, context, replacements, token, out var unverified);
            var originalPath = replacements.ToDictionary(pair => FilePathKey(pair.Value), pair => FilePathKey(pair.Key),
                StringComparer.OrdinalIgnoreCase);
            var replacedPaths = originalPath.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var allowedIssues = before.Issues.ToLookup(issue => IssueKey(issue, false));
            var originalEdges = before.Edges.Where(edge => edge.Evaluated).ToLookup(edge => EdgeKey(edge, false));
            var allowedDuplicates = before.Issues.Where(issue => issue.KindValue == ModDependencyIssueKind.DuplicateId)
                .ToLookup(issue => issue.Owner.Id, StringComparer.Ordinal);
            return after.Issues.Where(issue => issue.KindValue != ModDependencyIssueKind.Recommendation && IsNewIssue(issue))
                .Select(issue => new ModUpdateDependencyFinding(issue.Message, issue.IsError) {
                    Advisory = !issue.IsError && (issue.Requirement?.KindValue == ModDependencyKind.Conflict ||
                        issue.KindValue == ModDependencyIssueKind.DuplicateId)
                })
                .Concat(after.Edges.Where(IsUnverified).SelectMany(UnverifiedFinding))
                .Concat(unverified.Select(message => new ModUpdateDependencyFinding(message, false)))
                .Distinct().ToArray();

            string PathKey(ModInfo mod, bool staged)
            {
                string path = FilePathKey(mod.RootPath);
                if (staged && originalPath.TryGetValue(path, out string original)) path = original;
                return path.ToUpperInvariant();
            }

            bool IsNewIssue(InspectionIssue issue)
            {
                // Duplicate IDs have no stable first owner. Compare the full set of participating files.
                if (issue.KindValue == ModDependencyIssueKind.DuplicateId) {
                    var files = issue.RelatedMods.Select(mod => PathKey(mod, true)).ToHashSet(StringComparer.Ordinal);
                    return !allowedDuplicates[issue.Owner.Id].Any(old => (old.IsError || !issue.IsError) &&
                        files.IsSubsetOf(old.RelatedMods.Select(mod => PathKey(mod, false))));
                }
                return !allowedIssues[IssueKey(issue, true)].Any(old => old.IsError || !issue.IsError);
            }

            IEnumerable<ModUpdateDependencyFinding> UnverifiedFinding(DependencyEdge edge) {
                var previous = originalEdges[EdgeKey(edge, true)];
                bool updated = edge.Providers.Any(IsStaged) || previous.Any(old =>
                    old.Providers.Any(provider => !provider.IsBuiltin && replacedPaths.Contains(FilePathKey(provider.RootPath))));
                if (previous.Any(IsUnverified) && !updated) yield break;
                string original = Providers(previous.SelectMany(old => old.Providers));
                string proposed = Providers(edge.Providers);
                string versions = original.Length == 0 && proposed.Length == 0 ? "" :
                    $"\r\n当前提供者：{(original.Length == 0 ? "未识别" : original)}。更新后：{(proposed.Length == 0 ? "未识别" : proposed)}。";
                yield return new($"无法核对 {edge.Owner.Display} 的依赖或兼容性声明：{edge.Requirement.Display}{versions}", false) {
                    Advisory = edge.Requirement.KindValue == ModDependencyKind.Conflict
                };

                bool IsStaged(ModInfo mod) => !mod.IsBuiltin && originalPath.ContainsKey(FilePathKey(mod.RootPath));
                static string Providers(IEnumerable<ModInfo> mods) => string.Join("、", mods
                    .Select(mod => $"{mod.Id} {mod.Version ?? "未知版本"}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            }

            (string Path, string Id, ModDependencyIssueKind Kind, ModDependencyKind? Relation, string Requirement, string Participants)
                IssueKey(InspectionIssue issue, bool staged) {
                bool graphIssue = issue.KindValue is ModDependencyIssueKind.DependencySelection or ModDependencyIssueKind.LoadOrderCycle;
                return (graphIssue ? "" : PathKey(issue.Owner, staged), graphIssue ? "" : issue.Owner.Id,
                    issue.KindValue, issue.Requirement?.KindValue, issue.Requirement?.Display ?? "",
                    graphIssue ? string.Join("|", issue.RelatedMods.Select(mod => PathKey(mod, staged) + ":" + mod.Id)
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) : "");
            }

            (string Path, string Id, ModDependencyKind Kind, string Requirement) EdgeKey(DependencyEdge edge, bool staged) =>
                (PathKey(edge.Owner, staged), edge.Owner.Id, edge.Requirement.KindValue, edge.Requirement.Display);

            static bool IsUnverified(DependencyEdge edge) => edge.Evaluated && !edge.ConditionBypassed &&
                edge.StateValue == ModDependencyMatchState.Unknown &&
                (edge.Requirement.KindValue is ModDependencyKind.Required or ModDependencyKind.Incompatible or ModDependencyKind.Conflict ||
                    edge.Requirement.KindValue == ModDependencyKind.Optional && edge.Requirement.EnforceWhenPresent);
        }
        internal static Dictionary<string, string> Identities(ModInfo Item)
        {
            return InspectionCore.Identities(Item);
        }
        internal static bool FileSatisfiesDependency(InspectionReport Report, string FullPath, Dependency Requirement)
        {
            return InspectionCore.FileSatisfiesDependency(Report, FullPath, Requirement);
        }
        internal static InspectionReport WithEnabledFiles(InspectionReport Report, IEnumerable<string> Paths, CancellationToken Token)
        {
            return InspectionCore.WithEnabledFiles(Report, Paths, Token);
        }
        internal static bool IsRequiredFileProvider(InspectionReport Report, DependencyEdge Edge, string FullPath)
        {
            return InspectionCore.IsRequiredFileProvider(Report, Edge, FullPath);
        }
        internal static FileProviderKind FileProviderRelation(InspectionReport Report, DependencyEdge Edge, string FullPath)
        {
            return (FileProviderKind)(int)InspectionCore.FileProviderRelation(Report, Edge, FullPath);
        }
        internal static void BuildReport(InspectionReport Report, CancellationToken Token)
        {
            InspectionCore.BuildReport(Report, Token);
        }
        internal static List<RemovalImpact> GetImpacts(InspectionReport Report, IEnumerable<string> RemovedPaths)
        {
            return InspectionCore.GetImpacts(Report, RemovedPaths);
        }
        internal static string DescribeImpacts(InspectionReport Report, IEnumerable<string> RemovedPaths)
        {
            return InspectionCore.DescribeImpacts(Report, RemovedPaths);
        }
        internal static bool DependencyMentions(Dependency Requirement, IEnumerable<string> Ids)
        {
            return InspectionCore.DependencyMentions(Requirement, Ids);
        }
        internal static MatchState MatchVersion(string Actual, string Requirement, string Syntax = "fabric")
        {
            return (MatchState)(int)InspectionCore.MatchVersion(Actual, Requirement, Syntax);
        }
        internal static InspectionReport RebuildIndex(string ModsFolder, InspectionContext Context = null, CancellationToken Token = default)
        {
            return InspectionCore.RebuildIndex(ModsFolder, Context, Token);
        }
        internal static InspectionReport InspectForImpact(string ModsFolder, InspectionContext Context, CancellationToken Token = default)
        {
            return InspectionCore.InspectForImpact(ModsFolder, Context, Token);
        }
        internal static InspectionReport ReadSingleArchive(string FileName, InspectionContext Context, CancellationToken Token = default)
        {
            return InspectionCore.ReadSingleArchive(FileName, Context, Token);
        }

        internal static InspectionReport ReadArchiveDeclarations(Stream stream, string target, InspectionContext context, CancellationToken token) =>
            InspectionCore.ReadArchiveDeclarations(stream, target, context, token);
        internal static InspectionReport ScanRaw(string ModsFolder, InspectionContext Context, CancellationToken Token, bool ForceFresh = false)
        {
            return InspectionCore.ScanRaw(ModsFolder, Context, Token, ForceFresh);
        }
        internal static void Reevaluate(InspectionReport Report, InspectionContext Context, CancellationToken Token)
        {
            InspectionCore.Reevaluate(Report, Context, Token);
        }
        internal static string LoaderWarningFor(string Folder, string FullPath, InspectionContext Context)
        {
            return InspectionCore.LoaderWarningFor(Folder, FullPath, Context);
        }
        internal static bool IsModFile(string FullPath)
        {
            return InspectionCore.IsModFile(FullPath);
        }
        internal static List<ModInfo> EmbeddedModsForDisplay(InspectionReport Report, string FullPath)
        {
            return InspectionCore.EmbeddedModsForDisplay(Report, FullPath);
        }
        internal static bool IsLegacyForge(InspectionContext Context)
        {
            return InspectionCore.IsLegacyForge(Context);
        }
        internal static string RuntimeOwnerId(string Id, InspectionContext Context)
        {
            return InspectionCore.RuntimeOwnerId(Id, Context);
        }
        internal static bool IsInternalLoaderId(string Id)
        {
            return InspectionCore.IsInternalLoaderId(Id);
        }
        internal static string RuntimeDisplayName(string Id)
        {
            return InspectionCore.RuntimeDisplayName(Id);
        }
        internal static string RequirementDisplay(Dependency Requirement, InspectionContext Context)
        {
            return InspectionCore.RequirementDisplay(Requirement, Context);
        }
        internal static List<ModInfo> RuntimeProvidersForPlatformDependency(InspectionReport Report, string OwnerPath, OnlineDependency Requirement)
        {
            return InspectionCore.RuntimeProvidersForPlatformDependency(Report, OwnerPath, Requirement);
        }
    }
}
