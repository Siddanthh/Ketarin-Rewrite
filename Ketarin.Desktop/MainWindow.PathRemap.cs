using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private sealed class PathMappingDraft
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
    }

    private void RemapDownloadPaths(object sender, RoutedEventArgs e)
    {
        if (operation is not null || !CanReplace())
            return;
        var content = new DockPanel { Margin = new Thickness(12) };
        var instructions = new TextBlock
        {
            Text = "Enter drive or folder pairs such as D:\\A and E:\\B. The most specific matching source applies to each download path.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(instructions, Dock.Top);
        content.Children.Add(instructions);
        var entries = new ObservableCollection<PathMappingDraft> { new() };
        var grid = new DataGrid
        {
            ItemsSource = entries, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "From", Binding = new Binding(nameof(PathMappingDraft.From)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "To", Binding = new Binding(nameof(PathMappingDraft.To)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var add = new Button { Content = "Add mapping" };
        var remove = new Button { Content = "Remove mapping" };
        var apply = new Button { Content = "Review and apply", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var button in new[] { add, remove, apply, cancel })
            buttons.Children.Add(button);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var footer = new StackPanel();
        footer.Children.Add(buttons);
        footer.Children.Add(feedback);
        DockPanel.SetDock(footer, Dock.Bottom);
        content.Children.Add(footer);
        content.Children.Add(grid);
        var dialog = new Window { Title = "Remap download paths", Owner = UiOwner, Content = content,
            Width = 600, Height = 420, MinWidth = 440, MinHeight = 260,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "RemapDownloadPaths");
        void FocusMapping(PathMappingDraft entry)
        {
            grid.SelectedItem = entry;
            grid.ScrollIntoView(entry);
            grid.CurrentCell = new DataGridCellInfo(entry, grid.Columns[0]);
            grid.Focus();
            grid.BeginEdit();
        }
        add.Click += (_, _) =>
        {
            var entry = new PathMappingDraft();
            entries.Add(entry);
            FocusMapping(entry);
        };
        remove.Click += (_, _) =>
        {
            if (grid.SelectedItem is PathMappingDraft entry)
                entries.Remove(entry);
        };
        apply.Click += (_, _) => TryAction(() =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            var mappings = DriveMappings.Prepare(entries.Where(entry =>
                    !string.IsNullOrWhiteSpace(entry.From) || !string.IsNullOrWhiteSpace(entry.To))
                .Select(entry => (entry.From, entry.To)));
            if (mappings.Length == 0)
            {
                feedback.Text = "Add at least one folder or drive pair.";
                return;
            }
            var changes = JobElements.SelectMany(job => job.Elements()
                .Where(element => element.Name.LocalName is "TargetPath" or "PreviousLocation"))
                .Select(field => (Field: field, Path: DriveMappings.Replace(field.Value, mappings)))
                .Where(change => change.Field.Value != change.Path).ToArray();
            if (changes.Length == 0)
            {
                feedback.Text = "No download paths match these mappings.";
                return;
            }
            if (!ConfirmDownloadPathRemap(dialog, changes.Select(change =>
                $"{change.Field.Value} → {change.Path}")))
                return;
            foreach (var (field, path) in changes)
            {
                if (field.Name == "PreviousLocation")
                    BackupFile.RememberPreviousPath(field.Parent!, path);
                else
                    field.Value = path;
            }
            SetDirty();
            RefreshJobs(Selected?.Xml);
            dialog.DialogResult = true;
        });
        dialog.Loaded += (_, _) => FocusMapping(entries[0]);
        dialog.ShowDialog();
    }

    private static bool ConfirmDownloadPathRemap(Window owner, IEnumerable<string> changes)
    {
        var paths = new ListBox { ItemsSource = changes, MinHeight = 100 };
        var apply = new Button { Content = "Apply remap", MinWidth = 88 };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsDefault = true, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        var content = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(paths);
        var review = new Window { Owner = owner, Title = "Review download path changes", Content = content,
            Width = 740, Height = 320, MinWidth = 420, MinHeight = 210, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(review, "ReviewDownloadPaths");
        apply.Click += (_, _) => review.DialogResult = true;
        return review.ShowDialog() == true;
    }
}
