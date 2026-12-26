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
    private void ExportAll(object sender, RoutedEventArgs e) => ExportJobs(JobElements, "jobs.xml");

    private void ExportSelected(object sender, RoutedEventArgs e) =>
        ExportJobs(SelectedJobsInSortOrder().Select(row => row.Xml), "selected-jobs.xml");

    private void ExportTemplate(object sender, RoutedEventArgs e) =>
        ExportJobs(SelectedJobsInSortOrder().Select(row => row.Xml), "application-template.xml", template: true);

    private void ExportJobs(IEnumerable<XElement> jobs, string fileName, bool template = false)
    {
        var selection = jobs.Select(job => new XElement(job)).ToArray();
        if (selection.Length == 0)
            return;
        var path = backupPath;
        var document = template ? JobTemplate.Export(selection) : new XDocument(new XElement("Jobs", backup.Root!.Elements()
            .Where(element => element.Name.LocalName is "GlobalVariables" or "ProfileVariables" or "CategoryVariables" or "GlobalHooks")
            .Select(element => new XElement(element)), selection));
        var dialog = new SaveFileDialog { Filter = XmlFilter, DefaultExt = ".xml", FileName = fileName };
        if (dialog.ShowDialog(UiOwner) != true)
            return;
        TryAction(() =>
        {
            var output = BackupFile.ValidateOutput(dialog.FileName, path);
            BackupFile.Save(document, output, WriteLog);
            Status.Text = template ? $"Exported template for {selection.Length} jobs" : $"Exported {selection.Length} jobs";
        });
    }
    private void RefreshPrototype(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;
        var picker = new OpenFileDialog { Filter = XmlFilter, CheckFileExists = true };
        if (picker.ShowDialog(UiOwner) != true)
            return;
        TryAction(() =>
        {
            var replacement = new XElement(row.Xml);
            JobTemplate.Refresh(replacement, BackupFile.Open(picker.FileName));
            if (backupPath is not null && !XNode.DeepEquals(row.Xml, replacement) && HasAutomaticHooks(replacement))
            {
                ReviewImportedHooks(backupPath);
                SavePreferences();
            }
            row.Xml.ReplaceAttributes(replacement.Attributes());
            row.Xml.ReplaceNodes(replacement.Nodes());
            SetDirty();
            RefreshJobs(row.Xml);
            Status.Text = "Job refreshed from its template";
        });
    }

    private void ImportPad(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        var picker = new OpenFileDialog { Filter = XmlFilter, CheckFileExists = true };
        if (picker.ShowDialog(UiOwner) != true)
            return;
        TryAction(() =>
        {
            var job = PadImport.Read(picker.FileName);
            var editor = CreateJobEditor(job, backup.Root, KnownCategories(),
                () => WorkspaceDefaults.Section(backup.Root, "Snippets"), SaveCommandSnippet);
            if (editor.ShowDialog() != true)
                return;
            backup.Root!.Add(editor.Job);
            RefreshJobs(editor.Job);
            SetDirty();
        });
    }

    private void ImportJobs(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;

        var dialog = new OpenFileDialog { Filter = "Ketarin XML and PAD (*.xml;*.pad)|*.xml;*.pad|All files (*.*)|*.*",
            CheckFileExists = true, Multiselect = true };
        if (dialog.ShowDialog(UiOwner) != true)
            return;
        ImportJobFiles(dialog.FileNames);
    }

    private void ImportJobFiles(IEnumerable<string> paths) => TryAction(() => ImportJobFilesCore(paths));

    private void ImportJobFilesCore(IEnumerable<string> paths)
    {
        var originals = JobElements;
        var staged = new XElement("Jobs", originals.Select(job => new XElement(job)));
        var jobsById = new Dictionary<Guid, XElement>();
        foreach (var job in staged.Elements())
            if (Guid.TryParse((string?)job.Attribute("Guid"), out var id) && id != Guid.Empty)
                jobsById.TryAdd(id, job);
        var categories = KnownCategories().ToArray();
        var added = 0;
        var updated = 0;
        var refreshed = new HashSet<XElement>();
        foreach (var path in paths)
        {
            XDocument document;
            using (var input = File.OpenRead(path))
                document = BackupFile.LoadXmlDocument(input);
            if (document.Root?.Name != "Jobs" && document.Root?.Name != "ApplicationJob"
                && PadImport.TryRead(document) is { } pad)
            {
                var editor = CreateJobEditor(pad, backup.Root, categories,
                    () => WorkspaceDefaults.Section(backup.Root, "Snippets"), SaveCommandSnippet);
                if (editor.ShowDialog() != true)
                    return;
                StageImport(editor.Job, asCopy: false);
                continue;
            }
            document = BackupFile.ReadXml(document);
            var decision = StageTemplateRefresh(document, staged.Elements(), Path.GetFileName(path), out var replacements);
            if (decision == MessageBoxResult.Cancel)
                return;
            if (decision == MessageBoxResult.Yes)
            {
                foreach (var (job, replacement) in replacements)
                {
                    job.ReplaceNodes(replacement.Nodes());
                    refreshed.Add(job);
                }
                continue;
            }
            if (!FillTemplate(document, categories))
                return;
            foreach (var job in document.Root!.Elements("ApplicationJob"))
                StageImport(job, asCopy: decision == MessageBoxResult.No);
        }

        var stagedJobs = staged.Elements().ToArray();
        if (backupPath is not null && stagedJobs.Where((job, index) => index >= originals.Length || !XNode.DeepEquals(job, originals[index])).Any(HasAutomaticHooks))
        {
            ReviewImportedHooks(backupPath);
            SavePreferences();
        }
        for (var index = 0; index < originals.Length; index++)
            if (!XNode.DeepEquals(originals[index], stagedJobs[index]))
                originals[index].ReplaceWith(stagedJobs[index]);
        backup.Root!.Add(stagedJobs.Skip(originals.Length));
        if (added > 0 || updated > 0 || refreshed.Count > 0)
        {
            RefreshJobs();
            Status.Text = $"Imported {added}, updated {updated}, refreshed {refreshed.Count}";
            SetDirty();
        }
        else
            Status.Text = "No jobs imported.";

        void StageImport(XElement job, bool asCopy)
        {
            var copy = new XElement(job);
            if (asCopy || !Guid.TryParse((string?)copy.Attribute("Guid"), out var id) || id == Guid.Empty)
                id = Guid.NewGuid();
            copy.SetAttributeValue("Guid", id);
            if (jobsById.TryGetValue(id, out var existing))
            {
                if (bool.TryParse((string?)existing.Element("CanBeShared"), out var canBeShared) && !canBeShared)
                    copy.SetElementValue("CanBeShared", false);
                existing.ReplaceAttributes(copy.Attributes());
                existing.ReplaceNodes(copy.Nodes());
                updated++;
            }
            else
            {
                staged.Add(copy);
                jobsById[id] = copy;
                added++;
            }
        }
    }

    private MessageBoxResult StageTemplateRefresh(XDocument document, IEnumerable<XElement> jobs, string source,
        out Dictionary<XElement, XElement> pending)
    {
        pending = [];
        var matching = jobs.Where(job => JobTemplate.CanRefresh(job, document)).ToArray();
        if (matching.Length == 0)
            return MessageBoxResult.None;
        var decision = ConfirmTemplateRefresh(matching.Length, source);
        if (decision == MessageBoxResult.Yes)
        {
            foreach (var job in matching)
            {
                var updated = new XElement(job);
                JobTemplate.Refresh(updated, document);
                pending[job] = updated;
            }
        }
        return decision;
    }

    private MessageBoxResult ConfirmTemplateRefresh(int count, string source)
    {
        var message = new TextBlock
        {
            Text = $"This template can refresh {count} linked job(s).\nSource: {source}",
            TextWrapping = TextWrapping.Wrap,
        };
        var refresh = new Button { Content = "Refresh linked jobs" };
        var import = new Button { Content = "Import copies" };
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(refresh);
        buttons.Children.Add(import);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(message);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = UiOwner, Title = "Refresh template jobs", Content = panel, Width = 440,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        var result = MessageBoxResult.Cancel;
        refresh.Click += (_, _) => { result = MessageBoxResult.Yes; dialog.DialogResult = true; };
        import.Click += (_, _) => { result = MessageBoxResult.No; dialog.DialogResult = true; };
        dialog.ShowDialog();
        return result;
    }

    private void CopyJobs(object sender, RoutedEventArgs e)
    {
        var jobs = SelectedJobsInSortOrder().Select(row => new XElement(row.Xml)).ToArray();
        if (jobs.Length > 0)
            TryAction(() => Clipboard.SetText(new XElement("Jobs", jobs).ToString()));
    }

    private void PasteJobs(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        TryAction(() => PasteJobText(Clipboard.GetText()));
    }

    private void PasteJobText(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            PasteJobDefinitions(BackupFile.ReadXml(text));
    }

    private void PasteJobDefinitions(XDocument document)
    {
        if (document.Descendants("placeholder").Any())
        {
            var decision = StageTemplateRefresh(document, JobElements, "Clipboard", out var pending);
            if (decision == MessageBoxResult.Cancel)
                return;
            if (decision == MessageBoxResult.Yes)
            {
                var selectedDefinition = Selected?.Xml;
                foreach (var pair in pending)
                    pair.Key.ReplaceWith(pair.Value);
                SetDirty();
                RefreshJobs(selectedDefinition is null ? null : pending.GetValueOrDefault(selectedDefinition, selectedDefinition));
                Status.Text = $"Refreshed {pending.Count} job(s) from the clipboard";
                return;
            }
        }
        if (!FillTemplate(document, KnownCategories().ToArray()))
            return;
        var jobs = document.Root!.Elements("ApplicationJob").ToArray();
        if (jobs.Length == 0)
            return;
        XElement? lastPasted = null;
        foreach (var job in jobs)
        {
            var copy = new XElement(job);
            copy.SetAttributeValue("Guid", Guid.NewGuid());
            copy.SetElementValue("CanBeShared", true);
            copy.Element("PreviousLocation")?.Remove();
            copy.Element("PreviousRelativeLocation")?.Remove();
            copy.Attribute(DownloadVersions.RollbackAttribute)?.Remove();
            copy.Elements().Where(element => element.Name.LocalName is DownloadVersions.HistoryName or "DownloadedVersion" or "PriorDownloadVersion" or "PriorDownloadFile").Remove();
            backup.Root!.Add(copy);
            lastPasted = copy;
        }
        SetDirty();
        RefreshJobs(lastPasted);
        if (Selected is { } selected && ReferenceEquals(selected.Xml, lastPasted))
            Jobs.ScrollIntoView(selected);
        Status.Text = $"Pasted {jobs.Length} job(s)";
    }
}
