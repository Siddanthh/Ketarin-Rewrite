using System.Diagnostics;
using System.Security.Cryptography;
using System.Xml.Linq;

internal static class SevenZipTool
{
    internal static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Tools", "7-Zip");
    internal static string PortableExecutable => Path.Combine(DirectoryPath, "7z.exe");

    internal static string? FindExecutable()
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(dir)) continue;
            try { if (File.Exists(Path.Combine(dir, "7z.exe"))) return Path.GetFullPath(Path.Combine(dir, "7z.exe")); }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { }
        }
        return new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
            Path.Combine(AppContext.BaseDirectory, "7z.exe"), PortableExecutable }.FirstOrDefault(File.Exists);
    }

    internal static async Task DownloadAsync(IProgress<string> progress, CancellationToken token, IProgress<TransferStatus>? transfers = null)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
            throw new InvalidDataException("The optional portable 7-Zip download currently supports Windows x64.");
        var root = Path.GetFullPath(Path.GetTempPath());
        var stage = Path.GetFullPath(Path.Combine(root, "Ketarin-7zip-" + Guid.NewGuid().ToString("N")));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(root), Path.GetDirectoryName(stage), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid temporary directory.");
        Directory.CreateDirectory(stage);
        try
        {
            using var client = JobVariables.CreateClient(new XElement("ApplicationJob"));
            progress.Report("Checking the official 7-Zip release...");
            var choice = GitHubReleaseSource.SelectionUrl("https://github.com/ip7z/7zip", null);
            var assets = await GitHubReleaseSource.ListAsync(client, choice, token);
            var asset = GitHubReleaseSource.Pick(assets, "7z*-x64.msi");
            if (asset.Sha256 is null || asset.Size is null or <= 0 or > 20 * 1024 * 1024)
                throw new InvalidDataException("The official release did not supply a verifiable MSI.");
            var package = Path.Combine(stage, "7zip.msi");
            progress.Report("Downloading 7-Zip " + asset.Tag + "...");
            using (var response = await client.GetAsync(asset.Download, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                transfers?.Report(new(TransferPhase.Downloading, 0, asset.Size));
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = File.Create(package);
                var buffer = new byte[65536];
                long count = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, token);
                    if (read == 0) break;
                    count += read;
                    if (count > asset.Size.Value) throw new InvalidDataException("The downloaded MSI exceeds the expected size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    transfers?.Report(new(TransferPhase.Downloading, count, asset.Size));
                }
                if (count != asset.Size.Value) throw new InvalidDataException("The downloaded MSI is incomplete.");
            }
            transfers?.Report(new(TransferPhase.Verifying));
            await using (var input = File.OpenRead(package))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("7-Zip MSI checksum verification failed.");
            token.ThrowIfCancellationRequested();
            progress.Report("Extracting the verified official MSI (no system installation)...");
            var extracted = Path.Combine(stage, "extracted");
            Directory.CreateDirectory(extracted);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "/a", package, "/qn", "/norestart", "TARGETDIR=" + extracted }) start.ArgumentList.Add(arg);
            using (var process = Process.Start(start) ?? throw new IOException("Could not start Windows Installer."))
            {
                // Allow the administrative extraction to finish before deleting its staging files.
                await process.WaitForExitAsync();
                if (process.ExitCode != 0) throw new IOException("7-Zip MSI extraction failed (exit code " + process.ExitCode + ").");
            }
            token.ThrowIfCancellationRequested();
            var executable = Directory.EnumerateFiles(extracted, "7z.exe", SearchOption.AllDirectories).SingleOrDefault()
                ?? throw new InvalidDataException("The MSI does not contain 7z.exe.");
            var source = Path.GetDirectoryName(executable)!;
            foreach (var file in new[] { "7z.exe", "7z.dll" })
                if (!File.Exists(Path.Combine(source, file))) throw new InvalidDataException("The portable 7-Zip files are incomplete.");
            for (string? path = DirectoryPath; path is not null; path = Path.GetDirectoryName(path))
                if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("7-Zip destination contains a symbolic link or junction.");
            Directory.CreateDirectory(DirectoryPath);
            foreach (var file in new[] { "7z.exe", "7z.dll", "License.txt", "readme.txt" })
            {
                var from = Path.Combine(source, file); var to = Path.Combine(DirectoryPath, file);
                if (!File.Exists(from)) continue;
                if (File.Exists(to) && File.GetAttributes(to).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("7-Zip destination contains a symbolic link.");
                File.Copy(from, to, overwrite: true);
            }
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
