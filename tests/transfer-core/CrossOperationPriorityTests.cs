using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;

internal static class CrossOperationPriorityTests
{
    internal static async Task RunAsync()
    {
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
                    new XElement("DownloadSettings", new XElement("ThreadCount", parallel), new XElement("RetryCount", 0)), jobs));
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
