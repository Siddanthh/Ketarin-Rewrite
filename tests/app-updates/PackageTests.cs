using System.Xml.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ketarin;

internal static class PackageTests
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        ExactSpelling = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string target, IntPtr security);

    internal static void Run()
    {
        using var data = Build("");
        using var updated = Build("updated file");
        static MemoryStream Build(string suffix)
        {
            var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            {
                var manifest = new StringBuilder("Ketarin Windows x64 1.0.0\n");
                foreach (var name in UpdatePackage.Inventory())
                {
                    var bytes = Encoding.ASCII.GetBytes("{\"libraries\":{\"Ketarin.Desktop/1.0.0\":{},\"Ketarin.Cli/1.0.0\":{},\"Ketarin.Updater/1.0.0\":{}}}");
                    if (name == "LICENSE" && suffix.Length > 0) bytes = Encoding.ASCII.GetBytes(suffix);
                    using var stream = zip.CreateEntry(name).Open();
                    stream.Write(bytes);
                    manifest.Append(Convert.ToHexStringLower(SHA256.HashData(bytes))).Append("  ").Append(name).Append('\n');
                }
                using var output = zip.CreateEntry(UpdatePackage.Manifest).Open();
                output.Write(Encoding.ASCII.GetBytes(manifest.ToString()));
            }
            return data;
        }
        static UpdatePackage Verify(MemoryStream input) =>
            UpdatePackage.Verify(input, "1.0.0", Convert.ToHexStringLower(SHA256.HashData(input.ToArray())));
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidDataException) { return; }
            throw new Exception("Unsafe package accepted");
        }
        if (UpdateHandoff.SupportsOwnership("Unknown") || UpdateHandoff.SupportsOwnership("1.0.0-rc.88") ||
            !UpdateHandoff.SupportsOwnership("1.0.0-rc.89")) throw new Exception("Incorrect ownership eligibility.");
        var handoff = new UpdateHandoff(42, 101, "v1.0.0", "v1.0.1", false);
        var image = Path.Combine(Path.GetTempPath(), "App Ω", "Ketarin.Desktop.exe");
        var helper = Path.Combine(Path.GetTempPath(), "Ketarin-update-example", "Ketarin.Updater.exe");
        if (handoff.Validate(42, 101, image, helper) != Path.GetDirectoryName(image)) throw new Exception();
        Reject(() => (handoff with { InstalledTag = "v1.0.0-rc.88" }).Validate(42, 101, image, helper));
        Reject(() => handoff.Validate(43, 101, image, helper));
        Reject(() => handoff.Validate(42, 102, image, helper));
        Reject(() => handoff.Validate(42, 101, image, Path.Combine(Path.GetDirectoryName(image)!, "Ketarin.Updater.exe")));
        Reject(() => (handoff with { TargetTag = "v1.0.1-rc.1" }).Validate(42, 101, image, helper));
        Reject(() => (handoff with { TargetTag = "v0.9.9" }).Validate(42, 101, image, helper));
        UpdateHandoff.AwaitExit(ms => ms == 60000);
        try { UpdateHandoff.AwaitExit(_ => false); throw new Exception("Accepted running parent."); }
        catch (TimeoutException) { }
        using (var launchStage = new UpdatePackage.Stage())
        {
            Reject(() => launchStage.PinHelper(new Stack<FileStream>()));
            var start = HelperRequest.StartInfo(launchStage);
            if (start.FileName != Path.Combine(launchStage.Root, "Ketarin.Updater.exe") ||
                start.WorkingDirectory != launchStage.Root || start.UseShellExecute || start.ArgumentList.Count != 0 ||
                start.Arguments.Length != 0 || !start.RedirectStandardInput || !start.RedirectStandardOutput)
                throw new Exception("Unsafe updater launch.");
            var message = new HelperRequest(handoff, new string('A', 64), "https://proxy.example:8443/");
            var reply = System.Text.Json.JsonSerializer.Deserialize<HelperRequest>(
                System.Text.Json.JsonSerializer.Serialize(message))!;
            if (!reply.Matches(message.Ready) || reply.Matches(null) || reply.Matches(message.Consent) ||
                reply.Matches("READY " + new string('B', 64))) throw new Exception("Launch nonce mismatch.");
            Reject(() => HelperRequest.ProxyAddress("https://user:password@proxy.example", false));
            try
            {
                HelperRequest.ProxyAddress("https://proxy.example", true);
                throw new Exception("Authenticated proxy passed through.");
            }
            catch (InvalidOperationException) { }
            var previous = HttpClient.DefaultProxy;
            try
            {
                reply.ConfigureProxy();
                if (HttpClient.DefaultProxy.GetProxy(new Uri("https://github.com"))?.AbsoluteUri != message.Proxy ||
                    HttpClient.DefaultProxy.Credentials != null) throw new Exception("Unexpected helper proxy.");
            }
            finally { HttpClient.DefaultProxy = previous; }
        }
        var normal = FileAttributes.Normal;
        _ = PackageFileGuard.Validate(normal, 1, 1, 23, false);
        Reject(() => PackageFileGuard.Validate(normal, 2, 1, 23, false));
        Reject(() => PackageFileGuard.Validate(normal, 0, 1, 23, false));
        Reject(() => PackageFileGuard.Validate(normal, 1, 1, 0, false));
        Reject(() => PackageFileGuard.Validate(FileAttributes.ReparsePoint, 1, 1, 23, false));
        Reject(() => PackageFileGuard.Validate(FileAttributes.Directory | FileAttributes.ReparsePoint, 1, 1, 23, true));
        var original = Verify(data);
        var digest = Convert.ToHexStringLower(SHA256.HashData(data.ToArray()));
        using (var cleanup = UpdatePackage.StageAsync(data, "1.0.0", digest, default).GetAwaiter().GetResult())
        {
            foreach (var zipName in new[] { "installed.zip", "proposed.zip" })
                using (var zip = cleanup.Create(zipName)) zip.Write(data.ToArray());
            var cleanupImage = Path.Combine(cleanup.Root, "Ketarin.Updater.exe");
            var folders = StageCleanup.Directories(cleanup.Root).ToArray();
            if (folders.Last() != cleanup.Root || folders.Distinct().Count() != folders.Length ||
                folders.Any(path => !Directory.Exists(path))) throw new Exception("Invalid staging folder order.");
            var nonce = new string('A', 64);
            Reject(() => StageCleanup.Root(Path.Combine(cleanup.Root, "other.exe")));
            Reject(() => StageCleanup.Root(Path.Combine(cleanup.Root, "docs", "Ketarin.Updater.exe")));
            var open = StageCleanup.Names().Select(n => File.OpenRead(Path.Combine(cleanup.Root, n))).ToList();
            string receipt;
            try
            {
                receipt = StageCleanup.Receipt(cleanup.Root, nonce, open);
                if (receipt == StageCleanup.Receipt(cleanup.Root, nonce + "B", open))
                    throw new Exception("Unbound cleanup receipt.");
            }
            finally { foreach (var stream in open) stream.Dispose(); }
            if (OperatingSystem.IsWindows())
            {
                var extra = Path.Combine(cleanup.Root, "user.txt");
                File.WriteAllText(extra, "keep");
                try
                {
                    Reject(() => StageCleanup.Reclaim(cleanupImage, nonce, receipt, false));
                    Reject(() => StageCleanup.Reclaim(cleanupImage, nonce, receipt + "!", true));
                    using (var locked = File.OpenRead(cleanupImage))
                    {
                        try { StageCleanup.Reclaim(cleanupImage, nonce, receipt, true); throw new Exception("Locked helper deleted."); }
                        catch (IOException) { }
                    }
                    File.Move(cleanupImage, cleanupImage + ".held");
                    File.Copy(cleanupImage + ".held", cleanupImage);
                    Reject(() => StageCleanup.Reclaim(cleanupImage, nonce, receipt, true));
                    File.Delete(cleanupImage);
                    File.Move(cleanupImage + ".held", cleanupImage);
                    try { StageCleanup.Reclaim(cleanupImage, nonce, receipt, true); throw new Exception("Removed nonempty root."); }
                    catch (IOException) { }
                    if (folders.SkipLast(1).Any(Directory.Exists)) throw new Exception("Known empty folders retained.");
                    if (File.Exists(cleanupImage) || File.ReadAllText(extra) != "keep") throw new Exception("Incorrect cleanup.");
                }
                finally { File.Delete(extra); }
                var rootId = PackageFileGuard.DirectoryId(cleanup.Root);
                Reject(() => PackageFileGuard.DeleteEmptyDirectory(cleanup.Root, default));
                PackageFileGuard.DeleteEmptyDirectory(cleanup.Root, rootId);
                if (Directory.Exists(cleanup.Root)) throw new Exception("Empty root retained.");
            }
        }
        string staged;
        using (var stage = UpdatePackage.StageAsync(data, "1.0.0", digest, default).GetAwaiter().GetResult())
        {
            staged = stage.Root;
            var next = Verify(updated);
            using (var source = UpdatePackage.StageAsync(updated, "1.0.0",
                Convert.ToHexStringLower(SHA256.HashData(updated.ToArray())), default).GetAwaiter().GetResult())
            {
                var portable = new[] { "desktop.json", "GlobalVariables.xml", "profile.db", "user download.bin" };
                byte[] sentinel = [0, 255, 42];
                foreach (var name in portable) File.WriteAllBytes(Path.Combine(staged, name), sentinel);
                void CheckPortable()
                {
                    foreach (var name in portable)
                        if (!File.ReadAllBytes(Path.Combine(staged, name)).SequenceEqual(sentinel))
                            throw new Exception("Portable data changed.");
                }
                var profiles = new List<(string Path, byte[] Bytes, XDocument Expected)>();
                var previousCompression = JobDatabase.CompressDatabases;
                try
                {
                    foreach (var compressed in new[] { false, true })
                    {
                        JobDatabase.CompressDatabases = compressed;
                        var path = Path.Combine(staged, compressed ? "Compressed Ω.db" : "Regular Ω.db");
                        var expected = new XDocument(new XElement("Jobs",
                            new XElement("DownloadSettings", new XElement("ParallelDownloads", 2)),
                            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                                new XElement("Name", Path.GetFileNameWithoutExtension(path)),
                                new XElement("FixedDownloadUrl", "https://example.invalid/{build}"),
                                new XElement("Variables", new XElement("UrlVariable", new XAttribute("Name", "build"),
                                    new XElement("TextualContent", "β 42"))),
                                new XElement("Notes", new string('x', 8192))),
                            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                                new XElement("Name", "Second job"), new XElement("Enabled", false))));
                        JobDatabase.Create(new XDocument(expected), path);
                        var bytes = File.ReadAllBytes(path);
                        if (bytes.AsSpan().IndexOf("KDB1"u8) >= 0 != compressed)
                            throw new Exception("Unexpected profile compression.");
                        profiles.Add((path, bytes, expected));
                    }
                }
                finally { JobDatabase.CompressDatabases = previousCompression; }
                var writes = 0;
                try
                {
                    using var unexpected = original.ReplaceFixture(stage, next, source, name =>
                    {
                        if (name != "LICENSE") throw new Exception("Unexpected first replacement.");
                        writes++;
                        throw new IOException("Injected after verified write");
                    });
                }
                catch (IOException e) when (e.Message == "Injected after verified write") { }
                if (writes != 1) throw new Exception("Rollback fixture did not reach first replacement.");
                original.VerifyInstalled(staged);
                CheckPortable();
                foreach (var profile in profiles)
                {
                    var reopened = JobDatabase.Open(profile.Path);
                    if (!XNode.DeepEquals(profile.Expected.Root, reopened.Root) ||
                        !File.ReadAllBytes(profile.Path).SequenceEqual(profile.Bytes))
                        throw new Exception($"Rollback changed profile {profile.Path}");

                }
                foreach (var outcome in new[] { StartupOutcome.LaunchFailed, StartupOutcome.Exited,
                    StartupOutcome.TimedOutClosed, StartupOutcome.StillRunning })
                {
                    using var pending = original.ReplaceFixture(stage, next, source, _ => { });
                    var restarted = false;
                    if (outcome == StartupOutcome.StillRunning)
                    {
                        try
                        {
                            original.FinishRestart(staged, next, pending, outcome, () => restarted = true);
                            throw new Exception("Accepted unconfirmed desktop.");
                        }
                        catch (IOException) { }
                        next.VerifyInstalled(staged);
                        if (restarted || !original.RecoverFixture(stage, next)) throw new Exception("Lost pending update.");
                    }
                    else if (original.FinishRestart(staged, next, pending, outcome, () => restarted = true) || !restarted)
                        throw new Exception("Failed restart did not restore original.");
                    original.VerifyInstalled(staged);
                    CheckPortable();
                }
                using var backup = original.ReplaceFixture(stage, next, source, _ => { });
                next.VerifyInstalled(staged);
                if (!File.Exists(Path.Combine(backup.Root, "transaction.json"))) throw new Exception("Missing journal.");
                CheckPortable();
                // Reconstruct a crash between the LICENSE write and the manifest write.
                // No transaction catch block runs. Recover using freshly verified inventories.
                var manifestPath = Path.Combine(staged, UpdatePackage.Manifest);
                File.WriteAllBytes(manifestPath, File.ReadAllBytes(Path.Combine(backup.Root, UpdatePackage.Manifest)));
                var old = Verify(data);
                var newer = Verify(updated);
                var license = Path.Combine(staged, "LICENSE");
                var journalPath = Path.Combine(backup.Root, "transaction.json");
                var savedJournal = File.ReadAllBytes(journalPath);
                File.AppendAllText(journalPath, "!");
                Reject(() => old.RecoveryRequired(staged, newer));
                Reject(() => old.RecoverFixture(stage, newer));
                File.WriteAllBytes(journalPath, savedJournal);
                var savedFile = Path.Combine(backup.Root, "LICENSE");
                var valid = File.ReadAllBytes(savedFile);
                File.WriteAllBytes(savedFile, sentinel);
                Reject(() => old.RecoverFixture(stage, newer));
                File.WriteAllBytes(savedFile, valid);
                if (File.ReadAllText(license) != "updated file") throw new Exception("Unsafe recovery write.");
                File.WriteAllBytes(license, sentinel);
                Reject(() => old.RecoverFixture(stage, newer));
                if (!File.ReadAllBytes(license).SequenceEqual(sentinel)) throw new Exception("Modified data overwritten.");
                File.WriteAllText(license, "updated file");
                Reject(() => old.VerifyInstalled(staged));
                if (!old.RecoveryRequired(staged + Path.DirectorySeparatorChar, newer) ||
                    File.ReadAllText(license) != "updated file")
                    throw new Exception("Recovery preflight rejected or mutated the mixed installation.");
                if (!old.RecoverFixture(stage, newer) || old.RecoveryRequired(staged, newer) || old.RecoverFixture(stage, newer))
                    throw new Exception("Recovery was not idempotent.");
                original.VerifyInstalled(staged);
                CheckPortable();
                foreach (var profile in profiles)
                {
                    if (!XNode.DeepEquals(profile.Expected.Root, JobDatabase.Open(profile.Path).Root) ||
                        !File.ReadAllBytes(profile.Path).SequenceEqual(profile.Bytes))
                        throw new Exception("Interrupted recovery changed a profile.");
                    File.Delete(profile.Path);
                }
                using var ready = original.ReplaceFixture(stage, next, source, _ => { });
                if (!original.FinishRestart(staged, next, ready, StartupOutcome.Ready, () => throw new Exception()) ||
                    original.RecoverFixture(stage, next)) throw new Exception("Confirmation failed.");
                next.VerifyInstalled(staged);
                CheckPortable();
                using var oldStage = UpdatePackage.StageAsync(data, "1.0.0", digest, default).GetAwaiter().GetResult();
                using var reset = next.ReplaceFixture(stage, original, oldStage, _ => { });
                next.FinishRestart(staged, original, reset, StartupOutcome.Ready, () => throw new Exception());
                foreach (var name in portable) File.Delete(Path.Combine(staged, name));
            }
            original.VerifyInstalled(staged);
            if (OperatingSystem.IsWindows())
            {
                var alias = Path.Combine(staged, "test-hardlink");
                if (!CreateHardLink(alias, Path.Combine(staged, "LICENSE"), IntPtr.Zero))
                    throw new Exception("Could not create hardlink fixture.");
                try { Reject(() => original.VerifyInstalled(staged)); }
                finally { File.Delete(alias); }
                var junction = Path.Combine(staged, "test-junction");
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /J test-junction docs")
                    { WorkingDirectory = staged, UseShellExecute = false, CreateNoWindow = true })!;
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("Could not create junction fixture.");
                try { Reject(() => PackageFileGuard.OpenWindows(Path.Combine(junction, "build.md"), false).Dispose()); }
                finally { Directory.Delete(junction); }
                original.VerifyInstalled(staged);
            }
            try
            {
                using var collision = stage.Create("LICENSE");
                throw new Exception("Staging overwrote an existing file.");
            }
            catch (IOException) { }
        }
        if (Directory.Exists(staged)) throw new Exception("Temporary package was not removed.");
        if (OperatingSystem.IsWindows())
        {
            var scratch = new UpdatePackage.Stage();
            var tracked = Path.Combine(scratch.Root, "LICENSE");
            var moved = tracked + ".moved";
            try
            {
                scratch.Create("LICENSE").Dispose();
                File.Move(tracked, moved);
                File.WriteAllText(tracked, "unrelated");
                scratch.Dispose();
                if (File.ReadAllText(tracked) != "unrelated") throw new Exception("Cleanup replaced user data.");
            }
            finally
            {
                scratch.Dispose();
                File.Delete(tracked);
                File.Delete(moved);
                Directory.Delete(scratch.Root);
            }
        }
        using (var linked = new MemoryStream())
        {
            linked.Write(data.ToArray());
            using (var zip = new ZipArchive(linked, ZipArchiveMode.Update, true))
                zip.GetEntry("LICENSE")!.ExternalAttributes = unchecked((int)0xa0000000);
            Reject(() => UpdatePackage.StageAsync(linked, "1.0.0",
                Convert.ToHexStringLower(SHA256.HashData(linked.ToArray())), default).GetAwaiter().GetResult());
        }
        Reject(() => UpdatePackage.Verify(data, "1.0.0", new string('0', 64)));
        foreach (var path in new[] { "../escape", "/root", "desktop.json", "Tools/plugin.dll", "LICENSE", "license" })
        {
            using var copy = new MemoryStream();
            copy.Write(data.ToArray());
            using (var zip = new ZipArchive(copy, ZipArchiveMode.Update, true)) zip.CreateEntry(path);
            Reject(() => Verify(copy));
        }
        var root = Directory.CreateTempSubdirectory("Ketarin ü ");
        try
        {
            data.Position = 0;
            ZipFile.ExtractToDirectory(data, root.FullName);
            File.WriteAllText(Path.Combine(root.FullName, "desktop.json"), "private");
            original.VerifyInstalled(root.FullName);
            File.WriteAllText(Path.Combine(root.FullName, "Ketarin.Core.dll"), "changed");
            Reject(() => original.VerifyInstalled(root.FullName));
        }
        finally { root.Delete(true); }
    }
}
