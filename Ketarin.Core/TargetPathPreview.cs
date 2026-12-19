using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;

internal readonly record struct FileMetadata(long? Size, DateTimeOffset? LastModified, EntityTagHeaderValue? EntityTag,
    string? GitHubAsset = null, string? GitHubSha256 = null, DownloadChecksum? SourceChecksum = null,
    string? SourceVersion = null, string? FileName = null);

internal static class TargetPathPreview
{
    internal static async Task<string> ResolveAsync(
        XElement job, string? backup, CancellationToken token, Action<string>? log = null) =>
        (await PlanAsync(job, backup, token, log)).Output;

    internal static async Task<(Uri Url, string Output, CookieContainer Cookies, FileMetadata? Metadata, bool SkippedProbe, int MirrorIndex)> PlanAsync(
        XElement job, string? backup, CancellationToken token, Action<string>? log = null, CookieContainer? cookies = null,
        Action<Uri>? reportUrl = null, bool forDownload = false)
    {
        var count = MirrorSources.Templates(job).Length;
        for (var index = 0; ; index++)
        {
            try { return await PlanSourceAsync(job, backup, token, log, cookies, reportUrl, forDownload, index); }
            catch (Exception error) when (index + 1 < count && !token.IsCancellationRequested && MirrorSources.SourceFailure(error))
            { MirrorSources.Next(log, index); }
        }
    }

    private static async Task<(Uri Url, string Output, CookieContainer Cookies, FileMetadata? Metadata, bool SkippedProbe, int MirrorIndex)> PlanSourceAsync(
        XElement job, string? backup, CancellationToken token, Action<string>? log, CookieContainer? cookies,
        Action<Uri>? reportUrl, bool forDownload, int index)
    {
        if (string.IsNullOrWhiteSpace((string?)job.Element("TargetPath")))
            throw new InvalidDataException("The job has no configured target path.");

        cookies ??= new CookieContainer();
        using var client = JobVariables.CreateClient(job, cookies);
        var variables = new JobVariables(client, job, log, forUpdate: true);
        var url = await variables.ResolveDownloadAsync(token, index);
        reportUrl?.Invoke(url);
        if (forDownload && !JobVariables.UseBrowserForJob(job) && FixedOutputForDownload(job, url, variables) is { } fixedOutput)
        {
            DownloadVersions.RememberPlanning(job, variables);
            return (url, BackupFile.ValidateOutput(fixedOutput, backup), cookies, null, true, index);
        }

        var referer = await variables.ResolveRefererAsync(url, token);
        var package = await RemoteFileProbe.ResolveConfiguredPackageAsync(client, job, variables, url, referer, token, log,
            DownloadOptions.Retries(DownloadOptions.ForJob(job)));
        using var response = package.Response;
        url = package.Url;
        reportUrl?.Invoke(url);
        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            log?.Invoke("The server rejected metadata requests. Preview uses the URL filename.");
        else
            DownloadRequest.EnsureSuccess(response, url);

        var path = await ResolveResponseOutputAsync(job, variables, url, response, token);
        if (forDownload) DownloadVersions.RememberPlanning(job, variables);
        var github = response as GitHubReleaseSource.AssetResponse;
        FileMetadata? metadata = response.IsSuccessStatusCode
            ? new FileMetadata(RemoteFileProbe.GetFileSize(response), response.Content.Headers.LastModified, response.Headers.ETag,
                github?.Identity, github?.Sha256, variables.SourceChecksum, variables.SourceVersion, ResponseFileName(response, url))
            : null;
        return (url, BackupFile.ValidateOutput(path, backup), cookies, metadata, false, index);
    }

    private static string? FixedOutputForDownload(XElement job, Uri url, JobVariables variables)
    {
        if (ChecksumDocument.Enabled(job) || MegaTransfer.IsMega(url) || BackupFile.SourceType(job) != "FixedUrl" || url.Scheme is not ("http" or "https")
            || GitHubReleaseSource.Enabled(job) || variables.UsesPadVersionForIndicator
            || DownloadOptions.ReadFlag(job, "IgnoreFileInformation", fallback: false))
            return null;

        var target = Environment.ExpandEnvironmentVariables((string)job.Element("TargetPath")!);
        if (string.IsNullOrWhiteSpace(target) || target.Contains('{') || target.Contains('}'))
            return null;
        var mapped = DriveMappings.Apply(job, target);
        var output = Path.GetFullPath(mapped, AppContext.BaseDirectory);
        if (Path.EndsInDirectorySeparator(mapped) || Directory.Exists(output))
            return null;

        // Imported packages and renamed targets can use remote metadata to recognize an unchanged file.
        if (!File.Exists(output) && !DownloadVersions.Enabled(job) && DownloadOptions.ReadFlag(job, "DeletePreviousFile", fallback: false)
            && File.Exists(BackupFile.PreviousPath(job)))
            return null;
        if (File.Exists(output) && !DirectDownload.HasState(job, output))
            return null;

        return output;
    }

    internal static Task<string> ResolveResponseOutputAsync(XElement job, JobVariables variables, Uri url,
        HttpResponseMessage response, CancellationToken token)
    {
        return ResolveOutputAsync(job, variables, ResponseFileName(response, url),
            response.Content.Headers.LastModified?.LocalDateTime, AppContext.BaseDirectory, token);
    }

    internal static string ResponseFileName(HttpResponseMessage response, Uri requestedUrl)
    {
        var disposition = response.IsSuccessStatusCode ? response.Content.Headers.ContentDisposition : null;
        var name = FileName(response.RequestMessage?.RequestUri ?? requestedUrl, disposition);
        return name.Length > 0 ? name : FileName(requestedUrl, null);
    }

    internal static string FileName(Uri? responseUrl, ContentDispositionHeaderValue? disposition) =>
        AttachmentName(disposition?.FileNameStar) ?? AttachmentName(disposition?.FileName)
            ?? (responseUrl is { IsAbsoluteUri: true } ? Uri.UnescapeDataString(responseUrl.AbsolutePath.Split('/')[^1]) : "");

    private static string? AttachmentName(string? value)
    {
        if (value is null)
            return null;
        var suggested = value.Trim('"');
        var basename = suggested[(suggested.LastIndexOfAny(['/', '\\']) + 1)..];
        if (string.IsNullOrWhiteSpace(basename))
            return null;
        foreach (var invalid in Path.GetInvalidFileNameChars())
            basename = basename.Replace(invalid, '_');
        return basename;
    }

    internal static async Task<string> ResolveOutputAsync(XElement job, JobVariables variables, string fileName,
        DateTime? modified, string startupPath, CancellationToken token)
    {
        var template = (string?)job.Element("TargetPath");
        if (string.IsNullOrWhiteSpace(template))
            throw new InvalidDataException("The job has no configured target path.");
        variables.FileDate = modified;
        if (BatchDownload.IsSafeFileName(fileName))
            variables.SetResponseFileName(fileName);

        var path = await variables.ExpandAsync(Environment.ExpandEnvironmentVariables(template), token);
        if (path.Contains('{') || path.Contains('}') || string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("The target path contains an unresolved expression.");
        path = DriveMappings.Apply(job, path);
        var fullPath = Path.GetFullPath(path, startupPath);
        if (Path.EndsInDirectorySeparator(path) || Directory.Exists(fullPath))
        {
            if (!BatchDownload.IsSafeFileName(fileName))
                throw new InvalidDataException("The server did not provide a safe filename for this folder.");
            fullPath = Path.Combine(fullPath, fileName);
        }

        return fullPath;
    }
}

