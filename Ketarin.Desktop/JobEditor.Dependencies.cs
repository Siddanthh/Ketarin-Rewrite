using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using System.IO;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private sealed record DependencyChoice(Guid Id, string Name, string Category);

    private sealed class DependencyList : ListView
    {
        private readonly GridViewColumnHeader nameHeader = new() { Content = "Name" };
        private readonly GridViewColumnHeader categoryHeader = new() { Content = "Category" };
        private bool byCategory, descending;

        internal DependencyList()
        {
            SelectionMode = SelectionMode.Extended;
            var view = new GridView();
            view.Columns.Add(new GridViewColumn { Header = nameHeader, Width = 190,
                DisplayMemberBinding = new System.Windows.Data.Binding(nameof(DependencyChoice.Name)) });
            view.Columns.Add(new GridViewColumn { Header = categoryHeader, Width = 145,
                DisplayMemberBinding = new System.Windows.Data.Binding(nameof(DependencyChoice.Category)) });
            View = view;
            SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                var availableWidth = Math.Max(150, ActualWidth - 24);
                view.Columns[0].Width = Math.Max(90, availableWidth * .56);
                view.Columns[1].Width = Math.Max(60, availableWidth * .44);
            };
            nameHeader.Click += (_, _) => SortBy(false);
            categoryHeader.Click += (_, _) => SortBy(true);
            UpdateHeaders();
        }

        private void SortBy(bool category)
        {
            descending = byCategory == category && !descending;
            byCategory = category;
            UpdateHeaders();
            if (ItemsSource is System.Windows.Data.ListCollectionView view)
                view.CustomSort = System.Collections.Generic.Comparer<DependencyChoice>.Create(Compare);
        }

        private void UpdateHeaders()
        {
            var arrow = descending ? " ▼" : " ▲";
            nameHeader.Content = "Name" + (byCategory ? "" : arrow);
            categoryHeader.Content = "Category" + (byCategory ? arrow : "");
        }

        private int Compare(DependencyChoice? a, DependencyChoice? b)
        {
            if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            var result = byCategory ? comparer.Compare(a.Category, b.Category) : comparer.Compare(a.Name, b.Name);
            if (result == 0) result = byCategory ? comparer.Compare(a.Name, b.Name) : comparer.Compare(a.Category, b.Category);
            if (result == 0) result = a.Id.CompareTo(b.Id);
            return descending ? -Math.Sign(result) : Math.Sign(result);
        }

        internal void SetRows(IEnumerable<DependencyChoice> rows) =>
            ItemsSource = new System.Windows.Data.ListCollectionView(rows.ToArray())
            { CustomSort = System.Collections.Generic.Comparer<DependencyChoice>.Create(Compare) };
    }

    private void RefreshDependencySummary()
    {
        var count = JobDependencies.Read(Job).Length;
        DependencySummary.Text = (count == 0 ? "No dependencies" : $"{count} required application(s)") +
            (JobDependencies.Priority(Job) == 0 ? " · Default order" : $" · Order {JobDependencies.Priority(Job)}");
    }

    private void EditInstallDependencies(object sender, RoutedEventArgs args)
    {
        var own = JobDependencies.Id(Job);
        var selected = JobDependencies.Read(Job).ToHashSet();
        var candidates = (editorWorkspace?.Elements("ApplicationJob") ?? []).Where(job => JobDependencies.Id(job) is { } id && id != own)
            .OrderBy(JobDependencies.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var available = candidates.Select(job => new DependencyChoice(JobDependencies.Id(job)!.Value, JobDependencies.Name(job), new JobRow(job).CategoryGroup)).ToArray();
        var required = available.Concat(selected.Where(id => !available.Any(item => item.Id == id))
            .Select(id => new DependencyChoice(id, "Missing job: " + id, ""))).Where(item => selected.Contains(item.Id)).ToList();

        var content = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = "Required applications", FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "Install these first, or confirm they are already installed when starting a batch. Failed prerequisites block dependent jobs.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
        var orderRow = new DockPanel();
        var order = new TextBox { Text = JobDependencies.Priority(Job).ToString(), Width = 85, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(order, Dock.Right);
        orderRow.Children.Add(order);
        orderRow.Children.Add(new TextBlock { Text = "Installation order (0 = default; lower numbers first)", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(orderRow);
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var apply = new Button { Content = "Apply", IsDefault = true, MinWidth = 84 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(apply);
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 });
        DockPanel.SetDock(actions, Dock.Bottom);
        content.Children.Add(actions);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var search = new TextBox { ToolTip = "Search by name or category", Margin = new Thickness(8, 0, 0, 0) };
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        searchRow.Children.Add(new TextBlock { Text = "Search available applications", VerticalAlignment = VerticalAlignment.Center });
        searchRow.Children.Add(search);
        DockPanel.SetDock(searchRow, Dock.Top);
        content.Children.Add(searchRow);
        var left = new DockPanel();
        var availableLabel = new TextBlock { Text = "Available applications", Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(availableLabel, Dock.Top);
        left.Children.Add(availableLabel);
        var from = new DependencyList();
        left.Children.Add(from);
        grid.Children.Add(left);
        var buttons = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var add = new Button { Content = "Add →", MinWidth = 80 };
        var remove = new Button { Content = "← Remove", MinWidth = 80 };
        buttons.Children.Add(add); buttons.Children.Add(remove);
        Grid.SetColumn(buttons, 1); grid.Children.Add(buttons);
        var right = new DockPanel();
        var count = new TextBlock { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(count, Dock.Top); right.Children.Add(count);
        var to = new DependencyList();
        right.Children.Add(to);
        Grid.SetColumn(right, 2); grid.Children.Add(right);
        content.Children.Add(grid);

        void Refresh()
        {
            from.SetRows(available.Where(item => !required.Any(r => r.Id == item.Id) &&
                (item.Name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
                 item.Category.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase))));
            to.SetRows(required);
            availableLabel.Text = $"Available applications ({from.Items.Count})";
            count.Text = $"Required applications ({required.Count})";
            add.IsEnabled = remove.IsEnabled = false;
        }
        void AddSelected() { required.AddRange(from.SelectedItems.Cast<DependencyChoice>().ToArray()); Refresh(); }
        void RemoveSelected() { foreach (var item in to.SelectedItems.Cast<DependencyChoice>().ToArray()) required.Remove(item); Refresh(); }
        search.TextChanged += (_, _) => Refresh();
        from.SelectionChanged += (_, _) => add.IsEnabled = from.SelectedItems.Count > 0;
        to.SelectionChanged += (_, _) => remove.IsEnabled = to.SelectedItems.Count > 0;
        add.Click += (_, _) => AddSelected();
        remove.Click += (_, _) => RemoveSelected();
        from.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject origin &&
                ItemsControl.ContainerFromElement(from, origin) is ListViewItem) AddSelected();
        };
        to.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject origin &&
                ItemsControl.ContainerFromElement(to, origin) is ListViewItem) RemoveSelected();
        };
        from.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None && from.SelectedItems.Count > 0)
            { e.Handled = true; AddSelected(); }
        };
        to.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Delete &&
                System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None && to.SelectedItems.Count > 0)
            { e.Handled = true; RemoveSelected(); }
        };
        Refresh();
        var dialog = new Window { Owner = this, Title = "Install dependencies", Width = 880, Height = 480,
            MinWidth = 520, MinHeight = 350, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content };
        DialogLayout.RememberSize(dialog, "InstallDependencies");
        apply.Click += (_, _) =>
        {
            if (!int.TryParse(order.Text, out var priority)) { MessageBox.Show(dialog, "Enter a valid installation order."); return; }
            var ids = required.Select(item => item.Id).ToArray();
            var proposed = new XElement(Job);
            proposed.SetElementValue("InstallOrder", priority);
            proposed.Element("InstallDependencies")?.Remove();
            proposed.Add(new XElement("InstallDependencies", ids.Select(id => new XElement("Job", id))));
            try { _ = JobDependencies.Order(candidates.Append(proposed), job => job); }
            catch (InvalidDataException error) { MessageBox.Show(dialog, error.Message); return; }
            Job.SetElementValue("InstallOrder", priority == 0 ? null : priority);
            Job.Element("InstallDependencies")?.Remove();
            if (ids.Length > 0) Job.Add(new XElement("InstallDependencies", ids.Select(id => new XElement("Job", id))));
            RefreshDependencySummary();
            dialog.DialogResult = true;
        };
        dialog.ShowDialog();
    }
}
