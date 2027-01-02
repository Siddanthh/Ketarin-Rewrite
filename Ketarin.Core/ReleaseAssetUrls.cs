using System.Text.RegularExpressions;

namespace Ketarin;

internal static class ReleaseAssetUrls
{
    internal static Uri Official(string tag, bool checksums)
    {
        if (!tag.StartsWith('v')) throw new FormatException("Expected a published release tag.");
        _ = ReleaseVersion.Parse(tag);
        var file = checksums ? "SHA256SUMS.txt" : $"Ketarin-Windows-x64-{tag[1..]}.zip";
        return new Uri($"https://github.com/Siddanthh/Ketarin-Rewrite/releases/download/{tag}/{file}");
    }

    // Only consume Location directly from the canonical request. No onward
    // redirects, forwarded request headers, cookies or logging signed URLs.
    internal static HttpRequestMessage Delivery(string tag, bool checksums, Uri origin, Uri location)
    {
        if (origin.OriginalString != Official(tag, checksums).OriginalString ||
            !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps ||
            !location.IsDefaultPort || location.UserInfo.Length != 0 || location.Fragment.Length != 0 ||
            !Regex.IsMatch(location.OriginalString,
                @"\Ahttps://(?:release-assets|objects)\.githubusercontent\.com/github-production-release-asset/[0-9]+/[a-fA-F0-9-]+(?:\?[!-~]+)?\z"))
            throw new HttpRequestException("Unexpected release asset redirect.");
        return new HttpRequestMessage(HttpMethod.Get, location);
    }
}
