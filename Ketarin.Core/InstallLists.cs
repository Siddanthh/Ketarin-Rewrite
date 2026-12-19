using System.Xml.Linq;

internal static class InstallLists
{
    internal static void Save(XDocument document, string name, IReadOnlyList<XElement> jobs)
    {
        if (string.IsNullOrWhiteSpace(name) || jobs.Count == 0)
            throw new InvalidDataException("Choose a list name and at least one job.");
        FindList(document, name)?.Remove();
        SaveMembers(Create(document, name), jobs);
    }

    internal static XElement Create(XDocument document, string name)
    {
        var list = new XElement("List", new XAttribute("Name", name));
        Add(document, list);
        return list;
    }

    internal static void SaveMembers(XElement list, IReadOnlyList<XElement> jobs)
    {
        list.Elements("Job").Remove();
        foreach (var job in jobs.Distinct())
        {
            if (!Guid.TryParse((string?)job.Attribute("Guid"), out var id))
            {
                id = Guid.NewGuid();
                job.SetAttributeValue("Guid", id);
            }
            list.Add(new XElement("Job", id));
        }
    }

    internal static IEnumerable<XElement> Entries(XDocument document) =>
        (document.Root!.Element("InstallLists")?.Elements("List") ?? [])
            .OrderBy(list => (string?)list.Attribute("Name"), StringComparer.Ordinal);

    internal static void Rename(XDocument document, XElement list, string name)
    {
        if ((string?)list.Attribute("Name") == name)
            return;
        if (string.IsNullOrWhiteSpace(name) || Entries(document).Any(other => other != list
            && string.Equals((string?)other.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Choose a unique list name.");
        list.SetAttributeValue("Name", name);
    }

    internal static void Restore(XDocument document, XElement list)
    {
        var members = ResolveMembers(document, list, skipUnavailable: true);
        SaveMembers(list, members);
        Add(document, list);
    }

    private static void Add(XDocument document, XElement list)
    {
        var lists = document.Root!.Element("InstallLists");
        if (lists is null)
            document.Root.Add(lists = new XElement("InstallLists"));
        lists.Add(list);
    }

    internal static void RemoveJobReferences(XDocument document, IEnumerable<XElement> jobs)
    {
        var ids = jobs.Select(job => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).ToHashSet();
        var members = document.Root!.Element("InstallLists")?.Elements("List").Elements("Job") ?? [];
        members.Where(item => Guid.TryParse(item.Value, out var id) && ids.Contains(id)).Remove();
    }

    internal static XElement[] Resolve(XDocument document, string name, bool skipUnavailable = false)
    {
        var list = FindList(document, name) ?? throw new InvalidDataException($"Install list '{name}' was not found.");
        return ResolveMembers(document, list, skipUnavailable);
    }

    internal static XElement[] ResolveMembers(XDocument document, XElement list, bool skipUnavailable)
    {
        var jobs = document.Root!.Elements("ApplicationJob").ToLookup(job =>
            Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id : Guid.Empty);
        var resolved = new List<XElement>();
        foreach (var entry in list.Elements("Job"))
        {
            if (!Guid.TryParse(entry.Value, out var id) || id == Guid.Empty || jobs[id].Count() != 1)
            {
                if (skipUnavailable)
                    continue;
                throw new InvalidDataException($"Install list entry '{entry.Value}' no longer selects exactly one job.");
            }
            resolved.Add(jobs[id].Single());
        }
        return resolved.Distinct().ToArray();
    }

    private static XElement? FindList(XDocument document, string name) =>
        document.Root!.Element("InstallLists")?.Elements("List").FirstOrDefault(list =>
            string.Equals((string?)list.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase));
}
