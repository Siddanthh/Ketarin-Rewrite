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
        => await CheckJobsAsync(JobsInSortOrder(), "No jobs in the active profile");

    private async Task CheckJobsAsync(JobRow[] selection, string emptyMessage, bool explicitSelection = false)
    {
        if (operation is not null)
            return;
        if (selection.Length == 0)
        {
            Status.Text = emptyMessage;
            return;
        }

        await RunJobBatchAsync(selection.Length, "Checking", async (token, advance) =>
        {
            using var individual = new IndividualJobRun(this, selection.Select(row => row.Xml), token);
            int newer = 0, current = 0, failed = 0, skipped = 0, unknown = 0;
            foreach (var row in selection)
                row.Report("", JobIndicator.File);
            async Task CheckRowAsync(JobRow row)
            {
                token.ThrowIfCancellationRequested();
                var jobToken = individual.TokenFor(row.Xml);
                if (jobToken.IsCancellationRequested)
                {
                    row.Report("Canceled", JobIndicator.File);
                    skipped++;
                    individual.Complete(row.Xml);
                    advance();
                    return;
                }
                ScrollToRunningJob(row);
                var baseline = (string?)row.Xml.Attribute(BackupFile.CurrentVersionAttribute);
                if (!row.Enabled && !(explicitSelection && selection.Length == 1))
                {
                    const string reason = "disabled";
                    row.Report($"Skipped ({reason})");
                    WriteLog($"{row.Name}: {row.Result}");
                    skipped++;
                    individual.Complete(row.Xml);
                    advance();
                    return;
                }

                try
                {
                    var result = await CompareJobAsync(row, "version", baseline, jobToken);
                    if (result is not null && !token.IsCancellationRequested) JobHealth.Success(row.Xml);
                    RefreshCachedColumnValues(row, CustomColumns);
                    SaveOperationCheckpoint();
                    if (result is null)
                        unknown++;
                    else if (result > 0)
                        newer++;
                    else
                        current++;
                }
                catch (Exception error) when (IsExpected(error) && jobToken.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    row.Report("Canceled", JobIndicator.File);
                    WriteLog($"{row.Name}: Canceled.");
                    skipped++;
                }
                catch (Exception error) when (IsExpected(error) && !token.IsCancellationRequested)
                {
                    row.Report("Failed");
                    RecordOperationError(row.Xml, error.Message);
                    WriteLog($"{row.Name}: {error.Message}");
                    failed++;
                }
                individual.Complete(row.Xml);
                advance();
            }
            var limit = JobBatches.Parallelism(selection[0].Xml);
            await JobBatches.RunAsync(selection, limit, row => row.Xml, CheckRowAsync, token, individual.Priority);
            if (GroupJobs.IsChecked && Search.Text.Length > 0)
                ApplyFilter();

            var summary = $"Updates {newer}, no update {current}, unknown {unknown}, failed {failed}, skipped {skipped}";
            RecordProfileRun(failed);
            WriteLog(summary);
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
