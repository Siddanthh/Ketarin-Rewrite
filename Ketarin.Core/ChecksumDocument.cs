using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class ChecksumDocument
{
    private const int MaxBytes = 2 * 1024 * 1024;
    internal static bool Enabled(XElement job) => (bool?)job.Element("VerifyChecksumUrl") == true;

    internal static async Task<DownloadChecksum?> ReadAsync(XElement job, JobVariables variables, HttpClient client,
        string fileName, CancellationToken token)
    {
        if (!Enabled(job)) return null;
        if (!BatchDownload.IsSafeFileName(fileName)) throw new InvalidDataException("Cannot determine the package filename for checksum verification.");
        variables.SetResponseFileName(fileName);
        var text = (await variables.ExpandAsync((string?)job.Element("ChecksumUrl") ?? "", token)).Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.UserInfo.Length != 0 || text.Contains('{') || text.Contains('}'))
            throw new InvalidDataException("Checksum verification requires an HTTP(S) checksum URL.");
        using var response = await DownloadRequest.SendAsync(client, () => new HttpRequestMessage(HttpMethod.Get, url),
            DownloadOptions.Retries(DownloadOptions.ForJob(job)), token, null, "checksum");
        DownloadRequest.EnsureSuccess(response, url);
        if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("Checksum document is too large.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(client.Timeout);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(bytes, timeout.Token);
            if (count == 0) break;
            if (buffer.Length + count > MaxBytes) throw new InvalidDataException("Checksum document is too large.");
            buffer.Write(bytes, 0, count);
        }
        return Parse(Encoding.UTF8.GetString(buffer.ToArray()), fileName);
    }

    internal static DownloadChecksum Parse(string text, string fileName)
    {
        var rows = text.TrimStart('\uFEFF').Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<DownloadChecksum>();
        foreach (var line in rows)
        {
            var gnu = Regex.Match(line, @"^([0-9a-fA-F]{32,128})\s+\*?(.+)$");
            var bsd = Regex.Match(line, @"^(MD5|SHA1|SHA256|SHA384|SHA512)\s*\((.+)\)\s*=\s*([0-9a-fA-F]+)$", RegexOptions.IgnoreCase);
            string digest, name;
            if (gnu.Success) { digest = gnu.Groups[1].Value; name = gnu.Groups[2].Value; }
            else if (bsd.Success) { digest = bsd.Groups[3].Value; name = bsd.Groups[2].Value; }
            else if (rows.Length == 1 && line.All(char.IsAsciiHexDigit)) { digest = line; name = fileName; }
            else continue;
            name = name.Replace('\\','/');
            if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            if (!string.Equals(name, fileName, StringComparison.Ordinal)) continue;
            var algorithm = digest.Length switch
            {
                32 => HashAlgorithmName.MD5, 40 => HashAlgorithmName.SHA1, 64 => HashAlgorithmName.SHA256,
                96 => HashAlgorithmName.SHA384, 128 => HashAlgorithmName.SHA512, _ => default
            };
            if (algorithm.Name is null) continue;
            if (bsd.Success && !string.Equals(algorithm.Name, bsd.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) continue;
            matches.Add(new DownloadChecksum(algorithm, digest.ToUpperInvariant()));
        }
        var strongest = matches.OrderByDescending(item => item.Expected.Length).FirstOrDefault();
        if (strongest is null) throw new InvalidDataException("Checksum document has no matching digest for " + fileName + ".");
        if (matches.Any(item => item.Algorithm == strongest.Algorithm && item.Expected != strongest.Expected))
            throw new InvalidDataException("Checksum document contains conflicting digests for " + fileName + ".");
        return strongest;
    }
}
