// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using PCLCS;
using File = PCL.ModDownloadInstaller.PreparedFile;
using Report = PCL.ModDependencyInspector.InspectionReport;
using Mod = PCL.ModDependencyInspector.ModInfo;
using Issue = PCL.ModDependencyInspector.InspectionIssue;

namespace PCL;

/// <summary>Checks the change from the installed graph to the graph the installer would leave on disk.</summary>
internal sealed class ModDownloadCompatibility {
    internal const string SettingKey = "ToolDownloadModCompatibility";
    internal static bool Enabled => Settings.Get<bool>(SettingKey);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Report baseline;
    private readonly string folder;
    private readonly ILookup<string, Mod> byPath;
    private readonly HashSet<string> previousProblems;
    private readonly Dictionary<string, HashSet<string>?> installedIds = new(Paths);
    private readonly ILookup<string, string> indexedProjectPaths;

    internal sealed record Conflict(string Message, IReadOnlyList<File> Files);

    internal ModDownloadCompatibility(string folder, ModMinecraft.McInstance owner, CancellationToken token)
        : this(folder, ModDependencyInspector.InspectForImpact(folder, ModDependencyInspector.ContextForInstance(owner), token), token) { }

    internal ModDownloadCompatibility(string folder, Report baseline, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        this.folder = Canonical(folder);
        this.baseline = baseline;
        byPath = baseline.Mods.ToLookup(mod => Canonical(mod.RootPath), Paths);
        indexedProjectPaths = (LocalResourceLoaders.LocalResourceLoader.Output?.ToArray() ?? [])
            .Where(mod => mod?.Project?.Id is { Length: > 0 })
            .ToLookup(mod => ResourceProjectKey.Get(mod!.Project!.Platform, mod.Project.Id!), mod => Canonical(mod!.StorageKey));
        previousProblems = baseline.Issues.Where(IsConflict).Select(issue => ProblemKey(issue, Canonical)).ToHashSet(StringComparer.Ordinal);
    }

    internal bool InstalledMetadataIncomplete => baseline.MetadataIncomplete;

