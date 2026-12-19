using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

internal static class StaggeredConnect
{
    private static readonly ConcurrentDictionary<(string Host, int Port), (IPAddress Address, long Timestamp)> Preferred = new();
    private static readonly TimeSpan PreferenceLifetime = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan AttemptDelay = TimeSpan.FromMilliseconds(250);

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var key = (endpoint.Host.ToLowerInvariant(), endpoint.Port);
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(endpoint.Host, token);
        var now = Environment.TickCount64;
        IPAddress? preferred = null;
        if (Preferred.TryGetValue(key, out var cached))
        {
            if (now - cached.Timestamp < PreferenceLifetime.TotalMilliseconds && addresses.Contains(cached.Address))
                preferred = cached.Address;
            else
                Preferred.TryRemove(new KeyValuePair<(string, int), (IPAddress, long)>(key, cached));
        }

        var ordered = Order(addresses, preferred);
        if (HttpRedirectTiming.IsDetailed)
            HttpRedirectTiming.Note($"TCP candidates {endpoint.Host}:{endpoint.Port}: {string.Join(", ", ordered.Select(a => a.ToString()))}"
                + (preferred is null ? "" : $" (preferred {preferred})"));
        var (address, stream) = await RaceAsync(ordered, (ip, cancellation) => OpenAsync(ip, endpoint.Port, cancellation),
            AttemptDelay, token);
        Preferred[key] = (address, Environment.TickCount64);
        // The cache is only a preference and Never bypasses DNS; remove expired entries opportunistically.
        if (Preferred.Count > 256)
            foreach (var entry in Preferred)
                if (now - entry.Value.Timestamp >= PreferenceLifetime.TotalMilliseconds)
                    Preferred.TryRemove(entry);
        if (HttpRedirectTiming.IsDetailed)
            HttpRedirectTiming.Note($"TCP winner {address}");
        return stream;
    }

    internal static IPAddress[] Order(IEnumerable<IPAddress> addresses, IPAddress? preferred)
    {
        var distinct = addresses.Distinct().ToArray();
        var result = new List<IPAddress>();
        if (preferred is not null && distinct.Contains(preferred))
            result.Add(preferred);
        var remaining = distinct.Where(ip => !result.Contains(ip)).ToArray();
        if (remaining.Length == 0) return result.ToArray();
        // Keep DNS order within each family, but alternate IPv4 and IPv6.
        var firstFamily = result.Count != 0 && remaining.Any(ip => ip.AddressFamily != result[0].AddressFamily)
            ? remaining.First(ip => ip.AddressFamily != result[0].AddressFamily).AddressFamily
            : remaining[0].AddressFamily;
        var first = new Queue<IPAddress>(remaining.Where(ip => ip.AddressFamily == firstFamily));
        var second = new Queue<IPAddress>(remaining.Where(ip => ip.AddressFamily != firstFamily));
        while (first.Count + second.Count > 0)
        {
            if (first.TryDequeue(out var a)) result.Add(a);
            if (second.TryDequeue(out var b)) result.Add(b);
        }
        return result.ToArray();
    }

    internal static async Task<(IPAddress Address, Stream Stream)> RaceAsync(IPAddress[] addresses,
        Func<IPAddress, CancellationToken, Task<Stream>> connect, TimeSpan delay, CancellationToken token)
    {
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = new List<Task<(IPAddress Address, Stream Stream)>>();
        Exception? lastError = null;
        var next = 0;
        Stream? winner = null;
        Task? pacing = null;
        async Task<(IPAddress, Stream)> AttemptAsync(IPAddress address)
        {
            if (HttpRedirectTiming.IsDetailed)
                HttpRedirectTiming.Note($"TCP attempt {address}");
            try { return (address, await connect(address, race.Token)); }
            catch (Exception error) when (error is SocketException or IOException)
            {
                if (HttpRedirectTiming.IsDetailed)
                    HttpRedirectTiming.Note($"TCP attempt failed {address}");
                throw;
            }
        }
        try
        {
            while (next < addresses.Length || pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                if (next < addresses.Length && (pending.Count == 0 || pacing?.IsCompleted == true))
                {
                    pending.Add(AttemptAsync(addresses[next++]));
                    pacing = next < addresses.Length ? Task.Delay(delay, race.Token) : null;
                }
                var completed = await Task.WhenAny(pacing is null ? pending.Cast<Task>() : pending.Cast<Task>().Append(pacing));
                if (completed == pacing) continue;
                var attempt = (Task<(IPAddress Address, Stream Stream)>)completed;
                pending.Remove(attempt);
                try
                {
                    var result = await attempt;
                    winner = result.Stream;
                    token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (Exception error) when (error is SocketException or IOException)
                {
                    lastError = error;
                }
            }
            throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
        }
        finally
        {
            race.Cancel();
            // Observe all losing attempts and dispose any connection that won concurrently.
            foreach (var attempt in pending)
            {
                try { (await attempt).Stream.Dispose(); }
                catch (Exception) { /* The winning connection or original error is authoritative. */ }
            }
            if (token.IsCancellationRequested) winner?.Dispose();
        }
    }

    private static async Task<Stream> OpenAsync(IPAddress address, int port, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
}
