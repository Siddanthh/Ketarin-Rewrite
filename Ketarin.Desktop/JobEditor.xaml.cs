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

public partial class JobEditor : Window
{
    private readonly ObservableCollection<VariableRow> variableRows = [];
    private string originalXml = "";
    private string originalTarget = "";
    private bool originalFolderMode;
    private readonly XElement? editorWorkspace;
    private bool scopeEditor;
    private string? scopeCategory;
    private string? VariableCategory => scopeEditor ? scopeCategory : Category.Text.Trim();
    internal XElement Job { get; private set; }
    internal Action<XElement>? SaveDefaultsAction { get; init; }
    internal bool MaximizeVariablesOnOpen { get; set; }
    private bool restoreAfterVariables;
    private Window? variableHost;
    private Window VariableWindow => variableHost ?? this;
    internal bool ShowAdvancedXml
    {
        set => AdvancedTab.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    private Func<XElement, bool>? applyToWorkspace;
    private DesktopPreferences? viewPreferences;
    private Action? saveViewPreferences;
    private Action<bool>? applyPreviewWrap;
    internal void ConfigureViewPreferences(DesktopPreferences settings, Action save)
    {
        viewPreferences = settings;
        saveViewPreferences = save;
        applyPreviewWrap?.Invoke(settings.WrapVariablePreview);
        SetHookWrap(PreScript, settings.WrapPreScript, persist: false);
        SetHookWrap(PostScript, settings.WrapPostScript, persist: false);
    }

    internal void ShowApplyFeedback(string message)
    {
        ApplyFeedback.Text = message;
        ApplyFeedback.Visibility = Visibility.Visible;
    }

    internal JobEditor(XElement job, bool canSaveDefaults = false, IEnumerable<string>? categories = null)
        : this(job, job.Parent, canSaveDefaults, categories)
    {
    }

    internal JobEditor(XElement job, XElement? workspace, bool canSaveDefaults = false, IEnumerable<string>? categories = null)
    {
        InitializeComponent();
        ContextNavigation.Attach(this, NavigateEditorContext);
        foreach (var box in new[] { GitHubAsset, GitHubArtifactName, SourceForgePattern })
            EnableAssetCaretEditing(box);
        SaveDefaults.Visibility = canSaveDefaults ? Visibility.Visible : Visibility.Collapsed;
        editorWorkspace = workspace;
        Job = new XElement(job);
        Category.ItemsSource = (categories ?? []).Append(new JobRow(job).Category)
            .Select(name => name.Trim()).Where(name => name.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        ChecksumType.ItemsSource = new[] { "None", "Crc", "Md5", "Sha1", "Sha256", "Sha512" };
        VariableList.ItemsSource = variableRows;
        ScriptLanguage.Configure(PreShell);
        ScriptLanguage.Configure(PostShell);
        PreShell.SelectionChanged += (_, _) => UpdateHookValidation(PreShell, PreScript, ValidatePreCommandButton);
        PostShell.SelectionChanged += (_, _) => UpdateHookValidation(PostShell, PostScript, ValidatePostCommandButton);
        LoadFields();
        ValidatePreCommandButton.IsEnabled = ScriptLanguage.Code(PreShell) == "CS";
        ValidatePostCommandButton.IsEnabled = ScriptLanguage.Code(PostShell) == "CS";
        InitializeSuggestions(TargetLocation, TargetSuggestions, SuggestedTargets, prefix =>
        {
            var folderOnly = SaveInFolder.IsChecked == true;
            var context = new XElement("ApplicationJob", new XElement("Name", JobName.Text.Trim()),
                new XElement("Category", Category.Text.Trim()), new XElement("Variables", variableRows.Select(row => new XElement(row.Item))));
            var preview = CreatePreviewJob(context);
            return Task.Run(() => FindTargetSuggestionsAsync(prefix, folderOnly, preview));
        }, debounce: true);
        InitializeVariableUrlSuggestions();
        InitializeVariablePreview();
        foreach (var input in new[] { DownloadUrl, TargetLocation, Referer, VariableUrl })
            EnableVariableInsertion(input, ["category", "appname"]);
        ConfigureHookScriptMenu(PreShell, PreScript, ValidatePreCommandButton);
        ConfigureHookScriptMenu(PostShell, PostScript, ValidatePostCommandButton);
        JobName.Focus();
    }

    private void SaveJobDefaults(object sender, RoutedEventArgs e)
    {
        UpdateFields();
        SaveDefaultsAction?.Invoke(Job);
    }

    private void RefreshBrowserVariables()
    {
        Job.SetElementValue("UseWebView2", BrowserRequests.IsChecked == true ? true : null);
        foreach (var row in variableRows) row.RefreshBrowserSetting();
    }

    internal void ShowWorkspaceEditor(Func<XElement, bool> apply)
    {
        applyToWorkspace = apply;
        CancelEdit.IsCancel = false;
        KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                Close();
            }
        };
        Show();
    }

