using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private void EnableVariableInsertion(TextBox input, string[] builtIns, bool allowEditor = true) =>
        EnableVariableInsertion(input, () => AvailableVariableNames(builtIns),
            allowEditor && input.AcceptsReturn ? () => EditMultiline(input, builtIns) : null);

    internal static void EnableVariableInsertion(TextBox input, Func<IEnumerable<string>> variableNames,
        Action? editMultiline = null)
    {
        var menu = new ContextMenu();
        var variables = new MenuItem { Header = "Insert _variable" };
        menu.Items.Add(variables);
        if (editMultiline is not null)
        {
            var expand = new MenuItem { Header = "Multiline _editor…" };
            expand.Click += (_, _) => editMultiline();
            menu.Items.Add(expand);
        }
        menu.Items.Add(new Separator());
        foreach (var (label, command, gesture) in new[]
        {
            ("_Undo", ApplicationCommands.Undo, "Ctrl+Z"), ("_Redo", ApplicationCommands.Redo, "Ctrl+Y"),
            ("Cu_t", ApplicationCommands.Cut, "Ctrl+X"), ("_Copy", ApplicationCommands.Copy, "Ctrl+C"),
            ("_Paste", ApplicationCommands.Paste, "Ctrl+V"), ("Select _all", ApplicationCommands.SelectAll, "Ctrl+A")
        })
            menu.Items.Add(new MenuItem { Header = label, Command = command, CommandTarget = input, InputGestureText = gesture });
        menu.Opened += (_, _) =>
        {
            variables.IsEnabled = !input.IsReadOnly;
            variables.Items.Clear();
            foreach (var name in variableNames())
            {
                var variable = "{" + name + "}";
                var item = new MenuItem { Header = new TextBlock { Text = variable } };
                item.Click += (_, _) =>
                {
                    var start = input.SelectionStart;
                    input.Select(start, 0);
                    input.SelectedText = variable;
                    input.CaretIndex = start + variable.Length;
                    input.Focus();
                };
                variables.Items.Add(item);
            }
        };
        input.ContextMenu = menu;
        EnableVariableSuggestions(input, variableNames);
    }

    private static bool TryVariablePrefix(TextBox input, out int start, out string prefix)
    {
        start = -1;
        prefix = "";
        if (input.SelectionLength != 0 || input.CaretIndex == 0) return false;
        start = input.Text.LastIndexOf('{', input.CaretIndex - 1);
        if (start < 0) return false;
        prefix = input.Text[(start + 1)..input.CaretIndex];
        return Regex.IsMatch(prefix, @"^(?:[a-zA-Z_][\w .+-]*(?::[a-zA-Z]*)?)?$");
    }

    private static void EnableVariableSuggestions(TextBox input, Func<IEnumerable<string>> variableNames)
    {
        var list = new ListBox { MaxHeight = 180, MinWidth = 150, Focusable = false };
        var popup = new Popup { PlacementTarget = input, Placement = PlacementMode.Relative, Child = list, Focusable = false };
        bool accepting = false;
        void Refresh()
        {
            if (accepting || !input.IsKeyboardFocused || !TryVariablePrefix(input, out _, out var prefix))
            { popup.IsOpen = false; return; }
            var colon = prefix.IndexOf(':');
            var matches = (colon < 0 ? variableNames() : JobVariables.FunctionNames)
                .Where(name => name.StartsWith(colon < 0 ? prefix : prefix[(colon + 1)..], StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) { popup.IsOpen = false; return; }
            list.ItemsSource = matches;
            list.SelectedIndex = 0;
            var caret = input.GetRectFromCharacterIndex(input.CaretIndex);
            popup.HorizontalOffset = caret.IsEmpty ? 0 : caret.X;
            popup.VerticalOffset = caret.IsEmpty ? input.ActualHeight : caret.Bottom;
            popup.IsOpen = true;
        }
        void Choose(string name)
        {
            if (!TryVariablePrefix(input, out var start, out var prefix)) return;
            accepting = true;
            try
            {
                var end = input.CaretIndex;
                if (end < input.Text.Length && input.Text[end] == '}') end++;
                var colon = prefix.IndexOf(':');
                var value = "{" + (colon < 0 ? name : prefix[..(colon + 1)] + name) + "}";
                // Argument-taking functions leave the caret before the closing brace.
                var arguments = colon >= 0 && name is "replace" or "regexreplace" or "regex" or "regexrandom" or "multireplace" or "multireplacei" or "split" or "padleft" or "padright" or "ifempty" or "trim" or "trimstart" or "trimend" or "ps" or "runpowershell";
                if (arguments) value = value.Insert(value.Length - 1, ":");
                input.Select(start, end - start);
                input.SelectedText = value;
                input.CaretIndex = start + value.Length - (arguments ? 1 : 0);
                popup.IsOpen = false;
                input.Focus();
            }
            finally { accepting = false; }
        }
        input.TextChanged += (_, _) => Refresh();
        input.SelectionChanged += (_, _) => Refresh();
        input.LostKeyboardFocus += (_, _) => popup.IsOpen = false;
        input.Unloaded += (_, _) => popup.IsOpen = false;
        input.PreviewKeyDown += (_, e) =>
        {
            if (!popup.IsOpen) return;
            if (e.Key == Key.Escape) popup.IsOpen = false;
            else if (e.Key is Key.Up or Key.Down)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
            }
            else if (e.Key is Key.Enter or Key.Tab && list.SelectedItem is string name) Choose(name);
            else return;
            e.Handled = true;
        };
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(list, source) is ListBoxItem { Content: string name })
            { Choose(name); e.Handled = true; }
        };
    }

    private void ReviewUnusedVariables(object sender, RoutedEventArgs e)
    {
        if (scopeEditor)
        {
            MessageBox.Show(this, "Use Tools > Audit workspace to review job-specific unused variables.", "Unused variables");
            return;
        }
        UpdateFields();
        var preview = CreatePreviewJob(new XElement(Job));
        if (WorkspaceDefaults.Section(editorWorkspace, "CustomColumns") is { } columns)
            preview.Parent!.Add(new XElement(columns));
        var names = BackupAudit.PossiblyUnusedVariables(preview);
        MessageBox.Show(this, names.Length == 0 ? "No variables without detected references." :
            "No detected references for:" + Environment.NewLine + string.Join(Environment.NewLine, names) +
            Environment.NewLine + Environment.NewLine + "Review before removing. Scripts may reference variables dynamically.", "Unused variables");
    }

    private void EditMultiline(TextBox original, string[] builtIns)
    {
        var text = new TextBox
        {
            Text = original.Text, AcceptsReturn = true, AcceptsTab = true,
            FontFamily = original.FontFamily, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        EnableVariableInsertion(text, builtIns, allowEditor: false);
        var wrap = new CheckBox { Content = "Wrap lines", Margin = new Thickness(0, 0, 0, 8) };
        wrap.Checked += (_, _) =>
        {
            text.TextWrapping = TextWrapping.Wrap;
            text.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            if (viewPreferences is { WrapMultilineEditor: false } settings) { settings.WrapMultilineEditor = true; saveViewPreferences?.Invoke(); }
        };
        wrap.Unchecked += (_, _) =>
        {
            text.TextWrapping = TextWrapping.NoWrap;
            text.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            if (viewPreferences is { WrapMultilineEditor: true } settings) { settings.WrapMultilineEditor = false; saveViewPreferences?.Invoke(); }
        };
        wrap.IsChecked = viewPreferences?.WrapMultilineEditor == true;
        var apply = new Button { Content = "Apply", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(apply);
        actions.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(wrap, Dock.Top);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(wrap);
        panel.Children.Add(actions);
        panel.Children.Add(text);
        var dialog = new Window { Title = "Multiline editor", Owner = Window.GetWindow(original) ?? this,
            Content = panel, Width = 740, Height = 500, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "MultilineEditor");
        apply.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => text.Focus();
        if (dialog.ShowDialog() == true)
        {
            original.Text = text.Text;
            original.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }

    private IEnumerable<string> AvailableVariableNames(IEnumerable<string> builtIns) =>
        builtIns.Concat(JobVariables.VersionBuiltIns).Concat(variableRows.Select(row => row.Name))
            .Concat(SharedVariables.ForWorkspace(editorWorkspace, VariableCategory).Select(SharedVariables.Name).OfType<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase);

    private void PopulateVariableChoices(object? sender, EventArgs e)
    {
        if (sender is ComboBox input)
        {
            var text = input.Text;
            input.ItemsSource = AvailableVariableNames([]).ToArray();
            input.Text = text;
        }
    }

    internal FrameworkElement MountVariables(Window host)
    {
        variableHost = host;
        host.Closed += (_, _) => Close();
        var body = (FrameworkElement)VariablesTab.Content;
        VariablesTab.Content = null;
        NameScope.SetNameScope(body, NameScope.GetNameScope(this));
        return body;
    }

    internal Func<bool> ConfigureProfileScopes(XElement draft)
    {
        scopeEditor = true;
        var categories = SharedVariables.Categories(draft).ToArray();
        var scopes = new[] { "Entire profile" }.Concat(categories.Select(name => name.Length == 0 ? "Category: (Uncategorized)" : "Category: " + name)).ToArray();
        VariableScopePanel.Visibility = Visibility.Visible;
        VariableScope.ItemsSource = scopes;
        VariableScope.SelectedIndex = 0;
        var index = 0;
        var reverting = false;
        bool SaveCurrent()
        {
            var edited = CollectVariables();
            if (edited is null) return false;
            if (index == 0)
            {
                if (!XNode.DeepEquals(SharedVariables.ReadProfile(draft), edited) || SharedVariables.NeedsProfileMigration(draft))
                    SharedVariables.SaveProfile(draft, edited);
            }
            else if (!XNode.DeepEquals(SharedVariables.ReadCategory(draft, categories[index - 1]), edited))
                SharedVariables.SaveCategory(draft, categories[index - 1], edited);
            return true;
        }
        VariableScope.SelectionChanged += (_, _) =>
        {
            if (reverting || VariableScope.SelectedIndex < 0 || VariableScope.SelectedIndex == index) return;
            if (!SaveCurrent())
            {
                reverting = true; VariableScope.SelectedIndex = index; reverting = false;
                return;
            }
            index = VariableScope.SelectedIndex;
            scopeCategory = index == 0 ? null : categories[index - 1];
            Category.Text = scopeCategory ?? "";
            var variables = index == 0 ? SharedVariables.ReadProfile(draft) : SharedVariables.ReadCategory(draft, scopeCategory!);
            VariableList.SelectedIndex = -1;
            variableRows.Clear();
            Job.Element("Variables")?.Remove();
            var section = new XElement("Variables", variables.Elements("item"));
            Job.Add(section);
            foreach (var item in section.Elements("item")) variableRows.Add(new VariableRow(item));
            VariableList.SelectedIndex = variableRows.Count > 0 ? 0 : -1;
        };
        return SaveCurrent;
    }

    internal XElement? CollectVariables()
    {
        VariableName.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        return ValidateVariableNames()
            ? new XElement("GlobalVariables", Job.Element("Variables")?.Elements()) : null;
    }

    private void ShowVariables(object sender, RoutedEventArgs e)
    {
        if (MaximizeVariablesOnOpen && WindowState == WindowState.Normal)
        {
            restoreAfterVariables = true;
            WindowState = WindowState.Maximized;
        }
        EditorTabs.SelectedItem = VariablesTab;
    }

    private void FinishVariables(object sender, RoutedEventArgs e)
    {
        VariableName.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!ValidateVariableNames())
            return;
        UpdateFields();
        UpdateRenamedVariableReferences();
        EditorTabs.SelectedIndex = 0;
    }

    private void VariableNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        VariableName.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (ValidateVariableNames())
            VariableList.Focus();
    }

    private void ToggleVariableEditorSize(object sender, RoutedEventArgs e)
    {
        var window = VariableWindow;
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void SelectVariableContextRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(VariableList, source) is ListBoxItem row)
            VariableList.SelectedItem = row.DataContext;
    }

    private void VariableMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        foreach (var item in menu.Items.OfType<MenuItem>().Where(item => Equals(item.Tag, "Selection")))
            item.IsEnabled = VariableList.SelectedItem is VariableRow;
    }

    private void RenameSelectedVariable(object sender, RoutedEventArgs e)
    {
        if (VariableList.SelectedItem is not VariableRow) return;
        FocusManager.SetFocusedElement(VariableWindow, VariableName);
        VariableName.Focus();
        VariableName.SelectAll();
    }

    private void VariableListKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        RoutedEventHandler? action = e.Key switch
        {
            Key.Insert => AddVariable,
            Key.F2 when VariableList.SelectedItem is VariableRow => RenameSelectedVariable,
            Key.Delete when VariableList.SelectedItem is VariableRow => RemoveVariable,
            _ => null
        };
        if (action is null) return;
        e.Handled = true;
        action(sender, e);
    }

    private void AddVariable(object sender, RoutedEventArgs e)
    {
        var variables = Job.Element("Variables");
        if (variables is null)
        {
            variables = new XElement("Variables");
            Job.Add(variables);
        }

        var index = 1;
        while (variableRows.Any(row => row.Name == $"variable{index}"))
            index++;
        var item = new XElement("item", new XElement("key", new XElement("string")),
            new XElement("value", new XElement("UrlVariable")));
        var row = new VariableRow(item) { Name = $"variable{index}", Type = "Textual" };
        row.OriginalName = row.Name;
        variables.Add(item);
        variableRows.Add(row);
        VariableList.SelectedItem = row;
        Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(VariableList.SelectedItem, row))
            {
                FocusManager.SetFocusedElement(VariableWindow, VariableName);
                VariableName.Focus();
                VariableName.SelectAll();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RemoveVariable(object sender, RoutedEventArgs e)
    {
        if (VariableList.SelectedItem is not VariableRow row)
            return;
        var index = variableRows.IndexOf(row);
        row.Item.Remove();
        variableRows.Remove(row);
        VariableList.SelectedIndex = Math.Min(index, variableRows.Count - 1);
    }

    private bool ValidateVariableNames()
    {
        if (variableRows.FirstOrDefault(row => row.Type == "RegularExpression" && !JobVariables.TryRegexMatchIndex(row.RegexMatchIndex, out _)) is { } invalidMatch)
        {
            if (variableHost is null) EditorTabs.SelectedItem = VariablesTab;
            VariableList.SelectedItem = invalidMatch;
            MessageBox.Show(VariableWindow, $"Match number for variable '{invalidMatch.Name}' must be a positive whole number (1 or greater).", "Invalid match number");
            return false;
        }
        if (variableRows.Any(row => JobVariables.VersionBuiltIns.Contains(row.Name) && row.Name != row.OriginalName))
        {
            MessageBox.Show(VariableWindow, "previousversion, previousfile and downloadedversion are reserved built-in variable names. Existing definitions may be retained.", "Reserved variable name");
            return false;
        }
        if (variableRows.All(row => !string.IsNullOrWhiteSpace(row.Name) && row.Name.IndexOfAny(['{', '}', ':']) < 0)
            && variableRows.Select(row => row.Name).Distinct(StringComparer.Ordinal).Count() == variableRows.Count)
            return true;
        if (variableHost is null)
            EditorTabs.SelectedItem = VariablesTab;
        MessageBox.Show(VariableWindow, "Use unique, nonempty variable names without braces or colons.", VariableWindow.Title);
        return false;
    }

    private void UpdateRenamedVariableReferences(Func<bool>? confirm = null)
    {
        var names = variableRows.Where(row => row.OriginalName.Length > 0 && row.OriginalName != row.Name)
            .GroupBy(row => row.OriginalName, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Name, StringComparer.Ordinal);
        if (names.Count == 0)
            return;

        var changes = FindRenamedVariableReferences(Job, names).ToArray();
        if (changes.Length == 0 || !(confirm?.Invoke() ?? MessageBox.Show(this,
                "Update references to the renamed variables in this application?", "Rename variables",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
        {
            foreach (var row in variableRows)
                row.OriginalName = row.Name;
            return;
        }
        foreach (var (element, replacement) in changes)
            element.Value = replacement;
        LoadFields();
    }

    private static IEnumerable<(XElement Element, string Replacement)> FindRenamedVariableReferences(
        XElement job, IReadOnlyDictionary<string, string> names)
    {
        string Rename(string value) => JobVariables.Placeholder.Replace(value, match =>
        {
            var name = match.Groups[1];
            return names.TryGetValue(name.Value, out var replacement)
                ? "{" + replacement + match.Value[(name.Length + 1)..]
                : match.Value;
        });

        var jobFields = job.Elements().Where(element => element.Name.LocalName is "FixedDownloadUrl" or "TargetPath"
            or "HttpReferer" or "UserAgent" or "WebsiteUrl" or "VariableChangeIndicator" or "HashVariable" or "ChecksumUrl"
            or "ExecutePreCommand" or "ExecuteCommand");
        var variableFields = job.Elements("Variables").Elements("item").Elements("value").Elements("UrlVariable").Elements()
            .Where(element => element.Name.LocalName is "Url" or "Regex" or "TextualContent" or "PostData" or "SelectorExpression" or "JsonPathExpression");
        var setupFields = job.Elements("SetupInstructions").Elements("SetupInstruction").Elements()
            .Where(element => element.Name.LocalName is "Source" or "Target" or "FileName" or "Parameters" or "ProcessName" or "Code" or "TaskName" or "ServiceName" or "Archive" or "Destination" or "Include" or "Exclude" or "RegistryFile" or "RegistryKey" or "ValueName" or "ValueData");
        foreach (var element in jobFields.Concat(variableFields).Concat(setupFields).Where(element => !element.HasElements))
        {
            var original = element.Value;
            var replacement = element.Name.LocalName switch
            {
                "VariableChangeIndicator" or "HashVariable" when names.TryGetValue(original.Trim(), out var variable) => variable,
                "PostData" => string.Join('&', original.Split('&').Select(RenamePostField)),
                _ => Rename(original),
            };
            if (replacement != original)
                yield return (element, replacement);
        }

        string RenamePostField(string field)
        {
            var index = field.IndexOf('=');
            return index < 0 ? field : RenamePart(field[..index]) + "=" + RenamePart(field[(index + 1)..]);
        }

        string RenamePart(string part)
        {
            var decoded = System.Web.HttpUtility.UrlDecode(part);
            var renamed = Rename(decoded);
            return renamed == decoded ? part : System.Web.HttpUtility.UrlEncode(renamed);
        }
    }
}
