using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

internal static class LegacyWorkspaceImport
{
    // The legacy .NET Framework writer stores the timeout as a boxed Decimal.
    // Match only that fixed record layout and read its four Int32 fields.
    private static readonly byte[] DecimalRecordPrefix = Convert.FromHexString(
        "0001000000FFFFFFFF010000000000000004010000000E53797374656D2E446563696D616C0400000005666C616773026869026C6F036D69640000000008080808");

    internal static XDocument Create(IReadOnlyDictionary<string, List<Dictionary<string, string?>>> tables)
    {
        var root = new XElement("Jobs");
        var jobIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var seen = new HashSet<Guid>();
        var jobs = tables["jobs"].Select(row =>
        {
            var oldId = row.GetValueOrDefault("JobId");
            var guid = Id(row, "JobGuid");
            if (guid is null || guid == Guid.Empty)
            {
                if (string.IsNullOrWhiteSpace(oldId) || oldId == "0")
                    throw new InvalidDataException("A legacy job has an invalid GUID.");
                guid = Guid.NewGuid();
                row["JobGuid"] = guid.Value.ToString("D");
            }
            if (!seen.Add(guid.Value))
                throw new InvalidDataException($"More than one legacy job has GUID {guid}.");
            if (oldId is not null)
                jobIds.Add(oldId, guid.Value);
            return ReadJobRow(row);
        }).ToArray();
        Guid? VariableJobId(Dictionary<string, string?> row)
        {
            if (IsGlobalVariable(row))
                return Guid.Empty;
            return Id(row, "JobGuid") ?? (row.GetValueOrDefault("JobId") is { } oldId
                && jobIds.TryGetValue(oldId, out var mapped) ? mapped : null);
        }
        var variables = tables["variables"].Where(row => !string.IsNullOrWhiteSpace(Text(row, "VariableName")))
            .ToLookup(VariableJobId);
        var instructions = tables["setupinstructions"].ToLookup(row => Id(row, "JobGuid"));
        foreach (var job in jobs)
        {
            var id = (Guid)job.Attribute("Guid")!;
            job.Add(new XElement("Variables", variables[id].Select(Variable)),
                new XElement("SetupInstructions", instructions[id].OrderBy(step =>
                    int.TryParse(Text(step, "Position"), out var position) ? position : int.MaxValue).Select(Instruction)));
            root.Add(job);
        }

        var globals = variables[Guid.Empty].Select(Variable).ToArray();
        if (globals.Length > 0)
            root.Add(new XElement("GlobalVariables", globals));
        var listMembers = tables["setuplists_applications"].Where(row => Id(row, "JobGuid") is { } id && seen.Contains(id))
            .ToLookup(row => Id(row, "ListGuid"));
        root.Add(new XElement("InstallLists", tables["setuplists"].Select(list => new XElement("List",
            new XAttribute("Name", Text(list, "Name")), listMembers[Id(list, "ListGuid")].Select(member =>
                new XElement("Job", Text(member, "JobGuid")))))));
        root.Add(new XElement("Snippets", tables["snippets"].Select(row => new XElement("Snippet",
            Id(row, "SnippetGuid") is { } snippetId && snippetId != Guid.Empty ? new XAttribute("Guid", snippetId) : null,
            new XAttribute("Name", Text(row, "Name")), new XAttribute("Type", Shell(row.GetValueOrDefault("Type"))),
            Text(row, "Text")))));
        AddSettings(root, tables["settings"]);
        return new XDocument(root);
    }

    internal static XElement ReadJobRow(Dictionary<string, string?> row)
    {
        var id = Id(row, "JobGuid");
        if (id is null || id == Guid.Empty)
            throw new InvalidDataException("A legacy job has an invalid GUID.");
        var job = new XElement("ApplicationJob", new XAttribute("Guid", id.Value));
        foreach (var name in new[] { "TargetPath", "FixedDownloadUrl", "FileHippoId", "DateAdded", "LastUpdated",
                     "DownloadDate", "PreviousLocation", "PreviousRelativeLocation", "ExecuteCommand",
                     "ExecutePreCommand", "HttpReferer", "VariableChangeIndicator", "CachedPadFileVersion",
                     "SourceTemplate", "Category", "LastFileSize", "LastFileDate", "UserNotes", "WebsiteUrl", "UserAgent",
                     "HashVariable", "NumberOfRevisions" })
        {
            if (row.GetValueOrDefault(name) is { } value)
                job.Add(new XElement(name, value));
        }
        job.Add(new XElement("Name", Text(row, "ApplicationName")),
            new XElement("SourceType", Text(row, "SourceType") == "1" ? "FileHippo" : "FixedUrl"),
            new XElement("HashType", Text(row, "HashType") switch
            {
                "1" => "Md5", "2" => "Crc", "3" => "Sha1", "4" => "Sha256", "5" => "Sha512", _ => "None"
            }),
            new XElement("ExecuteCommandType", Shell(row.GetValueOrDefault("ExecuteCommandType"))),
            new XElement("ExecutePreCommandType", Shell(row.GetValueOrDefault("ExecutePreCommandType"))),
            new XElement("Enabled", Flag(row, "IsEnabled", true)),
            new XElement("CheckForUpdatesOnly", Flag(row, "CheckForUpdateOnly")));
        foreach (var flag in new[] { "DeletePreviousFile", "IgnoreFileInformation", "ExclusiveDownload", "CanBeShared", "ShareApplication" })
            job.Add(new XElement(flag, Flag(row, flag, flag == "CanBeShared")));
        if (row.GetValueOrDefault("VariableChangeIndicatorLastContent") is { } baseline
            && job.Element("VariableChangeIndicator")?.Value.Trim().Trim('{', '}') is { Length: > 0 } indicator)
            ChangeIndicator.Save(job, (indicator, baseline));
        return job;
    }

