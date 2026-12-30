using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Tabi.Core;

/// <summary>
/// Downloads one file over HTTP(S), using several range requests when the server allows it.
/// All connections write into one pre-sized part file, so there is no merge step.
/// </summary>
public sealed class DownloadEngine
{
    private const int BufferSize = 64 * 1024;
    private const long MinSplit = 1024 * 1024;
    private const int MaxRetries = 6;

    private readonly HttpClient _http;
    private readonly RateLimiter _global;

    public DownloadEngine(RateLimiter global, HttpMessageHandler? handler = null)
    {
        _global = global;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,   // followed by hand so cookies never leak to another host
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class Segment
    {
        public long Start { get; set; }
        public long End { get; set; }        // exclusive
        public long Position { get; set; }
    }

    private sealed class State
    {
        public long Total { get; set; }
        public string? ETag { get; set; }
        public DateTimeOffset? LastModified { get; set; }
        public List<Segment> Segments { get; set; } = [];
    }

    private sealed class PermanentException(string message) : Exception(message);

    public async Task RunAsync(DownloadItem item, CancellationToken ct)
    {
        Directory.CreateDirectory(item.Folder);
        var limiter = new RateLimiter(() => item.SpeedLimit);

        // Ask for the first byte only: a 206 answer proves range support and gives the size.
        using var probe = await RetryAsync(async () =>
        {
            var r = await SendAsync(item, 0, 0, null, ct);
            if (r.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable) Ensure(r);
            return r;
        }, ct);

        var total = probe.Content.Headers.ContentRange?.Length;
        if (probe.StatusCode == HttpStatusCode.PartialContent && total is > 0)
        {
            await RunSegmentedAsync(item, total.Value, probe, limiter, ct);
        }
        else
        {
            await RunSingleAsync(item, limiter, ct);
        }

        if (!string.IsNullOrWhiteSpace(item.Sha256))
        {
            await using var file = File.OpenRead(item.PartPath);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (!actual.Equals(item.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 checksum does not match. The file was kept as .tabipart.");
        }

        File.Move(item.PartPath, item.FullPath, overwrite: false);
        File.Delete(item.StatePath);
        MarkFromInternet(item.FullPath);
    }

    /// <summary>Tags the file as downloaded so Windows SmartScreen still checks it when opened.</summary>
    internal static void MarkFromInternet(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* non-NTFS drive */ }
    }

    private async Task RunSegmentedAsync(DownloadItem item, long total, HttpResponseMessage probe,
        RateLimiter limiter, CancellationToken ct)
    {
        var etag = probe.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : null;
        var modified = probe.Content.Headers.LastModified;
        var state = LoadState(item);

        // Resume only if the remote file is provably the same one.
        var same = state is not null && state.Total == total && File.Exists(item.PartPath)
                   && state.ETag == etag && state.LastModified == modified;
        var threads = Math.Clamp(item.Threads, 1, 32);
        if (!same)
        {
            state = new State { Total = total, ETag = etag, LastModified = modified };
            var count = (int)Math.Clamp(total / MinSplit, 1, threads);
            var size = total / count;
            for (var i = 0; i < count; i++)
            {
                var start = i * size;
                state.Segments.Add(new Segment { Start = start, Position = start, End = i == count - 1 ? total : start + size });
            }
        }

        item.TotalBytes = total;
        item.DownloadedBytes = state!.Segments.Sum(s => s.Position - s.Start);

        using var file = File.OpenHandle(item.PartPath, same ? FileMode.Open : FileMode.Create,
            FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
        if (RandomAccess.GetLength(file) != total) RandomAccess.SetLength(file, total);

        var gate = new Lock();
        var pending = new Queue<Segment>(state.Segments.Where(s => s.Position < s.End));
        var busy = new HashSet<Segment>();

        // Next unclaimed segment, or else half of the largest one still in progress.
        Segment? Claim()
        {
            lock (gate)
            {
                if (pending.TryDequeue(out var next)) { busy.Add(next); return next; }
                var largest = busy.MaxBy(s => s.End - s.Position);
                if (largest is null || largest.End - largest.Position < 2 * MinSplit) return null;
                var mid = largest.Position + (largest.End - largest.Position) / 2;
                var half = new Segment { Start = mid, Position = mid, End = largest.End };
                largest.End = mid;
                state.Segments.Add(half);
                busy.Add(half);
                return half;
            }
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async Task Worker()
        {
            while (Claim() is { } segment)
            {
                try
                {
                    await DownloadSegmentAsync(item, segment, file, etag, gate, limiter, linked.Token);
                }
                catch
                {
                    linked.Cancel();   // one permanent failure stops the siblings
                    throw;
                }
                lock (gate) busy.Remove(segment);
            }
        }

        void Save()
        {
            string json;
            lock (gate) json = JsonSerializer.Serialize(state);
            RandomAccess.FlushToDisk(file);   // data must be on disk before the state claims it
            File.WriteAllText(item.StatePath + ".tmp", json);
            File.Move(item.StatePath + ".tmp", item.StatePath, overwrite: true);
        }

        Save();
        var workers = Task.WhenAll(Enumerable.Range(0, threads).Select(_ => Task.Run(Worker)));
        try
        {
            await MonitorAsync(item, workers, Save);
            try { await workers; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Surface the real error rather than the cancellation it caused.
                throw workers.Exception?.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException)
                      ?? new IOException("Download interrupted.");
            }
        }
        finally
        {
            linked.Cancel();
            try { await workers; } catch { /* reported above */ }
            Save();
        }

        if (state.Segments.Any(s => s.Position < s.End)) throw new IOException("Download ended incomplete.");
    }

    private async Task DownloadSegmentAsync(DownloadItem item, Segment segment, SafeFileHandle file,
        string? etag, Lock gate, RateLimiter limiter, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        var failures = 0;
        while (true)
        {
            long from, to;
            lock (gate) { from = segment.Position; to = segment.End; }
            if (from >= to) return;

            var before = from;
            try
            {
                using var response = await SendAsync(item, from, to - 1, etag, ct);
                Ensure(response);
                if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != from)
                    throw new PermanentException("The file changed on the server or ranges stopped working. Use Restart.");

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                lock (gate) item.ActiveConnections++;
                try
                {
                    while (true)
                    {
                        var read = await ReadAsync(stream, buffer, ct);
                        if (read == 0) break;
                        int usable;
                        long offset;
                        lock (gate)
                        {
                            offset = segment.Position;
                            usable = (int)Math.Max(0, Math.Min(read, segment.End - offset));
                        }
                        if (usable == 0) break;
                        await RandomAccess.WriteAsync(file, buffer.AsMemory(0, usable), offset, ct);
                        lock (gate)
                        {
                            segment.Position += usable;
                            item.DownloadedBytes += usable;
                        }
                        await _global.ThrottleAsync(usable, ct);
                        await limiter.ThrottleAsync(usable, ct);
                    }
                }
                finally { lock (gate) item.ActiveConnections--; }

                lock (gate) if (segment.Position >= segment.End) return;
                throw new IOException("Connection closed early.");
            }
            catch (Exception e) when (IsTransient(e, ct))
            {
                lock (gate) failures = segment.Position > before ? 1 : failures + 1;
                if (failures > MaxRetries) throw new IOException($"Gave up after {MaxRetries} retries: {e.Message}", e);
                await Task.Delay(Backoff(failures), ct);
            }
        }
    }

    /// <summary>Fallback for servers without range support. It cannot resume, so it starts over.</summary>
    private Task RunSingleAsync(DownloadItem item, RateLimiter limiter, CancellationToken ct) => RetryAsync(async () =>
    {
        File.Delete(item.StatePath);
        using var response = await SendAsync(item, null, null, null, ct);
        Ensure(response);
        item.TotalBytes = response.Content.Headers.ContentLength ?? -1;
        item.DownloadedBytes = 0;

        await using var output = new FileStream(item.PartPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        await using var input = await response.Content.ReadAsStreamAsync(ct);

        async Task Copy()
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await ReadAsync(input, buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                item.DownloadedBytes += read;
                await _global.ThrottleAsync(read, ct);
                await limiter.ThrottleAsync(read, ct);
            }
        }

        item.ActiveConnections = 1;
        try
        {
            var copy = Copy();
            await MonitorAsync(item, copy, () => { });
            await copy;
        }
        finally { item.ActiveConnections = 0; }

        if (item.TotalBytes >= 0 && item.DownloadedBytes != item.TotalBytes)
            throw new IOException("Connection closed early.");
        item.TotalBytes = item.DownloadedBytes;
        return true;
    }, ct);

    /// <summary>A read that fails if the server goes silent, so a dead connection gets retried.</summary>
    private static async Task<int> ReadAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(TimeSpan.FromSeconds(30));
        try { return await stream.ReadAsync(buffer, stall.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new IOException("Connection stalled."); }
    }

    private static async Task MonitorAsync(DownloadItem item, Task work, Action save)
    {
        var clock = Stopwatch.StartNew();
        var last = item.DownloadedBytes;
        while (await Task.WhenAny(work, Task.Delay(500)) != work)
        {
            var now = item.DownloadedBytes;
            item.BytesPerSecond = (long)(Math.Max(0, now - last) / Math.Max(clock.Elapsed.TotalSeconds, 0.001));
            last = now;
            clock.Restart();
            save();
        }
        item.BytesPerSecond = 0;
    }

    private async Task<HttpResponseMessage> SendAsync(DownloadItem item, long? from, long? to, string? etag, CancellationToken ct)
    {
        var origin = new Uri(item.Url);
        var uri = origin;
        for (var hop = 0; hop <= 10; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                throw new PermanentException("Only http and https links are supported.");

            // HTTP/1.1 so that each segment gets its own TCP connection.
            using var request = new HttpRequestMessage(HttpMethod.Get, uri) { Version = HttpVersion.Version11 };
            request.Headers.TryAddWithoutValidation("User-Agent",
                string.IsNullOrWhiteSpace(item.UserAgent) ? "TabiDownloader/0.1" : item.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (!string.IsNullOrEmpty(item.Referrer)) request.Headers.TryAddWithoutValidation("Referer", item.Referrer);
            if (from is not null) request.Headers.Range = new RangeHeaderValue(from, to);
            if (etag is not null) request.Headers.TryAddWithoutValidation("If-Range", etag);

            var sameOrigin = uri.Scheme == origin.Scheme && uri.Authority == origin.Authority;
            if (sameOrigin && !string.IsNullOrWhiteSpace(item.Cookies))
                request.Headers.TryAddWithoutValidation("Cookie", item.Cookies);
            if (sameOrigin && !string.IsNullOrEmpty(item.UserName))
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{item.UserName}:{item.Password}")));

            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new IOException("Server did not respond in time."); }

            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                response.Dispose();
                uri = next.IsAbsoluteUri ? next : new Uri(uri, next);
                continue;
            }
            return response;
        }
        throw new PermanentException("Too many redirects.");
    }

    private static void Ensure(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var code = (int)response.StatusCode;
        var message = $"Server returned {code} {response.ReasonPhrase}";
        if (code is 408 or 429 || code >= 500) throw new IOException(message);
        throw new PermanentException(message);
    }

    private static bool IsTransient(Exception e, CancellationToken ct) =>
        !ct.IsCancellationRequested && e is HttpRequestException or IOException;

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt - 1)));

    private static async Task<T> RetryAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await action(); }
            catch (Exception e) when (attempt <= MaxRetries && IsTransient(e, ct))
            {
                await Task.Delay(Backoff(attempt), ct);
            }
        }
    }

    private static State? LoadState(DownloadItem item)
    {
        try
        {
            if (!File.Exists(item.StatePath)) return null;
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(item.StatePath));
            var valid = state is not null && state.Segments.All(s =>
                s.Start >= 0 && s.Start <= s.Position && s.Position <= s.End && s.End <= state.Total);
            return valid && state!.Segments.Sum(s => s.End - s.Start) == state.Total ? state : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }
}
