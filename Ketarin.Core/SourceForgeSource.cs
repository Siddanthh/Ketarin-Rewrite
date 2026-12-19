using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

internal static class SourceForgeSource
{
    internal const string Kind = "SourceForgeRelease";
    private static readonly ConcurrentDictionary<Uri, FeedCache> Feeds = new();

    private sealed class FeedCache
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public DateTimeOffset RefreshAfter { get; set; }
        public IReadOnlyList<Asset>? Assets { get; set; }
    }

    internal sealed record Asset(Uri Url, string Name, DateTimeOffset Published, DownloadChecksum? Checksum)
    {
        public override string ToString() => Name;
    }

    internal static Uri FeedUri(string project, string folder)
    {
        project = project.Trim();
        if (Uri.TryCreate(project, UriKind.Absolute, out var projectUrl)
            && projectUrl is { Scheme: "https", Host: "sourceforge.net", IsDefaultPort: true, UserInfo.Length: 0 })
        {
            var path = projectUrl.AbsolutePath.Trim('/').Split('/');
            if (path is ["projects", _, ..])
                project = path[1];
        }
        if (!Regex.IsMatch(project, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,79}\z"))
            throw new InvalidDataException("Enter a SourceForge project name or project URL.");
        folder = folder.Trim().Trim('/');
        if (folder.Length > 500 || folder.Contains('\\') || folder.Split('/').Any(part => part is "." or ".."))
            throw new InvalidDataException("Enter a folder path within the SourceForge project.");
        return new Uri($"https://sourceforge.net/projects/{project.ToLowerInvariant()}/rss?path={Uri.EscapeDataString("/" + folder)}");
    }

    internal static async Task<IReadOnlyList<Asset>?> ListAsync(HttpClient client, Uri feed, CancellationToken token)
    {
        var entry = Feeds.GetOrAdd(feed, _ => new FeedCache());
        await entry.Gate.WaitAsync(token);
        try
        {
            if (entry.RefreshAfter <= DateTimeOffset.UtcNow)
            {
                entry.RefreshAfter = DateTimeOffset.UtcNow.AddMinutes(30);
                entry.Assets = null;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    using var response = await client.GetAsync(feed, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    response.EnsureSuccessStatusCode();
                    await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token);
                    entry.Assets = Read(await response.Content.ReadAsStreamAsync(timeout.Token), feed);
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is HttpRequestException or IOException or XmlException or OperationCanceledException) { }
            }
            return entry.Assets;
        }
        finally { entry.Gate.Release(); }
    }

    internal static IReadOnlyList<Asset> Read(Stream input, Uri feed)
    {
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "rss" || root.Element("channel") is not { } channel)
            throw new XmlException("Expected a SourceForge RSS feed.");
        var project = feed.AbsolutePath.Split('/')[2];
        var folder = Uri.UnescapeDataString(feed.Query["?path=".Length..]).Trim('/');
        var prefix = folder.Length > 0 ? folder + "/" : "";
        var results = new List<Asset>();
        foreach (var item in channel.Elements("item"))
        {
            if (!Uri.TryCreate((string?)item.Element("link"), UriKind.Absolute, out var link)
                || link is not { Scheme: "https" or "http", IsDefaultPort: true, UserInfo.Length: 0 })
                continue;
            var parts = link.AbsolutePath.Trim('/').Split('/');
            var fileParts = (link.Host, parts) switch
            {
                ("sourceforge.net", ["projects", var id, "files", .. var file, "download"])
                    when id.Equals(project, StringComparison.OrdinalIgnoreCase) => file,
                ("downloads.sourceforge.net", ["project", var id, .. var file])
                    when id.Equals(project, StringComparison.OrdinalIgnoreCase) => file,
                _ => [],
            };
            var decoded = fileParts.Select(Uri.UnescapeDataString).ToArray();
            var path = string.Join('/', decoded);
            if (decoded.Length == 0 || decoded.Any(part => !BatchDownload.IsSafeFileName(part))
                || !path.StartsWith(prefix, StringComparison.Ordinal)
                || !DateTimeOffset.TryParse((string?)item.Element("pubDate"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var published))
                continue;
            var package = new Uri($"https://sourceforge.net/projects/{project}/files/{string.Join('/', decoded.Select(Uri.EscapeDataString))}/download");
            var checksum = item.Descendants(XName.Get("hash", "http://search.yahoo.com/mrss/"))
                .Select(ParseChecksum).OfType<DownloadChecksum>().OrderByDescending(hash => hash.Expected.Length).FirstOrDefault();
            results.Add(new(package, decoded[^1], published, checksum));
        }
        return results.OrderByDescending(asset => asset.Published).DistinctBy(asset => asset.Url).ToArray();
    }

    private static DownloadChecksum? ParseChecksum(XElement hash)
    {
        var value = hash.Value.Trim();
        if (!value.All(char.IsAsciiHexDigit))
            return null;
        return ((string?)hash.Attribute("algo"), value.Length) switch
        {
            ("sha512", 128) => new(HashAlgorithmName.SHA512, value),
            ("sha256", 64) => new(HashAlgorithmName.SHA256, value),
            _ => null,
        };
    }

    internal static Asset Pick(IReadOnlyList<Asset> assets, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 255)
            throw new InvalidDataException("Choose a SourceForge filename or a filename pattern up to 255 characters.");
        var wildcard = new Regex(@"\A" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + @"\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        var matches = assets.Where(asset => wildcard.IsMatch(asset.Name)).OrderByDescending(asset => asset.Published).Take(2).ToArray();
        if (matches.Length == 0)
            throw new InvalidDataException("No SourceForge file matched. Review the folder and filename pattern.");
        if (matches.Length > 1 && matches[0].Published == matches[1].Published)
            throw new InvalidDataException("Multiple SourceForge files share the newest date. Narrow the filename pattern.");
        return matches[0];
    }
}
