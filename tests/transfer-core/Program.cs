using System.Buffers.Binary;
using System.Text;
if (Environment.GetEnvironmentVariable("KETARIN_TEST_ROLLBACK") == "1")
{
    await RollbackTests.RunAsync();
    return;
}
if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETTINGS_INHERITANCE") == "1")
{
    WorkspaceArchitectureTests.VerifySettingsInheritance();
    return;
}
if (Environment.GetEnvironmentVariable("KETARIN_TEST_LEGACY_CLEANUP_DB") is { Length: > 0 } legacyDb)
{
    await WorkspaceArchitectureTests.VerifyLegacyCleanup(legacyDb);
    return;
}
static byte[] Number(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b,v); return b; }
static byte[] Bytes(string value) { var data = Encoding.UTF8.GetBytes(value); return [..Number((uint)data.Length), ..data]; }
static byte[] Packet(byte type, params byte[][] fields) { byte[] content = [type, ..fields.SelectMany(x=>x)]; return [..Number((uint)content.Length), ..content]; }
using var requests = new MemoryStream();
using var replies = new MemoryStream([..Packet(2,Number(3)), ..Packet(105,Number(1),Number(9),Number(0),Number(42),Number(1),Number(1700000000))]);
var (size, modified) = await SftpMetadata.ReadAsync(requests,replies,"/fixture.bin",default);
if(size!=42 || modified?.ToUnixTimeSeconds()!=1700000000) throw new Exception("Metadata mismatch");
using var listing = new MemoryStream([..Packet(2,Number(3)), ..Packet(102,Number(1),Bytes("handle")), ..Packet(104,Number(2),Number(1),Bytes("fixture.bin"),Bytes("-rw-r--r-- fixture.bin"),Number(0)), ..Packet(101,Number(3),Number(1)), ..Packet(101,Number(4),Number(0))]);
if(!(await SftpMetadata.ListAsync(requests,listing,"/",default)).Contains("fixture.bin")) throw new Exception("Listing mismatch");
var uri=TransferUri.Parse(new Uri("sftp://fixture:sample%3Apassword@127.0.0.1:2222/fixture.bin"));
var command=FileTransferHandler.ScpCommand(uri,"file.tmp",10);
if(command.ArgumentList.Any(x=>x.Contains("sample") || x.Contains("password@")) || !command.ArgumentList.Contains("StrictHostKeyChecking=yes") || command.Environment["KETARIN_SSH_ASKPASS_PASSWORD"]!="sample:password") throw new Exception("SSH credentials or host verification configuration is incorrect");
Console.WriteLine("PASS: SFTP metadata and directory protocol packets, SSH password isolation and strict host key options.");


