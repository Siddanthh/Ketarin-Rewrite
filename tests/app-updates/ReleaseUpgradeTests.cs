using System.Security.Cryptography;
using System.Xml.Linq;
using Ketarin;

internal static class ReleaseUpgradeTests
{
    // Exercise the first supported upgrade against the actual published inventory.
    // Download only in the RC91 Windows packaging job. Never launch either archive.
    internal static async Task RunAsync(string installedArchive, string candidateArchive)
    {
        const string candidate = "1.0.0-rc.91";
        var (current, publishedHash) = Path.GetFileName(installedArchive) switch
        {
            "rc89.zip" => ("1.0.0-rc.89", "571db87ce580eaadd14a1ee1dbf4d619584092d0192111ade27c1c8b84eac30d"),
            "rc90.zip" => ("1.0.0-rc.90", "9b1408ec02131ae16361d6f7c5f68c82b1ffbdfa801906688ed21c09500b0bfd"),
            _ => throw new InvalidDataException("Unknown installed archive.")
        };
        using var installed = File.OpenRead(installedArchive);
        using var proposed = File.OpenRead(candidateArchive);
        var candidateHash = Convert.ToHexStringLower(SHA256.HashData(proposed));
        var before = UpdatePackage.Verify(installed, current, publishedHash);
        var after = UpdatePackage.Verify(proposed, candidate, candidateHash);
        using var target = await UpdatePackage.StageAsync(installed, current, publishedHash, default);
        using var source = await UpdatePackage.StageAsync(proposed, candidate, candidateHash, default);
        var files = new Dictionary<string, byte[]>();
        var compression = JobDatabase.CompressDatabases;
        try
        {
            var extra = Path.Combine(target.Root, "user.txt");
            File.WriteAllText(extra, "keep");
            files.Add(extra, File.ReadAllBytes(extra));
            foreach (var compressed in new[] { false, true })
            {
                var path = Path.Combine(target.Root, $"profile-{compressed}.db");
                JobDatabase.CompressDatabases = compressed;
                JobDatabase.Create(new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
                    new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", "Upgrade fixture"),
                    new XElement("Notes", new string('x', 8192))))), path);
                files.Add(path, File.ReadAllBytes(path));
            }
            void VerifyUserData()
            {
                foreach (var (path, bytes) in files)
                {
                    if (!File.ReadAllBytes(path).SequenceEqual(bytes) ||
                        (path.EndsWith(".db") && JobDatabase.Open(path).Root?.Element("ApplicationJob")?.Element("Name")?.Value != "Upgrade fixture"))
                        throw new InvalidDataException("Portable data changed during upgrade.");
                }
            }
            try
            {
                using var unexpected = before.ReplaceFixture(target, after, source, _ => throw new IOException("Interrupted fixture"));
                throw new Exception("No replacement occurred.");
            }
            catch (IOException error) when (error.Message == "Interrupted fixture") { }
            before.VerifyInstalled(target.Root);
            VerifyUserData();
            using var backup = before.Replace(target.Root, after, source, default);
            // Simulate the desktop's ready signal so the updater validates and clears
            // its pending marker. No application or user job is launched in this test.
            if (!before.FinishRestart(target.Root, after, backup, StartupOutcome.Ready, () => throw new Exception("Unexpected restart")))
                throw new Exception("Upgrade confirmation failed.");
            after.VerifyInstalled(target.Root);
            VerifyUserData();
            Console.WriteLine($"PASS {current} → {candidate} replacement, rollback and profile reopening. ZIP SHA256 {candidateHash}");
        }
        finally
        {
            JobDatabase.CompressDatabases = compression;
            foreach (var path in files.Keys) File.Delete(path);
        }
    }
}
