using System.Security.Cryptography;
using System.Xml.Linq;

internal sealed class XmlProfileSnapshot(byte[] fingerprint)
{
    private readonly byte[] digest = fingerprint;

    internal static XDocument Open(string path)
    {
        // Hash the same bytes that were parsed, not a second read of the file.
        var bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes);
        var document = BackupFile.ReadXml(stream);
        SharedVariables.Attach(document, SharedVariables.Read());
        document.AddAnnotation(new XmlProfileSnapshot(SHA256.HashData(bytes)));
        return document;
    }

    internal static bool HasSnapshot(XDocument document) => document.Annotation<XmlProfileSnapshot>() is not null;

    internal static bool Matches(XDocument document, string path) =>
        document.Annotation<XmlProfileSnapshot>() is { } snapshot && snapshot.digest.AsSpan().SequenceEqual(Hash(path));

    internal static void RememberSaved(XDocument document, string path)
    {
        var saved = new XmlProfileSnapshot(Hash(path));
        document.RemoveAnnotations<XmlProfileSnapshot>();
        document.AddAnnotation(saved);
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