// No live network requests or real credentials are used by these fixtures.
var secrets = new Uri("https://example.invalid:443/download?size=5&sig=sample-secret#sample-fragment");
if (DownloadRequest.SafeDisplayUrl(secrets).Contains("sample-")) throw new Exception("Signed URL leaked into diagnostics.");
var credentials = new Uri("ftp://sample-user:sample-password@example.invalid/file.zip");
if (DownloadRequest.SafeDisplayUrl(credentials).Contains("sample-")) throw new Exception("Transfer credentials leaked.");
var ordinary = new Uri("https://example.invalid/files/?C=M;O=D");
if (DownloadRequest.SafeDisplayUrl(ordinary) != ordinary.AbsoluteUri) throw new Exception("Ordinary URL query disappeared.");
using (var response = new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden))
{
    try { DownloadRequest.EnsureSuccess(response, secrets); throw new Exception("HTTP error not reported."); }
    catch (HttpRequestException error)
    {
        if (error.Message.Contains("sample-") || !error.Message.Contains("example.invalid/download"))
            throw new Exception("HTTP error did not redact credentials.");
    }
}
using (var client = new HttpClient(new FileTransferHandler(new RedirectFixture(), 10)))
using (var request = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/start"))
{
    request.Headers.Authorization = new("Bearer", "sample-auth");
    request.Headers.TryAddWithoutValidation("Proxy-Authorization", "Basic sample-proxy");
    request.Headers.TryAddWithoutValidation("Cookie", "session=sample-cookie");
    request.Headers.Host = "example.invalid";
    request.Headers.Referrer = new Uri("https://example.invalid/private?token=sample-referrer");
    using var response = await client.SendAsync(request);
    if (!response.IsSuccessStatusCode) throw new Exception("Redirect failed.");
}

// A deliberately short content stream with a declared length must fail before commit.
using (var content = new ByteArrayContent([1, 2]))
using (var destination = new MemoryStream())
{
    content.Headers.ContentLength = 3;
    var copy = typeof(DirectDownload).GetMethod("CopyWithIdleTimeoutAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    Action<string> log = _ => { };
    try
    {
        await (Task)copy.Invoke(null, [content, destination, TimeSpan.FromSeconds(1), CancellationToken.None,
            log, null, ReadOnlyMemory<byte>.Empty, null])!;
        throw new Exception("Incomplete download returned success.");
    }
    catch (HttpIOException error) when (error.HttpRequestError == HttpRequestError.ResponseEnded) { }
}

if (OperatingSystem.IsWindows())
{
    var folder = Directory.CreateTempSubdirectory("ketarin-archive-security-").FullName;
    try
    {
        var archive = Path.Combine(folder, "fixture.zip");
        var target = Path.Combine(folder, "installed");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "valid.txt"), "original");
        foreach (var invalid in new[] { "../outside.txt", "NUL.txt", "folder/COM1.bin", "folder/../x.txt", "folder/evil.txt:stream", "link" })
        {
            using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
            {
                void AddBad()
                {
                    var bad = zip.CreateEntry(invalid);
                    if (invalid == "link") bad.ExternalAttributes = unchecked((int)0xA1FF0000);
                    using var badWriter = new StreamWriter(bad.Open()); badWriter.Write("fixture");
                }
                if (invalid == "link") AddBad();
                var good = zip.CreateEntry("valid.txt");
                using (var writer = new StreamWriter(good.Open())) writer.Write("replacement");
                if (invalid != "link") AddBad();
            }
            try
            {
                await ArchiveSetup.ExtractAsync(archive, target, "valid.txt", "", false, true, false,
                    new System.Xml.Linq.XElement("ApplicationJob"), default, _ => { });
                throw new Exception("Unsafe archive was accepted: " + invalid);
            }
            catch (InvalidDataException error)
            {
                if (!error.Message.Contains("Unsafe archive path") && !error.Message.Contains("symbolic link"))
                    throw new Exception("Unsafe ZIP reached fallback or failed for an unexpected reason.", error);
                if (File.ReadAllText(Path.Combine(target, "valid.txt")) != "original" || File.Exists(Path.Combine(folder, "outside.txt")))
                    throw new Exception("Unsafe archive modified files.");
            }
            File.Delete(archive);
        }
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "ffmpeg/bin/avcodec-62.dll", "ffmpeg/bin/AVUTIL-60.DLL", "ffmpeg/bin/ffmpeg.exe",
                "ffmpeg/bin/avcodec-helper.dll", "ffmpeg/doc/readme.txt" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(name);
            }
        }
        await ArchiveSetup.ExtractAsync(archive, target, "avcodec-*.dll;avutil-*.dll;ffmpeg.exe", "avcodec-helper.dll", true, true, false,
            new System.Xml.Linq.XElement("ApplicationJob"), default, _ => { });
        if (!File.Exists(Path.Combine(target, "avcodec-62.dll")) || !File.Exists(Path.Combine(target, "AVUTIL-60.DLL"))
            || !File.Exists(Path.Combine(target, "ffmpeg.exe")) || File.Exists(Path.Combine(target, "avcodec-helper.dll"))
            || File.Exists(Path.Combine(target, "readme.txt")))
            throw new Exception("Wildcard archive inclusion, exclusion or flattening failed.");
        Console.WriteLine("PASS: archive filename wildcards, semicolon patterns, case-insensitive matches, exclusion and flattening.");
    }
    finally { Directory.Delete(folder, true); }
}
Console.WriteLine("PASS: sensitive URL redaction, cross-origin redirect headers, and unsafe/excluded ZIP entries.");

