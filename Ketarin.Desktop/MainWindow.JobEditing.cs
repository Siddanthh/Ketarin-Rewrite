using System.IO;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private JobEditor CreateJobEditor(XElement job, XElement? workspace, IEnumerable<string> categories,
        Func<XElement?> getSnippets, Func<string, string, string, bool> saveSnippet, Action<XElement>? saveDefaults = null)
    {
        var editor = new JobEditor(job, workspace, canSaveDefaults: saveDefaults is not null, categories: categories)
        {
            MaximizeVariablesOnOpen = preferences.MaximizeVariableEditor,
            ShowAdvancedXml = preferences.ShowAdvancedJobXml,
            Owner = UiOwner, GetSnippets = getSnippets,
            SaveSnippet = saveSnippet, SaveDefaultsAction = saveDefaults,
            DeleteSnippet = (name, language) => workspace?.Document == backup && DeleteCommandSnippet(name, language),
        };
        editor.ConfigureViewPreferences(preferences, () => SavePreferences());
        DialogLayout.RememberSize(editor, "JobEditor");
        return editor;
    }

    private void ReturnJobEditorFocusOnClose(JobEditor editor)
    {
        var owner = UiOwner;
        editor.Closing += (_, args) =>
        {
            // Transfer activation while the modeless editor's HWND still exists.
            // Never show/restore an intentionally hidden or minimized owner, or
            // force activation after closing an editor in the background.
            if (!args.Cancel && editor.IsActive && owner.IsVisible
                && owner.WindowState != WindowState.Minimized && !owner.windowClosingAccepted
                && !owner.Dispatcher.HasShutdownStarted)
                owner.Activate();
        };
    }

    private void AddJob(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        var template = WorkspaceDefaults.Section(backup.Root, "JobDefaults")?.Element("ApplicationJob");
        var element = template is null ? new XElement("ApplicationJob", new XElement("Name", ""),
            new XElement("SourceType", "FixedUrl"), new XElement("Enabled", true)) : new XElement(template);
        element.SetAttributeValue("Guid", Guid.NewGuid());
        var editor = CreateJobEditor(element, backup.Root, KnownCategories(),
            () => WorkspaceDefaults.Section(backup.Root, "Snippets"), SaveCommandSnippet,
            saveDefaults: job =>
            {
                var defaults = new XElement("ApplicationJob", job.Elements().Where(field =>
                    field.Name.LocalName is "Name" or "Category" or "SourceType" or "FixedDownloadUrl" or GitHubReleaseSource.Setting
                    or GitHubReleaseSource.Kind or GitHubAdditionalSources.Artifacts or GitHubAdditionalSources.RawFile or GitHubAdditionalSources.Archive
                    or DotNetReleaseSource.Kind or SourceForgeSource.Kind
                    or ForgeReleaseSource.GitLab or ForgeReleaseSource.Forgejo
                    or "UserNotes" or "WebsiteUrl" or "Enabled" or "CheckForUpdatesOnly" or "TargetPath"
                    or "DeletePreviousFile" or "IgnoreFileInformation" or "UseETags" or "ExclusiveDownload" or "NumberOfRevisions"
                    or DownloadVersions.ModeName or DownloadVersions.CountName
                    or "VariableChangeIndicator" or "HashType" or "HashVariable" or "VerifyChecksumUrl" or "ChecksumUrl" or "HttpReferer" or "UserAgent"
                    or "Variables" or "SetupInstructions" or "ExecutePreCommand" or "ExecutePreCommandType"
                    or "ExecuteCommand" or "ExecuteCommandType"));
                if (ReplaceSettingsSection(backup.Root!, new XElement("JobDefaults", defaults)))
                    SetDirty();
            });
        if (editor.ShowDialog() == true)
        {
            backup.Root!.Add(editor.Job);
            SetDirty();
            RefreshJobs(editor.Job);
        }
    }

    private void EditJob(object sender, RoutedEventArgs e)
    {
        if (Selected is { } row)
            EditJobFor(row);
    }

    private void EditJobFor(JobRow row)
    {
        if (jobEditors.TryGetValue(row.Xml, out var active))
        {
            active.Activate();
            return;
        }
        var original = new XElement(row.Xml);
        var editor = CreateJobEditor(row.Xml, row.Xml.Parent, KnownCategories(),
            () => WorkspaceDefaults.Section(row.Xml.Parent, "Snippets"),
            (name, language, text) => row.Xml.Document == backup && SaveCommandSnippet(name, language, text));
        jobEditors.Add(row.Xml, editor);
        editor.Closed += (_, _) =>
        {
            jobEditors.Remove(row.Xml);
            ReleaseWhenIdle();
        };
        ReturnJobEditorFocusOnClose(editor);
        editor.ShowWorkspaceEditor(edited =>
        {
            if (row.Xml.Document != backup)
            {
                var id = (string?)row.Xml.Attribute("Guid");
                var replaced = Guid.TryParse(id, out var openedId)
                    && JobElements.Any(job => Guid.TryParse((string?)job.Attribute("Guid"), out var currentId) && currentId == openedId);
                editor.ShowApplyFeedback(replaced
                    ? "This job was replaced while the editor was open. Reopen it to edit the current version."
                    : "This job was removed while the editor was open.");
                return false;
            }
            var result = JobDraftMerge.Merge(original, row.Xml, edited);
            var before = new XElement(row.Xml);
            var viewState = CaptureEditedRowStates([row]);
            row.Xml.ReplaceAttributes(result.Attributes());
            row.Xml.ReplaceNodes(result.Nodes());
            SetDirty();
            if (operation is not null)
                AutoSaveDatabase();
            if (dirty && backupPath is not null && JobDatabase.IsDatabase(backupPath))
            {
                row.Xml.ReplaceAttributes(before.Attributes());
                row.Xml.ReplaceNodes(before.Nodes());
                MessageBox.Show(editor, "The database could not save this edit. The draft is still open.", "Ketarin");
                return false;
            }
            row.Xml.RemoveAnnotations<BatchDownload.JobEdit>();
            row.Xml.AddAnnotation(new BatchDownload.JobEdit());
            RefreshEditedRows(viewState);
            return true;
        });
    }

    private void JobDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin
            || ItemsControl.ContainerFromElement(Jobs, origin) is not DataGridRow { Item: JobRow row } container)
            return;
        if (!container.IsSelected)
        {
            Jobs.UnselectAll();
            Jobs.SelectedItem = row;
        }
        RunJobDoubleClick(row, Keyboard.Modifiers, sender, e);
    }

    private void RunJobDoubleClick(JobRow row, ModifierKeys modifiers, object sender, RoutedEventArgs e)
    {
        if (RunCustomJobGestureForRow(Key.None, modifiers, sender, e, row))
            return;
        if (modifiers == ModifierKeys.Control)
            OpenOutputFolderFor(row);
        else if (modifiers == ModifierKeys.Alt)
            OpenDownloadedFileFor(row);
        else if (preferences.OpenWebsiteOnDoubleClick && (string?)row.Xml.Element("WebsiteUrl") is { Length: > 0 } website)
            OpenJobLink(row, website);
        else
            EditJobFor(row);
    }

    private void DuplicateJob(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;

        var copy = JobTemplate.Duplicate(row.Xml);
        copy.SetAttributeValue("Guid", Guid.NewGuid());
        copy.SetElementValue("Name", row.Name + " (copy)");
        row.Xml.AddAfterSelf(copy);
        SetDirty();
        RefreshJobs(copy);
    }

    private void ToggleJob(object sender, RoutedEventArgs e)
    {
        if (Selected is { } row)
            SetJobEnabled([row], !row.Enabled);
    }

    private void RemoveJob(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Jobs.SelectedItems.Count == 0)
            return;
        var selection = Jobs.SelectedItems.Cast<JobRow>().ToArray();
        var recycle = new CheckBox { Content = "Also move downloaded files to the Recycle Bin", Margin = new Thickness(0, 12, 0, 8) };
        var remove = new Button { Content = "Delete", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(remove);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = $"Delete {selection.Length} selected job(s) from this workspace?" });
        panel.Children.Add(recycle);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = UiOwner, Title = "Delete jobs", Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        remove.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true)
            return;

        var selectedJobs = selection.Select(row => row.Xml).ToHashSet();
        var downloads = Array.Empty<string>();
        if (recycle.IsChecked == true && !TryAction(() => downloads = RecyclableDownloads(selectedJobs)))
            return;
        InstallLists.RemoveJobReferences(backup, selectedJobs);
        foreach (var row in selection)
            row.Xml.Remove();
        SetDirty();
        RemoveJobRows(selection);
        if (downloads.Length > 0 && (!dirty || backupPath is null))
            TryAction(() =>
            {
                var failures = new List<string>();
                foreach (var path in downloads)
                {
                    try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
                    catch (Exception error) when (IsExpected(error))
                    {
                        failures.Add($"{path}: {error.Message}");
                    }
                }
                if (failures.Count > 0)
                    throw new IOException("Some files could not be recycled." + Environment.NewLine + string.Join(Environment.NewLine, failures));
            });
    }

    private string[] RecyclableDownloads(HashSet<XElement> removed)
    {
        static IEnumerable<string> ExistingPaths(IEnumerable<XElement> jobs) =>
            jobs.Select(job => BackupFile.PreviousPath(job)).Where(File.Exists).Select(path => Path.GetFullPath(path!));
        static IEnumerable<string> ProtectedPaths(IEnumerable<XElement> jobs) =>
            ExistingPaths(jobs).Concat(jobs.SelectMany(job => DownloadVersions.Available(job).Select(file => file.Path)));

        var comparer = StringComparer.OrdinalIgnoreCase;
        var protectedPaths = ProtectedPaths(JobElements.Where(job => !removed.Contains(job))).ToHashSet(comparer);
        foreach (var profile in profilePaths.Append(backupPath).OfType<string>().Distinct(comparer))
        {
            protectedPaths.Add(Path.GetFullPath(profile));
            if (File.Exists(profile) && !comparer.Equals(profile, backupPath))
                protectedPaths.UnionWith(ProtectedPaths(BackupFile.Open(profile).Root!.Elements("ApplicationJob")));
        }
        return ExistingPaths(removed).Distinct(comparer).Where(path => !protectedPaths.Contains(path)
            && !Path.GetExtension(path).Equals(".db", StringComparison.OrdinalIgnoreCase)
            && new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed
            && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)).ToArray();
    }

    private AuditResults? auditResults;

    private void AuditBackup(object sender, RoutedEventArgs e)
    {
        ActivityPanel.IsExpanded = true;
        var assembly = typeof(BackupAudit).Assembly;
        var version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?
            .InformationalVersion.Split('+')[0] ?? assembly.GetName().Version?.ToString();
        WriteLog($"Audit (Ketarin Rewrite {version}).");
        // Use the same full-profile sort order as Check All and Update All.
        // JobsInSortOrder uses the unfiltered source, so hidden jobs are audited too.
        var jobs = Jobs.ItemsSource is ListCollectionView
            ? JobsInSortOrder().Select(row => row.Xml).ToArray()
            : JobElements.OrderBy(job => (string?)job.Element("Name"), StringComparer.CurrentCultureIgnoreCase).ToArray();
        var results = new List<AuditFinding>();
        BackupAudit.Run(jobs, WriteLog, RunDownloadHooks, results.Add);
        auditResults?.Close();
        if (results.Count == 0) return;
        auditResults = new AuditResults(results, finding =>
        {
            var row = JobsInSortOrder().FirstOrDefault(candidate => candidate.Xml == finding.Job);
            if (row == null || row.Xml.Document != backup)
            {
                MessageBox.Show(auditResults!, "The job is no longer available. Run Audit workspace again.", "Audit workspace");
                return;
            }
            var alreadyOpen = jobEditors.ContainsKey(row.Xml);
            EditJobFor(row);
            if (!alreadyOpen && jobEditors.TryGetValue(row.Xml, out var editor))
                editor.NavigateAudit(finding.Field);
        }) { Owner = UiOwner };
        auditResults.Closed += (_, _) => auditResults = null;
        auditResults.Show();
    }
}
