using System.IO;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    // The shell is the only displayed Window. A session owns its document, rows,
    // cancellation token and controls; the shell hosts those controls on demand.
    private Grid? sessionSurface;
    private FrameworkElement? sessionView;
    private MainWindow? displayedSession;
    private bool includesProfileHistory;
    private bool sessionHasRun;
    private bool pendingContextRefresh;
    private bool dashboardBatchInProgress;
    private long profileUseSequence;
    private long lastProfileUse;

    private void TouchProfileSession(MainWindow session) => session.lastProfileUse = ++profileUseSequence;
    private MainWindow UiOwner => dashboardHost ?? this;
    private MainWindow VisibleSession => UiOwner.displayedSession ?? UiOwner;
    private bool HasRunningProfiles => UiOwner.operation is not null ||
        UiOwner.dashboardWorkers.Values.Any(session => session.operation is not null || session.dashboardBatchInProgress);
    private bool HasProfileEditors => UiOwner.jobEditors.Count > 0 || UiOwner.managingVersions ||
        UiOwner.dashboardWorkers.Values.Any(session => session.jobEditors.Count > 0 || session.editingSettings || session.managingVersions);

    private void InitializeSessionSurface()
    {
        sessionView = (FrameworkElement)Content;
        // Each compiled XAML view has its own ElementName bindings. Preserve that
        // namescope when its root is moved into the shared shell.
        if (NameScope.GetNameScope(this) is { } scope)
            NameScope.SetNameScope(sessionView, scope);
        if (dashboardHost is not null)
            return;
        Content = null;
        sessionSurface = new Grid();
        sessionSurface.Children.Add(sessionView);
        Content = sessionSurface;
    }

    private void ApplySessionPreferences()
    {
        var ready = preferencesReady;
        preferencesReady = false;
        try
        {
            GroupJobs.IsChecked = preferences.GroupJobs;
            ActivityPanel.IsExpanded = preferences.ShowActivity;
            DiagnosticsPanel.IsExpanded = preferences.ShowJobDiagnostics;
            AutoScrollLog.IsChecked = preferences.AutoScroll;
            AutoScrollJobs.IsChecked = preferences.AutoScrollJobs;
            ShowStatusBar.IsChecked = preferences.ShowStatusBar;
            RememberWindow.IsChecked = preferences.RememberWindow;
            OpenWebsiteOnDoubleClick.IsChecked = preferences.OpenWebsiteOnDoubleClick;
            MinimizeToTray.IsChecked = preferences.ShouldMinimizeToTray;
            SetActivityLogHeight(preferences.ActivityLogHeight);
            SetTheme((Application.Current as App)?.CurrentAppearance ?? Appearance.Black);
            UpdateColumnVisibility();
            RestoreColumnLayout();
            if (Jobs.ItemsSource is ListCollectionView view)
                ApplyGrouping(view);
        }
        finally { preferencesReady = ready; }
    }

    private MainWindow GetProfileSession(Profile profile)
    {
        if (string.Equals(backupPath, profile.Path, StringComparison.OrdinalIgnoreCase))
            return this;
        if (dashboardWorkers.TryGetValue(profile.Path, out var existing))
        {
            TouchProfileSession(existing);
            return existing;
        }
        var session = new MainWindow(this, profile);
        try
        {
            session.backup = OpenSessionDocument(profile.Path);
            WorkspaceDefaults.Attach(session.backup, GlobalSettings());
            session.AttachWorkspaceProxy(session.backup, profile.Path);
            session.backupPath = profile.Path;
            session.ApplySessionPreferences();
            session.RefreshJobs();
            session.RestoreProfileResults();
            dashboardWorkers.Add(profile.Path, session);
            TouchProfileSession(session);
            return session;
        }
        catch
        {
            session.Close();
            throw;
        }
    }

    private void DisplayProfileSession(MainWindow session)
    {
        if (ReferenceEquals(session, this))
        {
            RestoreDashboardSurface();
            RefreshPendingContext();
            ShowJobView();
            TrimProfileSessions();
            return;
        }
        TouchProfileSession(session);
        if (ReferenceEquals(displayedSession, session))
            return;
        RestoreDashboardSurface();
        CaptureColumnLayout();
        StopLiveCustomColumns();
        sessionView!.Visibility = Visibility.Collapsed;
        displayedSession = session;
        session.RefreshPendingContext();
        session.ApplySessionPreferences();
        if (!session.includesProfileHistory)
        {
            var history = profileActivity.GetValueOrDefault(session.backupPath!);
            if (history is not null)
            {
                session.Log.Text = history.Log + session.Log.Text;
                if (!session.sessionHasRun && session.operationErrors.Count == 0)
                    session.operationErrors.AddRange(history.Errors);
            }
            session.includesProfileHistory = true;
        }
        if (session.Content is not null)
            session.Content = null;
        session.sessionView!.Visibility = Visibility.Visible;
        sessionSurface!.Children.Add(session.sessionView);
        session.preferencesReady = true;
        session.ShowJobView();
        session.Log.ScrollToEnd();
        TrimProfileSessions();
    }

    private void RestoreDashboardSurface()
    {
        if (displayedSession is not { } session)
            return;
        session.CaptureColumnLayout();
        session.StopLiveCustomColumns();
        sessionSurface!.Children.Remove(session.sessionView!);
        displayedSession = null;
        sessionView!.Visibility = Visibility.Visible;
        ApplySessionPreferences();
        // The caller trims the cache after switching the view, so the incoming
        // session cannot be evicted before it becomes the visible session.
    }

    private void SaveSessionActivity(MainWindow session)
    {
        var path = session.backupPath!;
        session.SaveProfileResults();
        if (session.includesProfileHistory || !profileActivity.TryGetValue(path, out var history))
            profileActivity[path] = new(session.Log.Text, session.operationErrors.ToArray());
        else
            history.Append(session.Log.Text, session.operationErrors.ToArray());
        session.dashboardProfile?.SetErrors(session.operationErrors.Count > 0);
    }

    private void TrimProfileSessions()
    {
        if (dashboardHost is { } host) { host.TrimProfileSessions(); return; }
        // The shell's explicitly loaded workspace already occupies one slot.
        // Never evict active, displayed, editing or dirty sessions, even at zero.
        var limit = Math.Max(0, preferences.MaxCachedProfiles - (backupPath is null ? 0 : 1));
        foreach (var candidate in dashboardWorkers.Values.OrderBy(session => session.lastProfileUse).ToArray())
        {
            if (dashboardWorkers.Count <= limit) break;
            ReleaseIdleSession(candidate);
        }
    }

    private void ReleaseIdleSession(MainWindow session)
    {
        if (ReferenceEquals(session, this) || ReferenceEquals(displayedSession, session)
            || session.operation is not null || session.dashboardBatchInProgress || session.dashboardProfile?.IsRunning == true
            || session.jobEditors.Count > 0 || session.editingSettings)
            return;
        if (session.dirty)
        {
            if (session.dashboardProfile is { } profile)
                profile.Report(profile.Completed, profile.Total, "Unsaved changes - open profile");
            return;
        }
        if (session.backupPath is not { } path || !dashboardWorkers.TryGetValue(path, out var found)
            || !ReferenceEquals(found, session))
            return;
        SaveSessionActivity(session);
        dashboardWorkers.Remove(path);
        session.Close();
        UpdateDashboardCancellation();
    }

    private void ReleaseWhenIdle()
    {
        if (dashboardHost is not { } host)
            return;
        // The batch continuation still uses its controls after RunAsync returns.
        // Defer disposal until the operation and its UI continuation have finished.
        _ = Dispatcher.InvokeAsync(host.TrimProfileSessions,
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private static XDocument OpenSessionDocument(string path) => JobDatabase.IsDatabase(path)
        ? BackupFile.Open(path) : XmlProfileSnapshot.Open(path);

    private void MarkOtherContextsChanged()
    {
        foreach (var session in UiOwner.dashboardWorkers.Values.Append(UiOwner))
            if (!ReferenceEquals(session, this))
                session.pendingContextRefresh = true;
    }

    private void RefreshPendingContext()
    {
        if (!pendingContextRefresh || operation is not null)
            return;
        try
        {
            SharedVariables.Attach(backup, SharedVariables.Read());
            WorkspaceDefaults.Attach(backup, GlobalSettings());
            AttachWorkspaceProxy(backup, backupPath);
            UpdateCustomColumns();
            pendingContextRefresh = false;
        }
        catch (Exception error) when (IsExpected(error))
        {
            WriteLog("Could not refresh shared profile settings: " + error.Message);
        }
    }

    private void SaveBackgroundXmlChanges()
    {
        if (!dirty || backupPath is not { } path || JobDatabase.IsDatabase(path))
            return;
        try
        {
            if (!XmlProfileSnapshot.Matches(backup, path))
                throw new IOException("The XML profile changed on disk; your pending changes have been retained.");
            BackupFile.Save(backup, path, WriteLog);
            XmlProfileSnapshot.RememberSaved(backup, path);
            dirty = false;
            SetFileLabel();
        }
        catch (Exception error) when (IsExpected(error))
        {
            WriteLog("Could not save profile changes: " + error.Message);
            RecordOperationError(null, error.Message);
        }
    }
}
