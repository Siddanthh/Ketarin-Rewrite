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
    private void ConfirmPrerequisites(SetupResults setup, IEnumerable<Guid> ids, Action<string> log)
    {
        foreach (var id in ids)
        {
            setup.Successful.Add(id);
            var job = JobElements.FirstOrDefault(job => JobDependencies.Id(job) == id);
            log($"{(job is null ? id.ToString() : JobDependencies.Name(job))}: Prerequisite confirmed already installed for this batch.");
        }
    }

    private sealed class SetupResults
    {
        public HashSet<Guid> Successful { get; } = [];
        public int Installed { get; set; }
        public int Missing { get; set; }
        public int Failed { get; set; }

        public string Summary(int updateFailures)
        {
            var missing = Missing > 0 ? $" Missing packages: {Missing}." : "";
            return $"Installed {Installed} package(s).{missing} Failures: {updateFailures + Failed}.";
        }
    }

    private void ReportMissingInstructions(JobRow row, Action<string>? log = null)
    {
        row.Report("No setup instructions");
        (log ?? WriteLog)($"{row.Name}: No setup instructions.");
    }

    private async Task InstallPackageAsync(JobRow row, SetupResults setup, CancellationToken token,
        InstallProgress? progress, bool usingSavedAfterFailure = false, IReadOnlyList<SetupStep>? preparedPlan = null)
    {
        token.ThrowIfCancellationRequested();
        Action<string> log = progress is null ? WriteLog : message => progress.WriteJobLog(row, message);
        progress?.Start("Installing", row);
        try
        {
            if (JobDependencies.Unsatisfied(row.Xml, setup.Successful) is { } blocked)
                throw new InvalidDataException(blocked);
            if ((preparedPlan ?? await BuildInstallerAsync(row, token, log)) is not { } plan)
            {
                setup.Missing++;
                progress?.Finish(row, "Setup package missing");
                return;
            }
            if (usingSavedAfterFailure)
                log($"{row.Name}: Update failed. Installing the previously saved package.");
            await ExecuteInstallerAsync(row, plan, token, progress);
            setup.Installed++;
            progress?.Finish(row, "Installed successfully");
            if (JobDependencies.Id(row.Xml) is { } id) setup.Successful.Add(id);
        }
        catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
        {
            setup.Failed++;
            row.Report("Setup failed");
            RecordOperationError(row.Xml, error.Message);
            var message = $"{row.Name}: {error.Message}";
            if (progress is null) log(message); else progress.WriteFailure(row, message);
        }
    }

    private async Task<IReadOnlyList<SetupStep>?> BuildInstallerAsync(JobRow row, CancellationToken token, Action<string>? log = null, string? selectedPackage = null)
    {
        log ??= WriteLog;
        var package = selectedPackage ?? DownloadVersions.Available(row.Xml).FirstOrDefault()?.Path ?? BackupFile.PreviousPath(row.Xml);
        if (!File.Exists(package))
        {
            row.Report("Setup package missing");
            log(string.IsNullOrWhiteSpace(package)
                ? $"{row.Name}: No downloaded setup package is recorded."
                : $"{row.Name}: Setup package missing at {package}");
            return null;
        }
        var plan = await SetupPlan.BuildAsync(row.Xml, package, token, log, resolveAtExecution: true);
        log(row.Name);
        foreach (var step in plan)
            log(step.Description);
        return plan;
    }

    private async Task ExecuteInstallerAsync(JobRow row, IReadOnlyList<SetupStep> plan, CancellationToken token,
        InstallProgress? progress = null)
    {
        await SetupPlan.ExecuteAsync(plan, token, WriteLog,
            beginStep: progress is null ? null : summary => progress.BeginStep(row, summary));
        SaveOperationCheckpoint();
        row.Report("Setup complete");
    }

    private async Task<string> InstallRowsAsync(IEnumerable<JobRow> rows, CancellationToken token, bool confirmed = false)
    {
        var selection = rows.ToArray();
        Dictionary<JobRow, string?>? choices = null;
        HashSet<Guid> confirmedDependencies = [];
        if (selection.Any(row => DownloadVersions.Available(row.Xml).Length > 1 || JobDependencies.Read(row.Xml).Length > 0))
        {
            var chosen = ChooseInstallVersions(selection);
            if (chosen is null) return "Installation canceled.";
            choices = chosen.Packages;
            confirmedDependencies = chosen.ConfirmedDependencies;
            selection = selection.Where(choices.ContainsKey).ToArray();
            confirmed = true;
        }
        selection = JobDependencies.Order(selection, row => row.Xml);
        var plans = new List<(JobRow Row, IReadOnlyList<SetupStep> Steps)>();
        var failed = 0;
        var missing = 0;
        foreach (var row in selection)
        {
            token.ThrowIfCancellationRequested();
            if (!SetupPlan.HasEnabled(row.Xml))
            {
                ReportMissingInstructions(row);
                continue;
            }
            try
            {
                if (await BuildInstallerAsync(row, token, selectedPackage: choices?.GetValueOrDefault(row)) is not { } plan)
                {
                    missing++;
                    continue;
                }
                plans.Add((row, plan));
            }
            catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
            {
                failed++;
                row.Report("Setup preview failed");
                RecordOperationError(row.Xml, error.Message);
                WriteLog($"{row.Name}: {error.Message}");
            }
        }

        var missingSummary = missing > 0 ? $" Missing packages: {missing}." : "";
        if (plans.Count == 0)
            return $"No packages ready to install.{missingSummary} Failures: {failed}.";
        if (!confirmed && MessageBox.Show(UiOwner, $"Run the logged setup steps for {plans.Count} package(s)?",
                "Ketarin setup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return "Setup previewed." + missingSummary;

        return await ShowInstallProgressAsync(plans.Count, token, async (cancel, progress) =>
        {
            var setup = new SetupResults { Missing = missing, Failed = failed };
            ConfirmPrerequisites(setup, confirmedDependencies, progress.WriteLog);
            foreach (var (row, plan) in plans)
            {
                await InstallPackageAsync(row, setup, cancel, progress, preparedPlan: plan);
                progress.Advance();
            }
            return setup.Summary(0);
        });
    }

    private async void RunPreHooks(object sender, RoutedEventArgs e) => await RunManualHooksAsync(before: true);
    private async void RunPostHooks(object sender, RoutedEventArgs e) => await RunManualHooksAsync(before: false);

    private async Task RunManualHooksAsync(bool before)
    {
        if (operation is not null || Selected is not { } row) return;
        var phase = before ? "before-download" : "after-download";
        if (MessageBox.Show(UiOwner, $"Run the trusted {phase} commands for '{row.Name}'? Both global and job commands run, using the saved file location (if any). No download or setup is started automatically.",
                "Ketarin", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await RunAsync(async token =>
        {
            var global = ScriptHook.ReadGlobal(row.Xml, before);
            var local = ScriptHook.Read(row.Xml, before);
            if (global is null && local is null) return $"No {phase} commands configured";
            var path = BackupFile.PreviousPath(row.Xml);
            var folder = Path.GetDirectoryName(path);
            var workingDirectory = Directory.Exists(folder) ? folder : Path.GetDirectoryName(backupPath) ?? AppContext.BaseDirectory;
            if (global is not null)
                await global.RunAsync(row.Xml, path, null, token, WriteLog, workingDirectory: workingDirectory);
            if (local is not null && row.Xml.Document == backup)
                await local.RunAsync(row.Xml, path, null, token, WriteLog, workingDirectory: workingDirectory);
            return $"{phase} commands complete";
        });
    }

    private void UndoDeleteInstallList(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        if (deletedInstallList is not { } deleted || deleted.Workspace != backup)
        {
            Status.Text = "No deleted install list to restore in this workspace";
            return;
        }
        TryAction(() =>
        {
            InstallLists.Restore(backup, deleted.List);
            deletedInstallList = null;
            SetDirty();
            Status.Text = $"Install list '{(string?)deleted.List.Attribute("Name")}' restored";
        });
    }

    private string? ChooseInstallList(bool editable, bool deleting = false, Window? owner = null, string? initialName = null)
    {
        var names = InstallLists.Entries(backup).Select(list => (string?)list.Attribute("Name"))
            .OfType<string>().ToArray();
        if (!editable && names.Length == 0)
        {
            Status.Text = "No install lists in this workspace";
            return null;
        }

        var list = new ComboBox { ItemsSource = names, IsEditable = editable, Margin = new Thickness(12) };
        if (!editable)
            list.SelectedIndex = 0;
        else if (initialName is not null)
            list.Text = initialName;
        var ok = new Button { Content = editable ? "Save list" : deleting ? "Delete list" : "Preview list",
            IsDefault = !deleting,
            HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new DockPanel();
        DockPanel.SetDock(ok, Dock.Bottom);
        panel.Children.Add(ok);
        panel.Children.Add(list);
        var dialog = new Window
        {
            Title = editable ? "Save install list" : deleting ? "Delete install list" : "Open install list", Owner = owner ?? UiOwner, Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 430, SizeToContent = SizeToContent.Height,
        };
        DialogLayout.RememberSize(dialog, editable ? "SaveInstallList" : deleting ? "DeleteInstallList" : "OpenInstallList");
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(list.Text))
                dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? list.Text.Trim() : null;
    }

    private async void InstallJob(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
            return;
        var selection = SelectedJobsInSortOrder();
        if (selection.Length > 0)
            await RunAsync(token => InstallRowsAsync(selection, token));
    }
}



