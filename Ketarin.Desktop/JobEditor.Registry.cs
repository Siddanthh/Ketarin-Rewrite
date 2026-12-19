using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private bool ShowRegistryFields(XElement step)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        var action = Choice("Action", RegistrySetup.Actions, "Import .reg file", panel);
        var view = Choice("RegistryView", RegistrySetup.Views, "64-bit", panel, "Registry view");
        var importPanel = new StackPanel();
        var file = Field("RegistryFile", importPanel, ".reg file", "{file}");
        var browse = new Button { Content = "Browse...", HorizontalAlignment = HorizontalAlignment.Left };
        browse.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "Registry files|*.reg" };
            if (picker.ShowDialog(Window.GetWindow(panel)) == true) file.Text = picker.FileName;
        };
        importPanel.Children.Add(browse);
        panel.Children.Add(importPanel);
        var keyPanel = new StackPanel();
        var hive = Choice("Hive", RegistrySetup.Hives, "HKEY_CURRENT_USER", keyPanel);
        var key = Field("RegistryKey", keyPanel, "Subkey (without hive)", "");
        var valuePanel = new StackPanel();
        var name = Field("ValueName", valuePanel, "Value name (blank = default value)", "");
        var dataPanel = new StackPanel();
        var type = Choice("ValueType", RegistrySetup.Types, "String", dataPanel, "Value type");
        var data = Field("ValueData", dataPanel, "Data (multi-string: one value per line; binary: hex)", "");
        data.AcceptsReturn = true; data.MinHeight = 65;
        valuePanel.Children.Add(dataPanel); keyPanel.Children.Add(valuePanel);
        var recursive = new CheckBox { Content = "Delete subkeys recursively", IsChecked = (bool?)step.Element("Recursive") == true };
        keyPanel.Children.Add(recursive); panel.Children.Add(keyPanel);
        panel.Children.Add(new TextBlock { Text = "Changes are made during installation. Some hives require administrator permissions.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,0) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
        var apply = new Button { Content = "Apply", IsDefault = true }; actions.Children.Add(apply);
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var dialog = new Window { Owner = this, Title = "Registry", Content = DialogLayout.ScrollableForm(panel, actions), Width = 620,
            MaxHeight = DialogLayout.AvailableHeight(this),
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "SetupRegistry");
        void Refresh()
        {
            var selected = (string?)action.SelectedItem;
            importPanel.Visibility = selected == "Import .reg file" ? Visibility.Visible : Visibility.Collapsed;
            keyPanel.Visibility = selected == "Import .reg file" ? Visibility.Collapsed : Visibility.Visible;
            valuePanel.Visibility = selected is "Set value" or "Delete value" ? Visibility.Visible : Visibility.Collapsed;
            dataPanel.Visibility = selected == "Set value" ? Visibility.Visible : Visibility.Collapsed;
            recursive.Visibility = selected == "Delete key" ? Visibility.Visible : Visibility.Collapsed;
        }
        action.SelectionChanged += (_, _) => Refresh(); Refresh();
        apply.Click += (_, _) =>
        {
            var selected = (string)action.SelectedItem;
            if (string.IsNullOrWhiteSpace(selected == "Import .reg file" ? file.Text : key.Text))
            { MessageBox.Show(dialog, "Enter the file or registry subkey.", "Registry"); return; }
            step.SetElementValue("Action", selected);
            step.SetElementValue("RegistryView", (string)view.SelectedItem);
            foreach (var field in new[] { "RegistryFile", "Hive", "RegistryKey", "ValueName", "ValueType", "ValueData", "Recursive" })
                step.Element(field)?.Remove();
            if (selected == "Import .reg file") step.SetElementValue("RegistryFile", file.Text);
            else
            {
                step.SetElementValue("Hive", (string)hive.SelectedItem);
                step.SetElementValue("RegistryKey", key.Text);
                if (selected is "Set value" or "Delete value") step.SetElementValue("ValueName", name.Text);
                if (selected == "Set value")
                { step.SetElementValue("ValueType", (string)type.SelectedItem); step.SetElementValue("ValueData", data.Text); }
                if (selected == "Delete key") step.SetElementValue("Recursive", recursive.IsChecked == true);
            }
            dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true;

        ComboBox Choice(string field, string[] options, string fallback, StackPanel parent, string? caption = null)
        {
            parent.Children.Add(new Label { Content = caption ?? field });
            var combo = new ComboBox { ItemsSource = options, SelectedItem = (string?)step.Element(field) ?? fallback };
            if (combo.SelectedIndex < 0) combo.SelectedItem = fallback;
            parent.Children.Add(combo); return combo;
        }
        TextBox Field(string field, StackPanel parent, string caption, string fallback)
        {
            parent.Children.Add(new Label { Content = caption });
            var input = new TextBox { Text = (string?)step.Element(field) ?? fallback };
            EnableVariableInsertion(input, ["file", "root", "category", "appname"]);
            parent.Children.Add(input); return input;
        }
    }
}
