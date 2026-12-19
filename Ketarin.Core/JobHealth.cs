using System.Net;
using System.Xml.Linq;

internal static class JobHealth
{
    internal const string ElementName = "JobHealth";
    internal const int FailureThreshold = 3;
    internal const int MissingThreshold = 2;

    private static int Count(XElement? health, string name) =>
        int.TryParse((string?)health?.Attribute(name), out var number) ? Math.Clamp(number, 0, int.MaxValue - 1) : 0;

    internal static void Failure(XElement job, Exception? error)
    {
        var health = job.Element(ElementName);
        if (health is null) { health = new XElement(ElementName); job.Add(health); }
        HttpStatusCode? status = null;
        for (var current = error; current is not null; current = current.InnerException)
            if (current is HttpRequestException { StatusCode: { } code }) { status = code; break; }
        health.SetAttributeValue("failures", Count(health, "failures") + 1);
        health.SetAttributeValue("missing", status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? Count(health, "missing") + 1 : 0);
        health.SetAttributeValue("status", status is null ? null : (int)status);
        health.SetAttributeValue("lastFailure", DateTimeOffset.UtcNow.ToString("O"));
    }

    internal static void Success(XElement job)
    {
        var health = job.Element(ElementName);
        if (health is null) return; // No state needed for jobs with no previous failures.
        health.SetAttributeValue("failures", 0);
        health.SetAttributeValue("missing", 0);
        health.SetAttributeValue("status", null);
        health.SetAttributeValue("lastSuccess", DateTimeOffset.UtcNow.ToString("O"));
    }

    internal static async Task<T> TrackAsync<T>(XElement job, Func<Task<T>> operation, Func<T, bool> successful, CancellationToken token)
    {
        try
        {
            var result = await operation();
            if (!token.IsCancellationRequested && successful(result)) Success(job);
            return result;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            (HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException
                or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception))
        {
            Failure(job, error);
            throw;
        }
    }

    internal static IEnumerable<string> Findings(XElement job)
    {
        if (!BackupFile.IsEnabled(job)) yield break;
        var health = job.Element(ElementName);
        var failures = Count(health, "failures");
        var missing = Count(health, "missing");
        if (failures >= FailureThreshold)
            yield return $"Health: {failures} consecutive failed update/download attempts. Last failure: {(string?)health?.Attribute("lastFailure")}.";
        if (missing >= MissingThreshold)
            yield return $"Health: possible dead or outdated URL ({missing} consecutive HTTP 404/410 responses; last HTTP {(string?)health?.Attribute("status")}).";
    }
}
