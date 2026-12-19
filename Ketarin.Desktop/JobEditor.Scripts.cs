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
    internal Func<XElement?>? GetSnippets { get; init; }
    private Func<string, string, string, bool>? saveSnippet;
    internal Func<string, string, string, bool>? SaveSnippet
    {
        init
        {
            saveSnippet = value;
            CapturePreSnippet.Visibility = CapturePostSnippet.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void SetHookWrap(TextBox script, bool wrap, bool persist = true)
    {
        script.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        script.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        if (!persist || viewPreferences is not { } settings) return;
        if (script == PreScript) settings.WrapPreScript = wrap;
        else settings.WrapPostScript = wrap;
        saveViewPreferences?.Invoke();
    }

    private readonly HashSet<TextBox> validatingHookScripts = [];

    private void UpdateHookValidation(ComboBox shell, TextBox script, Button validate) =>
        validate.IsEnabled = ScriptLanguage.Code(shell) == "CS" && !validatingHookScripts.Contains(script);

    private async Task ValidateHookScript(ComboBox shell, TextBox script, Button validate)
    {
        if (!validate.IsEnabled || !validatingHookScripts.Add(script)) return;
        UpdateHookValidation(shell, script, validate);
        try { await ValidateScriptAsync(this, validate, ScriptLanguage.Code(shell), script.Text); }
        finally
        {
            validatingHookScripts.Remove(script);
            UpdateHookValidation(shell, script, validate);
        }
    }

    private void ConfigureHookScriptMenu(ComboBox shell, TextBox script, Button validate)
    {
        ConfigureScriptMenu(this, shell, script,
            async () => await ValidateHookScript(shell, script, validate),
            () => RunEditorScript(ScriptLanguage.Code(shell), script.Text),
            () => validate.IsEnabled && !string.IsNullOrWhiteSpace(script.Text),
            () => !string.IsNullOrWhiteSpace(script.Text) && ScriptLanguage.Code(shell) is "Batch" or "PowerShell" or "CS" or "Python",
            wrap => SetHookWrap(script, wrap));
    }

    private void InsertPreSnippet(object sender, RoutedEventArgs e) => InsertSnippet(PreShell, PreScript);
    private void InsertPostSnippet(object sender, RoutedEventArgs e) => InsertSnippet(PostShell, PostScript);
    private void SavePreSnippet(object sender, RoutedEventArgs e) =>
        CaptureSnippet(this, ScriptLanguage.Code(PreShell), PreScript, saveSnippet, ShowApplyFeedback);
    private void SavePostSnippet(object sender, RoutedEventArgs e) =>
        CaptureSnippet(this, ScriptLanguage.Code(PostShell), PostScript, saveSnippet, ShowApplyFeedback);

    internal static void CaptureSnippet(Window owner, string language, TextBox script,
        Func<string, string, string, bool>? saveSnippet, Action<string> report)
    {
        var text = script.SelectionLength == 0 ? script.Text : script.SelectedText;
        if (saveSnippet is null || string.IsNullOrWhiteSpace(text) || language is not ("Batch" or "PowerShell" or "CS" or "Python"))
        {
            report("Enter a command or select command text in a supported language.");
            return;
        }

        var name = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        var save = new Button { Content = "Save snippet", IsDefault = true, IsEnabled = false };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var body = new StackPanel { Margin = new Thickness(12) };
        body.Children.Add(new Label { Content = "Snippet name", Target = name });
        body.Children.Add(name);
        body.Children.Add(status);
        body.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = owner, Title = "Save as snippet", Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, "SaveSnippet");
        dialog.Loaded += (_, _) => name.Focus();
        name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        save.Click += (_, _) =>
        {
            if (saveSnippet(name.Text.Trim(), language, text))
                dialog.DialogResult = true;
            else
                status.Text = "The snippet could not be saved. Check the activity log.";
        };
        dialog.ShowDialog();
    }

    private async void ValidatePreScript(object sender, RoutedEventArgs e) =>
        await ValidateHookScript(PreShell, PreScript, (Button)sender);

    private async void ValidatePostScript(object sender, RoutedEventArgs e) =>
        await ValidateHookScript(PostShell, PostScript, (Button)sender);

    private void RunPreScript(object sender, RoutedEventArgs e) => RunEditorScript(ScriptLanguage.Code(PreShell), PreScript.Text);

    private void RunPostScript(object sender, RoutedEventArgs e) => RunEditorScript(ScriptLanguage.Code(PostShell), PostScript.Text);

    private void RunEditorScript(string shell, string code)
    {
        UpdateFields();
        RunScriptPreview(this, shell, code, CreatePreviewJob(new XElement(Job)));
    }

    internal static void RunScriptPreview(Window owner, string shell, string code, XElement job)
    {
        if (shell is not ("Batch" or "PowerShell" or "CS" or "Python") || string.IsNullOrWhiteSpace(code))
        {
            MessageBox.Show(owner, "Choose a supported language and enter a command to run.", "Run command");
            return;
        }
        if (MessageBox.Show(owner,
                "Run this command now? It runs with your Windows permissions. Changes to the test job are discarded.",
                "Run command", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        var output = new TextBox
        {
            IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12),
        };
        var close = new Button { Content = "Cancel command", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 12, 12) };
        var layout = new DockPanel();
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(output);
        var window = new Window
        {
            Owner = owner, Title = "Command output", Content = layout, Width = 640, Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(window, "CommandOutput");
        close.Click += (_, _) => window.Close();
        void Log(string line)
        {
            if (!window.Dispatcher.CheckAccess())
            {
                window.Dispatcher.Invoke(() => Log(line));
                return;
            }
            output.AppendText(line + Environment.NewLine);
            output.ScrollToEnd();
        }
        window.Loaded += async (_, _) =>
        {
            using var cancellation = new CancellationTokenSource();
            void Cancel(object? sender, System.ComponentModel.CancelEventArgs args) => cancellation.Cancel();
            window.Closing += Cancel;
            try
            {
                var path = BackupFile.PreviousPath(job);
                await new ScriptHook("Manual", shell, code).RunAsync(job, File.Exists(path) ? path : null,
                    null, cancellation.Token, Log, applyScriptChanges: false);
            }
            catch (OperationCanceledException) { Log("Canceled."); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or System.Net.Http.HttpRequestException or ArgumentException)
            {
                Log(error.Message);
            }
            finally
            {
                window.Closing -= Cancel;
                close.Content = "Close";
            }
        };
        window.ShowDialog();
    }

    internal static async Task ValidateScriptAsync(Window owner, Button button, string shell, string code)
    {
        if (shell != "CS")
        {
            MessageBox.Show(owner, "Select C# Script to validate a C# command.", "Validate C#");
            return;
        }
        var caption = button.Content;
        button.IsEnabled = false;
        button.Content = "Validating…";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        void Cancel(object? sender, EventArgs args) => cancellation.Cancel();
        owner.Closed += Cancel;
        try
        {
            var diagnostics = await InlineCSharp.ValidateAsync(code, cancellation.Token);
            if (!owner.IsVisible)
                return;
            if (diagnostics is null)
                MessageBox.Show(owner, "The C# command compiled successfully.", "Validate C#");
            else
            {
                var dialog = new Window
                {
                    Owner = owner, Title = "C# compiler diagnostics", Width = 650, Height = 360, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Content = new TextBox { Text = diagnostics, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(12) },
                };
                DialogLayout.RememberSize(dialog, "CompilerDiagnostics");
                dialog.ShowDialog();
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException
            or System.ComponentModel.Win32Exception or OperationCanceledException or UnauthorizedAccessException)
        {
            if (owner.IsVisible)
                MessageBox.Show(owner, error is OperationCanceledException ? "Validation timed out." : error.Message, "Validate C#");
        }
        finally
        {
            owner.Closed -= Cancel;
            button.Content = caption;
            button.IsEnabled = true;
        }
    }

    private void InsertSnippet(ComboBox shell, TextBox script)
    {
        var entries = GetSnippets?.Invoke()?.Elements("Snippet").Where(entry =>
            string.Equals((string?)entry.Attribute("Type"), ScriptLanguage.Code(shell), StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => (string?)entry.Attribute("Name"), StringComparer.Ordinal).ToArray() ?? [];
        if (entries.Length == 0)
        {
            MessageBox.Show(this, $"Add a {shell.Text} snippet in Settings under Commands.", "Ketarin snippets");
            return;
        }

        var options = new ComboBox
        {
            ItemsSource = entries.Select(entry => (string?)entry.Attribute("Name") ?? "(unnamed)").ToArray(),
            SelectedIndex = 0, Margin = new Thickness(0,0,0,8),
        };
        var button = new Button { Content = "Insert", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(options);
        panel.Children.Add(button);
        var dialog = new Window
        {
            Title = "Insert snippet", Owner = this, Content = panel, Width = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
        };
        DialogLayout.RememberSize(dialog, "InsertSnippet");
        button.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() == true && options.SelectedIndex >= 0)
            script.SelectedText = entries[options.SelectedIndex].Value;
    }

    private void LoadScript(string element, ComboBox shell, TextBox script)
    {
        ScriptLanguage.Select(shell, (string?)Job.Element(element + "Type") ?? "Batch");
        script.Text = (string?)Job.Element(element) ?? "";
    }

    private void SaveScript(string element, ComboBox shell, TextBox script)
    {
        Job.SetElementValue(element, script.Text);
        Job.SetElementValue(element + "Type", ScriptLanguage.Code(shell));
    }
}
