using System.Xml.Linq;

internal static class WorkspaceAudit
{
    internal static IEnumerable<AuditFinding> Inspect(IReadOnlyList<XElement> jobs)
    {
        var ids = jobs.ToLookup(JobDependencies.Id);
        var edges = new Dictionary<XElement, List<XElement>>();
        var targets = new Dictionary<string, List<XElement>>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in jobs.Where(BackupFile.IsEnabled))
        {
            var dependencies = edges[job] = [];
            foreach (var id in JobDependencies.Read(job))
            {
                var matches = ids[id];
                if (!matches.Any())
                    yield return new(job, AuditSeverity.Error, "InstallDependencies",
                        $"Required setup job {id:D} is missing.", "Restore the job or update the dependency list.");
                else if (!matches.Skip(1).Any() && BackupFile.IsEnabled(matches.First()))
                    dependencies.Add(matches.First());
            }

            var index = 0;
            foreach (var step in job.Element("SetupInstructions")?.Elements("SetupInstruction") ?? [])
            {
                index++;
                if ((string?)step.Element("Enabled") is "0" || bool.TryParse((string?)step.Element("Enabled"), out var enabled) && !enabled)
                    continue;
                // Only unconditional required fields. A missing copy source defaults to {file}.
                string[] required = (string?)step.Attribute(SetupPlan.InstructionType) switch
                {
                    "CopyFileInstruction" => ["Target"],
                    "MovePathInstruction" => ["Source", "Target"],
                    "DeletePathInstruction" => ["Source"],
                    "StartProcessInstruction" => ["FileName"],
                    "CloseProcessInstruction" => ["ProcessName"],
                    _ => []
                };
                // Even a drive letter may refer to a share. Never probe user paths or PATH.
                if ((string?)step.Attribute(SetupPlan.InstructionType) == "StartProcessInstruction" &&
                    ((string?)step.Element("FileName"))?.Trim().Trim('"') is { } tool &&
                    tool is [var letter, ':', '\\' or '/', ..] && char.IsAsciiLetter(letter) &&
                    tool.IndexOfAny(['{', '}', '%']) < 0)
                {
                    if (tool.AsSpan(2).IndexOfAny("<>\"|?*:") >= 0)
                        yield return new(job, AuditSeverity.Error, $"SetupInstructions / {index} / FileName",
                            "Invalid Windows program path.", "Put arguments in Parameters and correct reserved characters.");
                    else
                        yield return new(job, AuditSeverity.Info, $"SetupInstructions / {index} / FileName",
                            "Program availability was not checked offline.", "Verify the tool on the setup computer after drive mapping.");
                }
                foreach (var field in required)
                    if (string.IsNullOrWhiteSpace((string?)step.Element(field)))
                        yield return new(job, AuditSeverity.Error, $"SetupInstructions / {index} / {field}",
                            "Required setup field is empty.", $"Enter {field} or disable this step.");
            }

            var path = (string?)job.Element("TargetPath");
            if (DownloadOptions.ReadFlag(job, "CheckForUpdatesOnly", false) ||
                path is not [var drive, ':', '\\' or '/', ..] || !char.IsAsciiLetter(drive) ||
                path.IndexOfAny(['{', '}', '%']) >= 0) continue;
            path = DriveMappings.Apply(job, path).Replace('/', '\\');
            if (path.AsSpan(2).IndexOfAny("<>\"|?*:") >= 0)
            {
                yield return new(job, AuditSeverity.Error, "TargetPath", "Invalid Windows path character.",
                    "Remove reserved characters from the download path.");
                continue;
            }
            // A folder can have an extension. Do not probe it or assume a definite overwrite.
            if (!Path.HasExtension(path[(path.LastIndexOf('\\') + 1)..])) continue;
            if (!targets.TryGetValue(path, out var group)) targets[path] = group = [];
            group.Add(job);
        }
        foreach (var group in targets.Values.Where(group => group.Count > 1))
            foreach (var job in group)
                yield return new(job, AuditSeverity.Warning, "TargetPath",
                    $"{group.Count} enabled jobs share this possible file destination.",
                    "Use distinct filenames or mark a shared folder with a trailing separator.");

        // Iterative strongly connected components exclude jobs that merely depend on a cycle.
        var reverse = edges.Keys.ToDictionary(job => job, _ => new List<XElement>());
        foreach (var (job, dependencies) in edges)
            foreach (var other in dependencies) reverse[other].Add(job);
        var seen = new HashSet<XElement>();
        var order = new Stack<XElement>();
        var pending = new Stack<(XElement Job, bool Exit)>();
        foreach (var root in edges.Keys)
        {
            pending.Push((root, false));
            while (pending.TryPop(out var frame))
            {
                if (frame.Exit) order.Push(frame.Job);
                else if (seen.Add(frame.Job))
                {
                    pending.Push((frame.Job, true));
                    foreach (var next in edges[frame.Job]) pending.Push((next, false));
                }
            }
        }
        while (order.TryPop(out var root))
        {
            if (!seen.Remove(root)) continue;
            var component = new List<XElement> { root };
            for (var i = 0; i < component.Count; i++)
                foreach (var next in reverse[component[i]])
                    if (seen.Remove(next)) component.Add(next);
            if (component.Count == 1 && !edges[root].Contains(root)) continue;
            foreach (var job in component)
                yield return new(job, AuditSeverity.Error, "InstallDependencies",
                    "Circular setup dependency.", "Remove a dependency in the cycle before batch setup.");
        }
    }
}
