using System.Diagnostics;
using System.Xml.Linq;

internal sealed record SetupStep(string Description, Func<CancellationToken, Action<string>, Task> Execute);

internal static class SetupPlan
{
    internal static readonly XName InstructionType =
        XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
    internal const string DefaultCopySource = "{file}";

    // Legacy XML booleans also allow 0 and 1. Missing or unknown values still wait.
    internal static bool ShouldWaitForExit(string? value) =>
        value?.Trim() != "0" && (!bool.TryParse(value, out var wait) || wait);

    internal static bool IsEnabled(XElement step) => (bool?)step.Element("Enabled") != false;
    internal static bool HasEnabled(XElement job) => job.Element("SetupInstructions")?.Elements("SetupInstruction").Any(IsEnabled) == true;

    internal static async Task<IReadOnlyList<SetupStep>> BuildAsync(
        XElement job, string? packageOverride, CancellationToken token, Action<string> log, string? startupPath = null,
        XElement? instruction = null, bool resolveAtExecution = false, bool skipFirst = false)
    {
        var steps = instruction is null
            ? job.Element("SetupInstructions")?.Elements("SetupInstruction").Skip(skipFirst ? 1 : 0).Where(IsEnabled).ToArray() ?? []
            : [instruction];
        if (steps.Length == 0)
            throw new InvalidDataException("The job has no setup instructions.");

        var versions = DownloadVersions.Available(job);
        var package = packageOverride ?? versions.FirstOrDefault()?.Path ?? BackupFile.PreviousPath(job);
        if (string.IsNullOrWhiteSpace(package))
            throw new InvalidDataException("Choose a setup package or update the job's previous location.");
        package = Path.GetFullPath(package, startupPath ?? AppContext.BaseDirectory);
        if (!File.Exists(package))
            throw new FileNotFoundException("Setup package is missing.", package);

        if (versions.FirstOrDefault(version => DownloadVersions.SamePath(version.Path, package)) is { } selected
            && (DownloadVersions.Enabled(job) || DownloadVersions.RollbackActive(job) || selected.Pinned || !DownloadVersions.SamePath(BackupFile.PreviousPath(job), package)))
        {
            if (selected.Hash is { } hash && !string.Equals(hash, await DirectDownload.HashFileAsync(package, token), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The selected saved package has changed since it was downloaded.");
            if (selected.Entry?.Element("Values") is not null || selected.Entry is not null && (DownloadVersions.RollbackActive(job) || !DownloadVersions.SamePath(BackupFile.PreviousPath(job), package)))
                job = DownloadVersions.InstallContext(job, selected);
        }

        if (resolveAtExecution)
        {
            return steps.Select(item => new SetupStep((string?)item.Element("Description") is { Length: > 0 } label ? label + ": " + Describe(item) : Describe(item), async (cancel, writeLog) =>
            {
                var resolved = await BuildResolvedAsync(job, package, [item], cancel, writeLog, startupPath);
                writeLog(resolved[0].Description);
                await resolved[0].Execute(cancel, writeLog);
            })).ToArray();
        }

        return await BuildResolvedAsync(job, package, steps, token, log, startupPath);
    }

    private static async Task<IReadOnlyList<SetupStep>> BuildResolvedAsync(XElement job, string package,
        IReadOnlyList<XElement> steps, CancellationToken token, Action<string> log, string? startupPath)
    {
        var folder = Path.GetDirectoryName(package)!;
        using var client = JobVariables.CreateClient(job);
        var variables = new JobVariables(client, job, log, startupPath: startupPath);
        variables.SetSetupFile(package);

        async Task<string> Expand(XElement item, string field, string fallback = "") =>
            Environment.ExpandEnvironmentVariables(
                await variables.ExpandAsync((string?)item.Element(field) ?? fallback, token));

        var plan = new List<SetupStep>();
        foreach (var item in steps)
        {
            token.ThrowIfCancellationRequested();
            switch ((string?)item.Attribute(InstructionType))
            {
                case "CopyFileInstruction":
                {
                    var source = Path.GetFullPath(Required(await Expand(item, "Source", DefaultCopySource), "Copy source"), folder);
                    var target = Path.GetFullPath(Required(await Expand(item, "Target"), "Copy target"), folder);
                    plan.Add(new($"Copy {source} -> {target}", (cancel, _) =>
                    {
                        cancel.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(source, target, overwrite: true);
                        return Task.CompletedTask;
                    }));
                    break;
                }
                case "ExtractArchiveInstruction":
                {
                    var archive = Path.GetFullPath(Required(await Expand(item, "Archive", "{file}"), "Archive"), folder);
                    var target = Path.GetFullPath(Required(await Expand(item, "Destination"), "Extraction destination"), folder);
                    var include = await Expand(item, "Include"); var exclude = await Expand(item, "Exclude");
                    var flatten = (bool?)item.Element("Flatten") == true;
                    var overwrite = (bool?)item.Element("Overwrite") != false;
                    var delete = (bool?)item.Element("DeleteArchive") == true;
                    plan.Add(new($"Extract {archive} -> {target} (include: {include}, exclude: {exclude}, flatten: {flatten})",
                        (cancel, writeLog) => ArchiveSetup.ExtractAsync(archive, target, include, exclude, flatten, overwrite, delete, job, cancel, writeLog)));
                    break;
                }
                case "DeletePathInstruction":
                case "MovePathInstruction":
                {
                    var move = (string?)item.Attribute(InstructionType) == "MovePathInstruction";
                    var source = Path.GetFullPath(Required(await Expand(item, "Source"), "Source"), folder);
                    var target = move ? Path.GetFullPath(Required(await Expand(item, "Target"), "Destination"), folder) : null;
                    var include = await Expand(item, "Include"); var exclude = await Expand(item, "Exclude");
                    var recursive = (bool?)item.Element("Recursive") == true;
                    var overwrite = (bool?)item.Element("Overwrite") == true;
                    var sourceKind = (string?)item.Element("SourceKind") ?? "";
                    plan.Add(new($"{(move ? "Move" : "Delete")} {source}{(move ? " -> " + target : "")} (include: {include}, exclude: {exclude}, recursive: {recursive})",
                        (cancel, writeLog) => SetupActions.FileActionAsync(source, target, include, exclude, recursive, overwrite, cancel, writeLog, sourceKind)));
                    break;
                }
                case "RegistryInstruction":
                {
                    var action = (string?)item.Element("Action") ?? "Import .reg file";
                    var hive = (string?)item.Element("Hive") ?? "HKEY_CURRENT_USER";
                    var view = (string?)item.Element("RegistryView") ?? "64-bit";
                    var key = await Expand(item, "RegistryKey");
                    var name = await variables.ExpandAsync((string?)item.Element("ValueName") ?? "", token);
                    var data = await variables.ExpandAsync((string?)item.Element("ValueData") ?? "", token);
                    var type = (string?)item.Element("ValueType") ?? "String";
                    var file = action == "Import .reg file" ? Path.GetFullPath(Required(await Expand(item, "RegistryFile"), "Registry file"), folder) : "";
                    var recursive = (bool?)item.Element("Recursive") == true;
                    if (!RegistrySetup.Actions.Contains(action) || !RegistrySetup.Views.Contains(view)) throw new InvalidDataException("Invalid registry action or view.");
                    if (action == "Set value") _ = RegistrySetup.ParseData(type, data);
                    plan.Add(new($"{action}: {(action == "Import .reg file" ? file : hive + "\\" + key)} ({view})",
                        (cancel, writeLog) => RegistrySetup.ExecuteAsync(action, hive, key, name, type, data, view, file, recursive, cancel, writeLog)));
                    break;
                }
                case "ScheduledTaskInstruction":
                case "WindowsServiceInstruction":
                {
                    var task = (string?)item.Attribute(InstructionType) == "ScheduledTaskInstruction";
                    var name = Required(await Expand(item, task ? "TaskName" : "ServiceName"), "Name");
                    var action = (string?)item.Element("Action") ?? "";
                    var wildcards = (bool?)item.Element("UseWildcards") == true;
                    SetupActions.ValidateAction(name, action, task ? SetupActions.TaskActions : SetupActions.ServiceActions, wildcards);
                    plan.Add(new($"{action} {(task ? "scheduled task" : "Windows service")} {name}", (cancel, writeLog) =>
                        SystemSetup.RunAsync(task, name, action, wildcards, cancel, writeLog)));
                    break;
                }
                case "CreateShortcutInstruction":
                {
                    var name = Required(await Expand(item, "ShortcutName", "{appname}"), "Shortcut name");
                    _ = ShortcutSetup.ShortcutFileName(name);
                    var locations = ShortcutSetup.Selected(item);
                    if (locations.Length == 0) throw new InvalidDataException("Choose at least one shortcut destination.");
                    var target = Path.GetFullPath(Required(await Expand(item, "Target", "{file}"), "Shortcut target"), folder);
                    var arguments = await Expand(item, "Parameters");
                    var working = await Expand(item, "WorkingDirectory");
                    if (!string.IsNullOrWhiteSpace(working)) working = Path.GetFullPath(working, folder);
                    var icon = await Expand(item, "IconPath");
                    if (!string.IsNullOrWhiteSpace(icon)) icon = Path.GetFullPath(icon, folder);
                    var index = await Expand(item, "IconIndex", "0");
                    if (!int.TryParse(index, out var iconIndex)) throw new InvalidDataException("Shortcut icon index must be an integer.");
                    var overwrite = (bool?)item.Element("Overwrite") != false;
                    plan.Add(new($"Create shortcut {name} -> {target} {arguments} ({ShortcutSetup.DescribeLocations(locations)})",
                        (cancel, writeLog) => ShortcutSetup.CreateAsync(locations, name, target, arguments, working, icon, iconIndex, overwrite, cancel, writeLog)));
                    break;
                }
                case "StartProcessInstruction":
                {
                    var executable = (await Expand(item, "FileName")).Trim();
                    // A pasted, quoted path is still a filename. Dispatch on its real extension.
                    if (executable is ['"', .., '"'])
                        executable = executable[1..^1];
                    executable = Required(executable, "Program");
                    var arguments = await Expand(item, "Parameters");
                    var wait = ShouldWaitForExit((string?)item.Element("WaitForExit"));
                    var extension = Path.GetExtension(executable).ToLowerInvariant();
                    var info = CreateStartInfo(executable, arguments, folder, extension);
                    foreach (var entry in item.Element("EnvironmentVariables")?.Elements("item") ?? [])
                    {
                        var key = (string?)entry.Element("key")?.Element("string");
                        var value = (string?)entry.Element("value")?.Element("string");
                        if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
                        {
                            if (info.UseShellExecute)
                                throw new InvalidDataException("Environment overrides require an executable, MSI, or batch file.");
                            info.Environment[key] = value;
                        }
                    }

                    plan.Add(new($"Start {info.FileName} {info.Arguments} ({(wait ? "wait" : "do not wait")})", async (cancel, writeLog) =>
                    {
                        cancel.ThrowIfCancellationRequested();
                        using var process = Process.Start(info);
                        if (process is null && !info.UseShellExecute)
                            throw new IOException("Could not start setup process.");
                        if (!wait || process is null)
                            return;
                        await process.WaitForExitAsync(cancel);
                        if (extension == ".msi" && process.ExitCode is 1641 or 3010)
                            writeLog("Windows Installer completed and reported a restart.");
                        else if (process.ExitCode != 0)
                            throw new InvalidDataException($"Process exited with code {process.ExitCode}.");
                    }));
                    break;
                }
                case "CloseProcessInstruction":
                {
                    var name = Path.GetFileName(Required(await Expand(item, "ProcessName"), "Process name"));
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        name = name[..^4];
                    if (string.IsNullOrWhiteSpace(name))
                        throw new InvalidDataException("Missing process name.");
                    plan.Add(new($"Close process {name} (force close if needed)", (cancel, _) => CloseAsync(name, cancel)));
                    break;
                }
                case "CustomSetupInstruction":
                {
                    var shell = (string?)item.Element("Type") ?? "Batch";
                    if (shell is not ("Batch" or "PowerShell" or "CS" or "Python"))
                        throw new InvalidDataException($"Unsupported setup script type '{shell}'.");
                    var source = (string?)item.Element("Code") ?? "";
                    var code = shell == "CS" ? source : await variables.ExpandAsync(source, token, keepUnknown: true);
                    var hook = new ScriptHook("Setup", shell, code);
                    plan.Add(new($"Run {shell} script:{Environment.NewLine}{code}",
                        (cancel, writeLog) => hook.RunAsync(job, package, null, cancel, writeLog, alreadyExpanded: true,
                            applyScriptChanges: job.Element(DownloadVersions.SnapshotName) is null)));
                    break;
                }
                default:
                    throw new InvalidDataException($"Unsupported setup instruction '{(string?)item.Attribute(InstructionType)}'.");
            }
        }

        return plan;
    }

    private static string Describe(XElement item) => (string?)item.Attribute(InstructionType) switch
    {
        "CopyFileInstruction" => $"Copy {(string?)item.Element("Source") ?? DefaultCopySource} -> {(string?)item.Element("Target")}",
        "ExtractArchiveInstruction" => $"Extract {(string?)item.Element("Archive") ?? "{file}"} -> {(string?)item.Element("Destination")}",
        "DeletePathInstruction" => $"Delete {(string?)item.Element("Source")} (include: {(string?)item.Element("Include")}, exclude: {(string?)item.Element("Exclude")})",
        "MovePathInstruction" => $"Move {(string?)item.Element("Source")} -> {(string?)item.Element("Target")} (include: {(string?)item.Element("Include")})",
        "RegistryInstruction" => $"{(string?)item.Element("Action")}: {(string?)item.Element("RegistryFile") ?? (string?)item.Element("RegistryKey")}",
        "ScheduledTaskInstruction" => $"{(string?)item.Element("Action")} scheduled task {(string?)item.Element("TaskName")}",
        "WindowsServiceInstruction" => $"{(string?)item.Element("Action")} Windows service {(string?)item.Element("ServiceName")}",
        "CreateShortcutInstruction" => $"Create shortcut {(string?)item.Element("ShortcutName") ?? "{appname}"} -> {(string?)item.Element("Target") ?? "{file}"} ({ShortcutSetup.DescribeLocations(ShortcutSetup.Selected(item))})",
        "StartProcessInstruction" => $"Start {(string?)item.Element("FileName")} {(string?)item.Element("Parameters")}".TrimEnd(),
        "CloseProcessInstruction" => $"Close process {(string?)item.Element("ProcessName")}",
        "CustomSetupInstruction" => $"Run {(string?)item.Element("Type") ?? "Batch"} script:{Environment.NewLine}{(string?)item.Element("Code")}",
        var type => throw new InvalidDataException($"Unsupported setup instruction '{type}'."),
    };

    private static ProcessStartInfo CreateStartInfo(string file, string arguments, string folder, string extension)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var info = new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
        };
        switch (extension)
        {
            case ".msi":
                info.FileName = Path.Combine(system, "msiexec.exe");
                info.Arguments = $"/i \"{Path.GetFullPath(file, folder)}\" {arguments}";
                break;
            case ".bat":
            case ".cmd":
                info.FileName = Path.Combine(system, "cmd.exe");
                info.Arguments = $"/d /s /c \"\"{Path.GetFullPath(file, folder)}\" {arguments}\"";
                break;
            case "":
            case ".com":
            case ".exe":
                // WorkingDirectory sets the child's directory, not the executable lookup base.
                // Keep bare commands on PATH, including when a package contains a namesake.
                if (!Path.IsPathRooted(file) && !string.IsNullOrEmpty(Path.GetDirectoryName(file)))
                    info.FileName = Path.GetFullPath(file, folder);
                break;
            default:
                info.UseShellExecute = true;
                break;
        }

        return info;
    }

    internal static async Task ExecuteAsync(IReadOnlyList<SetupStep> plan, CancellationToken token, Action<string> log,
        Func<bool>? stop = null, Func<string, Action<string>>? beginStep = null)
    {
        for (var index = 0; index < plan.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (stop?.Invoke() == true)
                return;
            var step = plan[index];
            var summary = $"Setup step {index + 1}/{plan.Count}: {step.Description.Split('\n')[0].TrimEnd()}";
            log(summary);
            await step.Execute(token, beginStep?.Invoke(summary) ?? log);
            token.ThrowIfCancellationRequested();
        }
    }

    private static string Required(string value, string label) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException($"{label} is empty.") : value;

    private static async Task CloseAsync(string name, CancellationToken token)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            foreach (var process in processes)
            {
                token.ThrowIfCancellationRequested();
                if (process.Id == Environment.ProcessId || process.HasExited)
                    continue;
                if (process.CloseMainWindow())
                {
                    using var grace = CancellationTokenSource.CreateLinkedTokenSource(token);
                    grace.CancelAfter(TimeSpan.FromSeconds(2));
                    try { await process.WaitForExitAsync(grace.Token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                }
                token.ThrowIfCancellationRequested();
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync(token);
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }
}
