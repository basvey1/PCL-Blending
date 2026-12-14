// Source: PCL-CEX v2.16.4, Modules/Minecraft/ModModPatch.cs. See CEX-LICENCE.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PCL.Core.Minecraft;

/// <summary>
/// 已安装 Mod 的基础信息。
/// </summary>
public class ModFileEntry
{
    /// <summary>Mod 文件名。</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Mod ID。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Mod 版本。</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Mod 显示名称。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>元数据来源加载器类型：fabric / quilt / forge / neoforge / legacyforge。</summary>
    public string Loader { get; set; } = "fabric";

    /// <summary>该 Mod 声明的其他等价 ID（Fabric 的 provides）。</summary>
    public List<string> Provides { get; set; } = [];

    /// <summary>依赖声明：依赖 ID -> 版本范围。</summary>
    public Dictionary<string, string> Depends { get; set; } = [];

    /// <summary>是否通过 Jar-in-Jar 内嵌了其他 Mod。</summary>
    public bool HasJarInJar { get; set; }
}

/// <summary>
/// 缺失的前置依赖。
/// </summary>
public class ModMissingDependency
{
    /// <summary>依赖 ID（通常与 Modrinth 项目 ID 一致）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Mod 声明的版本范围。</summary>
    public string VersionRange { get; set; } = string.Empty;

    /// <summary>需要该依赖的 Mod ID。</summary>
    public string RequiredBy { get; set; } = string.Empty;

    /// <summary>目标加载器。</summary>
    public string Loader { get; set; } = "fabric";

    /// <summary>目标游戏版本。</summary>
    public string GameVersion { get; set; } = string.Empty;

    /// <summary>匹配到的文件名称。</summary>
    public string? FileName { get; set; }

    /// <summary>匹配到的下载地址。</summary>
    public string? DownloadUrl { get; set; }

    /// <summary>匹配到的版本号。</summary>
    public string? VersionNumber { get; set; }

    /// <summary>匹配到的项目标题。</summary>
    public string? ProjectTitle { get; set; }

    /// <summary>匹配到的 Modrinth 项目 ID。</summary>
    public string? ProjectId { get; set; }

    /// <summary>解析来源：modrinth 或 curseforge。</summary>
    public string Source { get; set; } = "modrinth";
}

/// <summary>
/// 一次扫描的汇总结果。
/// </summary>
public class ModScanResult
{
    /// <summary>识别出的全部 Mod。</summary>
    public List<ModFileEntry> Mods { get; } = [];

    /// <summary>缺失的硬性前置依赖。</summary>
    public List<ModMissingDependency> Missing { get; } = [];

    /// <summary>重复安装的 Mod（同一 Mod ID 存在多个文件）。</summary>
    public List<string> Duplicates { get; } = [];

    /// <summary>无法识别元数据的 jar 文件。</summary>
    public List<string> Unrecognized { get; } = [];

    /// <summary>内嵌（Jar-in-Jar）子 jar 的总数。</summary>
    public int JarInJarCount { get; set; }

    /// <summary>实例使用的加载器。</summary>
    public string Loader { get; set; } = "fabric";

    /// <summary>实例的游戏版本。</summary>
    public string GameVersion { get; set; } = string.Empty;

    /// <summary>被扫描的 mods 目录。</summary>
    public string ModsPath { get; set; } = string.Empty;

    /// <summary>扫描完成时间。</summary>
    public DateTime ScannedAt { get; set; } = DateTime.Now;
}

public static class ModModPatch
{
    private static readonly HashSet<string> IgnoredDependencies =
    [
        "minecraft", "java", "jvm", "fabricloader", "fabric", "quilt_loader", "quilt-loader", "quilt-base",
        "quilted_fabric_api_hidden", "forge", "neoforge", "fml", "modloader", "liteloader", "bootstrap"
    ];

