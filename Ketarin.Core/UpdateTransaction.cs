using System.Text.Json;

namespace Ketarin;

internal sealed partial class UpdatePackage
{
    private sealed record Change(string Name, string Before, string After, PackageFileGuard.Identity? Identity);

    // Both inventories originate in independently verified official archives.
    // Retain the returned journal and backups until the new process acknowledges startup.
    internal Stage Replace(string root, UpdatePackage next, Stage source, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        return ReplaceCore(root, next, source, token, null);
    }

    internal Stage ReplaceFixture(Stage target, UpdatePackage next, Stage source, Action<string> afterWrite) =>
        ReplaceCore(target.Root, next, source, default, afterWrite);

    private Stage ReplaceCore(string root, UpdatePackage next, Stage source, CancellationToken token,
        Action<string>? afterWrite)
    {
        token.ThrowIfCancellationRequested();
        if (!hashes.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(next.hashes.Keys))
            throw new InvalidDataException("Inventory changes require a manual update.");
        root = Path.GetFullPath(root);
        VerifyInstalled(root);
        next.VerifyInstalled(source.Root);
        var backup = new Stage();
        var handles = new Stack<FileStream>();
        var changes = new List<(Change Info, FileStream Target, FileStream Input, FileStream Original)>();
        FileStream? pending = null;
        var attempted = 0;
        var retain = false;
        FileStream Hold(string folder, string name, bool write = false)
        {
            var path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            if (!OperatingSystem.IsWindows()) CheckLinks(path);
            var file = OperatingSystem.IsWindows()
                ? PackageFileGuard.OpenWindows(path, false, exclusiveWrite: write)
                : File.Open(path, FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.None);
            handles.Push(file);
            return file;
        }
        static void Check(FileStream file, string hash)
        {
            file.Position = 0;
            if (Digest(file) != hash) throw new InvalidDataException("Transaction file changed.");
            file.Position = 0;
        }
        static void Rewrite(FileStream input, FileStream target, string hash)
        {
            input.Position = target.Position = 0;
            input.CopyTo(target);
            target.SetLength(input.Length);
            target.Flush(true);
            Check(target, hash);
        }
        try
        {
            foreach (var (name, before) in hashes)
            {
                token.ThrowIfCancellationRequested();
                var after = next.hashes[name];
                if (before == after) continue;
                var target = Hold(root, name, true);
                var input = Hold(source.Root, name);
                Check(target, before);
                Check(input, after);
                using (var copy = backup.Create(name))
                {
                    target.CopyTo(copy);
                    copy.Flush(true);
                }
                var original = Hold(backup.Root, name);
                Check(original, before);
                var info = new Change(name, before, after,
                    OperatingSystem.IsWindows() ? PackageFileGuard.Inspect(target.SafeFileHandle) : null);
                changes.Add((info, target, input, original));
            }
            pending = OpenPending(root, true);
            if (OperatingSystem.IsWindows()) backup.MarkerIdentity = PackageFileGuard.Inspect(pending.SafeFileHandle);
            using (var journal = backup.Create("transaction.json"))
            {
                journal.Write(Journal(root, pending, changes.Select(c => c.Info)));
                journal.Flush(true);
            }
            pending.Write(System.Text.Encoding.ASCII.GetBytes(Path.GetFileName(backup.Root)));
            pending.Flush(true);
            foreach (var (info, target, input, _) in changes)
            {
                token.ThrowIfCancellationRequested();
                Check(target, info.Before);
                if (OperatingSystem.IsWindows() && PackageFileGuard.Inspect(target.SafeFileHandle) != info.Identity)
                    throw new IOException("Application file identity changed.");
                attempted++;
                Rewrite(input, target, info.After);
                afterWrite?.Invoke(info.Name);
            }
            token.ThrowIfCancellationRequested();
            retain = true;
            return backup;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            while (attempted > 0)
            {
                var (info, target, _, original) = changes[--attempted];
                try
                {
                    if (OperatingSystem.IsWindows() && PackageFileGuard.Inspect(target.SafeFileHandle) != info.Identity)
                        throw new IOException("Cannot safely restore changed file identity.");
                    Check(original, info.Before);
                    Rewrite(original, target, info.Before);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1)
            {
                retain = true;
                throw new AggregateException($"Recovery required. Backups retained in {backup.Root}", errors);
            }
            throw;
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
            using (pending)
            {
                if (!retain && pending != null) ClearPending(root, pending);
            }
            if (!retain) backup.Dispose();
        }
    }
}
