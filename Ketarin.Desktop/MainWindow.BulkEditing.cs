using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private JobRow[] FailedJobs() => JobsInSortOrder().Where(row => row.Indicator == JobIndicator.Failure && row.Enabled).ToArray();
    private async void RetryFailedChecks(object sender, RoutedEventArgs e)
        => await CheckJobsAsync(FailedJobs(), "No failed jobs to retry");
    private async void RetryFailedUpdates(object sender, RoutedEventArgs e)
        => await UpdateRowsAsync(FailedJobs(), force: false);

    private void BulkEditJobs(object sender, RoutedEventArgs e)
    {
        if (operation is not null) return;
        var selection = SelectedJobsInSortOrder();
        if (selection.Length < 2) { Status.Text = "Select at least two jobs to bulk edit."; return; }
        if (selection.Any(row => jobEditors.ContainsKey(row.Xml))) { Status.Text = "Close the selected job editors before bulk editing."; return; }

        var fields = new StackPanel { Margin = new Thickness(12) };
        var changes = new List<(CheckBox Apply, Func<XElement, bool> Change)>();
        void Add(string label, FrameworkElement input, Func<XElement, bool> change)
        {
            var check = new CheckBox { Content = label, Width = 205, VerticalAlignment = VerticalAlignment.Center };
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check); row.Children.Add(input);
            input.IsEnabled = false;
            check.Checked += (_, _) => input.IsEnabled = true;
            check.Unchecked += (_, _) => input.IsEnabled = false;
            fields.Children.Add(row); changes.Add((check, change));
        }
        bool Put(XElement job, string name, object? value) { job.SetElementValue(name, value); return true; }
        var category = new ComboBox { IsEditable = true, ItemsSource = KnownCategories() };
        Add("Category", category, job => Put(job, "Category", category.Text.Trim()));
        var folder = new TextBox();
        Add("Download folder", folder, job => Put(job, "TargetPath", folder.Text.Trim().TrimEnd('\\','/') + "\\"));
        ComboBox BoolChoice() => new() { ItemsSource = new[] { "Yes", "No" }, SelectedIndex = 0 };
        var enabled = BoolChoice();
        Add("Enabled", enabled, job => Put(job, "Enabled", enabled.SelectedIndex == 0));
        var checkOnly = BoolChoice();
        Add("Check for updates only", checkOnly, job => Put(job, "CheckForUpdatesOnly", checkOnly.SelectedIndex == 0));
        var delete = BoolChoice();
        Add("Delete previous download", delete, job => Put(job, "DeletePreviousFile", delete.SelectedIndex == 0));
        var retain = new ComboBox { ItemsSource = new[] { "Legacy", "Keep all versions", "Keep newest N versions" }, SelectedIndex = 0 };
        var count = new TextBox { Text = "2", Width = 65, Margin = new Thickness(6,0,0,0) };
        var retainPanel = new DockPanel();
        DockPanel.SetDock(count, Dock.Right); retainPanel.Children.Add(count); retainPanel.Children.Add(retain);
        count.IsEnabled = false;
        retain.SelectionChanged += (_, _) => count.IsEnabled = retain.SelectedIndex == 2;
        Add("Version retention", retainPanel, job =>
        {
            job.SetElementValue(DownloadVersions.ModeName, retain.SelectedIndex switch { 1 => "All", 2 => "Count", _ => null });
            return Put(job, DownloadVersions.CountName, retain.SelectedIndex == 2 ? int.Parse(count.Text) : null);
        });
        var agent = new TextBox();
        Add("User agent", agent, job => Put(job, "UserAgent", agent.Text.Trim()));
        var order = new TextBox { Text = "0" };
        Add("Installation order", order, job => Put(job, "InstallOrder", int.Parse(order.Text)));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12,0,12,12) };
        var apply = new Button { Content = "Apply", IsDefault = true };
        actions.Children.Add(apply); actions.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var dialog = new Window { Owner = UiOwner, Title = $"Edit {selection.Length} selected jobs", Content = DialogLayout.ScrollableForm(fields, actions),
            Width = 590, SizeToContent = SizeToContent.Height, MaxHeight = DialogLayout.AvailableHeight(UiOwner), ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "BulkEdit");
        apply.Click += (_, _) =>
        {
            var selected = changes.Where(change => change.Apply.IsChecked == true).ToArray();
            if (selected.Length == 0) { dialog.DialogResult = false; return; }
            if ((changes[1].Apply.IsChecked == true && string.IsNullOrWhiteSpace(folder.Text)) ||
                (changes[5].Apply.IsChecked == true && retain.SelectedIndex == 2 && (!int.TryParse(count.Text, out var n) || n is < 1 or > 10000)) ||
                (changes[7].Apply.IsChecked == true && !int.TryParse(order.Text, out _)))
            { MessageBox.Show(dialog, "Enter a download folder, valid retention count (1–10000), or valid installation order for the selected fields."); return; }
            if (operation is not null || selection.Any(row => row.Xml.Document != backup)) return;
            var drafts = selection.Select(row => (Row: row, Draft: new XElement(row.Xml))).ToArray();
            foreach (var (_, draft) in drafts)
                foreach (var change in selected) change.Change(draft);
            foreach (var (row, draft) in drafts)
            {
                row.Xml.ReplaceNodes(draft.Nodes());
                row.RefreshDefinition();
                row.RefreshDisplayTarget();
            }
            SetDirty();
            RefreshJobs(selection[0].Xml);
            Status.Text = $"Updated {selection.Length} job definitions";
            dialog.DialogResult = true;
        };
        dialog.ShowDialog();
    }
}
