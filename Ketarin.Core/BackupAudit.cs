using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class BackupAudit
{
    public static int Run(IReadOnlyList<XElement> jobs, Action<string>? log = null, bool scriptHooksEnabled = false, Action<AuditFinding>? report = null)
    {
        log ??= Console.WriteLine;
        var names = jobs.ToLookup(Name, StringComparer.OrdinalIgnoreCase);
        static Guid JobId(XElement job) => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id : Guid.Empty;
        var ids = jobs.ToLookup(JobId);
        var workspace = WorkspaceAudit.Inspect(jobs).ToLookup(finding => finding.Job);
        var categoryNames = jobs.Select(job => job.Parent).OfType<XElement>().Distinct()
            .ToDictionary(root => root, root => (root.Element("CategoryVariables")?.Elements("Category")
                .SelectMany(category => category.Elements("item")) ?? []).Select(SharedVariables.Name).ToHashSet(StringComparer.Ordinal));
        var flagged = 0;
        foreach (var job in jobs)
        {
            var findings = Inspect(job, scriptHooksEnabled, job.Parent is { } root ? categoryNames[root] : []).Concat(JobHealth.Findings(job)).ToList();
            var name = Name(job);
            var id = JobId(job);
            var duplicateId = id != Guid.Empty && ids[id].Skip(1).Any();
            if (duplicateId)
                findings.Add("GUID is shared by multiple jobs. Check job identities before updating.");
            if (names[name].Skip(1).Any())
                findings.Add(duplicateId ? "Name is shared by multiple jobs." :
                    "Name is shared by multiple jobs. Select by GUID if available.");
            if (report != null)
                foreach (var message in findings) report(Describe(job, message));
            foreach (var finding in workspace[job].Concat(ExtractionAudit.Source(job)).Concat(VariableAudit.Inspect(job)))
            {
                report?.Invoke(finding);
                findings.Add(finding.ToString());
            }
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

    private static AuditFinding Describe(XElement job, string message)
    {
        if (message.EndsWith(" outside its category scope.", StringComparison.Ordinal))
            return new(job, AuditSeverity.Warning, message.Split(' ')[0], message,
                "Check the job category or define this variable at job or profile scope.");
        var undefined = message.IndexOf(" references undefined variable", StringComparison.Ordinal);
        if (undefined > 0)
            return new(job, AuditSeverity.Warning, message[..undefined], message, "Check the spelling and variable scope.");
        var (field, suggestion) = message switch
        {
            "Empty download URL." => ("FixedDownloadUrl", "Enter a URL or choose another source."),
            _ when message.StartsWith("Checksum") => ("ChecksumUrl", "Review checksum verification settings."),
            _ when message.StartsWith("[Info] Variable") => ("Variables", "Check dynamic references before removing a variable."),
            _ when message.StartsWith("Pre-") => ("Commands", "Review the commands and script hook settings."),
            _ when message.Contains("setup instruction") => ("SetupInstructions", "Review the instruction type."),
            _ => ("Application", "Review this job in the editor before updating.")
        };
        var info = message.StartsWith("[Info] ", StringComparison.Ordinal);
        return new(job, info ? AuditSeverity.Info : AuditSeverity.Warning, field, info ? message[7..] : message, suggestion);
    }

    private static IEnumerable<string> Inspect(XElement job, bool scriptHooksEnabled, HashSet<string?> categoryNames)
    {
        var sourceType = BackupFile.SourceType(job);
        var supported = sourceType is ("FixedUrl" or GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts
            or GitHubAdditionalSources.RawFile or GitHubAdditionalSources.Archive or DotNetReleaseSource.Kind
            or SourceForgeSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo);
        if (!supported)
            yield return "Download source other than FixedUrl.";

        var usesFixedUrl = sourceType == "FixedUrl";
        // Audit saved URL references even when a native source is selected.
        // Only a FixedUrl job requires the saved URL to be nonempty.
        var url = (string?)job.Element("FixedDownloadUrl");
        if (usesFixedUrl && string.IsNullOrWhiteSpace(url))
            yield return "Empty download URL.";
        if (GitHubReleaseSource.ObservedRepositoryMove(job) is { } move)
            yield return move;
        if (VersionedAssetFinding(job) is { } assetFinding)
            yield return assetFinding;

        if (!scriptHooksEnabled && job.Elements().Any(element => element.Name.LocalName is "ExecutePreCommand" or "ExecuteCommand"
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
        if (JobVariables.HasNativeVersion(job))
            names.Add("version");
        // An imported source label need not be a valid XML element name.
        var activeSource = supported ? job.Element(sourceType) : null;
        var inspected = job.Descendants().Where(element => element.Name.LocalName is
            "FixedDownloadUrl" or "Fallback" or "TargetPath" or "ChecksumUrl" or "Url" or "TextualContent" or "PostData" or "Repository"
            or "Source" or "Target" or "FileName" or "Parameters" or "ProcessName" or "TaskName" or "ServiceName"
            or "Archive" or "Destination" or "Include" or "Exclude" or "RegistryFile" or "RegistryKey" or "ValueName" or "ValueData" or "ShortcutName" or "WorkingDirectory" or "IconPath" or "IconIndex"
            || element.Name.LocalName == "Body" && element.Parent?.Name.LocalName == "HttpRequest"
            || element.Name.LocalName == "Header" && element.Parent?.Parent?.Name.LocalName == "HttpRequest"
            || activeSource is not null && element.Parent == activeSource && NativeSourceTemplates.Fields(activeSource.Name.LocalName).Contains(element.Name.LocalName));
        foreach (var field in inspected)
        {
            var inactiveNativeField = field.Parent is { } parent && parent.Parent == job
                && parent != activeSource && NativeSourceTemplates.Fields(parent.Name.LocalName).Length != 0;
            var missing = JobVariables.Placeholder.Matches(SourceReferenceText(field))
                .Where(match => !(match.Groups[1].Value == "url" && match.Groups[2].Value is "ext" or "basefile" or "filename" or "filenameWithoutExtension"))
                // A fallback may never be evaluated. Only the primary is required.
                .Select(match => match.Groups[1].Value)
                .Where(name => name.Length != 0 && !names.Contains(name) && !JobVariables.IsBuiltIn(name)
                    && (!inactiveNativeField || name == "url")).Distinct();
            foreach (var name in missing)
                yield return categoryNames.Contains(name)
                    ? $"{field.Name.LocalName} references variable '{name}' outside its category scope."
                    : $"{field.Name.LocalName} references undefined variable '{name}'.";
        }

        if (CanTraceUsage(job))
            foreach (var name in PossiblyUnusedVariables(job))
                yield return $"[Info] Variable '{name}' has no detected references (review before removing; scripts can reference variables dynamically).";

        if ((usesFixedUrl && ContainsFunction(url)) || variables.Any(variable =>
                ContainsFunction((string?)variable.Element("Url"))
                || ContainsFunction((string?)variable.Element("TextualContent"))))
            yield return "URL or text variable uses a variable function outside the supported set.";
    }

    private static readonly Regex VersionedAssetToken = new(
        @"(?<![A-Za-z0-9])(?:[vVpPrR])?(?<version>20[0-9]{2}[-_.](?:0[1-9]|1[0-2])[-_.](?:0[1-9]|[12][0-9]|3[01])|20[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])|[0-9]+(?:\.[0-9]+){1,4}(?:[-.]?(?:alpha|beta|preview|pre|rc|dev|nightly)\.?[0-9]*)?)(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // Only audit automatic release selection. A pinned tag can safely use the
    // exact asset name; a wildcard-free unversioned name is also valid.
    internal static string? VersionedAssetFinding(XElement job)
    {
        var kind = BackupFile.SourceType(job);
        if (kind is not (GitHubReleaseSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo))
            return null;
        var source = job.Element(kind);
        var name = ((string?)source?.Element("Asset"))?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name.Contains('*')
            || ((string?)source?.Element("Tag") is { Length: > 0 } pinned && !string.IsNullOrWhiteSpace(pinned)
                && !(kind == GitHubReleaseSource.Kind && pinned.Contains('*'))))
            return null;

        // Prefer a known version from the last resolved release when possible.
        // For an unrecognised tag, use obvious dotted versions/date tokens only;
        // plain architecture/build numbers are not sufficient evidence.
        var tag = ((string?)job.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion"))?.Trim();
        Group? version = null;
        if (!string.IsNullOrEmpty(tag) && tag.Length <= 128)
        {
            var tagMatch = Regex.Match(tag, @"\A(?:[vVpPrR])?(?<version>[0-9]+(?:[._-][0-9]+)*(?:[-.]?(?:alpha|beta|preview|pre|rc|dev|nightly)\.?[0-9]*)?)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (tagMatch.Success)
            {
                var value = tagMatch.Groups["version"].Value;
                var literal = Regex.Escape(value);
                // Some projects change separators in the filename (v1.2.3
                // becomes 1_2_3), or remove dots entirely (7-Zip: 25.01 -> 2501).
                if (Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+)+\z"))
                    literal = literal.Replace(@"\.", "[._-]", StringComparison.Ordinal);
                var match = Regex.Match(name, @"(?<![A-Za-z0-9])(?:[vVpPrR])?(?<version>" + literal + @")(?![A-Za-z0-9]|\.[0-9]+(?:[._-]|$))",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!match.Success && Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+)+\z"))
                {
                    var compact = value.Replace(".", "", StringComparison.Ordinal);
                    if (compact.Length >= 4)
                        match = Regex.Match(name, @"(?<![0-9])(?<version>" + Regex.Escape(compact) + @")(?![0-9])",
                            RegexOptions.CultureInvariant);
                }
                if (match.Success)
                    version = match.Groups["version"];
            }
        }
        if (version is null)
        {
            var match = VersionedAssetToken.Match(name);
            if (match.Success)
                version = match.Groups["version"];
        }
        if (version is null)
            return null;
        var suggestion = name[..version.Index] + "*" + name[(version.Index + version.Length)..];
        return $"Asset filename '{name}' appears version-specific. Consider '{suggestion}' for automatic releases (review that it matches exactly one asset).";
    }

    private static string SourceReferenceText(XElement field) => field.Name.LocalName == "Repository"
        && field.Parent?.Name.LocalName == GitHubAdditionalSources.Artifacts
            ? System.Net.WebUtility.UrlDecode(field.Value) : field.Value;

    private static bool CanTraceUsage(XElement job)
    {
        if (!BackupFile.IsEnabled(job) || job.Element("Variables")?.Element("item") == null ||
            job.Element("SourceTemplate") != null || job.Element("FileHippoId") != null ||
            BackupFile.SourceType(job) != "FixedUrl" ||
            WorkspaceDefaults.Section(job.Parent, "GlobalHooks")?.Elements().Any(field =>
                field.Name.LocalName.EndsWith("Command", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(field.Value)) == true)
            return false;

        // Unmatched braces, nested templates and functions can hide indirect references.
        var fields = job.Descendants().Concat(SharedVariables.ForJob(job).SelectMany(item => item.Descendants()))
            .Concat(CustomColumnValues.Definitions(job.Parent));
        foreach (var field in fields.Where(field => !field.HasElements))
        {
            var text = SourceReferenceText(field);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (field.Name.LocalName is "ExecuteCommand" or "ExecutePreCommand" or "Code" or "Script" ||
                text.Contains('%') || field.Name.LocalName == "CachedContent" && text.Contains('{')) return false;
            if (!text.Contains('{') && !text.Contains('}')) continue;
            var remainder = JobVariables.Placeholder.Replace(text, match => match.Groups[2].Success ? "{" : "");
            if (remainder.Contains('{') || remainder.Contains('}')) return false;
        }
        return true;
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
            foreach (Match match in JobVariables.Placeholder.Matches(SourceReferenceText(field)))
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
