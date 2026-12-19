using System.Xml.Linq;

internal static class SetupManifest
{
    internal static async Task<XDocument> ReadAsync(Uri uri, CancellationToken token)
    {
        using var client = new HttpClient { MaxResponseContentBufferSize = JobHttpClient.MaxBufferedResponseBytes };
        using var response = await client.GetAsync(uri, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var document = BackupFile.ReadXml(stream);
        SharedVariables.Attach(document, SharedVariables.Read());
        return document;
    }

    internal static Task RunAsync(XDocument document, string? path, Action<string> log, CancellationToken token) =>
        path is null ? ExecuteAsync(document, log, token)
            : BackupFile.SaveChangesAsync(document, path, () => ExecuteAsync(document, log, token));

    private static async Task ExecuteAsync(XDocument document, Action<string> log, CancellationToken token)
    {
        var plans = new List<(XElement Job, IReadOnlyList<SetupStep> Steps)>();
        foreach (var job in document.Root!.Elements("ApplicationJob"))
        {
            if (SetupPlan.HasEnabled(job))
                plans.Add((job, await SetupPlan.BuildAsync(job, null, token, log, resolveAtExecution: true)));
        }
        foreach (var (job, steps) in plans)
        {
            if (job.Document != document)
                continue;
            log($"Installing {(string?)job.Element("Name") ?? "(unnamed job)"}");
            await SetupPlan.ExecuteAsync(steps, token, log, () => job.Document != document);
        }
    }

    internal static Uri? RemoteUri(string source) => Uri.TryCreate(source, UriKind.Absolute, out var url)
        && url.Scheme is "http" or "https" && url.UserInfo.Length == 0 ? url : null;
}
