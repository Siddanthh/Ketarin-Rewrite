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

public partial class MainWindow : Window
{
    private XDocument backup = new(new XElement("Jobs"));
    private string? backupPath;
    private bool dirty;
    private bool windowClosingAccepted;
    private readonly HashSet<string> profilePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<XElement, JobEditor> jobEditors = [];

    private CancellationTokenSource? operation;
    private readonly WorkspaceChangeTracker operationChanges = new();

    public MainWindow() : this(null, null) { }

    private MainWindow(MainWindow? dashboardHost, Profile? dashboardProfile)
    {
        this.dashboardHost = dashboardHost;
        this.dashboardProfile = dashboardProfile;
        preferences = dashboardHost?.preferences ?? DesktopPreferences.Load();
        PowerShellRuntime.Use7 = preferences.UsePowerShell7;
        JobVariables.CacheFetchedPages = preferences.CacheFetchedPages;
        preferences.ApplyTransferSettings();
        InitializeComponent();
        InitializeSessionSurface();
        if (dashboardHost is not null)
            profilePaths = dashboardHost.profilePaths;
        Closed += (_, _) => StopLiveCustomColumns();
        if (dashboardHost is not null)
            return;
        PreviewMouseDown += ProfileNavigationMouseDown;
        PreviewMouseDown += ClearOnDashboardBackground;
        PreviewKeyDown += DashboardEscape;
        ProfileSort.ItemsSource = ProfileSortOptions;
        ProfileSort.SelectedItem = ProfileSortOptions.Contains(preferences.ProfileOrder) ? preferences.ProfileOrder : "Name";
        GitHubReleaseSource.Tokens = () => ApiKeys("GitHub");
        ForgeReleaseSource.Tokens = ApiKeys;
        SourceInitialized += RestoreWindowPlacement;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MinimizeToTray.IsChecked = preferences.ShouldMinimizeToTray;
        RememberWindow.IsChecked = preferences.RememberWindow;
        OpenWebsiteOnDoubleClick.IsChecked = preferences.OpenWebsiteOnDoubleClick;
        ShowStatusBar.IsChecked = preferences.ShowStatusBar;
        GroupJobs.IsChecked = preferences.GroupJobs;
        ActivityPanel.IsExpanded = preferences.ShowActivity;
        DiagnosticsPanel.IsExpanded = preferences.ShowJobDiagnostics;
        SetActivityLogHeight(preferences.ActivityLogHeight);
        SizeChanged += (_, _) => VisibleSession.SetActivityLogHeight(preferences.ActivityLogHeight);
        AutoScrollLog.IsChecked = preferences.AutoScroll;
        AutoScrollJobs.IsChecked = preferences.AutoScrollJobs;
        profilePaths.UnionWith(preferences.Profiles.Where(path => File.Exists(path) && !IsLegacyProfile(path)));
        TryAction(() =>
        {
            foreach (var path in Directory.EnumerateFiles(App.GetDatabaseDirectory(), "*.db"))
                if (!profilePaths.Contains(path) && !preferences.HiddenProfiles.Contains(path, StringComparer.OrdinalIgnoreCase) && IsDiscoverableProfile(path))
                    profilePaths.Add(Path.GetFullPath(path));
            SharedVariables.Attach(backup, SharedVariables.Read());
            WorkspaceDefaults.Attach(backup, GlobalSettings());
        });
        SetTheme((Application.Current as App)?.CurrentAppearance ?? Appearance.Black);
        RefreshJobs();
        preferencesReady = true;
        InitializeScheduler();
        ShowDashboard();
        try { DesktopProxy.Apply(preferences.HttpProxy); }
        catch (Exception error) when (error is InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            DesktopProxy.Apply(null);
            Status.Text = "Proxy settings could not be loaded. Using the system proxy.";
            WriteLog(Status.Text);
        }
    }

    private Appearance currentTheme;

    private void ChooseTheme(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string theme } && Enum.TryParse<Appearance>(theme, out var appearance))
            SetTheme(appearance);
    }

    private void SetTheme(Appearance appearance)
    {
        currentTheme = appearance;
        foreach (var option in ThemeMenu.Items.OfType<MenuItem>())
            option.IsChecked = Equals(option.Tag, appearance.ToString());
        if (Application.Current is App app
            && appearance != app.CurrentAppearance && !app.ChangeAppearance(appearance))
            Status.Text = "Theme applied for this session. Could not save the preference.";
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (dashboardHost is not null)
            return;
        if (updateCoordinator.Closing && !UpdateIdle())
        {
            e.Cancel = true;
            return;
        }
        if (HasRunningProfiles)
        {
            CancelAllProfileOperations();
            e.Cancel = true;
            return;
        }
        if (operation is not null)
        {
            operation.Cancel();
            e.Cancel = true;
            return;
        }
        e.Cancel = !CanReplace();
        if (!e.Cancel)
        {
            foreach (var session in dashboardWorkers.Values.ToArray())
            {
                if (!session.CanReplace()) { e.Cancel = true; return; }
            }
            if (updateCoordinator.Closing)
            {
                // Keep every session intact if the helper expired during a save prompt.
                e.Cancel = true;
                if (!UpdateIdle() || closingHelper == null) return;
                CaptureWindowPlacement();
                CaptureColumnLayout();
                if (!TryAction(() => SavePreferences(reportFailure: true)) || !UpdateIdle()) return;
                if (!closingHelper.Acknowledge())
                {
                    MessageBox.Show(this, "The updater is no longer ready. Ketarin will stay open. Please retry the update.",
                        "Ketarin update", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                e.Cancel = false;
            }
            RestoreDashboardSurface();
            foreach (var session in dashboardWorkers.Values.ToArray())
            {
                session.dirty = false; // CanReplace explicitly approved saving or discarding.
                ReleaseIdleSession(session);
            }
            if (!updateCoordinator.Closing)
            {
                CaptureWindowPlacement();
                CaptureColumnLayout();
                SavePreferences();
            }
            windowClosingAccepted = true;
        }
    }

    private bool TryAction(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception error) when (IsExpected(error) || error is System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(UiOwner, error.Message, "Ketarin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private static bool IsExpected(Exception error) => error is IOException or InvalidDataException or XmlException
        or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or TimeoutException
        or Win32Exception or ArgumentException or System.Runtime.InteropServices.ExternalException;
}

