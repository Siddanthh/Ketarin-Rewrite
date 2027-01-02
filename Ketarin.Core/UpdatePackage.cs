using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ketarin;

// Read-only preflight. The caller must obtain the expected digest independently
// from the official release. A manifest on disk is never an ownership authority.
internal sealed partial class UpdatePackage
{
    internal const string Manifest = "Ketarin.package";
    private readonly Dictionary<string, string> hashes = new(StringComparer.Ordinal);
    private UpdatePackage() { }

    internal static string[] Inventory()
    {
        using var reader = new StreamReader(typeof(UpdatePackage).Assembly.GetManifestResourceStream("Ketarin.PackageFiles")!);
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static string Digest(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    internal static UpdatePackage Verify(Stream source, string version, string expectedSha256)
    {
        _ = ReleaseVersion.Parse(version);
        source.Position = 0;
        if (!string.Equals(Digest(source), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release checksum mismatch.");
        source.Position = 0;
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var names = Inventory();
        var allowed = names.Append(Manifest).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 512L * 1024 * 1024;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length > remaining) throw new InvalidDataException("Expanded release exceeds updater limit.");
            remaining -= entry.Length;
            var path = entry.FullName;
            var directory = path.EndsWith('/');
            var kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if (!seen.Add(path) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                kind != 0 && kind != (directory ? 0x4000 : 0x8000) ||
                (directory ? entry.Length != 0 || !names.Any(n => n.StartsWith(path, StringComparison.Ordinal))
                           : !allowed.Remove(path)))
                throw new InvalidDataException("Unexpected or unsafe release entry.");
        }
        if (allowed.Count != 0) throw new InvalidDataException("Incomplete release package.");

        var result = new UpdatePackage();
        var manifest = new StringBuilder($"Ketarin Windows x64 {version}\n");
        foreach (var name in names)
        {
            using var input = zip.GetEntry(name)!.Open();
            var hash = Digest(input);
            result.hashes.Add(name, hash);
            manifest.Append(hash).Append("  ").Append(name).Append('\n');
        }
        foreach (var project in new[] { "Ketarin.Desktop", "Ketarin.Cli", "Ketarin.Updater" })
        {
            using var input = zip.GetEntry(project + ".deps.json")!.Open();
            using var deps = JsonDocument.Parse(input);
            if (!deps.RootElement.GetProperty("libraries").TryGetProperty(project + "/" + version, out _))
                throw new InvalidDataException("Unexpected package version.");
        }
        var bytes = Encoding.ASCII.GetBytes(manifest.ToString());
        using var stored = zip.GetEntry(Manifest)!.Open();
        result.hashes.Add(Manifest, Digest(stored));
        if (result.hashes[Manifest] != Convert.ToHexStringLower(SHA256.HashData(bytes)))
            throw new InvalidDataException("Package inventory mismatch.");
        return result;
    }

    // Only an updater-owned stage can receive extracted files.
    internal static async Task<Stage> StageAsync(Stream source, string version, string expectedSha256,
        CancellationToken token, Stage? destination = null)
    {
        token.ThrowIfCancellationRequested();
        var package = Verify(source, version, expectedSha256);
        source.Position = 0;
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var stage = destination ?? new Stage();
        try
        {
            foreach (var name in package.hashes.Keys)
            {
                token.ThrowIfCancellationRequested();
                // Use only inventory names, never archive-supplied paths.
                using var input = zip.GetEntry(name)!.Open();
                using var output = stage.Create(name);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            package.VerifyInstalled(stage.Root);
            stage.Verified = package;
            token.ThrowIfCancellationRequested();
            return stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }

    internal sealed class Stage : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("Ketarin-update-").FullName;
        private readonly Dictionary<string, PackageFileGuard.Identity> directories = new();

        internal Stage()
        {
            if (OperatingSystem.IsWindows()) directories.Add(Root, PackageFileGuard.DirectoryId(Root));
        }

        internal PackageFileGuard.Identity OriginalDirectory(string path) => directories[path];

        private readonly Stack<string> files = new();
        private readonly Stack<string> folders = new();
        private readonly HashSet<string> created = new();
        private readonly Dictionary<string, PackageFileGuard.Identity> identities = new();
        internal PackageFileGuard.Identity? MarkerIdentity { get; set; }
        internal bool RecoveryOnly { get; set; }
        internal UpdatePackage? Verified { private get; set; }

        internal void PinHelper(Stack<FileStream> pins)
        {
            if (disposed || Verified == null) throw new InvalidDataException("Unverified updater stage.");
            foreach (var name in StageCleanup.Names())
            {
                var path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
                var file = PackageFileGuard.OpenWindows(path, false);
                pins.Push(file);
                if (!identities.TryGetValue(path, out var expected) ||
                    PackageFileGuard.Inspect(file.SafeFileHandle) != expected ||
                    (Verified.hashes.TryGetValue(name, out var hash) && Digest(file) != hash))
                    throw new InvalidDataException("Staged updater files changed.");
            }
        }

        private bool disposed;

        internal FileStream Create(string name)
        {
            if (name is not ("transaction.json" or "installed.zip" or "proposed.zip") && name != Manifest && !Inventory().Contains(name)) throw new InvalidDataException("Unknown package file.");
            var folder = Root;
            CheckLinks(folder);
            foreach (var part in name.Split('/').SkipLast(1))
            {
                folder = Path.Combine(folder, part);
                if (created.Add(folder))
                {
                    if (Path.Exists(folder)) throw new IOException("Staging folder collision.");
                    Directory.CreateDirectory(folder);
                    if (OperatingSystem.IsWindows()) directories.Add(folder, PackageFileGuard.DirectoryId(folder));
                    folders.Push(folder);
                }
                CheckLinks(folder);
            }
            var path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
            var output = OperatingSystem.IsWindows() ? PackageFileGuard.OpenWindows(path, create: true)
                : File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (OperatingSystem.IsWindows())
            {
                try { identities.Add(path, PackageFileGuard.Inspect(output.SafeFileHandle)); }
                catch { output.Dispose(); throw; }
            }
            files.Push(path);
            return output;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Leave unexpected files alone. Never recursively remove a directory.
            foreach (var path in files.Concat(folders).Append(Root))
            {
                try
                {
                    CheckLinks(path);
                    if (identities.TryGetValue(path, out var identity))
                        PackageFileGuard.DeleteStagedFile(path, identity);
                    else if (OperatingSystem.IsWindows())
                        PackageFileGuard.DeleteEmptyDirectory(path, directories[path]);
                    else if (Directory.Exists(path))
                        Directory.Delete(path);
                    else File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
        }
    }

    private static void CheckLinks(string path)
    {
        var parts = new Stack<string>();
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            parts.Push(part);
        foreach (var part in parts)
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked package path.");
    }

    // Invoke on the verified ORIGINAL release, never the proposed replacement.
    internal void VerifyInstalled(string root)
    {
        foreach (var (name, expected) in hashes)
        {
            var path = Path.Combine(Path.GetFullPath(root), name.Replace('/', Path.DirectorySeparatorChar));
            if (!OperatingSystem.IsWindows()) CheckLinks(path);
            using var file = OperatingSystem.IsWindows() ? PackageFileGuard.OpenWindows(path, create: false) : File.OpenRead(path);
            if (Digest(file) != expected)
                throw new InvalidDataException($"Modified application file: {name}");
        }
    }
}