    /// <summary>
    /// 扫描 mods 目录，读取每个 Mod 的元数据。
    /// </summary>
    public static ModScanResult Scan(string modsPath, string loader = "fabric", string gameVersion = "")
    {
        var result = new ModScanResult
        {
            ModsPath = modsPath,
            Loader = loader,
            GameVersion = gameVersion,
            ScannedAt = DateTime.Now
        };
        if (!Directory.Exists(modsPath)) return result;

        foreach (var file in Directory.GetFiles(modsPath, "*.jar").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var entry = ReadModEntry(file);
                if (entry is null)
                {
                    result.Unrecognized.Add(Path.GetFileName(file));
                    continue;
                }
                result.Mods.Add(entry);
                if (entry.HasJarInJar) result.JarInJarCount += 1;
            }
            catch
            {
                // 跳过无法读取的 jar
                result.Unrecognized.Add(Path.GetFileName(file));
            }
        }

        // 重复 Mod 检测
        result.Duplicates.AddRange(
            from mod in result.Mods
            where !string.IsNullOrWhiteSpace(mod.Id)
            group mod by mod.Id.ToLowerInvariant() into g
            where g.Count() > 1
            select $"{g.Key} ← {string.Join(", ", g.Select(m => m.FileName))}");

        // 若调用方未提供加载器信息，则根据扫描结果推断
        if (string.IsNullOrEmpty(result.Loader) || result.Loader == "fabric")
        {
            var inferred = InferLoader(result.Mods);
            if (inferred is not null && inferred != "legacyforge" && inferred != "quilt") result.Loader = inferred;
        }

