using System.IO;
using System.Text.Json;

namespace Ketarin.Desktop;

internal sealed class DesktopPreferences
{
    public bool CheckUpdates { get; set; } = true;
    public int UpdateFrequency { get; set; }
    public bool? UpdateCandidates { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string? SkippedUpdate { get; set; }
    public ApplicationRelease? LatestRelease { get; set; }
    public string ProfileOrder { get; set; } = "Name";
    public string[] CustomProfileOrder { get; set; } = [];
    public string[] HiddenProfiles { get; set; } = [];
    public Dictionary<string, int> ProfileCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string[] Profiles { get; set; } = [];
    public SchedulePreferences Schedule { get; set; } = new();
    public bool ShareParallelLimits { get; set; }
    public int DownloadLimitKiB { get; set; }
    public bool UsePowerShell7 { get; set; }
    public string CustomTempFolder { get; set; } = "";
    public int RetrySeconds { get; set; }
    public int BackupCopies { get; set; } = 7;
    public bool HourlyBackups { get; set; }
    public bool CompressDatabases { get; set; }
    public int ActivityLineLimit { get; set; }
    public int ActivityCharacterLimit { get; set; }

    internal void ApplyTransferSettings()
    {
        DirectDownload.UseSystemTemp = UseSystemTemp;
        DirectDownload.CustomTempFolder = CustomTempFolder?.Trim() ?? "";
        DownloadRequest.RetrySeconds = RetrySeconds;
        JobDatabase.BackupCopies = BackupCopies;
        JobDatabase.HourlyBackups = HourlyBackups;
        JobDatabase.CompressDatabases = CompressDatabases;
    }

    internal string LimitActivity(string text)
    {
        var start = ActivityCharacterLimit > 0 ? Math.Max(0, text.Length - ActivityCharacterLimit) : 0;
        if (ActivityLineLimit > 0)
        {
            var lines = 0;
            for (var i = text.Length - 2; i >= start; --i)
                if (text[i] == '\n' && ++lines >= ActivityLineLimit) { start = i + 1; break; }
        }
        if (start < text.Length && (char.IsLowSurrogate(text[start]) || start > 0 && text[start] == '\n' && text[start - 1] == '\r')) start++;
        return text[start..];
    }

    public bool UseSystemTemp { get; set; }
    public bool CacheFetchedPages { get; set; } = true;
    private int maxCachedProfiles = 5;
    public int MaxCachedProfiles { get => maxCachedProfiles; set => maxCachedProfiles = Math.Max(0, value); }
    public Dictionary<string, bool> Columns { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ColumnPlacement> ColumnLayout { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ProfileRun> Runs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool GroupJobs { get; set; } = true;
    public string SortColumn { get; set; } = "BuiltIn:Application";
    public bool SortDescending { get; set; }
    public Dictionary<string, ProfileSort> ProfileSorts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal ProfileSort SortFor(string? path) => path is not null && ProfileSorts.TryGetValue(path, out var sort)
        ? sort : new(SortColumn, SortDescending);
    internal void SetSort(string? path, ProfileSort sort)
    {
        if (path is null) { SortColumn = sort.Column; SortDescending = sort.Descending; }
        else ProfileSorts[path] = sort;
    }
    public bool ShowActivity { get; set; }
    public double ActivityLogHeight { get; set; } = 140;
    public bool AutoScroll { get; set; } = true;
    public bool AutoScrollJobs { get; set; } = true;
    public bool RememberWindow { get; set; } = true;
    public bool? MinimizeToTray { get; set; }
    public WindowPlacement? Placement { get; set; }
    public Dictionary<string, DialogPosition> DialogPositions { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DialogSize> DialogSizes { get; set; } = new(StringComparer.Ordinal);
    public bool OpenWebsiteOnDoubleClick { get; set; }
    public bool ShowStatusBar { get; set; } = true;
    public bool ShowAdvancedJobXml { get; set; }
    public bool MaximizeVariableEditor { get; set; }
    public bool InstallListDetails { get; set; }
    public bool InstallEventsVisible { get; set; } = true;
    public bool ShowJobDiagnostics { get; set; }
    public bool WrapVariablePreview { get; set; }
    public bool WrapMultilineEditor { get; set; }
    public bool WrapSetupScript { get; set; }
    public bool WrapPreScript { get; set; }
    public bool WrapPostScript { get; set; }
    public Dictionary<string, bool> WrapSettingsScripts { get; set; } = new(StringComparer.Ordinal);
    public string? LastTargetFolder { get; set; }
    public string? GlobalWorkspaceSettings { get; set; }
    public string[] HookWorkspaces { get; set; } = []; // legacy enabled-profile list
    public bool GlobalRunDownloadHooks { get; set; }
    public Dictionary<string, bool> ProfileHookOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal bool? HookOverride(string path) => ProfileHookOverrides.TryGetValue(path, out var value) ? value
        : HookWorkspaces.Contains(path, StringComparer.OrdinalIgnoreCase) ? true : null;
    internal void SetHookOverride(string path, bool? value)
    {
        HookWorkspaces = HookWorkspaces.Where(item => !string.Equals(item, path, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (value is { } enabled) ProfileHookOverrides[path] = enabled;
        else ProfileHookOverrides.Remove(path);
    }
    public Dictionary<string, string> JobHotkeys { get; set; } = [];
    public ProxyPreferences? HttpProxy { get; set; }
    public Dictionary<string, string[]> ApiTokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ProxyPreferences?> ProfileProxies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static string Location => SettingsStorage.Preferences;

    internal bool ShouldMinimizeToTray => MinimizeToTray
        ?? (Environment.GetEnvironmentVariable("KETARIN_UI_PREFERENCES") is null
            && File.Exists(Path.Combine(Path.GetDirectoryName(Location)!, "minimize-to-tray")));

    private bool preserveUnreadable;
    internal static DesktopPreferences Load()
    {
        try
        {
            if (File.Exists(Location) && JsonSerializer.Deserialize<DesktopPreferences>(File.ReadAllText(Location)) is { } settings)
            {
                settings.Profiles ??= [];
                settings.CustomProfileOrder ??= [];
                settings.HiddenProfiles ??= [];
                settings.ProfileCounts = Index(settings.ProfileCounts);
                settings.Schedule ??= new();
                settings.DialogPositions ??= new();
                settings.DialogSizes ??= new();
                settings.Columns ??= new();
                settings.ColumnLayout ??= new();
                settings.JobHotkeys ??= new();
                settings.WrapSettingsScripts ??= new();
                static Dictionary<string, T> Index<T>(Dictionary<string, T>? source)
                {
                    var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
                    if (source is not null)
                        foreach (var pair in source) result[pair.Key] = pair.Value;
                    return result;
                }
                settings.ProfileHookOverrides = Index(settings.ProfileHookOverrides);
                settings.ProfileSorts = Index(settings.ProfileSorts);
                settings.Runs = Index(settings.Runs);
                settings.ProfileProxies = Index(settings.ProfileProxies);
                settings.ApiTokens = Index(settings.ApiTokens);
                return settings;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new() { preserveUnreadable = true };
        }
        return new() { preserveUnreadable = File.Exists(Location) };
    }

    internal void Save()
    {
        var path = Path.GetFullPath(Location);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            if (preserveUnreadable && File.Exists(path))
                File.Replace(temporary, path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            else
                File.Move(temporary, path, overwrite: !preserveUnreadable);
            preserveUnreadable = false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal sealed record ProfileSort(string Column, bool Descending);
internal sealed record ProfileRun(DateTimeOffset Time, int Failures, int? UpdatesAvailable = null, TimeSpan? Duration = null, bool? CheckOnly = null)
{
    public static string FormatDuration(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? $"{(long)elapsed.TotalHours}h {elapsed.Minutes:00}m {elapsed.Seconds:00}s"
        : elapsed.TotalMinutes >= 1 ? $"{elapsed.Minutes}m {elapsed.Seconds:00}s"
        : elapsed.TotalSeconds < 1 ? "<1s" : $"{elapsed.Seconds}s";
}
internal sealed record DialogPosition(double X, double Y);
internal sealed record DialogSize(double Width, double Height);
internal sealed record WindowPlacement(int Left, int Top, int Right, int Bottom, bool Maximized);
internal sealed record ColumnPlacement(int Index, double Width, string Unit);
internal sealed record ProxyPreferences(string Address, string UserName, string ProtectedPassword);

internal sealed record SchedulePreferences(bool Enabled = false, string Mode = "Daily", int Minutes = 60, string DailyTime = "09:00", bool CheckOnly = false, string[]? Profiles = null);
