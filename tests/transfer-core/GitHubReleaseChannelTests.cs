#nullable enable
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

internal static class GitHubReleaseChannelTests
{
    internal static async Task Run()
    {
        await VerifyCacheAsync();
        using var handler = new Fixture();
        using var client = new HttpClient(handler);
        foreach (var repo in new[] { "mixed-releases", "mixed-assets" })
        {
            var repository = $"https://github.com/ketarin-fixture/{repo}";
            var url = GitHubReleaseSource.SelectionUrl(repository, null);
            var listed = await GitHubReleaseSource.ListAsync(client, url, default, channel: GitHubReleaseSource.ReleaseChannel.Any);
            var named = await GitHubReleaseSource.FindAsync(client, new Uri(repository + "/releases/latest/download/rav1e.exe"),
                default, null, channel: GitHubReleaseSource.ReleaseChannel.Any);
            if (listed.Count != 1 || named?.Tag != "v4" || listed[0].Download != named.Download)
                throw new Exception($"Malformed rows hid a valid release asset for {repo}: listed {listed.Count}, named {named?.Tag}.");
        }
        var selection = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/releases", null);
        var stable = await GitHubReleaseSource.ListAsync(client, selection, default);
        Equal("v1", stable.Single().Tag);
        var any = await GitHubReleaseSource.ListAsync(client, selection, default, channel: GitHubReleaseSource.ReleaseChannel.Any);
        Equal("v2", any.Single().Tag);
        var pre = await GitHubReleaseSource.ListAsync(client, selection, default, channel: GitHubReleaseSource.ReleaseChannel.Prerelease);
        Equal("p20250902", pre.Single().Tag);
        Equal("rav1e.exe", GitHubReleaseSource.AssetName(pre.Single()));
        if (!handler.Requests.Any(uri => uri.Query.Contains("&page=2")))
            throw new Exception("Prerelease listing did not paginate.");
        var pinned = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/releases", "p20250101");
        Equal("p20250101", (await GitHubReleaseSource.ListAsync(client, pinned, default, channel: GitHubReleaseSource.ReleaseChannel.Prerelease)).Single().Tag);
        var wildcard = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/releases", "p*");
        Equal("p20250902", (await GitHubReleaseSource.ListAsync(client, wildcard, default)).Single().Tag);
        static XElement Variable(string name, string value) => new("item", new XElement("key", new XElement("string", name)),
            new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"), new XElement("TextualContent", value))));
        var templatedSource = new XElement(GitHubReleaseSource.Kind, new XElement("Repository", "https://github.com/ketarin-fixture/{repo}"),
            new XElement("Tag", "{releasePrefix}*"), new XElement("Asset", "{asset}.exe"));
        var templatedJob = new XElement("ApplicationJob", new XElement("SourceType", GitHubReleaseSource.Kind), templatedSource,
            new XElement("Variables", Variable("repo", "releases"), Variable("asset", "rav1e"), Variable("releasePrefix", "p")));
        var templateBefore = new XElement(templatedSource);
        var templated = new JobVariables(client, templatedJob);
        if (!(await templated.ResolveDownloadAsync(default)).AbsoluteUri.EndsWith("/p20250902/rav1e.exe") || !XNode.DeepEquals(templateBefore, templatedSource))
            throw new Exception("GitHub release repository, tag and asset variables did not resolve.");
        var draftWildcard = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/releases", "unpublished*");
        if ((await GitHubReleaseSource.ListAsync(client, draftWildcard, default)).Count != 0)
            throw new Exception("Wildcard tag accepted a draft.");
        var none = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/stable-only", null);
        if ((await GitHubReleaseSource.ListAsync(client, none, default, channel: GitHubReleaseSource.ReleaseChannel.Prerelease)).Count != 0)
            throw new Exception("Prerelease channel incorrectly fell back to stable.");
        var invalid = GitHubReleaseSource.SelectionUrl("https://github.com/ketarin-fixture/bad-assets", null);
        if ((await GitHubReleaseSource.ListAsync(client, invalid, default, channel: GitHubReleaseSource.ReleaseChannel.Prerelease)).Count != 0)
            throw new Exception("Mismatched prerelease asset tag was accepted.");
        if (GitHubReleaseSource.ReadChannel(new XElement("GitHubRelease")) != GitHubReleaseSource.ReleaseChannel.Stable
            || GitHubReleaseSource.ReadChannel(new XElement("GitHubRelease", new XElement("Channel", "Prerelease"))) != GitHubReleaseSource.ReleaseChannel.Prerelease
            || GitHubReleaseSource.ReadChannel(new XElement("GitHubRelease", new XElement("Channel", "Any"))) != GitHubReleaseSource.ReleaseChannel.Any)
            throw new Exception("Stored channel was not read correctly.");
        Console.WriteLine("PASS: GitHub stable, prerelease, any, specific tags, pagination, no fallback and asset validation.");
        var job = new XElement("ApplicationJob", new XElement("Name", "rav1e"),
            new XElement("SourceType", "GitHubRelease"), new XElement("FixedDownloadUrl", "{url:unknown_function}"),
            new XElement("TargetPath", "{missingTarget}"));
        var audit = new List<string>();
        BackupAudit.Run([job], audit.Add);
        if (!audit.Any(line => line.Contains("FixedDownloadUrl references undefined variable 'url'"))
            || audit.Any(line => line.Contains("outside the supported set"))
            || !audit.Any(line => line.Contains("TargetPath references undefined variable 'missingTarget'")))
            throw new Exception("Audit did not report a saved undefined URL on a GitHub job.");
        job.SetElementValue("SourceType", "FixedUrl");
        audit.Clear();
        BackupAudit.Run([job], audit.Add);
        if (!audit.Any(line => line.Contains("FixedDownloadUrl references undefined variable 'url'")))
            throw new Exception("Audit stopped checking active fixed download URLs.");
        job.SetElementValue("ExecuteCommand", "echo fixture");
        audit.Clear();
        BackupAudit.Run([job], audit.Add, scriptHooksEnabled: false);
        if (!audit.Any(line => line.Contains("requires script hooks")))
            throw new Exception("Audit missed disabled script hooks.");
        audit.Clear();
        BackupAudit.Run([job], audit.Add, scriptHooksEnabled: true);
        if (audit.Any(line => line.Contains("requires script hooks")))
            throw new Exception("Audit flagged enabled script hooks.");
        Console.WriteLine("PASS: workspace audit respects script hook settings and active source fields.");
        foreach (var (kind, asset, tag, version, expected) in new (string, string, string, string, string?)[]
        {
            ("GitHubRelease", "tool-1.2.3-win64.zip", "", "", "tool-*-win64.zip"),
            ("GitHubRelease", "tool-v1.2.3-rc.1-x86_64.zip", "", "", "tool-v*-x86_64.zip"),
            ("GitHubRelease", "rav1e-p20250902.exe", "", "", "rav1e-p*.exe"),
            ("GitHubRelease", "app-2025-09-02-win64.zip", "", "", "app-*-win64.zip"),
            ("GitHubRelease", "tool-r1234-win64.zip", "", "r1234", "tool-r*-win64.zip"),
            ("GitHubRelease", "7z2501-x64.exe", "", "25.01", "7z*-x64.exe"),
            ("GitHubRelease", "tool-1_2_3-win64.zip", "", "v1.2.3", "tool-*-win64.zip"),
            ("GitHubRelease", "tool-1.2.3-win64.zip", "", "v1.2", "tool-*-win64.zip"),
            ("GitHubRelease", "rav1e.exe", "", "p20250902", null),
            ("GitHubRelease", "app-win-x64.zip", "", "", null),
            ("GitHubRelease", "app-x86_64.7z", "", "", null),
            ("GitHubRelease", "tool-*-win64.zip", "", "", null),
            ("GitHubRelease", "tool-1.2.3-win64.zip", "v1.2.3", "", null),
            ("GitHubRelease", "tool-1.2.3-win64.zip", "v*", "", "tool-*-win64.zip"),
            ("GitLabRelease", "app-1.2.3-x64.zip", "", "", "app-*-x64.zip"),
            ("ForgejoRelease", "app-1.2.3-x64.zip", "", "", "app-*-x64.zip"),
            ("FixedUrl", "app-1.2.3-x64.zip", "", "", null),
        })
        {
            var fixture = new XElement("ApplicationJob", new XElement("Name", "Versioned asset"),
                new XElement("SourceType", kind),
                new XElement(kind == "FixedUrl" ? "GitHubRelease" : kind,
                    new XElement("Asset", asset), new XElement("Tag", tag)),
                new XAttribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion", version));
            var original = fixture.ToString();
            var finding = BackupAudit.VersionedAssetFinding(fixture);
            if (expected is null ? finding is not null : finding is null || !finding.Contains(expected, StringComparison.Ordinal))
                throw new Exception($"Unexpected versioned-asset audit for {asset}: {finding ?? "(none)"}, expected {expected ?? "(none)"}.");
            if (fixture.ToString() != original)
                throw new Exception("Asset audit modified a job.");
        }
        Console.WriteLine("PASS: versioned asset audit detects versions/dates, preserves architectures, skips wildcards, pinned and inactive sources.");
    }

    private static async Task VerifyCacheAsync()
    {
        const int size = 65536;
        using var cache = new GitHubReleaseSource.ReleaseCache(2 * size);
        var api = new Uri("https://api.github.com/repos/fixture/test/releases/latest");
        var until = DateTimeOffset.UtcNow.AddMinutes(1);
        var item = new GitHubReleaseSource.CachedRelease(until, new byte[size], true, false);
        cache.Store((api, "a"), item);
        cache.Store((api, "b"), item with { Data = new byte[size], AnonymousRedirect = true });
        if (cache.Get((api, "a")) != item || cache.Get((api, "anonymous")) != null)
            throw new Exception("Release cache mixed credentials or redirect metadata.");
        cache.Store((api, "c"), item with { Data = new byte[size] });
        if (cache.Get((api, "b")) != null || cache.Get((api, "a")) != item || cache.RetainedBytes != 2 * size)
            throw new Exception("Release cache failed to evict the least recently used payload.");
        cache.Store((api, "a"), item with { Data = new byte[1] });
        if (cache.RetainedBytes != size + 1) throw new Exception("Replacement counted both payloads.");
        cache.Store((api, "expired"), item with { Until = DateTimeOffset.UtcNow.AddSeconds(-1) });
        if (cache.RetainedBytes != size + 1) throw new Exception("Expired response was retained.");

        using var idle = new GitHubReleaseSource.ReleaseCache(8 * size);
        for (int i = 0; i < 8; i++)
            idle.Store((api, i.ToString()), item with { Data = new byte[size], Until = DateTimeOffset.UtcNow.AddMilliseconds(250) });
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (idle.RetainedBytes != 0 && deadline.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
        if (idle.RetainedBytes != 0) throw new Exception("Expired idle payloads were retained.");
        Console.WriteLine($"PASS: idle release cache retained {idle.RetainedBytes} bytes after expiry.");
    }

    private static void Equal(string expected, string actual)
    {
        if (actual != expected) throw new Exception($"Expected {expected}, found {actual}.");
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            var repo = uri.AbsolutePath.Split('/')[3];
            object Release(string tag, bool prerelease = false, bool draft = false, string? assetTag = null) => new
            {
                tag_name = tag, prerelease, draft,
                assets = new[] { new { name = "rav1e.exe", state = "uploaded", size = 10, id = 123,
                    updated_at = "2025-09-02T00:00:00Z",
                    browser_download_url = $"https://github.com/ketarin-fixture/{repo}/releases/download/{assetTag ?? tag}/rav1e.exe" } }
            };
            object data = uri.AbsolutePath.EndsWith("/latest") ? Release("v1") :
                uri.AbsolutePath.EndsWith("/tags/p20250101") ? Release("p20250101", true) :
                repo == "stable-only" ? new[] { Release("v3") } :
                repo == "bad-assets" ? new[] { Release("p20250902", true, assetTag: "v1") } :
                uri.Query.Contains("&page=2") ? new[] { Release("p20250902", true), Release("p20250101", true) } :
                new[] { Release("unpublished", true, true), Release("v2") }.Concat(Enumerable.Range(1, 18).Select(i => Release($"v1.{i}"))).ToArray();
            if (repo == "mixed-releases")
                data = new object?[] { null, 42, Release("draft", draft: true), Release("v4") };
            if (repo == "mixed-assets")
            {
                var release = JsonSerializer.SerializeToNode(Release("v4"))!;
                var items = release["assets"]!.AsArray();
                foreach (var key in new[] { "size", "updated_at", "id", "browser_download_url", "state", "name" })
                {
                    var broken = items.Last()!.DeepClone().AsObject();
                    broken.Remove(key);
                    items.Insert(0, broken);
                }
                items.Insert(0, null);
                data = new[] { release };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request, Content = new StringContent(JsonSerializer.Serialize(data))
            });
        }
    }
}


