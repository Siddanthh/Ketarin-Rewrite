#nullable enable
using System.Net;
using System.Xml.Linq;

internal static class SecurityAuditTests
{
    internal static async Task RunAsync()
    {
        using var client = new JobHttpClient(new LargeResponseFixture(), false);
        if (client.MaxResponseContentBufferSize != 32 * 1024 * 1024) throw new Exception("Buffered response limit missing.");
        var url = new Uri("https://example.invalid/large");
        try
        {
            using var response = await client.GetAsync(url);
            throw new Exception("Oversized buffered response accepted.");
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded) { }
        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            if (response.Content.Headers.ContentLength != JobHttpClient.MaxBufferedResponseBytes + 1L)
                throw new Exception("Streaming response was limited or changed.");
        var job = XElement.Parse("""
            <ApplicationJob><Variables><item><key><string>version</string></key><value><UrlVariable>
            <Url>https://source.invalid/releases?session=fixture#fragment</Url>
            </UrlVariable></value></item></Variables></ApplicationJob>
            """);
        var variables = new JobVariables(client, job);
        var same = await variables.ResolveRefererAsync(new Uri("https://source.invalid/file.zip"), default);
        var different = await variables.ResolveRefererAsync(new Uri("https://cdn.invalid/file.zip"), default);
        var differentPort = await variables.ResolveRefererAsync(new Uri("https://source.invalid:444/file.zip"), default);
        var insecure = await variables.ResolveRefererAsync(new Uri("http://source.invalid/file.zip"), default);
        if (same?.AbsoluteUri != "https://source.invalid/releases?session=fixture" || different?.AbsoluteUri != "https://source.invalid/releases"
            || differentPort?.AbsoluteUri != "https://source.invalid/releases" || insecure is not null)
            throw new Exception("Inferred Referer privacy policy mismatch.");
        job.SetElementValue("HttpReferer", "https://source.invalid/releases?required=fixture");
        var explicitValue = await variables.ResolveRefererAsync(new Uri("https://cdn.invalid/file.zip"), default);
        if (explicitValue?.AbsoluteUri != "https://source.invalid/releases?required=fixture") throw new Exception("Explicit Referer was altered.");
        Console.WriteLine("PASS: buffered response ceiling, streaming exemption, and inferred Referer privacy.");
    }

    private sealed class LargeResponseFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent([]) };
            // A declared oversize triggers the limit without allocating a large fixture.
            response.Content.Headers.ContentLength = JobHttpClient.MaxBufferedResponseBytes + 1L;
            return Task.FromResult(response);
        }
    }
}
