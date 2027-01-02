#nullable enable
using System.Net;
using System.Text.Json;
using Ketarin;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
var old = ReleaseVersion.Parse("1.0.0-rc.99");
var next = ReleaseVersion.Parse("v1.0.0-rc.100");
var stable = ReleaseVersion.Parse("1.0.0");
Check(next.CompareTo(old) > 0 && stable.CompareTo(next) > 0 && ReleaseVersion.Parse("1.10.0").CompareTo(ReleaseVersion.Parse("1.9.9")) > 0, "Numeric ordering");
var date = new DateTimeOffset(2028, 1, 31, 0, 0, 0, TimeSpan.Zero);
foreach (var (frequency, due) in new[] { (0, date.AddDays(1)), (1, date.AddDays(7)), (2, date.AddDays(29)) })
    Check(ApplicationUpdates.Due(null, date, frequency) && !ApplicationUpdates.Due(date, due.AddTicks(-1), frequency)
        && ApplicationUpdates.Due(date, due, frequency), "Schedule");

object Row(string tag, bool preview = false, bool draft = false, bool published = true) =>
    new { tag_name = tag, prerelease = preview, draft, published_at = published ? date.ToString("O") : null, body = "Notes" };
var page = JsonSerializer.Serialize(new[] { Row("v1.0.0-rc.100", true), Row("v1.0.0-rc.99", true),
    Row("v0.9.0"), Row("v2.0.0", draft: true), Row("v3.0.0", published: false), Row("v9.0.0-dev"), Row("nightly") });
HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
async Task<ApplicationRelease?> Read(bool rc, params HttpResponseMessage[] responses)
{
    using var client = new HttpClient(new Fake(responses));
    return await ApplicationUpdates.LatestAsync(client, rc, default);
}
var timing = new List<string>();
ApplicationRelease? release;
using (var timed = new HttpClient(new Fake([Json(page)])))
    release = await ApplicationUpdates.LatestAsync(timed, true, default, timing.Add);
Check(timing.Count == 2 && timing[0].Contains("GitHub Releases API page 1") &&
    timing[1].Contains("parsed and compared 7 releases") && timing.All(line => !line.Contains("Notes")), "Update timing");
Check(release is { Tag: "v1.0.0-rc.100", Notes: "Notes" } && (await Read(false, Json(page)))?.Tag == "v0.9.0", "Channels");
Check(!ApplicationUpdates.Offer(release, stable, null, true) && !ApplicationUpdates.Offer(release, next, null, true)
    && !ApplicationUpdates.Offer(release, old, release!.Tag, false) && ApplicationUpdates.Offer(release, old, release.Tag, true), "Skip and downgrade");
Check((await Read(true, Json(JsonSerializer.Serialize(Enumerable.Repeat(Row("v1.0.0-rc.100", true), 100))),
    Json(JsonSerializer.Serialize(new[] { Row("v1.0.0") }))))?.Tag == "v1.0.0", "Pagination and stable promotion");
HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) } };
Check(await Read(false, Redirect("?page=1"), Json("[]")) is null, "Local redirect");
foreach (var responses in new HttpResponseMessage[][] { [], [new(HttpStatusCode.TooManyRequests)],
    [Json("{")], [Json("[{}]")], [Redirect("https://example.com/"), Json(page)] })
{
    try { await Read(true, responses); }
    catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { continue; }
    throw new Exception("Invalid response accepted");
}
const string tag = "v1.0.0-rc.88";
var source = ReleaseAssetUrls.Official(tag, false);
Check(source.AbsolutePath == "/Siddanthh/Ketarin-Rewrite/releases/download/v1.0.0-rc.88/Ketarin-Windows-x64-1.0.0-rc.88.zip", "Official ZIP");
Check(ReleaseAssetUrls.Official(tag, true).AbsolutePath.EndsWith("/SHA256SUMS.txt"), "Checksum asset");
const string cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/123/abc-123?sig=fixture";
using (var delivery = ReleaseAssetUrls.Delivery(tag, false, source, new Uri(cdn)))
    Check(!delivery.Headers.Any() && delivery.RequestUri!.OriginalString == cdn, "Fresh delivery request");
