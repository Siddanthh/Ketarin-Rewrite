using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static partial class DirectDownload
{
    private sealed record DownloadState(string UrlHash, string? ETag, string FileHash, DateTimeOffset? LastModified, Guid? JobId,
        string? GitHubAsset = null);

    public static string GetStatePath(string output) => output + ".ketarin-state.json";

    internal static bool HasState(XElement job, string path) =>
        JobDatabase.ReadDownloadState(job, path) is not null || Path.Exists(GetStatePath(path));

    private static async Task<DownloadState?> ReadStateAsync(XElement job, string path, CancellationToken token)
    {
        var saved = JobDatabase.ReadDownloadState(job, path);
        if (saved is not null) return JsonSerializer.Deserialize<DownloadState>(saved);
        var sidecar = GetStatePath(path);
        if (!File.Exists(sidecar) || HasReparsePoint(sidecar)) return null;
        saved = await File.ReadAllTextAsync(sidecar, token);
        var state = JsonSerializer.Deserialize<DownloadState>(saved);
        if (state?.JobId is { } owner && Guid.TryParse((string?)job.Attribute("Guid"), out var id) && owner == id
            && File.Exists(path) && !HasReparsePoint(path) && state.FileHash == await HashFileAsync(path, token))
        {
            if (JobDatabase.WriteDownloadState(job, path, saved))
            {
                // Only remove the exact imported metadata after durable storage.
                try { if (await File.ReadAllTextAsync(sidecar, token) == saved && !HasReparsePoint(sidecar)) File.Delete(sidecar); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        return state;
    }

    private static void SaveState(XElement job, string path, DownloadState state)
        => JobDatabase.WriteDownloadState(job, path, JsonSerializer.Serialize(state));

    private static string GetUrlHash(Uri uri) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uri.AbsoluteUri)));

    // A saved SHA-256 is useful independently of remote ETags or version indicators.
    // It must belong to this job; an imported/unverified record is not a trusted baseline.
    internal static async Task<string?> SavedFileHashAsync(XElement job, string path, CancellationToken token)
    {
        try
        {
            var entry = DownloadVersions.Find(job, path);
            var state = await ReadStateAsync(job, path, token);
            if (state?.JobId is { } owner
                && (!Guid.TryParse((string?)job.Attribute("Guid"), out var id) || owner != id))
                return null;
            var hash = state?.JobId is not null || DownloadVersions.SamePath(BackupFile.PreviousPath(job), path)
                ? state?.FileHash : null;
            hash ??= (bool?)entry?.Attribute("unverified") != true ? (string?)entry?.Attribute("sha256") : null;
            return hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? hash : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return null; }
    }

    internal static async Task<bool?> MatchSavedEntityTagAsync(XElement job, string? path, Uri uri,
        EntityTagHeaderValue? remoteTag, CancellationToken token, string? githubAsset = null, string? localHash = null)
    {
        if (string.IsNullOrWhiteSpace(path) || githubAsset is null && (remoteTag is null || remoteTag == EntityTagHeaderValue.Any))
            return null;

        var file = new FileInfo(path);
        if (!file.Exists || !HasState(job, path))
            return null;

        try
        {
            var state = await ReadStateAsync(job, path, token);
            if (state is null || (state.JobId is { } id && (!Guid.TryParse((string?)job.Attribute("Guid"), out var jobId) || id != jobId)))
                return null;

            bool matches;
            if (githubAsset is not null && state.GitHubAsset is not null)
                matches = state.UrlHash == GetUrlHash(uri) && state.GitHubAsset == githubAsset;
            else
            {
                if (remoteTag is null || remoteTag == EntityTagHeaderValue.Any || state.UrlHash != GetUrlHash(uri)
                    || !EntityTagHeaderValue.TryParse(state.ETag, out var savedTag) || savedTag == EntityTagHeaderValue.Any)
                    return null;
                matches = string.Equals(savedTag.Tag, remoteTag?.Tag, StringComparison.Ordinal);
            }
            // Matching server identity is not proof that the local package is intact.
            // Files can be edited or replaced without changing their length or timestamp.
            return matches && (!DownloadOptions.VerifyDownloadIntegrity(job)
                || string.Equals(state.FileHash, localHash ?? await HashFileAsync(path, token), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

