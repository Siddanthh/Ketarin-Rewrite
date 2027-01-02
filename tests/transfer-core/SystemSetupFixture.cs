using System.Xml.Linq;

internal static class SystemSetupFixture
{
    internal static async Task Run()
    {
        var services = SystemSetup.Match(false, "VendorUpdater*", ["vendorupdater2", "VendorUpdater1", "Other", "VENDORUPDATER2"]);
        string[] tasks = [@"\Vendor\Update1", @"\Vendor\Child\Update2", @"\Update3", @"\Vendor\Updater10"];
        if (!services.SequenceEqual(["VendorUpdater1", "vendorupdater2"]) ||
            !SystemSetup.Match(true, @"\Vendor\Update?", tasks).SequenceEqual([tasks[0]]) ||
            !SystemSetup.Match(true, @"\Update?", tasks).SequenceEqual([tasks[2]]) ||
            SystemSetup.Match(true, "update?", tasks).Length != 3 || SystemSetup.Match(false, "Missing*", services).Length != 0)
            throw new Exception("Service or scheduled task matching was too broad or missed a target.");

        var calls = new List<string>();
        Task Record(string name, string operation) { calls.Add(name + ":" + operation); return Task.CompletedTask; }
        await SystemSetup.ApplyAsync(false, services, "Stop and disable", default, Record);
        await SystemSetup.ApplyAsync(true, [tasks[0]], "Enable and start", default, Record);
        await SystemSetup.ApplyAsync(true, [tasks[2]], "Stop and disable", default, Record);
        await SystemSetup.ApplyAsync(false, ["Svc"], "Automatic (delayed) and start", default, Record);
        if (!calls.SequenceEqual(["VendorUpdater1:Stop", "VendorUpdater1:Disabled", "vendorupdater2:Stop", "vendorupdater2:Disabled",
            tasks[0] + ":Enable", tasks[0] + ":Start", tasks[2] + ":Stop", tasks[2] + ":Disable", "Svc:Automatic (delayed)", "Svc:Start"]))
            throw new Exception("Unexpected action order.");
        calls.Clear();
        using var stop = new CancellationTokenSource();
        try
        {
            await SystemSetup.ApplyAsync(false, services, "Stop and disable", stop.Token,
                (name, operation) => { stop.Cancel(); return Record(name, operation); });
            throw new Exception("Ignored cancellation.");
        }
        catch (OperationCanceledException) when (calls.Count == 1) { }

        var file = Path.GetTempFileName();
        try
        {
            foreach (var task in new[] { true, false })
            {
                var item = new XElement("SetupInstruction", new XAttribute(SetupPlan.InstructionType,
                    task ? "ScheduledTaskInstruction" : "WindowsServiceInstruction"),
                    new XElement(task ? "TaskName" : "ServiceName", "Vendor*"), new XElement("Action", "Stop and disable"));
                var job = new XElement("ApplicationJob", new XElement("SetupInstructions", item));
                async Task Build() => await SetupPlan.BuildAsync(job, file, default, _ => { });
                try { await Build(); throw new Exception("Wildcard enabled by default."); }
                catch (InvalidDataException error) when (error.Message.Contains("wildcards")) { }
                item.SetElementValue("UseWildcards", true);
                await Build();
                item.SetElementValue(task ? "TaskName" : "ServiceName", "*");
                try { await Build(); throw new Exception("Unrestricted wildcard accepted."); }
                catch (InvalidDataException error) when (error.Message.Contains("narrow")) { }

                // Read-only smoke test on the Windows runner. Never execute the plan.
                if (OperatingSystem.IsWindows())
                    await SystemSetup.PreviewAsync(task, "KetarinFixtureNonexistent*", default);
            }
        }
        finally { File.Delete(file); }
        Console.WriteLine("PASS: service and task patterns, opt-in, combined action order and cancellation.");
    }
}
