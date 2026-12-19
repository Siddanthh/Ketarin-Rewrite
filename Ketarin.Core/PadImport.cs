using System.Xml;
using System.Xml.Linq;

internal static class PadImport
{
    private const int MaximumDownloadDocumentSize = 500_000;

    internal static bool IsDownloadDocument(HttpContent content) =>
        content.Headers.ContentType?.MediaType?.ToLowerInvariant() is "text/xml" or "application/xml"
        && content.Headers.ContentLength is null or < MaximumDownloadDocumentSize;

    internal static async Task<(ReadOnlyMemory<byte> Prefix, (Uri Url, string? Version)? Package)> InspectDownloadAsync(
        HttpContent content, TimeSpan timeout, CancellationToken token)
    {
        if (!IsDownloadDocument(content))
            return default;
        var limit = content.Headers.ContentLength is { } length ? (int)length : MaximumDownloadDocumentSize;
        var buffer = new byte[limit];
        var source = await content.ReadAsStreamAsync(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        int count;
        try
        {
            count = await source.ReadAtLeastAsync(buffer, limit, false, deadline.Token);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new HttpRequestException("Timed out reading the XML download response.", error);
        }

        var prefix = buffer.AsMemory(0, count);
        if (count >= MaximumDownloadDocumentSize)
            return (prefix, null);
        try
        {
            using var stream = new MemoryStream(buffer, 0, count, writable: false);
            var document = BackupFile.LoadXmlDocument(stream);
            return (prefix, PackageUrl(Find(document, "Primary_Download_URL")) is { } url ? (url, Version(document)) : null);
        }
        catch (XmlException)
        {
            return (prefix, null);
        }
    }

    internal static XElement Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    internal static XElement Read(Stream stream) => Read(BackupFile.LoadXmlDocument(stream));

    internal static XElement Read(XDocument document) => TryRead(document) ?? throw new InvalidDataException(
        "The PAD document needs a program name, an HTTP(S) primary download URL, or a URL template.");

    internal static XElement? TryRead(XDocument document)
    {
        var name = Find(document, "Program_Name");
        var source = Find(document, "Primary_Download_URL");
        var url = source is { Length: > 0 } && IsDraftUrl(source) ? source : "";
        if (string.IsNullOrWhiteSpace(name) && url.Length == 0)
            return null;

        var job = new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
            new XElement("Name", name ?? ""), new XElement("Enabled", true),
            new XElement("SourceType", "FixedUrl"), new XElement("FixedDownloadUrl", url));
        var version = Version(document);
        if (!string.IsNullOrEmpty(version))
            job.SetElementValue("CachedPadFileVersion", version);
        return job;
    }

    private static bool IsDraftUrl(string source)
    {
        var variable = JobVariables.Placeholder.Match(source);
        return variable.Length == source.Length
            || PackageUrl(variable.Success ? JobVariables.Placeholder.Replace(source, "placeholder") : source) is not null;
    }

    private static Uri? PackageUrl(string? source) =>
        source is not null && !JobVariables.Placeholder.IsMatch(source)
        && Uri.TryCreate(source, UriKind.Absolute, out var url)
        && url.Scheme is "http" or "https" && url.UserInfo.Length == 0 ? url : null;

    private static string? Version(XDocument document) =>
        Find(document, "Program_Version") ?? Find(document, "Filename_Versioned");

    private static string? Find(XDocument document, string field) =>
        document.Descendants().FirstOrDefault(element => element.Name.LocalName == field)?.Value.Trim();
}
