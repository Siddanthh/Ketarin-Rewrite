#nullable enable
using System.Net;
using System.Text.Json;
using System.Xml.Linq;

internal static class GitHubReleaseChannelTests
{
    internal static async Task Run()
    {
        using var handler = new Fixture();
        using var client = new HttpClient(handler);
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
        if (audit.Any(line => line.Contains("FixedDownloadUrl references") || line.Contains("outside the supported set"))
            || !audit.Any(line => line.Contains("TargetPath references undefined variable 'missingTarget'")))
            throw new Exception("Audit did not distinguish active and inactive fields.");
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
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request, Content = new StringContent(JsonSerializer.Serialize(data))
            });
        }
    }
}


