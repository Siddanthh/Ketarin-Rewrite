#nullable enable
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

internal static class GitHubRepositorySourceTests
{
    internal static async Task Run()
    {
        using var handler = new Fixture();
        using var client = new HttpClient(handler);
        var source = new XElement("GitHubRawFile", new XElement("Repository", "https://github.com/fake/repo"),
            new XElement("Ref", "main"), new XElement("Path", "scripts/example.txt"));
        var path = Path.GetTempFileName();
        try
        {
            var first = (await GitHubAdditionalSources.FindRepositoryFileAsync(client, source, default))!.Value;
            File.WriteAllBytes(path, handler.Data);
            if (first.Asset.Download.AbsoluteUri != "https://raw.githubusercontent.com/fake/repo/main/scripts/example.txt"
                || !await first.Checksum.MatchesAsync(path, "", default))
                throw new Exception("Repository file blob comparison failed.");
            handler.Data = Encoding.UTF8.GetBytes("edit");
            var changed = (await GitHubAdditionalSources.FindRepositoryFileAsync(client, source, default))!.Value;
            if (first.Asset.Identity == changed.Asset.Identity || await changed.Checksum.MatchesAsync(path, "", default))
                throw new Exception("Same-size repository file update was missed.");
            File.WriteAllBytes(path, handler.Data);
            if (!await changed.Checksum.MatchesAsync(path, "", default))
                throw new Exception("Updated file hash was rejected.");
            handler.Data = Encoding.UTF8.GetBytes("version https://git-lfs.github.com/spec/v1\n");
            if (await GitHubAdditionalSources.FindRepositoryFileAsync(client, source, default) is not null)
                throw new Exception("LFS pointer was treated as a raw content checksum.");
            handler.Unavailable = true;
            if (await GitHubAdditionalSources.FindRepositoryFileAsync(client, source, default) is not null)
                throw new Exception("Unavailable contents API did not fall back.");

            var archive = new XElement("GitHubArchive", new XElement("Repository", "https://github.com/fake/repo"));
            var old = await GitHubAdditionalSources.FindArchiveAsync(client, archive, default);
            var same = await GitHubAdditionalSources.FindArchiveAsync(client, archive, default);
            handler.Commit = new string('b', 40);
            var next = await GitHubAdditionalSources.FindArchiveAsync(client, archive, default);
            var id = Guid.NewGuid();
            var job = new XElement("ApplicationJob", new XAttribute("Guid", id));
            File.WriteAllText(DirectDownload.GetStatePath(path), JsonSerializer.Serialize(new
            {
                UrlHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(old.Download.AbsoluteUri))),
                ETag = (string?)null, FileHash = await DirectDownload.HashFileAsync(path, default),
                LastModified = (string?)null, JobId = id, GitHubAsset = old.Identity
            }));
            if (await DirectDownload.MatchSavedEntityTagAsync(job, path, same.Download, null, default, same.Identity) != true
                || await DirectDownload.MatchSavedEntityTagAsync(job, path, next.Download, null, default, next.Identity) != false)
                throw new Exception("Archive commit change was not detected.");
            File.WriteAllText(path, "xxxx");
            if (await DirectDownload.MatchSavedEntityTagAsync(job, path, same.Download, null, default, same.Identity) != false)
                throw new Exception("Archive local content changes were not detected.");
            var workspace = new XDocument(new XElement("Jobs", job));
            WorkspaceDefaults.Attach(workspace, new XElement("WorkspaceSettings", new XElement("DownloadSettings",
                new XElement("VerifyDownloadIntegrity", false), new XElement("ProtectUnrecognizedOutputs", false))));
            if (DownloadOptions.VerifyDownloadIntegrity(job) || DownloadOptions.ProtectUnrecognizedOutputs(job))
                throw new Exception("Global download safety settings were not inherited.");
            if (await DirectDownload.MatchSavedEntityTagAsync(job, path, same.Download, null, default, same.Identity) != true
                || await DirectDownload.MatchSavedEntityTagAsync(job, path, next.Download, null, default, next.Identity) != false)
                throw new Exception("Disabled local integrity check did not preserve remote commit checks.");
            WorkspaceDefaults.SetCustomized(workspace.Root!, true);
            workspace.Root!.Add(new XElement("DownloadSettings", new XElement("VerifyDownloadIntegrity", true),
                new XElement("ProtectUnrecognizedOutputs", true)));
            if (!DownloadOptions.VerifyDownloadIntegrity(job) || !DownloadOptions.ProtectUnrecognizedOutputs(job))
                throw new Exception("Profile safety settings did not override global settings.");
            Console.WriteLine("PASS: GitHub raw file blob comparison, same-size updates, API fallback, LFS, archive commit checks and safety settings inheritance.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(DirectDownload.GetStatePath(path));
        }
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal byte[] Data = Encoding.UTF8.GetBytes("orig");
        internal string Commit = new('a', 40);
        internal bool Unavailable;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.Contains("/commits/"))
                return Reply(new { sha = Commit });
            if (Unavailable)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var sha = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {Data.Length}\0").Concat(Data).ToArray()));
            return Reply(new { type = "file", sha, size = Data.Length, encoding = "base64", content = Convert.ToBase64String(Data) });
        }
        private static Task<HttpResponseMessage> Reply(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        });
    }
}


