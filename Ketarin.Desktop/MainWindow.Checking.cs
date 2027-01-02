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
    private async void ResolveSelected(object sender, RoutedEventArgs e)
    {
        var selection = Jobs.SelectedItems.Cast<JobRow>().ToArray();
        if (selection.Length == 0)
        {
            Status.Text = "Select one or more jobs";
            return;
        }

        await RunAsync(async token =>
        {
            int succeeded = 0, failed = 0;
            foreach (var row in selection)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var uri = await JobVariables.ResolveJobDownloadAsync(row.Xml, token, WriteLog);
                    WriteLog($"{row.Name}: {uri.GetLeftPart(UriPartial.Path)}");
                    row.Report("URL resolved");
                    succeeded++;
                }
                catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
                {
                    JobHealth.Failure(row.Xml, error);
                    SaveOperationCheckpoint();
                    row.Report("Failed");
                    RecordOperationError(row.Xml, error.Message);
                    WriteLog($"{row.Name}: {error.Message}");
                    failed++;
                }
            }
            return $"Resolved {succeeded}, failed {failed}";
        });
    }

    private async void InspectVariable(object sender, RoutedEventArgs e)
    {
        var variable = Variables.Text.Trim();
        if (Selected is not { } row || variable.Length == 0)
        {
            Status.Text = "Select a job and enter a variable name";
            return;
        }

        await RunAsync(async token =>
        {
            var value = await JobVariables.ResolveJobValueAsync(row.Xml, variable, token, WriteLog);
            ActivityPanel.IsExpanded = true;
            WriteLog($"{row.Name} / {variable} = {value}");
            return "Variable resolved";
        });
    }

    private async void CheckVersion(object sender, RoutedEventArgs e)
    {
        var variable = Variables.Text.Trim();
        var current = CurrentVersion.Text.Trim();
        if (Selected is not { } row || (variable.Length == 0 && current.Length > 0))
        {
            Status.Text = "Select a job and, if comparing versions, choose a variable";
            return;
        }

        await RunAsync(async token =>
        {
            await CompareJobAsync(row, variable, current, token);
            return row.Result;
        });
    }

    private async void CheckSelected(object sender, RoutedEventArgs e) =>
        await CheckJobsAsync(SelectedJobsInSortOrder(),
            "Select jobs to check", explicitSelection: true);

    private async void CheckAll(object sender, RoutedEventArgs e)
        => await CheckJobsAsync(JobsInSortOrder(), "No jobs in the active profile", fullProfile: true);

    private async Task CheckJobsAsync(JobRow[] selection, string emptyMessage, bool explicitSelection = false, bool fullProfile = false)
    {
        if (operation is not null)
        {
            if (explicitSelection) individualJobRun?.Append(selection, JobBatchMode.Check);
            return;
        }
        if (selection.Length == 0)
        {
            Status.Text = emptyMessage;
            return;
        }

        await RunJobBatchAsync(selection.Length, "Checking", async (token, advance, extend) =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var rows = new System.Collections.Concurrent.ConcurrentDictionary<XElement, JobRow>(selection.ToDictionary(row => row.Xml));
            using var individual = new IndividualJobRun(this, rows.Keys, token, row => rows[row.Xml] = row, extend);
            var comparisons = new Dictionary<XElement, int?>();
            int newer = 0, current = 0, skipped = 0, unknown = 0, downloaded = 0, downloadChecks = 0;
            foreach (var row in selection)
                row.Report("", JobIndicator.File);
            using var batchScope = new BatchScope(this);
            var failed = await BatchDownload.RunAsync(selection.Select(row => row.Xml), null, backupPath, RunDownloadHooks, token, WriteLog,
                (job, result, output) =>
                {
                    var row = rows[job];
                    if (comparisons.Remove(job, out var comparison))
                    {
                        if (comparison is null) unknown++;
                        else if (comparison > 0) newer++;
                        else current++;
                    }
                    else
                    {
                        if (output is not null) RememberDownloadedFile(row, output);
                        ReportBatchResult(row, result, output);
                        WriteLog($"{row.Name}: {result}");
                        if (result == "Downloaded update") downloaded++;
                        else if (result == "Download check complete") downloadChecks++;
                        else if (result == "Canceled" || result.StartsWith("Skipped", StringComparison.Ordinal)
                            || result == "Update available (hook skipped download)") skipped++;
                        else if (!JobRow.IsRetryStatus(result) &&
                            !result.StartsWith("Failed:", StringComparison.Ordinal))
                        {
                            // Update/force on a check-only source can still return ordinary metadata results.
                            if (row.Indicator == JobIndicator.Update) newer++;
                            else if (row.Indicator == JobIndicator.Success) current++;
                            else unknown++;
                        }
                    }
                    SaveOperationCheckpoint();
                    if (!JobRow.IsRetryStatus(result))
                    {
                        individual.Complete(job);
                        advance();
                    }
                }, includeDisabled: explicitSelection && selection.Length == 1,
                statusProgress: (job, status) => ReportTransferStatus(rows[job], status), reportError: RecordOperationError,
                reportColumns: (job, values) =>
                {
                    var row = rows[job];
                    row.CachedCustomValues = ReadCachedColumns(row, CustomColumns);
                    row.SetCustomValues(values);
                    SaveOperationCheckpoint();
                },
                reportSize: (job, size) => Dispatcher.Invoke(() => rows[job].ReportRemoteSize(size)),
                reportPreparing: (job, preparing) =>
                {
                    var row = rows[job];
                    if (preparing) { ScrollToRunningJob(row); row.ReportChecking(); }
                    else row.Report("", JobIndicator.File);
                }, jobCancellation: individual.TokenFor, priority: individual.Priority, initialCheck: true,
                sharedLimits: batchScope.Limits, checkMode: async (job, jobToken) =>
                {
                    var row = rows[job];
                    var result = await CompareJobAsync(row, "version", (string?)job.Attribute(BackupFile.CurrentVersionAttribute), jobToken);
                    RefreshCachedColumnValues(row, CustomColumns);
                    comparisons[job] = result;
                    return (result, row.Result);
                });
            if (GroupJobs.IsChecked && Search.Text.Length > 0)
                ApplyFilter();

            var summary = $"Updates {newer}, no update {current}, unknown {unknown}, failed {failed}, skipped {skipped}";
            if (downloaded != 0 || downloadChecks != 0)
                summary += $", downloaded {downloaded}, download checks {downloadChecks}";
            WriteLog(summary);
            CompleteJobRun(failed, fullProfile, started, token);
            return summary;
        });
    }

    private async Task<int?> CompareJobAsync(JobRow row, string variable, string? current, CancellationToken token)
    {
        row.ReportChecking();
        if (string.IsNullOrWhiteSpace(current))
        {
            var previousIndicator = (string?)row.Xml.Attribute(ChangeIndicator.ValueAttribute);
            var (fileComparison, message) = await FileUpdateCheck.CheckAsync(row.Xml, token, WriteLog, reportSize: size => Dispatcher.Invoke(() => row.ReportRemoteSize(size)));
            if (previousIndicator != (string?)row.Xml.Attribute(ChangeIndicator.ValueAttribute))
                SetDirty();
            row.Report(message, fileComparison is > 0 ? JobIndicator.Update : fileComparison == 0 ? JobIndicator.Success : JobIndicator.File);
            WriteLog($"{row.Name}: {message}");
            return fileComparison;
        }

        var (comparison, available) = await FileUpdateCheck.CompareVersionAsync(row.Xml, variable, current, token, WriteLog);
        var result = comparison switch
        {
            > 0 => "Update available",
            < 0 => "Current version is newer",
            _ => "Up to date",
        };
        WriteLog($"{row.Name}: {result} (current {current}, available {available.Trim()})");
        row.Report(result, comparison > 0 ? JobIndicator.Update : JobIndicator.Success);
        return comparison;
    }

    private void SuggestVersion(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;

        var candidate = VersionSuggestion.FromPreviousFile(BackupFile.PreviousPath(row.Xml));
        if (candidate is null)
        {
            Status.Text = "No unambiguous dotted version found in the previous filename";
            return;
        }

        CurrentVersion.Text = candidate;
        Status.Text = $"Suggested {candidate}. Choose Remember version to accept.";
    }

    private void RememberVersion(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row)
            return;

        TryAction(() =>
        {
            var version = CurrentVersion.Text.Trim();
            if (version.Length > 0)
                NumericVersion.Compare(version, version);
            row.Xml.SetAttributeValue(BackupFile.CurrentVersionAttribute, version.Length == 0 ? null : version);
            SetDirty();
            Status.Text = version.Length == 0 ? "Cleared saved version" : "Version saved with backup";
        });
    }

    private async void CopyUrl(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row)
            return;
        await RunAsync(async token =>
        {
            var uri = await JobVariables.ResolveJobDownloadAsync(row.Xml, token, WriteLog);
            Clipboard.SetText(uri.AbsoluteUri);
            return "Download URL copied";
        });
    }
}
