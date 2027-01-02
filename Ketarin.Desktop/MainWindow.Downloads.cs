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
    private void OpenOutputFolder(object sender, RoutedEventArgs e)
    {
        if (Selected is { } row)
            OpenOutputFolderFor(row);
    }

    private void OpenOutputFolderFor(JobRow row)
    {
        var previous = BackupFile.PreviousPath(row.Xml);
        if (File.Exists(previous))
        {
            TryAction(() =>
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    Arguments = $"/select,\"{Path.GetFullPath(previous)}\"",
                    UseShellExecute = true,
                });
            });
            return;
        }

        var folder = row.OutputFolder;
        if (folder is null)
            folder = string.IsNullOrWhiteSpace(previous) ? null : Path.GetDirectoryName(previous);
        if (!Directory.Exists(folder))
            folder = row.DisplayTarget;
        if (!Directory.Exists(folder))
        {
            Status.Text = "No existing output folder for this job";
            return;
        }
        TryAction(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.GetFullPath(folder),
            UseShellExecute = true,
        }));
    }

    internal string? LastTargetFolder => preferences.LastTargetFolder;

    internal void RememberTargetFolder(string path)
    {
        preferences.LastTargetFolder = path;
        SavePreferences();
    }

    private async Task DownloadBatchAsync(JobRow[] selection)
    {
        var dialog = new OpenFolderDialog { Title = "Choose download folder" };
        if (dialog.ShowDialog(UiOwner) != true)
            return;
        var wanted = selection.ToDictionary(row => row.Xml);
        var hooks = RunDownloadHooks;
        await RunAsync(async token =>
        {
            using var individual = new IndividualJobRun(this, wanted.Keys, token);
            using var batchScope = new BatchScope(this);
            var failed = await BatchDownload.RunAsync(wanted.Keys, dialog.FolderName, backupPath, hooks,
                token, WriteLog, (job, result, output) =>
                {
                    var row = wanted[job];
                    ReportBatchResult(row, result, output);
                    if (output is not null)
                        RememberDownloadedFile(row, output);
                    SaveOperationCheckpoint();
                    WriteLog($"{row.Name}: {result}");
                    if (!JobRow.IsRetryStatus(result)) individual.Complete(job);
                }, statusProgress: (job, status) => ReportTransferStatus(wanted[job], status), reportError: RecordOperationError,
                rememberFolderDownloads: true, jobCancellation: individual.TokenFor, priority: individual.Priority, sharedLimits: batchScope.Limits);
            return failed == 0 ? "Batch complete" : $"Batch complete with {failed} failures";
        });
    }

    private async void UpdateWorkspace(object sender, RoutedEventArgs e)
        => await UpdateRowsAsync(JobsInSortOrder(), force: false, fullProfile: true);

    internal async Task UpdateOnStartup()
    {
        if (backupPath is not null && DownloadOptions.UpdateOnStartup(WorkspaceDefaults.Section(backup.Root, "DownloadSettings"))
            && JobsInSortOrder() is { Length: > 0 } jobs)
            await UpdateRowsAsync(jobs, force: false, fullProfile: true);
    }

    private async void UpdateSelection(object sender, RoutedEventArgs e) =>
        await UpdateRowsAsync(SelectedJobsInSortOrder(), force: false, explicitSelection: true);

    private async void ForceSelection(object sender, RoutedEventArgs e) =>
        await UpdateRowsAsync(SelectedJobsInSortOrder(), force: true, explicitSelection: true);

    private async void UpdateAndInstallSelection(object sender, RoutedEventArgs e) =>
        await UpdateRowsAsync(SelectedJobsInSortOrder(), force: false,
            install: true, installSelection: true);

    private async void InstallUpdatesForSelection(object sender, RoutedEventArgs e) =>
        await UpdateRowsAsync(SelectedJobsInSortOrder(), force: false, install: true,
            explicitSelection: true);

    private async void UpdateAllAndInstall(object sender, RoutedEventArgs e)
        => await UpdateRowsAsync(JobsInSortOrder(), force: false, install: true);

    private async Task UpdateRowsAsync(IEnumerable<JobRow> selection, bool force, bool install = false, bool? runHooks = null,
        bool installSelection = false, bool download = true, bool explicitSelection = false, bool confirmInstall = true,
        bool fullProfile = false)
    {
        if (operation is not null)
        {
            if (explicitSelection && download && !install)
                individualJobRun?.Append(selection.ToArray(), force ? JobBatchMode.ForceDownload : JobBatchMode.Update);
            return;
        }
        var ordered = selection.ToArray();
        HashSet<Guid> confirmedDependencies = [];
        if (install && JobDependencies.RequiredBy(ordered.Select(row => row.Xml)).Count > 0)
        {
            var chosen = ChooseInstallVersions(ordered, update: true);
            if (chosen is null) return;
            ordered = ordered.Where(chosen.Packages.ContainsKey).ToArray();
            confirmedDependencies = chosen.ConfirmedDependencies;
            confirmInstall = false;
        }
        if (install)
        {
            try { ordered = JobDependencies.Order(ordered, row => row.Xml); }
            catch (InvalidDataException error) { MessageBox.Show(UiOwner, error.Message, "Setup dependencies"); return; }
        }
        var rows = new System.Collections.Concurrent.ConcurrentDictionary<XElement, JobRow>(ordered.ToDictionary(row => row.Xml));
        if (rows.Count == 0)
        {
            Status.Text = "No jobs match the current filters";
            return;
        }

        var hooks = runHooks ?? RunDownloadHooks;
        if (install && confirmInstall && MessageBox.Show(UiOwner,
                installSelection ? "Run setup for the selected applications?" : "Update these applications and run setup for new downloads?",
                "Ketarin setup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await RunJobBatchAsync(rows.Count, install ? "Installing" : "Updating", (token, advance, extend) =>
            install ? ShowInstallProgressAsync(rows.Count, token, (cancel, progress) => WorkAsync(cancel, advance, progress, extend))
                    : WorkAsync(token, advance, null, extend), showErrors: !install);

        async Task<string> WorkAsync(CancellationToken token, Action advance, InstallProgress? progress, Action<int> extend)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            using var individual = !install && download ? new IndividualJobRun(this, rows.Keys, token, row => rows[row.Xml] = row, extend) : null;
            var explicitChecks = new HashSet<XElement>();
            Action<string> log = progress is null ? WriteLog : progress.WriteLog;
            void Advance()
            {
                advance();
                progress?.Advance();
            }
            if (download)
                foreach (var row in ordered)
                    row.Report("", JobIndicator.File);
            var setup = new SetupResults();
            ConfirmPrerequisites(setup, confirmedDependencies, log);
            var required = JobDependencies.RequiredBy(ordered.Select(row => row.Xml));
            var downloadRows = ordered.AsEnumerable();
            if (installSelection)
            {
                foreach (var row in ordered.Where(row => !SetupPlan.HasEnabled(row.Xml)))
                {
                    progress?.Start("Installing", row);
                    ReportMissingInstructions(row, progress is null ? log : message => progress.WriteJobLog(row, message));
                    progress?.Finish(row, "No setup instructions");
                    Advance();
                }
                downloadRows = downloadRows.Where(row => SetupPlan.HasEnabled(row.Xml));
            }
            if (!download)
            {
                foreach (var row in downloadRows)
                {
                    await InstallPackageAsync(row, setup, token, progress);
                    Advance();
                }
                return setup.Summary(0);
            }
            using var batchScope = new BatchScope(this);
            var failed = await BatchDownload.RunAsync(downloadRows.Select(row => row.Xml), null, backupPath, hooks, token, log,
                (job, result, output) =>
                {
                    var row = rows[job];
                    ScrollToRunningJob(row);
                    if (output is not null)
                        RememberDownloadedFile(row, output);
                    SaveOperationCheckpoint();
                    var checkedExplicitly = explicitChecks.Remove(job);
                    if (!checkedExplicitly) ReportBatchResult(row, result, output);
                    if (progress is null)
                    {
                        if (!checkedExplicitly) log($"{row.Name}: {result}");
                    }
                    else
                    {
                        progress.Finish(row, result);
                        progress.WriteJobLog(row, $"{row.Name}: {result}");
                    }
                    if (!JobRow.IsRetryStatus(result))
                    {
                        individual?.Complete(job);
                        if (!install || job.Document != backup) Advance();
                    }
                }, force: force,
                transferProgress: (job, percent) =>
                {
                    var row = rows[job];

                    progress?.Start("Updating", row, percent);
                }, statusProgress: (job, status) => ReportTransferStatus(rows[job], status), reportError: RecordOperationError,
                reportColumns: (job, values) =>
                {
                    var row = rows[job];
                    row.CachedCustomValues = ReadCachedColumns(row, CustomColumns);
                    row.SetCustomValues(values);
                    SaveOperationCheckpoint();
                }, updateCheckOnlyJobs: install, afterJob: install ? async (job, outcome) =>
                {
                    if (outcome == BatchJobOutcome.Failed && JobDependencies.MustSkipAfterDownloadFailure(job, required))
                    { progress?.Finish(rows[job], "Setup skipped (download failed)"); if (progress is null) log($"{rows[job].Name}: Setup skipped because its download failed."); else progress.WriteJobLog(rows[job], $"{rows[job].Name}: Setup skipped because its download failed."); }
                    else if (installSelection || (outcome == BatchJobOutcome.Updated || JobDependencies.Id(job) is { } id && required.Contains(id)) && SetupPlan.HasEnabled(job))
                        await InstallPackageAsync(rows[job], setup, token, progress,
                            usingSavedAfterFailure: outcome == BatchJobOutcome.Failed);
                    Advance();
                } : null, includeDisabled: installSelection || explicitSelection && ordered.Length == 1,
                reportSize: (job, size) => Dispatcher.Invoke(() => rows[job].ReportRemoteSize(size)),
                reportPreparing: (job, preparing) =>
                {
                    var row = rows[job];
                    if (preparing)
                    {
                        ScrollToRunningJob(row);
                        row.ReportChecking();
                        progress?.Finish(row, "Checking");
                    }
                    else
                        row.Report("", JobIndicator.File);
                }, jobCancellation: individual is null ? null : individual.TokenFor, priority: individual?.Priority,
                sharedLimits: batchScope.Limits, checkMode: async (job, jobToken) =>
                {
                    var row = rows[job];
                    var result = await CompareJobAsync(row, "version", (string?)job.Attribute(BackupFile.CurrentVersionAttribute), jobToken);
                    RefreshCachedColumnValues(row, CustomColumns);
                    explicitChecks.Add(job);
                    return (result, row.Result);
                });
            if (CustomColumns.Length > 0 && Jobs.ItemsSource is ListCollectionView view)
            {
                ApplyGrouping(view);
                UpdateFilteredJobCount(view);
            }
            CompleteJobRun(failed + setup.Failed, fullProfile, started, token);
            if (install)
                return setup.Summary(failed);
            return failed == 0 ? "Workspace update complete" : $"Workspace update completed with {failed} failures";
        }
    }

    private void OpenDownloadedFile(object sender, RoutedEventArgs e)
    {
        var candidates = OpenFileCandidates(SelectedJobsInSortOrder());
        if (candidates.Length == 0)
        {
            Status.Text = "No downloaded files are available";
            return;
        }
        if (candidates.Length > 5 && MessageBox.Show(UiOwner, $"Open {candidates.Length} downloaded files?",
                "Open File", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        foreach (var row in candidates)
            OpenDownloadedFileFor(row);
    }

    private static JobRow[] OpenFileCandidates(IEnumerable<JobRow> rows)
        => rows.Where(row => !row.IsDownloading && File.Exists(BackupFile.PreviousPath(row.Xml)))
            .DistinctBy(row => Path.GetFullPath(BackupFile.PreviousPath(row.Xml)!), StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private void OpenDownloadedFileFor(JobRow row)
    {
        if (row.IsDownloading)
            return;
        var path = BackupFile.PreviousPath(row.Xml);
        if (!File.Exists(path))
        {
            Status.Text = "No downloaded file is available";
            return;
        }

        TryAction(() =>
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path!)
                { UseShellExecute = true });
        });
    }

    private async void DownloadToTarget(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Enabled: true, CheckOnly: false } row || operation is not null)
        {
            Status.Text = "Select an enabled download job";
            return;
        }

        var hooks = RunDownloadHooks;
        await RunAsync(async token =>
        {
            var plan = await TargetPathPreview.PlanAsync(row.Xml, backupPath, token, WriteLog);
            WriteLog($"{row.Name}: {plan.Output}");
            var result = await DirectDownload.RunAsync(row.Xml, plan.Output, hooks, token, WriteLog, plan.Url,
                requireOwnership: true, statusProgress: status => ReportTransferStatus(row, status),
                cookies: plan.Cookies, rememberCommittedFile: true, plannedMetadata: plan.Metadata, mirrorIndex: plan.MirrorIndex);
            if (result == DownloadResult.Skipped)
            {
                row.Report("Update available (hook skipped download)", JobIndicator.Update);
                return row.Result;
            }
            RememberDownloadedFile(row, plan.Output);
            row.Report(result == DownloadResult.Updated ? "Downloaded update" : "Download check complete");
            return row.Result;
        });
    }

    private void RememberDownloadedFile(JobRow row, string output)
    {
        if (!File.Exists(output))
            return;
        row.OutputFolder = Path.GetDirectoryName(output);
        if (BackupFile.RememberDownloadedFile(row.Xml, output))
            SetDirty();
    }

    private async void PreviewTarget(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row)
        {
            Status.Text = "Select a job to preview its target";
            return;
        }
        await RunAsync(async token =>
        {
            var path = await TargetPathPreview.ResolveAsync(row.Xml, backupPath, token, WriteLog);
            WriteLog($"{row.Name}: {path}");
            return "Target preview ready";
        });
    }

    private async void DownloadSelected(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;
        if (Jobs.SelectedItems.Count > 1)
        {
            await DownloadBatchAsync(Jobs.SelectedItems.Cast<JobRow>().ToArray());
            return;
        }
        if (!row.Enabled || row.CheckOnly)
        {
            Status.Text = row.Enabled ? "This job is check-only" : "This job is disabled";
            return;
        }

        var previous = BackupFile.PreviousPath(row.Xml);
        var target = (string?)row.Xml.Element("TargetPath");
        var name = string.IsNullOrWhiteSpace(previous) ? "" : Path.GetFileName(previous);
        if (string.IsNullOrWhiteSpace(name))
            name = string.Join('_', row.Name.Split(Path.GetInvalidFileNameChars()));
        var dialog = new SaveFileDialog { FileName = name, Filter = "All files (*.*)|*.*" };
        if (Directory.Exists(target))
            dialog.InitialDirectory = target;
        if (dialog.ShowDialog(UiOwner) != true)
            return;

        var hooks = RunDownloadHooks;
        await RunAsync(async token =>
        {
            var output = BackupFile.ValidateOutput(dialog.FileName, backupPath);
            var result = await DirectDownload.RunAsync(row.Xml, output, hooks, token, WriteLog,
                statusProgress: status => ReportTransferStatus(row, status), rememberCommittedFile: true);
            if (result == DownloadResult.Skipped)
            {
                row.Report("Update available (hook skipped download)", JobIndicator.Update);
                return row.Result;
            }
            RememberDownloadedFile(row, output);
            row.Report(result == DownloadResult.Updated ? "Downloaded update" : "Download check complete");
            return row.Result;
        });
    }
}


