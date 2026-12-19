using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    internal Func<string, string, bool>? DeleteSnippet { get; init; }

    private bool ShowCustomSetupFields(XElement step)
    {
        var code = new TextBox
        {
            Name = "SetupScriptCode", Text = (string?)step.Element("Code") ?? "",
            AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Consolas"),
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var shell = new ComboBox { Name = "SetupScriptLanguage", MinWidth = 135 };
        ScriptLanguage.Configure(shell, (string?)step.Element("Type") ?? "Batch");
        var wrap = new CheckBox { Content = "Word wrap", IsChecked = viewPreferences?.WrapSetupScript == true,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        var validate = new Button { Content = "Validate", ToolTip = "Validate C# (Ctrl+B)" };
        var run = new Button { Content = "Run...", ToolTip = "Run script (Ctrl+R)" };
        var apply = new Button { Content = "Apply", IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var control in new Control[] { shell, validate, run, wrap }) toolbar.Children.Add(control);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(apply);
        footer.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(toolbar); panel.Children.Add(footer); panel.Children.Add(code);
        var dialog = new Window
        {
            Title = "Custom setup instruction", Owner = this, Content = panel,
            Width = 760, Height = 480, MinWidth = 420, MinHeight = 300, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        DialogLayout.RememberSize(dialog, "CustomSetupScript");

        string Language() => ScriptLanguage.Code(shell);
        bool validating = false;
        void RefreshButtons()
        {
            validate.IsEnabled = !validating && Language() == "CS" && !string.IsNullOrWhiteSpace(code.Text);
            run.IsEnabled = !validating && !string.IsNullOrWhiteSpace(code.Text) &&
                Language() is "Batch" or "CS" or "PowerShell" or "Python";
        }
        void RefreshWrap()
        {
            var enabled = wrap.IsChecked == true;
            code.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            code.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (viewPreferences is { } preferences && preferences.WrapSetupScript != enabled)
            {
                preferences.WrapSetupScript = enabled;
                saveViewPreferences?.Invoke();
            }
        }
        async void Validate()
        {
            if (!validate.IsEnabled) return;
            validating = true;
            RefreshButtons();
            try { await ValidateScriptAsync(dialog, validate, Language(), code.Text); }
            finally { validating = false; RefreshButtons(); }
        }
        void Run()
        {
            if (!run.IsEnabled) return;
            UpdateFields();
            RunScriptPreview(dialog, Language(), code.Text, CreatePreviewJob(new XElement(Job)));
        }
        ConfigureScriptMenu(dialog, shell, code, Validate, Run, () => validate.IsEnabled, () => run.IsEnabled,
            enabled => wrap.IsChecked = enabled);
        validate.Click += (_, _) => Validate();
        run.Click += (_, _) => Run();
        code.TextChanged += (_, _) => RefreshButtons();
        shell.SelectionChanged += (_, _) => RefreshButtons();
        wrap.Checked += (_, _) => RefreshWrap();
        wrap.Unchecked += (_, _) => RefreshWrap();
        apply.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(code.Text) || string.IsNullOrEmpty(Language()))
            {
                MessageBox.Show(dialog, "Choose a language and enter a command.", "Custom setup instruction");
                return;
            }
            step.SetElementValue("Type", Language());
            step.SetElementValue("Code", code.Text);
            dialog.DialogResult = true;
        };
        RefreshWrap();
        RefreshButtons();
        dialog.Loaded += (_, _) => code.Focus();
        return dialog.ShowDialog() == true;
    }
    private void ConfigureScriptMenu(Window owner, ComboBox shell, TextBox code, Action validateScript,
        Action runScript, Func<bool> canValidate, Func<bool> canRun, Action<bool> setWrap) =>
        ConfigureSharedScriptMenu(() => owner, shell, code, validateScript, runScript, canValidate, canRun, setWrap,
            () => AvailableVariableNames(["file", "root", "category", "appname"]),
            () => GetSnippets?.Invoke(), (name, language, text) => saveSnippet?.Invoke(name, language, text) == true,
            (name, language) => DeleteSnippet?.Invoke(name, language) == true, () => saveSnippet is not null,
            () => DeleteSnippet is not null);

    internal static Action ConfigureSharedScriptMenu(Func<Window> getOwner, ComboBox shell, TextBox code, Action validateScript,
        Action runScript, Func<bool> canValidate, Func<bool> canRun, Action<bool> setWrap,
        Func<IEnumerable<string>> variableNames, Func<XElement?> getSnippets, Func<string, string, string, bool> save,
        Func<string, string, bool> deleteSnippet, Func<bool> canSave, Func<bool> canDelete)
    {
        string Language() => ScriptLanguage.Code(shell);
        bool Confirm(string message) => MessageBox.Show(getOwner(), message, "Script snippets",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        XElement[] Snippets() => getSnippets()?.Elements("Snippet")
            .Where(entry => (string?)entry.Attribute("Type") == Language())
            .OrderBy(entry => (string?)entry.Attribute("Name"), StringComparer.CurrentCultureIgnoreCase).ToArray() ?? [];
        void SaveAsNew() => CaptureSnippet(getOwner(), Language(), code, (name, language, text) =>
        {
            var exists = Snippets().Any(entry => (string?)entry.Attribute("Name") == name);
            return (!exists || Confirm($"Replace snippet '{name}'?")) && save(name, language, text);
        }, message => MessageBox.Show(getOwner(), message, "Script snippets"));

        EnableVariableInsertion(code, variableNames);
        var menu = code.ContextMenu;
        while (menu.Items.Count > 1) menu.Items.RemoveAt(1);
        var languages = new MenuItem { Header = "Script language" };
        var languageItems = new Dictionary<string, MenuItem>();
        foreach (var language in new[] { "Batch", "PowerShell", "CS", "Python" })
        {
            var item = new MenuItem { Header = ScriptLanguage.Display(language), IsCheckable = true };
            item.Click += (_, _) => ScriptLanguage.Select(shell, language);
            languages.Items.Add(item);
            languageItems.Add(language, item);
        }
        menu.Items.Add(languages);
        menu.Items.Add(new Separator());
        MenuItem Action(string title, Action action, string gesture = "")
        {
            var item = new MenuItem { Header = title, InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        var validateItem = Action("Validate", validateScript, "Ctrl+B");
        var runItem = Action("Run...", runScript, "Ctrl+R");
        menu.Items.Add(new Separator());
        var insert = new MenuItem { Header = "Insert snippet" };
        var saveMenu = new MenuItem { Header = "Save as snippet" };
        var delete = new MenuItem { Header = "Delete snippet" };
        menu.Items.Add(insert); menu.Items.Add(saveMenu); menu.Items.Add(delete);
        menu.Items.Add(new Separator());
        foreach (var (label, command, gesture) in new (string, RoutedUICommand, string)[]
        {
            ("Undo", ApplicationCommands.Undo, "Ctrl+Z"), ("Redo", ApplicationCommands.Redo, "Ctrl+Y"),
            ("Cut", ApplicationCommands.Cut, "Ctrl+X"), ("Copy", ApplicationCommands.Copy, "Ctrl+C"),
            ("Paste", ApplicationCommands.Paste, "Ctrl+V"), ("Select all", ApplicationCommands.SelectAll, "Ctrl+A"),
        })
            menu.Items.Add(new MenuItem { Header = label, Command = command, CommandTarget = code, InputGestureText = gesture });
        var clear = Action("Clear", () => { code.SelectAll(); code.SelectedText = ""; code.Focus(); });
        menu.Items.Add(new Separator());
        var wrapItem = Action("Word wrap", () => setWrap(code.TextWrapping != TextWrapping.Wrap));
        wrapItem.IsCheckable = true;
        menu.Opened += (_, _) =>
        {
            foreach (var (language, item) in languageItems) item.IsChecked = language == Language();
            validateItem.IsEnabled = canValidate();
            runItem.IsEnabled = canRun();
            clear.IsEnabled = code.Text.Length > 0;
            wrapItem.IsChecked = code.TextWrapping == TextWrapping.Wrap;
            insert.Items.Clear(); saveMenu.Items.Clear(); delete.Items.Clear();
            var newSnippet = new MenuItem { Header = "New snippet..." };
            newSnippet.Click += (_, _) => SaveAsNew();
            saveMenu.Items.Add(newSnippet);
            foreach (var entry in Snippets())
            {
                var name = (string?)entry.Attribute("Name") ?? "";
                var language = Language();
                MenuItem SnippetItem(Action action)
                {
                    var item = new MenuItem { Header = new TextBlock { Text = name } };
                    item.Click += (_, _) => action();
                    return item;
                }
                insert.Items.Add(SnippetItem(() => { code.SelectedText = entry.Value; code.Focus(); }));
                saveMenu.Items.Add(SnippetItem(() =>
                {
                    if (Confirm($"Replace snippet '{name}'?") &&
                        !save(name, language, code.SelectionLength == 0 ? code.Text : code.SelectedText))
                        MessageBox.Show(getOwner(), "Could not save the snippet.", "Script snippets");
                }));
                delete.Items.Add(SnippetItem(() =>
                {
                    if (Confirm($"Delete snippet '{name}'?") && !deleteSnippet(name, language))
                        MessageBox.Show(getOwner(), "Could not delete the snippet.", "Script snippets");
                }));
            }
            insert.IsEnabled = insert.Items.Count > 0;
            saveMenu.IsEnabled = canSave() && !string.IsNullOrWhiteSpace(code.Text);
            delete.IsEnabled = canDelete() && delete.Items.Count > 0;
        };
        code.PreviewKeyDown += (_, e) =>
        {
            var modifiers = Keyboard.Modifiers;
            if (e.Key == Key.Tab && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                code.MoveFocus(new TraversalRequest(modifiers.HasFlag(ModifierKeys.Shift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
                e.Handled = true;
            }
            else if (modifiers == ModifierKeys.Control && e.Key == Key.B)
            {
                if (canValidate()) validateScript();
                e.Handled = true;
            }
            else if (modifiers == ModifierKeys.Control && e.Key == Key.R)
            {
                if (canRun()) runScript();
                e.Handled = true;
            }
        };
        return SaveAsNew;
    }

}