// Exercise the shared one-shot operations without contacting any external server.
var sharedJob = System.Xml.Linq.XElement.Parse("""
    <ApplicationJob><SourceType>FixedUrl</SourceType>
    <FixedDownloadUrl>https://example.invalid/app-{version}.zip</FixedDownloadUrl>
    <Variables><item><key><string>version</string></key><value><UrlVariable>
    <VariableType>Textual</VariableType><TextualContent>v2.1</TextualContent>
    </UrlVariable></value></item></Variables></ApplicationJob>
    """);
Action<string> quiet = _ => { };
if (await JobVariables.ResolveJobValueAsync(sharedJob, "version", default, quiet) != "v2.1"
    || (await JobVariables.ResolveJobDownloadAsync(sharedJob, default, quiet)).AbsoluteUri != "https://example.invalid/app-v2.1.zip")
    throw new Exception("One-shot resolution mismatch.");
foreach (var (local, expected) in new[] { ("2.0", 1), ("2.1.0", 0), ("2.2", -1) })
{
    var (comparison, available) = await FileUpdateCheck.CompareVersionAsync(sharedJob, "version", local, default, quiet);
    if (Math.Sign(comparison) != expected || available != "v2.1") throw new Exception("Shared version comparison mismatch.");
}
var prerequisite = Guid.NewGuid();
sharedJob.SetAttributeValue("Guid", prerequisite);
var required = new HashSet<Guid> { prerequisite };
if (!JobDependencies.MustSkipAfterDownloadFailure(sharedJob, required)
    || JobDependencies.MustSkipAfterDownloadFailure(sharedJob, new HashSet<Guid>()))
    throw new Exception("Shared prerequisite download policy mismatch.");
sharedJob.Add(new System.Xml.Linq.XElement("InstallDependencies", new System.Xml.Linq.XElement("Job", Guid.NewGuid())));
if (!JobDependencies.MustSkipAfterDownloadFailure(sharedJob, new HashSet<Guid>()))
    throw new Exception("Dependent job should not install after a failed download.");
Console.WriteLine("PASS: shared URL/variable resolution, version comparison, and dependency download policy.");

// Check regular and missing descendants; optionally exercise a real link where the host permits creation.
var pathFixture = Directory.CreateTempSubdirectory("ketarin-path-guard-").FullName;
try
{
    var ordinaryPath = Path.Combine(pathFixture, "regular");
    Directory.CreateDirectory(ordinaryPath);
    SetupPathSafety.EnsureNoLinks(Path.Combine(ordinaryPath, "missing", "file"), "Refused: ");
    var link = Path.Combine(pathFixture, "link");
    bool created = false;
    try { Directory.CreateSymbolicLink(link, ordinaryPath); created = true; }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
    { Console.WriteLine("SKIP: host does not allow creating a directory symbolic link."); }
    if (created)
    {
        try
        {
            SetupPathSafety.EnsureNoLinks(Path.Combine(link, "missing", "file"), "Refused: ");
            throw new Exception("Linked ancestor was accepted.");
        }
        catch (InvalidDataException error) when (error.Message == "Refused: " + link) { }
        finally { Directory.Delete(link); }
        Console.WriteLine("PASS: shared setup link guard refuses linked ancestors.");
    }
}
finally { Directory.Delete(pathFixture, true); }

