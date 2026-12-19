using System.Xml.Linq;
using System.Net;
using System.Net.Http;
static XElement Make(string name, bool browser) => new("item", new XElement("key", new XElement("string", name)), new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "StartEnd"), new XElement("Url", "https://example.test/"), new XElement("StartText", "<v>"), new XElement("EndText", "</v>"), new XElement("UseBrowser", browser))));
var job = new XElement("ApplicationJob", new XElement("Variables", Make("a", true), Make("b", true), Make("c", false)));
int calls = 0;
JobVariables.BrowserPageReader = (uri, delay, timeout, token) => { calls++; return Task.FromResult("<v>rendered</v>"); };
using var client = new HttpClient(new Handler());
var vars = new JobVariables(client, job);
if (await vars.ResolveValueAsync("a", default) != "rendered" || await vars.ResolveValueAsync("b", default) != "rendered" || calls != 1 || await vars.ResolveValueAsync("c", default) != "standard") throw new Exception("Browser cache or routing failed");
Console.WriteLine("Browser routing, extraction, cache and HTTP isolation passed.");
var offline = new XElement("ApplicationJob", new XElement("UserAgent", "invalid agent ("),
    new XElement("Variables", Make("cached", true), Make("uncached", false)));
offline.Descendants("UrlVariable").First().SetElementValue("CachedContent", "saved");
var offlineExpansion = JobVariables.Cached(offline, preserveUncached: true);
if (await offlineExpansion.ExpandAsync("{cached}/{uncached}/{missing}", default, keepUnknown: true) != "saved/{uncached}/{missing}"
    || await JobVariables.Cached(offline).ExpandAsync("{cached}/{uncached}", default) != "saved/"
    || calls != 1)
    throw new Exception("Offline cached expansion changed values or attempted browser retrieval.");
var other = new XElement(offline);
other.Descendants("UrlVariable").First().SetElementValue("CachedContent", "other");
if (await JobVariables.Cached(other).ExpandAsync("{cached}", default) != "other")
    throw new Exception("Offline cache crossed job boundaries.");
