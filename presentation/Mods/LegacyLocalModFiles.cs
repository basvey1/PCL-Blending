using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS;

namespace PCLLF.Presentation.Mods;

internal sealed class ModUpdateDependencyException(string message) : IOException(message);

// Real PageInstanceMod update stages, separated from WPF binding so the same
// production plan/replacement code can be exercised with owned files.
public sealed class LegacyLocalModFiles<TMod,TProject,TVersion,TDownload>
    where TMod : LocalResourceFileData<TProject,TVersion> where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData where TDownload : class {
    private readonly object fileGate = new();
    private readonly string stage;
    private readonly HashSet<string> originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> enabledReplacements = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<TDownload> Files=new();
    private readonly Dictionary<string,string> copies = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> FinishedFileNames=new();
    public IReadOnlyDictionary<string, string> EnabledReplacements => enabledReplacements;

    private sealed record Candidate(string Destination, string Temporary, string ExpectedHash);
    private sealed record Original(string Path, string Backup, string ExpectedHash);

    public LegacyLocalModFiles(IEnumerable<TMod> mods,Func<string> tempPath,Func<TVersion,string,TDownload> toNetFile){
        stage = Path.Combine(tempPath(), "mods", Guid.NewGuid().ToString("N"));
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(TMod entry in mods){
            TVersion version=entry.UpdateFile!;if(!version.DownloadAvailable)continue;
            string current=PathUtils.GetFileNameWithoutExtension(entry.ProjectVersion!.FileName!),newest=PathUtils.GetFileNameWithoutExtension(entry.UpdateFile!.FileName!);
            List<string> currentParts=current.Split('-').ToList(),newParts=newest.Split('-').ToList();bool shortened=false;
            while(true){if(!currentParts.Any()||!newParts.Any())break;if(currentParts.First()!=newParts.First())break;currentParts.RemoveAt(0);newParts.RemoveAt(0);shortened=true;}
            while(true){if(!currentParts.Any()||!newParts.Any())break;if(currentParts.Last()!=newParts.Last())break;currentParts.RemoveAt(currentParts.Count-1);newParts.RemoveAt(newParts.Count-1);shortened=true;}
            if(shortened&&currentParts.Any()&&newParts.Any()){current=string.Join("-",currentParts);newest=string.Join("-",newParts);}
            string disabledSuffix = entry.IsEnabled ? "" : entry.File.Extension;
            string name = entry.File.Name[..^disabledSuffix.Length].Replace(current, newest) + disabledSuffix;
            if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("新版 Mod 的目标文件名无效。");
            string original = entry.File.FullName;
            string destination = Path.Combine(PathUtils.RemoveLastPart(original), name);
            if (!originals.Add(original) || !destinations.Add(PathUtils.ForCompare(destination)))
                throw new IOException("本批更新包含重复目标文件：" + destination);
            // Different mod directories can legitimately receive the same filename.
            string staged = Path.Combine(stage, Files.Count.ToString(CultureInfo.InvariantCulture), name);
            copies.Add(staged, destination);
            if (entry.IsEnabled) enabledReplacements.Add(original, staged);
            Files.Add(toNetFile(version, staged));
        }
    }

    public void Replace(Action checkDependencies, Action captureHistory, CancellationToken token) {
        lock (fileGate) {
            token.ThrowIfCancellationRequested();
            var originalHashes = originals.ToDictionary(path => path, path => ReadHash(path, token), StringComparer.OrdinalIgnoreCase);
            var downloadHashes = copies.Keys.ToDictionary(path => path, path => ReadHash(path, token), StringComparer.OrdinalIgnoreCase);
            checkDependencies();
            token.ThrowIfCancellationRequested();
            captureHistory();
            token.ThrowIfCancellationRequested();
            string? occupied = copies.Values.FirstOrDefault(path => Directory.Exists(path) ||
                (!originals.Contains(path) && File.Exists(path)));
            if (occupied is not null)
                throw new IOException("已有同名文件，已保留原有 Mod：" + Path.GetFileName(occupied));
            var workDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string workingName = ".pcl-mod-update-" + Guid.NewGuid().ToString("N");
            string WorkDirectory(string path) {
                string directory = Path.Combine(Path.GetDirectoryName(path)!, workingName);
                if (workDirectories.Add(directory)) Directory.CreateDirectory(directory);
                return directory;
            }
            var candidates = new List<Candidate>(copies.Count);
            var backedUp = new List<Original>(originals.Count);
            var installed = new List<Candidate>(copies.Count);
            bool committed = false;
            try {
                // Copy all candidates beside their destinations before taking any Mod out of service.
                foreach (var (download, destination) in copies) {
                    string temporary = Path.Combine(WorkDirectory(destination), candidates.Count + ".new");
                    var candidate = new Candidate(destination, temporary, downloadHashes[download]);
                    candidates.Add(candidate);
                    FileTaskProgress.Copy(download, temporary, token, null);
                    if (ReadHash(temporary, token) != candidate.ExpectedHash)
                        throw new IOException("已检查的下载文件发生变化，请重新检查更新。");
                }
                foreach (var (path, expectedHash) in originalHashes.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)) {
                    token.ThrowIfCancellationRequested();
                    if (ReadHash(path, token) != expectedHash)
                        throw new IOException("原有 Mod 文件已变化，请重新检查更新：" + Path.GetFileName(path));
                    string backup = Path.Combine(WorkDirectory(path), Path.GetFileName(path));
                    File.Move(path, backup);
                    backedUp.Add(new Original(path, backup, expectedHash));
                }
                foreach (Candidate candidate in candidates) {
                    token.ThrowIfCancellationRequested();
                    // The no-overwrite move also rejects a target created during the transaction.
                    File.Move(candidate.Temporary, candidate.Destination);
                    installed.Add(candidate);
                }
                token.ThrowIfCancellationRequested();
                committed = true;
            } catch (Exception error) {
                var recovery = new List<string>();
                foreach (Candidate candidate in Enumerable.Reverse(installed)) {
                    TryRecover(candidate.Destination, () => {
                        if (!File.Exists(candidate.Destination) && !Directory.Exists(candidate.Destination)) return;
                        if (ReadHash(candidate.Destination, CancellationToken.None) != candidate.ExpectedHash)
                            throw new IOException("文件已被外部修改");
                        File.Delete(candidate.Destination);
                    });
                }
                foreach (Original original in Enumerable.Reverse(backedUp)) {
                    TryRecover(original.Backup, () => {
                        if (ReadHash(original.Backup, CancellationToken.None) != original.ExpectedHash)
                            throw new IOException("备份内容已变化");
                        File.Move(original.Backup, original.Path);
                    });
                }
                if (recovery.Count > 0)
                    throw new IOException("Mod 更新未完成，部分原有文件未能自动恢复。已保留原件和外部修改，请检查以下路径：\r\n" +
                        string.Join("\r\n", recovery), error);
                throw;

                void TryRecover(string path, Action restore) {
                    try { restore(); }
                    catch (Exception rollbackError) { recovery.Add(path + "（" + rollbackError.Message + "）"); }
                }
            } finally {
                if (committed) {
                    foreach (Original original in backedUp)
                        TryCleanup(() => FileUtils.Delete(original.Backup, true));
                }
                foreach (Candidate candidate in candidates)
                    TryCleanup(() => File.Delete(candidate.Temporary));
                foreach (string directory in workDirectories)
                    TryCleanup(() => RemoveEmptyDirectory(directory));
            }
            FinishedFileNames.AddRange(installed.Select(candidate => Path.GetFileName(candidate.Destination)));
        }
    }

    private static string ReadHash(string path, CancellationToken token) {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Mod 更新不会替换链接文件：" + path);
        return FileTaskProgress.Digest(path, token, null) ??
            throw new IOException("更新前的 Mod 或暂存文件已变化，请重新检查更新：" + path);
    }

    private static void RemoveEmptyDirectory(string path) {
        if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    private static void TryCleanup(Action cleanup) {
        try { cleanup(); }
        catch (Exception error) { Logger.Warn(error, "清理 Mod 更新暂存文件失败"); }
    }

    public void Clean() {
        lock (fileGate) {
            foreach (string file in copies.Keys) {
                TryCleanup(() => FileUtils.Delete(file));
                TryCleanup(() => RemoveEmptyDirectory(Path.GetDirectoryName(file)!));
            }
            TryCleanup(() => RemoveEmptyDirectory(stage));
        }
    }
}
public static class LegacyLocalModText {
    public static string Compare<TMod,TProject,TVersion>(TMod entry,Func<TimeSpan,bool,string> formatTime)
        where TMod : LocalResourceFileData<TProject,TVersion> where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
        string current=(entry.ProjectVersion!.Version??entry.ProjectVersion.Display)!.Replace(".jar","");string newest=(entry.UpdateFile!.Version??entry.UpdateFile.Display)!.Replace(".jar","");
        List<string> currentSegments=current.Split("-_+ ".ToCharArray()).ToList(),newSegments=newest.Split("-_+ ".ToCharArray()).ToList();bool shortened=false;
        foreach(string segment in currentSegments.ToList()){if(!newSegments.Contains(segment))continue;currentSegments.Remove(segment);newSegments.Remove(segment);shortened=true;}
        if(shortened&&currentSegments.Any()&&newSegments.Any()){current=string.Join("-",currentSegments);newest=string.Join("-",newSegments);entry._Version=current;}
        return $"当前版本：{current}（{formatTime(entry.ProjectVersion.ReleaseDate-DateTime.Now,false)}）\r\n最新版本：{newest}（{formatTime(entry.UpdateFile.ReleaseDate-DateTime.Now,false)}）";
    }
}
