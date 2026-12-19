using System.Collections;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Ketarin;

internal enum ScriptType { CS, Batch, PowerShell, Python }
internal enum HashType { None, Md5, Crc, Sha1, Sha256, Sha512 }

internal sealed class ApplicationJob
{
    public enum SourceType { FixedUrl, FileHippo, GitHubRelease, DotNetRelease, SourceForgeRelease, GitLabRelease, ForgejoRelease }

    private readonly string startupPath;
    private readonly bool writable;
    private readonly bool imported;
    private readonly string? currentFileOverride;
    private UrlVariableCollection variables;
    private List<SetupInstruction>? setupInstructions;
    internal static Func<object?, JobTemplate.ValueRequest, string?>? TemplateValuePrompt { get; set; }
    internal static Func<object?, int, bool?>? TemplateRefreshPrompt { get; set; }

    public ApplicationJob() : this(new XElement("ApplicationJob"), null, ScriptStartupPath, imported: true) { }

    private static string ScriptStartupPath =>
        Environment.GetEnvironmentVariable("KETARIN_STARTUP_DIRECTORY") ?? AppContext.BaseDirectory;
    internal static XElement Snapshot(XElement context, bool workspaceOnly = false)
    {
        var root = workspaceOnly ? context : context.Parent;
        var globals = workspaceOnly ? SharedVariables.ForWorkspace(root) : SharedVariables.ForJob(context);
        return new("Jobs", workspaceOnly ? new XElement("ApplicationJob") : new XElement(context), new XElement("GlobalVariables",
            globals.Select(item => new XElement(item))),
            WorkspaceDefaults.Section(root, "GlobalHooks") is { } hooks ? new XElement(hooks) : null,
            root?.Element("Snippets") is { } snippets ? new XElement(snippets) : null,
            WorkspaceDefaults.Section(root, "DownloadSettings") is { } options ? new XElement(options) : null,
            new XElement("TemplateCategories", root?.Elements("ApplicationJob")
                .Select(item => (string?)item.Element("Category")).OfType<string>().Where(name => name.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(name => new XElement("Category", name))));
    }

    internal ApplicationJob(XElement xml, string? file, string startupPath, bool writable = true, bool imported = false)
    {
        Xml = xml;
        this.startupPath = startupPath;
        this.writable = writable;
        this.imported = imported;
        currentFileOverride = string.IsNullOrWhiteSpace(file) ? null : file;
        variables = new UrlVariableCollection(this, startupPath);
    }

    public XElement Xml { get; }
    public string Name { get => Text("Name"); set => Xml.SetElementValue("Name", value); }
    public string Category { get => Text("Category"); set => Xml.SetElementValue("Category", value); }
    public Guid Guid
    {
        get => System.Guid.TryParse((string?)Xml.Attribute("Guid"), out var id) ? id : System.Guid.Empty;
        set
        {
            if (writable && !imported && value != Guid)
                throw new InvalidOperationException("A running workspace job keeps its GUID.");
            Xml.SetAttributeValue("Guid", value);
        }
    }
    public string SourceTemplate { get => Text("SourceTemplate"); set => Xml.SetElementValue("SourceTemplate", value); }
    public XmlCDataSection SourceTemplateCdata
    {
        get => new XmlDocument().CreateCDataSection(SourceTemplate);
        set => SourceTemplate = value?.Data ?? "";
    }
    public string TargetPath { get => Text("TargetPath"); set => Xml.SetElementValue("TargetPath", value); }
    public string PreviousLocation { get => Text("PreviousLocation"); set => Xml.SetElementValue("PreviousLocation", value); }
    public string CurrentLocation => currentFileOverride ?? BackupFile.PreviousPath(Xml, startupPath) ?? "";
    public string FixedDownloadUrl { get => Text("FixedDownloadUrl"); set => Xml.SetElementValue("FixedDownloadUrl", value); }
    public SourceType DownloadSourceType
    {
        get => EnumField<SourceType>("SourceType");
        set => Xml.SetElementValue("SourceType", value);
    }
    public string WebsiteUrl { get => Text("WebsiteUrl"); set => Xml.SetElementValue("WebsiteUrl", value); }
    public string ExpandedWebsiteUrl => Variables.ReplaceAllInString(WebsiteUrl);
    public string UserAgent { get => Text("UserAgent"); set => Xml.SetElementValue("UserAgent", value); }
    public string HttpReferer { get => Text("HttpReferer"); set => Xml.SetElementValue("HttpReferer", value); }
    public string UserNotes { get => Text("UserNotes"); set => Xml.SetElementValue("UserNotes", value); }
    public string VariableChangeIndicator { get => Text("VariableChangeIndicator"); set => Xml.SetElementValue("VariableChangeIndicator", value); }
    public string HashVariable { get => Text("HashVariable"); set => Xml.SetElementValue("HashVariable", value); }
    public HashType HashType { get => EnumField<HashType>("HashType"); set => Xml.SetElementValue("HashType", value); }
    public string ExecuteCommand { get => Text("ExecuteCommand"); set => Xml.SetElementValue("ExecuteCommand", value); }
    public string ExecutePreCommand { get => Text("ExecutePreCommand"); set => Xml.SetElementValue("ExecutePreCommand", value); }
    public ScriptType ExecuteCommandType
    {
        get => EnumField("ExecuteCommandType", ScriptType.Batch);
        set => Xml.SetElementValue("ExecuteCommandType", value);
    }
    public ScriptType ExecutePreCommandType
    {
        get => EnumField("ExecutePreCommandType", ScriptType.Batch);
        set => Xml.SetElementValue("ExecutePreCommandType", value);
    }
    public bool FileExists
    {
        get
        {
            try { return new FileInfo(CurrentLocation).Length > 0; }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
    public bool Enabled { get => BackupFile.IsEnabled(Xml); set => Xml.SetElementValue("Enabled", value); }
    public bool CheckForUpdatesOnly { get => Flag("CheckForUpdatesOnly"); set => Xml.SetElementValue("CheckForUpdatesOnly", value); }
    public bool DeletePreviousFile { get => Flag("DeletePreviousFile"); set => Xml.SetElementValue("DeletePreviousFile", value); }
    public bool IgnoreFileInformation { get => Flag("IgnoreFileInformation"); set => Xml.SetElementValue("IgnoreFileInformation", value); }
    public bool ExclusiveDownload { get => Flag("ExclusiveDownload"); set => Xml.SetElementValue("ExclusiveDownload", value); }
    public bool CanBeShared
    {
        get => !bool.TryParse(Text("CanBeShared"), out var flag) || flag;
        set => Xml.SetElementValue("CanBeShared", value);
    }
    public bool ShareApplication { get => CanBeShared && Flag("ShareApplication"); set => Xml.SetElementValue("ShareApplication", value && CanBeShared); }
    public bool TargetIsFolder => Path.EndsInDirectorySeparator(TargetPath);
    public long LastFileSize
    {
        get => long.TryParse(Text("LastFileSize"), out var size) ? size : 0;
        set => Xml.SetElementValue("LastFileSize", value);
    }
    public int NumberOfRevisions
    {
        get => int.TryParse(Text("NumberOfRevisions"), out var count) ? count : 0;
        set => Xml.SetElementValue("NumberOfRevisions", value);
    }
    public DateTime? LastFileDate { get => Date("LastFileDate"); set => Xml.SetElementValue("LastFileDate", value); }
    public DateTime? LastUpdated { get => Date("LastUpdated"); set => Xml.SetElementValue("LastUpdated", value); }
    public DateTime? DownloadDate { get => Date("DownloadDate"); set => Xml.SetElementValue("DownloadDate", value); }
    public UrlVariableCollection Variables
    {
        get => variables;
        set
        {
            if (value is null)
                return;
            value.AttachTo(this);
            variables = value;
        }
    }
    public List<SetupInstruction> SetupInstructions
    {
        get => setupInstructions ??= (Xml.Element("SetupInstructions")?.Elements("SetupInstruction") ?? [])
            .Select(definition =>
            {
                var step = SetupInstruction.FromXml(definition);
                step.Application = this;
                return step;
            }).ToList();
        set => setupInstructions = value ?? [];
    }

    private XElement ExportDefinition()
    {
        if (setupInstructions is not null)
        {
            var instructions = new XElement("SetupInstructions", setupInstructions.Select(step => step.ToXml()));
            if (Xml.Element("SetupInstructions") is { } existing)
                existing.ReplaceWith(instructions);
            else
                Xml.Add(instructions);
        }
        return Xml;
    }

    public void Save()
    {
        if (imported)
        {
            SaveImports([this]);
            return;
        }
        var destination = WritableResultPath();
        if (File.Exists(destination + ".delete") || ScriptJobImports.ClearsWorkspace(destination))
            throw new InvalidOperationException("The script already deleted this job.");
        BackupFile.SaveXml(new XDocument(new XElement(ExportDefinition())), destination);
    }

    public void Delete() => File.WriteAllText(WritableResultPath() + ".delete", "");

    public static void DeleteAll() => ScriptJobImports.StageClear(ScriptResultPath());

    public void Hydrate(IDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            values[reader.GetName(i)] = reader.GetValue(i) switch
            {
                DBNull => null,
                DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
                DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
                byte[] bytes when bytes.Length == 16 && reader.GetName(i).Equals("JobGuid", StringComparison.OrdinalIgnoreCase)
                    => new Guid(bytes).ToString(),
                var value => Convert.ToString(value, CultureInfo.InvariantCulture),
            };
        }
        var job = LegacyWorkspaceImport.ReadJobRow(values);
        Guid = (Guid)job.Attribute("Guid")!;
        foreach (var field in job.Elements())
            Xml.SetElementValue(field.Name, field.Value);
        foreach (var attribute in new[] { ChangeIndicator.NameAttribute, ChangeIndicator.ValueAttribute })
            Xml.SetAttributeValue(attribute, (string?)job.Attribute(attribute));
    }

    private string WritableResultPath() => writable && !imported ? ScriptResultPath()
        : throw new InvalidOperationException("Only the current workspace job can be saved or deleted by a script.");

    internal static string SetupIdentity(XElement job) =>
        System.Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id.ToString("D")
            : Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes((string?)job.Element("Name") ?? ""));

    public void Install(BackgroundWorker? worker)
        => InstallAsync(() => worker?.CancellationPending == true, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();

    internal async Task InstallAsync(Func<bool> isCanceled, Action<string> log, CancellationToken token)
    {
        var identity = SetupIdentity(Xml);
        if (ScriptHook.GetSetupChain().Split(',').Contains(identity))
            throw new InvalidOperationException("A job cannot run its own setup recursively.");
        if (isCanceled())
            return;
        ExportDefinition();
        if (!SetupPlan.HasEnabled(Xml))
            return;
        var package = File.Exists(CurrentLocation) ? CurrentLocation : BackupFile.PreviousPath(Xml, startupPath);
        var plan = await SetupPlan.BuildAsync(Xml, package, token, log, startupPath, resolveAtExecution: true);
        await SetupPlan.ExecuteAsync(plan, token, log, isCanceled);
    }

    internal void RunSetupInstruction(XElement instruction) =>
        RunSetupInstructionAsync(instruction, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();

    internal async Task RunSetupInstructionAsync(XElement instruction, Action<string> log, CancellationToken token)
    {
        if ((string?)instruction.Attribute(SetupPlan.InstructionType) == nameof(CustomSetupInstruction)
            && ScriptHook.GetSetupChain().Split(',').Contains(SetupIdentity(Xml)))
            throw new InvalidOperationException("A job cannot run its own setup commands recursively.");
        var package = File.Exists(CurrentLocation) ? CurrentLocation : BackupFile.PreviousPath(Xml, startupPath);
        var plan = await SetupPlan.BuildAsync(Xml, package, token, log, startupPath, instruction);
        await SetupPlan.ExecuteAsync(plan, token, log);
    }

    internal static string ScriptResultPath() =>
        Environment.GetEnvironmentVariable("KETARIN_SCRIPT_RESULT") is { Length: > 0 } destination
            ? destination : throw new InvalidOperationException("No writable script job context.");

    public static ApplicationJob[] LoadFromXml(string xml) => ReadJobs(xml, imported: false);

    public static ApplicationJob[] ImportFromXml(string fileName) => ImportFromXmlString(File.ReadAllText(fileName), true);

    public static ApplicationJob[] ImportFromXmlString(string xml, bool save)
    {
        var jobs = ReadJobs(xml, imported: true);
        if (save)
            SaveImports(jobs);
        return jobs;
    }

    private static void SaveImports(ApplicationJob[] jobs)
    {
        if (jobs.Length == 0)
            return;
        var result = ScriptResultPath();
        foreach (var job in jobs)
        {
            if (job.Guid == Guid.Empty)
                job.Guid = Guid.NewGuid();
        }
        ScriptJobImports.Stage(result, jobs.Select(job => job.ExportDefinition()));
    }

    private static ApplicationJob[] ReadJobs(string xml, bool imported) => WrapJobs(BackupFile.ReadXml(xml), imported);

    private static ApplicationJob[] WrapJobs(XDocument document, bool imported)
    {
        if (UrlVariable.ScriptGlobals is { } shared)
            SharedVariables.Attach(document, new XElement(shared));
        return document.Root!.Elements("ApplicationJob")
            .Select(job => new ApplicationJob(job, null, ScriptStartupPath, writable: imported, imported: imported)).ToArray();
    }

    public static ApplicationJob? ImportFromTemplateOrXml(object? owner, string fileName, ApplicationJob[] appsToCheckForUpdates) =>
        ImportFromTemplateOrXml(owner, fileName, appsToCheckForUpdates, isString: false);

    public static ApplicationJob? ImportFromTemplateOrXml(object? owner, string xml, ApplicationJob[] appsToCheckForUpdates, bool isString)
    {
        var document = BackupFile.ReadXml(isString ? xml : File.ReadAllText(xml));
        var matching = appsToCheckForUpdates.Where(job => job.writable && !job.imported && JobTemplate.CanRefresh(job.Xml, document)).ToArray();
        if (matching.Length > 0 && TemplateRefreshPrompt is { } confirm)
        {
            var choice = confirm(owner, matching.Length);
            if (choice is null)
                return null;
            if (choice == true)
            {
                foreach (var job in matching)
                {
                    JobTemplate.Refresh(job.Xml, document);
                    job.variables = new UrlVariableCollection(job, job.startupPath);
                    job.setupInstructions = null;
                    job.Save();
                }
                return null;
            }
        }

        if (!JobTemplate.Fill(document, request => TemplateValuePrompt is { } prompt
                    ? prompt(owner, request) : request.DefaultValue ?? request.Options.FirstOrDefault(),
                UrlVariable.ScriptTemplateCategories, (job, variable) =>
                    Task.Run(() => JobTemplate.ResolveValueAsync(job, variable, CancellationToken.None)).GetAwaiter().GetResult()))
            return null;
        var importedJobs = WrapJobs(document, imported: true);
        SaveImports(importedJobs);
        return importedJobs.FirstOrDefault();
    }

    public static ApplicationJob ImportFromPad(string fileName) => new(PadImport.Read(fileName), null, ScriptStartupPath, imported: true);

    public static ApplicationJob ImportFromPad(HttpWebResponse response)
    {
        using var stream = response.GetResponseStream();
        return new ApplicationJob(PadImport.Read(stream), null, ScriptStartupPath, imported: true);
    }

    public static ApplicationJob? LoadOneFromXml(string xml) => LoadFromXml(xml).FirstOrDefault();

    public string GetXml() => new XElement("Jobs", new XElement(ExportDefinition())).ToString();
    public static string GetXml(IEnumerable<ApplicationJob> jobs, bool isTemplate, Encoding encoding)
    {
        var elements = jobs.Select(job => job.ExportDefinition());
        var document = isTemplate ? JobTemplate.Export(elements) : new XDocument(new XElement("Jobs",
            elements.Select(element => new XElement(element))));
        return $"{new XDeclaration("1.0", encoding.WebName, null)}{Environment.NewLine}{document}";
    }
    public override string ToString() => Name;

    public bool MatchesSearchCriteria(string[] subjects, Dictionary<string, string> customColumns)
    {
        var fields = new[] { Name, Category, TargetPath }.Concat(customColumns.Values.Select(expression =>
            Variables.ReplaceAllInString(expression, DateTime.MinValue, "", onlyCachedContent: true))).ToArray();
        return JobSearch.Matches(Xml, subjects, fields);
    }

    public string GetTargetFile(WebResponse netResponse, string alternateFileName)
    {
        ArgumentNullException.ThrowIfNull(netResponse);
        return GetTargetFileAsync(netResponse.ResponseUri, netResponse.SupportsHeaders ? netResponse.Headers["Content-Disposition"] : null,
            alternateFileName, ResponseDate(netResponse), Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();
    }

    internal async Task<string> GetTargetFileAsync(Uri? responseUri, string? contentDisposition, string? alternateFileName,
        DateTimeOffset? modified, Action<string> log, CancellationToken token)
    {
        ContentDispositionHeaderValue.TryParse(contentDisposition, out var disposition);
        var name = TargetPathPreview.FileName(responseUri, disposition);
        if (name.Length == 0)
            name = Path.GetFileName(alternateFileName) ?? "";
        using var client = JobVariables.CreateClient(Xml);
        var variables = new JobVariables(client, Xml, log, startupPath: startupPath);
        return await TargetPathPreview.ResolveOutputAsync(Xml, variables, name, modified?.LocalDateTime, startupPath, token);
    }

    public bool RequiresDownload(WebResponse? netResponse, string? targetFile)
        => RequiresDownloadAsync(netResponse is not null, netResponse?.ContentLength, ResponseDate(netResponse), targetFile,
            Console.WriteLine, CancellationToken.None, writable ? Save : null).GetAwaiter().GetResult();

    internal async Task<bool> RequiresDownloadAsync(bool hasResponse, long? size, DateTimeOffset? modified,
        string? targetFile, Action<string> log, CancellationToken token, Action? save)
    {
        if (!string.IsNullOrEmpty(targetFile) && !File.Exists(targetFile) && DeletePreviousFile && File.Exists(CurrentLocation))
            targetFile = CurrentLocation;
        if (!string.IsNullOrEmpty(targetFile) && !File.Exists(targetFile) && !IgnoreFileInformation)
            return true;
        using var client = JobVariables.CreateClient(Xml);
        var variables = new JobVariables(client, Xml, log, startupPath: startupPath);
        if (await ChangeIndicator.ResolveAsync(Xml, variables, token) is { } indicator)
        {
            var previous = ChangeIndicator.Previous(Xml, indicator.Name);
            if (previous != indicator.Value)
            {
                ChangeIndicator.Save(Xml, indicator);
                save?.Invoke();
            }
            if (previous is not null)
                return previous != indicator.Value;
        }
        if (File.Exists(targetFile) && await DownloadChecksum.ReadAsync(Xml, variables, token, forCheck: true) is { } checksum)
        {
            var hash = await DirectDownload.HashFileAsync(targetFile!, token);
            return !await checksum.MatchesAsync(targetFile!, hash, token);
        }
        if (!hasResponse || string.IsNullOrEmpty(targetFile))
            return false;
        return FileUpdateCheck.CompareMetadata(Xml, targetFile, size >= 0 ? size : null,
            modified, TimeSpan.Zero).Comparison == 1;
    }

    public static DateTime GetLastModified(WebResponse? netResponse) =>
        ResponseDate(netResponse)?.LocalDateTime ?? (netResponse is HttpWebResponse ? DateTime.Now : DateTime.MaxValue);

    private static DateTimeOffset? ResponseDate(WebResponse? response) =>
        response is FtpWebResponse ftp && ftp.LastModified != DateTime.MinValue ? new DateTimeOffset(ftp.LastModified)
        : response is { SupportsHeaders: true } && DateTimeOffset.TryParse(response.Headers["Last-Modified"],
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var modified)
            ? modified : null;

    public void ExecutePostUpdateCommands() =>
        ExecutePostUpdateCommandsAsync(Environment.CurrentDirectory, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();

    internal async Task ExecutePostUpdateCommandsAsync(string workingDirectory, Action<string> log, CancellationToken token)
    {
        var identity = SetupIdentity(Xml);
        if (ScriptHook.GetPostCommandChain().Split(',').Contains(identity))
            throw new InvalidOperationException("A job cannot run its own post-update commands recursively.");
        var workspace = Xml.Document;
        foreach (var hook in new[] { ScriptHook.ReadGlobal(Xml, before: false), ScriptHook.Read(Xml, before: false) })
        {
            if (workspace is not null && Xml.Document is null)
                break;
            if (hook is not null)
                await hook.RunAsync(Xml, CurrentLocation, null, token, log, workingDirectory: workingDirectory);
        }
    }

    internal const string PostCommandChain = "KETARIN_POST_COMMAND_CHAIN";

    public string GetXmlWithoutGlobalVariables()
    {
        var copy = new XElement(ExportDefinition());
        var globalContext = new XElement("ApplicationJob");
        _ = new XElement("Jobs", globalContext, new XElement("GlobalVariables",
            SharedVariables.ForJob(Xml).Select(item => new XElement(item))));
        using var client = JobVariables.CreateClient(globalContext);
        var resolver = new JobVariables(client, globalContext, _ => { }, cachedOnly: true);
        var fields = copy.Elements("FixedDownloadUrl").Concat(copy.Descendants("UrlVariable")
            .SelectMany(variable => variable.Elements().Where(field => field.Name.LocalName is "Url" or "TextualContent")));
        foreach (var field in fields)
            field.Value = resolver.ExpandAsync(field.Value, CancellationToken.None, keepUnknown: true,
                onlyDefinedVariables: true).GetAwaiter().GetResult();
        return new XElement("Jobs", copy).ToString();
    }

    private string Text(string name) => (string?)Xml.Element(name) ?? "";
    private bool Flag(string name) => bool.TryParse(Text(name), out var value) && value;
    private DateTime? Date(string name) => DateTime.TryParse(Text(name), out var value) ? value : null;
    private T EnumField<T>(string name, T fallback = default) where T : struct, Enum =>
        Enum.TryParse<T>(Text(name), ignoreCase: true, out var value) ? value : fallback;

    internal class UrlVariableCollection : IReadOnlyDictionary<string, UrlVariable>
    {
        private readonly string startupPath;
        private readonly Dictionary<string, UrlVariable> local;
        private readonly XElement items;
        private ApplicationJob? attachedJob;
        private bool IsGlobal => this is UrlVariable.GlobalUrlVariableCollection;
        protected XElement GlobalItems => items;

        public UrlVariableCollection() : this(null) { }

        public UrlVariableCollection(ApplicationJob? parent)
            : this(parent, parent?.startupPath ?? ScriptStartupPath, new XElement("Variables")) { }

        internal UrlVariableCollection(ApplicationJob job, string startupPath)
            : this(job, startupPath, job.Xml.Element("Variables") ?? new XElement("Variables"))
        {
            attachedJob = job;
        }

        protected UrlVariableCollection(ApplicationJob? parent, string startupPath, XElement items)
        {
            Parent = parent;
            this.startupPath = startupPath;
            this.items = items;
            local = ReadVariables(items.Elements("item"));
            foreach (var variable in local.Values)
                variable.Parent = this;
        }

        internal void AttachTo(ApplicationJob job)
        {
            Parent = job;
            attachedJob = job;
            if (ReferenceEquals(items.Parent, job.Xml))
                return;
            job.Xml.Element("Variables")?.Remove();
            AttachItems();
        }

        private void AttachItems()
        {
            if (attachedJob is null || ReferenceEquals(items.Parent, attachedJob.Xml))
                return;
            if (items.Parent is not null)
            {
                items.AddBeforeSelf(new XElement(items));
                items.Remove();
            }
            items.Name = "Variables";
            attachedJob.Xml.Add(items);
        }

        internal static Dictionary<string, UrlVariable> ReadVariables(IEnumerable<XElement> items)
        {
            var result = new Dictionary<string, UrlVariable>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (SharedVariables.Name(item) is { } name && item.Element("value")?.Element("UrlVariable") is { } xml)
                    result.TryAdd(name, new UrlVariable(name, xml));
            }
            return result;
        }

        public int Count => local.Count;
        public IEnumerable<string> Keys => local.Keys;
        public IEnumerable<UrlVariable> Values => local.Values;
        public UrlVariable this[string key]
        {
            get => local[key];
            set
            {
                if (local.TryGetValue(key, out var current) && ReferenceEquals(current, value))
                    return;
                AttachItems();
                var detached = value.Definition.Parent is null;
                var definition = detached ? value.Definition : new XElement(value.Definition);
                var item = new XElement("item", new XElement("key", new XElement("string", key)),
                    new XElement("value", definition));
                var previous = items.Elements("item").FirstOrDefault(entry => SharedVariables.Name(entry) == key);
                if (previous is null)
                    items.Add(item);
                else
                    previous.ReplaceWith(item);
                var variable = detached ? value : new UrlVariable(key, definition);
                variable.Parent = this;
                local[key] = variable;
            }
        }

        public void Add(string key, UrlVariable variable)
        {
            if (ContainsKey(key))
                throw new ArgumentException($"A variable named '{key}' already exists.", nameof(key));
            this[key] = variable;
        }

        public bool Remove(string key)
        {
            if (!local.Remove(key))
                return false;
            items.Elements("item").Where(item => SharedVariables.Name(item) == key).Remove();
            return true;
        }

        public void Clear()
        {
            local.Clear();
            items.Elements("item").Remove();
        }

        public ApplicationJob? Parent { get; set; }
        public bool ContainsKey(string key) => local.ContainsKey(key);
        public bool TryGetValue(string key, out UrlVariable value) => local.TryGetValue(key, out value!);
        public bool HasVariableBeenDownloaded(string name) => name != "version"
            && local.TryGetValue(name, out var variable) && variable.DownloadCount > 0;
        public void ResetDownloadCount()
        {
            foreach (var variable in local.Values)
                variable.DownloadCount = 0;
        }
        internal void MarkFetched(string name)
        {
            if (local.TryGetValue(name, out var variable))
                variable.DownloadCount++;
        }
        public IEnumerator<KeyValuePair<string, UrlVariable>> GetEnumerator() => local.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public string ReplaceAllInString(string value) => Expand(value, null, null, false, false);

        public string ReplaceAllInString(string value, DateTime fileDate, string filename,
            bool onlyCachedContent, bool skipGlobalVariables = false) =>
            Expand(value, fileDate, filename, onlyCachedContent, skipGlobalVariables);

        private string Expand(string value, DateTime? fileDate, string? filename, bool onlyCachedContent, bool skipGlobalVariables)
        {
            var context = Parent?.Xml;
            if (IsGlobal || context is null)
            {
                context = new XElement("ApplicationJob", new XElement("Variables", items.Elements("item")));
            }
            else if (!ReferenceEquals(items.Parent, context))
            {
                context = ApplicationJob.Snapshot(context).Element("ApplicationJob")!;
                context.Element("Variables")?.Remove();
                context.Add(new XElement("Variables", items.Elements("item")));
            }
            using var client = JobVariables.CreateClient(context);
            var resolver = new JobVariables(client, context, cachedOnly: onlyCachedContent,
                skipGlobalVariables: skipGlobalVariables || IsGlobal || Parent is null, startupPath: Parent?.startupPath ?? startupPath)
                { FileDate = fileDate, VariableFetched = MarkFetched };
            resolver.SetSetupFile(Parent?.CurrentLocation ?? "");
            if (!string.IsNullOrEmpty(filename))
                resolver.SetResponseFileName(filename);
            return resolver.ExpandAsync(value ?? "", CancellationToken.None, keepUnknown: true,
                onlyDefinedVariables: IsGlobal).GetAwaiter().GetResult();
        }
    }
}

internal sealed class UrlVariable(string name, XElement xml) : ICloneable
{
    public enum Type { StartEnd, RegularExpression, Textual }
    private static ApplicationJob? scriptJob;
    private static GlobalUrlVariableCollection? globals;
    private static XElement? initialGlobals;

    internal static void SetScriptJob(ApplicationJob job)
    {
        scriptJob = job;
        initialGlobals = ScriptGlobals is { } items ? new XElement(items) : null;
        globals = null;
    }
    internal static XElement? ScriptGlobals => scriptJob?.Xml.Parent?.Element("GlobalVariables");
    internal static string[] ScriptTemplateCategories => scriptJob?.Xml.Parent?.Element("TemplateCategories")
        ?.Elements("Category").Select(item => item.Value).ToArray() ?? [];

    public static GlobalUrlVariableCollection GlobalVariables => globals ??= CreateGlobalCollection();
    private static string SavedGlobalsPath => ApplicationJob.ScriptResultPath() + ".globals";

    public static void ReloadGlobalVariables()
    {
        if (ScriptGlobals is not { } current || initialGlobals is null)
            return;
        var path = SavedGlobalsPath;
        var snapshot = File.Exists(path) ? XElement.Load(path) : initialGlobals;
        current.ReplaceWith(new XElement(snapshot));
        globals = null;
    }

    private static GlobalUrlVariableCollection CreateGlobalCollection()
    {
        var job = scriptJob ?? throw new InvalidOperationException("No script job context.");
        var items = ScriptGlobals!;
        return new GlobalUrlVariableCollection(job, items);
    }

    internal sealed class GlobalUrlVariableCollection(ApplicationJob? job, XElement items)
        : ApplicationJob.UrlVariableCollection(job,
            Environment.GetEnvironmentVariable("KETARIN_STARTUP_DIRECTORY") ?? AppContext.BaseDirectory, items)
    {
        public GlobalUrlVariableCollection() : this(null, new XElement("GlobalVariables")) { }

        public void Save()
        {
            var snapshot = new XElement(GlobalItems) { Name = "GlobalVariables" };
            BackupFile.SaveXml(new XDocument(snapshot), SavedGlobalsPath);
        }
    }

    public UrlVariable() : this("", new XElement("UrlVariable", new XElement("VariableType", Type.Textual))) { }

    public UrlVariable(string name, ApplicationJob.UrlVariableCollection parent)
        : this(name, new XElement("UrlVariable", new XElement("VariableType", Type.StartEnd))) => Parent = parent;

    internal XElement Definition => xml;
    internal int DownloadCount { get; set; }
    public ApplicationJob.UrlVariableCollection? Parent { get; set; }
    public string Name { get => (string?)xml.Element("Name") ?? name; set => xml.SetElementValue("Name", value); }
    public Type VariableType
    {
        get => Enum.TryParse<Type>((string?)xml.Element("VariableType"), out var type)
            ? type : string.IsNullOrEmpty(Url) ? Type.Textual : Type.StartEnd;
        set => xml.SetElementValue("VariableType", value);
    }
    public bool RegexRightToLeft
    {
        get => bool.TryParse(Read("RegexRightToLeft"), out var value) && value;
        set => xml.SetElementValue("RegexRightToLeft", value);
    }
    public string RegexMatchIndex
    {
        get => (string?)xml.Element("RegexMatchIndex") ?? "1";
        set => xml.SetElementValue("RegexMatchIndex", value);
    }
    public bool IsEmpty => string.IsNullOrEmpty(Url) && VariableType != Type.Textual;
    public string ExpandedUrl => Parent?.ReplaceAllInString(Url) ?? Url;
    public string ExpandedRegex => Parent?.ReplaceAllInString(Regex) ?? Regex;
    public Regex? CreateRegex()
    {
        if (VariableType != Type.RegularExpression || Regex.Length == 0)
            return null;
        try
        {
            return new Regex(ExpandedRegex, RegexOptions.Singleline | RegexOptions.IgnoreCase
                | (RegexRightToLeft ? RegexOptions.RightToLeft : RegexOptions.None), TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
    public string Url { get => Read("Url"); set => xml.SetElementValue("Url", value); }
    public string Regex { get => Read("Regex"); set => xml.SetElementValue("Regex", value); }
    public string StartText { get => Read("StartText"); set => xml.SetElementValue("StartText", value); }
    public string EndText { get => Read("EndText"); set => xml.SetElementValue("EndText", value); }
    public string TextualContent { get => Read("TextualContent"); set => xml.SetElementValue("TextualContent", value); }
    public string CachedContent
    {
        get => (string?)xml.Element("CachedContent") ?? (Parent is GlobalUrlVariableCollection ? TextualContent : "");
        set
        {
            xml.SetElementValue("CachedContent", value);
            if (Parent is GlobalUrlVariableCollection && string.IsNullOrEmpty(Url))
            {
                VariableType = Type.Textual;
                TextualContent = value;
            }
            else if (VariableType == Type.Textual && xml.Element("TextualContent") is null)
                TextualContent = value;
        }
    }
    public string PostData { get => Read("PostData"); set => xml.SetElementValue("PostData", value); }

    public object Clone() => new UrlVariable(Name, new XElement(xml)) { Parent = Parent, DownloadCount = DownloadCount };
    public override string ToString() => Name;

    public static bool IsVariableUsedInString(string name, string? formatString) =>
        JobVariables.Placeholder.Matches(formatString ?? "").Any(match => match.Groups[1].Value == name);

    public static string Replace(string? formatString, string varname, string? content, ApplicationJob? context = null)
    {
        var job = context?.Xml ?? new XElement("ApplicationJob");
        using var client = JobVariables.CreateClient(job);
        var resolver = new JobVariables(client, job);
        resolver.SetVariableValue(varname, content ?? "");
        return resolver.ExpandAsync(formatString ?? "", CancellationToken.None, keepUnknown: true, onlyVariable: varname)
            .GetAwaiter().GetResult();
    }

    public string GetExpandedTextualContent(DateTime fileDate) =>
        Parent?.ReplaceAllInString(TextualContent, fileDate, "", onlyCachedContent: false) ?? TextualContent;

    public string ReplaceInString(string value) => ReplaceInString(value, DateTime.MinValue, onlyCached: false);

    public string ReplaceInString(string value, DateTime fileDate, bool onlyCached)
    {
        if (!IsVariableUsedInString(Name, value))
            return value;
        if (onlyCached)
            return xml.Element("CachedContent") is null ? value : Replace(value, Name, CachedContent, Parent?.Parent);
        if (IsEmpty)
            return value;
        if (VariableType == Type.Textual)
        {
            CachedContent = GetExpandedTextualContent(fileDate);
            return Replace(value, Name, CachedContent, Parent?.Parent);
        }

        var original = Parent?.Parent?.Xml ?? new XElement("ApplicationJob");
        var job = new XElement(original);
        var definitions = job.Element("Variables");
        if (definitions is null)
        {
            definitions = new XElement("Variables");
            job.Add(definitions);
        }
        definitions.Elements("item").Where(item => SharedVariables.Name(item) == Name).Remove();
        var definition = new XElement(xml);
        definitions.Add(new XElement("item", new XElement("key", new XElement("string", Name)),
            new XElement("value", definition)));
        _ = new XDocument(new XElement("Jobs", job, DownloadOptions.ForJob(original),
            new XElement("GlobalVariables", SharedVariables.ForJob(original))));
        using var client = JobVariables.CreateClient(job);
        var resolver = new JobVariables(client, job)
        {
            FileDate = fileDate == DateTime.MinValue ? null : fileDate,
            VariableFetched = name =>
            {
                if (name == Name)
                    DownloadCount++;
                else
                    Parent?.MarkFetched(name);
            },
        };
        var result = resolver.ExpandAsync(value, CancellationToken.None, keepUnknown: true, onlyVariable: Name)
            .GetAwaiter().GetResult();
        if (definition.Element("CachedContent") is { } cached)
            CachedContent = cached.Value;
        return result;
    }

    public void Hydrate(IDataReader reader)
    {
        string Text(string key) => reader[key] as string ?? "";
        Name = Text("VariableName");
        StartText = Text("StartText");
        EndText = Text("EndText");
        Url = Text("Url");
        Regex = Text("RegularExpression");
        xml.SetElementValue("CachedContent", reader["CachedContent"] as string);
        VariableType = (Type)Convert.ToInt32(reader["VariableType"], CultureInfo.InvariantCulture);
        TextualContent = Text("TextualContent");
        RegexRightToLeft = reader["RegexRightToLeft"] is not DBNull
            && Convert.ToBoolean(reader["RegexRightToLeft"], CultureInfo.InvariantCulture);
        PostData = Text("PostData");
    }

    public void Save(IDbTransaction transaction, Guid parentJobGuid)
    {
        LegacyScriptRows.SaveVariable(transaction, parentJobGuid, Name, Url, StartText, EndText, Regex,
            xml.Element("CachedContent")?.Value, (int)VariableType, TextualContent, RegexRightToLeft, PostData);
    }

    private string Read(string name) => (string?)xml.Element(name) ?? "";
}