Console.WriteLine("Offline variable expansion preserves cache, placeholders, and job isolation.");
var installerFolder = Directory.CreateTempSubdirectory("ketarin-silent-detect-").FullName;
try
{
    string Fixture(string name, byte[] suffix, bool align = false)
    {
        var file = Path.Combine(installerFolder, name);
        File.Copy(Environment.ProcessPath!, file);
        using var stream = File.Open(file, FileMode.Append);
        if (align)
            stream.Write(new byte[(int)((512 - stream.Length % 512) % 512) + 4]);
        stream.Write(suffix);
        return file;
    }
    var normal = Fixture("ordinary.exe", []);
    var inno = Fixture("inno.exe", "Inno Setup Setup Data (6.4.0)"u8.ToArray());
    var nsis = Fixture("nsis.exe", [0xef, 0xbe, 0xad, 0xde, .. "NullsoftInst"u8], true);
    var wrong = Fixture("wrong.exe", "NullsoftInst"u8.ToArray(), true);
    var msi = Path.Combine(installerFolder, "sample.msi");
    if (OperatingSystem.IsWindows()) MsiFixture.Create(msi);
    var fakeMsi = Path.Combine(installerFolder, "bad.msi");
    File.WriteAllBytes(fakeMsi, [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1]);
    var malformed = Path.Combine(installerFolder, "malformed.exe");
    File.WriteAllText(malformed, "MZInvalid PE");
    var wix = Fixture("wix.exe", []);
    using (var stream = File.Open(wix, FileMode.Open, FileAccess.ReadWrite))
    {
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream, System.Reflection.PortableExecutable.PEStreamOptions.LeaveOpen);
        var headers = pe.PEHeaders;
        var section = headers.SectionHeaders[0];
        stream.Position = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
        stream.Write(".wixburn"u8);
        stream.Position = section.PointerToRawData;
        stream.Write([0x00, 0x43, 0xf1, 0x00]);
    }
    foreach (var (file, expected) in new[] { (inno, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-"),
        (nsis, "/S"), (wix, "/quiet /norestart") }.Concat(OperatingSystem.IsWindows() ? new[] { (msi, "/qn /norestart") } : []))
        if (SilentInstallerDetection.Detect(file)?.Arguments != expected)
            throw new Exception("Silent argument detection failed: " + file);
    foreach (var file in new[] { normal, wrong, fakeMsi, malformed })
        if (SilentInstallerDetection.Detect(file) is not null)
            throw new Exception("False installer detection: " + file);
    var localJob = new XElement("ApplicationJob", new XElement("PreviousLocation", inno));
    if (await SilentInstallerDetection.ResolvePathAsync(localJob, "{file}", default) != inno
        || await SilentInstallerDetection.ResolvePathAsync(localJob, "nsis.exe", default) != nsis
        || await SilentInstallerDetection.ResolvePathAsync(localJob, "{unknown}", default) is not null
        || await SilentInstallerDetection.ResolvePathAsync(new XElement("ApplicationJob"), "{file}", default) is not null)
        throw new Exception("Silent detection did not resolve local package paths correctly.");
    Console.WriteLine("Silent installer detection: MSI, Inno, NSIS, WiX, unknown, malformed and cached paths passed.");
}
finally { Directory.Delete(installerFolder, true); }
if (OperatingSystem.IsWindows())
{
    var shortcutFolder = Directory.CreateTempSubdirectory("ketarin-shortcuts-").FullName;
    try
    {
        var target = Path.Combine(shortcutFolder, "portable app.exe");
        File.Copy(Environment.ProcessPath!, target);
        var folders = new[] { Path.Combine(shortcutFolder, "Programs"), Path.Combine(shortcutFolder, "User Desktop"), Path.Combine(shortcutFolder, "Public Desktop") };
        var messages = new List<string>();
        var shortcutArgs = "--example=one";
        ShortcutSetup.CreateInDirectories(folders, "Portable App.lnk", target, shortcutArgs, "", target, 0, true, default, messages.Add);

        string ReadArgs(string path)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            object link = ((dynamic)shell).CreateShortcut(path);
            try
            {
                dynamic item = link;
                if (!string.Equals((string)item.TargetPath, target, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals((string)item.WorkingDirectory, shortcutFolder, StringComparison.OrdinalIgnoreCase)
                    || !((string)item.IconLocation).StartsWith(target, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Shortcut properties were incorrect.");
                return (string)item.Arguments;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        var outputs = folders.Select(folder => Path.Combine(folder, "Portable App.lnk")).ToArray();
        if (outputs.Any(path => !File.Exists(path) || ReadArgs(path) != shortcutArgs) || messages.Count != 3)
            throw new Exception("Multiple destination shortcut creation failed.");
        ShortcutSetup.CreateInDirectories(folders, "Portable App", target, "new", "", target, 0, false, default, messages.Add);
        if (outputs.Any(path => ReadArgs(path) != shortcutArgs)) throw new Exception("Existing shortcuts were not preserved.");
        ShortcutSetup.CreateInDirectories(folders, "Portable App", target, "new", "", target, 0, true, default, messages.Add);
        if (outputs.Any(path => ReadArgs(path) != "new") || folders.Any(folder => Directory.GetFiles(folder).Length != 1))
            throw new Exception("Shortcut replacement failed or left temporary files.");
        foreach (var invalid in new[] { "", "../escape", "CON", "LPT1.txt", "foo:bar", "invalid/child", "test." })
        {
            try { _ = ShortcutSetup.ShortcutFileName(invalid); throw new Exception("Invalid shortcut name accepted: " + invalid); }
            catch (InvalidDataException) { }
        }
        try
        {
            ShortcutSetup.CreateInDirectories(folders, "Missing", Path.Combine(shortcutFolder, "missing.exe"), "", "", "", 0, true, default, messages.Add);
            throw new Exception("A missing target was accepted.");
        }
        catch (FileNotFoundException) { }
        var pending = new XElement("ApplicationJob", new XElement("Name", "Portable App"), new XElement("PreviousLocation", target),
            new XElement("SetupInstructions", new XElement("SetupInstruction", new XAttribute(SetupPlan.InstructionType,"CreateShortcutInstruction"),
                new XElement("ShortcutName","{appname}"), new XElement("Target","{file}"),
                new XElement("StartMenu",true), new XElement("UserDesktop",true), new XElement("PublicDesktop",true))));
        var plan = await SetupPlan.BuildAsync(pending, null, default, messages.Add);
        if (plan.Count != 1 || !plan[0].Description.Contains("Portable App") || !plan[0].Description.Contains(target)
            || !plan[0].Description.Contains("Public desktop") || !plan[0].Description.Contains("Start menu")
            || !plan[0].Description.Contains("User desktop"))
            throw new Exception("Shortcut setup plan or variable expansion failed.");
        var deferred = await SetupPlan.BuildAsync(pending, null, default, messages.Add, resolveAtExecution: true);
        if (!deferred[0].Description.Contains("Create shortcut")) throw new Exception("Deferred shortcut preview failed.");
        if (ShortcutSetup.SpecialFolder(ShortcutSetup.Location.StartMenu) != Environment.SpecialFolder.Programs ||
            ShortcutSetup.SpecialFolder(ShortcutSetup.Location.UserDesktop) != Environment.SpecialFolder.DesktopDirectory ||
            ShortcutSetup.SpecialFolder(ShortcutSetup.Location.PublicDesktop) != Environment.SpecialFolder.CommonDesktopDirectory)
            throw new Exception("Incorrect Windows known folder selection.");
        Console.WriteLine("Shortcut creation, properties, overwrite, validation, multiple destinations and setup preview passed.");
    }
    finally { Directory.Delete(shortcutFolder, true); }
}
var dbPath = Path.Combine(Path.GetTempPath(), "ketarin-state-" + Guid.NewGuid().ToString("N") + ".db");
var fixture = new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()))));
JobDatabase.Create(fixture, dbPath);
var dbJob = JobDatabase.Open(dbPath).Root!.Element("ApplicationJob")!;
var testPath = Path.Combine(Path.GetTempPath(), "example.zip");
if (!JobDatabase.WriteDownloadState(dbJob, testPath, "test-payload")) throw new Exception("Database not used");
var reopened = JobDatabase.Open(dbPath).Root!.Element("ApplicationJob")!;
if (JobDatabase.ReadDownloadState(reopened, testPath) != "test-payload") throw new Exception("State persistence failed");
JobDatabase.WriteDownloadState(reopened, testPath, null);
if (JobDatabase.ReadDownloadState(reopened, testPath) is not null) throw new Exception("State deletion failed");
Console.WriteLine("SQLite state persistence and deletion passed.");
File.Delete(dbPath);
var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var thirdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var queued = Enumerable.Range(1, 3).Select(i => new XElement("ApplicationJob", new XAttribute("index", i))).ToArray();
var runQueue = JobBatches.RunAsync(queued, 2, entry => entry, async entry =>
{
    switch ((int)entry.Attribute("index")!)
    {
        case 1: await releaseSlow.Task; break;
        case 3: thirdStarted.SetResult(); break;
    }
}, default);
try { await thirdStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
finally { releaseSlow.SetResult(); await runQueue; }
Console.WriteLine("Rolling job scheduler passed: third job started before slow first job finished.");
JobVariables.BrowserPageReader = (_, _, _, _) => throw new TimeoutException("Browser fixture timed out.");
var planningTimeout = new XElement("ApplicationJob", new XElement("Name", "Planning timeout"),
    new XElement("FixedDownloadUrl", "{a}"), new XElement("TargetPath", testPath),
    new XElement("Variables", Make("a", true)));
var checkingTimeout = new XElement("ApplicationJob", new XElement("Name", "Checking timeout"),
    new XElement("VariableChangeIndicator", "a"), new XElement("CheckForUpdatesOnly", true),
    new XElement("Variables", Make("a", true)));
var successfulCheck = new XElement("ApplicationJob", new XElement("Name", "Successful check"),
    new XElement("CheckForUpdatesOnly", true));
var batch = new XDocument(new XElement("Jobs", new XElement("DownloadSettings", new XElement("ThreadCount", 2)),
    planningTimeout, checkingTimeout, successfulCheck));
var results = new Dictionary<string, string>();
var failures = await BatchDownload.RunAsync(batch.Root!.Elements("ApplicationJob"), null, null, false, default,
    Console.WriteLine, (entry, result, _) => results[(string)entry.Element("Name")!] = result);
if (failures != 2 || results.Count != 3 || !results["Planning timeout"].Contains("timed out")
    || !results["Checking timeout"].Contains("timed out") || results["Successful check"].StartsWith("Failed"))
    throw new Exception("A browser timeout escaped job-level failure isolation.");
Console.WriteLine("Browser timeout isolation passed for preparation and check-only jobs.");
var browserFolder = Directory.CreateTempSubdirectory("ketarin-browser-transfer-").FullName;
try
{
    var browserOutput = Path.Combine(browserFolder, "package.bin");
    await File.WriteAllTextAsync(browserOutput, "previous");
    var browserJob = new XElement("ApplicationJob", new XElement("Name", "Browser transfer"),
        new XElement("FixedDownloadUrl", "https://example.test/package.bin"), new XElement("UseWebView2", true));
    var browserJobs = new XDocument(new XElement("Jobs", new XElement("DownloadSettings", new XElement("ConnectionTimeout", 1)), browserJob));
    DirectDownload.BrowserDownload = async (_, temporary, token, progress) =>
    {
        await File.WriteAllTextAsync(temporary, "partial", token);
        progress?.Invoke(new(TransferPhase.Downloading, 7));
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return (null, null);
    };
    try
    {
        await DirectDownload.RunAsync(browserJob, browserOutput, false, default, force: true);
        throw new Exception("Stalled browser download was not timed out.");
    }
    catch (TimeoutException error) when (error.Message.Contains("Browser download stalled")) { }
    if (await File.ReadAllTextAsync(browserOutput) != "previous" || Directory.GetFiles(browserFolder).Length != 1)
        throw new Exception("Browser timeout did not preserve the previous file and clean up temporary files.");
    DirectDownload.BrowserDownload = async (_, temporary, token, progress) =>
    {
        using var stream = File.Create(temporary);
        for (int i = 1; i <= 4; i++)
        {
            await Task.Delay(350, token);
            stream.WriteByte((byte)i);
            progress?.Invoke(new(TransferPhase.Downloading, i, 4));
        }
        return (null, null);
    };
    if (await DirectDownload.RunAsync(browserJob, browserOutput, false, default, force: true) != DownloadResult.Updated ||
        !(await File.ReadAllBytesAsync(browserOutput)).SequenceEqual(new byte[] { 1, 2, 3, 4 }))
        throw new Exception("Active browser transfer expired despite ongoing progress.");
    Console.WriteLine("Browser transfer idle timeout, cleanup, and progress-based deadline extension passed.");
}
finally
{
    DirectDownload.BrowserDownload = null;
    Directory.Delete(browserFolder, true);
}
var setupFolder = Directory.CreateTempSubdirectory("ketarin-source-setup-").FullName;
try
{
    var package = Path.Combine(setupFolder, "package.bin");
    await File.WriteAllTextAsync(package, "setup fixture");
    foreach (var kind in new[] { GitHubReleaseSource.Kind, GitHubAdditionalSources.Artifacts, SourceForgeSource.Kind })
    {
        var target = Path.Combine(setupFolder, kind + ".bin");
        var setupJob = new XElement("ApplicationJob", new XElement("Name", kind),
            new XElement("SourceType", kind),
            new XElement("Variables", new XElement("item", new XElement("key", new XElement("string", "setupname")),
                new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                    new XElement("TextualContent", kind + ".bin"))))),
            new XElement("SetupInstructions", new XElement("SetupInstruction",
                new XAttribute(SetupPlan.InstructionType, "CopyFileInstruction"),
                new XElement("Source", "{file}"), new XElement("Target", "{setupname}"))));
        var setupSteps = await SetupPlan.BuildAsync(setupJob, package, default, Console.WriteLine);
        foreach (var step in setupSteps) await step.Execute(default, Console.WriteLine);
        if (!File.Exists(target) || await File.ReadAllTextAsync(target) != "setup fixture")
            throw new Exception("Setup variables failed with source " + kind);
    }
    Console.WriteLine("GitHub Releases, Artifacts and SourceForge setup variables passed without requiring a download source lookup.");
}
finally { Directory.Delete(setupFolder, true); }
using (var protocolClient = new HttpClient(new FileTransferHandler(new ProtocolHandler(), 10)))
{
    await protocolClient.GetAsync("https://example.test/");
    await protocolClient.GetAsync("http://example.test/");
}
Console.WriteLine("HTTPS prefers HTTP/2 with fallback; plain HTTP retains HTTP/1.1.");
var candidates = new[] { IPAddress.Parse("192.0.2.1"), IPAddress.Parse("192.0.2.2"), IPAddress.Parse("192.0.2.3") };
var starts = new List<IPAddress>();
int canceled = 0;
var raceClock = System.Diagnostics.Stopwatch.StartNew();
var winner = await StaggeredConnect.RaceAsync(candidates, async (address, token) =>
{
    starts.Add(address);
    if (address.Equals(candidates[2])) return new MemoryStream();
    try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
    catch (OperationCanceledException) { Interlocked.Increment(ref canceled); throw; }
    throw new Exception("Unreachable");
}, TimeSpan.FromMilliseconds(30), default);
winner.Stream.Dispose();
if (!winner.Address.Equals(candidates[2]) || canceled != 2 || !starts.SequenceEqual(candidates) || raceClock.Elapsed > TimeSpan.FromSeconds(2))
    throw new Exception("Staggered TCP race did not skip stalled endpoints or cancel losers.");
