using System.Text.RegularExpressions;
using System.Xml.Linq;

internal static class JobTemplate
{
    internal sealed record ValueRequest(string Name, string? DefaultValue, string[] Options, bool AllowCustomValue);
    private sealed record LookupWorkspace(XElement Root);
    private sealed record Field(string Name, string? DefaultValue, string[] Options, XElement? Lookup);

    internal static void SetLookupWorkspace(XDocument document, XElement workspace) =>
        document.AddAnnotation(new LookupWorkspace(workspace));

    internal static XElement Duplicate(XElement job)
    {
        var copy = new XElement(job);
        copy.Elements().Where(field => field.Name.LocalName is "PreviousLocation" or "PreviousRelativeLocation" or "LastFileSize" or "LastFileDate" or "LastUpdated" or "DownloadDate" or "CachedPadFileVersion" or "DownloadState" or "DownloadedVersion" or "PriorDownloadVersion" or "PriorDownloadFile" or DownloadVersions.HistoryName or JobHealth.ElementName).Remove();
        copy.Attributes().Where(attribute => attribute.Name.Namespace == BackupFile.CurrentVersionAttribute.Namespace
            && attribute.Name.LocalName is "currentVersion" or "sourceVersion" or "changeIndicatorName" or "changeIndicatorValue" or "githubPreviousRepository" or "githubCanonicalRepository" or "rollbackActive").Remove();
        copy.Element("Variables")?.Descendants("CachedContent").Remove();
        return copy;
    }

    internal static XDocument Export(IEnumerable<XElement> jobs) =>
        new(new XElement("Jobs", jobs.Select(job =>
        {
            var template = new XElement(job);
            template.Attribute("Guid")?.Remove();
            template.Attributes().Where(attribute => attribute.Name.Namespace == BackupFile.CurrentVersionAttribute.Namespace).Remove();
            template.Elements().Where(field => field.Name.LocalName is "DownloadDate" or "LastUpdated"
                or "PreviousLocation" or "PreviousRelativeLocation" or "SourceTemplate" or "DownloadState" or "DownloadedVersion" or "PriorDownloadVersion" or "PriorDownloadFile" or DownloadVersions.HistoryName or JobHealth.ElementName).Remove();
            return template;
        })));

