using System.Xml.Linq;

internal static class WorkspaceAuditTests
{
    internal static void Run()
    {
        static XElement Job(string target) => new("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
            new XElement("TargetPath", target), new XElement("InstallDependencies"));
        static void Require(XElement job, XElement other) =>
            job.Element("InstallDependencies")!.Add(new XElement("Job", JobDependencies.Id(other)));
        var a = Job(@"D:\Files\app.exe");
        var b = Job("c:/files/APP.exe");
        var c = Job(@"C:\Files\{appname}.exe");
        var disabled = Job(@"C:\Files\app.exe");
        disabled.Add(new XElement("Enabled", false));
        Require(a, b);
        Require(b, a);
        Require(c, a);
        Require(c, disabled);
        Require(disabled, Job(""));
        var profile = new XElement("Jobs", a, b, c, disabled,
            new XElement("DriveMappings", new XElement("Map", new XAttribute("From", "D"), new XAttribute("To", "C"))));
        var before = new XElement(profile);
        var results = WorkspaceAudit.Inspect([a, b, c, disabled]).ToArray();
        if (results.Length != 4 || results.Any(f => f.Job != a && f.Job != b) ||
            results.Count(f => f.Field == "TargetPath") != 2 || !XNode.DeepEquals(profile, before))
            throw new Exception("Mapped conflicts and setup cycles must be scoped and read-only.");
        b.Element("InstallDependencies")!.RemoveNodes();
        b.SetElementValue("CheckForUpdatesOnly", true);
        static XElement Step(string file) => new("SetupInstruction", new XAttribute(SetupPlan.InstructionType, "StartProcessInstruction"),
            new XElement("FileName", file));
        var off = Step("");
        off.Add(new XElement("Enabled", false));
        var steps = new XElement("SetupInstructions", off, Step("tool"), Step("{file}"), Step(@"..\bin\tool.exe"));
        c.Add(steps);
        if (WorkspaceAudit.Inspect([a, b, c, disabled]).Any()) throw new Exception("Valid setup was flagged.");
        var tools = Job("relative");
        tools.Add(new XElement("SetupInstructions", Step(@"Z:\private\tool.exe"), Step(@"\\server\share\tool.exe"),
            Step(@"D:\{version}\tool.exe"), Step(@"D:\bad?.exe")));
        var checks = WorkspaceAudit.Inspect([tools]).ToArray();
        if (checks.Length != 2 || checks[0].Severity != AuditSeverity.Info || checks[1].Severity != AuditSeverity.Error ||
            checks.Any(f => f.ToString().Contains("private"))) throw new Exception("Unsafe tool diagnosis.");
        steps.Add(Step(""));
        Require(c, Job(""));
        c.SetElementValue("TargetPath", @"C:\bad?.exe");
        var log = new List<string>();
        BackupAudit.Run([a, b, c, disabled], log.Add);
        foreach (var expected in new[] { "Required setup job", "SetupInstructions / 5 / FileName", "Invalid Windows path" })
            if (!log.Any(line => line.Contains(expected))) throw new Exception("Missing audit finding: " + expected);
    }
}
