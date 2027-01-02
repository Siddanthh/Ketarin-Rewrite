using System.Net;
using System.Security.Cryptography;
using System.Xml.Linq;

internal static class DotNetFallbackFixture
{
    private const string Primary = "https://builds.dotnet.microsoft.com/dotnet/";
    private const string Alternate = "https://dotnetcli.blob.core.windows.net/dotnet/";
    private const string Package = "Runtime/96.0.1/dotnet-runtime-96.0.1-win-x64.exe";
    private const string Feed = "release-metadata/96.0/releases.json";

    private sealed class Handler : HttpMessageHandler
    {
        internal readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var address = request.RequestUri!.AbsoluteUri;
            Requests.Add(address);
            if (address == Primary + Feed) throw new HttpRequestException(HttpRequestError.NameResolutionError);
            if (address != Alternate + Feed) throw new Exception("Unexpected feed URL.");
            var hash = Convert.ToHexString(SHA512.HashData("good"u8));
            var data = $$$"""
                {"latest-runtime":"96.0.1","releases":[{"runtime":{"version":"96.0.1","files":[
                  {"name":"dotnet-runtime-win-x64.exe","rid":"win-x64","url":"{{{Primary + Package}}}","hash":"{{{hash}}}"}
                ]}}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data) });
        }
    }

    internal static async Task Run()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var job = XElement.Parse("""
            <ApplicationJob><SourceType>DotNetRelease</SourceType><DotNetRelease>
              <Channel>96.0</Channel><Product>runtime</Product><Architecture>x64</Architecture><Format>exe</Format>
            </DotNetRelease></ApplicationJob>
            """);
        var logs = new List<string>();
        var resolver = new JobVariables(client, job, logs.Add);
        var url = await resolver.ResolveDownloadAsync(default);
        if (url.AbsoluteUri != Alternate + Package || !handler.Requests.SequenceEqual(new[] { Primary + Feed, Alternate + Feed })
            || !logs.Any(line => line.Contains(url.Host)) || resolver.SourceChecksum?.Algorithm != HashAlgorithmName.SHA512)
            throw new Exception(".NET feed fallback lost its package, checksum or diagnostic.");

        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "runtime.exe");
            job.SetElementValue("TargetPath", path);
            await File.WriteAllTextAsync(path, "good");
            var plan = await TargetPathPreview.PlanAsync(job, null, default, logs.Add, forDownload: true);
            if (plan.Url != url || plan.Metadata?.SourceChecksum != resolver.SourceChecksum
                || (await FileUpdateCheck.CheckAsync(job, default, logs.Add)).Comparison != 0)
                throw new Exception("Cached .NET fallback failed to verify the existing package.");
            using var server = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            server.Start();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            var transfer = DirectDownload.RunAsync(job, path, false, token, logs.Add,
                new Uri($"http://{server.LocalEndpoint}/runtime.exe"), force: true, plannedMetadata: plan.Metadata);
            using var peer = await server.AcceptTcpClientAsync(token);
            var stream = peer.GetStream();
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/octet-stream\r\nContent-Length: 4\r\n\r\nevil"u8.ToArray(), token);
            peer.Close();
            try { await transfer; throw new Exception("Accepted corrupt .NET package."); }
            catch (InvalidDataException error) when (error.Message.Contains("checksum mismatch")) { }
            if (await File.ReadAllTextAsync(path) != "good") throw new Exception("Damaged existing installer.");
            await File.WriteAllTextAsync(path, "evil");
            if ((await FileUpdateCheck.CheckAsync(job, default, logs.Add)).Comparison != 1)
                throw new Exception("Same-length .NET package corruption went undetected.");
        }
        finally { folder.Delete(true); }

        var requests = new List<Uri>();
        Task<Uri> Send(Uri address)
        {
            requests.Add(address);
            if (address.AbsoluteUri != Alternate + Package) throw new HttpRequestException(HttpRequestError.ConnectionError);
            return Task.FromResult(address);
        }
        var primary = new Uri(Primary + Package);
        if (await DotNetReleaseSource.WithFallbackAsync(primary, Send, default, logs.Add) != url
            || !requests.SequenceEqual(new[] { primary, url }))
            throw new Exception("Installer-only failure did not retry the same package.");
        foreach (var address in new[] { Primary + Package + "?sig=test", "https://example.org/dotnet/file.exe",
            "https://builds.dotnet.microsoft.com/other/file.exe" })
        {
            requests.Clear();
            try { await DotNetReleaseSource.WithFallbackAsync(new Uri(address), Send, default, logs.Add); }
            catch (HttpRequestException) when (requests.Count == 1) { continue; }
            throw new Exception("Retried an ineligible .NET URL.");
        }
        foreach (var path in new[] { Feed, Package })
        {
            var calls = 0;
            var result = await DotNetReleaseSource.WithFallbackAsync(new Uri(Primary + path), address =>
            {
                calls++;
                if (address.Host == primary.Host) throw new HttpRequestException(HttpRequestError.SecureConnectionError);
                return Task.FromResult(address);
            }, default, logs.Add);
            if (calls != 2 || result.AbsoluteUri != Alternate + path || !logs.Last().Contains("TLS"))
                throw new Exception("TLS failure did not switch to the approved HTTPS host.");
        }
        int attempts = 0;
        try
        {
            await DotNetReleaseSource.WithFallbackAsync<Uri>(primary, _ =>
            {
                attempts++;
                throw new HttpRequestException(HttpRequestError.SecureConnectionError);
            }, default, logs.Add);
            throw new Exception("Ignored a second TLS failure.");
        }
        catch (HttpRequestException) when (attempts == 2) { }
        using var stop = new CancellationTokenSource();
        try
        {
            await DotNetReleaseSource.WithFallbackAsync<Uri>(primary, address =>
            {
                if (address != primary) throw new Exception("Retried after cancellation.");
                stop.Cancel();
                throw new HttpRequestException();
            }, stop.Token, logs.Add);
        }
        catch (HttpRequestException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("PASS: .NET feed and installer fallback, cached Check and Update plan, SHA-512 and cancellation.");
    }
}
