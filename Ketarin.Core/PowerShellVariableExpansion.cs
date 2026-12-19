using System.IO.Pipes;
using System.Text.Json;
using System.Xml.Linq;

internal sealed class PowerShellVariableExpansion : IAsyncDisposable
{
    private sealed record Request(string Text, string Variables, string Globals, DateTime? FileDate,
        string? Filename, bool OnlyCached, bool SkipGlobals, bool GlobalCollection, string? OnlyVariable,
        string? Operation = null, string? Job = null, string? File = null, string? Target = null, Uri? ResponseUri = null,
        bool HasResponse = false, long? Size = null, DateTimeOffset? Modified = null, string? ContentDisposition = null,
        bool Canceled = false, string[]? Jobs = null, bool IsTemplate = false, string? Encoding = null,
        string[]? Subjects = null, Dictionary<string, string>? CustomColumns = null, bool CurrentJob = false,
        Dictionary<string, string?>? LegacyRow = null, bool PollCancellation = false);
    private sealed record CacheEntry(string Name, string Value);
    private sealed record Response(string? Text, CacheEntry[]? Variables = null,
        CacheEntry[]? Globals = null, string? Error = null, bool? Required = null,
        string? Prompt = null, JobTemplate.ValueRequest? ValueRequest = null, int Count = 0, string[]? Fetched = null);

    private readonly CancellationTokenSource cancellation;
    private readonly Task requests;
    internal string PipeName { get; } = $"Ketarin.Variables.{Guid.NewGuid():N}";

