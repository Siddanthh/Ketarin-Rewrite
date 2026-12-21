using System.Xml.Linq;

internal static class JobConversion
{
    internal sealed record Change(XElement Job, XElement? Step, XElement Before, XElement After, string Summary)
    {
        internal bool IsSource => Step is null;
        internal void Apply()
        {
            if (Step is not null)
            {
                if (Step.Parent is null || !XNode.DeepEquals(Step, Before)) throw new InvalidDataException("The setup instruction changed since preview.");
                Step.ReplaceWith(new XElement(After));
                return;
            }
            if (BackupFile.SourceType(Job) != "FixedUrl" || !XNode.DeepEquals(Before, SourceSnapshot(Job)))
                throw new InvalidDataException("The download source changed since preview.");
            Job.SetElementValue("SourceType", After.Name.LocalName);
            Job.Element(After.Name)?.Remove();
            Job.Add(new XElement(After));
            Job.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion")?.Remove();
        }
    }

    private static XElement SourceSnapshot(XElement job) => new("FixedUrl",
        job.Element("FixedDownloadUrl"), job.Element("Variables"));

    internal static IEnumerable<Change> Find(XElement job)
    {
        if (DownloadSourceConversion.Convert(job) is { } source)
            yield return new(job, null, SourceSnapshot(job), source, "Download source: " + source.Name.LocalName);
        foreach (var step in job.Element("SetupInstructions")?.Elements("SetupInstruction") ?? [])
            if (SetupScriptConversion.Convert(step) is { } replacement)
            {
                foreach (var metadata in step.Elements().Where(field => field.Name.LocalName is "Description" or "Enabled"))
                    replacement.Add(new XElement(metadata));
                yield return new(job, step, new XElement(step), replacement, "Setup: " + ((string?)replacement.Attribute(SetupPlan.InstructionType) ?? "").Replace("Instruction", ""));
            }
    }

}


