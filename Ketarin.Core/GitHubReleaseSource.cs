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
    internal sealed record CachedRelease(DateTimeOffset Until, byte[] Data, bool Redirected, bool AnonymousRedirect);
    // Limit retained payloads to sixteen maximum-size responses. Eviction only affects reuse.
    private static readonly ReleaseCache Cache = new(64 * 1024 * 1024);

    internal sealed class ReleaseCache : IDisposable
    {
        private readonly Dictionary<(Uri, string), (CachedRelease Entry, long Access)> entries = new();
        private readonly Timer expiry;
        private readonly int budget;
        private long bytes, sequence;

        internal ReleaseCache(int budget)
        {
            this.budget = budget;
            // The process-wide timer must not keep the first caller's async context alive.
            using (ExecutionContext.SuppressFlow())
                expiry = new Timer(_ => { lock (entries) Prune(); }, null, Timeout.Infinite, Timeout.Infinite);
        }

        internal long RetainedBytes { get { lock (entries) return bytes; } }

        internal CachedRelease? Get((Uri, string) key)
        {
            lock (entries)
            {
                if (!entries.TryGetValue(key, out var item)) return null;
                if (item.Entry.Until <= DateTimeOffset.UtcNow)
                {
                    Remove(key);
                    return null;
                }
                entries[key] = (item.Entry, ++sequence);
                return item.Entry;
            }
        }

        internal void Store((Uri, string) key, CachedRelease entry)
        {
            lock (entries)
            {
                if (entry.Until <= DateTimeOffset.UtcNow || entry.Data.Length > budget) return;
                Remove(key);
                entries[key] = (entry, ++sequence);
                bytes += entry.Data.Length;
                Prune();
                while (bytes > budget || entries.Count > 512)
                    Remove(entries.MinBy(pair => pair.Value.Access).Key);
            }
        }

        private void Remove((Uri, string) key)
        {
            if (entries.Remove(key, out var item)) bytes -= item.Entry.Data.Length;
        }

        private void Prune()
        {
            var now = DateTimeOffset.UtcNow;
            DateTimeOffset? next = null;
            foreach (var (key, item) in entries)
            {
                if (item.Entry.Until <= now) Remove(key);
                else if (next is null || item.Entry.Until < next) next = item.Entry.Until;
            }
            if (next is not null && !disposed)
                expiry.Change(Math.Max(1, (long)Math.Ceiling((next.Value - now).TotalMilliseconds)), Timeout.Infinite);
        }

        private bool disposed;
        public void Dispose()
        {
            lock (entries)
            {
                disposed = true;
                expiry.Dispose();
                entries.Clear();
                bytes = 0;
            }
        }
    }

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

    internal static Asset Pick(IReadOnlyList<Asset> assets, string pattern, Action<string>? log = null) => PickByName(assets, AssetName, pattern, log);

    internal static T PickByName<T>(IReadOnlyList<T> assets, Func<T, string> name, string pattern, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 255)
            throw new InvalidDataException("Choose a release asset or enter a filename pattern up to 255 characters.");
        // A single inclusion glob with optional explicit exclusions. Keep ordinary
        // wildcard behavior unchanged, and still reject ambiguous results.
        var parts = pattern.Split(";!", StringSplitOptions.None);
        if (parts.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Enter a filename pattern before ;! and a nonempty exclusion pattern after it.");
        var wildcard = Wildcard(parts[0].Trim());
        var excluded = new List<Regex>();
        var fragments = new List<string>();
        foreach (var part in parts.Skip(1))
        {
            var patternPart = part.Trim();
            if (patternPart.StartsWith('(') && patternPart.EndsWith(')') && !patternPart.Contains('*'))
            {
                var terms = patternPart[1..^1].Split(',', StringSplitOptions.TrimEntries);
                if (terms.Any(string.IsNullOrEmpty))
                    throw new InvalidDataException("Enter nonempty filename fragments inside ;!(...), separated by commas.");
                fragments.AddRange(terms);
            }
            else excluded.Add(Wildcard(patternPart));
        }
        var matches = assets.Where(asset =>
        {
            var filename = name(asset);
            return wildcard.IsMatch(filename) && !excluded.Any(exclude => exclude.IsMatch(filename))
                && !fragments.Any(term => filename.Contains(term, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
        if (matches.Length > 1 && log is not null)
        {
            for (var i = 0; i < matches.Length; i++)
            {
                var filename = name(matches[i]).Split('?', '#')[0].Replace('\\', '/').Split('/')[^1];
                log($"Matched release asset {i + 1}/{matches.Length}: {filename.ReplaceLineEndings(" ")}");
            }
        }
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidDataException("No release asset matched. Review the release and asset choice."),
            _ => throw new InvalidDataException("More than one release asset matched. Narrow the filename pattern."),
        };
    }

    internal static Regex Wildcard(string pattern) => new(@"\A" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + @"\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static Uri ValidateSelectionTemplate(string repository, string? tag) => SelectionUrl(
        NativeSourceTemplates.Sample(Kind, "Repository", repository), NativeSourceTemplates.Sample(Kind, "Tag", tag ?? ""));

    internal static string AssetName(Asset asset) => Uri.UnescapeDataString(asset.Download.Segments[^1]);

    internal static async Task<Asset?> FindAsync(HttpClient client, Uri url, CancellationToken token, Action<string>? log,
        List<Asset>? choices = null, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        if (!TryParse(url, out var owner, out var repo, out var tag, out var name))
            return null;
        var release = tag is null ? "latest" : "tags/" + Uri.EscapeDataString(tag);
        var apiBase = $"https://api.github.com/repos/{owner.ToLowerInvariant()}/{repo.ToLowerInvariant()}/releases";
        // An explicit tag always wins over the automatic channel.
        var tagPattern = tag?.Contains('*') == true ? Wildcard(tag) : null;
        var useList = tagPattern is not null || tag is null && channel != ReleaseChannel.Stable;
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
                        if (candidate.ValueKind != JsonValueKind.Object
                            || !candidate.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
                            || !candidate.TryGetProperty("prerelease", out var pre)
                            || pre.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                            || tagPattern is null && channel == ReleaseChannel.Prerelease && pre.ValueKind != JsonValueKind.True
                            || !candidate.TryGetProperty("tag_name", out var candidateTag) || candidateTag.ValueKind != JsonValueKind.String
                            || string.IsNullOrWhiteSpace(candidateTag.GetString())
                            || tagPattern is not null && !tagPattern.IsMatch(candidateTag.GetString()!))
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
                        log?.Invoke($"No matching published GitHub release found for {owner}/{repo} ({tag ?? channel.ToString()}; searched up to {pageSize * pageLimit} releases).");
                    continue;
                }
                if (entry.AnonymousRedirect)
                    access = $"token {tokenNumber}, anonymous after redirect";
                var expectedTag = useList ? selectedRelease.GetProperty("tag_name").GetString() : tag;
                if (!selectedRelease.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object
                        || !asset.TryGetProperty("name", out var filename) || filename.ValueKind != JsonValueKind.String
                        || !asset.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String
                        || state.GetString() != "uploaded")
                        continue;
                    var reportedName = filename.GetString();
                    if (choices is null && reportedName != name)
                        continue;
                    if (!asset.TryGetProperty("browser_download_url", out var urlField) || urlField.ValueKind != JsonValueKind.String
                        || !asset.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number || !length.TryGetInt64(out var size)
                        || !asset.TryGetProperty("updated_at", out var date) || date.ValueKind != JsonValueKind.String || !date.TryGetDateTimeOffset(out var updated)
                        || !asset.TryGetProperty("id", out var identity) || identity.ValueKind != JsonValueKind.Number || !identity.TryGetInt64(out var id))
                        continue;
                    if (!Uri.TryCreate(urlField.GetString(), UriKind.Absolute, out var download)
                        || !TryParse(download, out var assetOwner, out var assetRepo, out var assetTag, out var assetName)
                        || assetTag is null || expectedTag is not null && assetTag != expectedTag
                        || assetName != reportedName || !MatchesRepository(assetOwner, assetRepo))
                    {
                        log?.Invoke($"GitHub Releases API returned an unexpected asset URL for {owner}/{repo} ({access}).");
                        if (choices is not null)
                            continue;
                        return null;
                    }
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
                    if (Cache.Get(cacheKey) is { } saved)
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
                        log?.Invoke($"GitHub Releases API returned HTTP {(int)response.StatusCode} for {owner}/{repo} ({access}, {timer.Elapsed.TotalSeconds:F1}s)." + DownloadRequest.ApiHint(response));
                        return (null, false);
                    }
                    await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
                    var finalUrl = response.RequestMessage?.RequestUri;
                    var redirected = finalUrl is { Scheme: "https", Host: "api.github.com", IsDefaultPort: true }
                        && finalUrl.AbsolutePath != api.AbsolutePath;
                    var result = new CachedRelease(now.AddMinutes(1), await response.Content.ReadAsByteArrayAsync(timeout.Token), redirected,
                        redirected && key.Length != 0 && response.RequestMessage?.Headers.Authorization is null);
                    Cache.Store(cacheKey, result);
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
