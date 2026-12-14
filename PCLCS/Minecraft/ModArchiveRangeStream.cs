// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;

namespace PCLCS;

/// <summary>Seekable view of a platform JAR. ZipArchive can read the index and declarations without fetching the payload.</summary>
public sealed class ModArchiveRangeStream : Stream {
    private const int PageSize = 32 * 1024;
    private const int MaxPages = 128;
    private static readonly HttpClient PlatformClient = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly HttpClient client;
    private readonly string url;
    private readonly CancellationToken token;
    private readonly Dictionary<long, byte[]> pages = [];
    private EntityTagHeaderValue? tag;
    private long position;

    public ModArchiveRangeStream(string url, long size, CancellationToken token = default)
        : this(PlatformClient, url, size, token) { }

    internal ModArchiveRangeStream(HttpClient client, string url, long size, CancellationToken token) {
        if (!ModDependencyTransport.IsAllowedArchive(url)) throw new ArgumentException("不支持的 Mod 来源。", nameof(url));
        this.client = client;
        this.url = url;
        this.token = token;
        Length = size > 0 ? size : DiscoverLength();
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length { get; }
    public override long Position {
        get => position;
        set {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) {
        Position = checked(offset + (origin switch {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }));
        return position;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) {
        token.ThrowIfCancellationRequested();
        int read = 0;
        while (!buffer.IsEmpty && position < Length) {
            long start = position / PageSize * PageSize;
            if (!pages.TryGetValue(start, out var page)) {
                if (pages.Count >= MaxPages) throw new IOException("Mod 声明超过预检读取范围。");
                int size = (int)Math.Min(PageSize, Length - start);
                using var response = Request(start, start + size - 1, Length);
                using var input = response.Content.ReadAsStream(token);
                page = new byte[size];
                // ZipArchive reads synchronously. An incomplete, source-backed ValueTask
                // cannot be synchronously awaited with GetResult directly.
                input.ReadExactlyAsync(page.AsMemory(), token).AsTask().GetAwaiter().GetResult();
                pages.Add(start, page);
            }
            int offset = (int)(position - start);
            int count = Math.Min(buffer.Length, page.Length - offset);
            page.AsSpan(offset, count).CopyTo(buffer);
            buffer = buffer[count..];
            position += count;
            read += count;
        }
        return read;
    }

    private long DiscoverLength() {
        using var response = Request(0, 0);
        return response.Content.Headers.ContentRange!.Length!.Value;
    }

    private HttpResponseMessage Request(long start, long end, long? total = null) {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
        request.Headers.Range = new RangeHeaderValue(start, end);
        if (tag is not null) request.Headers.IfMatch.Add(tag);
        var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).GetAwaiter().GetResult();
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
            range.From != start || range.To != end || range.Length is not > 0 || end >= range.Length ||
            (total.HasValue && range.Length != total) || response.Content.Headers.ContentEncoding.Count > 0 ||
            (response.Content.Headers.ContentLength is long bytes && bytes != end - start + 1) ||
            (tag is not null && response.Headers.ETag is { } received && !tag.Equals(received))) {
            response.Dispose();
            throw new IOException("下载源未提供所需的 Mod 声明区段。");
        }
        if (tag is null && response.Headers.ETag is { IsWeak: false } receivedTag) tag = receivedTag;
        return response;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