    internal PowerShellVariableExpansion(XElement job, bool workspaceOnly, string? file, Uri? url,
        Action<string> log, CancellationToken token, bool allowVariableScripts, string? responseFileName,
        string directory, string workingDirectory, string setupChain, string postChain, bool applyScriptChanges)
    {
        var snapshot = Ketarin.ApplicationJob.Snapshot(job, workspaceOnly);
        var proxy = job.Document?.Annotation<WorkspaceProxy>()?.Proxy;
        var cookies = new System.Net.CookieContainer();
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        requests = ServeAsync();

        async Task ServeAsync()
        {
            using (pipe)
            {
                var stop = cancellation.Token;
                try
                {
                    while (true)
                    {
                        await pipe.WaitForConnectionAsync(stop);
                        try
                        {
                            using var input = new StreamReader(pipe, leaveOpen: true);
                            await using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                            if (await input.ReadLineAsync(stop) is { } line)
                            {
                                var request = JsonSerializer.Deserialize<Request>(line)
                                    ?? throw new InvalidDataException("Missing PowerShell request.");
                                var result = request.Operation is null
                                    ? await ExpandAsync(request, snapshot, proxy, cookies, file, url, log, stop,
                                        allowVariableScripts, responseFileName)
                                    : await ScriptHook.InheritChainsAsync(setupChain, postChain, () => RunOperationAsync(request,
                                        snapshot, proxy, directory, workingDirectory, log, stop, applyScriptChanges,
                                        allowVariableScripts, input, output));
                                await output.WriteLineAsync(JsonSerializer.Serialize(result).AsMemory(), stop);
                            }
                        }
                        catch (Exception error) when (error is IOException or JsonException)
                        {
                            // The client closed the connection before reading its result.
                        }
                        finally { pipe.Disconnect(); }
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    private static async Task<Response> ExpandAsync(Request request, XElement snapshot, System.Net.IWebProxy? proxy,
        System.Net.CookieContainer cookies, string? file, Uri? url, Action<string> log, CancellationToken token,
        bool allowVariableScripts, string? responseFileName)
    {
        try
        {
            var document = new XDocument(new XElement(snapshot));
            WorkspaceProxy.Attach(document, proxy);
            var root = document.Root!;
            if (request.Job is { } definition)
            {
                var ownJob = BackupFile.ReadXml(definition).Root!.Element("ApplicationJob")
                    ?? throw new InvalidDataException("Expected a job definition.");
                ownJob.Remove();
                root.Element("ApplicationJob")!.ReplaceWith(ownJob);
            }
            var job = root.Element("ApplicationJob")!;
            var local = XElement.Parse(request.Variables);
            var globals = XElement.Parse(request.Globals);
            job.Element("Variables")?.Remove();
            job.Add(local);
            root.Element("GlobalVariables")!.ReplaceWith(globals);
            using var client = JobVariables.CreateClient(job, cookies);
            var fetched = new HashSet<string>(StringComparer.Ordinal);
            var resolver = new JobVariables(client, job, log, cachedOnly: request.OnlyCached,
                skipGlobalVariables: request.SkipGlobals, allowVariableScripts: allowVariableScripts, preserveUncached: true)
            {
                FileDate = request.FileDate is { } date && date != DateTime.MinValue ? date : null,
                ApplyVariableScriptChanges = false,
                VariableFetched = name => fetched.Add(name),
            };
            var useHookResponse = request.Job is null || request.CurrentJob;
            resolver.SetSetupFile((useHookResponse ? file : request.File) ?? request.File ?? "");
            resolver.SetScriptUrl(useHookResponse ? url : null);
            var fileName = string.IsNullOrEmpty(request.Filename) && useHookResponse ? responseFileName : request.Filename;
            if (fileName is not null)
                resolver.SetResponseFileName(fileName);
            var selected = string.IsNullOrEmpty(request.OnlyVariable) ? null : request.OnlyVariable;
            if (request.OnlyCached && selected is not null)
            {
                var cached = ReadCache(local).FirstOrDefault(entry => entry.Name == selected);
                if (cached is null)
                    return new(request.Text);
                resolver.SetVariableValue(selected, cached.Value);
            }
            var text = await resolver.ExpandAsync(request.Text, token, keepUnknown: true,
                onlyDefinedVariables: request.GlobalCollection, onlyVariable: selected);
            return new(text, ReadCache(local), ReadCache(globals), Fetched: fetched.ToArray());
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            (IOException or InvalidDataException or HttpRequestException or JsonException or System.Xml.XmlException
            or ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException or OperationCanceledException))
        {
            return new(null, Error: error.Message);
        }
    }

    private static async Task<Response> RunOperationAsync(Request request, XElement snapshot, System.Net.IWebProxy? proxy,
        string directory, string workingDirectory, Action<string> log, CancellationToken token, bool applyScriptChanges,
        bool allowVariableScripts, StreamReader input, StreamWriter output)
    {
        try
        {
            var context = new XDocument(new XElement(snapshot));
            WorkspaceProxy.Attach(context, proxy);
            var root = context.Root!;
            root.Element("GlobalVariables")!.ReplaceWith(XElement.Parse(request.Globals));
            var startup = Environment.GetEnvironmentVariable("KETARIN_STARTUP_DIRECTORY") ?? AppContext.BaseDirectory;
            XElement ReadJob(string xml) => BackupFile.ReadXml(xml).Root!.Element("ApplicationJob")
                ?? throw new InvalidDataException("Expected a job definition.");
            Ketarin.ApplicationJob Wrap(XElement job) => new(job, request.File, startup, writable: false);
            var resultPath = Path.Combine(directory, "powershell-job-result.json");
            switch (request.Operation)
            {
                case "FindPlaceholder":
                    return new(null, Required: Ketarin.UrlVariable.IsVariableUsedInString(request.OnlyVariable!, request.Text));
                case "ReplacePlaceholder":
                {
                    var job = request.Job is { } xml ? ReadJob(xml) : new XElement("ApplicationJob");
                    if (job.Parent is not null)
                        job.Remove();
                    root.Element("ApplicationJob")!.ReplaceWith(job);
                    using var client = JobVariables.CreateClient(job);
                    var resolver = new JobVariables(client, job, log, allowVariableScripts: allowVariableScripts)
                        { ApplyVariableScriptChanges = false };
                    var name = request.OnlyVariable!;
                    resolver.SetVariableValue(name, request.Target ?? "");
                    return new(await resolver.ExpandAsync(request.Text, token, keepUnknown: true, onlyVariable: name));
                }
                case "ImportFromPad":
                    return new(new XElement("Jobs", PadImport.Read(request.Text)).ToString());
                case "ImportFromPadXml":
                {
                    using var reader = System.Xml.XmlReader.Create(new StringReader(request.Text), new System.Xml.XmlReaderSettings
                        { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
                    var job = PadImport.Read(XDocument.Load(reader));
                    return new(new XElement("Jobs", job).ToString());
                }
                case "HydrateJob":
                    return new(LegacyWorkspaceImport.ReadJobRow(new(request.LegacyRow!, StringComparer.OrdinalIgnoreCase)).ToString());
                case "HydrateVariable":
                {
                    var row = new Dictionary<string, string?>(request.LegacyRow!, StringComparer.OrdinalIgnoreCase);
                    var variable = LegacyWorkspaceImport.Variable(row);
                    if (row.GetValueOrDefault("CachedContent") is null)
                        variable.Element("value")!.Element("UrlVariable")!.Element("CachedContent")?.Remove();
                    return new(new XElement("Variables", variable).ToString());
                }
                case "DeleteAll":
                    if (!applyScriptChanges) throw new InvalidOperationException("Clearing jobs requires a running job hook.");
                    ScriptJobImports.StageClear(resultPath);
                    return new(null);
                case "DeleteJob":
                    if (!applyScriptChanges) throw new InvalidOperationException("Deleting a job requires a running job hook.");
                    ScriptJobImports.StageDelete(resultPath, Guid.Parse(request.Target!));
                    return new(null);
                case "GetXml":
                    return new(Ketarin.ApplicationJob.GetXml((request.Jobs ?? []).Select(xml => Wrap(ReadJob(xml))),
                        request.IsTemplate, System.Text.Encoding.GetEncoding(request.Encoding ?? "utf-8")));
                case "ImportFromTemplateOrXml":
                {
                    var template = BackupFile.ReadXml(request.Text);
                    var matching = (request.Jobs ?? []).Select(ReadJob).Where(job => JobTemplate.CanRefresh(job, template)).ToArray();
                    if (matching.Length > 0)
                    {
                        var choice = await PromptAsync(new(null, Prompt: "Refresh", Count: matching.Length));
                        if (choice is null)
                            return new(null);
                        if (choice == "Yes")
                        {
                            foreach (var target in matching)
                                JobTemplate.Refresh(target, template);
                            ScriptJobImports.StageRefresh(resultPath, matching, template);
                            return new(null);
                        }
                    }
                    JobTemplate.SetLookupWorkspace(template, root);
                    var categories = root.Element("TemplateCategories")!.Elements().Select(category => category.Value).ToArray();
                    var filled = JobTemplate.Fill(template, value => PromptAsync(new(null, Prompt: "Value", ValueRequest: value))
                        .GetAwaiter().GetResult(), categories,
                        (job, name) => JobTemplate.ResolveValueAsync(job, name, token, log).GetAwaiter().GetResult());
                    return new(filled ? template.ToString() : null);
                }
            }
            var definition = ReadJob(request.Job ?? throw new InvalidDataException("The PowerShell operation needs a job."));
            definition.Remove();
            root.Element("ApplicationJob")!.ReplaceWith(definition);
            var app = Wrap(definition);
            switch (request.Operation)
            {
                case "MatchesSearchCriteria":
                    return new(null, Required: app.MatchesSearchCriteria(request.Subjects ?? [], request.CustomColumns ?? []));
                case "GetTargetFile":
                    return new(await app.GetTargetFileAsync(request.ResponseUri, request.ContentDisposition,
                        request.Target, request.Modified, log, token));
                case "RequiresDownload":
                {
                    var isCurrentJob = request.CurrentJob;
                    var indicatorPath = resultPath + ".indicator";
                    if (isCurrentJob && File.Exists(indicatorPath))
                    {
                        var pending = XElement.Load(indicatorPath);
                        ChangeIndicator.Save(definition, ((string)pending.Attribute("name")!, (string)pending.Attribute("value")!));
                    }
                    var changed = false;
                    var required = await app.RequiresDownloadAsync(request.HasResponse, request.Size, request.Modified,
                        request.Target, log, token, () => changed = true);
                    if (changed && applyScriptChanges && isCurrentJob)
                        new XElement("Indicator", new XAttribute("name", (string)definition.Attribute(ChangeIndicator.NameAttribute)!),
                            new XAttribute("value", (string)definition.Attribute(ChangeIndicator.ValueAttribute)!)).Save(indicatorPath);
                    return new(null, Required: required);
                }
                case "ExecutePostUpdateCommands":
                case "Install":
                case "ExecuteSetupInstruction":
                {
                    if (!applyScriptChanges)
                        throw new InvalidOperationException("Setup and post-update commands require a running job hook.");
                    var before = new XElement(definition);
                    if (request.Operation == "Install")
                        await app.InstallAsync(() => request.Canceled || request.PollCancellation &&
                            PromptAsync(new(null, Prompt: "InstallCancellation")).GetAwaiter().GetResult() == "Cancel", log, token);
                    else if (request.Operation == "ExecuteSetupInstruction")
                        await app.RunSetupInstructionAsync(XElement.Parse(request.Target!), log, token);
                    else
                        await app.ExecutePostUpdateCommandsAsync(workingDirectory, log, token);
                    if (ScriptJobImports.WasCleared(context))
                        ScriptJobImports.StageClear(resultPath);
                    var imports = root.Elements("ApplicationJob").Where(job => !ReferenceEquals(job, definition)).ToArray();
                    if (imports.Length > 0)
                        ScriptJobImports.Stage(resultPath, imports);
                    if (definition.Parent is null)
                    {
                        if (request.CurrentJob)
                            File.WriteAllText(resultPath + ".delete", "");
                        return new(null);
                    }
                    var changes = PowerShellHookContext.ReadNestedJobChanges(before, definition);
                    if (request.CurrentJob)
                        PowerShellHookContext.StageNestedJobChanges(directory, changes);
                    return new(changes.HasElements ? changes.ToString(SaveOptions.DisableFormatting) : null);
                }
                default:
                    throw new InvalidDataException($"Unknown PowerShell operation '{request.Operation}'.");
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            (IOException or InvalidDataException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception
             or System.Xml.XmlException or ArgumentException or UnauthorizedAccessException or OperationCanceledException
             or System.Text.RegularExpressions.RegexMatchTimeoutException))
        {
            return new(null, Error: error.Message);
        }

        async Task<string?> PromptAsync(Response prompt)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(prompt).AsMemory(), token);
            var answer = await input.ReadLineAsync(token) ?? throw new IOException("PowerShell closed the template prompt.");
            return JsonSerializer.Deserialize<string?>(answer);
        }
    }

    private static CacheEntry[] ReadCache(XElement variables) => variables.Elements("item")
        .Where(item => SharedVariables.Name(item) is not null && item.Element("value")?.Element("UrlVariable")?.Element("CachedContent") is not null)
        .Select(item => new CacheEntry(SharedVariables.Name(item)!,
            item.Element("value")!.Element("UrlVariable")!.Element("CachedContent")!.Value))
        .ToArray();

    public async ValueTask DisposeAsync()
    {
        await cancellation.CancelAsync();
        try { await requests; }
        finally { cancellation.Dispose(); }
    }
}