    internal static bool Fill(XDocument document, Func<ValueRequest, string?> prompt,
        IReadOnlyList<string>? categories = null,
        Func<XElement, string, string?>? lookup = null,
        IReadOnlyDictionary<string, string>? providedValues = null) =>
        FillValues(document, requests =>
        {
            var answers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var request in requests)
            {
                if (prompt(request) is not { } value)
                    return null;
                answers.Add(request.Name, value);
            }
            return answers;
        }, categories, lookup, providedValues, groupFallback: false);

    internal static bool FillGroup(XDocument document,
        Func<IReadOnlyList<ValueRequest>, IReadOnlyDictionary<string, string>?> prompt,
        IReadOnlyList<string>? categories = null, Func<XElement, string, string?>? lookup = null) =>
        FillValues(document, prompt, categories, lookup, providedValues: null, groupFallback: true);

    private static bool FillValues(XDocument document,
        Func<IReadOnlyList<ValueRequest>, IReadOnlyDictionary<string, string>?> prompt,
        IReadOnlyList<string>? categories, Func<XElement, string, string?>? lookup,
        IReadOnlyDictionary<string, string>? providedValues, bool groupFallback)
    {
        var placeholders = document.Descendants("placeholder").ToArray();
        if (placeholders.Length == 0)
            return true;

        var prototype = new XDocument(document);
        var jobs = Jobs(document);
        var originals = Jobs(prototype);
        var templateJobs = jobs.Select(job => job.Descendants("placeholder").Any()).ToArray();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var placeholder in placeholders)
        {
            var name = (string?)placeholder.Attribute("name");
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("A template placeholder has no name.");
            if (providedValues?.TryGetValue(name, out var supplied) == true)
                values[name] = supplied;
        }
        // Repeated references can omit metadata supplied by an earlier occurrence.
        var definitions = placeholders.GroupBy(item => (string)item.Attribute("name")!, StringComparer.Ordinal)
            .Select(group => new Field(group.Key,
                (string?)group.LastOrDefault(item => item.Attribute("value") is not null)?.Attribute("value"),
                group.LastOrDefault(item => item.Attribute("options") is not null || item.Descendants("option").Any())
                    is { } choices ? ReadOptions(choices) : [],
                group.LastOrDefault(item => item.Attribute("variable") is not null))).ToArray();
        var pending = definitions.Where(item => !values.ContainsKey(item.Name)).ToArray();
        var manual = pending.Where(item => lookup is null || ReadVariable(item.Lookup) is null)
            .Select(item => Request(item, categories)).ToArray();
        if (!PromptFor(manual))
            return false;

        var unresolved = new List<ValueRequest>();
        foreach (var field in pending.Where(item => !values.ContainsKey(item.Name)))
        {
            var owner = field.Lookup?.Ancestors("ApplicationJob").FirstOrDefault() ?? jobs.FirstOrDefault();
            var answer = owner is null ? null : lookup!(CreateLookupJob(owner, values), ReadVariable(field.Lookup)!);
            if (!string.IsNullOrWhiteSpace(answer) && AcceptsValue(field.Options, answer))
                values.Add(field.Name, answer);
            else if (groupFallback)
                unresolved.Add(Request(field, categories));
            else if (!PromptFor([Request(field, categories)]))
                return false;
        }
        if (!PromptFor(unresolved))
            return false;

        foreach (var field in definitions)
        {
            if (!AcceptsValue(field.Options, values[field.Name]))
                throw new InvalidDataException($"Value for '{field.Name}' does not match its template choices.");
        }

        foreach (var placeholder in placeholders)
            ReplacePlaceholder(placeholder, values);
        foreach (var placeholder in prototype.Descendants("placeholder"))
            placeholder.SetAttributeValue("value", values[(string)placeholder.Attribute("name")!]);
        for (var i = 0; i < jobs.Length; i++)
        {
            if (templateJobs[i])
            {
                var source = new XDocument(new XElement("Jobs", new XElement(originals[i])));
                jobs[i].SetElementValue("SourceTemplate", source.ToString(SaveOptions.DisableFormatting));
                jobs[i].SetAttributeValue("Guid", Guid.NewGuid());
            }
        }
        return true;

        bool PromptFor(IReadOnlyList<ValueRequest> requests)
        {
            if (requests.Count == 0)
                return true;
            if (prompt(requests) is not { } answers)
                return false;
            foreach (var request in requests)
                values.Add(request.Name, answers[request.Name]);
            return true;
        }
    }

    private static string? ReadVariable(XElement? item) =>
        ((string?)item?.Attribute("variable"))?.Trim() is { Length: > 0 } variable ? variable : null;

    private static bool UsesCategories(string[] options) =>
        options.FirstOrDefault()?.Equals("{categories}", StringComparison.OrdinalIgnoreCase) == true;

    private static ValueRequest Request(Field field, IReadOnlyList<string>? categories)
    {
        var category = UsesCategories(field.Options);
        return new ValueRequest(field.Name, field.DefaultValue,
            category ? categories?.ToArray() ?? [] : field.Options, category || field.Options.Length == 0);
    }

    private static bool AcceptsValue(string[] options, string value) =>
        options.Length == 0 || UsesCategories(options) || options.Contains(value, StringComparer.Ordinal);

    private static string ApplyPlaceholderRegex(XElement placeholder, string value)
    {
        if ((string?)placeholder.Attribute("regex") is not { Length: > 0 } pattern)
            return value;
        try
        {
            var match = Regex.Match(value, pattern, RegexOptions.None, TimeSpan.FromSeconds(2));
            return match.Success ? match.Value : value;
        }
        catch (Exception error) when (error is RegexParseException or RegexMatchTimeoutException)
        {
            return value;
        }
    }

    private static void ReplacePlaceholder(XElement placeholder, Dictionary<string, string> values)
    {
        var name = (string)placeholder.Attribute("name")!;
        values[name] = ApplyPlaceholderRegex(placeholder, values[name]);
        placeholder.ReplaceWith(new XText(values[name]));
    }

    private const string Unresolved = "{__KetarinUnresolvedTemplateValue}";

    private static XElement CreateLookupJob(XElement source, IReadOnlyDictionary<string, string> values)
    {
        var job = new XElement(source);
        var answers = new Dictionary<string, string>(values, StringComparer.Ordinal);
        foreach (var item in job.Descendants("placeholder").ToArray())
        {
            var name = (string)item.Attribute("name")!;
            if (answers.ContainsKey(name))
                ReplacePlaceholder(item, answers);
            else
                item.ReplaceWith(new XText(Unresolved));
        }
        var workspace = source.Document?.Annotation<LookupWorkspace>()?.Root;
        var variables = workspace is null ? SharedVariables.ForJob(source) : SharedVariables.ForWorkspace(workspace, SharedVariables.CategoryName(job));
        var globals = new XElement("GlobalVariables", variables.Select(item => new XElement(item)));
        var settings = workspace is null ? DownloadOptions.ForJob(source) : WorkspaceDefaults.Section(workspace, "DownloadSettings");
        var document = new XDocument(new XElement("Jobs", job, globals,
            settings is null ? null : new XElement(settings)));
        WorkspaceProxy.Attach(document, (workspace?.Document ?? source.Document)?.Annotation<WorkspaceProxy>()?.Proxy);
        return job;
    }

    internal static async Task<string?> ResolveValueAsync(XElement job, string variable, CancellationToken token,
        Action<string>? log = null)
    {
        try
        {
            using var client = JobVariables.CreateClient(job);
            var variables = new JobVariables(client, job, log, allowVariableScripts: false);
            var expression = variable.StartsWith('{') && variable.EndsWith('}') ? variable : "{" + variable + "}";
            var value = await variables.ExpandAsync(expression, token);
            return value == expression || value.Contains(Unresolved, StringComparison.Ordinal) ? null : value;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            HttpRequestException or IOException or InvalidDataException or ArgumentException or RegexMatchTimeoutException or OperationCanceledException)
        {
            log?.Invoke($"Could not look up a template value: {error.Message}");
            return null;
        }
    }

    private static string[] ReadOptions(XElement placeholder) =>
        (string?)placeholder.Attribute("options") is { Length: > 0 } options
            ? options.Split('|') : placeholder.Descendants("option").Select(option => option.Value).ToArray();

    internal static bool CanRefresh(XElement job, XDocument template)
    {
        var source = (string?)job.Element("SourceTemplate");
        if (string.IsNullOrWhiteSpace(source))
            return false;
        try
        {
            var existing = LinkedPrototype(BackupFile.ReadXml(source));
            return existing is not null && ReadId(existing) is { } id && FindPrototype(template, id) is { } incoming
                && !XNode.DeepEquals(Comparable(existing), Comparable(incoming));
        }
        catch (Exception error) when (error is System.Xml.XmlException or InvalidDataException) { return false; }
    }

    private static XElement Comparable(XElement job)
    {
        var copy = new XElement(job);
        foreach (var placeholder in copy.Descendants("placeholder").ToArray())
            placeholder.Remove();
        return XElement.Parse(copy.ToString(SaveOptions.DisableFormatting));
    }

    internal static void Refresh(XElement job, XDocument template)
    {
        var source = (string?)job.Element("SourceTemplate");
        if (string.IsNullOrWhiteSpace(source))
            throw new InvalidDataException("The job has no saved prototype.");
        var previous = BackupFile.ReadXml(source);
        var oldJob = LinkedPrototype(previous);
        if (oldJob is null || ReadId(oldJob) is not { } previousId || FindPrototype(template, previousId) is not { } incoming)
            throw new InvalidDataException("The replacement template must contain exactly one job with the same prototype GUID.");
        var replacementJob = new XElement(incoming);
        var prototype = new XElement("Jobs", new XElement(incoming));

        var previousValues = previous.Descendants("placeholder")
            .Where(item => item.Attribute("name") is not null && item.Attribute("value") is not null)
            .GroupBy(item => (string)item.Attribute("name")!, StringComparer.Ordinal)
            .ToDictionary(items => items.Key, items => (string)items.Last().Attribute("value")!, StringComparer.Ordinal);
        var placeholders = replacementJob.Descendants("placeholder").ToArray();
        foreach (var placeholder in placeholders)
        {
            var name = (string?)placeholder.Attribute("name");
            if (name is null || !previousValues.ContainsKey(name))
                throw new InvalidDataException($"The replacement template adds a placeholder without a saved value: '{name}'.");
            ReplacePlaceholder(placeholder, previousValues);
        }
        foreach (var placeholder in prototype.Descendants("placeholder"))
            placeholder.SetAttributeValue("value", previousValues[(string)placeholder.Attribute("name")!]);

        var oldKind = BackupFile.SourceType(job);
        var newKind = BackupFile.SourceType(replacementJob);
        if (oldKind != newKind || !XNode.DeepEquals(job.Element(oldKind), replacementJob.Element(newKind)))
            job.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion")?.Remove();
        // Old templates predate browser retrieval; only replace this preference
        // when the incoming prototype explicitly defines it.
        if (replacementJob.Element("UseWebView2") is { } browser)
            job.SetElementValue("UseWebView2", browser.Value);

        foreach (var field in new[] { "SourceType", "FileHippoId", "FixedDownloadUrl", GitHubReleaseSource.Setting,
                     GitHubReleaseSource.Kind, GitHubAdditionalSources.Artifacts, GitHubAdditionalSources.RawFile, GitHubAdditionalSources.Archive,
                     DotNetReleaseSource.Kind, SourceForgeSource.Kind, ForgeReleaseSource.GitLab,
                     ForgeReleaseSource.Forgejo, "HttpReferer", "UserAgent",
                     "Name", "VariableChangeIndicator", "Variables", "SetupInstructions" })
        {
            job.Element(field)?.Remove();
            if (replacementJob.Element(field) is { } value)
                job.Add(new XElement(value));
        }
        job.SetElementValue("SourceTemplate", prototype.ToString(SaveOptions.DisableFormatting));
    }

    private static Guid? ReadId(XElement job) =>
        Guid.TryParse((string?)job.Attribute("Guid"), out var id) && id != Guid.Empty ? id : null;

    private static XElement[] Jobs(XDocument document) => document.Root?.Name == "ApplicationJob"
        ? [document.Root] : document.Root?.Elements("ApplicationJob").ToArray() ?? [];

    private static XElement? LinkedPrototype(XDocument source) =>
        Jobs(source).FirstOrDefault(job => ReadId(job).HasValue);

    private static XElement? FindPrototype(XDocument document, Guid id)
    {
        var matches = Jobs(document).Where(job => ReadId(job) == id).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
