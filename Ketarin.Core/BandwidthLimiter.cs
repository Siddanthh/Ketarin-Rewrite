using System.Diagnostics;

internal static class BandwidthLimiter
{
    // One limiter across all profiles and parallel segments. 0 = unlimited.
    private static readonly SemaphoreSlim Gate = new(1);
    private static int limitKiB;
    internal static int LimitKiB { get => Volatile.Read(ref limitKiB); set => Volatile.Write(ref limitKiB, Math.Max(0, value)); }

    internal static async Task WaitAsync(int bytes, CancellationToken token)
    {
        if (bytes <= 0 || LimitKiB == 0) return;
        await Gate.WaitAsync(token);
        try
        {
            var rate = LimitKiB;
            if (rate > 0) await Task.Delay(TimeSpan.FromSeconds(bytes / (rate * 1024.0)), token);
        }
        finally { Gate.Release(); }
    }
}
