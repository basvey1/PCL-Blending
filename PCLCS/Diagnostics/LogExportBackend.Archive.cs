// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using MeloongCore;

namespace PCLCS;

public sealed partial class LogExportBackend
{
    private const int MaximumArchiveLogBytes = 8 * 1024 * 1024;
    private const string HiddenCredential = "***";
    private const string HiddenUserName = "%USERNAME%";
    private const string TruncatedLogNotice = "［日志已截断，仅保留文件末尾最多 8 MB 的完整行。］";

    /// <summary>A source file or inline text. Redact is retained for compatibility. All entries are redacted.</summary>
    internal sealed record ArchiveEntry(string EntryName, string? Source = null, string? Text = null, bool Redact = true)
    {
        internal LaunchStackRecording.Snapshot? Recording { get; init; }
        internal Guid? FullRun { get; init; }
    }

    /// <summary>Writes the entries into <paramref name="zipPath"/> (replacing it), redacting text entries and log files.</summary>
    internal static Task<LogExportResult> WriteArchiveAsync(string zipPath, IReadOnlyList<ArchiveEntry> entries,
        string successMessage, CancellationToken cancellation) =>
        Task.Run(async () =>
        {
            string? temporary = null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (entries.Count == 0) return new LogExportResult(false, "没有可导出的日志条目。", null);

                string destination = Path.GetFullPath(zipPath);
                string folder = Path.GetDirectoryName(destination) ?? throw new ArgumentException("The export path has no parent.");
                Directory.CreateDirectory(folder);
                string pending = Path.Combine(folder, $".pcllf-log-export-{Guid.NewGuid():N}.tmp");
                await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 65536, FileOptions.Asynchronous))
                {
                    temporary = pending;
                    using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        foreach (ArchiveEntry entry in entries)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            string name = RedactSecrets(entry.EntryName).Replace('\\', '/');
                            if (name.Contains(':') || name.Split('/').Any(part => part is "" or "." or ".."))
                                throw new InvalidDataException("The archive entry name must be a relative file path.");
                            if (entry.Source is not null &&
                                string.Equals(Path.GetFullPath(entry.Source), destination, StringComparison.OrdinalIgnoreCase))
                                return new LogExportResult(false, "请选择与原日志不同的保存位置。", null);

                            if (entry.Recording is { } snapshot)
                            {
                                await using var stream = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                                await snapshot.CopyToAsync(stream, cancellation).ConfigureAwait(false);
                                continue;
                            }
                            if (entry.FullRun is Guid run && entry.Source is { } source)
                            {
                                await using var stream = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                                await CopyRunFileAsync(source, stream, run, cancellation).ConfigureAwait(false);
                                continue;
                            }
                            string text;
                            if (entry.Text is not null)
                            {
                                text = entry.Text;
                            }
                            else
                            {
                                if (entry.Source is null) throw new InvalidDataException("The archive entry has no content.");
                                var (body, truncated) = await ReadLogExportTextAsync(entry.Source, MaximumArchiveLogBytes, cancellation)
                                    .ConfigureAwait(false);
                                text = truncated ? TruncatedLogNotice + Environment.NewLine + body : body;
                            }

                            cancellation.ThrowIfCancellationRequested();
                            string redacted = RedactSecrets(text);
                            cancellation.ThrowIfCancellationRequested();
                            await using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Fastest).Open());
                            await writer.WriteAsync(redacted.AsMemory(), cancellation).ConfigureAwait(false);
                        }
                    }
                    await output.FlushAsync(cancellation).ConfigureAwait(false);
                }

                cancellation.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporary, destination, overwrite: true);
                }
                catch (UnauthorizedAccessException error)
                {
                    // Windows can report access denied when an existing target denies delete sharing.
                    LogExportWarning("替换导出文件失败", error);
                    return new LogExportResult(false, "无法保存导出文件，请检查文件是否被占用或保存位置是否可写。", null);
                }
                temporary = null;
                return new LogExportResult(true, successMessage, destination);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return new LogExportResult(false, "已取消日志导出。", null);
            }
            catch (Exception error)
            {
                return ArchiveFailure(error);
            }
            finally
            {
                if (temporary is not null)
                {
                    try { File.Delete(temporary); }
                    catch (Exception error) { LogExportWarning("清理日志导出临时文件失败", error); }
                }
            }
        });

    private static LogExportResult ArchiveFailure(Exception error)
    {
        LogExportWarning("导出日志失败", error);
        string message = error switch
        {
            IOException io when (io.HResult & 0xffff) is 32 or 33 => "文件被占用，请关闭相关程序后重试。",
            IOException io when (io.HResult & 0xffff) is 39 or 112 => "磁盘空间不足，无法导出日志。",
            FileNotFoundException => "有日志文件已移动或删除，请刷新后重试。",
            UnauthorizedAccessException or SecurityException => "无法访问日志文件或保存位置，请检查权限。",
            ArgumentException or NotSupportedException => "保存路径无效，请重新选择导出位置。",
            _ => "日志导出失败，请检查日志文件和保存位置。"
        };
        return new(false, message, null);
    }

    private static void LogExportWarning(string message, Exception error)
    {
        try { Logger.Warn($"{message}（{error.GetType().Name}, 0x{error.HResult:X8}）", LogBehavior.None); }
        catch (Exception) { /* Logging can be unavailable during shutdown. */ }
    }

    private static async Task<(string Text, bool Truncated)> ReadLogExportTextAsync(string source, int maximumBytes,
        CancellationToken cancellation)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65536, FileOptions.Asynchronous);
        long length = input.Length;
        byte[] header = new byte[(int)Math.Min(length, 32)];
        int headerLength = await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellation)
            .ConfigureAwait(false);
        var (encoding, preamble, alignment) = LogTextEncoding(header.AsSpan(0, headerLength));
        bool truncated = length > maximumBytes;
        long start = truncated ? length - maximumBytes : preamble;
        if (truncated) start += (alignment - start % alignment) % alignment;
        input.Position = start;

        // Limit reads to the snapshot length while the logger continues appending.
        byte[] bytes = new byte[(int)(length - start)];
        int count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellation)
            .ConfigureAwait(false);
        string text = encoding.GetString(bytes, 0, count);
        if (!truncated) return (text, false);

        // Drop the clipped first line and any header continuation missing its credential name.
        ReadOnlySpan<char> tail = SkipFirstArchiveLine(text);
        while (!tail.IsEmpty && tail[0] is ' ' or '\t') tail = SkipFirstArchiveLine(tail);
        return (tail.ToString(), true);
    }

    private static ReadOnlySpan<char> SkipFirstArchiveLine(ReadOnlySpan<char> text)
    {
        int lineEnd = text.IndexOfAny('\r', '\n');
        return lineEnd < 0 ? [] : text[(lineEnd + 1)..].TrimStart("\r\n");
    }

    private static (Encoding Encoding, int Preamble, int Alignment) LogTextEncoding(ReadOnlySpan<byte> header)
    {
        if (header is [0xff, 0xfe, 0, 0, ..]) return (Encoding.UTF32, 4, 4);
        if (header is [0, 0, 0xfe, 0xff, ..]) return (new UTF32Encoding(bigEndian: true, byteOrderMark: true), 4, 4);
        if (header is [0xff, 0xfe, ..]) return (Encoding.Unicode, 2, 2);
        if (header is [0xfe, 0xff, ..]) return (Encoding.BigEndianUnicode, 2, 2);
        if (header is [0xef, 0xbb, 0xbf, ..]) return (Encoding.UTF8, 3, 1);

        // The legacy launch engine writes the script's Windows code page at the start.
        Match chcp = LogScriptCodePage().Match(Encoding.ASCII.GetString(header));
        if (chcp.Success && int.TryParse(chcp.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int codePage)
            && CodePagesEncodingProvider.Instance.GetEncoding(codePage) is { } scriptEncoding)
            return (scriptEncoding, 0, 1);
        return (Encoding.UTF8, 0, 1);
    }

    /// <summary>Removes known credential formats and Windows user path segments from export text.</summary>
    internal static string RedactSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        try
        {
            text = LogCredentialHeader().Replace(text, MaskLogCredential);
            text = LogCredentialArgument().Replace(text, MaskLogCredential);
            text = LogPasswordLine().Replace(text, MaskLogCredential);
            text = LogCredentialField().Replace(text, MaskLogCredential);
            text = LogJsonWebToken().Replace(text, HiddenCredential);
            text = LogUserProfilePath().Replace(text, match => match.Groups["prefix"].Value + HiddenUserName);
            return LogLocalUserPath.Value?.Replace(text, HiddenUserName) ?? text;
        }
        catch (Exception error)
        {
            LogExportWarning("日志内容脱敏失败", error);
            return "［无法安全脱敏，已省略此条目内容。］";
        }
    }

    private static string MaskLogCredential(Match match)
    {
        string prefix = match.Groups["prefix"].Value;
        ReadOnlySpan<char> value = match.Groups["value"].ValueSpan;
        return !value.IsEmpty && value[0] is '"' or '\''
            ? $"{prefix}{value[0]}{HiddenCredential}{value[0]}"
            : prefix + HiddenCredential;
    }

    private const RegexOptions LogRedactionOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const int LogRedactionTimeoutMs = 2000;
    private const string LogCredentialName =
        """(?:(?:auth[-_.]?)?(?:access|client|refresh|oauth|id)[-_. ]?token|session(?:[-_.]?(?:id|token))?|uuid|(?:proxy[-_. ]?)?pass(?:word|wd|phrase)|pwd|(?:x[-_.])?api[-_. ]?key|client[-_. ]?secret|token|密码)""";
    private const string LogQuotedCredential =
        """(?:"(?:[^"\\\r\n]|\\[^\r\n])*(?:"|\\)?|'(?:[^'\\\r\n]|\\[^\r\n])*(?:'|\\)?|\\["'][^\r\n]*)""";

    [GeneratedRegex("""^chcp[ \t]+([0-9]{1,6})[ \t]*>""", LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex LogScriptCodePage();

    [GeneratedRegex(
        """(?<prefix>(?<![\w-])(?:proxy-)?authorization(?:\\?["'])?[ \t]*[:=：][ \t]*)(?<value>"""
        + LogQuotedCredential + """|[^\r\n]*(?:\r?\n[ \t]+[^\r\n]*)*)""",
        LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex LogCredentialHeader();

    [GeneratedRegex(
        """(?<prefix>(?<![\w-])(?:--|-D)""" + LogCredentialName + """["']?(?:[ \t]*[:=：][ \t]*|[ \t]+))(?<value>"""
        + LogQuotedCredential + """|(?!--[a-z])[^\s"']+)""",
        LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex LogCredentialArgument();

    [GeneratedRegex(
        """(?<prefix>(?:^|\][ \t]+)[ \t]*(?:password|passwd|pwd|密码)[ \t]*[:=：][ \t]*)(?<value>"""
        + LogQuotedCredential + """|[^\r\n]+)""",
        LogRedactionOptions | RegexOptions.Multiline, LogRedactionTimeoutMs)]
    private static partial Regex LogPasswordLine();

    [GeneratedRegex(
        """(?<prefix>(?<![\w-])""" + LogCredentialName
        + """(?:\\?["'][ \t]*[:=：]\s*|[ \t]*(?:[:=：][ \t]*|%3D)))(?<value>"""
        + LogQuotedCredential + """|[^\s"',;&<>{}\[\]]+)""",
        LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex LogCredentialField();

    [GeneratedRegex("""(?<![\w-])eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+(?![\w-])""",
        RegexOptions.CultureInvariant, LogRedactionTimeoutMs)]
    private static partial Regex LogJsonWebToken();

    [GeneratedRegex("""(?<prefix>[A-Z]:[\\/]+(?:Users|Documents and Settings)[\\/]+)[^\\/"'<>\r\n:|?]+""",
        LogRedactionOptions, LogRedactionTimeoutMs)]
    private static partial Regex LogUserProfilePath();

    private static readonly Lazy<Regex?> LogLocalUserPath = new(() =>
    {
        string user = Environment.UserName;
        return string.IsNullOrWhiteSpace(user) ? null : new Regex(
            """(?<=[\\/])""" + Regex.Escape(user) + """(?=[\\/]|[\s"'<>),;]|$)""",
            LogRedactionOptions, TimeSpan.FromMilliseconds(LogRedactionTimeoutMs));
    });
}