    internal static XElement Variable(Dictionary<string, string?> row)
    {
        var name = Text(row, "VariableName");
        var url = Text(row, "Url");
        var type = Text(row, "VariableType") switch
        {
            "1" => "RegularExpression", "2" => "Textual",
            "" when !row.ContainsKey("VariableType") && Text(row, "RegularExpression").Length != 0 => "RegularExpression",
            _ => "StartEnd",
        };
        var value = Text(row, "TextualContent");
        var cached = Text(row, "CachedContent");
        if (type != "Textual" && url.Length == 0 && cached.Length > 0)
            (type, value) = ("Textual", cached);
        return new XElement("item", new XElement("key", new XElement("string", name)),
            new XElement("value", new XElement("UrlVariable", new XElement("Name", name),
                new XElement("VariableType", type), new XElement("Url", url),
                new XElement("TextualContent", value), new XElement("CachedContent", cached),
                new XElement("StartText", Text(row, "StartText")), new XElement("EndText", Text(row, "EndText")),
                new XElement("Regex", Text(row, "RegularExpression")), new XElement("PostData", Text(row, "PostData")),
                new XElement("RegexRightToLeft", Flag(row, "RegexRightToLeft")))));
    }

    internal static bool IsGlobalVariable(Dictionary<string, string?> row) =>
        Id(row, "JobGuid") == Guid.Empty || (Id(row, "JobGuid") is null && Text(row, "JobId") == "0");

    private static XElement Instruction(Dictionary<string, string?> row)
    {
        var parsed = Parse(Text(row, "Data"));
        return new XElement("SetupInstruction",
            new XAttribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"), parsed.Name.LocalName),
            parsed.Elements().Select(element => new XElement(element)));
    }

