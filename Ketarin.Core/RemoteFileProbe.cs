using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;


internal static class RemoteFileProbe
{
    internal static Func<Uri, TimeSpan, CancellationToken, Task<HttpResponseMessage>>? BrowserProbe { get; set; }
    private sealed class FeedResponse : HttpResponseMessage;
    private sealed class UnknownLengthContent : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => Task.CompletedTask;
    }

    internal static Task<(Uri Url, HttpResponseMessage Response)> ResolveConfiguredPackageAsync(
        HttpClient client, XElement job, JobVariables variables, Uri url, Uri? referer, CancellationToken token,
        Action<string>? log, int retries)
    {
        if (MegaTransfer.IsMega(url)) return ResolveMegaPackageAsync(client, url, token, job, variables);
        if (variables.ReleaseAsset is { } asset)
            return Task.FromResult((url, (HttpResponseMessage)CreateGitHubResponse(asset)));
        if (variables.SourceChecksum is not null)
            return Task.FromResult((url, (HttpResponseMessage)new FeedResponse()));
        if (JobVariables.UseBrowserForJob(job)) return ResolveBrowserPackageAsync(client, url, token);
        return ResolvePackageAsync(client, job, url, referer, token, log, retries);
    }

    private static async Task<(Uri, HttpResponseMessage)> ResolveMegaPackageAsync(HttpClient client, Uri url, CancellationToken token, XElement? job = null, JobVariables? variables = null)
    {
        async Task<string?> Hint()
        {
            if (job is null || string.IsNullOrWhiteSpace((string?)job.Element("TargetPath"))) return null;
            variables ??= new JobVariables(client, job, forUpdate: true);
            string path;
            try { path = await variables.ExpandAsync(Environment.ExpandEnvironmentVariables((string)job.Element("TargetPath")!), token); }
            catch (InvalidDataException) { return null; }
            if (string.IsNullOrWhiteSpace(path) || path.Contains('{') || path.Contains('}') || Path.EndsInDirectorySeparator(path)) return null;
            path = Path.GetFullPath(DriveMappings.Apply(job, path), AppContext.BaseDirectory);
            return Directory.Exists(path) ? null : Path.GetFileName(path);
        }
        var name = await MegaTransfer.FileNameAsync(url, client.Timeout, token, Hint);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent() };
        response.Content.Headers.ContentDisposition = new("attachment") { FileNameStar = name };
        return (url, response);
    }
    private static async Task<(Uri, HttpResponseMessage)> ResolveBrowserPackageAsync(HttpClient client, Uri url, CancellationToken token)
    {
        var probe = BrowserProbe ?? throw new InvalidOperationException("Browser metadata requires Ketarin Desktop.");
        var response = await probe(url, client.Timeout, token);
        return (response.RequestMessage?.RequestUri ?? url, response);
    }

    private static GitHubReleaseSource.AssetResponse CreateGitHubResponse(GitHubReleaseSource.Asset asset)
    {
        var response = new GitHubReleaseSource.AssetResponse(asset) { Content = asset.Size.HasValue ? new ByteArrayContent([]) : new UnknownLengthContent() };
        response.Content.Headers.ContentLength = asset.Size;
        response.Content.Headers.LastModified = asset.Modified;
        if (asset.FileName is { } name)
            response.Content.Headers.ContentDisposition = new("attachment") { FileNameStar = name };
        return response;
    }
    internal static async Task<(Uri Url, HttpResponseMessage Response)> ResolvePackageAsync(
        HttpClient client, XElement job, Uri url, Uri? referer, CancellationToken token, Action<string>? log, int retries)
    {
        if (MegaTransfer.IsMega(url)) return await ResolveMegaPackageAsync(client, url, token, job);
        if (GitHubReleaseSource.Enabled(job) && GitHubReleaseSource.TryParse(url, out _, out _, out _, out _))
        {
            if (await GitHubReleaseSource.FindAsync(client, url, token, log) is { } asset)
            {
                GitHubReleaseSource.ObserveRepository(job, url, asset.Download, log);
                return (asset.Download, CreateGitHubResponse(asset));
            }
            log?.Invoke("GitHub Releases API metadata unavailable. Using the regular download URL.");
        }
        else if (GitHubReleaseSource.Enabled(job))
            log?.Invoke("The resolved URL is not a supported GitHub release asset. Using regular metadata.");
        var visited = new HashSet<Uri>();
        while (visited.Count < 8 && visited.Add(url))
        {
            var response = await RequestAsync(client, url, referer, token, log, retries);
            if (!response.IsSuccessStatusCode || !PadImport.IsDownloadDocument(response.Content))
                return (url, response);

            try
            {
                HttpRequestMessage Create()
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Referrer = referer;
                    return request;
                }
                using var document = await DownloadRequest.SendAsync(client, Create, retries, token, log, "PAD document");
                if (!document.IsSuccessStatusCode
                    || (await PadImport.InspectDownloadAsync(document.Content, client.Timeout, token)).Package is not { } pad)
                    return (url, response);

                job.SetElementValue("CachedPadFileVersion", pad.Version);
                log?.Invoke($"Resolved a PAD download on {pad.Url.Host}.");
                url = pad.Url;
            }
            catch
            {
                response.Dispose();
                throw;
            }
            response.Dispose();
        }
        throw new InvalidDataException("The PAD documents point to a download loop or too many nested documents.");
    }

    internal static async Task<HttpResponseMessage> RequestAsync(
        HttpClient client, Uri url, Uri? referer, CancellationToken token, Action<string>? log, int retries)
    {
        if (MegaTransfer.IsMega(url)) return (await ResolveMegaPackageAsync(client, url, token)).Item2;
        HttpRequestMessage Create(HttpMethod method)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Referrer = referer;
            return request;
        }

        if (FileTransferHandler.Supports(url))
        {
            return await DownloadRequest.SendAsync(client, () => Create(HttpMethod.Head), retries, token, log, "metadata");
        }
        var response = await DownloadRequest.SendAsync(client, () => Create(HttpMethod.Head), retries, token, log, "metadata");
        if (response.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
            return response;

        response.Dispose();
        log?.Invoke("Server rejected HEAD. Trying a one-byte range request.");
        HttpRequestMessage CreateRange()
        {
            var range = Create(HttpMethod.Get);
            range.Headers.Range = new RangeHeaderValue(0, 0);
            return range;
        }
        response = await DownloadRequest.SendAsync(client, CreateRange, retries, token, log, "metadata");
        if (response.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented
            or HttpStatusCode.RequestedRangeNotSatisfiable))
            return response;

        response.Dispose();
        log?.Invoke("Server rejected the range request. Reading metadata from an ordinary GET.");
        return await DownloadRequest.SendAsync(client, () => Create(HttpMethod.Get), retries, token, log, "metadata");
    }

    internal static long? GetFileSize(HttpResponseMessage response) => response is FeedResponse ? null : response.StatusCode == HttpStatusCode.PartialContent
        ? response.Content.Headers.ContentRange?.Length
        : response.Content.Headers.ContentLength;

    internal static void RejectHtmlPackage(HttpResponseMessage response, XElement? settings)
    {
        // Some download servers label large packages as HTML. Legacy Ketarin accepts those.
        if (DownloadOptions.ReadFlag(settings, "AvoidDownloadingNonBinaryFiles", fallback: true)
            && GetFileSize(response) is null or < 500_000
            && string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The server returned an HTML page instead of a package. The existing file was preserved.");
    }

    internal static void ValidatePackage(HttpResponseMessage response, XElement? settings)
    {
        RejectHtmlPackage(response, settings);
        if (GetFileSize(response) == 0)
            throw new InvalidDataException("The source package is empty. The existing file was preserved.");
    }
}


