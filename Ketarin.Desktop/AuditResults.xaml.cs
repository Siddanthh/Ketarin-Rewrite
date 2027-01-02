using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Ketarin.Desktop;

public partial class AuditResults : Window
{
    private readonly Action<AuditFinding> open;

    internal AuditResults(List<AuditFinding> findings, Action<AuditFinding> open)
    {
        InitializeComponent();
        this.open = open;
        var view = new ListCollectionView(findings);
        Results.ItemsSource = view;
        void Refresh()
        {
            var selected = Results.SelectedItem;
            var query = Filter.Text.Trim();
            var severity = (Severity.SelectedItem as ComboBoxItem)?.Content?.ToString();
            bool Matches(string value) => value.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            view.Filter = item => item is AuditFinding f && (severity == "All" || f.Severity.ToString() == severity)
                && (Matches(f.JobName) || Matches(f.Field) || Matches(f.Reason) || Matches(f.Suggestion));
            if (selected != null && view.Contains(selected)) Results.SelectedItem = selected;
            else Results.SelectedIndex = view.Count == 0 ? -1 : 0;
            CountLabel.Text = $"{view.Count} of {findings.Count} findings. Run Audit workspace again after edits.";
            OpenJob.IsEnabled = view.Count > 0;
        }
        Severity.SelectionChanged += (_, _) => Refresh();
        Filter.TextChanged += (_, _) => Refresh();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !Severity.IsDropDownOpen) Close(); };
        Refresh();
    }

    private void CloseResults(object sender, RoutedEventArgs e) => Close();
    private void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is AuditFinding finding) open(finding);
    }

    private void ResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenSelected(sender, e);
    }

    private void ResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Results, source) is DataGridRow { Item: AuditFinding finding })
            open(finding);
    }
}

public partial class JobEditor
{
    internal void NavigateAudit(string field)
    {
        if (field.StartsWith("Variable '") || field is "Variables" or "Url" or "TextualContent" or "Regex")
        {
            EditorTabs.SelectedItem = VariablesTab;
            var row = variableRows.FirstOrDefault(item => field.StartsWith($"Variable '{item.Name}' /", StringComparison.Ordinal));
            if (row != null) { VariableList.SelectedItem = row; VariableList.ScrollIntoView(row); }
            if (row == null) VariableList.Focus();
            else if (field.EndsWith(" / RegexMatchIndex")) RegexMatchNumber.Focus();
            else if (field.EndsWith(" / Regex")) VariableRegex.Focus();
            else if (field.EndsWith(" / Url")) VariableUrl.Focus();
            else VariableList.Focus();
        }
        else if (field.StartsWith("SetupInstructions") || field == "InstallDependencies")
        {
            EditorTabs.SelectedIndex = 5;
            if (field.Split(" / ") is [_, var number, _] && int.TryParse(number, out var index)
                && index > 0 && index <= SetupList.Items.Count)
            {
                SetupList.SelectedIndex = index - 1;
                SetupList.ScrollIntoView(SetupList.SelectedItem);
            }
            SetupList.Focus();
        }
        else if (field == "Commands") EditorTabs.SelectedIndex = 3;
        else if (field == "ChecksumUrl") { EditorTabs.SelectedIndex = 2; ChecksumUrl.Focus(); }
        else
        {
            EditorTabs.SelectedIndex = 0;
            if (field.EndsWith(" / Repository") || field == "Repository") GitHubRepository.Focus();
            if (field == "TargetPath") TargetLocation.Focus();
            if (field == "FixedDownloadUrl") DownloadUrl.Focus();
        }
    }
}
