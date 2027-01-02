using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private DispatcherTimer? scheduleTimer;
    private DateTimeOffset? nextSchedule;
    private bool scheduledRun, editingSettings;

    private void InitializeScheduler()
    {
        BandwidthLimiter.LimitKiB = preferences.DownloadLimitKiB;
        scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        scheduleTimer.Tick += async (_, _) => await ScheduleTickAsync();
        Closed += (_, _) => scheduleTimer.Stop();
        ResetSchedule();
        scheduleTimer.Start();
    }

    private void ResetSchedule()
    {
        if (dashboardHost is { } host) { host.ResetSchedule(); return; }
        var schedule = preferences.Schedule ?? new();
        var now = DateTimeOffset.Now;
        nextSchedule = !schedule.Enabled ? null : NextSchedule(schedule, now);
    }

    private static DateTimeOffset NextSchedule(SchedulePreferences schedule, DateTimeOffset now)
    {
        if (schedule.Mode != "Daily" || !TimeOnly.TryParseExact(schedule.DailyTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return now.AddMinutes(Math.Clamp(schedule.Minutes, 1, 10080));
        var local = now.LocalDateTime.Date + time.ToTimeSpan();
        if (local <= now.LocalDateTime) local = local.AddDays(1);
        return new DateTimeOffset(local);
    }

    private async Task ScheduleTickAsync()
    {
        if (UiOwner.updateCoordinator.Closing || scheduledRun || editingSettings || nextSchedule is not { } next || DateTimeOffset.Now < next) return;
        var schedule = preferences.Schedule;
        if (!schedule.Enabled) { nextSchedule = null; return; }
        // Wait for a manual operation/editor rather than cancelling work or running against unsaved changes.
        if (HasRunningProfiles || HasProfileEditors) return;
        var profiles = (schedule.Profiles ?? []).Where(profilePaths.Contains).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => profileRows.GetValueOrDefault(path)).OfType<Profile>().Where(p => !p.IsRunning).ToArray();
        scheduledRun = true;
        try
        {
            await Task.WhenAll(profiles.Select(profile => RunDashboardProfileAsync(profile, schedule.CheckOnly)));
        }
        catch (Exception error) when (IsExpected(error)) { WriteLog("Scheduled run: " + error.Message); }
        finally { scheduledRun = false; ResetSchedule(); }
    }

    private Func<SchedulePreferences> AddScheduleSettings(StackPanel panel)
    {
        var saved = preferences.Schedule ?? new();
        if (!saved.Enabled && saved.Mode == "Interval" && saved.Minutes == 60 && saved.DailyTime == "09:00" && saved.Profiles is null)
            saved = saved with { Mode = "Daily" }; // v23's previously serialized untouched default
        var enabled = new CheckBox { Content = "Enable scheduling", IsChecked = saved.Enabled };
        enabled.ToolTip = "Run the selected profiles automatically while Ketarin is open.";
        panel.Children.Add(enabled);
        panel.Children.Add(new TextBlock { Text = "Ketarin must remain running (it may be minimized to the tray). Busy profiles wait until the current operation finishes.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) });
        var mode = new ComboBox { ItemsSource = new[] { "Interval", "Daily" }, SelectedItem = saved.Mode };
        mode.ToolTip = "Choose a daily local time or an interval between runs.";
        panel.Children.Add(new Label { Content = "Schedule type" }); panel.Children.Add(mode);
        var interval = new TextBox { Text = saved.Minutes.ToString(CultureInfo.InvariantCulture) };
        interval.ToolTip = "Minutes to wait after a scheduled run finishes, from 1 to 10080.";
        var daily = new TextBox { Text = saved.DailyTime };
        daily.ToolTip = "Enter a local time in 24-hour format, such as 18:30.";
        panel.Children.Add(new Label { Content = "Interval (minutes)" }); panel.Children.Add(interval);
        panel.Children.Add(new Label { Content = "Daily time (HH:mm, local time)" }); panel.Children.Add(daily);
        var action = new ComboBox { ItemsSource = new[] { "Update all", "Check all" }, SelectedIndex = saved.CheckOnly ? 1 : 0 };
        action.ToolTip = "Check reports available updates. Update also downloads eligible packages.";
        panel.Children.Add(new Label { Content = "Action" }); panel.Children.Add(action);
        panel.Children.Add(new Label { Content = "Profiles to include" });
        var checks = profilePaths.OrderBy(path => System.IO.Path.GetFileNameWithoutExtension(path), StringComparer.CurrentCultureIgnoreCase)
            .Select(path => new CheckBox { Content = System.IO.Path.GetFileNameWithoutExtension(path), Tag = path, ToolTip = path,
                IsChecked = (saved.Profiles ?? []).Contains(path, StringComparer.OrdinalIgnoreCase) }).ToArray();
        var selectionButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var selectAll = new Button { Content = "Select all", IsEnabled = checks.Length > 0 };
        var clearAll = new Button { Content = "Clear all", IsEnabled = checks.Length > 0 };
        selectAll.Click += (_, _) => { foreach (var check in checks) check.IsChecked = true; };
        clearAll.Click += (_, _) => { foreach (var check in checks) check.IsChecked = false; };
        selectionButtons.Children.Add(selectAll); selectionButtons.Children.Add(clearAll);
        panel.Children.Add(selectionButtons);
        foreach (var check in checks) panel.Children.Add(check);
        void Update() { interval.IsEnabled = Equals(mode.SelectedItem, "Interval"); daily.IsEnabled = Equals(mode.SelectedItem, "Daily"); }
        mode.SelectionChanged += (_, _) => Update(); Update();
        return () =>
        {
            var active = enabled.IsChecked == true;
            if (!int.TryParse(interval.Text, out var minutes) || minutes is < 1 or > 10080)
                throw new System.IO.InvalidDataException("Scheduling interval must be between 1 and 10080 minutes.");
            if (!TimeOnly.TryParseExact(daily.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                throw new System.IO.InvalidDataException("Enter a daily time in HH:mm format.");
            var paths = checks.Where(check => check.IsChecked == true).Select(check => (string)check.Tag).ToArray();
            if (active && paths.Length == 0) throw new System.IO.InvalidDataException("Select at least one profile for scheduling.");
            return new(active, (string?)mode.SelectedItem ?? "Daily", minutes, time.ToString("HH:mm"), action.SelectedIndex == 1, paths);
        };
    }
}
