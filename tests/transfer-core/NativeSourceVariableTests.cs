#nullable enable
using System.Net;
using System.Xml.Linq;

internal static class NativeSourceVariableTests
{
    private static XElement Var(string name, string text) => new("item", new XElement("key", new XElement("string", name)),
        new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"), new XElement("TextualContent", text))));

    internal static async Task Run()
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(fixture);
        static XElement Source(string kind, params (string Name, string Value)[] fields) => new(kind, fields.Select(field => new XElement(field.Name, field.Value)));
        XElement Job(XElement source, params XElement[] local)
        {
            var job = new XElement("ApplicationJob", new XElement("SourceType", source.Name.LocalName), source,
                new XElement("Variables", local.Concat([Var("repo", "https://github.com/fixture/native"), Var("branch", "release/main"), Var("script", "tool.py"), Var("tag", "v17")] )));
            _ = new XDocument(new XElement("Jobs", job, new XElement("ProfileVariables", Var("arch", "x64"), Var("channel", "97.0"), Var("workflow", "Build Release"))));
            return job;
        }
        async Task<XElement> Resolve(XElement source, bool picker = false)
        {
            var saved = new XElement(source); NativeSourceTemplates.Validate(source, requireAsset: !picker);
            var job = Job(source);
            var resolved = await new JobVariables(client, job).ResolveNativeSourceAsync(source, default, picker);
            if (!XNode.DeepEquals(saved, source)) throw new Exception("Source expansion mutated a saved template.");
            return resolved;
        }
        var release = Source(GitHubReleaseSource.Kind, ("Repository", "{repo}"), ("Tag", "{tag}"), ("Asset", "tool-{arch}.zip"));
        var resolved = await Resolve(release);
        if ((string?)resolved.Element("Repository") != "https://github.com/fixture/native" || (string?)resolved.Element("Tag") != "v17"
            || (string?)resolved.Element("Asset") != "tool-x64.zip") throw new Exception("GitHub release fields did not expand.");
        var raw = Source(GitHubAdditionalSources.RawFile, ("Repository", "{repo}"), ("Ref", "{branch}"), ("Path", "scripts/{script}"));
        var rawJob = Job(raw); rawJob.SetElementValue("HashType", "Sha256");
        if (Uri.UnescapeDataString((await new JobVariables(client, rawJob).ResolveDownloadAsync(default)).AbsoluteUri) != "https://raw.githubusercontent.com/fixture/native/release/main/scripts/tool.py")
            throw new Exception("GitHub repository file did not expand.");
        var archive = Source(GitHubAdditionalSources.Archive, ("Repository", "{repo}"), ("Ref", "{branch}"), ("Format", "zip"));
        var archiveUrl = await new JobVariables(client, Job(archive)).ResolveDownloadAsync(default);
        if (archiveUrl.AbsoluteUri != "https://github.com/fixture/native/archive/release/main.zip"
            || !fixture.Requests.Any(uri => Uri.UnescapeDataString(uri.AbsolutePath).EndsWith("/commits/release/main")))
            throw new Exception("GitHub repository archive did not resolve its templated ref.");
        var artifacts = Source(GitHubAdditionalSources.Artifacts, ("Repository", GitHubAdditionalSources.ArtifactTemplateAddress("{repo}", "{workflow}",
            new Dictionary<string, string> { ["branch"] = "{branch}", ["status"] = "success" })), ("Name", "tool-{arch}-*"));
        var actual = await Resolve(artifacts);
        var selection = GitHubAdditionalSources.ConfigureArtifact(actual);
        if (selection.Repository != "fixture/native" || selection.Workflow != "Build Release" || selection.RunFilters["branch"] != "release/main"
            || selection.FileName != "tool-x64-*.zip" || !selection.FilterRuns) throw new Exception("Encoded Actions filter templates did not resolve.");
        var picker = await Resolve(artifacts, picker: true);
        if (GitHubAdditionalSources.ReadArtifactSelection(picker, requireName: false).Workflow != "Build Release"
            || (string?)picker.Element("Name") != "") throw new Exception("Actions picker incorrectly required the artifact name.");
        var dynamicActions = Source(GitHubAdditionalSources.Artifacts, ("Repository", "{actions}"), ("Name", "tool-{arch}"));
        var dynamicJob = Job(dynamicActions, Var("actions", GitHubAdditionalSources.ArtifactTemplateAddress("https://github.com/fixture/native",
            "{workflow}", new Dictionary<string, string> { ["branch"] = "{branch}" })));
        var dynamicResolved = await new JobVariables(client, dynamicJob).ResolveNativeSourceAsync(dynamicActions, default);
        var dynamicSelection = GitHubAdditionalSources.ConfigureArtifact(dynamicResolved);
        if (dynamicSelection.Workflow != "Build Release" || dynamicSelection.RunFilters["branch"] != "release/main")
            throw new Exception("Actions URL from a variable did not resolve embedded filters.");
        var branchOnly = await Resolve(Source(GitHubAdditionalSources.Artifacts, ("Repository", "{repo}"), ("Name", "tool-{arch}"), ("Branch", "{branch}")));
        if (GitHubAdditionalSources.ConfigureArtifact(branchOnly) is { FilterRuns: true } || (string?)branchOnly.Element("Branch") != "release/main")
            throw new Exception("Legacy branch-only artifact semantics changed.");
        using (var authorization = new GitHubAdditionalSources.ArtifactAuthorization(new Fixture(), "", ""))
        using (var planned = new HttpClient(authorization))
        {
            var url = new Uri("https://api.github.com/repos/fixture/native/actions/artifacts/17/zip");
            authorization.SetPlannedSelection(url, new FileMetadata(null, null, null, GitHubAsset: "artifact:18", FileName: "wrong.zip"));
            using var rejected = await planned.GetAsync(url);
            if (rejected.Content.Headers.ContentDisposition is not null) throw new Exception("Mismatched planned artifact acquired authorization scope.");
            authorization.SetPlannedSelection(url, new FileMetadata(null, null, null, GitHubAsset: "artifact:17", FileName: "tool.zip"));
            using var accepted = await planned.GetAsync(url);
            if (accepted.Content.Headers.ContentDisposition?.FileNameStar != "tool.zip") throw new Exception("Planned artifact lost its resolved repository scope.");
            using var other = await planned.GetAsync("https://api.github.com/repos/fixture/other/actions/artifacts/17/zip");
            if (other.Content.Headers.ContentDisposition is not null) throw new Exception("Artifact authorization scope leaked to another repository.");
        }
        foreach (var kind in new[] { ForgeReleaseSource.GitLab, ForgeReleaseSource.Forgejo })
        {
            const string project = "https://forge-fixture.example/owner/pinned";
            const string pinned = "nightly/build+1";
            var apiForPicker = ForgeReleaseSource.ApiUri(kind, project, pinned);
            var pinnedSource = Source(kind, ("Repository", project), ("Tag", pinned), ("Asset", "tool-*.zip"));
            var pinnedJob = Job(pinnedSource);
            try
            {
                await ForgeReleaseSource.ListAsync(client, kind, apiForPicker, default);
                throw new Exception($"{kind} picker offered assets from the wrong tag.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("different tag")) { }
            try
            {
                await new JobVariables(client, pinnedJob).ResolveDownloadAsync(default);
                throw new Exception($"{kind} update accepted the wrong tag.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("different tag")) { }
            fixture.ResponseTag = pinned;
            try
            {
                var retry = await ForgeReleaseSource.ListAsync(client, kind, apiForPicker, default);
                var resolvedUrl = await new JobVariables(client, pinnedJob).ResolveDownloadAsync(default);
                if (retry.Tag != pinned || retry.Assets.Single().Download != resolvedUrl)
                    throw new Exception($"{kind} cached a mismatched response or disagreed with the picker.");
            }
            finally { fixture.ResponseTag = "v17"; }
            var latest = await ForgeReleaseSource.ListAsync(client, kind, ForgeReleaseSource.ApiUri(kind, project, null), default);
            if (latest.Tag != "v17") throw new Exception("Automatic latest release was treated as a pin.");
            try
            {
                await ForgeReleaseSource.ListAsync(client, kind, ForgeReleaseSource.ApiUri(kind, project, "latest"), default);
                throw new Exception("An explicit tag named latest was treated as automatic.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("different tag")) { }
            var forge = Source(kind, ("Repository", "https://forge-fixture.example/owner/{arch}"), ("Tag", "{tag}"), ("Asset", "tool-{version}-{arch}.zip"));
            NativeSourceTemplates.Validate(forge);
            var url = await new JobVariables(client, Job(forge)).ResolveDownloadAsync(default);
            if (url.AbsoluteUri != "https://forge-fixture.example/download/tool-v17-x64.zip") throw new Exception("Forge release asset or native version template failed.");
        }
        var previousKeys = ForgeReleaseSource.Tokens;
        try
        {
            foreach (var kind in new[] { ForgeReleaseSource.GitLab, ForgeReleaseSource.Forgejo })
            {
                var api = ForgeReleaseSource.ApiUri(kind, "https://forge-fixture.example/owner/tool", "v17");
                var key = ForgeReleaseSource.ServiceKey(kind, api);
                ForgeReleaseSource.Tokens = service => service == key ? ["expired", "fixture-key"] : [];
                var scheme = kind == ForgeReleaseSource.GitLab ? "Bearer" : "token";
                fixture.Auth.Clear();
                var logs = new List<string>();
                var job = Job(Source(kind, ("Repository", "https://forge-fixture.example/owner/tool"), ("Tag", "v17"), ("Asset", "*.zip")));
                await new JobVariables(client, job, logs.Add).ResolveDownloadAsync(default);
                if (!fixture.Auth.SequenceEqual(new[] { scheme + " expired", scheme + " fixture-key" }))
                    throw new Exception("Release API did not retry with the next server token.");
                fixture.Auth.Clear();
                await ForgeReleaseSource.ListAsync(client, kind, new UriBuilder(api) { Port = 8443 }.Uri, default);
                ForgeReleaseSource.Tokens = _ => [];
                await new JobVariables(client, job, logs.Add).ResolveDownloadAsync(default);
                await new JobVariables(client, job, logs.Add).ResolveDownloadAsync(default);
                var warm = new JobVariables(client, job, logs.Add) { PrefetchOnly = true };
                await warm.ResolveDownloadAsync(default);
                var queued = new JobVariables(client, job, logs.Add);
                queued.ReuseLinkInputs(warm);
                await queued.ResolveDownloadAsync(default);
                var service = kind == ForgeReleaseSource.GitLab ? "GitLab" : "Forgejo";
                var prefix = $"{service} Releases API found 1 asset(s) on forge-fixture.example ";
                if (!logs.Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).SequenceEqual(new[]
                    { prefix + "(authenticated, token 2).", prefix + "(anonymous).", prefix + "(anonymous, cached).",
                      prefix + "(anonymous, cached, prefetched)." })
                    || logs.Any(line => line.Contains("expired") || line.Contains("fixture-key")))
                    throw new Exception("Release logging lost the successful token number, leaked a key or misreported anonymous access.");
                if (!fixture.Auth.SequenceEqual(new[] { "", "" }) || client.DefaultRequestHeaders.Authorization is not null)
                    throw new Exception("Release API token or cached private metadata escaped its scope.");
            }
        }
        finally { ForgeReleaseSource.Tokens = previousKeys; }
        var dotnet = Source(DotNetReleaseSource.Kind, ("Channel", "{channel}"), ("Product", "sdk"), ("Architecture", "x64"), ("Format", "zip"));
        NativeSourceTemplates.Validate(dotnet);
        if ((await new JobVariables(client, Job(dotnet)).ResolveDownloadAsync(default)).AbsoluteUri != "https://dotnet-fixture.example/sdk.zip")
            throw new Exception(".NET channel variable did not resolve.");
        var missing = Source(GitHubReleaseSource.Kind, ("Repository", "{missing}"), ("Asset", "tool.zip"));
        try { await new JobVariables(client, Job(missing)).ResolveNativeSourceAsync(missing, default); throw new Exception("Undefined source variable was accepted."); }
        catch (InvalidDataException error) when (error.Message.Contains("unresolved variable 'missing'")) { }
        var circular = Source(GitHubReleaseSource.Kind, ("Repository", "https://github.com/fixture/{version}"), ("Asset", "tool.zip"));
        try { await new JobVariables(client, Job(circular)).ResolveDownloadAsync(default); throw new Exception("Native-version circular source was accepted."); }
        catch (InvalidDataException error) when (error.Message.Contains("Circular dependency")) { }
        var auditSource = Source(GitHubAdditionalSources.Artifacts, ("Repository", GitHubAdditionalSources.ArtifactTemplateAddress("{repo}", "{undefinedWorkflow}",
            new Dictionary<string, string> { ["branch"] = "{branch}" })), ("Name", "tool-{arch}"));
        var auditJob = Job(auditSource); var findings = new List<string>(); BackupAudit.Run([auditJob], findings.Add);
        if (!findings.Any(line => line.Contains("undefined variable 'undefinedWorkflow'")) || BackupAudit.PossiblyUnusedVariables(auditJob).Contains("branch"))
            throw new Exception("Audit missed an encoded Actions variable or flagged a used variable as unused.");
        Console.WriteLine("PASS: native download source templates, picker expansion, Actions filters, inherited variables, .NET channel, circular/undefined source validation and audit.");
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal string ResponseTag { get; set; } = "v17";
        internal List<string> Auth { get; } = [];
        internal List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!; Requests.Add(uri);
            string data;
            if (uri.Host == "api.github.com" && uri.AbsolutePath.EndsWith("/zip")) data = "fixture";
            else if (uri.Host == "api.github.com" && uri.AbsolutePath.Contains("/commits/")) data = "{\"sha\":\"" + new string('a', 40) + "\"}";
            else if (uri.Host == "forge-fixture.example")
            {
                Auth.Add(request.Headers.Authorization?.ToString() ?? "");
                if (request.Headers.Authorization?.Parameter == "expired")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                const string asset = "{\"name\":\"tool-v17-x64.zip\",\"url\":\"https://forge-fixture.example/download/tool-v17-x64.zip\",\"browser_download_url\":\"https://forge-fixture.example/download/tool-v17-x64.zip\"}";
                data = uri.AbsolutePath.StartsWith("/api/v4/") ? "{\"tag_name\":\"v17\",\"assets\":{\"links\":[" + asset + "]}}" : "{\"tag_name\":\"v17\",\"assets\":[" + asset + "]}";
                data = data.Replace("\"v17\"", System.Text.Json.JsonSerializer.Serialize(ResponseTag));
            }
            else if (uri.AbsolutePath.Contains("/97.0/releases.json"))
                data = "{\"latest-sdk\":\"97.0.1\",\"releases\":[{\"sdk\":{\"version\":\"97.0.1\",\"files\":[{\"name\":\"dotnet-sdk-win-x64.zip\",\"rid\":\"win-x64\",\"url\":\"https://dotnet-fixture.example/sdk.zip\",\"hash\":\"" + new string('a', 128) + "\"}]}}]}";
            else throw new Exception("Unexpected fixture request: " + uri.GetLeftPart(UriPartial.Path));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data), RequestMessage = request });
        }
    }
}
