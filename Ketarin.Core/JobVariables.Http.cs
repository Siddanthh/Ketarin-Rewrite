using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables
{
    internal static Func<Uri, int, TimeSpan, CancellationToken, Task<string>>? BrowserPageReader { get; set; }

    internal async Task<string> ReadBrowserPageAsync(HttpRequestMessage request, int delay, CancellationToken token)
    {
        if (request.RequestUri is { } address && FileTransferHandler.Supports(address)) throw new InvalidDataException("WebView2 supports HTTP(S) pages only.");
        if (request.Method != HttpMethod.Get) throw new InvalidDataException("Browser retrieval currently supports GET only.");
        var reader = BrowserPageReader ?? throw new InvalidOperationException("Browser retrieval is unavailable outside Ketarin Desktop.");
        return NormalizePage(await reader(request.RequestUri!, delay, client.Timeout, token));
    }
    internal static bool UseBrowserForJob(XElement job) => (bool?)job.Element("UseWebView2") == true;
    internal static bool UseBrowserForVariable(XElement job, XElement variable, string name) => (bool?)variable.Element("UseBrowser") ?? (UseBrowserForJob(job) && name == "url");
    internal static int BrowserDelay(XElement variable) => Math.Clamp((int?)variable.Element("BrowserDelay") ?? 0, 0, 60);

    public static HttpClient CreateClient(XElement job, System.Net.CookieContainer? cookies = null) =>
        CreateClientCore(job, cookies, null);

    internal static HttpClient CreateArtifactPickerClient(XElement job, GitHubAdditionalSources.ArtifactSelection selection) =>
        CreateClientCore(job, null, selection);

    private static HttpClient CreateClientCore(XElement job, System.Net.CookieContainer? cookies,
        GitHubAdditionalSources.ArtifactSelection? artifactSelection)
    {
        var configuredTimeout = Environment.GetEnvironmentVariable("KETARIN_HTTP_TIMEOUT_SECONDS");
        var settings = DownloadOptions.ForJob(job);
        var seconds = DownloadOptions.Read(settings, "ConnectionTimeout", 100, 1, 3600);
        if (configuredTimeout is not null
            && (!int.TryParse(configuredTimeout, out seconds) || seconds is < 1 or > 3600))
        {
            throw new InvalidDataException("KETARIN_HTTP_TIMEOUT_SECONDS must be between 1 and 3600.");
        }

        var handler = new SocketsHttpHandler
        {
            // FileTransferHandler follows redirects so an HTTP(S) endpoint may hand off to FTP/FTPS.
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectCallback = StaggeredConnect.ConnectAsync,
            CookieContainer = cookies ?? new System.Net.CookieContainer(),
            Proxy = job.Document?.Annotation<WorkspaceProxy>()?.Proxy,
        };
        var transport = ArtifactTransport(new HttpxHandler(handler), job, artifactSelection);
        var client = new JobHttpClient(new FileTransferHandler(transport, seconds),
            DownloadOptions.ReadFlag(settings, "DetailedNetworkLogging", false))
            { Timeout = TimeSpan.FromSeconds(seconds) };
        try
        {
            var userAgent = (string?)job.Element("UserAgent");
            if (!string.IsNullOrEmpty(userAgent) && Placeholder.IsMatch(userAgent))
            {
                // Resolving headers may not trigger a request that itself needs the header.
                var variables = new JobVariables(client, job, _ => { }, cachedOnly: true);
                userAgent = variables.ExpandAsync(userAgent, CancellationToken.None, keepUnknown: true).GetAwaiter().GetResult();
                if (Placeholder.IsMatch(userAgent))
                    userAgent = null;
            }
            if (string.IsNullOrWhiteSpace(userAgent))
                userAgent = (string?)settings?.Element("DefaultUserAgent");
            if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd(
                    string.IsNullOrWhiteSpace(userAgent) ? "Ketarin-Rewrite/0.1" : userAgent))
                throw new InvalidDataException("The job has an invalid User-Agent.");
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static HttpMessageHandler ArtifactTransport(HttpMessageHandler transport, XElement job,
        GitHubAdditionalSources.ArtifactSelection? selection)
    {
        try
        {
            if (selection is null)
            {
                if (BackupFile.SourceType(job) != GitHubAdditionalSources.Artifacts
                    || job.Element(GitHubAdditionalSources.Artifacts) is not { } source)
                    return transport;
                selection = GitHubAdditionalSources.ConfigureArtifact(source);
            }
            return new GitHubAdditionalSources.ArtifactAuthorization(transport, selection.Repository, selection.FileName);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    internal async Task<Uri?> ResolveRefererAsync(Uri destination, CancellationToken token)
    {
        var template = (string?)job.Element("HttpReferer");
        if (string.IsNullOrWhiteSpace(template))
        {
            var host = destination.IdnHost.TrimEnd('.');
            if (destination.Scheme is not ("http" or "https")
                || host.Equals("sourceforge.net", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".sourceforge.net", StringComparison.OrdinalIgnoreCase))
                return null;
            var first = job.Element("Variables")?.Elements("item").FirstOrDefault();
            if (!Uri.TryCreate((string?)first?.Element("value")?.Element("UrlVariable")?.Element("Url"),
                    UriKind.Absolute, out var source) || source.Scheme is not ("http" or "https") || source.UserInfo.Length != 0)
                return null;
            // An automatically inferred Referer must not disclose query values to a different origin,
            // or send the address of an HTTPS page over an insecure connection. An explicitly
            // configured Referer remains under the user's control.
            if (source.Scheme == "https" && destination.Scheme == "http") return null;
            var sameOrigin = source.Scheme == destination.Scheme && source.IdnHost == destination.IdnHost && source.Port == destination.Port;
            var inferred = new UriBuilder(source) { Fragment = "" };
            if (!sameOrigin) inferred.Query = "";
            return inferred.Uri;
        }
        var value = await ExpandAsync(template, token, keepUnknown: true);
        if (Placeholder.IsMatch(value))
        {
            writeLog("Omitted the HTTP Referer because it contains an undefined variable.");
            return null;
        }
        var referer = ParseHttpUrl(value, "HTTP Referer");
        return referer.Scheme is "http" or "https" ? referer
            : throw new InvalidDataException("The job has an invalid HTTP Referer scheme.");
    }

    private async Task<HttpResponseMessage> FetchVariablePageAsync(Uri uri, (string Name, string Value)[] postFields,
        CancellationToken token)
    {
        if (postFields.Length == 0)
            return await DownloadRequest.SendAsync(client, () => new HttpRequestMessage(HttpMethod.Get, uri),
                DownloadOptions.Retries(DownloadOptions.ForJob(job)), token, writeLog, "variable page",
                HttpCompletionOption.ResponseContentRead);
        using var request = await CreateVariableRequestAsync(uri, postFields, token);
        return await client.SendAsync(request, token);
    }

    private async Task<HttpRequestMessage> CreateVariableRequestAsync(Uri uri, (string Name, string Value)[] fields, CancellationToken token)
    {
        if (fields.Length == 0)
            return new HttpRequestMessage(HttpMethod.Get, uri);
        var expanded = new List<KeyValuePair<string, string>>(fields.Length);
        foreach (var (name, value) in fields)
            expanded.Add(new(await ExpandAsync(name, token), await ExpandAsync(value, token)));
        return new HttpRequestMessage(HttpMethod.Post, uri) { Content = new FormUrlEncodedContent(expanded) };
    }

    internal async Task<string> ReadPreviewPageAsync(HttpRequestMessage request, CancellationToken token)
    {
        var url = request.RequestUri!;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        DownloadRequest.EnsureSuccess(response, url);
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, token);
        return NormalizePage(await response.Content.ReadAsStringAsync(token));
    }

    private static string NormalizePage(string page) => page.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal async Task<HttpRequestMessage> CreatePreviewRequestAsync(string url, string? postData, CancellationToken token)
    {
        var uri = ParseVariableUrl(await ExpandAsync(url, token), "Variable source");
        return await CreateVariableRequestAsync(uri, ParsePostFields(postData), token);
    }

    internal static (string Name, string Value)[] ParsePostFields(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return [];
        var fields = new List<(string, string)>();
        foreach (var part in input.Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2)
                continue;
            fields.Add((System.Web.HttpUtility.UrlDecode(pair[0]), System.Web.HttpUtility.UrlDecode(pair[1])));
        }

        return fields.ToArray();
    }

    private static Uri ParseVariableUrl(string value, string label)
    {
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && FileTransferHandler.Supports(uri) && !Placeholder.IsMatch(value))
            return TransferUri.Parse(uri, allowDirectory: true);
        return ParseHttpUrl(value, label);
    }
    private static Uri ParseHttpUrl(string value, string label)
    {
        value = value.Trim();
        if (value.Contains('{') || value.Contains('}')
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http" or "httpx" or "httpsx") || uri.UserInfo.Length != 0)
        {
            throw new InvalidDataException($"{label} needs an HTTP(S) URL with supported variable syntax.");
        }

        return uri;
    }
}
