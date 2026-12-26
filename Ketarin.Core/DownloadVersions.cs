using System.Globalization;
using System.Xml.Linq;

internal static class DownloadVersions
{
    internal const string HistoryName = "DownloadedVersions";
    internal const string ModeName = "VersionRetention";
    internal const string CountName = "VersionRetentionCount";
    internal const string SnapshotName = "RetainedInstallSnapshot";
    internal static readonly XName RollbackAttribute = BackupFile.CurrentVersionAttribute.Namespace + "rollbackActive";
    internal static bool RollbackActive(XElement job) => (bool?)job.Attribute(RollbackAttribute) == true;

    internal sealed record VersionFile(string Path, string Version, DateTimeOffset Date, string? Hash,
        long Size, bool Pinned, bool Latest, XElement? Entry)
    {
        public string Label => $"{(string.IsNullOrWhiteSpace(Version) ? System.IO.Path.GetFileName(Path) : Version)}"
            + (Latest ? " (Current)" : "") + (Pinned ? " (Pinned)" : "");
    }

    internal static string Mode(XElement job) => (string?)job.Element(ModeName) switch
    {
        "All" => "All",
        "Count" => "Count",
        _ => "Legacy",
    };

    internal static bool Enabled(XElement job) => Mode(job) != "Legacy";
    internal static int Count(XElement job) => DownloadOptions.Read(job, CountName, 2, 1, 10000);
    internal static bool SamePath(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b)
        && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<XElement> Entries(XElement job) => job.Element(HistoryName)?.Elements("File") ?? [];
    internal static string? EntryPath(XElement job, XElement entry) => (string?)entry.Attribute("path") is { Length: > 0 } path
        ? DriveMappings.Apply(job, path) : null;
    internal static XElement? Find(XElement job, string? path) => Entries(job)
        .FirstOrDefault(e => SamePath(EntryPath(job, e), path));
    internal static bool References(XElement job, string path) => Find(job, path) is not null;
    internal static bool Pinned(XElement? entry) => (bool?)entry?.Attribute("pinned") == true;

    private static XElement History(XElement job)
    {
        if (job.Element(HistoryName) is { } history) return history;
        history = new XElement(HistoryName);
        job.Add(history);
        return history;
    }

