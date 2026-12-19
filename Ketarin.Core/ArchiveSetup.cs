using System.Diagnostics;
using System.Xml.Linq;
using System.IO.Compression;
using System.IO.Enumeration;

internal static class ArchiveSetup
{
    internal static async Task ExtractAsync(string archive, string target, string include, string exclude, bool flatten, bool overwrite,
        bool delete, XElement job, CancellationToken token, Action<string> log)
    {
        if (!File.Exists(archive)) throw new FileNotFoundException("Archive not found.", archive);
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var stage = Path.GetFullPath(Path.Combine(temp, "Ketarin-extract-" + Guid.NewGuid().ToString("N")));
        if (!string.Equals(Path.GetDirectoryName(stage), temp, StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid extraction staging path.");
        Directory.CreateDirectory(stage);
        try
        {
            var selected = new List<(string Source, string Relative)>();
            // ZIP is recognized by its contents, not by filename. Other formats use installed 7-Zip.
            ZipArchive? zip;
            // Only failure to open the archive as ZIP permits fallback. A ZIP that
            // opened successfully but failed validation must never reach 7-Zip.
            try { zip = ZipFile.OpenRead(archive); }
            catch (InvalidDataException) { zip = null; }
            if (zip is not null)
            {
                using (zip)
                {
                    // ZIP central directory validation can be deferred until Entries is read.
                    // Reject unsafe members before writing anything, including excluded entries.
                    var entries = new List<(ZipArchiveEntry Entry, string Output)>();
                    foreach (var entry in zip.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        var mode = (entry.ExternalAttributes >> 16) & 0xF000;
                        if (mode is 0xA000 or 0x6000 or 0x2000 or 0x1000 or 0xC000
                            || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("Archive contains a symbolic link or special file.");
                        var relative = entry.FullName.TrimEnd('/', '\\').Replace('/', Path.DirectorySeparatorChar);
                        _ = SafePath(stage, relative);
                        if (entry.Name.Length == 0 || entry.FullName.EndsWith('\\')) continue;
                        if (!Matches(relative, include, exclude)) continue;
                        var output = SafePath(stage, relative);
                        selected.Add((output, relative));
                        entries.Add((entry, output));
                    }
                    foreach (var (entry, output) in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                        await using var input = entry.Open();
                        await using var file = File.Open(output, FileMode.CreateNew, FileAccess.Write);
                        await input.CopyToAsync(file, token);
                    }
                }
            }
            else
            {
                await Extract7ZipAsync(archive, stage, token, log);
                foreach (var file in EnumerateSafe(stage))
                {
                    var relative = Path.GetRelativePath(stage, file);
                    if (Matches(relative, include, exclude)) selected.Add((file, relative));
                }
            }
            if (selected.Count == 0) throw new InvalidDataException("No archive files matched the selection.");
            var outputs = selected.Select(item => (item.Source, Target: SafePath(target, flatten ? Path.GetFileName(item.Relative) : item.Relative))).ToArray();
            if (outputs.Select(item => item.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Length)
                throw new InvalidDataException("Archive contains multiple files with the same destination. Disable flattening or narrow the selection.");
            if (outputs.Any(item => DownloadVersions.SamePath(item.Target, archive))) throw new InvalidDataException("Extraction would overwrite its own source archive.");
            // Preflight every destination before touching installed files.
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                EnsureNoLinks(item.Target);
            }
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                EnsureNoLinks(item.Target);
                if (!overwrite && File.Exists(item.Target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                File.Copy(item.Source, item.Target, overwrite);
                log("Extracted " + item.Target);
            }
            if (delete)
            {
                if (DownloadVersions.Enabled(job) || DownloadVersions.Find(job, archive) is { } entry && DownloadVersions.Pinned(entry)
                    || job.Element(DownloadVersions.SnapshotName) is not null)
                    log("Kept archive because version retention protects it.");
                else File.Delete(archive);
            }
        }
        finally
        {
            // This is a freshly created, uniquely named staging directory. Never follow directory links.
            try { Directory.Delete(stage, recursive: true); } catch (IOException error) { log("Could not remove extraction staging folder: " + error.Message); }
        }
    }

    private static bool Matches(string path, string include, string exclude)
    {
        var name = Path.GetFileName(path);
        bool Any(string patterns) => patterns.Split([';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(pattern => FileSystemName.MatchesSimpleExpression(pattern.Replace('\\', '/'), path.Replace('\\', '/'), ignoreCase: true)
                || FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));
        return (string.IsNullOrWhiteSpace(include) || Any(include)) && !Any(exclude);
    }

    private static string SafePath(string root, string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains(':')
            || relative.Split(['/', '\\']).Any(part => part is ".." or "." || part.EndsWith(' ') || part.EndsWith('.')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || BatchDownload.IsReservedName(part)))
            throw new InvalidDataException("Unsafe archive path: " + relative);
        var path = Path.GetFullPath(relative, Path.GetFullPath(root));
        var prefix = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe archive path: " + relative);
        return path;
    }

    private static void EnsureNoLinks(string path) => SetupPathSafety.EnsureNoLinks(path, "Archive destination contains a symbolic link or junction: ");

    private static IEnumerable<string> EnumerateSafe(string directory)
    {
        foreach (var item in Directory.EnumerateFileSystemEntries(directory))
        {
            var flags = File.GetAttributes(item);
            if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Archive contains a symbolic link or junction.");
            if (flags.HasFlag(FileAttributes.Directory)) { foreach (var child in EnumerateSafe(item)) yield return child; }
            else yield return item;
        }
    }

    private static async Task Extract7ZipAsync(string archive, string stage, CancellationToken token, Action<string> log)
    {
        var tool = SevenZipTool.FindExecutable() ?? throw new InvalidDataException("7-Zip is not installed. Use Preferences > Global settings > Plugins to download it.");
        var listing = await RunAsync(["l", "-slt", "--", archive]);
        var boundary = listing.IndexOf("----------", StringComparison.Ordinal);
        if (boundary < 0) throw new InvalidDataException("7-Zip could not list archive contents.");
        foreach (var line in listing[boundary..].Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.StartsWith("Path = ", StringComparison.Ordinal)) _ = SafePath(stage, line[7..]);
            if (line.StartsWith("Symbolic Link = ", StringComparison.Ordinal) || line.StartsWith("Hard Link = ", StringComparison.Ordinal))
                throw new InvalidDataException("Archive contains a symbolic or hard link.");
        }
        await RunAsync(["x", "-y", "-o" + stage, "--", archive]);
        // 7-Zip opens tar.gz/tar.xz as a compression stream. If there is a single tar,
        // unpack its contents as well, recognizing the ustar header rather than its name.
        var files = EnumerateSafe(stage).ToArray();
        if (files.Length == 1 && (listing.Contains("Type = gzip", StringComparison.OrdinalIgnoreCase) || listing.Contains("Type = xz", StringComparison.OrdinalIgnoreCase)
            || listing.Contains("Type = bzip2", StringComparison.OrdinalIgnoreCase) || listing.Contains("Type = zstd", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = File.OpenRead(files[0]);
            if (stream.Length >= 512)
            {
                stream.Position = 257; var magic = new byte[5]; stream.ReadExactly(magic);
                if (System.Text.Encoding.ASCII.GetString(magic) == "ustar")
                {
                    stream.Dispose();
                    var nested = Path.Combine(stage, "tar-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(nested);
                    await Extract7ZipAsync(files[0], nested, token, log);
                    File.Delete(files[0]);
                    foreach (var item in Directory.EnumerateFileSystemEntries(nested).ToArray())
                    {
                        var output = SafePath(stage, Path.GetFileName(item));
                        if (Directory.Exists(item)) Directory.Move(item, output); else File.Move(item, output);
                    }
                    Directory.Delete(nested);
                }
            }
        }
        log("7-Zip extracted archive contents.");

        async Task<string> RunAsync(string[] arguments)
        {
            var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Could not start 7-Zip. Install 7-Zip for non-ZIP archives.");
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token);
            try { await process.WaitForExitAsync(token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            var output = await stdout; var error = await stderr;
            if (process.ExitCode != 0) throw new InvalidDataException($"7-Zip failed ({process.ExitCode}): {error}\n{output}");
            return output;
        }
    }
}
