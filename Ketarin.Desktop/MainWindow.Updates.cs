using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private static readonly string InstalledTag = typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "Unknown";
    private bool Candidates => preferences.UpdateCandidates ?? InstalledTag.Contains("-rc.", StringComparison.Ordinal);
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly CancellationTokenSource updateLifetime = new();
    private bool checkingUpdates;

    internal void StartUpdateChecks()
    {
        Closed += (_, _) =>
        {
            updateTimer.Stop();
            updateLifetime.Cancel();
        };
        updateTimer.Tick += (_, _) => CheckAutomatically();
        updateTimer.Start();
        RefreshUpdateBar();
        CheckAutomatically();
    }

    private void RefreshUpdateBar()
    {
        UpdateBar.Visibility = Visibility.Collapsed;
        if (!preferences.CheckUpdates || preferences.LatestRelease is not { Tag: not null } release) return;
        try
        {
            if (!ApplicationUpdates.Offer(release, ReleaseVersion.Parse(InstalledTag), preferences.SkippedUpdate, false)
                || (!Candidates && ReleaseVersion.Parse(release.Tag).Candidate.HasValue)) return;
            UpdateLink.Content = $"Ketarin {release.Tag} is available. View changes…";
            UpdateBar.Visibility = Visibility.Visible;
        }
        catch (Exception e) when (e is FormatException or OverflowException) { /* Ignore invalid cached versions. */ }
    }

    private void CheckAutomatically()
    {
        if (preferences.CheckUpdates && !checkingUpdates &&
            ApplicationUpdates.Due(preferences.LastUpdateCheck, DateTimeOffset.UtcNow, preferences.UpdateFrequency))
            _ = CheckReleaseAsync(Candidates, null);
    }

    private Action ConfigureUpdates(StackPanel panel, Action<ApplicationRelease> saveAndReview)
    {
        var enabled = new CheckBox { Content = "Automatically check for updates", IsChecked = preferences.CheckUpdates };
        panel.Children.Add(enabled);
        ComboBox Choice(string label, string[] options, int index)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 14, 0, 4) });
            var choice = new ComboBox { ItemsSource = options, SelectedIndex = index, Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
            panel.Children.Add(choice);
            return choice;
        }
        var frequency = Choice("Check frequency", ["Daily", "Weekly", "Monthly"], Math.Clamp(preferences.UpdateFrequency, 0, 2));
        var channel = Choice("Update channel", ["Stable", "Release Candidate"], Candidates ? 1 : 0);
        panel.Children.Add(new TextBlock { Text = "Current version  " + InstalledTag, Margin = new Thickness(0, 16, 0, 6) });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        (bool Candidates, DateTimeOffset Checked, ApplicationRelease? Release)? preview = null;
        var review = new Button { Content = "Save settings and review update…", HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(12, 4, 12, 4),
            ToolTip = "Save all settings and close this window before reviewing the update. Installation requires confirmation." };
        review.Click += (_, _) =>
        {
            if (review.Tag is ApplicationRelease release) saveAndReview(release);
        };
        void DisplayLatest()
        {
            var selected = channel.SelectedIndex == 1;
            var latest = preview is { } result && result.Candidates == selected ? result.Release
                : selected == Candidates ? preferences.LatestRelease : null;
            status.Text = "Latest available version  " + (latest?.Tag ?? "Not checked");
            review.Visibility = Visibility.Collapsed;
            review.Tag = null;
            try
            {
                if (!ApplicationUpdates.Offer(latest, ReleaseVersion.Parse(InstalledTag), null, true)
                    || (!selected && ReleaseVersion.Parse(latest!.Tag).Candidate.HasValue)) return;
                review.Tag = latest;
                review.Visibility = Visibility.Visible;
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                status.Text = "Check again to refresh the saved release.";
            }
        }
        DisplayLatest();
        panel.Children.Add(status);
        channel.SelectionChanged += (_, _) => DisplayLatest();
        var check = new Button { Content = "Check now", HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        panel.Children.Add(check);
        panel.Children.Add(review);
        check.Click += async (_, _) =>
        {
            if (checkingUpdates) { status.Text = "An update check is already running. Try again shortly."; return; }
            channel.IsEnabled = check.IsEnabled = false;
            review.Visibility = Visibility.Collapsed;
            status.Text = "Checking GitHub…";
            try
            {
                var selected = channel.SelectedIndex == 1;
                await CheckReleaseAsync(selected, status, release =>
                {
                    preview = (selected, DateTimeOffset.UtcNow, release);
                    DisplayLatest();
                    if (release is null) status.Text = "No published release was found for this channel.";
                    else if (review.Visibility != Visibility.Visible) status.Text += " (up to date)";
                });
            }
            finally { channel.IsEnabled = check.IsEnabled = true; }
        };
        return () =>
        {
            if (Candidates != (channel.SelectedIndex == 1))
            {
                var matching = preview?.Candidates == (channel.SelectedIndex == 1) ? preview : null;
                preferences.LastUpdateCheck = matching?.Checked;
                preferences.LatestRelease = matching?.Release;
            }
            preferences.UpdateCandidates = channel.SelectedIndex == 1;
            preferences.UpdateFrequency = frequency.SelectedIndex;
            preferences.CheckUpdates = enabled.IsChecked == true;
            RefreshUpdateBar();
        };
    }

    private async void CheckApplicationUpdates(object sender, RoutedEventArgs e)
    {
        // A cached profile has its own menu, but the shell owns update checks and shutdown.
        var host = UiOwner;
        if (host.checkingUpdates)
        {
            MessageBox.Show(host, "An update check is already running.", "Ketarin updates");
            return;
        }
        ApplicationRelease? available = null;
        var action = (MenuItem)sender;
        var title = action.Header;
        action.Header = "Checking for updates…";
        action.IsEnabled = false;
        try { await host.CheckReleaseAsync(host.Candidates, null, result => available = result, fromHelp: true); }
        finally { action.Header = title; action.IsEnabled = true; }
        // The check must finish before the installer tests UpdateIdle().
        if (!host.updateLifetime.IsCancellationRequested && ApplicationUpdates.Offer(available,
            ReleaseVersion.Parse(InstalledTag), null, true))
            host.ShowRelease(host, available!);
    }

    private async Task CheckReleaseAsync(bool candidates, TextBlock? status, Action<ApplicationRelease?>? onSuccess = null,
        bool fromHelp = false)
    {
        checkingUpdates = true;
        var timer = Stopwatch.StartNew();
        IProgress<string> timing = new Progress<string>(WriteLog);
        WriteLog("Checking for Ketarin updates…");
        try
        {
            var installed = ReleaseVersion.Parse(InstalledTag);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var release = await Task.Run(async () =>
            {
                // DesktopProxy applies the user's global proxy through HttpClient.DefaultProxy.
                using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All });
                return await ApplicationUpdates.LatestAsync(client, candidates, timeout.Token, timing.Report);
            });
            if (updateLifetime.IsCancellationRequested) return;
            onSuccess?.Invoke(release);
            if (Candidates == candidates)
            {
                preferences.LastUpdateCheck = DateTimeOffset.UtcNow;
                preferences.LatestRelease = release;
                SavePreferences();
                RefreshUpdateBar();
            }
            WriteLog($"Ketarin update check completed in {timer.Elapsed.TotalSeconds:F3}s.");
            if (fromHelp && !ApplicationUpdates.Offer(release, installed, null, true))
                MessageBox.Show(this, release is null ? "No published release was found for this channel."
                    : $"Ketarin {InstalledTag} is up to date.", "Ketarin updates");
        }
        catch (Exception error)
        {
            WriteLog($"Ketarin update check stopped after {timer.Elapsed.TotalSeconds:F3}s ({error.GetType().Name}).");
            var message = error is HttpRequestException ? error.Message : "Unable to check for updates. Please try again later.";
            if (fromHelp && !updateLifetime.IsCancellationRequested)
                MessageBox.Show(this, message, "Ketarin updates", MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (status is not null) status.Text = message;
        }
        finally { checkingUpdates = false; }
    }

    private void ShowAvailableUpdate(object sender, RoutedEventArgs e)
    {
        if (preferences.LatestRelease is { } release) ShowRelease(this, release);
    }

    private Task<PendingHelper> PrepareHelperAsync(UpdatePackage.Stage stage, ApplicationRelease selected,
        bool candidates, CancellationToken token)
    {
        var settings = preferences.HttpProxy;
        var proxy = HelperRequest.ProxyAddress(settings?.Address,
            settings != null && (settings.UserName.Length > 0 || settings.ProtectedPassword.Length > 0));
        return Task.Run(() => PendingHelper.PrepareAsync(stage, InstalledTag, selected, candidates, proxy, token), token);
    }

    private Task<UpdatePackage.Stage> PrepareUpdateAsync(ApplicationRelease selected, bool candidates,
        IProgress<AssetProgress> progress, CancellationToken token)
    {
        IProgress<string> timing = new Progress<string>(WriteLog);
        return Task.Run(() => ReleaseDownloads.PrepareAsync(InstalledTag, selected, candidates, AppContext.BaseDirectory,
            progress, token, timing.Report), token);
    }

    private void ShowRelease(Window owner, ApplicationRelease release) =>
        CreateReleaseDialog(owner, release).ShowDialog();

    private Window CreateReleaseDialog(Window owner, ApplicationRelease release)
    {
        var layout = new DockPanel { Margin = new Thickness(14) };
        var dialog = new Window { Owner = owner, Title = "Ketarin update", Content = layout,
            Width = 680, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var heading = new TextBlock { Text = $"Installed  {InstalledTag}     Available  {release.Tag}", Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var actions = new WrapPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(status);
        var progress = new ProgressBar { Height = 14, Maximum = 1, Visibility = Visibility.Collapsed };
        DockPanel.SetDock(progress, Dock.Bottom);
        layout.Children.Add(progress);
        layout.Children.Add(new TextBox { IsReadOnly = true, Text = release.Notes, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        void Add(string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 10, 6, 0) };
            button.Click += (_, _) => action();
            actions.Children.Add(button);
        }
        void View()
        {
            try { Process.Start(new ProcessStartInfo(release.Url) { UseShellExecute = true }); }
            catch (Exception) { MessageBox.Show(dialog, release.Url, "Open this address in a browser"); }
        }
        var install = new Button { Content = "Install update…", Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(0, 10, 6, 0) };
        actions.Children.Add(install);
        var reason = InstallationUnavailable(owner);
        install.IsEnabled = reason == null;
        status.Text = reason ?? "Download and verify both releases before confirming installation.";
        CancellationTokenSource? pending = null;
        void Cancel()
        {
            pending?.Cancel();
            install.IsEnabled = false;
            status.Text = "Cancelling update preparation…";
        }
        dialog.Closing += (_, args) =>
        {
            if (pending == null || updateCoordinator.Closing) return;
            args.Cancel = true;
            Cancel();
        };
        install.Click += async (_, _) =>
        {
            if (pending != null) { Cancel(); return; }
            if (InstallationUnavailable(owner) is { } unavailable) { status.Text = unavailable; return; }
            if (!UpdateIdle()) { status.Text = "Wait for jobs to finish and close open editors first."; return; }
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            pending = scope;
            foreach (var button in actions.Children.OfType<Button>()) button.IsEnabled = button == install;
            install.Content = "Cancel";
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            status.Text = "Checking the installed release…";
            var reporter = new Progress<AssetProgress>(value =>
            {
                if (pending != scope || scope.IsCancellationRequested || !dialog.IsVisible) return;
                progress.IsIndeterminate = value.Total is not > 0;
                if (value.Total is > 0) progress.Value = (double)value.Received / value.Total.Value;
                status.Text = value.Phase ?? $"Downloading {value.Tag} · {value.Received / 1048576d:N1} MiB";
            });
            try
            {
                if (!await CoordinateUpdateAsync(dialog, release, reporter, scope.Token))
                    status.Text = scope.IsCancellationRequested ? "Update cancelled." : "Update postponed. No files replaced.";
            }
            catch (Exception)
            {
                status.Text = "Could not prepare a verified update. Use View release for manual installation.";
                if (!dialog.IsVisible && IsVisible) MessageBox.Show(this, status.Text, "Ketarin update");
            }
            finally
            {
                pending = null;
                progress.Visibility = Visibility.Collapsed;
                install.Content = "Install update…";
                foreach (var button in actions.Children.OfType<Button>()) button.IsEnabled = true;
                install.IsEnabled = InstallationUnavailable(owner) == null;
            }
        };
        Add("Remind me later", () => { UpdateBar.Visibility = Visibility.Collapsed; dialog.Close(); });
        Add("Skip this version", () => { preferences.SkippedUpdate = release.Tag; SavePreferences(); RefreshUpdateBar(); dialog.Close(); });
        Add("View release", View);
        return dialog;
    }
}
