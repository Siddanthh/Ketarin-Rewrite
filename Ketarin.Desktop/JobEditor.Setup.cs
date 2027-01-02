using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private static readonly XName SetupType = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
    private static readonly Dictionary<string, string[]> SetupFields = new()
    {
        ["CopyFile"] = ["Source", "Target"],
        ["ExtractArchive"] = ["Archive", "Destination", "Include", "Exclude"],
        ["DeletePath"] = ["Source", "Include", "Exclude"],
        ["MovePath"] = ["Source", "Target", "Include", "Exclude"],
        ["ScheduledTask"] = ["TaskName"],
        ["WindowsService"] = ["ServiceName"],
        ["StartProcess"] = ["FileName", "Parameters", "WaitForExit"],
        ["CloseProcess"] = ["ProcessName"],
    };

    private XElement[] SetupSteps => Job.Element("SetupInstructions")?.Elements("SetupInstruction").ToArray() ?? [];
    private sealed record SetupRow(int Index, string Label, string Detail, bool Enabled);

    private void RefreshSetup(int selected = -1)
    {
        SetupList.ItemsSource = SetupSteps.Select((step, index) =>
        {
            var type = ((string?)step.Attribute(SetupType) ?? "Unknown").Replace("Instruction", "");
            string Field(string name, string fallback = "") => ((string?)step.Element(name) ?? fallback).Trim();
            var (label, detail) = type switch
            {
                "ExtractArchive" => ("Extract archive", $"{Field("Archive", "{file}")} -> {Field("Destination")}"),
                "DeletePath" => ("Delete files or folders", Field("Source")),
                "MovePath" => ("Move files or folders", $"{Field("Source")} -> {Field("Target")}"),
                "Registry" => ("Registry", $"{Field("Action")} {(Field("Action") == "Import .reg file" ? Field("RegistryFile") : Field("Hive") + "\\" + Field("RegistryKey"))}"),
                "ScheduledTask" => ("Scheduled task", $"{Field("Action")} {Field("TaskName")}"),
                "WindowsService" => ("Windows service", $"{Field("Action")} {Field("ServiceName")}"),
                "CreateShortcut" => ("Create shortcut", $"{Field("ShortcutName", "{appname}")} -> {Field("Target", "{file}")} ({ShortcutSetup.DescribeLocations(ShortcutSetup.Selected(step))})"),
                "StartProcess" => ("Start process", $"{Field("FileName")} {Field("Parameters")}".Trim()),
                "CopyFile" => ("Copy file", $"{Field("Source", SetupPlan.DefaultCopySource)} → {Field("Target")}"),
                "CloseProcess" => ("Close process", Field("ProcessName")),
                "CustomSetup" => ("Custom command", Field("Code").Split('\n')[0].TrimEnd()),
                _ => (type, ""),
            };
            return new SetupRow(index, Field("Description").Length > 0 ? Field("Description") + " (" + label + ")" : label, detail, SetupPlan.IsEnabled(step));
        }).ToArray();
        SetupList.SelectedIndex = selected;
    }

    private void OpenSetupChoices(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void AddSetupStep(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string type })
            return;
        var step = new XElement("SetupInstruction", new XAttribute(SetupType, type + "Instruction"));
        if (type == "CopyFile")
            step.SetElementValue("Source", SetupPlan.DefaultCopySource);
        if (type == "ExtractArchive") step.SetElementValue("Archive", "{file}");
        if (type == "StartProcess")
        {
            step.SetElementValue("FileName", "{file}");
            step.SetElementValue("WaitForExit", true);
        }
        if (type == "CustomSetup")
            step.SetElementValue("Type", "Batch");
        if (!ShowSetupFields(step))
            return;

        var container = Job.Element("SetupInstructions");
        if (container is null)
        {
            container = new XElement("SetupInstructions");
            Job.Add(container);
        }
        container.Add(step);
        RefreshSetup(SetupSteps.Length - 1);
    }

    private void EditSetupStep(object sender, RoutedEventArgs e)
    {
        var index = SetupIndex(sender);
        if (index >= 0 && ShowSetupFields(SetupSteps[index]))
            RefreshSetup(index);
    }

    private void EditSetupRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || SetupList.SelectedItems.Count != 1
            || e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(SetupList, source) is not ListBoxItem)
            return;
        for (var element = source; element is not null && element is not ListBoxItem;
            element = System.Windows.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is Button or CheckBox)
                return;
        }
        EditSetupStep(sender, e);
    }

    private void RemoveSetupStep(object sender, RoutedEventArgs e)
    {
        var index = SetupIndex(sender);
        if (index < 0)
            return;
        SetupSteps[index].Remove();
        RefreshSetup(Math.Min(index, SetupSteps.Length - 1));
    }

    private Point setupDragOrigin;
    private int setupDragIndex = -1;
    private const string SetupDragFormat = "Ketarin.SetupInstruction";

    private int SetupRowAt(DependencyObject? source) =>
        source is not null && ItemsControl.ContainerFromElement(SetupList, source) is ListBoxItem { DataContext: SetupRow row }
            ? row.Index : -1;

    private void SelectSetupContextRow(object sender, MouseButtonEventArgs e)
    {
        var row = SetupRowAt(e.OriginalSource as DependencyObject);
        if (row < 0) return;
        SelectSetupRowForContext(row);
        // The ListBoxItem right-button handler must not collapse a multi-selection.
        e.Handled = true;
    }

    private void SelectSetupRowForContext(int row)
    {
        if (row < 0 || row >= SetupList.Items.Count || SetupList.SelectedItems.Contains(SetupList.Items[row])) return;
        SetupList.UnselectAll();
        SetupList.SelectedIndex = row;
    }

    private int[] SelectedSetupIndices() => SetupList.SelectedItems.OfType<SetupRow>()
        .Select(row => row.Index).Distinct().Order().ToArray();

    // Work on the preview only. Explicitly selected disabled steps may be
    // run manually, as for the original single-step command.
    private static void SelectSetupPreviewSteps(XElement preview, IReadOnlyCollection<int> indices)
    {
        var steps = preview.Element("SetupInstructions")?.Elements("SetupInstruction").ToArray() ?? [];
        for (var i = 0; i < steps.Length; i++)
            if (indices.Contains(i)) steps[i].Element("Enabled")?.Remove();
            else steps[i].Remove();
    }

    private void SetupDragStart(object sender, MouseButtonEventArgs e)
    {
        setupDragIndex = -1;
        if (Keyboard.Modifiers != ModifierKeys.None || SetupList.SelectedItems.Count > 1) return;
        if (e.OriginalSource is not DependencyObject source) return;
        for (var element = source; element is not null && element is not ListBoxItem;
            element = System.Windows.Media.VisualTreeHelper.GetParent(element))
            if (element is Button or CheckBox) return;
        setupDragOrigin = e.GetPosition(SetupList);
        setupDragIndex = SetupRowAt(source);
    }

    private void SetupDragMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || setupDragIndex < 0) return;
        var point = e.GetPosition(SetupList);
        if (Math.Abs(point.X - setupDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - setupDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var index = setupDragIndex;
        setupDragIndex = -1;
        activeSetupDragIndex = index;
        setupDragRowHeight = 0;
        if (SetupList.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row)
        {
            setupDragRowHeight = row.ActualHeight;
            setupDragGrabOffset = setupDragOrigin.Y - row.TranslatePoint(new Point(), SetupList).Y;
        }
        try { DragDrop.DoDragDrop(SetupList, new DataObject(SetupDragFormat, index), DragDropEffects.Move); }
        finally { StopSetupDragScroll(); ClearSetupDragPreview(); activeSetupDragIndex = -1; }
    }

    private void SetupMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var index = SetupList.SelectedIndex;
        var steps = SetupSteps;
        var count = SetupList.SelectedItems.Count;
        var selected = count == 1 && index >= 0 && index < steps.Length;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (Equals(item.Tag, "Run"))
                item.Header = count > 1 ? "Run selected steps..." : "Run selected step...";
            item.IsEnabled = (item.Tag as string) switch
            {
                "Up" => selected && index > 0,
                "Down" => selected && index + 1 < steps.Length,
                "Selection" => selected,
                "Run" => count > 0,
                _ => true,
            };
        }
    }

    private void DuplicateSetupStep(object sender, RoutedEventArgs e)
    {
        var index = SetupList.SelectedIndex;
        if (index < 0 || index >= SetupSteps.Length) return;
        var step = SetupSteps[index];
        step.AddAfterSelf(new XElement(step));
        RefreshSetup(index + 1);
    }

    private void ToggleSelectedSetupStep(object sender, RoutedEventArgs e)
    {
        var index = SetupList.SelectedIndex;
        if (index < 0 || index >= SetupSteps.Length) return;
        var step = SetupSteps[index];
        step.SetElementValue("Enabled", SetupPlan.IsEnabled(step) ? false : null);
        RefreshSetup(index);
    }

    private void SetupListKeyDown(object sender, KeyEventArgs e)
    {
        // Keep the normal Enter/Space behavior for the row's own buttons and checkboxes.
        if (Keyboard.FocusedElement is Button or CheckBox) return;
        var index = SetupList.SelectedIndex;
        if (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.None)
        {
            OpenSetupChoices(AddSetupInstruction, e);
            e.Handled = true;
            return;
        }
        if (index < 0 || SetupList.SelectedItems.Count != 1) return;
        RoutedEventHandler? action = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.Enter, ModifierKeys.None) => EditSetupStep,
            (Key.F2, ModifierKeys.None) => RenameSetupStep,
            (Key.Delete, ModifierKeys.None) => RemoveSetupStep,
            (Key.Up, ModifierKeys.Control) => MoveSetupUp,
            (Key.Down, ModifierKeys.Control) => MoveSetupDown,
            (Key.D, ModifierKeys.Control) => DuplicateSetupStep,
            _ => null
        };
        if (action is null) return;
        e.Handled = true;
        action(sender, e);
        if (SetupList.SelectedItem is { } item)
        {
            SetupList.ScrollIntoView(item);
            SetupList.UpdateLayout();
            if (SetupList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row)
                row.Focus();
        }
    }

    private void ToggleSetupEnabled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: int index } box || index < 0 || index >= SetupSteps.Length) return;
        SetupSteps[index].SetElementValue("Enabled", box.IsChecked == true ? null : false);
    }

    private void RenameSetupStep(object sender, RoutedEventArgs e)
    {
        var index = SetupList.SelectedIndex;
        if (index < 0) return;
        var step = SetupSteps[index];
        var name = new TextBox { Text = (string?)step.Element("Description") ?? "", Margin = new Thickness(0,0,0,10) };
        var apply = new Button { Content = "Apply", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(apply); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new Label { Content = "Optional description" }); panel.Children.Add(name); panel.Children.Add(buttons);
        var dialog = new Window { Owner = this, Title = "Name setup instruction", Content = panel, Width = 400,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "SetupDescription");
        apply.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true) return;
        step.SetElementValue("Description", string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim());
        RefreshSetup(index);
    }

    private XElement CreateSetupPreviewJob()
    {
        var preview = CreatePreviewJob(new XElement(Job));
        // PreviousLocation and retained package paths resolve through the workspace.
        if (editorWorkspace?.Element("DriveMappings") is { } mappings)
            preview.Parent!.Add(new XElement(mappings));
        return preview;
    }

    private void RunSelectedSetupStep(object sender, RoutedEventArgs e)
    {
        var indices = SelectedSetupIndices();
        if (indices.Length == 0) return;
        var selectedDisabled = indices.Count(index => !SetupPlan.IsEnabled(SetupSteps[index]));
        var title = indices.Length == 1 ? "Run setup instruction" : "Run setup instructions";
        var disabledNotice = selectedDisabled > 0 ? $" This includes {selectedDisabled} manually selected disabled instruction(s)." : "";
        if (MessageBox.Show(this, $"Run only the {indices.Length} selected setup instruction(s) in list order using the saved package? This performs actual file or system changes. Other steps will not run.{disabledNotice}", title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        UpdateFields();
        var preview = CreateSetupPreviewJob();
        SelectSetupPreviewSteps(preview, indices);
        using var cancellation = new CancellationTokenSource();
        var output = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var close = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right };
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(close, Dock.Bottom); layout.Children.Add(close); layout.Children.Add(output);
        var dialog = new Window { Owner = this, Title = title, Content = layout, Width = 600, Height = 350,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        DialogLayout.RememberSize(dialog, "SetupOutput");
        bool finished = false;
        dialog.Closing += (_, args) => { if (!finished) { args.Cancel = true; cancellation.Cancel(); close.IsEnabled = false; } };
        close.Click += (_, _) => dialog.Close();
        void Log(string message) => Dispatcher.Invoke(() => { output.AppendText(message + Environment.NewLine); output.ScrollToEnd(); });
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                var plan = await SetupPlan.BuildAsync(preview, null, cancellation.Token, Log, resolveAtExecution: true);
                await SetupPlan.ExecuteAsync(plan, cancellation.Token, Log);
                Log(indices.Length == 1 ? "Instruction completed." : "Selected instructions completed.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Log("Canceled."); }
            catch (Exception error) { Log("Setup stopped: " + error.Message); }
            finally { finished = true; close.IsEnabled = true; close.Content = "Close"; }
        };
        dialog.ShowDialog();
    }

    private int SetupIndex(object sender) => sender is Button { Tag: int index } ? index : SetupList.SelectedIndex;
    private void MoveSetupUp(object sender, RoutedEventArgs e) => MoveSetup(SetupIndex(sender), -1);
    private void MoveSetupDown(object sender, RoutedEventArgs e) => MoveSetup(SetupIndex(sender), 1);

    private void MoveSetup(int index, int offset)
    {
        var steps = SetupSteps;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= steps.Length)
            return;
        var step = steps[index];
        step.Remove();
        if (offset < 0)
            steps[target].AddBeforeSelf(step);
        else
            steps[target].AddAfterSelf(step);
        RefreshSetup(target);
    }

    private bool ShowSetupFields(XElement step)
    {
        var type = ((string?)step.Attribute(SetupType) ?? "").Replace("Instruction", "");
        if (type == "CustomSetup") return ShowCustomSetupFields(step);
        if (type == "Registry") return ShowRegistryFields(step);
        if (type == "CreateShortcut") return ShowShortcutFields(step);
        if (!SetupFields.TryGetValue(type, out var fields))
        {
            MessageBox.Show(this, "Edit this legacy step in Advanced XML.", "Setup step");
            return false;
        }

        var panel = new StackPanel { Margin = new Thickness(12) };
        var inputs = new Dictionary<string, TextBox>();
        var fileAction = type is "DeletePath" or "MovePath";
        var sourceKind = new ComboBox { ItemsSource = new[] { "File or folder", "File", "Directory" },
            SelectedItem = (string?)step.Element("SourceKind") ?? "File or folder" };
        var systemAction = type is "ScheduledTask" or "WindowsService";
        var taskAction = type == "ScheduledTask";
        var wildcards = new CheckBox { Content = "Use wildcards", IsChecked = systemAction && (bool?)step.Element("UseWildcards") == true,
            ToolTip = "Match * for zero or more characters and ? for one. All matches are processed." };
        var recursive = new CheckBox { Content = "Include subfolders / allow recursive folder deletion", IsChecked = (bool?)step.Element("Recursive") == true };
        var moveOverwrite = new CheckBox { Content = "Overwrite existing files", IsChecked = (bool?)step.Element("Overwrite") == true };
        var action = new ComboBox();
        if (systemAction)
        {
            action.ItemsSource = type == "ScheduledTask" ? SetupActions.TaskActions : SetupActions.ServiceActions;
            action.SelectedItem = (string?)step.Element("Action");
            if (action.SelectedIndex < 0) action.SelectedIndex = 0;
            panel.Children.Add(new Label { Content = "Action" });
            panel.Children.Add(action);
            panel.Children.Add(new TextBlock { Text = "Administrator permissions may be required.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) });
        }
        if (fileAction)
            panel.Children.Add(new TextBlock { Text = "Leave include patterns empty to operate on the exact file or folder. To select matching files inside a folder, enter patterns such as * or *.ini. Exclusions apply to pattern-based operations.", TextWrapping = TextWrapping.Wrap });
        var flatten = new CheckBox { Content = "Flatten directories", IsChecked = (bool?)step.Element("Flatten") == true };
        var overwrite = new CheckBox { Content = "Overwrite existing files", IsChecked = (bool?)step.Element("Overwrite") != false };
        var deleteArchive = new CheckBox { Content = "Delete archive after successful extraction", IsChecked = (bool?)step.Element("DeleteArchive") == true };
        var wait = new CheckBox { Content = "Wait for the process to exit", Margin = new Thickness(0, 8, 0, 8),
            IsChecked = SetupPlan.ShouldWaitForExit((string?)step.Element("WaitForExit")) };
        var processName = new ComboBox { IsEditable = true, Text = (string?)step.Element("ProcessName") ?? "" };
        var environment = new TextBox { AcceptsReturn = true, Height = 100, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = string.Join(Environment.NewLine,
                (step.Element("EnvironmentVariables")?.Elements("item") ?? []).Select(entry =>
                    $"{entry.Element("key")?.Element("string")?.Value}={entry.Element("value")?.Element("string")?.Value}")) };
        foreach (var field in fields.Where(field => field is not ("WaitForExit" or "Type")))
        {
            panel.Children.Add(new Label { Content = field switch
            {
                "FileName" => "Program to start", "Parameters" => "Arguments", "ProcessName" => "Process name",
                "Source" => fileAction ? "Source file or folder" : "Source file", "Target" => fileAction ? "Destination file or folder" : "Target file",
                "TaskName" => @"Scheduled task path (e.g. \Folder\Task)", "ServiceName" => "Service name (not display name)", "Include" => "Include patterns (semicolon-separated, blank = all)",
                "Exclude" => "Exclude patterns (semicolon-separated)", _ => field,
            } });
            var fallback = type == "CopyFile" && field == "Source" ? SetupPlan.DefaultCopySource : "";
            var input = new TextBox { Text = (string?)step.Element(field) ?? fallback };
            EnableVariableInsertion(input, ["file", "root", "category", "appname"]);
            inputs.Add(field, input);
            if (field == "FileName")
            {
                var browse = new Button { Content = "Browse…" };
                browse.Click += (_, _) =>
                {
                    var picker = new OpenFileDialog { Filter = "Programs and installers|*.exe;*.msi;*.cmd;*.bat|All files|*.*" };
                    if (picker.ShowDialog(Window.GetWindow(input)) == true)
                        input.Text = picker.FileName;
                };
                var row = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse);
                row.Children.Add(input);
                panel.Children.Add(row);
            }
            else if (field == "ProcessName")
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var process in System.Diagnostics.Process.GetProcesses())
                {
                    using (process)
                    {
                        try { names.Add(process.ProcessName); }
                        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    }
                }
                processName.ItemsSource = names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                panel.Children.Add(processName);
            }
            else
                panel.Children.Add(input);
        }
        if (systemAction)
        {
            var input = inputs[fields[0]];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
            wildcards.VerticalAlignment = VerticalAlignment.Center;
            var preview = new Button { Content = "Preview matches", Margin = new Thickness(12, 0, 0, 0),
                ToolTip = "List matching names on this PC without making changes." };
            row.Children.Add(wildcards);
            row.Children.Add(preview);
            panel.Children.Add(row);
            var help = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = taskAction
                ? @"Match task names in any folder or enter a path such as \Vendor\Update*. Wildcards stay within one path segment."
                : "Match service names such as VendorUpdater*. Choose Manual or Automatic when enabling and starting a service." };
            panel.Children.Add(help);
            var results = new TextBox { IsReadOnly = true, MaxHeight = 165, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
            panel.Children.Add(results);
            CancellationTokenSource? pending = null;
            void ResetPreview()
            {
                pending?.Cancel();
                pending = null;
                results.Visibility = Visibility.Collapsed;
                preview.IsEnabled = wildcards.IsChecked == true;
                help.Visibility = preview.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
            ResetPreview();
            input.TextChanged += (_, _) => ResetPreview();
            wildcards.Checked += (_, _) => ResetPreview();
            wildcards.Unchecked += (_, _) => ResetPreview();
            panel.Unloaded += (_, _) => ResetPreview();
            preview.Click += async (_, _) =>
            {
                using var scope = new CancellationTokenSource();
                pending = scope;
                preview.IsEnabled = false;
                results.Text = "Looking up names…";
                results.Visibility = Visibility.Visible;
                try
                {
                    var pattern = Environment.ExpandEnvironmentVariables(input.Text);
                    if (pattern.Contains('{'))
                        throw new InvalidDataException("Preview needs a literal pattern. Job variables expand during setup.");
                    var matches = await SystemSetup.PreviewAsync(taskAction, pattern, scope.Token);
                    if (!scope.IsCancellationRequested)
                        results.Text = matches.Length == 0 ? "No matches. Setup would stop here." :
                            $"{matches.Length} match(es)" + Environment.NewLine + string.Join(Environment.NewLine, matches);
                }
                catch (Exception error) { if (!scope.IsCancellationRequested) results.Text = error.Message; }
                finally
                {
                    if (pending == scope) { pending = null; preview.IsEnabled = true; }
                }
            };
        }
        if (type == "StartProcess")
        {
            var presets = new ContextMenu();
            var parameters = inputs["Parameters"];
            foreach (var (argument, description) in new[]
            {
                ("/passive", "MS hotfixes"), ("/qn", "MSI"), ("/s", "InstallShield"),
                ("/S", "NSIS"), ("/verysilent", "Inno Setup"),
            })
            {
                var preset = new MenuItem { Header = $"{argument} ({description})" };
                preset.Click += (_, _) => parameters.AppendText(parameters.Text.Length == 0 ? argument : " " + argument);
                presets.Items.Add(preset);
            }
            var insert = new Button { Content = "Insert silent argument…", HorizontalAlignment = HorizontalAlignment.Left };
            insert.Click += (_, _) => { presets.PlacementTarget = insert; presets.IsOpen = true; };
            var detect = new Button { Content = "Detect silent arguments", Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Inspect the existing local installer without running it." };
            detect.Click += async (_, _) => await DetectSilentArgumentsAsync(detect, inputs["FileName"], parameters);
            var argumentButtons = new StackPanel { Orientation = Orientation.Horizontal };
            argumentButtons.Children.Add(insert);
            argumentButtons.Children.Add(detect);
            panel.Children.Add(argumentButtons);
            panel.Children.Add(wait);
            panel.Children.Add(new Label { Content = "Environment overrides (one NAME=value per line)" });
            panel.Children.Add(environment);
            AddEnvironmentMenu("Insert environment name…", directoriesOnly: false, name =>
            {
                if (!environment.Text.Split(['\r', '\n']).Any(line =>
                    string.Equals(line.Split('=', 2)[0].Trim(), name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (environment.Text.Length > 0 && !environment.Text.EndsWith('\n'))
                        environment.AppendText(Environment.NewLine);
                    environment.AppendText(name + "=");
                    environment.CaretIndex = environment.Text.Length;
                }
                environment.Focus();
            });
        }
        else if (type == "ExtractArchive")
        {
            panel.Children.Add(flatten); panel.Children.Add(overwrite); panel.Children.Add(deleteArchive);
            AddEnvironmentMenu("Insert environment folder.", directoriesOnly: true, name => inputs["Destination"].AppendText($"%{name}%"));
        }
        else if (fileAction)
        {
            panel.Children.Add(new Label { Content = "Expected source type" });
            panel.Children.Add(sourceKind);
            panel.Children.Add(recursive);
            if (type == "MovePath") panel.Children.Add(moveOverwrite);
        }
        else if (type == "CopyFile")
            AddEnvironmentMenu("Insert environment folder…", directoriesOnly: true, name => inputs["Target"].AppendText($"%{name}%"));
        var apply = new Button { Content = "Apply", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,12,0,0) };
        actions.Children.Add(apply);
        actions.Children.Add(cancel);
        var dialog = new Window
        {
            Title = type switch { "DeletePath" => "Delete files or folders", "MovePath" => "Move files or folders", "ScheduledTask" => "Scheduled task", "WindowsService" => "Windows service", _ => type }, Owner = this, Content = DialogLayout.ScrollableForm(panel, actions), Width = 630, SizeToContent = SizeToContent.Height,
            MaxHeight = DialogLayout.AvailableHeight(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        DialogLayout.RememberSize(dialog, "Setup:" + type);
        apply.Click += (_, _) =>
        {
            if (type == "CloseProcess")
                inputs["ProcessName"].Text = processName.Text;
            var required = fields.Where(field => field is not ("Parameters" or "WaitForExit" or "Type" or "Include" or "Exclude"));
            if (required.Any(field => string.IsNullOrWhiteSpace(inputs[field].Text)))
            {
                MessageBox.Show(dialog, "Fill in the required setup fields.", Title);
                return;
            }
            if (type == "StartProcess")
            {
                var entries = environment.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Split('=', 2)).ToArray();
                if (entries.Any(pair => pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0]))
                    || entries.Select(pair => pair[0].Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
                {
                    MessageBox.Show(dialog, "Use a unique NAME=value on each environment line.", Title);
                    return;
                }
                step.SetElementValue("WaitForExit", wait.IsChecked == true);
                step.Element("EnvironmentVariables")?.Remove();
                if (entries.Length > 0)
                    step.Add(new XElement("EnvironmentVariables", entries.Select(pair => new XElement("item",
                        new XElement("key", new XElement("string", pair[0].Trim())),
                        new XElement("value", new XElement("string", pair[1]))))));
            }
            if (type == "ExtractArchive")
            {
                step.SetElementValue("Flatten", flatten.IsChecked == true);
                step.SetElementValue("Overwrite", overwrite.IsChecked == true);
                step.SetElementValue("DeleteArchive", deleteArchive.IsChecked == true);
            }
            if (fileAction)
            {
                if (string.IsNullOrWhiteSpace(inputs["Include"].Text) && !string.IsNullOrWhiteSpace(inputs["Exclude"].Text))
                { MessageBox.Show(dialog, "Enter an include pattern (such as *) to use exclusions.", Title); return; }
                step.SetElementValue("Recursive", recursive.IsChecked == true);
                step.SetElementValue("SourceKind", sourceKind.SelectedItem is "File" or "Directory" ? sourceKind.SelectedItem : null);
                if (type == "MovePath") step.SetElementValue("Overwrite", moveOverwrite.IsChecked == true);
            }
            if (systemAction)
            {
                try
                {
                    SetupActions.ValidateAction(inputs[fields[0]].Text, action.SelectedItem as string ?? "",
                        taskAction ? SetupActions.TaskActions : SetupActions.ServiceActions, wildcards.IsChecked == true);
                }
                catch (InvalidDataException error) { MessageBox.Show(dialog, error.Message, dialog.Title); return; }
                step.SetElementValue("UseWildcards", wildcards.IsChecked == true ? "true" : null);
                step.SetElementValue("Action", (string?)action.SelectedItem);
            }
            foreach (var (field, input) in inputs)
                step.SetElementValue(field, input.Text);
            dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true;

        void AddEnvironmentMenu(string title, bool directoriesOnly, Action<string> insertValue)
        {
            var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Left };
            var menu = new ContextMenu { PlacementTarget = button };
            var variables = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                .Where(entry => !directoriesOnly || Directory.Exists(entry.Value as string))
                .Select(entry => (string)entry.Key).Order(StringComparer.CurrentCultureIgnoreCase);
            foreach (var name in variables)
            {
                var item = new MenuItem { Header = new TextBlock { Text = name } };
                item.Click += (_, _) => insertValue(name);
                menu.Items.Add(item);
            }
            button.IsEnabled = menu.HasItems;
            button.Click += (_, _) => menu.IsOpen = true;
            panel.Children.Add(button);
        }
    }
}



