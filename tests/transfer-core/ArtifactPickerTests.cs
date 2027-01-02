using System.Xml.Linq;

internal static class ArtifactPickerTests
{
    internal static async Task Run()
    {
        var source = new XElement("GitHubArtifact", new XElement("Repository", "https://github.com/example/repo"),
            new XElement("Name", "build-*"));
        using var client = new HttpClient(new Pages());
        var selection = GitHubAdditionalSources.ConfigureArtifact(source);
        var names = await GitHubAdditionalSources.ListArtifactNamesAsync(client, selection, default);
        if (!names.SequenceEqual(["build-good"]))
            throw new Exception("Picker offered unavailable artifacts: " + string.Join(", ", names));
        var asset = await GitHubAdditionalSources.FindArtifactAsync(client, source, default);
        if (asset.FileName != "build-good.zip" || asset.Tag != "7")
            throw new Exception("Wildcard check and picker disagreed on a paginated response.");
        Console.WriteLine("Artifact picker checks passed.");
    }

    private sealed class Pages : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var page = request.RequestUri!.Query.Split('&').Last();
            var json = page switch
            {
                "page=1" => """
                    {"artifacts":[null,
                    {"name":"build-no-id","expired":false,"created_at":"2026-01-01","size_in_bytes":5},
                    {"name":"build-empty","expired":false,"id":2,"created_at":"2026-01-01","size_in_bytes":0},
                    {"name":"build-bad-date","expired":false,"id":3,"created_at":"invalid","size_in_bytes":5},
                    {"name":"build-path/file","expired":false,"id":4,"created_at":"2026-01-01","size_in_bytes":5},
                    {"name":"build-expired","expired":true,"id":5,"created_at":"2026-01-01","size_in_bytes":5}]}
                    """,
                "page=2" => """
                    {"artifacts":[
                    {"name":"build-good","expired":false,"id":6,"created_at":"2025-01-01T00:00:00Z","size_in_bytes":1},
                    {"name":"build-good","expired":false,"id":7,"created_at":"2025-01-01T00:00:00Z","size_in_bytes":1}]}
                    """,
                _ => throw new Exception("Unexpected artifact page.")
            };
            var response = new HttpResponseMessage { Content = new StringContent(json) };
            if (page == "page=1") response.Headers.Add("Link", "<https://api.github.com/repos/example/repo/actions/artifacts?page=2>; rel=\"next\"");
            return Task.FromResult(response);
        }
    }
}
