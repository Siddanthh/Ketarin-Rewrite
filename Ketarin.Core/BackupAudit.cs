using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class BackupAudit
{
    public static int Run(IReadOnlyList<XElement> jobs, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var names = jobs.ToLookup(Name, StringComparer.OrdinalIgnoreCase);
        var flagged = 0;
        foreach (var job in jobs)
        {
            var findings = Inspect(job).Concat(JobHealth.Findings(job)).ToList();
            var name = Name(job);
            if (names[name].Skip(1).Any())
                findings.Add("Name is shared by multiple jobs. Select by GUID if available.");
            if (findings.Count == 0)
                continue;

            flagged++;
            log(name);
            foreach (var finding in findings)
                log($"  - {finding}");
        }

        log($"Scanned {jobs.Count} job(s). {flagged} flagged for review.");
        return 0;
    }

    private static IEnumerable<string> Inspect(XElement job)
    {
        if (BackupFile.SourceType(job) is not ("FixedUrl" or GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts
            or GitHubAdditionalSources.RawFile or GitHubAdditionalSources.Archive or DotNetReleaseSource.Kind
            or SourceForgeSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo))
            yield return "Download source other than FixedUrl.";

        var url = (string?)job.Element("FixedDownloadUrl");
        if (BackupFile.SourceType(job) == "FixedUrl" && string.IsNullOrWhiteSpace(url))
            yield return "Empty download URL.";
        if (GitHubReleaseSource.ObservedRepositoryMove(job) is { } move)
            yield return move;

        if (job.Elements().Any(element => element.Name.LocalName is "ExecutePreCommand" or "ExecuteCommand"
            && !string.IsNullOrWhiteSpace(element.Value)))
            yield return "Pre- or post-download command requires script hooks to be enabled.";

        XName instructionType = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
        if (job.Element("SetupInstructions")?.Elements("SetupInstruction").Any(step =>
            (string?)step.Attribute(instructionType) is not ("CopyFileInstruction" or "StartProcessInstruction"
                or "CloseProcessInstruction" or "CustomSetupInstruction" or "ExtractArchiveInstruction"
                or "DeletePathInstruction" or "MovePathInstruction" or "ScheduledTaskInstruction" or "WindowsServiceInstruction" or "RegistryInstruction" or "CreateShortcutInstruction")
            || ((string?)step.Attribute(instructionType) == "CustomSetupInstruction"
                && (string?)step.Element("Type") is not (null or "Batch" or "PowerShell" or "CS" or "Python"))) == true)
            yield return "Job contains an unsupported setup instruction or script type.";

        if ((string?)job.Element("HashType") is { Length: > 0 } hashType
            && hashType is not ("None" or "Crc" or "Md5" or "Sha1" or "Sha256" or "Sha512"))
            yield return $"Unsupported checksum type: {hashType}.";

        if (ChecksumDocument.Enabled(job) && string.IsNullOrWhiteSpace((string?)job.Element("ChecksumUrl")))
            yield return "Checksum verification is enabled but no checksum URL is configured.";

        var variables = job.Element("Variables")?.Elements("item")
            .Select(item => item.Element("value")?.Element("UrlVariable"))
            .OfType<XElement>().ToArray() ?? [];

        if (variables.Any(variable => (string?)variable.Element("VariableType") is { } type
            && type is not ("Textual" or "StartEnd" or "RegularExpression" or "CssSelector" or "JsonPath")))
            yield return "Variable uses an unsupported extraction type.";

        var defined = job.Element("Variables")?.Elements("item") ?? [];
        var global = SharedVariables.ForJob(job);
        var names = defined.Concat(global).Select(item => (string?)item.Element("key")?.Element("string"))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty((string?)job.Element("CachedPadFileVersion")))
            names.Add("version");
        if (BackupFile.SourceType(job) is GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts or GitHubAdditionalSources.Archive
            or DotNetReleaseSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo)
            names.Add("version");
        var inspected = job.Descendants().Where(element => element.Name.LocalName is
            "FixedDownloadUrl" or "Fallback" or "TargetPath" or "ChecksumUrl" or "Url" or "TextualContent" or "PostData"
            or "Source" or "Target" or "FileName" or "Parameters" or "ProcessName" or "TaskName" or "ServiceName"
            or "Archive" or "Destination" or "Include" or "Exclude" or "RegistryFile" or "RegistryKey" or "ValueName" or "ValueData" or "ShortcutName" or "WorkingDirectory" or "IconPath" or "IconIndex");
        foreach (var field in inspected)
        {
            var missing = JobVariables.Placeholder.Matches(field.Value)
                .Where(match => !(match.Groups[1].Value == "url" && match.Groups[2].Value is "ext" or "basefile" or "filename" or "filenameWithoutExtension"))
                .SelectMany(match => match.Groups[2].Value.StartsWith("ifempty:", StringComparison.Ordinal)
                    ? new[] { match.Groups[1].Value, JobVariables.SplitArguments(match.Groups[2].Value)[1].Split(':', 2)[0] }
                    : [match.Groups[1].Value])
                .Where(name => name.Length != 0 && !names.Contains(name) && !JobVariables.IsBuiltIn(name)).Distinct();
            foreach (var name in missing)
                yield return $"{field.Name.LocalName} references undefined variable '{name}'.";
        }

        foreach (var name in PossiblyUnusedVariables(job))
            yield return $"Variable '{name}' has no detected references (review before removing; scripts can reference variables dynamically).";

        if (ContainsFunction(url) || variables.Any(variable =>
                ContainsFunction((string?)variable.Element("Url"))
                || ContainsFunction((string?)variable.Element("TextualContent"))))
            yield return "URL or text variable uses a variable function outside the supported set.";
    }

    internal static string[] PossiblyUnusedVariables(XElement job)
    {
        var defined = job.Element("Variables")?.Elements("item").Select(item => (string?)item.Element("key")?.Element("string"))
            .OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        var used = new HashSet<string>(StringComparer.Ordinal) { "version" }; // displayed and used implicitly
        var text = job.Descendants().Where(field => !field.HasElements && field.Ancestors().All(parent =>
            parent.Name.LocalName is not ("key" or "CachedContent" or "DownloadedVersions" or "JobHealth")))
            .Concat(SharedVariables.ForJob(job).SelectMany(item => item.Descendants().Where(field => !field.HasElements)))
            .Concat(CustomColumnValues.Definitions(job.Parent));
        foreach (var field in text)
        {
            foreach (Match match in JobVariables.Placeholder.Matches(field.Value))
            {
                used.Add(match.Groups[1].Value);
                var args = JobVariables.SplitArguments(match.Groups[2].Value);
                if (args.Length >= 2 && args[0] == "ifempty") used.Add(args[1].Split(':', 2)[0]);
            }
            if (field.Name.LocalName is "VariableChangeIndicator" or "HashVariable") used.Add(field.Value.Trim().Trim('{', '}'));
            // Detect literal script and custom-column references even when not in braces.
            if (field.Name.LocalName is "ExecutePreCommand" or "ExecuteCommand" or "Code" or "CustomColumn")
                foreach (var name in defined)
                    if (field.Value.Contains(name, StringComparison.Ordinal)) used.Add(name);
        }
        return defined.Except(used).Order(StringComparer.Ordinal).ToArray();
    }

    private static bool ContainsFunction(string? value) =>
        value is not null && JobVariables.Placeholder.Matches(value)
            .Any(match => match.Groups[2].Length != 0 && !JobVariables.IsSupportedFunction(match.Groups[2].Value)
                && !match.Value.StartsWith("{property:", StringComparison.Ordinal)
                && !match.Value.StartsWith("{f:", StringComparison.Ordinal));

    private static string Name(XElement job) => (string?)job.Element("Name") ?? "(unnamed)";
}