    private static DateTimeOffset ReadDate(XElement entry) =>
        DateTimeOffset.TryParse((string?)entry.Attribute("date"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
            ? date : DateTimeOffset.MinValue;

    internal static VersionFile[] Available(XElement job)
    {
        var previous = BackupFile.PreviousPath(job);
        var files = Entries(job).Select(entry => (entry, path: EntryPath(job, entry)))
            .Where(item => Path.IsPathFullyQualified(item.path ?? "") && File.Exists(item.path))
            .Select(item => new VersionFile(item.path!, (string?)item.entry.Attribute("version") ?? "",
                ReadDate(item.entry), (string?)item.entry.Attribute("sha256"), (long?)item.entry.Attribute("size") ?? 0,
                Pinned(item.entry), SamePath(item.path, previous), item.entry))
            .GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        if (File.Exists(previous) && !files.Any(file => file.Latest))
        {
            var info = new FileInfo(previous!);
            files.Add(new(previous!, VersionSuggestion.FromPreviousFile(previous) ?? "",
                info.LastWriteTimeUtc, null, info.Length, false, true, null));
        }
        var result = files.OrderByDescending(file => file.Latest).ThenByDescending(file => file.Date).ToArray();
        if (result.Length > 0 && !result[0].Latest)
            result[0] = result[0] with { Latest = true };
        return result;
    }

    internal static XElement? LatestEntry(XElement job, string? path) => Find(job, path);
    internal static string DownloadedVersion(XElement job) => (string?)job.Element("DownloadedVersion")
        ?? (string?)Find(job, BackupFile.PreviousPath(job))?.Attribute("version")
        ?? VersionSuggestion.FromPreviousFile(BackupFile.PreviousPath(job)) ?? "";


    // A legacy/imported file may have no historical snapshot. Never label it using the
    // currently fetched remote version or cached variables, which may already have changed.
    internal static XElement RegisterExisting(XElement job, string path, string hash)
    {
        var entry = Find(job, path);
        if (entry is not null) return entry;
        var info = new FileInfo(path);
        entry = NewEntry(path, VersionSuggestion.FromPreviousFile(path) ?? "", hash, info.Length,
            DateTimeOffset.TryParse((string?)job.Element("LastUpdated"), out var date) ? date : info.LastWriteTimeUtc, false);
        History(job).Add(entry);
        return entry;
    }

    private static XElement NewEntry(string path, string version, string hash, long size, DateTimeOffset date, bool pinned) =>
        new("File", new XAttribute("path", Path.GetFullPath(path)), new XAttribute("version", version),
            new XAttribute("sha256", hash), new XAttribute("size", size), new XAttribute("date", date.ToString("O")),
            new XAttribute("pinned", pinned));

    internal sealed record PlanningValues(IReadOnlyDictionary<string, string> Values);
    internal static void RememberPlanning(XElement job, JobVariables variables)
    {
        job.RemoveAnnotations<PlanningValues>();
        job.AddAnnotation(new PlanningValues(variables.ResolvedValues()));
    }

    internal static async Task CaptureSetupValuesAsync(XElement job, JobVariables variables, CancellationToken token, Action<string> log)
    {
        var known = (job.Element("Variables")?.Elements("item") ?? []).Concat(SharedVariables.ForJob(job))
            .Select(SharedVariables.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var resolved = variables.ResolvedValues();
        // Planning can have resolved the source URL and version before this transfer's
        // resolver was constructed. Reuse those exact values for its setup snapshot.
        foreach (var pair in job.Annotation<PlanningValues>()?.Values ?? new Dictionary<string, string>())
            if (known.Contains(pair.Key) && !resolved.ContainsKey(pair.Key))
                variables.SetVariableValue(pair.Key, pair.Value);
        var requested = JobVariables.Placeholder.Matches(Enabled(job) ? job.Element("SetupInstructions")?.Value ?? "" : "")
            .Select(match => match.Groups[1].Value).Append("version").Distinct(StringComparer.Ordinal);
        foreach (var name in requested.Where(known.Contains))
        {
            token.ThrowIfCancellationRequested();
            try { await variables.ResolveValueAsync(name, token); }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or InvalidDataException or ArgumentException or TimeoutException or InvalidOperationException or OperationCanceledException)
            { log($"Could not save setup variable '{name}' for the retained version: {error.Message}"); }
        }
    }

    internal static void Record(XElement job, string output, string hash, long size, JobVariables variables, bool changed)
    {
        var existing = Find(job, output);
        if (existing is not null && string.Equals((string?)existing.Attribute("sha256"), hash, StringComparison.OrdinalIgnoreCase))
        {
            // Switching back to the configured package after rollback may reuse an existing record.
            job.SetElementValue("DownloadedVersion", (string?)existing.Attribute("version") ?? "");
            job.Attribute(RollbackAttribute)?.Remove();
            return; // Identical bytes do not create another version or change its snapshot.
        }

        var values = new Dictionary<string, string>(job.Annotation<PlanningValues>()?.Values
            ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var pair in variables.ResolvedValues()) values[pair.Key] = pair.Value;
        var local = (job.Element("Variables")?.Elements("item") ?? []).ToArray();
        var relevant = JobVariables.Placeholder.Matches((job.Element("SetupInstructions")?.Value ?? "")
            + string.Concat(local.Select(item => item.Value))).Select(match => match.Groups[1].Value)
            .Concat(values.Keys).ToHashSet(StringComparer.Ordinal);
        var definitions = local.Concat(SharedVariables.ForJob(job).Where(item => relevant.Contains(SharedVariables.Name(item) ?? "")))
            .Where(item => SharedVariables.Name(item) is not null)
            .GroupBy(item => SharedVariables.Name(item)!, StringComparer.Ordinal).Select(group => group.First());
        var snapshot = new XElement("Values");
        foreach (var item in definitions)
        {
            var name = SharedVariables.Name(item)!;
            if (name is "file" or "filesize") continue;
            var definition = item.Element("value")?.Element("UrlVariable");
            if (values.TryGetValue(name, out var value))
                snapshot.Add(new XElement("Value", new XAttribute("name", name), value));
            else if (definition is not null && ((string?)definition.Element("VariableType") == "Textual"
                || definition.Element("VariableType") is null && string.IsNullOrEmpty((string?)definition.Element("Url"))))
                snapshot.Add(new XElement("Value", new XAttribute("name", name), new XAttribute("template", true),
                    (string?)definition.Element("TextualContent") ?? ""));
            else
                snapshot.Add(new XElement("Value", new XAttribute("name", name), new XAttribute("missing", true)));
        }
        var version = values.GetValueOrDefault("version")
            ?? (JobVariables.HasNativeVersion(job) ? (string?)job.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion") : null)
            ?? (string?)job.Element("CachedPadFileVersion");
        if (string.IsNullOrWhiteSpace(version))
        {
            var versionValue = snapshot.Elements("Value").FirstOrDefault(value => (string?)value.Attribute("name") == "version");
            if (versionValue is not null && (bool?)versionValue.Attribute("missing") != true
                && !JobVariables.Placeholder.IsMatch(versionValue.Value))
                version = versionValue.Value;
        }
        if (string.IsNullOrWhiteSpace(version)) version = VersionSuggestion.FromPreviousFile(output) ?? "";
        if (!string.IsNullOrWhiteSpace(version))
        {
            snapshot.Elements("Value").Where(value => (string?)value.Attribute("name") == "version").Remove();
            snapshot.Add(new XElement("Value", new XAttribute("name", "version"), version));
        }
        job.SetElementValue("DownloadedVersion", version);
        if (!snapshot.Elements("Value").Any(value => (string?)value.Attribute("name") == "downloadedversion"))
            snapshot.Add(new XElement("Value", new XAttribute("name", "downloadedversion"), version));
        if (!snapshot.Elements("Value").Any(value => (string?)value.Attribute("name") == "previousversion"))
            snapshot.Add(new XElement("Value", new XAttribute("name", "previousversion"), (string?)job.Element("PriorDownloadVersion") ?? ""));
        if (!snapshot.Elements("Value").Any(value => (string?)value.Attribute("name") == "previousfile"))
            snapshot.Add(new XElement("Value", new XAttribute("name", "previousfile"), (string?)job.Element("PriorDownloadFile") ?? ""));
        var pinned = Pinned(existing);
        existing?.Remove();
        // Default mode retains only the current entry. Previously explicitly retained entries
        // are not silently deleted by switching back to legacy mode.
        var entry = NewEntry(output, version, hash, size, DateTimeOffset.UtcNow, pinned);
        entry.Add(snapshot);
        if (job.Attribute(ChangeIndicator.NameAttribute) is { } indicatorName
            && job.Attribute(ChangeIndicator.ValueAttribute) is { } indicatorValue)
        {
            entry.SetAttributeValue("indicatorName", indicatorName.Value);
            entry.SetAttributeValue("indicatorValue", indicatorValue.Value);
        }
        History(job).Add(entry);
        job.Attribute(RollbackAttribute)?.Remove();
    }

    internal static void ActivateRetained(XElement job, VersionFile version)
    {
        // The caller has verified the file and holds its transfer lock. No files are moved.
        if (!BackupFile.RememberDownloadedFile(job, version.Path) && !File.Exists(version.Path))
            throw new FileNotFoundException("The retained package is missing.", version.Path);
        job.SetElementValue("DownloadedVersion", version.Version);
        job.SetElementValue("LastUpdated", version.Date == DateTimeOffset.MinValue ? null : version.Date.UtcDateTime);
        var values = version.Entry?.Element("Values");
        string? Saved(string name) => values?.Elements("Value").FirstOrDefault(value =>
            (string?)value.Attribute("name") == name && (bool?)value.Attribute("missing") != true)?.Value;
        job.SetElementValue("PriorDownloadVersion", Saved("previousversion"));
        job.SetElementValue("PriorDownloadFile", Saved("previousfile"));
        var indicator = (string?)version.Entry?.Attribute("indicatorName") ?? ChangeIndicator.Name(job);
        var indicatorValue = (string?)version.Entry?.Attribute("indicatorValue");
        if (indicatorValue is null && indicator is not null)
        {
            var historical = values?.Elements("Value").FirstOrDefault(value => (string?)value.Attribute("name") == indicator
                && (bool?)value.Attribute("missing") != true && (bool?)value.Attribute("template") != true);
            indicatorValue = historical?.Value;
        }
        if (indicator == ChangeIndicator.Name(job) && indicator is not null && indicatorValue is not null)
            ChangeIndicator.Save(job, (indicator, indicatorValue));
        else
        {
            job.Attribute(ChangeIndicator.NameAttribute)?.Remove();
            job.Attribute(ChangeIndicator.ValueAttribute)?.Remove();
        }
        job.SetAttributeValue(RollbackAttribute, true);
        MarkRetained(version.Entry);
    }

    internal static void ForgetUnretainedPrevious(XElement job, string? previous, string output)
    {
        if (!Enabled(job) && !SamePath(previous, output) && Find(job, previous) is { } prior && !Pinned(prior)
            && (bool?)prior.Attribute("retained") != true)
            prior.Remove();
    }

    internal static void MarkRetained(XElement? entry) => entry?.SetAttributeValue("retained", true);

    internal static void Rename(XElement job, string source, string target)
    {
        if (Find(job, source) is { } entry) entry.SetAttributeValue("path", target);
    }

    internal static XElement InstallContext(XElement job, VersionFile version)
    {
        // A former package is installed with a detached copy of the job. Setup scripts cannot
        // change the live download baseline, and the selected package retains its real extension.
        var context = new XElement(job);
        context.Element(HistoryName)?.Remove();
        context.SetElementValue("PreviousLocation", version.Path);
        context.Element("PreviousRelativeLocation")?.Remove();
        context.SetElementValue("LastFileSize", version.Size);
        context.SetElementValue("DownloadedVersion", version.Version);
        context.SetAttributeValue(BackupFile.CurrentVersionAttribute, version.Version);
        context.SetAttributeValue(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion", version.Version);
        context.Element(SnapshotName)?.Remove();
        var values = version.Entry?.Element("Values");
        context.Add(new XElement(SnapshotName, values?.Elements() ?? []));
        var snapshot = context.Element(SnapshotName)!;
        if (!SamePath(BackupFile.PreviousPath(job), version.Path))
        {
            var earlier = Available(job).Where(file => file.Date < version.Date).OrderByDescending(file => file.Date).FirstOrDefault();
            // Pre-v23 records do not contain the old built-in values; use only the retained historical record, never the current job's prior values.
            if (!snapshot.Elements("Value").Any(value => (string?)value.Attribute("name") == "previousversion"))
                snapshot.Add(new XElement("Value", new XAttribute("name", "previousversion"), earlier?.Version ?? ""));
            if (!snapshot.Elements("Value").Any(value => (string?)value.Attribute("name") == "previousfile"))
                snapshot.Add(new XElement("Value", new XAttribute("name", "previousfile"), earlier?.Path ?? ""));
        }
        if (version.Version.Length > 0 && !context.Element(SnapshotName)!.Elements("Value")
            .Any(value => (string?)value.Attribute("name") == "version"))
            context.Element(SnapshotName)!.Add(new XElement("Value", new XAttribute("name", "version"), version.Version));
        var workspace = new XDocument(new XElement("Jobs", context,
            WorkspaceDefaults.Section(job.Parent, "DownloadSettings")));
        return workspace.Root!.Element("ApplicationJob")!;
    }
}
