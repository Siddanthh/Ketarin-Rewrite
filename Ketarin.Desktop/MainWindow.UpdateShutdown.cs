using System.Windows;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private readonly UpdateCoordinator updateCoordinator = new();

    private PendingHelper? closingHelper;

    private string? InstallationUnavailable(Window owner)
    {
        if (owner != this || editingSettings)
            return "Save and close Settings first. Use View release for manual installation.";
        if (HasProfileEditors)
            return "Finish editing jobs before installing an update.";
        if (preferences.HttpProxy is { } proxy && (proxy.UserName.Length > 0 || proxy.ProtectedPassword.Length > 0))
            return "Use View release to install manually with an authenticated proxy.";
        if (!UpdateHandoff.SupportsOwnership(InstalledTag))
            return "This build requires manual installation. Use View release.";
        if (!System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, UpdatePackage.Manifest)))
            return "This installation has no package manifest. Use View release to install manually.";
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
            !string.Equals(Environment.ProcessPath, System.IO.Path.Combine(AppContext.BaseDirectory, "Ketarin.Desktop.exe"),
                StringComparison.OrdinalIgnoreCase))
            return "This launch does not support replacement. Use View release to install manually.";
        return null;
    }

    private bool UpdateIdle() =>
        dashboardHost == null && !HasRunningProfiles && !HasProfileEditors && !editingSettings &&
        !scheduledRun && !dashboardBatchInProgress && !checkingUpdates &&
        loadingLiveColumns.Count == 0 && !refreshingCachedColumns &&
        dashboardWorkers.Values.All(s => !s.scheduledRun && s.loadingLiveColumns.Count == 0 && !s.refreshingCachedColumns);

    private bool CloseForVerifiedUpdate(PendingHelper helper)
    {
        if (!updateCoordinator.Closing || !UpdateIdle()) return false;
        var closed = false;
        void ObserveClosed(object? sender, EventArgs args) => closed = true;
        Closed += ObserveClosed;
        try
        {
            closingHelper = helper;
            if (!UpdateIdle()) return false;
            Close();
            return closed && windowClosingAccepted;
        }
        finally { closingHelper = null; Closed -= ObserveClosed; }
    }

    // The release dialog owns cancellation. Close it before attempting the
    // ordinary main-window Close, leaving all workspace save prompts intact.
    private async Task<bool> CoordinateUpdateAsync(Window dialog, ApplicationRelease release,
        IProgress<AssetProgress> progress, CancellationToken token)
    {
        if (InstallationUnavailable(dialog.Owner) != null) return false;
        var channel = Candidates;
        var proxy = preferences.HttpProxy;
        bool Idle() => UpdateIdle() && channel == Candidates && proxy == preferences.HttpProxy &&
            dialog.Owner == this && dialog.IsVisible && IsLoaded &&
            !Application.Current.Windows.Cast<Window>().Any(w => w != this && w != dialog && w.IsVisible);
        UpdatePackage.Stage? stage = null;
        PendingHelper? helper = null;
        var handedOff = false;
        try
        {
            return await updateCoordinator.RunAsync(Idle,
                async ct => { stage = await PrepareUpdateAsync(release, channel, progress, ct); },
                async ct =>
                {
                    progress.Report(new(release.Tag, 0, null, "Verifying the update and preparing the helper…"));
                    helper = await PrepareHelperAsync(stage!, release, channel, ct);
                },
                () => MessageBox.Show(dialog,
                    stage!.RecoveryOnly ? "Restore the interrupted update and restart Ketarin? No new update will be installed." :
                    $"Install {release.Tag}? Ketarin will close, replace verified application files and restart.",
                    "Install update", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) == MessageBoxResult.Yes,
                () =>
                {
                    dialog.Close();
                    return !dialog.IsVisible && !token.IsCancellationRequested && CloseForVerifiedUpdate(helper!);
                },
                () =>
                {
                    helper!.ConfirmShutdown();
                    handedOff = true;
                }, token);
        }
        finally
        {
            try { helper?.Dispose(); }
            finally { if (!handedOff) stage?.Dispose(); }
        }
    }
}
