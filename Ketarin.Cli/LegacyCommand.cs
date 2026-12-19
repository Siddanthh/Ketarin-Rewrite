using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;

internal static class LegacyCommand
{
    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "database", "silent", "category", "appname", "export", "import", "clear", "update", "appguid",
        "PreviousLocation", "log", "install", "exit", "run-hooks", "force", "notify",
    };

    private static readonly HashSet<string> ValueSwitches = new(StringComparer.OrdinalIgnoreCase)
    {
        "database", "category", "appname", "export", "import", "appguid", "PreviousLocation", "log", "install",
    };

    private static bool TryReadSwitch(string argument, out string key, out string? value)
    {
        var option = argument.StartsWith("--", StringComparison.Ordinal) ? argument[2..]
            : argument.StartsWith('/') || argument.StartsWith('-') ? argument[1..] : "";
        var separator = option.IndexOfAny(['=', ':']);
        key = separator < 0 ? option : option[..separator];
        value = separator < 0 ? null : option[(separator + 1)..];
        return Supported.Contains(key);
    }

    internal static bool IsLegacySwitch(string argument) => TryReadSwitch(argument, out _, out _);
    internal static bool IsOperation(string argument) => TryReadSwitch(argument, out var key, out _) && key.ToLowerInvariant() is "silent" or "update" or "export" or "import" or "install";

    public static async Task<int> RunAsync(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, key) =>
        {
            key.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        TextWriter? logFile = null;
        void Log(string message)
        {
            Console.WriteLine(message);
            logFile?.WriteLine(message);
        }

        try
        {
            for (var index = 0; index < args.Length; index++)
            {
                if (!TryReadSwitch(args[index], out var key, out var value))
                    throw new InvalidDataException("Unknown legacy command-line argument.");
                if (value is null && ValueSwitches.Contains(key) && index + 1 < args.Length && !IsLegacySwitch(args[index + 1])
                    && !args[index + 1].StartsWith('-'))
                    value = args[++index];
                if (value is { Length: >= 2 } && value[0] is '\'' or '"' && value[^1] == value[0])
                    value = value[1..^1];
                options.TryAdd(key, value ?? "");
            }
            string[] operations = ["silent", "update", "export", "import", "install"];
            var operation = operations.FirstOrDefault(key => options.ContainsKey(key)
                && (key != "update" || options.ContainsKey("appguid")))
                ?? throw new InvalidDataException("Choose /silent, /export, /import, /update with /appguid, or /install.");

            var database = options.GetValueOrDefault("database") ?? DefaultDatabase();
            var source = operation == "install" ? Value("install") : database;
            var remoteManifest = operation == "install" ? SetupManifest.RemoteUri(source) : null;
            if (operation == "install" && !options.ContainsKey("log") && Environment.UserInteractive
                && !Console.IsOutputRedirected && FindDesktop() is { } desktop)
            {
                var info = new ProcessStartInfo(desktop) { UseShellExecute = false };
                info.ArgumentList.Add("--setup-manifest");
                info.ArgumentList.Add(remoteManifest?.AbsoluteUri ?? Path.GetFullPath(source));
                if (options.ContainsKey("exit"))
                    info.ArgumentList.Add("--exit");
                using var dialog = Process.Start(info) ?? throw new IOException("Could not start the setup window.");
                await dialog.WaitForExitAsync(cancellation.Token);
                return dialog.ExitCode;
            }
            var document = remoteManifest is not null
                ? await SetupManifest.ReadAsync(remoteManifest, cancellation.Token)
                : !File.Exists(source) && operation == "import"
                ? new XDocument(new XElement("Jobs"))
                : BackupFile.Open(source);
            CommandWorkspace.Attach(document, remoteManifest is null ? source : null, Log);
            if (options.ContainsKey("log"))
            {
                var context = new XElement("ApplicationJob");
                document.Root!.Add(context);
                var logName = Value("log");
                try
                {
                    using var client = JobVariables.CreateClient(context);
                    logName = await new JobVariables(client, context, cachedOnly: true)
                        .ExpandAsync(logName, cancellation.Token, keepUnknown: true, onlyDefinedVariables: true);
                }
                finally { context.Remove(); }
                var logPath = BackupFile.ValidateOutput(logName, remoteManifest is null ? source : null);
                if (operation == "import")
                    BackupFile.ValidateOutput(logPath, Value("import"));
                if (operation == "export"
                    && string.Equals(logPath, Path.GetFullPath(Value("export")), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Use a separate file for the export and log.");
                logFile = TextWriter.Synchronized(new StreamWriter(logPath, append: false) { AutoFlush = true });
            }

            var jobs = document.Root!.Elements("ApplicationJob").ToArray();
            switch (operation)
            {
                case "silent":
                {
                    using var tray = options.ContainsKey("notify") ? new TrayIndicator() : null;
                    var category = options.GetValueOrDefault("category");
                    var pattern = options.GetValueOrDefault("appname");
                    var selected = jobs.Where(job =>
                        (string.IsNullOrEmpty(category) || string.Equals((string?)job.Element("Category"), category,
                            StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrEmpty(pattern) || LikeOperator.LikeString(
                            (string?)job.Element("Name") ?? "", pattern, CompareMethod.Text))).ToArray();
                    var failures = await BackupFile.SaveChangesAsync(document, database, () => BatchDownload.RunAsync(selected, null, database,
                        options.ContainsKey("run-hooks") || CommandWorkspace.HooksEnabled(database), cancellation.Token, Log, (job, result, output) =>
                        {
                            if (output is not null && File.Exists(output))
                                BackupFile.RememberDownloadedFile(job, output);
                            Log($"{(string?)job.Element("Name")}: {result}");
                            tray?.Report($"{(string?)job.Element("Name")}: {result}", result.StartsWith("Failed:", StringComparison.Ordinal));
                        }, force: options.ContainsKey("force"), transferProgress: (job, percent) =>
                        {
                            if (percent is { } progress)
                                Console.WriteLine($"{(string?)job.Element("Name")}: {progress}%");
                        }, reportError: (job, message) =>
                        {
                            if (job is null)
                                tray?.Report(message, failed: true);
                        }, includeDisabled: selected.Length == 1 && !string.IsNullOrWhiteSpace(pattern), workspace: document));
                    return failures == 0 ? 0 : 1;
                }
                case "export":
                {
                    var destination = BackupFile.ValidateOutput(Value("export"), database);
                    BackupFile.SaveXml(new XDocument(new XElement("Jobs", jobs.Select(job => new XElement(job)))), destination);
                    Log($"Exported {jobs.Length} job(s).");
                    break;
                }
                case "import":
                {
                    var imports = BackupFile.Open(Value("import"));
                    if (imports.Descendants("placeholder").Any())
                        throw new InvalidDataException("Fill the template before importing it.");
                    if (options.ContainsKey("clear"))
                    {
                        foreach (var job in jobs)
                            job.Remove();
                        document.Root.Element("InstallLists")?.Remove();
                        jobs = [];
                    }
                    var ids = jobs.Where(job => Guid.TryParse((string?)job.Attribute("Guid"), out _))
                        .ToLookup(job => Guid.Parse((string)job.Attribute("Guid")!));
                    var replacements = new Dictionary<Guid, XElement>();
                    var count = 0;
                    foreach (var job in imports.Root!.Elements("ApplicationJob"))
                    {
                        if (!Guid.TryParse((string?)job.Attribute("Guid"), out var id) || id == Guid.Empty)
                            id = Guid.NewGuid();
                        var copy = new XElement(job);
                        copy.SetAttributeValue("Guid", id);
                        var matches = ids[id].Take(2).ToArray();
                        if (matches.Length > 1)
                            throw new InvalidDataException($"More than one existing job has GUID {id}.");
                        var previous = replacements.GetValueOrDefault(id) ?? matches.FirstOrDefault();
                        if (previous is null)
                            document.Root.Add(copy);
                        else
                            previous.ReplaceWith(copy);
                        replacements[id] = copy;
                        count++;
                    }
                    BackupFile.Save(document, database);
                    Log($"Imported {count} job(s).");
                    break;
                }
                case "update":
                {
                    var id = Guid.Parse(Value("appguid"));
                    var matches = jobs.Where(job => Guid.TryParse((string?)job.Attribute("Guid"), out var jobId)
                        && jobId == id).ToArray();
                    if (matches.Length == 0 || !options.ContainsKey("PreviousLocation"))
                        break;
                    if (matches.Length != 1)
                        throw new InvalidDataException("The GUID must identify exactly one job.");
                    BackupFile.RememberPreviousPath(matches[0], Path.GetFullPath(Value("PreviousLocation")));
                    BackupFile.Save(document, database);
                    Log("Updated previous location.");
                    break;
                }
                case "install":
                    await SetupManifest.RunAsync(document, remoteManifest is null ? source : null, Log, cancellation.Token);
                    break;
            }
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Log("Canceled.");
            return 130;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Xml.XmlException or System.ComponentModel.Win32Exception or HttpRequestException
            or FormatException or OperationCanceledException or ArgumentException)
        {
            Console.Error.WriteLine(error.Message);
            logFile?.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            logFile?.Dispose();
        }

        string Value(string key) =>
            options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value : throw new InvalidDataException($"Specify /{key}=value.");
    }

    private static string? FindDesktop() => new[]
    {
        Path.Combine(AppContext.BaseDirectory, "Ketarin.Desktop.exe"),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Desktop", "Ketarin.Desktop.exe")),
    }.FirstOrDefault(File.Exists);

    private static string DefaultDatabase()
    {
        var nextToCli = Path.Combine(AppContext.BaseDirectory, "Database", "jobs.db");
        var nextToDesktop = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Desktop", "Database", "jobs.db"));
        var perUser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Ketarin.Rewrite", "Database", "jobs.db");
        return new[] { nextToCli, nextToDesktop, perUser, Path.Combine(AppContext.BaseDirectory, "jobs.db"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ketarin.Rewrite", "jobs.db") }.FirstOrDefault(File.Exists) ?? nextToCli;
    }
}




