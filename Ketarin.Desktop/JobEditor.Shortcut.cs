using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private bool ShowShortcutFields(XElement step)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var name = Field("ShortcutName", "Shortcut name", "{appname}");
        var target = Field("Target", "Target file or folder", "{file}", "All files|*.*");
        var arguments = Field("Parameters", "Arguments (optional)", "");
        var working = Field("WorkingDirectory", "Start in (optional; defaults to target folder)", "");
        var icon = Field("IconPath", "Custom icon file (optional)", "", "Icons and executables|*.ico;*.exe;*.dll|All files|*.*");
        var index = Field("IconIndex", "Icon index (optional)", "0");
        index.IsEnabled = !string.IsNullOrWhiteSpace(icon.Text);
        icon.TextChanged += (_, _) => index.IsEnabled = !string.IsNullOrWhiteSpace(icon.Text);

        panel.Children.Add(new Label { Content = "Create shortcut in" });
        var choices = ShortcutSetup.Locations.Select(item =>
        {
            var box = new CheckBox { Content = item.Label, Margin = new Thickness(0, 3, 0, 3),
                IsChecked = (bool?)step.Element(item.Location.ToString()) ?? (item.Location == ShortcutSetup.Location.StartMenu &&
                !ShortcutSetup.Locations.Any(location => step.Element(location.Location.ToString()) is not null)) };
            panel.Children.Add(box);
            return (item.Location, Box: box);
        }).ToArray();
        var overwrite = new CheckBox { Content = "Overwrite existing shortcut with the same name", Margin = new Thickness(0, 8, 0, 0),
            IsChecked = (bool?)step.Element("Overwrite") != false };
        panel.Children.Add(overwrite);
        panel.Children.Add(new TextBlock { Text = "Public desktop may require administrator permissions. Use this after any step that installs or extracts the target.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var apply = new Button { Content = "Apply", IsDefault = true }; buttons.Children.Add(apply);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var dialog = new Window { Owner = this, Title = "Create shortcut", Content = DialogLayout.ScrollableForm(panel, buttons), Width = 630,
            MaxHeight = DialogLayout.AvailableHeight(this),
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "SetupShortcut");
        apply.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(target.Text) || !choices.Any(choice => choice.Box.IsChecked == true))
            { MessageBox.Show(dialog, "Enter a shortcut name, target, and choose at least one destination.", "Create shortcut"); return; }
            try
            {
                if (!JobVariables.Placeholder.IsMatch(name.Text)) _ = ShortcutSetup.ShortcutFileName(name.Text);
                if (!string.IsNullOrWhiteSpace(icon.Text) && !JobVariables.Placeholder.IsMatch(index.Text) && !int.TryParse(index.Text, out _))
                    throw new System.IO.InvalidDataException("Icon index must be an integer.");
            }
            catch (System.IO.InvalidDataException error)
            { MessageBox.Show(dialog, error.Message, "Create shortcut"); return; }

            step.SetElementValue("ShortcutName", name.Text.Trim());
            step.SetElementValue("Target", target.Text.Trim());
            step.SetElementValue("Parameters", arguments.Text);
            step.SetElementValue("WorkingDirectory", working.Text.Trim());
            step.SetElementValue("IconPath", icon.Text.Trim());
            step.SetElementValue("IconIndex", string.IsNullOrWhiteSpace(icon.Text) ? "0" : index.Text.Trim());
            foreach (var choice in choices)
                step.SetElementValue(choice.Location.ToString(), choice.Box.IsChecked == true);
            step.SetElementValue("Overwrite", overwrite.IsChecked == true);
            dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true;

        TextBox Field(string field, string label, string fallback, string? filter = null)
        {
            panel.Children.Add(new Label { Content = label });
            var input = new TextBox { Text = (string?)step.Element(field) ?? fallback };
            EnableVariableInsertion(input, ["file", "root", "category", "appname"]);
            if (filter is null) panel.Children.Add(input);
            else
            {
                var browse = new Button { Content = "Browse..." };
                browse.Click += (_, _) =>
                {
                    var picker = new OpenFileDialog { Filter = filter };
                    if (picker.ShowDialog(Window.GetWindow(input)) == true) input.Text = picker.FileName;
                };
                var row = new DockPanel(); DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse); row.Children.Add(input); panel.Children.Add(row);
            }
            return input;
        }
    }
}