if (!StaggeredConnect.Order(candidates, candidates[2]).SequenceEqual(new[] { candidates[2], candidates[0], candidates[1] }) ||
    !StaggeredConnect.Order(candidates, IPAddress.Loopback).SequenceEqual(candidates))
    throw new Exception("Preferred address ordering or DNS validation failed.");
var ipv6 = IPAddress.Parse("2001:db8::1");
if (!StaggeredConnect.Order([candidates[0], candidates[1], ipv6], null).SequenceEqual(new[] { candidates[0], ipv6, candidates[1] }))
    throw new Exception("Address family interleaving failed.");
using (var cancellation = new CancellationTokenSource(50))
{
    try
    {
        await StaggeredConnect.RaceAsync(candidates, async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new MemoryStream();
        }, TimeSpan.FromMilliseconds(10), cancellation.Token);
        throw new Exception("Canceled connection race succeeded.");
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
}
Console.WriteLine($"Staggered TCP race passed: third endpoint won in {raceClock.ElapsedMilliseconds}ms; DNS ordering and cancellation passed.");
using (var normal = JobVariables.CreateClient(new XElement("ApplicationJob")))
using (var detailed = JobVariables.CreateClient(new XElement("Jobs", new XElement("DownloadSettings", new XElement("DetailedNetworkLogging", true)), new XElement("ApplicationJob")).Element("ApplicationJob")!))
{
    if (normal is not JobHttpClient { DetailedNetworkLogging: false } || detailed is not JobHttpClient { DetailedNetworkLogging: true })
        throw new Exception("Network log preference did not follow download settings.");
}
Console.WriteLine("Network diagnostics default to concise and can be enabled through settings.");
var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
listener.Start();
try
{
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var serve = Task.Run(async () =>
    {
        using var socket = await listener.AcceptTcpClientAsync();
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
        await Task.Delay(100);
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1\r\nConnection: close\r\n\r\nx"));
    });
    var logs = new List<string>();
    using var diagnosticClient = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectCallback = StaggeredConnect.ConnectAsync });
    using var response = await DownloadRequest.SendAsync(diagnosticClient,
        () => new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/"), 0, default, logs.Add, "download");
    await serve;
    var diagnostic = logs.Single(line => line.StartsWith("Network timing:"));
    Console.WriteLine(diagnostic);
    if (!diagnostic.Contains("TCP attempt ended") || !diagnostic.Contains("request headers sent") ||
        !diagnostic.Contains("response headers received") || !diagnostic.Contains("TCP winner 127.0.0.1"))
        throw new Exception("Network timing missed loopback events.");
    async Task ServeAgain()
    {
        using var socket = await listener.AcceptTcpClientAsync();
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1\r\nConnection: close\r\n\r\nx"));
    }
    var secondServe = ServeAgain();
    logs.Clear();
    using var secondClient = new JobHttpClient(new SocketsHttpHandler { UseProxy = false, ConnectCallback = StaggeredConnect.ConnectAsync }, true);
    using var secondResponse = await DownloadRequest.SendAsync(secondClient,
        () => new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/"), 0, default, logs.Add, "download");
    await secondServe;
    if (!logs.Any(line => line.Contains("(preferred 127.0.0.1)")))
        throw new Exception("Successful endpoint was not preferred by a separate HTTP client.");
    var thirdServe = ServeAgain();
    logs.Clear();
    using var thirdClient = new JobHttpClient(new SocketsHttpHandler { UseProxy = false, ConnectCallback = StaggeredConnect.ConnectAsync }, false);
    using var thirdResponse = await DownloadRequest.SendAsync(thirdClient,
        () => new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/"), 0, default, logs.Add, "download");
    await thirdServe;
    if (!logs.Any(line => line.StartsWith("download GET")) || logs.Any(line => line.StartsWith("Network timing:")))
        throw new Exception("Concise mode must retain summary without transport timeline.");
    Console.WriteLine("Separate clients reused the preferred address; concise log retained the HTTP summary.");

}
finally { listener.Stop(); }
var archiveSource = new XElement("GitHubArchive", new XElement("Repository", "https://github.com/example/repo"), new XElement("Ref", "master"), new XElement("Format", "zip"));
var archiveJob = new XElement("ApplicationJob", new XElement("SourceType", "GitHubArchive"), archiveSource);
using var archiveClient = new HttpClient(new ArchiveHandler());
var archiveVars = new JobVariables(archiveClient, archiveJob);
var archiveUrl = await archiveVars.ResolveDownloadAsync(default);
var sha = new string('a', 40);
if (archiveUrl.AbsolutePath != $"/example/repo/archive/{sha}.zip" || archiveVars.SourceVersion != sha)
    throw new Exception("Archive resolution failed.");
var archiveProbe = await RemoteFileProbe.ResolveConfiguredPackageAsync(archiveClient, archiveJob, archiveVars, archiveUrl, null, default, null, 0);
using (archiveProbe.Response)
    if (RemoteFileProbe.GetFileSize(archiveProbe.Response) != null || archiveVars.ConfiguredMetadata()?.GitHubAsset != $"archive:example/repo:{sha}:zip")
        throw new Exception("Archive metadata failed.");
Console.WriteLine("GitHub archive commit resolution and unknown-size metadata passed.");
var cachedSource = new XElement(archiveJob);
cachedSource.SetAttributeValue(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion", sha);
var cachedVars = new JobVariables(client, cachedSource, cachedOnly: true, preserveUncached: true);
if (await cachedVars.ExpandAsync("{version}", default, keepUnknown: true) != sha)
    throw new Exception("Cached native source version was not expanded.");
cachedVars.SetResponseFileName("example.zip");
if (await cachedVars.ExpandAsync("{url:filenameWithoutExtension}", default, keepUnknown: true) != "example")
    throw new Exception("Response filename alias failed.");
var missingFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".zip");
var missingJob = new XElement("ApplicationJob", new XElement("PreviousLocation", missingFile));
var missingVars = new JobVariables(client, missingJob, cachedOnly: true, preserveUncached: true);
if (await missingVars.ExpandAsync("{file}|{filesize}|{f:yyyy}", default, keepUnknown: true) != missingFile + "|{filesize}|{f:yyyy}")
    throw new Exception("Missing previous-file variables failed.");
Console.WriteLine("Cached native version, filename alias and missing-file expansion passed.");
var archiveFolder = Directory.CreateTempSubdirectory("ketarin-archive-state-").FullName;
try
{
    var archiveDb = Path.Combine(archiveFolder, "jobs.db");
    var savedArchiveJob = new XElement(archiveJob);
    savedArchiveJob.SetAttributeValue("Guid", Guid.NewGuid());
    savedArchiveJob.SetElementValue("UseWebView2", true);
    JobDatabase.Create(new XDocument(new XElement("Jobs", savedArchiveJob)), archiveDb);
    savedArchiveJob = JobDatabase.Open(archiveDb).Root!.Element("ApplicationJob")!;
    var output = Path.Combine(archiveFolder, "repo.zip");
    int transfers = 0;
    DirectDownload.BrowserDownload = async (_, path, token, _) =>
    {
        await File.WriteAllTextAsync(path, "archive-" + ++transfers, token);
        return (null, null);
    };
    var meta = archiveVars.ConfiguredMetadata()!.Value;
    if (await DirectDownload.RunAsync(savedArchiveJob, output, false, default, resolvedUrl: archiveUrl, plannedMetadata: meta, rememberCommittedFile: true) != DownloadResult.Updated)
        throw new Exception("Archive initial download failed.");
    if (await DirectDownload.RunAsync(savedArchiveJob, output, false, default, resolvedUrl: archiveUrl, plannedMetadata: meta, rememberCommittedFile: true) != DownloadResult.Unchanged || transfers != 1)
        throw new Exception("Unchanged archive was downloaded again.");
    var savedTime = File.GetLastWriteTimeUtc(output);
    await File.WriteAllTextAsync(output, "archive-X");
    File.SetLastWriteTimeUtc(output, savedTime);
    if (await DirectDownload.MatchSavedEntityTagAsync(savedArchiveJob, output, archiveUrl, null, default, meta.GitHubAsset) != false)
        throw new Exception("Same-size, same-timestamp modified archive was accepted as unchanged.");
    await File.WriteAllTextAsync(output, "archive-1");
    File.SetLastWriteTimeUtc(output, savedTime);
    if (await DirectDownload.MatchSavedEntityTagAsync(savedArchiveJob, output, archiveUrl, null, default, meta.GitHubAsset) != true)
        throw new Exception("Valid archive identity was not recognized.");
    var nextSha = new string('b', 40);
    var nextUri = new Uri($"https://github.com/example/repo/archive/{nextSha}.zip");
    var nextMeta = meta with { GitHubAsset = $"archive:example/repo:{nextSha}:zip", SourceVersion = nextSha };
    if (await DirectDownload.RunAsync(savedArchiveJob, output, false, default, resolvedUrl: nextUri, plannedMetadata: nextMeta, rememberCommittedFile: true) != DownloadResult.Updated || transfers != 2)
        throw new Exception("Changed archive commit was not downloaded.");
    Console.WriteLine("Archive commit identity persisted in SQLite; unchanged commit skipped and new commit downloaded.");
}
finally
{
    DirectDownload.BrowserDownload = null;
    Directory.Delete(archiveFolder, true);
}
var templateId = Guid.NewGuid();
var prototype = new XElement("ApplicationJob", new XAttribute("Guid", templateId),
    new XElement("Name", "Archive template"), new XElement("SourceType", "GitHubArchive"), new XElement(archiveSource));
var linkedJob = new XElement(prototype);
linkedJob.SetElementValue("SourceTemplate", new XElement("Jobs", new XElement(prototype)).ToString());
linkedJob.SetElementValue("TargetPath", @"C:\Packages\");
linkedJob.SetElementValue("PreviousLocation", @"C:\Packages\old.zip");
linkedJob.SetAttributeValue(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion", sha);
var sameTemplate = new XDocument(new XElement("Jobs", new XElement(prototype)));
JobTemplate.Refresh(linkedJob, sameTemplate);
if ((string)linkedJob.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion") != sha)
    throw new Exception("Unchanged template discarded the cached version.");
var changedTemplate = new XDocument(sameTemplate);
changedTemplate.Descendants("Ref").Single().Value = "main";
changedTemplate.Root!.Element("ApplicationJob")!.SetElementValue("UseWebView2", true);
JobTemplate.Refresh(linkedJob, changedTemplate);
if (linkedJob.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion") != null
    || (string)linkedJob.Element("GitHubArchive")?.Element("Ref") != "main"
    || (bool?)linkedJob.Element("UseWebView2") != true
    || (string)linkedJob.Element("PreviousLocation") != @"C:\Packages\old.zip"
    || (string)linkedJob.Element("TargetPath") != @"C:\Packages\")
    throw new Exception("Linked archive refresh lost settings or retained a stale version.");
linkedJob.Add(new XElement("DownloadState", new XAttribute("key", "fixture"), "local state"));
var exportedArchive = JobTemplate.Export([linkedJob]).Root!.Element("ApplicationJob")!;
if (!XNode.DeepEquals(linkedJob.Element("GitHubArchive"), exportedArchive.Element("GitHubArchive"))
    || exportedArchive.Element("PreviousLocation") != null || exportedArchive.Attribute("Guid") != null
    || exportedArchive.Element("DownloadState") != null)
    throw new Exception("Repository archive template export failed.");
Console.WriteLine("Repository archive template export and linked refresh passed.");
if (!JobSearch.Matches(archiveJob, ["inurl:github.com/example/repo", "invarname:version"], [])
    || JobSearch.Matches(archiveJob, ["inurl:unrelated.example"], []))
    throw new Exception("Native archive search qualifiers failed.");
Console.WriteLine("Native GitHub source and version search qualifiers passed.");
var recoveryFolder = Directory.CreateTempSubdirectory("ketarin-recovery-").FullName;
try
{
    var db = Path.Combine(recoveryFolder, "profile.db");
    var file = Path.Combine(recoveryFolder, "saved.zip");
    JobDatabase.Create(new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
        new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", "original")))), db);
    var recovery = JobDatabase.Open(db);
    var original = recovery.Root!.Element("ApplicationJob")!;
    JobDatabase.WriteDownloadState(original, file, "original-state");
    original.SetElementValue("Name", "updated");
    JobDatabase.Save(recovery, db);
    JobDatabase.WriteDownloadState(original, file, "updated-state");
    var backupFile = db + "_" + DateTime.Now.ToString("yyyy-MM-dd") + ".bak";
    var restoredFile = Path.Combine(recoveryFolder, "restored.db");
    File.Copy(backupFile, restoredFile);
    var restored = JobDatabase.Open(restoredFile).Root!.Element("ApplicationJob")!;
    if ((string)restored.Element("Name") != "original" ||
        JobDatabase.ReadDownloadState(restored, file) != "original-state" ||
        JobDatabase.ReadDownloadState(original, file) != "updated-state")
        throw new Exception("SQLite backup did not preserve its independent download state.");
    Console.WriteLine("Daily SQLite backup restores both job definitions and download identity independently.");
}
finally { Directory.Delete(recoveryFolder, true); }
sealed class ArchiveHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.AbsolutePath != "/repos/example/repo/commits/master") throw new Exception("Incorrect commit endpoint.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"sha\":\"" + new string('a', 40) + "\"}") });
    }
}
sealed class ProtocolHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Scheme == "https" && (request.Version != HttpVersion.Version20 || request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower))
            throw new Exception("HTTPS version negotiation is not configured.");
        if (request.RequestUri.Scheme == "http" && request.Version != HttpVersion.Version11)
            throw new Exception("Plain HTTP version changed.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
    }
}
sealed class Handler : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<v>standard</v>") }); }




static class MsiFixture
{
    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
    private static extern uint Open(string path, IntPtr mode, out uint handle);
    [System.Runtime.InteropServices.DllImport("msi.dll", EntryPoint = "MsiDatabaseCommit")]
    private static extern uint Commit(uint handle);
    [System.Runtime.InteropServices.DllImport("msi.dll", EntryPoint = "MsiCloseHandle")]
    private static extern uint Close(uint handle);
    internal static void Create(string path)
    {
        if (Open(path, new IntPtr(3), out var handle) != 0) throw new Exception("MSI fixture creation failed.");
        try { if (Commit(handle) != 0) throw new Exception("MSI fixture commit failed."); }
        finally { Close(handle); }
    }
}
