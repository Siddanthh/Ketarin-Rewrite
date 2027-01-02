using System.Text;
using System.Text.Json;

namespace Ketarin;

internal sealed partial class UpdatePackage
{
    private const string Pending = ".ketarin-update.pending";

    private static FileStream OpenPending(string root, bool create)
    {
        var path = Path.Combine(root, Pending);
        return OperatingSystem.IsWindows()
            ? PackageFileGuard.OpenWindows(path, create, deleteAccess: true)
            : File.Open(path, create ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static void ClearPending(string root, FileStream marker)
    {
        if (OperatingSystem.IsWindows()) PackageFileGuard.DeleteOpen(marker);
        else File.Delete(Path.Combine(root, Pending)); // Synthetic fixtures only.
    }

    private static byte[] Journal(string root, FileStream marker, IEnumerable<Change> changes) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Root = root,
            Marker = OperatingSystem.IsWindows() ? PackageFileGuard.Inspect(marker.SafeFileHandle)
                : (PackageFileGuard.Identity?)null,
            Changes = changes
        });

    internal bool Recover(string root, UpdatePackage next)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return RecoverCore(Path.GetFullPath(root), next);
    }

    internal bool RecoverFixture(Stage target, UpdatePackage next) => RecoverCore(target.Root, next);

    // The desktop may still have the application binaries mapped. Validate
    // read-only, then require the external helper to repeat validation after exit.
    internal bool RecoveryRequired(string root, UpdatePackage next)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (RecoverCore(root, next, inspectOnly: true)) return true;
        VerifyInstalled(root);
        return false;
    }

    private bool RecoverCore(string root, UpdatePackage next, bool inspectOnly = false)
    {
        FileStream marker;
        try { marker = OpenPending(root, false); }
        catch (FileNotFoundException) { return false; }
        catch (IOException e) when (e.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 2 })
        { return false; }

        using var heldMarker = marker;
        var handles = new Stack<FileStream>();
        var backup = Path.GetTempPath();
        FileStream Hold(string folder, string name, bool write = false)
        {
            var path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            if (!OperatingSystem.IsWindows()) CheckLinks(path);
            var stream = OperatingSystem.IsWindows()
                ? PackageFileGuard.OpenWindows(path, false, exclusiveWrite: write)
                : File.Open(path, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.None);
            handles.Push(stream);
            return stream;
        }
        try
        {
            if (marker.Length is < 1 or > 128 || !hashes.Keys.ToHashSet().SetEquals(next.hashes.Keys))
                throw new InvalidDataException("Invalid pending update.");
            var bytes = new byte[marker.Length];
            marker.ReadExactly(bytes);
            var leaf = Encoding.UTF8.GetString(bytes);
            const string prefix = "Ketarin-update-";
            if (!leaf.StartsWith(prefix, StringComparison.Ordinal) || leaf.Length == prefix.Length ||
                leaf.EndsWith('.') || !leaf.Skip(prefix.Length).All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
                throw new InvalidDataException("Invalid backup directory.");
            backup = Path.Combine(backup, leaf);
            var expected = new List<Change>();
            var restore = new Stack<(FileStream Target, FileStream Original, Change Info)>();
            foreach (var (name, before) in hashes)
            {
                var after = next.hashes[name];
                var unchanged = before == after ? Hold(root, name) : null;
                if (unchanged != null)
                {
                    if (Digest(unchanged) != before) throw new InvalidDataException($"Modified file: {name}");
                    continue;
                }
                var target = Hold(root, name, !inspectOnly);
                var info = new Change(name, before, after,
                    OperatingSystem.IsWindows() ? PackageFileGuard.Inspect(target.SafeFileHandle) : null);
                expected.Add(info);
                var original = Hold(backup, name);
                if (Digest(original) != before) throw new InvalidDataException($"Invalid backup: {name}");
                var current = Digest(target);
                if (current == before) continue;
                if (current != after) throw new InvalidDataException($"Unrecognized contents: {name}");
                restore.Push((target, original, info));
            }

            // Never deserialize paths or instructions from disk.
            var journal = Hold(backup, "transaction.json");
            var canonical = Journal(root, marker, expected);
            if (journal.Length != canonical.Length) throw new InvalidDataException("Invalid journal size.");
            var actual = new byte[canonical.Length];
            journal.ReadExactly(actual);
            if (!actual.SequenceEqual(canonical)) throw new InvalidDataException("Journal or file identity changed.");
            if (inspectOnly) return true;
            foreach (var (target, original, info) in restore)
            {
                if (OperatingSystem.IsWindows() && PackageFileGuard.Inspect(target.SafeFileHandle) != info.Identity)
                    throw new InvalidDataException("Changed recovery target.");
                original.Position = target.Position = 0;
                original.CopyTo(target);
                target.SetLength(original.Length);
                target.Flush(true);
                target.Position = 0;
                if (Digest(target) != info.Before) throw new IOException($"Restore failed: {info.Name}");
            }
            ClearPending(root, marker);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Recovery stopped. Keep {backup} and inspect the pending update before retrying. {e.Message}", e);
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }
}
