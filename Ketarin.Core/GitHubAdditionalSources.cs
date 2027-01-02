using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static partial class GitHubAdditionalSources
{
    internal const string Artifacts = "GitHubArtifact";
    internal const string RawFile = "GitHubRawFile";
    internal const string Archive = "GitHubArchive";

    internal static (string Repository, string Ref, string Format) ConfigureArchive(XElement source)
    {
        var reference = ((string?)source.Element("Ref"))?.Trim();
        var format = (string?)source.Element("Format") ?? "zip";
        if (format is not ("zip" or "tar.gz"))
            throw new InvalidDataException("Choose ZIP or TAR.GZ.");
        return (Repository(source), EscapeRef(string.IsNullOrEmpty(reference) ? "HEAD" : reference), format);
    }

    internal static async Task<GitHubReleaseSource.Asset> FindArchiveAsync(HttpClient client, XElement source, CancellationToken token)
    {
        var (repository, reference, format) = ConfigureArchive(source);
        if (reference == "HEAD")
        {
            using var repo = await ReadArchiveMetadataAsync(client, new Uri($"https://api.github.com/repos/{repository}"), token);
            var branch = Text(repo.RootElement, "default_branch");
            if (string.IsNullOrWhiteSpace(branch)) throw new InvalidDataException("GitHub did not identify the default branch.");
            reference = EscapeRef("refs/heads/" + branch);
        }
        var endpoint = new Uri($"https://api.github.com/repos/{repository}/commits/{reference}");
        using var document = await ReadArchiveMetadataAsync(client, endpoint, token);
        var sha = Text(document.RootElement, "sha");
        if (sha is null || !Regex.IsMatch(sha, @"\A[0-9a-fA-F]{40}\z"))
            throw new InvalidDataException("GitHub returned an invalid commit SHA.");
        sha = sha.ToLowerInvariant();
        var name = Uri.UnescapeDataString(reference);
        var isCommit = Regex.IsMatch(name, @"\A[0-9a-fA-F]{7,40}\z") && sha.StartsWith(name, StringComparison.OrdinalIgnoreCase);
        // A named archive gives GitHub's stable branch/tag root folder. The
        // resolved commit remains the identity used for update detection.
        var archiveRef = isCommit ? sha : string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
        var fileRef = isCommit ? sha : name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name[11..]
            : name.StartsWith("refs/tags/", StringComparison.Ordinal) ? name[10..] : name;
        return new(new Uri($"https://github.com/{repository}/archive/{archiveRef}.{format}"), null, null,
            $"archive:{repository}:{sha}:{format}", null, sha, $"{repository.Split('/')[1]}-{fileRef.Replace('/', '-')}.{format}");
    }

    private static async Task<JsonDocument> ReadArchiveMetadataAsync(HttpClient client, Uri endpoint, CancellationToken token)
    {
        foreach (var key in GitHubReleaseSource.Tokens().Where(key => key.Length > 0).Append(""))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (key.Length > 0) request.Headers.Authorization = new("Bearer", key);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (key.Length > 0 && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                continue;
            DownloadRequest.EnsureSuccess(response, endpoint);
            await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, token);
            return ReadJson(await response.Content.ReadAsByteArrayAsync(token));
        }
        throw new InvalidDataException("GitHub could not resolve the repository archive.");
    }

    internal static string? ArchiveCommit(string path, string format)
    {
        string? comment = null;
        if (format == "zip")
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            comment = archive.Comment;
        }
        else if (format == "tar.gz")
        {
            using var file = File.OpenRead(path);
            using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
            using var tar = new System.Formats.Tar.TarReader(gzip);
            if (tar.GetNextEntry() is System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry header)
                header.GlobalExtendedAttributes.TryGetValue("comment", out comment);
        }
        comment = comment?.Trim();
        return comment is not null && Regex.IsMatch(comment, @"\A[0-9a-fA-F]{40}\z") ? comment.ToLowerInvariant() : null;
    }

    internal static async Task VerifyArchiveCommitAsync(HttpClient client, JobVariables variables, XElement job, string path,
        Uri url, string identity, CancellationToken token, Action<string> log)
    {
        var parts = identity.Split(':');
        if (parts is not ["archive", _, var expected, var format]) return;
        // Git archive stores the commit in a ZIP comment or global PAX header.
        // When present, this catches a branch moving or stale CDN content.
        var embedded = ArchiveCommit(path, format);
        if (embedded is not null)
        {
            if (embedded != expected) throw new InvalidDataException("The GitHub archive contains a different commit than the planned update. The existing file was preserved; try again.");
            return;
        }
        if (url.AbsolutePath.EndsWith($"/archive/{expected}.{format}", StringComparison.OrdinalIgnoreCase)) return;
        var source = job.Element(Archive) ?? throw new InvalidDataException("The GitHub archive source is missing.");
        var resolved = await variables.ResolveNativeSourceAsync(source, token);
        var current = await FindArchiveAsync(client, resolved, token);
        if (current.Identity != identity) throw new InvalidDataException("The GitHub branch or tag changed during download. The existing file was preserved; try again.");
        log("The archive does not contain an embedded commit ID; rechecked the GitHub reference.");
    }

    internal static Uri RepositoryFile(XElement source)
    {
        var repository = Repository(source);
        var reference = ((string?)source.Element("Ref"))?.Trim();
        var path = (((string?)source.Element("Path")) ?? "").Trim().Split('/');
        if (!path.All(BatchDownload.IsSafeFileName))
            throw new InvalidDataException("Enter a file path within the GitHub repository.");
        var encodedRef = EscapeRef(string.IsNullOrEmpty(reference) ? "HEAD" : reference);
        return new Uri($"https://raw.githubusercontent.com/{repository}/{encodedRef}/{string.Join('/', path.Select(Uri.EscapeDataString))}");
    }

    internal static async Task<(GitHubReleaseSource.Asset Asset, DownloadChecksum Checksum)?> FindRepositoryFileAsync(
        HttpClient client, XElement source, CancellationToken token, Action<string>? log = null)
    {
        var raw = RepositoryFile(source);
        var repository = Repository(source);
        var reference = ((string?)source.Element("Ref"))?.Trim();
        var path = ((string)source.Element("Path")!).Trim().Split('/');
        var encodedPath = string.Join('/', path.Select(Uri.EscapeDataString));
        var query = string.IsNullOrEmpty(reference) ? "" : "?ref=" + Uri.EscapeDataString(reference);
        var endpoint = new Uri($"https://api.github.com/repos/{repository}/contents/{encodedPath}{query}");
        foreach (var key in GitHubReleaseSource.Tokens().Where(key => key.Length > 0).Append(""))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Headers.Accept.ParseAdd("application/vnd.github.object+json");
                if (key.Length > 0) request.Headers.Authorization = new("Bearer", key);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode) continue;
                await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
                using var doc = ReadJson(await response.Content.ReadAsByteArrayAsync(timeout.Token));
                var item = doc.RootElement;
                if (item.ValueKind != JsonValueKind.Object || Text(item, "type") != "file"
                    || Text(item, "sha") is not { } sha || !Regex.IsMatch(sha, @"\A[0-9a-fA-F]{40}\z")
                    || !item.TryGetProperty("size", out var sizeField) || !sizeField.TryGetInt64(out var size) || size <= 0)
                    break;
                // LFS may return the pointer's Git blob rather than the bytes
                // served by the raw URL. Preserve normal raw download handling.
                if (size <= 1024 && Text(item, "encoding") == "base64" && Text(item, "content") is { } content
                    && System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(content)).StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal))
                    break;
                sha = sha.ToLowerInvariant();
                log?.Invoke($"GitHub repository file resolved blob {sha}.");
                return (new GitHubReleaseSource.Asset(raw, size, null, $"file:{repository}:{encodedPath}:{sha}", null, sha, path[^1]),
                    new DownloadChecksum(DownloadChecksum.GitBlobSha1, sha));
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is
                (HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidDataException or FormatException or InvalidOperationException))
            {
                break;
            }
        }
        token.ThrowIfCancellationRequested();
        log?.Invoke("GitHub repository file hash unavailable; using normal HTTP metadata.");
        return null;
    }

    private static string EscapeRef(string reference)
    {
        if (reference.Split('/').Any(part => part.Length == 0 || part is "." or "..")
            || reference.Contains('\\'))
            throw new InvalidDataException("Enter a GitHub branch, tag, or commit.");
        return Uri.EscapeDataString(reference);
    }

    internal static string Repository(XElement source)
    {
        return Repository((string?)source.Element("Repository") ?? "");
    }

    private static string Repository(string address)
    {
        var url = GitHubReleaseSource.SelectionUrl(address, null);
        GitHubReleaseSource.TryParse(url, out var owner, out var repository, out _, out _);
        return $"{owner}/{repository}";
    }

    internal sealed record ArtifactSelection(string Repository, string FileName, string? Workflow,
        IReadOnlyDictionary<string, string> RunFilters, bool FilterRuns);

    internal static ArtifactSelection ConfigureArtifact(XElement source) => ReadArtifactSelection(source, requireName: true);

    internal static ArtifactSelection ReadArtifactSelection(XElement source, bool requireName, bool template = false)
    {
        var name = ((string?)source.Element("Name"))?.Trim() ?? "";
        if ((requireName && name.Length == 0) || (!template && (name.Length > 251 || name.Length > 0 && !BatchDownload.IsSafeFileName(name.Replace('*', 'x') + ".zip"))))
            throw new InvalidDataException("Enter a GitHub Actions artifact name or pattern using *.");
        var address = ((string?)source.Element("Repository"))?.Trim() ?? "";
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (((string?)source.Element("Branch"))?.Trim() is { Length: > 0 } branch)
            filters.Add("branch", branch);
        string? workflow = null;
        var actions = Uri.TryCreate(address, UriKind.Absolute, out var link)
            && link is { Scheme: "https", Host: "github.com", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 }
            && link.AbsolutePath.TrimEnd('/').Split('/') is ["", _, _, "actions"];
        var queryAt = address.IndexOf('?');
        var rawPath = (queryAt < 0 ? address : address[..queryAt]).TrimEnd('/');
        var rawQuery = queryAt < 0 ? "" : address[queryAt..];
        // A template such as {repository}/actions?query=... is not an absolute
        // URI until expanded. Keep the raw repository and decode filter values.
        actions |= template && JobVariables.Placeholder.IsMatch(rawPath) && rawPath.EndsWith("/actions", StringComparison.Ordinal);
        if (actions)
        {
            address = rawPath[..^"/actions".Length];
            if (rawQuery.Length > 0)
            {
                if (!rawQuery.StartsWith("?query=", StringComparison.Ordinal) || rawQuery.Contains('&'))
                    throw new InvalidDataException("Use a repository Actions link with its filters in the query parameter.");
                var query = WebUtility.UrlDecode(rawQuery["?query=".Length..]).Trim();
                var index = 0;
                foreach (Match match in ActionsFilter().Matches(query))
                {
                    index += match.Length;
                    var key = match.Groups[1].Value.ToLowerInvariant();
                    var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                    if (key == "workflow" && workflow is null)
                    {
                        workflow = value;
                        continue;
                    }
                    var parameter = key switch
                    {
                        "is" or "status" => "status",
                        "branch" or "event" or "actor" or "created" or "head_sha" or "check_suite_id" => key,
                        _ => throw new InvalidDataException($"The GitHub Actions link contains an unsupported filter: '{key}'."),
                    };
                    if (filters.TryGetValue(parameter, out var previous) && previous != value)
                        throw new InvalidDataException($"The GitHub artifact source specifies conflicting '{parameter}' filters.");
                    filters[parameter] = value;
                }
                if (index != query.Length)
                    throw new InvalidDataException("Use GitHub Actions filters such as workflow:\"Build\" is:success branch:main event:push.");
            }
        }
        return new(template ? address : Repository(address), name + ".zip", workflow, filters, actions && (workflow is not null || filters.Count > 0));
    }

    internal static string ArtifactAddress(string repository, string? workflow, IReadOnlyDictionary<string, string> filters)
        => ArtifactTemplateAddress($"https://github.com/{repository}", workflow, filters);

    internal static string ArtifactTemplateAddress(string repositoryUrl, string? workflow, IReadOnlyDictionary<string, string> filters)
    {
        var address = repositoryUrl.TrimEnd('/');
        var parts = filters.Select(pair => QueryPart(pair.Key, pair.Value)).ToList();
        if (workflow is not null)
            parts.Insert(0, QueryPart("workflow", workflow));
        return parts.Count == 0 ? address : address + "/actions?query=" + Uri.EscapeDataString(string.Join(' ', parts));

        static string QueryPart(string name, string value)
        {
            if (value.Contains('"') || value.Any(char.IsControl))
                throw new InvalidDataException($"Enter a valid GitHub Actions '{name}' filter.");
            return value.Any(char.IsWhiteSpace) ? $"{name}:\"{value}\"" : $"{name}:{value}";
        }
    }

    internal static async Task<(string[] Workflows, string[] Branches, string[] Events)> ListArtifactOptionsAsync(
        HttpClient client, ArtifactSelection selection, CancellationToken token)
    {
        var endpoint = $"https://api.github.com/repos/{selection.Repository}/actions";
        var workflows = new List<string>();
        for (var page = 1; page <= 10; page++)
        {
            var (document, hasNext) = await ReadPageAsync(client, $"{endpoint}/workflows?per_page=100&page={page}", token);
            using (document)
                workflows.AddRange(ReadItems(document, "workflows").EnumerateArray().Select(item => Text(item, "name")).OfType<string>());
            if (!hasNext)
                break;
        }
        var (recent, _) = await ReadPageAsync(client, $"{endpoint}/runs?per_page=100", token);
        using (recent)
        {
            var runs = ReadItems(recent, "workflow_runs").EnumerateArray().ToArray();
            return (Names(workflows), Names(runs.Select(run => Text(run, "head_branch"))), Names(runs.Select(run => Text(run, "event"))));
        }
    }

    internal static async Task<string[]> ListArtifactNamesAsync(HttpClient client, ArtifactSelection selection, CancellationToken token)
    {
        var endpoint = $"https://api.github.com/repos/{selection.Repository}/actions";
        if (selection.RunFilters.Count == 0 && selection.Workflow is null)
            return await ReadNamesAsync($"{endpoint}/artifacts");
        await foreach (var id in ListRunIdsAsync(client, endpoint, selection, token))
        {
            var names = await ReadNamesAsync(FormattableString.Invariant($"{endpoint}/runs/{id}/artifacts"));
            if (names.Length > 0)
                return names;
        }
        return [];

        async Task<string[]> ReadNamesAsync(string listing)
        {
            var names = new List<string>();
            for (var page = 1; page <= 10; page++)
            {
                var (document, hasNext) = await ReadPageAsync(client, $"{listing}?per_page=100&page={page}", token);
                using (document)
                    names.AddRange(ReadItems(document, "artifacts").EnumerateArray()
                        .Select(item => ReadAvailableArtifact(item)?.Name).OfType<string>());
                if (!hasNext)
                    break;
            }
            return Names(names);
        }
    }

    private static string[] Names(IEnumerable<string?> values) => values.Where(value => !string.IsNullOrWhiteSpace(value))
        .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static async Task<GitHubReleaseSource.Asset> FindArtifactAsync(
        HttpClient client, XElement source, CancellationToken token)
    {
        var selection = ConfigureArtifact(source);
        var endpoint = $"https://api.github.com/repos/{selection.Repository}/actions";
        if (selection.FilterRuns)
            return await FindRunArtifactAsync(client, endpoint, selection, token);

        return await ReadArtifactsAsync(client, $"{endpoint}/artifacts", endpoint, selection.FileName,
            selection.RunFilters.GetValueOrDefault("branch"), token)
            ?? throw new InvalidDataException("No unexpired GitHub artifact matched the name and branch.");
    }

    private static async Task<GitHubReleaseSource.Asset> FindRunArtifactAsync(HttpClient client, string endpoint,
        ArtifactSelection selection, CancellationToken token)
    {
        await foreach (var id in ListRunIdsAsync(client, endpoint, selection, token))
            if (await ReadArtifactsAsync(client, FormattableString.Invariant($"{endpoint}/runs/{id}/artifacts"),
                endpoint, selection.FileName, null, token) is { } artifact)
                return artifact;
        throw new InvalidDataException("No unexpired GitHub artifact matched the name in the workflow runs checked. Narrow the Actions filters if necessary.");
    }

    private static async IAsyncEnumerable<long> ListRunIdsAsync(HttpClient client, string endpoint, ArtifactSelection selection,
        [EnumeratorCancellation] CancellationToken token)
    {
        var filters = string.Concat(selection.RunFilters.Select(pair => $"&{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        var runsEndpoint = selection.Workflow is { } workflow
            ? FormattableString.Invariant($"{endpoint}/workflows/{await FindWorkflowIdAsync(client, endpoint, workflow, token)}/runs")
            : $"{endpoint}/runs";
        var visited = new HashSet<long>();
        for (var page = 1; page <= 10; page++)
        {
            var (document, hasNext) = await ReadPageAsync(client, $"{runsEndpoint}?per_page=10&page={page}{filters}", token);
            using (document)
            {
                foreach (var run in ReadItems(document, "workflow_runs").EnumerateArray())
                {
                    if (TryPositiveNumber(run, "id", out var id) && visited.Add(id))
                        yield return id;
                }
            }
            if (!hasNext)
                break;
        }
    }

    private static async Task<long> FindWorkflowIdAsync(HttpClient client, string endpoint, string name, CancellationToken token)
    {
        long? found = null;
        for (var page = 1; page <= 10; page++)
        {
            var (document, hasNext) = await ReadPageAsync(client, $"{endpoint}/workflows?per_page=100&page={page}", token);
            using (document)
            {
                foreach (var workflow in ReadItems(document, "workflows").EnumerateArray())
                {
                    var path = Text(workflow, "path");
                    if ((Text(workflow, "name") == name || path == name || path?.Split('/').LastOrDefault() == name)
                        && TryPositiveNumber(workflow, "id", out var id))
                    {
                        if (found.HasValue && found != id)
                            throw new InvalidDataException("More than one GitHub workflow matched. Use its workflow filename in the Actions filter.");
                        found = id;
                    }
                }
            }
            if (!hasNext)
                return found ?? throw new InvalidDataException($"No GitHub workflow matched '{name}'.");
        }
        throw new InvalidDataException("GitHub returned too many workflow pages to verify the workflow name.");
    }

    // The picker must not offer an artifact the update check cannot use.
    private static (string Name, long Id, DateTimeOffset Created, long Size)? ReadAvailableArtifact(JsonElement item)
    {
        if (Text(item, "name") is not { } name || !BatchDownload.IsSafeFileName(name + ".zip")
            || !item.TryGetProperty("expired", out var expired) || expired.ValueKind != JsonValueKind.False
            || !TryPositiveNumber(item, "id", out var id)
            || !TryPositiveNumber(item, "size_in_bytes", out var size)
            || !DateTimeOffset.TryParse(Text(item, "created_at"), out var created))
            return null;
        return (name, id, created, size);
    }

    private static async Task<GitHubReleaseSource.Asset?> ReadArtifactsAsync(HttpClient client, string listing,
        string endpoint, string fileName, string? branch, CancellationToken token)
    {
        var name = fileName[..^4];
        var wildcard = name.Contains('*') ? GitHubReleaseSource.Wildcard(name) : null;
        var nameQuery = wildcard is null ? $"name={Uri.EscapeDataString(name)}&" : "";
        GitHubReleaseSource.Asset? newest = null;
        for (var page = 1; page <= 10; page++)
        {
            var (document, hasNext) = await ReadPageAsync(client,
                $"{listing}?{nameQuery}per_page=100&page={page}", token);
            using (document)
            foreach (var item in ReadItems(document, "artifacts").EnumerateArray())
            {
                if (ReadAvailableArtifact(item) is not { } artifact) continue;
                var (actualName, id, created, size) = artifact;
                if (wildcard is null ? actualName != name : !wildcard.IsMatch(actualName))
                    continue;
                if (!string.IsNullOrEmpty(branch)
                    && (!item.TryGetProperty("workflow_run", out var run) || Text(run, "head_branch") != branch))
                    continue;
                if (newest is not null && (created < newest.Modified || created == newest.Modified
                    && id <= long.Parse(newest.Tag, System.Globalization.CultureInfo.InvariantCulture)))
                    continue;
                var digest = Text(item, "digest");
                var sha256 = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                    && digest.Length == 71 && digest.Skip(7).All(char.IsAsciiHexDigit) ? digest[7..] : null;
                var identity = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                newest = new(new Uri($"{endpoint}/artifacts/{identity}/zip"), size, created, "artifact:" + identity,
                    sha256, identity, actualName + ".zip");
            }
            if (!hasNext)
                return newest;
        }
        throw new InvalidDataException("GitHub returned too many artifact pages. Use a more specific artifact name.");
    }

    private static async Task<(JsonDocument Document, bool HasNext)> ReadPageAsync(HttpClient client, string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
        {
            // The picker displays this message directly. Do not echo a server-supplied
            // reason phrase, response body or URL containing the user's filters.
            var hint = response.StatusCode == HttpStatusCode.NotFound
                ? " Check the repository and GitHub token permissions."
                : DownloadRequest.ApiHint(response);
            var message = $"GitHub Actions API returned HTTP {(int)response.StatusCode}." + hint;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                throw new InvalidDataException(message);
            throw new HttpRequestException(message, null, response.StatusCode);
        }
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, token);
        return (ReadJson(await response.Content.ReadAsByteArrayAsync(token)),
            response.Headers.TryGetValues("Link", out var links) && links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal)));
    }

    private static JsonElement ReadItems(JsonDocument document, string key) =>
        document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(key, out var items)
            && items.ValueKind == JsonValueKind.Array ? items
            : throw new InvalidDataException("GitHub returned an invalid Actions response.");

    private static bool TryPositiveNumber(JsonElement item, string key, out long value)
    {
        value = 0;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var field)
            && field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out value) && value > 0;
    }

    private static JsonDocument ReadJson(byte[] data)
    {
        try { return JsonDocument.Parse(data); }
        catch (JsonException error) { throw new InvalidDataException("GitHub returned an invalid artifact list.", error); }
    }

    private static string? Text(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex("""\G\s*([a-zA-Z_]+):(?:"([^"]+)"|([^\s"]+))(?=\s|\z)""")]
    private static partial Regex ActionsFilter();

    [GeneratedRegex(@"\A/repos/[A-Za-z0-9-]+/[A-Za-z0-9_.-]+/actions/(?:artifacts(?:/[0-9]+/zip)?|runs(?:/[0-9]+/artifacts)?|workflows(?:/[0-9]+/runs)?)\z")]
    private static partial Regex ArtifactEndpoint();

    internal sealed class ArtifactAuthorization(HttpMessageHandler transport, string repository, string fileName) : DelegatingHandler(transport)
    {
        private sealed record Scope(string Repository, string FileName);
        private volatile Scope scope = new(repository, fileName);
        internal void SetSelection(ArtifactSelection selection) => scope = new(selection.Repository, selection.FileName);
        // Batch planning resolves the artifact in a different client. Reuse only a
        // validated API zip URL and its matching planned artifact identity, not a
        // script-provided or redirected URL.
        internal void SetPlannedSelection(Uri uri, FileMetadata? metadata)
        {
            if (uri is not { Scheme: "https", Host: "api.github.com", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
                || !ArtifactEndpoint().IsMatch(uri.AbsolutePath) || !uri.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal)) return;
            var parts = uri.AbsolutePath.Split('/');
            if (metadata?.GitHubAsset != "artifact:" + parts[^2] || metadata?.FileName is not { } name || !BatchDownload.IsSafeFileName(name)) return;
            scope = new(parts[2] + "/" + parts[3], name);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var current = scope;
            if (current.Repository.Length == 0 || request.RequestUri is not { Scheme: "https", Host: "api.github.com", IsDefaultPort: true, UserInfo.Length: 0 } uri
                || !uri.AbsolutePath.StartsWith($"/repos/{current.Repository}/actions/", StringComparison.OrdinalIgnoreCase)
                || !ArtifactEndpoint().IsMatch(uri.AbsolutePath) || request.Method != HttpMethod.Get)
                return await base.SendAsync(request, token);

            var download = uri.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal);
            foreach (var key in GitHubReleaseSource.Tokens().Where(key => key.Length > 0).Append(""))
            {
                using var attempt = new HttpRequestMessage(request.Method, uri)
                {
                    Version = request.Version,
                    VersionPolicy = request.VersionPolicy,
                };
                foreach (var header in request.Headers)
                    attempt.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (attempt.Headers.Accept.Count == 0)
                    attempt.Headers.Accept.ParseAdd("application/vnd.github+json");
                attempt.Headers.Authorization = key.Length == 0 ? null : new AuthenticationHeaderValue("Bearer", key);
                var response = await base.SendAsync(attempt, token);
                if (key.Length > 0 && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    response.Dispose();
                    continue;
                }
                if (download)
                {
                    // The transport follows GitHub's redirect and strips Authorization. Keep the signed URL out of job state.
                    response.RequestMessage = request;
                    if (response.IsSuccessStatusCode && !current.FileName.Contains('*'))
                        response.Content.Headers.ContentDisposition = new("attachment") { FileNameStar = current.FileName };
                }
                return response;
            }
            throw new InvalidOperationException("An anonymous artifact request should always have been attempted.");
        }
    }
}
