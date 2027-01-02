using System.Text.RegularExpressions;
using System.Xml.Linq;

internal enum AuditSeverity { Error, Warning, Info }

internal sealed record AuditFinding(XElement Job, AuditSeverity Severity, string Field, string Reason, string Suggestion)
{
    public string JobName => JobDependencies.Name(Job);
    public override string ToString() => $"[{Severity}] {Field}: {Reason} {Suggestion}";
}

internal static class VariableAudit
{
    // Only follow unconditional resolver calls. Never expand values, execute
    // functions, read a profile or open an extraction URL during an audit.
    internal static IEnumerable<AuditFinding> Inspect(XElement job)
    {
        var locals = (job.Element("Variables")?.Elements("item") ?? [])
            .Where(item => !string.IsNullOrEmpty(SharedVariables.Name(item)))
            .ToLookup(item => SharedVariables.Name(item)!, StringComparer.Ordinal);
        var inherited = SharedVariables.ForJob(job).Where(item => !string.IsNullOrEmpty(SharedVariables.Name(item)))
            .ToDictionary(item => SharedVariables.Name(item)!, StringComparer.Ordinal);
        var roots = new List<XElement>();
        if (BackupFile.SourceType(job) == "FixedUrl" && job.Element("FixedDownloadUrl") is { } url) roots.Add(url);
        if (job.Element("TargetPath") is { } target) roots.Add(target);
        if (ChecksumDocument.Enabled(job) && job.Element("ChecksumUrl") is { } checksum) roots.Add(checksum);

        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(string Name, string Field, bool Exit)>();
        void Push(XElement field, string label)
        {
            // ifempty's fallback is evaluated only at runtime. The primary
            // variable is still resolved before any function is applied.
            foreach (Match match in JobVariables.Placeholder.Matches(field.Value).Reverse())
            {
                var name = match.Groups[1].Value;
                if (!JobVariables.IsBuiltIn(name) && name != "url")
                    stack.Push((name, label, false));
            }
        }

        foreach (var root in roots)
        {
            Push(root, root.Name.LocalName);
            while (stack.TryPop(out var step))
            {
                var name = step.Name;
                if (step.Exit)
                {
                    active.Remove(name);
                    path.RemoveAt(path.Count - 1);
                    continue;
                }
                if (active.TryGetValue(name, out var first))
                {
                    yield return new(job, AuditSeverity.Error, step.Field,
                        $"Circular variable reference: {string.Join(" → ", path.Skip(first).Append(name))}.",
                        "Break the loop by replacing one reference with an independent value.");
                    continue;
                }
                if (!visited.Add(name)) continue;
                var local = locals[name].FirstOrDefault();
                if (local != null && locals[name].Skip(1).Any())
                {
                    yield return new(job, AuditSeverity.Error, step.Field,
                        $"Multiple job variables are named '{name}'.", "Keep one definition or rename the duplicates.");
                    continue;
                }
                var item = local ?? inherited.GetValueOrDefault(name);
                if (item == null)
                {
                    // BackupAudit already reports references in job-local fields.
                    if (path.Count > 0 && !locals.Contains(path[^1]) && name != "version")
                        yield return new(job, AuditSeverity.Warning, step.Field,
                            $"Inherited definition references undefined variable '{name}' in this job.",
                            "Check the spelling or define it in a scope visible to this job.");
                    continue;
                }
                if (local != null && inherited.ContainsKey(name))
                    yield return new(job, AuditSeverity.Info, step.Field,
                        $"Job variable '{name}' overrides an inherited definition.",
                        "Check the job definition if you expected the inherited value.");
                if (item.Element("value")?.Element("UrlVariable") is not { } variable)
                {
                    yield return new(job, AuditSeverity.Error, step.Field, $"Variable '{name}' has no definition.",
                        "Recreate the variable or correct the reference.");
                    continue;
                }
                foreach (var finding in ExtractionAudit.Inspect(job, name, variable)) yield return finding;
                var source = variable.Element("Url");
                var input = (string?)variable.Element("VariableType") switch
                {
                    "Textual" => variable.Element("TextualContent"),
                    null when string.IsNullOrEmpty(source?.Value) => variable.Element("TextualContent"),
                    "RegularExpression" or "StartEnd" or "CssSelector" or "JsonPath" => source,
                    _ => null
                };
                if (input == null) continue;
                active.Add(name, path.Count);
                path.Add(name);
                stack.Push((name, "", true));
                Push(input, $"Variable '{name}' / {input.Name.LocalName}");
            }
        }
    }
}
