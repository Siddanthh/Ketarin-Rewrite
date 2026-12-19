using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private sealed class ConversionRow(JobConversion.Change change)
    {
        internal JobConversion.Change Change { get; } = change;
        public bool Include { get; set; }
        public string Name => (string?)Change.Job.Element("Name") ?? "";
        public string Category => (string?)Change.Job.Element("Category") ?? "";
        public string Summary => Change.Summary;
    }

    private void ConvertJobs(object sender, RoutedEventArgs e)
    {
        if (HasRunningProfiles) return;
        TryAction(() =>
        {
            var selection = Jobs.SelectedItems.OfType<JobRow>().ToArray();
            var all = JobsInSortOrder().ToArray();
            var scope = new ComboBox { ItemsSource = new[] { "All jobs in this profile", "Selected jobs" }, SelectedIndex = selection.Length > 1 ? 1 : 0, Width = 200 };
            var rows = new List<ConversionRow>();
            var table = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single,
                MinHeight = 150, HeadersVisibility = DataGridHeadersVisibility.Column };
            table.Columns.Add(new DataGridCheckBoxColumn { Header = "Apply", Binding = new Binding(nameof(ConversionRow.Include)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 60 });
            table.Columns.Add(new DataGridTextColumn { Header = "Application", Binding = new Binding(nameof(ConversionRow.Name)), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
            table.Columns.Add(new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(ConversionRow.Category)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            table.Columns.Add(new DataGridTextColumn { Header = "Proposed change", Binding = new Binding(nameof(ConversionRow.Summary)), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
            var before = new TextBox { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            var after = new TextBox { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            var details = new Grid { Margin = new Thickness(0,8,0,8) };
            details.ColumnDefinitions.Add(new ColumnDefinition()); details.ColumnDefinitions.Add(new ColumnDefinition());
            void AddPreview(string label, TextBox box, int column)
            {
                var pane = new DockPanel { Margin = new Thickness(4) };
                var caption = new Label { Content = label };
                DockPanel.SetDock(caption, Dock.Top);
                pane.Children.Add(caption); pane.Children.Add(box); Grid.SetColumn(pane, column); details.Children.Add(pane);
            }
            AddPreview("Before", before, 0); AddPreview("After", after, 1);
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8),
                Text = "Suggestions only. No network requests or scripts are run by the scan. Review each change: native sources may report a different version or filename, and structured instructions may differ in error handling. Unrecognized scripts, variables and other job settings are kept." };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) };
            var selectAll = new Button { Content = "Select all" };
            var clear = new Button { Content = "Clear all" };
            var apply = new Button { Content = "Apply selected", IsDefault = true };
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            var top = new WrapPanel();
            top.Children.Add(scope); top.Children.Add(selectAll); top.Children.Add(clear); top.Children.Add(status);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(apply); actions.Children.Add(cancel);
            var panel = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(info, Dock.Top); panel.Children.Add(info);
            DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
            DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
            var previews = new Grid();
            previews.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            previews.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
            Grid.SetRow(details, 1);
            previews.Children.Add(table);
            previews.Children.Add(details);
            panel.Children.Add(previews);
            var dialog = new Window { Owner = UiOwner, Title = "Convert jobs", Content = panel, Width = 1050, Height = 720, MinWidth = 640, MinHeight = 390,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            DialogLayout.RememberSize(dialog, "ConvertJobs");
            void Scan()
            {
                var source = scope.SelectedIndex == 1 ? selection : all;
                rows = source.Where(row => !jobEditors.ContainsKey(row.Xml)).SelectMany(row => JobConversion.Find(row.Xml)).Select(change => new ConversionRow(change)).ToList();
                table.ItemsSource = rows;
                status.Text = $"{rows.Count} suggestion(s) in {source.Length} job(s).";
                table.SelectedIndex = rows.Count > 0 ? 0 : -1;
                apply.IsEnabled = rows.Count > 0;
            }
            table.SelectionChanged += (_, _) =>
            {
                var change = (table.SelectedItem as ConversionRow)?.Change;
                before.Text = change is null ? "" : change.IsSource ? (string?)change.Before.Element("FixedDownloadUrl") ?? "" : (string?)change.Before.Element("Code") ?? "";
                after.Text = change?.After.ToString() ?? "";
            };
            void SetSelection(bool value)
            {
                table.CommitEdit(DataGridEditingUnit.Cell, true); table.CommitEdit(DataGridEditingUnit.Row, true);
                foreach (var row in rows) row.Include = value;
                table.Items.Refresh();
            }
            selectAll.Click += (_, _) => SetSelection(true);
            clear.Click += (_, _) => SetSelection(false);
            scope.SelectionChanged += (_, _) => Scan();
            apply.Click += (_, _) => TryAction(() =>
            {
                table.CommitEdit(DataGridEditingUnit.Cell, true); table.CommitEdit(DataGridEditingUnit.Row, true);
                var chosen = rows.Where(row => row.Include).Select(row => row.Change).ToArray();
                if (chosen.Length == 0) return;
                if (MessageBox.Show(dialog, $"Apply {chosen.Length} reviewed changes? Original variables will be preserved; converted setup scripts are replaced by structured instructions.", "Convert jobs", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                foreach (var change in chosen) change.Apply();
                SetDirty(); RefreshJobs(Selected?.Xml);
                Status.Text = $"Applied {chosen.Length} job conversion(s).";
                dialog.DialogResult = true;
            });
            Scan();
            editingSettings = true;
            try { dialog.ShowDialog(); } finally { editingSettings = false; }
        });
    }
}
