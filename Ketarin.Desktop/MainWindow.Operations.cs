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
    // Overlapping profile batches use one snapshot, even if settings change mid-run.
    private int activeBatches;
    private SharedJobLimits? sharedLimits;

    private sealed class BatchScope : IDisposable
    {
        private readonly MainWindow owner;
        public SharedJobLimits? Limits => owner.sharedLimits;

        public BatchScope(MainWindow window)
        {
            owner = window.UiOwner;
            if (owner.activeBatches == 0 && owner.preferences.ShareParallelLimits)
                owner.sharedLimits = new SharedJobLimits(owner.GlobalSettings().Element("DownloadSettings"));
            owner.activeBatches++;
        }

        public void Dispose()
        {
            if (--owner.activeBatches == 0)
                owner.sharedLimits = null;
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task<string>> work)
    {
        if (UiOwner.updateCoordinator.Closing || operation is not null)
            return;
        RefreshPendingContext();
        sessionHasRun = true;
        backup.RemoveAnnotations<DirectDownload.OtherProfileFiles>();
        backup.AddAnnotation(new DirectDownload.OtherProfileFiles((dashboardHost ?? this).profilePaths
            .Where(path => !string.Equals(path, backupPath, StringComparison.OrdinalIgnoreCase)).ToArray()));
        operationErrors.Clear();
        var originalJobs = JobElements;
        using var cancellation = new CancellationTokenSource();
        operationChanges.Begin(backup);
        operation = cancellation;
        JobActions.IsEnabled = false;
        CancelRun.IsEnabled = true;
        UpdateDashboardCancellation();
        Status.Text = "Running";
        try
        {
            Status.Text = await work(cancellation.Token);
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            WriteLog("Canceled.");
            Status.Text = "Canceled";
        }
        catch (Exception error) when (IsExpected(error))
        {
            RecordOperationError(null, error.Message);
            WriteLog(error.Message);
            Status.Text = "Operation failed";
        }
        finally
        {
            try { SaveOperationCheckpoint(); }
            finally { operationChanges.End(); }
            if (Jobs.ItemsSource is ListCollectionView view)
                foreach (var row in view.SourceCollection.Cast<JobRow>().Where(row => row.IsUnfinished))
                    row.Report(cancellation.IsCancellationRequested ? "Canceled" : "Transfer ended",
                        cancellation.IsCancellationRequested ? JobIndicator.File : JobIndicator.Failure);
            if (preferences.SortFor(backupPath).Column is "BuiltIn:Size" or IconSortKey && Jobs.ItemsSource is ListCollectionView sortedView)
                ApplyGrouping(sortedView);
            if (!originalJobs.SequenceEqual(JobElements))
                RefreshJobs(Selected?.Xml);
            operation = null;
            JobActions.IsEnabled = true;
            CancelRun.IsEnabled = false;
            ActiveProfileRow?.SetErrors(operationErrors.Count > 0);
            UpdateDashboardCancellation();
            ReleaseWhenIdle();
        }
    }

    private void CancelOperation(object sender, RoutedEventArgs e) => CancelCurrentOperation();

    private void CancelCurrentOperation()
    {
        if (operation is null)
            return;
        operation.Cancel();
        CancelRun.IsEnabled = false;
        Status.Text = "Canceling";
    }
}