// A single job canceled while resolving must not abort or fail the remaining batch.
using (var individual = new CancellationTokenSource())
{
    var firstJob = new System.Xml.Linq.XElement("ApplicationJob",
        new System.Xml.Linq.XElement("Name", "Canceled during planning"),
        new System.Xml.Linq.XElement("FixedDownloadUrl", "https://example.invalid/file.zip"),
        new System.Xml.Linq.XElement("TargetPath", Path.Combine(Path.GetTempPath(), "ketarin-cancel-fixture.zip")));
    var secondJob = new System.Xml.Linq.XElement("ApplicationJob",
        new System.Xml.Linq.XElement("Name", "Next job"), new System.Xml.Linq.XElement("Enabled", false));
    var reports = new List<(System.Xml.Linq.XElement Job,string Result)>();
    var errors = await BatchDownload.RunAsync([firstJob, secondJob], null, null, false, default, _ => {},
        (job, result, _) => reports.Add((job, result)),
        reportPreparing: (job, preparing) => { if (job == firstJob && preparing) individual.Cancel(); },
        jobCancellation: job => job == firstJob ? individual.Token : default);
    if (errors != 0 || !reports.Any(r => r.Job == firstJob && r.Result == "Canceled") ||
        !reports.Any(r => r.Job == secondJob && r.Result.StartsWith("Skipped")))
        throw new Exception("Canceling one job stopped or failed the remaining batch.");
}
Console.WriteLine("PASS: per-job planning cancellation leaves the batch running.");
// Clone configuration without claiming the source job's downloaded file.
{
    var original = System.Xml.Linq.XElement.Parse("""
        <ApplicationJob xmlns:r="urn:ketarin:rewrite" r:currentVersion="1" r:sourceVersion="1">
          <Name>App</Name><PreviousLocation>C:\fixture.zip</PreviousLocation><LastFileSize>100</LastFileSize>
          <TargetPath>C:\folder\</TargetPath><DownloadedVersions/><JobHealth/>
          <Variables><item><key><string>ver</string></key><value><UrlVariable><TextualContent>test</TextualContent><CachedContent>1</CachedContent></UrlVariable></value></item></Variables>
        </ApplicationJob>
        """);
    var copy = JobTemplate.Duplicate(original);
    if (copy.Element("PreviousLocation") is not null || copy.Element("LastFileSize") is not null ||
        copy.Descendants("CachedContent").Any() || copy.Attribute(BackupFile.CurrentVersionAttribute) is not null ||
        copy.Element("TargetPath")?.Value != original.Element("TargetPath")?.Value || original.Element("PreviousLocation") is null)
        throw new Exception("Duplicating a job did not isolate its saved download metadata.");
    var unused = BackupAudit.PossiblyUnusedVariables(copy);
    if (!unused.Contains("ver")) throw new Exception("Unused variable not detected.");
    copy.SetElementValue("FixedDownloadUrl", "https://example.invalid/{ver}");
    if (BackupAudit.PossiblyUnusedVariables(copy).Contains("ver")) throw new Exception("Referenced variable was flagged.");
}
// Disable an instruction without deleting its data; an explicit single-step preview can still build it.
{
    var job = System.Xml.Linq.XElement.Parse("""
        <ApplicationJob xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <SetupInstructions>
            <SetupInstruction xsi:type="CopyFileInstruction"><Enabled>false</Enabled><Target>unused.zip</Target></SetupInstruction>
            <SetupInstruction xsi:type="CopyFileInstruction"><Description>Named step</Description><Target>enabled.zip</Target></SetupInstruction>
          </SetupInstructions>
        </ApplicationJob>
        """);
    var package = Path.GetTempFileName();
    try
    {
        var plan = await SetupPlan.BuildAsync(job, package, default, _ => {}, resolveAtExecution: true);
        if (plan.Count != 1 || !plan[0].Description.StartsWith("Named step:")) throw new Exception("Disabled step or description not respected.");
        var explicitStep = job.Element("SetupInstructions")!.Elements().First();
        if ((await SetupPlan.BuildAsync(job, package, default, _ => {}, instruction: explicitStep, resolveAtExecution: true)).Count != 1)
            throw new Exception("Manual selected-step preview lost the step.");
    }
    finally { File.Delete(package); }
}
Console.WriteLine("PASS: duplicate metadata isolation, unused-variable review, disabled setup steps and descriptions.");
WorkspaceArchitectureTests.Run();
await GitHubRepositorySourceTests.Run();
await GitHubReleaseChannelTests.Run();
await SecurityAuditTests.RunAsync();
if (OperatingSystem.IsWindows())
{
    var folder = Directory.CreateTempSubdirectory("ketarin-script-cleanup-").FullName;
    var messages = new List<string>();
    try
    {
        using (var locked = File.Open(Path.Combine(folder, "locked.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            ScriptHook.CleanupTemporaryDirectory(folder, messages.Add);
            if (!Directory.Exists(folder) || !messages.Any(message => message.Contains("Could not clean up")))
                throw new Exception("Script cleanup should report a locked directory without throwing.");
        }
        ScriptHook.CleanupTemporaryDirectory(folder, messages.Add);
        if (Directory.Exists(folder)) throw new Exception("Unlocked script fixture was not cleaned up.");
        Console.WriteLine("PASS: script temporary directory cleanup reports locked files without masking command results.");
    }
    finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
}


// Structured progress callbacks preserve the flat profile / CLI log and isolate steps.
{
    var steps = new SetupStep[]
    {
        new("Copy {file} -> target", (_, write) => { write("Resolved path"); return Task.CompletedTask; }),
        new("Run script", (_, write) => { write("Script output"); return Task.CompletedTask; })
    };
    var flat = new List<string>();
    var grouped = new List<string>();
    var details = new Dictionary<string, List<string>>();
    await SetupPlan.ExecuteAsync(steps, default, flat.Add);
    await SetupPlan.ExecuteAsync(steps, default, grouped.Add, beginStep: summary =>
    {
        var output = details[summary] = [];
        return line => { grouped.Add(line); output.Add(line); };
    });
    if (!flat.SequenceEqual(grouped) || details.Count != 2 ||
        !details["Setup step 1/2: Copy {file} -> target"].SequenceEqual(["Resolved path"]) ||
        !details["Setup step 2/2: Run script"].SequenceEqual(["Script output"]))
        throw new Exception("Setup log grouping changed existing logging or step output ownership.");
    Console.WriteLine("PASS: setup callbacks retain the original log and isolate detailed per-step output.");
}

// The second request is captured entirely in memory.
// Match number is independent of the capture-group index and respects RTL ordering.
{
    using var client = new HttpClient();
    var job = new System.Xml.Linq.XElement("ApplicationJob");
    var variables = new JobVariables(client, job);
    var definition = new System.Xml.Linq.XElement("UrlVariable",
        new System.Xml.Linq.XElement("Regex", @"Release ([\d.]+)"));
    const string page = "Release 1.0 Release 2.0 Release 3.0 Release 4.0";
    async Task<string> Extract()
    {
        var match = await variables.ExtractRegexAsync("version", definition, page, default);
        return match is { } value ? page.Substring(value.Start, value.Length) : "";
    }
    if (await Extract() != "1.0") throw new Exception("Legacy first match changed.");
    definition.SetElementValue("RegexMatchIndex", "3");
    if (await Extract() != "3.0") throw new Exception("Third match not selected.");
    definition.SetElementValue("RegexRightToLeft", true);
    if (await Extract() != "2.0") throw new Exception("RTL third match not selected.");
    var preview = await variables.ExtractRegexAsync("version", definition, page, default, preview: true);
    if (preview is not { } highlighted || page.Substring(highlighted.Start, highlighted.Length) != "2.0")
        throw new Exception("Preview ignored the match number.");
    definition.SetElementValue("RegexMatchIndex", "");
    if (await Extract() != "4.0") throw new Exception("Blank match number should default to first.");
    foreach (var invalid in new[] { "0", "-1", "1.5", "abc", "2147483648", "5" })
    {
        definition.SetElementValue("RegexMatchIndex", invalid);
        try { await Extract(); }
        catch (InvalidDataException error) when (error.Message.Contains("match", StringComparison.OrdinalIgnoreCase)) { continue; }
        throw new Exception($"Invalid/unavailable match number '{invalid}' accepted.");
    }
}
Console.WriteLine("PASS: persisted regex match number and RTL extraction.");
// Two variables in a resolver share a GET response only when page caching is enabled.
{
    var job = System.Xml.Linq.XElement.Parse("""
        <ApplicationJob><Variables>
          <item><key><string>first</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType><Url>https://example.invalid/page</Url><Regex>Release ([\d.]+)</Regex></UrlVariable></value></item>
          <item><key><string>second</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType><Url>https://example.invalid/page</Url><Regex>Release ([\d.]+)</Regex><RegexMatchIndex>2</RegexMatchIndex></UrlVariable></value></item>
        </Variables></ApplicationJob>
        """);
    var initial = JobVariables.CacheFetchedPages;
    try
    {
        foreach (var enabled in new[] { true, false })
        {
            JobVariables.CacheFetchedPages = enabled;
            var handler = new VariablePageFixture();
            using var client = new HttpClient(handler);
            var result = await new JobVariables(client, new System.Xml.Linq.XElement(job)).ExpandAsync("{first}/{second}", default);
            if (result != "1.0/2.0" || handler.Calls != (enabled ? 1 : 2))
                throw new Exception($"GET cache mismatch ({enabled}): {result}, requests={handler.Calls}.");
        }
        JobVariables.CacheFetchedPages = true;
        var posted = new System.Xml.Linq.XElement(job);
        foreach (var variable in posted.Descendants("UrlVariable")) variable.SetElementValue("PostData", "name=value");
        var postHandler = new VariablePageFixture();
        using var postClient = new HttpClient(postHandler);
        if (await new JobVariables(postClient, posted).ExpandAsync("{first}/{second}", default) != "1.0/2.0" || postHandler.Calls != 2)
            throw new Exception("POST requests were incorrectly cached.");
    }
    finally { JobVariables.CacheFetchedPages = initial; }
}
Console.WriteLine("PASS: optional GET response cache.");

// Deterministic transfer-rate tests use monotonic clock ticks, not wall-clock delays.
{
    long sec = System.Diagnostics.Stopwatch.Frequency;
    var rate = new TransferRate();
    if (rate.BytesPerSecond(0) is not null) throw new Exception("Unstarted rate must be unknown.");
    rate.Record(0, 0);
    if (rate.BytesPerSecond(sec / 10) is not null) throw new Exception("Tiny samples must not produce a misleading rate.");
    const long mib = 1024 * 1024;
    rate.Record(mib, sec);
    if (rate.BytesPerSecond(sec) != mib || TransferRate.RemainingSeconds(mib, 6 * mib, rate.BytesPerSecond(sec)) != 5)
        throw new Exception("Known-size speed or ETA is incorrect.");
    if (TransferRate.RemainingSeconds(mib, null, mib) is not null || TransferRate.RemainingSeconds(mib, 6 * mib, 0) is not null ||
        TransferRate.RemainingSeconds(6 * mib, 6 * mib, 0) != 0)
        throw new Exception("ETA was fabricated for an unknown size or stalled transfer.");
    for (int i = 2; i <= 60; i++) rate.Record(i * mib, i * sec);
    if (rate.BytesPerSecond(60 * sec) != mib) throw new Exception("Rolling window failed at a steady rate.");
    if (rate.BytesPerSecond(62 * sec) >= mib || rate.BytesPerSecond(65 * sec) != 0)
        throw new Exception("The displayed speed did not decay when the transfer stalled.");
    rate.Record(0, 66 * sec);
    if (rate.BytesPerSecond(66 * sec) is not null) throw new Exception("New transfer retained old rate.");
    rate.Record(2 * mib, 67 * sec);
    if (rate.BytesPerSecond(67 * sec) != 2 * mib) throw new Exception("New transfer speed is incorrect.");
}
Console.WriteLine("PASS: rolling transfer rate, ETA, unknown size, stalls and restart.");

// Exercise dynamic priority without a live network or particular task timing.
{
    var jobs = Enumerable.Range(0, 5).Select(i => new System.Xml.Linq.XElement("ApplicationJob",
        new System.Xml.Linq.XElement("Name", i))).ToArray();
    var priority = new JobBatchPriority(jobs);
    using (var plan = priority.Order(jobs, job => job, dispatch: false).GetEnumerator())
    {
        if (!plan.MoveNext() || plan.Current != jobs[0]) throw new Exception("Default planning order changed.");
        if (!priority.Promote([jobs[4], jobs[3]]).SequenceEqual(new[] { jobs[4], jobs[3] }))
            throw new Exception("Planning priority did not accept pending jobs.");
        if (!plan.MoveNext() || plan.Current != jobs[4]) throw new Exception("Priority did not reorder pending planning.");
        if (!plan.MoveNext() || plan.Current != jobs[3]) throw new Exception("Multi-job planning order changed.");
    }
    var order = priority.Order(jobs, job => job, dispatch: true).ToArray();
    if (!order.SequenceEqual(new[] { jobs[4], jobs[3], jobs[0], jobs[1], jobs[2] }) ||
        priority.CanPrioritize(jobs[0]))
        throw new Exception("Priority did not persist into the transfer stage or dispatched jobs remained eligible.");
    priority.Defer(jobs[0]); priority.Defer(jobs[1]);
    if (!priority.Promote([jobs[1], jobs[4]]).SequenceEqual(new[] { jobs[1] }) ||
        !priority.Order(jobs.Take(2), job => job, dispatch: true).SequenceEqual(new[] { jobs[1], jobs[0] }))
        throw new Exception("Retry priority changed a completed job or failed to reorder retries.");

    var running = new JobBatchPriority(jobs);
    var starts = jobs.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
    var releases = jobs.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    int count = 0, max = 0;
    var batch = JobBatches.RunAsync(jobs, 2, job => job, async job =>
    {
        var index = Array.IndexOf(jobs, job);
        var active = Interlocked.Increment(ref count);
        lock (starts) max = Math.Max(max, active);
        starts[index].TrySetResult();
        try { await releases[index].Task.WaitAsync(timeout.Token); }
        finally { Interlocked.Decrement(ref count); }
    }, timeout.Token, running);

    await Task.WhenAll(starts[0].Task, starts[1].Task).WaitAsync(timeout.Token);
    if (running.CanPrioritize(jobs[0]) || running.CanPrioritize(jobs[1]))
        throw new Exception("Running checks were still eligible for priority.");
    if (!running.Promote([jobs[4], jobs[0], jobs[3]]).SequenceEqual(new[] { jobs[4], jobs[3] }))
        throw new Exception("Priority did not filter active jobs.");
    releases[0].SetResult();
    await starts[4].Task.WaitAsync(timeout.Token);
    if (starts[2].Task.IsCompleted || starts[3].Task.IsCompleted || releases[1].Task.IsCompleted)
        throw new Exception("Priority interrupted an active job or did not take the next slot.");
    releases[1].SetResult();
    await starts[3].Task.WaitAsync(timeout.Token);
    releases[3].SetResult();
    await starts[2].Task.WaitAsync(timeout.Token);
    releases[2].SetResult(); releases[4].SetResult();
    await batch.WaitAsync(timeout.Token);
    if (max != 2 || count != 0 || jobs.Any(running.CanPrioritize))
        throw new Exception("Priority violated concurrency constraints or left pending jobs.");

    // An exclusive job still waits for both active workers; no job starts alongside it.
    jobs[3].SetElementValue("ExclusiveDownload", true);
    var exclusive = new JobBatchPriority(jobs);
    var entered = jobs.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
    var free = jobs.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
    int concurrent = 0;
    var exclusiveBatch = JobBatches.RunAsync(jobs, 2, job => job, async job =>
    {
        var index = Array.IndexOf(jobs, job);
        var active = Interlocked.Increment(ref concurrent);
        if (index == 3 && active != 1) throw new Exception("Exclusive job overlapped another worker.");
        entered[index].TrySetResult();
        try { await free[index].Task.WaitAsync(timeout.Token); }
        finally { Interlocked.Decrement(ref concurrent); }
    }, timeout.Token, exclusive);
    await Task.WhenAll(entered[0].Task, entered[1].Task).WaitAsync(timeout.Token);
    exclusive.Promote([jobs[3]]);
    free[0].SetResult();
    free[1].SetResult();
    await entered[3].Task.WaitAsync(timeout.Token);
    if (entered[2].Task.IsCompleted || entered[4].Task.IsCompleted || concurrent != 1)
        throw new Exception("Exclusive prioritization did not drain the active workers.");
    free[3].SetResult();
    await Task.WhenAll(entered[2].Task, entered[4].Task).WaitAsync(timeout.Token);
    free[2].SetResult(); free[4].SetResult();
    await exclusiveBatch.WaitAsync(timeout.Token);
}
Console.WriteLine("PASS: live pending-job priority across planning, checks and transfers; active jobs, exclusive jobs, retry ordering and concurrency preserved.");
await CrossOperationPriorityTests.RunAsync();

sealed class VariablePageFixture : HttpMessageHandler
{
    internal int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("Release 1.0 Release 2.0"),
            RequestMessage = request,
        });
    }
}

sealed class RedirectFixture : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.AbsolutePath == "/start")
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.Redirect) { RequestMessage = request };
            response.Headers.Location = new Uri("https://other.invalid/end");
            return Task.FromResult(response);
        }
        foreach (var name in new[] { "Authorization", "Proxy-Authorization", "Cookie", "Host", "Referer" })
            if (request.Headers.Contains(name)) throw new Exception("Redirect forwarded " + name);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { RequestMessage = request });
    }
}