    internal IReadOnlyDictionary<string, Report?> ReadOnline(IReadOnlyList<File> files, CancellationToken token) {
        var results = new Report?[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = token }, i => {
            var file = files[i];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            foreach (string url in (file.Version.DownloadUrls ?? []).Where(ModDependencyTransport.IsAllowedArchive).Distinct()) {
                try {
                    using var source = new ModArchiveRangeStream(url, file.Version.Size, deadline.Token);
                    var report = ModDependencyInspector.ReadArchiveDeclarations(source, file.Target, baseline.Context, deadline.Token);
                    results[i] = report;
                    if (!report.MetadataIncomplete) break;
                } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                    break;
                } catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or JsonException
                    or FormatException or ArgumentException or InvalidOperationException or OverflowException) {
                    // An unavailable range is reported in the confirmation and rechecked from the downloaded file.
                }
            }
        });
        token.ThrowIfCancellationRequested();
        return Enumerable.Range(0, files.Count).ToDictionary(i => ProjectKey(files[i]), i => results[i], StringComparer.Ordinal);
    }

    internal IReadOnlyDictionary<string, Report?> ReadDownloaded(IReadOnlyList<ModDownloadInstaller.StagedFile> files,
        CancellationToken token) => files.ToDictionary(file => ProjectKey(file.Item),
        file => (Report?)ModDependencyInspector.ReadSingleArchive(file.Payload, baseline.Context, token), StringComparer.Ordinal);

    internal static bool IsUnverified(Report? report) => report is null || report.MetadataIncomplete || report.Mods.Count == 0;

    internal Conflict? FindConflict(IReadOnlyList<File> files, IReadOnlyDictionary<string, Report?> declarations,
        CancellationToken token, bool downloaded = false, bool allowMissingForNew = false) {
        var proposed = new Report { Context = baseline.Context, Builtins = baseline.Builtins, MetadataIncomplete = baseline.MetadataIncomplete };
        var added = new Dictionary<string, File>(Paths);
        var replaced = new Dictionary<string, File>(Paths);
        var originals = new Dictionary<string, string>(Paths);
        foreach (var file in files) {
            token.ThrowIfCancellationRequested();
            string destination = Canonical(file.Target);
            declarations.TryGetValue(ProjectKey(file), out var report);
            proposed.MetadataIncomplete |= IsUnverified(report);
            var replacements = FindReplacements(file, report, token);
            if (replacements.Length > 0 && !(file.Dependency || file.RequiredForBatch) &&
                replacements.All(path => !IsEnabled(path))) {
                destination += replacements.All(path => path.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) ? ".old" : ".disabled";
            }
            if (added.TryGetValue(destination, out var other))
                return new($"两个项目使用相同的文件名 {Path.GetFileName(destination)}。", [other, file]);
            added.Add(destination, file);
            if ((System.IO.File.Exists(destination) && !replacements.Contains(destination, Paths) &&
                    (downloaded || !IsUnverified(report))) || Directory.Exists(destination))
                return new($"mods 中已有同名文件 {Path.GetFileName(destination)}，无法作为同一 Mod 替换。", [file]);
            if (replacements.Length > 0) originals[destination] = replacements.FirstOrDefault(IsEnabled) ?? replacements[0];
            foreach (string path in replacements) {
                if (replaced.TryGetValue(path, out var replacedBy))
                    return new($"两个项目都会替换 {Path.GetFileName(path)}。", [replacedBy, file]);
                replaced[path] = file;
            }
            if (report is null) continue;
            foreach (var mod in report.Mods) {
                var copy = mod.CopyWithEnabled(IsEnabled(destination));
                if (copy.FabricParentKey is { } parent && parent.StartsWith(mod.RootPath + "!", StringComparison.Ordinal))
                    copy.FabricParentKey = destination + parent[mod.RootPath.Length..];
                copy.RootPath = destination;
                proposed.Mods.Add(copy);
            }
        }
        proposed.Mods.InsertRange(0, baseline.Mods.Where(mod => !replaced.ContainsKey(Canonical(mod.RootPath)))
            .Select(mod => mod.CopyWithEnabled(mod.Enabled)));
        ModDependencyInspector.BuildReport(proposed, token);
        foreach (var issue in proposed.Issues.Where(IsConflict)) {
            token.ThrowIfCancellationRequested();
            if (allowMissingForNew && issue.KindValue == ModDependencyIssueKind.MissingRequired &&
                added.ContainsKey(Canonical(issue.Owner.RootPath))) continue;
            string Origin(string path) => originals.GetValueOrDefault(Canonical(path)) ?? Canonical(path);
            if (previousProblems.Contains(ProblemKey(issue, Origin))) continue;
            var involved = new HashSet<File>();
            foreach (var mod in issue.RelatedMods.Prepend(issue.Owner)) {
                if (!mod.IsBuiltin && added.TryGetValue(Canonical(mod.RootPath), out var incoming)) involved.Add(incoming);
            }
            // A replacement may remove a provider or alias entirely, so the new issue has no provider to name.
            if (issue.Requirement is { } requirement &&
                issue.KindValue is ModDependencyIssueKind.MissingRequired or ModDependencyIssueKind.VersionMismatch) {
                foreach (var edge in baseline.Edges.Where(edge => edge.Owner.Id == issue.Owner.Id &&
                    Paths.Equals(Canonical(edge.Owner.RootPath), Origin(issue.Owner.RootPath)) &&
                    edge.Requirement.Display == requirement.Display && edge.Evaluated && !edge.ConditionBypassed)) {
                    foreach (var provider in edge.Providers.Where(mod => !mod.IsBuiltin))
                        if (replaced.TryGetValue(Canonical(provider.RootPath), out var replacement)) involved.Add(replacement);
                }
            }
            if (involved.Count > 0) return new(issue.Message.Replace("\r\n", " · "), involved.ToArray());
        }
        return null;
    }

    private string[] FindReplacements(File file, Report? report, CancellationToken token) {
        var ids = report is null ? null : RootIds(report);
        if (ids is null) return [];
        var indexed = indexedProjectPaths[ProjectKey(file)].ToHashSet(Paths);
        return byPath.Where(group => Paths.Equals(Path.GetDirectoryName(group.Key), folder) &&
            (RootIdsMatch(group) || indexed.Contains(group.Key) && ModDownloadInstaller.MatchesVerifiedProject(group.Key, file.Project, token)))
            .Select(group => group.Key).ToArray();

        bool RootIdsMatch(IGrouping<string, Mod> group) {
            if (!ids.SetEquals(DeclaredRootIds(group))) return false;
            // Match the installer's per-archive reliability rule, even if another local JAR was unreadable.
            if (!installedIds.TryGetValue(group.Key, out var existing)) {
                existing = RootIds(ModDependencyInspector.ReadSingleArchive(group.Key, baseline.Context, token));
                installedIds.Add(group.Key, existing);
            }
            return existing is not null && ids.SetEquals(existing);
        }
    }

    private static HashSet<string>? RootIds(Report report) {
        if (report.MetadataIncomplete || report.Mods.Any(mod => mod.IncompatibleLoader)) return null;
        var ids = DeclaredRootIds(report.Mods).ToHashSet(StringComparer.Ordinal);
        return ids.Count == 0 ? null : ids;
    }

    private static IEnumerable<string> DeclaredRootIds(IEnumerable<Mod> mods) =>
        mods.Where(mod => !mod.IsNested && !mod.IsBuiltin && !mod.IsMetadataOnly && !string.IsNullOrWhiteSpace(mod.Id)).Select(mod => mod.Id);

    private static bool IsEnabled(string path) => !path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
        !path.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

    private static bool IsConflict(Issue issue) => issue.IsError || issue.KindValue == ModDependencyIssueKind.DuplicateId ||
        issue.KindValue == ModDependencyIssueKind.Incompatible && issue.Requirement?.KindValue == ModDependencyKind.Conflict;

    private static string ProblemKey(Issue issue, Func<string, string> path) {
        var owner = issue.Owner;
        string key = $"{issue.KindValue}|{path(owner.RootPath).ToUpperInvariant()}|{owner.Id}|{issue.Requirement?.Display}";
        if (issue.KindValue is ModDependencyIssueKind.Incompatible or ModDependencyIssueKind.DuplicateId or ModDependencyIssueKind.LoadOrderCycle)
            key += "|" + string.Join("|", issue.RelatedMods.Where(mod => !mod.IsBuiltin)
                .Select(mod => path(mod.RootPath).ToUpperInvariant() + ":" + mod.Id).Order(StringComparer.Ordinal));
        return key;
    }

    internal static string Canonical(string path) => Path.TrimEndingDirectorySeparator(ModDependencyInspector.FilePathKey(path));
    internal static string ProjectKey(File file) => ResourceProjectKey.Get(file.Project.Platform, file.Project.Id!);
}
