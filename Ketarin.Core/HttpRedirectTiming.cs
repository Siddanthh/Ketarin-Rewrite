using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Net;
using System.Collections.Concurrent;

internal sealed class HttpRedirectTiming : IDisposable
{
    private static readonly AsyncLocal<HttpRedirectTiming?> Current = new();
    private static readonly Lazy<Listener> Events = new(() => new Listener());
    private static readonly ConcurrentDictionary<long, string> Connections = new();
    private readonly HttpRedirectTiming? previous = Current.Value;
    private readonly Stopwatch timer;
    private readonly List<(string Host, TimeSpan Elapsed)> hops = [];
    private readonly List<string> timeline = [];
    private readonly object gate = new();
    private readonly HashSet<long> newConnections = [];
    private string host;
    private TimeSpan lastRedirect;
    private bool disposed;
    private TimeSpan? headersSent;

    internal bool Detailed { get; }

    public HttpRedirectTiming(string host, Stopwatch timer, bool detailed = true)
    {
        this.host = host;
        Detailed = detailed;
        this.timer = timer;
        _ = Events.Value;
        Current.Value = this;
    }

    public string? Describe(TimeSpan elapsed)
    {
        lock (gate)
        {
            if (hops.Count == 0) return null;
            return string.Join(", ", hops.Append((Host: host, Elapsed: elapsed - lastRedirect))
                .Select(hop => $"{hop.Host} {hop.Elapsed.TotalSeconds:F1}s"));
        }
    }

    internal static bool IsDetailed => Current.Value is { Detailed: true };

    internal static void Note(string detail)
    {
        if (Current.Value is not { Detailed: true } timing) return;
        lock (timing.gate)
            if (!timing.disposed && timing.timeline.Count < 150)
                timing.timeline.Add($"+{timing.timer.Elapsed.TotalMilliseconds:F0}ms {detail}");
    }

    internal static void Redirect(Uri target)
    {
        if (Current.Value is not { } timing) return;
        lock (timing.gate)
        {
            if (timing.disposed) return;
            var elapsed = timing.timer.Elapsed;
            timing.hops.Add((timing.host, elapsed - timing.lastRedirect));
            timing.host = target.IdnHost;
            timing.lastRedirect = elapsed;
            if (timing.Detailed && timing.timeline.Count < 150)
                timing.timeline.Add($"+{elapsed.TotalMilliseconds:F0}ms redirect to {timing.host}");
        }
    }

    public string DescribeNetwork()
    {
        lock (gate)
            return timeline.Count == 0 ? "No correlated transport events." : string.Join(" | ", timeline);
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        Current.Value = previous;
    }

    private void Record(EventWrittenEventArgs e)
    {
        lock (gate)
        {
            if (disposed || !Detailed && e.EventName != "Redirect") return;
            var elapsed = timer.Elapsed;
            string? detail = null;
            switch (e.EventSource.Name, e.EventName)
            {
                case ("System.Net.Http", "Redirect"):
                    if (e.Payload is [string location] && Uri.TryCreate(location, UriKind.Absolute, out var target))
                    {
                        hops.Add((host, elapsed - lastRedirect));
                        host = target.IdnHost;
                        lastRedirect = elapsed;
                        detail = $"redirect to {host}";
                    }
                    break;
                case ("System.Net.NameResolution", "ResolutionStart"):
                    detail = $"DNS start {Host(e, 0)}"; break;
                case ("System.Net.NameResolution", "ResolutionStop"):
                    detail = "DNS complete"; break;
                case ("System.Net.NameResolution", "ResolutionFailed"):
                    detail = "DNS failed"; break;
                case ("System.Net.Sockets", "ConnectStart"):
                    detail = "TCP connect start"; break;
                case ("System.Net.Sockets", "ConnectStop"):
                    detail = "TCP attempt ended"; break;
                case ("System.Net.Sockets", "ConnectFailed"):
                    detail = "TCP connect failed"; break;
                case ("System.Net.Security", "HandshakeStart"):
                    detail = $"TLS start {Host(e, 1)}"; break;
                case ("System.Net.Security", "HandshakeStop"):
                    detail = "TLS complete"; break;
                case ("System.Net.Security", "HandshakeFailed"):
                    detail = "TLS failed"; break;
                case ("System.Net.Http", "ConnectionEstablished"):
                    if (Value(e, 2) is long id)
                    {
                        newConnections.Add(id);
                        detail = $"connection #{id} established {Connections.GetValueOrDefault(id, "IP unavailable")}";
                    }
                    break;
                case ("System.Net.Http", "RequestLeftQueue"):
                    if (Value(e, 0) is double ms) detail = $"connection queue {ms:F0}ms";
                    break;
                case ("System.Net.Http", "RequestHeadersStart"):
                    if (Value(e, 0) is long connection)
                        detail = $"request headers start #{connection} ({(newConnections.Remove(connection) ? "new" : "existing/unobserved")} connection, {Connections.GetValueOrDefault(connection, "IP unavailable")})";
                    else detail = "request headers start";
                    break;
                case ("System.Net.Http", "RequestHeadersStop"):
                    headersSent = elapsed; detail = "request headers sent"; break;
                case ("System.Net.Http", "ResponseHeadersStart"):
                    detail = "response headers start"; break;
                case ("System.Net.Http", "ResponseHeadersStop"):
                    detail = headersSent is { } sent ? $"response headers received ({(elapsed - sent).TotalMilliseconds:F0}ms after request headers sent)" : "response headers received"; break;
            }
            if (detail is not null && timeline.Count < 150)
                timeline.Add($"+{elapsed.TotalMilliseconds:F0}ms {detail}");
        }
    }

    private static object? Value(EventWrittenEventArgs e, int index) =>
        e.Payload is { } payload && index < payload.Count ? payload[index] : null;

    private static string Host(EventWrittenEventArgs e, int index) =>
        Value(e, index) is string name && Uri.CheckHostName(name) != UriHostNameType.Unknown ? name : "";

    private sealed class Listener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Security")
                EnableEvents(eventSource, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventSource.Name == "System.Net.Http")
            {
                if (e.EventName == "ConnectionEstablished" && Value(e, 2) is long id &&
                    Value(e, 6) is string address && IPAddress.TryParse(address, out var ip))
                {
                    if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                    Connections[id] = $"{ip} ({(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "IPv4" : "IPv6")})";
                }
                else if (e.EventName == "ConnectionClosed" && Value(e, 2) is long closed)
                    Connections.TryRemove(closed, out _);
            }
            Current.Value?.Record(e);
        }
    }
}
