using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private sealed record InstallSelection(Dictionary<JobRow, string?> Packages, HashSet<Guid> ConfirmedDependencies);

    private InstallSelection? ChooseInstallVersions(JobRow[] selection, bool update = false)
    {
        var panel = new StackPanel { Margin = new Thickness(4) };
        var choices = new List<(JobRow Row, CheckBox Selected, ComboBox? Picker, string? Single)>();
        foreach (var row in selection)
        {
            var versions = update ? [] : DownloadVersions.Available(row.Xml);
            var item = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            var check = new CheckBox { Content = row.Name, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            item.Children.Add(check);
            ComboBox? picker = null;
            FrameworkElement versionControl;
            if (update)
                versionControl = new TextBlock { Text = "Latest version", VerticalAlignment = VerticalAlignment.Center };
            else if (versions.Length > 1)
            {
                picker = new ComboBox { ItemsSource = versions, DisplayMemberPath = nameof(DownloadVersions.VersionFile.Label), SelectedIndex = 0,
                    ToolTip = "Choose the locally downloaded version to install." };
                versionControl = picker;
            }
            else
                versionControl = new TextBlock { Text = versions.FirstOrDefault()?.Label ?? "Package missing",
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(versionControl, 1);
            item.Children.Add(versionControl);
            panel.Children.Add(item);
            choices.Add((row, check, picker, versions.FirstOrDefault()?.Path));
        }
        var dependencyPanel = new StackPanel();
        var dependencyGroup = new GroupBox { Header = "Required applications", Content = dependencyPanel, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Insert(0, dependencyGroup);
        var existing = JobElements.Where(job => JobDependencies.Id(job) is not null)
            .GroupBy(job => JobDependencies.Id(job)!.Value).ToDictionary(group => group.Key, group => group.First());
        var confirmations = new Dictionary<Guid, CheckBox>();
        void RefreshDependencies()
        {
            var selected = choices.Where(choice => choice.Selected.IsChecked == true).Select(choice => choice.Row.Xml).ToArray();
            var active = selected.Select(JobDependencies.Id).OfType<Guid>().ToHashSet();
            var required = JobDependencies.RequiredBy(selected);
            var previous = confirmations.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToHashSet();
            confirmations.Clear();
            dependencyPanel.Children.Clear();
            dependencyGroup.Visibility = required.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (required.Count == 0) return;
            dependencyPanel.Children.Add(new TextBlock { Text = "Confirm prerequisites already installed, or include them in the batch. Unconfirmed or failed prerequisites block dependent jobs.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 8) });
            foreach (var id in required.OrderBy(id => existing.TryGetValue(id, out var job) ? JobDependencies.Name(job) : id.ToString(), StringComparer.CurrentCultureIgnoreCase))
            {
                var known = existing.TryGetValue(id, out var job);
                var name = known ? JobDependencies.Name(job!) : "Missing job: " + id;
                var dependents = string.Join(", ", selected.Where(item => JobDependencies.Read(item).Contains(id)).Select(JobDependencies.Name));
                var line = new Grid { Margin = new Thickness(4, 3, 4, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                var labels = new StackPanel();
                labels.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
                labels.Children.Add(new TextBlock { Text = "Required by: " + dependents, TextWrapping = TextWrapping.Wrap });
                line.Children.Add(labels);
                FrameworkElement status;
                if (active.Contains(id))
                    status = new TextBlock { Text = "Included in batch", VerticalAlignment = VerticalAlignment.Center };
                else if (!known)
                    status = new TextBlock { Text = "Unavailable", VerticalAlignment = VerticalAlignment.Center };
                else
                {
                    var check = new CheckBox { Content = "Already installed", IsChecked = previous.Contains(id), VerticalAlignment = VerticalAlignment.Center };
                    confirmations.Add(id, check);
                    status = check;
                }
                Grid.SetColumn(status, 1);
                line.Children.Add(status);
                dependencyPanel.Children.Add(line);
            }
        }
        foreach (var choice in choices)
        {
            choice.Selected.Checked += (_, _) => RefreshDependencies();
            choice.Selected.Unchecked += (_, _) => RefreshDependencies();
        }
        RefreshDependencies();
        var install = new Button { Content = update ? "Update and install" : "Install", IsDefault = true, MinWidth = 84 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(install);
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var content = new DockPanel { Margin = new Thickness(12) };
        var title = new TextBlock { Text = update ? "Select the applications to update and install." : "Select the packages to install. The latest locally available version is selected by default.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 10) };
        DockPanel.SetDock(title, Dock.Top);
        content.Children.Add(title);
        DockPanel.SetDock(actions, Dock.Bottom);
        content.Children.Add(actions);
        content.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 500 });
        var dialog = new Window { Title = $"{(update ? "Update and install" : "Install")} {selection.Length} application(s)", Owner = UiOwner, Content = content,
            Width = 670, MaxHeight = DialogLayout.AvailableHeight(UiOwner), SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize };
        install.Click += (_, _) =>
        {
            if (choices.Any(choice => choice.Selected.IsChecked == true))
                dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true
            ? new InstallSelection(choices.Where(choice => choice.Selected.IsChecked == true).ToDictionary(choice => choice.Row,
                choice => (choice.Picker?.SelectedItem as DownloadVersions.VersionFile)?.Path ?? choice.Single),
                confirmations.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToHashSet())
            : null;
    }

    private bool managingVersions;
    private void ManageDownloadedVersions(object sender, RoutedEventArgs args) => ShowDownloadedVersions(false);
    private void RollbackDownloadedVersion(object sender, RoutedEventArgs args) => ShowDownloadedVersions(true);

    private void ShowDownloadedVersions(bool rollbackFirst)
    {
        if (operation is not null || managingVersions || Jobs.SelectedItems.Count != 1 || Selected is not { } row) return;
        var list = new ListView { SelectionMode = SelectionMode.Single, MinHeight = 170 };
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Version", Width = 150, DisplayMemberBinding = new System.Windows.Data.Binding("Label") });
        view.Columns.Add(new GridViewColumn { Header = "Downloaded", Width = 150, DisplayMemberBinding = new System.Windows.Data.Binding("Date.LocalDateTime") { StringFormat = "g" } });
        view.Columns.Add(new GridViewColumn { Header = "File", Width = 370, DisplayMemberBinding = new System.Windows.Data.Binding("Path") });
        list.View = view;
        var pin = new Button { Content = "Pin" };
        var open = new Button { Content = "Open File" };
        var folder = new Button { Content = "Open folder" };
        var rollback = new Button { Content = "Rollback" };
        var remove = new Button { Content = "Delete version" };
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var button in new[] { rollback, pin, open, folder, remove, close }) buttons.Children.Add(button);
        var content = new DockPanel { Margin = new Thickness(12) };
        var hint = new TextBlock { Text = "Rollback makes a retained package current without installing it or deleting other versions. Pinned versions are protected from automatic cleanup.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(hint, Dock.Top);
        content.Children.Add(hint);
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(list);
        var dialog = new Window { Owner = UiOwner, Title = $"Downloaded versions — {row.Name}", Content = content,
            Width = 735, Height = 330, MinWidth = 450, MinHeight = 250, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "DownloadedVersions");
        void UpdateButtons()
        {
            var selected = list.SelectedItem as DownloadVersions.VersionFile;
            pin.Content = selected?.Pinned == true ? "Unpin" : "Pin";
            pin.IsEnabled = open.IsEnabled = folder.IsEnabled = selected is not null;
            remove.IsEnabled = selected is { Latest: false, Entry: not null };
            rollback.IsEnabled = selected is { Entry: not null, Hash: not null }
                && (bool?)selected.Entry.Attribute("unverified") != true
                && !DownloadVersions.SamePath(BackupFile.PreviousPath(row.Xml), selected.Path);
        }
        void Refresh(string? keep = null)
        {
            var files = DownloadVersions.Available(row.Xml);
            list.ItemsSource = files;
            list.SelectedItem = files.FirstOrDefault(file => DownloadVersions.SamePath(file.Path, keep)) ?? files.FirstOrDefault();
            UpdateButtons();
        }
        list.SelectionChanged += (_, _) => UpdateButtons();
        pin.Click += async (_, _) =>
        {
            if (list.SelectedItem is not DownloadVersions.VersionFile version) return;
            buttons.IsEnabled = list.IsEnabled = false;
            try
            {
                var entry = version.Entry ?? DownloadVersions.RegisterExisting(row.Xml, version.Path,
                    await DirectDownload.HashFileAsync(version.Path, CancellationToken.None));
                entry.SetAttributeValue("pinned", !version.Pinned);
                if (!version.Pinned) DownloadVersions.MarkRetained(entry);
                SetDirty();
                Refresh(version.Path);
            }
            catch (Exception error) when (IsExpected(error))
            { MessageBox.Show(dialog, error.Message, "Downloaded versions", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { buttons.IsEnabled = list.IsEnabled = true; }
        };
        open.Click += (_, _) =>
        {
            if (list.SelectedItem is DownloadVersions.VersionFile version)
                TryAction(() => { using var process = Process.Start(new ProcessStartInfo(version.Path) { UseShellExecute = true }); });
        };
        folder.Click += (_, _) =>
        {
            if (list.SelectedItem is DownloadVersions.VersionFile version)
                TryAction(() => { using var process = Process.Start(new ProcessStartInfo(Path.GetDirectoryName(version.Path)!) { UseShellExecute = true }); });
        };
        rollback.Click += async (_, _) =>
        {
            if (operation is not null || row.Xml.Document != backup || list.SelectedItem is not DownloadVersions.VersionFile version
                || DownloadVersions.SamePath(BackupFile.PreviousPath(row.Xml), version.Path)) return;
            if (MessageBox.Show(dialog, $"Make {version.Label} the current download?\n\n{version.Path}\n\nOther saved versions will be kept. This does not install the package.",
                "Rollback", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            buttons.IsEnabled = list.IsEnabled = false;
            var before = new XElement(row.Xml);
            try
            {
                await DirectDownload.RollbackAsync(row.Xml, version, CancellationToken.None, WriteLog);
                SetDirty();
                if (dirty && (backupPath is null || !JobDatabase.IsDatabase(backupPath)) && !Save()
                    || dirty && backupPath is not null && JobDatabase.IsDatabase(backupPath))
                {
                    row.Xml.ReplaceAttributes(before.Attributes());
                    row.Xml.ReplaceNodes(before.Nodes());
                    throw new IOException("The rollback could not be saved. The current download is unchanged.");
                }
                row.OutputFolder = Path.GetDirectoryName(version.Path);
                row.RefreshDefinition();
                row.Report("Rolled back", JobIndicator.Update);
                Status.Text = "Rollback complete. Install is optional.";
                Refresh(version.Path);
            }
            catch (Exception error) when (IsExpected(error))
            { MessageBox.Show(dialog, error.Message, "Rollback", MessageBoxButton.OK, MessageBoxImage.Warning); Refresh(); }
            finally { buttons.IsEnabled = list.IsEnabled = true; }
        };
        remove.Click += async (_, _) =>
        {
            if (list.SelectedItem is not DownloadVersions.VersionFile version || version.Latest) return;
            if (MessageBox.Show(dialog, $"Permanently delete this {(version.Pinned ? "pinned " : "")}package?\n{version.Path}",
                "Delete downloaded version", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            buttons.IsEnabled = list.IsEnabled = false;
            try
            {
                await DirectDownload.RemoveRetainedAsync(row.Xml, version, CancellationToken.None, WriteLog);
                SetDirty();
                Refresh();
            }
            catch (Exception error) when (IsExpected(error))
            { MessageBox.Show(dialog, error.Message, "Downloaded versions", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { buttons.IsEnabled = list.IsEnabled = true; }
        };
        dialog.Closing += (_, e) => { if (!buttons.IsEnabled) e.Cancel = true; };
        close.Click += (_, _) => dialog.Close();
        Refresh(rollbackFirst ? DownloadVersions.Available(row.Xml).FirstOrDefault(file => file.Entry is not null
            && file.Hash is not null && (bool?)file.Entry.Attribute("unverified") != true
            && !DownloadVersions.SamePath(BackupFile.PreviousPath(row.Xml), file.Path))?.Path : null);
        managingVersions = true;
        try { dialog.ShowDialog(); }
        finally { managingVersions = false; }
    }
}
