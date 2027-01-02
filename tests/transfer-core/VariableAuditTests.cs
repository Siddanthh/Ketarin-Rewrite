using System.Xml.Linq;

internal static class VariableAuditTests
{
    internal static async Task Run()
    {
        static XElement Text(string key, string value) => new("item",
            new XElement("key", new XElement("string", key)),
            new XElement("value", new XElement("UrlVariable", new XElement("TextualContent", value))));
        var locals = new XElement("Variables", Text("build", "{channel:trim}"), Text("ignored", "{ignored}"));
        var job = new XElement("ApplicationJob", new XElement("Category", "Tools"),
            new XElement("FixedDownloadUrl", "https://example.invalid/{build}"), locals);
        var category = Text("channel", "{build}");
        var document = new XDocument(new XElement("Jobs", job,
            new XElement("ProfileVariables", Text("channel", "stable")),
            new XElement("CategoryVariables", new XElement("Category", new XAttribute("Name", "tools"), category))));
        var before = new XDocument(document);
        var cycle = VariableAudit.Inspect(job).Single();
        if (cycle.Job != job || cycle.Severity != AuditSeverity.Error || !cycle.Field.Contains("channel") ||
            !cycle.Reason.Contains("build → channel → build") || string.IsNullOrEmpty(cycle.Suggestion))
            throw new Exception("Missing cross-scope cycle.");
        var log = new List<string>();
        BackupAudit.Run([job], log.Add);
        if (!log.Any(line => line.Contains("Circular variable reference")) || !XNode.DeepEquals(before, document))
            throw new Exception("Workspace audit must report cycles without editing jobs.");
        using var client = new HttpClient();
        try
        {
            await new JobVariables(client, job).ExpandAsync("{build}", default);
            throw new Exception("Expected runtime cycle.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Circular dependency")) { }

        category.Descendants("TextualContent").Single().Value = "{notInScope}";
        if (VariableAudit.Inspect(job).Single().Severity != AuditSeverity.Warning)
            throw new Exception("Missing inherited reference warning.");
        locals.Add(Text("channel", "direct"));
        if (VariableAudit.Inspect(job).Single().Severity != AuditSeverity.Info ||
            await new JobVariables(client, job).ExpandAsync("{build}", default) != "direct")
            throw new Exception("Job override should take precedence.");
        locals.Add(Text("channel", "ambiguous"));
        if (!VariableAudit.Inspect(job).Single().Reason.Contains("Multiple job variables"))
            throw new Exception("Duplicate job variable ignored.");
        locals.Elements().Skip(2).Remove();
        category.Remove();
        var build = locals.Descendants("UrlVariable").First();
        build.SetElementValue("TextualContent", "{channel:ifempty:build}");
        build.SetElementValue("CachedContent", "{build}");
        build.SetElementValue("Url", "{build}");
        build.SetElementValue("VariableType", "Textual");
        job.SetElementValue("ExecuteCommand", "if condition echo {ignored}");
        if (VariableAudit.Inspect(job).Any() ||
            await new JobVariables(client, job).ExpandAsync("{build}", default) != "stable")
            throw new Exception("Inactive fields or conditional fallback were followed.");
        build.SetElementValue("VariableType", "RegularExpression");
        build.SetElementValue("Regex", "[0-9]{2}");
        if (!VariableAudit.Inspect(job).Single().Field.EndsWith("/ Url"))
            throw new Exception("Missing dynamic extraction URL cycle.");
        build.SetElementValue("Url", "https://example.invalid/{channel}");
        foreach (var (type, field, valid, invalid) in new[]
        {
            ("RegularExpression", "Regex", "[0-9]{2}", "private("),
            ("JsonPath", "JsonPathExpression", "$.items[0]", "$.private["),
            ("CssSelector", "SelectorExpression", "div > a", "private[")
        })
        {
            build.SetElementValue("VariableType", type);
            build.SetElementValue(field, invalid);
            var error = VariableAudit.Inspect(job).Single();
            if (error.Severity != AuditSeverity.Error || !error.Field.EndsWith(field) || error.ToString().Contains("private"))
                throw new Exception("Invalid extraction was missed or leaked.");
            foreach (var value in new[] { valid, "{channel}" })
            {
                build.SetElementValue(field, value);
                if (VariableAudit.Inspect(job).Any()) throw new Exception("Valid or dynamic expression flagged.");
            }
        }
        build.SetElementValue("VariableType", "StartEnd");
        if (VariableAudit.Inspect(job).Any()) throw new Exception("Whole page should be valid.");
        build.SetElementValue("StartText", "prefix");
        if (VariableAudit.Inspect(job).Single().Severity != AuditSeverity.Info) throw new Exception("Partial delimiter.");
        build.SetElementValue("EndText", "suffix");
        build.SetElementValue("Url", "");
        if (!VariableAudit.Inspect(job).Single().Field.EndsWith("/ Url")) throw new Exception("Missing URL.");
        job.SetElementValue("SourceType", "GitHubRelease");
        if (VariableAudit.Inspect(job).Any()) throw new Exception("Inactive download URL traversed.");
        if (ExtractionAudit.Source(job).Single().Severity != AuditSeverity.Error) throw new Exception("Missing source.");
        job.Add(new XElement("GitHubRelease", new XElement("Repository", "{channel}")));
        if (ExtractionAudit.Source(job).Any()) throw new Exception("Inactive fixed URL or optional tag flagged.");
        job.Add(new XElement(job.Element("GitHubRelease")!));
        if (ExtractionAudit.Source(job).Single().Severity != AuditSeverity.Warning) throw new Exception("Duplicate source.");
        var simple = new XElement("ApplicationJob", new XElement("FixedDownloadUrl", "https://example.invalid/{other}"),
            new XElement("Variables", Text("spare", "value")));
        var root = new XElement("Jobs", simple, new XElement("CategoryVariables",
            new XElement("Category", new XAttribute("Name", "Other"), Text("other", "private"))));
        var findings = new List<AuditFinding>();
        void Scan()
        {
            findings.Clear();
            BackupAudit.Run([simple], _ => { }, report: findings.Add);
        }
        Scan();
        if (!findings.Any(f => f.Severity == AuditSeverity.Info && f.Reason.Contains("spare")) ||
            !findings.Any(f => f.Reason.Contains("category scope"))) throw new Exception("Missing usage or scope finding.");
        simple.SetElementValue("FixedDownloadUrl", "{spare:ifempty:conditional}");
        Scan();
        if (findings.Any(f => f.Reason.Contains("conditional"))) throw new Exception("Conditional reference flagged.");
        simple.SetElementValue("FixedDownloadUrl", "https://example.invalid");
        root.Add(new XElement("GlobalHooks", new XElement("ExecuteFailureCommand", "dynamic")));
        Scan();
        if (findings.Any(f => f.Reason.Contains("spare"))) throw new Exception("Dynamic hook usage ignored.");
        WorkspaceAuditTests.Run();
        Console.WriteLine("Variable audit checks passed.");
    }
}
