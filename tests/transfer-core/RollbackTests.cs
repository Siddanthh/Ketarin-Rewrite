#nullable enable
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

internal static class RollbackTests
{
    internal static async Task RunAsync()
    {
        var folder = Directory.CreateTempSubdirectory("ketarin-rollback-").FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var payload = "version-one";
        var fail = false;
        var server = Task.Run(async () =>
        {
            try
            {
                while (!timeout.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var request = await reader.ReadLineAsync(timeout.Token);
                    while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                    if (request is null) continue;
                    var body = Encoding.UTF8.GetBytes(payload);
                    var header = fail ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), timeout.Token);
                    if (!fail && request.StartsWith("GET ", StringComparison.Ordinal)) await stream.WriteAsync(body, timeout.Token);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or IOException) { }
        });
        static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
        try
        {
            foreach (var fixedName in new[] { false, true })
            {
                var subfolder = Path.Combine(folder, fixedName ? "fixed" : "versioned");
                Directory.CreateDirectory(subfolder);
                var first = Path.Combine(subfolder, fixedName ? "package.bin" : "package-1.bin");
                var second = Path.Combine(subfolder, fixedName ? "package.bin" : "package-2.bin");
                var db = Path.Combine(subfolder, "jobs.db");
                var job = new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                    new XElement("Name", "Rollback fixture"), new XElement("SourceType", "FixedUrl"),
                    new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/package.bin"),
                    new XElement("TargetPath", second), new XElement("VersionRetention", "All"),
                    new XElement("Variables", new XElement("item", new XElement("key", new XElement("string", "version")),
                        new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                            new XElement("TextualContent", "1"))))),
                    new XElement("VariableChangeIndicator", "version"));
                var doc = new XDocument(new XElement("Jobs", job));
                JobDatabase.Create(doc, db);
                doc = BackupFile.Open(db);
                job = doc.Root!.Element("ApplicationJob")!;
                async Task Update(string output) => await DirectDownload.RunAsync(job, output, false, timeout.Token,
                    _ => { }, requireOwnership: true, rememberCommittedFile: true);
                payload = "version-one";
                await Update(first);
                job.Descendants("TextualContent").Single().Value = "2";
                payload = "version-two";
                await Update(second);
                var old = DownloadVersions.Available(job).Single(f => f.Version == "1");
                var newer = DownloadVersions.Available(job).Single(f => f.Version == "2");
                Assert(old.Path != newer.Path, "The versions did not get independent paths.");
                var before = new XElement(job);
                File.WriteAllText(old.Path, "tampered!!!");
                try { await DirectDownload.RollbackAsync(job, old, timeout.Token, _ => { }); throw new Exception("Modified file accepted."); }
                catch (InvalidDataException) { }
                Assert(XNode.DeepEquals(before, job), "Failed rollback mutated job metadata.");
                File.WriteAllText(old.Path, "version-one");
                await DirectDownload.RollbackAsync(job, old, timeout.Token, _ => { });
                Assert(BackupFile.PreviousPath(job) == old.Path && DownloadVersions.DownloadedVersion(job) == "1"
                    && DownloadVersions.RollbackActive(job), "Old version not activated.");
                Assert(ChangeIndicator.Previous(job, "version") == "1", "Old indicator baseline was not restored.");
                Assert(File.ReadAllText(newer.Path) == "version-two", "Newer package lost.");
                var context = DownloadVersions.InstallContext(job, DownloadVersions.Available(job).First());
                Assert(context.Element(DownloadVersions.SnapshotName)?.Elements("Value").Any(x =>
                    (string?)x.Attribute("name") == "version" && x.Value == "1") == true, "Old setup values lost.");
                job.Add(new XElement("SetupInstructions", new XElement("SetupInstruction",
                    new XAttribute(SetupPlan.InstructionType, "CopyFileInstruction"),
                    new XElement("Source", "{file}"), new XElement("Target", Path.Combine(subfolder, "installed-{version}.bin")))));
                var steps = await SetupPlan.BuildAsync(job, null, timeout.Token, _ => { });
                foreach (var step in steps) await step.Execute(timeout.Token, _ => { });
                Assert(File.ReadAllText(Path.Combine(subfolder, "installed-1.bin")) == "version-one", "Default install did not use rolled back file and version.");
                Assert(!File.Exists(Path.Combine(subfolder, "installed-2.bin")), "Install used newer variable values.");
                BackupFile.Save(doc, db);
                doc = BackupFile.Open(db);
                job = doc.Root!.Element("ApplicationJob")!;
                Assert(BackupFile.PreviousPath(job) == old.Path && DownloadVersions.RollbackActive(job), "Rollback did not persist.");
                var check = await FileUpdateCheck.CheckAsync(job, timeout.Token);
                Assert(check.Comparison == 1 && check.Message.Contains("rollback"), "Rollback not reported by Check.");
                fail = true;
                try { await Update(second); throw new Exception("Failed source accepted."); }
                catch (HttpRequestException) { }
                Assert(DownloadVersions.RollbackActive(job) && BackupFile.PreviousPath(job) == old.Path, "Failed update cleared rollback.");
                fail = false;
                await Update(second);
                Assert(!DownloadVersions.RollbackActive(job) && BackupFile.PreviousPath(job) == newer.Path
                    && DownloadVersions.DownloadedVersion(job) == "2", "Normal update did not end rollback.");
                Assert(File.ReadAllText(old.Path) == "version-one" && File.ReadAllText(newer.Path) == "version-two",
                    "Returning to source changed or lost a retained version.");
                Assert(DownloadVersions.Available(job).Length == 2, "Duplicate retained records created.");
                Console.WriteLine($"PASS: {(fixedName ? "fixed filename" : "versioned filename")} rollback, checksum rejection, persistence, failed update, return to source.");
            }
        }
        finally { timeout.Cancel(); listener.Stop(); await server; Directory.Delete(folder, recursive: true); }
    }
}
