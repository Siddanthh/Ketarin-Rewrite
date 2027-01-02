using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;

internal static class CrossOperationPriorityTests
{
    internal static async Task VerifyLimitsAsync()
    {
        var jobs = Enumerable.Range(1, 6).Select(i => new XElement("ApplicationJob", new XElement("Name", i))).ToArray();
        var settings = new XElement("DownloadSettings");
        var doc = new XDocument(new XElement("Jobs", settings, jobs));
        async Task Verify(int checks, int downloads)
        {
            if (JobBatches.Parallelism(jobs[0], true) != checks || JobBatches.Parallelism(jobs[0], false) != downloads)
                throw new Exception("Incorrect check or download limit.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = 0;
            var live = new JobBatchPriority(jobs) { Accepting = true };
            var batch = BatchDownload.RunAsync(jobs, null, null, false, timeout.Token, _ => { }, (_, _, _) => { },
                priority: live, initialCheck: true, checkMode: async (_, token) =>
                {
                    Interlocked.Increment(ref started);
                    await gate.Task.WaitAsync(token);
                    return (0, "No change");
                });
            // Each worker stops at the gate until the first wave has filled its slots.
            var firstWave = Volatile.Read(ref started);
            gate.SetResult();
            if (await batch != 0 || firstWave != checks || started != jobs.Length)
                throw new Exception($"Expected {checks} concurrent checks, got {firstWave}.");
        }
        await Verify(4, 2);
        settings.SetElementValue("ThreadCount", 1);
        await Verify(4, 1);
        WorkspaceDefaults.SetIndividualOverrides(doc.Root!);
        WorkspaceDefaults.Attach(doc, new XElement("WorkspaceSettings", new XElement("DownloadSettings",
            new XElement("CheckThreadCount", 3), new XElement("ThreadCount", 5))));
        await Verify(3, 1);
        settings.SetElementValue("CheckThreadCount", 2);
        settings.Element("ThreadCount")!.Remove();
        await Verify(2, 5);
    }

    private static async Task VerifySharedLimitsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var limits = new SharedJobLimits(new XElement("DownloadSettings",
            new XElement("CheckThreadCount", 1), new XElement("ThreadCount", 1)));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = new ConcurrentQueue<string>();
        Task<int> Profile(string name, CancellationToken jobToken)
        {
            var job = new XElement("ApplicationJob", new XElement("Name", name));
            var workspace = new XDocument(new XElement("Jobs", job));
            return BatchDownload.RunAsync([job], null, null, false, timeout.Token, _ => { }, (_, _, _) => { },
                workspace: workspace, priority: new JobBatchPriority([job]) { Accepting = true },
                initialCheck: true, sharedLimits: limits, jobCancellation: _ => jobToken,
                checkMode: async (_, token) =>
                {
                    starts.Enqueue(name);
                    await release.Task.WaitAsync(token);
                    return (0, "No change");
                });
        }

        var first = Profile("first", timeout.Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var waiting = Profile("canceled", cancel.Token);
        cancel.Cancel();
        await waiting.WaitAsync(timeout.Token);
        var next = Profile("next", timeout.Token);
        if (!starts.SequenceEqual(["first"]) || next.IsCompleted)
            throw new Exception("Another profile bypassed the shared check limit.");
        // Downloads have their own pool even while checks are saturated.
        using (await limits.EnterAsync(false, timeout.Token))
        {
            var blocked = limits.EnterAsync(false, timeout.Token);
            if (blocked.IsCompleted) throw new Exception("Shared download limit ignored.");
            release.SetResult();
            if ((await Task.WhenAll(first, next)).Any(n => n != 0) || !starts.SequenceEqual(["first", "next"]))
                throw new Exception("Check slots leaked or a canceled profile ran.");
            timeout.Cancel();
            try { using var unexpected = await blocked; throw new Exception("Canceled download entered."); }
            catch (OperationCanceledException) { }
        }
    }

    internal static async Task VerifyFinalAppendAsync()
    {
        foreach (var mode in Enum.GetValues<JobBatchMode>())
        {
            var first = new XElement("ApplicationJob", new XElement("Name", "first"));
            var late = new XElement("ApplicationJob", new XElement("Name", "late"));
            var workspace = new XDocument(new XElement("Jobs", first, late));

            // Force the interleaving between the last empty drain and closing admission.
            var queue = new JobBatchPriority([first]) { Accepting = true };
            if (queue.Order([first], x => x, true, queue.TakeAdded).Single() != first ||
                !queue.Append(late, mode) || queue.TryCloseIfEmpty() || queue.Append(late, mode) ||
                queue.Order(Array.Empty<XElement>(), x => x, true, queue.TakeAdded).Single() != late ||
                queue.ModeFor(late) != mode || !queue.TryCloseIfEmpty() || queue.Accepting ||
                queue.Append(new XElement("ApplicationJob"), mode))
                throw new Exception($"Final {mode} addition was lost, duplicated or accepted after close.");

            // No URLs: exercise real dispatch and reporting without transferring packages.
            var live = new JobBatchPriority([first]) { Accepting = true };
            var reports = new List<XElement>();
            var failed = await BatchDownload.RunAsync([first], null, null, false, default, _ => { },
                (job, _, _) =>
                {
                    reports.Add(job);
                    if (job == first && !live.Append(late, mode)) throw new Exception("Final append rejected.");
                }, workspace: workspace, priority: live, initialCheck: true,
                checkMode: (_, _) => Task.FromResult(((int?)0, "No change")));
            if (failed != 0 || !reports.SequenceEqual([first, late]) || live.ModeFor(late) != mode ||
                live.CanPrioritize(late) || live.Accepting)
                throw new Exception($"Final {mode} addition did not complete exactly once.");
        }
    }

    internal static async Task RunAsync()
    {
        await VerifyLimitsAsync();
        await VerifySharedLimitsAsync();
        await VerifyFinalAppendAsync();
        var folder = Directory.CreateTempSubdirectory("ketarin-mode-priority-").FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = new ConcurrentQueue<(string Method, string Path)>();
        var transferEntered = Signal();
        var releaseTransfer = Signal();
        var prematureTransfer = false;
        var secondCheckReleased = false;
        async Task Serve(TcpClient client)
        {
            using (client)
            try
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var line = await reader.ReadLineAsync(timeout.Token);
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                if (line is null) return;
                var pieces = line.Split(' ');
                var request = (Method: pieces[0], Path: pieces[1]);
                requests.Enqueue(request);
                if (request.Path == "/check-D.bin" && !Volatile.Read(ref secondCheckReleased))
                    Volatile.Write(ref prematureTransfer, true);
                if (request is ("GET", "/update-A.bin"))
                {
                    transferEntered.TrySetResult();
                    await releaseTransfer.Task.WaitAsync(timeout.Token);
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 7\r\nLast-Modified: Thu, 12 Mar 2026 08:00:00 GMT\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
                if (request.Method != "HEAD") await stream.WriteAsync("package"u8.ToArray(), timeout.Token);
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException) { }
        }
        var server = Task.Run(async () =>
        {
            try
            {
                while (!timeout.IsCancellationRequested)
                    _ = Serve(await listener.AcceptTcpClientAsync(timeout.Token));
            }
            catch (OperationCanceledException) { }
        });
        try
        {
            XElement[] MakeJobs(string prefix, int count, int parallel, bool conflict = false)
            {
                var jobs = Enumerable.Range(0, count).Select(i =>
                {
                    var name = prefix + "-" + (char)('A' + i);
                    var target = conflict && i > 0 ? prefix + "-same.bin" : name + ".bin";
                    return new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                        new XElement("Name", name), new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/{name}.bin"),
                        new XElement("TargetPath", Path.Combine(folder, target)));
                }).ToArray();
                _ = new XDocument(new XElement("Jobs",
                    new XElement("DownloadSettings", new XElement("ThreadCount", parallel), new XElement("CheckThreadCount", parallel), new XElement("RetryCount", 0)), jobs));
                return jobs;
            }
            async Task Wait(Task task) => await task.WaitAsync(timeout.Token);
            static void Assert(bool value, string message)
            {
                if (!value) throw new Exception(message);
            }
            string Output(string name) => Path.Combine(folder, name + ".bin");
            bool Exists(string name) => File.Exists(Output(name));
            string Name(XElement job) => (string)job.Element("Name")!;

            // A live queue can switch from two checks to a single download slot.
            var mixed = MakeJobs("mixed", 3, 1);
            mixed[0].Parent!.Element("DownloadSettings")!.SetElementValue("CheckThreadCount", 2);
            var live = new JobBatchPriority(mixed.Take(2)) { Accepting = true };
            var releaseChecks = Signal();
            var checksReported = 0;
            var reportsAtDownload = -1;
            var mixedRun = BatchDownload.RunAsync(mixed.Take(2), null, null, false, timeout.Token, _ => { },
                (job, _, _) => { if (job != mixed[2]) checksReported++; }, priority: live, initialCheck: true,
                reportPreparing: (job, preparing) =>
                {
                    if (preparing && job == mixed[2]) reportsAtDownload = checksReported;
                },
                checkMode: async (_, token) =>
                {
                    await releaseChecks.Task.WaitAsync(token);
                    return (0, "No change");
                });
            Assert(live.Append(mixed[2], JobBatchMode.ForceDownload), "Could not append a forced download.");
            releaseChecks.SetResult();
            Assert(await mixedRun.WaitAsync(timeout.Token) == 0 && reportsAtDownload == 2 && Exists("mixed-C"),
                "Appended Force download ignored the smaller download limit.");

            // Newly promoted downloads must wait until ongoing checks drain, including
            // when another worker has already completed and a slot becomes available.
            var checkJobs = MakeJobs("check", 4, 2);
            checkJobs[3].SetElementValue("CheckForUpdatesOnly", true);
            var checkPriority = new JobBatchPriority(checkJobs);
            var first = Signal(); var second = Signal(); var firstDone = Signal();
            var releaseFirst = Signal(); var releaseSecond = Signal();
            var checks = new ConcurrentQueue<XElement>();
            var checkLog = new ConcurrentQueue<string>();
            var checkRun = BatchDownload.RunAsync(checkJobs, null, null, false, timeout.Token, checkLog.Enqueue,
                (job, result, _) => { checkLog.Enqueue($"{Name(job)}: {result}"); if (job == checkJobs[0]) firstDone.TrySetResult(); },
                priority: checkPriority, initialCheck: true, checkMode: async (job, token) =>
                {
                    checks.Enqueue(job);
                    if (job == checkJobs[0]) { first.TrySetResult(); await releaseFirst.Task.WaitAsync(token); }
                    if (job == checkJobs[1]) { second.TrySetResult(); await releaseSecond.Task.WaitAsync(token); }
                    return (1, "Update available");
                });
            await Wait(Task.WhenAll(first.Task, second.Task));
            Assert(checkPriority.Promote([checkJobs[0], checkJobs[3], new XElement("ApplicationJob")], JobBatchMode.ForceDownload).SequenceEqual([checkJobs[3]]),
                "Mode override accepted an active or out-of-batch job.");
            releaseFirst.SetResult();
            await Wait(firstDone.Task);
            await Task.Delay(100, timeout.Token);
            Volatile.Write(ref secondCheckReleased, true);
            releaseSecond.SetResult();
            var failures = await checkRun.WaitAsync(timeout.Token);
            Assert(failures == 0 && Exists("check-D") && !Exists("check-A") && !Exists("check-B") && !Exists("check-C"),
                "Check-to-force did not download exactly the promoted job. " + string.Join(Environment.NewLine, checkLog));
            Assert(!prematureTransfer && checks.Count == 3 && !checks.Contains(checkJobs[3]),
                "A promoted download overlapped unsettled checks or was checked twice.");

            // Multiple newly promoted jobs with the same destination are planned BEFORE
            // either writes. No file may be created when the new plans conflict.
            var conflictJobs = MakeJobs("conflict", 3, 1, conflict: true);
            var conflictPriority = new JobBatchPriority(conflictJobs);
            var conflictEntered = Signal(); var conflictRelease = Signal();
            var errors = new ConcurrentQueue<string>();
            var conflictRun = BatchDownload.RunAsync(conflictJobs, null, null, false, timeout.Token, _ => { }, (_, _, _) => { },
                reportError: (_, error) => errors.Enqueue(error), priority: conflictPriority, initialCheck: true,
                checkMode: async (job, token) =>
                {
                    conflictEntered.TrySetResult();
                    await conflictRelease.Task.WaitAsync(token);
                    return (0, "No change found");
                });
            await Wait(conflictEntered.Task);
            Assert(conflictPriority.Promote(conflictJobs.Skip(1), JobBatchMode.Update).Length == 2,
                "Pending conflicting jobs were not accepted for preflight.");
            conflictRelease.SetResult();
            Assert(await conflictRun.WaitAsync(timeout.Token) == 2 && errors.Count == 2 &&
                errors.All(message => message.Contains("Output path conflicts", StringComparison.Ordinal)) &&
                !Exists("conflict-same") && !requests.Any(request => request.Method == "GET" && request.Path.StartsWith("/conflict-")),
                "Conflicting newly promoted jobs were not rejected before writing.");

            // An update can become a check without writing, and a check-only job can
            // become a forced download, with the same active batch and destinations.
            var updateJobs = MakeJobs("update", 3, 1);
            updateJobs[1].SetElementValue("CheckForUpdatesOnly", true);
            var updatePriority = new JobBatchPriority(updateJobs);
            var explicitChecks = new ConcurrentQueue<string>();
            var updateRun = BatchDownload.RunAsync(updateJobs, null, null, false, timeout.Token, _ => { }, (_, _, _) => { },
                priority: updatePriority, checkMode: (job, _) =>
                {
                    explicitChecks.Enqueue(Name(job));
                    return Task.FromResult<(int?, string)>((1, "Update available"));
                });
            await Wait(transferEntered.Task);
            updatePriority.Promote([updateJobs[1]], JobBatchMode.ForceDownload);
            updatePriority.Promote([updateJobs[2]], JobBatchMode.Check);
            releaseTransfer.SetResult();
            Assert(await updateRun.WaitAsync(timeout.Token) == 0 && Exists("update-A") && Exists("update-B") &&
                !Exists("update-C") && explicitChecks.SequenceEqual(["update-C"]),
                "Update-to-check or update-to-force changed the wrong job or downloaded a check-only request.");
            Assert(!updateJobs.Any(updatePriority.CanPrioritize), "A finished batch retained pending mode changes.");
            Console.WriteLine("PASS: cross-operation priority, active-worker drain, conflict preflight, check-only force and pending-only scope.");
        }
        finally
        {
            timeout.Cancel();
            releaseTransfer.TrySetResult();
            listener.Stop();
            try { await server; } catch (SocketException) { }
            Directory.Delete(folder, recursive: true);
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
