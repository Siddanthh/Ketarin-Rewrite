using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private readonly DesktopPreferences preferences;
    private readonly MainWindow? dashboardHost;
    private readonly Profile? dashboardProfile;
    private readonly Dictionary<string, MainWindow> dashboardWorkers = new(StringComparer.OrdinalIgnoreCase);
    private bool preferencesReady;
    private readonly Dictionary<string, Profile> profileRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProfileActivityHistory> profileActivity = new(StringComparer.OrdinalIgnoreCase);

    private sealed class ProfileActivityHistory(string initialLog, OperationError[] errors)
    {
        private readonly System.Text.StringBuilder log = new(initialLog);
        public string Log => log.ToString();
        public OperationError[] Errors { get; private set; } = errors;

        public void Append(string entries, OperationError[] latestErrors, DesktopPreferences settings)
        {
            log.Append(entries);
            if (settings.ActivityLineLimit > 0 || settings.ActivityCharacterLimit > 0)
            {
                var tail = settings.LimitActivity(log.ToString());
                log.Clear().Append(tail);
            }
            Errors = latestErrors;
        }
    }

    private void SwitchProfileActivity(string? nextPath)
    {
        if (nextPath is not null && string.Equals(backupPath, nextPath, StringComparison.OrdinalIgnoreCase))
            return;
        if (backupPath is not null)
            profileActivity[backupPath] = new(Log.Text, operationErrors.ToArray());
        var history = nextPath is null ? null : profileActivity.GetValueOrDefault(nextPath);
        Log.Text = preferences.LimitActivity(history?.Log ?? "");
        operationErrors.Clear();
        if (history is not null)
            operationErrors.AddRange(history.Errors);
        if (AutoScrollLog.IsChecked)
            Log.ScrollToEnd();
    }

    private sealed class Profile(string path, ProfileRun? run) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public ProfileRun? LastRun => run;
        public int? JobCount { get; private set; }
        public string Caption => JobCount is { } count ? $"{Name} ({count})" : Name;
        public void SetCount(int? value)
        {
            if (value == JobCount) return;
            JobCount = value;
            PropertyChanged?.Invoke(this, new(nameof(Caption)));
        }
        public string LatestRun => run is null ? "No runs recorded"
            : (run.CheckOnly switch { true => "Checked · ", false => "Updated · ", _ => "" })
              + (run.UpdatesAvailable is { } count
                ? $"{run.Time.LocalDateTime:g} · {count} {(count == 1 ? "update" : "updates")} available · {run.Failures} failed"
                : $"{run.Time.LocalDateTime:g} · {run.Failures} failed")
              + (run.Duration is { } elapsed ? $" · {ProfileRun.FormatDuration(elapsed)}" : "");
        public int Completed { get; private set; }
        public int Total { get; private set; }
        public string ProgressText { get; private set; } = "";
        public int ProgressMaximum => Math.Max(1, Total);
        public bool HasProgress => ProgressText.Length > 0;
        public bool IsRunning { get; private set; }
        public bool IsChecking { get; private set; }
        public string CheckButtonText => IsRunning && IsChecking ? "Cancel" : "Check all";
        public string UpdateButtonText => IsRunning && !IsChecking ? "Cancel" : "Update all";
        public bool CanCheck => !IsRunning || IsChecking;
        public bool CanUpdate => !IsRunning || !IsChecking;
        public bool HasErrors { get; private set; }
        public bool IsSelected { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetSelected(bool selected)
        {
            IsSelected = selected;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }

        public void SetRun(ProfileRun? value)
        {
            run = value;
            PropertyChanged?.Invoke(this, new(nameof(LatestRun)));
        }

        public void Report(int completed, int total, string text)
        {
            Completed = completed;
            Total = total;
            ProgressText = text;
            PropertyChanged?.Invoke(this, new(null));
        }

        public void SetRunning(bool running, bool checkOnly = false)
        {
            IsRunning = running;
            IsChecking = checkOnly;
            PropertyChanged?.Invoke(this, new(null));
        }

        public void SetErrors(bool hasErrors)
        {
            HasErrors = hasErrors;
            PropertyChanged?.Invoke(this, new(nameof(HasErrors)));
        }
    }

    private void RefreshProfiles()
    {
        var profiles = profilePaths.Select(path =>
        {
            var previous = preferences.Runs.GetValueOrDefault(path);
            if (!profileRows.TryGetValue(path, out var profile))
                profileRows.Add(path, profile = new Profile(path, previous));
            profile.SetCount(preferences.ProfileCounts.TryGetValue(path, out var count) ? count : null);
            return profile;
        });
        var sorted = OrderedProfiles(profiles);
        ProfileCards.ItemsSource = sorted;
        UpdateProfileQueueButtons();
        NoProfiles.Visibility = sorted.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowDashboard()
    {
        if (dashboardHost is { } host)
        {
            host.ShowDashboard();
            return;
        }
        RestoreDashboardSurface();
        StopLiveCustomColumns();
        Dashboard.Visibility = Visibility.Visible;
        JobsView.Visibility = Visibility.Collapsed;
        ProfilesBack.Visibility = Visibility.Collapsed;
        RefreshProfiles();
        SetFileLabel();
        TrimProfileSessions();
        RecordProfileNavigation(null);
    }

    private void ShowJobView()
    {
        Dashboard.Visibility = Visibility.Collapsed;
        JobsView.Visibility = Visibility.Visible;
        ProfilesBack.Visibility = Visibility.Visible;
        SetFileLabel();
        StartLiveCustomColumns();
        if (backupPath is not null) UiOwner.RecordProfileNavigation(backupPath);
    }

    private void BackToDashboard(object sender, RoutedEventArgs e)
    {
        var host = UiOwner;
        if (!host.BackToPreviousDashboard()) host.ShowDashboard();
    }

    private void OpenProfileRow(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Profile profile }) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            ToggleProfileSelection(profile);
        else
            OpenProfile(profile);
    }

    private void ToggleProfileSelection(Profile profile)
    {
        profile.SetSelected(!profile.IsSelected);
        UpdateProfileQueueButtons();
    }

    private void ClearProfileSelection(object sender, RoutedEventArgs e)
    {
        foreach (var profile in ProfileCards.Items.OfType<Profile>().Where(p => p.IsSelected))
            profile.SetSelected(false);
        UpdateProfileQueueButtons();
    }

    private void OpenProfile(Profile profile)
    {
        if (dashboardWorkers.TryGetValue(profile.Path, out var existing))
            DisplayProfileSession(existing);
        else if (string.Equals(profile.Path, backupPath, StringComparison.OrdinalIgnoreCase))
            DisplayProfileSession(this);
        else if (backupPath is null && operation is null && jobEditors.Count == 0 && !dirty)
            LoadBackup(profile.Path);
        else
            TryAction(() => DisplayProfileSession(GetProfileSession(profile)));

        // The cached grid must be attached to the host before it can receive text input.
        var session = VisibleSession;
        // Reattaching a cached grid can skip the keyboard focus loss event.
        session.ResetJobTyping();
        Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(session, VisibleSession) && session.Jobs.IsVisible
                && string.Equals(session.backupPath, profile.Path, StringComparison.OrdinalIgnoreCase)
                && !session.Search.IsKeyboardFocusWithin && !session.Jobs.IsKeyboardFocusWithin)
            {
                // Remember the target even if Windows has not activated the host yet.
                System.Windows.Input.FocusManager.SetFocusedElement(UiOwner, session.Jobs);
                if (UiOwner.IsActive && !session.Jobs.IsKeyboardFocusWithin)
                    session.Jobs.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateProfileQueueButtons()
    {
        var count = ProfileCards.Items.OfType<Profile>().Count(p => p.IsSelected);
        ClearProfileSelectionButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearProfileSelectionButton.Content = $"Clear selection ({count})";
        CheckAllProfilesButton.Content = count > 0 ? $"Check ({count})" : "Check all";
        UpdateAllProfilesButton.Content = count > 0 ? $"Update ({count})" : "Update all";
        var scope = count > 0 ? "selected" : "all";
        CheckAllProfilesButton.ToolTip = $"Check {scope} profiles in display order";
        UpdateAllProfilesButton.ToolTip = $"Update {scope} profiles in display order";
        CheckAllProfilesButton.IsEnabled = UpdateAllProfilesButton.IsEnabled =
            ProfileCards.Items.Count > 0 && !profileQueueActive && !HasRunningProfiles;
    }

    private bool profileQueueActive;
    private bool stopProfileQueue;

    private async void CheckAllProfiles(object sender, RoutedEventArgs e) => await RunAllProfilesAsync(true);
    private async void UpdateAllProfiles(object sender, RoutedEventArgs e) => await RunAllProfilesAsync(false);

    private async Task RunAllProfilesAsync(bool checkOnly)
    {
        if (UiOwner.updateCoordinator.Closing || profileQueueActive || HasRunningProfiles || operation is not null) return;
        var queue = ProfileCards.Items.OfType<Profile>().ToArray();
        if (queue.Any(p => p.IsSelected)) queue = queue.Where(p => p.IsSelected).ToArray();
        if (queue.Length == 0) return;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var results = new List<ProfileRun>();
        if (queue.Length > 1) BatchSummary.Visibility = Visibility.Collapsed;
        ProfileQueueStatus.Visibility = Visibility.Visible;
        profileQueueActive = true;
        stopProfileQueue = false;
        var skipped = 0;
        var attempted = 0;
        UpdateDashboardCancellation();
        try
        {
            foreach (var profile in queue)
            {
                if (stopProfileQueue) break;
                var session = string.Equals(profile.Path, backupPath, StringComparison.OrdinalIgnoreCase)
                    ? this : dashboardWorkers.GetValueOrDefault(profile.Path);
                if (!ProfileCards.Items.Contains(profile) || profile.IsRunning || session?.operation is not null
                    || session?.jobEditors.Count > 0 || session?.editingSettings == true || session?.managingVersions == true)
                {
                    skipped++;
                    continue;
                }
                attempted++;
                ProfileQueueStatus.Text = $"{(checkOnly ? "Checking" : "Updating")} profile {attempted + skipped} of {queue.Length} · {profile.Name}";
                var before = profile.LastRun;
                await RunDashboardProfileAsync(profile, checkOnly);
                if (profile.LastRun is { } result && !ReferenceEquals(before, result)) results.Add(result);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            if (queue.Length > 1)
            {
                ProfileQueueStatus.Visibility = Visibility.Collapsed;
                BatchSummary.Text = FormatBatchSummary(results, checkOnly, stopProfileQueue, queue.Length - results.Count,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started));
                BatchSummary.Visibility = Visibility.Visible;
            }
            else ProfileQueueStatus.Text = stopProfileQueue ? "Canceled" : results.Count == 1 ? "Finished" : "No completed run";
        }
        finally
        {
            profileQueueActive = false;
            UpdateDashboardCancellation();
        }
    }

    private async void UpdateProfile(object sender, RoutedEventArgs e) => await RunDashboardProfileAsync(sender, checkOnly: false);
    private async void CheckProfile(object sender, RoutedEventArgs e) => await RunDashboardProfileAsync(sender, checkOnly: true);

    private async Task RunDashboardProfileAsync(object sender, bool checkOnly)
    {
        if (sender is not Button { Tag: Profile profile }) return;
        if (profileQueueActive && !profile.IsRunning) return;
        await RunDashboardProfileAsync(profile, checkOnly);
    }

    private async Task RunDashboardProfileAsync(Profile profile, bool checkOnly)
    {
        if (profile.IsRunning)
        {
            if (profile.IsChecking == checkOnly)
                CancelDashboardProfile(profile);
            return;
        }

        if (string.Equals(profile.Path, backupPath, StringComparison.OrdinalIgnoreCase))
        {
            if (operation is not null || jobEditors.Count > 0)
                return;
            await RunDashboardJobsAsync(profile, checkOnly);
            return;
        }

        MainWindow? worker = null;
        try
        {
            worker = GetProfileSession(profile);
            if (worker.operation is not null || worker.jobEditors.Count > 0)
                return;
            worker.dashboardBatchInProgress = true;
            profile.SetRunning(true, checkOnly);
            TrimProfileSessions();
            UpdateDashboardCancellation();
            await worker.RunDashboardJobsAsync(profile, checkOnly);
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (worker is not null)
            {
                worker.WriteLog(error.Message);
                worker.RecordOperationError(null, error.Message);
            }
            else
            {
                var errors = new[] { new OperationError(profile.Name, error.Message) };
                if (profileActivity.TryGetValue(profile.Path, out var history))
                    history.Append(error.Message + Environment.NewLine, errors, preferences);
                else
                    profileActivity[profile.Path] = new(error.Message + Environment.NewLine, errors);
            }
            profile.SetErrors(true);
            profile.Report(0, 0, "Could not run profile");
        }
        finally
        {
            if (worker is not null && worker.dashboardBatchInProgress)
            {
                worker.dashboardBatchInProgress = false;
                worker.SaveBackgroundXmlChanges();
                profile.SetErrors(worker.operationErrors.Count > 0);
                profile.SetRunning(false);
                TouchProfileSession(worker);
                TrimProfileSessions();
            }
            UpdateDashboardCancellation();
        }
    }

    private async Task RunDashboardJobsAsync(Profile profile, bool checkOnly)
    {
        RefreshPendingContext();
        var jobs = JobsInSortOrder();
        if (jobs.Length == 0)
        {
            profile.Report(0, 0, "No jobs in this profile");
            return;
        }
        if (checkOnly)
            await CheckJobsAsync(jobs, "No jobs in this profile", fullProfile: true);
        else
            await UpdateRowsAsync(jobs, force: false, fullProfile: true);
    }

    private void CancelDashboardProfile(Profile profile)
    {
        if (dashboardWorkers.TryGetValue(profile.Path, out var worker))
            worker.CancelCurrentOperation();
        else if (string.Equals(profile.Path, backupPath, StringComparison.OrdinalIgnoreCase))
            CancelCurrentOperation();
    }

    private void CancelDashboardRuns(object sender, RoutedEventArgs e) => CancelAllProfileOperations();

    private void CancelAllProfileOperations()
    {
        stopProfileQueue = true;
        CancelCurrentOperation();
        foreach (var worker in dashboardWorkers.Values.ToArray())
            worker.CancelCurrentOperation();
    }

    private void UpdateDashboardCancellation()
    {
        if (dashboardHost is { } host)
        {
            host.UpdateDashboardCancellation();
            return;
        }
        UpdateProfileQueueButtons();
        var becameIdle = !ProfileSort.IsEnabled && !HasRunningProfiles;
        ProfileSort.IsEnabled = !HasRunningProfiles;
        if (becameIdle && Dashboard.IsVisible && preferences.ProfileOrder is not ("Name" or "Custom"))
            RefreshProfiles();
        CancelDashboardButton.Visibility =
            HasRunningProfiles ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrayActivity();
    }

    private JobRow[] JobsInSortOrder()
    {
        if (Jobs.ItemsSource is not ListCollectionView view)
            return [];
        var rows = view.SourceCollection.Cast<JobRow>();
        return view.CustomSort is { } comparer
            ? rows.OrderBy(row => row, Comparer<JobRow>.Create(comparer.Compare)).ToArray()
            : rows.ToArray();
    }

    private Profile? ActiveProfileRow => dashboardProfile ?? (backupPath is not null ? profileRows.GetValueOrDefault(backupPath) : null);

    private async Task RunJobBatchAsync(int total, string action, Func<CancellationToken, Action, Action<int>, Task<string>> work,
        bool showErrors = true)
    {
        if (operation is not null)
            return;
        var profile = ActiveProfileRow;
        var alreadyRunning = profile?.IsRunning == true;
        if (!alreadyRunning)
            profile?.SetRunning(true, checkOnly: action == "Checking");
        var completed = 0;
        void Report() => profile?.Report(completed, total, $"{action} · {completed}/{total}");
        Report();
        await RunAsync(token => work(token, () =>
        {
            completed++;
            Report();
            Status.Text = $"{action} · {completed}/{total}";
        }, added =>
        {
            total += added;
            Report();
            Status.Text = $"{action} · {completed}/{total}";
        }));
        var state = Status.Text == "Canceled" ? "Canceled"
            : Status.Text == "Operation failed" ? "Failed" : "Finished";
        profile?.Report(completed, total, $"{state} · {completed}/{total}");
        if (!alreadyRunning)
            profile?.SetRunning(false);
        if (GroupJobs.IsChecked == false && Jobs.ItemsSource is ListCollectionView view)
        {
            var selected = Jobs.SelectedItems.OfType<JobRow>().ToArray();
            view.Refresh();
            foreach (var row in selected.Where(row => view.Contains(row) && !Jobs.SelectedItems.Contains(row)))
                Jobs.SelectedItems.Add(row);
            UpdateFilteredJobCount(view);
        }
        (dashboardHost ?? this).NotifyTrayBatch(profile?.Name, state, operationErrors.Count);
        if (showErrors && !UiOwner.scheduledRun && JobsView.IsVisible && operationErrors.Count > 0)
            OpenErrors(profile?.Name, operationErrors);
    }

    private void CompleteJobRun(int failures, bool fullProfile, long started, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        WriteLog($"Elapsed time: {ProfileRun.FormatDuration(elapsed)}.");
        if (!fullProfile) return;
        if (ActiveProfileRow is not { } profile) return;
        var result = SnapshotProfileRun(failures) with { Duration = elapsed, CheckOnly = profile.IsChecking };
        var owner = dashboardHost ?? this;
        owner.preferences.Runs[profile.Path] = result;
        profile.SetRun(result);
        owner.SavePreferences();
    }

    private ProfileRun SnapshotProfileRun(int failures)
    {
        // The dashboard worker owns the rows. Ignore filters and exclude completed downloads.
        int? available = Jobs.ItemsSource is ListCollectionView view
            ? view.SourceCollection.Cast<JobRow>().Count(row => row.Enabled && row.Indicator == JobIndicator.Update)
            : null;
        return new ProfileRun(DateTimeOffset.Now, failures, available);
    }

    private void ViewPreferenceChanged(object sender, RoutedEventArgs e) => SavePreferences();

    private void ReportTransfer(JobRow row, int? percent)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ReportTransfer(row, percent));
            return;
        }
        if (percent is null)
            ScrollToRunningJob(row);
        row.ReportTransfer(percent);
    }

    private void ReportTransferStatus(JobRow row, TransferStatus status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ReportTransferStatus(row, status));
            return;
        }
        if (status.Phase == TransferPhase.Fetching)
            ScrollToRunningJob(row);
        row.ReportTransferStatus(status);
    }

    private void ScrollToRunningJob(JobRow row)
    {
        if (JobsView.IsVisible && AutoScrollJobs.IsChecked && Jobs.Items.Contains(row))
            Jobs.ScrollIntoView(row);
    }

    private static void ReportBatchResult(JobRow row, string result, string? output) =>
        row.Report(result, output is not null || result == "Download check complete" ? JobIndicator.Success
            : result.StartsWith("Update available", StringComparison.Ordinal) ? JobIndicator.Update
            : result.StartsWith("No change", StringComparison.Ordinal) ? JobIndicator.Success
            : JobRow.IsRetryStatus(result) || result == "Canceled" || result.StartsWith("Skipped", StringComparison.Ordinal) || result.StartsWith("Update status unknown", StringComparison.Ordinal)
                || result.StartsWith("Recorded the first value", StringComparison.Ordinal)
                ? JobIndicator.File : JobIndicator.Failure);

    private void SavePreferences(bool reportFailure = false)
    {
        if (!preferencesReady)
            return;
        if (!ReferenceEquals(VisibleSession, this))
        {
            VisibleSession.SavePreferences(reportFailure);
            return;
        }
        preferences.Profiles = UiOwner.profilePaths.ToArray();
        preferences.GroupJobs = GroupJobs.IsChecked;
        preferences.ShowActivity = ActivityPanel.IsExpanded;
        preferences.ShowJobDiagnostics = DiagnosticsPanel.IsExpanded;
        preferences.AutoScroll = AutoScrollLog.IsChecked;
        preferences.AutoScrollJobs = AutoScrollJobs.IsChecked;
        preferences.RememberWindow = RememberWindow.IsChecked;
        preferences.MinimizeToTray = MinimizeToTray.IsChecked;
        if (UiOwner.trayIcon is { } icon && !MinimizeToTray.IsChecked)
            icon.Visible = false;
        if (dashboardHost is { } host)
        {
            host.MinimizeToTray.IsChecked = MinimizeToTray.IsChecked;
            host.RememberWindow.IsChecked = RememberWindow.IsChecked;
        }
        if (!preferences.RememberWindow)
        {
            preferences.Placement = null;
            preferences.DialogSizes?.Clear();
        }
        preferences.OpenWebsiteOnDoubleClick = OpenWebsiteOnDoubleClick.IsChecked;
        preferences.ShowStatusBar = ShowStatusBar.IsChecked;
        try { preferences.Save(); }
        catch (Exception error) when (!reportFailure && error is (IOException or UnauthorizedAccessException))
        {
            WriteLog($"Could not save desktop preferences: {error.Message}");
        }
    }

    internal DesktopPreferences DialogPreferences => preferences;
    internal void SaveDialogPreferences() => SavePreferences();

    private static string ColumnKey(DataGridColumn column) =>
        column.SortMemberPath == nameof(JobRow.Icon) ? IconSortKey :
        column is DataGridBoundColumn bound && bound.Binding is System.Windows.Data.Binding binding
            && binding.Path.Path.StartsWith("CustomValues[", StringComparison.Ordinal)
            ? $"Custom:{column.Header}" : $"BuiltIn:{column.Header}";

    private void CaptureColumnLayout()
    {
        foreach (var column in Jobs.Columns)
        {
            var width = column.Width;
            preferences.ColumnLayout[ColumnKey(column)] = new(column.DisplayIndex, width.Value, width.UnitType.ToString());
        }
    }

    private void RestoreColumnLayout()
    {
        var ordered = Jobs.Columns.Select(column => (Column: column,
            Saved: preferences.ColumnLayout.GetValueOrDefault(ColumnKey(column))))
            .OrderBy(item => item.Saved?.Index ?? (item.Column.SortMemberPath == nameof(JobRow.Icon) ? -1 : int.MaxValue)).ToArray();
        for (var index = 0; index < ordered.Length; index++)
        {
            var (column, saved) = ordered[index];
            column.DisplayIndex = index;
            if (saved is not null && double.IsFinite(saved.Width) && saved.Width >= 0
                && Enum.TryParse<DataGridLengthUnitType>(saved.Unit, out var unit) && Enum.IsDefined(unit)
                && unit != DataGridLengthUnitType.Star)
                column.Width = new DataGridLength(saved.Width, unit);
        }
    }

    private void UpdateColumnVisibility()
    {
        var liveVisibilityChanged = false;
        foreach (var column in Jobs.Columns)
        {
            var visible = preferences.Columns.GetValueOrDefault(ColumnKey(column),
                column.Header is not ("Source" or "Enabled" or "Check only" or "Last result"));
            var visibility = visible || Equals(column.Header, "Application") ? Visibility.Visible : Visibility.Collapsed;
            liveVisibilityChanged |= column.Visibility != visibility
                && column.Header is string name && name.StartsWith('!');
            column.Visibility = visibility;
        }
        if (liveVisibilityChanged)
        {
            StopLiveCustomColumns();
            StartLiveCustomColumns();
        }
    }

    private void OpenColumnMenu(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender))
            return;
        var menu = (ItemsControl)sender;
        menu.Items.Clear();
        foreach (var column in Jobs.Columns.OrderBy(column => column.DisplayIndex))
        {
            var item = new MenuItem
            {
                Header = column.Header, IsCheckable = true, StaysOpenOnClick = true,
                IsChecked = column.Visibility == Visibility.Visible,
                IsEnabled = !Equals(column.Header, "Application"),
            };
            item.Click += (_, _) =>
            {
                preferences.Columns[ColumnKey(column)] = item.IsChecked;
                UpdateColumnVisibility();
                if (Jobs.ItemsSource is ListCollectionView view)
                    ApplyGrouping(view);
                SavePreferences();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset column visibility" };
        reset.Click += (_, _) =>
        {
            preferences.Columns.Clear();
            UpdateColumnVisibility();
            if (Jobs.ItemsSource is ListCollectionView view)
                ApplyGrouping(view);
            SavePreferences();
        };
        menu.Items.Add(reset);
    }

}