    private void CancelClicked(object sender, RoutedEventArgs e)
    {
        if (applyToWorkspace is not null)
            Close();
    }

    private void LoadFields()
    {
        RefreshDependencySummary();
        var row = new JobRow(Job);
        JobName.Text = row.Name;
        Category.Text = row.Category;
        DownloadUrl.Text = (string?)Job.Element("FixedDownloadUrl") ?? "";
        LoadDownloadSource();
        BrowserRequests.IsChecked = JobVariables.UseBrowserForJob(Job);
        BrowserRequests.Checked += (_, _) => RefreshBrowserVariables();
        BrowserRequests.Unchecked += (_, _) => RefreshBrowserVariables();
        GitHubReleaseApi.IsChecked = GitHubReleaseSource.Enabled(Job);
        Website.Text = (string?)Job.Element("WebsiteUrl") ?? "";
        Notes.Text = (string?)Job.Element("UserNotes") ?? "";
        Enabled.IsChecked = row.Enabled;
        CheckOnly.IsChecked = row.CheckOnly;
        TargetLocation.Text = originalTarget = (string?)Job.Element("TargetPath") ?? "";
        var path = originalTarget.Trim();
        originalFolderMode = path.Length == 0 || Path.EndsInDirectorySeparator(path)
            || (!path.Contains('{') && Directory.Exists(path));
        SaveInFolder.IsChecked = originalFolderMode;
        SaveToFile.IsChecked = !originalFolderMode;
        PreviousFile.Text = (string?)Job.Element("PreviousLocation") ?? "";
        DeletePrevious.IsChecked = IsTrue("DeletePreviousFile");
        IgnoreFileInfo.IsChecked = IsTrue("IgnoreFileInformation");
        ExclusiveDownload.IsChecked = IsTrue("ExclusiveDownload");
        Revisions.Text = (string?)Job.Element("NumberOfRevisions") ?? "0";
        RetainedCount.Text = DownloadVersions.Count(Job).ToString();
        RetentionMode.SelectedIndex = DownloadVersions.Mode(Job) switch { "All" => 1, "Count" => 2, _ => 0 };
        UpdateRetentionControls();
        ChangeVariable.Text = (string?)Job.Element("VariableChangeIndicator") ?? "";
        ChecksumType.Text = (string?)Job.Element("HashType") ?? "None";
        ChecksumVariable.Text = (string?)Job.Element("HashVariable") ?? "";
        VerifyChecksumUrl.IsChecked = ChecksumDocument.Enabled(Job);
        ChecksumUrl.Text = (string?)Job.Element("ChecksumUrl") ?? "";
        Referer.Text = (string?)Job.Element("HttpReferer") ?? "";
        UserAgent.Text = (string?)Job.Element("UserAgent") ?? "";
        variableRows.Clear();
        foreach (var item in Job.Element("Variables")?.Elements("item") ?? [])
        {
            if (item.Element("key") is not null && item.Element("value")?.Element("UrlVariable") is not null)
                variableRows.Add(new(item));
        }
        VariableList.SelectedIndex = variableRows.Count > 0 ? 0 : -1;
        RefreshSetup();
        LoadScript("ExecutePreCommand", PreShell, PreScript);
        LoadScript("ExecuteCommand", PostShell, PostScript);
        XmlText.Text = originalXml = Job.ToString();
    }

    private void RetentionModeChanged(object sender, SelectionChangedEventArgs e) => UpdateRetentionControls();

    private void UpdateRetentionControls()
    {
        if (RetainedCount is null || RetentionMode is null || Revisions is null || DeletePrevious is null) return;
        RetainedCount.Visibility = RetentionMode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        DeletePrevious.IsEnabled = Revisions.IsEnabled = RetentionMode.SelectedIndex <= 0;
    }

    private bool IsTrue(string field) =>
        bool.TryParse((string?)Job.Element(field), out var value) && value;

