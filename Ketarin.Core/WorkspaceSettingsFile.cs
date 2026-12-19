using System.Xml;
using System.Xml.Linq;

internal static class WorkspaceSettingsFile
{
    private static readonly XName[] Sections =
        ["DownloadSettings", "GlobalHooks", "CustomColumns", "GlobalVariables", "ProfileVariables", "CategoryVariables", "Snippets", "InstallLists", "JobDefaults", "DriveMappings"];

    internal static void Export(XDocument workspace, string destination, XElement? sharedVariables = null, XElement? desktopView = null) =>
        BackupFile.SaveXml(new XDocument(new XElement("KetarinSettings",
            Sections.Select(section => workspace.Root!.Element(section)).OfType<XElement>()
                .Select(section => new XElement(section)),
            sharedVariables is null ? null : new XElement("SharedGlobalVariables", sharedVariables.Elements()),
            desktopView)), destination);

    internal static int Import(XDocument workspace, string source) => Import(workspace, source, out _);

    internal static int Import(XDocument workspace, string source, out XElement? desktopView)
    {
        using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XElement.Load(reader);
        var settings = document.Name.LocalName switch
        {
            "KetarinSettings" => document,
            "Ketarin" or "dictionary" => ConvertLegacy(document),
            _ => throw new InvalidDataException("Expected a Ketarin settings export."),
        };
        desktopView = settings.Element("DesktopView");
        var root = workspace.Root!;
        var ids = root.Elements("ApplicationJob").Select(job => (string?)job.Attribute("Guid"))
            .Where(id => Guid.TryParse(id, out var parsed) && parsed != Guid.Empty)
            .Select(id => Guid.Parse(id!)).GroupBy(id => id)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet();
        var removed = 0;
        foreach (var list in settings.Element("InstallLists")?.Elements("List").ToArray() ?? [])
        {
            var invalid = list.Elements("Job").Where(job => !Guid.TryParse(job.Value, out var id) || !ids.Contains(id)).ToArray();
            removed += invalid.Length;
            invalid.Remove();
            if (!list.Elements("Job").Any())
                list.Remove();
        }
        var globalSection = settings.Element("SharedGlobalVariables")
            ?? (document.Name.LocalName == "Ketarin" ? settings.Element("GlobalVariables") : null);
        if (globalSection is not null)
        {
            var incoming = new XElement("GlobalVariables", globalSection.Elements());
            var existing = SharedVariables.Read();
            var incomingNames = incoming.Elements().Select(SharedVariables.Name).ToHashSet(StringComparer.Ordinal);
            var merged = new XElement("GlobalVariables",
                existing.Elements().Where(item => !incomingNames.Contains(SharedVariables.Name(item))), incoming.Elements());
            SharedVariables.Attach(workspace, SharedVariables.Merge(existing, merged));
        }
        foreach (var section in Sections)
        {
            if (settings.Element(section) is { } value)
            {
                root.Elements(section).Remove();
                root.Add(new XElement(value));
            }
        }
        return removed;
    }

    private static XElement ConvertLegacy(XElement source)
    {
        var settings = new XElement("KetarinSettings");
        var dictionary = source.Name == "dictionary" ? source : source.Element("Settings")?.Element("dictionary");
        if (dictionary is not null)
        {
            var entries = dictionary.Elements("item").Select(item => (
                    Key: (string?)item.Element("key")?.Element("string"),
                    Value: (string?)item.Element("value")?.Element("string") ?? ""))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .GroupBy(pair => pair.Key!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
            LegacyWorkspaceImport.AddSettings(settings, entries);
        }
        if (source.Element("GlobalVariables") is { } globals)
        {
            var variables = new XElement("GlobalVariables");
            foreach (var variable in globals.Elements("Variable"))
            {
                if ((string?)variable.Attribute("Name") is not { Length: > 0 } name)
                    continue;
                var definition = new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                    new XElement("TextualContent", (string?)variable.Attribute("Content") ?? ""));
                variables.Add(new XElement("item", new XElement("key", new XElement("string", name)),
                    new XElement("value", definition)));
            }
            settings.Add(variables);
        }
        if (source.Element("CodeSnippets") is { } snippets)
            settings.Add(new XElement("Snippets", snippets.Elements("Snippet")
                .Where(snippet => !string.IsNullOrWhiteSpace((string?)snippet.Attribute("Name")))
                .Select(snippet => new XElement("Snippet", new XAttribute("Name", (string)snippet.Attribute("Name")!),
                    Guid.TryParse((string?)snippet.Attribute("Guid"), out var id) && id != Guid.Empty ? new XAttribute("Guid", id) : null,
                    new XAttribute("Type", LegacyWorkspaceImport.Shell((string?)snippet.Attribute("Type"))), snippet.Value))));
        if (source.Element("SetupLists") is { } lists)
            settings.Add(new XElement("InstallLists", lists.Elements("List")
                .Where(list => !string.IsNullOrWhiteSpace((string?)list.Attribute("Name")))
                .Select(list => new XElement("List", new XAttribute("Name", (string)list.Attribute("Name")!),
                    list.Elements("Applications").Elements("Application").Select(application =>
                        new XElement("Job", (string?)application.Attribute("Guid") ?? ""))))));
        return settings;
    }
}
