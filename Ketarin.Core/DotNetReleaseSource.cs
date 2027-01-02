using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class DotNetReleaseSource
{
    internal const string Kind = "DotNetRelease";
    private const string Primary = "builds.dotnet.microsoft.com";
    private const string Alternate = "dotnetcli.blob.core.windows.net";
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expiry, byte[] Data, bool Alternate)> Cache = new();

    private static Uri? AlternateUrl(Uri url) =>
        url.Scheme == "https" && url.Host == Primary && url.IsDefaultPort && url.UserInfo.Length == 0
        && url.Query.Length == 0 && url.Fragment.Length == 0 && url.AbsolutePath.StartsWith("/dotnet/", StringComparison.Ordinal)
            ? new UriBuilder(url) { Host = Alternate }.Uri : null;

    internal static async Task<T> WithFallbackAsync<T>(Uri url, Func<Uri, Task<T>> send,
        CancellationToken token, Action<string>? log)
    {
        try { return await send(url); }
        catch (Exception error) when (!token.IsCancellationRequested && MirrorSources.NetworkFailure(error)
            && (error is not HttpRequestException { StatusCode: { } status } || (int)status is 408 or >= 500)
            && AlternateUrl(url) is { } fallback)
        {
            token.ThrowIfCancellationRequested();
            // Start a separate HTTPS request with normal certificate checks on the alternate host.
            var reason = error is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                ? "TLS connection" : "request";
            log?.Invoke($"Microsoft .NET {reason} to {Primary} failed. Trying {Alternate}.");
            return await send(fallback);
        }
    }

    private static async Task<byte[]> ReadFeedAsync(HttpClient client, Uri url, CancellationToken token)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    internal static async Task<(Uri Url, string Version, DownloadChecksum Checksum)> FindAsync(
        HttpClient client, XElement settings, CancellationToken token, Action<string>? log = null)
    {
        var channel = (string?)settings.Element("Channel") ?? "";
        if (!Regex.IsMatch(channel, @"\A[0-9]{1,2}\.0\z"))
            throw new InvalidDataException("Enter a .NET major channel such as 8.0.");
        if (!Cache.TryGetValue(channel, out var entry) || entry.Expiry <= DateTimeOffset.UtcNow)
        {
            var feed = new Uri($"https://{Primary}/dotnet/release-metadata/{channel}/releases.json");
            entry = await WithFallbackAsync(feed, async url =>
            {
                var data = await ReadFeedAsync(client, url, token);
                return (DateTimeOffset.UtcNow.AddMinutes(1), data, url.Host == Alternate);
            }, token, log);
            // Each channel can retain up to 16 MiB. Remove only the exact
            // expired entry observed, so a concurrent refresh survives.
            var now = DateTimeOffset.UtcNow;
            foreach (var pair in Cache)
                if (pair.Value.Expiry <= now) Cache.TryRemove(pair);
            Cache[channel] = entry;
        }
        var selection = Select(entry.Data, settings);
        if (entry.Alternate && AlternateUrl(selection.Url) is { } mirror)
        {
            log?.Invoke($"Using Microsoft .NET fallback {Alternate} for the package.");
            selection.Url = mirror;
        }
        return selection;
    }

    internal static (Uri Url, string Version, DownloadChecksum Checksum) Select(byte[] data, XElement settings)
    {
        var product = (string?)settings.Element("Product");
        var prefix = product switch
        {
            "sdk" => "dotnet-sdk",
            "runtime" => "dotnet-runtime",
            "windowsdesktop" => "windowsdesktop-runtime",
            "aspnetcore-runtime" => "aspnetcore-runtime",
            _ => throw new InvalidDataException("Choose a .NET product."),
        };
        var arch = (string?)settings.Element("Architecture");
        var format = (string?)settings.Element("Format");
        if (arch is not ("x64" or "x86" or "arm64") || format is not ("exe" or "zip"))
            throw new InvalidDataException("Choose a .NET architecture and package type.");
        var rid = $"win-{arch}";
        var name = $"{prefix}-{rid}.{format}";
        try
        {
            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            var version = root.GetProperty(product == "sdk" ? "latest-sdk" : "latest-runtime").GetString();
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidDataException("Microsoft's release feed did not identify the latest version.");
            foreach (var release in root.GetProperty("releases").EnumerateArray())
            foreach (var component in Components(release, product))
            {
                if (component.GetProperty("version").GetString() != version)
                    continue;
                foreach (var file in component.GetProperty("files").EnumerateArray())
                {
                    if (file.GetProperty("name").GetString() != name || file.GetProperty("rid").GetString() != rid)
                        continue;
                    var digest = file.GetProperty("hash").GetString();
                    if (digest is not { Length: 128 } || !digest.All(char.IsAsciiHexDigit)
                        || !Uri.TryCreate(file.GetProperty("url").GetString(), UriKind.Absolute, out var url)
                        || url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0)
                        throw new InvalidDataException("The .NET release feed returned an invalid URL or SHA-512 checksum.");
                    return (url, version, new DownloadChecksum(HashAlgorithmName.SHA512, digest));
                }
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("Microsoft's .NET release feed could not be read.", error);
        }
        throw new InvalidDataException($"Microsoft's .NET release feed has no matching {name} package.");
    }

    private static IEnumerable<JsonElement> Components(JsonElement release, string product)
    {
        if (product == "sdk" && release.TryGetProperty("sdks", out var sdks) && sdks.ValueKind == JsonValueKind.Array)
            foreach (var sdk in sdks.EnumerateArray())
                yield return sdk;
        if (release.TryGetProperty(product, out var component) && component.ValueKind == JsonValueKind.Object)
            yield return component;
    }
}