    private void UpdateFields()
    {
        Job.SetElementValue("Name", JobName.Text.Trim());
        Job.SetElementValue("Category", Category.Text.Trim());
        Job.SetElementValue("FixedDownloadUrl", DownloadUrl.Text.Trim());
        SaveDownloadSource();
        Job.SetElementValue("UseWebView2", BrowserRequests.IsChecked == true ? true : null);
        Job.SetElementValue(GitHubReleaseSource.Setting, GitHubReleaseApi.IsChecked == true ? true : null);
        Job.SetElementValue("WebsiteUrl", Website.Text.Trim());
        Job.SetElementValue("UserNotes", Notes.Text);
        Job.SetElementValue("Enabled", Enabled.IsChecked == true);
        Job.SetElementValue("CheckForUpdatesOnly", CheckOnly.IsChecked == true);
        Job.SetElementValue("TargetPath", TargetPath());
        var previous = PreviousFile.Text.Trim();
        if (previous != ((string?)Job.Element("PreviousLocation") ?? ""))
        {
            Job.SetElementValue("PreviousLocation", previous);
            Job.Element("PreviousRelativeLocation")?.Remove();
        }
        Job.SetElementValue("DeletePreviousFile", DeletePrevious.IsChecked == true);
        Job.SetElementValue("IgnoreFileInformation", IgnoreFileInfo.IsChecked == true);
        Job.SetElementValue("ExclusiveDownload", ExclusiveDownload.IsChecked == true);
        Job.SetElementValue("NumberOfRevisions", Revisions.Text.Trim());
        Job.SetElementValue(DownloadVersions.ModeName, RetentionMode.SelectedIndex switch { 1 => "All", 2 => "Count", _ => null });
        Job.SetElementValue(DownloadVersions.CountName, RetentionMode.SelectedIndex == 2 ? RetainedCount.Text.Trim() : null);
        Job.SetElementValue("VariableChangeIndicator", ChangeVariable.Text.Trim());
        Job.SetElementValue("HashType", ChecksumType.Text.Trim());
        Job.SetElementValue("HashVariable", ChecksumVariable.Text.Trim());
        Job.SetElementValue("VerifyChecksumUrl", VerifyChecksumUrl.IsChecked == true ? true : null);
        Job.SetElementValue("ChecksumUrl", ChecksumUrl.Text.Trim());
        Job.SetElementValue("HttpReferer", Referer.Text.Trim());
        Job.SetElementValue("UserAgent", UserAgent.Text.Trim());
        SaveScript("ExecutePreCommand", PreShell, PreScript);
        SaveScript("ExecuteCommand", PostShell, PostScript);
    }

    private void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != EditorTabs)
            return;
        var editingVariables = EditorTabs.SelectedItem == VariablesTab;
        ApplyVariablesButton.Visibility = editingVariables ? Visibility.Visible : Visibility.Collapsed;
        ApplyVariablesButton.IsDefault = editingVariables;
        ApplyJobButton.Visibility = editingVariables ? Visibility.Collapsed : Visibility.Visible;
        ApplyJobButton.IsDefault = !editingVariables;
        if (!editingVariables && restoreAfterVariables)
        {
            restoreAfterVariables = false;
            WindowState = WindowState.Normal;
        }
        if (e.Source == EditorTabs && EditorTabs.SelectedItem == AdvancedTab
            && XmlText is not null && Job is not null && XmlText.Text == originalXml)
        {
            UpdateFields();
            XmlText.Text = originalXml = Job.ToString();
        }
    }

    private bool TryLoadXml()
    {
        try
        {
            var edited = XElement.Parse(XmlText.Text);
            if (edited.Name != "ApplicationJob")
                throw new InvalidDataException("Expected a single ApplicationJob element.");
            Job = edited;
            LoadFields();
            return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException)
        {
            MessageBox.Show(this, error.Message, "Job XML", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void LoadXml(object sender, RoutedEventArgs e) => TryLoadXml();

    private void DiscardXml(object sender, RoutedEventArgs e)
    {
        UpdateFields();
        XmlText.Text = originalXml = Job.ToString();
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (EditorTabs.SelectedItem == VariablesTab)
        {
            FinishVariables(sender, e);
            return;
        }
        VariableName.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (XmlText.Text != originalXml)
        {
            EditorTabs.SelectedItem = AdvancedTab;
            MessageBox.Show(this, "Job XML has pending changes. Use Load XML changes to replace the form with the XML draft, or Discard XML changes to keep the form changes.",
                "Job XML", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!ValidateVariableNames())
            return;
        if (string.IsNullOrWhiteSpace(JobName.Text))
        {
            MessageBox.Show(this, "Enter a job name.", "Job editor");
            return;
        }

        if (!int.TryParse(Revisions.Text, out var revisionCount) || revisionCount < 0)
        {
            MessageBox.Show(this, "Enter a non-negative revision count.", "Job editor");
            return;
        }
        if (RetentionMode.SelectedIndex == 2 && (!int.TryParse(RetainedCount.Text, out var retained) || retained is < 1 or > 10000))
        {
            MessageBox.Show(this, "Enter a version retention count between 1 and 10,000.", "Job editor");
            return;
        }
        if (!ValidateDownloadSource())
            return;
        UpdateFields();
        UpdateRenamedVariableReferences();
        if (applyToWorkspace is null)
            DialogResult = true;
        else if (applyToWorkspace(Job))
            Close();
    }
}


