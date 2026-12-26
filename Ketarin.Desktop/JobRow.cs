using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace Ketarin.Desktop;

internal sealed class JobRow(XElement xml) : INotifyPropertyChanged
{
    public XElement Xml { get; } = xml;
    public string Name => (string?)Xml.Element("Name") ?? "(unnamed)";
    public string Category => (string?)Xml.Element("Category") ?? "";
    public string CategoryGroup => string.IsNullOrWhiteSpace(Category) ? "Uncategorized" : Category;
    public string Target => (string?)Xml.Element("TargetPath") ?? "";
    public string DisplayTarget { get; private set; } = (string?)xml.Element("TargetPath") ?? "";
    public string Version
    {
        get
        {
            if (DownloadVersions.RollbackActive(Xml))
                return DownloadVersions.DownloadedVersion(Xml);
            if (BackupFile.SourceType(Xml) is GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts or GitHubAdditionalSources.Archive
                or DotNetReleaseSource.Kind or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo)
                return (string?)Xml.Attribute(BackupFile.CurrentVersionAttribute.Namespace + "sourceVersion") ?? "";
            var item = Xml.Element("Variables")?.Elements("item")
                .FirstOrDefault(item => (string?)item.Element("key")?.Element("string") == "version");
            var variable = item?.Element("value")?.Element("UrlVariable");
            return (string?)variable?.Element("CachedContent")
                ?? (string?)Xml.Attribute(BackupFile.CurrentVersionAttribute)
                ?? (string?)variable?.Element("TextualContent") ?? (string?)Xml.Element("CachedPadFileVersion") ?? "";
        }
    }
    public DateTime? LastUpdated => DateTime.TryParse((string?)Xml.Element("LastUpdated"), out var date) ? date : null;
    public string Source => GitHubReleaseSource.Enabled(Xml) ? "GitHub Releases"
        : BackupFile.SourceType(Xml) switch
        {
            DotNetReleaseSource.Kind => "Microsoft .NET",
            GitHubAdditionalSources.Artifacts => "GitHub Actions artifacts",
            GitHubAdditionalSources.Archive => "GitHub repository archive",
            GitHubAdditionalSources.RawFile => "GitHub repository file",
            SourceForgeSource.Kind => "SourceForge",
            ForgeReleaseSource.GitLab => "GitLab Releases",
            ForgeReleaseSource.Forgejo => "Forgejo Releases",
            var kind => kind,
        };
    public bool Enabled => BackupFile.IsEnabled(Xml);
    public bool CheckOnly => bool.TryParse((string?)Xml.Element("CheckForUpdatesOnly"), out var check) && check;
    public string? OutputFolder { get; set; }
    public string Result { get; private set; } = "";
    private JobIndicator indicator;
    internal JobIndicator Indicator => indicator;
    internal bool IsDownloading => indicator == JobIndicator.Running && Result is "Fetching" or "Downloading" or "Verifying";
    internal bool DownloadedUpdate { get; private set; }
    internal event Action<JobRow>? StatusChanged;
    public ImageSource Icon => JobIcons.Get(DownloadedUpdate && indicator == JobIndicator.Success ? JobIndicator.Downloaded : indicator, IconFileName);
    internal ImageSource FileIcon => JobIcons.Get(JobIndicator.File, IconFileName);
    private string IconFileName => (string?)Xml.Element("PreviousLocation") is { Length: > 0 } prior ? prior : GuessFileName();
    public string IconDescription => Result.Length > 0 ? Result : Enabled ? "File type" : "Disabled";
    public int Progress { get; private set; }
    public bool IsIndeterminate { get; private set; }
    private long? savedSize = ReadSize(xml);
    private TransferStatus? status;
    private TransferRate? transferRate;
    private long? remoteSize;
    public long? Size => savedSize;
    public string SizeLabel => savedSize is { } size ? FormatSize(size) : "";
    internal void ReportRemoteSize(long? size) { remoteSize = size; NotifyResult(); }
    public Visibility ProgressVisibility => indicator == JobIndicator.Running || indicator == JobIndicator.Update && remoteSize.HasValue ? Visibility.Visible : Visibility.Collapsed;
    public bool ProgressActive => indicator == JobIndicator.Running;
    public string ProgressColor => status?.Phase switch
    {
        TransferPhase.Downloading => "#286DB5",
        TransferPhase.Verifying => "#A77C28",
        _ => "#7661AF",
    };
    public string ProgressLabel => !ProgressActive ? indicator == JobIndicator.Update && remoteSize is { } size ? FormatSize(size) : ""
        : status?.Phase switch
        {
            TransferPhase.Downloading when status.Value.Total is > 0 =>
                $"{FormatSize(status.Value.Received)} / {FormatSize(status.Value.Total.Value)} - {Progress}%",
            TransferPhase.Downloading => $"{FormatSize(status.Value.Received)} received",
            TransferPhase.Verifying => "Verifying...",
            _ => "Fetching...",
        };

