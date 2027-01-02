using System.Collections.Concurrent;
using System.Net;
using System.Xml.Linq;

internal enum BatchJobOutcome { Unchanged, Updated, Failed }

internal static class BatchDownload
{
    internal sealed class JobEdit;

    private sealed record PlannedJob(XElement Job, Uri Url, string Output, CookieContainer Cookies, FileMetadata? Metadata = null,
        bool SkippedProbe = false, int MirrorIndex = 0);
    private sealed record JobResult(XElement Job, Uri? Url, string? Output, DownloadResult? Transfer,
        string? CheckMessage, string? Error, Exception? Failure = null, bool Canceled = false, bool CheckKnown = false);

    public static async Task<int> RunAsync(IEnumerable<XElement> jobs, string? directory, string? backup,
        bool hooks, CancellationToken token, Action<string> log, Action<XElement, string, string?> report,
        bool force = false, Action<XElement, int?>? transferProgress = null,
        Action<XElement?, string>? reportError = null, Action<XElement, string[]>? reportColumns = null,
        bool rememberFolderDownloads = false, bool updateCheckOnlyJobs = false,
        Func<XElement, BatchJobOutcome, Task>? afterJob = null, bool includeDisabled = false, XDocument? workspace = null,
        Action<XElement, bool>? reportPreparing = null, Action<XElement, TransferStatus>? statusProgress = null, Action<XElement, long?>? reportSize = null, Func<XElement, CancellationToken>? jobCancellation = null,
        JobBatchPriority? priority = null, bool initialCheck = false,
        Func<XElement, CancellationToken, Task<(int? Comparison, string Message)>>? checkMode = null,
        Action<int, int, bool>? reportPlanning = null, SharedJobLimits? sharedLimits = null)
    {
        var selected = jobs.Distinct().ToArray();
        var pipeline = directory is null && afterJob is null && (!initialCheck || priority?.Accepting == true);
        // Pipeline jobs hold one slot through resolution and transfer. Preflight
        // batches must release planning slots before waiting for all plans.
        async ValueTask<IDisposable?> EnterAsync(XElement job, bool wholeJob = false) =>
            sharedLimits is not null && pipeline == wholeJob
                ? await sharedLimits.EnterAsync(Mode(job) == JobBatchMode.Check, JobToken(job))
                : null;
        // Do not reorder a dependency-ordered update-and-install batch.
        if (afterJob is not null) priority = null;
        JobBatchMode Mode(XElement job) => (directory is null ? priority?.ModeFor(job) : null)
            ?? (initialCheck ? JobBatchMode.Check : force ? JobBatchMode.ForceDownload : JobBatchMode.Update);
        var usedDownloadMode = !initialCheck;
        IEnumerable<XElement> PendingOrder(IEnumerable<XElement> queue, bool dispatch = true) =>
            priority?.Order(queue, job => job, dispatch) ?? queue;
        CancellationToken JobToken(XElement job) => jobCancellation?.Invoke(job) ?? token;
        var completionRoot = workspace?.Root ?? selected.FirstOrDefault()?.Parent;
        var attached = selected.Where(job => job.Document is not null).ToHashSet();
        bool Removed(XElement job) => attached.Contains(job) && job.Document is null;
        var workingDirectory = backup is null ? AppContext.BaseDirectory : Path.GetDirectoryName(Path.GetFullPath(backup))!;
        async Task RefreshColumnsAsync(XElement job)
        {
            if (directory is not null || token.IsCancellationRequested)
                return;
            var columns = CustomColumnValues.Definitions(job.Parent);
            if (columns.Length == 0)
                return;
            try
            {
                var values = await CustomColumnValues.ResolveAsync(job, columns, token, log);
                reportColumns?.Invoke(job, values);
            }
            catch (Exception error) when (CustomColumnValues.IsExpected(error))
            {
                if (!token.IsCancellationRequested)
                    log($"Could not refresh custom columns for {(string?)job.Element("Name")}: {error.Message}");
            }
        }

        async Task ReportFailureAsync(XElement job, string message, string? output = null, Uri? url = null, Exception? failure = null)
        {
            if (!token.IsCancellationRequested && directory is null && Mode(job) != JobBatchMode.Check) JobHealth.Failure(job, failure);
            report(job, $"Failed: {message}", null);
            try
            {
                if (!token.IsCancellationRequested && hooks && Mode(job) != JobBatchMode.Check
                    && ScriptHook.ReadGlobal(job, "ExecuteFailureCommand", "Update failure") is { } hook
                    && await hook.RunAsync(job, output, url, token, log, workingDirectory: workingDirectory,
                        errorMessage: message) == 1)
                {
                    log("Update failure hook suppressed the error list entry.");
                    return;
                }
            }
            catch (Exception error) when (IsExpected(error))
            {
                if (!token.IsCancellationRequested)
                {
                    reportError?.Invoke(job, $"Failure hook: {error.Message}");
                    log($"Failure hook failed: {error.Message}");
                }
            }
            reportError?.Invoke(job, message);
        }

        async Task<T> PrepareAsync<T>(XElement job, Func<Task<T>> prepare)
        {
            var jobToken = JobToken(job);
            var retries = DownloadOptions.Retries(DownloadOptions.ForJob(job));
            for (var attempt = 0; ; attempt++)
            {
                jobToken.ThrowIfCancellationRequested();
                try { return await prepare(); }
                catch (HttpRequestException error) when (attempt < retries && !jobToken.IsCancellationRequested
                    && error.StatusCode == HttpStatusCode.InternalServerError)
                {
                    log($"Retrying job preparation for {(string?)job.Element("Name")} after HTTP 500 ({attempt + 2}/{retries + 1}).");
                    await Task.Delay(DownloadRequest.RetryDelay(attempt + 1), jobToken);
                }
            }
        }

        var plans = new ConcurrentDictionary<XElement, PlannedJob>();
        var planningErrors = new ConcurrentDictionary<XElement, (string Message, Uri? Url, Exception Failure)>();
        var deferredRetries = new HashSet<XElement>();
        int completed = 0, failed = 0, skipped = 0, checkedOnly = 0;
        bool EnabledForBatch(XElement job) => includeDisabled || BackupFile.IsEnabled(job);
        bool CheckOnly(XElement job, JobBatchMode mode) => mode == JobBatchMode.Check || !FileUpdateCheck.HasDownloadUrl(job)
            || mode != JobBatchMode.ForceDownload && !updateCheckOnlyJobs && DownloadOptions.ReadFlag(job, "CheckForUpdatesOnly", fallback: false);
        var revisions = new ConcurrentDictionary<XElement, JobEdit?>();
        var plannedModes = new ConcurrentDictionary<XElement, JobBatchMode>();
        async Task PlanJobAsync(XElement job, LinkPrefetch.Result? warm = null)
        {
            token.ThrowIfCancellationRequested();
            var jobToken = JobToken(job);
            plans.TryRemove(job, out _);
            planningErrors.TryRemove(job, out _);
            job.RemoveAnnotations<DownloadVersions.PlanningValues>();
            revisions[job] = job.Annotation<JobEdit>();
            var mode = Mode(job);
            plannedModes[job] = mode;
            if (jobToken.IsCancellationRequested || !EnabledForBatch(job) || CheckOnly(job, mode))
                return;

            reportPreparing?.Invoke(job, true);
            Uri? requestedUrl = null;
            try
            {
                using var slot = await EnterAsync(job);
                var cookies = warm?.Cookies ?? new CookieContainer();
                if (directory is null)
                {
                    var target = await PrepareAsync(job, () => TargetPathPreview.PlanAsync(job, backup, jobToken, log,
                        cookies, url => requestedUrl = url, forDownload: true, prefetched: warm?.Resolver));
                    plans[job] = new PlannedJob(job, target.Url, target.Output, cookies, target.Metadata, target.SkippedProbe, target.MirrorIndex);
                    return;
                }

                using var client = JobVariables.CreateClient(job, cookies);
                var variables = new JobVariables(client, job, log, forUpdate: true);
                var candidates = MirrorSources.Templates(job).Length;
                var index = 0;
                Uri url;
                for (;; index++)
                {
                    try { url = await PrepareAsync(job, () => variables.ResolveDownloadAsync(jobToken, index)); break; }
                    catch (Exception error) when (index + 1 < candidates && !jobToken.IsCancellationRequested && MirrorSources.SourceFailure(error))
                    { MirrorSources.Next(log, index); }
                }
                requestedUrl = url;
                var metadata = variables.ConfiguredMetadata();
                if (MegaTransfer.IsMega(url))
                {
                    var package = await RemoteFileProbe.ResolveMegaPackageAsync(client, url, jobToken, log: log);
                    using var response = package.Item2;
                    metadata = new FileMetadata(RemoteFileProbe.GetFileSize(response), null, response.Headers.ETag,
                        FileName: TargetPathPreview.ResponseFileName(response, url));
                }
                var name = metadata?.FileName ?? Uri.UnescapeDataString(url.AbsolutePath.Split('/')[^1]);
                if (!IsSafeFileName(name))
                    throw new InvalidDataException("The resolved URL has no safe filename. Download this job individually.");

                var output = BackupFile.ValidateOutput(Path.Combine(directory, name), backup);
                DownloadVersions.RememberPlanning(job, variables);
                plans[job] = new PlannedJob(job, url, output, cookies, metadata, MirrorIndex: index);
            }
            catch (Exception error) when (IsExpected(error) && jobToken.IsCancellationRequested && !token.IsCancellationRequested) { }
            catch (Exception error) when (IsExpected(error) && !jobToken.IsCancellationRequested)
            {
                planningErrors[job] = (error.Message, requestedUrl, error);
            }
            finally
            {
                reportPreparing?.Invoke(job, false);
            }
        }

        // Resolve destinations before writing any packages so conflicting paths can be rejected.
        var downloads = JobBatches.Parallelism(selected.FirstOrDefault(), checking: false);
        var checks = JobBatches.Parallelism(selected.FirstOrDefault(), checking: true);
        int Limit(XElement job) => Mode(job) == JobBatchMode.Check ? checks : downloads;
        // Ordinary update/force batches pipeline each job. Keep full preflight for
        // chosen-folder downloads, ordered setup, and check-mode overrides.
        var live = directory is null && afterJob is null && priority?.Accepting == true ? priority : null;
        var prefetch = pipeline && selected.Length > downloads &&
            DownloadOptions.ReadFlag(DownloadOptions.ForJob(selected.FirstOrDefault()), "PrefetchLinks", false);
        TaskCompletionSource? nearEnd = null;
        if (!pipeline)
        {
            var prepared = 0;
            reportPlanning?.Invoke(0, selected.Length, true);
            await JobBatches.RunAsync(selected, downloads, job => job, async job =>
            {
                await PlanJobAsync(job);
                reportPlanning?.Invoke(Interlocked.Increment(ref prepared), selected.Length, true);
            }, token, priority, dispatch: false);
            reportPlanning?.Invoke(prepared, selected.Length, false);
        }

        ILookup<string, string> CountPaths() =>
            plans.Values.SelectMany(plan => new[] { plan.Output, DirectDownload.GetStatePath(plan.Output) })
                .ToLookup(path => path, StringComparer.OrdinalIgnoreCase);
        var pathCounts = CountPaths();
        HashSet<string> ProtectPaths(ILookup<string, string> destinations)
        {
            var paths = destinations.Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (backup is not null)
                paths.Add(Path.GetFullPath(backup));
            return paths;
        }
        var protectedPaths = ProtectPaths(pathCounts);
        var active = new List<Task<JobResult>>();
        var reservations = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        var reservationGate = new object();
        bool Reserve(PlannedJob plan)
        {
            var paths = new[] { plan.Output, DirectDownload.GetStatePath(plan.Output) };
            lock (reservationGate)
            {
                if (paths.Any(path => reservations.TryGetValue(path, out var owner) && !ReferenceEquals(owner, plan.Job)))
                    return false;
                foreach (var path in paths) reservations[path] = plan.Job;
                return true;
            }
        }
        IReadOnlySet<string> ReservedPaths()
        {
            lock (reservationGate)
            {
                var paths = reservations.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (backup is not null) paths.Add(Path.GetFullPath(backup));
                return paths;
            }
        }

        async Task<JobResult> TransferAsync(PlannedJob plan)
        {
            var jobToken = JobToken(plan.Job);
            var estimate = prefetch ? new LinkPrefetch.Estimate() : null;
            void Progress(TransferStatus status)
            {
                statusProgress?.Invoke(plan.Job, status);
                if (estimate?.NearEnd(status, System.Diagnostics.Stopwatch.GetTimestamp()) == true)
                    Volatile.Read(ref nearEnd)?.TrySetResult();
            }
            try
            {
                using var slot = await EnterAsync(plan.Job);
                // Wait for this job's hooks, then protect destinations known at completion.
                Func<IReadOnlySet<string>, Task>? cleanup = null;
                var saved = await DirectDownload.RunAsync(plan.Job, plan.Output, hooks, jobToken, log,
                    resolvedUrl: plan.Url, requireOwnership: true, force: Mode(plan.Job) == JobBatchMode.ForceDownload, protectedPaths: pipeline ? ReservedPaths() : protectedPaths,
                    transferProgress: transferProgress is null ? null : percent => transferProgress(plan.Job, percent),
                    cookies: plan.Cookies, rememberCommittedFile: directory is null || rememberFolderDownloads,
                    plannedMetadata: plan.Metadata, skippedProbe: plan.SkippedProbe, mirrorIndex: plan.MirrorIndex,
                    statusProgress: statusProgress is null && estimate is null ? null : Progress,
                    deferRetention: pipeline ? action => cleanup = action : null);
                if (cleanup is not null) await cleanup(ReservedPaths());
                return new(plan.Job, plan.Url, plan.Output, saved, null, null);
            }
            catch (Exception error) when (IsExpected(error))
            {
                return new(plan.Job, plan.Url, plan.Output, null, null, error.Message, error, jobToken.IsCancellationRequested);
            }
        }

        async Task<JobResult> CheckAsync(XElement job)
        {
            var jobToken = JobToken(job);
            Uri? url = null;
            try
            {
                using var slot = await EnterAsync(job);
                reportPreparing?.Invoke(job, true);
                var (comparison, message) = Mode(job) == JobBatchMode.Check && checkMode is not null
                    ? await checkMode(job, jobToken)
                    : await PrepareAsync(job, () => FileUpdateCheck.CheckAsync(job, jobToken, log, value => url = value, size => reportSize?.Invoke(job, size)));
                return new(job, url, null, null, message, null, CheckKnown: comparison is not null);
            }
            catch (Exception error) when (IsExpected(error) || Mode(job) == JobBatchMode.Check &&
                error is (System.Xml.XmlException or System.Runtime.InteropServices.ExternalException))
            {
                return new(job, url, null, null, null, error.Message, error, jobToken.IsCancellationRequested);
            }
        }

        bool Defer(XElement job, Exception? error)
        {
            if (Mode(job) == JobBatchMode.Check || error is null || !IsTransient(error) || !deferredRetries.Add(job))
                return false;
            var name = (string?)job.Element("Name") ?? "Job";
            priority?.Defer(job);
            log($"{name}: Temporary failure; retrying after the remaining jobs.");
            report(job, "Waiting to retry", null);
            return true;
        }

        async Task FlushAsync(bool drain = true, bool allowDeferredRetry = true)
        {
            while (active.Count != 0)
            {
                var finished = await Task.WhenAny(active);
                active.Remove(finished);
                var result = await finished;
                if (result.Canceled)
                {
                    if (!Removed(result.Job))
                    {
                        if (!token.IsCancellationRequested) skipped++;
                        report(result.Job, "Canceled", null);
                    }
                    if (!drain) return;
                    continue;
                }
                if (Removed(result.Job))
                {
                    skipped++;
                    report(result.Job, "Skipped (job removed by script)", null);
                }
                else if (result.Error is not null)
                {
                    if (allowDeferredRetry && Defer(result.Job, result.Failure))
                    {
                        if (!drain) return;
                        continue;
                    }
                    failed++;
                    await ReportFailureAsync(result.Job, result.Error, result.Output, result.Url, result.Failure);
                }
                else if (result.CheckMessage == "Skipped (disabled)")
                {
                    skipped++;
                    report(result.Job, result.CheckMessage, null);
                }
                else if (result.CheckMessage is { } message)
                {
                    checkedOnly++;
                    if (result.CheckKnown && directory is null && !token.IsCancellationRequested) JobHealth.Success(result.Job);
                    report(result.Job, message, null);
                    if (Mode(result.Job) != JobBatchMode.Check || checkMode is null)
                        await RefreshColumnsAsync(result.Job);
                }
                else if (result.Transfer == DownloadResult.Skipped)
                {
                    skipped++;
                    report(result.Job, "Update available (hook skipped download)", null);
                }
                else
                {
                    completed++;
                    if (directory is null && !token.IsCancellationRequested) JobHealth.Success(result.Job);
                    report(result.Job, result.Transfer == DownloadResult.Updated ? "Downloaded update" : "Download check complete",
                        File.Exists(result.Output) ? result.Output : null);
                    await RefreshColumnsAsync(result.Job);
                }
                if (afterJob is not null && !Removed(result.Job))
                {
                    token.ThrowIfCancellationRequested();
                    await afterJob(result.Job, result.Error is not null ? BatchJobOutcome.Failed
                        : result.Transfer == DownloadResult.Updated ? BatchJobOutcome.Updated : BatchJobOutcome.Unchanged);
                }
                if (!drain) return;
            }
        }

        // A promoted or appended action can have a smaller limit than the preceding action.
        // Count existing workers against it so the limits never stack.
        async Task WaitForSlotAsync(XElement job, bool retry)
        {
            while (active.Count >= Limit(job))
                await FlushAsync(drain: false, allowDeferredRetry: !retry);
            token.ThrowIfCancellationRequested();
        }

        async Task<JobResult> PipelineJobAsync(XElement job, LinkPrefetch.Result? warm)
        {
            // Dispatch covers resolution and transfer as one slot. Keep reservations
            // through failures/retries and completion to protect already-written outputs.
            if (Removed(job)) return new(job, null, null, null, null, null);
            if (JobToken(job).IsCancellationRequested) return new(job, null, null, null, null, null, Canceled: true);
            if (!EnabledForBatch(job)) return new(job, null, null, null, "Skipped (disabled)", null);
            IDisposable? lease;
            try { lease = await EnterAsync(job, wholeJob: true); }
            catch (OperationCanceledException) when (JobToken(job).IsCancellationRequested)
            {
                return new(job, null, null, null, null, null, Canceled: true);
            }
            using var slot = lease;
            if (Removed(job)) return new(job, null, null, null, null, null);
            if (CheckOnly(job, Mode(job))) return await CheckAsync(job);
            try
            {
                do { await PlanJobAsync(job, warm); warm = null; }
                while (!Removed(job) && !ReferenceEquals(revisions[job], job.Annotation<JobEdit>()));
            }
            catch (OperationCanceledException) when (JobToken(job).IsCancellationRequested || token.IsCancellationRequested)
            {
                return new(job, null, null, null, null, null, Canceled: true);
            }
            if (Removed(job)) return new(job, null, null, null, null, null);
            if (JobToken(job).IsCancellationRequested) return new(job, null, null, null, null, null, Canceled: true);
            if (planningErrors.TryGetValue(job, out var failure))
                return new(job, failure.Url, null, null, null, failure.Message, failure.Failure);
            if (!plans.TryGetValue(job, out var plan))
                return new(job, null, null, null, null, "Could not prepare a download destination.");
            if (!Reserve(plan))
                return new(job, plan.Url, plan.Output, null, null, $"Output path conflicts with another job: {Path.GetFileName(plan.Output)}");
            return await TransferAsync(plan);
        }

        async Task RunPipelineAsync()
        {
            LinkPrefetch? pending = null;
            var all = selected.ToList();
            XElement[] AddPending()
            {
                var extra = live!.TakeAdded();
                foreach (var job in extra)
                {
                    attached.Add(job);
                    all.Add(job);
                }
                return extra;
            }
            async IAsyncEnumerable<XElement> DispatchAsync(IEnumerable<XElement> queue, bool retry)
            {
                if (live is null || retry)
                {
                    foreach (var job in PendingOrder(queue)) yield return job;
                    yield break;
                }
                while (true)
                {
                    foreach (var job in live.Order(queue, item => item, true, AddPending))
                        yield return job;
                    // The final workers may still be busy with free slots available.
                    // Wake on a new selection without polling or restarting the batch.
                    if (active.Count == 0)
                    {
                        if (live.TryCloseIfEmpty()) yield break;
                        queue = Array.Empty<XElement>();
                        continue;
                    }
                    var slot = Task.WhenAny(active);
                    await Task.WhenAny(slot, live.Added);
                    token.ThrowIfCancellationRequested();
                    if (slot.IsCompleted) await FlushAsync(drain: false);
                    queue = Array.Empty<XElement>();
                }
            }
            async Task RunQueueAsync(IEnumerable<XElement> queue, bool retry)
            {
                var remaining = prefetch && !retry ? new HashSet<XElement>(selected) : null;
                await foreach (var job in DispatchAsync(queue, retry))
                {
                    if (Mode(job) != JobBatchMode.Check && EnabledForBatch(job)) usedDownloadMode = true;
                    remaining?.Remove(job);
                    LinkPrefetch.Result? warm = null;
                    if (pending is not null)
                    {
                        if (!Removed(job) && EnabledForBatch(job) && !CheckOnly(job, Mode(job)))
                            warm = await pending.TakeAsync(job);
                        await pending.DisposeAsync();
                        pending = null;
                    }
                    token.ThrowIfCancellationRequested();
                    var exclusive = DownloadOptions.ReadFlag(job, "ExclusiveDownload", fallback: false);
                    if (exclusive) await FlushAsync(allowDeferredRetry: !retry);
                    await WaitForSlotAsync(job, retry);
                    if (retry)
                    {
                        log($"Retrying {(string?)job.Element("Name")} after the remaining jobs.");
                        report(job, "Retrying", null);
                    }
                    if (exclusive) log($"Running exclusive download: {(string?)job.Element("Name")}.");
                    // A rate callback only signals the queue. Never access the job XML or
                    // change priority/dispatch state from a transfer worker.
                    if (!exclusive && Mode(job) != JobBatchMode.Check && remaining is { Count: > 0 } && active.Count + 1 == downloads)
                        Volatile.Write(ref nearEnd, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                    active.Add(PipelineJobAsync(job, warm));
                    if (nearEnd is { } signal)
                    {
                        var slot = Task.WhenAny(active);
                        await Task.WhenAny(slot, signal.Task);
                        Volatile.Write(ref nearEnd, null);
                        if (!slot.IsCompleted && !token.IsCancellationRequested)
                        {
                            var next = PendingOrder(selected.Where(remaining!.Contains), dispatch: false).First();
                            if (!Removed(next) && EnabledForBatch(next) && !JobToken(next).IsCancellationRequested
                                && !CheckOnly(next, Mode(next)) && LinkPrefetch.Eligible(next))
                            {
                                log($"Prefetching link for {(string?)next.Element("Name")}.");
                                pending = new LinkPrefetch(next, token, JobToken(next));
                            }
                        }
                    }
                    if (exclusive || active.Count >= Limit(job))
                        await FlushAsync(drain: exclusive, allowDeferredRetry: !retry);
                }
                await FlushAsync(allowDeferredRetry: !retry);
            }
            try
            {
                await RunQueueAsync(selected, retry: false);
                await RunQueueAsync(all.Where(deferredRetries.Contains), retry: true);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                if (live is not null) live.Accepting = false;
                if (pending is not null) await pending.DisposeAsync();
                if (active.Count != 0) await FlushAsync(allowDeferredRetry: false);
            }
        }

        // A changed operation may introduce or remove a destination. Drain ongoing work,
        // plan all pending mode changes together, and rebuild the path reservations before
        // any newly selected download can write. The originally dispatched job is fixed.
        bool ModeChanged(XElement job) => plannedModes.TryGetValue(job, out var planned) && planned != Mode(job);
        long processedModeRevision = 0;
        async Task ReplanModesAsync(XElement dispatched, bool allowDeferredRetry = true)
        {
            if (priority is null || directory is not null || priority.ModeRevision == processedModeRevision) return;
            XElement[] Changed() => selected.Where(job => !Removed(job) && !JobToken(job).IsCancellationRequested
                && (ReferenceEquals(job, dispatched) || priority.CanPrioritize(job)) && ModeChanged(job)).ToArray();
            var drained = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var revision = priority.ModeRevision;
                var changed = Changed();
                if (changed.Length == 0)
                {
                    if (priority.ModeRevision != revision) continue;
                    processedModeRevision = revision;
                    break;
                }
                if (!drained)
                {
                    await FlushAsync(allowDeferredRetry: allowDeferredRetry);
                    drained = true;
                    continue;
                }
                await JobBatches.RunAsync(changed, downloads, job => job, job => PlanJobAsync(job), token, priority, dispatch: false);
            }
            if (drained)
            {
                pathCounts = CountPaths();
                protectedPaths = ProtectPaths(pathCounts);
            }
        }

        if (pipeline)
            await RunPipelineAsync();
        else try
        {
            foreach (var job in PendingOrder(selected))
            {
                token.ThrowIfCancellationRequested();
                var exclusive = DownloadOptions.ReadFlag(job, "ExclusiveDownload", fallback: false);
                bool HasConflict(PlannedJob? item) => item is not null
                    && (pathCounts[item.Output].Skip(1).Any() || pathCounts[DirectDownload.GetStatePath(item.Output)].Skip(1).Any());
                if (exclusive || afterJob is not null)
                    await FlushAsync();

                await WaitForSlotAsync(job, retry: false);
                await ReplanModesAsync(job);
                plans.TryGetValue(job, out var plan);
                var conflicts = HasConflict(plan);
                if (!Removed(job) && !ReferenceEquals(revisions[job], job.Annotation<JobEdit>()))
                {
                    await FlushAsync();
                    do { await PlanJobAsync(job); }
                    while (!Removed(job) && !ReferenceEquals(revisions[job], job.Annotation<JobEdit>()));
                    await ReplanModesAsync(job);
                    pathCounts = CountPaths();
                    protectedPaths = ProtectPaths(pathCounts);
                    plans.TryGetValue(job, out plan);
                    conflicts = HasConflict(plan);
                    exclusive = DownloadOptions.ReadFlag(job, "ExclusiveDownload", fallback: false);
                }
                token.ThrowIfCancellationRequested();
                if (JobToken(job).IsCancellationRequested)
                {
                    skipped++;
                    report(job, "Canceled", null);
                    continue;
                }
                if (Removed(job))
                {
                    skipped++;
                    report(job, "Skipped (job removed by script)", null);
                    continue;
                }
                if (Mode(job) != JobBatchMode.Check && EnabledForBatch(job)) usedDownloadMode = true;
                if (plan is null)
                {
                    if (planningErrors.TryGetValue(job, out var failure))
                    {
                        if (Defer(job, failure.Failure))
                            continue;
                        failed++;
                        await ReportFailureAsync(job, failure.Message, url: failure.Url, failure: failure.Failure);
                    }
                    else if (!EnabledForBatch(job) || directory is not null)
                    {
                        skipped++;
                        report(job, EnabledForBatch(job) ? "Skipped (check-only)" : "Skipped (disabled)", null);
                    }
                    else
                    {
                        active.Add(CheckAsync(job));
                        if (afterJob is not null || exclusive || active.Count >= Limit(job))
                            await FlushAsync(drain: afterJob is not null || exclusive);
                        continue;
                    }
                    if (afterJob is not null && !Removed(job))
                    {
                        token.ThrowIfCancellationRequested();
                        await afterJob(job, planningErrors.ContainsKey(job) ? BatchJobOutcome.Failed : BatchJobOutcome.Unchanged);
                    }
                    continue;
                }
                if (conflicts)
                {
                    failed++;
                    await ReportFailureAsync(plan.Job, $"Output path conflicts with another job: {Path.GetFileName(plan.Output)}", plan.Output, plan.Url);
                    if (afterJob is not null && !Removed(job))
                    {
                        token.ThrowIfCancellationRequested();
                        await afterJob(job, BatchJobOutcome.Failed);
                    }
                    continue;
                }

                if (exclusive)
                    log($"Running exclusive download: {(string?)plan.Job.Element("Name")}.");
                active.Add(TransferAsync(plan));
                if (afterJob is not null || exclusive || active.Count >= Limit(job))
                    await FlushAsync(drain: afterJob is not null || exclusive);
            }
            await FlushAsync();

            // Give transient failures one fresh attempt after the normal queue has drained. Planning is
            // repeated so expiring URLs, DNS results, cookies, and source metadata are refreshed as well.
            foreach (var job in PendingOrder(selected.Where(deferredRetries.Contains)))
            {
                token.ThrowIfCancellationRequested();
                if (Removed(job))
                    continue;

                var exclusive = DownloadOptions.ReadFlag(job, "ExclusiveDownload", fallback: false);
                if (exclusive || afterJob is not null)
                    await FlushAsync(allowDeferredRetry: false);
                await WaitForSlotAsync(job, retry: true);
                await ReplanModesAsync(job, allowDeferredRetry: false);

                log($"Retrying {(string?)job.Element("Name") ?? "job"} after the remaining jobs.");
                report(job, "Retrying", null);
                await PlanJobAsync(job);
                await ReplanModesAsync(job, allowDeferredRetry: false);
                if (JobToken(job).IsCancellationRequested)
                {
                    skipped++;
                    report(job, "Canceled", null);
                    continue;
                }
                pathCounts = CountPaths();
                protectedPaths = ProtectPaths(pathCounts);
                plans.TryGetValue(job, out var plan);
                if (Mode(job) != JobBatchMode.Check && EnabledForBatch(job)) usedDownloadMode = true;

                if (planningErrors.TryGetValue(job, out var failure))
                {
                    failed++;
                    await ReportFailureAsync(job, failure.Message, url: failure.Url, failure: failure.Failure);
                    if (afterJob is not null && !Removed(job))
                        await afterJob(job, BatchJobOutcome.Failed);
                    continue;
                }

                if (plan is null)
                    active.Add(CheckAsync(job));
                else if (pathCounts[plan.Output].Skip(1).Any() || pathCounts[DirectDownload.GetStatePath(plan.Output)].Skip(1).Any())
                {
                    failed++;
                    await ReportFailureAsync(job, $"Output path conflicts with another job: {Path.GetFileName(plan.Output)}", plan.Output, plan.Url);
                    if (afterJob is not null && !Removed(job))
                        await afterJob(job, BatchJobOutcome.Failed);
                    continue;
                }
                else
                    active.Add(TransferAsync(plan));

                if (afterJob is not null || exclusive || active.Count >= Limit(job))
                    await FlushAsync(drain: afterJob is not null || exclusive, allowDeferredRetry: false);
            }
            await FlushAsync(allowDeferredRetry: false);
        }
        finally
        {
            // A canceled batch must drain workers before the profile can be replaced.
            if (active.Count != 0)
                await FlushAsync(allowDeferredRetry: false);
        }

        token.ThrowIfCancellationRequested();
        if (hooks && usedDownloadMode && completionRoot is not null)
        {
            try
            {
                if (ScriptHook.ReadWorkspace(completionRoot, "ExecuteBatchCommand", "Batch completion") is { } hook)
                    await hook.RunAsync(completionRoot, null, null, token, log, workingDirectory: workingDirectory);
            }
            catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
            {
                failed++;
                reportError?.Invoke(null, $"Batch completion hook: {error.Message}");
                log($"Batch completion hook failed: {error.Message}");
            }
        }
        token.ThrowIfCancellationRequested();
        if (directory is null && usedDownloadMode)
            log($"Checked {checkedOnly} check-only job(s).");
        if (usedDownloadMode) log($"Completed {completed}, failed {failed}, skipped {skipped}.");
        return failed;
    }

    internal static bool IsSafeFileName(string name) =>
        name.Length > 0 && !name.StartsWith('.') && !name.EndsWith(' ') && !name.EndsWith('.')
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !IsReservedName(name);

    internal static bool IsReservedName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789\u00b9\u00b2\u00b3".Contains(stem[^1]));
    }

    private static bool IsExpected(Exception error) => error is
        HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
        or OperationCanceledException or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception;

    private static bool IsTransient(Exception error)
    {
        if (error is TimeoutException)
            return true;
        if (error is OperationCanceledException)
            return false;
        if (error is HttpRequestException http)
        {
            if (http.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                return true;
            return http.StatusCode is null && http.HttpRequestError is
                HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ResponseEnded
                or HttpRequestError.HttpProtocolError;
        }
        return error.InnerException is not null && IsTransient(error.InnerException);
    }
}
