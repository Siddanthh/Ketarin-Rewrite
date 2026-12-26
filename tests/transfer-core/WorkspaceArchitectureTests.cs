#nullable enable
using System.Xml.Linq;

internal static class WorkspaceArchitectureTests
{
    internal static async Task VerifyLegacyCleanup(string legacyDb)
    {
        var folder = Directory.CreateTempSubdirectory("ketarin-legacy-cleanup-").FullName;
        try
        {
            var previous = Path.Combine(folder, "old.bin");
            var output = Path.Combine(folder, "new.bin");
            var owner = Guid.NewGuid();
            var job = new XElement("ApplicationJob", new XAttribute("Guid", owner),
                new XElement("PreviousLocation", output), new XElement("DeletePreviousFile", true));
            var doc = new XDocument(new XElement("Jobs", job));
            File.WriteAllText(output, "new");
            File.WriteAllText(previous, "legacy");
            var cleanup = typeof(DirectDownload).GetMethod("CleanPreviousAsync",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var messages = new List<string>();
            async Task Clean(params string[] profiles)
            {
                doc.RemoveAnnotations<DirectDownload.OtherProfileFiles>();
                doc.AddAnnotation(new DirectDownload.OtherProfileFiles(profiles));
                await (Task)cleanup.Invoke(null, [job, previous, owner, output, CancellationToken.None, (Action<string>)messages.Add, null])!;
            }
            await Clean(legacyDb);
            if (File.Exists(previous)) throw new Exception("Inactive legacy DB prevented deleting a previous download.");
            File.WriteAllText(previous, "legacy");
            var active = Path.Combine(folder, "active.db");
            JobDatabase.Create(new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
                new XElement("PreviousLocation", previous)))), active);
            await Clean(legacyDb, active);
            if (!File.Exists(previous) || !messages.Any(message => message.Contains("active.db")))
                throw new Exception("Cleanup did not protect another rewrite profile's file or explain why.");
            Console.WriteLine("PASS: legacy source database does not block cleanup, active rewrite profile ownership still does.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    internal static void VerifySettingsInheritance()
    {
        var root = new XElement("Jobs", new XElement("DownloadSettings", new XElement("RetryCount", 7)),
            new XElement("GlobalHooks"));
        var doc = new XDocument(root);
        var defaults = new XElement("WorkspaceSettings", new XElement("DownloadSettings",
            new XElement("RetryCount", 2), new XElement("ThreadCount", 3)), new XElement("GlobalHooks", new XElement("ExecuteCommand", "echo example")));
        WorkspaceDefaults.Attach(doc, defaults);
        WorkspaceDefaults.SetIndividualOverrides(root);
        var effective = WorkspaceDefaults.Section(root, "DownloadSettings")!;
        if ((int?)effective.Element("RetryCount") != 7 || (int?)effective.Element("ThreadCount") != 3
            || WorkspaceDefaults.Section(root, "GlobalHooks")!.HasElements)
            throw new Exception("Independent field and empty-collection overrides failed.");
        defaults.Element("DownloadSettings")!.SetElementValue("ThreadCount", 5);
        root.Element("DownloadSettings")!.Element("RetryCount")!.Remove();
        effective = WorkspaceDefaults.Section(root, "DownloadSettings")!;
        if ((int?)effective.Element("RetryCount") != 2 || (int?)effective.Element("ThreadCount") != 5)
            throw new Exception("Reset field did not follow global values.");
        root.Element("GlobalHooks")!.Remove();
        if (!WorkspaceDefaults.Section(root, "GlobalHooks")!.HasElements)
            throw new Exception("Reset command collection did not inherit.");
        Console.WriteLine("PASS: individual field inheritance, reset, global changes and empty collection override.");
    }

    internal static void Run()
    {
        VerifySettingsInheritance();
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
