using System.Xml;
using System.Xml.Linq;

internal static class BackupFile
{
    internal static readonly XName CurrentVersionAttribute = XName.Get("currentVersion", "urn:ketarin:rewrite");

    internal static string SourceType(XElement job) =>
        ((string?)job.Element("SourceType"))?.Trim() is { Length: > 0 } source ? source : "FixedUrl";

    internal static bool IsEnabled(XElement job) =>
        !bool.TryParse((string?)job.Element("Enabled"), out var enabled) || enabled;

    internal static bool IsSharingDisabled(XElement job) =>
        bool.TryParse((string?)job.Element("CanBeShared"), out var enabled) && !enabled;

    internal static XDocument Open(string path)
    {
        XDocument document;
        if (JobDatabase.IsDatabase(path))
        {
            document = JobDatabase.Open(path);
        }
        else
        {
            using var input = File.OpenRead(path);
            document = ReadXml(input);
        }
        SharedVariables.Attach(document, SharedVariables.Read());
        return document;
    }

    internal static XDocument ReadXml(Stream input) => ReadXml(LoadXmlDocument(input));

    internal static XDocument ReadXml(string xml)
    {
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, SafeXmlSettings());
        return ReadXml(XDocument.Load(reader));
    }

    internal static XDocument LoadXmlDocument(Stream input)
    {
        using var reader = XmlReader.Create(input, SafeXmlSettings());
        return XDocument.Load(reader);
    }

    private static XmlReaderSettings SafeXmlSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    internal static XDocument ReadXml(XDocument document)
    {
        if (document.Root?.Name != "Jobs" && document.Root?.Name != "ApplicationJob")
            throw new InvalidDataException("Expected a Ketarin Jobs or ApplicationJob XML document.");
        if (document.Root.Name == "ApplicationJob")
            return new XDocument(new XElement("Jobs", document.Root));

        return document;
    }

    internal static void Save(XDocument document, string path, Action<string>? log = null)
    {
        if (JobDatabase.IsDatabase(path))
        {
            JobDatabase.Save(document, path, log);
            return;
        }

        SaveXml(document, path);
    }

    internal static async Task<T> SaveChangesAsync<T>(XDocument document, string path, Func<Task<T>> operation)
    {
        var before = document.ToString(SaveOptions.DisableFormatting);
        try
        {
            return await operation();
        }
        finally
        {
            if (before != document.ToString(SaveOptions.DisableFormatting))
                Save(document, path);
        }
    }

    internal static Task SaveChangesAsync(XDocument document, string path, Func<Task> operation) =>
        SaveChangesAsync(document, path, async () =>
        {
            await operation();
            return true;
        });

    internal static void Create(XDocument document, string path)
    {
        if (JobDatabase.IsDatabase(path))
            JobDatabase.Create(document, path);
        else if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            SaveXml(document, path, overwrite: false);
        else
            throw new InvalidDataException("Choose an .xml or .db destination.");
    }

    internal static void SaveXml(XDocument document, string path, bool overwrite = true)
    {
        var destination = Path.GetFullPath(path);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                document.Save(output);
            File.Move(temp, destination, overwrite);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal static string? PreviousPath(XElement job, string? startupPath = null)
    {
        var absolute = (string?)job.Element("PreviousLocation");
        if (absolute is not null)
            absolute = DriveMappings.Apply(job, absolute);
        var relative = (string?)job.Element("PreviousRelativeLocation");
        if (File.Exists(absolute) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            return absolute;
        var candidate = Path.GetFullPath(relative, startupPath ?? AppContext.BaseDirectory);
        return File.Exists(candidate) ? candidate : absolute;
    }

    internal static void RememberPreviousPath(XElement job, string path)
    {
        job.SetElementValue("PreviousLocation", path);
        var relative = Path.GetRelativePath(AppContext.BaseDirectory, path);
        job.SetElementValue("PreviousRelativeLocation", Path.IsPathRooted(relative) ? null : relative);
    }

    internal static bool RememberDownloadedFile(XElement job, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            return false;

        var size = file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var date = file.LastWriteTimeUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var changed = (string?)job.Element("PreviousLocation") != path
            || (string?)job.Element("LastFileSize") != size || (string?)job.Element("LastFileDate") != date;
        if (!changed)
            return false;

        RememberPreviousPath(job, path);
        job.SetElementValue("LastFileSize", size);
        job.SetElementValue("LastFileDate", date);
        return true;
    }

    internal static void RenameDownload(XElement job, string destination, string? workspace, Action<string>? log = null)
    {
        var source = PreviousPath(job);
        if (!File.Exists(source))
            throw new FileNotFoundException("The downloaded file is missing.", source);
        source = ValidateOutput(source!, workspace);
        destination = ValidateOutput(destination, workspace);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return;
        if (!BatchDownload.IsSafeFileName(Path.GetFileName(destination)))
            throw new InvalidDataException("Choose a valid downloaded filename.");
        if (job.Parent?.Elements("ApplicationJob").Any(other => !ReferenceEquals(other, job)
            && (DownloadVersions.References(other, source) || DownloadVersions.References(other, destination)
                || PreviousPath(other) is { Length: > 0 } path
                && string.Equals(Path.GetFullPath(path), source, StringComparison.OrdinalIgnoreCase))) == true)
            throw new InvalidDataException("Another job in this workspace uses this downloaded file.");

        var originalPath = (string?)job.Element("PreviousLocation");
        var originalRelativePath = (string?)job.Element("PreviousRelativeLocation");
        var sourceState = DirectDownload.GetStatePath(source);
        var destinationState = DirectDownload.GetStatePath(destination);
        if (DirectDownload.HasState(job, destination))
            throw new IOException("Download metadata already exists at the new location.");
        var storedState = JobDatabase.ReadDownloadState(job, source);
        bool databaseMoved = false;
        bool stateMoved = false;
        File.Move(source, destination);
        try
        {
            if (File.Exists(sourceState))
            {
                File.Move(sourceState, destinationState);
                stateMoved = true;
            }
            if (storedState is not null)
            {
                JobDatabase.WriteDownloadState(job, destination, storedState);
                databaseMoved = true;
                JobDatabase.WriteDownloadState(job, source, null);
            }
            RememberPreviousPath(job, destination);
            DownloadVersions.Rename(job, source, destination);
            if (workspace is not null)
                Save(job.Document!, workspace, log);
        }
        catch
        {
            File.Move(destination, source);
            job.SetElementValue("PreviousLocation", originalPath);
            DownloadVersions.Rename(job, destination, source);
            job.SetElementValue("PreviousRelativeLocation", originalRelativePath);
            if (stateMoved)
                File.Move(destinationState, sourceState);
            if (databaseMoved)
            {
                JobDatabase.WriteDownloadState(job, source, storedState);
                JobDatabase.WriteDownloadState(job, destination, null);
            }
            throw;
        }
    }

    internal static string ValidateOutput(string output, string? backup)
    {
        var path = Path.GetFullPath(output);
        if (backup is not null
            && (string.Equals(path, Path.GetFullPath(backup), StringComparison.OrdinalIgnoreCase)
                || string.Equals(DirectDownload.GetStatePath(path), Path.GetFullPath(backup), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Choose an output file separate from the backup.");

        return path;
    }
}
