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
    private void EditSharedVariables(object sender, RoutedEventArgs e) =>
        OpenSettingsCore(global: true, showVariables: true);

    private void EditProfileVariables(object sender, RoutedEventArgs e)
    {
        if (operation is not null || backup.Root is not { } root) return;
        var draftDocument = new XDocument(backup);
        SharedVariables.Attach(draftDocument, SharedVariables.Read());
        WorkspaceDefaults.Attach(draftDocument, GlobalSettings());
        AttachWorkspaceProxy(draftDocument, backupPath);
        var draft = draftDocument.Root!;
        var job = new XElement("ApplicationJob", new XElement("Name", "Profile variables"),
            new XElement("Variables", SharedVariables.ReadProfile(draft).Elements()));
        var editor = new JobEditor(job, draft);
        editor.ConfigureViewPreferences(preferences, () => SavePreferences());
        var collectScopes = editor.ConfigureProfileScopes(draft);
        var apply = new Button { Content = "Apply", IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(apply); actions.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        var dialog = new Window { Owner = UiOwner, Title = "Profile variables", Width = 1000, Height = 680,
            MinWidth = 480, MinHeight = 390, Content = panel, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogLayout.RememberSize(dialog, "ProfileVariables");
        if (preferences.MaximizeVariableEditor) dialog.WindowState = WindowState.Maximized;
        panel.Children.Add(editor.MountVariables(dialog));
        ContextNavigation.Attach(dialog, (direction, origin) => editor.TryNavigateVariables(direction, origin, standalone: true));
        apply.Click += (_, _) => TryAction(() =>
        {
            if (!collectScopes()) return;
            var changed = false;
            foreach (var name in new[] { "ProfileVariables", "CategoryVariables", "GlobalVariables" })
            {
                if (XNode.DeepEquals(root.Element(name), draft.Element(name))) continue;
                root.Element(name)?.Remove();
                if (draft.Element(name) is { } section) root.Add(new XElement(section));
                changed = true;
            }
            if (changed)
            {
                SetDirty();
                RefreshJobs(Selected?.Xml);
            }
            dialog.DialogResult = true;
        });
        editingSettings = true;
        try { dialog.ShowDialog(); } finally { editingSettings = false; }
    }

    private static readonly string[] WorkspaceSettingSections =
        ["GlobalVariables", "GlobalHooks", "CustomColumns", "Snippets", "DownloadSettings", "JobDefaults"];

    private bool ImportWorkspaceSettingsFrom(Window owner, bool global)
    {
        if (operation is not null)
            return false;
        var picker = new OpenFileDialog { Filter = XmlFilter, CheckFileExists = true };
        if (picker.ShowDialog(owner) != true)
            return false;
        return TryAction(() =>
        {
            var destination = global ? new XDocument(new XElement("Jobs", GlobalSettings().Elements())) : backup;
            var previousHooks = destination.Root!.Element("GlobalHooks") is { } previous ? new XElement(previous) : null;
            var skipped = WorkspaceSettingsFile.Import(destination, picker.FileName, out var desktopView);
            var incomingHooks = destination.Root!.Element("GlobalHooks");
            if (incomingHooks is not null && !XNode.DeepEquals(previousHooks, incomingHooks) && HasAutomaticHooks(incomingHooks))
            {
                if (global)
                {
                    preferences.GlobalRunDownloadHooks = false;
                    foreach (var path in profilePaths.Concat(preferences.HookWorkspaces).Concat(preferences.ProfileHookOverrides.Keys)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => preferences.HookOverride(path) == true).ToArray())
                        preferences.SetHookOverride(path, false);
                    MessageBox.Show(owner, "Imported global commands were detected. Global script hooks are now disabled. Review commands and any explicit profile permissions before updating.", "Imported scripts", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else if (backupPath is not null) { ReviewImportedHooks(backupPath); SavePreferences(); }
            }
            if (global)
            {
                preferences.GlobalWorkspaceSettings = new XElement("WorkspaceSettings", destination.Root!.Elements()
                    .Where(section => WorkspaceSettingSections.Contains(section.Name.LocalName))).ToString(SaveOptions.DisableFormatting);
                SavePreferences();
            }
            else
            {
                if (!WorkspaceDefaults.UsesIndividualOverrides(backup.Root!)) WorkspaceDefaults.SetCustomized(backup.Root!, true);
                SetDirty();
            }
            SharedVariables.Attach(backup, SharedVariables.Read());
            WorkspaceDefaults.Attach(backup, GlobalSettings());
            if (global) MarkOtherContextsChanged();
            RefreshJobs(Selected?.Xml);
            if (desktopView is not null)
                ApplyPortableDesktopView(desktopView);
            Status.Text = skipped == 0 ? "Workspace settings imported"
                : $"Workspace settings imported. Skipped {skipped} missing install-list job(s).";
        });
    }

    private void ExportWorkspaceSettingsFrom(Window owner, bool global)
    {
        var snapshot = global ? new XDocument(new XElement("Jobs", GlobalSettings().Elements())) : new XDocument(backup);
        if (!global)
            foreach (var name in WorkspaceSettingSections)
            {
                snapshot.Root!.Element(name)?.Remove();
                if (WorkspaceDefaults.Section(backup.Root, name) is { } effective)
                    snapshot.Root.Add(new XElement(effective));
            }
        var path = backupPath;
        var picker = new SaveFileDialog { Filter = XmlFilter, DefaultExt = ".xml", FileName = "ketarin-settings.xml" };
        if (picker.ShowDialog(owner) == true)
            TryAction(() => WorkspaceSettingsFile.Export(snapshot, BackupFile.ValidateOutput(picker.FileName, path),
                SharedVariables.Read(), CapturePortableDesktopView()));
    }
}

