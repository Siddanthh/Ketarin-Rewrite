using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static partial class DirectDownload
{
    private static string? ArchiveRevision(string output, DateTime timestamp)
    {
        if (!File.Exists(output))
            return null;

        var folder = output + ".ketarin-revisions";
        Directory.CreateDirectory(folder);
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The revision folder is a reparse point. The downloaded file was preserved.");
        var archive = RevisionPath(folder, timestamp);
        CopyRevision(output, archive);
        return archive;
    }

    private static string RevisionPath(string folder, DateTime timestamp) =>
        Path.Combine(folder, $"{timestamp:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.revision");

    private static void CopyRevision(string source, string destination)
    {
        var temporary = destination + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: false);
            var attributes = File.GetAttributes(temporary);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(temporary, attributes & ~FileAttributes.ReadOnly);
            File.Move(temporary, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static IEnumerable<string> ManagedRevisions(string folder) =>
        Directory.EnumerateFiles(folder, "*.revision").Where(file =>
            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"^\d{21}-[0-9a-f]{32}\.revision$"));

    private static void SeedLegacyRevisions(XElement job, string output, string archive, DateTime timestamp, int capacity,
        Action<string> log, IReadOnlySet<string>? protectedPaths)
    {
        var destination = Path.GetDirectoryName(archive)!;
        var prefix = Path.GetFileNameWithoutExtension(output) + ".";
        var extension = Path.GetExtension(output);
        try
        {
            var previousModified = File.GetLastWriteTimeUtc(archive);
            if (ManagedRevisions(destination).Any(path => !SamePath(path, archive)))
                return;
            var candidates = Directory.EnumerateFiles(Path.GetDirectoryName(output)!, $"{prefix}*{extension}")
                .Select(path => (Path: path, Number: RevisionNumber(path)))
                .Where(candidate => candidate.Number > 0)
                .OrderBy(candidate => candidate.Number);
            var copied = 0;
            foreach (var candidate in candidates)
            {
                if (HasState(job, candidate.Path)
                    || IsProtectedPreviousPath(job, candidate.Path, protectedPaths) || HasReparsePoint(candidate.Path)
                    || File.GetLastWriteTimeUtc(candidate.Path) > previousModified)
                    continue;
                CopyRevision(candidate.Path, RevisionPath(destination, timestamp.AddTicks(-candidate.Number)));
                log($"Imported legacy revision {candidate.Path}");
                if (++copied == capacity)
                    break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"Could not import older revisions: {error.Message}");
        }

        int RevisionNumber(string path)
        {
            var name = Path.GetFileName(path);
            if (name.Length <= prefix.Length + extension.Length || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || name[prefix.Length] == '0')
                return 0;
            return int.TryParse(name.AsSpan(prefix.Length, name.Length - prefix.Length - extension.Length),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
        }
    }

    private static void PruneRevisions(string folder, int count, Action<string> log)
    {
        try
        {
            foreach (var excess in ManagedRevisions(folder).OrderDescending(StringComparer.Ordinal).Skip(count - 1))
                File.Delete(excess);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"Could not prune older revisions: {error.Message}");
        }
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static bool HasReparsePoint(string path)
    {
        for (string? entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
        {
            if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                return true;
        }
        return false;
    }

    private static bool IsProtectedPreviousPath(XElement job, string path, IReadOnlySet<string>? protectedPaths) =>
        protectedPaths?.Contains(path) == true || protectedPaths?.Contains(GetStatePath(path)) == true
        || job.Parent?.Elements("ApplicationJob").Any(other => !ReferenceEquals(job, other)
            && ReferencesPath(other, path)) == true
        || job.Document?.Annotation<OtherProfileFiles>()?.Paths.Any(profile => ProfileMayReferencePath(profile, path)) == true;

    internal sealed record OtherProfileFiles(string[] Paths);

    private static bool ReferencesPath(XElement job, string path) =>
        MatchesPath(path, BackupFile.PreviousPath(job)) || MatchesPath(path, (string?)job.Element("TargetPath"))
        || DownloadVersions.References(job, path);

    private static bool ProfileMayReferencePath(string profile, string path)
    {
        if (SamePath(profile, path))
            return true;
        try
        {
            _ = File.GetAttributes(profile);
            if (JobDatabase.IsDatabase(profile) && JobDatabase.DetectFormat(profile) == JobDatabase.WorkspaceFormat.Legacy)
                return false; // A legacy migration source is not an active rewrite profile.
            return BackupFile.Open(profile).Root!.Elements("ApplicationJob").Any(job => ReferencesPath(job, path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException
            or InvalidDataException or ArgumentException or NotSupportedException) { return true; }
    }

    private static bool MatchesPath(string expected, string? candidate) =>
        !string.IsNullOrEmpty(candidate) && Path.IsPathFullyQualified(candidate) && SamePath(expected, candidate);

    private static bool MatchesSavedLegacyFile(XElement job, string path)
    {
        var file = new FileInfo(path);
        try
        {
            return file.Exists && FileUpdateCheck.ReadSavedSize(job) == file.Length
                && FileUpdateCheck.ReadSavedDate(job)?.UtcDateTime == file.LastWriteTimeUtc
                && !HasReparsePoint(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class RetainedArchive(XElement job, XElement entry, string output, string archive, string hash,
        Action<string> log) : IDisposable
    {
        private bool committed;
        internal void Commit()
        {
            if (committed) return;
            // An editor may have replaced the XML nodes while the download was in flight.
            if (DownloadVersions.Find(job, output) is { } current)
                current.SetAttributeValue("path", archive);
            else if (entry.Parent is not null)
                entry.SetAttributeValue("path", archive);
            DownloadVersions.MarkRetained(DownloadVersions.Find(job, archive));
            committed = true;
            log($"Saved previous version to {archive}");
        }
        public void Dispose()
        {
            if (committed) return;
            try
            {
                // If a hook or a failed replacement changed the original file, the archive
                // is the only reliable copy. Keep it rather than discarding it on failure.
                if (File.Exists(output))
                {
                    using var stream = File.OpenRead(output);
                    if (string.Equals(Convert.ToHexString(SHA256.HashData(stream)), hash, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(archive);
                        return;
                    }
                }
                Commit();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Commit(); log($"Retained backup preserved: {error.Message}"); }
        }
    }

    private static async Task<RetainedArchive?> ArchiveRetainedAsync(XElement job, string output, string hash, CancellationToken token,
        Action<string> log)
    {
        var entry = DownloadVersions.Find(job, output);
        if (entry is null || !DownloadVersions.Enabled(job) && !DownloadVersions.Pinned(entry))
            return null;
        if (HasReparsePoint(output) || !string.Equals((string?)entry.Attribute("sha256"), hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cannot safely preserve the previous downloaded version. The target was not replaced.");
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(Path.GetDirectoryName(output)!, ".ketarin-versions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        if (HasReparsePoint(folder))
            throw new IOException("The retained package folder contains a reparse point.");
        var archive = Path.Combine(folder, Path.GetFileName(output));
        CopyRevision(output, archive);
        try
        {
            if (!string.Equals(await HashFileAsync(archive, token), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The previous downloaded file changed while it was being preserved.");
        }
        catch { File.Delete(archive); throw; }
        return new RetainedArchive(job, entry, output, archive, hash, log);
    }

    private static async Task FinishRetentionAsync(XElement job, string? previous, Guid? jobId, string output, bool remember,
        CancellationToken token, Action<string> log, IReadOnlySet<string>? protectedPaths)
    {
        if (!remember && DownloadVersions.Enabled(job)) return;
        if (!remember || !DownloadVersions.Enabled(job))
        {
            await CleanPreviousAsync(job, previous, jobId, output, token, log, protectedPaths);
            if (remember) DownloadVersions.ForgetUnretainedPrevious(job, previous, output);
            return;
        }
        if (DownloadVersions.Find(job, previous) is { } prior && !SamePath(previous!, output))
            DownloadVersions.MarkRetained(prior);
        if (DownloadVersions.Mode(job) != "Count") return;
        var versions = DownloadVersions.Available(job);
        // Pinned files are additional to the latest N versions, rather than displacing them.
        foreach (var version in versions.Skip(DownloadVersions.Count(job)).Where(version => !version.Pinned && !version.Latest
            && (bool?)version.Entry?.Attribute("unverified") != true))
        {
            try { await RemoveRetainedAsync(job, version, token, log, protectedPaths); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            { log($"Kept retained version: {error.Message}"); }
        }
    }

    internal static async Task RollbackAsync(XElement job, DownloadVersions.VersionFile version, CancellationToken token,
        Action<string> log)
    {
        var path = version.Path;
        var previous = BackupFile.PreviousPath(job);
        if (DownloadVersions.SamePath(previous, path))
            throw new InvalidDataException("This version is already current.");
        if (version.Entry is null || version.Entry.Parent != job.Element(DownloadVersions.HistoryName)
            || !DownloadVersions.SamePath(DownloadVersions.EntryPath(job, version.Entry), path)
            || (bool?)version.Entry.Attribute("unverified") == true || version.Hash is null
            || !string.Equals((string?)version.Entry.Attribute("sha256"), version.Hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This retained package has no verified download record.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path, GetStatePath(path) };
        if (previous is not null && Path.IsPathFullyQualified(previous))
        {
            paths.Add(previous);
            paths.Add(GetStatePath(previous));
        }
        lock (ActivePaths)
        {
            if (paths.Overlaps(ActivePaths))
                throw new InvalidDataException("Another download is using these files.");
            ActivePaths.UnionWith(paths);
        }
        try
        {
            if (!File.Exists(path) || HasReparsePoint(path) || new FileInfo(path).Length != version.Size
                || !string.Equals(version.Hash, await HashFileAsync(path, token), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The retained package is missing, unsafe or has changed since it was downloaded.");
            try
            {
                if (HasState(job, path) && (await ReadStateAsync(job, path, token))?.JobId is { } owner
                    && (!Guid.TryParse((string?)job.Attribute("Guid"), out var jobId) || owner != jobId))
                    throw new InvalidDataException("Another job owns the retained package.");
            }
            catch (JsonException error)
            {
                throw new InvalidDataException("The retained package metadata is invalid.", error);
            }
            token.ThrowIfCancellationRequested();
            if (BackupFile.PreviousPath(job) != previous || version.Entry.Parent != job.Element(DownloadVersions.HistoryName))
                throw new InvalidDataException("The job changed while verifying the package. Try again.");
            DownloadVersions.MarkRetained(DownloadVersions.Find(job, previous));
            DownloadVersions.ActivateRetained(job, version);
            log($"Rolled back {(string?)job.Element("Name") ?? "job"} to {version.Label}: {path}");
        }
        finally { lock (ActivePaths) ActivePaths.ExceptWith(paths); }
    }

    internal static async Task RemoveRetainedAsync(XElement job, DownloadVersions.VersionFile version, CancellationToken token,
        Action<string> log, IReadOnlySet<string>? protectedPaths = null)
    {
        var path = version.Path;
        if (DownloadVersions.SamePath(BackupFile.PreviousPath(job), path))
            throw new InvalidDataException("The current download cannot be removed here.");
        if (version.Entry is null || version.Entry.Parent != job.Element(DownloadVersions.HistoryName)
            || !DownloadVersions.SamePath(DownloadVersions.EntryPath(job, version.Entry), path))
            throw new InvalidDataException("This version is no longer recorded for this job.");
        if (IsProtectedPreviousPath(job, path, protectedPaths) || HasReparsePoint(path))
            throw new InvalidDataException("The retained file is used by another job or has an unsafe path.");
        if (version.Hash is null || !string.Equals(version.Hash, await HashFileAsync(path, token), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The retained file has changed and will not be deleted automatically.");
        if (HasState(job, path) && (await ReadStateAsync(job, path, token))?.JobId is { } owner
            && (!Guid.TryParse((string?)job.Attribute("Guid"), out var jobId) || owner != jobId))
            throw new InvalidDataException("Another job owns the retained file.");
        token.ThrowIfCancellationRequested();
        File.Delete(path);
        JobDatabase.WriteDownloadState(job, path, null);
        version.Entry.Remove();
        log($"Removed retained version {path}");
    }

    private static async Task CleanPreviousAsync(XElement job, string? previous, Guid? jobId, string output,
        CancellationToken token, Action<string> log, IReadOnlySet<string>? protectedPaths)
    {
        if (!bool.TryParse((string?)job.Element("DeletePreviousFile"), out var delete) || !delete
            || string.IsNullOrWhiteSpace(previous) || !Path.IsPathFullyQualified(previous) || !File.Exists(previous))
            return;

        var prior = Path.GetFullPath(previous);
        if (SamePath(prior, output))
            return;
        if (int.TryParse((string?)job.Element("NumberOfRevisions"), out var count) && count > 1)
        {
            log("Kept previous download because multiple revisions are configured.");
            return;
        }
        if (DownloadVersions.Find(job, prior) is { } retained && (DownloadVersions.Pinned(retained) || (bool?)retained.Attribute("retained") == true))
            return;

        try
        {
            if (IsProtectedPreviousPath(job, prior, protectedPaths))
            {
                var blockingProfile = job.Document?.Annotation<OtherProfileFiles>()?.Paths.FirstOrDefault(profile => ProfileMayReferencePath(profile, prior));
                log("Kept previous file because the workspace or another job uses its path."
                    + (blockingProfile is null ? "" : $" Conflicting or unreadable profile: {Path.GetFileName(blockingProfile)}."));
                return;
            }
            if (HasReparsePoint(prior))
            {
                log("Kept previous file because its path contains a reparse point.");
                return;
            }
            var hasMetadata = HasState(job, prior);
            if (hasMetadata && (await ReadStateAsync(job, prior, token))?.JobId is { } owner && owner != jobId)
            {
                log("Kept previous file because another job owns its saved metadata.");
                return;
            }
            token.ThrowIfCancellationRequested();
            File.Delete(prior);
            if (hasMetadata)
                JobDatabase.WriteDownloadState(job, prior, null);
            log($"Removed previous download {prior}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"Could not clean up the previous download: {error.Message}");
        }
    }
}
