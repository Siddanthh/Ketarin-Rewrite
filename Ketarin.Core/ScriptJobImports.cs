using System.Xml.Linq;

internal static class ScriptJobImports
{
    private static readonly object Gate = new();
    private const string Suffix = ".imports";
    private const string ClearSuffix = ".delete-all";
    private const string DeleteSuffix = ".delete-jobs";
    private sealed class WorkspaceCleared;

    internal static bool WasCleared(XDocument workspace) => workspace.Annotation<WorkspaceCleared>() is not null;

    internal static void StageRefresh(string resultPath, IEnumerable<XElement> jobs, XDocument template)
    {
        var path = resultPath + ".refresh";
        var pending = File.Exists(path) ? XDocument.Load(path) : new XDocument(new XElement("Refreshes"));
        var xml = template.ToString(SaveOptions.DisableFormatting);
        foreach (var job in jobs)
            pending.Root!.Add(new XElement("Refresh", new XAttribute("Guid", ReadId(job)), new XElement("Template", xml)));
        BackupFile.SaveXml(pending, path);
    }

    internal static void ApplyRefresh(string resultPath, XDocument workspace)
    {
        var path = resultPath + ".refresh";
        if (!File.Exists(path))
            return;
        var jobs = new Dictionary<XElement, XElement>();
        foreach (var entry in XDocument.Load(path).Root!.Elements("Refresh"))
        {
            var target = workspace.Root!.Elements("ApplicationJob").FirstOrDefault(job => ReadId(job) == ReadId(entry));
            if (target is null)
                continue;
            if (!jobs.TryGetValue(target, out var staged))
                jobs[target] = staged = new XElement(target);
            JobTemplate.Refresh(staged, BackupFile.ReadXml((string)entry.Element("Template")!));
        }
        foreach (var (target, staged) in jobs)
            target.ReplaceNodes(staged.Nodes());
    }

    internal static bool ClearsWorkspace(string resultPath) => File.Exists(resultPath + ClearSuffix);

    internal static void StageClear(string resultPath)
    {
        lock (Gate)
        {
            File.WriteAllText(resultPath + ClearSuffix, "");
            File.Delete(resultPath + Suffix);
            File.Delete(resultPath + DeleteSuffix);
            File.Delete(resultPath + ".refresh");
        }
    }

    internal static void StageDelete(string resultPath, Guid id)
    {
        if (id == Guid.Empty)
            throw new InvalidDataException("The job needs a GUID before it can be deleted.");
        lock (Gate)
        {
            var importsPath = resultPath + Suffix;
            if (File.Exists(importsPath))
            {
                var imports = Read(importsPath);
                imports.Root!.Elements("ApplicationJob").Where(job => ReadId(job) == id).Remove();
                BackupFile.SaveXml(imports, importsPath);
            }
            File.AppendAllLines(resultPath + DeleteSuffix, [id.ToString("D")]);
        }
    }

    internal static void Stage(string resultPath, IEnumerable<XElement> source)
    {
        lock (Gate)
        {
            var path = resultPath + Suffix;
            var staged = File.Exists(path) ? Read(path) : new XDocument(new XElement("Jobs"));
            foreach (var job in source)
            {
                var id = ReadId(job);
                if (id == Guid.Empty)
                    throw new InvalidDataException("A job imported by a script needs a valid GUID.");

                var copy = new XElement(job);
                var previous = staged.Root!.Elements("ApplicationJob").FirstOrDefault(item => ReadId(item) == id);
                if (previous is null)
                    staged.Root.Add(copy);
                else
                    previous.ReplaceWith(copy);
            }
            BackupFile.SaveXml(staged, path);
        }
    }

    internal static void Apply(string resultPath, XDocument workspace, Action<string> log, string hookLanguage = "C#")
    {
        lock (Gate)
            ApplyStaged(resultPath, workspace, log, hookLanguage);
    }

    private static void ApplyStaged(string resultPath, XDocument workspace, Action<string> log, string hookLanguage)
    {
        var path = resultPath + Suffix;
        var clear = ClearsWorkspace(resultPath);
        var ids = File.Exists(resultPath + DeleteSuffix)
            ? File.ReadLines(resultPath + DeleteSuffix).Select(Guid.Parse).ToHashSet() : [];
        if (!File.Exists(path) && !clear && ids.Count == 0)
            return;

        var root = workspace.Root!;
        var existing = clear ? new HashSet<Guid>() : root.Elements("ApplicationJob").Select(ReadId).Where(id => !ids.Contains(id)).ToHashSet();
        var imports = File.Exists(path) ? Read(path).Root!.Elements("ApplicationJob").ToArray() : [];
        if (imports.Any(job => ReadId(job) == Guid.Empty))
            throw new InvalidDataException("A job imported by a script has an invalid GUID.");

        var added = imports.Where(job => existing.Add(ReadId(job))).ToArray();
        if (Environment.GetEnvironmentVariable("KETARIN_SCRIPT_RESULT") is { Length: > 0 } outerPath)
        {
            if (clear)
                StageClear(outerPath);
            foreach (var id in ids)
                StageDelete(outerPath, id);
            if (added.Length > 0)
                Stage(outerPath, added);
        }
        if (clear)
        {
            workspace.AddAnnotation(new WorkspaceCleared());
            root.Elements("ApplicationJob").Remove();
            root.Element("InstallLists")?.Elements("List").Remove();
            log($"Cleared the active workspace's jobs and install lists as requested by its {hookLanguage} hook.");
        }
        else if (ids.Count > 0)
        {
            var removed = root.Elements("ApplicationJob").Where(job => ids.Contains(ReadId(job))).ToArray();
            InstallLists.RemoveJobReferences(workspace, removed);
            removed.Remove();
        }
        if (added.Length > 0)
        {
            root.Add(added.Select(job => new XElement(job)));
            log($"Added {added.Length} job(s) saved by {hookLanguage} hook.");
        }
    }

    private static XDocument Read(string path)
    {
        using var stream = File.OpenRead(path);
        return BackupFile.ReadXml(stream);
    }

    private static Guid ReadId(XElement job) => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id : Guid.Empty;
}