        // 计算缺失的前置依赖
        var provided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in result.Mods)
        {
            if (!string.IsNullOrWhiteSpace(mod.Id)) provided.Add(mod.Id);
            foreach (var p in mod.Provides) provided.Add(p);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in result.Mods)
        {
            foreach (var (depId, range) in mod.Depends)
            {
                if (IgnoredDependencies.Contains(depId)) continue;
                if (provided.Contains(depId)) continue;
                if (!seen.Add(depId)) continue;
                result.Missing.Add(new ModMissingDependency
                {
                    Id = depId,
                    VersionRange = range,
                    RequiredBy = mod.Id,
                    // 使用声明该依赖的 Mod 自身的加载器，旧版 Forge 统一归入 forge
                    Loader = mod.Loader == "legacyforge" ? "forge" : mod.Loader,
                    GameVersion = result.GameVersion
                });
            }
        }

        return result;
    }

    private static string? InferLoader(List<ModFileEntry> mods)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            if (string.IsNullOrWhiteSpace(mod.Loader)) continue;
            counts[mod.Loader] = counts.TryGetValue(mod.Loader, out var c) ? c + 1 : 1;
        }
        var best = counts.OrderByDescending(p => p.Value).FirstOrDefault();
        return best.Key;
    }

    /// <summary>
    /// 读取单个 jar 的 Mod 元数据，支持 Fabric / Quilt / Forge / NeoForge / 旧版 Forge。
    /// </summary>
    public static ModFileEntry? ReadModEntry(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        return ReadModEntry(zip, Path.GetFileName(file));
    }

    private static ModFileEntry? ReadModEntry(ZipArchive zip, string fileName, int depth = 0)
    {
        ModFileEntry? entry = null;

        // Fabric / Quilt
        var fabricEntry = zip.GetEntry("fabric.mod.json") ?? zip.GetEntry("quilt.mod.json");
        if (fabricEntry is not null)
        {
            using var stream = fabricEntry.Open();
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl))
            {
                var id = idEl.GetString() ?? string.Empty;
                var version = root.TryGetProperty("version", out var verEl) ? verEl.ToString() : string.Empty;
                var name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? string.Empty : string.Empty;

                var provides = new List<string>();
                if (root.TryGetProperty("provides", out var provEl) && provEl.ValueKind == JsonValueKind.Array)
                    provides.AddRange(provEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!));

                var depends = new Dictionary<string, string>();
                if (root.TryGetProperty("depends", out var depEl) && depEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in depEl.EnumerateObject())
                        depends[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString() ?? "*"
                            : "*";
                }

                entry = new ModFileEntry
                {
                    FileName = fileName,
                    Id = id,
                    Version = version,
                    DisplayName = name,
                    Loader = zip.GetEntry("quilt.mod.json") is not null ? "quilt" : "fabric",
                    Provides = provides,
                    Depends = depends
                };
            }
        }

        // Forge / NeoForge（1.13+），注意 NeoForge 的元数据文件名为 neoforge.mods.toml
        if (entry is null)
        {
            var tomlEntry = zip.GetEntry("META-INF/mods.toml") ?? zip.GetEntry("META-INF/neoforge.mods.toml");
            if (tomlEntry is not null)
            {
                var isNeoForge = zip.GetEntry("META-INF/mods.toml") is null;
                using var stream = tomlEntry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                entry = ParseModsToml(reader.ReadToEnd(), fileName, isNeoForge ? "neoforge" : "forge");
            }
        }

        // 旧版 Forge（mcmod.info）
        if (entry is null)
        {
            var infoEntry = zip.GetEntry("mcmod.info");
            if (infoEntry is not null)
            {
                using var stream = infoEntry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                entry = ParseMcModInfo(reader.ReadToEnd(), fileName);
            }
        }

        if (entry is null) return null;

        // Jar-in-Jar：读取内嵌子 jar 提供的 Mod ID 与其依赖声明
        // Fabric 使用 META-INF/jars/，NeoForge 的 JarJar 使用 META-INF/jarjar/
        foreach (var jij in zip.Entries.Where(e =>
                     (e.FullName.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase) ||
                      e.FullName.StartsWith("META-INF/jarjar/", StringComparison.OrdinalIgnoreCase)) &&
                     e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var jijStream = jij.Open();
                using var jijZip = new ZipArchive(jijStream, ZipArchiveMode.Read);
                // 内嵌 jar 自身也可能再次内嵌，限制递归深度避免异常结构导致死循环
                if (depth < 2)
                {
                    var nested = ReadModEntry(jijZip, Path.GetFileName(jij.FullName), depth + 1);
                    if (nested is not null)
                    {
                        if (!string.IsNullOrEmpty(nested.Id) &&
                            !entry.Provides.Contains(nested.Id, StringComparer.OrdinalIgnoreCase))
                            entry.Provides.Add(nested.Id);
                        // 合并内嵌 Mod 的依赖，使 bundled jar 的前置也能被检测
                        foreach (var (depId, range) in nested.Depends)
                            if (!entry.Depends.ContainsKey(depId))
                                entry.Depends[depId] = range;
                    }
                }
                entry.HasJarInJar = true;
            }
            catch
            {
                // 跳过无法读取的内嵌 jar
            }
        }

        return entry;
    }

    /// <summary>
    /// 解析 Forge / NeoForge 的 mods.toml（NeoForge 为 neoforge.mods.toml）。
    /// </summary>
    private static ModFileEntry? ParseModsToml(string toml, string fileName, string loader = "forge")
    {
        string modId = string.Empty, version = string.Empty, displayName = string.Empty;
        var depends = new Dictionary<string, string>();

        var section = 0; // 0 = 其他, 1 = [[mods]], 2 = [[dependencies.xxx]]
        var curDepId = string.Empty;
        var curDepRange = "*";
        var curDepMandatory = true;

        foreach (var rawLine in toml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            if (line.StartsWith("[[mods]]", StringComparison.OrdinalIgnoreCase))
            {
                section = 1;
                continue;
            }
            if (line.StartsWith("[[dependencies.", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("[dependencies.", StringComparison.OrdinalIgnoreCase))
            {
                // 保存上一个依赖
                CommitTomlDependency(depends, ref curDepId, curDepRange, curDepMandatory);
                section = 2;
                continue;
            }
            if (line.StartsWith('['))
            {
                CommitTomlDependency(depends, ref curDepId, curDepRange, curDepMandatory);
                section = 0;
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var key = line[..eq].Trim().ToLowerInvariant();
            var value = ParseTomlValue(line[(eq + 1)..]);

            switch (section)
            {
                case 1:
                    switch (key)
                    {
                        case "modid": modId = value; break;
                        case "version": version = value; break;
                        case "displayname": displayName = value; break;
                    }
                    break;
                case 2:
                    switch (key)
                    {
                        case "modid": curDepId = value; break;
                        case "versionrange": curDepRange = value; break;
                        case "mandatory": curDepMandatory = !value.Equals("false", StringComparison.OrdinalIgnoreCase); break;
                        // type 为 required 才是硬性前置；optional / recommended / discouraged / incompatible 均不算缺失
                        case "type":
                            curDepMandatory = value.Equals("required", StringComparison.OrdinalIgnoreCase);
                            break;
                    }
                    break;
            }
        }
        CommitTomlDependency(depends, ref curDepId, curDepRange, curDepMandatory);

        if (string.IsNullOrEmpty(modId)) return null;
        return new ModFileEntry
        {
            FileName = fileName,
            Id = modId,
            Version = version,
            DisplayName = displayName,
            Loader = loader,
            Depends = depends
        };
    }

    /// <summary>
    /// 解析 TOML 行右侧的值，去除行内注释（如 <c>"id" #mandatory</c>）。
    /// </summary>
    private static string ParseTomlValue(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith('"'))
        {
            // 带引号的字符串：取第一对引号之间的内容
            var end = text.IndexOf('"', 1);
            return end > 0 ? text[1..end] : text.Trim('"');
        }
        // 无引号的值（如 true / false / [1.21.1]）：去掉 # 之后的注释
        var comment = text.IndexOf('#');
        return (comment >= 0 ? text[..comment] : text).Trim();
    }

    private static void CommitTomlDependency(Dictionary<string, string> depends, ref string curDepId,
        string range, bool mandatory)
    {
        if (string.IsNullOrEmpty(curDepId)) return;
        if (mandatory && !depends.ContainsKey(curDepId)) depends[curDepId] = range;
        curDepId = string.Empty;
    }

    /// <summary>
    /// 解析旧版 Forge 的 mcmod.info（JSON）。
    /// </summary>
    private static ModFileEntry? ParseMcModInfo(string json, string fileName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement modElement;
            if (root.ValueKind == JsonValueKind.Array)
                modElement = root.EnumerateArray().FirstOrDefault();
            else if (root.TryGetProperty("modList", out var list) && list.ValueKind == JsonValueKind.Array)
                modElement = list.EnumerateArray().FirstOrDefault();
            else
                return null;

            if (modElement.ValueKind != JsonValueKind.Object) return null;
            var id = modElement.TryGetProperty("modid", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrEmpty(id)) return null;
            var version = modElement.TryGetProperty("version", out var verEl) ? verEl.ToString() : string.Empty;
            var name = modElement.TryGetProperty("displayName", out var nameEl) ? nameEl.GetString() ?? string.Empty : string.Empty;

            var depends = new Dictionary<string, string>();
            foreach (var key in new[] { "requiredMods", "dependencies" })
            {
                if (!modElement.TryGetProperty(key, out var depEl)) continue;
                if (depEl.ValueKind == JsonValueKind.String)
                {
                    var depId = depEl.GetString();
                    if (!string.IsNullOrEmpty(depId)) depends[depId] = "*";
                }
                else if (depEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in depEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String) continue;
                        var depId = item.GetString();
                        if (!string.IsNullOrEmpty(depId)) depends[depId] = "*";
                    }
                }
            }

            return new ModFileEntry
            {
                FileName = fileName,
                Id = id,
                Version = version,
                DisplayName = name,
                Loader = "legacyforge",
                Depends = depends
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 生成纯文本检测报告，用于复制到剪贴板。
    /// </summary>
    public static string FormatReport(ModScanResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mods 目录: {result.ModsPath}");
        sb.AppendLine($"游戏版本: {result.GameVersion}    加载器: {result.Loader}");
        sb.AppendLine($"Mod 总数: {result.Mods.Count}    缺失前置: {result.Missing.Count}");
        if (result.Duplicates.Count > 0)
            sb.AppendLine($"重复 Mod: {string.Join("; ", result.Duplicates)}");
        sb.AppendLine();

        if (result.Missing.Count == 0)
        {
            sb.AppendLine("未检测到缺失的前置依赖。");
        }
        else
        {
            sb.AppendLine("缺失的前置依赖:");
            foreach (var dep in result.Missing)
                sb.AppendLine($"- {dep.Id} (需要者: {dep.RequiredBy}, 版本范围: {dep.VersionRange})" +
                              (string.IsNullOrEmpty(dep.DownloadUrl)
                                  ? ""
                                  : $" [来源: {dep.Source}, 版本: {dep.VersionNumber ?? "?"}]"));
        }

        if (result.Unrecognized.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"无法识别元数据的文件: {string.Join(", ", result.Unrecognized)}");
        }

        sb.AppendLine();
        sb.AppendLine($"扫描时间: {result.ScannedAt:yyyy-MM-dd HH:mm:ss}");
        return sb.ToString();
    }
}
