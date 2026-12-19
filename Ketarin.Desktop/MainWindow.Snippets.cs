using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private bool SaveCommandSnippet(string name, string language, string text) =>
        ChangeCommandSnippets(snippets => { WriteSnippet(snippets, null, name, language, text); return true; });

    private bool DeleteCommandSnippet(string name, string language) =>
        ChangeCommandSnippets(snippets =>
        {
            var entry = snippets.Elements("Snippet").FirstOrDefault(item =>
                (string?)item.Attribute("Name") == name && (string?)item.Attribute("Type") == language);
            if (entry is null) return false;
            entry.Remove();
            return true;
        });

    private bool ChangeCommandSnippets(Func<XElement, bool> change)
    {
        var root = backup.Root!;
        var local = WorkspaceDefaults.HasExplicitOverrides(root)
            || ReferenceEquals(WorkspaceDefaults.Section(root, "Snippets")?.Parent, root);
        var destination = local ? root : GlobalSettings();
        var before = destination.Element("Snippets");
        var snippets = before is null ? new XElement("Snippets") : new XElement(before);
        if (!change(snippets)) return false;
        if (before is null) destination.Add(snippets);
        else before.ReplaceWith(snippets);
        if (local)
        {
            SetDirty();
            if (operation is not null)
                AutoSaveDatabase();
            return !dirty || backupPath is null || !JobDatabase.IsDatabase(backupPath);
        }

        var previous = preferences.GlobalWorkspaceSettings;
        return TryAction(() =>
        {
            preferences.GlobalWorkspaceSettings = destination.ToString(SaveOptions.DisableFormatting);
            try { SavePreferences(reportFailure: true); }
            catch
            {
                preferences.GlobalWorkspaceSettings = previous;
                throw;
            }
            WorkspaceDefaults.Attach(backup, destination);
            MarkOtherContextsChanged();
        });
    }

    private static XElement WriteSnippet(XElement snippets, XElement? selected, string title, string language, string text)
    {
        var entry = selected ?? snippets.Elements("Snippet").FirstOrDefault(item =>
            (string?)item.Attribute("Name") == title && (string?)item.Attribute("Type") == language);
        if (entry is null)
            snippets.Add(entry = new XElement("Snippet"));
        if (!Guid.TryParse((string?)entry.Attribute("Guid"), out var id) || id == Guid.Empty)
            entry.SetAttributeValue("Guid", Guid.NewGuid());
        entry.SetAttributeValue("Name", title);
        entry.SetAttributeValue("Type", language);
        entry.Value = text;
        return entry;
    }

    private static void EditSnippets(Window owner, XElement snippets)
    {
        var list = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        var name = new TextBox();
        var type = new ComboBox();
        ScriptLanguage.Configure(type);
        var code = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        };
        var save = new Button { Content = "Save snippet" };
        var remove = new Button { Content = "Delete snippet" };
        var done = new Button { Content = "Done", IsCancel = true };
        var feedback = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(feedback);
        buttons.Children.Add(save);
        buttons.Children.Add(remove);
        buttons.Children.Add(done);
        var fields = new StackPanel();
        fields.Children.Add(list);
        fields.Children.Add(new Label { Content = "Name", Target = name });
        fields.Children.Add(name);
        fields.Children.Add(new Label { Content = "Language", Target = type });
        fields.Children.Add(type);
        fields.Children.Add(new Label { Content = "Code", Target = code });
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(fields, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        panel.Children.Add(code);
        var dialog = new Window
        {
            Owner = owner, Content = panel, Title = "Script snippets", Width = 600, Height = 440,
            MinWidth = 390, MinHeight = 300, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        DialogLayout.RememberSize(dialog, "ScriptSnippets");
        XElement[] entries = [];
        XElement? Selected() => list.SelectedIndex > 0 ? entries[list.SelectedIndex - 1] : null;
        void Refresh(XElement? entry)
        {
            entries = snippets.Elements("Snippet").OrderBy(item => (string?)item.Attribute("Name"), StringComparer.Ordinal).ToArray();
            list.SelectedIndex = -1;
            list.ItemsSource = new[] { "New snippet" }.Concat(entries.Select(item =>
                $"{(string?)item.Attribute("Name")} ({ScriptLanguage.Display((string?)item.Attribute("Type"))})")).ToArray();
            list.SelectedIndex = entry is null ? 0 : Array.IndexOf(entries, entry) + 1;
        }
        list.SelectionChanged += (_, _) =>
        {
            var selected = Selected();
            name.Text = (string?)selected?.Attribute("Name") ?? "";
            ScriptLanguage.Select(type, (string?)selected?.Attribute("Type") ?? "Batch");
            code.Text = selected?.Value ?? "";
            remove.IsEnabled = selected is not null;
            feedback.Text = "";
        };
        save.Click += (_, _) =>
        {
            var selected = Selected();
            var title = name.Text.Trim();
            var language = ScriptLanguage.Code(type);
            if (title.Length == 0 || language.Length == 0 || string.IsNullOrWhiteSpace(code.Text))
            {
                feedback.Text = "Enter a name, language, and code.";
                return;
            }
            Refresh(WriteSnippet(snippets, selected, title, language, code.Text));
        };
        remove.Click += (_, _) =>
        {
            Selected()?.Remove();
            Refresh(null);
        };
        Refresh(null);
        dialog.ShowDialog();
    }
}
