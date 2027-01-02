using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private readonly SemaphoreSlim liveColumnSlots = new(4);
    private readonly HashSet<JobRow> loadingLiveColumns = [];
    private readonly HashSet<JobRow> loadedLiveColumns = [];
    private (int Index, XElement Definition)[] liveCustomColumns = [];
    private CancellationTokenSource? liveColumnScope;
    private bool refreshingCachedColumns;

    private void StopLiveCustomColumns()
    {
        if (liveColumnScope is { } scope)
        {
            liveColumnScope = null;
            scope.Cancel();
            scope.Dispose();
        }
        loadingLiveColumns.Clear();
        loadedLiveColumns.Clear();
    }

    private void ResetLiveCustomColumns(XElement[] columns)
    {
        StopLiveCustomColumns();
        liveCustomColumns = columns.Select((column, index) => (Index: index, Definition: column))
            .Where(item => ((string?)item.Definition.Attribute("Name"))?.StartsWith('!') == true)
            .Select(item => (item.Index, new XElement(item.Definition))).ToArray();
        StartLiveCustomColumns();
    }

    private void StartLiveCustomColumns()
    {
        if (JobsView.Visibility != Visibility.Visible || liveCustomColumns.Length == 0)
            return;
        liveColumnScope ??= new CancellationTokenSource();
        foreach (var row in Jobs.Items.OfType<JobRow>())
            if (Jobs.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow { IsVisible: true })
                _ = LoadLiveCustomColumnsAsync(row);
    }

    private void JobsLoadingRow(object sender, DataGridRowEventArgs e)
    {
        if (!refreshingCachedColumns && e.Row.Item is JobRow row)
            _ = LoadLiveCustomColumnsAsync(row);
    }

    private async Task LoadLiveCustomColumnsAsync(JobRow row)
    {
        if (UiOwner.updateCoordinator.Closing || liveColumnScope is not { } scope || loadedLiveColumns.Contains(row) || !loadingLiveColumns.Add(row))
            return;
        var token = scope.Token;
        try
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            await liveColumnSlots.WaitAsync(token);
            try
            {
                if (operation is not null || row.Xml.Document != backup
                    || Jobs.ItemContainerGenerator.ContainerFromItem(row) is not DataGridRow { IsVisible: true })
                    return;
                var columns = liveCustomColumns.Where(item => Jobs.Columns.Any(column =>
                    column.Visibility == Visibility.Visible && column.SortMemberPath == $"CustomValues[{item.Index}]")).ToArray();
                if (columns.Length == 0)
                    return;
                var snapshot = new XDocument(Ketarin.ApplicationJob.Snapshot(row.Xml));
                WorkspaceProxy.Attach(snapshot, backup.Annotation<WorkspaceProxy>()?.Proxy);
                var values = await CustomColumnValues.ResolveAsync(snapshot.Root!.Element("ApplicationJob")!,
                    columns.Select(column => column.Definition).ToArray(), token, WriteLog, allowVariableScripts: false);
                if (token.IsCancellationRequested || operation is not null || row.Xml.Document != backup)
                    return;
                var combined = (string[])row.CustomValues.Clone();
                for (var i = 0; i < columns.Length; i++)
                    combined[columns[i].Index] = values[i];
                loadedLiveColumns.Add(row);
                row.SetCustomValues(combined);
            }
            finally { liveColumnSlots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (CustomColumnValues.IsExpected(error))
        {
            WriteLog($"{row.Name}: {error.Message}");
        }
        finally
        {
            if (liveColumnScope == scope)
                loadingLiveColumns.Remove(row);
        }
    }

    private sealed class ColumnDraft(XElement definition)
    {
        public string Name { get; set; } = (string?)definition.Attribute("Name") ?? "";
        public string Expression { get; set; } = definition.Value;

        internal XElement ToXml()
        {
            var copy = new XElement(definition) { Value = Expression.Trim() };
            copy.SetAttributeValue("Name", Name.Trim());
            return copy;
        }
    }

    private static void EditCustomColumns(Window owner, XElement section)
    {
        var entries = new ObservableCollection<ColumnDraft>(section.Elements("Column").Select(column => new ColumnDraft(column)));
        var grid = new DataGrid
        {
            ItemsSource = entries, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Column name", Binding = new Binding(nameof(ColumnDraft.Name)), Width = 155 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Variable expression", Binding = new Binding(nameof(ColumnDraft.Expression)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var add = new Button { Content = "Add column" };
        var remove = new Button { Content = "Remove column" };
        var save = new Button { Content = "OK" };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var feedback = new TextBlock { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var buttons = new WrapPanel();
        foreach (var button in new[] { add, remove, save, cancel })
            buttons.Children.Add(button);
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(buttons);
        footer.Children.Add(feedback);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(grid);
        var dialog = new Window
        {
            Owner = owner, Title = "Custom columns", Content = panel, Width = 600, Height = 420,
            MinWidth = 440, MinHeight = 260, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, "CustomColumns");
        add.Click += (_, _) =>
        {
            var entry = new ColumnDraft(new XElement("Column", "{version}"));
            entries.Add(entry);
            grid.SelectedItem = entry;
            grid.ScrollIntoView(entry);
            grid.CurrentCell = new DataGridCellInfo(entry, grid.Columns[0]);
            grid.BeginEdit();
        };
        remove.Click += (_, _) =>
        {
            if (grid.SelectedItem is ColumnDraft entry)
                entries.Remove(entry);
        };
        save.Click += (_, _) =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            if (entries.Any(entry => string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Expression))
                || entries.Select(entry => entry.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            {
                feedback.Text = "Give each column a unique name and an expression.";
                return;
            }
            section.Elements("Column").Remove();
            section.Add(entries.Select(entry => entry.ToXml()));
            dialog.DialogResult = true;
        };
        dialog.ShowDialog();
    }
}
