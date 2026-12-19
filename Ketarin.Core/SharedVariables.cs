using System.Xml;
using System.Xml.Linq;
using System.Security.Cryptography;
using System.Text;

internal static class SharedVariables
{
    private static readonly object ScriptWriteGate = new();

    private static string StorePath => Environment.GetEnvironmentVariable("KETARIN_SHARED_VARIABLES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Ketarin.Rewrite", "GlobalVariables.xml");

    internal static XElement Read()
    {
        if (!File.Exists(StorePath))
            return new XElement("GlobalVariables");
        using var stream = new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader);
        Validate(root);
        return root;
    }

    internal static void Save(XElement root) => WithWriteLock(() =>
    {
        Write(root);
        return true;
    });

    internal static XElement Merge(XElement original, XElement updated)
    {
        Validate(original);
        Validate(updated);
        var before = original.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
        var after = updated.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
        var changed = before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(name => !XNode.DeepEquals(before.GetValueOrDefault(name), after.GetValueOrDefault(name))).ToArray();
        return WithWriteLock(() =>
        {
            var latest = Read();
            if (changed.Length == 0)
                return latest;
            var keys = changed.ToHashSet(StringComparer.Ordinal);
            latest.Elements("item").Where(item => keys.Contains(Name(item)!)).Remove();
            latest.Add(changed.Where(after.ContainsKey).Select(name => new XElement(after[name])));
            Write(latest);
            return latest;
        });
    }

    internal static void ApplyScriptChanges(XDocument workspace, XElement original, XElement updated, string? category = null)
    {
        lock (ScriptWriteGate)
        {
            if (category is not null && FindCategory(workspace.Root, category) is { } scoped)
                (original, updated) = ApplyScopedChanges(scoped, original, updated);
            if (workspace.Root?.Element("ProfileVariables") is { } independent)
                (original, updated) = ApplyScopedChanges(independent, original, updated);
            if (WorkspaceDefaults.HasExplicitOverrides(workspace.Root)
                && workspace.Root!.Element("GlobalVariables") is { } profile)
            {
                Validate(original);
                Validate(updated);
                var profileItems = profile.Elements("item").Where(item => Name(item) is not null).ToArray();
                var profileNames = profileItems.Select(Name).ToHashSet(StringComparer.Ordinal);
                XElement WithoutProfile(XElement variables) => new("GlobalVariables",
                    variables.Elements("item").Where(item => !profileNames.Contains(Name(item))));
                Attach(workspace, Merge(WithoutProfile(original), WithoutProfile(updated)));

                var before = original.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
                var after = updated.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
                foreach (var item in profileItems)
                {
                    var name = Name(item)!;
                    if (!before.TryGetValue(name, out var previous))
                        continue;
                    var replacement = after.GetValueOrDefault(name);
                    if (replacement is null)
                        item.Remove();
                    else if (!XNode.DeepEquals(previous, replacement))
                        item.ReplaceWith(new XElement(replacement));
                }
                return;
            }

            var existing = updated.Elements("item").Select(Name).ToHashSet(StringComparer.Ordinal);
            var removed = original.Elements("item").Select(Name)
                .Where(name => !existing.Contains(name)).ToHashSet(StringComparer.Ordinal);
            Attach(workspace, Merge(original, updated));
            workspace.Root?.Element("GlobalVariables")?.Elements("item")
                .Where(item => removed.Contains(Name(item))).Remove();
        }
    }

    private static (XElement Original, XElement Updated) ApplyScopedChanges(XElement scope, XElement original, XElement updated)
    {
        Validate(original);
        Validate(updated);
        var before = original.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
        var after = updated.Elements("item").ToDictionary(item => Name(item)!, StringComparer.Ordinal);
        var items = scope.Elements("item").ToArray();
        var names = items.Select(Name).ToHashSet(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var name = Name(item)!;
            if (!before.TryGetValue(name, out var previous)) continue;
            var next = after.GetValueOrDefault(name);
            if (next is null) item.Remove();
            else if (!XNode.DeepEquals(previous, next)) item.ReplaceWith(new XElement(next));
        }
        XElement Without(XElement variables) => new("GlobalVariables", variables.Elements("item").Where(item => !names.Contains(Name(item))));
        return (Without(original), Without(updated));
    }

    internal static int ImportMissing(IEnumerable<XElement> entries, Action<string> log) => WithWriteLock(() =>
    {
        var latest = Read();
        var names = latest.Elements("item").Select(Name).ToHashSet(StringComparer.Ordinal);
        var added = 0;
        foreach (var item in entries)
        {
            var name = Name(item);
            if (!names.Add(name))
            {
                log($"Kept existing shared variable '{name}'.");
                continue;
            }
            latest.Add(item);
            added++;
        }
        if (added != 0)
            Write(latest);
        return added;
    });

    private static T WithWriteLock<T>(Func<T> operation)
    {
        var path = Path.GetFullPath(StorePath).ToUpperInvariant();
        using var mutex = new Mutex(false, "Ketarin.SharedVariables." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))));
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            return operation();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void Write(XElement root)
    {
        Validate(root);
        var path = Path.GetFullPath(StorePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        BackupFile.SaveXml(new XDocument(new XElement(root)), path);
    }

    internal static void Attach(XDocument document, XElement root)
    {
        document.RemoveAnnotations<Snapshot>();
        document.AddAnnotation(new Snapshot(root));
    }

    internal static bool NeedsProfileMigration(XElement root) =>
        root.Element("ProfileVariables") is null && WorkspaceDefaults.HasExplicitOverrides(root)
        && root.Element("GlobalVariables") is { HasElements: true };

    internal static XElement ReadProfile(XElement root) => new("GlobalVariables",
        (root.Element("ProfileVariables") ?? (WorkspaceDefaults.HasExplicitOverrides(root) ? root.Element("GlobalVariables") : null))?.Elements("item"));

    internal static void SaveProfile(XElement root, XElement variables)
    {
        Validate(variables);
        // A previously explicit local globals section becomes the independent profile scope.
        if (root.Element("ProfileVariables") is null && WorkspaceDefaults.HasExplicitOverrides(root))
            root.Element("GlobalVariables")?.Remove();
        root.Element("ProfileVariables")?.Remove();
        root.Add(new XElement("ProfileVariables", variables.Elements("item")));
    }

    internal static string CategoryName(XElement job) => ((string?)job.Element("Category") ?? "").Trim();

    private static XElement? FindCategory(XElement? root, string category) =>
        root?.Element("CategoryVariables")?.Elements("Category")
            .FirstOrDefault(item => string.Equals((string?)item.Attribute("Name"), category, StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<string> Categories(XElement root) =>
        root.Elements("ApplicationJob").Select(CategoryName)
            .Concat(root.Element("CategoryVariables")?.Elements("Category").Select(item => (string?)item.Attribute("Name") ?? "") ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);

    internal static XElement ReadCategory(XElement root, string category) =>
        new("GlobalVariables", FindCategory(root, category)?.Elements("item"));

    internal static void SaveCategory(XElement root, string category, XElement variables)
    {
        Validate(variables);
        FindCategory(root, category)?.Remove();
        if (!variables.HasElements)
        {
            if (root.Element("CategoryVariables") is { HasElements: false } empty) empty.Remove();
            return;
        }
        if (root.Element("CategoryVariables") is null) root.Add(new XElement("CategoryVariables"));
        root.Element("CategoryVariables")!.Add(new XElement("Category", new XAttribute("Name", category), variables.Elements("item")));
    }

    internal static IEnumerable<XElement> ForJob(XElement job) => MergeScopes(job.Document, job.Parent, CategoryName(job));

    internal static IEnumerable<XElement> ForWorkspace(XElement? root, string? category = null) => MergeScopes(root?.Document, root, category);

    private static IEnumerable<XElement> MergeScopes(XDocument? document, XElement? root, string? category)
    {
        var shared = document?.Annotation<Snapshot>()?.Root.Elements("item") ?? [];
        var local = WorkspaceDefaults.Section(root, "GlobalVariables")?.Elements("item") ?? [];
        var (first, fallback) = WorkspaceDefaults.HasExplicitOverrides(root) ? (local, shared) : (shared, local);
        return (category is null ? [] : FindCategory(root, category)?.Elements("item") ?? [])
            .Concat(root?.Element("ProfileVariables")?.Elements("item") ?? []).Concat(first).Concat(fallback)
            .DistinctBy(Name, StringComparer.Ordinal);
    }

    internal static string? Name(XElement item) => (string?)item.Element("key")?.Element("string");

    private static void Validate(XElement root)
    {
        if (root.Name != "GlobalVariables" || root.Elements().Any(item => item.Name != "item"
            || string.IsNullOrWhiteSpace(Name(item)) || item.Element("value")?.Element("UrlVariable") is null)
            || root.Elements().GroupBy(Name, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw new InvalidDataException("Use GlobalVariables with uniquely named item/key/string and item/value/UrlVariable entries.");
    }

    private sealed record Snapshot(XElement Root);
}
