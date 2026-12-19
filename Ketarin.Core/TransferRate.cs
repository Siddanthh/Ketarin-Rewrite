using System.Diagnostics;

// A bounded rolling window over actual received bytes, independent of the
// displayed percent and the transfer backend. All timestamps are monotonic.
internal sealed class TransferRate
{
    private const double WindowSeconds = 5;
    private readonly List<(long Timestamp, long Bytes)> samples = [];
    private long latestBytes, lastProgress;

    internal void Record(long received, long timestamp)
    {
        if (samples.Count == 0 || received < latestBytes)
        {
            samples.Clear();
            samples.Add((timestamp, received));
            latestBytes = received;
            lastProgress = timestamp;
            return;
        }
        if (received == latestBytes) return;
        latestBytes = received;
        lastProgress = timestamp;
        if (Stopwatch.GetElapsedTime(samples[^1].Timestamp, timestamp).TotalSeconds >= 0.25)
            samples.Add((timestamp, received));
        Trim(timestamp);
    }

    private void Trim(long timestamp)
    {
        // Retain the nearest sample before the window to provide a baseline.
        while (samples.Count > 1 && Stopwatch.GetElapsedTime(samples[1].Timestamp, timestamp).TotalSeconds >= WindowSeconds)
            samples.RemoveAt(0);
    }

    internal double? BytesPerSecond(long timestamp)
    {
        if (samples.Count == 0) return null;
        if (Stopwatch.GetElapsedTime(lastProgress, timestamp).TotalSeconds >= WindowSeconds) return 0;
        Trim(timestamp);
        var elapsed = Stopwatch.GetElapsedTime(samples[0].Timestamp, timestamp).TotalSeconds;
        if (elapsed < 0.5) return null;
        return Math.Max(0, (latestBytes - samples[0].Bytes) / elapsed);
    }

    internal static double? RemainingSeconds(long received, long? total, double? bytesPerSecond)
    {
        if (total is not > 0) return null;
        if (received >= total.Value) return 0;
        return bytesPerSecond is > 0 && double.IsFinite(bytesPerSecond.Value)
            ? (total.Value - Math.Max(0, received)) / bytesPerSecond.Value : null;
    }
}
