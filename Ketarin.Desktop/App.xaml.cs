using System.Windows;

namespace Ketarin.Desktop;

public partial class App : Application
{
    static App() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
        new RoutedEventHandler(DialogLayout.FitOwnedWindow));

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);
    internal static string DatabaseDirectory => System.IO.Path.Combine(AppContext.BaseDirectory, "Database");

    internal static string GetDatabaseDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(DatabaseDirectory);
            return DatabaseDirectory;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            var fallback = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Ketarin.Rewrite", "Database");
            System.IO.Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    internal Appearance CurrentAppearance { get; private set; } = Themes.Load();

    internal bool ChangeAppearance(Appearance appearance)
    {
        CurrentAppearance = appearance;
        Themes.Apply(Resources, appearance);
        return Themes.Save(appearance);
    }

    private void SystemThemeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.InvokeAsync(() => Themes.Apply(Resources, CurrentAppearance));
    }

    private void SystemColorsChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Color or Microsoft.Win32.UserPreferenceCategory.Accessibility)
            Dispatcher.InvokeAsync(() =>
            {
                if (SystemParameters.HighContrast) Themes.Apply(Resources, CurrentAppearance);
            });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= SystemThemeChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemColorsChanged;
        BrowserPageService.CloseSession();
        base.OnExit(e);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var receipt = Environment.GetEnvironmentVariable(StageCleanup.Variable);
        Environment.SetEnvironmentVariable(StageCleanup.Variable, null);
        var readyNonce = Environment.GetEnvironmentVariable(UpdatePackage.ReadyVariable);
        Environment.SetEnvironmentVariable(UpdatePackage.ReadyVariable, null);
        var preferences = DesktopPreferences.Load();
        PowerShellRuntime.Use7 = preferences.UsePowerShell7;
        JobVariables.CacheFetchedPages = preferences.CacheFetchedPages;
        JobVariables.BrowserPageReader = BrowserPageService.ReadAsync;
        DirectDownload.BrowserDownload = BrowserPageService.DownloadAsync;
        RemoteFileProbe.BrowserProbe = BrowserPageService.ProbeAsync;
        Themes.Apply(Resources, CurrentAppearance);
        SystemParameters.StaticPropertyChanged += SystemThemeChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemColorsChanged;
        if (e.Args is ["--setup-manifest", _] or ["--setup-manifest", _, "--exit"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            MainWindow = new SetupManifestDialog(e.Args[1], e.Args.Length == 3);
            MainWindow.Show();
            return;
        }
        if (e.Args.Any(LegacyCommand.IsOperation))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            AttachConsole(uint.MaxValue);
            Shutdown(await LegacyCommand.RunAsync(e.Args));
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (e.Args.Length == 1 || e.Args.Length == 2 && e.Args[0].TrimStart('/', '-').Equals("database", StringComparison.OrdinalIgnoreCase))
        {
            var path = e.Args[^1];
            if (e.Args.Length == 1 && path.TrimStart('/', '-').StartsWith("database", StringComparison.OrdinalIgnoreCase))
            {
                var separator = path.IndexOfAny(['=', ':']);
                if (separator >= 0) path = path[(separator + 1)..].Trim('"', (char)39);
            }
            window.LoadBackup(path);
        }
        else if (e.Args.Length == 0)
        {
            var preferred = System.IO.Path.Combine(DatabaseDirectory, "jobs.db");
            var fallbackFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Ketarin.Rewrite", "Database", "jobs.db");
            var portable = System.IO.Path.Combine(AppContext.BaseDirectory, "jobs.db");
            var perUser = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Ketarin.Rewrite", "jobs.db");
            if (System.IO.File.Exists(preferred))
                window.LoadBackup(preferred);
            else if (System.IO.File.Exists(fallbackFolder))
                window.LoadBackup(fallbackFolder);
            else if (System.IO.File.Exists(portable))
                window.LoadBackup(portable);
            else if (System.IO.File.Exists(perUser))
                window.LoadBackup(perUser);
            window.ShowDashboard();
        }
        if (e.Args.Length == 0 && readyNonce != null)
        {
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            if (window.IsLoaded && window.IsVisible) await UpdatePackage.SignalReadyAsync(readyNonce, receipt,
                folder => window.Dispatcher.InvokeAsync(() => MessageBox.Show(window,
                    $"Update staging was retained for inspection at {folder}", "Ketarin update")));
        }
        _ = window.Dispatcher.InvokeAsync(window.UpdateOnStartup, System.Windows.Threading.DispatcherPriority.Background);
        _ = window.Dispatcher.InvokeAsync(window.StartUpdateChecks, System.Windows.Threading.DispatcherPriority.Background);
    }
}
