using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Ketarin.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var folder = Directory.CreateTempSubdirectory("ketarin-backup-").FullName;
        Environment.SetEnvironmentVariable("KETARIN_UI_PREFERENCES", Path.Combine(folder, "desktop.json"));
        Environment.SetEnvironmentVariable("KETARIN_SHARED_VARIABLES", Path.Combine(folder, "globals.xml"));
        try
        {
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_WEBVIEW2") == "1")
            {
                // Pump only the fixture windows, without opening a real desktop profile.
                var host = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(host.Dispatcher));
                VerifyWebView2(folder);
                return 0;
            }
            var app = new App();
            app.InitializeComponent();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SCREENSHOTS") is { Length: > 0 } screenshots)
            {
                CaptureDocumentationScreenshots(app, folder, screenshots);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_VARIABLE_REQUEST") == "1")
            {
                VerifyVariableRequestDialog();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SNIPPET_PARITY") == "1")
            {
                VerifySnippetParity(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_FIND_PARITY") == "1")
            {
                VerifyFindParity(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_AUDIT_ORDER") == "1")
            {
                VerifyAuditOrder(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_EDIT_SCROLL") == "1")
            {
                VerifyEditScroll(folder);
                // Modeless WPF editor tests can leave dispatcher resources alive
                // after the final window has been closed.
                app.Dispatcher.InvokeShutdown();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_FIND_REPLACE") == "1")
            {
                VerifyFindReplace(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETTINGS_INHERITANCE") == "1")
            {
                app.DispatcherUnhandledException += (_, args) =>
                {
                    if (args.Exception is UnauthorizedAccessException && args.Exception.StackTrace?.Contains("System.Windows.Clipboard.GetDataObject") == true)
                        args.Handled = true;
                };
                var main = new MainWindow();
                main.Show();
                VerifyProfileSettings(main, folder, BindingFlags.Instance | BindingFlags.NonPublic);
                main.Close();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETTINGS_RC51") == "1")
            {
                app.DispatcherUnhandledException += (_, args) =>
                {
                    if (args.Exception is UnauthorizedAccessException && args.Exception.StackTrace?.Contains("System.Windows.Clipboard.GetDataObject") == true)
                        args.Handled = true;
                };
                VerifySettingsRc51(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_UI_AUDIT") == "1")
            {
                VerifyResponsiveUi(app, folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_INSTALL_LOG") == "1")
            {
                VerifyInstallLog();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_DEPENDENCIES") == "1")
            {
                VerifyDependencyConfirmation();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_DIALOG_SIZES") == "1")
            {
                DialogSizeTests.Run();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETUP_EDITOR") == "1")
            {
                VerifySetupEditor(app);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETTINGS_SCRIPTS") == "1")
            {
                VerifySettingsScriptEditors();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SCRIPT_LABELS") == "1")
            {
                var language = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.ScriptLanguage")!;
                var flags = BindingFlags.Static | BindingFlags.NonPublic;
                var combo = new ComboBox();
                static string RenderedSelection(ComboBox picker)
                {
                    picker.Style = (Style)Application.Current.FindResource(typeof(ComboBox));
                    picker.ApplyTemplate();
                    picker.Measure(new Size(500, 40));
                    picker.Arrange(new Rect(0, 0, 500, 40));
                    picker.UpdateLayout();
                    var selection = (ContentPresenter)picker.Template.FindName("Selection", picker);
                    selection.ApplyTemplate();
                    static IEnumerable<TextBlock> Texts(DependencyObject node)
                    {
                        if (node is TextBlock text) yield return text;
                        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                            foreach (var child in Texts(VisualTreeHelper.GetChild(node, i))) yield return child;
                    }
                    return string.Concat(Texts(selection).Select(text => text.Text));
                }
                foreach (var (code, label) in new[] { ("Batch", "Batch Script"), ("PowerShell", "PowerShell Script"), ("CS", "C# Script"), ("Python", "Python Script"), ("Unknown", "Unknown") })
                {
                    language.GetMethod("Configure", flags)!.Invoke(null, [combo, code]);
                    if (!Equals(combo.SelectedValue, code) || combo.SelectedItem is null ||
                        !Equals(combo.SelectedItem.GetType().GetProperty("Label")!.GetValue(combo.SelectedItem), label))
                        throw new Exception("Script language label or saved identifier is incorrect: " + code);
                    if (RenderedSelection(combo) != label)
                        throw new Exception("Collapsed ComboBox rendered the wrong script label: " + RenderedSelection(combo));
                }
                var version = new ComboBox { ItemsSource = new[] { new { Path = "package.zip", Label = "Version 2.3" } },
                    DisplayMemberPath = "Label", SelectedIndex = 0 };
                if (RenderedSelection(version) != "Version 2.3")
                    throw new Exception("Collapsed version picker did not respect DisplayMemberPath.");
                var plain = new ComboBox { ItemsSource = new[] { "Latest stable release" }, SelectedIndex = 0 };
                if (RenderedSelection(plain) != "Latest stable release")
                    throw new Exception("Plain text ComboBox selection regressed.");
                Console.WriteLine("PASS: collapsed script and version pickers render labels, while retaining their saved identifiers.");
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SHORTCUT") == "1")
            {
                VerifyShortcutDialog();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SILENT_ARGUMENTS") == "1")
            {
                VerifySilentArgumentsDialog();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_PERFORMANCE") == "1")
            {
                VerifyRenderCaches();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SOAK") == "1")
            {
                VerifySchedulerSoak(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_CHECKPOINTS") == "1")
            {
                VerifyOperationCheckpoints(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_LARGE_PROFILE") == "1")
            {
                foreach (var countLarge in new[] { 5000, 10000 }) VerifyLargeProfile(folder, countLarge);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_JOB_TYPING") == "1")
            {
                VerifyJobTyping(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_RC38") == "1")
            {
                Rc38Tests.Run(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_GITHUB_SOURCES") == "1")
            {
                VerifyGitHubSources();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_PRIORITIZATION") == "1")
            {
                VerifyPrioritization(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_PROFILE_CACHE") == "1")
            {
                VerifyProfileCache(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_PROFILE_NAVIGATION") == "1")
            {
                VerifyProfileNavigation(folder);
                return 0;
            }
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_PROFILE_IMPORT") == "1")
            {
                VerifyProfileAddingAndMigration(folder);
                return 0;
            }
            var nativeShell = Environment.GetEnvironmentVariable("KETARIN_TEST_NATIVE_SHELL");
            if (nativeShell is "1" or "properties" or "association")
            {
                VerifyNativeShell(folder, includeExplorer: nativeShell == "1", fileAssociation: nativeShell == "association");
                return 0;
            }
            VerifyFileAndVariableExpansion(folder);
            VerifyInstallListParity(folder);
            VerifyFindParity(folder);
            VerifyPadParity(folder);
            VerifySnippetParity(folder);
            VerifyRepeatedTemplateFields(folder);
            VerifyResponseFileNames();
            Verify(folder);
            VerifyProfileAddingAndMigration(folder);
            VerifyGitHubSources();
            VerifyJobTyping(folder);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void VerifySettingsRc51(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var profile = Path.Combine(folder, "settings-review.xml");
        new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XElement("Name", "Example")))).Save(profile);
        var window = new MainWindow();
        var type = typeof(MainWindow);
        object? Action(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(window, args);
        var preferences = type.GetField("preferences", flags)!.GetValue(window)!;
        var preferenceType = preferences.GetType();
        bool Effective() => (bool)type.GetProperty("RunDownloadHooks", flags)!.GetValue(window)!;
        bool? Override() => (bool?)preferenceType.GetMethod("HookOverride", flags)!.Invoke(preferences, [profile]);
        void Assert(bool condition, string text) { if (!condition) throw new Exception(text); }
        void Edit(bool global, Action<Window, TabControl> inspect, bool commit = true)
        {
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(item => item.Title == "Global settings" || item.Title.StartsWith("Profile settings - "));
                try
                {
                    var panel = (Panel)dialog.Content;
                    var tabs = panel.Children.OfType<TabControl>().Single();
                    inspect(dialog, tabs);
                    if (commit)
                        panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                            .Single(button => Equals(button.Content, "OK")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.Close();
                    if (dialog.IsVisible) throw new Exception("Settings failed to close.");
                }
                catch (Exception error) { failure = error; if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Action("OpenSettings", global);
            if (failure is not null) throw failure;
        }
        static TabItem Page(TabControl tabs, string name) => tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, name));
        static StackPanel Database(TabControl tabs) => (StackPanel)((ScrollViewer)Page(tabs, "Database").Content).Content;
        static Button Maintenance(TabControl tabs, string name) => Database(tabs).Children.OfType<WrapPanel>()
            .SelectMany(p => p.Children.OfType<Button>()).Single(b => Equals(b.Content, name));
        static CheckBox Hook(TabControl tabs, string name) => ((DockPanel)Page(tabs, "Commands").Content).Children.OfType<StackPanel>().First()
            .Children.OfType<CheckBox>().Single(item => Equals(item.Content, name));
        void Capture(Window dialog, TabControl tabs, bool global)
        {
            var snapshots = Environment.GetEnvironmentVariable("KETARIN_TEST_UI_SNAPSHOTS");
            if (snapshots is null) return;
            Directory.CreateDirectory(snapshots);
            var layout = (FrameworkElement)dialog.Content;
            foreach (var (windowWidth, windowHeight) in new[] { (820, 620), (780, 560) })
            {
                dialog.Width = windowWidth;
                dialog.Height = windowHeight;
                dialog.UpdateLayout();
                foreach (var page in tabs.Items.OfType<TabItem>())
                {
                    tabs.SelectedItem = page;
                    dialog.UpdateLayout();
                    var width = (int)Math.Ceiling(layout.ActualWidth);
                    var height = (int)Math.Ceiling(layout.ActualHeight);
                    Assert(page.ActualWidth > 70 && page.ActualHeight > 10, "Settings category is unusable.");
                    if (page.Content is FrameworkElement content)
                    {
                        Assert(content.ActualWidth > 100 && content.ActualHeight > 100, $"Settings {page.Header} lacks space at {width}x{height}.");
                        var bounds = content.TransformToAncestor(layout).TransformBounds(new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                        Assert(bounds.Right <= width + 2 && bounds.Bottom <= height + 2, $"Settings {page.Header} overflows at {width}x{height}: {bounds}.");
                    }
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(layout);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(snapshots, $"{(global ? "global" : "profile")}-{page.Header}-{windowWidth}.png"));
                    encoder.Save(file);
                }
            }
        }
        try
        {
            Action("LoadBackup", profile);
            window.Show();
            var factory = type.GetMethod("CreateReleaseDialog", flags)!;
            var release = Activator.CreateInstance(factory.GetParameters()[1].ParameterType, "v99.0.0", "Fixture notes");
            var editing = type.GetField("editingSettings", flags)!;
            editing.SetValue(window, true);
            try
            {
                var update = (Window)factory.Invoke(window, [window, release])!;
                var layout = (DockPanel)update.Content;
                var buttons = layout.Children.OfType<WrapPanel>().Single().Children.OfType<Button>()
                    .ToDictionary(b => b.Content.ToString()!);
                Assert(!buttons.ContainsKey("Download and install…") && !buttons["Install update…"].IsEnabled && buttons["View release"].IsEnabled &&
                    buttons["Skip this version"].IsEnabled && buttons["Remind me later"].IsEnabled,
                    "Settings must block installation while retaining manual actions.");
                Assert(layout.Children.OfType<TextBox>().Single().Text == "Fixture notes" &&
                    layout.Children.OfType<ProgressBar>().Single().Visibility == Visibility.Collapsed,
                    "Update dialog did not initialize notes and idle progress.");
                update.Close();
            }
            finally { editing.SetValue(window, false); }
            Assert(!Effective() && Override() is null, "Automatic scripts must default to disabled.");
            var operationField = type.GetField("operation", flags)!;
            using (var running = new CancellationTokenSource())
            {
                operationField.SetValue(window, running);
                try
                {
                    Edit(true, (_, tabs) => Assert(!Maintenance(tabs, "Compact database…").IsEnabled && !Maintenance(tabs, "Clean up obsolete metadata…").IsEnabled, "Compaction enabled during a profile operation."), commit: false);
                }
                finally { operationField.SetValue(window, null); }
            }
            Edit(true, (dialog, tabs) =>
            {
                Assert(Maintenance(tabs, "Compact database…").IsEnabled && Maintenance(tabs, "Clean up obsolete metadata…").IsEnabled, "Idle database maintenance was disabled.");
                Assert(Database(tabs).Children.OfType<Control>().Where(c => c is CheckBox or ComboBox or TextBox)
                    .All(c => c.ToolTip is string { Length: > 0 }), "Missing database setting tooltip.");
                Assert(Database(tabs).Children.OfType<CheckBox>().Single(c => Equals(c.Content,
                    "Enable compression for profile databases")).IsChecked == false, "Compression must default to off.");
                Assert(tabs.TabStripPlacement == Dock.Left && tabs.Items.OfType<TabItem>().Select(item => (string)item.Header).SequenceEqual(new[] { "General", "Database", "Appearance", "Downloads", "Connection", "Variables", "Commands", "Hotkeys", "Scheduling", "API", "Tools", "Updates", "Advanced" }), "Global sidebar categories are incorrect.");
                Capture(dialog, tabs, true);
                Hook(tabs, "Run script hooks").IsChecked = true;
            });
            Assert(Effective() && Override() is null, "Global permission did not reach an inheriting profile.");
            Edit(false, (dialog, tabs) =>
            {
                var names = tabs.Items.OfType<TabItem>().Select(item => (string)item.Header).ToArray();
                Assert(tabs.TabStripPlacement == Dock.Left && names.SequenceEqual(new[] { "General", "Downloads", "Connection", "Variables", "Commands", "Advanced" }), "Profile sidebar contains global-only categories.");
                Capture(dialog, tabs, false);
                var inherit = Hook(tabs, "Use global script hook permission");
                var enabled = Hook(tabs, "Run script hooks");
                Assert(inherit.IsChecked == true && !enabled.IsEnabled && enabled.IsChecked == true, "Inherited global hook state not displayed correctly.");
                inherit.IsChecked = false;
                enabled.IsChecked = false;
            });
            Assert(!Effective() && Override() == false, "Explicit disable did not override global enable.");
            Edit(false, (_, tabs) => Hook(tabs, "Use global script hook permission").IsChecked = true, commit: false);
            Assert(!Effective() && Override() == false, "Cancel changed profile permission.");
            Edit(false, (_, tabs) => Hook(tabs, "Use global script hook permission").IsChecked = true);
            Assert(Effective() && Override() is null, "Reset to global failed.");
            Edit(true, (_, tabs) => Hook(tabs, "Run script hooks").IsChecked = false);
            Edit(false, (_, tabs) => { Hook(tabs, "Use global script hook permission").IsChecked = false; Hook(tabs, "Run script hooks").IsChecked = true; });
            Assert(Effective() && Override() == true, "Explicit enable did not override global disable.");

            var loaded = preferenceType.GetMethod("Load", api)!.Invoke(null, null)!;
            Assert((bool?)preferenceType.GetMethod("HookOverride", flags)!.Invoke(loaded, [profile.ToUpperInvariant()]) == true, "Profile override was not persisted case-insensitively.");
            var legacy = Activator.CreateInstance(preferenceType)!;
            preferenceType.GetProperty("HookWorkspaces")!.SetValue(legacy, new[] { profile });
            Assert((bool?)preferenceType.GetMethod("HookOverride", flags)!.Invoke(legacy, [profile]) == true, "Legacy trust not preserved.");
            preferenceType.GetMethod("SetHookOverride", flags)!.Invoke(legacy, [profile, false]);
            Assert((bool?)preferenceType.GetMethod("HookOverride", flags)!.Invoke(legacy, [profile]) == false, "Legacy trust could not be turned off.");
            preferenceType.GetMethod("SetHookOverride", flags)!.Invoke(legacy, [profile, null]);
            Assert(preferenceType.GetMethod("HookOverride", flags)!.Invoke(legacy, [profile]) is null, "Clearing legacy trust did not restore inheritance.");

            var imported = Path.Combine(folder, "imported-profile.xml");
            var scripted = new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XElement("ExecuteCommand", "echo test"))));
            Action("RegisterImportedProfile", scripted, imported);
            Assert((bool?)preferenceType.GetMethod("HookOverride", flags)!.Invoke(preferences, [imported]) == false, "Imported script profile was not blocked.");
            var second = Path.Combine(folder, "sort-second.xml");
            new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XElement("Name", "Second")))).Save(second);
            var jobs = (DataGrid)window.FindName("Jobs");
            void SortBy(string header, System.ComponentModel.ListSortDirection direction)
            {
                var column = jobs.Columns.Single(item => Equals(item.Header, header));
                for (int i = 0; i < 2 && column.SortDirection != direction; i++)
                    Action("SortJobs", jobs, new DataGridSortingEventArgs(column));
                Assert(column.SortDirection == direction, $"Could not sort {header} {direction}.");
            }
            void CheckSort(string header, System.ComponentModel.ListSortDirection direction)
                => Assert(jobs.Columns.Single(item => Equals(item.Header, header)).SortDirection == direction, $"Profile lost {header} {direction}.");
            SortBy("Category", System.ComponentModel.ListSortDirection.Descending);
            Action("LoadBackup", second);
            SortBy("Last updated", System.ComponentModel.ListSortDirection.Ascending);
            Action("LoadBackup", profile);
            CheckSort("Category", System.ComponentModel.ListSortDirection.Descending);
            Action("LoadBackup", second);
            CheckSort("Last updated", System.ComponentModel.ListSortDirection.Ascending);
            var persistedPrefs = preferenceType.GetMethod("Load", api)!.Invoke(null, null)!;
            var sortFor = preferenceType.GetMethod("SortFor", flags)!;
            var persistedSort = sortFor.Invoke(persistedPrefs, [profile.ToUpperInvariant()])!;
            Assert((string)persistedSort.GetType().GetProperty("Column")!.GetValue(persistedSort)! == "BuiltIn:Category"
                && (bool)persistedSort.GetType().GetProperty("Descending")!.GetValue(persistedSort)!, "Profile sort did not persist across restart.");

            // Exercise the same save and close path as a manual check, with a cached
            // release so this desktop test never contacts GitHub or runs an installer.
            preferenceType.GetProperty("LatestRelease")!.SetValue(preferences, release);
            var reviewed = false;
            Exception? reviewFailure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                var settings = Application.Current.Windows.OfType<Window>().Single(w => w.Title == "Global settings");
                try
                {
                    var tabs = ((Panel)settings.Content).Children.OfType<TabControl>().Single();
                    var updates = Page(tabs, "Updates");
                    tabs.SelectedItem = updates;
                    var panel = (StackPanel)((ScrollViewer)updates.Content).Content;
                    var review = panel.Children.OfType<Button>().Single(b => Equals(b.Content, "Save settings and review update…"));
                    Assert(review.Visibility == Visibility.Visible, "Available update cannot be reviewed from Settings.");
                    panel.Children.OfType<CheckBox>().Single().IsChecked = false;
                    review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(settings.DialogResult == true, "Review did not use the normal settings save path.");
                    window.Dispatcher.BeginInvoke(() =>
                    {
                        var update = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "Ketarin update");
                        if (update is null) return;
                        reviewed = update.Owner == window && !settings.IsVisible && Equals(editing.GetValue(window), false)
                            && Equals(preferenceType.GetProperty("CheckUpdates")!.GetValue(preferences), false);
                        update.Close();
                    }, DispatcherPriority.ApplicationIdle);
                }
                catch (Exception error) { reviewFailure = error; if (settings.IsVisible) settings.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Action("OpenSettings", true);
            if (reviewFailure is not null) throw reviewFailure;
            Assert(reviewed, "Release review did not move to the main window after saving settings.");

            Console.WriteLine("PASS: settings sidebar, script permission inheritance, profile sort isolation and persistence.");
        }
        finally { type.GetField("dirty", flags)!.SetValue(window, false); window.Close(); }
    }

    private static void VerifyResponsiveUi(App app, string folder)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var assembly = typeof(MainWindow).Assembly;
        var appearance = assembly.GetType("Ketarin.Desktop.Appearance")!;
        var applyTheme = assembly.GetType("Ketarin.Desktop.Themes")!.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!;
        var snapshots = Environment.GetEnvironmentVariable("KETARIN_TEST_UI_SNAPSHOTS");
        if (snapshots is not null) Directory.CreateDirectory(snapshots);
        static void Layout(FrameworkElement root, int width, int height)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }
        void Capture(FrameworkElement root, string name, int width, int height, double scale)
        {
            if (snapshots is null) return;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(snapshots, name + ".png"));
            encoder.Save(output);
        }
        static void Within(FrameworkElement child, FrameworkElement parent, string name)
        {
            var bounds = child.TransformToAncestor(parent).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));
            if (bounds.Right > parent.ActualWidth + 2 || bounds.Bottom > parent.ActualHeight + 2 ||
                bounds.X < -2 || bounds.Y < -2 || child.ActualWidth <= 1 || child.ActualHeight <= 1)
                throw new Exception($"{name} is clipped: {bounds} inside {parent.ActualWidth} x {parent.ActualHeight}");
        }
        var job = XElement.Parse("""
            <ApplicationJob><Name>Audit example</Name><Category>Utilities</Category>
            <FixedDownloadUrl>{url}</FixedDownloadUrl><TargetPath>C:\Packages\</TargetPath>
            <Variables><item><key><string>version</string></key><value><UrlVariable>
            <VariableType>RegularExpression</VariableType><Url>https://example.org/version</Url><Regex>Release ([0-9.]+)</Regex>
            </UrlVariable></value></item></Variables></ApplicationJob>
            """);
        var profile = Path.Combine(folder, "audit-profile.xml");
        new XDocument(new XElement("Jobs", job)).Save(profile);
        var main = new MainWindow();
        Window? editor = null;
        try
        {
            var renameFixture = new XElement(job);
            renameFixture.SetElementValue("FixedDownloadUrl", "https://example.org/{version}");
            var renameProbe = (Window)Activator.CreateInstance(typeof(JobEditor), instance, null, [renameFixture, false, null], null)!;
            try
            {
                var etags = (CheckBox)renameProbe.FindName("UseETags");
                if (etags.IsChecked != true) throw new Exception("Existing jobs must default to ETag detection.");
                etags.IsChecked = false;
                var pages = (TabControl)renameProbe.FindName("EditorTabs");
                var xml = (TextBox)renameProbe.FindName("XmlText");
                pages.SelectedItem = renameProbe.FindName("AdvancedTab");
                var draft = xml.Text.Replace("Audit example", "Unsaved XML name");
                xml.Text = draft;
                pages.SelectedItem = renameProbe.FindName("VariablesTab");
                var variable = ((ListBox)renameProbe.FindName("VariableList")).Items.Cast<object>().Single();
                variable.GetType().GetProperty("Name")!.SetValue(variable, "release");
                typeof(JobEditor).GetMethod("UpdateFields", instance)!.Invoke(renameProbe, null);
                typeof(JobEditor).GetMethod("UpdateRenamedVariableReferences", instance)!.Invoke(renameProbe, [(Func<bool>)(() => true)]);
                pages.SelectedItem = renameProbe.FindName("AdvancedTab");
                if (xml.Text != draft || ((TextBox)renameProbe.FindName("DownloadUrl")).Text != "https://example.org/{release}")
                    throw new Exception("Updating variable references lost the pending XML draft or failed to refresh the form.");
                typeof(JobEditor).GetMethod("DiscardXml", instance)!.Invoke(renameProbe, [renameProbe, new RoutedEventArgs()]);
                var refreshed = XElement.Parse(xml.Text);
                if ((bool?)refreshed.Element("UseETags") != false) throw new Exception("Job editor lost ETag opt-out.");
                if ((string?)refreshed.Element("Name") != "Audit example" ||
                    (string?)refreshed.Element("FixedDownloadUrl") != "https://example.org/{release}")
                    throw new Exception("Discarding the XML draft did not restore the renamed form values.");
            }
            finally { renameProbe.Close(); }

            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(main, [profile]);
            ((Expander)main.FindName("ActivityPanel")).IsExpanded = false;
            var mainRoot = (FrameworkElement)main.Content;
            var find = (Panel)main.FindName("FindPanel");
            find.Visibility = Visibility.Visible;
            var editorType = assembly.GetType("Ketarin.Desktop.JobEditor")!;
            editor = (Window)Activator.CreateInstance(editorType, instance, null, [job, false, new[] { "Utilities" }], null)!;
            Environment.SetEnvironmentVariable("KETARIN_TEST_DESTINATION", folder);
            try
            {
                foreach (var template in new[] { "%KETARIN_TEST_DESTINATION%", @"%KETARIN_TEST_DESTINATION%\tool.zip" })
                {
                    var fixture = new XElement(job);
                    fixture.SetElementValue("TargetPath", template);
                    var probe = (Window)Activator.CreateInstance(editorType, instance, null, [fixture, false, null], null)!;
                    try
                    {
                        var expectedMode = template.EndsWith('%') ? "SaveInFolder" : "SaveToFile";
                        if (((RadioButton)probe.FindName(expectedMode)).IsChecked != true)
                            throw new Exception($"Expected {expectedMode} for {template}.");
                        if ((string?)editorType.GetMethod("TargetPath", instance)!.Invoke(probe, null) != template)
                            throw new Exception("The editor expanded the stored destination template.");
                    }
                    finally { probe.Close(); }
                }
            }
            finally { Environment.SetEnvironmentVariable("KETARIN_TEST_DESTINATION", null); }
            var root = (FrameworkElement)editor.Content;
            var tabs = (TabControl)editor.FindName("EditorTabs");
            tabs.SelectedItem = editor.FindName("VariablesTab");
            ((ListBox)editor.FindName("VariableList")).SelectedIndex = 0;
            var url = (TextBox)editor.FindName("VariableUrl");
            var regex = (TextBox)editor.FindName("VariableRegex");
            Layout(root, 1500, 800);
            var matchNumber = (TextBox)editor.FindName("RegexMatchNumber");
            if (matchNumber.Text != "1") throw new Exception("Legacy regex did not default to first match.");
            matchNumber.SetCurrentValue(TextBox.TextProperty, "0");
            matchNumber.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            if (!Validation.GetHasError(matchNumber)) throw new Exception("Invalid match number not marked.");
            matchNumber.SetCurrentValue(TextBox.TextProperty, "3");
            matchNumber.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            if (Validation.GetHasError(matchNumber)) throw new Exception("Valid match number marked invalid.");
            ((System.Windows.Controls.Primitives.RepeatButton)editor.FindName("RegexMatchDown")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (matchNumber.Text != "2") throw new Exception("Match number step button failed.");

            var header = (AdaptiveDockPanel)editor.FindName("VariableHeader");
            var methods = (WrapPanel)editor.FindName("ExtractionMethods");
            foreach (var (theme, width, height, scale) in new[]
            {
                ("Light", 1500, 800, 1.25), ("Dark", 1240, 660, 1.5), ("Black", 930, 470, 2.0), ("Black", 480, 390, 1.0)
            })
            {
                applyTheme.Invoke(null, [app.Resources, Enum.Parse(appearance, theme)]);
                Layout(root, width, height);
                if (url.ActualWidth < 75 || regex.ActualWidth < 75)
                    throw new Exception($"Variable fields are unusable at {width} DIP: URL {url.ActualWidth}, regex {regex.ActualWidth}.");
                if (width == 480 && DockPanel.GetDock(header.Children[0]) != Dock.Top)
                    throw new Exception("The variable browser controls failed to reflow.");
                foreach (FrameworkElement method in methods.Children) Within(method, methods, "Extraction method");
                var preview = (FrameworkElement)editor.FindName("VariablePreviewHost");
                if (preview.ActualHeight < 30)
                    throw new Exception($"Variable preview lacks room: {preview.ActualHeight} DIP at {width} x {height}.");
                Capture(root, $"variables-{theme}-{width}", width, height, scale);
                Layout(mainRoot, Math.Max(640, width), Math.Max(420, height));
                foreach (FrameworkElement child in find.Children) Within(child, find, "Find control");
                Capture(mainRoot, $"jobs-{theme}-{width}", Math.Max(640, width), Math.Max(420, height), scale);
                Console.WriteLine($"PASS: {theme} at {width} x {height} logical pixels ({scale:P0} simulated DPI).");
            }
            // Resizing back to a wide window must restore the horizontal arrangement.
            Layout(root, 1500, 800);
            if (DockPanel.GetDock(header.Children[0]) != Dock.Right || url.ActualWidth < 600)
                throw new Exception("Widening the variable editor did not restore the original layout.");
            // Visit every remaining job-editor tab and the dashboard at the 200% equivalent size.
            foreach (TabItem tab in tabs.Items.OfType<TabItem>().Where(item => item.Visibility == Visibility.Visible && item != tabs.SelectedItem).ToArray())
            {
                tabs.SelectedItem = tab;
                Layout(root, 930, 470);
                var name = (tab.Header?.ToString() ?? "tab").Replace(' ', '-');
                if (tab.Content is FrameworkElement content && content.ActualHeight < 100)
                    throw new Exception($"Job editor tab {name} has no usable content area.");
                Capture(root, "editor-" + name, 930, 470, 2);
            }
            var preShell = (ComboBox)editor.FindName("PreShell");
            var preValidate = (Button)editor.FindName("ValidatePreCommandButton");
            if (preValidate.IsEnabled) throw new Exception("Batch scripts incorrectly enable C# validation.");
            preShell.SelectedValue = "CS";
            if (!preValidate.IsEnabled) throw new Exception("C# script validation was not enabled.");
            preShell.SelectedValue = "Python";
            if (preValidate.IsEnabled) throw new Exception("Python scripts incorrectly enable C# validation.");
            typeof(MainWindow).GetMethod("ShowDashboard", instance)!.Invoke(main, null);
            var cards = (ItemsControl)main.FindName("ProfileCards");
            if (cards.Items.Count == 0)
                throw new Exception("The dashboard audit fixture has no profile.");
            Layout(mainRoot, 640, 420);
            Capture(mainRoot, "dashboard-compact", 640, 420, 1);
            // Exercise the actual settings dialog without applying any changes.
            Exception? settingsError = null;
            main.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.Cast<Window>().Single(item => (item.Title == "Global settings" || item.Title.StartsWith("Profile settings - ")));
                try
                {
                    var layout = (Panel)dialog.Content;
                    var settingsTabs = layout.Children.OfType<TabControl>().Single();
                    dialog.Width = 780;
                    dialog.Height = 560;
                    settingsTabs.SelectedItem = settingsTabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Commands"));
                    Layout(layout, 760, 520);
                    var command = (DockPanel)((TabItem)settingsTabs.SelectedItem).Content;
                    var host = command.Children.OfType<ContentControl>().Last();
                    var pane = (DockPanel)host.Content;
                    var toolbar = pane.Children.OfType<WrapPanel>().Single();
                    foreach (FrameworkElement child in toolbar.Children) Within(child, toolbar, "Command toolbar");
                    Capture(layout, "settings-commands-760", 760, 520, 1);
                    settingsTabs.SelectedItem = settingsTabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Tools"));
                    Layout(layout, 760, 520);
                    Capture(layout, "settings-tools-760", 760, 520, 1);
                    settingsTabs.SelectedItem = settingsTabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Connection"));
                    Layout(layout, 760, 520);
                    var connection = (StackPanel)((ScrollViewer)((TabItem)settingsTabs.SelectedItem).Content).Content;
                    var password = connection.Children.OfType<PasswordBox>().Single();
                    if (!Equals(password.Background, app.Resources["Surface"]) || !Equals(password.Foreground, app.Resources["Text"]))
                        throw new Exception("Proxy password box is not themed.");
                }
                catch (Exception error) { settingsError = error; }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            main.Show();
            typeof(MainWindow).GetMethod("OpenSettings", instance)!.Invoke(main, [true]);
            if (settingsError is not null) throw settingsError;
            Console.WriteLine("PASS: responsive layouts and settings theme; no settings changed.");
        }
        finally { editor?.Close(); main.Close(); }
    }

    private static void CaptureDocumentationScreenshots(App app, string folder, string destination)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var assembly = typeof(MainWindow).Assembly;
        var theme = assembly.GetType("Ketarin.Desktop.Appearance")!;
        assembly.GetType("Ketarin.Desktop.Themes")!.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [app.Resources, Enum.Parse(theme, "Dark")]);
        Directory.CreateDirectory(destination);
        var job = new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
            new XElement("Name", "Example Tool"), new XElement("Category", "Utilities"),
            new XElement("SourceType", "GitHubRelease"),
            new XElement("GitHubRelease", new XElement("Repository", "https://github.com/example/tool"),
                new XElement("Asset", "tool-*-win64.zip")),
            new XElement("TargetPath", @"C:\Packages\Utilities\"), new XElement("Enabled", "true"));
        var path = Path.Combine(folder, "Example profile.xml");
        new XDocument(new XElement("Jobs", job,
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                new XElement("Name", "Example Viewer"), new XElement("Category", "Utilities"),
                new XElement("FixedDownloadUrl", "https://example.org/viewer.zip"), new XElement("TargetPath", @"C:\Packages\Utilities\")),
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                new XElement("Name", "Example Runtime"), new XElement("Category", "Runtimes"),
                new XElement("FixedDownloadUrl", "https://example.org/runtime.exe"), new XElement("TargetPath", @"C:\Packages\Runtimes\")))).Save(path);
        void Capture(Window window, string output, int width, int height)
        {
            // Render the actual WPF content offscreen, not a screenshot of the user's desktop.
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(destination, output));
            encoder.Save(stream);
        }

        var main = new MainWindow();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(main, [path]);
            if (main.FindName("ActivityPanel") is Expander activity) activity.Visibility = Visibility.Collapsed;
            Capture(main, "jobs.png", 1200, 660);
        }
        finally { main.Close(); }

        var editorType = assembly.GetType("Ketarin.Desktop.JobEditor")!;
        var editor = (Window)Activator.CreateInstance(editorType, instance, null,
            [job, false, new[] { "Utilities", "Runtimes" }], null)!;
        try { Capture(editor, "job-editor.png", 970, 690); }
        finally { editor.Close(); }
        Console.WriteLine("PASS: rendered synthetic documentation screenshots.");
    }
    private static void VerifyInstallLog()
    {
        var type = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.InstallLogView")!;
        var view = (ScrollViewer)Activator.CreateInstance(type)!;
        var rows = (StackPanel)view.Content;
        var app = new object();
        var other = new object();
        void Update(object key, string name, string status) => type.GetMethod("UpdateJob")!.Invoke(view, [key, name, status]);
        Action<string> Step(object key, string text) => (Action<string>)type.GetMethod("BeginStep")!.Invoke(view, [key, text])!;
        void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Expander[] Children(StackPanel panel) => panel.Children.OfType<Expander>().ToArray();

        Update(app, "App", "Installing");
        var first = Step(app, "Setup step 1/2: Copy {file} -> target");
        first(@"Copy C:\fixture\one.zip -> C:\fixture\target.zip");
        var second = Step(app, "Setup step 2/2: Run script");
        second("script output");
        first("first step extra output");
        Update(app, "App", "Setup complete");
        Update(other, "App", "Installing"); // Duplicate names must not merge jobs.
        Step(other, "Setup step 1/1: Start")("other output");
        var jobs = Children(rows);
        var steps = Children((StackPanel)jobs[0].Content);
        var otherSteps = Children((StackPanel)jobs[1].Content);
        if (jobs.Length != 2 || steps.Length != 2 || otherSteps.Length != 1 ||
            jobs.Concat(steps).Concat(otherSteps).Any(row => row.IsExpanded))
            throw new Exception("Each job should occupy exactly one collapsed row by default.");
        if (!((TextBlock)jobs[0].Header).Inlines.OfType<System.Windows.Documents.Run>().Any(run => run.Text.Contains("App: Setup complete")) ||
            ((TextBlock)steps[0].Header).Text != "Setup step 1/2: Copy {file} -> target")
            throw new Exception("Job status or step summary was lost.");
        var firstBody = (TextBox)steps[0].Content;
        var secondBody = (TextBox)steps[1].Content;
        if (!firstBody.Text.Contains("one.zip") || !firstBody.Text.Contains("extra output") ||
            firstBody.Text.Contains("script output") || secondBody.Text.Contains("extra output"))
            throw new Exception("Step outputs were not isolated.");
        jobs[0].IsExpanded = true;
        if (jobs[1].IsExpanded || steps.Any(row => row.IsExpanded))
            throw new Exception("Expanding a job should reveal only its step summaries.");
        Click((MenuItem)view.ContextMenu.Items[0]);
        if (jobs.Concat(steps).Concat(otherSteps).Any(row => !row.IsExpanded))
            throw new Exception("Expand all did not expand every nested row.");
        type.GetMethod("AddJobActivity")!.Invoke(view, [other, "new detail"]);
        if (!Children((StackPanel)jobs[1].Content).Last().IsExpanded)
            throw new Exception("Expand all did not apply to later details.");
        Click((MenuItem)firstBody.ContextMenu.Items[1]);
        if (jobs.Concat(steps).Concat(Children((StackPanel)jobs[1].Content)).Any(row => row.IsExpanded))
            throw new Exception("Collapse all did not collapse every nested row.");
        type.GetMethod("AddFailure")!.Invoke(view, [other, "App", "App: error"]);
        var failure = Children((StackPanel)jobs[1].Content).Last();
        if (Children(rows).Length != 2 || !jobs[1].IsExpanded || !failure.IsExpanded || !otherSteps[0].IsExpanded ||
            !((TextBlock)jobs[1].Header).Inlines.OfType<System.Windows.Documents.Run>().Any(run => run.Text.Contains("App: error")) ||
            !((TextBox)failure.Content).Text.Contains("App: error"))
            throw new Exception("Installation failure summary not visible or detailed output lost.");
        Console.WriteLine("PASS: one collapsed row per job, nested independent steps, recursive expansion and failure visibility.");
    }

    private static void VerifyWebView2(string folder)
    {
        var service = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.BrowserPageService")!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var profile = Path.Combine(folder, "WebView2");
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", profile);
        var owned = new Dictionary<int, System.Diagnostics.Process>();
        void Observe()
        {
            if (service.GetField("environment", flags)!.GetValue(null) is not Microsoft.Web.WebView2.Core.CoreWebView2Environment env) return;
            if (!string.Equals(env.UserDataFolder, profile, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Unexpected WebView2 profile.");
            foreach (var info in env.GetProcessInfos())
            {
                if (owned.ContainsKey(info.ProcessId)) continue;
                try
                {
                    var process = System.Diagnostics.Process.GetProcessById(info.ProcessId);
                    _ = process.SafeHandle; // Retain the observed process identity across PID reuse.
                    owned.Add(process.Id, process);
                }
                catch (ArgumentException) { } // Process exited during enumeration.
                catch (InvalidOperationException) { }
            }
        }
        void AssertIdle(string scenario)
        {
            if (owned.Count == 0) throw new Exception("No browser processes observed.");
            var deadline = elapsed.Elapsed + TimeSpan.FromSeconds(8);
            while (owned.Values.Any(p => !p.HasExited) && elapsed.Elapsed < deadline) Wait(Task.Delay(100));
            var live = owned.Values.Where(p => !p.HasExited).Select(p => p.Id).ToArray();
            Console.WriteLine($"{scenario}: WebView2 PIDs [{string.Join(",", owned.Keys)}], remaining [{string.Join(",", live)}].");
            if (live.Length != 0 || Application.Current.Windows.Count != 0)
                throw new Exception($"Browser workers still active after {scenario}.");
            foreach (var process in owned.Values) process.Dispose();
            owned.Clear();
        }
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var package = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(package, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(zip.CreateEntry("fixture.txt").Open()))
                writer.Write("local-browser-download");
        var packageBytes = package.ToArray();
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int leakedRequests = 0;
        async Task Serve(System.Net.Sockets.TcpClient socket)
        {
            using (socket)
            try
            {
                using var stream = socket.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var request = await reader.ReadLineAsync(stop.Token);
                if (request is null) return;
                var requestHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } line)
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0) requestHeaders[line[..colon]] = line[(colon + 1)..].Trim();
                }
                var body = "";
                if (requestHeaders.TryGetValue("Content-Length", out var length) && int.TryParse(length, out var size) && size > 0)
                {
                    var chars = new char[size];
                    await reader.ReadBlockAsync(chars.AsMemory(), stop.Token);
                    body = new string(chars);
                }
                await Application.Current.Dispatcher.InvokeAsync(Observe, DispatcherPriority.Normal, stop.Token);
                if (request.Contains("/cancel ")) cancelStarted.TrySetResult();
                if (request.Contains("/stall ") || request.Contains("/cancel "))
                {
                    await Task.Delay(Timeout.Infinite, stop.Token);
                    return;
                }
                if (request.Contains("/failure "))
                {
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    return;
                }
                var slow = request.Contains("/slow ");
                var json = request.Contains("/api ");
                var redirect = request.Contains("/redirect ");
                var leaked = request.Contains("/unexpected ");
                if (leaked) Interlocked.Increment(ref leakedRequests);
                if (redirect)
                {
                    var message = $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://localhost:{port}/unexpected\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(message), stop.Token);
                    return;
                }
                if (json)
                {
                    var ok = request.StartsWith("POST ") && body == """{"value":17}""" &&
                        requestHeaders.GetValueOrDefault("X-Fixture") == "yes" &&
                        requestHeaders.GetValueOrDefault("Content-Type", "").StartsWith("application/json") &&
                        requestHeaders.GetValueOrDefault("Cookie", "").Contains("browser_fixture=shared");
                    var payload = System.Text.Encoding.UTF8.GetBytes(ok ? """{"version":"17","passed":true}""" : """{"passed":false}""");
                    var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), stop.Token);
                    await stream.WriteAsync(payload, stop.Token);
                    return;
                }
                var download = slow || request.Contains("/download ");
                if (download) Console.WriteLine($"Local browser requested fixture download after {elapsed.Elapsed.TotalSeconds:F1}s.");
                var bytes = download ? packageBytes : System.Text.Encoding.UTF8.GetBytes(
                    "<html><body><span id='result'></span><script>document.getElementById('result').textContent='rendered-local';</script></body></html>");
                var headers = $"HTTP/1.1 200 OK\r\nContent-Type: {(download ? "application/zip" : "text/html")}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n" +
                    (download ? "Content-Disposition: attachment; filename=fixture.zip\r\nETag: \"fixture\"\r\n" : !request.Contains("/page ") ? "" : "Set-Cookie: browser_fixture=shared; Path=/; SameSite=None; Secure\r\nSet-Cookie: browser_lax=shared; Path=/; SameSite=Lax\r\n") + "\r\n";
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headers), stop.Token);
                if (slow)
                {
                    await stream.WriteAsync(bytes.AsMemory(0, 1), stop.Token);
                    slowStarted.TrySetResult();
                    await releaseSlow.Task.WaitAsync(stop.Token);
                    await stream.WriteAsync(bytes.AsMemory(1), stop.Token);
                }
                else await stream.WriteAsync(bytes, stop.Token);
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        var server = Task.Run(async () =>
        {
            var requests = new List<Task>();
            try
            {
                while (!stop.IsCancellationRequested)
                    requests.Add(Serve(await listener.AcceptTcpClientAsync(stop.Token)));
            }
            finally { await Task.WhenAll(requests); }
        });
        void Wait(Task task)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { Observe(); if (task.IsCompleted || stop.IsCancellationRequested) frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            if (!task.IsCompleted) throw new TimeoutException("WebView2 local runtime fixture timed out.");
            task.GetAwaiter().GetResult();
        }
        try
        {
            var method = service.GetMethod("ReadAsync", flags)!;
            var requestType = method.GetParameters()[0].ParameterType;
            var headerType = requestType.Assembly.GetType("RequestHeader")!;
            Task<string> Request(string path, string verb, byte[]? body, params (string Name, string Value)[] fields)
            {
                var headers = Array.CreateInstance(headerType, fields.Length);
                for (var i = 0; i < fields.Length; i++)
                    headers.SetValue(Activator.CreateInstance(headerType, fields[i].Name, fields[i].Value), i);
                var request = Activator.CreateInstance(requestType, new Uri($"http://127.0.0.1:{port}/{path}"), verb, body, headers)!;
                return (Task<string>)method.Invoke(null, [request, 0, TimeSpan.FromSeconds(15), stop.Token])!;
            }
            var read = Request("page", "GET", null);
            Wait(read);
            if (!read.Result.Contains("rendered-local")) throw new Exception("WebView2 did not execute local JavaScript.");
            Console.WriteLine($"PASS: local WebView2 navigation and JavaScript ({elapsed.Elapsed.TotalSeconds:F1}s).");
            AssertIdle("render");
            var preview = new Microsoft.Web.WebView2.Wpf.WebView2();
            var window = new Window { Content = preview, ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000 };
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            Wait((Task)service.GetMethod("InitializePreviewAsync", flags)!.Invoke(null, [window, preview])!);
            Wait(Request("another", "GET", null));
            if (preview.CoreWebView2 is null || !owned.Values.Any(p => !p.HasExited))
                throw new Exception("A completed job closed the open preview.");
            window.Close();
            Wait(closed.Task);
            AssertIdle("preview and shared render");
            var post = Request("api", "POST", """{"value":17}"""u8.ToArray(), ("X-Fixture", "yes"), ("Content-Type", "application/json"));
            Wait(post);
            if (post.Result != """{"version":"17","passed":true}""") throw new Exception($"WebView2 POST, headers, shared cookies, or raw JSON response failed: {post.Result}");
            AssertIdle("shared cookie POST");
            var redirected = Request("redirect", "POST", "fixture"u8.ToArray(), ("X-Fixture", "yes"));
            try { Wait(redirected); throw new Exception("WebView2 accepted a cross-origin POST redirect."); }
            catch (IOException error) when (error.Message.Contains("cross-origin")) { }
            AssertIdle("blocked redirect");
            if (leakedRequests != 0) throw new Exception("WebView2 sent a request to the blocked origin.");
            Console.WriteLine("PASS: actual WebView2 POST, headers, cookies, JSON and cross-origin guard.");
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_WEBVIEW2_REQUESTS_ONLY") == "1") return;
            var target = Path.Combine(folder, "browser-fixture.zip");
            var download = (Task<(string? EntityTag, DateTimeOffset? Modified)>)service.GetMethod("DownloadAsync", flags)!.Invoke(null,
                [new Uri($"http://127.0.0.1:{port}/download"), target, stop.Token, null])!;
            Wait(download);
            AssertIdle("download");
            if (!File.ReadAllBytes(target).SequenceEqual(packageBytes)) throw new Exception("WebView2 download did not save the expected bytes.");
            if (download.Result.EntityTag is { } tag && tag != "\"fixture\"") throw new Exception("WebView2 download returned the wrong ETag.");
            Console.WriteLine("PASS: actual WebView2 runtime rendered JavaScript and downloaded a local fixture.");

            Uri Local(string path) => new($"http://127.0.0.1:{port}/{path}");
            var probe = service.GetMethod("ProbeAsync", flags)!;
            var metadata = (Task<HttpResponseMessage>)probe.Invoke(null, [Local("page"), TimeSpan.FromSeconds(10), stop.Token])!;
            Wait(metadata);
            using (var response = metadata.Result) response.EnsureSuccessStatusCode();
            AssertIdle("metadata");
            try
            {
                Wait((Task)probe.Invoke(null, [Local("stall"), TimeSpan.FromSeconds(2), stop.Token])!);
                throw new Exception("Stalled metadata request succeeded.");
            }
            catch (TimeoutException) when (!stop.IsCancellationRequested) { }
            AssertIdle("timeout");

            var direct = Assembly.Load("Ketarin.Core").GetType("DirectDownload")!;
            var callback = direct.GetProperty("BrowserDownload", flags)!;
            callback.SetValue(null, service.GetMethod("DownloadAsync", flags)!.CreateDelegate(callback.PropertyType));
            Task Job(string path, string file, CancellationToken token)
            {
                var job = new XElement("ApplicationJob", new XElement("Name", file),
                    new XElement("FixedDownloadUrl", Local(path).AbsoluteUri), new XElement("UseWebView2", true));
                var settings = new XElement("DownloadSettings", new XElement("RetryCount", 0),
                    new XElement("ConnectionTimeout", path == "stall" ? 2 : 20));
                _ = new XDocument(new XElement("Jobs", settings, job));
                var run = direct.GetMethod("RunAsync", BindingFlags.Static | BindingFlags.Public)!;
                var args = run.GetParameters().Select(p => p.Name switch
                {
                    "job" => (object)job, "output" => Path.Combine(folder, file), "runHooks" => false,
                    "cancellationToken" => token, "force" => true, _ => p.DefaultValue
                }).ToArray();
                return Task.Run(() => (Task)run.Invoke(null, args)!);
            }
            try
            {
                Wait(Job("failure", "failed.zip", stop.Token));
                throw new Exception("Failed download succeeded.");
            }
            catch (IOException e) when (e.Message.Contains("404")) { }
            AssertIdle("HTTP failure");
            try
            {
                Wait(Job("stall", "stalled.zip", stop.Token));
                throw new Exception("Stalled job succeeded.");
            }
            catch (TimeoutException error) when (error.Message.Contains("Browser download stalled")) { }
            AssertIdle("job timeout");

            for (int repeat = 0; repeat < 3; ++repeat)
            {
                var file = $"repeat-{repeat}.zip";
                Wait(Job("download", file, stop.Token));
                if (!File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(packageBytes))
                    throw new Exception("Repeated browser job returned different bytes.");
            }
            AssertIdle("three repeated jobs");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var first = Job("slow", "first.zip", cancel.Token);
            Wait(Task.WhenAny(slowStarted.Task, first));
            if (first.IsCompleted) throw new Exception("Slow transfer ended prematurely.", first.Exception);
            using var other = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var cancelled = Job("cancel", "cancelled.zip", other.Token);
            Wait(Task.WhenAny(cancelStarted.Task, cancelled));
            if (cancelled.IsCompleted) throw new Exception("Second job ended before cancellation.", cancelled.Exception);
            other.Cancel();
            try { Wait(cancelled); throw new Exception("Cancelled parallel download succeeded."); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            var second = Job("download", "second.zip", stop.Token);
            Wait(second);
            if (first.IsCompleted || !File.ReadAllBytes(Path.Combine(folder, "second.zip")).SequenceEqual(packageBytes)
                || !owned.Values.Any(p => !p.HasExited))
                throw new Exception("Concurrent profile downloads did not retain the active browser.");
            cancel.Cancel();
            try { Wait(first); throw new Exception("Cancelled download succeeded."); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            releaseSlow.TrySetResult();
            AssertIdle("concurrent profiles and cancellation");
            Console.WriteLine("PASS: active browser survived the other profile completing.");
        }
        finally
        {
            service.GetMethod("CloseSession", flags)!.Invoke(null, null);
            if (owned.Count != 0 && !stop.IsCancellationRequested) Wait(Task.Delay(1500));
            foreach (var process in owned.Values) process.Dispose();
            stop.Cancel();
            listener.Stop();
            try { server.GetAwaiter().GetResult(); } catch (OperationCanceledException) { } catch (System.Net.Sockets.SocketException) { }
        }
    }
    private static void VerifyVariableRequestDialog()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var job = XElement.Parse("""
            <ApplicationJob><Name>Request fixture</Name><Variables><item><key><string>version</string></key>
            <value><UrlVariable><VariableType>RegularExpression</VariableType><Url>https://example.invalid/</Url><Regex>(.*)</Regex>
            <PostData>version=17</PostData><UseBrowser>true</UseBrowser></UrlVariable></value></item></Variables></ApplicationJob>
            """);
        var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [job, false, null], null)!;
        Exception? fault = null;
        try
        {
            editor.Show();
            ((TabControl)editor.FindName("EditorTabs")).SelectedItem = editor.FindName("VariablesTab");
            var list = (ListBox)editor.FindName("VariableList");
            list.SelectedIndex = 0;
            editor.UpdateLayout();
            object row = list.SelectedItem!;
            XElement Definition() => (XElement)row.GetType().GetProperty("Variable", flags)!.GetValue(row)!;
            var before = new XElement(Definition());
            foreach (var apply in new[] { false, true })
            {
                editor.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "Request settings");
                    try
                    {
                        var layout = (DockPanel)dialog.Content;
                        var top = layout.Children.OfType<StackPanel>().Single();
                        var method = top.Children.OfType<StackPanel>().Single().Children.OfType<ComboBox>().Single();
                        var body = layout.Children.OfType<Grid>().Single().Children.OfType<DockPanel>().Single();
                        var type = body.Children.OfType<StackPanel>().Single().Children.OfType<ComboBox>().Single();
                        var text = body.Children.OfType<Grid>().Single().Children.OfType<TextBox>().Single();
                        if (!Equals(method.SelectedItem, "POST") || !Equals(type.SelectedItem, "Form"))
                            throw new Exception("Existing POST form was not selected in the dialog.");
                        type.SelectedItem = "JSON";
                        text.Text = """{"v":"{version}"}""";
                        var buttons = layout.Children.OfType<DockPanel>().Single();
                        if (!buttons.Children.OfType<Button>().Any(b => Equals(b.Content, "Copy cURL")))
                            throw new Exception("Request dialog has no Copy cURL button.");
                        var action = buttons.Children.OfType<Button>().Single(b => Equals(b.Content, apply ? "Apply" : "Cancel"));
                        if (apply) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else dialog.DialogResult = false;
                    }
                    catch (Exception error) { fault = error; dialog.Close(); }
                });
                typeof(JobEditor).GetMethod("EditVariableRequest", flags)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                if (fault is not null) throw fault;
                if (!apply && !XNode.DeepEquals(before, Definition())) throw new Exception("Cancel modified the request.");
                if (apply && ((string?)Definition().Element("HttpRequest")?.Element("BodyType") != "JSON"
                    || (string?)Definition().Element("HttpRequest")?.Element("Body") != """{"v":"{version}"}"""))
                    throw new Exception("Applying the JSON request did not preserve the configured body.");
            }
            var preview = (DockPanel)((ContentControl)editor.FindName("VariablePreviewHost")).Content;
            var page = preview.Children.OfType<TextBox>().Single(box => box.ContextMenu is not null);
            var menu = page.ContextMenu!;
            var create = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Create _regular expression from selection"));
            var type = row.GetType().GetProperty("Type")!;
            foreach (var mode in new[] { "RegularExpression", "StartEnd", "CssSelector", "JsonPath", "Textual", "RegularExpression" })
            {
                type.SetValue(row, mode);
                page.Text = "version";
                page.SelectAll();
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                var regex = mode == "RegularExpression";
                if (create.Visibility != (regex ? Visibility.Visible : Visibility.Collapsed) || create.IsEnabled != regex)
                    throw new Exception($"Unexpected regex creation menu state for {mode}.");
            }
            page.Select(0, 0);
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            if (create.IsEnabled) throw new Exception("Regex creation requires a selection.");
            Console.WriteLine("PASS: Request dialog opens from a legacy form, preserves cancel and applies JSON request settings with WebView2 enabled.");
        }
        finally { editor.Close(); }
    }

    private static void VerifyShortcutDialog()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var job = new XElement("ApplicationJob", new XElement("Name", "Shortcut fixture"));
        var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [job, false, null], null)!;
        var step = new XElement("SetupInstruction", new XAttribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"), "CreateShortcutInstruction"));
        var before = new XElement(step);
        try
        {
            editor.Show();
            foreach (var apply in new[] { false, true })
            {
                editor.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Create shortcut");
                    try
                    {
                        var layout = (DockPanel)dialog.Content;
                        var panel = (StackPanel)layout.Children.OfType<ScrollViewer>().Single().Content;
                        var footer = layout.Children.OfType<StackPanel>().Single();
                        dialog.SizeToContent = SizeToContent.Manual;
                        dialog.Height = 320;
                        dialog.UpdateLayout();
                        var scroll = layout.Children.OfType<ScrollViewer>().Single();
                        if (scroll.ExtentHeight <= scroll.ViewportHeight ||
                            footer.TransformToAncestor(layout).TransformBounds(new Rect(0, 0, footer.ActualWidth, footer.ActualHeight)).Bottom > layout.ActualHeight + 1)
                            throw new Exception("Compact setup form did not retain a visible Apply/Cancel footer.");
                        var choices = panel.Children.OfType<CheckBox>().ToArray();
                        if (choices.Length != 4) throw new Exception("Shortcut location options missing.");
                        choices[0].IsChecked = false;
                        choices[1].IsChecked = true;
                        choices[2].IsChecked = true;
                        choices[3].IsChecked = false;
                        if (apply)
                            footer.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                var applied = (bool)typeof(JobEditor).GetMethod("ShowSetupFields", flags)!.Invoke(editor, [step])!;
                if (applied != apply) throw new Exception("Shortcut dialog result did not match.");
                if (!apply && !XNode.DeepEquals(step, before)) throw new Exception("Shortcut cancel changed XML.");
            }
            if ((bool?)step.Element("StartMenu") != false || (bool?)step.Element("UserDesktop") != true
                || (bool?)step.Element("PublicDesktop") != true || (bool?)step.Element("Overwrite") != false
                || (string?)step.Element("ShortcutName") != "{appname}" || (string?)step.Element("Target") != "{file}")
                throw new Exception("Shortcut form values did not persist correctly.");
            foreach (var accept in new[] { false, true })
            {
                var fixture = XElement.Parse("""
                    <ApplicationJob>
                      <Name>Shortcut fixture</Name>
                      <Variables><item><key><string>release</string></key>
                        <value><UrlVariable><VariableType>Textual</VariableType><TextualContent>2</TextualContent></UrlVariable></value>
                      </item></Variables>
                      <SetupInstructions>
                        <SetupInstruction xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="CreateShortcutInstruction">
                          <ShortcutName>Tool {release}</ShortcutName>
                          <Target>C:\Tool.exe</Target>
                          <WorkingDirectory>C:\{release}</WorkingDirectory>
                          <IconPath>C:\{release:toupper}\{releaseNotes}.ico</IconPath>
                          <IconIndex>{release}</IconIndex>
                        </SetupInstruction>
                      </SetupInstructions>
                    </ApplicationJob>
                    """);
                var renameEditor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [fixture, false, null], null)!;
                try
                {
                    renameEditor.Show();
                    var variable = ((ListBox)renameEditor.FindName("VariableList")).Items.Cast<object>().Single();
                    variable.GetType().GetProperty("Name")!.SetValue(variable, "tag");
                    var asked = false;
                    typeof(JobEditor).GetMethod("UpdateRenamedVariableReferences", flags)!.Invoke(renameEditor,
                        [(Func<bool>)(() => { asked = true; return accept; })]);
                    var edited = (XElement)typeof(JobEditor).GetProperty("Job", flags)!.GetValue(renameEditor)!;
                    var expected = fixture.Descendants("SetupInstruction").Single().ToString();
                    if (accept) expected = expected.Replace("{release}", "{tag}").Replace("{release:", "{tag:");
                    if (!asked || edited.Descendants("SetupInstruction").Single().ToString() != expected)
                        throw new Exception($"Shortcut rename failed (accept={accept}, prompted={asked}).");
                }
                finally { renameEditor.Close(); }
            }
            Console.WriteLine("PASS: shortcut editor destinations, defaults, Apply, Cancel and variable renames.");
        }
        finally { editor.Close(); }
    }

    private static void VerifySilentArgumentsDialog()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var job = new XElement("ApplicationJob", new XElement("Name", "Silent detector"));
        var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [job, false, null], null)!;
        var step = new XElement("SetupInstruction", new XAttribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"), "StartProcessInstruction"),
            new XElement("FileName", "{file}"), new XElement("Parameters", "/existing"));
        var before = new XElement(step);
        var found = false;
        try
        {
            editor.Show();
            editor.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "StartProcess");
                try
                {
                    var layout = (DockPanel)dialog.Content;
                    var panel = (StackPanel)layout.Children.OfType<ScrollViewer>().Single().Content;
                    var labels = panel.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>())
                        .Select(button => Convert.ToString(button.Content) ?? "").ToArray();
                    found = labels.Any(label => label.Contains("Detect silent arguments", StringComparison.Ordinal))
                        && labels.Any(label => label.Contains("Insert silent argument", StringComparison.Ordinal));
                    Console.WriteLine("Setup argument controls: " + string.Join("; ", labels));
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var applied = (bool)typeof(JobEditor).GetMethod("ShowSetupFields", flags)!.Invoke(editor, [step])!;
            if (!found || applied || !XNode.DeepEquals(before, step)) throw new Exception($"Silent argument buttons or cancel behavior was incorrect. Found={found}, applied={applied}, equal={XNode.DeepEquals(before, step)}.");
            Console.WriteLine("PASS: Start process dialog includes detection and manual presets; cancel preserves arguments.");
        }
        finally { editor.Close(); }
    }

    private static void VerifyRenderCaches()
    {
        var type = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.JobIcons")!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var add = type.GetMethod("RememberFileIcon", flags)!;
        var icons = (System.Collections.IDictionary)type.GetField("Files", flags)!.GetValue(null)!;
        var capacity = (int)type.GetField("FileIconCacheCapacity", flags)!.GetRawConstantValue()!;
        var image = new DrawingImage();
        image.Freeze();
        for (var i = 0; i < capacity * 2; i++)
            add.Invoke(null, [$"synthetic-{i}", image]);
        if (icons.Count != capacity || icons.Contains("synthetic-0") || !icons.Contains($"synthetic-{capacity * 2 - 1}"))
            throw new Exception("File icon cache did not evict old entries.");
        add.Invoke(null, [$"synthetic-{capacity}", image]);
        add.Invoke(null, ["synthetic-new", image]);
        if (!icons.Contains($"synthetic-{capacity}") || icons.Contains($"synthetic-{capacity + 1}"))
            throw new Exception("File icon cache did not preserve recently accessed entries.");

        var progress = new JobProgressCell { Active = true, Label = "Fetching", Indeterminate = true };
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var render = typeof(JobProgressCell).GetMethod("OnRender", instance)!;
        var cache = typeof(JobProgressCell).GetField("labelText", instance)!;
        var geometry = typeof(JobProgressCell).GetField("trackGeometry", instance)!;
        void Render(double width)
        {
            progress.Measure(new Size(width, 18));
            progress.Arrange(new Rect(0, 0, width, 18));
            using var drawing = new DrawingVisual().RenderOpen();
            render.Invoke(progress, [drawing]);
        }
        Render(120);
        var label = cache.GetValue(progress);
        var track = geometry.GetValue(progress);
        Render(120);
        if (label is null || track is null || !ReferenceEquals(label, cache.GetValue(progress)) || !ReferenceEquals(track, geometry.GetValue(progress)))
            throw new Exception("Stable progress frame did not reuse render resources.");
        progress.Label = "Downloading";
        Render(120);
        if (ReferenceEquals(label, cache.GetValue(progress))) throw new Exception("Progress label cache ignored label change.");
        Render(140);
        if (ReferenceEquals(track, geometry.GetValue(progress))) throw new Exception("Progress geometry cache ignored resize.");
        var reportDownload = typeof(JobProgressCell).GetMethod("ReportDownload", instance)!;
        var reportStage = typeof(JobProgressCell).GetMethod("ReportStage", instance)!;
        reportDownload.Invoke(progress, [524288L, 1048576L]);
        if (progress.Label != "512 KB / 1 MB - 50%" || progress.Indeterminate ||
            progress.Value != 524288 || progress.Maximum != 1048576)
            throw new Exception("Plugin progress did not report the same size and percentage as job progress.");
        reportDownload.Invoke(progress, [1048576L, null]);
        if (progress.Label != "1 MB received" || !progress.Indeterminate)
            throw new Exception("Unknown-size plugin download did not animate with received bytes.");
        reportStage.Invoke(progress, ["Verifying...", true]);
        if (!progress.Indeterminate || progress.Label != "Verifying...")
            throw new Exception("Verification did not switch to indeterminate progress.");
        progress.Label = "";
        progress.Indeterminate = false;
        progress.Maximum = 8;
        progress.Value = 2;
        progress.Measure(new Size(200, 16));
        progress.Arrange(new Rect(0, 0, 200, 16));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) render.Invoke(progress, [dc]);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 16, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[200 * 16 * 4];
        bitmap.CopyPixels(pixels, 200 * 4, 0);
        Color At(int x) => Color.FromRgb(pixels[(8 * 200 + x) * 4 + 2], pixels[(8 * 200 + x) * 4 + 1], pixels[(8 * 200 + x) * 4]);
        if (At(25) != ((SolidColorBrush)progress.Fill).Color || At(75) != Color.FromRgb(39, 39, 39))
            throw new Exception("Shared renderer did not scale the filled portion to 2 of 8 jobs.");

        var main = new MainWindow();
        try
        {
            var template = ((ItemsControl)main.FindName("ProfileCards")).ItemTemplate;
            var card = (Border)template.LoadContent();
            var grid = (Grid)card.Child;
            var dashboardBar = grid.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<JobProgressCell>()).Single();
            var profileType = typeof(MainWindow).GetNestedType("Profile", BindingFlags.NonPublic)!;
            var profile = Activator.CreateInstance(profileType, ["fixture.xml", null])!;
            profileType.GetMethod("Report")!.Invoke(profile, [2, 8, "Checking - 2/8"]);
            card.DataContext = profile;
            card.Measure(new Size(640, 80));
            card.Arrange(new Rect(0, 0, 640, 80));
            card.UpdateLayout();
            if (dashboardBar.Value != 2 || dashboardBar.Maximum != 8 || dashboardBar.Label != "Checking - 2/8" || dashboardBar.Height != 16)
                throw new Exception("Profile card is not using the shared progress control and job count bindings.");
            var settings = new Window();
            var apply = new Button();
            var close = new Button();
            var panels = new[] { new StackPanel(), new StackPanel() };
            typeof(MainWindow).GetMethod("AddMegatoolsSettings", instance)!.Invoke(main, [panels[0], settings, apply, close, panels[1]]);
            typeof(MainWindow).GetMethod("AddSevenZipSettings", instance)!.Invoke(main, [panels[1], settings, apply, close, panels[0]]);
            foreach (var panel in panels)
                if (panel.Children.OfType<JobProgressCell>().Single().Height != 16 || panel.Children.OfType<ProgressBar>().Any())
                    throw new Exception("Plugin settings are not using the shared progress control.");
        }
        finally { main.Close(); }
        Console.WriteLine("PASS: bounded file-icon cache, shared progress rendering and profile/plugin controls.");
    }

    private static void VerifyPrioritization(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var blockHead = false;
        var planningEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planningRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Serve(System.Net.Sockets.TcpClient connection)
        {
            using (connection)
            try
            {
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var line = await reader.ReadLineAsync(timeout.Token);
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                if (line is null) return;
                var head = line.StartsWith("HEAD ");
                var name = line.Split(' ')[1].TrimStart('/');
                if (!head)
                    starts.Enqueue(name);
                if (name == "B.bin" && head && !planningRelease.Task.IsCompleted)
                {
                    planningEntered.TrySetResult();
                    await planningRelease.Task.WaitAsync(timeout.Token);
                }
                if (name == "A.bin" && (blockHead ? head : !head))
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(timeout.Token);
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 7\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
                if (!head) await stream.WriteAsync("package"u8.ToArray(), timeout.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { }
        }
        var server = Task.Run(async () =>
        {
            try
            {
                while (!timeout.IsCancellationRequested)
                {
                    var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                    _ = Task.Run(() => Serve(connection));
                }
            }
            catch (OperationCanceledException) { }
        });
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual };
        var session = window;
        object? Invoke(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(session, args);
        T Field<T>(string name) => (T)typeof(MainWindow).GetField(name, flags)!.GetValue(session)!;
        void Wait(Task task)
        {
            var awaited = task.WaitAsync(timeout.Token);
            var frame = new DispatcherFrame();
            awaited.ContinueWith(_ => window.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            if (!awaited.IsCompleted) Dispatcher.PushFrame(frame);
            awaited.GetAwaiter().GetResult();
        }
        Task? run = null;
        try
        {
            Field<DispatcherTimer>("scheduleTimer").Stop();
            var useSecondary = Environment.GetEnvironmentVariable("KETARIN_TEST_WORKER_ICONS") == "1";
            var path = Path.Combine(folder, useSecondary ? "priority.db" : "priority.xml");
            var names = new[] { "A", "B", "C", "D" };
            var fixture = new XDocument(new XElement("Jobs", new XElement("DownloadSettings", new XElement("ThreadCount", 1), new XElement("CheckThreadCount", 1), new XElement("RetryCount", 0)),
                names.Select(name => new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                    new XElement("Name", name), new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/{name}.bin"),
                    new XElement("TargetPath", name == "B" ? folder + Path.DirectorySeparatorChar : Path.Combine(folder, name + ".bin"))))));
            if (useSecondary)
            {
                var save = Assembly.Load("Ketarin.Core").GetType("BackupFile")!.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic)!;
                save.Invoke(null, new object?[] { fixture, path, null });
                var firstPath = Path.Combine(folder, "first.db");
                save.Invoke(null, new object?[] { new XDocument(new XElement("Jobs")), firstPath, null });
                window.Show();
                Invoke("LoadBackup", firstPath);
                Invoke("ShowDashboard");
                Field<HashSet<string>>("profilePaths").Add(path);
                Invoke("RefreshProfiles");
                var profiles = Field<System.Collections.IDictionary>("profileRows");
                Invoke("OpenProfileRow", new Button { Tag = profiles[path] }, new RoutedEventArgs(Button.ClickEvent));
                session = Field<MainWindow>("displayedSession");
                if (session is null || ReferenceEquals(session, window)) throw new Exception("Secondary profile was not opened.");
            }
            else fixture.Save(path);
            if (!useSecondary) { window.Show(); Invoke("LoadBackup", path); }
            var grid = Field<DataGrid>("Jobs");
            var ordered = (Array)Invoke("JobsInSortOrder")!;
            if (ordered.Length != 4) throw new Exception("Priority fixture did not load all jobs.");
            Array First(int count)
            {
                var subset = Array.CreateInstance(ordered.GetType().GetElementType()!, count);
                Array.Copy(ordered, subset, count);
                return subset;
            }
            run = (Task)Invoke("UpdateRowsAsync", First(3), false, false, false, false, true, true, true, false)!;
            Wait(entered.Task);
            var activeProfile = typeof(MainWindow).GetProperty("ActiveProfileRow", flags)!.GetValue(session)!;
            string LatestBatch() => (string)activeProfile.GetType().GetProperty("LatestRun")!.GetValue(activeProfile)!;
            string Phase() => (string)activeProfile.GetType().GetProperty("ProgressText")!.GetValue(activeProfile)!;
            int Completed() => (int)activeProfile.GetType().GetProperty("Completed")!.GetValue(activeProfile)!;
            if (planningEntered.Task.IsCompleted || !Phase().StartsWith("Updating") || Completed() != 0)
                throw new Exception("First job did not begin transfer before later destination lookup: " + Phase());
            void Select(string name)
            {
                grid.UnselectAll();
                grid.SelectedItem = grid.Items.Cast<object>().Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), name));
                Invoke("UpdateDownloadedFileMenu", grid, new RoutedEventArgs());
            }
            void Append(string name, string command)
            {
                Select(name);
                var item = Field<MenuItem>(command);
                if (!item.IsEnabled) throw new Exception("Could not queue " + name + " via " + command);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Select(name);
                if (item.IsEnabled) throw new Exception("Already queued job can be added twice.");
            }
            Append("D", "UpdateSelectionAction");
            if (!Phase().Contains("0/4")) throw new Exception("Queue total did not increase: " + Phase());
            var prioritize = Field<MenuItem>("PrioritizeSelectedJobsAction");
            Select("A");
            if (prioritize.IsEnabled) throw new Exception("Running transfer was eligible for queue priority.");
            Select("D");
            if (!prioritize.IsEnabled) throw new Exception("Pending transfer did not enable queue priority.");
            prioritize.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!starts.SequenceEqual(new[] { "A.bin" })) throw new Exception("Priority interrupted the active download.");
            release.TrySetResult();
            Wait(planningEntered.Task);
            if (Completed() != 2 || !starts.SequenceEqual(new[] { "A.bin", "D.bin" }))
                throw new Exception("Completed jobs did not report before the slow later lookup: " + Phase());
            planningRelease.TrySetResult();
            Wait(run);
            if (!starts.SequenceEqual(new[] { "A.bin", "D.bin", "B.bin", "C.bin" }))
                throw new Exception("Actual HTTP transfer order was not prioritized: " + string.Join(", ", starts));
            if (names.Any(name => !File.Exists(Path.Combine(folder, name + ".bin"))))
                throw new Exception("A queued job did not complete.");
            void VerifyIcons(string expectedResult, string expectedBadge)
            {
                var icons = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.JobIcons")!;
                var kind = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.JobIndicator")!;
                var expected = icons.GetMethod("Get", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null,
                    new object?[] { Enum.Parse(kind, expectedBadge), null });
                foreach (var row in grid.Items.Cast<object>())
                {
                    var result = row.GetType().GetProperty("Result")!.GetValue(row);
                    var icon = row.GetType().GetProperty("Icon")!.GetValue(row);
                    grid.ScrollIntoView(row, grid.Columns[0]);
                    grid.UpdateLayout();
                    var cell = grid.Columns[0].GetCellContent(row);
                    Image? FindIcon(DependencyObject? node)
                    {
                        if (node is null) return null;
                        if (node is Image image) return image;
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                            if (FindIcon(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
                        return null;
                    }
                    var displayed = FindIcon(cell);
                    if (displayed is null || !ReferenceEquals(displayed.Source, expected))
                        throw new Exception($"Actual icon for {row.GetType().GetProperty("Name")!.GetValue(row)} did not match {expectedBadge}.");
                    if (!Equals(result, expectedResult) || !ReferenceEquals(icon, expected))
                        throw new Exception($"Expected {expectedResult} with {expectedBadge}, got {result} for {row.GetType().GetProperty("Name")!.GetValue(row)}.");
                }
            }
            VerifyIcons("Downloaded update", "Downloaded");
            if (!Phase().StartsWith("Finished") || Completed() != 4)
                throw new Exception("Completed update progress was incorrect: " + Phase());
            Select("D");
            if (prioritize.IsEnabled) throw new Exception("Completed batch left the priority menu enabled.");
            starts.Clear();
            if (useSecondary)
            {
                typeof(MainWindow).GetMethod("ShowDashboard", flags)!.Invoke(window, null);
                var dashboardRun = typeof(MainWindow).GetMethod("RunDashboardProfileAsync", flags, null,
                    new[] { activeProfile.GetType(), typeof(bool) }, null)!;
                run = (Task)dashboardRun.Invoke(window, new object[] { activeProfile, false })!;
                Wait(run);
                typeof(MainWindow).GetMethod("DisplayProfileSession", flags)!.Invoke(window, new object[] { session });
            }
            else
            {
                run = (Task)Invoke("UpdateRowsAsync", ordered, false, false, false, false, true, false, true, true)!;
                Wait(run);
            }
            VerifyIcons("Download check complete", "Success");
            if (!LatestBatch().Contains(" failed · ") || !LatestBatch().EndsWith("s"))
                throw new Exception("Full update did not report elapsed time after failures.");
            // A GET may be used to inspect metadata, even when no new file is saved.

            // Check All supports ordinary priority without changing the operation.
            starts.Clear();
            blockHead = true;
            entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run = (Task)Invoke("CheckJobsAsync", ordered, "No jobs", false, true)!;
            Wait(entered.Task);
            if (typeof(MainWindow).GetField("PrioritizeAsAction", flags) is not null)
                throw new Exception("Cross-operation priority menu is still present.");
            Select("A");
            if (prioritize.IsEnabled) throw new Exception("Active checks were eligible for priority.");
            Select("D");
            if (!prioritize.IsEnabled) throw new Exception("Pending check was not eligible for priority.");
            prioritize.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Select("C");
            var cancel = Field<MenuItem>("CancelSelectedJobsAction");
            if (!cancel.IsEnabled) throw new Exception("Pending check could not be canceled.");
            cancel.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var canceled = grid.SelectedItem;
            if (!Equals(canceled.GetType().GetProperty("Result")!.GetValue(canceled), "Canceled")
                || canceled.GetType().GetProperty("Indicator", flags)!.GetValue(canceled)?.ToString() != "File"
                || run.IsCompleted || Completed() != 0)
                throw new Exception("Queued cancellation did not update immediately while A was blocked.");
            release.TrySetResult();
            Wait(run);
            if (Completed() != 4 || !Equals(canceled.GetType().GetProperty("Result")!.GetValue(canceled), "Canceled"))
                throw new Exception("Queued cancellation was lost or disrupted the remaining checks.");
            if (!starts.IsEmpty) throw new Exception("Prioritizing a check unexpectedly downloaded a package.");
            Select("D");
            if (prioritize.IsEnabled) throw new Exception("Completed check left priority enabled.");

            var lastBatch = LatestBatch();
            // Start with one check, then queue three distinct actions through the actual menu.
            entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run = (Task)Invoke("CheckJobsAsync", First(1), "No jobs", true, false)!;
            Wait(entered.Task);
            Append("C", "CheckSelectedAction");
            Append("D", "ForceSelectionAction");
            Append("B", "CheckSelectedAction");
            release.TrySetResult();
            Wait(run);
            if (LatestBatch() != lastBatch)
                throw new Exception("Selected jobs overwrote the last full profile run.");
            if (Completed() != 4 || !starts.SequenceEqual(new[] { "D.bin" }))
                throw new Exception("Added actions lost their requested operation: " + Phase() + string.Join(",", starts));
            Select("D");

            // Successful metadata reuse can have no file at the newly resolved target.
            var selectedRow = grid.SelectedItem;
            var report = typeof(MainWindow).GetMethod("ReportBatchResult", BindingFlags.Static | BindingFlags.NonPublic)!;
            var indicator = selectedRow.GetType().GetProperty("Indicator", flags)!;
            report.Invoke(null, new object?[] { selectedRow, "Download check complete", null });
            if (indicator.GetValue(selectedRow)?.ToString() != "Success")
                throw new Exception("Unchanged download without a new output did not show success.");
            report.Invoke(null, new object?[] { selectedRow, "Failed: test", null });
            if (indicator.GetValue(selectedRow)?.ToString() != "Failure")
                throw new Exception("Failed download did not show failure.");
            Console.WriteLine("PASS: right-click priority dispatched the selected pending job next, preserved the active transfer and completed the entire batch.");
        }
        finally
        {
            planningRelease.TrySetResult();
            release.TrySetResult();
            if (run is { IsCompleted: false })
            {
                (typeof(MainWindow).GetField("operation", flags)!.GetValue(session) as CancellationTokenSource)?.Cancel();
                try { Wait(run); } catch (Exception) { }
            }
            timeout.Cancel();
            // The XML fixture is disposable; closing must not prompt to save its updated state.
            typeof(MainWindow).GetField("dirty", flags)!.SetValue(session, false);
            window.Close();
            try { server.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        }
    }

    private static void VerifyProfileCache(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindow);
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        var save = storage.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic)!;
        var window = new MainWindow { ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual };
        object? Get(MainWindow session, string name) => type.GetField(name, flags)!.GetValue(session);
        object? Invoke(MainWindow session, string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(session, args);
        var workers = (System.Collections.IDictionary)Get(window, "dashboardWorkers")!;
        var profiles = (System.Collections.IDictionary)Get(window, "profileRows")!;
        var paths = (HashSet<string>)Get(window, "profilePaths")!;
        var prefs = Get(window, "preferences")!;
        var limit = prefs.GetType().GetProperty("MaxCachedProfiles")!;
        var sharedId = Guid.NewGuid(); // Same job GUID in different profiles must not share status.
        string Make(int index)
        {
            var path = Path.Combine(folder, $"cache-{index}.db");
            var doc = new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XAttribute("Guid", sharedId),
                new XElement("Name", "Shared ID")), new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                new XElement("Name", "Pending size"))));
            if (index == 1)
                doc.Root!.Add(Enumerable.Range(0, 998).Select(i => new XElement("ApplicationJob",
                    new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", $"Cache item {i:D4}"))));
            save.Invoke(null, [doc, path, null]);
            paths.Add(path);
            return path;
        }
        void Drain()
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            window.UpdateLayout();
        }
        MainWindow Navigate(string path)
        {
            Invoke(window, "OpenProfileRow", new Button { Tag = profiles[path] }, new RoutedEventArgs(Button.ClickEvent));
            Drain();
            return (MainWindow?)Get(window, "displayedSession") ?? window;
        }
        void Back() { Invoke(window, "ShowDashboard"); Drain(); }
        void VerifyTyping(MainWindow session, string letter, string expected)
        {
            var grid = (DataGrid)Get(session, "Jobs")!;
            // A non-interactive Windows runner may never grant foreground activation.
            var focused = window.IsActive ? Keyboard.FocusedElement : FocusManager.GetFocusedElement(window);
            if (focused is not UIElement target || (window.IsActive ? !grid.IsKeyboardFocusWithin : target != grid))
                throw new Exception($"Profile focus failed: active={window.IsActive}, visible={grid.IsVisible}, target={focused}");
            var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, target, letter))
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
            target.RaiseEvent(input);
            if (!input.Handled || !ReferenceEquals(grid.SelectedItem, Row(session, expected)))
                throw new Exception("Typing immediately after profile entry did not select " + expected);
        }
        object Row(MainWindow session, string name) => ((DataGrid)Get(session,"Jobs")!).Items.Cast<object>()
            .Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), name));
        string Result(object row) => (string)row.GetType().GetProperty("Result")!.GetValue(row)!;
        void Report(object row, string result) => row.GetType().GetMethod("Report")!.Invoke(row, [result, null]);
        try
        {
            ((DispatcherTimer)Get(window, "scheduleTimer")!).Stop();
            paths.Clear();
            var files = Enumerable.Range(0, 7).Select(Make).ToArray();
            Invoke(window,"RefreshProfiles");
            if (!Equals(limit.GetValue(prefs),5) || workers.Count != 0) throw new Exception("Cache is not lazy or does not default to five.");
            window.Show();
            window.Activate();
            VerifyTyping(Navigate(files[0]), "s", "Shared ID"); Back(); // Main loaded profile occupies one cache slot.
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var first = Navigate(files[1]);
            Console.WriteLine($"Profile open (1000 jobs): {timer.ElapsedMilliseconds}ms");
            var cacheGrid = (DataGrid)Get(first, "Jobs")!;
            if (cacheGrid.Items.Count != 1000) throw new Exception("Initial profile open lost jobs.");
            VerifyTyping(first, "s", "Shared ID");
            var downloaded = Row(first,"Shared ID");
            var pending = Row(first,"Pending size");
            Report(downloaded,"Downloaded update");
            pending.GetType().GetMethod("ReportRemoteSize", flags)!.Invoke(pending,[1048576L]);
            Report(pending,"Update available");
            Back();
            timer.Restart();
            if (!ReferenceEquals(first,Navigate(files[1])) || !ReferenceEquals(downloaded,Row(first,"Shared ID")))
                throw new Exception("Cache did not retain the original profile and rows.");
            Console.WriteLine($"Profile reopen (1000 jobs): {timer.ElapsedMilliseconds}ms");
            VerifyTyping(first, "p", "Pending size");
            var cacheSearch = (TextBox)Get(first, "Search")!;
            cacheSearch.Text = "Cache item 0123";
            Back();
            if (!ReferenceEquals(first, Navigate(files[1])) || cacheGrid.Items.Count != 1)
                throw new Exception("Reopening a cached profile lost its search.");
            cacheSearch.Clear();
            if (cacheGrid.Items.Count != 1000) throw new Exception("Clearing the cached search lost jobs.");
            Back();
            for (var i=2;i<=4;i++)
            {
                var another=Navigate(files[i]);
                if (Result(Row(another,"Shared ID")) != "") throw new Exception("Status leaked between profiles sharing a GUID.");
                Back();
            }
            // Touch the first profile to make file 2 the least recently used.
            Navigate(files[1]); Back(); Navigate(files[5]); Back();
            if (workers.Count != 4 || workers.Contains(files[2]) || !workers.Contains(files[1]))
                throw new Exception("Default limit or LRU order is incorrect.");
            // Force eviction, and preserve the result snapshots on reopening.
            limit.SetValue(prefs,0); Invoke(window,"TrimProfileSessions");
            if (workers.Count != 0) throw new Exception("Reducing the limit failed to release idle sessions.");
            var restored=Navigate(files[1]);
            var restoredRow=Row(restored,"Shared ID");
            var restoredPending=Row(restored,"Pending size");
            if (ReferenceEquals(first,restored) || Result(restoredRow) != "Downloaded update"
                || !Equals(restoredRow.GetType().GetProperty("DownloadedUpdate",flags)!.GetValue(restoredRow),true)
                || Result(restoredPending) != "Update available"
                || !Equals(restoredPending.GetType().GetProperty("ProgressLabel")!.GetValue(restoredPending),"1 MB"))
                throw new Exception("Eviction lost completed or pending result details.");
            Invoke(window,"TrimProfileSessions");
            if (workers.Count != 1) throw new Exception("Visible profile was evicted.");
            // A hidden active run and a pending local change both exceed a zero limit safely.
            type.GetField("dashboardBatchInProgress",flags)!.SetValue(restored,true); Back();
            if (!workers.Contains(files[1])) throw new Exception("Active hidden profile was evicted.");
            type.GetField("dashboardBatchInProgress",flags)!.SetValue(restored,false);
            type.GetField("dirty",flags)!.SetValue(restored,true); Invoke(window,"TrimProfileSessions");
            if (!workers.Contains(files[1])) throw new Exception("Dirty hidden profile was evicted.");
            type.GetField("dirty",flags)!.SetValue(restored,false); Invoke(window,"TrimProfileSessions");
            if (workers.Count != 0) throw new Exception("Idle profile did not release after work completed.");
            // A second writer can reuse the same GUID for an edited job while evicted.
            var disk = (XDocument)storage.GetMethod("Open", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [files[1]])!;
            disk.Root!.Elements("ApplicationJob").Single(j => (string?)j.Element("Name") == "Shared ID")
                .SetElementValue("FixedDownloadUrl", "https://example.invalid/changed");
            save.Invoke(null, [disk, files[1], null]);
            var afterEdit = Navigate(files[1]);
            var editedRow = Row(afterEdit, "Shared ID");
            if (Result(editedRow) != "" || Equals(editedRow.GetType().GetProperty("DownloadedUpdate", flags)!.GetValue(editedRow), true)
                || Result(Row(afterEdit, "Pending size")) != "Update available")
                throw new Exception("Reopening restored a stale download result or lost an unchanged sibling's status.");
            Back();
            // Verify preference persistence without modifying a real user's preferences.
            var tail = prefs.GetType().GetMethod("LimitActivity", flags)!;
            prefs.GetType().GetProperty("ActivityLineLimit")!.SetValue(prefs, 2);
            if (!Equals(tail.Invoke(prefs, ["one\r\ntwo\r\nthree\r\n"]), "two\r\nthree\r\n"))
                throw new Exception("Log line limit did not retain newest lines.");
            prefs.GetType().GetProperty("ActivityCharacterLimit")!.SetValue(prefs, 3);
            if (!Equals(tail.Invoke(prefs, ["abcdef"]), "def")) throw new Exception("Log character cap ignored.");
            limit.SetValue(prefs,3); prefs.GetType().GetMethod("Save",flags)!.Invoke(prefs,null);
            var loaded=prefs.GetType().GetMethod("Load",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
            if (!Equals(limit.GetValue(loaded),3)) throw new Exception("Cache limit was not saved.");
            Console.WriteLine("PASS: lazy default profile cache, LRU eviction, zero-limit mode, protected sessions, preference persistence and profile-isolated restored results.");
        }
        finally { window.Close(); }
    }

    private static void VerifyProfileNavigation(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindow);
        var profileType = type.GetNestedType("Profile", BindingFlags.NonPublic)!;
        var run = type.GetMethod("RunDashboardProfileAsync", flags, null, [profileType, typeof(bool)], null)!;
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        var save = storage.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic)!;
        var open = storage.GetMethod("Open", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var entered = new[] { new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var release = new[] { new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        async Task Serve(System.Net.Sockets.TcpClient connection)
        {
            using (connection)
            try
            {
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var line = await reader.ReadLineAsync(timeout.Token);
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                if (line is null) return;
                var head = line.StartsWith("HEAD ");
                if (!head)
                {
                    var index = line.Contains("/first.bin") ? 0 : 1;
                    entered[index].TrySetResult();
                    await release[index].Task.WaitAsync(timeout.Token);
                }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 7\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
                if (!head) await stream.WriteAsync("package"u8.ToArray(), timeout.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { }
        }
        var server = Task.Run(async () =>
        {
            try
            {
                while (!timeout.IsCancellationRequested)
                {
                    var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                    _ = Task.Run(() => Serve(connection));
                }
            }
            catch (OperationCanceledException) { }
        });
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual };
        object? Get(MainWindow session, string name) => type.GetField(name, flags)!.GetValue(session);
        object? Invoke(MainWindow session, string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(session, args);
        T Control<T>(MainWindow session, string name) where T : FrameworkElement => (T)Get(session, name)!;
        var workers = (System.Collections.IDictionary)Get(window, "dashboardWorkers")!;
        var profiles = (System.Collections.IDictionary)Get(window, "profileRows")!;
        var paths = (HashSet<string>)Get(window, "profilePaths")!;
        void Wait(Task task)
        {
            var awaited = task.WaitAsync(timeout.Token);
            var frame = new DispatcherFrame();
            awaited.ContinueWith(_ => window.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            if (!awaited.IsCompleted) Dispatcher.PushFrame(frame);
            awaited.GetAwaiter().GetResult();
        }
        void Drain()
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            window.UpdateLayout();
        }
        void Navigate(string path)
        {
            Invoke(window, "OpenProfileRow", new Button { Tag = profiles[path] }, new RoutedEventArgs(Button.ClickEvent));
            Drain();
        }
        void Back(MainWindow session)
        {
            Control<Button>(session, "ProfilesBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
        }
        string Make(string name)
        {
            var path = Path.Combine(folder, name + ".db");
            var doc = new XDocument(new XElement("Jobs",
                new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", name),
                    new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/{name}.bin"),
                    new XElement("TargetPath", Path.Combine(folder, name + ".bin"))),
                new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", name + " edit"), new XElement("Enabled", false),
                    new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/unused.bin"),
                    new XElement("TargetPath", Path.Combine(folder, name + "-unused.bin")))));
            save.Invoke(null, [doc, path, null]);
            paths.Add(path);
            return path;
        }
        Task? firstRun = null, secondRun = null;
        try
        {
            ((DispatcherTimer)Get(window, "scheduleTimer")!).Stop();
            paths.Clear();
            var first = Make("first"); var second = Make("second"); var third = Make("third"); var untouched = Make("untouched");
            Invoke(window, "RefreshProfiles");
            if (workers.Count != 0 || Get(window, "backupPath") is not null) throw new Exception("Profiles loaded eagerly.");
            var prefs = Get(window, "preferences")!;
            var cacheLimit = prefs.GetType().GetProperty("MaxCachedProfiles")!;
            if (!Equals(cacheLimit.GetValue(prefs), 5)) throw new Exception("Profile cache must default to five.");
            cacheLimit.SetValue(prefs, 0); // First exercise immediate eviction, concurrent runs and cancellation.
            window.Show();
            Navigate(first);
            var originalFirst = Get(window, "backup");
            Back(window);
            firstRun = (Task)run.Invoke(window, [profiles[first], false])!;
            secondRun = (Task)run.Invoke(window, [profiles[second], false])!;
            Wait(Task.WhenAll(entered.Select(e => e.Task)));
            var background = (MainWindow)workers[second]!;
            var originalSecond = Get(background, "backup");
            var firstOperation = Get(window, "operation");
            var secondOperation = Get(background, "operation");
            Navigate(second);
            if (!ReferenceEquals(Get(window, "displayedSession"), background) || !ReferenceEquals(Window.GetWindow(Control<DataGrid>(background, "Jobs")), window)
                || !Control<DataGrid>(background, "Jobs").IsVisible || !Control<Button>(background, "CancelRun").IsEnabled)
                throw new Exception("Running background profile not displayed in the main window.");
            var grid = Control<DataGrid>(background, "Jobs");
            var log = Control<TextBox>(background, "Log");
            if (string.IsNullOrWhiteSpace(log.Text)) throw new Exception("Running profile has no live log.");
            // ElementName bindings must remain within the session's own XAML scope.
            Control<Expander>(background, "ActivityPanel").IsExpanded = true;
            Drain();
            if (!Control<DockPanel>(background, "ProfileActivity").IsVisible ||
                !Control<Expander>(background, "ActivityPanel").IsVisible)
                throw new Exception("Rehosted profile bindings did not resolve.");
            var editRow = grid.Items.Cast<object>().First(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), "second edit"));
            Invoke(background, "EditJobFor", editRow);
            var editors = (System.Collections.IDictionary)Get(background, "jobEditors")!;
            var editor = (JobEditor)editors.Values.Cast<object>().Single();
            try
            {
                ((TextBox)editor.FindName("JobName")).Text = "edited while downloading";
                Back(background);
                Navigate(third);
                var idle = (MainWindow)workers[third]!;
                if (!ReferenceEquals(Get(window, "displayedSession"), idle) || Get(idle, "operation") is not null || workers.Contains(untouched)
                    || !Control<WrapPanel>(idle, "JobActions").IsEnabled || Control<Button>(idle, "CancelRun").IsEnabled)
                    throw new Exception("Opening an idle profile started work or loaded an untouched profile.");
                Back(idle);
                if (workers.Contains(third)) throw new Exception("Idle profile was not released.");
                Navigate(first);
                if (!ReferenceEquals(Get(window, "backup"), originalFirst) || !ReferenceEquals(Get(window, "operation"), firstOperation))
                    throw new Exception("First profile was reloaded or restarted.");
                Back(window);
                Navigate(second);
                if (!ReferenceEquals(Get(background, "backup"), originalSecond) || !ReferenceEquals(Get(background, "operation"), secondOperation)
                    || !ReferenceEquals(Get(window, "displayedSession"), background))
                    throw new Exception("Background profile was reloaded or restarted.");
                ((Button)editor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!((XDocument)open.Invoke(null, [second])!).Root!.Elements("ApplicationJob").Any(j => (string?)j.Element("Name") == "edited while downloading"))
                    throw new Exception("Concurrent edit was not saved to its own database.");
            }
            finally { if (editor.IsVisible) editor.Close(); }
            Back(background);
            Navigate(first);
            Control<Button>(window, "CancelRun").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(firstRun);
            if (secondRun.IsCompleted || File.Exists(Path.Combine(folder, "first.bin")))
                throw new Exception("Canceling the first profile canceled or completed a different run.");
            Back(window);
            Navigate(second);
            release[1].TrySetResult();
            Wait(secondRun); Drain();
            if (!ReferenceEquals(Get(window, "displayedSession"), background) || !Control<DataGrid>(background, "Jobs").IsVisible)
                throw new Exception("Finishing a visible profile unexpectedly closed its view.");
            var persisted = (XDocument)open.Invoke(null, [second])!;
            if (File.ReadAllText(Path.Combine(folder, "second.bin")) != "package" ||
                !persisted.Root!.Elements("ApplicationJob").Any(j => (string?)j.Element("Name") == "edited while downloading") ||
                !log.Text.Contains("Downloaded"))
                throw new Exception("Download, edit, or live log was lost after switching.");
            var downloaded = grid.Items.Cast<object>().Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), "second"));
            string Result(object row) => (string)row.GetType().GetProperty("Result")!.GetValue(row)!;
            if (Result(downloaded) != "Downloaded update") throw new Exception("Expected completed download status.");
            cacheLimit.SetValue(prefs, 5);
            Back(background);
            if (!ReferenceEquals(workers[second], background)) throw new Exception("Finished profile was not cached.");
            Navigate(second);
            if (!ReferenceEquals(Get(window, "displayedSession"), background) || !grid.Items.Contains(downloaded) || Result(downloaded) != "Downloaded update")
                throw new Exception("Cached profile lost its view or download result.");
            Back(background);
            // Count the pinned main profile plus four background profiles at the default limit.
            var extra = new[] { third, untouched, Make("extra-a"), Make("extra-b") };
            Invoke(window, "RefreshProfiles");
            foreach (var path in extra)
            {
                Navigate(path);
                Back((MainWindow)workers[path]!);
            }
            if (workers.Count != 4 || workers.Contains(second) || extra.Any(path => !workers.Contains(path)))
                throw new Exception("Default cache did not evict the least recently used profile.");
            Navigate(second);
            var reopened = (MainWindow)workers[second]!;
            if (ReferenceEquals(reopened, background) || workers.Count != 4 || workers.Contains(third))
                throw new Exception("Cache did not replace the oldest idle session on reopening.");
            var restoredGrid = Control<DataGrid>(reopened, "Jobs");
            var restored = restoredGrid.Items.Cast<object>().Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), "second"));
            if (Result(restored) != "Downloaded update" || !Equals(restored.GetType().GetProperty("DownloadedUpdate", flags)!.GetValue(restored), true)
                || !((XDocument)Get(reopened, "backup")!).Root!.Elements("ApplicationJob").Any(j => (string?)j.Element("Name") == "edited while downloading"))
                throw new Exception("Evicted profile lost its saved change or lightweight download result.");
            // Lowering the limit trims idle sessions immediately without closing the visible profile.
            cacheLimit.SetValue(prefs, 0);
            Invoke(window, "TrimProfileSessions");
            if (workers.Count != 1 || !ReferenceEquals(workers[second], reopened)) throw new Exception("Visible session was evicted by a lower cache limit.");
            Back(reopened);
            if (workers.Count != 0) throw new Exception("Zero cache did not release the last idle background session.");
            // Simulate an independent process saving a newer SQLite snapshot.
            // A failed autosave must never evict the pending in-memory document.
            var pending = (MainWindow)Invoke(window, "GetProfileSession", profiles[third])!;
            var external = (XDocument)open.Invoke(null, [third])!;
            external.Root!.Elements("ApplicationJob").First().SetElementValue("Name", "external newer change");
            save.Invoke(null, [external, third, null]);
            ((XDocument)Get(pending, "backup")!).Root!.Elements("ApplicationJob").First().SetElementValue("Name", "pending local change");
            Invoke(pending, "SetDirty");
            Invoke(window, "ReleaseIdleSession", pending);
            if (!workers.Contains(third) || !Equals(Get(pending, "dirty"), true)
                || (string?)((XDocument)open.Invoke(null, [third])!).Root!.Element("ApplicationJob")!.Element("Name") != "external newer change")
                throw new Exception("A failed autosave evicted pending data or overwrote the newer database.");
            // Explicitly discard the synthetic conflicting draft so the test can close without a dialog.
            type.GetField("dirty", flags)!.SetValue(pending, false);
            Invoke(window, "ReleaseIdleSession", pending);
            paths.Clear();
            var queueB = Make("queue-b");
            var queueA = Make("queue-a");
            Invoke(window, "RefreshProfiles");
            Drain();
            IEnumerable<Button> RowButtons(DependencyObject parent)
            {
                if (parent is Button button) yield return button;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    foreach (var child in RowButtons(VisualTreeHelper.GetChild(parent, i))) yield return child;
            }
            foreach (var action in new[] { "Check", "Update" })
            {
                var top = Control<Button>(window, action + "AllProfilesButton");
                var row = RowButtons(Control<ItemsControl>(window, "ProfileCards")).First(b => Equals(b.Content, top.Content));
                if (Math.Abs(top.TranslatePoint(new Point(), window).X - row.TranslatePoint(new Point(), window).X) > 1 ||
                    top.ActualWidth != row.ActualWidth || !ReferenceEquals(top.Style, row.Style))
                    throw new Exception($"Misaligned or mismatched {action} buttons.");
            }
            var starts = new List<string>();
            var running = new HashSet<string>();
            var overlap = false;
            void TrackProfile(string path)
            {
                var item = profiles[path]!;
                ((System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged += (_, _) =>
                {
                    if (Equals(profileType.GetProperty("IsRunning")!.GetValue(item), true))
                    {
                        if (running.Add(path)) starts.Add(path);
                        overlap |= running.Count > 1;
                    }
                    else running.Remove(path);
                };
            }
            TrackProfile(queueA);
            TrackProfile(queueB);
            void ClickQueue(string button) => Control<Button>(window, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void FinishQueue()
            {
                while (Equals(Get(window, "profileQueueActive"), true)) Wait(Task.Delay(15));
                if (overlap || running.Count != 0) throw new Exception("Profile queue overlapped runs.");
            }
            ClickQueue("CheckAllProfilesButton");
            FinishQueue();
            var summary = Control<TextBlock>(window, "BatchSummary");
            if (summary.Visibility != Visibility.Visible || !summary.Text.StartsWith("2 profiles checked · ")
                || !summary.Text.Contains(" · 0 failed · ") || !summary.Text.EndsWith("s")
                || !Equals(profileType.GetProperty("Caption")!.GetValue(profiles[queueA]), "queue-a (2)")
                || !((string)profileType.GetProperty("LatestRun")!.GetValue(profiles[queueA])!).StartsWith("Checked · "))
                throw new Exception("Profile counts, operation or completed batch totals were incorrect: " + summary.Text);
            if (!starts.SequenceEqual(new[] { queueA, queueB }) || File.Exists(Path.Combine(folder, "queue-a.bin"))
                || File.Exists(Path.Combine(folder, "queue-b.bin"))) throw new Exception("Dashboard Check all changed files or order.");
            starts.Clear();
            ClickQueue("UpdateAllProfilesButton");
            ClickQueue("CancelDashboardButton");
            FinishQueue();
            if (!summary.Text.StartsWith("Canceled · ") || !summary.Text.Contains("incomplete"))
                throw new Exception("Canceled batch showed stale results: " + summary.Text);
            if (!starts.SequenceEqual(new[] { queueA })) throw new Exception("Cancel all did not stop queued profiles.");
            starts.Clear();
            ClickQueue("UpdateAllProfilesButton");
            FinishQueue();
            if (!starts.SequenceEqual(new[] { queueA, queueB }) ||
                new[] { "queue-a", "queue-b" }.Any(name => File.ReadAllText(Path.Combine(folder, name + ".bin")) != "package"
                    || File.Exists(Path.Combine(folder, name + "-unused.bin"))))
                throw new Exception("Dashboard Update all lost profile order or ignored disabled jobs.");
            if (!summary.Text.StartsWith("2 profiles updated · ")) throw new Exception("Update summary missing.");
            var queueC = Make("queue-c");
            Invoke(window, "RefreshProfiles");
            Invoke(window, "ToggleProfileSelection", profiles[queueC]!);
            Invoke(window, "ToggleProfileSelection", profiles[queueA]!);
            if (!Equals(Control<Button>(window, "CheckAllProfilesButton").Content, "Check (2)"))
                throw new Exception("Dashboard selection count was incorrect.");
            starts.Clear();
            TrackProfile(queueC);
            ClickQueue("CheckAllProfilesButton");
            ClickQueue("ClearProfileSelectionButton");
            FinishQueue();
            if (!starts.SequenceEqual(new[] { queueA, queueC }) ||
                !Equals(Control<Button>(window, "UpdateAllProfilesButton").Content, "Update all"))
                throw new Exception("Profile selection lost display order, scope or queue snapshot.");
            var sort = Control<ComboBox>(window, "ProfileSort");
            var cards = Control<ItemsControl>(window, "ProfileCards");
            sort.SelectedItem = "Custom";
            Drain();
            FrameworkElement Card(int index) => (FrameworkElement)cards.ItemContainerGenerator.ContainerFromIndex(index);
            var lifted = Card(2);
            var neighbor = Card(1);
            var preview = Invoke(window, "PreviewProfileDrag", profiles[queueC], 4d, 4d);
            if (preview != profiles[queueA] || cards.Items[0] != profiles[queueA] || Panel.GetZIndex(lifted) != 10
                || lifted.RenderTransform is not TranslateTransform drag || drag.Y >= 0
                || neighbor.RenderTransform is not TranslateTransform slide
                || (double)slide.GetAnimationBaseValue(TranslateTransform.YProperty) != lifted.ActualHeight)
                throw new Exception("Custom drag did not preview the new slot without reordering.");
            if (Invoke(window, "PreviewProfileDrag", profiles[queueC], 4d, 4d) != preview)
                throw new Exception("Moving rows changed the drag target under a stationary pointer.");
            Invoke(window, "ClearProfilePreview");
            if (Panel.GetZIndex(lifted) != 0 || !neighbor.RenderTransform.Value.IsIdentity
                || !lifted.RenderTransform.Value.IsIdentity || cards.Items[2] != profiles[queueC])
                throw new Exception("Canceled profile drag retained its preview or changed order.");
            var bottom = Invoke(window, "PreviewProfileDrag", profiles[queueA], cards.ActualHeight - 1, 4d);
            if (bottom != profiles[queueC] || (double)((TranslateTransform)neighbor.RenderTransform)
                .GetAnimationBaseValue(TranslateTransform.YProperty) != -Card(0).ActualHeight)
                throw new Exception("Downward drag did not move the intervening rows up.");
            Invoke(window, "ClearProfilePreview");
            Invoke(window, "ReorderProfile", profiles[queueC], profiles[queueA]);
            sort.SelectedItem = "Name";
            if (cards.Items[0] != profiles[queueA]) throw new Exception("Name sort did not restore alphabetical order.");
            sort.SelectedItem = "Custom";
            if (cards.Items[0] != profiles[queueC]) throw new Exception("Lost custom profile order.");
            starts.Clear();
            ClickQueue("CheckAllProfilesButton");
            FinishQueue();
            if (!starts.SequenceEqual(new[] { queueC, queueA, queueB }))
                throw new Exception("Batch ignored the custom order.");
            sort.SelectedItem = "Name";
            Console.WriteLine("PASS: dashboard queue checks, updates, selection, sorting, totals and cancellation through actual buttons.");
            Console.WriteLine("PASS: live profile switching, configurable bounded LRU cache, retained results after eviction, independent cancellation, persistent edits and conflicting-save protection.");
        }
        finally
        {
            Invoke(window, "CancelAllProfileOperations");
            foreach (var gate in release) gate.TrySetResult();
            if (firstRun is not null && secondRun is not null)
                try { Wait(Task.WhenAll(firstRun, secondRun)); } catch { }
            timeout.Cancel();
            window.Close();
        }
    }

    private static void VerifySchedulerSoak(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        const int jobsPerProfile = 8;
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("KETARIN_SOAK_ROUNDS"), out var configuredRounds)
            ? Math.Clamp(configuredRounds, 24, 1200) : 240;
        var type = typeof(MainWindow);
        var core = Assembly.Load("Ketarin.Core");
        var backupFile = core.GetType("BackupFile")!;
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = lifetime.Token;
        server.Start();
        var port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        var requests = 0;
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Serve(System.Net.Sockets.TcpClient connection)
        {
            using (connection)
            try
            {
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var line = await reader.ReadLineAsync(token);
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                if (line is null) return;
                Interlocked.Increment(ref requests);
                var head = line.StartsWith("HEAD ");
                if (line.Contains("/blocked/") && !head)
                {
                    blocked.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
                var body = System.Text.Encoding.ASCII.GetBytes("fixture");
                var header = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 7\r\nETag: \"stable\"\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, token);
                if (!head) await stream.WriteAsync(body, token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { }
        }
        var connections = new List<Task>();
        var serving = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var connection = await server.AcceptTcpClientAsync(token);
                    // The acceptance loop owns this list; observe and remove completed tasks.
                    foreach (var done in connections.Where(task => task.IsCompleted)) await done;
                    connections.RemoveAll(task => task.IsCompleted);
                    connections.Add(Task.Run(() => Serve(connection)));
                }
            }
            catch (OperationCanceledException) { }
        });
        var window = new MainWindow();
        object? Get(string name) => type.GetField(name, flags)!.GetValue(window);
        void Set(string name, object? value) => type.GetField(name, flags)!.SetValue(window, value);
        object? Invoke(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(window, args);
        var workers = (System.Collections.IDictionary)Get("dashboardWorkers")!;
        var profiles = (System.Collections.IDictionary)Get("profileRows")!;
        var paths = (HashSet<string>)Get("profilePaths")!;
        var preferences = Get("preferences")!;
        preferences.GetType().GetProperty("MaxCachedProfiles")!.SetValue(preferences, 0);
        var scheduleType = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.SchedulePreferences")!;
        var profileType = type.GetNestedType("Profile", BindingFlags.NonPublic)!;
        var workerMethod = type.GetMethod("RunDashboardProfileAsync", flags, null, [profileType, typeof(bool)], null)!;
        var weakWorkers = new List<WeakReference>();
        void Wait(Task task)
        {
            var awaited = task.WaitAsync(token);
            var frame = new DispatcherFrame();
            awaited.ContinueWith(_ => window.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            if (!awaited.IsCompleted) Dispatcher.PushFrame(frame);
            awaited.GetAwaiter().GetResult();
        }
        void Drain()
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        string MakeProfile(string name, int count)
        {
            var path = Path.Combine(folder, name + ".db");
            var doc = new XDocument(new XElement("Jobs", Enumerable.Range(0, count).Select(i =>
                new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                    new XElement("Name", $"{name} {i}"), new XElement("Enabled", true),
                    new XElement("FixedDownloadUrl", $"http://127.0.0.1:{port}/{name}/{i}.bin"),
                    new XElement("TargetPath", Path.Combine(folder, $"{name}-{i}.bin"))))));
            backupFile.GetMethod("Save", statics)!.Invoke(null, [doc, path, null]);
            paths.Add(path);
            return path;
        }
        void Configure(bool checkOnly, params string[] selected)
        {
            preferences.GetType().GetProperty("Schedule")!.SetValue(preferences,
                Activator.CreateInstance(scheduleType, true, "Interval", 1, "09:00", checkOnly, selected));
            Set("nextSchedule", DateTimeOffset.Now.AddSeconds(-1));
        }
        Task Tick() => (Task)Invoke("ScheduleTickAsync")!;
        void CaptureWorkers()
        {
            foreach (MainWindow worker in workers.Values) weakWorkers.Add(new WeakReference(worker));
        }
        void AssertIdle()
        {
            if (workers.Count != 0 || (bool)Get("scheduledRun")! || profiles.Values.Cast<object>().Any(p =>
                (bool)profileType.GetProperty("IsRunning")!.GetValue(p)!))
                throw new Exception("Completed scheduler left a running worker or profile.");
        }
        void CheckResults(string path, int count)
        {
            var profile = profiles[path]!;
            if ((int)profileType.GetProperty("Completed")!.GetValue(profile)! != count
                || (bool)profileType.GetProperty("HasErrors")!.GetValue(profile)!)
                throw new Exception("Profile did not finish all jobs without errors: " + path);
        }
        long Heap()
        {
            Drain();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            return GC.GetTotalMemory(true);
        }
        try
        {
            // Isolate from any real profiles discovered at startup.
            ((DispatcherTimer)Get("scheduleTimer")!).Stop();
            paths.Clear();
            var first = MakeProfile("first", jobsPerProfile);
            var second = MakeProfile("second", jobsPerProfile);
            var cancel = MakeProfile("blocked", 1);
            Invoke("RefreshProfiles");
            Configure(false, first, second);
            var initial = Tick();
            CaptureWorkers();
            if (workers.Count != 2) throw new Exception("Scheduler did not run two profiles in parallel.");
            Wait(initial);
            AssertIdle();
            CheckResults(first, jobsPerProfile); CheckResults(second, jobsPerProfile);
            for (var i = 0; i < jobsPerProfile; i++)
                foreach (var name in new[] { "first", "second" })
                    if (File.ReadAllText(Path.Combine(folder, $"{name}-{i}.bin")) != "fixture")
                        throw new Exception("Scheduled update failed to save a complete package.");
            // Due scheduling must wait while settings are being edited.
            Configure(true, first, second);
            Set("editingSettings", true);
            Wait(Tick());
            if (workers.Count != 0) throw new Exception("Schedule started while editing settings.");
            Set("editingSettings", false);

            // Exercise the actual scheduled path repeatedly, without changing the clock.
            var activity = (System.Collections.IDictionary)Get("profileActivity")!;
            string History(string path)
            {
                var history = activity[path]!;
                return (string)history.GetType().GetProperty("Log")!.GetValue(history)!;
            }
            var initialFirst = History(first);
            var initialSecond = History(second);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var baseline = Heap(); var beforeRequests = requests;
            process.Refresh();
            var baselinePrivate = process.PrivateMemorySize64;
            var baselineHandles = process.HandleCount;
            for (var i = 0; i < rounds; i++)
            {
                Configure(checkOnly: i % 2 == 0, first, second);
                var batch = Tick();
                CaptureWorkers();
                if (workers.Count != 2) throw new Exception("Scheduler did not start both profiles.");
                // Reentrant timer ticks must not launch an additional batch.
                Wait(Tick());
                Wait(batch);
                AssertIdle();
                CheckResults(first, jobsPerProfile); CheckResults(second, jobsPerProfile);
                if (i % Math.Max(40, rounds / 6) == Math.Max(40, rounds / 6) - 1)
                {
                    var heap = Heap();
                    process.Refresh();
                    Console.WriteLine($"Round {i + 1}/{rounds}: heap {heap / 1048576d:F2} MiB, private {process.PrivateMemorySize64 / 1048576d:F2} MiB, handles {process.HandleCount}, {requests - beforeRequests} requests");
                }
            }
            var after = Heap();
            var firstHistory = History(first);
            var secondHistory = History(second);
            if (!firstHistory.StartsWith(initialFirst, StringComparison.Ordinal) || !secondHistory.StartsWith(initialSecond, StringComparison.Ordinal)
                || firstHistory.Split("Completed 8,", StringSplitOptions.None).Length - 1 != 1 + rounds / 2
                || secondHistory.Split("Completed 8,", StringSplitOptions.None).Length - 1 != 1 + rounds / 2)
                throw new Exception("Background profile history dropped or duplicated earlier entries.");
            var logChars = activity.Values.Cast<object>().Sum(item => ((string)item.GetType().GetProperty("Log")!.GetValue(item)!).Length);
            Console.WriteLine($"Preserved activity log: {logChars:N0} characters (not truncated).");
            var retained = weakWorkers.Count(reference => reference.IsAlive);
            Console.WriteLine($"Completed {rounds} scheduled batches, {rounds * jobsPerProfile * 2} job operations, {requests - beforeRequests} HTTP requests in {clock.Elapsed.TotalSeconds:F2}s");
            Console.WriteLine($"Managed heap: {baseline / 1048576d:F2} -> {after / 1048576d:F2} MiB; surviving worker windows: {retained}/{weakWorkers.Count}");
            if (after - baseline > 16 * 1048576L) throw new Exception("Sustained profile operations retained more than 16 MiB.");
            if (retained > 2) throw new Exception("Completed dashboard workers are being retained.");
            process.Refresh();
            Console.WriteLine($"Process private bytes: {baselinePrivate / 1048576d:F2} -> {process.PrivateMemorySize64 / 1048576d:F2} MiB; handles: {baselineHandles} -> {process.HandleCount}");
            // Exercise the timer event itself, not only direct calls to the tick method.
            Configure(true, first, second);
            var scheduleTimer = (DispatcherTimer)Get("scheduleTimer")!;
            var timerRequests = requests;
            scheduleTimer.Start();
            async Task WaitForTimerRun()
            {
                while (requests == timerRequests || (bool)Get("scheduledRun")! || workers.Count > 0)
                    await Task.Delay(50, token);
            }
            Wait(WaitForTimerRun().WaitAsync(TimeSpan.FromSeconds(15)));
            scheduleTimer.Stop();
            AssertIdle();
            CheckResults(first, jobsPerProfile); CheckResults(second, jobsPerProfile);
            if ((DateTimeOffset)Get("nextSchedule")! <= DateTimeOffset.Now)
                throw new Exception("Completed timer batch did not arm its next interval.");
            Console.WriteLine("PASS: real scheduler timer triggered and armed the next interval.");
            // A blocked profile can be canceled without cancelling another independently running profile.
            var cancelTask = (Task)workerMethod.Invoke(window, [profiles[cancel]!, false])!;
            Wait(blocked.Task);
            Configure(true, first, second);
            Wait(Tick());
            if (workers.Count != 1) throw new Exception("Scheduler ran while a manual profile operation was active.");
            var otherTask = (Task)workerMethod.Invoke(window, [profiles[second]!, true])!;
            Wait(otherTask);
            if (cancelTask.IsCompleted) throw new Exception("Blocked profile completed unexpectedly.");
            Invoke("CancelDashboardProfile", profiles[cancel]);
            Wait(cancelTask);
            release.TrySetResult();
            AssertIdle();
            if (File.Exists(Path.Combine(folder, "blocked-0.bin"))) throw new Exception("Canceled profile saved a partial file.");
            CheckResults(second, jobsPerProfile);
            var firstLog = History(first);
            var secondLog = History(second);
            Invoke("LoadBackup", first);
            var log = (TextBox)window.FindName("Log");
            if (log.Text != firstLog) throw new Exception("Opening a profile lost retained history.");
            Invoke("LoadBackup", second);
            if (log.Text != secondLog) throw new Exception("Switching profiles showed incorrect history.");
            Invoke("LoadBackup", first);
            if (log.Text != firstLog) throw new Exception("Returning to a profile lost retained history.");
            Console.WriteLine("PASS: scheduled update and check runs, simultaneous profiles, reentrant ticks, settings deferral, independent cancellation and log history switching.");
        }
        finally
        {
            Invoke("CancelAllProfileOperations");
            release.TrySetResult();
            lifetime.Cancel();
            server.Stop();
            try { serving.GetAwaiter().GetResult(); Task.WhenAll(connections).GetAwaiter().GetResult(); }
            finally { window.Close(); }
        }
    }

    private static void VerifyOperationCheckpoints(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        var path = Path.Combine(folder, "checkpoints.db");
        var document = new XDocument(new XElement("Jobs", Enumerable.Range(0, 3000).Select(i =>
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                new XElement("Name", $"Package {i:D4}"), new XElement("Enabled", true),
                new XElement("FixedDownloadUrl", $"https://example.invalid/package-{i}.zip")))));
        var backupFile = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        backupFile.GetMethod("Save", statics)!.Invoke(null, [document, path, null]);
        var window = new MainWindow();
        try
        {
            var type = typeof(MainWindow);
            type.GetMethod("LoadBackup", flags)!.Invoke(window, [path]);
            var live = (XDocument)type.GetField("backup", flags)!.GetValue(window)!;
            var checkpoint = type.GetMethod("SaveOperationCheckpoint", flags)!;
            var run = type.GetMethod("RunAsync", flags)!;
            var job = live.Root!.Element("ApplicationJob")!;
            void Checkpoint() => checkpoint.Invoke(window, null);
            string? SavedName() => ((XDocument)backupFile.GetMethod("Open", statics)!.Invoke(null, [path])!)
                .Root!.Element("ApplicationJob")!.Element("Name")!.Value;
            Task Run(Func<CancellationToken, Task<string>> action) => (Task)run.Invoke(window, [action])!;
            Run(token =>
            {
                Checkpoint();
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 500; i++) Checkpoint();
                var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                Console.WriteLine($"500 unchanged checkpoints: {clock.ElapsedMilliseconds}ms, {bytes / (1024d * 1024):F2} MiB allocated");
                if (bytes > 1024 * 1024) throw new Exception("Unchanged checkpoints allocated more than 1 MiB.");
                if (((TextBox)window.FindName("Log")).IsUndoEnabled) throw new Exception("Read-only log retained undo history.");
                var originalName = job.Element("Name")!.Value;
                job.SetElementValue("Name", "Temporary edit");
                job.SetElementValue("Name", originalName);
                Checkpoint();
                if ((bool)type.GetField("dirty", flags)!.GetValue(window)!) throw new Exception("Reverted edits marked profile dirty.");
                job.SetElementValue("Name", "Saved at checkpoint");
                Checkpoint();
                if (SavedName() != "Saved at checkpoint") throw new Exception("Checkpoint did not autosave.");
                job.SetElementValue("Name", "Saved at operation end");
                return Task.FromResult("Finished");
            }).GetAwaiter().GetResult();
            if (SavedName() != "Saved at operation end") throw new Exception("Final checkpoint did not autosave.");
            var retryRows = ((DataGrid)window.FindName("Jobs")).Items.Cast<object>().Take(3).ToArray();
            var reportBatch = type.GetMethod("ReportBatchResult", statics)!;
            string Indicator(object row) => row.GetType().GetProperty("Indicator", flags)!.GetValue(row)!.ToString()!;
            Run(token =>
            {
                reportBatch.Invoke(null, [retryRows[0], "Waiting to retry", null]);
                reportBatch.Invoke(null, [retryRows[1], "Retrying", null]);
                reportBatch.Invoke(null, [retryRows[2], "Download check complete", null]);
                foreach (var row in retryRows.Take(2))
                    if (Indicator(row) == "Failure" || row.GetType().GetMethod("CaptureResult", flags)!.Invoke(row, null) is not null)
                        throw new Exception("A pending retry was shown or cached as a terminal result.");
                job.SetElementValue("Name", "Saved after cancellation");
                type.GetMethod("CancelCurrentOperation", flags)!.Invoke(window, null);
                token.ThrowIfCancellationRequested();
                return Task.FromResult("Finished");
            }).GetAwaiter().GetResult();
            foreach (var row in retryRows.Take(2))
                if (Indicator(row) != "File" || !Equals(row.GetType().GetProperty("Result")!.GetValue(row), "Canceled"))
                    throw new Exception("Cancel left a pending retry in the job list.");
            if (Indicator(retryRows[2]) != "Success") throw new Exception("Cancel cleared a completed job.");
            if (SavedName() != "Saved after cancellation") throw new Exception("Cancellation lost pending changes.");
        }
        finally { window.Close(); }
    }

    private static void VerifyLargeProfile(string folder, int count)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var path = Path.Combine(folder, $"large-profile-{count}.xml");
        new XDocument(new XElement("Jobs", Enumerable.Range(0, count).Select(i =>
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", $"Package {i:D4}"),
                new XElement("Category", $"Category {i % 20}"), new XElement("Enabled", i % 10 != 0))))).Save(path);
        var window = new MainWindow();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(window, [path]);
            window.Show();
            window.UpdateLayout();
            var grid = (DataGrid)window.FindName("Jobs");
            var view = (System.Windows.Data.ListCollectionView)grid.ItemsSource;
            var rows = view.SourceCollection.Cast<object>().ToArray();
            if (rows.Length != count) throw new Exception("Large profile did not load all rows.");
            Console.WriteLine($"Large profile load and layout ({count} jobs): {clock.ElapsedMilliseconds}ms");
            var search = (TextBox)window.FindName("Search");
            clock.Restart();
            search.Text = "Package 0120";
            if (view.Count != 1) throw new Exception("Large profile filter is incorrect: " + view.Count);
            search.Clear();
            if (view.Count != count) throw new Exception("Large profile filter did not restore rows.");
            Console.WriteLine($"Filter and restore: {clock.ElapsedMilliseconds}ms");
            var xml = (XElement)rows[120].GetType().GetProperty("Xml")!.GetValue(rows[120])!;
            var versionName = XName.Get("currentVersion", "urn:ketarin:rewrite");
            xml.SetAttributeValue(versionName, "UniqueBuildMarker");
            search.Text = "package uniquebuildmarker";
            if (view.Count != 1 || !ReferenceEquals(view.GetItemAt(0), rows[120]))
                throw new Exception("Mixed name and version search lost the matching job.");
            xml.SetAttributeValue(versionName, null);
            search.Text = "UniqueBuildMarker";
            if (view.Count != 0) throw new Exception("Search reused a stale job version.");
            search.Clear();
            clock.Restart();
            var sort = typeof(MainWindow).GetMethod("SortJobs", flags)!;
            var nameColumn = grid.Columns.Single(column => Equals(column.Header, "Application"));
            sort.Invoke(window, [grid, new DataGridSortingEventArgs(nameColumn)]);
            sort.Invoke(window, [grid, new DataGridSortingEventArgs(nameColumn)]);
            if (view.Count != count) throw new Exception("Sorting lost large-profile rows.");
            Console.WriteLine($"Two sorts: {clock.ElapsedMilliseconds}ms");
            grid.SelectAll();
            clock.Restart();
            var selection = (Array)typeof(MainWindow).GetMethod("SelectedJobsInSortOrder", flags)!.Invoke(window, null)!;
            if (selection.Length != count || !selection.Cast<object>().SequenceEqual(grid.Items.Cast<object>()))
                throw new Exception("Large-profile selection did not preserve displayed order.");
            Console.WriteLine($"Resolve {count} selected jobs in sort order: {clock.ElapsedMilliseconds}ms");
            grid.UnselectAll();
            Console.WriteLine($"Managed heap after load: {GC.GetTotalMemory(true) / (1024d * 1024):F1} MiB");
            var transfer = rows[1].GetType().GetMethod("ReportTransfer")!;
            var observed = new List<string?>();
            System.ComponentModel.PropertyChangedEventHandler listener = (_, e) => observed.Add(e.PropertyName);
            var notifying = (System.ComponentModel.INotifyPropertyChanged)rows[1];
            notifying.PropertyChanged += listener;
            transfer.Invoke(rows[1], [1]);
            observed.Clear();
            transfer.Invoke(rows[1], [2]);
            if (observed.Contains("Version") || observed.Contains("Size") || !observed.Contains("Progress"))
                throw new Exception("Transfer tick refreshed unrelated columns or lost progress.");
            notifying.PropertyChanged -= listener;
            void DrainDispatcher()
            {
                var frame = new DispatcherFrame();
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }
            DrainDispatcher();
            var before = GC.GetTotalMemory(true);
            for (var iteration = 0; iteration < 10; iteration++)
            {
                typeof(MainWindow).GetMethod("RefreshJobs", flags)!.Invoke(window, [null]);
                window.UpdateLayout();
                DrainDispatcher();
            }
            view = (System.Windows.Data.ListCollectionView)grid.ItemsSource;
            if (view.Count != count || !rows.SequenceEqual(view.SourceCollection.Cast<object>()))
                throw new Exception("Repeated refresh did not preserve the existing job rows.");
            Console.WriteLine($"Managed heap delta after 10 refreshes: {(GC.GetTotalMemory(true) - before) / (1024d * 1024):F1} MiB");


            clock.Restart();
            var report = rows[0].GetType().GetMethod("Report")!;
            foreach (var row in rows) report.Invoke(row, ["Downloaded update", null]);
            var counts = (TextBlock)window.FindName("JobStatusCounts");
            if (!counts.Text.Contains($"{count - count / 10} updates") || !counts.Text.Contains($"{count / 10} disabled"))
                throw new Exception("Large profile status count is incorrect: " + counts.Text);
            foreach (var row in rows) report.Invoke(row, ["Failed", null]);
            if (!counts.Text.Contains($"{count - count / 10} failed") || !counts.Text.Contains("0 updates"))
                throw new Exception("Status transition counts are incorrect: " + counts.Text);
            Console.WriteLine($"{2 * count} status changes: {clock.ElapsedMilliseconds}ms");
            var firstEnabled = rows[1];
            firstEnabled.GetType().GetMethod("ReportChecking")!.Invoke(firstEnabled, null);
            if (!counts.Text.Contains($"{count - count / 10 - 1} failed")) throw new Exception("Running status must leave failed count.");
            report.Invoke(firstEnabled, ["Up to date", null]);
            if (!counts.Text.Contains("1 finished")) throw new Exception("Running to success count is wrong.");
            var firstXml = (XElement)firstEnabled.GetType().GetProperty("Xml")!.GetValue(firstEnabled)!;
            firstXml.SetElementValue("Enabled", false);
            typeof(MainWindow).GetMethod("RefreshJobs", flags)!.Invoke(window, [null]);
            if (!counts.Text.Contains($"{count / 10 + 1} disabled") || !counts.Text.Contains("0 finished"))
                throw new Exception("Rebuilding the list must recount enabled changes.");
        }
        finally { window.Close(); }
    }
    private static void VerifyJobTyping(string folder)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var path = Path.Combine(folder, "job-typing.xml");
        var jobs = new[] { "Alpha", "Alpine", "Bravo", "Builder", "Compiler", "Utility" }.Select(name =>
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", name)));
        new XDocument(new XElement("Jobs", jobs)).Save(path);
        var window = new MainWindow();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(window, [path]);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            var toolbar = (WrapPanel)window.FindName("JobActions");
            var toolbarButtons = toolbar.Children.OfType<Button>()
                .Concat(toolbar.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<Button>()));
            if (toolbarButtons.Any(button => button.Content is string text && text.StartsWith('_')))
                throw new Exception("A job toolbar action still registers a plain-letter mnemonic.");
            object Find(string name) => grid.Items.Cast<object>().Single(row =>
                (string?)row.GetType().GetProperty("Name")!.GetValue(row) == name);
            var probe = Find("Alpha");
            var rowType = probe.GetType();
            var reportStatus = rowType.GetMethod("ReportTransferStatus", flags)!;
            var transferType = reportStatus.GetParameters()[0].ParameterType;
            var phaseType = transferType.GetProperty("Phase")!.PropertyType;
            void VerifyProgress(string phase, long received, long? total, string label, bool indeterminate, int percent)
            {
                reportStatus.Invoke(probe, [Activator.CreateInstance(transferType, Enum.Parse(phaseType, phase), received, total)]);
                if ((string?)rowType.GetProperty("ProgressLabel")!.GetValue(probe) != label ||
                    (bool)rowType.GetProperty("IsIndeterminate")!.GetValue(probe)! != indeterminate ||
                    (int)rowType.GetProperty("Progress")!.GetValue(probe)! != percent)
                    throw new Exception("Incorrect progress display for " + phase + ": " + rowType.GetProperty("ProgressLabel")!.GetValue(probe) + ", " + rowType.GetProperty("IsIndeterminate")!.GetValue(probe) + ", " + rowType.GetProperty("Progress")!.GetValue(probe));
            }
            string Tooltip() => (string)rowType.GetProperty("ProgressTooltip")!.GetValue(probe)!;
            VerifyProgress("Fetching", 0, null, "Fetching...", true, 0);
            if (Tooltip() != "Fetching...") throw new Exception("Fetching should not display speed or ETA.");
            VerifyProgress("Downloading", 524288, 1048576, "512 KB / 1 MB - 50%", false, 50);
            if (!Tooltip().Contains("Speed: Calculating...") || !Tooltip().Contains("ETA: Calculating..."))
                throw new Exception("New transfer must calculate speed and ETA rather than guess.");
            VerifyProgress("Downloading", 2097152, 10485760, "2 MB / 10 MB - 20%", false, 20);
            var rate = rowType.GetField("transferRate", flags)!.GetValue(probe)!;
            var record = rate.GetType().GetMethod("Record", flags)!;
            long tick = System.Diagnostics.Stopwatch.GetTimestamp();
            long sec = System.Diagnostics.Stopwatch.Frequency;
            record.Invoke(rate, [0L, tick - sec]);
            record.Invoke(rate, [2097152L, tick]);
            if (!Tooltip().Contains("MB/s") || Tooltip().Contains("ETA: Calculating..."))
                throw new Exception("Known-size download tooltip lacks speed/ETA: " + Tooltip());
            record.Invoke(rate, [0L, tick - 7 * sec]);
            record.Invoke(rate, [2097152L, tick - 6 * sec]);
            if (!Tooltip().Contains("Speed: 0 B/s") || !Tooltip().Contains("ETA: Waiting for data"))
                throw new Exception("Stalled download tooltip did not clear ETA: " + Tooltip());
            var restarted = Activator.CreateInstance(transferType, Enum.Parse(phaseType, "Downloading"), 1048576L, 10485760L)!;
            transferType.GetProperty("Restarted", flags)!.SetValue(restarted, true);
            reportStatus.Invoke(probe, [restarted]);
            if (!Tooltip().Contains("1 MB / 10 MB") || !Tooltip().Contains("Speed: Calculating..."))
                throw new Exception("Restarted transfer retained stale progress or rate.");
            VerifyProgress("Downloading", 1048576, null, "1 MB received", true, 0);
            if (!Tooltip().Contains("Speed:") || !Tooltip().Contains("ETA: Unknown (file size unavailable)"))
                throw new Exception("Unknown-size transfer tooltip fabricated ETA.");
            VerifyProgress("Verifying", 1048576, 1048576, "Verifying...", true, 0);
            if (Tooltip() != "Verifying...") throw new Exception("Verification retained speed and ETA.");
            foreach (var (phase, label) in new[] { ("Saving", "Saving..."), ("RetryingTransfer", "Retrying..."), ("Resuming", "Resuming...") })
            {
                VerifyProgress(phase, 0, null, label, true, 0);
                if (Tooltip() != label || !(bool)rowType.GetProperty("IsDownloading", flags)!.GetValue(probe)!)
                    throw new Exception("Incorrect active transfer stage: " + phase);
            }
            rowType.GetMethod("Report")!.Invoke(probe, ["Canceled", null]);
            if ((Visibility)rowType.GetProperty("ProgressVisibility")!.GetValue(probe)! != Visibility.Collapsed)
                throw new Exception("Idle job without a file must hide progress.");
            var sizeColumn = grid.Columns.Single(column => Equals(column.Header, "Size"));
            if (sizeColumn.SortMemberPath != "Size") throw new Exception("Size column does not sort by bytes.");
            var savedFile = Path.Combine(folder, "size-probe.bin");
            File.WriteAllBytes(savedFile, new byte[1024]);
            var probeXml = (XElement)rowType.GetProperty("Xml")!.GetValue(probe)!;
            probeXml.SetElementValue("PreviousLocation", savedFile);
            rowType.GetMethod("Report")!.Invoke(probe, ["Up to date", null]);
            if ((long?)rowType.GetProperty("Size")!.GetValue(probe) != 1024 ||
                (string?)rowType.GetProperty("SizeLabel")!.GetValue(probe) != "1 KB" ||
                (Visibility)rowType.GetProperty("ProgressVisibility")!.GetValue(probe)! != Visibility.Collapsed)
                throw new Exception("Idle file size must be separate from progress.");
            var valueMethod = typeof(MainWindow).GetMethod("JobListValue", BindingFlags.NonPublic | BindingFlags.Static)!;
            if (valueMethod.Invoke(null, [probe, "Size", false]) is not long bytes || bytes != 1024 ||
                valueMethod.Invoke(null, [probe, "Size", true]) is not long groupedBytes || groupedBytes != 1024 ||
                valueMethod.Invoke(null, [Find("Bravo"), "Size", false]) is not null)
                throw new Exception("Size sorting/grouping must compare numeric bytes, not the job name.");
            rowType.GetMethod("ReportRemoteSize", flags)!.Invoke(probe, [2048L]);
            rowType.GetMethod("Report")!.Invoke(probe, ["Update available", null]);
            if ((string?)rowType.GetProperty("ProgressLabel")!.GetValue(probe) != "2 KB" ||
                (string?)rowType.GetProperty("SizeLabel")!.GetValue(probe) != "1 KB")
                throw new Exception("Update size must not replace installed file size.");
            probeXml.Element("PreviousLocation")!.Remove();
            rowType.GetMethod("Report")!.Invoke(probe, ["Canceled", null]);
            void Type(string text, string expected)
            {
                var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                    new TextComposition(InputManager.Current, grid, text))
                {
                    RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
                };
                grid.RaiseEvent(input);
                if (!input.Handled || grid.SelectedItems.Count != 1 || !ReferenceEquals(grid.SelectedItem, Find(expected)))
                    throw new Exception($"Typing '{text}' did not select '{expected}'.");
            }

            grid.SelectedItem = Find("Builder");
            Type("A", "Alpha");
            Type("l", "Alpha");
            Type("p", "Alpha");
            Type("i", "Alpine");
            var time = typeof(MainWindow).GetField("lastJobTyping", flags)!;
            time.SetValue(window, System.Diagnostics.Stopwatch.GetTimestamp() - 2 * System.Diagnostics.Stopwatch.Frequency);
            Type("b", "Bravo");
            Type("B", "Builder");
            Type("b", "Bravo");
            time.SetValue(window, System.Diagnostics.Stopwatch.GetTimestamp() - 2 * System.Diagnostics.Stopwatch.Frequency);
            Type("u", "Utility");
            time.SetValue(window, System.Diagnostics.Stopwatch.GetTimestamp() - 2 * System.Diagnostics.Stopwatch.Frequency);
            Type("c", "Compiler");

            // Delete must open the same confirmation as the context menu, even
            // after focus moves to a toolbar control; cancel must preserve jobs.
            var deleteSource = PresentationSource.FromVisual(window)!;
            var originalCount = grid.Items.Count;
            toolbarButtons.First(button => button.IsEnabled && button.Focusable).Focus();
            var shown = false;
            var cancel = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            cancel.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>()
                    .FirstOrDefault(item => item.Owner == window && item.IsVisible);
                if (dialog is null) return;
                shown = dialog.Title == "Delete jobs";
                cancel.Stop();
                dialog.Close();
            };
            cancel.Start();
            var delete = new KeyEventArgs(Keyboard.PrimaryDevice, deleteSource, Environment.TickCount, Key.Delete)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(delete);
            cancel.Stop();
            if (!delete.Handled || !shown || grid.Items.Count != originalCount)
                throw new Exception("Delete did not open the cancellable Delete jobs dialog.");

            var job = Find("Compiler");
            var jobType = job.GetType();
            var icon = jobType.GetProperty("Icon")!;
            var report = jobType.GetMethod("Report")!;
            var unassigned = icon.GetValue(job);
            report.Invoke(job, ["Up to date", null]);
            var current = icon.GetValue(job);
            report.Invoke(job, ["Update available", null]);
            var available = icon.GetValue(job);
            report.Invoke(job, ["Downloaded update", null]);
            var downloaded = icon.GetValue(job);
            jobType.GetMethod("ReportChecking")!.Invoke(job, null);
            var checking = icon.GetValue(job);
            if (new[] { unassigned, current, available, downloaded, checking }.Distinct().Count() != 5)
                throw new Exception("An updated job icon matched another status.");
            typeof(MainWindow).GetMethod("ShowFind", flags)!.Invoke(window, [window, new RoutedEventArgs()]);
            var search = (TextBox)window.FindName("Search");
            search.Text = "Builder";
            if (grid.Items.Count != 1)
                throw new Exception("Expected Find to show just the Builder job.");
            time.SetValue(window, System.Diagnostics.Stopwatch.GetTimestamp() - 2 * System.Diagnostics.Stopwatch.Frequency);
            Type("b", "Builder");
            if (grid.Items.Count != 1 || search.Text != "Builder")
                throw new Exception("Typing in the job list changed the Find filter.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: typing selects by name without toolbar mnemonics, respects Find, and job icons stay distinct.");
    }

    private static void VerifyForgeSettings()
    {
        var window = new MainWindow();
        try
        {
            var panel = new StackPanel();
            var read = (Func<Dictionary<string, string[]>>)typeof(MainWindow)
                .GetMethod("AddApiSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [panel])!;
            var service = panel.Children.OfType<ComboBox>().First();
            var servers = panel.Children.OfType<ComboBox>().Last();
            var host = panel.Children.OfType<StackPanel>().Single();
            void Enter(int index, string value)
            {
                service.SelectedIndex = index;
                var page = host.Children.OfType<StackPanel>().Single(item => item.Visibility == Visibility.Visible);
                page.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rows = page.Children.OfType<StackPanel>().Single();
                rows.Children.OfType<DockPanel>().Last().Children.OfType<PasswordBox>().Single().Password = value;
            }
            if (service.SelectedIndex != 1 || servers.Visibility != Visibility.Collapsed ||
                !service.Items.Cast<string>().SequenceEqual(new[] { "Forgejo", "GitHub", "GitLab" }))
                throw new Exception("Incorrect service list or default.");
            Enter(0, "forge-fixture");
            if (!Equals(servers.SelectedItem, "https://codeberg.org")) throw new Exception("Missing Codeberg.");
            Enter(2, "glpat-fixture");
            if (!Equals(servers.SelectedItem, "https://gitlab.com")) throw new Exception("Missing GitLab.");
            service.SelectedIndex = 0;
            servers.SelectedIndex = 1;
            var controls = panel.Children.OfType<WrapPanel>().Single();
            if (controls.Visibility != Visibility.Visible) throw new Exception("Server setup did not open.");
            controls.Children.OfType<TextBox>().Single().Text = "https://git.example.test:8443";
            controls.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (servers.SelectedIndex != 1 || !Equals(servers.SelectedItem, "https://git.example.test:8443") ||
                controls.Visibility != Visibility.Collapsed) throw new Exception("New server was not sorted and selected.");
            Enter(0, "self-hosted-fixture");
            service.SelectedIndex = 2;
            if (servers.Items.Count != 2) throw new Exception("Forgejo server appeared under GitLab.");
            service.SelectedIndex = 0;
            if (servers.SelectedIndex != 1) throw new Exception("Service switch lost selected server.");
            var saved = read();
            foreach (var key in new[] { "ForgejoRelease|https://codeberg.org", "GitLabRelease|https://gitlab.com",
                "ForgejoRelease|https://git.example.test:8443" })
                if (saved[key].Single().Contains("fixture", StringComparison.Ordinal))
                    throw new Exception("API settings returned an unprotected token.");
            Console.WriteLine("PASS: provider switching and encrypted server-specific API settings.");
        }
        finally { window.Close(); }
    }

    private static void VerifyGitHubSources()
    {
        VerifyForgeSettings();
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        const string repository = "https://github.com/example/repo";
        var release = new XElement("GitHubRelease", new XElement("Repository", repository), new XElement("Tag", "v1"),
            new XElement("Asset", "file.zip"));
        var artifact = new XElement("GitHubArtifact", new XElement("Repository", repository), new XElement("Name", "windows-x64"),
            new XElement("Branch", "main"));
        var filtered = new XElement("GitHubArtifact",
            new XElement("Repository", repository + "/actions?query="
                + "workflow%3A%22Release%20build%20%2F%20upload%22%20is%3Asuccess%20branch%3Amain%20event%3Apush"),
            new XElement("Name", "windows-x64"), new XElement("Branch", ""));
        var raw = new XElement("GitHubRawFile", new XElement("Repository", repository), new XElement("Ref", "main"),
            new XElement("Path", "files/a b.txt"));
        var archive = new XElement("GitHubArchive", new XElement("Repository", repository), new XElement("Ref", "master"), new XElement("Format", "tar.gz"));
        foreach (var source in new[] { release, artifact, filtered, raw, archive })
        {
            var job = new XElement("ApplicationJob", new XElement("Name", "GitHub fixture"),
                new XElement("SourceType", source.Name.LocalName), new XElement(source));
            var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), instance, null, [job, false, null], null)!;
            try
            {
                var provider = (ComboBox)editor.FindName("DownloadSource");
                var type = (ComboBox)editor.FindName("GitHubType");
                if (!Equals((provider.SelectedItem as ComboBoxItem)?.Tag, "GitHub")
                    || !Equals((type.SelectedItem as ComboBoxItem)?.Tag, source.Name.LocalName))
                    throw new Exception("The saved source did not select the correct GitHub picker.");
                typeof(JobEditor).GetMethod("SaveDownloadSource", instance)!.Invoke(editor, null);
                var saved = (XElement)typeof(JobEditor).GetProperty("Job", instance)!.GetValue(editor)!;
                if (!XNode.DeepEquals(source, saved.Element(source.Name)))
                    throw new Exception("GitHub source settings did not round-trip through the editor.");
                if (ReferenceEquals(source, release) || ReferenceEquals(source, artifact))
                {
                    var box = (ComboBox)editor.FindName(ReferenceEquals(source, release) ? "GitHubAsset" : "GitHubArtifactName");
                    var filter = typeof(JobEditor).GetMethod("FilterAssetNames", instance)!;
                    box.ItemsSource = new[] { "app-linux-x64.zip", "app-windows-x64.zip", "app-WINDOWS-arm64.zip", "app-macos.zip" };
                    box.Text = "windows x64";
                    filter.Invoke(editor, [box, box.Text, null]);
                    if (!box.Items.Cast<string>().SequenceEqual(["app-windows-x64.zip"]) || box.Text != "windows x64")
                        throw new Exception("Asset picker search failed to match case-insensitive terms or preserve text.");
                    box.Text = "missing";
                    filter.Invoke(editor, [box, box.Text, null]);
                    if (box.Items.Count != 0 || box.Text != "missing")
                        throw new Exception("Asset picker search should permit no matches.");
                    box.Text = "";
                    filter.Invoke(editor, [box, "", null]);
                    if (box.Items.Count != 4)
                        throw new Exception("Clearing asset picker search did not restore all loaded files.");
                    box.Text = ReferenceEquals(source, release) ? "app-windows-*.zip" : "custom-artifact";
                    filter.Invoke(editor, [box, box.Text, null]);
                    typeof(JobEditor).GetMethod("SaveDownloadSource", instance)!.Invoke(editor, null);
                    if ((string?)saved.Element(source.Name)!.Element(ReferenceEquals(source, release) ? "Asset" : "Name") != box.Text)
                        throw new Exception("Asset picker must preserve manually entered patterns.");
                    if (ReferenceEquals(source, release))
                    {
                        var text = box.Text;
                        ((TextBox)editor.FindName("GitHubTag")).Text = "v2";
                        if (box.ItemsSource is not null || box.Text != text)
                            throw new Exception("Changing release tag must invalidate the loaded assets without losing the filename pattern.");
                    }
                }
                if (ReferenceEquals(source, filtered))
                {
                    ComboBox Box(string suffix) => (ComboBox)editor.FindName("GitHubArtifact" + suffix);
                    if (Box("Workflow").Text != "Release build / upload" || Box("Branch").Text != "main"
                        || Box("Status").Text != "success" || Box("Event").Text != "push")
                        throw new Exception("Pasting an Actions URL did not populate the artifact filters.");
                    Box("Event").Text = "schedule";
                    Box("Branch").Text = "(Any)";
                    typeof(JobEditor).GetMethod("SaveDownloadSource", instance)!.Invoke(editor, null);
                    var edited = Uri.UnescapeDataString((string)saved.Element(source.Name)!.Element("Repository")!);
                    if (!edited.Contains("event:schedule", StringComparison.Ordinal) || edited.Contains("branch:", StringComparison.Ordinal))
                        throw new Exception("Editing the dropdowns did not update and clear the saved Actions filters.");
                }
            }
            finally { editor.Close(); }
        }

        var draftJob = new XElement("ApplicationJob", new XElement("Name", "Provider draft"),
            new XElement("SourceType", "GitHubRelease"), new XElement(release));
        var draftEditor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), instance, null, [draftJob, false, null], null)!;
        try
        {
            var provider = (ComboBox)draftEditor.FindName("DownloadSource");
            void SelectProvider(string key) => provider.SelectedItem = provider.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, key));
            var address = (TextBox)draftEditor.FindName("GitHubRepository");
            address.Text = "https://github.com/example/draft";
            SelectProvider("FixedUrl");
            SelectProvider("GitHub");
            if (address.Text != "https://github.com/example/draft")
                throw new Exception("Switching providers lost the repository draft.");

            draftJob.SetElementValue("SourceType", "FixedUrl");
            const string replacement = "https://github.com/example/replacement";
            draftJob.Element("GitHubRelease")!.SetElementValue("Repository", replacement);
            ((TextBox)draftEditor.FindName("XmlText")).Text = draftJob.ToString();
            typeof(JobEditor).GetMethod("LoadXml", instance)!.Invoke(draftEditor, [draftEditor, new RoutedEventArgs()]);
            SelectProvider("GitHub");
            typeof(JobEditor).GetMethod("SaveDownloadSource", instance)!.Invoke(draftEditor, null);
            var savedJob = (XElement)typeof(JobEditor).GetProperty("Job", instance)!.GetValue(draftEditor)!;
            if (address.Text != replacement || (string?)savedJob.Element("GitHubRelease")?.Element("Repository") != replacement)
                throw new Exception("A stale repository draft overrode the loaded job XML.");
        }
        finally { draftEditor.Close(); }

        var sfJob = new XElement("ApplicationJob", new XElement("Name", "SourceForge fixture"), new XElement("SourceType", "SourceForgeRelease"),
            new XElement("SourceForgeRelease", new XElement("Project", "sevenzip"), new XElement("Folder", "7-Zip"), new XElement("Pattern", "file.zip"), new XElement("Fallback", "{url}")));
        var sfEditor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), instance, null, [sfJob, false, null], null)!;
        try
        {
            var searchable = (ComboBox[])typeof(JobEditor).GetProperty("SearchableSourceBoxes", instance)!.GetValue(sfEditor)!;
            foreach (var name in new[] { "SourceForgePattern", "GitHubAsset", "GitHubArtifactName", "GitHubArtifactWorkflow", "GitHubArtifactEvent", "GitHubArtifactStatus", "GitHubArtifactBranch" })
                if (!searchable.Contains((ComboBox)sfEditor.FindName(name))) throw new Exception("Missing shared search for " + name);
            var box = (ComboBox)sfEditor.FindName("SourceForgePattern");
            box.ItemsSource = new[] { "NikGapps-Addon-17-GoogleClock-20261119-signed.zip", "NikGapps-Addon-17-Contacts-20261119-signed.zip" };
            box.Text = "googleclock signed";
            typeof(JobEditor).GetMethod("FilterAssetNames", instance)!.Invoke(sfEditor, [box, box.Text, null]);
            if (box.Items.Count != 1 || box.Text != "googleclock signed") throw new Exception("SourceForge picker did not filter and preserve search text.");
            box.Text = "NikGapps-Addon-{android}-GoogleClock-*-signed.zip";
            typeof(JobEditor).GetMethod("SaveDownloadSource", instance)!.Invoke(sfEditor, null);
            var saved = (XElement)typeof(JobEditor).GetProperty("Job", instance)!.GetValue(sfEditor)!;
            if ((string?)saved.Element("SourceForgeRelease")?.Element("Pattern") != box.Text) throw new Exception("SourceForge picker changed the saved template.");
        }
        finally { sfEditor.Close(); }

        var core = Assembly.Load("Ketarin.Core");
        var github = core.GetType("GitHubAdditionalSources")!;
        var rawUrl = (Uri)github.GetMethod("RepositoryFile", api)!.Invoke(null, [raw])!;
        if (rawUrl.AbsoluteUri != "https://raw.githubusercontent.com/example/repo/main/files/a%20b.txt")
            throw new Exception("The GitHub file path was not escaped and resolved correctly.");

        using var feed = new HttpClient(new GitHubFixtureHandler());
        var find = github.GetMethod("FindArtifactAsync", api)!;
        var task = (Task)find.Invoke(null, [feed, artifact, CancellationToken.None])!;
        task.GetAwaiter().GetResult();
        var selected = task.GetType().GetProperty("Result")!.GetValue(task)!;
        var selectedType = selected.GetType();
        var download = (Uri)selectedType.GetProperty("Download")!.GetValue(selected)!;
        if (download.AbsoluteUri != "https://api.github.com/repos/example/repo/actions/artifacts/12/zip"
            || !Equals(selectedType.GetProperty("FileName")!.GetValue(selected), "windows-x64.zip"))
            throw new Exception("The artifact selector failed to choose the newest non-expired artifact from the requested branch.");
        task = (Task)find.Invoke(null, [feed, filtered, CancellationToken.None])!;
        task.GetAwaiter().GetResult();
        selected = task.GetType().GetProperty("Result")!.GetValue(task)!;
        if (((Uri)selectedType.GetProperty("Download")!.GetValue(selected)!).AbsolutePath != "/repos/example/repo/actions/artifacts/25/zip")
            throw new Exception("The Actions link failed to choose the artifact from the matching workflow run.");
        var filters = github.GetMethod("ConfigureArtifact", api)!.Invoke(null, [filtered])!;
        var options = ((Task<(string[] Workflows, string[] Branches, string[] Events)>)github
            .GetMethod("ListArtifactOptionsAsync", api)!.Invoke(null, [feed, filters, CancellationToken.None])!).GetAwaiter().GetResult();
        var names = ((Task<string[]>)github.GetMethod("ListArtifactNamesAsync", api)!
            .Invoke(null, [feed, filters, CancellationToken.None])!).GetAwaiter().GetResult();
        var branchOnly = github.GetMethod("ConfigureArtifact", api)!.Invoke(null, [artifact])!;
        var namesByBranch = ((Task<string[]>)github.GetMethod("ListArtifactNamesAsync", api)!
            .Invoke(null, [feed, branchOnly, CancellationToken.None])!).GetAwaiter().GetResult();
        if (!options.Workflows.SequenceEqual(["Release build / upload"]) || !options.Branches.SequenceEqual(["main"])
            || !options.Events.SequenceEqual(["push"]) || !names.SequenceEqual(["windows-x64"])
            || !namesByBranch.SequenceEqual(["windows-x64"]))
            throw new Exception("The GitHub picker did not load the expected dropdown options and artifact names.");
        var unsupported = new XElement(filtered);
        unsupported.Element("Repository")!.Value += "%20unknown%3Avalue";
        try
        {
            github.GetMethod("ConfigureArtifact", api)!.Invoke(null, [unsupported]);
            throw new Exception("The Actions link silently discarded an unsupported filter.");
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
        var tokens = core.GetType("GitHubReleaseSource")!.GetProperty("Tokens", api)!;
        var savedTokens = tokens.GetValue(null);
        tokens.SetValue(null, (Func<IReadOnlyList<string>>)(() => ["fixture-token"]));
        try
        {
            var transport = (HttpMessageHandler)Activator.CreateInstance(github.GetNestedType("ArtifactAuthorization", BindingFlags.NonPublic)!,
                new GitHubFixtureHandler(), "example/repo", "windows-x64.zip")!;
            using var client = new HttpClient(transport);
            using var response = client.GetAsync(download).GetAwaiter().GetResult();
            using var other = client.GetAsync("https://api.github.com/repos/other/repo/actions/artifacts/12/zip").GetAwaiter().GetResult();
            if (response.Content.Headers.ContentDisposition?.FileNameStar != "windows-x64.zip"
                || response.RequestMessage?.RequestUri != download || !response.IsSuccessStatusCode || !other.IsSuccessStatusCode)
                throw new Exception("Artifact download credentials, stable URL or filename were incorrect.");
        }
        finally { tokens.SetValue(null, savedTokens); }
        var ensure = core.GetType("DownloadRequest")!.GetMethod("EnsureSuccess", api)!;
        using var forbidden = new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
        void ExpectHttpError(string url, string expected)
        {
            try { ensure.Invoke(null, [forbidden, new Uri(url)]); }
            catch (TargetInvocationException error) when (error.InnerException is HttpRequestException http
                && http.StatusCode == System.Net.HttpStatusCode.Forbidden && http.Message.Contains(expected, StringComparison.Ordinal)
                && !http.Message.Contains("private-value", StringComparison.Ordinal)) { return; }
            throw new Exception("The HTTP error did not identify the request safely.");
        }
        ExpectHttpError("https://example.test/list/?C=M;O=D", "https://example.test/list/?C=M;O=D");
        ExpectHttpError("https://user:private-value@example.test/list/?token=private-value", "https://example.test/list/");
        Console.WriteLine("PASS: GitHub Actions filter editing and dropdown loading, scoped authentication, and HTTP errors with request URLs.");
    }

    private sealed class GitHubFixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (uri.AbsolutePath.EndsWith("/zip", StringComparison.Ordinal))
            {
                var expected = uri.AbsolutePath.StartsWith("/repos/example/", StringComparison.Ordinal) ? "fixture-token" : null;
                if (request.Headers.Authorization?.Parameter != expected)
                    throw new Exception("A GitHub token was omitted or sent outside the configured repository.");
                response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://storage.example.test/signed?token=test");
                response.Content = new ByteArrayContent([1, 2]);
            }
            else if (uri.AbsolutePath.EndsWith("/actions/workflows", StringComparison.Ordinal))
                response.Content = new StringContent("""
                    {"workflows":[{"id":7,"name":"Release build / upload","path":".github/workflows/release.yml"}]}
                    """);
            else if (uri.AbsolutePath.EndsWith("/actions/workflows/7/runs", StringComparison.Ordinal))
            {
                if (!uri.Query.Contains("status=success", StringComparison.Ordinal)
                    || !uri.Query.Contains("branch=main", StringComparison.Ordinal)
                    || !uri.Query.Contains("event=push", StringComparison.Ordinal))
                    throw new Exception("GitHub Actions filters were not sent to the workflow runs endpoint.");
                response.Content = new StringContent("""{"workflow_runs":[{"id":40},{"id":39}]}""");
            }
            else if (uri.AbsolutePath.EndsWith("/actions/runs", StringComparison.Ordinal))
                response.Content = new StringContent("""{"workflow_runs":[{"id":39,"head_branch":"main","event":"push"}]}""");
            else if (uri.AbsolutePath.EndsWith("/actions/runs/40/artifacts", StringComparison.Ordinal))
                response.Content = new StringContent("""{"artifacts":[]}""");
            else if (uri.AbsolutePath.EndsWith("/actions/runs/39/artifacts", StringComparison.Ordinal))
                response.Content = new StringContent("""
                    {"artifacts":[{"id":25,"name":"windows-x64","expired":false,"created_at":"2026-01-25T00:00:00Z","size_in_bytes":2}]}
                    """);
            else
            {
                if (!uri.Query.Contains("name=windows-x64", StringComparison.Ordinal))
                    throw new Exception("GitHub requests must filter by the configured artifact name.");
                response.Content = new StringContent("""
                    {"artifacts":[
                        {"id":15,"name":"windows-x64","expired":true,"created_at":"2026-01-15T00:00:00Z","size_in_bytes":2,"workflow_run":{"head_branch":"main"}},
                        {"id":14,"name":"windows-x64","expired":false,"created_at":"2026-01-14T00:00:00Z","size_in_bytes":2,"workflow_run":{"head_branch":"dev"}},
                        {"id":11,"name":"windows-x64","expired":false,"created_at":"2026-01-11T00:00:00Z","size_in_bytes":2,"workflow_run":{"head_branch":"main"}},
                        {"id":12,"name":"windows-x64","expired":false,"created_at":"2026-01-12T00:00:00Z","size_in_bytes":2,"workflow_run":{"head_branch":"main"}}
                    ]}
                    """);
            }
            return Task.FromResult(response);
        }
    }

    private static void VerifyProfileAddingAndMigration(string folder)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var add = typeof(MainWindow).GetMethod("AddProfileFiles", instance)!;
        var pathField = typeof(MainWindow).GetField("backupPath", instance)!;
        var profilesField = typeof(MainWindow).GetField("profilePaths", instance)!;
        var storage = Assembly.Load("Ketarin.Core").GetType("JobDatabase")!;
        var source = Path.Combine(folder, "profile-import.xml");
        var output = Path.Combine(folder, "profile-import.db");
        var existing = Path.Combine(folder, "existing-profile.db");
        var skipped = Path.Combine(folder, "skipped-profile.xml");
        var legacy = Path.Combine(folder, "legacy-profile.db");
        var migrated = Path.Combine(folder, "migrated-profile.db");
        var id = Guid.NewGuid();
        var document = new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
            new XAttribute("Guid", id), new XElement("Name", "XML import fixture"))));
        document.Save(source);
        document.Save(skipped);
        storage.GetMethod("Create", api)!.Invoke(null, [document, existing]);
        var original = File.ReadAllBytes(source);
        var window = new MainWindow();
        try
        {
            string? Destination(string path) => path == source ? output : null;
            add.Invoke(window, [new[] { source, skipped, existing }, (Func<string, string?>)Destination]);
            var profiles = (IEnumerable<string>)profilesField.GetValue(window)!;
            if (!profiles.Contains(output) || !profiles.Contains(existing) || profiles.Contains(source)
                || pathField.GetValue(window) is not null || File.Exists(Path.ChangeExtension(skipped, ".db")))
                throw new Exception("Adding database and XML files did not update the dashboard as expected.");
            XElement ReadJob(string path) => ((XDocument)storage.GetMethod("Open", api)!.Invoke(null, [path])!)
                .Root!.Elements("ApplicationJob").Single();
            var job = ReadJob(output);
            if ((Guid?)job?.Attribute("Guid") != id || (string?)job?.Element("Name") != "XML import fixture")
                throw new Exception("The database profile differs from the XML fixture.");
            var saved = File.ReadAllBytes(output);
            try
            {
                typeof(MainWindow).GetMethod("SaveNewProfile", api)!.Invoke(null, [document, source, output]);
                throw new Exception("Adding an XML profile accepted an existing database as the destination.");
            }
            catch (TargetInvocationException error) when (error.InnerException is IOException) { }
            if (!original.SequenceEqual(File.ReadAllBytes(source))
                || !saved.SequenceEqual(File.ReadAllBytes(output)))
                throw new Exception("Adding an XML profile modified an existing file.");

            var cards = (ItemsControl)window.FindName("ProfileCards");
            var row = cards.Items.Cast<object>().Single(item =>
                Equals(item.GetType().GetProperty("Path")!.GetValue(item), output));
            typeof(MainWindow).GetMethod("OpenProfileRow", instance)!.Invoke(window,
                [new Button { Tag = row }, new RoutedEventArgs(Button.ClickEvent)]);
            if (!Equals(pathField.GetValue(window), output))
                throw new Exception("The added XML profile could not be opened from its row.");

            storage.GetMethod("WithDatabase", api)!.Invoke(null, [legacy, 6, (Action<IntPtr>)(db =>
                storage.GetMethod("Execute", api)!.Invoke(null, [db, $"""
                    CREATE TABLE jobs (JobGuid TEXT, ApplicationName TEXT, FixedDownloadUrl TEXT);
                    CREATE TABLE variables (JobGuid TEXT, VariableName TEXT);
                    INSERT INTO jobs VALUES ('{id:D}', 'Legacy migration fixture', 'https://example.test/package.zip');
                    """, null]))]);
            var legacyOriginal = File.ReadAllBytes(legacy);
            var migratedFromAdd = Path.Combine(folder, "added-legacy.db");
            add.Invoke(window, [new[] { legacy }, (Func<string, string?>)(_ => null)]);
            if (profiles.Contains(legacy) || File.Exists(migratedFromAdd))
                throw new Exception("Canceling migration registered a legacy database.");
            add.Invoke(window, [new[] { legacy }, (Func<string, string?>)(_ => migratedFromAdd)]);
            if (!profiles.Contains(migratedFromAdd) || profiles.Contains(legacy)
                || (string?)ReadJob(migratedFromAdd).Element("Name") != "Legacy migration fixture"
                || !legacyOriginal.SequenceEqual(File.ReadAllBytes(legacy)))
                throw new Exception("Add profiles did not detect and migrate a legacy database separately.");
            typeof(MainWindow).GetMethod("MigrateLegacyProfile", instance)!.Invoke(window, [legacy, migrated]);
            if (!Equals(pathField.GetValue(window), migrated) || !profiles.Contains(migrated)
                || (string?)ReadJob(migrated).Element("Name") != "Legacy migration fixture"
                || !legacyOriginal.SequenceEqual(File.ReadAllBytes(legacy)))
                throw new Exception("The legacy database was not migrated, opened and registered separately.");
            Console.WriteLine("PASS: mixed profile adding, opening a profile from its row, legacy detection, canceled migration and both legacy migration paths.");
        }
        finally { window.Close(); }
    }

    private static void VerifyNativeShell(string folder, bool includeExplorer, bool fileAssociation)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const uint closeMessage = 0x0010;
        var packages = Directory.CreateDirectory(Path.Combine(folder, "Explorer fixture")).FullName;
        var package = Path.Combine(packages, $"Ketarin-shell-{Guid.NewGuid():N}.txt");
        File.WriteAllText(package, "Disposable shell acceptance fixture.");
        var profile = Path.Combine(folder, "native-shell.xml");
        new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
            new XElement("Name", "Shell fixture"), new XElement("PreviousLocation", package)))).Save(profile);
        var window = new MainWindow();
        dynamic? shell = includeExplorer
            ? Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)
            : null;
        dynamic? fixtureExplorer = null;
        var existingExplorerHandles = new HashSet<long>();
        var previousWindows = new HashSet<nint>();
        bool canInspectExplorer = true;
        var shellWarnings = new List<string>();
        nint propertiesWindow = 0;
        nint openedDocumentWindow = 0;
        void Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        bool WaitFor(Func<bool> condition)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                if (condition())
                    return true;
                Thread.Sleep(100);
            }
            while (timer.Elapsed < TimeSpan.FromSeconds(8));
            return false;
        }
        bool IsSelectedInExplorer()
        {
            foreach (dynamic candidate in ShellWindows())
            {
                try
                {
                    dynamic document = candidate.Document;
                    if (!string.Equals((string)document.Folder.Self.Path, packages, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!existingExplorerHandles.Contains(Convert.ToInt64(candidate.HWND)))
                        fixtureExplorer = candidate;
                    foreach (dynamic item in document.SelectedItems())
                        if (string.Equals((string)item.Path, package, StringComparison.OrdinalIgnoreCase))
                            return true;
                }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
                    or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            }
            return false;
        }
        IEnumerable<object> ShellWindows()
        {
            try { return ((System.Collections.IEnumerable)shell!.Windows()).Cast<object>().ToArray(); }
            catch (UnauthorizedAccessException)
            {
                canInspectExplorer = false;
                return [];
            }
        }
        bool FindProperties()
        {
            EnumWindows((handle, parameter) =>
            {
                var title = new System.Text.StringBuilder(256);
                var className = new System.Text.StringBuilder(32);
                _ = GetClassName(handle, className, className.Capacity);
                _ = GetWindowText(handle, title, title.Capacity);
                if (className.ToString() != "#32770"
                    || !title.ToString().StartsWith(Path.GetFileNameWithoutExtension(package), StringComparison.OrdinalIgnoreCase))
                    return true;
                propertiesWindow = handle;
                return false;
            }, 0);
            return propertiesWindow != 0;
        }
        bool FindOpenedDocument()
        {
            var stem = Path.GetFileNameWithoutExtension(package);
            EnumWindows((handle, parameter) =>
            {
                if (!IsWindowVisible(handle))
                    return true;
                var title = new System.Text.StringBuilder(256);
                _ = GetWindowText(handle, title, title.Capacity);
                if (!title.ToString().Contains(stem, StringComparison.OrdinalIgnoreCase))
                    return true;
                openedDocumentWindow = handle;
                return false;
            }, 0);
            return openedDocumentWindow != 0;
        }
        var dismissWarnings = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        dismissWarnings.Tick += (_, _) =>
        {
            var owner = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            EnumWindows((handle, parameter) =>
            {
                var title = new System.Text.StringBuilder(128);
                _ = GetWindowText(handle, title, title.Capacity);
                if (title.ToString() != "Ketarin" || GetWindow(handle, 4) != owner)
                    return true;
                EnumChildWindows(handle, (child, _) =>
                {
                    var value = new System.Text.StringBuilder(512);
                    _ = GetWindowText(child, value, value.Capacity);
                    if (value.Length > 0 && value.ToString() != "OK")
                        shellWarnings.Add(value.ToString());
                    return true;
                }, 0);
                PostMessage(handle, closeMessage, 0, 0);
                return true;
            }, 0);
        };
        try
        {
            Call("LoadBackup", profile);
            window.Show();
            ((DataGrid)window.FindName("Jobs")).SelectedIndex = 0;
            dismissWarnings.Start();
            if (fileAssociation)
            {
                EnumWindows((handle, parameter) => { previousWindows.Add(handle); return true; }, 0);
                Call("OpenDownloadedFile", window, new RoutedEventArgs());
                if (!WaitFor(FindOpenedDocument))
                    throw new Exception("The default application was not observed opening the saved fixture file."
                        + Environment.NewLine + string.Join(Environment.NewLine, shellWarnings));
                Console.WriteLine("PASS: Windows opened the saved text package in its default associated application.");
                return;
            }
            var selected = false;
            if (includeExplorer)
            {
                foreach (dynamic candidate in ShellWindows())
                    existingExplorerHandles.Add(Convert.ToInt64(candidate.HWND));
                Call("OpenOutputFolder", window, new RoutedEventArgs());
                selected = canInspectExplorer && WaitFor(() => IsSelectedInExplorer() || !canInspectExplorer) && canInspectExplorer;
                Console.WriteLine(canInspectExplorer
                    ? $"Explorer selected the disposable package: {selected}"
                    : "Explorer selection could not be inspected because Shell.Application denied access.");
            }
            Call("ShowFileProperties", window, new RoutedEventArgs());
            var properties = WaitFor(FindProperties);
            Console.WriteLine($"Windows opened its native Properties dialog: {properties}");
            if (includeExplorer && !selected || !properties)
            {
                var log = ((TextBox)window.FindName("Log")).Text;
                var status = ((TextBlock)window.FindName("Status")).Text;
                throw new Exception($"Native shell acceptance incomplete. {status}{Environment.NewLine}{log}{string.Join(Environment.NewLine, shellWarnings)}");
            }
        }
        finally
        {
            dismissWarnings.Stop();
            if (propertiesWindow != 0)
                PostMessage(propertiesWindow, closeMessage, 0, 0);
            if (openedDocumentWindow != 0 && !previousWindows.Contains(openedDocumentWindow))
                PostMessage(openedDocumentWindow, closeMessage, 0, 0);
            if (fixtureExplorer is not null)
                fixtureExplorer.Quit();
            window.Close();
        }
    }

    private delegate bool WindowCallback(nint handle, nint parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindow(nint handle, uint command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, System.Text.StringBuilder text, int capacity);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(nint handle, System.Text.StringBuilder text, int capacity);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint handle, uint message, nint wParam, nint lParam);

    private static void VerifyFileAndVariableExpansion(string folder)
    {
        var resolverType = Assembly.Load("Ketarin.Core").GetType("JobVariables")!;
        var instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        using var client = new System.Net.Http.HttpClient();
        var package = Path.Combine(folder, "saved package.zip");
        var replacement = Path.Combine(folder, "selected package.7z");
        var missing = Path.Combine(folder, "missing.bin");
        File.WriteAllBytes(package, new byte[1536]);
        File.WriteAllBytes(replacement, new byte[27]);
        var savedDate = new DateTime(2024, 3, 4, 13, 15, 0);
        File.SetLastWriteTime(package, savedDate);
        var relative = Path.GetRelativePath(AppContext.BaseDirectory, replacement);
        var job = new XElement("ApplicationJob", new XElement("PreviousLocation", package),
            new XElement("PreviousRelativeLocation", relative), new XElement("Variables",
                Variable("text", "  Abc,D,E  "), Variable("word", "Abc"), Variable("blank", ""),
                Variable("other", ""), Variable("multiline", "A\nB"), Variable("yyyy", "custom year")));
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;

        static XElement Variable(string name, string value) => new("item",
            new XElement("key", new XElement("string", name)),
            new XElement("value", new XElement("UrlVariable", new XElement("TextualContent", value))));

        object Resolver(XElement source) => Activator.CreateInstance(resolverType, instance, null,
            [client, source, (Action<string>)(_ => { }), false, false, null, false, false, /* forUpdate */ false], null)!;
        string Expand(object resolver, string template, bool keepUnknown = false) =>
            ((Task<string>)resolverType.GetMethod("ExpandAsync", instance)!.Invoke(resolver,
                [template, CancellationToken.None, keepUnknown, false, null])!).GetAwaiter().GetResult();
        void SetupFile(object resolver, string path) => resolverType.GetMethod("SetSetupFile", instance)!.Invoke(resolver, [path]);
        (string, string, string) Case(string expression, string expected, XElement? source = null) =>
            (expression, expected, Expand(Resolver(source ?? job), expression));

        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            var relativeJob = new XElement(job);
            relativeJob.SetElementValue("PreviousLocation", missing);
            var customFileJob = new XElement(job);
            customFileJob.Element("Variables")!.Add(Variable("file", "custom file"));
            var missingJob = new XElement(relativeJob);
            missingJob.Element("PreviousRelativeLocation")!.Remove();
            var selected = Resolver(job);
            SetupFile(selected, replacement);
            var timestamp = Resolver(job);
            resolverType.GetProperty("FileDate", instance)!.SetValue(timestamp, new DateTime(2025, 9, 6));
            var currentDay = DateTime.Now.ToString("dddd");
            var cases = new (string Expression, string Expected, string Actual)[]
            {
                Case("{file}", package),
                Case("{filesize}", "1536"),
                Case("{filesize:formatfilesize}", "1,50 KB"),
                Case("{file:filename}", "selected package.7z", relativeJob),
                Case("{file}", "custom file", customFileJob),
                ("selected setup file and size", replacement + "|27", Expand(selected, "{file}|{filesize}")),
                ("new setup file clears the old size", "missing.bin|{filesize}", AfterSelectingMissingFile()),
                ("missing saved file retains its path but not its size in preview", missing + "|{filesize}",
                    Expand(Resolver(missingJob), "{file}|{filesize}", keepUnknown: true)),
                Case("{f:dddd}/{f:MMMM}", "lundi/mars"),
                ("response file date in current culture", "samedi/septembre", Expand(timestamp, "{f:dddd}/{f:MMMM}")),
                Case("{dddd}", currentDay),
                Case("{yyyy}", "custom year"),
                Case("{text:trim}", "Abc,D,E"),
                Case("{text:split:,:-2}", "D"),
                Case("{word:split:,:8}", "Abc"),
                Case("{word:padleft:5:0}|{word:padright:5:.}", "00Abc|Abc.."),
                Case("{word:replace:A:X:extra}", "Xbc"),
                Case("{multiline:regex:A.B}", "A\nB"),
                Case(@"{word:replace:b:\:}", "A:c"),
                Case("{word:multireplacei:,:a,B:1,2}", "12c"),
                Case(@"{blank:ifempty:word\:toupper}", "ABC"),
                Case("{word:ifempty:undefined}", "Abc"),
                Case(@"{blank:ifempty:other\:ifempty\:word}", "Abc"),
            };
            foreach (var (expression, expected, actual) in cases)
            {
                if (actual != expected)
                    throw new Exception($"{expression}: expected '{expected}', got '{actual}'.");
            }

            var selfJob = new XElement(job);
            selfJob.Element("Variables")!.Add(Variable("first", "{blank:ifempty:first}"));
            var cyclic = Resolver(selfJob);
            RejectCycle("{first}");
            var mutualJob = new XElement(job);
            mutualJob.Element("Variables")!.Add(Variable("first", "{blank:ifempty:second}"),
                Variable("second", "{other:ifempty:first}"));
            cyclic = Resolver(mutualJob);
            RejectCycle("{first}");
            if (Expand(cyclic, "{word}") != "Abc")
                throw new Exception("A cycle left the variable resolver unusable.");

            string AfterSelectingMissingFile()
            {
                SetupFile(selected, missing);
                return Expand(selected, "{file:filename}|{filesize}", keepUnknown: true);
            }

            void RejectCycle(string expression)
            {
                try { _ = Expand(cyclic, expression); }
                catch (InvalidDataException error) when (error.Message.Contains("Circular dependency", StringComparison.Ordinal))
                {
                    return;
                }
                throw new Exception($"Expected a circular dependency for '{expression}'.");
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = originalCulture; }
        Console.WriteLine("PASS: 25 saved-file, date and variable-function checks.");
    }

    private static void VerifySettingsScriptEditors()
    {
        var preferencesType = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.DesktopPreferences")!;
        var settings = Activator.CreateInstance(preferencesType, true)!;
        var wraps = (Dictionary<string, bool>)preferencesType.GetProperty("WrapSettingsScripts")!.GetValue(settings)!;
        var source = new XElement("GlobalHooks", new XElement("ExecutePreCommand", "echo before"),
            new XElement("ExecutePreCommandType", "Batch"), new XElement("ExecuteBatchCommand", "echo batch"));
        var snippets = new XElement("Snippets", new XElement("Snippet", new XAttribute("Type", "Batch"),
            new XAttribute("Name", "Example"), "echo snippet"));
        var method = typeof(MainWindow).GetMethod("AddCommandEditors", BindingFlags.Static | BindingFlags.NonPublic)!;
        int saves = 0, runs = 0;
        foreach (var global in new[] { true, false, true, false })
        {
            var panel = new DockPanel();
            var window = new Window { Content = panel, Width = 800, Height = 500, ShowInTaskbar = false };
            var args = new object?[] { panel, source, new XElement(snippets),
                (Action<Window, string, string>)((owner, shell, code) =>
                {
                    if (owner != window || shell != "Batch" || !code.Contains("echo snippet"))
                        throw new Exception("Script run used the wrong context.");
                    runs++;
                }), (Func<string, IEnumerable<string>>)(field => field == "ExecuteBatchCommand" ? ["root"] : ["file", "version"]),
                settings, global, (Action)(() => saves++), null };
            method.Invoke(null, args);
            var read = (Func<XElement>)args[^1]!;
            window.Show();
            try
            {
                var selector = panel.Children.OfType<ComboBox>().Single();
                var host = panel.Children.OfType<ContentControl>().Single();
                var pane = (DockPanel)host.Content;
                var row = pane.Children.OfType<WrapPanel>().Single();
                var shell = row.Children.OfType<ComboBox>().Single();
                var wrap = row.Children.OfType<CheckBox>().Single();
                var script = pane.Children.OfType<TextBox>().Single();
                var prefix = global ? "Global:" : "Profile:";
                bool remembered = wraps.GetValueOrDefault(prefix + "ExecutePreCommand");
                if ((script.TextWrapping == TextWrapping.Wrap) != remembered || (wrap.IsChecked == true) != remembered)
                    throw new Exception("Settings word wrap was not restored for the correct scope.");
                var menu = script.ContextMenu;
                menu.PlacementTarget = script;
                menu.IsOpen = true;
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                MenuItem Item(string name) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, name));
                foreach (var label in new[] { "Script language", "Validate", "Run...", "Insert snippet", "Save as snippet", "Delete snippet",
                    "Undo", "Redo", "Cut", "Copy", "Paste", "Select all", "Clear", "Word wrap" })
                    _ = Item(label);
                if (Item("Validate").IsEnabled || !Item("Run...").IsEnabled)
                    throw new Exception("Batch script menu has incorrect validation/run state.");
                var variable = Item("Insert _variable").Items.OfType<MenuItem>().Single(item => ((TextBlock)item.Header).Text == "{version}");
                variable.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!script.Text.Contains("{version}")) throw new Exception("Variable menu did not insert a variable.");
                Item("Insert snippet").Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!script.Text.Contains("echo snippet")) throw new Exception("Settings snippet insertion failed.");
                Item("Run...").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!remembered)
                {
                    Item("Word wrap").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (script.TextWrapping != TextWrapping.Wrap || !wraps.GetValueOrDefault(prefix + "ExecutePreCommand"))
                        throw new Exception("Word wrap was not saved from the context menu.");
                }
                var cs = Item("Script language").Items.OfType<MenuItem>().Single(item => Equals(item.Header, "C# Script"));
                cs.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
                menu.IsOpen = true;
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                if (!Item("Validate").IsEnabled || !Equals(shell.SelectedValue, "CS"))
                    throw new Exception("Language switching did not update validation.");
                menu.IsOpen = false;
                selector.SelectedIndex = 2;
                var batch = ((DockPanel)host.Content).Children.OfType<TextBox>().Single();
                if (batch.TextWrapping != TextWrapping.NoWrap || batch.Text != "echo batch")
                    throw new Exception("A different command event inherited the wrong wrap or script.");
                batch.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, batch.ContextMenu));
                var batchVariables = batch.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Insert _variable"));
                if (batchVariables.Items.OfType<MenuItem>().Any(item => ((TextBlock)item.Header).Text == "{file}"))
                    throw new Exception("Batch completion should not offer job-specific variables.");
                var saved = read();
                if ((string?)saved.Element("ExecutePreCommandType") != "CS" ||
                    !saved.Element("ExecutePreCommand")!.Value.Contains("{version}") ||
                    (string?)source.Element("ExecutePreCommand") != "echo before" ||
                    (string?)saved.Element("ExecuteBatchCommand") != "echo batch")
                    throw new Exception("The script menu modified original settings instead of the staged draft.");
            }
            finally { window.Close(); }
        }
        if (saves != 2 || runs != 4) throw new Exception("Settings callbacks did not run exactly once per requested action.");
        Console.WriteLine("PASS: global/profile script menus, variables, snippets, language, run callback, draft isolation and independent wrap preferences.");
    }

    private static void VerifySetupEditor(App app)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var job = new XElement("ApplicationJob", new XElement("Name", "Test job"));
        var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [job, false, null], null)!;
        var theme = typeof(JobEditor).Assembly.GetType("Ketarin.Desktop.Themes")!;
        var appearance = typeof(JobEditor).Assembly.GetType("Ketarin.Desktop.Appearance")!;
        var applyTheme = theme.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var version in new[] { "Light", "Dark", "Black" })
        {
            applyTheme.Invoke(null, [app.Resources, Enum.Parse(appearance, version)]);
            var item = new MenuItem { Header = "Check", IsCheckable = true, IsChecked = true,
                Style = (Style)app.FindResource(typeof(MenuItem)) };
            item.ApplyTemplate();
            item.Measure(new Size(220, 32));
            item.Arrange(new Rect(0, 0, 220, 32));
            if (item.Template.FindName("CheckMark", item) is not FrameworkElement { Visibility: Visibility.Visible })
                throw new Exception("The themed menu lost its checkmark.");
            if (!Equals(item.Foreground, app.Resources["Text"]) || !Equals(item.Background, app.Resources["Surface"]))
                throw new Exception("Menu did not use the selected palette.");
        }
        // Validate the monitor-size policy without altering actual display settings.
        var constrain = typeof(JobEditor).Assembly.GetType("Ketarin.Desktop.DialogLayout")!
            .GetMethod("ConstrainDimensions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oversized = new Window { Width = 880, Height = 680, MinWidth = 780, MinHeight = 550 };
        constrain.Invoke(null, [oversized, 680d, 450d]);
        if (oversized.Width > 680 || oversized.Height > 450 ||
            oversized.MinWidth > oversized.Width || oversized.MinHeight > oversized.Height)
            throw new Exception("A window minimum overrode the available monitor size.");
        constrain.Invoke(null, [oversized, 610.75d, 390.5d]);
        if (oversized.Width != 602 || oversized.Height != 382)
            throw new Exception("Fractional work areas must round inward.");
        oversized.Close();
        var suggestionKey = typeof(JobEditor).GetMethod("SuggestionKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool HandlesSuggestion(Key key, ModifierKeys modifiers) => (bool)suggestionKey.Invoke(null, [key, modifiers])!;
        if (!HandlesSuggestion(Key.Tab, ModifierKeys.None) || HandlesSuggestion(Key.Tab, ModifierKeys.Shift)
            || HandlesSuggestion(Key.Down, ModifierKeys.Control) || HandlesSuggestion(Key.Enter, ModifierKeys.Shift))
            throw new Exception("Suggestions interfered with keyboard navigation.");
        var automatic = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        constrain.Invoke(null, [automatic, 600d, 400d]);
        if (automatic.MaxWidth > 600 || automatic.MaxHeight > 400)
            throw new Exception("A size-to-content dialog can exceed the monitor.");
        automatic.Close();
        foreach (var version in new[] { "Light", "Dark", "Black" })
        {
            applyTheme.Invoke(null, [app.Resources, Enum.Parse(appearance, version)]);
            foreach (var (control, checkedName) in new (System.Windows.Controls.Primitives.ToggleButton, string)[]
                { (new CheckBox { Content = "Check", IsChecked = true }, "Check"),
                  (new RadioButton { Content = "Radio", IsChecked = true }, "Dot") })
            {
                control.Style = (Style)app.FindResource(control.GetType());
                control.ApplyTemplate(); control.Measure(new Size(150, 25)); control.Arrange(new Rect(0, 0, 150, 25));
                if (control.Template.FindName(checkedName, control) is not FrameworkElement { Visibility: Visibility.Visible })
                    throw new Exception("The themed toggle lost the checked indicator.");
                if (control.Template.FindName("Indicator", control) is not Border indicator ||
                    !Equals(indicator.BorderBrush, app.Resources["Accent"]))
                    throw new Exception("The toggle indicator did not use the chosen palette.");
                control.IsChecked = false;
                if (control.Template.FindName(checkedName, control) is not FrameworkElement { Visibility: Visibility.Collapsed })
                    throw new Exception("Unchecked toggle retained its mark.");
            }
            var row = new ListBoxItem { Content = "Row", IsSelected = true,
                Style = (Style)app.FindResource(typeof(ListBoxItem)) };
            row.ApplyTemplate(); row.Measure(new Size(150, 28)); row.Arrange(new Rect(0, 0, 150, 28));
            if (row.Template.FindName("Chrome", row) is not Border selection ||
                !Equals(selection.Background, app.Resources["Selection"]) || !Equals(row.Foreground, app.Resources["OnSelection"]))
                throw new Exception("List selection did not use the chosen palette.");
        }
        var type = typeof(JobEditor).GetNestedType("DependencyList", BindingFlags.NonPublic)!;
        var choice = typeof(JobEditor).GetNestedType("DependencyChoice", BindingFlags.NonPublic)!;
        var list = (ListView)Activator.CreateInstance(type, true)!;
        var rows = Array.CreateInstance(choice, 2);
        rows.SetValue(Activator.CreateInstance(choice, flags, null, [Guid.NewGuid(), "A", "Z"], null), 0);
        rows.SetValue(Activator.CreateInstance(choice, flags, null, [Guid.NewGuid(), "B", "A"], null), 1);
        var setRows = type.GetMethod("SetRows", flags)!;
        setRows.Invoke(list, [rows]);
        var view = (GridView)list.View;
        var category = (GridViewColumnHeader)view.Columns[1].Header;
        string First() => (string)choice.GetProperty("Name")!.GetValue(list.Items[0])!;
        if (First() != "A") throw new Exception("Default dependency name order is incorrect.");
        category.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
        if (First() != "B") throw new Exception("Category ascending sort is incorrect.");
        category.RaiseEvent(new RoutedEventArgs(GridViewColumnHeader.ClickEvent));
        setRows.Invoke(list, [rows]);
        if (First() != "A") throw new Exception("Category descending order did not survive refresh.");
        var step = new XElement("SetupInstruction", new XAttribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"), "CustomSetupInstruction"),
            new XElement("Type", "Batch"), new XElement("Code", "echo {file}"));
        var snippets = new XElement("Snippets", new XElement("Snippet", new XAttribute("Name", "Example"),
            new XAttribute("Type", "Batch"), "echo snippet"));
        typeof(JobEditor).GetProperty("GetSnippets", flags)!.SetValue(editor, (Func<XElement?>)(() => snippets));
        editor.Show();
        try
        {
            var tabs = (TabControl)editor.FindName("EditorTabs");
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Commands"));
            var preferencesType = typeof(JobEditor).Assembly.GetType("Ketarin.Desktop.DesktopPreferences")!;
            var settings = Activator.CreateInstance(preferencesType, true)!;
            var saves = 0;
            typeof(JobEditor).GetMethod("ConfigureViewPreferences", flags)!.Invoke(editor, [settings, (Action)(() => saves++)]);
            foreach (var (field, setting) in new[] { ("PreScript", "WrapPreScript"), ("PostScript", "WrapPostScript") })
            {
                var script = (TextBox)editor.FindName(field);
                script.Text = "echo test";
                var menu = script.ContextMenu;
                menu.PlacementTarget = script; menu.IsOpen = true;
                MenuItem Find(string text) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, text));
                _ = Find("Script language"); _ = Find("Validate"); _ = Find("Run..."); _ = Find("Delete snippet");
                Find("Word wrap").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (script.TextWrapping != TextWrapping.Wrap || !(bool)preferencesType.GetProperty(setting)!.GetValue(settings)!)
                    throw new Exception("Hook wrap preference was not updated.");
                var insert = Find("Insert snippet").Items.OfType<MenuItem>().Single();
                insert.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (!script.Text.Contains("echo snippet")) throw new Exception("Hook did not insert snippet.");
                menu.IsOpen = false;
            }
            if (saves != 2) throw new Exception("Hook wrap settings were not independently saved.");
            // Setup actions change only the editor draft.
            var draft = (XElement)typeof(JobEditor).GetProperty("Job", flags)!.GetValue(editor)!;
            var first = new XElement(step);
            draft.Add(new XElement("SetupInstructions", first));
            typeof(JobEditor).GetMethod("RefreshSetup", flags)!.Invoke(editor, [0]);
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Setup"));
            var setup = (ListBox)editor.FindName("SetupList");
            setup.ContextMenu.PlacementTarget = setup;
            setup.ContextMenu.IsOpen = true;
            MenuItem SetupItem(string name) => setup.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, name));
            if (SetupItem("Move up").IsEnabled || SetupItem("Move down").IsEnabled)
                throw new Exception("Boundary setup moves must be disabled.");
            SetupItem("Duplicate instruction").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            setup.ContextMenu.IsOpen = false;
            if (setup.Items.Count != 2 || setup.SelectedIndex != 1 || !XNode.DeepEquals(first, draft.Element("SetupInstructions")!.Elements().Last()))
                throw new Exception("Duplicate instruction did not copy the selected draft step.");
            typeof(JobEditor).GetMethod("ToggleSelectedSetupStep", flags)!.Invoke(editor, [setup, new RoutedEventArgs()]);
            if ((bool?)draft.Element("SetupInstructions")!.Elements().Last().Element("Enabled") != false || first.Element("Enabled") is not null)
                throw new Exception("Toggling the duplicate changed the wrong step.");
            typeof(JobEditor).GetMethod("MoveSetup", flags)!.Invoke(editor, [1, -1]);
            if ((bool?)draft.Element("SetupInstructions")!.Elements().First().Element("Enabled") != false)
                throw new Exception("Move changed the wrong step.");
            typeof(JobEditor).GetMethod("RemoveSetupStep", flags)!.Invoke(editor, [setup, new RoutedEventArgs()]);
            if (setup.Items.Count != 1 || job.Element("SetupInstructions") is not null)
                throw new Exception("Removing setup instruction modified the saved job.");
            // A stationary drag at a viewport edge must scroll through a long list in either direction.
            var steps = draft.Element("SetupInstructions")!;
            for (var i = 0; i < 70; i++)
            {
                var extra = new XElement(step);
                extra.SetElementValue("Description", $"Extra {i}");
                steps.Add(extra);
            }
            typeof(JobEditor).GetMethod("RefreshSetup", flags)!.Invoke(editor, [0]);
            setup.UpdateLayout();
            object? InvokeDrag(string methodName, params object[] args) =>
                typeof(JobEditor).GetMethod(methodName, flags)!.Invoke(editor, args);
            T FindVisual<T>(DependencyObject root) where T : DependencyObject =>
                root is T match ? match : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
                    .Select(i => FindVisual<T>(VisualTreeHelper.GetChild(root, i))).FirstOrDefault(value => value is not null)!;
            var scroll = FindVisual<ScrollViewer>(setup);
            if (scroll is null || scroll.ScrollableHeight <= 0) throw new Exception("Long setup list was not scrollable.");
            var viewport = (Rect)InvokeDrag("SetupDragViewport", scroll)!;
            var bottom = new Point(viewport.Left + viewport.Width / 2, viewport.Bottom - 3);
            var top = new Point(bottom.X, viewport.Top + 3);
            var center = new Point(bottom.X, viewport.Top + viewport.Height / 2);
            void PumpDragTimer()
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }
            scroll.ScrollToTop();
            setup.UpdateLayout();
            var sourceRow = (ListBoxItem)setup.ItemContainerGenerator.ContainerFromIndex(0);
            typeof(JobEditor).GetField("activeSetupDragIndex", flags)!.SetValue(editor, 0);
            typeof(JobEditor).GetField("setupDragRowHeight", flags)!.SetValue(editor, sourceRow.ActualHeight);
            typeof(JobEditor).GetField("setupDragGrabOffset", flags)!.SetValue(editor, sourceRow.ActualHeight / 2);
            var beforeDrag = steps.Elements().ToArray();
            try
            {
                if ((double)InvokeDrag("SetupDragScrollDelta", top, scroll)! != 0)
                    throw new Exception("Drag attempted to scroll beyond the top.");
                InvokeDrag("UpdateSetupDragScroll", bottom);
                PumpDragTimer();
                var down = scroll.VerticalOffset;
                if (down <= 0) throw new Exception("Stationary drag did not scroll down.");
                InvokeDrag("UpdateSetupDragScroll", center);
                PumpDragTimer();
                if (scroll.VerticalOffset != down) throw new Exception("Dragging away from an edge did not stop scrolling.");
                InvokeDrag("UpdateSetupDragScroll", top);
                PumpDragTimer();
                if (scroll.VerticalOffset >= down) throw new Exception("Stationary drag did not scroll up.");
                InvokeDrag("StopSetupDragScroll");
                InvokeDrag("ClearSetupDragPreview");
                var stopped = scroll.VerticalOffset;
                PumpDragTimer();
                if (scroll.VerticalOffset != stopped || !steps.Elements().SequenceEqual(beforeDrag))
                    throw new Exception("Canceling drag changed the list or left scrolling active.");
            }
            finally
            {
                InvokeDrag("StopSetupDragScroll");
                InvokeDrag("ClearSetupDragPreview");
                typeof(JobEditor).GetField("activeSetupDragIndex", flags)!.SetValue(editor, -1);
            }
            Console.WriteLine("PASS: setup auto-scroll moves on both viewport edges without mouse movement and stops without altering draft order.");
            tabs.SelectedItem = editor.FindName("VariablesTab");
            editor.UpdateLayout();
            var variables = (ListBox)editor.FindName("VariableList");
            variables.ContextMenu.PlacementTarget = variables;
            variables.ContextMenu.IsOpen = true;
            variables.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, variables.ContextMenu));
            MenuItem VariableItem(string name) => variables.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, name));
            if (VariableItem("Remove variable").IsEnabled) throw new Exception("Variable remove active when the list is empty.");
            VariableItem("Add variable").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            variables.ContextMenu.IsOpen = false;
            if (variables.Items.Count != 1) throw new Exception("Variable menu could not add a variable.");
            variables.ContextMenu.IsOpen = true;
            variables.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, variables.ContextMenu));
            VariableItem("Remove variable").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            variables.ContextMenu.IsOpen = false;
            if (variables.Items.Count != 0) throw new Exception("Variable menu could not remove a variable.");
            var method = typeof(JobEditor).GetMethod("ShowSetupFields", flags)!;
            foreach (var apply in new[] { false, true })
            {
                Exception? problem = null;
                editor.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Owner == editor && w.Title == "Custom setup instruction");
                    try
                    {
                        var panel = (DockPanel)dialog.Content;
                        var code = panel.Children.OfType<TextBox>().Single();
                        var toolbar = panel.Children.OfType<WrapPanel>().Single();
                        var shell = toolbar.Children.OfType<ComboBox>().Single();
                        var wrap = toolbar.Children.OfType<CheckBox>().Single();
                        var menu = code.ContextMenu;
                        menu.PlacementTarget = code;
                        menu.IsOpen = true;
                        MenuItem Item(string label) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
                        foreach (var caption in new[] { "Script language", "Validate", "Run...", "Insert snippet",
                            "Save as snippet", "Delete snippet", "Undo", "Redo", "Cut", "Copy", "Paste", "Clear", "Select all", "Word wrap" })
                            _ = Item(caption);
                        if (Item("Validate").IsEnabled || Item("Insert snippet").Items.Count != 1)
                            throw new Exception("Batch script validation or snippets have wrong availability.");
                        Item("Insert snippet").Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        if (!code.Text.Contains("echo snippet")) throw new Exception("Snippet was not inserted.");
                        menu.IsOpen = false;
                        wrap.IsChecked = true;
                        if (code.TextWrapping != TextWrapping.Wrap || code.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
                            throw new Exception("Word wrap did not change the editor.");
                        shell.SelectedValue = "Python";
                        code.Text = "print('test')";
                        if (apply)
                            panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => Equals(button.Content, "Apply"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else dialog.Close();
                    }
                    catch (Exception error) { problem = error; dialog.Close(); }
                }), DispatcherPriority.ApplicationIdle);
                if ((bool)method.Invoke(editor, [step])! != apply) throw new Exception("Unexpected custom script dialog result.", problem);
                if (problem is not null) throw problem;
                if ((string?)step.Element("Type") != (apply ? "Python" : "Batch") ||
                    (string?)step.Element("Code") != (apply ? "print('test')" : "echo {file}"))
                    throw new Exception("Script editor did not preserve cancellation or apply the selected language.");
            }
        }
        finally { editor.Close(); }
        Console.WriteLine("PASS: monitor constraints, palette-owned controls, dependency sorting, setup and variable menus, hook/setup scripts, snippets, word wrap and apply/cancel.");
    }

    private static void VerifyDependencyConfirmation()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        XElement Job(string name, Guid id, params Guid[] deps) => new("ApplicationJob",
            new XAttribute("Guid", id), new XElement("Name", name),
            new XElement("InstallDependencies", deps.Select(dep => new XElement("Job", dep))));
        var jobs = new[] { Job("A", a), Job("B", b, a), Job("C", c, a) };
        var root = new XDocument(new XElement("Jobs", jobs));
        var window = new MainWindow();
        window.Show();
        typeof(MainWindow).GetField("backup", flags)!.SetValue(window, root);
        var rowType = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.JobRow")!;
        var method = typeof(MainWindow).GetMethod("ChooseInstallVersions", flags)!;
        IEnumerable<T> Controls<T>(DependencyObject node) where T : DependencyObject
        {
            if (node is T value) yield return value;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                foreach (var descendant in Controls<T>(child)) yield return descendant;
        }
        object Choose(int[] selection, bool update, Action<Window> inspect)
        {
            Exception? error = null;
            var array = Array.CreateInstance(rowType, selection.Length);
            for (int i = 0; i < selection.Length; i++)
                array.SetValue(Activator.CreateInstance(rowType, flags, null, [jobs[selection[i]]], null), i);
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Owner == window && w.Title.Contains("application(s)"));
                try
                {
                    inspect(dialog);
                    Controls<Button>(dialog).Single(button => Equals(button.Content, update ? "Update and install" : "Install"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { error = ex; dialog.DialogResult = false; }
            }), DispatcherPriority.ApplicationIdle);
            var result = method.Invoke(window, [array, update]);
            if (error is not null) throw error;
            return result ?? throw new Exception("Install picker canceled unexpectedly.");
        }
        HashSet<Guid> Confirmed(object result) => (HashSet<Guid>)result.GetType().GetProperty("ConfirmedDependencies")!.GetValue(result)!;
        try
        {
            var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [jobs[1], root.Root, false, null], null)!;
            editor.Owner = window;
            editor.Show();
            try
            {
                Exception? failure = null;
                editor.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var dialog = editor.OwnedWindows.OfType<Window>().Single();
                    try
                    {
                        var lists = Controls<ListView>(dialog).ToArray();
                        var search = Controls<TextBox>(dialog).Single(box => box.ToolTip is string);
                        var remove = Controls<Button>(dialog).Single(button => button.Content?.ToString()?.Contains("Remove") == true);
                        lists[1].SelectedIndex = 0;
                        search.Text = "no match";
                        if (lists[0].Items.Count != 0 || lists[1].SelectedIndex != 0 || !remove.IsEnabled)
                            throw new Exception("Filtering available applications lost the required selection or failed to filter.");
                        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        search.Clear();
                        if (lists[1].Items.Count != 0 || lists[0].Items.Count != 2 || remove.IsEnabled)
                            throw new Exception("Removing a prerequisite while filtered did not refresh both lists.");
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { dialog.DialogResult = false; }
                }), DispatcherPriority.ApplicationIdle);
                typeof(JobEditor).GetMethod("EditInstallDependencies", flags)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                if (failure is not null) throw failure;
            }
            finally { editor.Close(); }
            foreach (var update in new[] { false, true })
            {
                var result = Choose([1, 2], update, dialog =>
                {
                    var check = Controls<CheckBox>(dialog).Single(check => Equals(check.Content, "Already installed"));
                    if (check.IsChecked != false) throw new Exception("Prerequisite must not be pre-confirmed.");
                    check.IsChecked = true;
                });
                if (!Confirmed(result).SetEquals([a])) throw new Exception("Shared prerequisite was not confirmed exactly once.");
                result = Choose([0, 1, 2], update, dialog =>
                {
                    if (Controls<CheckBox>(dialog).Any(check => Equals(check.Content, "Already installed")))
                        throw new Exception("Selected prerequisite must not be confirmable.");
                    var selected = Controls<CheckBox>(dialog).Single(check => Equals(check.Content, "A"));
                    selected.IsChecked = false;
                    Controls<CheckBox>(dialog).Single(check => Equals(check.Content, "Already installed")).IsChecked = true;
                    selected.IsChecked = true;
                });
                if (Confirmed(result).Count != 0) throw new Exception("Re-selected prerequisite kept a bypass confirmation.");
                result = Choose([1], update, dialog =>
                {
                    if (Controls<CheckBox>(dialog).Single(check => Equals(check.Content, "Already installed")).IsChecked != false)
                        throw new Exception("Confirmation persisted to a later batch.");
                });
                if (Confirmed(result).Count != 0) throw new Exception("Unchecked prerequisite was confirmed.");
            }
            Console.WriteLine("PASS: batch dependency confirmations are explicit, deduplicated, nonpersistent and cannot bypass a selected prerequisite.");
        }
        finally { window.Close(); }
    }

    private static void VerifyInstallListParity(string folder)
    {
        const BindingFlags api = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var core = Assembly.Load("Ketarin.Core");
        var storage = core.GetType("BackupFile")!;
        var removeReferences = core.GetType("InstallLists")!.GetMethod("RemoveJobReferences", api)!;
        var profile = Path.Combine(folder, "install-list-parity.db");
        var package = Path.Combine(folder, "install-list-package.zip");
        File.WriteAllText(package, "test package");
        var alpha = CreateJob("Alpha job", "Tools");
        var beta = CreateJob("Beta job", "tools");
        var other = CreateJob("Other job", "");
        other.SetElementValue("Enabled", false);
        other.SetElementValue("PreviousLocation", package);
        var removed = CreateJob("Remove me", "");
        var a = (Guid)alpha.Attribute("Guid")!;
        var b = (Guid)beta.Attribute("Guid")!;
        var c = (Guid)other.Attribute("Guid")!;
        var x = (Guid)removed.Attribute("Guid")!;
        var stale = Guid.NewGuid();
        var workspace = new XDocument(new XElement("Jobs", alpha, beta, other, removed, new XElement("InstallLists",
            List("Zulu", b, a, b, stale), List("Tools", c), List("Empty"), List("Alpha", b, x), List("Solo", x))));
        XElement FindList(XDocument document, string name) => document.Root!.Element("InstallLists")!.Elements("List")
            .Single(list => (string?)list.Attribute("Name") == name);
        Guid[] Members(XDocument document, string name) => FindList(document, name).Elements("Job").Select(item => (Guid)item).ToArray();
        XDocument Reopen() => (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!;
        var checks = 0;
        void Expect(bool condition, string detail)
        {
            checks++;
            if (!condition)
                throw new Exception($"Install-list check {checks}: {detail}");
        }

        static XElement CreateJob(string name, string category) => new("ApplicationJob",
            new XAttribute("Guid", Guid.NewGuid()), new XElement("Name", name), new XElement("Category", category));
        static XElement List(string name, params Guid[] members) => new("List", new XAttribute("Name", name),
            members.Select(id => new XElement("Job", id)));
        static IEnumerable<T> Controls<T>(DependencyObject element) where T : DependencyObject
        {
            if (element is T match)
                yield return match;
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                foreach (var descendant in Controls<T>(child))
                    yield return descendant;
        }
        static Button ButtonWith(Window window, string label) =>
            Controls<Button>(window).Single(button => Equals(button.Content, label));
        static void Click(System.Windows.Controls.Primitives.ButtonBase button) =>
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        static void Choose(ContextMenu menu, string label) => menu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        removeReferences.Invoke(null, [workspace, new[] { removed }]);
        removed.Remove();
        Expect(workspace.Descendants("List").Any(list => (string?)list.Attribute("Name") == "Empty"),
            "Deleting a job also deleted a previously empty list.");
        Expect(Members(workspace, "Solo").Length == 0, "Losing a last member should leave a named empty list.");
        Expect(Members(workspace, "Alpha").SequenceEqual([b]), "Removing a job changed a surviving membership.");
        Expect(Members(workspace, "Zulu").SequenceEqual([b, a, b, stale]), "Removing a job rewrote an unrelated list.");
        storage.GetMethod("Save", api)!.Invoke(null, [workspace, profile, null]);

        var window = new MainWindow();
        var dialogError = (Exception?)null;
        object? Call(string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, instance)!.Invoke(window, args);
        XDocument Current() => (XDocument)typeof(MainWindow).GetField("backup", instance)!.GetValue(window)!;
        void InspectDialog(string title, Action<Window> inspect)
        {
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(item => (item.Title == title || title == "Ketarin settings" && item.Title.StartsWith("Profile settings - ")));
                try { inspect(dialog); }
                catch (Exception error) { dialogError ??= error; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
        }

        try
        {
            Call("LoadBackup", profile);
            ((TextBox)window.FindName("Search")).Text = "Alpha job";
            window.Show();
            var confirmations = 0;
            var accept = false;
            InspectDialog("Choose applications to install", dialog =>
            {
                var lists = Controls<ListBox>(dialog).Single();
                object[] Presets() => lists.Items.Cast<object>().ToArray();
                static string Name(object preset) => (string)preset.GetType().GetProperty("Name")!.GetValue(preset)!;
                static bool Saved(object preset) => (bool)preset.GetType().GetProperty("Saved")!.GetValue(preset)!;
                object Preset(string name, bool saved) => Presets().Single(item => Name(item) == name && Saved(item) == saved);
                CheckBox[] Boxes() => Controls<CheckBox>(dialog).ToArray();
                string[] Visible() => Boxes().Select(box => (string)((XElement)box.Tag).Element("Name")!).ToArray();
                var edit = ButtonWith(dialog, "Edit membership\u2026");
                var rename = ButtonWith(dialog, "Rename\u2026");
                var remove = ButtonWith(dialog, "Remove list");
                var undo = ButtonWith(dialog, "Undo delete");
                var selection = ButtonWith(dialog, "Selection \u25be").ContextMenu!;

                Expect(Presets().Where(Saved).Select(Name).SequenceEqual(["Alpha", "Empty", "Solo", "Tools", "Zulu"]),
                    "Saved lists should open in alphabetical order.");
                Expect(Visible().Order().SequenceEqual(["Alpha job", "Beta job", "Other job"]),
                    "All applications excluded an entry hidden by Find or a disabled job.");
                Expect(Presets().Where(item => !Saved(item)).Select(Name).ToHashSet().SetEquals(["All applications", "Tools", "tools"]),
                    "Category names that differ only by case should form separate presets.");
                Expect(Presets().All(item => Name(item).Length != 0), "A blank category created a preset.");
                lists.SelectedItem = Preset("Tools", false);
                var categoryJobs = Visible();
                lists.SelectedItem = Preset("Tools", true);
                Expect(categoryJobs.SequenceEqual(["Alpha job"]) && Visible().SequenceEqual(["Other job"]),
                    "A saved list collided with a predefined category of the same name.");
                lists.SelectedItem = Preset("Solo", true);
                Expect(Boxes().Length == 0, "An empty list should show no members.");
                lists.SelectedItem = Preset("All applications", false);
                Expect(!edit.IsEnabled && !rename.IsEnabled && !remove.IsEnabled, "A predefined list offered edit actions.");
                lists.SelectedItem = Preset("Zulu", true);
                Expect(Visible().ToHashSet().SetEquals(["Alpha job", "Beta job"]), "A stale reference affected visible members.");
                Expect(Visible().SequenceEqual(["Beta job", "Alpha job"]), "A duplicate reference affected member order.");
                lists.SelectedItems.Add(Preset("Tools", false));
                Expect(Visible().Length == 2 && Visible().ToHashSet().SetEquals(["Alpha job", "Beta job"]),
                    "Overlapping lists did not display a union.");
                Boxes().Single(box => (string?)((XElement)box.Tag).Element("Name") == "Alpha job").IsChecked = false;
                lists.SelectedItem = Preset("Tools", true);
                lists.SelectedItem = Preset("Zulu", true);
                Expect(Boxes().Select(box => box.IsChecked).SequenceEqual<bool?>([true, false]),
                    "A job checkbox was reset by switching lists.");
                Choose(selection, "Invert selection");
                Expect(Boxes().Select(box => box.IsChecked).SequenceEqual<bool?>([false, true]), "Invert selection missed a job.");
                Choose(selection, "Select none");
                var none = Boxes().All(box => box.IsChecked == false);
                Choose(selection, "Select all");
                Expect(none && Boxes().All(box => box.IsChecked == true), "The bulk selection menu left a checkbox unchanged.");
                Choose(lists.ContextMenu, "Details");
                var savedView = new MainWindow();
                try
                {
                    var preferences = typeof(MainWindow).GetField("preferences", instance)!.GetValue(savedView)!;
                    Expect((bool)preferences.GetType().GetProperty("InstallListDetails")!.GetValue(preferences)!,
                        "The list view did not survive reopening.");
                }
                finally { savedView.Close(); }
                Choose(lists.ContextMenu, "Tiles");

                lists.SelectedItem = Preset("Alpha", true);
                InspectDialog("Install list - Alpha", membership =>
                {
                    Click(ButtonWith(membership, "Select all"));
                });
                Click(edit);
                if (dialogError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
                Expect(Members(Current(), "Alpha").SequenceEqual([b]), "Closing the membership editor saved draft changes.");
                InspectDialog("Install list - Alpha", membership =>
                {
                    Click(ButtonWith(membership, "Select all"));
                    Click(ButtonWith(membership, "Save membership"));
                });
                Click(edit);
                if (dialogError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
                Expect(Members(Reopen(), "Alpha").SequenceEqual([b, a, c]), "Saving membership missed a job or changed its order.");
                lists.SelectedItems.Add(Preset("Zulu", true));
                lists.SelectedItems.Add(Preset("All applications", false));
                Expect(remove.IsEnabled && !edit.IsEnabled && !rename.IsEnabled, "Mixed selection did not offer safe multi-list removal.");
                Click(remove);
                Expect(confirmations == 1 && Presets().Count(Saved) == 5, "Declining removal changed the list or asked more than once.");
                accept = true;
                Click(remove);
                Expect(confirmations == 2 && Presets().Where(Saved).Select(Name).SequenceEqual(["Empty", "Solo", "Tools"])
                    && Presets().Any(item => !Saved(item) && Name(item) == "All applications"), "Removal changed a predefined or unselected list.");
                Click(undo);
                Expect(!undo.IsEnabled && Members(Current(), "Zulu").SequenceEqual([b, a]),
                    "Undo should restore the last selected saved list with each available member once.");
            });
            ((Task)Call("ShowInstallChooserAsync", null, (Func<bool>)(() =>
            {
                confirmations++;
                return accept;
            }))!).GetAwaiter().GetResult();
            if (dialogError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
            var reopened = Reopen();
            Expect(reopened.Descendants("List").Select(list => (string)list.Attribute("Name")!).ToHashSet()
                    .SetEquals(["Empty", "Solo", "Tools", "Zulu"])
                && Members(reopened, "Zulu").SequenceEqual([b, a]) && Members(reopened, "Solo").Length == 0
                && reopened.Root!.Elements("ApplicationJob").Count() == 3 && File.ReadAllText(package) == "test package",
                "Reopening the profile did not preserve membership, empty lists, jobs and packages.");

            var duplicateProfile = Path.Combine(folder, "duplicate-install-lists.db");
            var withDuplicates = new XDocument(new XElement("Jobs", new XElement(alpha), new XElement(beta),
                new XElement(other), new XElement("InstallLists", List("Shared", a), List("Shared", b), List("shared", c))));
            storage.GetMethod("Save", api)!.Invoke(null, [withDuplicates, duplicateProfile, null]);
            Call("LoadBackup", duplicateProfile);
            InspectDialog("Choose applications to install", dialog =>
            {
                var lists = Controls<ListBox>(dialog).Single();
                object[] Named(string name) => lists.Items.Cast<object>().Where(row =>
                    Equals(row.GetType().GetProperty("Name")!.GetValue(row), name)).ToArray();
                Guid[] CheckedJobs() => Controls<CheckBox>(dialog).Where(box => box.IsChecked == true)
                    .Select(box => (Guid)((XElement)box.Tag).Attribute("Guid")!).ToArray();
                var duplicates = Named("Shared");
                lists.SelectedItem = duplicates[0];
                var first = CheckedJobs();
                lists.SelectedItem = duplicates[1];
                var second = CheckedJobs();
                lists.SelectedItem = Named("shared").Single();
                if (!first.SequenceEqual([a]) || !second.SequenceEqual([b]) || !CheckedJobs().SequenceEqual([c]))
                    throw new Exception("Duplicate or case-variant install lists displayed another list's members.");
                lists.SelectedItem = duplicates[1];
                InspectDialog("Install list - Shared", membership =>
                {
                    Click(ButtonWith(membership, "Select all"));
                    Click(ButtonWith(membership, "Save membership"));
                });
                Click(ButtonWith(dialog, "Edit membership\u2026"));
                if (dialogError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
                if (!CheckedJobs().SequenceEqual([b, a, c]))
                    throw new Exception("Editing the second list did not keep the edited row selected.");
                Click(ButtonWith(dialog, "Remove list"));
                lists.SelectedItem = Named("Shared").Single();
                if (!CheckedJobs().SequenceEqual([a]))
                    throw new Exception("Removing the selected duplicate changed the other list.");
                Click(ButtonWith(dialog, "Undo delete"));
                if (Named("Shared").Length != 2 || !CheckedJobs().SequenceEqual([b, a, c]))
                    throw new Exception("Undo did not restore and select the deleted duplicate list.");
                InspectDialog("Save install list", renameDialog =>
                {
                    Controls<ComboBox>(renameDialog).Single().Text = "Renamed";
                    Click(ButtonWith(renameDialog, "Save list"));
                });
                Click(ButtonWith(dialog, "Rename\u2026"));
                if (!CheckedJobs().SequenceEqual([b, a, c]) || !Equals(lists.SelectedItem, Named("Renamed").Single()))
                    throw new Exception("Renaming the restored list selected or changed the wrong list.");
            });
            accept = true;
            ((Task)Call("ShowInstallChooserAsync", null, (Func<bool>)(() => accept))!).GetAwaiter().GetResult();
            if (dialogError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
            var duplicateReopen = (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [duplicateProfile])!;
            if (!Members(duplicateReopen, "Shared").SequenceEqual([a])
                || !Members(duplicateReopen, "shared").SequenceEqual([c])
                || !Members(duplicateReopen, "Renamed").SequenceEqual([b, a, c]))
                throw new Exception("Saving reopened a different list's members.");
            Console.WriteLine("PASS: duplicate install-list names keep independent membership and identity across chooser operations.");
        }
        finally { window.Close(); }
        if (checks != 25)
            throw new Exception($"Expected 25 install-list checks, ran {checks}.");
        Console.WriteLine("PASS: 25 install-list and chooser checks.");
    }

    private static void VerifyAuditOrder(string folder)
    {
        var profile = Path.Combine(folder, "audit-order.xml");
        new XDocument(new XElement("Jobs", new[] { "Zulu", "Alpha", "Mango" }.Select(name =>
            new XElement("ApplicationJob", new XElement("Name", name),
                new XElement("SourceType", "FixedUrl"), new XElement("FixedDownloadUrl", "{missingUrl}"))))).Save(profile);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = new MainWindow();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(window, [profile]);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            var nameColumn = grid.Columns.First(column => column.SortMemberPath == "Name");
            var sort = typeof(MainWindow).GetMethod("SortJobs", flags)!;
            var log = (TextBox)window.FindName("Log");
            var search = (TextBox)window.FindName("Search");
            foreach (var descending in new[] { false, true })
            {
                var direction = descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
                if (nameColumn.SortDirection != direction)
                    sort.Invoke(window, [grid, new DataGridSortingEventArgs(nameColumn)]);
                if (nameColumn.SortDirection != direction)
                    sort.Invoke(window, [grid, new DataGridSortingEventArgs(nameColumn)]);
                if (nameColumn.SortDirection != direction) throw new Exception("Unable to sort audit fixture.");
                search.Text = "Mango";
                if (grid.Items.Count != 1) throw new Exception("Audit fixture was not filtered.");
                log.Clear();
                typeof(MainWindow).GetMethod("AuditBackup", flags)!.Invoke(window, [window, new RoutedEventArgs()]);
                var audit = window.OwnedWindows.OfType<AuditResults>().Single();
                var filter = (TextBox)audit.FindName("Filter");
                var severity = (ComboBox)audit.FindName("Severity");
                var results = (DataGrid)audit.FindName("Results");
                filter.Text = "zULu";
                severity.SelectedIndex = 1;
                if (results.Items.Count != 0) throw new Exception("Unexpected audit error.");
                severity.SelectedIndex = 2;
                if (results.Items.Count != 1 || results.SelectedIndex != 0) throw new Exception("Audit filter lost selection.");
                ((Button)audit.FindName("OpenJob")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var opened = window.OwnedWindows.OfType<JobEditor>().Single();
                if (((TextBox)opened.FindName("JobName")).Text != "Zulu" || grid.Items.Count != 1)
                    throw new Exception("Audit navigation changed the filter or opened a different job.");
                opened.Close();
                audit.Close();
                var names = log.Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line[(line.IndexOf("] ", StringComparison.Ordinal) + 2)..])
                    .Where(line => line is "Alpha" or "Mango" or "Zulu").ToArray();
                var expected = descending ? new[] { "Zulu", "Mango", "Alpha" } : new[] { "Alpha", "Mango", "Zulu" };
                if (!names.SequenceEqual(expected) || !log.Text.Contains("Scanned 3 job(s). 3 flagged", StringComparison.Ordinal))
                    throw new Exception("Audit did not scan the full profile in its current sorted order: " + string.Join(", ", names));
            }
            search.Clear();
            string NameOf(object row) => (string)row.GetType().GetProperty("Name")!.GetValue(row)!;
            var byName = grid.Items.Cast<object>().ToDictionary(NameOf);
            void Report(string name, string result) =>
                byName[name].GetType().GetMethod("Report")!.Invoke(byName[name], [result, null]);
            Report("Zulu", "Up to date");
            Report("Alpha", "Update available");
            Report("Mango", "Downloaded update");
            var statusColumn = grid.Columns.Single(c => Equals(c.Header, "Status") && c.SortMemberPath == "Icon");
            if (statusColumn.Visibility != Visibility.Visible || statusColumn.DisplayIndex >= nameColumn.DisplayIndex)
                throw new Exception("Status must be visible before Application by default.");
            void SortIcons() => sort.Invoke(window, [grid, new DataGridSortingEventArgs(statusColumn)]);
            SortIcons();
            if (!grid.Items.Cast<object>().Select(NameOf).SequenceEqual(new[] { "Mango", "Zulu", "Alpha" }))
                throw new Exception("Expected Downloaded, Success, Update available.");
            Report("Mango", "Failed");
            SortIcons();
            if (!grid.Items.Cast<object>().Select(NameOf).SequenceEqual(new[] { "Alpha", "Zulu", "Mango" }))
                throw new Exception("Expected Update available, Success, Failed.");
            search.Text = "Mango";
            object Snapshot() => typeof(MainWindow).GetMethod("SnapshotProfileRun", flags)!.Invoke(window, [2])!;
            var profileType = typeof(MainWindow).GetNestedType("Profile", BindingFlags.NonPublic)!;
            string Summary() => (string)profileType.GetProperty("LatestRun")!.GetValue(
                Activator.CreateInstance(profileType, [profile, Snapshot()]))!;
            if (!Summary().EndsWith(" · 1 update available · 2 failed"))
                throw new Exception("The profile summary missed a filtered update or counted a completed download.");
            var alpha = byName["Alpha"];
            ((XElement)alpha.GetType().GetProperty("Xml")!.GetValue(alpha)!).SetElementValue("Enabled", false);
            if (!Summary().EndsWith(" · 0 updates available · 2 failed"))
                throw new Exception("A disabled job was counted as an available update.");
            search.Clear();
            SortIcons();
            if (NameOf(grid.Items[0]) != "Alpha")
                throw new Exception("Disabled job did not sort separately from pending updates.");
            sort.Invoke(window, [grid, new DataGridSortingEventArgs(nameColumn)]);
            if (statusColumn.SortDirection is not null || NameOf(grid.Items[0]) != "Alpha")
                throw new Exception("Application header did not restore name sorting.");
            Console.WriteLine("PASS: Audit uses ascending and descending profile sort order, including jobs hidden by filters.");
        }
        finally { window.Close(); }
    }

    private static void VerifyEditScroll(string folder)
    {
        var profile = Path.Combine(folder, "edit-scroll.xml");
        new XDocument(new XElement("Jobs", Enumerable.Range(0, 180).Select(index =>
            new XElement("ApplicationJob", new XElement("Name", $"Job {index:000}"),
                new XElement("TargetPath", "old.zip"))))).Save(profile);
        var window = new MainWindow();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(window, [profile]);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            void Drain()
            {
                window.UpdateLayout();
                var frame = new DispatcherFrame();
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }
            ScrollViewer? Scroll(DependencyObject root)
            {
                if (root is ScrollViewer viewer) return viewer;
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                    if (Scroll(VisualTreeHelper.GetChild(root, index)) is { } result) return result;
                return null;
            }
            Drain();
            var visible = grid.Items.Cast<object>().Where(item => item.GetType().Name == "JobRow").ToArray();
            var row = visible[85];
            grid.SelectedItem = row;
            grid.ScrollIntoView(row);
            Drain();
            var viewer = Scroll(grid) ?? throw new Exception("Missing job list scroll viewer.");
            if (viewer.VerticalOffset <= 0) throw new Exception("Fixture did not scroll.");
            var offset = viewer.VerticalOffset;
            var view = grid.ItemsSource;
            var xml = (XElement)row.GetType().GetProperty("Xml")!.GetValue(row)!;
            var rows = Array.CreateInstance(row.GetType(), 1);
            rows.SetValue(row, 0);
            var state = typeof(MainWindow).GetMethod("CaptureEditedRowStates", flags)!.Invoke(window, [rows]);
            xml.SetElementValue("TargetPath", "new.zip");
            typeof(MainWindow).GetMethod("RefreshEditedRows", flags)!.Invoke(window, [state]);
            Drain();
            if (!ReferenceEquals(grid.ItemsSource, view) || !ReferenceEquals(grid.SelectedItem, row)
                || Math.Abs(viewer.VerticalOffset - offset) > 0.01)
                throw new Exception($"Edit changed selection ({ReferenceEquals(grid.SelectedItem, row)}), list ({ReferenceEquals(grid.ItemsSource, view)}) or scroll ({offset} -> {viewer.VerticalOffset}).");
            if ((string)row.GetType().GetProperty("DisplayTarget")!.GetValue(row)! != "new.zip")
                throw new Exception("Edited row did not update target.");
            Console.WriteLine($"PASS: Apply retains the existing view, selection and scroll offset {offset}.");
            state = typeof(MainWindow).GetMethod("CaptureEditedRowStates", flags)!.Invoke(window, [rows]);
            xml.SetElementValue("Name", "ZZZ moved job");
            typeof(MainWindow).GetMethod("RefreshEditedRows", flags)!.Invoke(window, [state]);
            Drain();
            if (!ReferenceEquals(grid.SelectedItem, row) || !ReferenceEquals(grid.Items[grid.Items.Count - 1], row)
                || Math.Abs(viewer.VerticalOffset - offset) > 0.01)
                throw new Exception($"Rename did not retain the old viewport and selection while sorting ({offset} -> {viewer.VerticalOffset}).");
            Console.WriteLine($"PASS: renamed job moves to its new sort position without the viewport following it.");
            static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
            {
                if (root is T match) yield return match;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var descendant in Visuals<T>(VisualTreeHelper.GetChild(root, i))) yield return descendant;
            }
            void CheckAlignment()
            {
                var realized = Visuals<DataGridRow>(grid).Where(container => container.IsVisible && container.Item is not null).ToArray();
                var offsets = new List<(double Icon, double Name)>();
                for (var i = 0; i < realized.Length; i++)
                {
                    var item = realized[i].Item;
                    var name = (string)item.GetType().GetProperty("Name")!.GetValue(item)!;
                    item.GetType().GetMethod("Report")!.Invoke(item, [new[] { "Updated", "Failed", "Update available", "Idle" }[i % 4], null]);
                    var icon = Visuals<Image>(realized[i]).FirstOrDefault();
                    var text = Visuals<TextBlock>(realized[i]).FirstOrDefault(block => block.Text == name);
                    if (icon is not null && text is not null)
                        offsets.Add((icon.TranslatePoint(new Point(0, 0), grid).X, text.TranslatePoint(new Point(0, 0), grid).X));
                }
                if (offsets.Count < 3 || offsets.Max(point => point.Icon) - offsets.Min(point => point.Icon) > 0.1
                    || offsets.Max(point => point.Name) - offsets.Min(point => point.Name) > 0.1)
                    throw new Exception("Job list icon or name alignment varied between visible rows.");
            }
            CheckAlignment();
            grid.ScrollIntoView(visible[130]);
            Drain();
            CheckAlignment();
            Console.WriteLine("PASS: job name and indicator columns share consistent horizontal positions across recycled rows.");

            // Exercise the actual modeless editor, including restoration of
            // keyboard focus to the owner with a different sort position.
            grid.SelectedItem = visible[130];
            grid.CurrentCell = new DataGridCellInfo(visible[130], grid.Columns[0]);
            grid.Focus();
            Drain();
            var editorOffset = viewer.VerticalOffset;
            var ownerState = window.WindowState;
            var minimized = false;
            window.StateChanged += (_, _) => minimized |= window.WindowState == WindowState.Minimized;
            typeof(MainWindow).GetMethod("EditJobFor", flags)!.Invoke(window, [visible[130]]);
            var editor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
            ((TextBox)editor.FindName("JobName")).Text = "AAA moved to top";
            ((Button)editor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            if (editor.IsVisible || minimized || window.WindowState != ownerState
                || !ReferenceEquals(grid.Items[0], visible[130])
                || Math.Abs(viewer.VerticalOffset - editorOffset) > 0.01)
                throw new Exception($"Modeless Apply changed the viewport or owner state ({editorOffset} -> {viewer.VerticalOffset}, {ownerState} -> {window.WindowState}, minimized: {minimized}).");
            Console.WriteLine("PASS: modeless Apply retains viewport and owner window state.");
        }
        finally
        {
            // This test uses a temporary XML backup, not a live database.
            foreach (var openEditor in window.OwnedWindows.OfType<JobEditor>().ToArray())
                openEditor.Close();
            typeof(MainWindow).GetField("dirty", flags)!.SetValue(window, false);
            window.Close();
        }
    }

    private static void VerifyFindReplace(string folder)
    {
        var profile = Path.Combine(folder, "find-replace.xml");
        File.WriteAllText(profile, """
            <Jobs>
              <ApplicationJob><Name>First</Name><TargetPath>C:\bins\</TargetPath><ExecuteCommand>copy C:\bins</ExecuteCommand></ApplicationJob>
              <ApplicationJob><Name>Second</Name><TargetPath>C:\bins\</TargetPath><SetupInstructions><SetupInstruction><Destination>C:\bins</Destination></SetupInstruction></SetupInstructions></ApplicationJob>
            </Jobs>
            """);
        var window = new MainWindow();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(window, [profile]);
            window.Show();
            var live = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
            var original = new XDocument(live);
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Find and Replace");
                try
                {
                    var layout = (DockPanel)dialog.Content;
                    var top = layout.Children.OfType<StackPanel>().Single();
                    var inputs = top.Children.OfType<Grid>().Single();
                    var text = inputs.Children.OfType<TextBox>().ToArray();
                    var scope = inputs.Children.OfType<ComboBox>().Single();
                    var buttons = layout.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
                    var result = layout.Children.OfType<DataGrid>().Single();
                    var wrap = top.Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<CheckBox>()).Single(box => Equals(box.Content, "Wrap lines"));
                    var details = layout.Children.OfType<Grid>().Single().Children.OfType<DockPanel>().SelectMany(panel => panel.Children.OfType<TextBox>()).ToArray();
                    if (wrap.IsChecked != true || details.Length != 2 || result.HorizontalScrollBarVisibility != ScrollBarVisibility.Auto
                        || result.VerticalScrollBarVisibility != ScrollBarVisibility.Auto || result.Columns.Sum(column => column.MinWidth) <= 720
                        || details.Any(detail => detail.TextWrapping != TextWrapping.Wrap || detail.VerticalScrollBarVisibility != ScrollBarVisibility.Auto))
                        throw new Exception("Find and Replace scrolling or default wrapping was not configured.");
                    wrap.IsChecked = false;
                    if (details.Any(detail => detail.TextWrapping != TextWrapping.NoWrap || detail.HorizontalScrollBarVisibility != ScrollBarVisibility.Auto))
                        throw new Exception("Unwrapping did not enable horizontal preview scrolling.");
                    wrap.IsChecked = true;
                    if (details.Any(detail => detail.TextWrapping != TextWrapping.Wrap || detail.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled))
                        throw new Exception("Wrapping did not restore the preview layout.");
                    void Click(string name) => buttons.Single(button => Equals(button.Content, name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    scope.SelectedIndex = 0;
                    text[0].Text = @"C:\bins"; text[1].Text = @"D:\Tools";
                    Click("Preview");
                    if (result.Items.Count != 4 || !buttons.Single(button => Equals(button.Content, "Replace checked")).IsEnabled)
                        throw new Exception("Preview did not list all matching definition fields.");
                    // The checkbox must be live even in an unselected display row;
                    // it must never require entry into DataGrid editing mode.
                    var itemToToggle = result.Items[1];
                    result.UpdateLayout();
                    result.ScrollIntoView(itemToToggle, result.Columns[0]);
                    result.UpdateLayout();
                    var container = (DataGridRow)result.ItemContainerGenerator.ContainerFromItem(itemToToggle);
                    static CheckBox? FindCheckBox(DependencyObject root)
                    {
                        if (root is CheckBox box) return box;
                        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                            if (FindCheckBox(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
                        return null;
                    }
                    var box = FindCheckBox(container) ?? throw new Exception("No live Apply checkbox.");
                    var applyProperty = itemToToggle.GetType().GetProperty("Apply")!;
                    if (!result.IsReadOnly || !box.IsEnabled || !box.IsHitTestVisible || box.IsChecked != true || container.IsSelected)
                        throw new Exception("Apply checkbox is unavailable in an unselected preview row.");
                    var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(box);
                    var toggle = (System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle);
                    toggle.Toggle();
                    if (box.IsChecked != false || (bool)applyProperty.GetValue(itemToToggle)!)
                        throw new Exception("One checkbox toggle did not immediately uncheck the preview row.");
                    toggle.Toggle();
                    if (box.IsChecked != true || !(bool)applyProperty.GetValue(itemToToggle)!)
                        throw new Exception("One checkbox toggle did not immediately recheck the preview row.");
                    Click("Uncheck all");
                    if (box.IsChecked != false)
                        throw new Exception("Uncheck all did not update the live checkbox.");
                    if (result.Items.Cast<object>().Any(item => (bool)item.GetType().GetProperty("Apply")!.GetValue(item)!))
                        throw new Exception("Uncheck all did not clear checks.");
                    Click("Check all");
                    if (box.IsChecked != true)
                        throw new Exception("Check all did not update the live checkbox.");
                    if (result.Items.Cast<object>().Any(item => !(bool)item.GetType().GetProperty("Apply")!.GetValue(item)!))
                        throw new Exception("Check all did not select changes.");
                    if (!XNode.DeepEquals(live, original)) throw new Exception("Preview mutated the live profile.");
                    Click("Replace checked");
                    if (live.Root!.Elements("ApplicationJob").Count(job => ((string?)job.Element("TargetPath"))?.Contains(@"D:\Tools") == true) != 2)
                        throw new Exception("Replace checked did not update both jobs.");
                    Click("Undo last replacement");
                    if (!XNode.DeepEquals(live, original)) throw new Exception("Undo did not restore the live profile.");
                    Click("Preview");
                    text[0].Text = "missing";
                    if (result.Items.Count != 0) throw new Exception("Changing the search left an obsolete preview.");
                }
                catch (Exception error) { failure = error; }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            typeof(MainWindow).GetMethod("ShowFindReplace", flags)!.Invoke(window, [(Func<Window, string, bool>)((_, _) => true)]);
            if (failure is not null) throw failure;
            if (live.ToString().Contains(@"D:\Tools")) throw new Exception("Find and Replace preview changed the live profile.");
            Console.WriteLine("PASS: Find and Replace dialog preview, check/uncheck, replacement, undo, invalidation and non-mutating cancel.");
        }
        finally
        {
            typeof(MainWindow).GetField("dirty", flags)!.SetValue(window, false);
            window.Close();
        }
    }

    private static void VerifyFindParity(string folder)
    {
        var profile = Path.Combine(folder, "find-parity.xml");
        File.WriteAllText(profile, """
            <Jobs>
              <CustomColumns><Column Name="One">CacheOnly</Column><Column Name="Two">TailValue</Column></CustomColumns>
              <ApplicationJob><Name>Alpha</Name><Category>Tools</Category><TargetPath>D:\fetch\{leaf}.zip</TargetPath>
                <FixedDownloadUrl>https://example.invalid/package-alpha</FixedDownloadUrl>
                <WebsiteUrl>https://example.invalid/website-only</WebsiteUrl>
                <ExecutePreCommand>echo beforetoken</ExecutePreCommand><ExecuteCommand>echo aftertoken</ExecuteCommand>
                <Variables>
                  <item><key><string>slotA</string></key><value><UrlVariable><VariableType>StartEnd</VariableType>
                    <Url>https://example.invalid/{leaf}/rawfirst</Url></UrlVariable></value></item>
                  <item><key><string>slotB</string></key><value><UrlVariable><VariableType>StartEnd</VariableType>
                    <Url>https://example.invalid/rawsecond</Url></UrlVariable></value></item>
                  <item><key><string>leaf</string></key><value><UrlVariable><VariableType>Textual</VariableType>
                    <TextualContent>ResolvedTarget</TextualContent></UrlVariable></value></item>
                </Variables>
              </ApplicationJob>
              <ApplicationJob><Name>Beta odd:tag inurl:</Name><Category>Tools</Category><Enabled>false</Enabled></ApplicationJob>
              <ApplicationJob><Name>Gamma</Name><Category>Media</Category><CachedPadFileVersion>1.2</CachedPadFileVersion></ApplicationJob>
            </Jobs>
            """);
        var window = new MainWindow();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        void Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        try
        {
            Call("LoadBackup", profile);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            var search = (TextBox)window.FindName("Search");
            var panel = (Panel)window.FindName("FindPanel");
            var category = (ComboBox)window.FindName("Categories");
            var enabled = (CheckBox)window.FindName("EnabledOnly");
            var count = (TextBlock)window.FindName("JobCount");
            const string beta = "Beta odd:tag inurl:";
            void ExpectRows(string label, params string[] expected)
            {
                var actual = grid.Items.Cast<object>().Select(row =>
                    (string)row.GetType().GetProperty("Name")!.GetValue(row)!).Order(StringComparer.Ordinal).ToArray();
                if (!actual.SequenceEqual(expected) || count.Text != $"{expected.Length} of 3 jobs")
                    throw new Exception($"{label}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}] ({count.Text}).");
            }
            var cases = new (string Query, string[] Expected)[]
            {
                ("AlphaTools", ["Alpha"]),
                (@"D:\fetch\{leaf}.zip", ["Alpha"]),
                (@"ToolsD:\fetch", ["Alpha"]),
                ("CacheOnlyTailValue", ["Alpha", beta, "Gamma"]),
                ("alpha cacheonly", ["Alpha"]),
                ("alpha beta", []),
                ("  ALPHA   tools  ", ["Alpha"]),
                ("INURL:package-alpha", ["Alpha"]),
                ("inurl:website-only", []),
                ("incommand:beforetoken", ["Alpha"]),
                ("incommand:aftertoken", ["Alpha"]),
                ("incommand:beforetoken-aftertoken", []),
                ("invarname:slotaslotb", ["Alpha"]),
                ("invarurl:rawfirsthttps", ["Alpha"]),
                ("invarurl:rawsecond", ["Alpha"]),
                ("invarname:version", ["Gamma"]),
                ("odd:tag", [beta]),
                ("inurl:", [beta]),
                ("invarurl:ResolvedTarget", []),
                ("ResolvedTarget", ["Alpha"]),
            };
            Call("ShowFind", window, new RoutedEventArgs());
            if (panel.Visibility != Visibility.Visible || !enabled.IsThreeState || enabled.IsChecked is not null)
                throw new Exception("Opening Find did not show all statuses.");
            foreach (var (query, expected) in cases)
            {
                search.Text = query;
                ExpectRows(query, expected);
            }
            search.Clear();
            enabled.IsChecked = true;
            ExpectRows("enabled only", "Alpha", "Gamma");
            enabled.IsChecked = false;
            ExpectRows("disabled only", beta);
            enabled.IsChecked = null;
            category.SelectedItem = "Tools";
            search.Text = "cacheonly";
            ExpectRows("category with a search and both statuses", "Alpha", beta);
            Call("CloseFind", window, new RoutedEventArgs());
            ExpectRows("closing Find restores all jobs", "Alpha", beta, "Gamma");
            if (panel.Visibility != Visibility.Collapsed || search.Text.Length != 0 || category.SelectedIndex != 0
                || enabled.IsChecked is not null)
                throw new Exception("Closing Find left a hidden filter active.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: 25 legacy Find, qualifier, and filter checks.");
    }

    private static void VerifyPadParity(string folder)
    {
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var pad = Assembly.Load("Ketarin.Core").GetType("PadImport")!;
        var tryRead = pad.GetMethod("TryRead", api)!;
        var inspect = pad.GetMethod("InspectDownloadAsync", api)!;
        const string url = "https://example.invalid/package.zip";
        const string template = "https://{mirror}/pkg-{version}.zip";
        const string pathTemplate = "https://example.invalid/pkg-{version}.zip";
        const string credentials = "https://fixture:placeholder@example.invalid/package.zip";
        const string fileUrl = "file:///C:/fixture/package.zip";
        XDocument Document(string? source, string? name = null, string? version = null, string? fallback = null) =>
            new(new XElement("XML_DIZ_INFO",
                source is null ? null : new XElement("Primary_Download_URL", source),
                name is null ? null : new XElement("Program_Name", name),
                version is null ? null : new XElement("Program_Version", version),
                fallback is null ? null : new XElement("Filename_Versioned", fallback)));
        XElement? Draft(XDocument doc) => (XElement?)tryRead.Invoke(null, [doc]);
        (ReadOnlyMemory<byte> Prefix, (Uri Url, string? Version)? Package) Inspect(byte[] bytes, string mediaType,
            long? declaredLength = null)
        {
            using var content = new System.Net.Http.StreamContent(new MemoryStream(bytes));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            content.Headers.ContentLength = declaredLength ?? bytes.Length;
            return ((Task<(ReadOnlyMemory<byte>, (Uri, string?)?)>)inspect.Invoke(null,
                [content, TimeSpan.FromSeconds(2), CancellationToken.None])!).GetAwaiter().GetResult();
        }
        static byte[] Bytes(XDocument doc) => System.Text.Encoding.UTF8.GetBytes(doc.ToString());
        var cases = new (string Label, XDocument Document, string? Name, string? Url, string? Version)[]
        {
            ("variable host and path", Document(template), "", template, null),
            ("variable path", Document(pathTemplate, "Package"), "Package", pathTemplate, null),
            ("whole URL variable", Document("{sourceUrl}"), "", "{sourceUrl}", null),
            ("literal URL spelling", Document("HTTPS://EXAMPLE.INVALID:443/package.zip"), "", "HTTPS://EXAMPLE.INVALID:443/package.zip", null),
            ("trimmed values", Document(" " + url + " ", " Package ", " 1.2 "), "Package", url, "1.2"),
            ("name only", Document(null, "Package"), "Package", "", null),
            ("URL only", Document(url), "", url, null),
            ("program version wins", Document(url, null, "2.0", "package-1.zip"), "", url, "2.0"),
            ("filename version fallback", Document(url, null, null, "package-1.zip"), "", url, "package-1.zip"),
            ("empty version keeps precedence", Document(url, null, "", "package-1.zip"), "", url, null),
            ("no name or URL", Document(null, null, "1.2"), null, null, null),
            ("credential URL omitted", Document(credentials, "Package"), "Package", "", null),
            ("credential URL template omitted", Document("https://fixture:placeholder@{mirror}/package.zip"), null, null, null),
            ("local file URL omitted", Document(fileUrl, "Package"), "Package", "", null),
            ("relative URL alone", Document("package.zip"), null, null, null),
        };
        foreach (var (label, document, name, expectedUrl, version) in cases)
        {
            var job = Draft(document);
            if (name is null ? job is not null
                : job is null || (string?)job.Element("Name") != name || (string?)job.Element("FixedDownloadUrl") != expectedUrl
                  || (string?)job.Element("CachedPadFileVersion") != version || (string?)job.Element("SourceType") != "FixedUrl")
                throw new Exception($"Unexpected PAD import draft for {label}.");
        }

        var downloads = new (string Label, byte[] Body, string MediaType, long? Length, string? ExpectedUrl, string? Version)[]
        {
            ("application XML", Bytes(Document(url, null, "2.0")), "application/xml", null, url, "2.0"),
            ("text XML", Bytes(Document(url, null, null, "package-1.zip")), "text/xml", null, url, "package-1.zip"),
            ("variable host", Bytes(Document(template)), "application/xml", null, null, null),
            ("variable path", Bytes(Document(pathTemplate)), "application/xml", null, null, null),
            ("credentials", Bytes(Document(credentials)), "application/xml", null, null, null),
            ("file URL", Bytes(Document(fileUrl)), "application/xml", null, null, null),
            ("ordinary XML", "<package>data</package>"u8.ToArray(), "application/xml", null, null, null),
            ("malformed XML", "<package>"u8.ToArray(), "application/xml", null, null, null),
            ("non-XML media type", Bytes(Document(url)), "application/octet-stream", null, null, null),
            ("size threshold", Bytes(Document(url)), "application/xml", 500_000, null, null),
        };
        foreach (var (label, body, mediaType, length, expectedUrl, version) in downloads)
        {
            var result = Inspect(body, mediaType, length);
            if (result.Package?.Url.AbsoluteUri != expectedUrl || result.Package?.Version != version)
                throw new Exception($"Unexpected PAD automatic download decision for {label}.");
            var expectedPrefix = mediaType == "application/octet-stream" || length == 500_000 ? [] : body;
            if (!result.Prefix.Span.SequenceEqual(expectedPrefix))
                throw new Exception($"PAD inspection did not preserve the expected bytes for {label}.");
        }
        var local = Path.Combine(folder, "variable-download.pad");
        Document(template, "Editable PAD", "9.2").Save(local);
        var profile = Path.Combine(folder, "pad-import-parity.db");
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        storage.GetMethod("Save", api)!.Invoke(null, [new XDocument(new XElement("Jobs")), profile, null]);
        var window = new MainWindow();
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        Exception? errorInEditor = null;
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(window, [profile]);
            window.Show();
            window.Dispatcher.BeginInvoke(() =>
            {
                var editor = Application.Current.Windows.OfType<JobEditor>().Single();
                try
                {
                    var downloadUrl = (TextBox)editor.FindName("DownloadUrl");
                    if (downloadUrl.Text != template)
                        throw new Exception("The PAD URL template did not reach the job editor.");
                    var apply = (Button)editor.FindName("ApplyJobButton");
                    apply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                catch (Exception error) { errorInEditor = error; }
                finally { if (editor.IsVisible) editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            typeof(MainWindow).GetMethod("ImportJobFilesCore", instance)!.Invoke(window, [new[] { local }]);
            if (errorInEditor is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errorInEditor).Throw();
            var result = (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!;
            var imported = result.Root!.Elements("ApplicationJob").Single();
            if ((string?)imported.Element("FixedDownloadUrl") != template || (string?)imported.Element("CachedPadFileVersion") != "9.2")
                throw new Exception("The PAD draft did not preserve its URL and version after SQLite reopen.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: 25 PAD import and download decisions plus a desktop SQLite round trip.");
    }

    private static void VerifySnippetParity(string folder)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        var profile = Path.Combine(folder, "snippet-parity.db");
        var alphaId = Guid.NewGuid();
        var csId = Guid.NewGuid();
        var zuluId = Guid.NewGuid();
        XElement Snippet(string name, string type, string text, Guid? id = null) =>
            new("Snippet", new XAttribute("Name", name), new XAttribute("Type", type),
                id.HasValue ? new XAttribute("Guid", id.Value) : null, text);
        var original = new XElement("Snippets", Snippet("Zulu", "Batch", "zulu", zuluId),
            Snippet("Alpha", "Batch", "old batch", alphaId), Snippet("Alpha", "CS", "old C#", csId),
            Snippet("Old", "PowerShell", "old powershell"));
        var source = new XDocument(new XElement("Jobs", original, new XElement("ApplicationJob", new XElement("Name", "Fixture"))));
        storage.GetMethod("Save", api)!.Invoke(null, [source, profile, null]);
        XElement Reopen() => ((XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!).Root!.Element("Snippets")!;
        XElement Entry(XElement collection, string name, string type) => collection.Elements("Snippet").Single(item =>
            (string?)item.Attribute("Name") == name && (string?)item.Attribute("Type") == type);
        int checks = 0;
        void Expect(bool condition, string label)
        {
            checks++;
            if (!condition)
                throw new Exception($"Snippet check {checks}: {label}");
        }
        static IEnumerable<T> Controls<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent is T match)
                yield return match;
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                foreach (var control in Controls<T>(child))
                    yield return control;
        }
        static void Press(Window dialog, string label) => Controls<Button>(dialog).Single(item => Equals(item.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var window = new MainWindow();
        Exception? dialogError = null;
        void Inspect(string title, Action<Window> act)
        {
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(item => (item.Title == title || title == "Ketarin settings" && item.Title.StartsWith("Profile settings - ")));
                try { act(dialog); }
                catch (Exception error) { dialogError ??= error; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
        }
        void ThrowDialogError()
        {
            if (dialogError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dialogError).Throw();
        }
        void Settings(bool commit, Action<Window> manage)
        {
            Inspect("Ketarin settings", settings =>
            {
                Inspect("Script snippets", manage);
                Press(settings, "Manage snippets\u2026");
                ThrowDialogError();
                if (commit)
                    Press(settings, "OK");
            });
            typeof(MainWindow).GetMethod("OpenSettings", instance)!.Invoke(window, [false]);
            ThrowDialogError();
        }
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(window, [profile]);
            window.Show();
            Settings(true, dialog =>
            {
                var combos = Controls<ComboBox>(dialog).ToArray();
                var list = combos[0];
                var language = combos[1];
                var text = Controls<TextBox>(dialog).ToArray();
                var name = text.Single(box => !box.AcceptsReturn);
                var code = text.Single(box => box.AcceptsReturn);
                var delete = Controls<Button>(dialog).Single(button => Equals(button.Content, "Delete snippet"));
                string[] Labels() => list.Items.Cast<string>().ToArray();
                void Select(string label) => list.SelectedItem = label;
                void Save(string title, string shell, string content)
                {
                    name.Text = title;
                    language.SelectedValue = shell;
                    code.Text = content;
                    Press(dialog, "Save snippet");
                }
                Expect(Labels().SequenceEqual(["New snippet", "Alpha (Batch Script)", "Alpha (C# Script)", "Old (PowerShell Script)", "Zulu (Batch Script)"]),
                    "Legacy name ordering.");
                Expect(!delete.IsEnabled && name.Text.Length == 0 && code.Text.Length == 0, "New draft starts empty.");
                Expect(language.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty(language.SelectedValuePath)!.GetValue(item)!)
                    .SequenceEqual(["Batch", "PowerShell", "CS", "Python"]), "Supported language choices.");
                Save("", "Batch", "useless");
                Expect(Labels().Length == 5, "Missing name was rejected.");
                Save("Blank", "Batch", "   ");
                Expect(Labels().Length == 5, "Blank code was rejected.");
                Save("Alpha", "Batch", "new batch");
                Expect(Labels().Count(label => label == "Alpha (Batch Script)") == 1 && Equals(list.SelectedItem, "Alpha (Batch Script)")
                    && code.Text == "new batch", "Saving by exact name and type should replace and select the existing snippet.");
                Select("Alpha (C# Script)");
                Expect(code.Text == "old C#" && Equals(language.SelectedValue, "CS"), "Other language remained independent.");
                Select("New snippet");
                Save("alpha", "Batch", "lower case");
                Expect(Labels().Contains("alpha (Batch Script)"), "Case-distinct name was rejected.");
                Select("Alpha (Batch Script)");
                Expect(code.Text == "new batch", "The upper-case entry was overwritten by the lower-case name.");
                Select("alpha (Batch Script)");
                Expect(code.Text == "lower case", "The lower-case entry did not retain its body.");
                Select("New snippet");
                Save("Alpha", "PowerShell", "Write-Output 'third language'");
                Expect(Labels().Contains("Alpha (PowerShell Script)"), "The same name in a third language was rejected.");
                Select("Old (PowerShell Script)");
                Save("Renamed", "CS", "new C#");
                Expect(!Labels().Contains("Old (PowerShell Script)") && Labels().Contains("Renamed (C# Script)"), "Name and language edit.");
                Select("Zulu (Batch Script)");
                Expect(delete.IsEnabled, "Selected snippet is deletable.");
                Press(dialog, "Delete snippet");
                Expect(!Labels().Contains("Zulu (Batch Script)"), "Deleting removed the selected entry.");
                Expect(Equals(list.SelectedItem, "New snippet") && !delete.IsEnabled, "Deleting returns to a blank draft.");
                Expect(XNode.DeepEquals(original, Reopen()), "Snippet manager persisted before Settings OK.");
            });
            var saved = Reopen();
            Expect((Guid?)Entry(saved, "Alpha", "Batch").Attribute("Guid") == alphaId, "Overwrite preserved GUID.");
            Expect((Guid?)Entry(saved, "Alpha", "CS").Attribute("Guid") == csId, "Other language preserved GUID.");
            Expect(Entry(saved, "Alpha", "Batch").Value == "new batch", "Overwrite persisted.");
            Expect(Entry(saved, "alpha", "Batch").Value == "lower case", "Case-distinct name persisted.");
            Expect(Entry(saved, "Alpha", "PowerShell").Value == "Write-Output 'third language'", "New language entry persisted.");
            Expect((Guid?)Entry(saved, "Renamed", "CS").Attribute("Guid") is Guid id && id != Guid.Empty,
                "Editing an old GUID-less entry assigned an identity.");
            Expect(saved.Elements("Snippet").Count() == 5 && !saved.Elements().Any(item => (Guid?)item.Attribute("Guid") == zuluId),
                "Deleting persisted with all other entries present.");
            Settings(false, dialog =>
            {
                var list = Controls<ComboBox>(dialog).First();
                list.SelectedItem = "Alpha (Batch Script)";
                Press(dialog, "Delete snippet");
                Expect(!list.Items.Cast<string>().Contains("Alpha (Batch Script)"), "Draft deletion happened inside Settings.");
            });
            Expect(XNode.DeepEquals(saved, Reopen()), "Closing Settings discarded the staged deletion.");

            JobEditor OpenEditor()
            {
                ((DataGrid)window.FindName("Jobs")).SelectedIndex = 0;
                typeof(MainWindow).GetMethod("EditJob", instance)!.Invoke(window, [window, new RoutedEventArgs()]);
                return Application.Current.Windows.OfType<JobEditor>().Single();
            }
            void Capture(JobEditor editor, string button, string title, bool commit)
            {
                Inspect("Save as snippet", dialog =>
                {
                    Controls<TextBox>(dialog).Single().Text = title;
                    if (commit)
                        Press(dialog, "Save snippet");
                });
                if (editor.FindName(button) is not Button { Visibility: Visibility.Visible } capture)
                    throw new Exception("The job editor did not expose the snippet capture action.");
                capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ThrowDialogError();
            }
            var editor = OpenEditor();
            try
            {
                var post = (TextBox)editor.FindName("PostScript");
                ((ComboBox)editor.FindName("PostShell")).SelectedValue = "Batch";
                post.Text = "before captured after";
                post.Select(7, "captured".Length);
                Capture(editor, "CapturePostSnippet", "Alpha", commit: true);
                var pre = (TextBox)editor.FindName("PreScript");
                ((ComboBox)editor.FindName("PreShell")).SelectedValue = "PowerShell";
                pre.Text = "Write-Output 'whole command'";
                Capture(editor, "CapturePreSnippet", "From editor", commit: true);
                Capture(editor, "CapturePreSnippet", "Cancelled", commit: false);
            }
            finally { editor.Close(); }
            var captureSaved = Reopen();
            var replaced = Entry(captureSaved, "Alpha", "Batch");
            if ((Guid?)replaced.Attribute("Guid") != alphaId || replaced.Value != "captured"
                || Entry(captureSaved, "From editor", "PowerShell").Value != "Write-Output 'whole command'"
                || captureSaved.Elements("Snippet").Any(item => (string?)item.Attribute("Name") == "Cancelled")
                || captureSaved.Document!.Root!.Element("ApplicationJob")!.Elements().Any(item => item.Name.LocalName.StartsWith("Execute", StringComparison.Ordinal)))
                throw new Exception("Snippet capture did not preserve selection, scope, identity, cancellation, or the job draft.");

            Inspect("Ketarin settings", settings =>
            {
                var tabs = Controls<TabControl>(settings).Single();
                var commands = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Commands"));
                tabs.SelectedItem = commands;
                var pane = (DockPanel)commands.Content;
                var script = Controls<TextBox>(pane).Single(item => item.AcceptsReturn);
                script.Text = "echo capture workspace text";
                script.Select(5, "capture".Length);
                Inspect("Save as snippet", prompt =>
                {
                    Controls<TextBox>(prompt).Single().Text = "Workspace capture";
                    Press(prompt, "Save snippet");
                });
                Controls<Button>(pane).Single(item => Equals(item.Content, "Save as snippet"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ThrowDialogError();
                if (!XNode.DeepEquals(captureSaved, Reopen()))
                    throw new Exception("Capturing a Settings command committed before Settings OK.");
                Press(settings, "OK");
            });
            typeof(MainWindow).GetMethod("OpenSettings", instance)!.Invoke(window, [false]);
            ThrowDialogError();
            if (Entry(Reopen(), "Workspace capture", "Batch").Value != "capture")
                throw new Exception("The workspace command selection did not save on Settings OK.");

            var inherited = Path.Combine(folder, "inherited-snippet-capture.db");
            storage.GetMethod("Save", api)!.Invoke(null, [new XDocument(new XElement("Jobs",
                new XAttribute(XName.Get("overrideGlobalSettings", "urn:ketarin:rewrite"), false),
                new XElement("ApplicationJob", new XElement("Name", "Inherited fixture")))), inherited, null]);
            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(window, [inherited]);
            var preferences = typeof(MainWindow).GetField("preferences", instance)!.GetValue(window)!;
            var globalSetting = preferences.GetType().GetProperty("GlobalWorkspaceSettings")!;
            var originalGlobal = globalSetting.GetValue(preferences);
            editor = OpenEditor();
            try
            {
                ((ComboBox)editor.FindName("PostShell")).SelectedValue = "Batch";
                ((TextBox)editor.FindName("PostScript")).Text = "echo inherited fixture";
                Capture(editor, "CapturePostSnippet", "Inherited capture fixture", commit: true);
                var global = XElement.Parse((string)globalSetting.GetValue(preferences)!).Element("Snippets")!;
                if (Entry(global, "Inherited capture fixture", "Batch").Value != "echo inherited fixture"
                    || ((XDocument)storage.GetMethod("Open", api)!.Invoke(null, [inherited])!).Root!.Element("Snippets") is not null)
                    throw new Exception("An inherited editor did not save to the shared library.");
            }
            finally
            {
                editor.Close();
                globalSetting.SetValue(preferences, originalGlobal);
                typeof(MainWindow).GetMethod("SavePreferences", instance)!.Invoke(window, [true]);
            }
            Console.WriteLine("PASS: job and Settings command snippet capture across local and inherited libraries.");
        }
        finally { window.Close(); }
        if (checks != 25)
            throw new Exception($"Expected 25 snippet checks, ran {checks}.");
        Console.WriteLine("PASS: 25 snippet library and profile settings checks.");
    }

    private static void VerifyRepeatedTemplateFields(string folder)
    {
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var template = Assembly.Load("Ketarin.Core").GetType("JobTemplate")!;
        var fill = template.GetMethod("Fill", api)!;
        var refresh = template.GetMethod("Refresh", api)!;
        int checks = 0;
        void Expect(bool result, string label)
        {
            checks++;
            if (!result)
                throw new Exception($"Template check {checks}: {label}");
        }
        XDocument Single(string first, string second = "") => XDocument.Parse(
            $"<ApplicationJob Guid='{Guid.NewGuid():D}'><Name>{first}</Name><FixedDownloadUrl>{second}</FixedDownloadUrl></ApplicationJob>");
        string? Field(XDocument doc, string name) => (string?)doc.Root!.Element(name);
        string? Value(object request, string property) => (string?)request.GetType().GetProperty(property)!.GetValue(request);
        string[] Options(object request) => (string[])request.GetType().GetProperty("Options")!.GetValue(request)!;
        bool Fill(XDocument doc, Func<object, string?> answer, string[]? categories = null,
            Func<XElement, string, string?>? lookup = null, IReadOnlyDictionary<string, string>? provided = null)
        {
            var callbackType = fill.GetParameters()[1].ParameterType;
            var request = System.Linq.Expressions.Expression.Parameter(callbackType.GetGenericArguments()[0]);
            var callback = System.Linq.Expressions.Expression.Lambda(callbackType,
                System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(answer),
                    System.Linq.Expressions.Expression.Convert(request, typeof(object))), request).Compile();
            return (bool)fill.Invoke(null, [doc, callback, categories, lookup, provided])!;
        }
        bool Reject(Action action)
        {
            try { action(); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { return true; }
            return false;
        }

        var repeated = Single("<placeholder name='release' value='old'/>", "<placeholder name='release' value='current'/>");
        var prompts = 0;
        string? shownDefault = null;
        Fill(repeated, request => { prompts++; shownDefault = Value(request, "DefaultValue"); return shownDefault; });
        Expect(shownDefault == "current", "The prompt uses the last definition.");
        Expect(prompts == 1, "The same name is prompted once.");
        Expect(Field(repeated, "Name") == "current" && Field(repeated, "FixedDownloadUrl") == "current",
            "Both occurrences receive the answer.");

        const string olderChoices = "<placeholder name='release' options='old|retired' value='old'/>";
        const string newerChoices = "<placeholder name='release' options='stable|nightly' value='nightly'/>";
        var choices = Single(olderChoices, newerChoices);
        string[] shownOptions = [];
        Fill(choices, request => { shownOptions = Options(request); return "nightly"; });
        Expect(shownOptions.SequenceEqual(["stable", "nightly"]), "The last definition supplies the offered choices.");
        Expect(Field(choices, "Name") == "nightly", "Earlier choices do not block the current choice.");
        var invalid = Single(olderChoices, newerChoices);
        var unmodified = new XDocument(invalid);
        Expect(Reject(() => Fill(invalid, _ => "retired")) && XNode.DeepEquals(invalid, unmodified),
            "An obsolete choice is rejected without modifying the template.");

        var category = Single(olderChoices, "<placeholder name='release' options='{categories}'/>");
        Fill(category, request => { shownOptions = Options(request); return "New category"; }, ["Tools", "Media"]);
        Expect(shownOptions.SequenceEqual(["Tools", "Media"]), "The current category list supplies suggestions.");
        Expect(Field(category, "Name") == "New category", "Categories accept new values.");
        var nested = Single("<placeholder name='release'><options><option>stable</option><option>nightly</option></options></placeholder>");
        Fill(nested, request => { shownOptions = Options(request); return "stable"; });
        Expect(shownOptions.SequenceEqual(["stable", "nightly"]), "Nested XML option elements are recognized.");
        var prioritized = Single("<placeholder name='release' options='direct'><option>ignored</option></placeholder>");
        Fill(prioritized, request => { shownOptions = Options(request); return "direct"; });
        Expect(shownOptions.SequenceEqual(["direct"]), "The attribute takes precedence over child options.");

        var cancelled = Single(olderChoices, newerChoices);
        var beforeCancel = new XDocument(cancelled);
        Expect(!Fill(cancelled, _ => null) && XNode.DeepEquals(cancelled, beforeCancel), "Cancel is atomic.");
        var empty = Single("<placeholder name='release'/>", "<placeholder name='release'/>");
        Expect(Fill(empty, _ => "") && Field(empty, "Name") == "", "An intentional empty answer is accepted.");
        var xml = Single("<placeholder name='release'/>");
        Expect(Fill(xml, _ => "<a>&b") && Field(xml, "Name") == "<a>&b", "Answers are inserted as text.");

        var regex = Single("<placeholder name='release' regex='[0-9]+[.][0-9]+'/>", "<placeholder name='release' regex='^[0-9]+'/>");
        Fill(regex, _ => "v12.3 stable");
        Expect(Field(regex, "Name") == "12.3" && Field(regex, "FixedDownloadUrl") == "12", "Regex matches carry forward in document order.");
        Expect(XDocument.Parse(Field(regex, "SourceTemplate")!).Descendants("placeholder").All(item =>
            (string?)item.Attribute("value") == "12"), "The linked prototype saves the final transformed value.");
        var badRegex = Single("<placeholder name='release' regex='['/>");
        Expect(Fill(badRegex, _ => "original") && Field(badRegex, "Name") == "original", "Invalid regex preserves the input.");

        var explicitValue = Single(olderChoices, newerChoices);
        Expect(Fill(explicitValue, _ => throw new Exception("Unexpected prompt"),
            provided: new Dictionary<string, string> { ["release"] = "stable" }) && Field(explicitValue, "Name") == "stable",
            "An explicit valid value bypasses the prompt.");
        var auto = XDocument.Parse("""
            <Jobs><ApplicationJob><Name>First</Name><FixedDownloadUrl><placeholder name="release" variable="old"/></FixedDownloadUrl></ApplicationJob>
            <ApplicationJob><Name>Second</Name><FixedDownloadUrl><placeholder name="release" variable="current"/></FixedDownloadUrl></ApplicationJob></Jobs>
            """);
        string? lookupName = null;
        string? lookupOwner = null;
        Fill(auto, _ => throw new Exception("Unexpected prompt"), lookup: (job, variable) =>
        {
            lookupName = variable;
            lookupOwner = (string?)job.Element("Name");
            return "automatic";
        });
        Expect(lookupName == "current", "The last definition supplies the automatic variable.");
        Expect(lookupOwner == "Second" && auto.Descendants("FixedDownloadUrl").All(field => field.Value == "automatic"),
            "The automatic lookup uses its owning job and fills both jobs.");
        var manual = Single("<placeholder name='release' variable='old'/>", "<placeholder name='release' value='manual' variable=''/>");
        Expect(Fill(manual, request => Value(request, "DefaultValue"),
            lookup: (_, _) => throw new Exception("Unexpected automatic lookup")) && Field(manual, "Name") == "manual",
            "A final manual definition supersedes an earlier automatic one.");
        var finalAuto = Single("<placeholder name='release' value='manual'/>", "<placeholder name='release' variable='latest'/>");
        Expect(Fill(finalAuto, _ => throw new Exception("Unexpected prompt"), lookup: (_, _) => "resolved")
            && Field(finalAuto, "Name") == "resolved", "A final automatic definition supersedes an earlier manual one.");
        var fallback = Single(olderChoices, "<placeholder name='release' options='stable|nightly' value='stable' variable='latest'/>");
        Expect(Fill(fallback, request => Value(request, "DefaultValue"), lookup: (_, _) => " ")
            && Field(fallback, "Name") == "stable", "A blank lookup falls back to the authoritative prompt.");

        var linked = Single(olderChoices, newerChoices);
        var prototypeId = (Guid)linked.Root!.Attribute("Guid")!;
        Fill(linked, _ => "nightly");
        var revision = Single("Updated <placeholder name='release' options='stable'/>");
        revision.Root!.SetAttributeValue("Guid", prototypeId);
        refresh.Invoke(null, [linked.Root, revision]);
        Expect(Field(linked, "Name") == "Updated nightly", "Refresh reuses an existing value even when options change.");
        var beforeFailure = new XDocument(linked);
        revision.Root.Element("Name")!.Add(XElement.Parse("<placeholder name='new' value='default'/>"));
        Expect(Reject(() => refresh.Invoke(null, [linked.Root, revision])) && XNode.DeepEquals(linked, beforeFailure),
            "A newly required value stops refresh without changing the job.");

        var ui = Single(olderChoices, newerChoices);
        var window = new MainWindow();
        var profile = Path.Combine(folder, "repeat-template-profile.xml");
        new XDocument(new XElement("Jobs")).Save(profile);
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
        bool displayed = false;
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", instance)!.Invoke(window, [profile]);
            window.Show();
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(item => item.Title == "Template values");
                var panel = (DockPanel)dialog.Content;
                var fields = (StackPanel)panel.Children.OfType<ScrollViewer>().Single().Content;
                var combo = fields.Children.OfType<ComboBox>().Single();
                displayed = combo.Items.Cast<string>().SequenceEqual(["stable", "nightly"]) && combo.SelectedIndex == 1;
                panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                    .Single(button => Equals(button.Content, "Import")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.ApplicationIdle);
            var applied = (bool)typeof(MainWindow).GetMethod("FillTemplate", instance)!.Invoke(window, [ui, Array.Empty<string>()])!;
            Expect(applied && displayed && Field(ui, "Name") == "nightly" && Field(ui, "FixedDownloadUrl") == "nightly",
                "The grouped desktop dialog displays and applies the final definition.");
        }
        finally { window.Close(); }
        if (checks != 25)
            throw new Exception($"Expected 25 template checks, ran {checks}.");
        Console.WriteLine("PASS: 25 repeated template, lookup, prompt, and linked refresh checks.");
    }

    private static void VerifyResponseFileNames()
    {
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var paths = Assembly.Load("Ketarin.Core").GetType("TargetPathPreview")!;
        var fileName = paths.GetMethod("FileName", api)!;
        var responseName = paths.GetMethod("ResponseFileName", api);
        var requested = new Uri("https://example.invalid/requested%20package.zip");
        var final = new Uri("https://example.invalid/final.zip?download=1");
        var directory = new Uri("https://example.invalid/stream/");
        static System.Net.Http.Headers.ContentDispositionHeaderValue Header(string? plain, string? extended = null) =>
            new("attachment") { FileName = plain, FileNameStar = extended };
        string Name(Uri? uri, System.Net.Http.Headers.ContentDispositionHeaderValue? header = null) =>
            (string)fileName.Invoke(null, [uri, header])!;
        var fileCases = new (string Label, Uri? Url, string? Plain, string? Extended, string Expected)[]
        {
            ("directory-only extended name", final, "standard.zip", "download/", "standard.zip"),
            ("empty extended basename", final, "standard.zip", "download/ ", "standard.zip"),
            ("empty ordinary basename", final, "download/ ", null, "final.zip"),
            ("ordinary directory only", final, "download/", null, "final.zip"),
            ("ordinary attachment", final, "standard.zip", null, "standard.zip"),
            ("Unicode extended attachment", final, "standard.zip", "caf\u00e9.zip", "caf\u00e9.zip"),
            ("mixed directory separators", final, "\"a\\b/metafile.zip\"", null, "metafile.zip"),
            ("Windows invalid character", final, "\"dir/Setup:Kit.zip\"", null, "Setup_Kit.zip"),
            ("quoted empty name", final, "\"\"", null, "final.zip"),
            ("reserved name stays visible for validation", final, "NUL.zip", null, "NUL.zip"),
            ("relative URL has no response basename", new Uri("relative.zip", UriKind.Relative), null, null, ""),
            ("percent-escaped URL filename", requested, null, null, "requested package.zip"),
            ("literal URL plus", new Uri("https://example.invalid/a+b.zip"), null, null, "a+b.zip"),
            ("URL query does not affect filename", final, null, null, "final.zip"),
            ("directory URL", directory, null, null, ""),
        };
        foreach (var (label, url, plain, extended, expected) in fileCases)
        {
            var actual = Name(url, plain is null && extended is null ? null : Header(plain, extended));
            if (actual != expected)
                throw new Exception($"{label}: expected '{expected}', got '{actual}'.");
        }

        var responseCases = new (string Label, Uri Original, Uri? Final, string? Plain, string? Extended, bool Success, string Expected)[]
        {
            ("directory response falls back to requested filename", requested, directory, null, null, true, "requested package.zip"),
            ("both URLs are directories", directory, directory, null, null, true, ""),
            ("final URL takes precedence", requested, final, null, null, true, "final.zip"),
            ("attachment overrides final URL", requested, final, "attachment.zip", null, true, "attachment.zip"),
            ("rejected metadata response ignores attachment", requested, final, "attachment.zip", null, false, "final.zip"),
            ("directory-only extended name uses ordinary attachment", requested, directory, "standard.zip", "folder/", true, "standard.zip"),
            ("attachment still works when final URL has no basename", requested, directory, "ordinary.zip", "extended.zip", true, "extended.zip"),
            ("missing request message uses requested URL", requested, null, null, null, true, "requested package.zip"),
            ("empty attachment uses final URL", requested, final, "\"\"", null, true, "final.zip"),
            ("relative response URL uses requested URL", requested, new Uri("relative.zip", UriKind.Relative), null, null, true, "requested package.zip"),
        };
        foreach (var (label, original, effective, plain, extended, success, expected) in responseCases)
        {
            using var request = effective is null ? null : new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, effective);
            using var response = new System.Net.Http.HttpResponseMessage(success ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.MethodNotAllowed)
            {
                RequestMessage = request,
            };
            if (plain is not null || extended is not null)
                response.Content.Headers.ContentDisposition = Header(plain, extended);
            var actual = (string)responseName!.Invoke(null, [response, original])!;
            if (actual != expected)
                throw new Exception($"{label}: expected '{expected}', got '{actual}'.");
        }
        Console.WriteLine("PASS: 25 response filename and redirect fallback checks.");
    }

    private static void Verify(string folder)
    {
        var path = Path.Combine(folder, "test.db");
        var daily = $"{path}_{DateTime.Now:yyyy-MM-dd}.bak";
        var window = new MainWindow();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? Invoke(string name, params object?[] args) =>
            typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void WaitFor(Task task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => window.Dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        XDocument Workspace() => (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
        var document = Workspace();
        document.Root!.Add(new XElement("ApplicationJob", new XElement("Name", "Fixture job")));
        typeof(MainWindow).GetField("backupPath", flags)!.SetValue(window, path);
        Invoke("SetDirty");
        Invoke("LoadBackup", path);
        var jobs = (DataGrid)window.FindName("Jobs");
        jobs.SelectedIndex = 0;

        Directory.CreateDirectory(daily);
        Invoke("ToggleJob", window, new RoutedEventArgs());
        var log = ((TextBox)window.FindName("Log")).Text;
        if (!log.Contains("Creating database backup failed", StringComparison.Ordinal))
            throw new Exception($"Missing backup warning. Activity log: {log}");
        if ((bool)typeof(MainWindow).GetField("dirty", flags)!.GetValue(window)!)
            throw new Exception("Backup failure left the job edit pending.");
        Invoke("LoadBackup", path);
        if ((bool?)Workspace().Root!.Elements("ApplicationJob").Single().Element("Enabled") != false)
            throw new Exception("Reopened database did not contain the job edit.");
        Directory.Delete(daily);
        jobs.SelectedIndex = 0;
        Invoke("ToggleJob", window, new RoutedEventArgs());
        if (!File.Exists(daily))
            throw new Exception("Ketarin did not create a backup once the obstruction was removed.");
        var snapshot = Path.Combine(folder, "backup-snapshot.db");
        File.Copy(daily, snapshot);
        Invoke("LoadBackup", snapshot);
        if ((bool?)Workspace().Root!.Elements("ApplicationJob").Single().Element("Enabled") != false)
            throw new Exception("The daily backup did not preserve the pre-save job state.");
        Console.WriteLine("PASS: autosave with a blocked backup and backup recovery.");

        var package = Path.Combine(folder, "original.zip");
        File.WriteAllText(package, "fixture");
        var sourceId = Guid.NewGuid();
        var definition = new XElement("ApplicationJob",
            new XAttribute("Guid", sourceId),
            new XElement("Name", "Pasted job"),
            new XElement("UserNotes", "Version café"),
            new XElement("CanBeShared", false),
            new XElement("TargetPath", "downloads"),
            new XElement("PreviousLocation", package),
            new XElement("PreviousRelativeLocation", Path.GetRelativePath(AppContext.BaseDirectory, package)));
        Invoke("LoadBackup", path);
        Invoke("PasteJobText", " \r\n");
        try
        {
            Invoke("PasteJobText", "<!DOCTYPE Jobs [<!ENTITY fixture 'Unexpected'>]><Jobs><ApplicationJob><Name>&fixture;</Name></ApplicationJob></Jobs>");
            throw new Exception("Pasting should reject a DTD.");
        }
        catch (TargetInvocationException error) when (error.InnerException is System.Xml.XmlException) { }
        Invoke("PasteJobText", "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + definition.ToString(SaveOptions.DisableFormatting));
        Invoke("LoadBackup", path);
        var pasted = Workspace().Root!.Elements("ApplicationJob").Single(job => (string?)job.Element("Name") == "Pasted job");
        if ((Guid?)pasted.Attribute("Guid") is not Guid pastedId || pastedId == sourceId
            || (string?)pasted.Element("TargetPath") != "downloads"
            || (string?)pasted.Element("UserNotes") != "Version café" || (bool?)pasted.Element("CanBeShared") != true
            || pasted.Element("PreviousLocation") is not null || pasted.Element("PreviousRelativeLocation") is not null
            || !File.Exists(package))
            throw new Exception("Pasting did not preserve the target while clearing the original package association.");
        Console.WriteLine("PASS: Unicode clipboard XML imports with a new ID and no previous file, and DTDs are rejected.");

        Workspace().Root!.Add(XElement.Parse("""
            <JobDefaults><ApplicationJob><Name>From defaults</Name><TargetPath>fixture.zip</TargetPath>
              <Variables><item><key><string>release</string></key><value><UrlVariable>
                <VariableType>RegularExpression</VariableType>
              </UrlVariable></value></item></Variables>
            </ApplicationJob></JobDefaults>
            """),
            XElement.Parse("""
            <GlobalVariables><item><key><string>sourceBase</string></key><value><UrlVariable>
              <VariableType>RegularExpression</VariableType><Url>https://fixture.invalid/releases</Url>
            </UrlVariable></value></item></GlobalVariables>
            """));
        Invoke("SetDirty");
        Invoke("LoadBackup", path);
        var targetFile = Path.Combine(folder, "target-a.zip");
        var targetFolder = Path.Combine(folder, "target-b-folder");
        File.WriteAllText(targetFile, "fixture");
        Directory.CreateDirectory(targetFolder);
        Invoke("RememberTargetFolder", targetFolder);
        var reopened = new MainWindow();
        if (!Equals(typeof(MainWindow).GetProperty("LastTargetFolder", flags)!.GetValue(reopened), targetFolder))
            throw new Exception("The last selected download folder did not survive reopening.");
        reopened.Close();
        window.Show();
        var logGrip = (System.Windows.Controls.Primitives.Thumb)window.FindName("ActivityLogGrip");
        var activityLog = (TextBox)window.FindName("Log");
        var initialLogHeight = activityLog.Height;
        logGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -60)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        if (activityLog.Height != initialLogHeight + 60)
            throw new Exception("Dragging the activity log grip did not resize the log.");
        logGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, -60, false)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
        var restoredLogWindow = new MainWindow();
        if (((TextBox)restoredLogWindow.FindName("Log")).Height != initialLogHeight + 60)
            throw new Exception("The activity log height was not restored on reopen.");
        restoredLogWindow.Close();
        Console.WriteLine("PASS: the activity log can be resized and remembers its height.");
        Exception? editorError = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            var editor = Application.Current.Windows.OfType<JobEditor>().Single();
            try
            {
                if (((TextBox)editor.FindName("JobName")).Text != "From defaults"
                    || ((TextBox)editor.FindName("TargetLocation")).Text != "fixture.zip")
                    throw new Exception("New application did not use the profile's saved job defaults.");
                var presentation = PresentationSource.FromVisual(editor)!;
                bool Press(UIElement input, Key key)
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, presentation, Environment.TickCount, key)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    };
                    input.RaiseEvent(args);
                    return args.Handled;
                }
                var target = (TextBox)editor.FindName("TargetLocation");
                var targets = (ListBox)editor.FindName("SuggestedTargets");
                void VerifyTargets(params string[] expected)
                {
                    target.SetCurrentValue(TextBox.TextProperty, Path.Combine(folder, "target-"));
                    Press(target, Key.Down);
                    var deadline = DateTime.UtcNow.AddSeconds(3);
                    var wait = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) =>
                    {
                        if (targets.Items.Cast<string>().SequenceEqual(expected) || DateTime.UtcNow >= deadline)
                        {
                            timer.Stop();
                            wait.Continue = false;
                        }
                    };
                    timer.Start();
                    Dispatcher.PushFrame(wait);
                    if (!targets.Items.Cast<string>().SequenceEqual(expected))
                        throw new Exception("The target suggestions did not match the selected mode.");
                    Press(target, Key.Enter);
                    if (target.Text != expected[0])
                        throw new Exception("Selecting a suggested target did not populate the field.");
                }
                VerifyTargets(targetFile, targetFolder);
                ((RadioButton)editor.FindName("SaveInFolder")).IsChecked = true;
                VerifyTargets(targetFolder);
                var pickerStart = typeof(JobEditor).GetMethod("TargetFolderPickerStart", flags)!;
                if (!Equals(pickerStart.Invoke(editor, [targetFile]), targetFolder)
                    || !Equals(pickerStart.Invoke(editor, [folder]), folder))
                    throw new Exception("The folder picker ignored the last selection or the existing target.");

                var source = (TextBox)editor.FindName("VariableUrl");
                var menu = source.ContextMenu ?? throw new Exception("Variable URL field has no insertion menu.");
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                var choices = menu.Items.OfType<MenuItem>().First().Items.OfType<MenuItem>();
                var global = choices.SingleOrDefault(item => item.Header is TextBlock { Text: "{sourceBase}" })
                    ?? throw new Exception("Profile variable is missing from the URL insertion menu.");
                global.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (source.Text != "{sourceBase}")
                    throw new Exception("The insertion menu did not update the variable URL.");
                ((TabControl)editor.FindName("EditorTabs")).SelectedItem = editor.FindName("VariablesTab");
                editor.UpdateLayout();
                source.SetCurrentValue(TextBox.TextProperty, "https://fixture.invalid/re");
                Press(source, Key.Down);
                var suggestions = (ListBox)editor.FindName("SavedVariableUrls");
                if (suggestions.Items.Count != 1 || !Equals(suggestions.SelectedItem, "https://fixture.invalid/releases"))
                    throw new Exception("Saved source URL did not appear as a keyboard-selectable match.");
                Press(source, Key.Enter);
                if (source.Text != "https://fixture.invalid/releases")
                    throw new Exception("Selecting a saved source URL did not populate the field.");
                source.SetCurrentValue(TextBox.TextProperty, "");
                var section = (DockPanel)((ContentControl)editor.FindName("VariablePreviewHost")).Content;
                var preview = (TextBox)section.Children[2];
                var status = (TextBlock)section.Children[1];
                var regex = (TextBox)editor.FindName("VariableRegex");
                void AwaitPreview(Func<bool> ready)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    var wait = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) =>
                    {
                        if (!ready() && DateTime.UtcNow < deadline)
                            return;
                        timer.Stop();
                        wait.Continue = false;
                    };
                    timer.Start();
                    Dispatcher.PushFrame(wait);
                    if (!ready())
                        throw new Exception($"Variable preview did not settle. {status.Text}");
                }
                preview.Text = "alpha\r\nbeta\r\ngamma";
                regex.SetCurrentValue(TextBox.TextProperty, "[");
                AwaitPreview(() => Equals(regex.BorderBrush, Brushes.OrangeRed));
                regex.SetCurrentValue(TextBox.TextProperty, @"(alpha\r\nbeta)");
                AwaitPreview(() => status.Text.StartsWith("Match (", StringComparison.Ordinal)
                    && !Equals(regex.BorderBrush, Brushes.OrangeRed));
                var highlight = System.Windows.Documents.AdornerLayer.GetAdornerLayer(preview)!.GetAdorners(preview)!
                    .Single(item => item.GetType().Name == "VariableMatchHighlight");
                var group = new DrawingGroup();
                using (var drawing = group.Open())
                    highlight.GetType().GetMethod("OnRender", flags)!.Invoke(highlight, [drawing]);
                IEnumerable<GeometryDrawing> Rectangles(Drawing drawing) => drawing is DrawingGroup container
                    ? container.Children.SelectMany(Rectangles)
                    : drawing is GeometryDrawing { Geometry: RectangleGeometry } geometry ? [geometry] : [];
                if (Rectangles(group).Select(item => item.Geometry.Bounds.Top).Distinct().Count() != 2)
                    throw new Exception("A regex across two lines did not draw highlight rectangles on both lines.");
                var variableName = (TextBox)editor.FindName("VariableName");
                variableName.Select(0, 0);
                if (!Press(regex, Key.F2) || variableName.SelectedText != variableName.Text)
                    throw new Exception("F2 in the regex field did not select the variable name for editing.");
                var variableBody = (Grid)editor.FindName("VariableEditorBody");
                var matchShortcut = variableBody.InputBindings.OfType<KeyBinding>()
                    .Single(binding => binding.Key == Key.G && binding.Modifiers == ModifierKeys.Control);
                var goToMatch = (RoutedCommand)matchShortcut.Command;
                preview.Select(preview.Text.Length, 0);
                goToMatch.Execute(null, regex);
                AwaitPreview(() => preview.SelectedText == "alpha\r\nbeta");
                // Find must be able to find overlapping occurrences, as in legacy.
                preview.Text = "aaaa";
                preview.Select(0, 2);
                ((TextBox)editor.FindName("PreviewSearch")).Text = "aa";
                var findButton = (Button)editor.FindName("FindInPreview");
                findButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, findButton));
                if (preview.SelectionStart != 1 || preview.SelectedText != "aa")
                    throw new Exception("Find skipped an overlapping occurrence.");
                if (preview.SelectionOpacity >= 1)
                    throw new Exception("The preview selection can obscure the text.");
                var variable = ((ListBox)editor.FindName("VariableList")).SelectedItem!;
                void SetVariableField(string field, string value) =>
                    variable.GetType().GetProperty(field)!.SetValue(variable, value);
                (int Start, int Length)[] HighlightedRanges() =>
                    ((ValueTuple<int, int, Brush>[])highlight.GetType().GetField("ranges", flags)!.GetValue(highlight)!)
                        .Where(range => range.Item2 > 0).Select(range => (range.Item1, range.Item2)).ToArray();
                var jump = (Button)editor.FindName("GoToPreviewMatch");
                void JumpToMatch() => jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, jump));
                SetVariableField("Type", "StartEnd");
                SetVariableField("Start", "<open>");
                SetVariableField("End", "");
                preview.Text = "<open>alpha</close>";
                preview.Select(7, 2);
                JumpToMatch();
                if (status.Text != "Set both start and end markers." || preview.SelectedText != "lp"
                    || !HighlightedRanges().SequenceEqual([(0, 6)]))
                    throw new Exception("An incomplete delimiter pair should highlight the start marker and keep the selection.");
                SetVariableField("End", "</absent>");
                JumpToMatch();
                if (status.Text != "Could not find the delimiters." || !HighlightedRanges().SequenceEqual([(0, 6)]))
                    throw new Exception("A missing end marker should keep the found start marker highlighted.");
                SetVariableField("End", "</close>");
                JumpToMatch();
                if (preview.SelectedText != "alpha" || !HighlightedRanges().SequenceEqual([(0, 6), (6, 5), (11, 8)]))
                    throw new Exception("A complete delimiter pair should highlight and select the extracted value.");
                SetVariableField("Type", "RegularExpression");
                preview.Text = "before beta after";
                preview.Select(0, 6);
                regex.SetCurrentValue(TextBox.TextProperty, "(alpha)|(beta)");
                JumpToMatch();
                AwaitPreview(() => status.Text == "Match contains no extracted text.");
                if (preview.SelectedText != "before" || !HighlightedRanges().SequenceEqual([(7, 4)]))
                    throw new Exception("An unmatched first capture should keep the selection and highlight the overall match.");
                regex.SetCurrentValue(TextBox.TextProperty, "(absent)");
                JumpToMatch();
                AwaitPreview(() => status.Text == "No match.");
                if (preview.SelectedText != "before" || HighlightedRanges().Length != 0)
                    throw new Exception("No regex match should clear highlights and retain the selection.");
                var name = (TextBox)editor.FindName("JobName");
                var xml = (TextBox)editor.FindName("XmlText");
                xml.Text = "<ApplicationJob><Name>XML draft</Name></ApplicationJob>";
                name.Text = "Later form edit";
                typeof(JobEditor).GetMethod("DiscardXml", flags)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                if ((string?)XElement.Parse(xml.Text).Element("Name") != "Later form edit")
                    throw new Exception("Discarding the XML draft lost the form edit.");
                xml.Text = "<ApplicationJob><Name>Explicit XML</Name></ApplicationJob>";
                typeof(JobEditor).GetMethod("LoadXml", flags)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                if (name.Text != "Explicit XML")
                    throw new Exception("Loading the XML draft did not update the form.");
                var variableList = (ListBox)editor.FindName("VariableList");
                if (!variableList.Items.IsEmpty || !Press(variableList, Key.Enter) || variableList.Items.Count != 1)
                    throw new Exception("Enter in an empty variable editor did not add the first variable.");
                var addVariable = typeof(JobEditor).GetMethod("AddVariable", flags)!;
                var removeVariable = typeof(JobEditor).GetMethod("RemoveVariable", flags)!;
                void Add() => addVariable.Invoke(editor, [editor, new RoutedEventArgs()]);
                void Remove() => removeVariable.Invoke(editor, [editor, new RoutedEventArgs()]);
                Add();
                Add();
                var nextVariable = variableList.Items[2];
                variableList.SelectedIndex = 1;
                Remove();
                if (!ReferenceEquals(variableList.SelectedItem, nextVariable))
                    throw new Exception("Removing a middle variable did not select the next one.");
                Remove();
                if (variableList.SelectedIndex != 0)
                    throw new Exception("Removing the last variable did not select the previous one.");
                Remove();
                if (variableList.SelectedIndex != -1 || !variableList.Items.IsEmpty)
                    throw new Exception("Removing the only variable did not clear selection.");
            }
            catch (Exception error)
            {
                editorError = error;
            }
            finally
            {
                editor.Close();
            }
        });
        Invoke("AddJob", window, new RoutedEventArgs());
        if (editorError is not null)
            throw editorError;
        Console.WriteLine("PASS: new job defaults, profile variables, saved URLs, and file and folder target suggestions.");
        Console.WriteLine("PASS: invalid regex feedback clears and multiline matches highlight both lines.");
        Console.WriteLine("PASS: variable shortcuts rename from the regex field, jump to a match and add the first variable.");

        var renameDefinition = XElement.Parse("""
            <ApplicationJob>
              <FixedDownloadUrl>https://example.test/{release:regex:(\d{2})}/{releaseCandidate}</FixedDownloadUrl>
              <VariableChangeIndicator>release</VariableChangeIndicator>
              <HashVariable>{release}</HashVariable>
              <UserNotes>Example: {release}</UserNotes>
              <PreviousLocation>C:\Downloads\{release}.zip</PreviousLocation>
              <SourceTemplate><![CDATA[<ApplicationJob><TargetPath>{release}</TargetPath></ApplicationJob>]]></SourceTemplate>
              <Variables><item><key><string>derived</string></key><value><UrlVariable>
                <Url>https://example.test/{release}</Url><Regex>value={release}</Regex>
                <TextualContent>{release}</TextualContent><CachedContent>{release}</CachedContent>
                <StartText>{release}</StartText>
                <PostData>%7Brelease%7D=%7Brelease%3Atoupper%7D&amp;%7Brelease%7D=&amp;=%7Brelease%7D&amp;malformed&amp;keep=a%20b</PostData>
              </UrlVariable></value></item></Variables>
              <SetupInstructions><SetupInstruction><Target>setup/{release}</Target></SetupInstruction></SetupInstructions>
            </ApplicationJob>
            """);
        renameDefinition.Add(XElement.Parse("""
            <ForgejoRelease><Repository>{release}/repo</Repository><Asset>{release:toupper}.zip</Asset>
              <Cached>{release}</Cached></ForgejoRelease>
            """));
        var renameReferences = typeof(JobEditor).GetMethod("FindRenamedVariableReferences", BindingFlags.Static | BindingFlags.NonPublic)!;
        var replacements = (IEnumerable<(XElement Element, string Replacement)>)renameReferences.Invoke(null,
            [renameDefinition, new Dictionary<string, string> { ["release"] = "versionTag" }])!;
        foreach (var (element, replacement) in replacements.ToArray())
            element.Value = replacement;
        var forge = renameDefinition.Element("ForgejoRelease")!;
        if (forge.Element("Repository")!.Value != "{versionTag}/repo" || forge.Element("Asset")!.Value != "{versionTag:toupper}.zip"
            || forge.Element("Cached")!.Value != "{release}")
            throw new Exception("Renaming a native source variable changed metadata or missed a template.");
        var renamedVariable = renameDefinition.Descendants("UrlVariable").Single();
        if ((string?)renameDefinition.Element("FixedDownloadUrl") != @"https://example.test/{versionTag:regex:(\d{2})}/{releaseCandidate}"
            || (string?)renameDefinition.Element("VariableChangeIndicator") != "versionTag"
            || (string?)renameDefinition.Element("HashVariable") != "{versionTag}"
            || (string?)renameDefinition.Element("UserNotes") != "Example: {release}"
            || (string?)renameDefinition.Element("PreviousLocation") != @"C:\Downloads\{release}.zip"
            || renameDefinition.Element("SourceTemplate")!.FirstNode is not XCData { Value: "<ApplicationJob><TargetPath>{release}</TargetPath></ApplicationJob>" }
            || (string?)renamedVariable.Element("Url") != "https://example.test/{versionTag}"
            || (string?)renamedVariable.Element("Regex") != "value={versionTag}"
            || (string?)renamedVariable.Element("TextualContent") != "{versionTag}"
            || (string?)renamedVariable.Element("CachedContent") != "{release}"
            || (string?)renamedVariable.Element("StartText") != "{release}"
            || (string?)renamedVariable.Element("PostData") != "%7bversionTag%7d=%7bversionTag%3atoupper%7d&%7bversionTag%7d=&=%7bversionTag%7d&malformed&keep=a%20b"
            || (string?)renameDefinition.Descendants("SetupInstruction").Single().Element("Target") != "setup/{versionTag}")
            throw new Exception("Variable rename did not update only evaluated references or missed encoded POST fields.");
        var swap = new XElement("ApplicationJob", new XElement("TargetPath", "{left}-{right}"));
        var swapped = (IEnumerable<(XElement Element, string Replacement)>)renameReferences.Invoke(null,
            [swap, new Dictionary<string, string> { ["left"] = "right", ["right"] = "left" }])!;
        if (swapped.Single().Replacement != "{right}-{left}")
            throw new Exception("Swapping two variable names applied replacements more than once.");
        Console.WriteLine("PASS: variable rename updates evaluated references, including encoded POST fields, and preserves saved data.");
        Console.WriteLine("PASS: start/end preview highlights found markers and navigates only to a complete match.");
        Console.WriteLine("PASS: regex preview highlights the whole match when the first capture does not participate.");

        Workspace().Root!.Add(new XElement("InstallLists", new XElement("List", new XAttribute("Name", "Mixed"),
            new XElement("Job", (Guid)pasted.Attribute("Guid")!), new XElement("Job", Guid.NewGuid()))));
        var chooserOpened = false;
        window.Dispatcher.BeginInvoke(() =>
        {
            if (Application.Current.Windows.Cast<Window>().SingleOrDefault(item => item.Title == "Choose applications to install") is { } chooser)
            {
                chooserOpened = true;
                chooser.Close();
            }
        });
        WaitFor((Task)Invoke("ShowInstallChooserAsync", Workspace().Descendants("List").Single(), null)!);
        if (!chooserOpened)
            throw new Exception("An unavailable install-list entry prevented the chooser from opening.");
        Console.WriteLine("PASS: install chooser opens with a stale job reference.");

        var hookJob = Workspace().Root!.Elements("ApplicationJob").First();
        var missingPath = Path.Combine(folder, "missing-folder", "unused.zip");
        hookJob.SetElementValue("PreviousLocation", missingPath);
        Workspace().Root!.Add(new XElement("GlobalHooks", new XElement("ExecuteCommand", "echo global>post-hook.txt")));
        hookJob.SetElementValue("ExecuteCommand", "echo %KETARIN_FILE%>>post-hook.txt");
        WaitFor((Task)Invoke("RunPostHooksAsync", hookJob)!);
        if (!File.ReadAllLines(Path.Combine(folder, "post-hook.txt")).SequenceEqual(["global", missingPath]))
            throw new Exception("Post-download hooks did not receive the missing saved package path in order.");
        Console.WriteLine("PASS: manual post-download hooks run in order with a missing saved package.");

        foreach (var item in Workspace().Root!.Elements("ApplicationJob"))
            item.SetElementValue("Enabled", false);
        var root = Workspace().Root!;
        root.Elements("DownloadSettings").Remove();
        root.Add(new XElement("DownloadSettings", new XElement("UpdateAtStartup", true)));
        Workspace().Root!.Element("GlobalHooks")!.SetElementValue("ExecuteBatchCommand", "echo trusted>startup-hook.txt");
        var marker = Path.Combine(folder, "startup-hook.txt");
        var untrustedProfile = Path.Combine(folder, "untrusted-startup.xml");
        Workspace().Save(untrustedProfile);
        Invoke("SetDirty");
        var preferences = typeof(MainWindow).GetField("preferences", flags)!.GetValue(window)!;
        preferences.GetType().GetProperty("HookWorkspaces")!.SetValue(preferences, new[] { path });
        Invoke("LoadBackup", untrustedProfile);
        WaitFor((Task)Invoke("UpdateOnStartup")!);
        if (File.Exists(marker))
            throw new Exception("Startup ran a hook for an untrusted profile.");
        Invoke("LoadBackup", path);
        WaitFor((Task)Invoke("UpdateOnStartup")!);
        if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != "trusted")
            throw new Exception($"Startup did not run the trusted profile's completion hook. {((TextBox)window.FindName("Log")).Text}");
        Console.WriteLine("PASS: startup hooks run only for the trusted profile.");

        jobs.UnselectAll();
        WaitFor((Task)Invoke("RunUpdateShortcutAsync", false, true)!);
        var statusLine = (TextBlock)window.FindName("Status");
        if (!statusLine.Text.EndsWith("skipped 2", StringComparison.Ordinal))
            throw new Exception("The no-selection Check command did not reach both profile jobs.");
        WaitFor((Task)Invoke("RunUpdateShortcutAsync", true, false)!);
        if (statusLine.Text != "Workspace update complete")
            throw new Exception("The no-selection Force Download command did not run the profile batch.");
        Console.WriteLine("PASS: Check and Force Download shortcuts reach the profile when no row is selected.");

        var template = Path.Combine(folder, "template.xml");
        File.WriteAllText(template, """
            <Jobs><ApplicationJob>
              <Name><placeholder name="Product" value="Sample" /> <placeholder name="Channel" options="Stable|Nightly" value="Nightly" /></Name>
              <UserNotes><placeholder name="Product" />:<placeholder name="Build" variable="build" /></UserNotes>
              <Category><placeholder name="Category" options="{categories}" /></Category>
              <Variables><item><key><string>build</string></key><value><UrlVariable>
                <VariableType>Textual</VariableType><TextualContent>release-<placeholder name="Channel" options="Stable|Nightly" /></TextualContent>
              </UrlVariable></value></item></Variables>
              <WebsiteUrl><placeholder name="Website" variable="missing-site" value="https://example.test/" /></WebsiteUrl>
              <TargetPath><placeholder name="Target" variable="missing-path" value="fixture.zip" /></TargetPath>
            </ApplicationJob></Jobs>
            """);
        Workspace().Root!.Elements("ApplicationJob").First().SetElementValue("Category", "Existing category");
        var originalJobs = Workspace().Root!.Elements("ApplicationJob").Count();
        int dialogs = 0;
        Exception? templateError = null;
        void RespondToTemplate(bool reject)
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Template values");
            try
            {
                dialogs++;
                var panel = (DockPanel)dialog.Content;
                var fields = (StackPanel)((ScrollViewer)panel.Children[1]).Content;
                var controls = fields.Children.OfType<Control>().Where(control => control is TextBox or ComboBox)
                    .ToDictionary(System.Windows.Automation.AutomationProperties.GetName);
                if (dialogs == 1)
                {
                    if (!controls.Keys.SequenceEqual(["Product", "Channel", "Category"]))
                        throw new Exception("Expected all manual fields together with repeated placeholders listed once.");
                    var channel = (ComboBox)controls["Channel"];
                    var category = (ComboBox)controls["Category"];
                    if (channel.IsEditable || (string)channel.SelectedItem != "Nightly" || !category.IsEditable
                        || !category.Items.Contains("Existing category"))
                        throw new Exception("Template choices or default were lost.");
                    ((TextBox)controls["Product"]).Text = "Imported";
                    channel.SelectedItem = "Stable";
                    category.Text = "New category";
                    window.Dispatcher.BeginInvoke(() => RespondToTemplate(reject));
                }
                else if (!controls.Keys.SequenceEqual(["Website", "Target"])
                    || ((TextBox)controls["Website"]).Text != "https://example.test/"
                    || ((TextBox)controls["Target"]).Text != "fixture.zip")
                    throw new Exception("Expected all unresolved lookups together with their defaults.");

                var buttons = (StackPanel)panel.Children[0];
                if (dialogs == 2 && reject)
                    dialog.Close();
                else
                    ((Button)buttons.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error)
            {
                templateError = error;
                dialog.Close();
            }
        }
        foreach (var reject in new[] { true, false })
        {
            dialogs = 0;
            window.Dispatcher.BeginInvoke(() => RespondToTemplate(reject));
            Invoke("ImportJobFiles", new object[] { new[] { template } });
            if (templateError is not null)
                throw templateError;
            if (dialogs != 2 || Workspace().Root!.Elements("ApplicationJob").Count() != originalJobs + (reject ? 0 : 1))
                throw new Exception("Template import did not commit only after both dialogs were accepted.");
        }
        var imported = Workspace().Root!.Elements("ApplicationJob").Last();
        if ((string?)imported.Element("Name") != "Imported Stable" || (string?)imported.Element("Category") != "New category"
            || (string?)imported.Element("UserNotes") != "Imported:release-Stable"
            || (string?)imported.Element("TargetPath") != "fixture.zip")
            throw new Exception("Imported template did not apply manual fields, repeated values, lookup and fallback.");
        Console.WriteLine("PASS: template import groups fields and fallback values and leaves the profile untouched on cancel.");

        var partialPad = Path.Combine(folder, "partial.pad");
        const string padUrl = "https://example.test/partial.zip";
        File.WriteAllText(partialPad, $"<XML_DIZ_INFO><Primary_Download_URL>{padUrl}</Primary_Download_URL></XML_DIZ_INFO>");
        var droppedJob = Path.Combine(folder, "export.ketarin");
        File.WriteAllText(droppedJob, "<ApplicationJob><Name>Dropped job export</Name></ApplicationJob>");
        var fileDrop = new DataObject(DataFormats.FileDrop, new[] { partialPad, droppedJob, path, Path.Combine(folder, "absent.xml") });
        DragEventArgs DragFiles(RoutedEvent route, DragDropEffects allowed, DataObject? data = null)
        {
            var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), flags, null,
                [data ?? fileDrop, DragDropKeyStates.LeftMouseButton, allowed, window, new Point()], null)!;
            args.RoutedEvent = route;
            window.RaiseEvent(args);
            return args;
        }
        if (DragFiles(DragDrop.DragOverEvent, DragDropEffects.Move).Effects != DragDropEffects.None
            || DragFiles(DragDrop.DragOverEvent, DragDropEffects.Copy).Effects != DragDropEffects.Copy)
            throw new Exception("Job files should offer copy-only drop feedback.");
        Exception? padError = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            var editor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.IsVisible);
            try
            {
                var name = (TextBox)editor.FindName("JobName");
                if (name.Text.Length != 0 || ((TextBox)editor.FindName("DownloadUrl")).Text != padUrl)
                    throw new Exception("The partial PAD draft did not preserve its URL and leave its name blank.");
                name.Text = "Completed PAD draft";
                ((Button)editor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error)
            {
                padError = error;
                editor.Close();
            }
        });
        if (DragFiles(DragDrop.DropEvent, DragDropEffects.Copy) is not { Handled: true, Effects: DragDropEffects.Copy })
            throw new Exception("The main window did not handle the job file drop as a copy.");
        if (padError is not null)
            throw padError;
        var padded = Workspace().Root!.Elements("ApplicationJob")
            .Single(job => (string?)job.Element("Name") == "Completed PAD draft");
        if ((string?)padded.Element("Name") != "Completed PAD draft" || (string?)padded.Element("FixedDownloadUrl") != padUrl)
            throw new Exception("The completed PAD draft did not save to the active profile.");
        if (!Workspace().Root!.Elements("ApplicationJob").Any(job => (string?)job.Element("Name") == "Dropped job export")
            || !File.Exists(partialPad) || !File.Exists(droppedJob))
            throw new Exception("The drop did not import both files while preserving the originals.");
        Console.WriteLine("PASS: dropping PAD and job XML with a different extension imports both as copies.");
        var droppedProfile = Path.Combine(folder, "dropped-profile.db");
        File.Copy(path, droppedProfile);
        Invoke("ShowDashboard");
        var dashboardFiles = new DataObject(DataFormats.FileDrop, new[] { droppedProfile, droppedJob });
        if (DragFiles(DragDrop.DropEvent, DragDropEffects.Copy, dashboardFiles) is not { Handled: true, Effects: DragDropEffects.Copy })
            throw new Exception("The dashboard did not accept the database drop as a copy.");
        var registeredPaths = (IEnumerable<string>)typeof(MainWindow).GetField("profilePaths", flags)!.GetValue(window)!;
        if (!registeredPaths.Contains(droppedProfile) || registeredPaths.Contains(droppedJob))
            throw new Exception("The dashboard must register the dropped database and ignore job exports.");
        Invoke("ShowJobView");
        Console.WriteLine("PASS: the dashboard registers dropped databases.");

        var setupTarget = Path.Combine(folder, "installed.zip");
        imported.SetElementValue("PreviousLocation", package);
        var copyType = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
        const BindingFlags staticMethods = BindingFlags.Static | BindingFlags.NonPublic;
        var setupAssembly = Assembly.Load("Ketarin.Core");
        var database = setupAssembly.GetType("JobDatabase")!;
        var backupFile = setupAssembly.GetType("BackupFile")!;
        var openBackup = backupFile.GetMethod("Open", staticMethods)!;
        var legacySetupPath = Path.Combine(folder, "legacy-setup.db");
        var executeSql = database.GetMethod("Execute", staticMethods)!;
        database.GetMethod("WithDatabase", staticMethods)!.Invoke(null, [legacySetupPath, 6, (Action<IntPtr>)(connection =>
            executeSql.Invoke(null, [connection, """
                CREATE TABLE jobs (JobGuid TEXT, ApplicationName TEXT);
                CREATE TABLE variables (JobGuid TEXT, VariableName TEXT);
                CREATE TABLE setupinstructions (JobGuid TEXT, Position INTEGER, Data TEXT);
                INSERT INTO jobs VALUES ('56816395-980C-4F80-B6D8-446735D9C8AD', 'Migrated setup');
                INSERT INTO setupinstructions VALUES ('56816395-980C-4F80-B6D8-446735D9C8AD', 0,
                    '<CopyFileInstruction><Target>installed.zip</Target></CopyFileInstruction>');
                """, null]))]);
        var migratedSetup = (XDocument)database.GetMethod("ImportLegacyWorkspace", staticMethods)!.Invoke(null, [legacySetupPath])!;
        var migratedJob = migratedSetup.Root!.Element("ApplicationJob")!;
        var setupEditor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [migratedJob, false, null], null)!;
        var editedJob = (XElement)typeof(JobEditor).GetProperty("Job", flags)!.GetValue(setupEditor)!;
        var editSteps = editedJob.Element("SetupInstructions")!;
        var editCopy = editSteps.Element("SetupInstruction")!;
        var showSetupFields = typeof(JobEditor).GetMethod("ShowSetupFields", flags)!;
        try
        {
            setupEditor.Show();
            foreach (var applyEdit in new[] { false, true })
            {
                if (!applyEdit)
                    editCopy.SetElementValue("Source", "");
                else
                    editCopy.Element("Source")!.Remove();
                var before = new XElement(editSteps);
                string? shownSource = null;
                setupEditor.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "CopyFile");
                    var layout = (DockPanel)dialog.Content;
                    var panel = (StackPanel)layout.Children.OfType<ScrollViewer>().Single().Content;
                    var sourceInput = panel.Children.OfType<TextBox>().First();
                    shownSource = sourceInput.Text;
                    if (!applyEdit)
                        sourceInput.Text = "discard this edit";
                    var button = layout.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(item => Equals(item.Content, applyEdit ? "Apply" : "Cancel"));
                    if (applyEdit)
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else
                        dialog.Close();
                }, DispatcherPriority.ApplicationIdle);
                if ((bool)showSetupFields.Invoke(setupEditor, [editCopy])! != applyEdit
                    || shownSource != (applyEdit ? "{file}" : "")
                    || (applyEdit ? (string?)editCopy.Element("Source") != "{file}" : !XNode.DeepEquals(before, editSteps)))
                    throw new Exception("Copy File editor did not preserve an explicit blank on cancel or save the displayed default on Apply.");
            }
            var firstTarget = Path.Combine(folder, "setup-first.zip");
            editSteps.Add(new XElement("SetupInstruction", new XAttribute(copyType, "CopyFileInstruction"),
                new XElement("Source", "{file}"), new XElement("Target", firstTarget)));
            editCopy.SetElementValue("Source", firstTarget);
            typeof(JobEditor).GetMethod("MoveSetup", flags)!.Invoke(setupEditor, [1, -1]);
            if ((string?)editSteps.Elements().First().Element("Target") != firstTarget)
                throw new Exception("Moving setup instructions did not update the draft order.");
            imported.Add(new XElement(editSteps));
            migratedJob.Element("SetupInstructions")!.ReplaceWith(new XElement(editSteps));
        }
        finally { setupEditor.Close(); }
        var row = jobs.Items.Cast<object>().Single(item => ReferenceEquals(item.GetType().GetProperty("Xml")!.GetValue(item), imported));
        var selection = Array.CreateInstance(row.GetType(), 1);
        selection.SetValue(row, 0);
        if (!(bool)Invoke("Save")!)
            throw new Exception("Could not save reordered instructions to SQLite.");
        var reopenedSetup = (XDocument)openBackup.Invoke(null, [path])!;
        var reopenedJob = reopenedSetup.Root!.Elements("ApplicationJob")
            .Single(job => (string?)job.Attribute("Guid") == (string?)imported.Attribute("Guid"));
        IEnumerable<(string? Type, string? Source, string? Target)> CopyFields(XElement job)
            => job.Element("SetupInstructions")!.Elements("SetupInstruction").Select(step =>
                ((string?)step.Attribute(copyType), (string?)step.Element("Source"), (string?)step.Element("Target")));
        if (!CopyFields(imported).SequenceEqual(CopyFields(reopenedJob)))
            throw new Exception($"Reopened SQLite instructions lost order or fields. {reopenedJob.Element("SetupInstructions")}");
        var migratedPath = Path.Combine(folder, "migrated-setup.db");
        backupFile.GetMethod("Save", staticMethods)!.Invoke(null, [migratedSetup, migratedPath, null]);
        var loadedMigration = (XDocument)openBackup.Invoke(null, [migratedPath])!;
        var migrationExport = Path.Combine(folder, "migrated-setup.xml");
        backupFile.GetMethod("SaveXml", staticMethods)!.Invoke(null, [loadedMigration, migrationExport]);
        if (!CopyFields(migratedJob).SequenceEqual(CopyFields(XDocument.Load(migrationExport).Root!.Element("ApplicationJob")!)))
            throw new Exception("Exporting the edited migrated profile lost setup order or fields.");
        var reopenedSelection = Array.CreateInstance(row.GetType(), 1);
        reopenedSelection.SetValue(Activator.CreateInstance(row.GetType(), flags, null, [reopenedJob], null), 0);
        foreach (var cancelInstall in new[] { true, false })
        {
            Exception? installerError = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Installing applications");
                var panel = (StackPanel)dialog.Content;
                var close = (Button)panel.Children[3];
                if (cancelInstall)
                    close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var deadline = DateTime.UtcNow.AddSeconds(4);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    if (!Equals(close.Content, "Close") && DateTime.UtcNow < deadline)
                        return;
                    timer.Stop();
                    var status = ((TextBlock)panel.Children[0]).Text;
                    var details = ((TextBox)((Expander)panel.Children[2]).Content).Text;
                    if (cancelInstall ? !status.StartsWith("Installation canceled.", StringComparison.Ordinal)
                        : !status.StartsWith("Installed 1 package", StringComparison.Ordinal)
                          || !details.Contains("Setup step 2/2", StringComparison.Ordinal))
                        installerError = new Exception($"Unexpected installer progress result: {status} {details}");
                    dialog.Close();
                };
                timer.Start();
            });
            WaitFor((Task)Invoke("RunAsync", (Func<CancellationToken, Task<string>>)(token =>
                (Task<string>)Invoke("InstallRowsAsync", reopenedSelection, token, true)!))!);
            if (installerError is not null)
                throw installerError;
            if (cancelInstall ? File.Exists(setupTarget) : File.ReadAllText(setupTarget) != "fixture")
                throw new Exception("Saved-package setup did not respect cancellation or did not copy the package.");
        }
        Console.WriteLine("PASS: confirmed saved-package setup displays progress, details and summary, and can be canceled.");
        var cleanCopy = new XElement("SetupInstruction", new XAttribute(copyType, "CopyFileInstruction"),
            new XElement("Target", setupTarget));
        var savedSteps = imported.Element("SetupInstructions")!;
        var started = Path.Combine(folder, "installer-child.started");
        var release = Path.Combine(folder, "installer-child.release");
        var ended = Path.Combine(folder, "installer-child.ended");
        var pausedSetup = Path.Combine(folder, "pause-install.cmd");
        File.WriteAllText(pausedSetup,
            "@echo off\r\n" +
            $"echo started>\"{started}\"\r\n" +
            $"powershell.exe -NoProfile -Command \"$end = (Get-Date).AddSeconds(8); while (!(Test-Path -LiteralPath '{release}') -and (Get-Date) -lt $end) {{ Start-Sleep -Milliseconds 50 }}\"\r\n" +
            $"echo ended>\"{ended}\"\r\n");
        savedSteps.ReplaceNodes(new XElement("SetupInstruction", new XAttribute(copyType, "StartProcessInstruction"),
            new XElement("FileName", pausedSetup)), new XElement(cleanCopy));
        File.Delete(setupTarget);
        var cancelWaiting = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        var waitingDeadline = DateTime.UtcNow.AddSeconds(7);
        var canceledDuringWait = false;
        string? waitingStatus = null;
        cancelWaiting.Tick += (_, _) =>
        {
            if (Application.Current.Windows.Cast<Window>().SingleOrDefault(item => item.Title == "Installing applications") is not { } dialog)
                return;
            var panel = (StackPanel)dialog.Content;
            var close = (Button)panel.Children[3];
            if (Equals(close.Content, "Close"))
            {
                waitingStatus = ((TextBlock)panel.Children[0]).Text;
                cancelWaiting.Stop();
                dialog.Close();
            }
            else if (close.IsEnabled && (File.Exists(started) || DateTime.UtcNow >= waitingDeadline))
            {
                canceledDuringWait = File.Exists(started) && !File.Exists(ended);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        };
        cancelWaiting.Start();
        try
        {
            WaitFor((Task)Invoke("RunAsync", (Func<CancellationToken, Task<string>>)(token =>
                (Task<string>)Invoke("InstallRowsAsync", selection, token, true)!))!);
            if (!canceledDuringWait || waitingStatus != "Installation canceled." || File.Exists(ended) || File.Exists(setupTarget))
                throw new Exception("Canceling a waited process did not stop the setup queue while leaving the child running.");
        }
        finally
        {
            cancelWaiting.Stop();
            File.WriteAllText(release, "");
            if (File.Exists(started))
                SpinWait.SpinUntil(() => File.Exists(ended), TimeSpan.FromSeconds(3));
            savedSteps.ReplaceNodes(cleanCopy);
        }
        Console.WriteLine("PASS: setup editor defaults, canceled edits, reordered execution and cancellation while waiting for a child.");

        using var origin = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        origin.Start();
        var port = ((System.Net.IPEndPoint)origin.LocalEndpoint).Port;
        using var stopOrigin = new CancellationTokenSource();
        var stalledTransfer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liveColumnRequests = 0;
        var cachedColumnRequests = 0;
        var proxiedTemplateRequests = 0;
        var previewRequests = 0;
        var firstPreviewStalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPreviewStalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            while (!stopOrigin.IsCancellationRequested)
            {
                using var client = await origin.AcceptTcpClientAsync(stopOrigin.Token);
                await using var stream = client.GetStream();
                using var request = new StreamReader(stream, leaveOpen: true);
                var requestLine = await request.ReadLineAsync(stopOrigin.Token);
                if (requestLine is null)
                    continue;
                while (await request.ReadLineAsync(stopOrigin.Token) is { Length: > 0 }) { }
                if (requestLine == "GET /stall.zip HTTP/1.1")
                {
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 16\r\nConnection: close\r\n\r\nfirst"u8.ToArray(), stopOrigin.Token);
                    stalledTransfer.TrySetResult();
                    await Task.Delay(Timeout.Infinite, stopOrigin.Token);
                }
                var preview = requestLine.Contains(" /variable-preview ", StringComparison.Ordinal);
                var attempt = preview ? ++previewRequests : 0;
                if (attempt is 1 or 3)
                {
                    (attempt == 1 ? firstPreviewStalled : secondPreviewStalled).TrySetResult();
                    try { await request.ReadLineAsync(stopOrigin.Token); }
                    catch (IOException error) when (error.InnerException is System.Net.Sockets.SocketException) { }
                    continue;
                }
                var liveColumn = requestLine.Contains(" /live-column ", StringComparison.Ordinal);
                var cachedColumn = requestLine.Contains(" /cached-column ", StringComparison.Ordinal);
                if (liveColumn) Interlocked.Increment(ref liveColumnRequests);
                if (cachedColumn) Interlocked.Increment(ref cachedColumnRequests);
                var browserFirst = requestLine.Contains(" /render-one ", StringComparison.Ordinal);
                var browserSecond = requestLine.Contains(" /render-two ", StringComparison.Ordinal);
                var scopeBefore = requestLine.Contains(" /scope-before ", StringComparison.Ordinal);
                var scopeAfter = requestLine.Contains(" /scope-after ", StringComparison.Ordinal);
                var proxiedTemplate = requestLine == "GET http://template-fixture.invalid/profile-scope HTTP/1.1";
                if (proxiedTemplate) Interlocked.Increment(ref proxiedTemplateRequests);
                var found = preview || liveColumn || cachedColumn || browserFirst || browserSecond
                    || scopeBefore || scopeAfter || proxiedTemplate || requestLine.Contains(" /available.zip ", StringComparison.Ordinal);
                found |= requestLine.Contains(" /stall.zip ", StringComparison.Ordinal);
                var response = found ? "200 OK" : "404 Not Found";
                var body = browserFirst ? "<html><body>First</body></html>"
                    : browserSecond ? "<html><body>Second</body></html>"
                    : scopeBefore ? "original profile value" : scopeAfter ? "updated profile value" : found ? "fresh fixture" : "";
                var contentType = browserFirst || browserSecond ? "Content-Type: text/html\r\n" : "";
                var headers = $"HTTP/1.1 {response}\r\n{contentType}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headers +
                    (requestLine.StartsWith("HEAD ", StringComparison.Ordinal) ? "" : body)), stopOrigin.Token);
            }
        });
        var templateWindow = new MainWindow();
        try
        {
            templateWindow.Show();
            var templateWorkspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(templateWindow)!;
            templateWorkspace.Root!.Add(XElement.Parse("""
                <GlobalVariables><item><key><string>scopePath</string></key><value><UrlVariable>
                    <VariableType>Textual</VariableType><TextualContent>profile-scope</TextualContent>
                </UrlVariable></value></item></GlobalVariables>
                """));
            var core = Assembly.Load("Ketarin.Core");
            core.GetType("WorkspaceProxy")!.GetMethod("Attach", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [templateWorkspace, new System.Net.WebProxy($"http://127.0.0.1:{port}")]);
            var autoTemplate = XDocument.Parse("""
                <Jobs><ApplicationJob><Name><placeholder name="label" variable="remote"/></Name>
                  <Variables><item><key><string>remote</string></key><value><UrlVariable>
                    <VariableType>RegularExpression</VariableType><Url>http://template-fixture.invalid/{scopePath}</Url><Regex>.*</Regex>
                  </UrlVariable></value></item></Variables>
                </ApplicationJob></Jobs>
                """);
            if (!Equals(typeof(MainWindow).GetMethod("FillTemplate", flags)!.Invoke(templateWindow, [autoTemplate, Array.Empty<string>()]), true)
                || (string?)autoTemplate.Root!.Element("ApplicationJob")!.Element("Name") != "fresh fixture"
                || Volatile.Read(ref proxiedTemplateRequests) != 1)
                throw new Exception("Template lookup failed to use the active profile's variables and proxy.");
            Console.WriteLine("PASS: template variable lookups use active profile variables and proxy.");
        }
        finally { templateWindow.Close(); }
        var columnProfile = Path.Combine(folder, "custom-column-profile.xml");
        File.WriteAllText(columnProfile, $$"""
            <Jobs><CustomColumns><Column Name="Cached">{cached}</Column><Column Name="!Live">{live}</Column></CustomColumns>
            <ApplicationJob><Name>Column fixture</Name><Variables>
              <item><key><string>cached</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
                 <Url>http://127.0.0.1:{{port}}/cached-column</Url><Regex>(.*)</Regex><CachedContent>from cache</CachedContent>
              </UrlVariable></value></item>
              <item><key><string>live</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
                 <Url>http://127.0.0.1:{{port}}/live-column</Url><Regex>(.*)</Regex><CachedContent>stale</CachedContent>
              </UrlVariable></value></item>
            </Variables></ApplicationJob></Jobs>
            """);
        var columnWindow = new MainWindow();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(columnWindow, [columnProfile]);
            columnWindow.Show();
            var columnGrid = (DataGrid)columnWindow.FindName("Jobs");
            var columnRow = columnGrid.Items.Cast<object>().Single();
            var getValues = columnRow.GetType().GetProperty("CustomValues")!;
            string[] Values() => (string[])getValues.GetValue(columnRow)!;
            var columnReady = new TaskCompletionSource();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            var watchColumns = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            watchColumns.Tick += (_, _) =>
            {
                if (Values().LastOrDefault() != "fresh fixture" && DateTime.UtcNow < deadline)
                    return;
                watchColumns.Stop();
                columnReady.TrySetResult();
            };
            watchColumns.Start();
            WaitFor(columnReady.Task);
            if (!Values().SequenceEqual(["from cache", "fresh fixture"])
                || Volatile.Read(ref liveColumnRequests) != 1 || Volatile.Read(ref cachedColumnRequests) != 0)
                throw new Exception($"Expected ordinary custom columns to use cache and ! columns to load live. {string.Join(", ", Values())}");
            var search = (TextBox)columnWindow.FindName("Search");
            search.Text = "stale";
            if (columnGrid.Items.Count != 1)
                throw new Exception("Search should match the saved value of a live column.");
            search.Text = "fresh";
            if (columnGrid.Items.Count != 0)
                throw new Exception("A live display value should not replace the cached search value.");
            search.Text = "refreshed";
            var columnJob = (XElement)columnRow.GetType().GetProperty("Xml")!.GetValue(columnRow)!;
            columnJob.Element("Variables")!.Elements("item").First().Descendants("CachedContent").Single().Value = "refreshed cache";
            typeof(MainWindow).GetMethod("RefreshCustomColumns", flags)!.Invoke(columnWindow, [columnWindow, new RoutedEventArgs()]);
            if (columnGrid.Items.Count != 1 || !Values().SequenceEqual(["refreshed cache", "fresh fixture"])
                || Volatile.Read(ref liveColumnRequests) != 1 || Volatile.Read(ref cachedColumnRequests) != 0)
                throw new Exception("Explicit custom-column refresh should read the cache without making requests.");
            Console.WriteLine("PASS: visible ! columns load live and explicit custom-column refresh uses cached values.");
            Console.WriteLine("PASS: Find uses saved custom-column values and refresh can reveal a filtered job.");
        }
        finally { columnWindow.Close(); }

        var previewJob = XElement.Parse("""
            <ApplicationJob><Name>Preview fixture</Name><Variables><item><key><string>fixture</string></key>
            <value><UrlVariable><VariableType>RegularExpression</VariableType><Regex>(.*)</Regex></UrlVariable></value>
            </item></Variables></ApplicationJob>
            """);
        XElement PreviewGlobals(string path, string name) => new("GlobalVariables",
            new[] { ("previewScope", path), (name, "fixture") }.Select(entry =>
                new XElement("item", new XElement("key", new XElement("string", entry.Item1)),
                    new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                        new XElement("TextualContent", entry.Item2))))));
        var previewWorkspace = new XDocument(new XElement("Jobs", previewJob, PreviewGlobals("scope-before", "oldName")));
        var previewEditor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null, [previewJob, false, null], null)!;
        try
        {
            previewEditor.Show();
            ((TabControl)previewEditor.FindName("EditorTabs")).SelectedItem = previewEditor.FindName("VariablesTab");
            ((ListBox)previewEditor.FindName("VariableList")).SelectedIndex = 0;
            var source = (TextBox)previewEditor.FindName("VariableUrl");
            var load = (Button)previewEditor.FindName("LoadVariablePage");
            var panel = (DockPanel)((ContentControl)previewEditor.FindName("VariablePreviewHost")).Content;
            var status = (TextBlock)panel.Children[1];
            var page = (TextBox)panel.Children[2];
            async Task AwaitPreview(Func<bool> ready)
            {
                for (var i = 0; i < 200; i++)
                {
                    if (ready())
                        return;
                    await Task.Delay(20);
                }
                throw new Exception($"Unexpected variable preview state: {load.Content}, {load.IsEnabled}, {status.Text}, {page.Text}. "
                    + $"Source: {source.Text}. Requests: {Volatile.Read(ref previewRequests)} preview, {Volatile.Read(ref cachedColumnRequests)} alternate.");
            }
            void ClickLoad() => load.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, load));
            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/variable-preview");
            ClickLoad();
            WaitFor(firstPreviewStalled.Task.WaitAsync(TimeSpan.FromSeconds(4)));
            if (!load.IsEnabled || !Equals(load.Content, "_Cancel"))
                throw new Exception("A stalled variable preview must offer Cancel.");
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && Equals(load.Content, "_Load") && status.Text == "Page load canceled."));
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text == "fresh fixture"));
            ClickLoad();
            WaitFor(secondPreviewStalled.Task.WaitAsync(TimeSpan.FromSeconds(4)));
            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/cached-column");
            WaitFor(AwaitPreview(() => load.IsEnabled && Equals(load.Content, "_Load") && page.Text.Length == 0
                && status.Text == "Load the source page or paste response text."));
            ClickLoad();
            if (!Equals(load.Content, "_Cancel"))
                throw new Exception($"Loading the edited URL did not start a new request. {status.Text}");
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text == "fresh fixture"));
            Console.WriteLine("PASS: variable preview cancels stalled requests, can retry, and clears stale content when the source changes.");
            var selectedVariable = ((ListBox)previewEditor.FindName("VariableList")).SelectedItem!;
            var postData = selectedVariable.GetType().GetProperty("PostData")!;
            postData.SetValue(selectedVariable, "ignored&%u006Bey=%2b&key=&=blank");
            Exception? postError = null;
            previewEditor.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().Single(item => item.Title == "POST fields");
                try
                {
                    var dialogPanel = (DockPanel)dialog.Content;
                    var grid = (DataGrid)dialogPanel.Children[1];
                    var rows = grid.ItemsSource!.Cast<object>().Select(item =>
                        ((string)item.GetType().GetProperty("Name")!.GetValue(item)!,
                         (string)item.GetType().GetProperty("Value")!.GetValue(item)!));
                    if (!rows.SequenceEqual([("key", "+"), ("key", ""), ("", "blank")]))
                        throw new Exception("The POST editor did not decode the saved fields in order.");
                    var apply = (Button)((StackPanel)dialogPanel.Children[0]).Children[0];
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, apply));
                    if (dialog.IsVisible)
                        throw new Exception("The POST editor did not accept the displayed fields.");
                }
                catch (Exception error)
                {
                    postError = error;
                    dialog.Close();
                }
            }, DispatcherPriority.ApplicationIdle);
            typeof(JobEditor).GetMethod("EditVariablePostData", flags)!.Invoke(previewEditor, [previewEditor, new RoutedEventArgs()]);
            if (postError is not null)
                throw postError;
            if (!Equals(postData.GetValue(selectedVariable), "key=%2b&key=&=blank"))
                throw new Exception("Saving POST fields did not preserve the decoded pairs.");
            Console.WriteLine("PASS: POST fields round-trip legacy encoding, repeated names and empty names.");
            postData.SetValue(selectedVariable, "");
            var browserItem = page.ContextMenu!.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "Show in _browser preview"));
            Window? BrowserWindow() => Application.Current.Windows.OfType<Window>()
                .SingleOrDefault(item => item.Owner == previewEditor && item.Title == "Browser preview");
            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/render-one");
            browserItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, browserItem));
            WaitFor(AwaitPreview(() => browserItem.IsChecked && (BrowserWindow()?.Content as WebBrowser)?.Source?.AbsolutePath == "/render-one"));
            var browser = BrowserWindow()!;
            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/render-two");
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text.Contains("Second", StringComparison.Ordinal)
                && ((WebBrowser)browser.Content).Source?.AbsolutePath == "/render-two"));
            browserItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, browserItem));
            if (browserItem.IsChecked || BrowserWindow() is not null)
                throw new Exception("The browser preview toggle did not close the preview.");
            Console.WriteLine("PASS: the rendered browser preview follows page loads and toggles closed.");

            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/{{previewScope}}");
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text == "original profile value"));
            previewWorkspace.Root!.Element("GlobalVariables")!.ReplaceWith(PreviewGlobals("scope-after", "newName"));
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text == "updated profile value"));
            var variableNames = (IEnumerable<string>)typeof(JobEditor).GetMethod("AvailableVariableNames", flags)!
                .Invoke(previewEditor, [Array.Empty<string>()])!;
            if (!variableNames.Contains("newName") || variableNames.Contains("oldName"))
                throw new Exception("An open job editor offered stale variable names.");
            var globals = previewWorkspace.Root.Element("GlobalVariables")!;
            var alias = new XElement(globals.Elements("item").First());
            alias.Element("key")!.SetElementValue("string", "aliasScope");
            alias.Descendants("TextualContent").Single().Value = "{previewScope}";
            globals.Add(alias);
            source.SetCurrentValue(TextBox.TextProperty, $"http://127.0.0.1:{port}/{{aliasScope}}");
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && page.Text == "updated profile value"));
            globals.Elements("item").First().Descendants("TextualContent").Single().Value = "{aliasScope}";
            ClickLoad();
            WaitFor(AwaitPreview(() => load.IsEnabled && status.Text.Contains("Circular dependency", StringComparison.Ordinal)));
            Console.WriteLine("PASS: open editors use changed profile variables on reload and in variable choices.");
        }
        finally { previewEditor.Close(); }

        var installationJobs = new XElement[3];
        var destinations = new string[installationJobs.Length];
        for (var index = 0; index < installationJobs.Length; index++)
        {
            var entry = new XElement(imported);
            entry.SetAttributeValue("Guid", Guid.NewGuid());
            entry.SetElementValue("Name", $"Install fixture {index}");
            entry.SetElementValue("FixedDownloadUrl", $"http://127.0.0.1:{port}/{(index == 0 ? "available" : "unavailable")}.zip");
            entry.SetElementValue("TargetPath", Path.Combine(folder, $"download-{index}.zip"));
            entry.SetElementValue("PreviousLocation", index == 1 ? package : null);
            if (index == 0)
                entry.SetElementValue("NumberOfRevisions", 2);
            destinations[index] = Path.Combine(folder, $"installed-{index}.zip");
            entry.Element("SetupInstructions")!.Element("SetupInstruction")!.SetElementValue("Target", destinations[index]);
            installationJobs[index] = entry;
            Workspace().Root!.Add(entry);
        }
        Invoke("RefreshJobs", new object?[] { null });
        var installBatch = Array.CreateInstance(row.GetType(), installationJobs.Length);
        for (var index = 0; index < installationJobs.Length; index++)
            installBatch.SetValue(jobs.Items.Cast<object>().Single(item =>
                ReferenceEquals(item.GetType().GetProperty("Xml")!.GetValue(item), installationJobs[index])), index);
        Exception? updateInstallError = null;
        var completedDialog = false;
        var watchInstall = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        var installDeadline = DateTime.UtcNow.AddSeconds(12);
        watchInstall.Tick += (_, _) =>
        {
            if (Application.Current.Windows.Cast<Window>().SingleOrDefault(item => item.Title == "Installing applications") is not { } dialog)
                return;
            var panel = (StackPanel)dialog.Content;
            var close = (Button)panel.Children[3];
            if (!Equals(close.Content, "Close") && DateTime.UtcNow < installDeadline)
                return;
            watchInstall.Stop();
            var status = ((TextBlock)panel.Children[0]).Text;
            var details = ((TextBox)((Expander)panel.Children[2]).Content).Text;
            if (status != "Installed 2 package(s). Missing packages: 1. Failures: 2."
                || !details.Contains("Install fixture 1: Update failed. Installing the previously saved package.", StringComparison.Ordinal)
                || !details.Contains("Install fixture 2: No downloaded setup package is recorded.", StringComparison.Ordinal)
                || ((JobProgressCell)panel.Children[1]).Value != 3)
                updateInstallError = new Exception($"Unexpected update-and-install result: {status}\n{details}");
            completedDialog = true;
            dialog.Close();
            if (!Equals(close.Content, "Close"))
                watchInstall.Start();
        };
        try
        {
            watchInstall.Start();
            WaitFor((Task)Invoke("UpdateRowsAsync", installBatch, false, true, false, true, true, false, false, false)!);
            if (updateInstallError is not null)
                throw updateInstallError;
            if (!completedDialog || File.ReadAllText(destinations[0]) != "fresh fixture"
                || File.ReadAllText(destinations[1]) != "fixture" || File.Exists(destinations[2]))
                throw new Exception("Update and Install did not distinguish fresh, saved and missing packages.");
            Console.WriteLine("PASS: Update and Install shows progress, installs a fresh or saved package, and reports missing packages.");

            var firstInstall = Array.CreateInstance(row.GetType(), 1);
            firstInstall.SetValue(installBatch.GetValue(0), 0);
            var checkedJob = installationJobs[0];
            var fileSize = (string?)checkedJob.Element("LastFileSize");
            var downloaded = (string?)checkedJob.Element("PreviousLocation");
            var lastUpdated = (string?)checkedJob.Element("LastUpdated");
            WaitFor((Task)Invoke("CheckJobsAsync", firstInstall, "No jobs", false, false)!);
            if (!statusLine.Text.Contains("no update 1", StringComparison.Ordinal)
                || (string?)checkedJob.Element("LastUpdated") != lastUpdated)
                throw new Exception("Check changed the installed package's update state.");
            WaitFor((Task)Invoke("UpdateRowsAsync", firstInstall, true, false, false, false, true, false, false, false)!);
            if (fileSize is null || downloaded is null || (string?)checkedJob.Element("LastFileSize") != fileSize
                || (string?)checkedJob.Element("PreviousLocation") != downloaded || File.ReadAllText(downloaded) != "fresh fixture")
                throw new Exception("Check and Force Download lost the package state after Update and Install.");
            var installDate = (string?)checkedJob.Element("LastFileDate");
            var installReopen = Path.Combine(folder, "reopen-install-state.xml");
            Workspace().Save(installReopen);
            var reopenedInstall = XDocument.Load(installReopen).Root!.Elements("ApplicationJob")
                .Single(job => (Guid?)job.Attribute("Guid") == (Guid?)checkedJob.Attribute("Guid"));
            var history = Directory.GetFiles(downloaded + ".ketarin-revisions", "*.revision");
            if (installDate is null || (string?)reopenedInstall.Element("LastFileDate") != installDate
                || (string?)reopenedInstall.Element("PreviousLocation") != downloaded
                || (string?)reopenedInstall.Element("LastUpdated") != (string?)checkedJob.Element("LastUpdated")
                || history.Length != 1 || File.ReadAllText(history[0]) != "fresh fixture")
                throw new Exception("Install package state was not preserved after reopen.");
            Console.WriteLine("PASS: Check, Force Download and Update and Install agree on package state after reopen.");

            var successSteps = checkedJob.Element("SetupInstructions")!;
            var originalSetup = new XElement(successSteps);
            var failedCopy = Path.Combine(folder, "after-failed-install.zip");
            var systemCommand = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            successSteps.ReplaceNodes(new XElement("SetupInstruction", new XAttribute(copyType, "StartProcessInstruction"),
                new XElement("FileName", systemCommand), new XElement("Parameters", "/d /c exit /b 37")),
                new XElement("SetupInstruction", new XAttribute(copyType, "CopyFileInstruction"), new XElement("Target", failedCopy)));
            (string Status, string Details) RunAndReadInstall(Func<Task> run)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                var deadline = DateTime.UtcNow.AddSeconds(12);
                (string Status, string Details) result = ("", "");
                timer.Tick += (_, _) =>
                {
                    if (Application.Current.Windows.Cast<Window>().SingleOrDefault(item => item.Title == "Installing applications") is not { } dialog)
                        return;
                    var panel = (StackPanel)dialog.Content;
                    if (!Equals(((Button)panel.Children[3]).Content, "Close"))
                    {
                        if (DateTime.UtcNow >= deadline)
                            dialog.Close();
                        return;
                    }
                    result = (((TextBlock)panel.Children[0]).Text, ((TextBox)((Expander)panel.Children[2]).Content).Text);
                    dialog.Close();
                    timer.Stop();
                };
                timer.Start();
                try { WaitFor(run()); }
                finally { timer.Stop(); }
                return result;
            }
            try
            {
                var mixed = RunAndReadInstall(() => (Task)Invoke("RunAsync", (Func<CancellationToken, Task<string>>)(token =>
                    (Task<string>)Invoke("InstallRowsAsync", installBatch, token, true)!))!);
                if (mixed.Status != "Installed 1 package(s). Missing packages: 1. Failures: 1."
                    || !mixed.Details.Contains("Process exited with code 37", StringComparison.Ordinal)
                    || (string?)checkedJob.Element("LastFileDate") != installDate)
                    throw new Exception($"Unexpected mixed installer result: {mixed}");
                var failedUpdate = RunAndReadInstall(() => (Task)Invoke("UpdateRowsAsync",
                    firstInstall, true, true, false, true, true, false, false, false)!);
                if (failedUpdate.Status != "Installed 0 package(s). Failures: 1."
                    || !failedUpdate.Details.Contains("Process exited with code 37", StringComparison.Ordinal)
                    || File.Exists(failedCopy) || (string?)checkedJob.Element("PreviousLocation") != downloaded
                    || (string?)checkedJob.Element("LastFileSize") != fileSize
                    || (string?)checkedJob.Element("LastFileDate") is null
                    || (string?)checkedJob.Element("LastUpdated") is null || File.ReadAllText(downloaded) != "fresh fixture")
                    throw new Exception($"Failed setup stopped preserving successful download metadata: {failedUpdate}");
                if (!(bool)Invoke("Save")!)
                    throw new Exception("Could not save metadata after a failed install.");
                var savedAfterFailure = ((XDocument)openBackup.Invoke(null, [path])!).Root!.Elements("ApplicationJob")
                    .Single(job => (string?)job.Attribute("Guid") == (string?)checkedJob.Attribute("Guid"));
                foreach (var field in new[] { "PreviousLocation", "LastFileSize", "LastFileDate", "LastUpdated" })
                    if ((string?)savedAfterFailure.Element(field) != (string?)checkedJob.Element(field))
                        throw new Exception($"Failed setup lost {field} after reopening the profile.");
                Console.WriteLine("PASS: mixed install summaries, setup failure reporting and download metadata after a failed install.");
            }
            finally { successSteps.ReplaceNodes(originalSetup.Nodes()); }

            installationJobs[1].SetElementValue("FixedDownloadUrl", $"http://127.0.0.1:{port}/stall.zip");
            File.Delete(destinations[1]);
            var cancelBatch = Array.CreateInstance(row.GetType(), 1);
            cancelBatch.SetValue(installBatch.GetValue(1), 0);
            var cancelSent = false;
            string? cancelStatus = null;
            var cancelDeadline = DateTime.UtcNow.AddSeconds(10);
            var cancelWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            cancelWatch.Tick += (_, _) =>
            {
                if (Application.Current.Windows.Cast<Window>().SingleOrDefault(item => item.Title == "Installing applications") is not { } dialog)
                    return;
                var panel = (StackPanel)dialog.Content;
                var close = (Button)panel.Children[3];
                if (Equals(close.Content, "Close"))
                {
                    cancelStatus = ((TextBlock)panel.Children[0]).Text;
                    cancelWatch.Stop();
                    dialog.Close();
                }
                else if (!cancelSent && (stalledTransfer.Task.IsCompleted || DateTime.UtcNow >= cancelDeadline))
                {
                    cancelSent = true;
                    close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            cancelWatch.Start();
            try { WaitFor((Task)Invoke("UpdateRowsAsync", cancelBatch, false, true, false, true, true, false, false, false)!); }
            finally { cancelWatch.Stop(); }
            if (!stalledTransfer.Task.IsCompleted || cancelStatus != "Installation canceled." || File.Exists(destinations[1])
                || File.Exists((string?)installationJobs[1].Element("TargetPath")))
                throw new Exception("Canceling during a download did not stop the transfer and skip setup.");
            Console.WriteLine("PASS: canceling Update and Install during a stalled transfer leaves setup unstarted.");
        }
        finally
        {
            watchInstall.Stop();
            stopOrigin.Cancel();
            try { WaitFor(server); }
            catch (OperationCanceledException) { }
        }

        var beforeRename = Path.Combine(folder, "rename-source.bin");
        var afterRename = Path.Combine(folder, "renamed.bin");
        var occupied = Path.Combine(folder, "occupied.bin");
        File.WriteAllText(beforeRename, "package");
        File.WriteAllText(occupied, "keep");
        const string stateSuffix = ".ketarin-state.json";
        File.WriteAllText(beforeRename + stateSuffix, "fixture metadata");
        File.WriteAllText(occupied + stateSuffix, "occupied metadata");
        var renameJob = new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
            new XElement("Name", "Rename fixture"), new XElement("PreviousLocation", beforeRename));
        Workspace().Root!.Add(renameJob);
        Invoke("RefreshJobs", renameJob);
        var renameRow = jobs.SelectedItem ?? throw new Exception("Rename fixture was not selected.");
        var jobMenu = jobs.ContextMenu!;
        void UpdateFileMenu()
        {
            var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), flags, null,
                [jobs, true], null)!;
            jobs.RaiseEvent(opening);
        }
        var openFile = jobMenu.Items.OfType<MenuItem>().Single(item => item.Name == "OpenDownloadedFileAction");
        var fileProperties = jobMenu.Items.OfType<MenuItem>().Single(item => item.Name == "DownloadedPropertiesAction");
        var renameFile = jobMenu.Items.OfType<MenuItem>().Single(item => item.Name == "RenameDownloadedFileAction");
        using (var activeBatch = new CancellationTokenSource())
        {
            var operationField = typeof(MainWindow).GetField("operation", flags)!;
            operationField.SetValue(window, activeBatch);
            try
            {
                UpdateFileMenu();
                if (!openFile.IsEnabled || !fileProperties.IsEnabled || renameFile.IsEnabled)
                    throw new Exception($"A batch should keep read-only file actions available for an idle job. "
                        + $"Open={openFile.IsEnabled}, Properties={fileProperties.IsEnabled}, Rename={renameFile.IsEnabled}, "
                        + $"selected={renameRow.GetType().GetProperty("Name")!.GetValue(renameRow)}.");
                renameRow.GetType().GetMethod("ReportTransfer", flags)!.Invoke(renameRow, [12]);
                UpdateFileMenu();
                if (openFile.IsEnabled || !fileProperties.IsEnabled || renameFile.IsEnabled)
                    throw new Exception("An active transfer should disable Open and Rename while keeping Properties.");
                renameRow.GetType().GetMethod("Report", flags)!.Invoke(renameRow, ["", null]);
            }
            finally { operationField.SetValue(window, null); }
        }
        UpdateFileMenu();
        if (!renameFile.IsEnabled)
            throw new Exception("Rename should be available after the batch.");
        Exception? renameError = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().Single(item => item.Title == "Rename downloaded file");
            try
            {
                var panel = (StackPanel)dialog.Content;
                var fileName = panel.Children.OfType<TextBox>().Single();
                var feedback = panel.Children.OfType<TextBlock>().Single();
                var rename = ((StackPanel)panel.Children[^1]).Children.OfType<Button>().First();
                void Submit(string name)
                {
                    fileName.Text = name;
                    rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, rename));
                }
                if (fileName.Text != "rename-source.bin")
                    throw new Exception("The rename dialog should show the current filename.");
                Submit(@"..\outside.bin");
                if (!dialog.IsVisible || feedback.Text.Length == 0)
                    throw new Exception("The rename dialog must reject paths.");
                Submit("occupied.bin");
                if (!dialog.IsVisible || !feedback.Text.Contains("already in use", StringComparison.Ordinal))
                    throw new Exception("The rename dialog must reject an existing name.");
                if (File.ReadAllText(occupied) != "keep" || File.ReadAllText(occupied + stateSuffix) != "occupied metadata"
                    || File.ReadAllText(beforeRename) != "package" || File.ReadAllText(beforeRename + stateSuffix) != "fixture metadata"
                    || (string?)renameJob.Element("PreviousLocation") != beforeRename)
                    throw new Exception("A rename collision changed the packages, their metadata, or the saved reference.");
                Submit("renamed.bin");
                if (dialog.IsVisible)
                    throw new Exception("The rename dialog did not accept a valid name.");
            }
            catch (Exception error)
            {
                renameError = error;
                dialog.Close();
            }
        });
        Invoke("RenameDownloadedFile", window, new RoutedEventArgs());
        if (renameError is not null)
            throw renameError;
        if (File.Exists(beforeRename) || File.Exists(beforeRename + stateSuffix)
            || File.ReadAllText(afterRename) != "package" || File.ReadAllText(afterRename + stateSuffix) != "fixture metadata"
            || File.ReadAllText(occupied) != "keep")
            throw new Exception("Renaming did not move the package and metadata safely.");
        Invoke("LoadBackup", path);
        if ((string?)Workspace().Root!.Elements("ApplicationJob").Single(job => (string?)job.Element("Name") == "Rename fixture")
            .Element("PreviousLocation") != afterRename)
            throw new Exception("The renamed package location was not saved.");
        Console.WriteLine("PASS: file actions follow transfer state and filename-only rename saves the package and metadata.");

        var prototypeId = Guid.NewGuid();
        var linkedId = Guid.NewGuid();
        var sameNameId = Guid.NewGuid();
        var linkedPackage = Path.Combine(folder, "linked-previous.bin");
        File.WriteAllText(linkedPackage, "previous package");
        string Prototype(string url) => $"""
            <ApplicationJob Guid="{prototypeId}"><Name>Linked <placeholder name="channel" value="Nightly" /></Name>
            <FixedDownloadUrl>{url}</FixedDownloadUrl><TargetPath>template.bin</TargetPath></ApplicationJob>
            """;
        Workspace().Root!.Add(new XElement("ApplicationJob", new XAttribute("Guid", linkedId),
            new XElement("Name", "Linked Nightly"), new XElement("TargetPath", "local.bin"),
            new XElement("PreviousLocation", linkedPackage),
            new XElement("FixedDownloadUrl", "https://example.test/old"),
            new XElement("SourceTemplate", Prototype("https://example.test/old"))));
        Workspace().Root!.Element("InstallLists")!.Add(new XElement("List", new XAttribute("Name", "Linked fixture list"),
            new XElement("Job", linkedId)));
        var sameNameImport = Path.Combine(folder, "linked-same-name.xml");
        new XElement("ApplicationJob", new XAttribute("Guid", sameNameId), new XElement("Name", "Linked Nightly"),
            new XElement("FixedDownloadUrl", "https://example.test/unrelated")).Save(sameNameImport);
        Invoke("SetDirty");
        Invoke("ImportJobFiles", new object[] { new[] { sameNameImport } });
        Invoke("RefreshJobs", new object?[] { null });
        var linkedJobCount = Workspace().Root!.Elements("ApplicationJob").Count();
        XElement LinkedJob() => Workspace().Root!.Elements("ApplicationJob")
            .Single(job => (Guid?)job.Attribute("Guid") == linkedId);
        void ChooseTemplateRefresh(string? choice, Action command)
        {
            var prompted = false;
            window.Dispatcher.BeginInvoke(() =>
            {
                var prompt = Application.Current.Windows.OfType<Window>()
                    .SingleOrDefault(item => item.IsVisible && item.Title == "Refresh template jobs");
                if (prompt is null)
                    return;
                prompted = true;
                if (choice is not null)
                    ((StackPanel)prompt.Content).Children.OfType<WrapPanel>().Single().Children.OfType<Button>()
                        .Single(button => Equals(button.Content, choice))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                    prompt.Close();
            }, DispatcherPriority.ApplicationIdle);
            command();
            if (!prompted)
                throw new Exception("Ketarin did not offer to refresh linked template jobs.");
        }
        var clipboardRevision = Prototype("https://example.test/clipboard");
        ChooseTemplateRefresh(null, () => Invoke("PasteJobText", clipboardRevision));
        if ((string?)LinkedJob().Element("FixedDownloadUrl") != "https://example.test/old")
            throw new Exception("Canceling a pasted template changed the linked job.");
        ChooseTemplateRefresh("Refresh linked jobs", () => Invoke("PasteJobText", clipboardRevision));
        var templateRevision = Path.Combine(folder, "template-revision.xml");
        File.WriteAllText(templateRevision, Prototype("https://example.test/file"));
        ChooseTemplateRefresh("Refresh linked jobs", () => Invoke("ImportJobFiles", new object[] { new[] { templateRevision } }));
        Invoke("LoadBackup", path);
        if ((string?)LinkedJob().Element("FixedDownloadUrl") != "https://example.test/file"
            || (string?)LinkedJob().Element("TargetPath") != "local.bin"
            || (string?)LinkedJob().Element("Name") != "Linked Nightly"
            || (string?)LinkedJob().Element("PreviousLocation") != linkedPackage || !File.Exists(linkedPackage)
            || (Guid?)Workspace().Root!.Element("InstallLists")!.Elements("List")
                .Single(list => (string?)list.Attribute("Name") == "Linked fixture list").Element("Job") != linkedId
            || (string?)Workspace().Root!.Elements("ApplicationJob").Single(job => (Guid?)job.Attribute("Guid") == sameNameId)
                .Element("FixedDownloadUrl") != "https://example.test/unrelated"
            || Workspace().Root!.Elements("ApplicationJob").Count() != linkedJobCount)
            throw new Exception("Template refresh did not update and save only the linked definition.");
        Console.WriteLine("PASS: pasted and file templates offer linked refresh and honor Cancel.");

        var importId = Guid.NewGuid();
        Workspace().Root!.Add(new XElement("ApplicationJob", new XAttribute("Guid", importId),
            new XElement("Name", "Existing import fixture"), new XElement("CanBeShared", false)));
        Workspace().Root!.Element("InstallLists")!.Add(new XElement("List", new XAttribute("Name", "Import fixture list"),
            new XElement("Job", importId)));
        Invoke("SetDirty");
        var beforeImport = Workspace().Root!.Elements("ApplicationJob").Count();
        var firstImport = Path.Combine(folder, "first-import.xml");
        var secondImport = Path.Combine(folder, "second-import.xml");
        File.WriteAllText(firstImport, $"""
            <Jobs><ApplicationJob Guid="{importId:B}"><Name>First revision</Name><CanBeShared>true</CanBeShared></ApplicationJob>
            <ApplicationJob Guid="{Guid.Empty}"><Name>Imported without an ID</Name></ApplicationJob></Jobs>
            """);
        File.WriteAllText(secondImport, $"""
            <ApplicationJob Guid="{importId:D}"><Name>Second revision</Name><CanBeShared>true</CanBeShared></ApplicationJob>
            """);
        Invoke("ImportJobFiles", new object[] { new[] { firstImport, secondImport } });
        Invoke("LoadBackup", path);
        var jobsAfterImport = Workspace().Root!.Elements("ApplicationJob").ToArray();
        var updatedImport = jobsAfterImport.Single(job => (Guid?)job.Attribute("Guid") == importId);
        var addedImport = jobsAfterImport.Single(job => (string?)job.Element("Name") == "Imported without an ID");
        if (jobsAfterImport.Length != beforeImport + 1 || (string?)updatedImport.Element("Name") != "Second revision"
            || (bool?)updatedImport.Element("CanBeShared") != false || (Guid?)addedImport.Attribute("Guid") is not Guid addedId
            || addedId == Guid.Empty || (Guid?)Workspace().Root!.Element("InstallLists")!.Elements("List")
                .Single(list => (string?)list.Attribute("Name") == "Import fixture list").Element("Job") != importId)
            throw new Exception("XML imports must update matching GUIDs without changing sharing ownership or list membership.");
        Console.WriteLine("PASS: file imports update matching GUIDs in order and assign IDs to new jobs.");

        Workspace().Root!.Add(new XElement("ApplicationJob", new XAttribute("Guid", prototypeId),
            new XElement("Name", "Existing job sharing the prototype ID")));
        Invoke("SetDirty");
        File.WriteAllText(templateRevision, $"""
            <ApplicationJob Guid="{prototypeId}"><Name>Template imported as a copy</Name>
            <FixedDownloadUrl>https://example.test/copy</FixedDownloadUrl></ApplicationJob>
            """);
        ChooseTemplateRefresh("Import copies", () => Invoke("ImportJobFiles", new object[] { new[] { templateRevision } }));
        var copiedTemplate = Workspace().Root!.Elements("ApplicationJob")
            .Single(job => (string?)job.Element("Name") == "Template imported as a copy");
        if ((Guid?)copiedTemplate.Attribute("Guid") is not Guid copyId || copyId == prototypeId || copyId == Guid.Empty
            || !Workspace().Root!.Elements("ApplicationJob").Any(job => (Guid?)job.Attribute("Guid") == prototypeId
                && (string?)job.Element("Name") == "Existing job sharing the prototype ID")
            || (string?)LinkedJob().Element("FixedDownloadUrl") != "https://example.test/file")
            throw new Exception("Import copies must assign a new ID, even when a job already uses the prototype ID.");
        Console.WriteLine("PASS: Import copies creates a distinct job for an existing prototype GUID.");

        var ordinaryRevision = Path.Combine(folder, "ordinary-linked-job.xml");
        var plainJob = new XElement(LinkedJob());
        plainJob.SetElementValue("FixedDownloadUrl", "https://example.test/ordinary");
        plainJob.SetElementValue("TargetPath", "ordinary-target.bin");
        plainJob.Save(ordinaryRevision);
        File.WriteAllText(templateRevision, Prototype("https://example.test/ordered").Replace(
            "value=\"Nightly\"", "options=\"Stable\"", StringComparison.Ordinal));
        Invoke("RefreshJobs", LinkedJob());
        Invoke("EditJob", window, new RoutedEventArgs());
        var staleEditor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.IsVisible);
        try
        {
            ((TextBox)staleEditor.FindName("JobName")).Text = "Stale draft";
            ChooseTemplateRefresh("Refresh linked jobs",
                () => Invoke("ImportJobFiles", new object[] { new[] { ordinaryRevision, templateRevision } }));
            if ((string?)LinkedJob().Element("FixedDownloadUrl") != "https://example.test/ordered"
                || (string?)LinkedJob().Element("TargetPath") != "ordinary-target.bin"
                || (string?)LinkedJob().Element("Name") != "Linked Nightly")
                throw new Exception("The later template must see the staged XML update and reuse a saved choice.");
            ((Button)staleEditor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)staleEditor.FindName("ApplyFeedback")).Text.Contains("replaced", StringComparison.Ordinal)
                || !staleEditor.IsVisible || (string?)LinkedJob().Element("Name") == "Stale draft")
                throw new Exception("An open editor must protect an imported replacement from a stale draft.");
        }
        finally { staleEditor.Close(); }

        File.WriteAllText(templateRevision, Prototype("https://example.test/reverse"));
        ChooseTemplateRefresh("Refresh linked jobs",
            () => Invoke("ImportJobFiles", new object[] { new[] { templateRevision, ordinaryRevision } }));
        if ((string?)LinkedJob().Element("FixedDownloadUrl") != "https://example.test/ordinary")
            throw new Exception("An ordinary XML update after a template refresh must win.");
        var beforeCanceledImport = new XElement(Workspace().Root!);
        plainJob.SetElementValue("FixedDownloadUrl", "https://example.test/never-committed");
        plainJob.Save(ordinaryRevision);
        ChooseTemplateRefresh(null, () => Invoke("ImportJobFiles", new object[] { new[] { ordinaryRevision, templateRevision } }));
        if (!XNode.DeepEquals(beforeCanceledImport, Workspace().Root))
            throw new Exception("Cancel must discard earlier staged XML edits.");
        File.WriteAllText(templateRevision, Prototype("https://example.test/reverse").Replace(
            "</Name>", " <placeholder name=\"required\" value=\"default\" /></Name>", StringComparison.Ordinal));
        try
        {
            ChooseTemplateRefresh("Refresh linked jobs",
                () => Invoke("ImportJobFilesCore", new object[] { new[] { ordinaryRevision, templateRevision } }));
            throw new Exception("Refresh should reject newly introduced placeholders.");
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
        if (!XNode.DeepEquals(beforeCanceledImport, Workspace().Root))
            throw new Exception("A failed refresh must discard earlier staged XML edits.");
        Invoke("LoadBackup", path);
        if (!XNode.DeepEquals(beforeCanceledImport, Workspace().Root))
            throw new Exception("A canceled or failed import changed the saved profile.");
        Console.WriteLine("PASS: mixed imports follow file order, rollback on cancel or error, and protect stale editors.");

        var malformed = Path.Combine(folder, "malformed-import.xml");
        File.WriteAllText(malformed, "<Jobs><ApplicationJob>");
        try
        {
            Invoke("ImportJobFilesCore", new object[] { new[] { ordinaryRevision, malformed } });
            throw new Exception("Malformed XML should fail the mixed import.");
        }
        catch (TargetInvocationException error) when (error.InnerException is System.Xml.XmlException) { }
        if (!XNode.DeepEquals(beforeCanceledImport, Workspace().Root))
            throw new Exception("Malformed XML leaked an earlier staged change.");

        var templateType = typeof(MainWindow).Assembly.GetReferencedAssemblies().Single(assembly => assembly.Name == "Ketarin.Core");
        var canRefresh = Assembly.Load(templateType).GetType("JobTemplate")!.GetMethod("CanRefresh", BindingFlags.Static | BindingFlags.NonPublic)!;
        var optionsOnly = XDocument.Parse((string)LinkedJob().Element("SourceTemplate")!);
        optionsOnly.Descendants("placeholder").First().SetAttributeValue("options", "Current|Other");
        if (Equals(canRefresh.Invoke(null, [LinkedJob(), optionsOnly]), true))
            throw new Exception("A change limited to placeholder options should not trigger a linked refresh.");

        var legacyId = Guid.NewGuid();
        var legacyPrototypeId = Guid.NewGuid();
        var legacyTemplate = $"""
            <Jobs><ApplicationJob Guid="{legacyPrototypeId}"><Name>Legacy <placeholder name="channel" value="Older"/></Name>
            <FixedDownloadUrl>https://example.test/old</FixedDownloadUrl></ApplicationJob></Jobs>
            """;
        var legacyExport = Path.Combine(folder, "legacy-linked-export.xml");
        var legacyUpdate = Path.Combine(folder, "legacy-linked-update.xml");
        new XElement("Jobs", new XElement("ApplicationJob", new XAttribute("Guid", legacyId), new XElement("Name", "Legacy Older"),
            new XElement("TargetPath", "legacy-saved.bin"), new XElement("SourceTemplate", new XCData(legacyTemplate)))).Save(legacyExport);
        File.WriteAllText(legacyUpdate, legacyTemplate.Replace("value=\"Older\"", "options=\"Current\"", StringComparison.Ordinal)
            .Replace("/old", "/new", StringComparison.Ordinal));
        Invoke("ImportJobFilesCore", new object[] { new[] { legacyExport } });
        Invoke("LoadBackup", path);
        ChooseTemplateRefresh("Refresh linked jobs", () => Invoke("ImportJobFilesCore", new object[] { new[] { legacyUpdate } }));
        Invoke("LoadBackup", path);
        var legacyJob = Workspace().Root!.Elements("ApplicationJob").Single(job => (Guid?)job.Attribute("Guid") == legacyId);
        if ((string?)legacyJob.Element("Name") != "Legacy Older" || (string?)legacyJob.Element("TargetPath") != "legacy-saved.bin"
            || (string?)legacyJob.Element("FixedDownloadUrl") != "https://example.test/new"
            || (string?)XDocument.Parse((string)legacyJob.Element("SourceTemplate")!).Descendants("placeholder").Single().Attribute("value") != "Older")
            throw new Exception("The legacy CDATA template's saved choice did not survive refresh and reopen.");
        beforeCanceledImport = new XElement(Workspace().Root!);

        var oldPackage = Path.Combine(folder, "import-old-package.bin");
        var newPackage = Path.Combine(folder, "import-new-package.bin");
        File.WriteAllText(oldPackage, "saved package");
        var oldHistory = Directory.CreateDirectory(oldPackage + ".ketarin-revisions");
        var revision = Path.Combine(oldHistory.FullName, "archive.bin");
        File.WriteAllText(revision, "previous revision");
        plainJob.SetElementValue("PreviousLocation", oldPackage);
        plainJob.SetElementValue("TargetPath", newPackage);
        plainJob.SetElementValue("NumberOfRevisions", 3);
        plainJob.Save(ordinaryRevision);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Invoke("ImportJobFilesCore", new object[] { new[] { ordinaryRevision } });
            if ((string?)LinkedJob().Element("TargetPath") != newPackage
                || !((TextBlock)window.FindName("Status")).Text.Contains("changes are pending", StringComparison.Ordinal))
                throw new Exception("A failed import autosave should preserve the draft and report the write failure.");
        }
        var readerWindow = new MainWindow();
        try
        {
            typeof(MainWindow).GetMethod("LoadBackup", flags)!.Invoke(readerWindow, [path]);
            var saved = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(readerWindow)!;
            if (!XNode.DeepEquals(beforeCanceledImport, saved.Root))
                throw new Exception("The failed import autosave changed the on-disk profile.");
        }
        finally { readerWindow.Close(); }
        Invoke("AutoSaveDatabase");
        Invoke("LoadBackup", path);
        if ((string?)LinkedJob().Element("TargetPath") != newPackage || (string?)LinkedJob().Element("PreviousLocation") != oldPackage
            || (int?)LinkedJob().Element("NumberOfRevisions") != 3 || File.Exists(newPackage)
            || File.ReadAllText(oldPackage) != "saved package" || File.ReadAllText(revision) != "previous revision")
            throw new Exception("The retried import must preserve the imported saved package reference and existing revisions.");

        Invoke("RefreshJobs", LinkedJob());
        Invoke("EditJob", window, new RoutedEventArgs());
        var currentEditor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.IsVisible);
        try
        {
            ((TextBox)currentEditor.FindName("JobName")).Text = "Draft survives unrelated import";
            var sibling = Path.Combine(folder, "unrelated-import.xml");
            File.WriteAllText(sibling, "<ApplicationJob><Name>Unrelated import</Name></ApplicationJob>");
            Invoke("ImportJobFilesCore", new object[] { new[] { sibling } });
            ((Button)currentEditor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Invoke("LoadBackup", path);
            if ((string?)LinkedJob().Element("Name") != "Draft survives unrelated import"
                || !Workspace().Root!.Elements("ApplicationJob").Any(job => (string?)job.Element("Name") == "Unrelated import"))
                throw new Exception("Saving an unrelated open draft failed after import.");
        }
        finally { if (currentEditor.IsVisible) currentEditor.Close(); }

        var targetSuggestions = typeof(JobEditor).GetMethod("FindTargetSuggestionsAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var context = new XElement("ApplicationJob", new XElement("Variables", XElement.Parse($"""
            <item><key><string>destinationFolder</string></key><value><UrlVariable>
              <VariableType>Textual</VariableType><TextualContent>{System.Security.SecurityElement.Escape(folder)}</TextualContent>
            </UrlVariable></value></item>
            """)));
        Task<string[]> Suggestions(string prefix, bool folders) => (Task<string[]>)targetSuggestions.Invoke(null, [prefix, folders, context])!;
        const string variableTarget = "{destinationFolder}\\import-old-package.bin";
        var folderSuggestions = Suggestions("{destinationFolder}\\import-old-package.b", true).GetAwaiter().GetResult();
        if (!Suggestions("\"" + folder + "\\import-old-package.b", false).GetAwaiter().GetResult().Contains(oldPackage)
            || !Suggestions("{destinationFolder}\\import-old-package.b", false).GetAwaiter().GetResult().Contains(variableTarget)
            || folderSuggestions.Contains(variableTarget) || !folderSuggestions.Contains(variableTarget + ".ketarin-revisions"))
            throw new Exception("Destination autocomplete should support quoted paths, cached variables and folder-only choices.");
        Console.WriteLine("PASS: mixed-import failure and retry, saved package history, unrelated drafts and destination autocomplete.");

        using (var dashboardOrigin = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        using (var secondProxy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        using (var dashboardDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            dashboardOrigin.Start();
            secondProxy.Start();
            var dashboardPort = ((System.Net.IPEndPoint)dashboardOrigin.LocalEndpoint).Port;
            var secondPort = ((System.Net.IPEndPoint)secondProxy.LocalEndpoint).Port;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var deadline = dashboardDeadline.Token;
            async Task AnswerDashboardRequest(System.Net.Sockets.TcpListener listener, string channel)
            {
                using var connection = await listener.AcceptTcpClientAsync(deadline);
                await using var stream = connection.GetStream();
                using var request = new StreamReader(stream, leaveOpen: true);
                var line = await request.ReadLineAsync(deadline);
                while (await request.ReadLineAsync(deadline) is { Length: > 0 }) { }
                if (line != $"GET http://ketarin-fixture.invalid/{channel}.bin HTTP/1.1")
                    throw new Exception($"Wrong profile URL on proxy for {channel}: {line}");
                if (channel == "first")
                {
                    firstEntered.TrySetResult();
                    try { await request.ReadLineAsync(deadline); }
                    catch (IOException error) when (error.InnerException is System.Net.Sockets.SocketException) { }
                }
                else
                {
                    secondEntered.TrySetResult();
                    await releaseSecond.Task.WaitAsync(deadline);
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\npackage"u8.ToArray(), deadline);
                }
            }
            var originWorkers = Task.WhenAll(AnswerDashboardRequest(dashboardOrigin, "first"), AnswerDashboardRequest(secondProxy, "second"));
            var profileType = typeof(MainWindow).GetNestedType("Profile", BindingFlags.NonPublic)!;
            var proxyType = typeof(MainWindow).Assembly.GetType("Ketarin.Desktop.ProxyPreferences")!;
            var proxySettings = (System.Collections.IDictionary)preferences.GetType().GetProperty("ProfileProxies")!.GetValue(preferences)!;
            (Button Button, object Profile, string Output) DashboardFixture(string name, int port)
            {
                var profilePath = Path.Combine(folder, name + "-dashboard.xml");
                var output = Path.Combine(folder, name + "-package.bin");
                new XDocument(new XElement("Jobs", new XAttribute(XName.Get("overrideGlobalSettings", "urn:ketarin:rewrite"), true),
                    new XElement("GlobalVariables", new XElement("item", new XElement("key", new XElement("string", "channel")),
                        new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                            new XElement("TextualContent", name))))), new XElement("ApplicationJob", new XElement("Name", name),
                    new XElement("FixedDownloadUrl", "http://ketarin-fixture.invalid/{channel}.bin"),
                    new XElement("TargetPath", output)))).Save(profilePath);
                proxySettings[profilePath] = Activator.CreateInstance(proxyType, $"http://127.0.0.1:{port}", "", "");
                var profile = Activator.CreateInstance(profileType, flags, null, [profilePath, null], null)!;
                return (new Button { Tag = profile }, profile, output);
            }
            var first = DashboardFixture("first", dashboardPort);
            var second = DashboardFixture("second", secondPort);
            var runFirst = (Task)Invoke("RunDashboardProfileAsync", first.Button, false)!;
            var runSecond = (Task)Invoke("RunDashboardProfileAsync", second.Button, false)!;
            try
            {
                WaitFor(Task.WhenAll(firstEntered.Task, secondEntered.Task).WaitAsync(deadline));
                WaitFor((Task)Invoke("RunDashboardProfileAsync", first.Button, false)!);
                WaitFor(runFirst.WaitAsync(deadline));
                if (runSecond.IsCompleted || !Equals(profileType.GetProperty("IsRunning")!.GetValue(second.Profile), true)
                    || File.Exists(first.Output))
                    throw new Exception("Canceling one dashboard profile interrupted a different profile.");
                releaseSecond.TrySetResult();
                WaitFor(Task.WhenAll(runSecond, originWorkers).WaitAsync(deadline));
                if (File.ReadAllText(second.Output) != "package" || !Equals(profileType.GetProperty("Completed")!.GetValue(second.Profile), 1))
                    throw new Exception("The uncanceled dashboard profile lost its download or completed count.");
                Console.WriteLine("PASS: concurrent dashboard profiles use separate proxies and variables, and cancel independently.");
            }
            finally
            {
                Invoke("CancelAllProfileOperations");
                releaseSecond.TrySetResult();
                dashboardDeadline.Cancel();
            }
        }

        var sortingProfile = Path.Combine(folder, "sort-fixture.xml");
        File.WriteAllText(sortingProfile, """
            <Jobs>
              <ApplicationJob><Name>Zebra</Name><Category>Tools</Category><LastUpdated>2025-06-03T08:00:00</LastUpdated></ApplicationJob>
              <ApplicationJob><Name>Bravo</Name><Category>Apps</Category><LastUpdated>2025-06-02T08:00:00</LastUpdated></ApplicationJob>
              <ApplicationJob><Name>Alpha</Name><Category>Tools</Category><LastUpdated>2025-06-03T08:00:00</LastUpdated></ApplicationJob>
            </Jobs>
            """);
        var sortingWindow = new MainWindow();
        try
        {
            object? SortAction(string method, params object?[] args) =>
                typeof(MainWindow).GetMethod(method, flags)!.Invoke(sortingWindow, args);
            SortAction("LoadBackup", sortingProfile);
            sortingWindow.Show();
            var sortGrid = (DataGrid)sortingWindow.FindName("Jobs");
            var groupJobs = (MenuItem)sortingWindow.FindName("GroupJobs");
            void SetGrouping(bool grouped)
            {
                groupJobs.IsChecked = grouped;
                groupJobs.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, groupJobs));
            }
            void SortDescending(string header)
            {
                var column = sortGrid.Columns.Single(item => Equals(item.Header, header));
                for (var click = 0; click < 2 && column.SortDirection != System.ComponentModel.ListSortDirection.Descending; click++)
                    SortAction("SortJobs", sortGrid, new DataGridSortingEventArgs(column));
                if (column.SortDirection != System.ComponentModel.ListSortDirection.Descending)
                    throw new Exception($"Could not sort {header} descending.");
            }
            string[] Names(IEnumerable<object> rows) => rows
                .Select(item => (string)item.GetType().GetProperty("Name")!.GetValue(item)!).ToArray();
            SetGrouping(false);
            SortDescending("Category");
            if (!Names(sortGrid.Items.Cast<object>()).SequenceEqual(["Alpha", "Zebra", "Bravo"]))
                throw new Exception("Ungrouped descending sort must use ascending names for tied categories.");
            SetGrouping(true);
            SortDescending("Last updated");
            if (!Names(sortGrid.Items.Cast<object>()).SequenceEqual(["Zebra", "Alpha", "Bravo"]))
                throw new Exception("Grouped dates should sort by day, with names following the group sort direction.");
            foreach (var item in sortGrid.Items.Cast<object>().Reverse())
                sortGrid.SelectedItems.Add(item);
            if (!Names(((Array)SortAction("SelectedJobsInSortOrder")!).Cast<object>()).SequenceEqual(["Zebra", "Alpha", "Bravo"])
                || !Names(((Array)SortAction("JobsInSortOrder")!).Cast<object>()).SequenceEqual(["Zebra", "Alpha", "Bravo"]))
                throw new Exception("Job batches must follow the displayed sort order.");
        }
        finally { sortingWindow.Close(); }
        Console.WriteLine("PASS: grouped and ungrouped sort tie-breaking and batch order match the job list.");

        VerifyProfileSettings(window, folder, flags);
        VerifyPathRemap(window, folder, flags);
        VerifyEditsDuringBatch(window, folder, flags);
        VerifyRestoredDesktopState(window, folder, flags);
        VerifySavedProfileContracts(window, folder, flags);
        VerifyCanceledReplacementAndLink(window, folder, flags);

        var trayOption = (MenuItem)window.FindName("MinimizeToTray");
        trayOption.IsChecked = true;
        trayOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, trayOption));
        bool ReadTrayPreference()
        {
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "desktop.json")));
            return saved.RootElement.GetProperty("MinimizeToTray").GetBoolean();
        }
        if (!ReadTrayPreference())
            throw new Exception("The tray option was not saved in the test desktop preferences.");
        window.WindowState = WindowState.Maximized;
        window.WindowState = WindowState.Minimized;
        var trayIcon = typeof(MainWindow).GetField("trayIcon", flags)!.GetValue(window)
            ?? throw new Exception("Minimize did not create a tray icon.");
        var trayType = trayIcon.GetType();
        var visible = trayType.GetProperty("Visible")!;
        if (window.IsVisible || !Equals(visible.GetValue(trayIcon), true))
            throw new Exception("Minimize did not hide the window and request a tray icon.");
        var menu = trayType.GetProperty("ContextMenuStrip")!.GetValue(trayIcon)!;
        var menuItems = (System.Collections.IList)menu.GetType().GetProperty("Items")!.GetValue(menu)!;
        var show = menuItems[0]!;
        show.GetType().GetMethod("PerformClick")!.Invoke(show, null);
        window.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
        if (!window.IsVisible || window.WindowState != WindowState.Maximized || !Equals(visible.GetValue(trayIcon), true))
            throw new Exception("The tray Show action did not restore the maximized window and keep its icon.");
        Invoke("ToggleWindowFromTray");
        if (window.IsVisible || window.WindowState != WindowState.Minimized)
            throw new Exception("The tray toggle did not minimize the restored window.");
        Invoke("ToggleWindowFromTray");
        if (!window.IsVisible || window.WindowState != WindowState.Maximized)
            throw new Exception("The tray toggle did not restore the maximized window.");
        trayOption.IsChecked = false;
        trayOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, trayOption));
        if (ReadTrayPreference() || !Equals(visible.GetValue(trayIcon), false))
            throw new Exception("Disabling minimize to tray did not save the setting and remove the icon.");
        window.Close();
        Console.WriteLine("PASS: tray preference is isolated, and the persistent icon restores and minimizes the window.");
    }

    private static void VerifyProfileSettings(MainWindow owner, string folder, BindingFlags flags)
    {
        var profile = Path.Combine(folder, "settings-profile.db");
        var core = Assembly.Load("Ketarin.Core");
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var storage = core.GetType("BackupFile")!;
        var overrideName = XName.Get("overrideGlobalSettings", "urn:ketarin:rewrite");
        XElement DownloadSettings(int retryCount) => new("DownloadSettings", new XElement("RetryCount", retryCount));
        var persisted = new XDocument(new XElement("Jobs", new XAttribute(overrideName, true), DownloadSettings(7)));
        storage.GetMethod("Save", api)!.Invoke(null, [persisted, profile, null]);
        var window = new MainWindow { Owner = owner };
        object? Action(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        try
        {
            var preferences = typeof(MainWindow).GetField("preferences", flags)!.GetValue(window)!;
            preferences.GetType().GetProperty("GlobalWorkspaceSettings")!.SetValue(preferences,
                new XElement("WorkspaceSettings", DownloadSettings(2)).ToString());
            Action("LoadBackup", profile);
            window.Show();
            void SetOverride(bool value)
            {
                window.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.Cast<Window>().Single(item => (item.Title == "Global settings" || item.Title.StartsWith("Profile settings - ")));
                    var panel = (Panel)dialog.Content;
                    var tabs = panel.Children.OfType<TabControl>().Single();
                    var connection = (StackPanel)((ScrollViewer)tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Connection")).Content).Content;
                    var row = connection.Children.OfType<DockPanel>().Single(item => item.Children.OfType<CheckBox>().Any(c => System.Windows.Automation.AutomationProperties.GetName(c) == "RetryCount use global"));
                    row.Children.OfType<CheckBox>().Single().IsChecked = !value;
                    if (value) row.Children.OfType<TextBox>().Single().Text = "7";
                    var buttons = panel.Children.OfType<Panel>().SelectMany(item => item.Children.OfType<Button>());
                    buttons.Single(item => Equals(item.Content, "OK")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.ApplicationIdle);
                Action("OpenSettings", false);
            }
            var workspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
            int EffectiveRetries() => (int)((XElement)core.GetType("WorkspaceDefaults")!.GetMethod("Section", api)!
                .Invoke(null, [workspace.Root, "DownloadSettings"])!).Element("RetryCount")!;
            SetOverride(false);
            if (EffectiveRetries() != 2 || workspace.Root!.Element("DownloadSettings")?.Element("RetryCount") is not null)
                throw new Exception("Inheritance did not apply and clear the local field override.");
            SetOverride(true);
            if (EffectiveRetries() != 7)
                throw new Exception("The explicit retry override did not take effect.");
            var reopened = (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!;
            if ((int?)reopened.Root!.Element("DownloadSettings")?.Element("RetryCount") != 7
                || (bool?)reopened.Root.Attribute(XName.Get("individualSettings", "urn:ketarin:rewrite")) != true)
                throw new Exception("The reenabled customization was not persisted.");
            if (Environment.GetEnvironmentVariable("KETARIN_TEST_SETTINGS_INHERITANCE") == "1")
            {
                Console.WriteLine("PASS: profile settings dialog applies individual inheritance and persists override changes.");
                return;
            }

            var desktopView = (XElement)Action("CapturePortableDesktopView")!;
            desktopView.SetAttributeValue("Theme", "Dark");
            desktopView.SetAttributeValue("SortColumn", "BuiltIn:Category");
            desktopView.SetAttributeValue("SortDescending", true);
            desktopView.SetAttributeValue("ShowLog", true);
            desktopView.SetAttributeValue("AutoScrollJobs", true);
            desktopView.Element("Hotkeys")!.ReplaceNodes(new XElement("Hotkey", new XAttribute("Action", "Edit"), "Ctrl+F8"));
            var applicationColumn = desktopView.Element("ColumnLayout")!.Elements("Column").Single(column =>
                (string?)column.Attribute("Key") == "BuiltIn:Application");
            applicationColumn.SetAttributeValue("Width", 271);
            applicationColumn.SetAttributeValue("Unit", "Pixel");
            applicationColumn.SetAttributeValue("Index", 1);
            desktopView.Element("ColumnLayout")!.Elements("Column").Single(column =>
                (string?)column.Attribute("Key") == "BuiltIn:StatusIcon").SetAttributeValue("Index", 2);
            desktopView.Element("ColumnLayout")!.Elements("Column").Single(column =>
                (string?)column.Attribute("Key") == "BuiltIn:Version").SetAttributeValue("Index", 0);

            var portable = core.GetType("WorkspaceSettingsFile")!;
            var import = portable.GetMethod("Import", api, null,
                [typeof(XDocument), typeof(string), typeof(XElement).MakeByRefType()], null)!;
            var export = portable.GetMethod("Export", api)!;
            XElement Entry(string name, string content) => new("item", new XElement("key", new XElement("string", name)),
                new XElement("value", new XElement("UrlVariable", new XElement("VariableType", "Textual"),
                    new XElement("TextualContent", content))));
            var shared = core.GetType("SharedVariables")!;
            shared.GetMethod("Save", api)!.Invoke(null, [new XElement("GlobalVariables", Entry("replace", "old"), Entry("keep", "retained"))]);
            var settingsPath = Path.Combine(folder, "portable-settings.xml");
            export.Invoke(null, [workspace, settingsPath,
                new XElement("GlobalVariables", Entry("replace", "new"), Entry("added", "new")), desktopView]);
            var exportedSettings = XDocument.Load(settingsPath);
            if (exportedSettings.Root!.Attribute(overrideName) is not null
                || exportedSettings.Descendants().Any(element => element.Name.LocalName is "ProfileProxies" or "HttpProxy"
                    or "Placement" or "ProfilePaths" or "HookWorkspaces")
                || exportedSettings.ToString().Contains(profile, StringComparison.Ordinal))
                throw new Exception("Portable settings exported machine-local profile state.");

            var destination = new XDocument(new XElement("Jobs", DownloadSettings(4)));
            var malformedPath = Path.Combine(folder, "malformed-settings.xml");
            var before = new XDocument(destination);
            var sharedPath = Environment.GetEnvironmentVariable("KETARIN_SHARED_VARIABLES")!;
            var globalsBefore = File.ReadAllBytes(sharedPath);
            File.WriteAllText(malformedPath, exportedSettings.ToString()[..^5]);
            try
            {
                import.Invoke(null, [destination, malformedPath, null]);
                throw new Exception("Malformed settings were imported.");
            }
            catch (TargetInvocationException error) when (error.InnerException is System.Xml.XmlException) { }
            if (!XNode.DeepEquals(before, destination) || !globalsBefore.SequenceEqual(File.ReadAllBytes(sharedPath)))
                throw new Exception("A malformed settings file changed profile settings or shared globals.");

            object?[] importArgs = [destination, settingsPath, null];
            import.Invoke(null, importArgs);
            Action("ApplyPortableDesktopView", importArgs[2]);
            var appliedView = (XElement)Action("CapturePortableDesktopView")!;
            foreach (var attribute in new[] { "Theme", "SortColumn", "SortDescending", "ShowLog", "AutoScrollJobs" })
                if ((string?)appliedView.Attribute(attribute) != (string?)desktopView.Attribute(attribute))
                    throw new Exception($"Portable desktop import failed to restore {attribute}.");
            var appliedApplication = appliedView.Element("ColumnLayout")!.Elements("Column").Single(column =>
                (string?)column.Attribute("Key") == "BuiltIn:Application");
            if ((double?)appliedApplication.Attribute("Width") != 271 || (int?)appliedApplication.Attribute("Index") != 1
                || appliedView.Element("Hotkeys")!.Elements("Hotkey").Single().Value != "Ctrl+F8")
                throw new Exception("Portable desktop import lost column layout or hotkeys.");
            var merged = XElement.Load(sharedPath).Elements("item").ToDictionary(
                item => item.Element("key")!.Value, item => item.Element("value")!.Value);
            if ((int?)destination.Root!.Element("DownloadSettings")?.Element("RetryCount") != 7
                || merged.Count != 3 || merged["replace"] != "Textualnew" || merged["added"] != "Textualnew"
                || merged["keep"] != "Textualretained")
                throw new Exception("Portable settings did not merge shared globals or restore profile settings.");

            var defaults = core.GetType("WorkspaceDefaults")!;
            var attach = defaults.GetMethod("Attach", api)!;
            var section = defaults.GetMethod("Section", api)!;
            var open = storage.GetMethod("Open", api)!;
            var save = storage.GetMethod("Save", api)!;
            var resolver = core.GetType("CustomColumnValues")!.GetMethod("ResolveAsync", api)!;
            var snapshot = core.GetType("Ketarin.ApplicationJob")!.GetMethod("Snapshot", api)!;
            var applyScript = shared.GetMethod("ApplyScriptChanges", api)!;
            var inheritedPath = Path.Combine(folder, "inherited-settings.db");
            var customPath = Path.Combine(folder, "custom-settings.db");
            XDocument ScopeProfile(bool customized, string label) => new(new XElement("Jobs",
                new XAttribute(overrideName, customized), DownloadSettings(7),
                new XElement("GlobalVariables", Entry("scope", "saved-profile")),
                new XElement("ApplicationJob", new XElement("Name", label))));
            save.Invoke(null, [ScopeProfile(false, "Inherited"), inheritedPath, null]);
            save.Invoke(null, [ScopeProfile(true, "Customized"), customPath, null]);
            var globalSettings = new XElement("WorkspaceSettings", DownloadSettings(2));
            XDocument Reopen(string name)
            {
                var result = (XDocument)open.Invoke(null, [name])!;
                attach.Invoke(null, [result, globalSettings]);
                return result;
            }
            int RetryCount(XDocument scope) => (int)((XElement)section.Invoke(null, [scope.Root, "DownloadSettings"])!).Element("RetryCount")!;
            string Column(XDocument scope, string expression)
            {
                var result = (Task<string[]>)resolver.Invoke(null, [scope.Root!.Element("ApplicationJob"),
                    new[] { new XElement("Column", new XAttribute("Name", "Scope"), expression) },
                    CancellationToken.None, (Action<string>)(_ => { }), false])!;
                return result.GetAwaiter().GetResult().Single();
            }
            shared.GetMethod("Save", api)!.Invoke(null, [new XElement("GlobalVariables", Entry("scope", "shared"))]);
            var inherited = Reopen(inheritedPath);
            var custom = Reopen(customPath);
            globalSettings.Element("DownloadSettings")!.ReplaceWith(DownloadSettings(4));
            if (RetryCount(inherited) != 4 || RetryCount(custom) != 7 || Column(inherited, "{scope}") != "shared")
                throw new Exception("A global settings change did not reach only the inheriting profile.");
            var scopedJob = custom.Root!.Element("ApplicationJob")!;
            scopedJob.Add(new XElement("Variables", Entry("scope", "job")));
            if (Column(custom, "{scope}") != "job")
                throw new Exception("A job variable did not take priority.");
            scopedJob.Element("Variables")!.Remove();
            if (Column(custom, "{scope}") != "saved-profile")
                throw new Exception("An enabled profile variable did not override the shared global.");

            var beforeScript = ((XElement)snapshot.Invoke(null, [scopedJob, false])!).Element("GlobalVariables")!;
            applyScript.Invoke(null, [custom, beforeScript, new XElement("GlobalVariables", Entry("scope", "profile-hook")), null]);
            if (Column(custom, "{scope}") != "profile-hook" || Column(Reopen(inheritedPath), "{scope}") != "shared")
                throw new Exception("Saving a profile override from a hook changed the shared value or failed to update the profile.");
            var afterScript = ((XElement)snapshot.Invoke(null, [scopedJob, false])!).Element("GlobalVariables")!;
            applyScript.Invoke(null, [custom, afterScript, new XElement("GlobalVariables"), null]);
            if (Column(custom, "{scope}") != "shared")
                throw new Exception("Removing a profile override did not reveal the shared value.");
            save.Invoke(null, [custom, customPath, null]);

            shared.GetMethod("Save", api)!.Invoke(null, [new XElement("GlobalVariables", Entry("renamed", "current"))]);
            foreach (var name in new[] { inheritedPath, customPath })
            {
                var scope = Reopen(name);
                var editor = (JobEditor)Activator.CreateInstance(typeof(JobEditor), flags, null,
                    [scope.Root!.Element("ApplicationJob"), false, null], null)!;
                try
                {
                    var previewJob = (XElement)typeof(JobEditor).GetMethod("CreatePreviewJob", flags)!
                        .Invoke(editor, [new XElement(scope.Root!.Element("ApplicationJob")!)])!;
                    var preview = previewJob.Parent!.Element("GlobalVariables")!;
                    var value = Column(scope, "{renamed}");
                    var previewName = (string?)preview.Elements("item").Single().Element("key")?.Element("string");
                    if (value != "current" || previewName != "renamed")
                        throw new Exception($"Reopened {Path.GetFileName(name)} with custom column '{value}' and preview variable '{previewName}'.");
                }
                finally { editor.Close(); }
            }

            var mappings = core.GetType("DriveMappings")!;
            var prepare = mappings.GetMethod("Prepare", api)!;
            var replace = mappings.GetMethod("Replace", api)!;
            var pairs = new (string, string)[] { (@"D:\", @"E:\"), (@"D:\Apps", @"F:\Selected"),
                (@"F:\Selected", @"G:\Other") };
            var prepared = prepare.Invoke(null, [pairs]);
            string Map(string path) => (string)replace.Invoke(null, [path, prepared])!;
            if (Map(@"d:\Apps\tool.exe") != @"F:\Selected\tool.exe"
                || Map(@"D:\AppsBackup\tool.exe") != @"E:\AppsBackup\tool.exe"
                || Map(@"F:\Selected\tool.exe") != @"G:\Other\tool.exe")
                throw new Exception("Remapping did not honor path boundaries, the most specific rule, or one-pass application.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: profile override restoration, portable settings round-trip and validation, and one-pass path mapping.");
    }

    private static void VerifyPathRemap(MainWindow owner, string folder, BindingFlags flags)
    {
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        var open = storage.GetMethod("Open", api)!;
        var profile = Path.Combine(folder, "path-remap.db");
        var source = Path.Combine(folder, "Apps");
        var target = Path.Combine(folder, "Moved");
        var originalTarget = Path.Combine(source, "new.bin");
        var originalPackage = Path.Combine(source, "saved.bin");
        var remappedTarget = Path.Combine(target, "new.bin");
        var remappedPackage = Path.Combine(target, "saved.bin");
        var similarPath = Path.Combine(folder, "AppsBackup", "other.bin");
        var setup = new XElement("SetupInstructions", new XElement("SetupInstruction",
            new XAttribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"), "CopyFileInstruction"),
            new XElement("Source", originalPackage), new XElement("Target", originalTarget)));
        var initial = new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
            new XElement("Name", "Mapped job"), new XElement("TargetPath", originalTarget),
            new XElement("PreviousLocation", originalPackage), new XElement("ExecuteCommand", $"echo {originalPackage}"),
            new XElement(setup)), new XElement("ApplicationJob", new XElement("Name", "Similar prefix"),
            new XElement("TargetPath", similarPath))));
        storage.GetMethod("Save", api)!.Invoke(null, [initial, profile, null]);
        var window = new MainWindow { Owner = owner };
        object? Action(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        XDocument Reopen() => (XDocument)open.Invoke(null, [profile])!;
        bool HasExpectedPaths(XDocument document, bool mapped)
        {
            var rows = document.Root!.Elements("ApplicationJob").ToDictionary(job => (string)job.Element("Name")!);
            var job = rows["Mapped job"];
            var copy = job.Element("SetupInstructions")!.Element("SetupInstruction")!;
            return (string?)job.Element("TargetPath") == (mapped ? remappedTarget : originalTarget)
                && (string?)job.Element("PreviousLocation") == (mapped ? remappedPackage : originalPackage)
                && (string?)job.Element("ExecuteCommand") == $"echo {originalPackage}"
                && (string?)copy.Element("Target") == originalTarget && (string?)copy.Element("Source") == originalPackage
                && (string?)rows["Similar prefix"].Element("TargetPath") == similarPath
                && document.Root.Element("DriveMappings") is null;
        }
        try
        {
            Action("LoadBackup", profile);
            window.Show();
            var workspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
            void Remap(bool confirm)
            {
                string[] reviewed = [];
                window.Dispatcher.BeginInvoke(() =>
                {
                    var editor = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Remap download paths");
                    var panel = (DockPanel)editor.Content;
                    var grid = panel.Children.OfType<DataGrid>().Single();
                    grid.CancelEdit(DataGridEditingUnit.Cell);
                    grid.CancelEdit(DataGridEditingUnit.Row);
                    var entry = grid.Items[0];
                    entry.GetType().GetProperty("From")!.SetValue(entry, source);
                    entry.GetType().GetProperty("To")!.SetValue(entry, target);
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        var review = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Review download path changes");
                        var content = (DockPanel)review.Content;
                        reviewed = content.Children.OfType<ListBox>().Single().Items.Cast<string>().ToArray();
                        if (confirm)
                            content.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                                .Single(button => Equals(button.Content, "Apply remap")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else
                            review.Close();
                    }, DispatcherPriority.ApplicationIdle);
                    var footer = panel.Children.OfType<StackPanel>().Single();
                    footer.Children.OfType<WrapPanel>().Single().Children.OfType<Button>()
                        .Single(button => Equals(button.Content, "Review and apply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!confirm)
                        editor.Close();
                }, DispatcherPriority.ApplicationIdle);
                Action("RemapDownloadPaths", window, new RoutedEventArgs());
                if (!reviewed.Order().SequenceEqual(new[]
                    { $"{originalTarget} → {remappedTarget}", $"{originalPackage} → {remappedPackage}" }.Order()))
                    throw new Exception("Remap confirmation did not list exactly the affected download paths.");
            }
            Remap(confirm: false);
            if (!HasExpectedPaths(workspace, mapped: false) || !HasExpectedPaths(Reopen(), mapped: false))
                throw new Exception("Canceling the remap review changed the current profile or saved database.");
            using (new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Remap(confirm: true);
                if (!HasExpectedPaths(workspace, mapped: true)
                    || !((TextBlock)window.FindName("Status")).Text.Contains("changes are pending", StringComparison.Ordinal))
                    throw new Exception("A blocked remap save did not keep the changes pending and report the failure.");
            }
            if (!HasExpectedPaths(Reopen(), mapped: false))
                throw new Exception("The blocked remap partially changed the saved database.");
            Action("AutoSaveDatabase");
            if (!HasExpectedPaths(Reopen(), mapped: true))
                throw new Exception("Retrying the remap save did not persist just the download paths.");

            Directory.CreateDirectory(target);
            File.WriteAllText(remappedPackage, "shared fixture package");
            var sibling = Path.Combine(folder, "path-remap-sibling.db");
            var siblingProfile = new XDocument(new XElement("Jobs", new XElement("ApplicationJob",
                new XElement("Name", "Shared file"), new XElement("PreviousLocation", remappedPackage))));
            storage.GetMethod("Save", api)!.Invoke(null, [siblingProfile, sibling, null]);
            Action("LoadBackup", sibling);
            Action("LoadBackup", profile);
            var grid = (DataGrid)window.FindName("Jobs");
            grid.SelectedItem = grid.Items.Cast<object>().Single(item => Equals(item.GetType().GetProperty("Name")!.GetValue(item), "Mapped job"));
            window.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Delete jobs");
                var panel = (StackPanel)dialog.Content;
                panel.Children.OfType<CheckBox>().Single().IsChecked = true;
                panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                    .Single(button => Equals(button.Content, "Delete")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.ApplicationIdle);
            Action("RemoveJob", window, new RoutedEventArgs());
            if (Reopen().Root!.Elements("ApplicationJob").Any(job => (string?)job.Element("Name") == "Mapped job")
                || File.ReadAllText(remappedPackage) != "shared fixture package"
                || (string?)((XDocument)open.Invoke(null, [sibling])!).Root!.Element("ApplicationJob")?.Element("PreviousLocation") != remappedPackage)
                throw new Exception("Removing a job did not preserve its package and the sibling profile's reference.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: remap review, cancellation, download-only changes, blocked save and retry, and shared-file preservation on removal.");
    }

    private static void VerifyCanceledReplacementAndLink(MainWindow owner, string folder, BindingFlags flags)
    {
        using var packages = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var links = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        packages.Start();
        links.Start();
        static int Port(System.Net.Sockets.TcpListener listener) => ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var linkRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> ReadGet(Stream stream)
        {
            using var request = new StreamReader(stream, leaveOpen: true);
            var line = await request.ReadLineAsync(stop.Token);
            while (await request.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
            return line?.StartsWith("GET ", StringComparison.Ordinal) == true;
        }
        var server = Task.Run(async () =>
        {
            var transfers = 0;
            while (!stop.IsCancellationRequested)
            {
                using var client = await packages.AcceptTcpClientAsync(stop.Token);
                await using var stream = client.GetStream();
                var get = await ReadGet(stream);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 11\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                if (!get)
                    continue;
                if (++transfers == 2)
                {
                    await stream.WriteAsync("new "u8.ToArray(), stop.Token);
                    bodyStarted.TrySetResult();
                    await releaseBody.Task.WaitAsync(stop.Token);
                    continue;
                }
                await stream.WriteAsync((transfers == 1 ? "old package"u8 : "new package"u8).ToArray(), stop.Token);
            }
        });
        var linkServer = Task.Run(async () =>
        {
            using var client = await links.AcceptTcpClientAsync(stop.Token);
            await using var stream = client.GetStream();
            if (!await ReadGet(stream))
                throw new Exception("The website variable did not request its source page.");
            linkRequested.TrySetResult();
            try
            {
                if (await stream.ReadAsync(new byte[1], stop.Token) != 0)
                    throw new Exception("The link connection stayed open after cancellation.");
            }
            catch (IOException) when (!stop.IsCancellationRequested) { }
        });
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        var profile = Path.Combine(folder, "cancel-replacement.db");
        var output = Path.Combine(folder, "cancel-replacement.bin");
        var state = output + ".ketarin-state.json";
        var profileXml = XDocument.Parse($$"""
            <Jobs><ApplicationJob><Name>Cancelable package</Name>
              <FixedDownloadUrl>http://127.0.0.1:{{Port(packages)}}/download.bin</FixedDownloadUrl>
              <WebsiteUrl>{websiteLive}</WebsiteUrl>
              <Variables><item><key><string>websiteLive</string></key><value><UrlVariable>
                <VariableType>RegularExpression</VariableType><Url>http://127.0.0.1:{{Port(links)}}/lookup</Url>
                <Regex>url=(.*)</Regex>
              </UrlVariable></value></item></Variables>
            </ApplicationJob></Jobs>
            """);
        profileXml.Root!.Element("ApplicationJob")!.SetElementValue("TargetPath", output);
        storage.GetMethod("Save", api)!.Invoke(null, [profileXml, profile, null]);
        var window = new MainWindow { Owner = owner };
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        void WaitFor(Task task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => window.Dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        try
        {
            Call("LoadBackup", profile);
            window.Show();
            var row = ((DataGrid)window.FindName("Jobs")).Items.Cast<object>().Single();
            var selection = Array.CreateInstance(row.GetType(), 1);
            selection.SetValue(row, 0);
            Task Update() => (Task)Call("UpdateRowsAsync", selection, true, false, false, false, true, false, false, false)!;
            WaitFor(Update());
            if (File.ReadAllText(output) != "old package")
                throw new Exception("Could not seed the saved package for the cancellation fixture.");
            string? SavedState()
            {
                var saved = (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!;
                var db = Assembly.Load("Ketarin.Core").GetType("JobDatabase")!;
                return (string?)db.GetMethod("ReadDownloadState", api)!.Invoke(null, [saved.Root!.Element("ApplicationJob"), output]);
            }
            var before = SavedState();
            if (before is null || File.Exists(state))
                throw new Exception("Download state was not stored exclusively in the database.");
            var update = Update();
            WaitFor(bodyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Call("OpenJobWebsiteFor", row);
            WaitFor(linkRequested.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Call("CancelCurrentOperation");
            WaitFor(update.WaitAsync(TimeSpan.FromSeconds(7)));
            WaitFor(linkServer.WaitAsync(TimeSpan.FromSeconds(7)));
            releaseBody.TrySetResult();
            if (File.ReadAllText(output) != "old package" || SavedState() != before || File.Exists(state))
                throw new Exception("Canceling a response body changed the previously saved package or metadata.");
            WaitFor(Update());
            if (File.ReadAllText(output) != "new package")
                throw new Exception("A fresh attempt did not replace the preserved package.");
        }
        finally
        {
            releaseBody.TrySetResult();
            stop.Cancel();
            foreach (var task in new[] { server, linkServer })
                try { WaitFor(task); }
                catch (OperationCanceledException) { }
            window.Close();
        }
        Console.WriteLine("PASS: canceling an active replacement preserves the package, stops the pending job link, and permits a successful retry.");
    }

    private static void VerifySavedProfileContracts(MainWindow owner, string folder, BindingFlags flags)
    {
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var core = Assembly.Load("Ketarin.Core");
        var storage = core.GetType("BackupFile")!;
        var save = storage.GetMethod("Save", api)!;
        var open = storage.GetMethod("Open", api)!;
        var profile = Path.Combine(folder, "saved-contracts.db");
        var previous = Path.Combine(folder, "saved-contracts.bin");
        var renamed = Path.Combine(folder, "saved-contracts-renamed.bin");
        const string sidecar = ".ketarin-state.json";
        File.WriteAllText(previous, "fixture");
        File.WriteAllText(previous + sidecar, "fixture state");
        var id = Guid.NewGuid();
        var job = XElement.Parse("""
            <ApplicationJob><Name>Original</Name><NumberOfRevisions>3</NumberOfRevisions>
              <SourceTemplate><![CDATA[<Jobs><ApplicationJob /></Jobs>]]></SourceTemplate>
              <Variables><item><key><string>release</string></key><value><UrlVariable>
                <VariableType>RegularExpression</VariableType><Regex>(.*)</Regex><CachedContent>stable</CachedContent>
              </UrlVariable></value></item></Variables>
              <SetupInstructions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                <SetupInstruction xsi:type="CopyFileInstruction"><Target>installed.bin</Target></SetupInstruction>
              </SetupInstructions>
            </ApplicationJob>
            """);
        job.SetAttributeValue("Guid", id);
        job.Add(new XElement("PreviousLocation", previous), new XElement("PreviousRelativeLocation", Path.GetFileName(previous)),
            new XElement("DownloadDate", DateTime.UtcNow));
        var second = new XElement("ApplicationJob", new XElement("Name", "Second"));
        var source = new XDocument(new XElement("Jobs", job, second,
            new XElement("InstallLists", new XElement("List", new XAttribute("Name", "Fixture"), new XElement("Job", id)))));
        save.Invoke(null, [source, profile, null]);
        XDocument Reopen(string path) => (XDocument)open.Invoke(null, [path])!;
        XElement GetJob(XDocument document, string name) => document.Root!.Elements("ApplicationJob")
            .Single(item => (string?)item.Element("Name") == name);

        var firstEditor = Reopen(profile);
        var otherEditor = Reopen(profile);
        GetJob(firstEditor, "Original").SetElementValue("UserNotes", "first update");
        save.Invoke(null, [firstEditor, profile, null]);
        GetJob(otherEditor, "Second").SetElementValue("UserNotes", "stale edit");
        try
        {
            save.Invoke(null, [otherEditor, profile, null]);
            throw new Exception("A stale database overwrote the other window's save.");
        }
        catch (TargetInvocationException error) when (error.InnerException is IOException failure
            && failure.Message.Contains("changed in another window", StringComparison.Ordinal)) { }
        var reopened = Reopen(profile);
        if ((string?)GetJob(reopened, "Original").Element("UserNotes") != "first update"
            || GetJob(reopened, "Second").Element("UserNotes") is not null)
            throw new Exception("Rejecting the stale writer did not preserve the saved profile.");
        GetJob(reopened, "Second").SetElementValue("UserNotes", "retry");
        save.Invoke(null, [reopened, profile, null]);
        var daily = Path.Combine(folder, "restored-daily.db");
        File.Copy($"{profile}_{DateTime.Now:yyyy-MM-dd}.bak", daily);
        var restored = Reopen(daily);
        var originalBackup = GetJob(restored, "Original");
        if ((int?)originalBackup.Element("NumberOfRevisions") != 3 || (string?)originalBackup.Descendants("CachedContent").Single() != "stable"
            || (Guid?)restored.Root!.Element("InstallLists")!.Descendants("Job").Single() != id
            || originalBackup.Element("UserNotes") is not null)
            throw new Exception("The reopened daily backup omitted profile state.");
        originalBackup.SetElementValue("UserNotes", "restored independently");
        save.Invoke(null, [restored, daily, null]);
        if ((string?)GetJob(Reopen(daily), "Original").Element("UserNotes") != "restored independently"
            || (string?)GetJob(Reopen(profile), "Original").Element("UserNotes") != "first update")
            throw new Exception("Editing a restored backup affected the original profile.");

        var renameJob = GetJob(reopened, "Original");
        using (var blocked = new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                storage.GetMethod("RenameDownload", api)!.Invoke(null, [renameJob, renamed, profile, null]);
                throw new Exception("Rename did not encounter the blocked SQLite write.");
            }
            catch (TargetInvocationException error) when (error.InnerException is IOException) { }
        }
        if (File.Exists(renamed) || File.Exists(renamed + sidecar) || File.ReadAllText(previous) != "fixture"
            || File.ReadAllText(previous + sidecar) != "fixture state"
            || (string?)renameJob.Element("PreviousLocation") != previous
            || (string?)GetJob(Reopen(profile), "Original").Element("PreviousLocation") != previous)
            throw new Exception("Failed rename did not roll the package, metadata and SQLite reference back.");

        var previousPath = storage.GetMethod("PreviousPath", api)!;
        var movedDefinition = new XElement(renameJob);
        var relativePackage = Path.Combine(folder, "relative-package.bin");
        File.WriteAllText(relativePackage, "relative path fixture");
        movedDefinition.SetElementValue("PreviousRelativeLocation", Path.GetRelativePath(AppContext.BaseDirectory, relativePackage));
        if ((string?)previousPath.Invoke(null, [movedDefinition, null]) != previous)
            throw new Exception("An existing saved absolute path did not take priority over the relative path.");
        movedDefinition.SetElementValue("PreviousLocation", Path.Combine(folder, "missing-original.bin"));
        if ((string?)previousPath.Invoke(null, [movedDefinition, null]) != relativePackage)
            throw new Exception("A missing absolute path did not fall back to the saved relative location.");

        var window = new MainWindow { Owner = owner };
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        try
        {
            Call("LoadBackup", profile);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            grid.SelectedItem = grid.Items.Cast<object>().Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), "Original"));
            var fallbackRow = Activator.CreateInstance(grid.SelectedItem.GetType(), flags, null, [movedDefinition], null)!;
            var fallbackPlan = (Task)Call("BuildInstallerAsync", fallbackRow, CancellationToken.None, null)!;
            fallbackPlan.GetAwaiter().GetResult();
            var steps = fallbackPlan.GetType().GetProperty("Result")!.GetValue(fallbackPlan)!;
            ((Task)Call("ExecuteInstallerAsync", fallbackRow, steps, CancellationToken.None, null)!).GetAwaiter().GetResult();
            if (File.ReadAllText(Path.Combine(folder, "installed.bin")) != "relative path fixture")
                throw new Exception("Install did not use the available relative package.");
            Call("DuplicateJob", window, new RoutedEventArgs());
            var duplicated = Reopen(profile);
            var copy = GetJob(duplicated, "Original (copy)");
            if ((Guid?)copy.Attribute("Guid") is not Guid copyId || copyId == id
                || (string?)copy.Descendants("CachedContent").Single() != "stable"
                || (string?)copy.Element("PreviousLocation") != previous
                || !duplicated.Root!.Element("InstallLists")!.Descendants("Job").Select(item => (Guid)item).SequenceEqual([id]))
                throw new Exception("Duplicate did not keep an independent identity and the expected saved fields.");
            var template = (XDocument)core.GetType("JobTemplate")!.GetMethod("Export", api)!.Invoke(null, [new[] { copy }])!;
            var exported = template.Root!.Element("ApplicationJob")!;
            if (exported.Attribute("Guid") is not null || exported.Element("PreviousLocation") is not null
                || exported.Element("PreviousRelativeLocation") is not null || exported.Element("DownloadDate") is not null
                || exported.Element("SourceTemplate") is not null || (string?)exported.Descendants("CachedContent").Single() != "stable")
                throw new Exception("Template export did not retain the expected definition or stripped the wrong state.");
            var import = Path.Combine(folder, "saved-contracts-template.xml");
            template.Save(import);
            var workspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
            Call("ImportJobFilesCore", new object[] { new[] { import } });
            if (!workspace.Root!.Elements("ApplicationJob").Any(item => (string?)item.Element("Name") == "Original (copy)"
                && (Guid?)item.Attribute("Guid") is Guid importedId && importedId != copyId && importedId != id))
                throw new Exception("Importing the exported template did not assign a fresh identity.");

            var defaultsSeed = new XElement("JobDefaults", new XElement(job));
            workspace.Root!.Add(defaultsSeed);
            void OpenNewJob(Action<JobEditor> inspect)
            {
                window.Dispatcher.BeginInvoke(() =>
                {
                    var editor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
                    try { inspect(editor); }
                    finally { editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Call("AddJob", window, new RoutedEventArgs());
            }
            OpenNewJob(editor => typeof(JobEditor).GetMethod("SaveJobDefaults", flags)!.Invoke(editor, [editor, new RoutedEventArgs()]));
            OpenNewJob(editor =>
            {
                var draft = (XElement)typeof(JobEditor).GetProperty("Job", flags)!.GetValue(editor)!;
                if (draft.Element("PreviousLocation") is not null || draft.Element("SourceTemplate") is not null
                    || draft.Element("DownloadDate") is not null || !draft.Descendants("SetupInstruction").Any()
                    || (string?)draft.Descendants("CachedContent").Single() != "stable")
                    throw new Exception("A new job did not inherit the saved setup and variables without previous-download fields.");
            });

            var displayedJob = GetJob(workspace, "Original");
            var scope = new XElement("GlobalVariables", XElement.Parse("""
                <item><key><string>fixtureHost</string></key><value><UrlVariable>
                  <VariableType>Textual</VariableType><TextualContent>http://127.0.0.1</TextualContent>
                </UrlVariable></value></item>
                """), XElement.Parse("""
                <item><key><string>fixtureAlias</string></key><value><UrlVariable>
                  <VariableType>Textual</VariableType><TextualContent>{fixtureHost}</TextualContent>
                </UrlVariable></value></item>
                """));
            workspace.Root.Element("GlobalVariables")?.Remove();
            workspace.Root.Add(scope);
            workspace.Root.SetAttributeValue(XName.Get("overrideGlobalSettings", "urn:ketarin:rewrite"), true);
            displayedJob.SetElementValue("FixedDownloadUrl", "{fixtureAlias}/package?token=fixture");
            Call("RefreshJobs", displayedJob);
            Call("ResolveSelected", window, new RoutedEventArgs());
            var log = (TextBox)window.FindName("Log");
            if (!log.Text.Contains("Original: http://127.0.0.1/package", StringComparison.Ordinal)
                || log.Text.Contains("token=fixture", StringComparison.Ordinal))
                throw new Exception("Resolve URLs did not use the profile override or exposed the query value.");
            Call("CopyUrl", window, new RoutedEventArgs());
            if (Clipboard.GetText() != "http://127.0.0.1/package?token=fixture")
                throw new Exception("Copy URL did not return the same resolved URL with its query string.");
            displayedJob.SetElementValue("FixedDownloadUrl", "{fixtureAlias}/package?type={file:ext}&size={filesize}");
            Call("CopyUrl", window, new RoutedEventArgs());
            var copiedPackageUrl = new Uri(Clipboard.GetText());
            var packageQuery = System.Web.HttpUtility.ParseQueryString(copiedPackageUrl.Query);
            if (packageQuery["type"] != Path.GetExtension(previous).TrimStart('.')
                || packageQuery["size"] != new FileInfo(previous).Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new Exception("Copy URL could not resolve the saved package's extension and size.");
            scope.Descendants("TextualContent").First().Value = "{fixtureAlias}";
            Call("ResolveSelected", window, new RoutedEventArgs());
            if (!log.Text.Contains("Circular dependency", StringComparison.Ordinal))
                throw new Exception("Resolve URLs did not report a nested variable cycle.");

            var earlierRevision = new XElement(job);
            earlierRevision.SetElementValue("UserNotes", "first repeated GUID");
            var laterRevision = new XElement(earlierRevision);
            laterRevision.SetElementValue("UserNotes", "last repeated GUID");
            laterRevision.SetElementValue("TargetPath", Path.Combine(folder, "{release}.zip"));
            var repeated = Path.Combine(folder, "saved-contracts-duplicate-guids.xml");
            new XDocument(new XElement("Jobs", earlierRevision, laterRevision)).Save(repeated);
            Call("ImportJobFilesCore", new object[] { new[] { repeated } });
            var importedRepeated = Reopen(profile);
            if ((string?)GetJob(importedRepeated, "Original").Element("UserNotes") != "last repeated GUID"
                || importedRepeated.Root!.Elements("ApplicationJob").Count(item => (Guid?)item.Attribute("Guid") == id) != 1
                || (Guid?)importedRepeated.Root.Element("InstallLists")!.Descendants("Job").Single() != id)
                throw new Exception("Repeated GUID import did not retain the last definition and existing list membership.");

            grid.SelectedItem = grid.Items.Cast<object>().Single(row => Equals(row.GetType().GetProperty("Name")!.GetValue(row), "Original"));
            Call("EditJob", window, new RoutedEventArgs());
            var renameEditor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
            try
            {
                var variable = ((ListBox)renameEditor.FindName("VariableList")).Items.Cast<object>().Single();
                variable.GetType().GetProperty("Name")!.SetValue(variable, "renamed");
                var asked = false;
                typeof(JobEditor).GetMethod("UpdateRenamedVariableReferences", flags)!.Invoke(renameEditor,
                    [(Func<bool>)(() => { asked = true; return false; })]);
                ((Button)renameEditor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var final = GetJob(Reopen(profile), "Original");
                if (!asked || (string?)final.Descendants("key").Single().Element("string") != "renamed"
                    || (string?)final.Element("TargetPath") != Path.Combine(folder, "{release}.zip"))
                    throw new Exception("Declining the reference update did not save only the renamed variable.");
            }
            finally { if (renameEditor.IsVisible) renameEditor.Close(); }
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: stale SQLite writers, daily backup restore, rename rollback, saved path priority, duplicate, template and defaults.");
    }

    private static void VerifyRestoredDesktopState(MainWindow owner, string folder, BindingFlags flags)
    {
        var first = Path.Combine(folder, "desktop-layout-first.xml");
        var second = Path.Combine(folder, "desktop-layout-second.xml");
        new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XElement("Name", "First")))).Save(first);
        new XDocument(new XElement("Jobs", new XElement("ApplicationJob", new XElement("Name", "Second")))).Save(second);
        object? Call(MainWindow window, string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        XElement View(MainWindow window) => (XElement)Call(window, "CapturePortableDesktopView")!;
        void VerifyHotkey(MainWindow window)
        {
            var hotkeys = View(window).Element("Hotkeys")!.Elements("Hotkey").ToArray();
            if (hotkeys.Length != 1 || (string?)hotkeys[0].Attribute("Action") != "Edit"
                || hotkeys[0].Value != "Ctrl+F8")
                throw new Exception("The imported shortcut conflict did not keep the first action in legacy dispatch order.");
        }

        string lastHeader;
        int lastIndex;
        const double resizedWidth = 97;
        var arrange = new MainWindow { Owner = owner };
        try
        {
            Call(arrange, "LoadBackup", first);
            arrange.Show();
            arrange.WindowState = WindowState.Normal;
            var view = View(arrange);
            view.Element("Hotkeys")!.ReplaceNodes(
                new XElement("Hotkey", new XAttribute("Action", "OpenFile"), "Ctrl+F8"),
                new XElement("Hotkey", new XAttribute("Action", "Edit"), "Ctrl+F8"));
            Call(arrange, "ApplyPortableDesktopView", view);
            VerifyHotkey(arrange);
            var grid = (DataGrid)arrange.FindName("Jobs");
            var visible = grid.Columns.Where(column => column.Visibility == Visibility.Visible)
                .OrderBy(column => column.DisplayIndex).ToArray();
            var moved = visible[^2];
            moved.DisplayIndex = visible[^1].DisplayIndex;
            moved.Width = new DataGridLength(resizedWidth);
            lastHeader = (string)moved.Header;
            lastIndex = moved.DisplayIndex;
            Call(arrange, "LoadBackup", second);
            VerifyColumn(arrange);
        }
        finally { arrange.Close(); }

        var restored = new MainWindow { Owner = owner };
        try
        {
            Call(restored, "LoadBackup", first);
            var preferences = typeof(MainWindow).GetField("preferences", flags)!.GetValue(restored)!;
            preferences.GetType().GetProperty("RememberWindow")!.SetValue(preferences, true);
            var placement = preferences.GetType().GetProperty("Placement")!;
            placement.SetValue(preferences, Activator.CreateInstance(placement.PropertyType, flags, null,
                [50000, 50000, 50800, 50600, false], null));
            restored.Show();
            var position = restored.PointToScreen(new Point(0, 0));
            if (restored.WindowStartupLocation != WindowStartupLocation.CenterScreen
                || Math.Abs(position.X) >= 50000 || Math.Abs(position.Y) >= 50000)
                throw new Exception("An off-screen saved window did not recover to a reachable position.");
            VerifyHotkey(restored);
            VerifyColumn(restored);
        }
        finally { restored.Close(); }
        Console.WriteLine("PASS: duplicate imported shortcuts, off-screen recovery, and last visible column layout across profiles and windows.");

        void VerifyColumn(MainWindow window)
        {
            var grid = (DataGrid)window.FindName("Jobs");
            var column = grid.Columns.Single(item => Equals(item.Header, lastHeader));
            if (column.DisplayIndex != lastIndex || column.Width.UnitType != DataGridLengthUnitType.Pixel
                || Math.Abs(column.Width.Value - resizedWidth) > 0.01)
                throw new Exception("The resized and reordered last visible column did not retain its layout.");
        }
    }

    private static void VerifyEditsDuringBatch(MainWindow owner, string folder, BindingFlags flags)
    {
        using var origin = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        origin.Start();
        var port = ((System.Net.IPEndPoint)origin.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transfers = new System.Collections.Concurrent.ConcurrentQueue<(string Path, bool Proxied)>();
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await origin.AcceptTcpClientAsync(stop.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                var request = await reader.ReadLineAsync(stop.Token);
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
                if (request is null)
                    continue;
                var parts = request.Split(' ');
                var proxied = parts[1].StartsWith("http://", StringComparison.Ordinal);
                var path = proxied ? new Uri(parts[1]).AbsolutePath : parts[1];
                var body = System.Text.Encoding.ASCII.GetBytes(path);
                var headers = System.Text.Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, stop.Token);
                if (parts[0] != "GET")
                    continue;
                transfers.Enqueue((path, proxied));
                if (path == "/active.bin")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(stop.Token);
                }
                await stream.WriteAsync(body, stop.Token);
            }
        });
        var profile = Path.Combine(folder, "batch-edits.db");
        string Url(string path) => $"http://127.0.0.1:{port}/{path}.bin";
        string Target(string name) => Path.Combine(folder, $"batch-{name}.bin");
        XElement Job(string name) => new("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
            new XElement("Name", name), new XElement("FixedDownloadUrl", Url(name)),
            new XElement("TargetPath", Target(name)));
        var storage = Assembly.Load("Ketarin.Core").GetType("BackupFile")!;
        const BindingFlags api = BindingFlags.Static | BindingFlags.NonPublic;
        var names = new[] { "active", "queued", "collision", "disabled", "disabled-menu", "enabled-later" };
        XElement Snippets(string text) => new("Snippets",
            new XElement("Snippet", new XAttribute("Name", "Zulu"), new XAttribute("Type", "PowerShell"), "last snippet"),
            new XElement("Snippet", new XAttribute("Name", "Fixture"), new XAttribute("Type", "Batch"), "other language"),
            new XElement("Snippet", new XAttribute("Name", "Fixture"), new XAttribute("Type", "PowerShell"), text));
        var source = new XDocument(new XElement("Jobs", new XElement("DownloadSettings",
            new XElement("ThreadCount", 1), new XElement("CheckThreadCount", 1), new XElement("ConnectionTimeout", 15), new XElement("RetryCount", 0)),
            Snippets("old snippet"), names.Select(Job)));
        source.Root!.Elements("ApplicationJob").Last().SetElementValue("Enabled", false);
        var linkJob = source.Root!.Element("ApplicationJob")!;
        var sharedPackage = Target("shared-existing");
        File.WriteAllText(sharedPackage, "previous package referenced by another profile");
        linkJob.Add(new XElement("PreviousLocation", sharedPackage), new XElement("DeletePreviousFile", true),
            new XElement("LastFileSize", new FileInfo(sharedPackage).Length),
            new XElement("LastFileDate", File.GetLastWriteTimeUtc(sharedPackage).ToString("O")));
        var siblingProfile = Path.Combine(folder, "batch-edits-sibling.db");
        storage.GetMethod("Save", api)!.Invoke(null, [new XDocument(new XElement("Jobs",
            new XElement("ApplicationJob", new XElement("Name", "Shared existing package"),
                new XElement("PreviousLocation", sharedPackage)))), siblingProfile, null]);
        linkJob.Add(XElement.Parse("""
            <WebsiteUrl>{websiteFixture}</WebsiteUrl>
            """), XElement.Parse("""
            <Variables><item><key><string>websiteFixture</string></key><value><UrlVariable>
              <VariableType>Textual</VariableType><TextualContent>not a URL</TextualContent>
            </UrlVariable></value></item></Variables>
            """));
        storage.GetMethod("Save", api)!.Invoke(null, [source, profile, null]);
        var window = new MainWindow { Owner = owner };
        object? Action(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void WaitFor(Task task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => window.Dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        try
        {
            Action("LoadBackup", siblingProfile);
            Action("LoadBackup", profile);
            window.Show();
            var grid = (DataGrid)window.FindName("Jobs");
            var rows = grid.Items.Cast<object>().ToDictionary(row => (string)row.GetType().GetProperty("Name")!.GetValue(row)!);
            var selection = Array.CreateInstance(rows["active"].GetType(), names.Length);
            for (var index = 0; index < names.Length; index++)
                selection.SetValue(rows[names[index]], index);
            var update = (Task)Action("UpdateRowsAsync", selection, true, false, false, false, true, false, false, false)!;
            try
            {
                WaitFor(entered.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                var status = (TextBlock)window.FindName("Status");
                var previousStatus = status.Text;
                Action("OpenJobWebsiteFor", rows["active"]);
                var log = ((TextBox)window.FindName("Log")).Text;
                if (!log.Contains("Resolved 'websiteFixture' from text.", StringComparison.Ordinal)
                    || !log.Contains("The job link must be an HTTP or HTTPS URL.", StringComparison.Ordinal)
                    || status.Text != previousStatus)
                    throw new Exception("Opening a website during a transfer failed to resolve its variables or changed the running status.");
                void Edit(string name, Action<JobEditor> change)
                {
                    Action("EditJobFor", rows[name]);
                    var editor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
                    change(editor);
                    ((Button)editor.FindName("ApplyJobButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (editor.IsVisible)
                        throw new Exception($"Applying the running-batch edit failed for {name}.");
                }
                Edit("queued", editor => ((TextBox)editor.FindName("DownloadUrl")).Text = Url("changed"));
                Edit("collision", editor => ((TextBox)editor.FindName("TargetLocation")).Text = Target("active"));
                grid.SelectedItem = rows["disabled"];
                Action("DisableSelectedJobs", window, new RoutedEventArgs());
                grid.SelectedItem = rows["disabled-menu"];
                var toggle = grid.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Enable / disable"));
                if (!toggle.IsEnabled)
                    throw new Exception("The job-list toggle was unavailable during a download.");
                toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var open = storage.GetMethod("Open", api)!;
                var liveSave = (XDocument)open.Invoke(null, [profile])!;
                if (liveSave.Root!.Elements("ApplicationJob").Count(job =>
                    ((string?)job.Element("Name") is "disabled" or "disabled-menu") && (bool?)job.Element("Enabled") == false) != 2)
                    throw new Exception("Disabling queued jobs from the list did not persist while the transfer was stalled.");
                grid.SelectedItem = rows["enabled-later"];
                Action("EnableSelectedJobs", window, new RoutedEventArgs());
                Edit("active", editor =>
                {
                    ((TextBox)editor.FindName("DownloadUrl")).Text = Url("future");
                    ((TextBox)editor.FindName("TargetLocation")).Text = Target("future");
                });
                var filter = (CheckBox)window.FindName("EnabledOnly");
                grid.UnselectAll();
                grid.SelectedItems.Add(rows["active"]);
                grid.SelectedItems.Add(rows["disabled"]);
                filter.IsChecked = true;
                Action("ApplyFilter");
                if (grid.Items.Contains(rows["disabled"]) || !grid.SelectedItems.Contains(rows["active"]))
                    throw new Exception("The Enabled filter did not preserve the selected visible job.");
                Action("DisableSelectedJobs", window, new RoutedEventArgs());
                if (grid.Items.Contains(rows["active"]) || grid.SelectedItems.Count != 0)
                    throw new Exception("Disabling selected jobs did not update the Enabled filter and selection.");
                if (!((TextBlock)window.FindName("JobCount")).Text.StartsWith("3 of 6", StringComparison.Ordinal))
                    throw new Exception("The filtered job count did not update after disabling the selection.");
                filter.IsChecked = null;
                Action("ApplyFilter");
                void EditProxy(string address, bool apply)
                {
                    window.Dispatcher.BeginInvoke(() =>
                    {
                        var dialog = Application.Current.Windows.Cast<Window>().Single(item => (item.Title == "Global settings" || item.Title.StartsWith("Profile settings - ")));
                        var panel = (DockPanel)dialog.Content;
                        var tabs = panel.Children.OfType<TabControl>().Single();
                        var connection = (StackPanel)((ScrollViewer)tabs.Items.OfType<TabItem>()
                            .Single(item => Equals(item.Header, "Connection")).Content).Content;
                        connection.Children.OfType<CheckBox>().Single(item =>
                            Equals(item.Content, "Use a different proxy for this profile")).IsChecked = true;
                        var fields = connection.Children.Cast<UIElement>().ToList();
                        var labelIndex = fields.FindIndex(item => item is Label label
                            && Equals(label.Content, "HTTP proxy address (blank uses system settings)"));
                        ((TextBox)fields[labelIndex + 1]).Text = address;
                        if (apply)
                            panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                                .Single(button => Equals(button.Content, "OK")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else
                            dialog.Close();
                    }, DispatcherPriority.ApplicationIdle);
                    Action("OpenSettings", false);
                }
                var preferences = typeof(MainWindow).GetField("preferences", flags)!.GetValue(window)!;
                var proxies = (System.Collections.IDictionary)preferences.GetType().GetProperty("ProfileProxies")!.GetValue(preferences)!;
                var workspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
                var proxyType = storage.Assembly.GetType("WorkspaceProxy")!;
                var previousProxy = workspace.Annotation(proxyType);
                EditProxy("http://127.0.0.1:1", apply: false);
                if (proxies.Contains(profile) || !ReferenceEquals(previousProxy, workspace.Annotation(proxyType)))
                    throw new Exception("Canceling settings changed the running profile's proxy.");
                EditProxy($"http://127.0.0.1:{port}", apply: true);
                if (!proxies.Contains(profile) || ReferenceEquals(previousProxy, workspace.Annotation(proxyType)))
                    throw new Exception("Saving settings did not attach the new proxy to the running profile.");
            }
            finally
            {
                release.TrySetResult();
                WaitFor(update);
            }
            var reopened = (XDocument)storage.GetMethod("Open", api)!.Invoke(null, [profile])!;
            var saved = reopened.Root!.Elements("ApplicationJob").ToDictionary(job => (string)job.Element("Name")!);
            var active = saved["active"];
            if (!transfers.SequenceEqual([("/active.bin", false), ("/changed.bin", true), ("/enabled-later.bin", true)])
                || File.ReadAllText(Target("active")) != "/active.bin" || File.ReadAllText(Target("queued")) != "/changed.bin"
                || File.Exists(Target("collision")) || File.Exists(Target("disabled")) || File.Exists(Target("disabled-menu"))
                || File.Exists(Target("future"))
                || (bool?)saved["disabled"].Element("Enabled") != false
                || (bool?)saved["disabled-menu"].Element("Enabled") != false
                || (bool?)saved["enabled-later"].Element("Enabled") != true || (bool?)active.Element("Enabled") != false
                || (string?)saved["collision"].Element("TargetPath") != Target("active")
                || (string?)active.Element("FixedDownloadUrl") != Url("future")
                || (string?)active.Element("TargetPath") != Target("future")
                || (string?)active.Element("PreviousLocation") != Target("active")
                || File.ReadAllText(sharedPackage) != "previous package referenced by another profile"
                || !((TextBox)window.FindName("Log")).Text.Contains("Kept previous file because", StringComparison.Ordinal)
                || (long?)active.Element("LastFileSize") != "/active.bin".Length)
                throw new Exception($"Unexpected outcomes for edits during the active batch. Transfers: {string.Join(", ", transfers)}");
            var disabledSelection = Array.CreateInstance(rows["active"].GetType(), 1);
            disabledSelection.SetValue(rows["active"], 0);
            WaitFor((Task)Action("UpdateRowsAsync", disabledSelection, true, false, false, false, true, false, false, false)!);
            if (transfers.Count != 3 || File.Exists(Target("future")))
                throw new Exception("The disabled active job was transferred again in a later update.");

            Action("EditJobFor", rows["active"]);
            var scriptEditor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
            try
            {
                var workspace = (XDocument)typeof(MainWindow).GetField("backup", flags)!.GetValue(window)!;
                typeof(MainWindow).GetMethod("ReplaceSettingsSection", api)!.Invoke(null, [workspace.Root, Snippets("updated snippet")]);
                Action("SetDirty");
                ((ComboBox)scriptEditor.FindName("PostShell")).SelectedValue = "PowerShell";
                bool hasOrderedSnippets = false;
                window.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "Insert snippet");
                    var panel = (StackPanel)dialog.Content;
                    hasOrderedSnippets = panel.Children.OfType<ComboBox>().Single().Items.Cast<string>()
                        .SequenceEqual(["Fixture", "Zulu"]);
                    panel.Children.OfType<Button>().Single()
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.ApplicationIdle);
                typeof(JobEditor).GetMethod("InsertPostSnippet", flags)!
                    .Invoke(scriptEditor, [scriptEditor, new RoutedEventArgs()]);
                if (!hasOrderedSnippets || ((TextBox)scriptEditor.FindName("PostScript")).Text != "updated snippet")
                    throw new Exception("An open job editor did not insert the current snippet for its selected language.");
            }
            finally { scriptEditor.Close(); }
        }
        finally
        {
            release.TrySetResult();
            stop.Cancel();
            try { WaitFor(server); }
            catch (OperationCanceledException) { }
            window.Close();
        }
        Console.WriteLine("PASS: queued edits replan URL and collision, disabling skips a queued transfer, active metadata survives edits, and proxy changes affect only the later transfer.");
        Console.WriteLine("PASS: an open job editor inserts the current snippet for the selected language.");
    }
}
