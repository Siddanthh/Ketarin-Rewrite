using System.Net;

internal sealed class JobHttpClient : HttpClient
{
    internal const int MaxBufferedResponseBytes = 32 * 1024 * 1024;

    internal JobHttpClient(HttpMessageHandler handler, bool detailedNetworkLogging) : base(handler)
    {
        DetailedNetworkLogging = detailedNetworkLogging;
        // Bound text/metadata requests that buffer the entire response. Package downloads
        // use ResponseHeadersRead and stream the body, so large installers remain supported.
        MaxResponseContentBufferSize = MaxBufferedResponseBytes;
    }

    internal bool DetailedNetworkLogging { get; }
}

internal static class DownloadRequest
{
    internal static void EnsureSuccess(HttpResponseMessage response, Uri requestedUrl)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = response.ReasonPhrase ?? response.StatusCode.ToString();
        throw new HttpRequestException($"HTTP {(int)response.StatusCode} ({message}) ({SafeDisplayUrl(requestedUrl)}).",
            null, response.StatusCode);
    }

    // Keep ordinary URL diagnostics, but never display URI userinfo, fragments,
    // or queries with common credential/signature parameter names.
    internal static string SafeDisplayUrl(Uri uri)
    {
        var address = new UriBuilder(uri) { UserName = "", Password = "", Fragment = "" };
        var query = uri.Query.TrimStart('?');
        if (query.Split(['&', ';']).Any(part =>
            System.Text.RegularExpressions.Regex.IsMatch(WebUtility.UrlDecode(part.Split('=', 2)[0]),
                "auth|token|key|secret|sig|password|credential|session|cookie|header|code|jwt|ticket|policy|passphrase",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
            address.Query = "";
        return address.Uri.AbsoluteUri;
    }

    internal static bool CanRetryBody(Exception error) => error is HttpIOException
        { HttpRequestError: HttpRequestError.ResponseEnded or HttpRequestError.ConnectionError }
        || error is HttpRequestException { InnerException: OperationCanceledException };

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, Func<HttpRequestMessage> createRequest, int retryCount, CancellationToken cancellationToken,
        Action<string>? log, string purpose, HttpCompletionOption completion = HttpCompletionOption.ResponseHeadersRead)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                using var request = createRequest();
                var requestedHost = request.RequestUri?.IdnHost;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                using var redirectTiming = (purpose is "metadata" or "download") && log is not null && requestedHost is not null
                    ? new HttpRedirectTiming(requestedHost, timer, client is not JobHttpClient jobClient || jobClient.DetailedNetworkLogging) : null;
                HttpResponseMessage response;
                try
                {
                    response = await client.SendAsync(request, completion, cancellationToken);
                    var elapsed = timer.Elapsed;
                    if (purpose == "download" || elapsed >= TimeSpan.FromSeconds(2))
                    {
                        var finalHost = response.RequestMessage?.RequestUri?.IdnHost ?? requestedHost;
                        var host = finalHost == requestedHost ? finalHost : $"{requestedHost} \u2192 {finalHost}";
                        var hops = redirectTiming?.Describe(elapsed);
                        var phases = hops is null ? "" : $" Hops: {hops}.";
                        log?.Invoke($"{purpose} {request.Method} on {host} took {elapsed.TotalSeconds:F1}s (HTTP/{response.Version} {(int)response.StatusCode}).{phases}");
                        if (redirectTiming?.Detailed == true) log?.Invoke($"Network timing: {redirectTiming.DescribeNetwork()}");
                    }
                }
                catch (OperationCanceledException error) when (attempt <= retryCount
                    && !cancellationToken.IsCancellationRequested && error.InnerException is TimeoutException)
                {
                    log?.Invoke($"Response timed out. Retrying {purpose} request ({attempt + 1}/{retryCount + 1}).");
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    continue;
                }
                catch (HttpRequestException error) when (attempt <= retryCount && !cancellationToken.IsCancellationRequested
                    && (error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded
                        || error.InnerException is HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded }))
                {
                    log?.Invoke($"Connection interrupted. Retrying {purpose} request ({attempt + 1}/{retryCount + 1}).");
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                    continue;
                }
                var retryAfter = response.Headers.RetryAfter;
                var delay = retryAfter?.Delta ?? (retryAfter?.Date is { } date
                    ? date - DateTimeOffset.UtcNow
                    : TimeSpan.FromSeconds(attempt));
                if (attempt > retryCount || delay > TimeSpan.FromSeconds(10)
                    || response.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout or HttpStatusCode.TooManyRequests))
                {
                    return response;
                }

                log?.Invoke($"HTTP {(int)response.StatusCode}. Retrying {purpose} request ({attempt + 1}/{retryCount + 1}).");
                response.Dispose();
                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, cancellationToken);
            }
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException(
                $"No {purpose} response within {client.Timeout.TotalSeconds:g} seconds.", error);
        }
    }
}
