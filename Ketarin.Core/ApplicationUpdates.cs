using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ketarin;

internal readonly record struct ReleaseVersion(int Major, int Minor, int Patch, int? Candidate)
    : IComparable<ReleaseVersion>
{
    public int CompareTo(ReleaseVersion other)
    {
        var result = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        return result != 0 ? result : Candidate is null ? (other.Candidate is null ? 0 : 1)
            : other.Candidate is null ? -1 : Candidate.Value.CompareTo(other.Candidate.Value);
    }

    internal static ReleaseVersion Parse(string tag)
    {
        if (tag.Length > 64 || !Regex.IsMatch(tag, @"\Av?[0-9]+\.[0-9]+\.[0-9]+(?:-rc\.[0-9]+)?\z"))
            throw new FormatException("Unsupported Ketarin version.");
        var parts = tag.TrimStart('v').Split([".", "-rc"], StringSplitOptions.RemoveEmptyEntries);
        return new(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]),
            parts.Length == 4 ? int.Parse(parts[3]) : null);
    }
}

internal sealed record ApplicationRelease(string Tag, string Notes)
{
    internal string Url => "https://github.com/Siddanthh/Ketarin-Rewrite/releases/tag/" + Uri.EscapeDataString(Tag);
}

internal static class ApplicationUpdates
{
    private const string Path = "/repos/Siddanthh/Ketarin-Rewrite/releases";

    internal static bool Due(DateTimeOffset? last, DateTimeOffset now, int frequency) =>
        last is null || last > now || now >= (frequency switch
        {
            1 => last.Value.AddDays(7),
            2 => last.Value.AddMonths(1),
            _ => last.Value.AddDays(1)
        });

    internal static bool Offer(ApplicationRelease? release, ReleaseVersion installed, string? skipped, bool manual) =>
        release is not null && (manual || release.Tag != skipped) && ReleaseVersion.Parse(release.Tag).CompareTo(installed) > 0;

    internal static async Task<ApplicationRelease?> LatestAsync(HttpClient client, bool candidates, CancellationToken token, Action<string>? log = null)
    {
        ApplicationRelease? latest = null;
        ReleaseVersion? best = null;
        for (int page = 1; ; page++)
        {
            var timer = Stopwatch.StartNew();
            var uri = new Uri($"https://api.github.com{Path}?per_page=100&page={page}");
            for (int redirect = 0; ; redirect++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("Ketarin-Rewrite");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirect >= 3 || response.Headers.Location is not { } location ||
                        !Uri.TryCreate(uri, location, out var next) || next.Scheme != "https" ||
                        next.Host != "api.github.com" || !next.IsDefaultPort || next.UserInfo != "" || next.AbsolutePath != Path)
                        throw new HttpRequestException("Unexpected GitHub redirect.");
                    uri = next;
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    throw new HttpRequestException("GitHub denied or rate-limited the check. Please try again later.");
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(16 * 1024 * 1024, token).ConfigureAwait(false);
                var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                log?.Invoke($"Ketarin update: GitHub Releases API page {page} received in {timer.Elapsed.TotalSeconds:F3}s.");
                timer.Restart();
                using var data = JsonDocument.Parse(bytes);
                var rows = data.RootElement;
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.GetProperty("draft").GetBoolean() || row.GetProperty("published_at").ValueKind == JsonValueKind.Null)
                        continue;
                    _ = row.GetProperty("published_at").GetDateTimeOffset();
                    var tag = row.GetProperty("tag_name").GetString() ?? throw new JsonException();
                    if (!tag.StartsWith('v')) continue;
                    ReleaseVersion version;
                    try { version = ReleaseVersion.Parse(tag); }
                    catch (Exception e) when (e is FormatException or OverflowException) { continue; }
                    var preview = row.GetProperty("prerelease").GetBoolean();
                    if (preview != version.Candidate.HasValue || (preview && !candidates) ||
                        (best.HasValue && version.CompareTo(best.Value) <= 0)) continue;
                    best = version;
                    latest = new(tag, row.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "");
                }
                log?.Invoke($"Ketarin update: parsed and compared {rows.GetArrayLength()} releases in {timer.Elapsed.TotalSeconds:F3}s.");
                if (rows.GetArrayLength() < 100) return latest;
                break;
            }
        }
    }
}
