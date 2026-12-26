using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal enum DownloadResult { Unchanged, Updated, Skipped }
internal enum TransferPhase { Fetching, Downloading, Verifying }
internal readonly record struct TransferStatus(TransferPhase Phase, long Received = 0, long? Total = null)
{
    // A new stream (including fallback/retry) must discard previous rate samples.
    internal bool Restarted { get; init; }
}

internal static partial class DirectDownload
{
    internal static Func<Uri, string, CancellationToken, Action<TransferStatus>?, Task<(string? EntityTag, DateTimeOffset? Modified)>>? BrowserDownload { get; set; }

    private static readonly HashSet<string> ActivePaths = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<DownloadResult> RunAsync(XElement job, string output, bool runHooks, CancellationToken cancellationToken, Action<string>? log = null, Uri? resolvedUrl = null, bool requireOwnership = false, bool force = false, IReadOnlySet<string>? protectedPaths = null,
        Action<int?>? transferProgress = null, CookieContainer? cookies = null, bool rememberCommittedFile = false,
        FileMetadata? plannedMetadata = null, bool skippedProbe = false, Action<TransferStatus>? statusProgress = null, int mirrorIndex = 0,
        Action<Func<IReadOnlySet<string>, Task>>? deferRetention = null)
    {
        log ??= Console.WriteLine;
        cookies ??= new CookieContainer();
        var retries = DownloadOptions.Retries(DownloadOptions.ForJob(job));
        var sideEffectsStarted = false;
        var candidates = MirrorSources.Templates(job).Length;
        var fullOutput = Path.GetFullPath(output);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fullOutput, GetStatePath(fullOutput) };
        if (DownloadOptions.ReadFlag(job, "DeletePreviousFile", fallback: false)
            && BackupFile.PreviousPath(job) is { Length: > 0 } previous)
        {
            var fullPrevious = Path.GetFullPath(previous);
            paths.Add(fullPrevious);
            paths.Add(GetStatePath(fullPrevious));
        }
        if (rememberCommittedFile)
            foreach (var version in DownloadVersions.Available(job))
            {
                paths.Add(version.Path);
                paths.Add(GetStatePath(version.Path));
            }
        lock (ActivePaths)
        {
            if (paths.Overlaps(ActivePaths))
                throw new InvalidDataException("Another download is using this destination or its previous file.");
            ActivePaths.UnionWith(paths);
        }
        // Batch updates may postpone destructive cleanup until all destinations are known.
        // Reacquire the original file locks when that cleanup eventually runs.
        void QueueRetention(Func<IReadOnlySet<string>, Task> cleanup)
        {
            deferRetention!(async reserved =>
            {
                if (cancellationToken.IsCancellationRequested) return;
                lock (ActivePaths)
                {
                    if (paths.Overlaps(ActivePaths))
                    {
                        log("Kept previous files because another download is using them.");
                        return;
                    }
                    ActivePaths.UnionWith(paths);
                }
                try { await cleanup(reserved); }
                finally { lock (ActivePaths) ActivePaths.ExceptWith(paths); }
            });
        }
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (candidates > 1 && resolvedUrl is null)
                    {
                        using var mirrorClient = JobVariables.CreateClient(job, cookies);
                        try { resolvedUrl = await new JobVariables(mirrorClient, job, log, forUpdate: true).ResolveDownloadAsync(cancellationToken, mirrorIndex); }
                        catch (Exception error) when (MirrorSources.SourceFailure(error)) { throw new MirrorResolutionException(error); }
                    }
                    return await RunAttemptAsync(job, output, runHooks, cancellationToken, log, resolvedUrl,
                        requireOwnership, force, protectedPaths, transferProgress, () => sideEffectsStarted = true, cookies,
                        rememberCommittedFile, plannedMetadata, statusProgress: statusProgress, deferRetention: deferRetention is null ? null : QueueRetention);
                }
                catch (HttpRequestException error) when (mirrorIndex + 1 >= candidates && skippedProbe && resolvedUrl is not null && !sideEffectsStarted
                    && !cancellationToken.IsCancellationRequested
                    && error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    skippedProbe = false;
                    log("The server denied the download. Checking metadata before retrying.");
                    using var client = JobVariables.CreateClient(job, cookies);
                    var variables = new JobVariables(client, job, log, forUpdate: true);
                    var referer = await variables.ResolveRefererAsync(resolvedUrl, cancellationToken);
                    using var metadata = await RemoteFileProbe.RequestAsync(client, resolvedUrl, referer, cancellationToken, log, retries);
                    if (!metadata.IsSuccessStatusCode)
                        throw;
                    attempt--;
                }
                catch (HttpRequestException error) when (attempt < retries && !sideEffectsStarted
                    && !cancellationToken.IsCancellationRequested && error.StatusCode == HttpStatusCode.InternalServerError)
                {
                    log($"Retrying download for {(string?)job.Element("Name")} after HTTP 500 ({attempt + 2}/{retries + 1}).");
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), cancellationToken);
                }
                catch (Exception error) when (mirrorIndex + 1 < candidates && !sideEffectsStarted && !cancellationToken.IsCancellationRequested
                    && (MirrorSources.RetryTransfer(error) || error is MirrorResolutionException))
                {
                    MirrorSources.Next(log, mirrorIndex++);
                    resolvedUrl = null;
                    plannedMetadata = null;
                    job.RemoveAnnotations<DownloadVersions.PlanningValues>();
                    skippedProbe = false;
                    attempt = -1;
                }
            }
        }
        finally
        {
            lock (ActivePaths)
                ActivePaths.ExceptWith(paths);
        }
    }

    private static async Task<DownloadResult> RunAttemptAsync(XElement job, string output, bool runHooks,
        CancellationToken cancellationToken, Action<string> log, Uri? resolvedUrl, bool requireOwnership,
        bool force, IReadOnlySet<string>? protectedPaths, Action<int?>? transferProgress, Action beforeSideEffects,
        CookieContainer cookies, bool rememberCommittedFile, FileMetadata? plannedMetadata, int padDepth = 0, Action<TransferStatus>? statusProgress = null,
        Action<Func<IReadOnlySet<string>, Task>>? deferRetention = null)
    {
        transferProgress?.Invoke(null);
        statusProgress?.Invoke(new(TransferPhase.Fetching));
        // A normal Update ends an explicit rollback. Do not accept a newer target
        // already on disk as unchanged while leaving the older version selected.
        if (rememberCommittedFile && DownloadVersions.RollbackActive(job))
            force = true;
        var workspace = job.Document;
        bool DeletedByHook() => workspace is not null && job.Document is null;
        Task RetainAsync(string? previous, Guid? owner)
        {
            if (deferRetention is null)
                return FinishRetentionAsync(job, previous, owner, output, rememberCommittedFile, cancellationToken, log, protectedPaths);
            var revision = job.Annotation<BatchDownload.JobEdit>();
            deferRetention(reserved => DeletedByHook() || !ReferenceEquals(revision, job.Annotation<BatchDownload.JobEdit>())
                ? Task.CompletedTask : FinishRetentionAsync(job, previous, owner, output, rememberCommittedFile, cancellationToken, log, reserved));
            return Task.CompletedTask;
        }
        var pre = runHooks ? ScriptHook.Read(job, before: true) : null;
        var post = runHooks ? ScriptHook.Read(job, before: false) : null;
        var globalPre = runHooks ? ScriptHook.ReadGlobal(job, before: true) : null;
        var globalPost = runHooks ? ScriptHook.ReadGlobal(job, before: false) : null;
        if (!runHooks && job.Elements().Any(element =>
            (element.Name.LocalName is "ExecutePreCommand" or "ExecuteCommand") && !string.IsNullOrWhiteSpace(element.Value)))
            log("Script hooks are disabled for this run. Add --run-hooks to run trusted scripts.");

        using var client = JobVariables.CreateClient(job, cookies);
        var variables = new JobVariables(client, job, log, forUpdate: true);
        var uri = resolvedUrl ?? await variables.ResolveDownloadAsync(cancellationToken);
        var mega = MegaTransfer.IsMega(uri);
        var browser = !mega && JobVariables.UseBrowserForJob(job);
        plannedMetadata ??= variables.ConfiguredMetadata();
        if (plannedMetadata?.SourceVersion is { } sourceVersion)
            variables.SetSourceVersion(sourceVersion);
        if (!mega && !browser && resolvedUrl is null && variables.UsesPadVersionForIndicator)
        {
            var padProbe = await RemoteFileProbe.ResolvePackageAsync(client, job, uri,
                await variables.ResolveRefererAsync(uri, cancellationToken), cancellationToken, log,
                DownloadOptions.Retries(DownloadOptions.ForJob(job)));
            using var response = padProbe.Response;
            uri = padProbe.Url;
            variables.RefreshPadVersion();
        }
        var nativeChecksum = plannedMetadata?.SourceChecksum ?? await DownloadChecksum.ReadAsync(job, variables, cancellationToken);
        DownloadChecksum? documentChecksum = null;
        if (ChecksumDocument.Enabled(job))
        {
            var name = plannedMetadata?.FileName;
            if (string.IsNullOrWhiteSpace(name))
            {
                var package = await RemoteFileProbe.ResolveConfiguredPackageAsync(client, job, variables, uri,
                    await variables.ResolveRefererAsync(uri, cancellationToken), cancellationToken, log, DownloadOptions.Retries(DownloadOptions.ForJob(job)));
                using var metadata = package.Response;
                DownloadRequest.EnsureSuccess(metadata, package.Url);
                name = TargetPathPreview.ResponseFileName(metadata, package.Url);
            }
            documentChecksum = await ChecksumDocument.ReadAsync(job, variables, client, name, cancellationToken);
        }
        var checksum = documentChecksum ?? nativeChecksum;
        async Task<bool> MatchesAllAsync(string path, string hash, CancellationToken cancel) =>
            (checksum is null || await checksum.MatchesAsync(path, hash, cancel)) &&
            (nativeChecksum is null || nativeChecksum == checksum || await nativeChecksum.MatchesAsync(path, hash, cancel));
        var indicator = await ChangeIndicator.ResolveAsync(job, variables, cancellationToken);
        var referer = await variables.ResolveRefererAsync(uri, cancellationToken);

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var urlHash = GetUrlHash(uri);
        var currentHash = File.Exists(output) ? await HashFileAsync(output, cancellationToken) : null;
        Guid? jobId = Guid.TryParse((string?)job.Attribute("Guid"), out var parsedJobId) ? parsedJobId : null;
        DownloadState? state = null;
        if (currentHash is not null && HasState(job, output))
        {
            try
            {
                state = await ReadStateAsync(job, output, cancellationToken);
            }
            catch (JsonException)
            {
                log("Saved download metadata is invalid. Checking the remote file again.");
            }
        }

        var hasState = HasState(job, output);
        var previous = BackupFile.PreviousPath(job);
        var priorVersion = DownloadVersions.DownloadedVersion(job);
        var retain = rememberCommittedFile && (DownloadVersions.Enabled(job) || DownloadVersions.Pinned(DownloadVersions.Find(job, output))
            || DownloadVersions.Pinned(DownloadVersions.Find(job, previous)));
        var revisions = DownloadOptions.Read(job, "NumberOfRevisions", 0, 0, int.MaxValue);
        var releaseDigest = plannedMetadata?.GitHubSha256;
        var matchesReleaseDigest = releaseDigest is not null && string.Equals(currentHash, releaseDigest, StringComparison.OrdinalIgnoreCase);
        var legacyFileMatches = requireOwnership && !hasState && currentHash is not null
            && !string.IsNullOrWhiteSpace(previous)
            && string.Equals(Path.GetFullPath(previous), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)
            && !File.GetAttributes(output).HasFlag(FileAttributes.ReparsePoint)
            && ((long.TryParse((string?)job.Element("LastFileSize"), out var recordedSize) && recordedSize > 0
                    && new FileInfo(output).Length == recordedSize)
                || matchesReleaseDigest
                || (checksum is not null && await MatchesAllAsync(output, currentHash, cancellationToken)));
        if (legacyFileMatches)
            log("Recognized the previous download from the imported job.");
        // Ownership and integrity are separate: an edited file at the recorded
        // destination of this job may be repaired, but not an unrelated output.
        var ownedModifiedFile = requireOwnership && currentHash is not null
            && state?.JobId is { } recordedOwner && recordedOwner != Guid.Empty && recordedOwner == jobId
            && state.FileHash != currentHash && !string.IsNullOrWhiteSpace(previous)
            && SamePath(previous, output) && !HasReparsePoint(output)
            && !IsProtectedPreviousPath(job, Path.GetFullPath(output), protectedPaths: null);
        var verifyIntegrity = DownloadOptions.VerifyDownloadIntegrity(job);
        if (ownedModifiedFile && verifyIntegrity)
            log("The previous download was modified locally. Downloading it again.");
        if (requireOwnership && !legacyFileMatches && !ownedModifiedFile && currentHash is not null
            && (state is null || state.FileHash != currentHash
                || (state.JobId is { } owner ? owner != jobId : state.UrlHash != urlHash)))
        {
            // An opt-out permits an unknown destination, not overwriting a
            // different job's known file, protected paths, or reparse points.
            if (DownloadOptions.ProtectUnrecognizedOutputs(job)
                || state?.JobId is { } knownOwner && knownOwner != jobId
                || HasReparsePoint(output) || IsProtectedPreviousPath(job, Path.GetFullPath(output), protectedPaths: null))
                throw new InvalidDataException("Output already exists and could not be verified as belonging to this job.");
            log("Replacing an unrecognized file because overwrite protection is disabled.");
            state = null;
        }
        if (retain && DownloadVersions.Enabled(job) && File.Exists(previous) && DownloadVersions.Find(job, previous) is null)
        {
            var priorHash = SamePath(previous!, output) && currentHash is not null
                ? currentHash : await HashFileAsync(previous!, cancellationToken);
            var prior = DownloadVersions.RegisterExisting(job, previous!, priorHash);
            DownloadVersions.MarkRetained(prior);
            var priorState = SamePath(previous!, output) ? state : await ReadStateAsync(job, previous!, cancellationToken);
            if (!(priorState?.JobId is { } priorOwner && priorOwner == jobId && priorState.FileHash == priorHash)
                && !MatchesSavedLegacyFile(job, previous!))
                prior.SetAttributeValue("unverified", true);
        }

        var priorEntry = DownloadVersions.Find(job, previous);
        string PriorFile()
        {
            var path = priorEntry is not null ? DownloadVersions.EntryPath(job, priorEntry) : previous;
            return DownloadVersions.SamePath(path, output) ? "" : path ?? "";
        }
        var indicatorBaseline = indicator is { } configuredIndicator
            ? ChangeIndicator.Previous(job, configuredIndicator.Name)
            : null;
        var indicatorAllowsReuse = indicator is not { } activeIndicator
            || indicatorBaseline is null || indicatorBaseline == activeIndicator.Value;
        var stateMatchesLocal = state is not null && currentHash is not null
            && (state.FileHash == currentHash || !verifyIntegrity &&
                (FileUpdateCheck.ReadSavedSize(job) is not { } savedSize || savedSize == new FileInfo(output).Length));
        var matchesRelease = releaseDigest is not null ? matchesReleaseDigest
            : stateMatchesLocal && state!.UrlHash == urlHash
                && plannedMetadata?.GitHubAsset is { } releaseAsset && state.GitHubAsset == releaseAsset;
        if (!force && indicatorAllowsReuse && matchesRelease && currentHash is not null
            && (checksum is null || await MatchesAllAsync(output, currentHash, cancellationToken)))
        {
            if (indicator is { } unchangedIndicator)
                ChangeIndicator.Save(job, unchangedIndicator);
            log("Skipped download: the GitHub release asset is unchanged.");
            return DownloadResult.Unchanged;
        }
        if (!force && releaseDigest is null && legacyFileMatches && checksum is null && indicator is { } importedIndicator
            && indicatorBaseline == importedIndicator.Value)
        {
            log($"Skipped download: '{importedIndicator.Name}' is unchanged.");
            return DownloadResult.Unchanged;
        }

        if (!force && releaseDigest is null && requireOwnership && indicatorAllowsReuse && currentHash is not null && checksum is not null
            && await MatchesAllAsync(output, currentHash, cancellationToken))
        {
            if (indicator is { } verifiedIndicator)
                ChangeIndicator.Save(job, verifiedIndicator);
            log($"Skipped download: the previous file matches the expected {checksum.Algorithm} checksum.");
            return DownloadResult.Unchanged;
        }

        if (!force && indicatorAllowsReuse && currentHash is null && checksum is null && plannedMetadata is { Size: not 0 } probe)
        {
            var ignoreLocalFile = DownloadOptions.ReadFlag(job, "IgnoreFileInformation", fallback: false);
            var comparePrevious = !ignoreLocalFile && !DownloadVersions.Enabled(job) && DownloadOptions.ReadFlag(job, "DeletePreviousFile", fallback: false)
                && File.Exists(previous) && !File.GetAttributes(previous).HasFlag(FileAttributes.ReparsePoint);
            if (ignoreLocalFile || comparePrevious)
            {
                var comparisonPath = comparePrevious ? previous : null;
                var tagMatches = await MatchSavedEntityTagAsync(job, comparisonPath, uri, probe.EntityTag, cancellationToken, probe.GitHubAsset);
                var matches = tagMatches == true && comparisonPath is not null && probe.Size is { } priorSize && priorSize != new FileInfo(comparisonPath).Length ? false : tagMatches ?? (probe.GitHubSha256 is null && FileUpdateCheck.CompareMetadata(job, comparisonPath,
                    probe.Size, probe.LastModified, TimeSpan.Zero).Comparison == 0);
                if (comparisonPath is not null && probe.GitHubSha256 is { } previousDigest)
                    matches = string.Equals(await HashFileAsync(comparisonPath, cancellationToken), previousDigest, StringComparison.OrdinalIgnoreCase);
                if (matches)
                {
                    if (indicator is { } metadataIndicator)
                        ChangeIndicator.Save(job, metadataIndicator);
                    log(comparePrevious
                        ? "Skipped download: the previous file still matches after the target path changed."
                        : "Skipped download: remote metadata matches the saved file information.");
                    return DownloadResult.Unchanged;
                }
            }
        }

        if (!force && releaseDigest is null && legacyFileMatches && indicatorAllowsReuse && checksum is null
            && plannedMetadata is { Size: not 0 } importedMetadata
            && FileUpdateCheck.CompareMetadata(job, output, importedMetadata.Size, importedMetadata.LastModified,
                TimeSpan.Zero).Comparison == 0)
        {
            if (indicator is { } firstIndicator)
                ChangeIndicator.Save(job, firstIndicator);
            log("Skipped download: remote metadata matches the imported package.");
            return DownloadResult.Unchanged;
        }

        if (!browser && !force && plannedMetadata?.GitHubAsset is null && indicator is { } currentIndicator && stateMatchesLocal && currentHash is not null
            && (state!.JobId is { } ownerId ? ownerId == jobId : state.UrlHash == urlHash)
            && indicatorBaseline == currentIndicator.Value
            && (checksum is null || await MatchesAllAsync(output, currentHash, cancellationToken)))
        {
            log($"Skipped download: '{currentIndicator.Name}' is unchanged.");
            return DownloadResult.Unchanged;
        }

        if (browser && !force && indicatorAllowsReuse && currentHash is not null && (checksum is null || await MatchesAllAsync(output, currentHash, cancellationToken)) && plannedMetadata is { } browserMetadata)
        {
            var sameTag = await MatchSavedEntityTagAsync(job, output, uri, browserMetadata.EntityTag, cancellationToken);
            if (sameTag == true && (browserMetadata.Size is null || browserMetadata.Size == new FileInfo(output).Length) || sameTag is null && FileUpdateCheck.CompareMetadata(job, output, browserMetadata.Size,
                browserMetadata.LastModified, TimeSpan.Zero).Comparison == 0)
            {
                if (indicator is { } browserIndicator) ChangeIndicator.Save(job, browserIndicator);
                log("Skipped download: browser file metadata is unchanged.");
                return DownloadResult.Unchanged;
            }
        }

        var canReuseFile = !force && currentHash is not null && plannedMetadata?.GitHubAsset is null && indicator is null && stateMatchesLocal && state!.UrlHash == urlHash
            && (plannedMetadata?.Size is not { } knownRemoteSize || knownRemoteSize == new FileInfo(output).Length)
            && (checksum is null || await MatchesAllAsync(output, currentHash!, cancellationToken));
        EntityTagHeaderValue? entityTag = null;
        DateTimeOffset? lastModified = null;
        if (canReuseFile)
        {
            if (EntityTagHeaderValue.TryParse(state!.ETag, out var tag) && tag != EntityTagHeaderValue.Any)
                entityTag = tag;
            else
                lastModified = state.LastModified;
        }

        HttpRequestMessage CreateRequest()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = referer;
            if (entityTag is not null)
                request.Headers.IfNoneMatch.Add(entityTag);
            request.Headers.IfModifiedSince = lastModified;
            return request;
        }

        log($"Checking {(string?)job.Element("Name")} on {uri.Host}");
        var settings = DownloadOptions.ForJob(job);
        var retryCount = DownloadOptions.Retries(settings);
        var fileTransfer = FileTransferHandler.Supports(uri);
        if (fileTransfer && lastModified is not null)
        {
            using var metadata = await RemoteFileProbe.RequestAsync(client, uri, null, cancellationToken, log, retryCount);
            if (metadata.Content.Headers.LastModified == lastModified
                && metadata.Content.Headers.ContentLength == new FileInfo(output).Length)
            {
                log("Skipped download: remote size and modification time are unchanged.");
                return DownloadResult.Unchanged;
            }
        }
        using var httpResponse = fileTransfer || browser || mega ? null
            : await DownloadRequest.SendAsync(client, CreateRequest, retryCount, cancellationToken, log, "download");
        if (httpResponse?.StatusCode == HttpStatusCode.NotModified && (entityTag is not null || lastModified is not null))
        {
            log("Skipped download: HTTP 304, remote file unchanged.");
            return DownloadResult.Unchanged;
        }
        if (httpResponse is not null)
        {
            DownloadRequest.EnsureSuccess(httpResponse, uri);
            if (httpResponse.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException($"Expected HTTP 200 for a full download, received {(int)httpResponse.StatusCode}.",
                    null, httpResponse.StatusCode);
            try { RemoteFileProbe.ValidatePackage(httpResponse, settings); }
            catch (InvalidDataException error) when (MirrorSources.Templates(job).Length > 1) { throw new MirrorIntegrityException(error.Message); }
        }
        if (canReuseFile && httpResponse is not null
            && (httpResponse.Content.Headers.ContentLength is null
                || httpResponse.Content.Headers.ContentLength == new FileInfo(output).Length)
            && (entityTag is not null && entityTag.Equals(httpResponse.Headers.ETag)
                || entityTag is null && httpResponse.Headers.ETag is null && lastModified is not null
                && httpResponse.Content.Headers.LastModified == lastModified
                && httpResponse.Content.Headers.ContentLength is not null))
        {
            log("Skipped download: the server returned unchanged metadata with HTTP 200.");
            return DownloadResult.Unchanged;
        }
        var xml = httpResponse is null ? default
            : await PadImport.InspectDownloadAsync(httpResponse.Content, client.Timeout, cancellationToken);
        if (xml.Package is { } pad)
        {
            if (padDepth >= 7 || pad.Url == uri)
                throw new InvalidDataException("The PAD documents point to a download loop or too many nested documents.");
            job.SetElementValue("CachedPadFileVersion", pad.Version);
            log($"Resolved a PAD download on {pad.Url.Host}.");
            return await RunAttemptAsync(job, output, runHooks, cancellationToken, log, pad.Url, requireOwnership,
                force, protectedPaths, transferProgress, beforeSideEffects, cookies, rememberCommittedFile, null, padDepth + 1, statusProgress, deferRetention);
        }
        if (DeletedByHook())
            return DownloadResult.Skipped;

        var responseFileName = httpResponse is null ? null : TargetPathPreview.ResponseFileName(httpResponse, uri);
        if (responseFileName is not null && !BatchDownload.IsSafeFileName(responseFileName))
            responseFileName = Path.GetFileName(output);
        Task<int> RunDownloadHookAsync(ScriptHook hook, bool downloadControl = false) =>
            hook.RunAsync(job, output, uri, cancellationToken, log, downloadControl: downloadControl,
                responseFileName: responseFileName);

        var preResult = 0;
        using var retainedArchive = retain && (globalPre is not null || pre is not null) && currentHash is not null
            ? await ArchiveRetainedAsync(job, output, currentHash, cancellationToken, log) : null;
        // External download hooks may replace the target themselves. Preserve the old
        // retained package before such a hook gets a chance to overwrite it.
        if (globalPre is not null || pre is not null)
            beforeSideEffects();
        if (globalPre is not null)
        {
            preResult = await RunDownloadHookAsync(globalPre, downloadControl: true);
            // Only an application pre-update command can supply the package itself.
            if (preResult == 3)
                preResult = 0;
        }
        if (preResult == 0 && pre is not null && !DeletedByHook())
            preResult = await RunDownloadHookAsync(pre, downloadControl: true);
        if (DeletedByHook())
            return DownloadResult.Skipped;
        if (preResult == 2)
        {
            log("Update available. Pre-download hook skipped the transfer (exit code 2).");
            return DownloadResult.Skipped;
        }
        if (preResult == 3)
        {
            if (!File.Exists(output))
                throw new InvalidDataException("External download hook returned 3 but did not produce the target file.");
            var externalHash = await HashFileAsync(output, cancellationToken);
            if (checksum is not null && !await MatchesAllAsync(output, externalHash, cancellationToken))
                throw new InvalidDataException("External download did not match the expected checksum.");
            var externalState = new DownloadState(urlHash, null, externalHash, null, jobId);
            if (DeletedByHook()) return DownloadResult.Skipped;
            if (externalHash != currentHash) retainedArchive?.Commit();
            SaveState(job, output, externalState);
            if (indicator is { } externalIndicator)
                ChangeIndicator.Save(job, externalIndicator);
            job.SetElementValue("LastUpdated", DateTime.UtcNow);
            if (rememberCommittedFile)
            {
                await DownloadVersions.CaptureSetupValuesAsync(job, variables, cancellationToken, log);
                job.SetElementValue("PriorDownloadVersion", priorVersion);
                job.SetElementValue("PriorDownloadFile", PriorFile());
                DownloadVersions.Record(job, output, externalHash, new FileInfo(output).Length, variables, changed: true);
                BackupFile.RememberDownloadedFile(job, output);
            }
            log("External download accepted (exit code 3).");
            await RetainAsync(previous, jobId);
            if (globalPost is not null)
                await RunDownloadHookAsync(globalPost);
            if (post is not null && !DeletedByHook())
                await RunDownloadHookAsync(post);
            return DownloadResult.Updated;
        }
        var temporaryFile = output + "." + Guid.NewGuid().ToString("N") + ".tmp";


        async Task<(string? EntityTag, DateTimeOffset? Modified)> DownloadBodyAsync()
        {
            if (mega)
            {
                log("Downloading public MEGA file with Megatools.");
                await MegaTransfer.DownloadAsync(uri, temporaryFile, client.Timeout, cancellationToken, statusProgress);
                return (null, null);
            }
            if (browser)
            {
                var download = BrowserDownload ?? throw new InvalidOperationException("Browser download requires Ketarin Desktop.");
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(client.Timeout);
                long received = -1;
                try
                {
                    return await download(uri, temporaryFile, idle.Token, progress =>
                    {
                        if (progress.Phase == TransferPhase.Downloading && progress.Received > Interlocked.Read(ref received))
                        {
                            Interlocked.Exchange(ref received, progress.Received);
                            idle.CancelAfter(client.Timeout);
                        }
                        statusProgress?.Invoke(progress);
                    });
                }
                catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested && idle.IsCancellationRequested)
                {
                    throw new TimeoutException($"Browser download stalled or did not start within {client.Timeout.TotalSeconds:g} seconds: {DownloadRequest.SafeDisplayUrl(uri)}", error);
                }
            }
            if (fileTransfer)
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        var date = await FileTransferHandler.DownloadToAsync(uri, temporaryFile, client.Timeout,
                            plannedMetadata?.Size, cancellationToken, transferProgress, statusProgress);
                        return (null, date);
                    }
                    catch (Exception error) when (attempt < retryCount && !cancellationToken.IsCancellationRequested && !DeletedByHook()
                        && (error is TimeoutException or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError }))
                    {
                        File.Delete(temporaryFile);
                        log($"File transfer interrupted. Retrying ({attempt + 2}/{retryCount + 1}).");
                        await Task.Delay(TimeSpan.FromSeconds(attempt + 1), cancellationToken);
                    }
                }
            }
            var segmentCount = DownloadOptions.Read(settings, "SegmentCount", 1, 1, DownloadOptions.MaxSegments);
            for (var attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var fresh = attempt == 0 && httpResponse is not null ? null
                    : await DownloadRequest.SendAsync(client, CreateRequest, attempt == 0 ? retryCount : 0,
                        cancellationToken, log, "download");
                var response = fresh ?? httpResponse!;
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"Expected HTTP 200 for a full download, received {(int)response.StatusCode}.", null, response.StatusCode);
                if (fresh is not null && !fileTransfer)
                    RemoteFileProbe.ValidatePackage(fresh, settings);
                try
                {
                    var prefix = fresh is null ? xml.Prefix : default;
                    if (!prefix.IsEmpty || !await SegmentedDownload.TryAsync(client, CreateRequest, response, temporaryFile, segmentCount,
                            retryCount, cancellationToken, log, transferProgress, statusProgress))
                    {
                        await using var stream = File.Open(temporaryFile, FileMode.CreateNew, FileAccess.Write);
                        await CopyWithIdleTimeoutAsync(response.Content, stream, client.Timeout, cancellationToken, log, transferProgress,
                            prefix, statusProgress);
                    }
                    return (response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
                }
                catch (Exception error) when (attempt < retryCount && !cancellationToken.IsCancellationRequested
                    && !DeletedByHook() && DownloadRequest.CanRetryBody(error))
                {
                    response.Dispose();
                    File.Delete(temporaryFile);
                    log($"Download interrupted. Retrying the transfer ({attempt + 2}/{retryCount + 1}).");
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), cancellationToken);
                }
            }
        }

        try
        {
            var (downloadedTag, downloadedDate) = await DownloadBodyAsync();
            var receivedSize = new FileInfo(temporaryFile).Length;
            if (receivedSize == 0)
                throw MirrorSources.PackageError(job, "The source package is empty. The existing file was preserved.");
            statusProgress?.Invoke(new(TransferPhase.Verifying, receivedSize, receivedSize));
            var downloadedHash = await HashFileAsync(temporaryFile, cancellationToken);
            if (releaseDigest is not null && !string.Equals(downloadedHash, releaseDigest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download did not match the GitHub release asset's SHA-256. The existing file was preserved.");
            if (checksum is not null)
            {
                if (!await MatchesAllAsync(temporaryFile, downloadedHash, cancellationToken))
                    throw MirrorSources.PackageError(job, "Download checksum mismatch. Existing file preserved.");
                log($"Verified {checksum.Algorithm} checksum.");
            }

            var updatedState = new DownloadState(
                urlHash, downloadedTag, downloadedHash, downloadedDate, jobId,
                plannedMetadata is { } remote && (remote.Size is null || remote.Size == receivedSize) ? remote.GitHubAsset : null);

            cancellationToken.ThrowIfCancellationRequested();
            if (DeletedByHook())
                return DownloadResult.Skipped;
            var changed = force || downloadedHash != currentHash;
            if (rememberCommittedFile)
                await DownloadVersions.CaptureSetupValuesAsync(job, variables, cancellationToken, log);
            revisions = DownloadOptions.Read(job, "NumberOfRevisions", 0, 0, int.MaxValue);
            beforeSideEffects();
            if (!changed)
            {
                log("Kept existing file: downloaded response has the same SHA-256.");
            }
            else
            {
                if (downloadedDate is { } remoteDate && remoteDate.Year >= 1980)
                    File.SetLastWriteTimeUtc(temporaryFile, remoteDate.UtcDateTime);
                var archiveTime = DateTime.UtcNow;
                var seedLegacyRevisions = revisions > 2 && legacyFileMatches && jobId is not null && jobId != Guid.Empty
                    && !HasState(job, output)
                    && MatchesSavedLegacyFile(job, output);
                using var newArchive = retain && retainedArchive is null && currentHash is not null && downloadedHash != currentHash
                    ? await ArchiveRetainedAsync(job, output, currentHash, cancellationToken, log) : null;
                var archive = !DownloadVersions.Enabled(job) && revisions > 1 ? ArchiveRevision(output, archiveTime) : null;
                try
                {
                    File.Move(temporaryFile, output, overwrite: !requireOwnership || currentHash is not null);
                }
                catch
                {
                    if (archive is not null)
                        File.Delete(archive);
                    throw;
                }
                if (downloadedHash != currentHash)
                {
                    retainedArchive?.Commit();
                    newArchive?.Commit();
                }
                log($"Downloaded to {output}");
                if (archive is not null)
                {
                    log($"Saved previous revision to {archive}");
                    if (seedLegacyRevisions)
                        SeedLegacyRevisions(job, output, archive, archiveTime, revisions - 2, log, protectedPaths);
                    PruneRevisions(Path.GetDirectoryName(archive)!, revisions, log);
                }
            }

            SaveState(job, output, updatedState);
            var previousDownload = BackupFile.PreviousPath(job);
            if (changed)
                job.SetElementValue("LastUpdated", DateTime.UtcNow);
            if (indicator is { } savedIndicator)
                ChangeIndicator.Save(job, savedIndicator);
            if (rememberCommittedFile)
            {
                if (changed)
                {
                    job.SetElementValue("PriorDownloadVersion", priorVersion);
                    job.SetElementValue("PriorDownloadFile", PriorFile());
                }
                DownloadVersions.Record(job, output, downloadedHash, receivedSize, variables, changed);
                BackupFile.RememberDownloadedFile(job, output);
            }
            if (changed)
                await RetainAsync(previousDownload, jobId);
            if (globalPost is not null && changed && !DeletedByHook())
                await RunDownloadHookAsync(globalPost);
            if (post is not null && changed && !DeletedByHook())
                await RunDownloadHookAsync(post);
            return changed ? DownloadResult.Updated : DownloadResult.Unchanged;
        }
        finally
        {
            File.Delete(temporaryFile);

        }
    }
}



