using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Ketarin;

internal readonly record struct AssetProgress(string Tag, long Received, long? Total, string? Phase = null);

internal static class ReleaseDownloads
{
    // DesktopProxy configures HttpClient.DefaultProxy. Never share the job HTTP
    // client, credentials, cookies or request headers with release downloads.
    internal static HttpClient Client() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Proxy = HttpClient.DefaultProxy
    });

    internal static async Task<UpdatePackage.Stage> PrepareAsync(string installedTag, ApplicationRelease release,
        bool candidates, string root, IProgress<AssetProgress>? progress, CancellationToken token, Action<string>? log = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!UpdateHandoff.SupportsOwnership(installedTag) || !ApplicationUpdates.Offer(release, ReleaseVersion.Parse(installedTag), null, true) ||
            (!candidates && ReleaseVersion.Parse(release.Tag).Candidate.HasValue))
            throw new InvalidDataException("Update is not eligible.");
        using var client = Client();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        token = deadline.Token;
        var stage = new UpdatePackage.Stage();
        var timer = Stopwatch.StartNew();
        var phase = "checksum retrieval";
        void Next(string next)
        {
            log?.Invoke($"Ketarin update: {phase} took {timer.Elapsed.TotalSeconds:F3}s.");
            phase = next;
            timer.Restart();
        }
        try
        {
            var current = "v" + installedTag.TrimStart('v');
            progress?.Report(new(current, 0, null, $"Fetching checksums for {current} and {release.Tag}…"));
            var hashes = await ChecksumsAsync(client, current, release.Tag, token).ConfigureAwait(false);
            Next($"installed ZIP download ({current})");
            progress?.Report(new(current, 0, null, $"Requesting the installed package {current}…"));
            var original = await Download(client, current, stage, "installed.zip", progress, token, hashes.Installed).ConfigureAwait(false);
            Next("installed ZIP validation and extraction");
            progress?.Report(new(current, 0, null, "Validating the installed ZIP and staging the helper…"));
            UpdatePackage old;
            using (var file = PackageFileGuard.OpenWindows(Path.Combine(stage.Root, "installed.zip"), false))
            {
                old = UpdatePackage.Verify(file, current[1..], original);
                await UpdatePackage.StageAsync(file, current[1..], original, token, stage).ConfigureAwait(false);
            }
            Next($"new ZIP download ({release.Tag})");
            progress?.Report(new(release.Tag, 0, null, $"Requesting the new package {release.Tag}…"));
            var proposed = await Download(client, release.Tag, stage, "proposed.zip", progress, token, hashes.Target).ConfigureAwait(false);
            Next("new ZIP validation");
            progress?.Report(new(release.Tag, 0, null, "Verifying the downloaded package…"));
            using var next = PackageFileGuard.OpenWindows(Path.Combine(stage.Root, "proposed.zip"), false);
            var verified = UpdatePackage.Verify(next, release.Tag[1..], proposed);
            Next("installed file and recovery checks");
            progress?.Report(new(current, 0, null, "Checking installed files…"));
            stage.RecoveryOnly = old.RecoveryRequired(root, verified);
            log?.Invoke($"Ketarin update: {phase} took {timer.Elapsed.TotalSeconds:F3}s.");
            token.ThrowIfCancellationRequested();
            return stage;
        }
        catch (Exception error)
        {
            stage.Dispose();
            log?.Invoke($"Ketarin update: {phase} stopped after {timer.Elapsed.TotalSeconds:F3}s ({error.GetType().Name}).");
            throw;
        }
    }

    internal static async Task<(string Installed, string Target)> ChecksumsAsync(HttpClient client,
        string installed, string target, CancellationToken token)
    {
        // Both trusted manifests are independent. Preserve their order even if the target responds first.
        var hashes = await Task.WhenAll(Checksum(client, installed, token), Checksum(client, target, token)).ConfigureAwait(false);
        return (hashes[0], hashes[1]);
    }

    internal static async Task<string> Download(HttpClient client, string tag, UpdatePackage.Stage stage,
        string name, IProgress<AssetProgress>? progress, CancellationToken token, string? verifiedChecksum = null)
    {
        if (name is not ("installed.zip" or "proposed.zip")) throw new InvalidDataException();
        var expected = verifiedChecksum ?? await Checksum(client, tag, token).ConfigureAwait(false);
        using var output = stage.Create(name);
        var actual = await Transfer(client, tag, false, output, progress, token).ConfigureAwait(false);
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release checksum mismatch.");
        return actual;
    }

    internal static async Task<string> Checksum(HttpClient client, string tag, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        await Transfer(client, tag, true, buffer, null, token).ConfigureAwait(false);
        var suffix = "  " + Path.GetFileName(ReleaseAssetUrls.Official(tag, false).AbsolutePath);
        var lines = Encoding.ASCII.GetString(buffer.ToArray()).ReplaceLineEndings("\n").Split('\n')
            .Where(l => l.EndsWith(suffix, StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1 || lines[0].Length != 64 + suffix.Length || !lines[0][..64].All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Missing or invalid release checksum.");
        return lines[0][..64];
    }

    private static async Task<string> Transfer(HttpClient client, string tag, bool manifest, Stream output,
        IProgress<AssetProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var origin = ReleaseAssetUrls.Official(tag, manifest);
        using var first = await client.GetAsync(origin, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        using var redirect = (int)first.StatusCode is 301 or 302 or 303 or 307 or 308
            ? ReleaseAssetUrls.Delivery(tag, manifest, origin, first.Headers.Location ?? throw new InvalidDataException())
            : null;
        using var delivery = redirect == null ? null :
            await client.SendAsync(redirect, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var response = delivery ?? first;
        if (response.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException("Release asset unavailable.");
        var limit = manifest ? 65536 : 256 * 1024 * 1024;
        var total = response.Content.Headers.ContentLength;
        if (total > limit) throw new InvalidDataException("Release asset exceeds updater limit.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var bytes = new byte[65536];
        long received = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = await body.ReadAsync(bytes, token).ConfigureAwait(false);
            if (count == 0) break;
            received += count;
            if (received > limit || received > total) throw new InvalidDataException("Oversized release asset.");
            await output.WriteAsync(bytes.AsMemory(0, count), token).ConfigureAwait(false);
            hash.AppendData(bytes, 0, count);
            progress?.Report(new(tag, received, total));
        }
        if (received == 0 || (total.HasValue && total != received)) throw new InvalidDataException("Incomplete release asset.");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
