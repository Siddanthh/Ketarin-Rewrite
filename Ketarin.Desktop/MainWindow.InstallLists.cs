using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private (XDocument Workspace, XElement List)? deletedInstallList;

    private sealed record InstallPreset(string Name, XElement[] Jobs, XElement? Definition, ImageSource Icon)
    {
        public bool Saved => Definition is not null;
        public string Description => $"{Name} ({Jobs.Length})";
        public string Summary => $"{Description}\n{string.Join(", ", Jobs.Take(4).Select(job => (string?)job.Element("Name")))}";
    }

    private async void ChooseApplicationsToInstall(object sender, RoutedEventArgs e) => await ShowInstallChooserAsync();

    private async Task ShowInstallChooserAsync(XElement? initialList = null, Func<bool>? confirmListRemoval = null)
    {
        if (operation is not null)
            return;
        var jobs = JobsInSortOrder();
        var jobRows = jobs.ToDictionary(row => row.Xml);
        ImageSource FileIcon(XElement job) => jobRows.TryGetValue(job, out var row) ? row.FileIcon : new JobRow(job).FileIcon;
        InstallPreset CreatePreset(string name, XElement[] members, XElement? definition = null) =>
            new(name, members, definition, JobIcons.Group(members.Take(4).Select(FileIcon)));
        static DataTemplate ListTemplate(bool details)
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var image = new FrameworkElementFactory(typeof(Image));
            image.SetValue(FrameworkElement.WidthProperty, details ? 16d : 28d);
            image.SetValue(FrameworkElement.HeightProperty, details ? 16d : 28d);
            image.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
            image.SetBinding(Image.SourceProperty, new Binding(nameof(InstallPreset.Icon)));
            panel.AppendChild(image);
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetBinding(TextBlock.TextProperty, new Binding(details ? nameof(InstallPreset.Description) : nameof(InstallPreset.Summary)));
            panel.AppendChild(text);
            return new DataTemplate { VisualTree = panel };
        }
        var lists = new ListBox
        {
            ItemTemplate = ListTemplate(preferences.InstallListDetails),
            AllowDrop = true,
            SelectionMode = SelectionMode.Extended,
        };
        var viewMenu = new ContextMenu();
        foreach (var (label, details) in new[] { ("Tiles", false), ("Details", true) })
        {
            var view = new MenuItem { Header = label };
            view.Click += (_, _) =>
            {
                preferences.InstallListDetails = details;
                lists.ItemTemplate = ListTemplate(details);
                SavePreferences();
            };
            viewMenu.Items.Add(view);
        }
        lists.ContextMenu = viewMenu;
        var checkedJobs = jobs.ToDictionary(row => row.Xml, _ => true);
        var checks = new StackPanel();
        var choices = new ScrollViewer { Content = checks, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new Window
        {
            Title = "Choose applications to install", Owner = UiOwner, ShowInTaskbar = false,
            Width = 700, Height = 490, MinWidth = 540, MinHeight = 350, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        DialogLayout.RememberSize(dialog, "ChooseInstallApplications");
        XElement[] Selection() => checks.Children.OfType<CheckBox>().Where(box => box.IsChecked == true)
            .Select(box => (XElement)box.Tag).ToArray();
        void Refresh(XElement? definition)
        {
            var entries = new List<InstallPreset> { CreatePreset("All applications", jobs.Select(row => row.Xml).ToArray()) };
            entries.AddRange(jobs.Where(row => !string.IsNullOrWhiteSpace(row.Category))
                .GroupBy(row => row.Category, StringComparer.Ordinal)
                .Select(group => CreatePreset(group.Key, group.Select(row => row.Xml).ToArray())));
            foreach (var saved in InstallLists.Entries(backup))
                entries.Add(CreatePreset((string?)saved.Attribute("Name") ?? "",
                    InstallLists.ResolveMembers(backup, saved, skipUnavailable: true), saved));
            lists.ItemsSource = entries;
            lists.SelectedItem = entries.FirstOrDefault(entry => entry.Definition == definition) ?? entries[0];
        }
        var newList = new Button { Content = "New list…" };
        var remove = new Button { Content = "Remove list" };
        var edit = new Button { Content = "Edit membership…" };
        var rename = new Button { Content = "Rename…" };
        var undo = new Button { Content = "Undo delete", IsEnabled = deletedInstallList?.Workspace == backup };
        InstallPreset? SingleSavedList() =>
            lists.SelectedItems.Count == 1 && lists.SelectedItem is InstallPreset { Saved: true } preset ? preset : null;
        IEnumerable<InstallPreset> SelectedPresets() => lists.Items.OfType<InstallPreset>().Where(lists.SelectedItems.Contains);
        lists.SelectionChanged += (_, _) =>
        {
            checks.Children.Clear();
            edit.IsEnabled = rename.IsEnabled = SingleSavedList() is not null;
            var selected = SelectedPresets().ToArray();
            remove.IsEnabled = selected.Any(preset => preset.Saved);
            var members = selected.SelectMany(preset => preset.Jobs).Distinct();
            foreach (var job in members)
            {
                var name = (string?)job.Element("Name") ?? "(unnamed)";
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new Image { Source = FileIcon(job), Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0) });
                label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
                var box = new CheckBox { Content = label, Tag = job,
                    IsChecked = checkedJobs.GetValueOrDefault(job, true), Margin = new Thickness(5, 2, 5, 2) };
                System.Windows.Automation.AutomationProperties.SetName(box, name);
                box.Checked += (_, _) => checkedJobs[job] = true;
                box.Unchecked += (_, _) => checkedJobs[job] = false;
                Point? press = null;
                box.PreviewMouseLeftButtonDown += (_, e) => press = e.GetPosition(box);
                box.PreviewMouseLeftButtonUp += (_, _) => press = null;
                box.PreviewMouseMove += (_, e) =>
                {
                    if (press is not { } start || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
                        return;
                    var current = e.GetPosition(box);
                    if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
                        && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                        return;
                    press = null;
                    DragDrop.DoDragDrop(box, new DataObject("KetarinInstallApplication", job), DragDropEffects.Copy);
                };
                checks.Children.Add(box);
            }
        };
        InstallPreset? DropList(DragEventArgs e) => e.OriginalSource is DependencyObject element
            && ItemsControl.ContainerFromElement(lists, element) is ListBoxItem { DataContext: InstallPreset { Saved: true } preset }
            && e.Data.GetDataPresent("KetarinInstallApplication") ? preset : null;
        lists.DragOver += (_, e) =>
        {
            e.Effects = DropList(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        lists.Drop += (_, e) =>
        {
            if (DropList(e) is not { } preset || e.Data.GetData("KetarinInstallApplication") is not XElement job
                || job.Document != backup || preset.Jobs.Contains(job))
                return;
            TryAction(() =>
            {
                InstallLists.SaveMembers(preset.Definition!, [.. preset.Jobs, job]);
                SetDirty();
                Refresh(preset.Definition);
            });
            e.Handled = true;
        };
        IReadOnlyList<XElement> selectedJobs = [];
        var updateFirst = false;
        void Install(bool update)
        {
            selectedJobs = Selection();
            if (selectedJobs.Count == 0)
            {
                MessageBox.Show(dialog, "Select at least one application.", "Ketarin");
                return;
            }
            var action = update ? "Update and install" : "Install";
            if (JobDependencies.RequiredBy(selectedJobs).Count == 0 && (update || !selectedJobs.Any(job => DownloadVersions.Available(job).Length > 1)) &&
                MessageBox.Show(dialog, $"{action} {selectedJobs.Count} selected application(s)?",
                    "Confirm installation", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            updateFirst = update;
            dialog.DialogResult = true;
        }
        Button MenuButton(string title, params (string Label, Action Action)[] commands)
        {
            var button = new Button { Content = title };
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (label, action) in commands)
            {
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            button.ContextMenu = menu;
            button.Click += (_, _) => menu.IsOpen = true;
            return button;
        }
        void SaveList(bool empty)
        {
            var members = empty ? [] : Selection();
            if (ChooseInstallList(editable: true, owner: dialog) is not { } name)
                return;
            var matches = InstallLists.Entries(backup).Where(list =>
                string.Equals((string?)list.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length > 1)
            {
                MessageBox.Show(dialog, "More than one saved list has this name. Select a list to edit its membership.", "Ketarin");
                return;
            }
            var existing = matches.SingleOrDefault();
            if (existing is not null
                && MessageBox.Show(dialog, $"Replace the list '{name}'?", "Ketarin", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            TryAction(() =>
            {
                var list = existing ?? InstallLists.Create(backup, name);
                list.SetAttributeValue("Name", name);
                InstallLists.SaveMembers(list, members);
                SetDirty();
                Refresh(list);
            });
        }
        newList.Click += (_, _) => SaveList(empty: true);
        remove.Click += (_, _) =>
        {
            var targets = SelectedPresets().Where(preset => preset.Saved).ToArray();
            if (targets.Length == 0)
                return;
            var question = targets.Length == 1 ? $"Remove the list '{targets[0].Name}'?"
                : $"Remove the {targets.Length} selected saved lists?";
            if (!(confirmListRemoval?.Invoke()
                ?? MessageBox.Show(dialog, question, "Ketarin", MessageBoxButton.YesNo) == MessageBoxResult.Yes))
                return;
            foreach (var target in targets)
            {
                var list = target.Definition!;
                list.Remove();
                deletedInstallList = (backup, list);
            }
            undo.IsEnabled = deletedInstallList?.Workspace == backup;
            SetDirty();
            Refresh(null);
        };
        undo.Click += (_, _) =>
        {
            var list = deletedInstallList?.List;
            UndoDeleteInstallList(dialog, new RoutedEventArgs());
            undo.IsEnabled = deletedInstallList?.Workspace == backup;
            Refresh(list);
        };
        rename.Click += (_, _) =>
        {
            if (SingleSavedList() is { } preset
                && ChooseInstallList(editable: true, owner: dialog, initialName: preset.Name) is { } name)
                TryAction(() => { InstallLists.Rename(backup, preset.Definition!, name); SetDirty(); Refresh(preset.Definition); });
        };
        lists.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Delete && remove.IsEnabled)
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (e.Key == System.Windows.Input.Key.F2 && rename.IsEnabled)
                rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else
                return;
            e.Handled = true;
        };
        edit.Click += (_, _) =>
        {
            if (SingleSavedList() is { } preset)
            {
                SelectInstallListMembers(preset.Definition!, dialog);
                Refresh(preset.Definition);
            }
        };
        var selection = MenuButton("Selection ▾",
            ("Select all", () => { foreach (var box in checks.Children.OfType<CheckBox>()) box.IsChecked = true; }),
            ("Select none", () => { foreach (var box in checks.Children.OfType<CheckBox>()) box.IsChecked = false; }),
            ("Invert selection", () => { foreach (var box in checks.Children.OfType<CheckBox>()) box.IsChecked = box.IsChecked != true; }),
            ("Save as new list…", () => SaveList(empty: false)));
        DockPanel Pane(string label, UIElement content, params Button[] buttons)
        {
            var panel = new DockPanel { Margin = new Thickness(4) };
            var header = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) };
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            var footer = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            foreach (var button in buttons)
                footer.Children.Add(button);
            panel.Children.Add(footer);
            panel.Children.Add(content);
            return panel;
        }
        var panels = new Grid();
        panels.ColumnDefinitions.Add(new ColumnDefinition());
        panels.ColumnDefinitions.Add(new ColumnDefinition());
        panels.Children.Add(Pane("Application lists", lists, newList, rename, remove, undo));
        var right = Pane("Applications to install", choices, edit, selection);
        Grid.SetColumn(right, 1);
        panels.Children.Add(right);
        var layout = new DockPanel { Margin = new Thickness(10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        var install = new Button { Content = "Install", IsDefault = true };
        install.Click += (_, _) => Install(update: false);
        actions.Children.Add(install);
        actions.Children.Add(MenuButton("▾", ("Update and install", () => Install(update: true))));
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        layout.Children.Add(actions);
        layout.Children.Add(panels);
        dialog.Content = layout;
        if (!TryAction(() => Refresh(initialList)) || dialog.ShowDialog() != true)
            return;
        var rows = ((ListCollectionView)Jobs.ItemsSource).SourceCollection.Cast<JobRow>().ToDictionary(row => row.Xml);
        if (updateFirst)
            await UpdateRowsAsync(selectedJobs.Select(job => rows[job]), force: false, install: true, installSelection: true, confirmInstall: false);
        else
            await RunAsync(token => InstallRowsAsync(selectedJobs.Select(job => rows[job]).ToArray(), token, confirmed: true));
    }

    private void SelectInstallListMembers(XElement definition, Window owner)
    {
        var name = (string?)definition.Attribute("Name") ?? "";
        var original = InstallLists.ResolveMembers(backup, definition, skipUnavailable: true);
        var items = original.Concat(JobElements.Except(original))
            .Select(job => (Row: new JobRow(job), Box: new CheckBox
            {
                IsChecked = original.Contains(job), Margin = new Thickness(8, 4, 8, 4),
            })).ToArray();
        XElement[] Current() => items.Where(item => item.Box.IsChecked == true).Select(item => item.Row.Xml).ToArray();
        var choices = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var view = new ComboBox { ItemsSource = new[] { "Details", "Tiles" }, HorizontalAlignment = HorizontalAlignment.Right,
            Width = 115, Margin = new Thickness(0, 0, 0, 6), SelectedIndex = 0 };
        void RefreshLayout()
        {
            if (choices.Content is Panel existing)
                existing.Children.Clear();
            var tiles = view.SelectedIndex == 1;
            Panel list = tiles ? new WrapPanel { ItemWidth = 220 } : new StackPanel();
            foreach (var (row, box) in items)
            {
                if (tiles)
                    box.Content = row.Name;
                else
                {
                    var details = new StackPanel();
                    details.Children.Add(new TextBlock { Text = row.Name });
                    var metadata = string.Join("  ·  ", new[] { row.Category, row.Version }.Where(value => value.Length > 0));
                    if (metadata.Length > 0)
                        details.Children.Add(new TextBlock { Text = metadata, FontSize = 11 });
                    box.Content = details;
                }
                list.Children.Add(box);
            }
            choices.Content = list;
        }
        view.SelectionChanged += (_, _) => RefreshLayout();
        RefreshLayout();
        var controls = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var all = new Button { Content = "Select all" };
        var none = new Button { Content = "Clear selection" };
        var save = new Button { Content = "Save membership", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        foreach (var button in new[] { all, none, save, cancel })
            controls.Children.Add(button);
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(controls, Dock.Bottom);
        DockPanel.SetDock(view, Dock.Top);
        layout.Children.Add(controls);
        layout.Children.Add(view);
        layout.Children.Add(choices);
        var dialog = new Window
        {
            Owner = owner, Title = $"Install list - {name}", Width = 530, Height = 500, MinWidth = 400,
            Content = layout, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, "InstallListDetails");
        all.Click += (_, _) => { foreach (var (_, box) in items) box.IsChecked = true; };
        none.Click += (_, _) => { foreach (var (_, box) in items) box.IsChecked = false; };
        save.Click += (_, _) => TryAction(() =>
        {
            InstallLists.SaveMembers(definition, Current());
            SetDirty();
            Status.Text = $"Install list '{name}' saved";
            dialog.DialogResult = true;
        });
        dialog.ShowDialog();
    }
}
