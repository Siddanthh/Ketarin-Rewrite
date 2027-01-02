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
    private static bool IsLegacyProfile(string path)
    {
        if (!JobDatabase.IsDatabase(path)) return false;
        try { return JobDatabase.DetectFormat(path) == JobDatabase.WorkspaceFormat.Legacy; }
        catch (Exception error) when (IsExpected(error)) { return false; }
    }

    private static bool IsDiscoverableProfile(string path)
    {
        try { return JobDatabase.DetectFormat(path) == JobDatabase.WorkspaceFormat.Rewrite; }
        catch (Exception error) when (IsExpected(error)) { return false; }
    }

    private void AddProfiles(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        var picker = new OpenFileDialog { Filter = "Ketarin databases and XML backups (*.db;*.xml)|*.db;*.xml", Multiselect = true,
            CheckFileExists = true, InitialDirectory = App.GetDatabaseDirectory() };
        if (picker.ShowDialog(UiOwner) != true)
            return;
        AddProfileFiles(picker.FileNames, PickImportedProfileDestination);
    }

    private string? PickImportedProfileDestination(string path) =>
        PickProfileDestination(Path.GetFileNameWithoutExtension(path) + (JobDatabase.IsDatabase(path) ? "-migrated.db" : ".db"));

    private void AddProfileFiles(IEnumerable<string> paths, Func<string, string?> pickDestination)
    {
        foreach (var path in paths)
        {
            TryAction(() =>
            {
                if (JobDatabase.IsDatabase(path))
                {
                    if (JobDatabase.DetectFormat(path) == JobDatabase.WorkspaceFormat.Rewrite)
                    {
                        // Validate the payload, not just the extension or schema, before registering.
                        var document = JobDatabase.Open(path);
                        RegisterImportedProfile(document, Path.GetFullPath(path));
                        return;
                    }
                    if (pickDestination(path) is { } destination)
                    {
                        var imported = JobDatabase.ImportLegacyWorkspace(path);
                        RegisterImportedProfile(imported, SaveNewProfile(imported, path, destination));
                    }
                }
                else if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                    && pickDestination(path) is { } destination)
                {
                    using var input = File.OpenRead(path);
                    var document = BackupFile.ReadXml(input);
                    if (FillTemplate(document, KnownCategories().ToArray()))
                        RegisterImportedProfile(document, SaveNewProfile(document, path, destination));
                }
            });
        }
        SavePreferences();
        RefreshProfiles();
    }

    private static bool HasAutomaticHooks(XContainer document) => document.Descendants().Any(element =>
        element.Name.LocalName is "ExecutePreCommand" or "ExecuteCommand" or "ExecuteBatchCommand" or "ExecuteFailureCommand"
        && !string.IsNullOrWhiteSpace(element.Value));

    private void RegisterImportedProfile(XDocument document, string path)
    {
        preferences.HiddenProfiles = preferences.HiddenProfiles.Except([path], StringComparer.OrdinalIgnoreCase).ToArray();
        preferences.ProfileCounts[path] = document.Root!.Elements("ApplicationJob").Count();
        if (profilePaths.Add(path) && HasAutomaticHooks(document))
            ReviewImportedHooks(path);
    }

    private void ReviewImportedHooks(string path)
    {
        var previouslyEnabled = preferences.HookOverride(path) ?? preferences.GlobalRunDownloadHooks;
        preferences.SetHookOverride(path, false);
        WriteLog("Imported commands: automatic script hooks are disabled for " + Path.GetFileNameWithoutExtension(path) + ". Review profile Commands before enabling them.");
        if (previouslyEnabled)
            MessageBox.Show(UiOwner, "Imported commands were detected. Automatic script hooks are disabled for this profile until you review and enable them in Profile settings > Commands.", "Imported scripts", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SetFileLabel()
    {
        FileLabel.Text = JobsView.Visibility == Visibility.Visible
            ? (backupPath is null ? "Untitled workspace" : Path.GetFileNameWithoutExtension(backupPath)) + (dirty ? " *" : "")
            : "Ketarin";
        FileLabel.ToolTip = JobsView.Visibility == Visibility.Visible ? backupPath : null;
    }

    private void SetDirty()
    {
        dirty = true;
        SetFileLabel();
        if (operation is null)
            AutoSaveDatabase();
    }

    private void AutoSaveDatabase()
    {
        // All live job/document mutations and snapshot saves occur on the UI
        // dispatcher. SQLite additionally serializes writes and checks its loaded snapshot.
        Dispatcher.VerifyAccess();
        if (!dirty || backupPath is null || !JobDatabase.IsDatabase(backupPath))
            return;
        try
        {
            BackupFile.Save(backup, backupPath, WriteLog);
            dirty = false;
            SetFileLabel();
        }
        catch (Exception error) when (IsExpected(error))
        {
            WriteLog($"Database autosave failed: {error.Message}");
            Status.Text = "Database autosave failed. Your changes are pending.";
        }
    }

    private void SaveOperationCheckpoint()
    {
        if (operationChanges.Checkpoint(backup))
            SetDirty();
        // Still retry a pending failed autosave even without further XML changes.
        if (operation is not null)
            AutoSaveDatabase();
    }

    private bool CanReplace()
    {
        if (operation is not null)
            return false;
        if (jobEditors.Count > 0)
        {
            MessageBox.Show(UiOwner, "Close the open job editors before leaving this workspace.", "Ketarin");
            jobEditors.Values.First().Activate();
            return false;
        }
        AutoSaveDatabase();
        if (!dirty)
            return true;

        var answer = MessageBox.Show(UiOwner, $"Save your changes to {backupPath ?? "this backup"}?", "Ketarin",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && Save());
    }

    private void NewBackup(object sender, RoutedEventArgs e)
    {
        if (!CanReplace())
            return;

        var picker = new SaveFileDialog { Filter = "Ketarin database (*.db)|*.db", DefaultExt = ".db",
            InitialDirectory = App.GetDatabaseDirectory(), OverwritePrompt = false };
        if (picker.ShowDialog(UiOwner) != true)
            return;
        TryAction(() =>
        {
            if (File.Exists(picker.FileName))
                throw new IOException("Choose a new database filename.");
            BackupFile.Save(new XDocument(new XElement("Jobs")), picker.FileName, WriteLog);
            LoadBackup(picker.FileName);
        });
    }

    internal void LoadBackup(string path)
    {
        if (operation is not null)
            return;
        TryAction(() =>
        {
            if (dashboardWorkers.TryGetValue(Path.GetFullPath(path), out var session))
            {
                DisplayProfileSession(session);
                return;
            }
            if (dashboardHost is not null && !string.Equals(backupPath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Return to Profiles to open a different workspace.");
            var document = OpenSessionDocument(path);
            var filledTemplate = document.Descendants("placeholder").Any();
            if (!FillTemplate(document, KnownCategories().ToArray()))
                return;

            var nextPath = filledTemplate ? null : Path.GetFullPath(path);
            SaveProfileResults();
            SwitchProfileActivity(nextPath);
            backup = document;
            WorkspaceDefaults.Attach(backup, GlobalSettings());
            deletedInstallList = null;
            backupPath = nextPath;
            AttachWorkspaceProxy(backup, backupPath);
            if (backupPath is not null)
                RegisterImportedProfile(document, backupPath);
            SavePreferences();
            RefreshProfiles();
            dirty = filledTemplate;
            HideFind();
            RefreshJobs();
            RestoreProfileResults();
            ShowJobView();
            Status.Text = $"Opened {JobElements.Length} jobs";
            UiOwner.TrimProfileSessions();
        });
    }

    private void ReloadBackup(object sender, RoutedEventArgs e)
    {
        if (backupPath is not null && CanReplace())
            LoadBackup(backupPath);
    }

    private string[] DroppedFiles(DragEventArgs e)
    {
        if (operation is not null || (e.AllowedEffects & DragDropEffects.Copy) == 0
            || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        var droppingProfiles = !JobsView.IsVisible;
        return paths.Where(path => JobDatabase.IsDatabase(path) == droppingProfiles && File.Exists(path)).ToArray();
    }

    private void BackupDragOver(object sender, DragEventArgs e)
    {
        if (displayedSession is { } session) { session.BackupDragOver(sender, e); return; }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        e.Effects = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void BackupDrop(object sender, DragEventArgs e)
    {
        if (displayedSession is { } session) { session.BackupDrop(sender, e); return; }
        var paths = DroppedFiles(e);
        if (paths.Length == 0)
            return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        if (JobsView.IsVisible)
            ImportJobFiles(paths);
        else
            AddProfileFiles(paths, PickImportedProfileDestination);
    }

    private void MigrateLegacyDatabase(object sender, RoutedEventArgs e)
    {
        if (!CanReplace())
            return;
        var source = new OpenFileDialog { Filter = "Legacy Ketarin database (*.db)|*.db", CheckFileExists = true };
        if (source.ShowDialog(UiOwner) != true)
            return;
        if (PickProfileDestination(Path.GetFileNameWithoutExtension(source.FileName) + "-migrated.db") is { } destination)
            TryAction(() => MigrateLegacyProfile(source.FileName, destination));
    }

    private string? PickProfileDestination(string fileName)
    {
        var picker = new SaveFileDialog { Filter = "Ketarin database (*.db)|*.db", DefaultExt = ".db",
            FileName = fileName, InitialDirectory = App.GetDatabaseDirectory(), OverwritePrompt = false };
        return picker.ShowDialog(UiOwner) == true ? picker.FileName : null;
    }

    private static string SaveNewProfile(XDocument document, string source, string destination)
    {
        var output = BackupFile.ValidateOutput(destination, source);
        if (!JobDatabase.IsDatabase(output))
            throw new InvalidDataException("Choose a database filename ending in .db.");
        JobDatabase.Create(document, output);
        return output;
    }

    private void MigrateLegacyProfile(string source, string destination)
    {
        var imported = JobDatabase.ImportLegacyWorkspace(source);
        var output = SaveNewProfile(imported, source, destination);
        if (HasAutomaticHooks(imported)) { ReviewImportedHooks(output); SavePreferences(); }
        LoadBackup(output);
        if (string.Equals(backupPath, output, StringComparison.OrdinalIgnoreCase)
            && imported.Root?.Element("DesktopView") is { } desktopView)
            ApplyPortableDesktopView(desktopView);
    }

    private void ImportLegacyGlobals(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        var picker = new OpenFileDialog { Filter = "Legacy Ketarin databases (*.db)|*.db",
            Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(UiOwner) != true)
            return;
        TryAction(() =>
        {
            var count = JobDatabase.ImportLegacyGlobals(picker.FileNames, WriteLog);
            SharedVariables.Attach(backup, SharedVariables.Read());
            Status.Text = $"Imported {count} shared variable(s)";
        });
    }

    private bool Save()
    {
        Dispatcher.VerifyAccess();
        if (operation is not null)
            return false;

        var path = backupPath;
        if (path is null)
        {
            var dialog = new SaveFileDialog { Filter = WorkspaceFilter, DefaultExt = ".db", InitialDirectory = Path.GetDirectoryName(path) ?? App.GetDatabaseDirectory(), FileName = path is null ? "jobs.db" : Path.GetFileNameWithoutExtension(path) };
            if (dialog.ShowDialog(UiOwner) != true)
                return false;
            path = dialog.FileName;
        }

        return TryAction(() =>
        {
            var savedPath = Path.GetFullPath(path);
            if ((UiOwner.dashboardWorkers.TryGetValue(savedPath, out var other) && !ReferenceEquals(other, this))
                || (dashboardHost is not null && string.Equals(UiOwner.backupPath, savedPath, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("This profile is already open in another session.");
            if (!JobDatabase.IsDatabase(savedPath) && string.Equals(backupPath, savedPath, StringComparison.OrdinalIgnoreCase)
                && XmlProfileSnapshot.HasSnapshot(backup) && !XmlProfileSnapshot.Matches(backup, savedPath))
                throw new IOException("The XML profile changed on disk. Export your pending jobs before discarding the changes.");
            BackupFile.Save(backup, path, WriteLog);
            if (!JobDatabase.IsDatabase(savedPath))
                XmlProfileSnapshot.RememberSaved(backup, savedPath);
            if (backupPath is not null)
                SwitchProfileActivity(savedPath);
            if (backupPath is null && HasAutomaticHooks(backup))
                ReviewImportedHooks(savedPath);
            backupPath = savedPath;
            preferences.ProfileCounts[backupPath] = JobElements.Length;
            profilePaths.Add(backupPath);
            SavePreferences();
            RefreshProfiles();
            dirty = false;
            SetFileLabel();
            Status.Text = "Backup saved";
        });
    }
}
