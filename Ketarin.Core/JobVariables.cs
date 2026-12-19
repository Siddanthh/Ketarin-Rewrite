using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed partial class JobVariables(HttpClient client, XElement job, Action<string>? log = null, bool cachedOnly = false,
    bool skipGlobalVariables = false, string? startupPath = null, bool allowVariableScripts = true, bool preserveUncached = false, bool forUpdate = false)
{
    // Offline display expansion needs neither a socket handler nor a per-job cookie container.
    private static readonly HttpClient CachedClient = new(new CachedOnlyHandler());

    private sealed class CachedOnlyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("Cached expansion cannot perform network requests."));
    }

    internal static JobVariables Cached(XElement job, bool preserveUncached = false) =>
        new(CachedClient, job, _ => { }, cachedOnly: true, allowVariableScripts: false, preserveUncached: preserveUncached);

    internal static async Task<Uri> ResolveJobDownloadAsync(XElement job, CancellationToken token, Action<string>? log = null)
    {
        using var client = CreateClient(job);
        return await new JobVariables(client, job, log).ResolveDownloadAsync(token);
    }

    internal static async Task<string> ResolveJobValueAsync(XElement job, string variable, CancellationToken token, Action<string>? log = null)
    {
        using var client = CreateClient(job);
        return await new JobVariables(client, job, log).ResolveValueAsync(variable, token);
    }

    private readonly Action<string> writeLog = log ?? Console.WriteLine;
    internal static readonly Regex Placeholder = new(@"\{([a-zA-Z_][\w .+-]*)(?::((?:\{[0-9]+(?:,[0-9]*)?\\?\}|\\[\\:}]|[^{}\\]|\\(?![\\:}]))*))?\}");
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, string> ResolvedValues() => new Dictionary<string, string>(values, StringComparer.Ordinal);
    private readonly HashSet<string> unmatched = new(StringComparer.Ordinal);
    internal static volatile bool CacheFetchedPages = true;
    private readonly Dictionary<(Uri Url, bool Browser, int Delay), string> pages = new();

    private static readonly HashSet<string> DateParts = new(StringComparer.Ordinal)
    {
        "dd", "ddd", "dddd", "hh", "HH", "mm", "MM", "MMM", "MMMM", "ss", "tt", "yy", "yyyy", "zz", "zzz",
    };
    private readonly HashSet<string> resolving = new(StringComparer.Ordinal);
    private readonly DateTimeOffset expansionTime = DateTimeOffset.Now;
    internal Action<string>? VariableFetched { get; init; }
    internal bool ApplyVariableScriptChanges { get; init; } = true;

    public async Task<string> ResolveValueAsync(string name, CancellationToken cancellationToken, bool keepUnknown = false)
    {
        await ResolveAsync(name, cancellationToken, keepUnknown);
        var value = values[name];
        if (keepUnknown && !unmatched.Contains(name) && Placeholder.IsMatch(value))
            values.Remove(name);
        return value;
    }

    internal void SetSetupFile(string path)
    {
        setupFile = path;
        values["file"] = path;
        values.Remove("filesize");
    }

    internal void SetResponseFileName(string fileName) => responseFileName = fileName;

    private string? responseFileName;
    private string? setupFile;
    internal DateTime? FileDate { get; set; }
    private string StartupPath => startupPath ?? AppContext.BaseDirectory;
    private string? CurrentFile => setupFile ?? BackupFile.PreviousPath(job, StartupPath);

    internal void SetScriptUrl(Uri? url)
    {
        values["preupdate-url"] = url?.AbsoluteUri ?? "";
        if (url is not null)
        {
            values["url"] = url.AbsoluteUri;
            responseFileName = Path.GetFileName(url.AbsolutePath);
        }
    }

    internal async Task<string> ExpandAsync(string template, CancellationToken cancellationToken, bool keepUnknown = false,
        bool onlyDefinedVariables = false, string? onlyVariable = null)
    {
        var expanded = new System.Text.StringBuilder();
        var index = 0;
        foreach (Match match in Placeholder.Matches(template))
        {
            var name = match.Groups[1].Value;
            var function = match.Groups[2].Value.TrimStart(':');
            if (onlyVariable is not null && name != onlyVariable)
                continue;
            if (onlyDefinedVariables && !HasDefinition(name))
                continue;
            if (name == "f" && DateParts.Contains(function))
            {
                var path = CurrentFile;
                var fileDate = FileDate;
                if (!fileDate.HasValue && File.Exists(path))
                    fileDate = File.GetLastWriteTime(path);
                if (!fileDate.HasValue)
                {
                    if (keepUnknown) continue;
                    throw new InvalidDataException("A previous file is required for file date variables.");
                }
                expanded.Append(template.AsSpan(index, match.Index - index));
                expanded.Append(fileDate.Value.ToString(function));
                index = match.Index + match.Length;
                continue;
            }
            string value;
            if (name == "property" && function.Length > 0)
            {
                var separator = function.IndexOf(':');
                var property = separator < 0 ? function : function[..separator];
                value = ReadJobProperty(property);
                function = separator < 0 ? "" : function[(separator + 1)..];
            }
            else
            {
                if (keepUnknown && !(name == "url" && responseFileName is not null && function is "ext" or "basefile" or "filename" or "filenameWithoutExtension") && !values.ContainsKey(name)
                    && (!IsBuiltIn(name) || ((name is "file" or "filesize") && ReadFileVariable(name) is null))
                    && !HasDefinition(name)
                    && !(name == "version" && (HasNativeVersion(job) || !string.IsNullOrEmpty((string?)job.Element("CachedPadFileVersion")))))
                    continue;
                value = name == "url" && responseFileName is not null && function is "ext" or "basefile" or "filename" or "filenameWithoutExtension"
                    ? responseFileName
                    : await ResolveValueAsync(name, cancellationToken, keepUnknown);
                if (unmatched.Contains(name) || cachedOnly && preserveUncached && value == "{" + name + "}")
                    continue;
            }
            if (function is "ps" or "runpowershell")
            {
                if (cachedOnly)
                    throw new InvalidDataException("Cached variable expansion cannot execute scripts.");
                if (!allowVariableScripts)
                    throw new InvalidDataException("Variable scripts cannot run in this expansion context.");
                if (Environment.GetEnvironmentVariable("KETARIN_ALLOW_VARIABLE_SCRIPTS") != "1")
                    throw new InvalidDataException("PowerShell variable functions require KETARIN_ALLOW_VARIABLE_SCRIPTS=1.");
                var output = "";
                await new ScriptHook("Variable", "PowerShell", value)
                    .RunAsync(job, null, null, cancellationToken, writeLog, alreadyExpanded: true,
                        outputLine: line => output = line, applyScriptChanges: ApplyVariableScriptChanges);
                value = output;
            }
            else if (function.StartsWith("ifempty:", StringComparison.Ordinal))
            {
                if (value.Length == 0)
                {
                    var fallback = SplitArguments(function)[1];
                    if (fallback.Length > 0)
                        value = await ExpandAsync("{" + fallback + "}", cancellationToken, keepUnknown);
                }
            }
            else
            {
                value = ApplyFunction(value, function);
            }

            expanded.Append(template.AsSpan(index, match.Index - index));
            expanded.Append(value);
            index = match.Index + match.Length;
        }

        expanded.Append(template.AsSpan(index));
        return expanded.ToString();
    }

    internal void SetVariableValue(string name, string value) => values[name] = value;

    private string? ReadFileVariable(string name)
    {
        try
        {
            var path = CurrentFile;
            if (name == "file")
                return string.IsNullOrWhiteSpace(path) ? null : path;
            return File.Exists(path) ? new FileInfo(path).Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private string ReadJobProperty(string name) => name switch
    {
        "Guid" => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id.ToString("D") : Guid.Empty.ToString("D"),
        "CurrentLocation" => values.GetValueOrDefault("file") ?? BackupFile.PreviousPath(job) ?? "",
        "FileExists" => File.Exists(values.GetValueOrDefault("file") ?? BackupFile.PreviousPath(job)).ToString(),
        "DownloadSourceType" => BackupFile.SourceType(job),
        "Enabled" => BackupFile.IsEnabled(job).ToString(),
        "TargetIsFolder" => Path.EndsInDirectorySeparator((string?)job.Element("TargetPath")).ToString(),
        _ => job.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value ?? "",
    };

    private bool HasDefinition(string name) =>
        (job.Element("Variables")?.Elements("item") ?? []).Concat(skipGlobalVariables ? [] : SharedVariables.ForJob(job))
            .Any(item => SharedVariables.Name(item) == name);

    internal bool UsesPadVersionForIndicator =>
        BackupFile.SourceType(job) == "FixedUrl" && ChangeIndicator.Name(job) == "version"
        && !(job.Element("Variables")?.Elements("item").Any(item => SharedVariables.Name(item) == "version") ?? false)
        && (!string.IsNullOrEmpty((string?)job.Element("CachedPadFileVersion")) || !HasDefinition("version"));

    internal void RefreshPadVersion() => values.Remove("version");

    internal static bool HasNativeVersion(XElement job) => BackupFile.SourceType(job) is GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts
        or GitHubAdditionalSources.Archive or DotNetReleaseSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo;

    private async Task ResolveAsync(string name, CancellationToken cancellationToken, bool keepUnknown)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (values.ContainsKey(name))
            return;
        if (job.Element(DownloadVersions.SnapshotName) is { } snapshot && name is not ("file" or "filesize"))
        {
            var saved = snapshot.Elements("Value").FirstOrDefault(element => (string?)element.Attribute("name") == name);
            if (saved is not null)
            {
                if ((bool?)saved.Attribute("missing") == true)
                    throw new InvalidDataException($"Variable '{name}' was not resolved when the selected version was downloaded.");
                if ((bool?)saved.Attribute("template") == true)
                {
                    if (!resolving.Add(name))
                        throw new InvalidDataException($"Circular historical variable '{name}'.");
                    try { values[name] = await ExpandAsync(saved.Value, cancellationToken, keepUnknown); }
                    finally { resolving.Remove(name); }
                }
                else values[name] = saved.Value;
                return;
            }
            if (name == "version" || HasDefinition(name))
                throw new InvalidDataException($"Variable '{name}' is not available for the selected downloaded version.");
        }
        if (name == "version" && HasNativeVersion(job))
        {
            if (!cachedOnly)
                await ResolveDownloadAsync(cancellationToken);
            else
                values[name] = (string?)job.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion")
                    ?? (preserveUncached ? "{version}" : "");
            return;
        }
        if (DateParts.Contains(name) && !(job.Element("Variables")?.Elements("item") ?? [])
            .Any(item => SharedVariables.Name(item) == name))
        {
            values[name] = expansionTime.ToString(name);
            return;
        }
        if (TryReadTimeOffset(name, out var hours) || name == "time")
        {
            values[name] = expansionTime.AddHours(hours).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (VersionBuiltIns.Contains(name) && !HasDefinition(name))
        {
            var currentVersion = DownloadVersions.DownloadedVersion(job);
            values[name] = name switch
            {
                "downloadedversion" => currentVersion,
                "previousfile" => forUpdate ? BackupFile.PreviousPath(job) ?? "" : (string?)job.Element("PriorDownloadFile") ?? "",
                _ => forUpdate ? currentVersion : (string?)job.Element("PriorDownloadVersion") ?? "",
            };
            return;
        }
        var builtIn = name switch
        {
            "appname" => (string?)job.Element("Name") ?? "",
            "category" => (string?)job.Element("Category") ?? "",
            "appguid" => Guid.TryParse((string?)job.Attribute("Guid"), out var id) ? id.ToString("D").ToUpperInvariant() : "",
            "startuppath" => StartupPath,
            "root" => Path.GetPathRoot(StartupPath) ?? "",
            "file" when !(job.Element("Variables")?.Elements("item").Any(item => SharedVariables.Name(item) == "file") ?? false)
                => ReadFileVariable(name),
            "filesize" => ReadFileVariable(name),
            _ => null,
        };
        if (builtIn is not null)
        {
            values[name] = builtIn;
            return;
        }
        if (!resolving.Add(name))
            throw new InvalidDataException($"Circular dependency while resolving variable '{name}'.");
        if (resolving.Count > 64)
            throw new InvalidDataException("Variable nesting exceeds 64 levels.");

        try
        {
            var definitions = job.Element("Variables")?.Elements("item")
                .Where(item => (string?)item.Element("key")?.Element("string") == name)
                .Take(2).ToArray() ?? [];
            if (definitions.Length == 0 && name == "version" && (string?)job.Element("CachedPadFileVersion") is { Length: > 0 } pad)
            {
                values[name] = pad;
                return;
            }
            if (definitions.Length == 0 && !skipGlobalVariables)
                definitions = SharedVariables.ForJob(job)
                    .Where(item => (string?)item.Element("key")?.Element("string") == name)
                    .Take(2).ToArray() ?? [];

            var variable = definitions.Length == 1
                ? definitions[0].Element("value")?.Element("UrlVariable")
                : null;
            if (variable is null)
                throw new InvalidDataException($"Expected one definition for variable '{name}'.");

            var type = (string?)variable.Element("VariableType");
            var text = (string?)variable.Element("TextualContent") ?? "";
            var url = (string?)variable.Element("Url") ?? "";
            if (type == "Textual" || (type is null && url.Length == 0))
            {
                values[name] = await ExpandAsync(text, cancellationToken, keepUnknown);
                writeLog($"Resolved '{name}' from text.");
                return;
            }

            if (type is not ("RegularExpression" or "StartEnd" or "CssSelector" or "JsonPath"))
                throw new InvalidDataException($"Unsupported type '{type}' for variable '{name}'.");
            if (cachedOnly)
            {
                values[name] = (string?)variable.Element("CachedContent") ?? (preserveUncached ? "{" + name + "}" : "");
                return;
            }
            var uri = ParseVariableUrl(await ExpandAsync(url, cancellationToken), $"Variable '{name}'");
            var postFields = ParsePostFields((string?)variable.Element("PostData"));
            var isPost = postFields.Length > 0;
            var browser = UseBrowserForVariable(job, variable, name);
            async Task CacheExtractionAsync(string content)
            {
                if (type is "CssSelector" or "JsonPath")
                {
                    var expression = await ExpandAsync(type == "JsonPath" ? (string?)variable.Element("JsonPathExpression") ?? (string?)variable.Element("SelectorExpression") ?? "" : (string?)variable.Element("SelectorExpression") ?? "", cancellationToken, keepUnknown: true);
                    var value = StructuredExtraction.Extract(type, variable, content, expression);
                    if (value is null) throw new InvalidDataException($"No {type} match for variable '{name}': {DownloadRequest.SafeDisplayUrl(uri)}");
                    values[name] = value;
                    if (definitions[0].Parent?.Parent == job && (string?)variable.Element("CachedContent") != value)
                        variable.SetElementValue("CachedContent", value);
                    writeLog($"Resolved '{name}' using {type}.");
                    return;
                }
                var extraction = type == "StartEnd" ? TryExtractBetween(variable, content)
                    : await ExtractRegexAsync(name, variable, content, cancellationToken);
                if (extraction is not { } match)
                {
                    if (browser) throw new InvalidDataException($"Browser page did not contain variable '{name}': {DownloadRequest.SafeDisplayUrl(uri)}");
                    if (type == "RegularExpression")
                    {
                        values[name] = "";
                        return;
                    }
                    unmatched.Add(name);
                    values[name] = "{" + name + "}";
                    writeLog($"Could not find the delimiters for variable '{name}'.");
                    return;
                }
                var resolved = content.Substring(match.Start, match.Length);
                if (browser && string.IsNullOrWhiteSpace(resolved))
                    throw new InvalidDataException($"Browser page returned an empty value for variable '{name}': {DownloadRequest.SafeDisplayUrl(uri)}");
                values[name] = resolved;
                if (definitions[0].Parent?.Parent == job && (string?)variable.Element("CachedContent") != resolved)
                    variable.SetElementValue("CachedContent", resolved);
                writeLog($"Resolved '{name}' using {type}.");
            }
            var delay = browser ? BrowserDelay(variable) : 0;
            var pageKey = (uri, browser, delay);
            var cachePage = CacheFetchedPages && !isPost;
            if (!cachePage || !pages.TryGetValue(pageKey, out _))
            {
                string content;
                if (browser)
                {
                    using var request = await CreateVariableRequestAsync(uri, postFields, cancellationToken);
                    content = await ReadBrowserPageAsync(request, delay, cancellationToken);
                    writeLog($"Rendered '{name}' using WebView2: {DownloadRequest.SafeDisplayUrl(uri)}.");
                }
                else
                {
                using var response = await FetchVariablePageAsync(uri, postFields, cancellationToken);
                writeLog($"Fetched '{name}' from {uri.Host}: HTTP {(int)response.StatusCode}.");
                DownloadRequest.EnsureSuccess(response, uri);
                content = NormalizePage(await response.Content.ReadAsStringAsync(cancellationToken));
                }
                VariableFetched?.Invoke(name);
                if (!cachePage)
                {
                    await CacheExtractionAsync(content);
                    return;
                }
                pages[pageKey] = content;
            }
            await CacheExtractionAsync(pages[pageKey]);
        }
        finally
        {
            resolving.Remove(name);
        }
    }
}