    public string ProgressTooltip
    {
        get
        {
            if (!ProgressActive || status is not { Phase: TransferPhase.Downloading } update)
                return ProgressLabel;
            var speed = transferRate?.BytesPerSecond(Stopwatch.GetTimestamp());
            var speedText = speed is { } rate
                ? FormatSize(rate >= long.MaxValue ? long.MaxValue : (long)Math.Round(rate)) + "/s"
                : "Calculating...";
            var remaining = TransferRate.RemainingSeconds(update.Received, update.Total, speed);
            var eta = update.Total is not > 0 ? "Unknown (file size unavailable)"
                : remaining is { } seconds ? FormatEta(seconds)
                : speed == 0 ? "Waiting for data" : "Calculating...";
            return $"{ProgressLabel}\nSpeed: {speedText}\nETA: {eta}";
        }
    }

    private static string FormatEta(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds >= 100 * 86400) return "100+ days";
        var time = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, seconds)));
        if (time.TotalDays >= 1) return $"{time.Days}d {time.Hours:00}h";
        if (time.TotalHours >= 1) return $"{time.Hours}h {time.Minutes:00}m";
        if (time.TotalMinutes >= 1) return $"{time.Minutes}m {time.Seconds:00}s";
        return $"{time.Seconds}s";
    }

    // Refresh only the visible tooltip during stalled transfers, not every job.
    internal void RefreshProgressTooltip() => PropertyChanged?.Invoke(this, new(nameof(ProgressTooltip)));

    private static long? ReadSize(XElement job)
    {
        try
        {
            var path = BackupFile.PreviousPath(job);
            return File.Exists(path) ? new FileInfo(path!).Length : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / 1073741824d:0.##} GB",
        >= 1L << 20 => $"{bytes / 1048576d:0.##} MB",
        >= 1L << 10 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B",
    };

    private string GuessFileName()
    {
        if (Path.HasExtension(Target))
            return Target;
        return Uri.TryCreate((string?)Xml.Element("FixedDownloadUrl"), UriKind.Absolute, out var url) ? url.AbsolutePath : "";
    }

    internal bool MatchesSearch(string[] terms) => terms.Length == 0 || JobSearch.Matches(Xml,
        terms,
        new[] { Name, Category, Target }.Concat(CachedCustomValues), DisplayTarget, Version);

    internal string[] CachedCustomValues { get; set; } = [];

    public string[] CustomValues { get; private set; } = [];

    public void SetCustomValues(string[] values)
    {
        CustomValues = values;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomValues)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void RefreshDefinition() { savedSize = ReadSize(Xml); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); }

    public void RefreshDisplayTarget()
    {
        var display = Target;
        if (JobVariables.Placeholder.IsMatch(display))
        {
            try
            {
                var variables = JobVariables.Cached(Xml, preserveUncached: true);
                display = variables.ExpandAsync(display, CancellationToken.None, keepUnknown: true).GetAwaiter().GetResult();
            }
            catch (Exception error) when (CustomColumnValues.IsExpected(error)) { }
        }
        display = DriveMappings.Apply(Xml, display);
        if (DisplayTarget != display)
        {
            DisplayTarget = display;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTarget)));
        }
    }

    public void ReportTransfer(int? percent) { status = null; transferRate = null; ReportProgress("Downloading", percent); }
    internal void ReportTransferStatus(TransferStatus update)
    {
        if (!update.Restarted && status is { Phase: TransferPhase.Downloading } old && update.Phase == TransferPhase.Downloading && old.Total == update.Total && update.Received > 0 && old.Received > update.Received) return;
        if (update.Phase == TransferPhase.Fetching) remoteSize = null;
        if (update.Phase == TransferPhase.Downloading)
        {
            if (update.Restarted || status?.Phase != TransferPhase.Downloading || transferRate is null)
                transferRate = new TransferRate();
            transferRate.Record(update.Received, Stopwatch.GetTimestamp());
        }
        else transferRate = null;
        status = update;
        int? percent = update.Phase == TransferPhase.Downloading && update.Total is > 0 ? (int)Math.Clamp(update.Received * 100d / update.Total.Value, 0, 100) : null;
        ReportProgress(update.Phase.ToString(), percent);
    }

    public void ReportChecking() { remoteSize = null; transferRate = null; status = new(TransferPhase.Fetching); ReportProgress("Checking", null); }

    private void ReportProgress(string status, int? percent)
    {
        var previous = indicator;
        var phaseChanged = previous != JobIndicator.Running || Result != status;
        indicator = JobIndicator.Running;
        Result = status;
        Progress = percent ?? 0;
        IsIndeterminate = percent is null;
        if (phaseChanged)
            NotifyResult();
        else
            NotifyTransferProgress();
        if (previous != indicator)
            StatusChanged?.Invoke(this);
    }

    public void Report(string result, JobIndicator? state = null)
    {
        status = null;
        transferRate = null;
        savedSize = ReadSize(Xml);
        Result = result;
        Progress = 0;
        indicator = state ?? (result.Contains("fail", StringComparison.OrdinalIgnoreCase) ? JobIndicator.Failure
            : result.StartsWith("Update available", StringComparison.Ordinal) ? JobIndicator.Update
            : result is "Download check complete" or "Downloaded update" or "Setup complete" or "Up to date"
                ? JobIndicator.Success : JobIndicator.File);
        IsIndeterminate = false;
        if (indicator != JobIndicator.Update) remoteSize = null;
        DownloadedUpdate = result == "Downloaded update";
        RefreshDisplayTarget();
        NotifyResult();
        StatusChanged?.Invoke(this);
    }

    internal readonly record struct ResultSnapshot(string Result, JobIndicator Indicator, long? RemoteSize);

    internal ResultSnapshot? CaptureResult() => indicator != JobIndicator.Running && Result.Length > 0
        ? new(Result, indicator, remoteSize) : null;

    internal void RestoreResult(ResultSnapshot snapshot)
    {
        remoteSize = snapshot.RemoteSize;
        Report(snapshot.Result, snapshot.Indicator);
    }

    private static readonly PropertyChangedEventArgs[] TransferNotifications =
        [new(nameof(Progress)), new(nameof(IsIndeterminate)), new(nameof(ProgressLabel)), new(nameof(ProgressTooltip))];
    private static readonly PropertyChangedEventArgs[] ResultNotifications =
        [new(nameof(Result)), new(nameof(LastUpdated)), new(nameof(Version)), new(nameof(Icon)),
         new(nameof(IconDescription)), new(nameof(Progress)), new(nameof(IsIndeterminate)), new(nameof(ProgressVisibility)),
         new(nameof(ProgressLabel)), new(nameof(ProgressTooltip)), new(nameof(ProgressColor)), new(nameof(ProgressActive)), new(nameof(Size)), new(nameof(SizeLabel))];

    private void NotifyTransferProgress()
    {
        foreach (var property in TransferNotifications)
            PropertyChanged?.Invoke(this, property);
    }

    private void NotifyResult()
    {
        foreach (var property in ResultNotifications)
            PropertyChanged?.Invoke(this, property);
    }
}

