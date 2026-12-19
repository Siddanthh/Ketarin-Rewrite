#nullable enable
using System.Xml.Linq;

internal static class WorkspaceArchitectureTests
{
    internal static void Run()
    {
        var original = XElement.Parse("<ApplicationJob Guid='same' cached='old' remove='yes'><Name>Before</Name><PreviousLocation>old.zip</PreviousLocation><Notes>remove</Notes><Tag>a</Tag><Tag>b</Tag></ApplicationJob>");
        var live = new XElement(original);
        live.SetElementValue("PreviousLocation", "new.zip");
        live.SetElementValue("Name", "Changed by hook");
        live.SetAttributeValue("cached", "new");
        live.Add(new XElement("JobHealth", "current"));
        var draft = new XElement(original);
        draft.SetElementValue("Name", "User edit");
        draft.Element("Notes")!.Remove();
        draft.Attribute("remove")!.Remove();
        draft.Elements("Tag").Remove();
        draft.Add(new XElement("Tag", "updated"), new XElement("Tag", "second"));
        var merged = JobDraftMerge.Merge(original, live, draft);
        if ((string?)merged.Element("Name") != "User edit" || (string?)merged.Element("PreviousLocation") != "new.zip"
            || (string?)merged.Attribute("cached") != "new" || merged.Attribute("remove") is not null
            || merged.Element("Notes") is not null || (string?)merged.Element("JobHealth") != "current"
            || !merged.Elements("Tag").Select(e => e.Value).SequenceEqual(new[] { "updated", "second" }))
            throw new Exception("Job draft merge lost live or edited fields.");
        if ((string?)live.Element("Name") != "Changed by hook" || (string?)original.Element("Name") != "Before"
            || !XNode.DeepEquals(JobDraftMerge.Merge(original, original, draft), draft))
            throw new Exception("Job draft merge mutated an input or failed the unchanged-live case.");

        var first = new XDocument(new XElement("Jobs", new XElement(original)));
        var second = new XDocument(first);
        var firstChanges = new WorkspaceChangeTracker();
        var secondChanges = new WorkspaceChangeTracker();
        firstChanges.Begin(first);
        secondChanges.Begin(second);
        try
        {
            if (firstChanges.Checkpoint(first) || secondChanges.Checkpoint(second)) throw new Exception("Initial checkpoint not clean.");
            var name = first.Root!.Element("ApplicationJob")!.Element("Name")!;
            name.Value = "Temporary"; name.Value = "Before";
            if (firstChanges.Checkpoint(first)) throw new Exception("Reverted edit marked changed.");
            name.Value = "Saved";
            if (!firstChanges.Checkpoint(first) || firstChanges.Checkpoint(first) || secondChanges.Checkpoint(second))
                throw new Exception("Checkpoint missed an edit, repeated it or affected another profile.");
        }
        finally { firstChanges.End(); secondChanges.End(); }
        firstChanges.Begin(second);
        try
        {
            if (firstChanges.Checkpoint(second)) throw new Exception("New operation reused previous snapshot.");
            second.Root!.Add(new XElement("ApplicationJob", new XElement("Name", "New")));
            if (!firstChanges.Checkpoint(second)) throw new Exception("New operation missed a change.");
        }
        finally { firstChanges.End(); }

        var folder = Directory.CreateTempSubdirectory("ketarin-xml-ownership-").FullName;
        try
        {
            var a = Path.Combine(folder, "first.xml");
            var b = Path.Combine(folder, "second.xml");
            first.Save(a); second.Save(b);
            var loaded = XmlProfileSnapshot.Open(a);
            // Simulate opening another XML and canceling before switching to its document.
            var canceled = XmlProfileSnapshot.Open(b);
            if (!XmlProfileSnapshot.Matches(loaded, a) || !XmlProfileSnapshot.Matches(canceled, b)
                || XmlProfileSnapshot.HasSnapshot(new XDocument(loaded))) throw new Exception("Snapshot is not tied to its loaded document.");
            File.AppendAllText(a, "\n");
            if (XmlProfileSnapshot.Matches(loaded, a) || !XmlProfileSnapshot.Matches(canceled, b))
                throw new Exception("External XML edit not isolated/detected.");
            BackupFile.Save(loaded, a);
            XmlProfileSnapshot.RememberSaved(loaded, a);
            if (!XmlProfileSnapshot.Matches(loaded, a)) throw new Exception("Saved XML snapshot did not refresh.");
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine("PASS: independent workspace tracking, live/draft merge, and document-owned XML fingerprints.");
    }
}
