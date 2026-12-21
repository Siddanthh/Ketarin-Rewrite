using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class GitHubReleaseSource
{
    internal const string Setting = "UseGitHubReleaseApi";
    internal const string Kind = "GitHubRelease";
    internal enum ReleaseChannel { Stable, Prerelease, Any }
    internal static ReleaseChannel ReadChannel(XElement? source) => (string?)source?.Element("Channel") switch
    {
        "Prerelease" => ReleaseChannel.Prerelease,
        "Any" => ReleaseChannel.Any,
        _ => ReleaseChannel.Stable,
    };
    internal static Func<IReadOnlyList<string>> Tokens { get; set; } = () => [];
    private static readonly XName PreviousRepository = BackupFile.CurrentVersionAttribute.Namespace + "githubPreviousRepository";
    private static readonly XName CanonicalRepository = BackupFile.CurrentVersionAttribute.Namespace + "githubCanonicalRepository";
    private sealed record CachedRelease(DateTimeOffset Until, byte[] Data, bool Redirected, bool AnonymousRedirect);
    private static readonly ConcurrentDictionary<(Uri, string), CachedRelease> Cache = new();

    internal static bool TryParse(Uri uri, out string owner, out string repository, out string? tag, out string name)
    {
        owner = repository = name = "";
        tag = null;
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || !uri.IdnHost.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Query.Length != 0)
            return false;
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length != 7 || parts[3] != "releases"
            || !Regex.IsMatch(parts[1], @"\A[A-Za-z0-9-]+\z")
            || !Regex.IsMatch(parts[2], @"\A[A-Za-z0-9_.-]+\z") || parts[2] is "." or "..")
            return false;
        if (parts[4] == "download" && parts[5].Length > 0)
            tag = Uri.UnescapeDataString(parts[5]);
        else if (parts[4] != "latest" || parts[5] != "download")
            return false;
        name = Uri.UnescapeDataString(parts[6]);
        if (!BatchDownload.IsSafeFileName(name))
            return false;
        owner = parts[1];
        repository = parts[2];
        return true;
    }

    internal sealed record Asset(Uri Download, long? Size, DateTimeOffset? Modified, string Identity, string? Sha256, string Tag,
        string? FileName = null);
    internal sealed class AssetResponse(Asset asset) : HttpResponseMessage(HttpStatusCode.OK)
    {
        internal string Identity => asset.Identity;
        internal string? Sha256 => asset.Sha256;
    }

    internal static Uri SelectionUrl(string repository, string? tag)
    {
        if (!Uri.TryCreate(repository.Trim(), UriKind.Absolute, out var project)
            || project.Query.Length != 0 || project.Fragment.Length != 0
            || project.AbsolutePath.Trim('/').Split('/').Length != 2)
            throw new InvalidDataException("Enter a GitHub repository URL such as https://github.com/owner/repository.");
        var path = project.AbsolutePath.TrimEnd('/');
        var release = string.IsNullOrWhiteSpace(tag) ? "latest/download" : "download/" + Uri.EscapeDataString(tag.Trim());
        var url = new Uri(project.GetLeftPart(UriPartial.Authority) + path + "/releases/" + release + "/asset");
        if (!TryParse(url, out _, out _, out _, out _))
            throw new InvalidDataException("Enter a GitHub repository URL such as https://github.com/owner/repository.");
        return url;
    }

    internal static async Task<IReadOnlyList<Asset>> ListAsync(HttpClient client, Uri url, CancellationToken token, Action<string>? log = null, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        var assets = new List<Asset>();
        await FindAsync(client, url, token, log, assets, channel);
        return assets;
    }

    internal static Asset Pick(IReadOnlyList<Asset> assets, string pattern) => PickByName(assets, AssetName, pattern);

    internal static T PickByName<T>(IReadOnlyList<T> assets, Func<T, string> name, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 255)
            throw new InvalidDataException("Choose a release asset or enter a filename pattern up to 255 characters.");
        var wildcard = new Regex(@"\A" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + @"\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        var matches = assets.Where(asset => wildcard.IsMatch(name(asset))).Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidDataException("No release asset matched. Review the release and asset choice."),
            _ => throw new InvalidDataException("More than one release asset matched. Narrow the filename pattern."),
        };
    }

    internal static string AssetName(Asset asset) => Uri.UnescapeDataString(asset.Download.Segments[^1]);

    internal static async Task<Asset?> FindAsync(HttpClient client, Uri url, CancellationToken token, Action<string>? log,
        List<Asset>? choices = null, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        if (!TryParse(url, out var owner, out var repo, out var tag, out var name))
            return null;
        var release = tag is null ? "latest" : "tags/" + Uri.EscapeDataString(tag);
        var apiBase = $"https://api.github.com/repos/{owner.ToLowerInvariant()}/{repo.ToLowerInvariant()}/releases";
        // An explicit tag always wins over the automatic channel.
        var useList = tag is null && channel != ReleaseChannel.Stable;
        var tokenNumber = 0;
        foreach (var key in Tokens().Append(""))
        {
            tokenNumber++;
            var access = key.Length == 0 ? "anonymous" : $"authenticated, token {tokenNumber}";
            var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                CachedRelease? entry = null;
                var cached = false;
                JsonElement selectedRelease = default;
                // GitHub has no latest-prerelease endpoint. Follow its release
                // listing, newest first, excluding drafts; never fall back to stable
                // in prerelease-only mode. Bound work on very large repositories.
                const int pageSize = 20;
                const int pageLimit = 10;
                for (var page = 1; page <= (useList ? pageLimit : 1); page++)
                {
                    var api = new Uri(useList ? $"{apiBase}?per_page={pageSize}&page={page}" : $"{apiBase}/{release}");
                    (entry, cached) = await FetchAsync(api);
                    if (entry is null) break;
                    using var document = JsonDocument.Parse(entry.Data);
                    if (!useList)
                    {
                        selectedRelease = document.RootElement.Clone();
                        break;
                    }
                    if (document.RootElement.ValueKind != JsonValueKind.Array)
                        break;
                    foreach (var candidate in document.RootElement.EnumerateArray())
                    {
                        if (!candidate.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
                            || !candidate.TryGetProperty("prerelease", out var pre)
                            || pre.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                            || channel == ReleaseChannel.Prerelease && pre.ValueKind != JsonValueKind.True
                            || !candidate.TryGetProperty("tag_name", out var candidateTag) || candidateTag.ValueKind != JsonValueKind.String
                            || string.IsNullOrWhiteSpace(candidateTag.GetString()))
                            continue;
                        selectedRelease = candidate.Clone();
                        break;
                    }
                    if (selectedRelease.ValueKind != JsonValueKind.Undefined || document.RootElement.GetArrayLength() < pageSize)
                        break;
                }
                if (entry is null || selectedRelease.ValueKind != JsonValueKind.Object)
                {
                    if (useList)
                        log?.Invoke($"No matching published GitHub release found for {owner}/{repo} ({channel}; searched up to {pageSize * pageLimit} releases).");
                    continue;
                }
                if (entry.AnonymousRedirect)
                    access = $"token {tokenNumber}, anonymous after redirect";
                var expectedTag = useList ? selectedRelease.GetProperty("tag_name").GetString() : tag;
                if (!selectedRelease.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    var reportedName = asset.GetProperty("name").GetString();
                    if ((choices is null && reportedName != name) || asset.GetProperty("state").GetString() != "uploaded")
                        continue;
                    if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var download)
                        || !TryParse(download, out var assetOwner, out var assetRepo, out var assetTag, out var assetName)
                        || assetTag is null || expectedTag is not null && assetTag != expectedTag
                        || assetName != reportedName || !MatchesRepository(assetOwner, assetRepo))
                    {
                        log?.Invoke($"GitHub Releases API returned an unexpected asset URL for {owner}/{repo} ({access}).");
                        if (choices is not null)
                            continue;
                        return null;
                    }
                    var size = asset.GetProperty("size").GetInt64();
                    var updated = asset.GetProperty("updated_at").GetDateTimeOffset();
                    var id = asset.GetProperty("id").GetInt64();
                    if (size > 0 && id > 0)
                    {
                        var timing = cached ? "cached" : $"{timer.Elapsed.TotalSeconds:F1}s";
                        var digest = asset.TryGetProperty("digest", out var field) && field.ValueKind == JsonValueKind.String
                            ? field.GetString() : null;
                        var sha256 = digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                            && digest.Skip(7).All(char.IsAsciiHexDigit) ? digest[7..] : null;
                        var selected = new Asset(download, size, updated, FormattableString.Invariant($"{id}:{size}:{updated.UtcTicks}"), sha256, assetTag);
                        if (choices is null)
                        {
                            log?.Invoke($"GitHub Releases API supplied metadata for {owner}/{repo} ({access}, {timing}).");
                            return selected;
                        }
                        choices.Add(selected);
                    }
                }
                if (choices is null)
                    log?.Invoke($"GitHub Releases API did not list the requested asset for {owner}/{repo} ({access}).");
                else
                    log?.Invoke($"GitHub Releases API found {choices.Count} asset(s) for {owner}/{repo} ({access}).");
                return null;

                async Task<(CachedRelease? Entry, bool Cached)> FetchAsync(Uri api)
                {
                    var cacheKey = (api, fingerprint);
                    var now = DateTimeOffset.UtcNow;
                    if (Cache.TryGetValue(cacheKey, out var saved) && saved.Until > now)
                        return (saved, true);
                    using var request = new HttpRequestMessage(HttpMethod.Get, api);
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    if (key.Length != 0)
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        log?.Invoke($"GitHub Releases API returned HTTP {(int)response.StatusCode} for {owner}/{repo} ({access}, {timer.Elapsed.TotalSeconds:F1}s).");
                        return (null, false);
                    }
                    await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
                    var finalUrl = response.RequestMessage?.RequestUri;
                    var redirected = finalUrl is { Scheme: "https", Host: "api.github.com", IsDefaultPort: true }
                        && finalUrl.AbsolutePath != api.AbsolutePath;
                    var result = new CachedRelease(now.AddMinutes(1), await response.Content.ReadAsByteArrayAsync(timeout.Token), redirected,
                        redirected && key.Length != 0 && response.RequestMessage?.Headers.Authorization is null);
                    if (Cache.Count > 512)
                        Cache.Clear();
                    Cache[cacheKey] = result;
                    return (result, false);
                }

                bool MatchesRepository(string assetOwner, string assetRepo)
                {
                    if (owner.Equals(assetOwner, StringComparison.OrdinalIgnoreCase)
                        && repo.Equals(assetRepo, StringComparison.OrdinalIgnoreCase))
                        return true;
                    return entry.Redirected && selectedRelease.TryGetProperty("url", out var releaseUrl)
                        && releaseUrl.ValueKind == JsonValueKind.String
                        && Uri.TryCreate(releaseUrl.GetString(), UriKind.Absolute, out var canonical)
                        && canonical is { Scheme: "https", Host: "api.github.com", IsDefaultPort: true }
                        && canonical.AbsolutePath.StartsWith($"/repos/{assetOwner}/{assetRepo}/releases/", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is
                (HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException))
            {
                if (error is OperationCanceledException or HttpRequestException)
                {
                    var reason = error is OperationCanceledException ? "timed out" : "could not connect";
                    log?.Invoke($"GitHub Releases API {reason} for {owner}/{repo} ({access}, {timer.Elapsed.TotalSeconds:F1}s).");
                    break;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return null;
    }

    internal static bool Enabled(XElement job) =>
        BackupFile.SourceType(job) == Kind || BackupFile.SourceType(job) == "FixedUrl"
            && DownloadOptions.ReadFlag(job, Setting, fallback: false);

    internal static void ObserveRepository(XElement job, Uri requested, Uri canonical, Action<string>? log)
    {
        if (!TryParse(requested, out var owner, out var repository, out _, out _)
            || !TryParse(canonical, out var canonicalOwner, out var canonicalRepository, out _, out _))
            return;

        var from = $"{owner}/{repository}";
        var to = $"{canonicalOwner}/{canonicalRepository}";
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            job.Attribute(PreviousRepository)?.Remove();
            job.Attribute(CanonicalRepository)?.Remove();
            return;
        }

        job.SetAttributeValue(PreviousRepository, from);
        job.SetAttributeValue(CanonicalRepository, to);
        var name = (string?)job.Element("Name") ?? "(unnamed job)";
        log?.Invoke($"Warning: {name}: {RepositoryMoveMessage(from, to)}");
    }

    internal static string? ObservedRepositoryMove(XElement job) =>
        Enabled(job) && (string?)job.Attribute(PreviousRepository) is { Length: > 0 } from
            && (string?)job.Attribute(CanonicalRepository) is { Length: > 0 } to
            ? RepositoryMoveMessage(from, to) : null;

    private static string RepositoryMoveMessage(string from, string to) =>
        $"GitHub reports that {from} moved to {to}. Review the job URL and any variables that use the old repository.";
}
