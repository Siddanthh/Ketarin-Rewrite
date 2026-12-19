using System.Net;
using System.Net.Http.Headers;

internal static class SegmentedDownload
{
    internal static async Task<bool> TryAsync(HttpClient client, Func<HttpRequestMessage> createRequest,
        HttpResponseMessage original, string path, int count, int retryCount, CancellationToken token, Action<string> log,
        Action<int?>? transferProgress = null, Action<TransferStatus>? statusProgress = null)
    {
        const int minimumChunk = 1024 * 1024;
        if (count <= 1 || original.Content.Headers.ContentLength is not { } length || length < 2 * minimumChunk
            || original.Headers.ETag is not { IsWeak: false } tag
            || !original.Headers.AcceptRanges.Any(value => value.Equals("bytes", StringComparison.OrdinalIgnoreCase))
            || original.Content.Headers.ContentEncoding.Count != 0)
            return false;

        count = (int)Math.Min(Math.Clamp(count, 2, DownloadOptions.MaxSegments), length / minimumChunk);
        var complete = false;
        try
        {
            using var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                FileOptions.Asynchronous | FileOptions.RandomAccess, preallocationSize: length);
            RandomAccess.SetLength(file, length);
            using var group = CancellationTokenSource.CreateLinkedTokenSource(token);
            log($"Downloading in {count} segments.");
            long received = 0;
            transferProgress?.Invoke(0);
            statusProgress?.Invoke(new(TransferPhase.Downloading, 0, length) { Restarted = true });
            long nextStatus = Environment.TickCount64 + 200;
            var chunkSize = length / count;
            await Task.WhenAll(Enumerable.Range(0, count).Select(index =>
                CopySegmentAsync(index * chunkSize, index == count - 1 ? length - 1 : (index + 1) * chunkSize - 1)));
            statusProgress?.Invoke(new(TransferPhase.Downloading, length, length));
            complete = true;
            return true;

            async Task CopySegmentAsync(long start, long end)
            {
                var offset = start;
                var buffer = new byte[64 * 1024];
                try
                {
                    for (var attempt = 0; offset <= end; attempt++)
                    {
                        try
                        {
                            await ReadRangeAsync();
                        }
                        catch (Exception error) when (attempt < retryCount && !group.IsCancellationRequested
                            && (DownloadRequest.CanRetryBody(error) || error is OperationCanceledException
                                or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded }))
                        {
                            log($"Segment interrupted. Retrying bytes {offset:N0}-{end:N0} ({attempt + 2}/{retryCount + 1}).");
                            await Task.Delay(TimeSpan.FromSeconds(attempt + 1), group.Token);
                        }
                    }
                    log($"Completed segment bytes {start:N0}-{end:N0}.");
                }
                catch
                {
                    await group.CancelAsync();
                    throw;
                }

                async Task ReadRangeAsync()
                {
                    using var request = createRequest();
                    request.Headers.IfNoneMatch.Clear();
                    request.Headers.IfModifiedSince = null;
                    request.Headers.IfRange = new RangeConditionHeaderValue(tag);
                    request.Headers.Range = new RangeHeaderValue(offset, end);
                    request.Headers.AcceptEncoding.Clear();
                    request.Headers.AcceptEncoding.ParseAdd("identity");
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, group.Token);
                    if (response.StatusCode != HttpStatusCode.PartialContent || !tag.Equals(response.Headers.ETag)
                        || response.Content.Headers.ContentRange is not { } range
                        || range.From != offset || range.To != end || range.Length != length
                        || response.Content.Headers.ContentEncoding.Count != 0)
                        throw new InvalidDataException("Server did not return the requested range of the same file.");

                    await using var stream = await response.Content.ReadAsStreamAsync(group.Token);
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(group.Token);
                    while (offset <= end)
                    {
                        idle.CancelAfter(client.Timeout);
                        var bytes = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - offset + 1)), idle.Token);
                        idle.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (bytes == 0)
                            throw new HttpIOException(HttpRequestError.ResponseEnded, "A download segment ended early.");
                        await BandwidthLimiter.WaitAsync(bytes, group.Token);
                        await RandomAccess.WriteAsync(file, buffer.AsMemory(0, bytes), offset, group.Token);
                        offset += bytes;
                        if (transferProgress is not null || statusProgress is not null)
                        {
                            var current = Interlocked.Add(ref received, bytes);
                            var percent = (int)(current * 100.0 / length);
                            if (percent != (int)((current - bytes) * 100.0 / length))
                                transferProgress?.Invoke(percent);
                            // Percent boundaries can be minutes apart on large, slow downloads.
                            // Emit periodic aggregate byte counts even without a percent change.
                            if (statusProgress is not null)
                            {
                                var now = Environment.TickCount64;
                                var due = Interlocked.Read(ref nextStatus);
                                if (now >= due && Interlocked.CompareExchange(ref nextStatus, now + 200, due) == due)
                                    statusProgress(new(TransferPhase.Downloading, Interlocked.Read(ref received), length));
                            }
                        }
                    }
                }
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested
            && error is IOException or InvalidDataException or HttpRequestException or OperationCanceledException)
        {
            log($"Segmented transfer unavailable. Continuing with one stream. {error.Message}");
            return false;
        }
        finally
        {
            if (!complete)
                File.Delete(path);
        }
    }
}

