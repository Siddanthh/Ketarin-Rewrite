using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private bool FillTemplate(XDocument document, string[] categories)
    {
        if (backup.Root is { } workspace)
            JobTemplate.SetLookupWorkspace(document, workspace);
        try { return JobTemplate.FillGroup(document, PromptPlaceholders, categories, LookUpTemplateValue); }
        catch (OperationCanceledException) { return false; }
    }

    private IReadOnlyDictionary<string, string>? PromptPlaceholders(IReadOnlyList<JobTemplate.ValueRequest> requests)
    {
        var fields = new StackPanel();
        var inputs = new Dictionary<string, Control>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            Control input;
            if (request.Options.Length == 0)
                input = new TextBox { Text = request.DefaultValue ?? "" };
            else
            {
                var choices = new ComboBox { IsEditable = request.AllowCustomValue, ItemsSource = request.Options };
                if (request.AllowCustomValue)
                    choices.Text = request.DefaultValue ?? "";
                else
                    choices.SelectedItem = request.Options.Contains(request.DefaultValue) ? request.DefaultValue : request.Options[0];
                input = choices;
            }
            inputs.Add(request.Name, input);
            System.Windows.Automation.AutomationProperties.SetName(input, request.Name);
            fields.Children.Add(new Label { Content = request.Name, Target = input });
            input.Margin = new Thickness(0, 0, 0, 8);
            fields.Children.Add(input);
        }

        var apply = new Button { Content = "Import", IsDefault = true, MinWidth = 72 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var dialog = new Window
        {
            Title = "Template values", Owner = UiOwner, Content = panel, Width = 460, MinWidth = 340,
            MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 48), SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, "TemplateValues");
        dialog.Loaded += (_, _) => inputs.Values.First().Focus();
        apply.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true
            ? inputs.ToDictionary(pair => pair.Key, pair => pair.Value is TextBox text ? text.Text : ((ComboBox)pair.Value).Text,
                StringComparer.Ordinal)
            : null;
    }

    private string? LookUpTemplateValue(XElement job, string variable)
    {
        using var cancellation = new CancellationTokenSource();
        var task = JobTemplate.ResolveValueAsync(job, variable, cancellation.Token, WriteLog);
        if (task.IsCompleted)
            return task.GetAwaiter().GetResult();

        var cancel = new Button { Content = "Cancel import", HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = $"Looking up template variable {variable}…", TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(cancel);
        var dialog = new Window
        {
            Title = "Template lookup", Owner = UiOwner, Content = panel, Width = 410, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Closing += (_, args) =>
        {
            if (task.IsCompleted)
                return;
            args.Cancel = true;
            cancel.IsEnabled = false;
            cancellation.Cancel();
        };
        dialog.Loaded += async (_, _) =>
        {
            await Task.WhenAny(task);
            dialog.Close();
        };
        dialog.ShowDialog();
        cancellation.Token.ThrowIfCancellationRequested();
        return task.GetAwaiter().GetResult();
    }
}
