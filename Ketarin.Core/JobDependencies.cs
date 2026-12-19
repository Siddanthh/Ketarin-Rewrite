using System.Xml.Linq;

internal static class JobDependencies
{
    internal static Guid[] Read(XElement job) => (job.Element("InstallDependencies")?.Elements("Job") ?? [])
        .Select(element => Guid.TryParse(element.Value, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToArray();
    internal static Guid? Id(XElement job) => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id : null;
    internal static int Priority(XElement job) => (int?)job.Element("InstallOrder") ?? 0;
    internal static string Name(XElement job) => (string?)job.Element("Name") ?? "Unnamed job";
    internal static string? Unsatisfied(XElement job, IReadOnlySet<Guid> successful)
    {
        foreach (var id in Read(job))
            if (!successful.Contains(id))
            {
                var required = job.Parent?.Elements("ApplicationJob").FirstOrDefault(other => Id(other) == id);
                return "Setup dependency was not successfully installed in this batch: " + (required is null ? id.ToString() : Name(required));
            }
        return null;
    }
    internal static T[] Order<T>(IEnumerable<T> source, Func<T, XElement> definition)
    {
        var items = source.OrderBy(item => Priority(definition(item))).ToArray();
        var byId = items.Where(item => Id(definition(item)) is not null).GroupBy(item => Id(definition(item))!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        var ordered = new List<T>(items.Length); var visiting = new HashSet<XElement>(); var complete = new HashSet<XElement>();
        void Add(T item)
        {
            var job = definition(item);
            if (complete.Contains(job)) return;
            if (!visiting.Add(job)) throw new InvalidDataException("Circular install dependency involving " + Name(job));
            foreach (var id in Read(job)) if (byId.TryGetValue(id, out var dependency)) Add(dependency);
            visiting.Remove(job); complete.Add(job); ordered.Add(item);
        }
        foreach (var item in items) Add(item);
        return ordered.ToArray();
    }
    internal static bool MustSkipAfterDownloadFailure(XElement job, IReadOnlySet<Guid> required) =>
        Read(job).Length > 0 || Id(job) is { } id && required.Contains(id);

    internal static HashSet<Guid> RequiredBy(IEnumerable<XElement> jobs) => jobs.SelectMany(Read).ToHashSet();
}
