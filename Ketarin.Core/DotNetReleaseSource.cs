using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class DotNetReleaseSource
{
    internal const string Kind = "DotNetRelease";
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expiry, byte[] Data)> Cache = new();

    internal static async Task<(Uri Url, string Version, DownloadChecksum Checksum)> FindAsync(
        HttpClient client, XElement settings, CancellationToken token)
    {
        var channel = (string?)settings.Element("Channel") ?? "";
        if (!Regex.IsMatch(channel, @"\A[0-9]{1,2}\.0\z"))
            throw new InvalidDataException("Enter a .NET major channel such as 8.0.");
        if (!Cache.TryGetValue(channel, out var entry) || entry.Expiry <= DateTimeOffset.UtcNow)
        {
            using var response = await client.GetAsync(
                $"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json",
                HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, token);
            entry = (DateTimeOffset.UtcNow.AddMinutes(1), await response.Content.ReadAsByteArrayAsync(token));
            Cache[channel] = entry;
        }
        return Select(entry.Data, settings);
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
