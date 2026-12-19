using System.Xml.Linq;

internal static class JobSearch
{
    internal static bool Matches(XElement job, IEnumerable<string> terms, IEnumerable<string> fields, params string[] additionalFields)
    {
        var variables = job.Element("Variables")?.Elements("item") ?? [];
        string? fullText = null;
        string? variableNames = null;
        string? variableUrls = null;
        return terms.All(term =>
        {
            var colon = term.IndexOf(':');
            if (colon > 0 && colon < term.Length - 1)
            {
                var value = term[(colon + 1)..];
                switch (term[..colon].ToLowerInvariant())
                {
                    case "inurl":
                        var kind = BackupFile.SourceType(job);
                        if (kind == "FixedUrl")
                            return Contains((string?)job.Element("FixedDownloadUrl"), value);
                        var source = job.Element(kind);
                        return Contains((string?)source?.Element("Repository"), value)
                            || Contains((string?)source?.Element("Fallback"), value)
                            || Contains((string?)source?.Element("Project"), value);
                    case "incommand":
                        return Contains((string?)job.Element("ExecuteCommand"), value)
                            || Contains((string?)job.Element("ExecutePreCommand"), value);
                    case "invarname":
                        variableNames ??= string.Concat(variables.Select(item => (string?)item.Element("key")?.Element("string")));
                        return Contains(variableNames, value)
                            || ((string?)job.Element("CachedPadFileVersion") is { Length: > 0 }
                                || JobVariables.HasNativeVersion(job)) && Contains("version", value);
                    case "invarurl":
                        variableUrls ??= string.Concat(variables.Select(item =>
                            (string?)item.Element("value")?.Element("UrlVariable")?.Element("Url")));
                        return Contains(variableUrls, value);
                }
            }
            return Contains(fullText ??= string.Concat(fields), term) || additionalFields.Any(field => Contains(field, term));
        });
    }

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
}
