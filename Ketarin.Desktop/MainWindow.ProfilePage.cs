using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private static readonly string[] ProfileSortOptions = ["Name", "Custom", "Last run", "Job count", "Updates available", "Failed"];
    private Point? profileDragStart;
    private Profile? draggingProfile;
    private double profileGrabY;
    private readonly Dictionary<FrameworkElement, TranslateTransform> profileOffsets = new();

    private Profile[] OrderedProfiles(IEnumerable<Profile> rows)
    {
        var names = rows.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (HasRunningProfiles || preferences.ProfileOrder == "Custom")
        {
            var order = HasRunningProfiles ? ProfileCards.Items.OfType<Profile>().Select(p => p.Path) : preferences.CustomProfileOrder;
            var ranks = order.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                .Select((path, index) => (path, index)).ToDictionary(x => x.path, x => x.index, StringComparer.OrdinalIgnoreCase);
            return names.OrderBy(p => ranks.GetValueOrDefault(p.Path, int.MaxValue)).ToArray();
        }
        return preferences.ProfileOrder switch
        {
            "Last run" => names.OrderByDescending(p => p.LastRun?.Time).ToArray(),
            "Job count" => names.OrderByDescending(p => p.JobCount).ToArray(),
            "Updates available" => names.OrderByDescending(p => p.LastRun?.UpdatesAvailable).ToArray(),
            "Failed" => names.OrderByDescending(p => p.LastRun?.Failures).ToArray(),
            _ => names
        };
    }

    private void ChangeProfileSort(object sender, SelectionChangedEventArgs e)
    {
        if (!preferencesReady || ProfileSort.SelectedItem is not string order || HasRunningProfiles) return;
        preferences.ProfileOrder = order;
        if (order == "Custom" && preferences.CustomProfileOrder.Length == 0)
            preferences.CustomProfileOrder = ProfileCards.Items.OfType<Profile>().Select(p => p.Path).ToArray();
        RefreshProfiles();
        SavePreferences();
    }

    private void StartProfileDrag(object sender, MouseButtonEventArgs e) =>
        profileDragStart = preferences.ProfileOrder == "Custom" && !HasRunningProfiles && Keyboard.Modifiers == ModifierKeys.None
            ? e.GetPosition(ProfileCards) : null;

    private void MoveProfile(object sender, MouseEventArgs e)
    {
        if (sender is not Button { Tag: Profile profile, IsMouseCaptured: true } button || profileDragStart is not { } start
            || e.LeftButton != MouseButtonState.Pressed || HasRunningProfiles) return;
        var delta = e.GetPosition(ProfileCards) - start;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance &&
            Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        profileDragStart = null;
        if (preferences.ProfileOrder != "Custom" ||
            ProfileCards.ItemContainerGenerator.ContainerFromItem(profile) is not FrameworkElement row) return;
        profileGrabY = start.Y - row.TranslatePoint(new Point(), ProfileCards).Y;
        button.ReleaseMouseCapture();
        draggingProfile = profile;
        try { DragDrop.DoDragDrop(button, new DataObject("Ketarin.ProfileOrder", profile.Path), DragDropEffects.Move); }
        finally
        {
            ClearProfilePreview();
            draggingProfile = null;
        }
    }

    // Use the original layout slots for hit testing. Animated rows can overlap
    // the pointer, particularly when a profile summary wraps onto a second line.
    private Profile? PreviewProfileDrag(Profile source, double pointerY, double grabY)
    {
        if (HasRunningProfiles || preferences.ProfileOrder != "Custom" ||
            ProfileCards.ItemContainerGenerator.ContainerFromItem(source) is not FrameworkElement lifted ||
            ProfileCards.ItemContainerGenerator.ContainerFromIndex(ProfileCards.Items.Count - 1) is not FrameworkElement last)
            return null;
        var from = ProfileCards.Items.IndexOf(source);
        var target = from;
        var height = lifted.ActualHeight;
        var bottom = VisualTreeHelper.GetOffset(last).Y + last.ActualHeight;
        var top = Math.Clamp(pointerY - grabY, 0, Math.Max(0, bottom - height));
        var origin = VisualTreeHelper.GetOffset(lifted).Y;
        for (var i = 0; i < ProfileCards.Items.Count; i++)
        {
            if (ProfileCards.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            var middle = VisualTreeHelper.GetOffset(row).Y + row.ActualHeight / 2;
            if (i < from && top <= middle) { target = i; break; }
            if (i > from && top + height >= middle) target = i;
        }

        Panel.SetZIndex(lifted, 10);
        for (var i = 0; i < ProfileCards.Items.Count; i++)
        {
            if (ProfileCards.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            var offset = i == from ? top - origin :
                i > from && i <= target ? -height : i < from && i >= target ? height : 0;
            if (!profileOffsets.TryGetValue(row, out var move))
            {
                if (offset == 0 && i != from) continue;
                row.RenderTransform = move = new TranslateTransform();
                profileOffsets.Add(row, move);
            }
            if ((double)move.GetAnimationBaseValue(TranslateTransform.YProperty) == offset) continue;
            var previous = move.Y;
            move.Y = offset;
            if (i != from && SystemParameters.ClientAreaAnimation)
                move.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(previous, offset, TimeSpan.FromMilliseconds(120))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
        }
        return (Profile)ProfileCards.Items[target];
    }

    private void ClearProfilePreview()
    {
        foreach (var (row, move) in profileOffsets)
        {
            move.BeginAnimation(TranslateTransform.YProperty, null);
            row.ClearValue(RenderTransformProperty);
            row.ClearValue(Panel.ZIndexProperty);
        }
        profileOffsets.Clear();
    }

    private void ProfileDragOver(object sender, DragEventArgs e)
    {
        if (draggingProfile is not { } source) return;
        e.Effects = PreviewProfileDrag(source, e.GetPosition(ProfileCards).Y, profileGrabY) is null
            ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void DropProfile(object sender, DragEventArgs e)
    {
        if (draggingProfile is not { } source) return;
        e.Handled = true;
        var target = PreviewProfileDrag(source, e.GetPosition(ProfileCards).Y, profileGrabY);
        ClearProfilePreview();
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        if (target != null) ReorderProfile(source, target);
    }

    private void ReorderProfile(Profile source, Profile target)
    {
        var rows = ProfileCards.Items.OfType<Profile>().ToList();
        var destination = rows.IndexOf(target);
        if (source == target || destination < 0 || !rows.Remove(source)) return;
        rows.Insert(destination, source);
        preferences.CustomProfileOrder = rows.Select(p => p.Path).ToArray();
        RefreshProfiles();
        SavePreferences();
    }

    private void DashboardEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !Dashboard.IsVisible || ProfileSort.IsDropDownOpen
            || ClearProfileSelectionButton.Visibility != Visibility.Visible) return;
        ClearProfileSelection(sender, e);
        e.Handled = true;
    }

    private void ClearOnDashboardBackground(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !Dashboard.IsVisible || e.OriginalSource is not Visual visual) return;
        for (DependencyObject? node = visual; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or ComboBox or ScrollBar or Label or MenuItem) return;
            if (node != Dashboard) continue;
            ClearProfileSelection(sender, e);
            return;
        }
    }

    private static string FormatBatchSummary(List<ProfileRun> results, bool check, bool canceled, int incomplete, TimeSpan elapsed)
    {
        var updates = results.Sum(r => r.UpdatesAvailable ?? 0);
        var count = results.Count;
        var summary = $"{count} {(count == 1 ? "profile" : "profiles")} {(check ? "checked" : "updated")}";
        if (canceled) summary = "Canceled · " + summary;
        if (incomplete > 0) summary += $" · {incomplete} incomplete";
        if (count > 0)
        {
            if (results.All(r => r.UpdatesAvailable.HasValue))
                summary += $" · {updates} {(updates == 1 ? "update" : "updates")} available";
            summary += $" · {results.Sum(r => r.Failures)} failed";
        }
        return summary + " · " + ProfileRun.FormatDuration(elapsed);
    }

    private void ProfileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Border { DataContext: Profile profile } row) return;
        e.Handled = true;
        var session = string.Equals(backupPath, profile.Path, StringComparison.OrdinalIgnoreCase)
            ? this : dashboardWorkers.GetValueOrDefault(profile.Path);
        var idle = !profileQueueActive && !profile.IsRunning && session?.operation is null &&
            session?.jobEditors.Count is not > 0 && session?.editingSettings != true && session?.managingVersions != true;
        var menu = new ContextMenu { PlacementTarget = row, Placement = e.CursorLeft < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint };
        void Add(string title, RoutedEventHandler action, bool enabled = true, ItemsControl? parent = null)
        {
            var item = new MenuItem { Header = title, IsEnabled = enabled };
            item.Click += action;
            (parent ?? menu).Items.Add(item);
        }
        Add("Open profile", (_, _) => OpenProfile(profile));
        menu.Items.Add(new Separator());
        Add("Check all", async (_, _) => { if (!profileQueueActive && !profile.IsRunning) await RunDashboardProfileAsync(profile, true); }, idle);
        Add("Update all", async (_, _) => { if (!profileQueueActive && !profile.IsRunning) await RunDashboardProfileAsync(profile, false); }, idle);
        var failed = session is not null ? session.FailedJobs().Length > 0 :
            profileResults.TryGetValue(profile.Path, out var saved) && saved.Values.Any(r => r.Snapshot.Indicator == JobIndicator.Failure);
        var retry = new MenuItem { Header = "Retry failed", IsEnabled = idle && failed };
        menu.Items.Add(retry);
        Add("Check", async (_, _) => await RetryProfileAsync(profile, true), parent: retry);
        Add("Update", async (_, _) => await RetryProfileAsync(profile, false), parent: retry);
        menu.Items.Add(new Separator());
        Add("Open containing folder", (_, _) => TryAction(() =>
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"/select,\"{Path.GetFullPath(profile.Path)}\"", UseShellExecute = true
            });
        }));
        Add("Profile settings…", (_, _) =>
        {
            OpenProfile(profile);
            if (VisibleSession.JobsView.IsVisible && string.Equals(VisibleSession.backupPath, profile.Path, StringComparison.OrdinalIgnoreCase))
                VisibleSession.OpenSettings(global: false);
        }, idle);
        menu.Items.Add(new Separator());
        Add("Remove from list", (_, _) => RemoveListedProfile(profile), idle && !HasRunningProfiles && session?.dirty != true);
        menu.IsOpen = true;
    }

    private async Task RetryProfileAsync(Profile profile, bool check)
    {
        if (profileQueueActive || profile.IsRunning) return;
        OpenProfile(profile);
        var session = VisibleSession;
        if (!session.JobsView.IsVisible || !string.Equals(session.backupPath, profile.Path, StringComparison.OrdinalIgnoreCase)
            || session.operation is not null || session.jobEditors.Count != 0) return;
        if (check) await session.CheckJobsAsync(session.FailedJobs(), "No failed jobs to retry");
        else await session.UpdateRowsAsync(session.FailedJobs(), force: false);
    }

    private void RemoveListedProfile(Profile profile)
    {
        if (HasRunningProfiles || HasProfileEditors || MessageBox.Show(this,
            $"Remove {profile.Name} from Profiles? The file will stay on disk.", "Remove from list",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (HasRunningProfiles || HasProfileEditors) return;
        if (dashboardWorkers.TryGetValue(profile.Path, out var worker))
        {
            ReleaseIdleSession(worker);
            if (dashboardWorkers.ContainsKey(profile.Path)) return;
        }
        if (string.Equals(backupPath, profile.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (dirty) return;
            SwitchProfileActivity(null);
            backupPath = null;
            backup = new(new System.Xml.Linq.XElement("Jobs"));
            RefreshJobs();
        }
        profilePaths.Remove(profile.Path);
        profileRows.Remove(profile.Path);
        profileResults.Remove(profile.Path);
        profileActivity.Remove(profile.Path);
        preferences.HiddenProfiles = preferences.HiddenProfiles.Append(profile.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        preferences.ProfileCounts.Remove(profile.Path);
        preferences.Runs.Remove(profile.Path);
        if (preferences.Schedule.Profiles is { } paths)
            preferences.Schedule = preferences.Schedule with { Profiles = paths.Except([profile.Path], StringComparer.OrdinalIgnoreCase).ToArray() };
        RefreshProfiles();
        SavePreferences(reportFailure: true);
    }

    private async void ProfileDetails(object sender, ToolTipEventArgs e)
    {
        if (sender is not Button { Tag: Profile profile } button) return;
        var text = profile.Path + "\nCtrl+click to select or deselect.";
        if (preferences.ProfileOrder == "Custom") text += " Drag to reorder.";
        if (nextSchedule is { } next && preferences.Schedule.Profiles?.Contains(profile.Path, StringComparer.OrdinalIgnoreCase) == true)
            text += $"\nNext scheduled {(preferences.Schedule.CheckOnly ? "check" : "update")} · {next.LocalDateTime:g}";
        var tip = new TextBlock { Text = text };
        button.ToolTip = tip;
        if (!JobDatabase.IsDatabase(profile.Path)) return;
        var time = await Task.Run(() => LatestBackupTime(profile.Path));
        tip.Text += time.HasValue ? $"\nLast backup · {time.Value:g}" : "\nNo verified backup found";
    }

    private static DateTime? LatestBackupTime(string path)
    {
        try
        {
            var prefix = Path.GetFileName(path) + "_";
            var files = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.bak")
                .Where(file => Path.GetFileName(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file)[prefix.Length..],
                        ["yyyy-MM-dd", "yyyy-MM-dd-HH"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .OrderByDescending(File.GetLastWriteTimeUtc);
            foreach (var file in files)
            {
                try { JobDatabase.CheckIntegrity(file); return File.GetLastWriteTime(file); }
                catch (Exception error) when (IsExpected(error)) { }
            }
        }
        catch (Exception error) when (IsExpected(error)) { }
        return null;
    }
}
