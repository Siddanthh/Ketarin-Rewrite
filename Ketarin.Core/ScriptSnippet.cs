using System.Data;
using System.Xml;
using System.Xml.Linq;

namespace Ketarin;

internal sealed class Snippet
{
    private static XElement? snapshot;

    public Guid Guid { get; set; }
    public string Name { get; set; } = "";
    public ScriptType Type { get; set; }
    public string Text { get; set; } = "";

    internal static void SetScriptWorkspace(XElement workspace) =>
        snapshot = workspace.Element("Snippets") is { } snippets ? new XElement(snippets) : new XElement("Snippets");

    private static Guid? Id(XElement entry) => System.Guid.TryParse((string?)entry.Attribute("Guid"), out var id)
        && id != System.Guid.Empty ? id : null;

    private static bool SameName(XElement entry, string name, string type) =>
        (string?)entry.Attribute("Name") == name && (string?)entry.Attribute("Type") == type;

    public void Save()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        var entries = snapshot ?? throw new InvalidOperationException("No script workspace context.");
        var findByName = Guid == System.Guid.Empty;
        var previous = entries.Elements("Snippet").FirstOrDefault(entry =>
            findByName ? SameName(entry, Name, Type.ToString()) : Id(entry) == Guid);
        if (findByName)
            Guid = previous is null ? System.Guid.NewGuid() : Id(previous) ?? System.Guid.NewGuid();
        var saved = new XElement("Snippet", new XAttribute("Guid", Guid), new XAttribute("Name", Name),
            new XAttribute("Type", Type), Text);
        if (previous is null)
            entries.Add(new XElement(saved));
        else
            previous.ReplaceWith(new XElement(saved));
        saved.SetAttributeValue("MatchName", findByName);
        Stage(saved);
    }

    internal void Delete()
    {
        if (Guid == System.Guid.Empty)
            return;
        snapshot?.Elements("Snippet").Where(entry => Id(entry) == Guid).Remove();
        Stage(new XElement("Delete", new XAttribute("Guid", Guid)));
    }

    internal void Hydrate(IDataReader reader)
    {
        Name = reader["Name"] as string ?? "";
        Type = Enum.Parse<ScriptType>(LegacyWorkspaceImport.Shell(reader["Type"] as string));
        Text = reader["Text"] as string ?? "";
        Guid = System.Guid.Parse(Convert.ToString(reader["SnippetGuid"])!);
    }

    private static void Stage(XElement operation)
    {
        var path = ApplicationJob.ScriptResultPath() + ".snippets";
        var changes = File.Exists(path) ? ReadChanges(path) : new XElement("SnippetChanges");
        changes.Add(operation);
        BackupFile.SaveXml(new XDocument(changes), path);
    }

    internal static bool Apply(string result, XDocument workspace)
    {
        var path = result + ".snippets";
        if (!File.Exists(path))
            return false;
        var root = workspace.Root!;
        var section = new XElement("Snippets", root.Element("Snippets")?.Elements());
        foreach (var change in ReadChanges(path).Elements())
        {
            if (Id(change) is not { } id)
                throw new InvalidDataException("Saved snippet change has no valid identifier.");
            var previous = section.Elements("Snippet").FirstOrDefault(entry => Id(entry) == id);
            if (change.Name == "Delete")
            {
                previous?.Remove();
                continue;
            }
            var saved = new XElement(change);
            var matchName = (bool?)saved.Attribute("MatchName") == true;
            saved.Attribute("MatchName")?.Remove();
            if (previous is null && matchName)
                previous = section.Elements("Snippet").FirstOrDefault(entry =>
                    SameName(entry, (string)saved.Attribute("Name")!, (string)saved.Attribute("Type")!));
            if (previous is null)
                section.Add(saved);
            else
                previous.ReplaceWith(saved);
        }
        root.SetElementValue("Snippets", null);
        root.Add(section);
        return true;
    }

    private static XElement ReadChanges(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var changes = XElement.Load(reader);
        if (changes.Name != "SnippetChanges" || changes.Elements().Any(change =>
            change.Name != "Delete" && (change.Name != "Snippet" || change.Attribute("Name") is null || change.Attribute("Type") is null)))
            throw new InvalidDataException("Invalid saved snippet changes.");
        return changes;
    }
}
