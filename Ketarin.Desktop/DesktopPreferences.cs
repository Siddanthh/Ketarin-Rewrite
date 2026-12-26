using System.IO;
using System.Text.Json;

namespace Ketarin.Desktop;

internal sealed class DesktopPreferences
{
    public string[] Profiles { get; set; } = [];
    public SchedulePreferences Schedule { get; set; } = new();
    public int DownloadLimitKiB { get; set; }
    public bool UsePowerShell7 { get; set; }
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

    private static string Location => Environment.GetEnvironmentVariable("KETARIN_UI_PREFERENCES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ketarin", "desktop.json");

    internal bool ShouldMinimizeToTray => MinimizeToTray
        ?? (Environment.GetEnvironmentVariable("KETARIN_UI_PREFERENCES") is null
            && File.Exists(Path.Combine(Path.GetDirectoryName(Location)!, "minimize-to-tray")));

    internal static DesktopPreferences Load()
    {
        try
        {
            if (File.Exists(Location) && JsonSerializer.Deserialize<DesktopPreferences>(File.ReadAllText(Location)) is { } settings)
            {
                settings.ProfileHookOverrides = new(settings.ProfileHookOverrides, StringComparer.OrdinalIgnoreCase);
                settings.ProfileSorts = new(settings.ProfileSorts, StringComparer.OrdinalIgnoreCase);
                return settings;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save()
    {
        var path = Path.GetFullPath(Location);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal sealed record ProfileSort(string Column, bool Descending);
internal sealed record ProfileRun(DateTimeOffset Time, int Failures);
internal sealed record DialogSize(double Width, double Height);
internal sealed record WindowPlacement(int Left, int Top, int Right, int Bottom, bool Maximized);
internal sealed record ColumnPlacement(int Index, double Width, string Unit);
internal sealed record ProxyPreferences(string Address, string UserName, string ProtectedPassword);

internal sealed record SchedulePreferences(bool Enabled = false, string Mode = "Daily", int Minutes = 60, string DailyTime = "09:00", bool CheckOnly = false, string[]? Profiles = null);
