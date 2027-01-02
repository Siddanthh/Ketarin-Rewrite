using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class ExtractionAudit
{
    internal static IEnumerable<AuditFinding> Source(XElement job)
    {
        var kind = BackupFile.SourceType(job);
        var fields = NativeSourceTemplates.Fields(kind);
        if (job.Elements("SourceType").Select(e => e.Value.Trim()).Distinct().Skip(1).Any())
            yield return new(job, AuditSeverity.Warning, "SourceType", "Conflicting source types. Only the first is read.",
                "Confirm the selected source and keep one source type.");
        if (kind != "FixedUrl" && fields.Length == 0) yield break;
        var key = kind == "FixedUrl" ? "FixedDownloadUrl" : kind;
        if (job.Elements(key).Skip(1).Any())
            yield return new(job, AuditSeverity.Warning, key, "Multiple configurations for the active source.",
                "Keep one active configuration. Only the first is read.");
        if (fields.Length == 0) yield break;
        var source = job.Element(kind);
        if (source == null)
        {
            yield return new(job, AuditSeverity.Error, kind, "The selected source has no configuration.",
                "Configure the selected source or choose a different source.");
            yield break;
        }
        foreach (var field in fields)
        {
            if (source.Elements(field).Skip(1).Any())
                yield return new(job, AuditSeverity.Warning, $"{kind} / {field}", "Duplicate source field.",
                    "Keep one value. Only the first is read.");
            if (field == "Repository" && string.IsNullOrWhiteSpace((string?)source.Element(field)))
                yield return new(job, AuditSeverity.Error, $"{kind} / {field}", "Missing repository.",
                    "Enter the repository for the selected source.");
        }
    }

    internal static IEnumerable<AuditFinding> Inspect(XElement job, string name, XElement variable)
    {
        var type = (string?)variable.Element("VariableType");
        if (type is not ("StartEnd" or "RegularExpression" or "CssSelector" or "JsonPath")) yield break;
        string Field(string key) => $"Variable '{name}' / {key}";
        if (string.IsNullOrWhiteSpace((string?)variable.Element("Url")))
            yield return new(job, AuditSeverity.Error, Field("Url"), "Missing extraction URL.",
                "Enter a page URL or a variable that supplies one.");
        if (type == "StartEnd")
        {
            var noStart = string.IsNullOrEmpty((string?)variable.Element("StartText"));
            var noEnd = string.IsNullOrEmpty((string?)variable.Element("EndText"));
            if (noStart != noEnd)
                yield return new(job, AuditSeverity.Info, Field(noStart ? "StartText" : "EndText"),
                    "One delimiter is absent. Ketarin returns the entire page.",
                    "Supply both delimiters to extract a section or clear both for the whole page.");
            yield break;
        }
        if (type == "RegularExpression" && !JobVariables.TryRegexMatchIndex((string?)variable.Element("RegexMatchIndex"), out _))
            yield return new(job, AuditSeverity.Error, Field("RegexMatchIndex"), "Invalid match selector.",
                "Use a positive index or a supported ordering mode.");
        var key = type == "RegularExpression" ? "Regex" :
            type == "JsonPath" && variable.Element("JsonPathExpression") != null ? "JsonPathExpression" : "SelectorExpression";
        var pattern = (string?)variable.Element(key) ?? "";
        // Bound audit work only. Never evaluate dynamic expressions or JSON regex predicates.
        if (pattern.Length > 2048 || JobVariables.Placeholder.IsMatch(pattern) ||
            (type == "JsonPath" && pattern.Contains("=~"))) yield break;
        if (!Valid(type, variable, pattern))
            yield return new(job, AuditSeverity.Error, Field(key), $"Missing or invalid {type} expression.",
                "Check the expression syntax in the variable editor.");
    }

    private static bool Valid(string type, XElement variable, string pattern)
    {
        try
        {
            if (type == "RegularExpression")
            {
                if (pattern.Length == 0) return false;
                var options = RegexOptions.Singleline | RegexOptions.IgnoreCase;
                if (bool.TryParse((string?)variable.Element("RegexRightToLeft"), out var rtl) && rtl)
                    options |= RegexOptions.RightToLeft;
                _ = new Regex(pattern, options, TimeSpan.FromSeconds(2));
            }
            else
                _ = StructuredExtraction.Extract(type, variable, type == "JsonPath" ? "{}" : "", pattern);
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }
}
