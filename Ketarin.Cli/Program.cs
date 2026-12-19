using System.Xml;
using System.Xml.Linq;

// Invoked only by OpenSSH for a password prompt, never for host-key approval.
if (Environment.GetEnvironmentVariable("KETARIN_SSH_ASKPASS_PASSWORD") is { } sshPassword)
{
    if (args.Length == 1 && args[0].TrimEnd().EndsWith("password:", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine(sshPassword);
        return 0;
    }
    return 1;
}

PowerShellRuntime.Use7 = CommandWorkspace.Preferences.UsePowerShell7;
JobVariables.CacheFetchedPages = CommandWorkspace.Preferences.CacheFetchedPages;

const string usage = """
    Legacy switches: /database=FILE /silent [/category=NAME] [/appname=PATTERN] [/log=FILE] [/run-hooks] [/force] [/notify]
                     /database=FILE /export=FILE | /import=FILE [/clear] | /update /appguid=GUID /PreviousLocation=FILE
                     /install=FILE-OR-URL [/exit]

    Usage:
      ketarin import-pad <pad.xml> <new-workspace.xml-or-db>
      ketarin import-legacy <legacy.db> <new-workspace.xml-or-db>
      ketarin import-globals <legacy.db> [...]
      ketarin refresh-template <backup.xml-or-db> <job-name-or-guid> <template.xml>
      ketarin fill-template <template.xml> <output.xml-or-db> [name=value ...]
      ketarin convert <input.xml-or-db> <output.xml-or-db> [--remap-drive D: E:]
      ketarin audit <backup.xml-or-db>
      ketarin version-max <version> <version> [...]
      ketarin save-install-list <backup.xml-or-db> <list-name> <job-name-or-guid> [...]
      ketarin setup-list <backup.xml-or-db> <list-name> [--execute [--update-first]]
      ketarin update-profile <backup.xml-or-db> [--category <category>] [--run-hooks]
      ketarin download-all <backup.xml> <output-folder> [--category <category>]
      ketarin resolve-all <backup.xml> [--category <category>]
      ketarin list <backup.xml> [--category <category>]
      ketarin variable <backup.xml> <job-name-or-guid> <variable-name>
      ketarin resolve <backup.xml> <job-name-or-guid>
      ketarin setup <backup.xml-or-db> <job-name-or-guid> <package-path> [--execute]
      ketarin preview-target <backup.xml-or-db> <job-name-or-guid>
      ketarin check <backup.xml> <job-name-or-guid> [installed-version [version-variable]]
      ketarin download <backup.xml> <job-name-or-guid> [output-file] [--run-hooks]
    """;

if (args.Length > 0 && (args[0].StartsWith('/') || LegacyCommand.IsLegacySwitch(args[0])))
{
    // In the Windows distribution, use the desktop host for its WebView2 and protected credentials.
    var desktop = Path.Combine(AppContext.BaseDirectory, "Ketarin.Desktop.exe");
    if (OperatingSystem.IsWindows() && File.Exists(desktop) && args.Any(LegacyCommand.IsOperation) && (Console.IsOutputRedirected || !args.Any(arg => arg.TrimStart('/', '-').StartsWith("install", StringComparison.OrdinalIgnoreCase))))
    {
        var start = new System.Diagnostics.ProcessStartInfo(desktop) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException("Could not start Ketarin.");
        ConsoleCancelEventHandler cancelChild = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += cancelChild;
        try
        {
            await Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()),
                child.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError()), child.WaitForExitAsync());
            return child.ExitCode;
        }
        finally { Console.CancelKeyPress -= cancelChild; }
    }
    return await LegacyCommand.RunAsync(args);
}

if (args is ["--help"] or [])
{
    Console.WriteLine(usage);
    return 0;
}

