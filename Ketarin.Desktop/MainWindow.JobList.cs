using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private string typedJobPrefix = "";
    private long lastJobTyping;
    private JobRow? lastTypedJob;

    private void ResetJobTypingOnFocusLoss(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            ResetJobTyping();
    }

    private void ResetJobTyping()
    {
        typedJobPrefix = "";
        lastTypedJob = null;
    }

    private void JumpToTypedJob(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || e.Text.Any(char.IsControl))
            return;
        var now = Stopwatch.GetTimestamp();
        var continuing = typedJobPrefix.Length > 0 && ReferenceEquals(lastTypedJob, Jobs.SelectedItem)
            && Stopwatch.GetElapsedTime(lastJobTyping, now) < TimeSpan.FromSeconds(1);
        if (!continuing && string.IsNullOrWhiteSpace(e.Text))
            return;

        var rows = Jobs.Items.OfType<JobRow>().ToArray();
        if (rows.Length == 0)
            return;
        var selected = Array.IndexOf(rows, Jobs.SelectedItem as JobRow);
        var next = (selected + 1) % rows.Length;
        var prefix = continuing ? typedJobPrefix + e.Text : e.Text;
        var match = Find(prefix, continuing && selected >= 0 ? selected : next);
        if (match is null && continuing && e.Text.Equals(typedJobPrefix, StringComparison.CurrentCultureIgnoreCase))
        {
            // Repeating a single character cycles through matching names when there is no longer prefix match.
            prefix = e.Text;
            match = Find(prefix, next);
        }

        typedJobPrefix = prefix;
        lastJobTyping = now;
        lastTypedJob = match ?? Jobs.SelectedItem as JobRow;
        if (match is not null)
        {
            if (Jobs.SelectedItems.Count != 1 || !ReferenceEquals(Jobs.SelectedItem, match))
            {
                Jobs.UnselectAll();
                Jobs.SelectedItem = match;
            }
            Jobs.ScrollIntoView(match);
            if (Jobs.CurrentColumn is { Visibility: Visibility.Visible } column)
                Jobs.CurrentCell = new DataGridCellInfo(match, column);
            if (Jobs.ItemContainerGenerator.ContainerFromItem(match) is DataGridRow row)
                row.Focus();
        }
        e.Handled = true;

        JobRow? Find(string text, int start)
        {
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[(start + index) % rows.Length];
                if (row.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase))
                    return row;
            }
            return null;
        }
    }

    private void SelectJobGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CollectionViewGroup group })
            return;
        var members = group.Items.OfType<JobRow>().ToArray();
        if (members.Length == 0)
            return;
        Jobs.UnselectAll();
        foreach (var row in members)
            Jobs.SelectedItems.Add(row);
    }

    private void OpenJobActionMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button && JobActions.IsEnabled)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private static readonly (string Id, string Label)[] JobActionsById =
    [
        ("OpenWebsite", "Open website"), ("Edit", "Edit"), ("Update", "Update"),
        ("ForceDownload", "Force download"), ("InstallSelected", "Install"), ("OpenFile", "Open File"),
        ("OpenFolder", "Open folder"), ("CheckUpdate", "Check for update"), ("UpdateAndInstall", "Update and install"),
    ];

    private static bool TryReadJobGesture(string text, out (Key Key, ModifierKeys Modifiers) gesture)
    {
        gesture = default;
        try
        {
            const string doubleClick = "Double-click";
            if (text.EndsWith(doubleClick, StringComparison.OrdinalIgnoreCase))
            {
                var prefix = text[..^doubleClick.Length];
                if (prefix.Length == 0)
                    return true;
                if (prefix.EndsWith('+') && new KeyGestureConverter().ConvertFromInvariantString(prefix + "F12") is KeyGesture click)
                {
                    gesture = (Key.None, click.Modifiers);
                    return true;
                }
                return false;
            }
            if (new KeyGestureConverter().ConvertFromInvariantString(text) is KeyGesture key && key.Key != Key.None)
            {
                gesture = (key.Key, key.Modifiers);
                return true;
            }
        }
        catch (Exception error) when (error is FormatException or NotSupportedException or ArgumentException) { }
        return false;
    }

    private static string? FormatShortcut(Key key, ModifierKeys modifiers)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed)
            return null;
        try
        {
            var combo = new KeyGestureConverter().ConvertToInvariantString(
                new KeyGesture(key == Key.None ? Key.F12 : key, modifiers));
            return key == Key.None ? combo?.Replace("F12", "Double-click", StringComparison.Ordinal) : combo;
        }
        catch (NotSupportedException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private bool RunCustomJobGesture(Key key, ModifierKeys modifiers, object sender, RoutedEventArgs e)
        => RunCustomJobGestureForRow(key, modifiers, sender, e, Selected);

    private bool RunCustomJobGestureForRow(Key key, ModifierKeys modifiers, object sender, RoutedEventArgs e, JobRow? row)
    {
        foreach (var (id, text) in preferences.JobHotkeys)
        {
            if (operation is not null && id is not ("Update" or "ForceDownload" or "CheckUpdate")) continue;
            if (!TryReadJobGesture(text, out var gesture) || gesture != (key, modifiers))
                continue;
            RoutedEventHandler? action = id switch
            {
                "OpenWebsite" => (_, _) => OpenJobWebsiteFor(row),
                "Edit" when row is not null => (_, _) => EditJobFor(row),
                "OpenFile" when row is not null => key == Key.None ? (_, _) => OpenDownloadedFileFor(row) : OpenDownloadedFile,
                "OpenFolder" when row is not null => (_, _) => OpenOutputFolderFor(row),
                "Update" => UpdateSelection,
                "ForceDownload" => ForceSelection,
                "InstallSelected" => InstallJob,
                "CheckUpdate" => CheckSelected,
                "UpdateAndInstall" => InstallUpdatesForSelection,
                _ => null,
            };
            if (action is null)
                continue;
            action(sender, e);
            return true;
        }
        return false;
    }

    private void JobViewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.BrowserBack or Key.BrowserForward)
        {
            UiOwner.NavigateProfileFromInput(e.Key == Key.BrowserBack ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (displayedSession is { } session) { session.JobViewKeyDown(sender, e); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var focus = Keyboard.FocusedElement;
        var editingText = focus is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox;
        var jobShortcutScope = JobsView.IsVisible && !editingText;
        if ((operation is null || individualJobRun?.Priority.Accepting == true) && jobShortcutScope && Selected is not null
            && RunCustomJobGesture(key, Keyboard.Modifiers, sender, e))
        {
            e.Handled = true;
            return;
        }
        if (key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            OpenTutorial(sender, e);
            e.Handled = true;
            return;
        }
        if (key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
        {
            EditDownloadPreferences(sender, e);
            e.Handled = true;
            return;
        }
        if (JobsView.Visibility != Visibility.Visible)
            return;
        if (key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FindReplaceJobs(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ActivityPanel.IsExpanded = !ActivityPanel.IsExpanded;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowFind(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && jobShortcutScope)
        {
            SelectVisibleJobs(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && FindPanel.Visibility == Visibility.Visible)
        {
            CloseFind(sender, e);
            e.Handled = true;
        }
        else if (operation is null && Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D9)
        {
            OpenVariableUrl(e.Key - Key.D1);
            e.Handled = true;
        }
        else if (operation is null && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
        {
            AddApplicationFromMenu(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && Jobs.IsKeyboardFocusWithin)
        {
            EditJob(sender, e);
            e.Handled = true;
        }
        else if (jobShortcutScope)
        {
            RoutedEventHandler? action = (e.Key, Keyboard.Modifiers) switch
            {
                (Key.Enter, ModifierKeys.Control) => OpenOutputFolder,
                (Key.Enter, ModifierKeys.Control | ModifierKeys.Shift) => OpenDownloadedFile,
                (Key.F9, ModifierKeys.None) => ShowFileProperties,
                (Key.C, ModifierKeys.Control) => CopyJobs,
                (Key.I, ModifierKeys.Control) => InvertSelection,
                _ => null,
            };
            if (action is null && individualJobRun?.Priority.Accepting == true && Jobs.SelectedItems.Count > 0)
                action = (e.Key, Keyboard.Modifiers) switch
                {
                    (Key.U, ModifierKeys.Control) => UpdateSelection,
                    (Key.U, ModifierKeys.Control | ModifierKeys.Shift) => CheckSelected,
                    (Key.F5, ModifierKeys.Control) => ForceSelection,
                    _ => null,
                };
            if (action is null && operation is null)
                action = (e.Key, Keyboard.Modifiers) switch
                {
                    (Key.U, ModifierKeys.Control) => async (_, _) => await RunUpdateShortcutAsync(force: false, checkOnly: false),
                    (Key.U, ModifierKeys.Control | ModifierKeys.Shift) => async (_, _) => await RunUpdateShortcutAsync(force: false, checkOnly: true),
                    (Key.F5, ModifierKeys.Control) => async (_, _) => await RunUpdateShortcutAsync(force: true, checkOnly: false),
                    (Key.F2, ModifierKeys.None) => RenameDownloadedFile,
                    (Key.Delete, ModifierKeys.None) => RemoveJob,
                    (Key.V, ModifierKeys.Control) => PasteJobs,

                    (Key.D, ModifierKeys.Control) => DisableSelectedJobs,
                    (Key.E, ModifierKeys.Control) => EnableSelectedJobs,
                    _ => null,
                };
            if (action is not null)
            {
                action(sender, e);
                e.Handled = true;
            }
        }
    }

    private Task RunUpdateShortcutAsync(bool force, bool checkOnly)
    {
        var selected = Jobs.SelectedItems.Count > 0;
        var rows = selected ? SelectedJobsInSortOrder() : JobsInSortOrder();
        return checkOnly
            ? CheckJobsAsync(rows, "No jobs to check", explicitSelection: selected, fullProfile: !selected)
            : UpdateRowsAsync(rows, force, explicitSelection: selected, fullProfile: !selected && !force);
    }

    private JobRow[] SelectedJobsInSortOrder()
    {
        var selected = Jobs.SelectedItems.OfType<JobRow>().ToHashSet();
        return Jobs.Items.OfType<JobRow>().Where(selected.Contains).ToArray();
    }

    private void ShowFind(object sender, RoutedEventArgs e)
    {
        if (JobsView.Visibility != Visibility.Visible)
            return;
        FindPanel.Visibility = Visibility.Visible;
        Search.Focus();
        Search.SelectAll();
    }

    private void AddApplicationFromMenu(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        ShowJobView();
        AddJob(sender, e);
    }

    private void ExitKetarin(object sender, RoutedEventArgs e) => UiOwner.Close();

    private void DisableSelectedJobs(object sender, RoutedEventArgs e) => SetJobEnabled(Jobs.SelectedItems.Cast<JobRow>().ToArray(), false);
    private void EnableSelectedJobs(object sender, RoutedEventArgs e) => SetJobEnabled(Jobs.SelectedItems.Cast<JobRow>().ToArray(), true);

    private void SetJobEnabled(JobRow[] selection, bool enabled)
    {
        var changed = selection.Where(row => row.Enabled != enabled).ToArray();
        if (changed.Length == 0)
            return;
        foreach (var row in changed)
        {
            row.Xml.SetElementValue("Enabled", enabled);
            row.Xml.RemoveAnnotations<BatchDownload.JobEdit>();
            row.Xml.AddAnnotation(new BatchDownload.JobEdit());
            row.RefreshDefinition();
        }
        SetDirty();
        if (operation is not null)
            AutoSaveDatabase();
        RefreshJobs();
        Jobs.UnselectAll();
        foreach (var row in selection.Where(Jobs.Items.Contains))
            Jobs.SelectedItems.Add(row);
    }

    private void SelectJobForContextMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right && e.OriginalSource is DependencyObject origin
            && ItemsControl.ContainerFromElement(Jobs, origin) is DataGridRow row)
        {
            if (!row.IsSelected)
            {
                Jobs.UnselectAll();
                Jobs.SelectedItem = row.Item;
            }
            row.Focus();
        }
    }

    private void OpenJobWebsite(object sender, RoutedEventArgs e)
        => OpenJobWebsiteFor(Selected);

    private void OpenJobWebsiteFor(JobRow? row)
    {
        if (row is not null && (string?)row.Xml.Element("WebsiteUrl") is { Length: > 0 } website)
            OpenJobLink(row, website);
        else
            Status.Text = "This job has no website.";
    }

    private void OpenVariableUrl(int index)
    {
        if (Selected is not { } row)
            return;
        var definition = row.Xml.Element("Variables")?.Elements("item").ElementAtOrDefault(index)?
            .Element("value")?.Element("UrlVariable");
        var field = (string?)definition?.Element("VariableType") == "Textual"
            || definition?.Element("Url") is null ? "TextualContent" : "Url";
        if ((string?)definition?.Element(field) is { Length: > 0 } value)
            OpenJobLink(row, value);
    }

    private async void OpenJobLink(JobRow row, string template)
    {
        async Task<string> OpenAsync(XElement job, CancellationToken token, Action<string> log)
        {
            using var client = JobVariables.CreateClient(job);
            var value = await new JobVariables(client, job, log).ExpandAsync(template, token);
            if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                throw new InvalidDataException("The job link must be an HTTP or HTTPS URL.");
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                return "Opened job link";
            }
            catch (Win32Exception error)
            {
                log($"Could not launch the default browser: {error.Message}");
                try
                {
                    Clipboard.SetText(url.AbsoluteUri);
                    return "Could not launch the browser. Link copied.";
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    return "Could not launch the browser or copy the link.";
                }
            }
        }

        if (operation is not { } active)
        {
            await RunAsync(token => OpenAsync(row.Xml, token, WriteLog));
            return;
        }

        var source = row.Xml.Document;
        var batchToken = active.Token;
        void LogInProfile(string message)
        {
            if (ReferenceEquals(source, backup))
                WriteLog(message);
        }

        try
        {
            var snapshot = new XDocument(Ketarin.ApplicationJob.Snapshot(row.Xml));
            WorkspaceProxy.Attach(snapshot, source?.Annotation<WorkspaceProxy>()?.Proxy);
            LogInProfile(await OpenAsync(snapshot.Root!.Element("ApplicationJob")!, batchToken, LogInProfile));
        }
        catch (Exception) when (batchToken.IsCancellationRequested) { }
        catch (Exception error) when (IsExpected(error))
        {
            LogInProfile(error.Message);
        }
    }

    private void CloseFind(object sender, RoutedEventArgs e)
    {
        HideFind();
        Jobs.Focus();
    }

    private void HideFind()
    {
        FindPanel.Visibility = Visibility.Collapsed;
        Search.Clear();
        EnabledOnly.IsChecked = null;
        Categories.SelectedIndex = 0;
    }

    private void SortJobs(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        SetJobSort(ColumnKey(e.Column));
    }

    private const string IconSortKey = "BuiltIn:StatusIcon";

    private void SetJobSort(string key)
    {
        if (Jobs.ItemsSource is not ListCollectionView view) return;
        var current = preferences.SortFor(backupPath);
        preferences.SetSort(backupPath, new(key, current.Column == key && !current.Descending));
        ApplyGrouping(view);
        SavePreferences();
    }

    private void ApplyGrouping(ListCollectionView view) => ConfigureGrouping(view, false);

    private void ConfigureGrouping(ListCollectionView view, bool restoringSession)
    {
        var sort = preferences.SortFor(backupPath);
        var column = Jobs.Columns.FirstOrDefault(column => column.Visibility == Visibility.Visible
            && ColumnKey(column) == sort.Column) ?? Jobs.Columns.First(c => c.SortMemberPath == nameof(JobRow.Name));
        var descending = ColumnKey(column) == sort.Column && sort.Descending;
        var field = column.SortMemberPath;
        if (string.IsNullOrEmpty(field) && column is DataGridBoundColumn { Binding: Binding binding })
            field = binding.Path.Path;
        var grouped = GroupJobs.IsChecked;
        foreach (var candidate in Jobs.Columns)
            candidate.SortDirection = candidate == column
                ? descending ? ListSortDirection.Descending : ListSortDirection.Ascending
                : null;

        // Only reuse a plain name sort. Status, size, version and filtered
        // results can change while the profile is in the background.
        if (restoringSession && field == nameof(JobRow.Name) && !grouped && view.GroupDescriptions.Count == 0
            && view.CustomSort is JobComparer comparer && comparer.IsNameSort(descending)
            && string.IsNullOrWhiteSpace(Search.Text) && EnabledOnly.IsChecked is null
            && string.IsNullOrEmpty(Categories.SelectedItem as string))
            return;
        using var refresh = view.DeferRefresh();
        view.GroupDescriptions.Clear();
        view.CustomSort = new JobComparer(field, grouped, descending);
        if (grouped)
            view.GroupDescriptions.Add(new JobGroup(field));
    }

    private static string[] ReadCachedColumns(JobRow row, XElement[] columns)
    {
        if (columns.Length == 0)
            return Array.Empty<string>();
        var values = new string[columns.Length];
        try
        {
            var resolver = JobVariables.Cached(row.Xml);
            for (var i = 0; i < columns.Length; i++)
            {
                try { values[i] = resolver.ExpandAsync(columns[i].Value, CancellationToken.None, keepUnknown: true)
                    .GetAwaiter().GetResult(); }
                catch (Exception error) when (IsExpected(error)) { values[i] = ""; }
            }
        }
        catch (Exception error) when (IsExpected(error)) { }
        return values;
    }

    private sealed class JobGroup(string field) : GroupDescription
    {
        public override object GroupNameFromItem(object item, int level, CultureInfo culture) =>
            JobListValue((JobRow)item, field, grouping: true) switch
            {
                null => "",
                DateTime day => day.ToString("d", culture),
                bool enabled => enabled ? "Yes" : "No",
                var value => Convert.ToString(value, culture) ?? "",
            };

        public override bool NamesMatch(object groupName, object itemName) =>
            StringComparer.CurrentCultureIgnoreCase.Equals((string)groupName, (string)itemName);
    }

    private sealed class JobComparer(string field, bool grouped, bool descending) : IComparer
    {
        internal bool IsNameSort(bool reverse) => field == nameof(JobRow.Name) && !grouped && descending == reverse;

        public int Compare(object? x, object? y)
        {
            if (x is not JobRow left || y is not JobRow right)
                return 0;
            var comparison = CompareValues(JobListValue(left, field, grouped), JobListValue(right, field, grouped));
            if (comparison != 0)
                return descending ? -Math.Sign(comparison) : comparison;
            var byName = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            return grouped && descending ? -Math.Sign(byName) : byName;
        }

        private static int CompareValues(object? left, object? right) => (left, right) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            (string a, string b) => StringComparer.CurrentCultureIgnoreCase.Compare(a, b),
            (IComparable a, _) => a.CompareTo(right),
            _ => 0,
        };
    }

    private static object? JobListValue(JobRow row, string field, bool grouping) => field switch
    {
        nameof(JobRow.Name) => grouping && row.Name.Length > 0 ? row.Name[..1].ToUpper(CultureInfo.CurrentCulture) : row.Name,
        nameof(JobRow.LastUpdated) => grouping ? row.LastUpdated?.Date : row.LastUpdated,
        nameof(JobRow.Version) => row.Version,
        nameof(JobRow.Icon) => !row.Enabled ? "Disabled" : row.Indicator switch
        {
            JobIndicator.Success when row.DownloadedUpdate => "Downloaded",
            JobIndicator.Success => "Success",
            JobIndicator.Update => "Update available",
            JobIndicator.Downloaded => "Downloaded",
            JobIndicator.Failure => "Failed",
            JobIndicator.Running => "Running",
            _ => "Idle",
        },
        nameof(JobRow.Progress) => row.Progress,
        nameof(JobRow.Size) => row.Size,
        nameof(JobRow.Target) => grouping ? row.Target : row.DisplayTarget,
        nameof(JobRow.Category) => row.Category,
        nameof(JobRow.Source) => row.Source,
        nameof(JobRow.Enabled) => row.Enabled,
        nameof(JobRow.CheckOnly) => row.CheckOnly,
        nameof(JobRow.Result) => row.Result,
        _ when field.StartsWith("CustomValues[", StringComparison.Ordinal) && field.EndsWith(']')
            && int.TryParse(field.AsSpan("CustomValues[".Length, field.Length - "CustomValues[".Length - 1), out var index)
            && index >= 0 && index < row.CustomValues.Length => row.CustomValues[index] ?? "",
        _ => row.Name,
    };
}
