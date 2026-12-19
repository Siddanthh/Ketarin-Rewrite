using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static partial class DirectDownload
{
    private static async Task CopyWithIdleTimeoutAsync(
        HttpContent content, Stream destination, TimeSpan timeout, CancellationToken cancellationToken, Action<string> log,
        Action<int?>? transferProgress, ReadOnlyMemory<byte> prefix = default, Action<TransferStatus>? statusProgress = null)
    {
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var buffer = new byte[64 * 1024];
        await BandwidthLimiter.WaitAsync(prefix.Length, cancellationToken);
        await destination.WriteAsync(prefix, cancellationToken);
        var received = (long)prefix.Length;
        var total = content.Headers.ContentLength;
        statusProgress?.Invoke(new(TransferPhase.Downloading, received, total) { Restarted = true });
        var lastStatus = System.Diagnostics.Stopwatch.StartNew();
        if (total > 0)
            transferProgress?.Invoke(0);
        var lastPercent = 0;
        var progress = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int count;
            idle.CancelAfter(timeout);
            try
            {
                count = await source.ReadAsync(buffer, idle.Token);
            }
            catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException(
                    $"Download stalled for {timeout.TotalSeconds:g} seconds without receiving data.", error);
            }
            finally
            {
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
            }

            if (count == 0)
                break;

            await BandwidthLimiter.WaitAsync(count, cancellationToken);
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            received += count;
            if (transferProgress is not null && total > 0)
            {
                var percent = (int)Math.Min(100, received * 100.0 / total.Value);
                if (percent != lastPercent)
                    transferProgress(lastPercent = percent);
            }
            if (lastStatus.ElapsedMilliseconds >= 100 || total == received)
            {
                statusProgress?.Invoke(new(TransferPhase.Downloading, received, total));
                lastStatus.Restart();
            }
            if (progress.Elapsed >= TimeSpan.FromSeconds(2))
            {
                log(total is null
                    ? $"Received {received:N0} bytes."
                    : $"Received {received:N0} of {total:N0} bytes.");
                progress.Restart();
            }
        }
        if (total is { } expected && expected != received)
            throw new HttpIOException(HttpRequestError.ResponseEnded, $"Incomplete download: expected {expected:N0} bytes, received {received:N0}.");
        statusProgress?.Invoke(new(TransferPhase.Downloading, received, total));
    }

    internal static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