if (args is ["version-max", _, _, ..])
{
    try
    {
        var highest = args.Skip(1).Aggregate((left, right) => NumericVersion.Compare(left, right) >= 0 ? left : right);
        Console.WriteLine(highest);
        return 0;
    }
    catch (InvalidDataException error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}

if (args is not (["import-legacy", _, _] or ["import-pad", _, _] or ["import-globals", _, ..] or ["fill-template", _, _, ..] or ["convert", _, _] or ["convert", _, _, "--remap-drive", _, _] or ["save-install-list", _, _, _, ..] or ["setup-list", _, _] or ["setup-list", _, _, "--execute"] or ["setup-list", _, _, "--execute", "--update-first"] or ["update-profile", _] or ["update-profile", _, "--category", _] or ["update-profile", _, "--run-hooks"] or ["update-profile", _, "--category", _, "--run-hooks"] or ["download-all", _, _] or ["download-all", _, _, "--category", _] or ["audit", _] or ["resolve-all", _] or ["resolve-all", _, "--category", _] or ["list", _] or ["list", _, "--category", _] or ["variable", _, _, _] or ["resolve", _, _] or ["preview-target", _, _] or ["refresh-template", _, _, _] or ["setup", _, _, _] or ["setup", _, _, _, "--execute"] or ["download", _, _] or ["download", _, _, _] or ["download", _, _, _, "--run-hooks"] or ["check", _, _, .. { Length: <= 2 }]))
{
    Console.Error.WriteLine(usage);
    return 2;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, key) =>
{
    key.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancel;

try
{
    if (args[0] == "import-pad")
    {
        var destination = BackupFile.ValidateOutput(args[2], args[1]);
        if (File.Exists(destination))
            throw new InvalidDataException("Choose a new destination for the imported PAD job.");
        BackupFile.Save(new XDocument(new XElement("Jobs", PadImport.Read(args[1]))), destination);
        Console.WriteLine($"Saved {destination}");
        return 0;
    }

    if (args[0] == "import-legacy")
    {
        var destination = BackupFile.ValidateOutput(args[2], args[1]);
        if (File.Exists(destination))
            throw new InvalidDataException("Choose a new destination for the migrated jobs.");
        var imported = JobDatabase.ImportLegacyWorkspace(args[1]);
        BackupFile.Create(imported, destination);
        Console.WriteLine($"Migrated {imported.Root!.Elements("ApplicationJob").Count()} job(s).");
        return 0;
    }

    if (args[0] == "import-globals")
    {
        var count = JobDatabase.ImportLegacyGlobals(args.Skip(1), Console.WriteLine);
        Console.WriteLine($"Imported {count} shared variable(s).");
        return 0;
    }

    var document = BackupFile.Open(args[1]);
    if (args[0] == "fill-template")
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var argument in args.Skip(3))
        {
            var pair = argument.Split('=', 2);
            if (pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0]) || !values.TryAdd(pair[0], pair[1]))
                throw new InvalidDataException("Provide each template value once using name=value.");
        }

        if (!JobTemplate.Fill(document, request => request.DefaultValue, lookup: (job, variable) =>
                JobTemplate.ResolveValueAsync(job, variable, cancellation.Token, Console.WriteLine).GetAwaiter().GetResult(),
                providedValues: values))
            throw new InvalidDataException("A required template value is missing.");
        var destination = BackupFile.ValidateOutput(args[2], args[1]);
        if (File.Exists(destination))
            throw new InvalidDataException("Choose a new destination for the filled template.");
        BackupFile.Save(document, destination);
        Console.WriteLine($"Saved {destination}");
        return 0;
    }

    if (args[0] == "convert")
    {
        var destination = BackupFile.ValidateOutput(args[2], args[1]);
        if (!JobDatabase.IsDatabase(destination) && !Path.GetExtension(destination).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an .xml or .db destination.");
        if (File.Exists(destination))
            throw new InvalidDataException("Choose a new destination file.");
        if (args.Length == 6)
        {
            var from = args[4];
            var to = args[5];
            if (from.Length != 2 || to.Length != 2 || from[1] != ':' || to[1] != ':'
                || !char.IsAsciiLetter(from[0]) || !char.IsAsciiLetter(to[0]))
                throw new InvalidDataException("Drive mappings must look like D: E:.");

            var changed = 0;
            foreach (var path in document.Root!.Elements("ApplicationJob").Elements()
                .Where(element => element.Name.LocalName is "TargetPath" or "PreviousLocation"))
            {
                var value = path.Value;
                if (value.Length > 2 && (value[2] is '\\' or '/')
                    && value.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                {
                    path.Value = to + value[2..];
                    changed++;
                }
            }

            Console.WriteLine($"Remapped {changed} download path fields.");
        }

        BackupFile.Create(document, destination);
        Console.WriteLine($"Saved {destination}");
        return 0;
    }

    var jobs = document.Root!.Elements("ApplicationJob").ToArray();
    if (jobs.Length == 0 && args[0] != "update-profile")
        throw new InvalidDataException("No ApplicationJob entries found in the XML.");

    if (args[0] == "audit")
        return BackupAudit.Run(jobs);

    if (args[0] == "save-install-list")
    {
        var selected = args.Skip(3).Select(selector =>
        {
            var byGuid = Guid.TryParse(selector, out var id);
            var matched = jobs.Where(job => byGuid
                ? Guid.TryParse((string?)job.Attribute("Guid"), out var jobId) && id == jobId
                : string.Equals((string?)job.Element("Name"), selector, StringComparison.OrdinalIgnoreCase)).ToArray();
            return matched.Length == 1 ? matched[0]
                : throw new InvalidDataException($"Expected exactly one job matching '{selector}'.");
        }).ToArray();
        InstallLists.Save(document, args[2], selected);
        BackupFile.Save(document, args[1]);
        Console.WriteLine($"Saved install list '{args[2]}'.");
        return 0;
    }

    if (args[0] == "setup-list")
    {
        var listedJobs = JobDependencies.Order(InstallLists.Resolve(document, args[2]), job => job);
        var successful = new HashSet<Guid>();
        if (args.Length == 5)
        {
            var setupFailed = false;
            var installable = listedJobs.Where(job => job.Element("SetupInstructions")?.Element("SetupInstruction") is not null);
            await BackupFile.SaveChangesAsync(document, args[1], () => BatchDownload.RunAsync(installable, null, args[1], false,
                cancellation.Token, Console.WriteLine, (job, result, output) =>
                {
                    if (output is not null && File.Exists(output))
                        BackupFile.RememberDownloadedFile(job, output);
                    Console.WriteLine($"{(string?)job.Element("Name")}: {result}");
                }, updateCheckOnlyJobs: true, afterJob: async (job, outcome) =>
                {
                    try
                    {
                        if (JobDependencies.Unsatisfied(job, successful) is { } blocked) throw new InvalidDataException(blocked);
                        if (outcome == BatchJobOutcome.Failed && JobDependencies.MustSkipAfterDownloadFailure(job, JobDependencies.RequiredBy(listedJobs)))
                            throw new InvalidDataException("Setup skipped because the download failed.");
                        var plan = await SetupPlan.BuildAsync(job, null, cancellation.Token, Console.WriteLine, resolveAtExecution: true);
                        await SetupPlan.ExecuteAsync(plan, cancellation.Token, Console.WriteLine);
                        if (JobDependencies.Id(job) is { } id) successful.Add(id);
                    }
                    catch (Exception error) when (!cancellation.IsCancellationRequested && error is
                        (IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
                        or ArgumentException or System.ComponentModel.Win32Exception))
                    {
                        setupFailed = true;
                        Console.Error.WriteLine($"{(string?)job.Element("Name")}: Setup failed: {error.Message}");
                    }
                }, includeDisabled: true));
            return setupFailed ? 1 : 0;
        }
        var plans = new List<(XElement Job, IReadOnlyList<SetupStep> Plan)>();
        foreach (var listedJob in listedJobs)
        {
            Console.WriteLine((string?)listedJob.Element("Name"));
            var plan = await SetupPlan.BuildAsync(listedJob, null, cancellation.Token, Console.WriteLine, resolveAtExecution: args.Length >= 4);
            plans.Add((listedJob, plan));
            for (var index = 0; index < plan.Count; index++)
                Console.WriteLine($"{index + 1}. {plan[index].Description}");
        }
        if (args.Length >= 4)
        {
            await BackupFile.SaveChangesAsync(document, args[1], async () =>
            {
                foreach (var (listedJob, plan) in plans)
                {
                    if (JobDependencies.Unsatisfied(listedJob, successful) is { } blocked) throw new InvalidDataException(blocked);
                    await SetupPlan.ExecuteAsync(plan, cancellation.Token, Console.WriteLine);
                    if (JobDependencies.Id(listedJob) is { } id) successful.Add(id);
                }
            });
        }
        return 0;
    }

    if (args[0] == "update-profile")
    {
        var selected = FilterCategory(jobs, args.Length >= 4 && args[2] == "--category" ? args[3] : null);
        var failed = await BackupFile.SaveChangesAsync(document, args[1], () => BatchDownload.RunAsync(selected, null, args[1], args[^1] == "--run-hooks",
            cancellation.Token, Console.WriteLine, (job, result, output) =>
            {
                if (output is not null && File.Exists(output))
                    BackupFile.RememberDownloadedFile(job, output);
                Console.WriteLine($"{(string?)job.Element("Name")}: {result}");
            }, workspace: document));
        return failed == 0 ? 0 : 1;
    }

    if (args[0] == "download-all")
    {
        var selected = FilterCategory(jobs, args.Length == 5 ? args[4] : null);
        var failed = await BackupFile.SaveChangesAsync(document, args[1], () => BatchDownload.RunAsync(selected, Path.GetFullPath(args[2]), args[1], false,
            cancellation.Token, Console.WriteLine, (job, result, _) =>
                Console.WriteLine($"{(string?)job.Element("Name")}: {result}")));
        return failed == 0 ? 0 : 1;
    }

    if (args[0] == "resolve-all")
    {
        var filteredJobs = FilterCategory(jobs, args.Length == 4 ? args[3] : null);
        return await ResolveBatchAsync(filteredJobs, cancellation.Token);
    }

    if (args[0] == "list")
    {
        var category = args.Length == 4 ? args[3] : null;
        var listedJobs = FilterCategory(jobs, category);
        foreach (var listedJob in listedJobs)
        {
            var name = (string?)listedJob.Element("Name") ?? "(unnamed)";
            var source = (string?)listedJob.Element("SourceType") ?? "(unspecified)";
            var id = (string?)listedJob.Attribute("Guid");
            Console.WriteLine(id is null ? $"{name} [{source}]" : $"{name} [{source}] {id}");
        }

        Console.WriteLine($"{listedJobs.Length} job(s)");
        return 0;
    }

    var byId = Guid.TryParse(args[2], out var idFilter);
    var matches = jobs.Where(job => byId
        ? Guid.TryParse((string?)job.Attribute("Guid"), out var jobId) && jobId == idFilter
        :
        string.Equals((string?)job.Element("Name"), args[2], StringComparison.OrdinalIgnoreCase))
        .ToArray();
    if (matches.Length != 1)
        throw new InvalidDataException($"Expected one job matching '{args[2]}', found {matches.Length}.");

    var job = matches[0];
    if (args[0] == "refresh-template")
    {
        JobTemplate.Refresh(job, BackupFile.Open(args[3]));
        BackupFile.Save(document, args[1]);
        Console.WriteLine("Job refreshed from its template.");
        return 0;
    }
    if (args[0] == "setup")
    {
        if (args.Length == 5 && JobDependencies.Read(job).Length > 0)
            throw new InvalidDataException("This job has install dependencies. Use a setup list containing the prerequisite jobs.");
        var plan = await SetupPlan.BuildAsync(job, args[3], cancellation.Token, Console.WriteLine, resolveAtExecution: args.Length == 5);
        for (var index = 0; index < plan.Count; index++)
            Console.WriteLine($"{index + 1}. {plan[index].Description}");
        if (args.Length == 5)
        {
            await BackupFile.SaveChangesAsync(document, args[1],
                () => SetupPlan.ExecuteAsync(plan, cancellation.Token, Console.WriteLine));
        }
        return 0;
    }

    if (args[0] == "preview-target")
    {
        Console.WriteLine(await TargetPathPreview.ResolveAsync(job, args[1], cancellation.Token, Console.WriteLine));
        return 0;
    }

    if (args[0] == "variable")
    {
        var value = await JobVariables.ResolveJobValueAsync(job, args[3], cancellation.Token);
        Console.WriteLine(value);
        return 0;
    }

    if (args[0] == "check")
    {
        await BackupFile.SaveChangesAsync(document, args[1], () => JobHealth.TrackAsync(job, async () =>
        {
            var current = args.Length >= 4 ? args[3] : (string?)job.Attribute(BackupFile.CurrentVersionAttribute);
            if (string.IsNullOrWhiteSpace(current))
            {
                var (comparison, message) = await FileUpdateCheck.CheckAsync(job, cancellation.Token, Console.WriteLine);
                Console.WriteLine(message);
                return comparison;
            }
            var variable = args.Length == 5 ? args[4] : "version";
            var (result, available) = await FileUpdateCheck.CompareVersionAsync(job, variable, current, cancellation.Token);
            var status = result switch
            {
                > 0 => "Update available",
                < 0 => "Installed version is newer",
                _ => "Up to date",
            };
            Console.WriteLine($"{status}. Installed {current}, available {available.Trim()}.");
            return (int?)result;
        }, comparison => comparison is not null, cancellation.Token));
        return 0;
    }

    if (args[0] == "resolve")
    {
        var uri = await JobVariables.ResolveJobDownloadAsync(job, cancellation.Token);
        Console.WriteLine($"Resolved download URL: {uri.GetLeftPart(UriPartial.Path)}");
        return 0;
    }

    if (!BackupFile.IsEnabled(job))
        throw new InvalidDataException("This job is disabled. Enable it in the backup before downloading.");

    if (bool.TryParse((string?)job.Element("CheckForUpdatesOnly"), out var checkOnly) && checkOnly)
        throw new InvalidDataException("This job is marked check-only. Use check to compare versions or resolve to inspect its download URL.");

    var runHooks = args.Length >= 4 && args[^1] == "--run-hooks";
    if (args.Length - (runHooks ? 1 : 0) == 4)
    {
        var output = BackupFile.ValidateOutput(args[3], args[1]);
        await BackupFile.SaveChangesAsync(document, args[1], () => DirectDownload.RunAsync(job, output, runHooks, cancellation.Token));
    }
    else
    {
        await BackupFile.SaveChangesAsync(document, args[1], () => JobHealth.TrackAsync(job, async () =>
        {
            var plan = await TargetPathPreview.PlanAsync(job, args[1], cancellation.Token, Console.WriteLine);
            var saved = await DirectDownload.RunAsync(job, plan.Output, runHooks, cancellation.Token, resolvedUrl: plan.Url,
                requireOwnership: true, cookies: plan.Cookies, rememberCommittedFile: true, plannedMetadata: plan.Metadata, mirrorIndex: plan.MirrorIndex);
            if (saved != DownloadResult.Skipped)
                BackupFile.RememberDownloadedFile(job, plan.Output);
            return saved;
        }, result => result != DownloadResult.Skipped, cancellation.Token));
    }
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Canceled.");
    return 130;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException
    or InvalidDataException or System.ComponentModel.Win32Exception or HttpRequestException or OperationCanceledException or ArgumentException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

finally
{
    Console.CancelKeyPress -= cancel;
}
static XElement[] FilterCategory(XElement[] jobs, string? category) => category is null ? jobs :
    jobs.Where(job => string.Equals((string?)job.Element("Category"), category, StringComparison.OrdinalIgnoreCase))
        .ToArray();

static async Task<int> ResolveBatchAsync(XElement[] jobs, CancellationToken cancellationToken)
{
    var resolved = 0;
    var failed = 0;
    var skipped = 0;
    foreach (var job in jobs)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = (string?)job.Element("Name") ?? "(unnamed)";
        if (!BackupFile.IsEnabled(job))
        {
            Console.WriteLine($"{name}: skipped (disabled).");
            skipped++;
            continue;
        }

        try
        {
            var uri = await JobVariables.ResolveJobDownloadAsync(job, cancellationToken);
            Console.WriteLine($"{name}: {uri.GetLeftPart(UriPartial.Path)}");
            resolved++;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or HttpRequestException or OperationCanceledException)
        {
            Console.Error.WriteLine($"{name}: {error.Message}");
            failed++;
        }
    }

    Console.WriteLine($"Resolved {resolved}, failed {failed}, skipped {skipped}.");
    return failed == 0 ? 0 : 1;
}






