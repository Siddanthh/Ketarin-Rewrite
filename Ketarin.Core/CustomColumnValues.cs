using System.Xml.Linq;

internal static class CustomColumnValues
{
    internal static XElement[] Definitions(XElement? workspace) =>
        WorkspaceDefaults.Section(workspace, "CustomColumns")?.Elements("Column")
            .Where(column => !string.IsNullOrWhiteSpace((string?)column.Attribute("Name"))).ToArray() ?? [];

    internal static async Task<string[]> ResolveAsync(XElement job, XElement[] columns,
        CancellationToken token, Action<string> log, bool allowVariableScripts = true)
    {
        using var client = JobVariables.CreateClient(job);
        var resolver = new JobVariables(client, job, log, allowVariableScripts: allowVariableScripts);
        var values = new string[columns.Length];
        for (var index = 0; index < columns.Length; index++)
        {
            try { values[index] = await resolver.ExpandAsync(columns[index].Value, token); }
            catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
            {
                values[index] = "Unavailable";
                log($"Custom column '{(string?)columns[index].Attribute("Name")}' for {(string?)job.Element("Name")}: {error.Message}");
            }
        }
        return values;
    }

    internal static bool IsExpected(Exception error) => error is IOException or InvalidDataException or HttpRequestException
        or ArgumentException or UnauthorizedAccessException or OperationCanceledException or TimeoutException or System.Text.RegularExpressions.RegexMatchTimeoutException;
}

