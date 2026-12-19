using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private async Task DetectSilentArgumentsAsync(Button button, TextBox program, TextBox arguments)
    {
        var owner = Window.GetWindow(button) ?? this;
        button.IsEnabled = false;
        try
        {
            UpdateFields();
            var context = CreatePreviewJob(new XElement(Job));
            if (editorWorkspace?.Element("DriveMappings") is { } mappings)
                context.Parent!.Add(new XElement(mappings));
            var programText = program.Text;
            var path = await Task.Run(() => SilentInstallerDetection.ResolvePathAsync(context, programText, CancellationToken.None));
            if (!owner.IsVisible) return;
            if (path is null)
            {
                if (MessageBox.Show(owner, "The program could not be resolved to an existing local file. Select a sample installer to inspect without changing the program field?",
                    "Detect silent arguments", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                var picker = new OpenFileDialog { Filter = "Installers|*.exe;*.msi|All files|*.*" };
                if (picker.ShowDialog(owner) != true) return;
                path = picker.FileName;
            }

            var suggestion = await Task.Run(() => SilentInstallerDetection.Detect(path));
            if (!owner.IsVisible) return;
            if (suggestion is null)
            {
                MessageBox.Show(owner, $"No supported installer type was detected in {Path.GetFileName(path)}. Use the manual presets or vendor documentation. Existing arguments were not changed.",
                    "Detect silent arguments", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var replacement = string.IsNullOrWhiteSpace(arguments.Text) ? "Insert these arguments?" : "Replace the existing arguments with these? (No keeps your current arguments.)";
            if (MessageBox.Show(owner, $"File: {Path.GetFileName(path)}\nDetected: {suggestion.Installer}\n\nSuggested arguments:\n{suggestion.Arguments}\n\n{replacement}\n\nInstaller-specific behavior can differ; verify the arguments before installing.",
                "Detect silent arguments", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                arguments.Text = suggestion.Arguments;
                arguments.Focus();
                arguments.CaretIndex = arguments.Text.Length;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (owner.IsVisible)
                MessageBox.Show(owner, error.Message, "Detect silent arguments", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { button.IsEnabled = true; }
    }
}

