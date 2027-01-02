using System.Collections.Concurrent;
using System.Text.Json;
using System.Xml.Linq;

internal static class ForgeReleaseSource
{
    internal const string GitLab = "GitLabRelease";
    internal const string Forgejo = "ForgejoRelease";
    internal sealed record Asset(string Name, Uri Download);
    internal sealed record Release(string Tag, IReadOnlyList<Asset> Assets, string Access);
    private static readonly ConcurrentDictionary<Uri, (DateTimeOffset Expires, Release Release)> Cache = new();

    internal static Func<string, IReadOnlyList<string>> Tokens { get; set; } = _ => [];

    internal static string ServiceKey(string kind, Uri origin)
    {
        if (kind is not (Forgejo or GitLab) || origin.Scheme != "https" || origin.UserInfo.Length != 0)
            throw new InvalidDataException("Select an HTTPS GitLab or Forgejo server.");
        return kind + "|" + origin.GetLeftPart(UriPartial.Authority);
    }

    internal static System.Net.Http.Headers.AuthenticationHeaderValue Authorization(string kind, string value) =>
        new(kind == Forgejo ? "token" : "Bearer", value);

    private static async Task<(HttpResponseMessage Response, int TokenNumber)> FetchAsync(HttpClient client, string kind, Uri api,
        IReadOnlyList<string> keys, CancellationToken token)
    {
        for (var index = 0; ; index++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            if (keys.Count > 0)
                request.Headers.Authorization = Authorization(kind, keys[index]);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (index + 1 >= keys.Count || (int)response.StatusCode is not (401 or 403 or 404 or 429))
                return (response, keys.Count == 0 ? 0 : index + 1);
            response.Dispose();
        }
    }

    internal static Uri ApiUri(string kind, string repository, string? tag)
    {
        if (!Uri.TryCreate(repository.Trim(), UriKind.Absolute, out var project)
            || project.Scheme != "https" || project.UserInfo.Length != 0
            || project.Query.Length != 0 || project.Fragment.Length != 0)
            throw new InvalidDataException("Enter an HTTPS repository URL.");

        var parts = project.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (parts.Length < 2 || parts.Any(part => part.Length == 0 || part is "." or ".." or "-"
            || part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))))
            throw new InvalidDataException("Enter the project URL without a release, file or branch path.");
        var origin = project.GetLeftPart(UriPartial.Authority);
        var escapedTag = string.IsNullOrWhiteSpace(tag) ? null : Uri.EscapeDataString(tag.Trim());
        if (escapedTag is "." or "..")
            throw new InvalidDataException("Enter a valid release tag.");
        return kind switch
        {
            GitLab => new Uri($"{origin}/api/v4/projects/{Uri.EscapeDataString(string.Join('/', parts))}/releases/{escapedTag ?? "permalink/latest"}"),
            Forgejo when parts.Length == 2 => new Uri($"{origin}/api/v1/repos/{parts[0]}/{parts[1]}/releases/"
                + (escapedTag is null ? "latest" : $"tags/{escapedTag}")),
            _ => throw new InvalidDataException("Use a Forgejo repository URL with an owner and repository name."),
        };
    }

    internal static async Task<Release> ListAsync(HttpClient client, string kind, Uri api, CancellationToken token)
    {
        var prefix = kind == GitLab ? "/api/v4/projects/" : "/api/v1/repos/";
        if (!api.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) || api.Query.Length != 0 || api.Fragment.Length != 0)
            throw new InvalidDataException("Expected a release API endpoint.");
        var keys = Tokens(ServiceKey(kind, api));
        // Never reuse an authenticated release across accounts or after token removal.
        if (keys.Count == 0 && Cache.TryGetValue(api, out var entry) && entry.Expires > DateTimeOffset.UtcNow)
            return entry.Release with { Access = "anonymous, cached" };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        byte[] data;
        int tokenNumber;
        try
        {
            var fetched = await FetchAsync(client, kind, api, keys, timeout.Token);
            using var response = fetched.Response;
            tokenNumber = fetched.TokenNumber;
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Release API returned HTTP {(int)response.StatusCode}." +
                    DownloadRequest.ApiHint(response), null, response.StatusCode);
            await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
            data = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new HttpRequestException("The release server did not respond in time.", error);
        }
        using var document = ReadDocument(data);
        var root = document.RootElement;
        var tag = ReadString(root, "tag_name");
        if (string.IsNullOrWhiteSpace(tag))
            throw new InvalidDataException("The release server returned no release tag.");
        // ApiUri encodes a pin as one path segment, including any embedded slash.
        // Check before populating the picker or caching a response for the wrong tag.
        var latest = kind == GitLab ? "/releases/permalink/latest" : "/releases/latest";
        if (!api.AbsolutePath.EndsWith(latest, StringComparison.Ordinal)
            && Uri.UnescapeDataString(api.Segments[^1]) != tag)
            throw new InvalidDataException("The server returned a release with a different tag than the saved selection.");
        var assets = new List<Asset>();
        if (root.TryGetProperty("assets", out var listing))
        {
            if (kind == GitLab && listing.ValueKind == JsonValueKind.Object)
                listing.TryGetProperty("links", out listing);
            if (listing.ValueKind == JsonValueKind.Array)
            {
                foreach (var file in listing.EnumerateArray())
                {
                    var name = ReadString(file, "name");
                    var urls = kind == GitLab
                        ? new[] { ReadString(file, "direct_asset_url"), ReadString(file, "url") }
                        : [ReadString(file, "browser_download_url")];
                    foreach (var link in urls)
                    {
                        if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(link, UriKind.Absolute, out var download)
                            || download.Scheme != "https" || download.UserInfo.Length != 0)
                            continue;
                        assets.Add(new(name, download));
                        break;
                    }
                }
            }
        }
        var access = tokenNumber == 0 ? "anonymous" : $"authenticated, token {tokenNumber}";
        var release = new Release(tag, assets.Distinct().ToArray(), access);
        if (Cache.Count > 512)
            Cache.Clear();
        if (keys.Count == 0) Cache[api] = (DateTimeOffset.UtcNow.AddMinutes(1), release);
        return release;
    }

    internal static async Task<(Uri Url, string Tag)> ResolveAsync(HttpClient client, string kind, XElement source, CancellationToken token)
    {
        var api = ApiUri(kind, (string?)source.Element("Repository") ?? "", (string?)source.Element("Tag"));
        var release = await ListAsync(client, kind, api, token);
        if (((string?)source.Element("Tag"))?.Trim() is { Length: > 0 } tag && tag != release.Tag)
            throw new InvalidDataException("The server returned a release with a different tag than the saved selection.");
        var asset = GitHubReleaseSource.PickByName(release.Assets, asset => asset.Name, (string?)source.Element("Asset") ?? "");
        return (asset.Download, release.Tag);
    }

    private static string? ReadString(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object
        && json.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static JsonDocument ReadDocument(byte[] data)
    {
        try { return JsonDocument.Parse(data); }
        catch (JsonException error) { throw new InvalidDataException("The release server returned invalid JSON.", error); }
    }
}
