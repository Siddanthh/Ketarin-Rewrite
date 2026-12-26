using System.Globalization;
using System.Net;
using System.Xml.Linq;

internal static class FileUpdateCheck
{
    internal static async Task<(int Comparison, string Available)> CompareVersionAsync(
        XElement job, string variable, string current, CancellationToken token, Action<string>? log = null)
    {
        var available = await JobVariables.ResolveJobValueAsync(job, variable, token, log);
        return (NumericVersion.Compare(available, current), available);
    }

    public static async Task<(int? Comparison, string Message)> CheckAsync(
        XElement job, CancellationToken token, Action<string>? log = null, Action<Uri>? reportUrl = null, Action<long?>? reportSize = null)
    {
        var priorFile = BackupFile.PreviousPath(job);
        var checkOnly = ReadFlag(job, "CheckForUpdatesOnly");
        if (!checkOnly && DownloadVersions.RollbackActive(job))
            return (1, "Update available. A retained version is active after rollback; Update will return to the configured source.");
        var ignoreFileInformation = ReadFlag(job, "IgnoreFileInformation");
        var hasDownloadUrl = HasDownloadUrl(job);
        var checkTarget = !checkOnly && !ignoreFileInformation && hasDownloadUrl
            && !string.IsNullOrWhiteSpace((string?)job.Element("TargetPath"));
        if (!checkTarget && !File.Exists(priorFile) && !string.IsNullOrWhiteSpace(priorFile)
            && !checkOnly && !ignoreFileInformation)
            return (1, "Update available. The previous download is missing.");

        using var client = JobVariables.CreateClient(job);
        var variables = new JobVariables(client, job, log, forUpdate: true);
        async Task<(Uri Url, HttpResponseMessage Response)> ProbeAsync()
        {
            var candidates = MirrorSources.Templates(job).Length;
            for (var index = 0; ; index++)
            {
                try
                {
                    var source = await variables.ResolveDownloadAsync(token, index);
                    reportUrl?.Invoke(source);
                    var referer = await variables.ResolveRefererAsync(source, token);
                    var package = await RemoteFileProbe.ResolveConfiguredPackageAsync(client, job, variables, source, referer, token, log,
                        DownloadOptions.Retries(DownloadOptions.ForJob(job)));
                    reportUrl?.Invoke(package.Url);
                    if (package.Response.IsSuccessStatusCode) reportSize?.Invoke(RemoteFileProbe.GetFileSize(package.Response));
                    if (!package.Response.IsSuccessStatusCode && index + 1 < candidates && package.Response.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
                    {
                        package.Response.Dispose();
                        throw new HttpRequestException("Mirror metadata request failed.");
                    }
                    return package;
                }
                catch (Exception error) when (index + 1 < candidates && !token.IsCancellationRequested && MirrorSources.SourceFailure(error))
                { MirrorSources.Next(log, index); }
            }
        }

        var savedPadVersion = (string?)job.Element("CachedPadFileVersion");
        var probe = checkTarget || (ChecksumDocument.Enabled(job) && hasDownloadUrl) || (variables.UsesPadVersionForIndicator && hasDownloadUrl) ? await ProbeAsync() : default;
        using var earlyResponse = probe.Response;
        var comparisonFile = priorFile;
        if (earlyResponse is not null)
        {
            if (earlyResponse.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
                return (null, "Update status unknown. The server rejected the metadata requests.");
            DownloadRequest.EnsureSuccess(earlyResponse, probe.Url);
            RemoteFileProbe.ValidatePackage(earlyResponse, DownloadOptions.ForJob(job));
            if ((string?)job.Element("CachedPadFileVersion") != savedPadVersion)
                variables.RefreshPadVersion();
            if (checkTarget)
            {
                var target = await TargetPathPreview.ResolveResponseOutputAsync(job, variables, probe.Url, earlyResponse, token);
                if (File.Exists(target))
                    comparisonFile = target;
                else if (DownloadVersions.Enabled(job) || !ReadFlag(job, "DeletePreviousFile") || !File.Exists(priorFile))
                    return (1, string.Equals(priorFile, target, StringComparison.OrdinalIgnoreCase)
                        ? "Update available. The previous download is missing."
                        : "Update available. The configured target file is missing.");
            }
        }
        var hasFile = File.Exists(comparisonFile);
        string? localHash = null;
        async Task<string> HashAsync() => localHash ??= await DirectDownload.HashFileAsync(comparisonFile!, token);
        if (hasFile && !checkOnly && !ignoreFileInformation && DownloadOptions.VerifyDownloadIntegrity(job)
            && await DirectDownload.SavedFileHashAsync(job, comparisonFile!, token) is { } savedHash
            && !string.Equals(savedHash, await HashAsync(), StringComparison.OrdinalIgnoreCase))
            return (1, "Update available. The saved file was modified locally (SHA-256 differs).");

        if (ChecksumDocument.Enabled(job) && hasDownloadUrl)
        {
            if (earlyResponse is null) throw new InvalidDataException("Cannot resolve the package name for checksum verification.");
            var expected = await ChecksumDocument.ReadAsync(job, variables, client, TargetPathPreview.ResponseFileName(earlyResponse, probe.Url), token);
            if (hasFile && expected is not null)
            {
                var hash = await HashAsync();
                var native = variables.SourceChecksum ?? await DownloadChecksum.ReadAsync(job, variables, token, forCheck: true);
                var githubDigest = (earlyResponse as GitHubReleaseSource.AssetResponse)?.Sha256;
                var matches = await expected.MatchesAsync(comparisonFile!, hash, token)
                    && (native is null || await native.MatchesAsync(comparisonFile!, hash, token))
                    && (githubDigest is null || string.Equals(hash, githubDigest, StringComparison.OrdinalIgnoreCase));
                return matches ? (0, "No change found. The saved file matches the expected checksum.")
                    : (1, "Update available. The saved file checksum differs.");
            }
        }
        string? baselineMessage = null;
        string? unchangedIndicator = null;
        if (await ChangeIndicator.ResolveAsync(job, variables, token) is { } indicator)
        {
            var previous = ChangeIndicator.Previous(job, indicator.Name);
            if (previous is null)
            {
                ChangeIndicator.Save(job, indicator);
                baselineMessage = $"Recorded the first value of '{indicator.Name}' as the baseline.";
                if (!hasFile && ReadSavedSize(job) is null && ReadSavedDate(job) is null)
                    return (null, baselineMessage);
                log?.Invoke(baselineMessage);
            }
            else
            {
                if (previous == indicator.Value && !JobVariables.UseBrowserForJob(job))
                    unchangedIndicator = indicator.Name;
                if (previous != indicator.Value)
                {
                    if (checkOnly || !hasDownloadUrl) ChangeIndicator.Save(job, indicator);
                    return (1, $"Update available. '{indicator.Name}' changed.");
                }
            }
        }

        if (unchangedIndicator is not null && (checkOnly || !hasDownloadUrl))
            return (0, $"No change found in '{unchangedIndicator}'.");

        if (hasFile && BackupFile.SourceType(job) is (DotNetReleaseSource.Kind or GitHubAdditionalSources.RawFile) && variables.SourceChecksum is null)
            await variables.ResolveDownloadAsync(token);
        if (hasFile && (variables.SourceChecksum ?? await DownloadChecksum.ReadAsync(job, variables, token, forCheck: true)) is { } checksum)
        {
            var hash = await HashAsync();
            return await checksum.MatchesAsync(comparisonFile!, hash, token)
                ? (0, "No change found. The previous file matches the expected checksum.")
                : (1, "Update available. The previous file checksum differs.");
        }

        if (unchangedIndicator is not null && earlyResponse is not GitHubReleaseSource.AssetResponse)
            return (0, $"No change found in '{unchangedIndicator}'.");

        if (!hasDownloadUrl)
            return (null, baselineMessage ?? "Update status unknown. This job has no download URL or comparable indicator.");

        var package = earlyResponse is null ? await ProbeAsync() : probe;
        using var ordinaryResponse = earlyResponse is null ? package.Response : null;
        var (url, response) = package;
        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            return (null, "Update status unknown. The server rejected the metadata requests.");
        DownloadRequest.EnsureSuccess(response, url);
        if (ordinaryResponse is not null)
            RemoteFileProbe.ValidatePackage(ordinaryResponse, DownloadOptions.ForJob(job));

        if (MegaTransfer.IsMega(url))
            return (null, "Update status unknown. MEGA provides no comparable size or date via Megatools; configure a change indicator or checksum.");
        var github = response as GitHubReleaseSource.AssetResponse;
        if (github?.Sha256 is { } digest && hasFile)
            return string.Equals(await HashAsync(), digest, StringComparison.OrdinalIgnoreCase)
                ? (0, "No change found. The saved file matches GitHub's SHA-256.")
                : (1, "Update available. The saved file differs from GitHub's SHA-256.");
        // A known size mismatch is evidence of a changed package even when a
        // server incorrectly reuses its ETag.
        var remoteSize = RemoteFileProbe.GetFileSize(response);
        var sizeComparison = CompareMetadata(job, comparisonFile, remoteSize, null, TimeSpan.Zero);
        if (sizeComparison.Comparison == 1)
            return sizeComparison;
        var githubAsset = github?.Identity;
        if (await DirectDownload.MatchSavedEntityTagAsync(job, comparisonFile, url, response.Headers.ETag, token, githubAsset, localHash)
            is { } sameEntity)
            return githubAsset is not null
                ? sameEntity ? (0, "No change found in the GitHub package.") : (1, "Update available. The GitHub package or saved file changed.")
                : sameEntity
                ? (0, "No change found. The remote ETag matches the saved download.")
                : (1, "Update available. The remote ETag changed or the saved file differs.");

        if (BackupFile.SourceType(job) == GitHubAdditionalSources.Archive)
            return (1, "Update available. The repository archive has no verified saved commit.");
        var result = CompareMetadata(job, comparisonFile, RemoteFileProbe.GetFileSize(response),
            response.Content.Headers.LastModified, TimeSpan.Zero);
        return result.Comparison is null && baselineMessage is not null ? (null, baselineMessage) : result;
    }

    internal static (int? Comparison, string Message) CompareMetadata(
        XElement job, string? path, long? remoteSize, DateTimeOffset? remoteDate, TimeSpan dateTolerance,
        DateTimeOffset? observedAt = null)
    {
        var knownSize = ReadSavedSize(job);
        var knownDate = ReadSavedDate(job);
        if (File.Exists(path) && !ReadFlag(job, "IgnoreFileInformation"))
        {
            var file = new FileInfo(path!);
            knownSize = file.Length;
            knownDate = file.LastWriteTimeUtc;
        }

        var comparedSize = remoteSize.HasValue && knownSize.HasValue;
        var comparedDate = remoteDate.HasValue && knownDate.HasValue;
        if (comparedSize && remoteSize != knownSize)
            return (1, "Update available. Remote file size differs.");
        // Some servers send the current time as Last-Modified for every request.
        if (remoteDate is { } modified && knownDate is { } previous && modified - previous > dateTolerance
            && ((observedAt ?? DateTimeOffset.UtcNow) - modified).Duration() > TimeSpan.FromMilliseconds(100))
            return (1, "Update available. Remote file is newer.");
        if (comparedSize || comparedDate)
            return (0, "No change found in file metadata.");

        return (null, "Update status unknown. There is no comparable file metadata.");
    }

    private static bool ReadFlag(XElement job, string field) =>
        bool.TryParse((string?)job.Element(field), out var enabled) && enabled;

    internal static bool HasDownloadUrl(XElement job) => BackupFile.SourceType(job) != "FixedUrl"
        || !string.IsNullOrWhiteSpace((string?)job.Element("FixedDownloadUrl"));

    internal static long? ReadSavedSize(XElement job) =>
        long.TryParse((string?)job.Element("LastFileSize"), out var size) && size > 0 ? size : null;

    internal static DateTimeOffset? ReadSavedDate(XElement job) =>
        DateTimeOffset.TryParse((string?)job.Element("LastFileDate"),
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) ? date : null;
}




