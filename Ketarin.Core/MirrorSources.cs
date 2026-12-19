using System.Xml.Linq;

internal static class MirrorSources
{
    internal static string[] Templates(XElement job)
    {
        if (BackupFile.SourceType(job) != "FixedUrl") return [""];
        var text = (string?)job.Element("FixedDownloadUrl") ?? "";
        var parts = new List<string>();
        var start = 0; var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && depth > 0 && i + 1 < text.Length) { i++; continue; }
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && depth > 0) depth--;
            else if (depth == 0 && i > 0 && i + 1 < text.Length && text[i] == '/' && char.IsWhiteSpace(text[i-1]) && char.IsWhiteSpace(text[i+1]))
            { parts.Add(text[start..i].Trim()); start = i+1; }
        }
        parts.Add(text[start..].Trim());
        return parts.ToArray();
    }
    internal static bool NetworkFailure(Exception error) => error is HttpRequestException or TimeoutException
        || error is OperationCanceledException { InnerException: TimeoutException };
    internal static bool SourceFailure(Exception error) => NetworkFailure(error) || error is InvalidDataException;
    internal static void Next(Action<string>? log, int index) => log?.Invoke($"Download source {index+1} failed. Trying mirror {index+1}.");
    internal static Exception PackageError(XElement job, string message) => Templates(job).Length > 1 ? new MirrorIntegrityException(message) : new InvalidDataException(message);
    internal static bool RetryTransfer(Exception error) => NetworkFailure(error) || error is MirrorIntegrityException;
}
internal sealed class MirrorIntegrityException(string message) : IOException(message);

internal sealed class MirrorResolutionException(Exception error) : IOException(error.Message, error);