foreach (var invalid in new[] { cdn.Replace("https:", "http:"), cdn.Replace(".com/", ".com.evil/"),
    cdn.Replace("https://", "https://user@"), cdn.Replace("/123/", "/../123/"), cdn + "#fragment", "/relative" })
{
    try { using var bad = ReleaseAssetUrls.Delivery(tag, false, source, new Uri(invalid, UriKind.RelativeOrAbsolute)); }
    catch (HttpRequestException) { continue; }
    throw new Exception("Unsafe redirect accepted");
}
var payload = new byte[70001];
var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
var manifest = digest + "  " + Path.GetFileName(source.AbsolutePath);
HttpResponseMessage RedirectTo(string location) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(location) } };
HttpResponseMessage Payload() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
async Task Transfer(string checksum, string location, bool cancel = false)
{
    using var client = new HttpClient(new AssetHandler([Json(checksum), RedirectTo(location), Payload()]));
    using var stop = new CancellationTokenSource();
    var stage = new UpdatePackage.Stage();
    try
    {
        using (stage)
        {
            long seen = 0;
            var progress = new AssetObserver(p =>
            {
                Check(p.Tag == tag && p.Received > seen && p.Total == payload.Length, "Transfer progress");
                seen = p.Received;
                if (cancel) stop.Cancel();
            });
            var actual = await ReleaseDownloads.Download(client, tag, stage, "installed.zip", progress, stop.Token);
            Check(actual == digest && seen == payload.Length, "Verified transfer");
        }
    }
    finally { Check(!Directory.Exists(stage.Root), "Transfer cleanup"); }
}
using (var pairClient = new HttpClient(new ChecksumPairHandler()))
using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
{
    var hashes = await ReleaseDownloads.ChecksumsAsync(pairClient, "v1.0.0-rc.89", "v1.0.0-rc.90", limit.Token);
    Check(hashes == (new string('a', 64), new string('b', 64)), "Parallel manifest identities");
}
await Transfer(manifest, cdn);
foreach (var bad in new[] { "missing", manifest + "\n" + manifest, manifest.Replace(digest, new string('0', 64)) })
{
    try { await Transfer(bad, cdn); throw new Exception("Invalid checksum accepted"); }
    catch (InvalidDataException) { }
}
try { await Transfer(manifest, "https://example.org/file"); throw new Exception("Accepted external host"); }
catch (HttpRequestException) { }
try { await Transfer(manifest, cdn, true); throw new Exception("Cancellation ignored"); }
catch (OperationCanceledException) { }
await CoordinatorTests.Run();
PackageTests.Run();
if (args is ["--verify-upgrade", var installedArchive, var candidateArchive])
    await ReleaseUpgradeTests.RunAsync(installedArchive, candidateArchive);
Console.WriteLine("Application updates passed");

sealed class Fake(HttpResponseMessage[] responses) : HttpMessageHandler
{
    private int index;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.Host != "api.github.com" || request.Headers.Authorization != null || !request.Headers.UserAgent.Any())
            throw new Exception("Unexpected destination or credentials");
        if (index == responses.Length) throw new HttpRequestException("Offline");
        return Task.FromResult(responses[index++]);
    }
}

sealed class AssetObserver(Action<AssetProgress> report) : IProgress<AssetProgress>
{
    public void Report(AssetProgress value) => report(value);
}

sealed class AssetHandler(HttpResponseMessage[] responses) : HttpMessageHandler
{
    private int index;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.Host != (index < 2 ? "github.com" : "release-assets.githubusercontent.com") ||
            request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
            throw new Exception("Unsafe release request.");
        return Task.FromResult(responses[index++]);
    }
}

sealed class ChecksumPairHandler : HttpMessageHandler
{
    private readonly TaskCompletionSource targetStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var installed = request.RequestUri == ReleaseAssetUrls.Official("v1.0.0-rc.89", true);
        if (installed) await targetStarted.Task.WaitAsync(token);
        else if (request.RequestUri == ReleaseAssetUrls.Official("v1.0.0-rc.90", true)) targetStarted.SetResult();
        else throw new Exception("Unexpected checksum URL");
        var version = installed ? "89" : "90";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new string(installed ? 'a' : 'b', 64) + $"  Ketarin-Windows-x64-1.0.0-rc.{version}.zip")
        };
    }
}