    private static void AddSettings(XElement root, List<Dictionary<string, string?>> rows)
    {
        var settings = rows.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("SettingPath")))
            .GroupBy(row => Text(row, "SettingPath"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => Text(group.Last(), "SettingValue"), StringComparer.OrdinalIgnoreCase);
        AddSettings(root, settings);
    }

    internal static void AddSettings(XElement root, IReadOnlyDictionary<string, string> values)
    {
        var settings = values.ToDictionary(pair => pair.Key, pair => DecodeSetting(pair.Value), StringComparer.OrdinalIgnoreCase);
        if (settings.GetValueOrDefault("DefaultApplication") is { Length: > 0 } templateXml)
        {
            try
            {
                var template = Parse(templateXml);
                var job = template.Name == "ApplicationJob" ? template
                    : template.Name == "Jobs" ? template.Element("ApplicationJob") : null;
                if (job is not null)
                    root.Add(new XElement("JobDefaults", JobTemplate.Export([job]).Root!.Elements()));
            }
            catch (XmlException)
            {
                // An unreadable template can be discarded without losing the other legacy settings.
            }
        }
        var desktopView = new XElement("DesktopView");
        foreach (var (legacy, current) in new[]
        {
            ("Ketarin/ShowGroups", "GroupJobs"), ("Ketarin/ShowLog", "ShowLog"), ("Ketarin/AutoScroll", "AutoScrollJobs"),
            ("Ketarin/ShowStatusBar", "ShowStatusBar"), ("OpenWebsiteOnDoubleClick", "OpenWebsiteOnDoubleClick"),
            ("MinimizeToTray", "MinimizeToTray"),
        })
            if (bool.TryParse(settings.GetValueOrDefault(legacy), out var flag))
                desktopView.SetAttributeValue(current, flag);
        const string hotkeyPrefix = "Hotkey: ";
        foreach (var pair in settings.Where(pair => pair.Key.StartsWith(hotkeyPrefix, StringComparison.OrdinalIgnoreCase)))
            desktopView.Add(new XElement("Hotkey", new XAttribute("Action", pair.Key[hotkeyPrefix.Length..]), pair.Value));
        if (desktopView.HasAttributes || desktopView.HasElements)
            root.Add(desktopView);
        var downloads = new XElement("DownloadSettings");
        foreach (var name in new[] { "ThreadCount", "SegmentCount", "UpdateAtStartup",
                     "DefaultUserAgent", "AvoidDownloadingNonBinaryFiles", "CreateDatabaseBackups" })
        {
            if (settings.GetValueOrDefault(name) is { Length: > 0 } value)
                downloads.Add(new XElement(name, value));
        }
        if (TryReadTimeout(settings.GetValueOrDefault("ConnectionTimeout"), out var timeout))
            downloads.Add(new XElement("ConnectionTimeout", timeout));
        if (int.TryParse(settings.GetValueOrDefault("RetryCount"), out var attempts))
            downloads.Add(new XElement("RetryCount", Math.Clamp(attempts, 1, DownloadOptions.MaxRetries + 1) - 1));
        root.Add(downloads);
        var hooks = new XElement("GlobalHooks");
        foreach (var (legacy, current) in new[] { ("PreUpdateCommand", "ExecutePreCommand"),
                     ("DefaultCommand", "ExecuteCommand"), ("PostUpdateCommand", "ExecuteBatchCommand"),
                     ("UpdateFailedCommand", "ExecuteFailureCommand") })
        {
            if (settings.GetValueOrDefault(legacy) is { Length: > 0 } code)
                hooks.Add(new XElement(current, code), new XElement(current + "Type", Shell(settings.GetValueOrDefault(legacy + "Type"))));
        }
        root.Add(hooks);
        if (settings.GetValueOrDefault("CustomColumns") is { Length: > 0 } columns)
        {
            root.Add(new XElement("CustomColumns", Parse(columns).Elements("item").Select(item =>
                new XElement("Column", new XAttribute("Name", (string?)item.Element("key")?.Element("string") ?? ""),
                    (string?)item.Element("value")?.Element("string") ?? ""))));
        }
        else
        {
            var oldColumns = new XElement("CustomColumns");
            foreach (var (key, name) in new[] { ("CustomColumn", "Custom Value"), ("CustomColumn2", "Custom Value 2") })
                if (settings.GetValueOrDefault(key) is { Length: > 0 } expression)
                    oldColumns.Add(new XElement("Column", new XAttribute("Name", name), expression));
            if (oldColumns.HasElements)
                root.Add(oldColumns);
        }
    }

    private static bool TryReadTimeout(string? input, out int timeout)
    {
        timeout = 0;
        if (input is null)
            return false;
        const NumberStyles style = NumberStyles.Number & ~NumberStyles.AllowThousands;
        if (!decimal.TryParse(input, style, CultureInfo.InvariantCulture, out var seconds))
        {
            Span<byte> bytes = stackalloc byte[DecimalRecordPrefix.Length + 17];
            if (!Convert.TryFromBase64String(input, bytes, out var length) || length != bytes.Length
                || !bytes.StartsWith(DecimalRecordPrefix) || bytes[^1] != 0x0B)
                return false;
            var fields = bytes[DecimalRecordPrefix.Length..];
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(fields);
            var scale = (byte)(flags >> 16);
            if ((flags & 0x7F00FFFF) != 0 || scale > 28)
                return false;
            seconds = new decimal(BinaryPrimitives.ReadInt32LittleEndian(fields[8..]),
                BinaryPrimitives.ReadInt32LittleEndian(fields[12..]), BinaryPrimitives.ReadInt32LittleEndian(fields[4..]),
                (flags & 0x80000000) != 0, scale);
        }
        timeout = (int)Math.Clamp(decimal.Round(seconds), 1, 3600);
        return true;
    }

    private static string DecodeSetting(string value)
    {
        var separator = value.IndexOf(':');
        if (separator < 0)
            return value;
        return value[..separator] is "System.String" or "System.Int16" or "System.Int32" or "System.Int64"
            or "System.Decimal" or "System.Boolean" ? value[(separator + 1)..] : value;
    }

    private static XElement Parse(string text)
    {
        using var input = new StringReader(text);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XElement.Load(reader);
    }

    internal static string Shell(string? value) => value?.Trim() switch
    {
        "0" or "CS" => "CS", "2" or "PowerShell" => "PowerShell", "Python" => "Python", _ => "Batch"
    };

    private static Guid? Id(Dictionary<string, string?> row, string key) =>
        Guid.TryParse(row.GetValueOrDefault(key), out var id) ? id : null;

    private static string Text(Dictionary<string, string?> row, string key) => row.GetValueOrDefault(key) ?? "";

    private static bool Flag(Dictionary<string, string?> row, string key, bool fallback = false) =>
        row.GetValueOrDefault(key) is { } value ? value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;
}
