using System.Xml.Linq;

internal static class DownloadOptions
{
    internal const int MaxParallelJobs = 20;
    internal const int MaxSegments = 20;
    internal const int MaxRetries = 19;

    internal static int Read(XElement? settings, string name, int fallback, int minimum, int maximum) =>
        int.TryParse((string?)settings?.Element(name), out var value) ? Math.Clamp(value, minimum, maximum) : fallback;

    internal static XElement? ForJob(XElement? job) => WorkspaceDefaults.Section(job?.Parent, "DownloadSettings");
    internal static int Retries(XElement? settings) => Read(settings, "RetryCount", 2, 0, MaxRetries);

    internal static bool VerifyDownloadIntegrity(XElement? job) => ReadFlag(ForJob(job), "VerifyDownloadIntegrity", true);
    internal static bool ProtectUnrecognizedOutputs(XElement? job) => ReadFlag(ForJob(job), "ProtectUnrecognizedOutputs", true);
    internal static bool UpdateOnStartup(XElement? settings) =>
        bool.TryParse((string?)settings?.Element("UpdateAtStartup"), out var enabled) && enabled;

    internal static bool ReadFlag(XElement? settings, string name, bool fallback) =>
        bool.TryParse((string?)settings?.Element(name), out var value) ? value : fallback;
}

