using System.IO;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private XElement[] JobElements => backup.Root!.Elements("ApplicationJob").ToArray();
    private IEnumerable<string> KnownCategories() => JobElements.Select(job => (string?)job.Element("Category"))
        .OfType<string>();
    private JobRow? Selected => Jobs.SelectedItem as JobRow;
    private const string WorkspaceFilter = "Ketarin database (*.db)|*.db|Ketarin XML (*.xml)|*.xml";
    private const string XmlFilter = "Ketarin XML (*.xml)|*.xml|All files (*.*)|*.*";

    private void RefreshJobs(XElement? select = null)
    {
        var category = Categories.SelectedItem as string;
        var existing = Jobs.ItemsSource is ListCollectionView previous
            ? previous.SourceCollection.Cast<JobRow>().ToDictionary(row => row.Xml) : [];
        var rows = new List<JobRow>(existing.Count);
        foreach (var element in backup.Root!.Elements("ApplicationJob"))
        {
            if (!existing.Remove(element, out var row))
            {
                row = new JobRow(element);
                row.StatusChanged += UpdateJobStatusCounts;
            }
            row.RefreshDisplayTarget();
            rows.Add(row);
        }
        foreach (var removed in existing.Values)
            removed.StatusChanged -= UpdateJobStatusCounts;
        var view = new ListCollectionView(new ObservableCollection<JobRow>(rows));
        // Rebuilding the selector must not re-filter the outgoing profile.
        Categories.SelectionChanged -= CategoryChanged;
        try
        {
            Categories.ItemsSource = new[] { "" }.Concat(rows.Select(row => row.Category)
                .Where(value => value.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)).ToArray();
            Categories.SelectedItem = category;
            if (Categories.SelectedIndex < 0) Categories.SelectedIndex = 0;
        }
        finally { Categories.SelectionChanged += CategoryChanged; }
        Jobs.ItemsSource = view;
        UpdateCustomColumns();
        // The filter needs the new categories and cached custom values.
        // Commit it together with sorting so WPF builds the view only once.
        var previousLookup = searchHasSharedVersion;
        try
        {
            searchHasSharedVersion = string.IsNullOrWhiteSpace(Search.Text) ? null : VersionLookup(backup.Root!);
            using var refresh = view.DeferRefresh();
            view.Filter = FilterRow;
            ApplyGrouping(view);
        }
        finally { searchHasSharedVersion = previousLookup; }
        if (select is not null)
            Jobs.SelectedItem = rows.FirstOrDefault(row => ReferenceEquals(row.Xml, select));
        UpdateFilteredJobCount(view);
        UpdateJobStatusCounts();
        SetFileLabel();
    }

    private sealed record EditedRowState(string Name, object? Sort, object? Group, bool Visible);
    private string ActiveJobSortField()
    {
        var column = Jobs.Columns.FirstOrDefault(column => column.SortDirection is not null) ?? Jobs.Columns.First(c => c.SortMemberPath == nameof(JobRow.Name));
        return !string.IsNullOrEmpty(column.SortMemberPath) ? column.SortMemberPath :
            column is DataGridBoundColumn { Binding: Binding binding } ? binding.Path.Path : nameof(JobRow.Name);
    }

    private Dictionary<JobRow, EditedRowState> CaptureEditedRowStates(IEnumerable<JobRow> rows)
    {
        var field = ActiveJobSortField();
        return rows.ToDictionary(row => row, row => new EditedRowState(row.Name,
            JobListValue(row, field, false), JobListValue(row, field, GroupJobs.IsChecked),
            FilterRow(row)));
    }

    private int editedViewportGeneration;

    // Ordinary edits do not reset the collection view. Only refresh the existing
    // view when the edited data actually affects ordering, grouping or filtering.
    private void RefreshEditedRows(Dictionary<JobRow, EditedRowState> edited)
    {
        if (Jobs.ItemsSource is not ListCollectionView view)
        {
            RefreshJobs();
            return;
        }
        var field = ActiveJobSortField();
        var selected = Jobs.SelectedItems.Cast<JobRow>().ToArray();
        var scroll = FindJobScrollViewer(Jobs);
        var verticalOffset = scroll?.VerticalOffset ?? 0;
        var horizontalOffset = scroll?.HorizontalOffset ?? 0;
        var needsRefresh = false;
        foreach (var (row, before) in edited)
        {
            row.RefreshDefinition();
            row.RefreshDisplayTarget();
            loadedLiveColumns.Remove(row);
            RefreshCachedColumnValues(row, CustomColumns);
            needsRefresh |= before.Name != row.Name || !Equals(before.Sort, JobListValue(row, field, false))
                || !Equals(before.Group, JobListValue(row, field, GroupJobs.IsChecked))
                || before.Visible != FilterRow(row);
        }
        if (needsRefresh)
        {
            // Refreshing the sorted view and restoring selection can request that
            // WPF bring the renamed row (now elsewhere in the list) into view.
            // Keep the viewport at its original offset, not the selected row.
            var generation = ++editedViewportGeneration;
            RequestBringIntoViewEventHandler suppressBring = (_, args) => args.Handled = true;
            Jobs.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBring, true);
            try
            {
                view.Refresh();
                foreach (var row in selected.Where(view.Contains))
                    if (!Jobs.SelectedItems.Contains(row)) Jobs.SelectedItems.Add(row);
                if (scroll is not null)
                {
                    Jobs.UpdateLayout();
                    scroll.ScrollToVerticalOffset(verticalOffset);
                    scroll.ScrollToHorizontalOffset(horizontalOffset);
                }
            }
            finally
            {
                // The modeless editor closes immediately after Apply. Delay the
                // final restoration until layout and activation have settled.
                _ = Jobs.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        if (scroll is not null && generation == editedViewportGeneration
                            && ReferenceEquals(Jobs.ItemsSource, view) && Jobs.IsVisible)
                        {
                            Jobs.UpdateLayout();
                            scroll.ScrollToVerticalOffset(verticalOffset);
                            scroll.ScrollToHorizontalOffset(horizontalOffset);
                        }
                    }
                    finally { Jobs.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBring); }
                }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
        }
        var categories = new[] { "" }.Concat(view.SourceCollection.Cast<JobRow>().Select(row => row.Category)
            .Where(value => value.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)).ToArray();
        if (!categories.SequenceEqual(Categories.Items.OfType<string>()))
        {
            var category = Categories.SelectedItem as string;
            Categories.ItemsSource = categories;
            Categories.SelectedItem = categories.Contains(category) ? category : "";
        }
        UpdateFilteredJobCount(view);
        UpdateJobStatusCounts();
        SetFileLabel();
        if (Selected is not null)
        {
            Variables.ItemsSource = Selected.Xml.Element("Variables")?.Elements("item")
                .Select(item => (string?)item.Element("key")?.Element("string")).OfType<string>().ToArray() ?? [];
            CurrentVersion.Text = (string?)Selected.Xml.Attribute(BackupFile.CurrentVersionAttribute) ?? "";
        }
        StartLiveCustomColumns();
    }

    // Keep the existing view, grouping and row containers when deleting jobs.
    private void RemoveJobRows(JobRow[] removed)
    {
        if (Jobs.ItemsSource is not ListCollectionView view ||
            view.SourceCollection is not ObservableCollection<JobRow> rows)
        {
            RefreshJobs();
            return;
        }
        var selected = removed.ToHashSet();
        var visible = Jobs.Items.OfType<JobRow>().ToArray();
        var index = Array.FindIndex(visible, selected.Contains);
        var next = index < 0 ? null : visible.Skip(index).FirstOrDefault(row => !selected.Contains(row))
            ?? visible.Take(index).LastOrDefault(row => !selected.Contains(row));
        var scroll = FindJobScrollViewer(Jobs);
        var offset = scroll?.VerticalOffset ?? 0;
        foreach (var row in removed)
        {
            row.StatusChanged -= UpdateJobStatusCounts;
            loadedLiveColumns.Remove(row);
            rows.Remove(row);
        }
        // Avoid refreshing the entire filter unless a category disappeared.
        var categories = new[] { "" }.Concat(rows.Select(row => row.Category)
            .Where(value => value.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)).ToArray();
        if (!categories.SequenceEqual(Categories.Items.OfType<string>()))
        {
            var category = Categories.SelectedItem as string;
            Categories.ItemsSource = categories;
            Categories.SelectedItem = categories.Contains(category) ? category : "";
        }
        if (next is not null && view.Contains(next))
            Jobs.SelectedItem = next;
        UpdateFilteredJobCount(view);
        UpdateJobStatusCounts();
        Jobs.UpdateLayout();
        scroll?.ScrollToVerticalOffset(offset);
    }

    private static ScrollViewer? FindJobScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindJobScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } child)
                return child;
        return null;
    }

    [Flags]
    private enum StatusBucket { None = 0, Idle = 1, Update = 2, Finished = 4, Failed = 8, Disabled = 16 }
    private readonly Dictionary<JobRow, StatusBucket> countedStatuses = new();
    private int idleJobs, updatedJobs, finishedJobs, failedJobs, disabledJobs;

    private static StatusBucket Bucket(JobRow row)
    {
        if (!row.Enabled) return StatusBucket.Disabled;
        return row.Indicator switch
        {
            JobIndicator.File => StatusBucket.Idle,
            JobIndicator.Failure => StatusBucket.Failed,
            JobIndicator.Update => StatusBucket.Finished | StatusBucket.Update,
            JobIndicator.Success => StatusBucket.Finished | (row.DownloadedUpdate ? StatusBucket.Update : StatusBucket.None),
            _ => StatusBucket.None,
        };
    }

    private void AdjustStatusCounts(StatusBucket bucket, int delta)
    {
        if ((bucket & StatusBucket.Idle) != 0) idleJobs += delta;
        if ((bucket & StatusBucket.Update) != 0) updatedJobs += delta;
        if ((bucket & StatusBucket.Finished) != 0) finishedJobs += delta;
        if ((bucket & StatusBucket.Failed) != 0) failedJobs += delta;
        if ((bucket & StatusBucket.Disabled) != 0) disabledJobs += delta;
    }

    private void UpdateJobStatusCounts(JobRow? changed = null)
    {
        if (JobStatusCounts is null || Jobs.ItemsSource is not ListCollectionView view)
            return;
        if (changed is null)
        {
            countedStatuses.Clear();
            idleJobs = updatedJobs = finishedJobs = failedJobs = disabledJobs = 0;
            foreach (JobRow row in view.SourceCollection)
            {
                var bucket = Bucket(row);
                countedStatuses[row] = bucket;
                AdjustStatusCounts(bucket, 1);
            }
            if (backupPath is { } path)
            {
                var count = countedStatuses.Count;
                preferences.ProfileCounts[path] = count;
                UiOwner.profileRows.GetValueOrDefault(path)?.SetCount(count);
            }
        }
        else
        {
            // An event from a removed row must not affect the new profile.
            if (!countedStatuses.TryGetValue(changed, out var previous)) return;
            var bucket = Bucket(changed);
            if (bucket == previous) return;
            AdjustStatusCounts(previous, -1);
            AdjustStatusCounts(bucket, 1);
            countedStatuses[changed] = bucket;
        }
        JobStatusCounts.Text = $"{idleJobs} idle · {updatedJobs} updates · {finishedJobs} finished · {failedJobs} failed · {disabledJobs} disabled";
    }

    private void GroupingChanged(object sender, RoutedEventArgs e)
    {
        if (Jobs.ItemsSource is ListCollectionView view)
            ApplyGrouping(view);
        SavePreferences();
    }

    private Func<XElement, bool>? searchHasSharedVersion;

    // Scope this index to one synchronous refresh. Only availability is shared.
    // Actual values can depend on the job, including its cached variables.
    private static Func<XElement, bool> VersionLookup(XElement root)
    {
        static bool HasVersion(IEnumerable<XElement> items) => items.Any(item => SharedVariables.Name(item) == "version");
        var common = HasVersion(SharedVariables.ForWorkspace(root));
        var categories = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (!common && root.Element("CategoryVariables") is { } scopes)
            foreach (var scope in scopes.Elements("Category"))
                if ((string?)scope.Attribute("Name") is { } name)
                    categories.TryAdd(name, HasVersion(scope.Elements("item")));
        return job => job.Parent == root
            ? common || categories.GetValueOrDefault(SharedVariables.CategoryName(job))
            : HasVersion(SharedVariables.ForJob(job));
    }

    private string? parsedSearch;
    private string[] searchTerms = [];

    private bool FilterRow(object item)
    {
        var search = Search.Text;
        if (!string.Equals(parsedSearch, search, StringComparison.Ordinal))
        {
            parsedSearch = search;
            searchTerms = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }
        var row = (JobRow)item;
        var category = Categories.SelectedItem as string;
        return (EnabledOnly.IsChecked is not bool enabled || row.Enabled == enabled)
            && (string.IsNullOrEmpty(category) || row.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
            && row.MatchesSearch(searchTerms, searchHasSharedVersion);
    }

    private XElement[] CustomColumns => CustomColumnValues.Definitions(backup.Root);

    private void UpdateCustomColumns()
    {
        if (preferencesReady)
            CaptureColumnLayout();
        foreach (var column in Jobs.Columns.Where(column => column is DataGridTextColumn text
            && text.Binding is Binding binding && binding.Path.Path.StartsWith("CustomValues[", StringComparison.Ordinal)).ToArray())
            Jobs.Columns.Remove(column);

        var columns = CustomColumns;
        for (var index = 0; index < columns.Length; index++)
        {
            Jobs.Columns.Add(new DataGridTextColumn
            {
                Header = (string?)columns[index].Attribute("Name"),
                Binding = new Binding($"CustomValues[{index}]"),
                Width = new DataGridLength(100),
                CanUserSort = true,
                SortMemberPath = $"CustomValues[{index}]",
            });
        }
        if (Jobs.ItemsSource is ListCollectionView view)
        {
            foreach (var row in view.SourceCollection.Cast<JobRow>())
            {
                row.CachedCustomValues = ReadCachedColumns(row, columns);
                row.SetCustomValues(row.CachedCustomValues);
            }
        }
        UpdateColumnVisibility();
        RestoreColumnLayout();
        ResetLiveCustomColumns(columns);
    }

    private void RefreshCustomColumns(object sender, RoutedEventArgs e)
    {
        var columns = CustomColumns;
        if (columns.Length == 0)
        {
            Status.Text = "Add custom columns in Workspace settings";
            return;
        }

        if (Jobs.ItemsSource is not ListCollectionView view)
            return;
        var rows = view.SourceCollection.Cast<JobRow>().ToArray();
        foreach (var row in rows)
            RefreshCachedColumnValues(row, columns);
        refreshingCachedColumns = true;
        try
        {
            ApplyGrouping(view);
            UpdateFilteredJobCount(view);
            Jobs.UpdateLayout();
        }
        finally { refreshingCachedColumns = false; }
        Status.Text = $"Refreshed custom columns for {rows.Length} jobs";
    }

    private void RefreshCachedColumnValues(JobRow row, XElement[] columns)
    {
        row.CachedCustomValues = ReadCachedColumns(row, columns);
        var values = row.CachedCustomValues;
        if (loadedLiveColumns.Contains(row))
        {
            values = (string[])values.Clone();
            foreach (var column in liveCustomColumns)
                values[column.Index] = row.CustomValues[column.Index];
        }
        row.SetCustomValues(values);
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();
    private void CategoryChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (Jobs?.ItemsSource is ListCollectionView view && JobCount is not null)
        {
            var previous = searchHasSharedVersion;
            try
            {
                searchHasSharedVersion = string.IsNullOrWhiteSpace(Search.Text) ? null : VersionLookup(backup.Root!);
                view.Refresh();
            }
            finally { searchHasSharedVersion = previous; }
            UpdateFilteredJobCount(view);
        }
    }

    private void UpdateFilteredJobCount(ListCollectionView view)
    {
        var total = view.SourceCollection is System.Collections.ICollection collection ? collection.Count : JobElements.Length;
        JobCount.Text = $"{view.Count} of {total} jobs";
        UpdateSelectionStatus();
    }

    private void JobSelected(object sender, SelectionChangedEventArgs e)
    {
        Variables.ItemsSource = Selected?.Xml.Element("Variables")?.Elements("item")
            .Select(item => (string?)item.Element("key")?.Element("string"))
            .OfType<string>().ToArray() ?? [];
        Variables.Text = "version";
        CurrentVersion.Text = (string?)Selected?.Xml.Attribute(BackupFile.CurrentVersionAttribute) ?? "";
        UpdateSelectionStatus();
    }

    private void UpdateSelectionStatus()
    {
        if (SelectionStatus is not null && Jobs is not null)
        {
            var total = Jobs.ItemsSource is ListCollectionView view
                && view.SourceCollection is System.Collections.ICollection collection ? collection.Count : JobElements.Length;
            SelectionStatus.Text = $"{Jobs.SelectedItems.Count} selected · {Jobs.Items.Count} shown · {total} total";
        }
    }

    private void InvertSelection(object sender, RoutedEventArgs e)
    {
        var before = Jobs.SelectedItems.Cast<JobRow>().ToHashSet();
        Jobs.UnselectAll();
        foreach (var row in Jobs.Items.Cast<JobRow>().Where(row => !before.Contains(row)))
            Jobs.SelectedItems.Add(row);
    }

    private void SelectVisibleJobs(object sender, RoutedEventArgs e) => Jobs.SelectAll();
}
