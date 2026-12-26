using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private bool RunDownloadHooks => backupPath is not null
        && (preferences.HookOverride(backupPath) ?? preferences.GlobalRunDownloadHooks);

    private void AttachWorkspaceProxy(XDocument document, string? path)
    {
        System.Net.IWebProxy? proxy = null;
        if (path is not null && document.Root is { } root && (WorkspaceDefaults.UsesIndividualOverrides(root) || WorkspaceDefaults.IsCustomized(root))
            && preferences.ProfileProxies.TryGetValue(path, out var configured))
        {
            try { proxy = DesktopProxy.Create(configured); }
            catch (Exception error) when (error is System.IO.InvalidDataException or FormatException
                or System.Security.Cryptography.CryptographicException)
            {
                WriteLog("The profile proxy could not be loaded. Using the global proxy.");
            }
        }
        WorkspaceProxy.Attach(document, proxy);
    }

    private readonly record struct SettingRange(string Name, string Label, int Default, int Min, int Max);

    private static readonly SettingRange[] ConnectionFields =
    [
        new("ThreadCount", "Parallel jobs", 1, 1, DownloadOptions.MaxParallelJobs),
        new("SegmentCount", "Segments per file", 1, 1, DownloadOptions.MaxSegments),
        new("ConnectionTimeout", "Request and idle timeout (seconds)", 100, 1, 3600),
        new("RetryCount", "Retries after temporary HTTP errors", 2, 0, DownloadOptions.MaxRetries),
    ];

    private XElement GlobalSettings()
    {
        try
        {
            if (preferences.GlobalWorkspaceSettings is { Length: > 0 } xml)
                return XElement.Parse(xml);
        }
        catch (System.Xml.XmlException) { }
        return new XElement("WorkspaceSettings");
    }

    private void EditGlobalSettings(object sender, RoutedEventArgs e) => OpenSettings(global: true);
    private void EditDownloadPreferences(object sender, RoutedEventArgs e) =>
        OpenSettings(global: JobsView.Visibility != Visibility.Visible || backupPath is null);

    private void OpenSettings(bool global) => OpenSettingsCore(global, showVariables: false);

    private void OpenSettingsCore(bool global, bool showVariables)
    {
        var profileRoot = backup.Root!;
        var globalRoot = GlobalSettings();
        var globalDownloads = globalRoot.Element("DownloadSettings") ?? new XElement("DownloadSettings");
        var root = global ? globalRoot : new XElement("WorkspaceSettings", WorkspaceSettingSections.Select(name => WorkspaceDefaults.Section(profileRoot, name)).OfType<XElement>().Select(section => new XElement(section)));
        var localDownloads = !global && WorkspaceDefaults.IsSectionOverridden(profileRoot, "DownloadSettings")
            ? new XElement(profileRoot.Element("DownloadSettings") ?? new XElement("DownloadSettings")) : new XElement("DownloadSettings");
        if (!global && !WorkspaceDefaults.UsesIndividualOverrides(profileRoot) && WorkspaceDefaults.IsSectionOverridden(profileRoot, "DownloadSettings"))
        {
            foreach (var field in ConnectionFields)
                if (localDownloads.Element(field.Name) is null && DownloadOptions.Read(globalDownloads, field.Name, field.Default, field.Min, field.Max) != field.Default)
                    localDownloads.SetElementValue(field.Name, field.Default);
            foreach (var (key, fallback) in new[] { ("UpdateAtStartup", false), ("CreateDatabaseBackups", true), ("AvoidDownloadingNonBinaryFiles", true), ("VerifyDownloadIntegrity", true), ("ProtectUnrecognizedOutputs", true), ("DetailedNetworkLogging", false) })
                if (localDownloads.Element(key) is null && DownloadOptions.ReadFlag(globalDownloads, key, fallback) != fallback) localDownloads.SetElementValue(key, fallback);
            if (localDownloads.Element("DefaultUserAgent") is null && !string.IsNullOrEmpty((string?)globalDownloads.Element("DefaultUserAgent"))) localDownloads.SetElementValue("DefaultUserAgent", "");
        }
        var original = root.Element("DownloadSettings");
        var settings = new XElement(original ?? new XElement("DownloadSettings"));
        var tabs = new TabControl { TabStripPlacement = Dock.Left };
        StackPanel AddTab(string header, bool visible = true)
        {
            var panel = new StackPanel { Margin = new Thickness(14) };
            if (visible) tabs.Items.Add(new TabItem { Header = header, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } });
            return panel;
        }
        static CheckBox Toggle(StackPanel parent, string label, bool enabled)
        {
            var checkbox = new CheckBox { Content = label, IsChecked = enabled, Margin = new Thickness(0, 4, 0, 8) };
            parent.Children.Add(checkbox);
            return checkbox;
        }

        void SelectPage(string name) => tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(item => Equals(item.Header, name));
        var fieldOverrides = new Dictionary<string, (CheckBox Inherit, Func<object?> Read)>();
        void InheritField(StackPanel panel, string key, FrameworkElement control, Func<object?> read, Action showGlobal)
        {
            if (global) return;
            panel.Children.Remove(control);
            var inherit = new CheckBox { Content = "Use global", IsChecked = localDownloads.Element(key) is null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 4, 0, 4) };
            System.Windows.Automation.AutomationProperties.SetName(inherit, key + " use global");
            var row = new DockPanel(); DockPanel.SetDock(inherit, Dock.Right); row.Children.Add(inherit); row.Children.Add(control); panel.Children.Add(row);
            void Refresh() { control.IsEnabled = inherit.IsChecked != true; if (!control.IsEnabled) showGlobal(); }
            inherit.Checked += (_, _) => Refresh(); inherit.Unchecked += (_, _) => Refresh(); Refresh();
            fieldOverrides.Add(key, (inherit, read));
        }
        void InheritFlag(StackPanel panel, string key, CheckBox control, bool fallback) => InheritField(panel, key, control, () => control.IsChecked == true, () => control.IsChecked = DownloadOptions.ReadFlag(globalDownloads, key, fallback));
        var general = AddTab("General");
        var appearance = AddTab("Appearance", global);
        var downloads = AddTab("Downloads");
        var startup = Toggle(general, "Update on startup", DownloadOptions.UpdateOnStartup(settings));
        InheritFlag(general, "UpdateAtStartup", startup, false);
        var remember = Toggle(appearance, "Remember window position and size", RememberWindow.IsChecked);
        var website = Toggle(appearance, "Open a job's website on double-click", OpenWebsiteOnDoubleClick.IsChecked);
        var tray = Toggle(general, "Minimize to tray", MinimizeToTray.IsChecked);
        tray.Visibility = global ? Visibility.Visible : Visibility.Collapsed;
        var showAdvancedXml = Toggle(appearance, "Show Advanced XML in the job editor", preferences.ShowAdvancedJobXml);
        var maximizeVariables = Toggle(appearance, "Maximize when opening the variable editor", preferences.MaximizeVariableEditor);
        var theme = new ComboBox { ItemsSource = Enum.GetValues<Appearance>(), SelectedItem = (Application.Current as App)?.CurrentAppearance ?? Appearance.Black, Width = 150, HorizontalAlignment = HorizontalAlignment.Left };
        appearance.Children.Insert(0, theme); appearance.Children.Insert(0, new Label { Content = "Theme" });
        var cachePages = global ? Toggle(downloads, "Cache fetched pages", preferences.CacheFetchedPages) : null;
        if (cachePages is not null) cachePages.ToolTip = "Reuse identical GET responses within a job run or variable editor session. Load always fetches a fresh page.";
        TextBox? profileCache = null;
        if (global)
        {
            general.Children.Add(new Label { Content = "Maximum profiles in memory (0 = no idle background cache)" });
            profileCache = new TextBox { Text = preferences.MaxCachedProfiles.ToString(), Width = 105,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Keep recently used profiles loaded. Running profiles, open editors and unsaved changes are protected." };
            general.Children.Add(profileCache);
        }
        var backups = Toggle(general, "Create automatic database backups",
            DownloadOptions.ReadFlag(settings, "CreateDatabaseBackups", fallback: true));
        InheritFlag(general, "CreateDatabaseBackups", backups, true);
        var rejectHtml = Toggle(downloads, "Skip HTML responses when downloading packages",
            DownloadOptions.ReadFlag(settings, "AvoidDownloadingNonBinaryFiles", fallback: true));
        InheritFlag(downloads, "AvoidDownloadingNonBinaryFiles", rejectHtml, true);
        var verifyIntegrity = Toggle(downloads, "Verify integrity of downloaded files", DownloadOptions.ReadFlag(settings, "VerifyDownloadIntegrity", true));
        verifyIntegrity.ToolTip = "Compare existing files with their saved SHA-256. Turning this off skips automatic integrity comparisons; explicit source checksums and new download verification still apply.";
        InheritFlag(downloads, "VerifyDownloadIntegrity", verifyIntegrity, true);
        var protectOutputs = Toggle(downloads, "Prevent overwriting unrecognized files", DownloadOptions.ReadFlag(settings, "ProtectUnrecognizedOutputs", true));
        protectOutputs.ToolTip = "When off, a download may replace an existing unrecognized file at its configured destination. Other jobs' files and destination conflicts remain protected.";
        InheritFlag(downloads, "ProtectUnrecognizedOutputs", protectOutputs, true);
        var jobList = general;
        jobList.Children.Add(new Separator { Margin = new Thickness(0, 12, 0, 6) });
        var columns = new XElement(root.Element("CustomColumns") ?? new XElement("CustomColumns"));
        var editColumns = new Button { Content = "Edit custom columns…", HorizontalAlignment = HorizontalAlignment.Left };
        var inheritColumns = global ? null : Toggle(jobList, "Use global custom columns", !WorkspaceDefaults.IsSectionOverridden(profileRoot, "CustomColumns"));
        jobList.Children.Add(editColumns);
        if (inheritColumns is not null) { void Refresh() => editColumns.IsEnabled = inheritColumns.IsChecked != true; inheritColumns.Checked += (_, _) => Refresh(); inheritColumns.Unchecked += (_, _) => Refresh(); Refresh(); }

        var connection = AddTab("Connection");
        var inputs = ConnectionFields.Select(field =>
        {
            var panel = field.Name is "ThreadCount" or "SegmentCount" ? downloads : connection;
            panel.Children.Add(new Label { Content = $"{field.Label} ({field.Min}–{field.Max})" });
            var value = DownloadOptions.Read(settings, field.Name, field.Default, field.Min, field.Max);
            var input = new TextBox { Text = value.ToString(), Width = 105, HorizontalAlignment = HorizontalAlignment.Left };
            panel.Children.Add(input);
            InheritField(panel, field.Name, input, () => int.Parse(input.Text), () => input.Text = DownloadOptions.Read(globalDownloads, field.Name, field.Default, field.Min, field.Max).ToString());
            return input;
        }).ToArray();
        TextBox? bandwidth = null;
        if (global)
        {
            downloads.Children.Add(new Label { Content = "Download speed limit (KiB/s, 0 = unlimited)" });
            bandwidth = new TextBox { Text = preferences.DownloadLimitKiB.ToString(), Width = 105, HorizontalAlignment = HorizontalAlignment.Left };
            downloads.Children.Add(bandwidth);
        }
        connection.Children.Add(new Label { Content = "Default User-Agent" });
        var agent = new TextBox { Text = (string?)original?.Element("DefaultUserAgent") ?? "" };
        connection.Children.Add(agent);
        InheritField(connection, "DefaultUserAgent", agent, () => agent.Text.Trim(), () => agent.Text = (string?)globalDownloads.Element("DefaultUserAgent") ?? "");
        var detailedNetworkLogging = Toggle(connection, "Detailed network diagnostics in log",
            DownloadOptions.ReadFlag(settings, "DetailedNetworkLogging", false));
        InheritFlag(connection, "DetailedNetworkLogging", detailedNetworkLogging, false);
        ProxyPreferences? localProxy = null;
        var hasProxyOverride = !global && backupPath is not null && (WorkspaceDefaults.UsesIndividualOverrides(profileRoot) || WorkspaceDefaults.IsCustomized(profileRoot)) && preferences.ProfileProxies.TryGetValue(backupPath, out localProxy);
        var proxyOverride = global ? null : Toggle(connection, "Use a different proxy for this profile", hasProxyOverride);
        var currentProxy = hasProxyOverride ? localProxy : preferences.HttpProxy;
        connection.Children.Add(new Label { Content = "HTTP proxy address (blank uses system settings)" });
        var proxyAddress = new TextBox { Text = currentProxy?.Address ?? "" };
        connection.Children.Add(proxyAddress);
        connection.Children.Add(new Label { Content = "Proxy user name" });
        var proxyUser = new TextBox { Text = currentProxy?.UserName ?? "" };
        connection.Children.Add(proxyUser);
        connection.Children.Add(new Label { Content = "Proxy password" });
        var proxyPassword = new PasswordBox();
        var passwordChanged = false;
        proxyPassword.PasswordChanged += (_, _) => passwordChanged = true;
        connection.Children.Add(proxyPassword);
        CheckBox? clear = null;
        if (!string.IsNullOrEmpty(currentProxy?.ProtectedPassword) || !global && !string.IsNullOrEmpty(preferences.HttpProxy?.ProtectedPassword))
        {
            clear = new CheckBox { Content = "Clear saved proxy password", Margin = new Thickness(0, 5, 0, 0) };
            clear.Checked += (_, _) => { proxyPassword.Clear(); passwordChanged = true; proxyPassword.IsEnabled = false; };
            clear.Unchecked += (_, _) => { passwordChanged = false; proxyPassword.IsEnabled = true; };
            connection.Children.Add(clear);
        }

        var globals = new TabItem { Header = "Variables" };
        tabs.Items.Add(globals);

        var commands = new StackPanel();
        var commandLayout = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(commands, Dock.Top);
        commandLayout.Children.Add(commands);
        tabs.Items.Add(new TabItem { Header = "Commands", Content = commandLayout });
        var usePowerShell7 = global ? Toggle(commands, "Use PowerShell 7 instead of Windows PowerShell 5.1", preferences.UsePowerShell7) : null;
        if (usePowerShell7 is not null)
        {
            var detectedPowerShell7 = PowerShellRuntime.Find7();
            commands.Children.Add(new TextBlock
            {
                Text = detectedPowerShell7 is null ? "PowerShell 7 was not found. Install it before enabling this option."
                    : "Detected: " + detectedPowerShell7 + " (applies after OK).",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
            });
        }
        var hooks = Toggle(commands, "Run script hooks", global ? preferences.GlobalRunDownloadHooks : RunDownloadHooks);
        var inheritHooks = global ? null : Toggle(commands, "Use global script hook permission", backupPath is null || preferences.HookOverride(backupPath) is null);
        if (inheritHooks is not null) { void Refresh() { hooks.IsEnabled = inheritHooks.IsChecked != true; if (!hooks.IsEnabled) hooks.IsChecked = preferences.GlobalRunDownloadHooks; } inheritHooks.Checked += (_, _) => Refresh(); inheritHooks.Unchecked += (_, _) => Refresh(); Refresh(); }
        hooks.ToolTip = "Only enable automatic commands for trusted profiles.";
        var inheritCommands = global ? null : Toggle(commands, "Use global commands", !WorkspaceDefaults.IsSectionOverridden(profileRoot, "GlobalHooks"));
        var inheritSnippets = global ? null : Toggle(commands, "Use global snippets", !WorkspaceDefaults.IsSectionOverridden(profileRoot, "Snippets"));
        var originalSnippets = root.Element("Snippets");
        var snippets = new XElement(originalSnippets ?? new XElement("Snippets"));
        var globalCommandVariables = global ? SharedVariables.Read() : null;
        IEnumerable<string> CommandVariables(string command)
        {
            var batch = command == "ExecuteBatchCommand";
            var context = batch ? null : Selected?.Xml;
            var shared = global ? globalCommandVariables!.Elements("item")
                : SharedVariables.ForWorkspace(profileRoot, context is null ? null : SharedVariables.CategoryName(context));
            string[] builtIns = batch ? ["root", "startuppath", "time"]
                : ["file", "root", "category", "appname", "appguid", "filesize", "startuppath", "url", "preupdate-url", "time", .. JobVariables.VersionBuiltIns];
            return builtIns
                .Concat(context is not null && JobVariables.HasNativeVersion(context) ? ["version"] : Array.Empty<string>())
                .Concat((context?.Element("Variables")?.Elements("item") ?? []).Select(SharedVariables.Name).OfType<string>())
                .Concat(shared.Select(SharedVariables.Name).OfType<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase);
        }
        AddCommandEditors(commandLayout, root.Element("GlobalHooks"), snippets, (owner, shell, code) =>
        {
            var context = Selected is { } selected ? new XElement(selected.Xml)
                : new XElement("ApplicationJob", new XElement("Name", "Command test"));
            var testWorkspace = new XElement("Jobs", root.Element("DownloadSettings"), context,
                global ? SharedVariables.Read() : new XElement("GlobalVariables", SharedVariables.ForWorkspace(profileRoot, SharedVariables.CategoryName(context))));
            JobEditor.RunScriptPreview(owner, shell, code, testWorkspace.Element("ApplicationJob")!);
        }, CommandVariables, preferences, global, () => SavePreferences(), out var readCommands);
        var manageSnippets = new Button { Content = "Manage snippets…", HorizontalAlignment = HorizontalAlignment.Left };
        commands.Children.Add(manageSnippets);

        if (inheritCommands is not null) { void Refresh() { foreach (UIElement child in commandLayout.Children) if (!ReferenceEquals(child, commands)) child.IsEnabled = inheritCommands.IsChecked != true; } inheritCommands.Checked += (_, _) => Refresh(); inheritCommands.Unchecked += (_, _) => Refresh(); Refresh(); }
        if (inheritSnippets is not null) { void Refresh() => manageSnippets.IsEnabled = inheritSnippets.IsChecked != true; inheritSnippets.Checked += (_, _) => Refresh(); inheritSnippets.Unchecked += (_, _) => Refresh(); snippets.Changed += (_, _) => inheritSnippets.IsChecked = false; Refresh(); }
        var hotkeys = AddTab("Hotkeys", global);
        hotkeys.Children.Add(new TextBlock
        {
            Text = "Select an action and press its shortcut. Hold modifiers while clicking Double-click to include them.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        var shortcuts = JobActionsById.Select(action =>
        {
            var input = new TextBox { Text = preferences.JobHotkeys.GetValueOrDefault(action.Id, ""), Width = 200,
                IsReadOnly = true, ToolTip = "Press the keys to record a shortcut." };
            System.Windows.Automation.AutomationProperties.SetName(input, action.Label + " shortcut");
            input.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key is Key.Tab or Key.Escape)
                    return;
                e.Handled = true;
                if (key is Key.Delete or Key.Back && Keyboard.Modifiers == ModifierKeys.None)
                    input.Clear();
                else if (FormatShortcut(key, Keyboard.Modifiers) is { } gesture)
                    input.Text = gesture;
            };
            return (action.Id, Input: input);
        }).ToArray();
        var actionList = new ListBox { ItemsSource = JobActionsById.Select(action => action.Label), MinHeight = 140 };
        hotkeys.Children.Add(actionList);
        var shortcutsRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var shortcutInput = new ContentControl { Margin = new Thickness(0, 0, 6, 0) };
        var doubleClick = new Button { Content = "Double-click" };
        var clearShortcut = new Button { Content = "Clear" };
        shortcutsRow.Children.Add(shortcutInput);
        shortcutsRow.Children.Add(doubleClick);
        shortcutsRow.Children.Add(clearShortcut);
        hotkeys.Children.Add(shortcutsRow);
        actionList.SelectionChanged += (_, _) =>
            shortcutInput.Content = actionList.SelectedIndex >= 0 ? shortcuts[actionList.SelectedIndex].Input : null;
        actionList.SelectedIndex = 0;
        doubleClick.Click += (_, _) =>
        {
            if (shortcutInput.Content is TextBox input)
                input.Text = FormatShortcut(Key.None, Keyboard.Modifiers) ?? "";
        };
        clearShortcut.Click += (_, _) => (shortcutInput.Content as TextBox)?.Clear();

        var apply = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };

        var readSchedule = global ? AddScheduleSettings(AddTab("Scheduling")) : null;
        var readApiTokens = global ? AddApiSettings(AddTab("API")) : null;
        var plugins = global ? AddTab("Tools") : null;
        var workspace = new DockPanel { Margin = new Thickness(14) };
        tabs.Items.Add(new TabItem { Header = "Advanced", Content = workspace });
        var initialXml = new XElement(root);
        var xmlText = initialXml.ToString();
        var workspaceXml = new TextBox
        {
            Text = xmlText, AcceptsReturn = true, AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        };
        var import = new Button { Content = "Import workspace settings…", IsEnabled = operation is null };
        var export = new Button { Content = "Export workspace settings…" };
        var workspaceActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        workspaceActions.Children.Add(import);
        workspaceActions.Children.Add(export);
        DockPanel.SetDock(workspaceActions, Dock.Bottom);
        workspace.Children.Add(workspaceActions);
        workspace.Children.Add(workspaceXml);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(10) };
        actions.Children.Add(apply);
        actions.Children.Add(cancel);
        var layout = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        layout.Children.Add(tabs);
        var pageOrder = new[] { "General", "Appearance", "Downloads", "Connection", "Variables", "Commands", "Hotkeys", "Scheduling", "API", "Tools", "Advanced" };
        var orderedPages = tabs.Items.OfType<TabItem>().OrderBy(item => Array.IndexOf(pageOrder, (string)item.Header)).ToArray();
        tabs.Items.Clear();
        foreach (var page in orderedPages) { page.Style = (Style)FindResource("SettingsSidebarTab"); page.HorizontalContentAlignment = HorizontalAlignment.Stretch; tabs.Items.Add(page); }
        tabs.SelectedIndex = 0;
        var dialog = new Window
        {
            Title = global ? "Global settings" : "Profile settings - " + System.IO.Path.GetFileNameWithoutExtension(backupPath), Width = 820, Height = 620, MinWidth = 780, MinHeight = 560,
            Owner = UiOwner, Content = layout, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, global ? "GlobalSettings" : "ProfileSettings");
        if (plugins is not null)
        {
            var mega = new StackPanel();
            var seven = new StackPanel();
            plugins.Children.Add(mega);
            plugins.Children.Add(new Separator { Margin = new Thickness(0,10,0,0) });
            plugins.Children.Add(seven);
            AddMegatoolsSettings(mega, dialog, apply, cancel, seven);
            AddSevenZipSettings(seven, dialog, apply, cancel, mega);
        }
        var originalVariables = global ? SharedVariables.Read() : SharedVariables.ReadProfile(profileRoot);
        var variableJob = new XElement("ApplicationJob", new XElement("Name", global ? "Shared global variables" : "Profile variables"),
            new XElement("Variables", originalVariables.Elements()));
        var variableWorkspace = global ? new XDocument(new XElement("Jobs", variableJob, original is null ? null : new XElement(original))) : new XDocument(backup);
        if (!global) WorkspaceDefaults.Attach(variableWorkspace, GlobalSettings());
        SharedVariables.Attach(variableWorkspace, SharedVariables.Read());
        AttachWorkspaceProxy(variableWorkspace, global ? null : backupPath);
        var variableEditor = new JobEditor(variableJob, variableWorkspace.Root);
        variableEditor.ConfigureViewPreferences(preferences, () => SavePreferences());
        var collectScopes = global ? null : variableEditor.ConfigureProfileScopes(variableWorkspace.Root!);
        var variableBody = variableEditor.MountVariables(dialog);
        globals.Content = variableBody;
        ContextNavigation.Attach(dialog, (direction, origin) =>
        {
            if (tabs.SelectedItem == globals && variableEditor.TryNavigateVariables(direction, origin)) return;
            ContextNavigation.StepTab(tabs, direction);
        });
        var maximizedForVariables = false;
        void UpdateVariableWindowSize()
        {
            if (tabs.SelectedItem == globals)
            {
                if (maximizeVariables.IsChecked == true && dialog.WindowState == WindowState.Normal)
                {
                    maximizedForVariables = true;
                    dialog.WindowState = WindowState.Maximized;
                }
            }
            else if (maximizedForVariables)
            {
                maximizedForVariables = false;
                dialog.WindowState = WindowState.Normal;
            }
        }
        tabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, tabs))
                UpdateVariableWindowSize();
        };
        if (showVariables)
            tabs.SelectedItem = globals;
        var imported = false;
        if (proxyOverride is not null)
        {
            void RefreshProxy()
            {
                var editProxy = proxyOverride.IsChecked == true;
                proxyAddress.IsEnabled = proxyUser.IsEnabled = editProxy;
                proxyPassword.IsEnabled = editProxy && clear?.IsChecked != true;
                if (clear is not null) clear.IsEnabled = editProxy;
                if (!editProxy)
                {
                    proxyAddress.Text = preferences.HttpProxy?.Address ?? "";
                    proxyUser.Text = preferences.HttpProxy?.UserName ?? "";
                    proxyPassword.Clear();
                    passwordChanged = false;
                    if (clear is not null) clear.IsChecked = false;
                    proxyPassword.IsEnabled = false;
                    currentProxy = preferences.HttpProxy;
                }
            }
            proxyOverride.Checked += (_, _) => RefreshProxy();
            proxyOverride.Unchecked += (_, _) => RefreshProxy();
            RefreshProxy();
        }
        import.Click += (_, _) =>
        {
            if (ImportWorkspaceSettingsFrom(dialog, global))
            {
                imported = true;
                dialog.Close();
            }
        };
        export.Click += (_, _) => ExportWorkspaceSettingsFrom(dialog, global);
        manageSnippets.Click += (_, _) => EditSnippets(dialog, snippets);
        editColumns.Click += (_, _) => EditCustomColumns(dialog, columns);
        apply.Click += (_, _) => TryAction(() =>
        {
            if (usePowerShell7?.IsChecked == true) _ = PowerShellRuntime.Required7();
            var schedule = readSchedule?.Invoke();
            var limit = preferences.DownloadLimitKiB;
            if (bandwidth is not null && (!int.TryParse(bandwidth.Text, out limit) || limit < 0 || limit > 10000000))
                throw new System.IO.InvalidDataException("Download speed limit must be between 0 and 10000000 KiB/s.");
            var maxProfiles = preferences.MaxCachedProfiles;
            if (profileCache is not null && (!int.TryParse(profileCache.Text, out maxProfiles) || maxProfiles < 0))
            {
                tabs.SelectedIndex = 0;
                profileCache.Focus();
                throw new System.IO.InvalidDataException("Maximum profiles in memory must be a non-negative whole number.");
            }
            var apiTokens = readApiTokens?.Invoke();
            if (collectScopes is not null && !collectScopes()) { tabs.SelectedItem = globals; return; }
            var editedVariables = global ? variableEditor.CollectVariables() : originalVariables;
            if (editedVariables is null)
            {
                tabs.SelectedItem = globals;
                return;
            }
            var variablesChanged = !XNode.DeepEquals(originalVariables, editedVariables);
            XElement? editedXml = null;
            if (workspaceXml.IsEnabled && workspaceXml.Text != xmlText)
            {
                try
                {
                    editedXml = XElement.Parse(workspaceXml.Text);
                    if (editedXml.Name != "WorkspaceSettings"
                        || editedXml.Elements().Any(element => element.Name.Namespace != XNamespace.None
                            || !WorkspaceSettingSections.Contains(element.Name.LocalName))
                        || editedXml.Elements().GroupBy(element => element.Name).Any(group => group.Count() > 1))
                        throw new System.IO.InvalidDataException("Use a WorkspaceSettings element with unique settings sections.");
                }
                catch (Exception error) when (error is System.Xml.XmlException or System.IO.InvalidDataException)
                {
                    tabs.SelectedIndex = tabs.Items.Count - 1;
                    workspaceXml.Focus();
                    throw new System.IO.InvalidDataException(error.Message, error);
                }
            }
            for (var i = 0; i < ConnectionFields.Length; i++)
            {
                var field = ConnectionFields[i];
                if (!int.TryParse(inputs[i].Text, out var value) || value < field.Min || value > field.Max)
                {
                    SelectPage(field.Name is "ThreadCount" or "SegmentCount" ? "Downloads" : "Connection");
                    inputs[i].Focus();
                    throw new System.IO.InvalidDataException($"{field.Label} must be between {field.Min} and {field.Max}.");
                }
                if (value != DownloadOptions.Read(original, field.Name, field.Default, field.Min, field.Max))
                    settings.SetElementValue(field.Name, value);
            }
            var bindings = new Dictionary<string, string>();
            var used = new HashSet<(Key, ModifierKeys)>();
            if (global) foreach (var (id, input) in shortcuts)
            {
                var text = input.Text.Trim();
                if (text.Length == 0)
                    continue;
                if (!TryReadJobGesture(text, out var gesture) || !used.Add(gesture))
                {
                    SelectPage("Hotkeys");
                    actionList.SelectedIndex = Array.FindIndex(shortcuts, shortcut => shortcut.Id == id);
                    input.Focus();
                    throw new System.IO.InvalidDataException("Each hotkey must be a valid, unique key or double-click combination.");
                }
                bindings.Add(id, text);
            }

            var globalHooks = readCommands();
            var userAgent = agent.Text.Trim();
            using var headers = new System.Net.Http.HttpRequestMessage();
            if (userAgent.Length > 0 && !headers.Headers.UserAgent.TryParseAdd(userAgent))
            {
                SelectPage("Connection");
                agent.Focus();
                throw new System.IO.InvalidDataException("Enter a valid HTTP User-Agent.");
            }
            if (userAgent != ((string?)original?.Element("DefaultUserAgent") ?? ""))
                settings.SetElementValue("DefaultUserAgent", userAgent.Length == 0 ? null : userAgent);
            if (detailedNetworkLogging.IsChecked != DownloadOptions.ReadFlag(original, "DetailedNetworkLogging", false))
                settings.SetElementValue("DetailedNetworkLogging", detailedNetworkLogging.IsChecked == true);
            if (backups.IsChecked != DownloadOptions.ReadFlag(original, "CreateDatabaseBackups", fallback: true))
                settings.SetElementValue("CreateDatabaseBackups", backups.IsChecked == true);
            if (rejectHtml.IsChecked != DownloadOptions.ReadFlag(original, "AvoidDownloadingNonBinaryFiles", fallback: true))
                settings.SetElementValue("AvoidDownloadingNonBinaryFiles", rejectHtml.IsChecked == true);
            if (verifyIntegrity.IsChecked != DownloadOptions.ReadFlag(original, "VerifyDownloadIntegrity", true))
                settings.SetElementValue("VerifyDownloadIntegrity", verifyIntegrity.IsChecked == true);
            if (protectOutputs.IsChecked != DownloadOptions.ReadFlag(original, "ProtectUnrecognizedOutputs", true))
                settings.SetElementValue("ProtectUnrecognizedOutputs", protectOutputs.IsChecked == true);
            if (startup.IsChecked != DownloadOptions.UpdateOnStartup(original))
                settings.SetElementValue("UpdateAtStartup", startup.IsChecked == true);
            var address = proxyAddress.Text.Trim();
            var user = proxyUser.Text.Trim();
            ProxyPreferences? proxy;
            try
            {
                var endpoint = !global && proxyOverride!.IsChecked != true ? "" : address.Length == 0 ? "" : DesktopProxy.ReadAddress(address).AbsoluteUri;
                var previous = currentProxy;
                var sameAccount = previous?.Address == endpoint && previous.UserName == user;
                var password = user.Length == 0 || endpoint.Length == 0 ? ""
                    : passwordChanged ? DesktopProxy.ProtectPassword(proxyPassword.Password)
                    : sameAccount ? previous!.ProtectedPassword : "";
                proxy = endpoint.Length == 0 ? null : new ProxyPreferences(endpoint, user, password);
                if (global)
                    DesktopProxy.Apply(proxy);
                else if (proxyOverride!.IsChecked == true)
                    _ = DesktopProxy.Create(proxy);
            }
            catch (Exception error) when (error is System.IO.InvalidDataException or FormatException
                or System.Security.Cryptography.CryptographicException)
            {
                SelectPage("Connection");
                throw new System.IO.InvalidDataException(error.Message, error);
            }
            if (global)
                preferences.HttpProxy = proxy;
            else if (backupPath is not null)
            {
                if (proxyOverride!.IsChecked == true)
                    preferences.ProfileProxies[backupPath] = proxy;
                else
                    preferences.ProfileProxies.Remove(backupPath);
            }
            var destination = global ? root : profileRoot;
            var changed = false;
            if (!global)
                foreach (var name in new[] { "ProfileVariables", "CategoryVariables", "GlobalVariables" })
                {
                    var section = variableWorkspace.Root!.Element(name);
                    if (XNode.DeepEquals(profileRoot.Element(name), section)) continue;
                    profileRoot.Element(name)?.Remove();
                    if (section is not null) profileRoot.Add(new XElement(section));
                    changed = true;
                }
            bool SetLocalSection(string name, XElement? section)
            {
                var existing = destination.Element(name);
                if (XNode.DeepEquals(existing, section)) return false;
                existing?.Remove();
                if (section is not null) destination.Add(new XElement(section));
                return true;
            }
            if (global)
            {
                changed |= ReplaceSettingsSection(destination, settings) | ReplaceSettingsSection(destination, globalHooks);
                if (originalSnippets is not null || snippets.HasElements) changed |= ReplaceSettingsSection(destination, snippets);
                changed |= ReplaceSettingsSection(destination, columns);
            }
            else
            {
                foreach (var (key, option) in fieldOverrides)
                    localDownloads.SetElementValue(key, option.Inherit.IsChecked == true ? null : option.Read());
                changed |= SetLocalSection("DownloadSettings", localDownloads.HasElements ? localDownloads : null);
                changed |= SetLocalSection("GlobalHooks", inheritCommands!.IsChecked == true ? null : globalHooks);
                changed |= SetLocalSection("Snippets", inheritSnippets!.IsChecked == true ? null : snippets);
                changed |= SetLocalSection("CustomColumns", inheritColumns!.IsChecked == true ? null : columns);
                if (!WorkspaceDefaults.UsesIndividualOverrides(profileRoot)) { WorkspaceDefaults.SetIndividualOverrides(profileRoot); changed = true; }
            }
            if (editedXml is not null)
                foreach (var name in WorkspaceSettingSections)
                {
                    var section = editedXml.Element(name);
                    if (!XNode.DeepEquals(initialXml.Element(name), section))
                        changed |= SetLocalSection(name, section);
                }
            if (global)
            {
                preferences.GlobalWorkspaceSettings = root.ToString(SaveOptions.DisableFormatting);
                preferences.DownloadLimitKiB = BandwidthLimiter.LimitKiB = limit;
                preferences.UsePowerShell7 = PowerShellRuntime.Use7 = usePowerShell7?.IsChecked == true;
                preferences.CacheFetchedPages = JobVariables.CacheFetchedPages = cachePages!.IsChecked == true;
                preferences.MaxCachedProfiles = maxProfiles;
                if (schedule is not null) { preferences.Schedule = schedule; ResetSchedule(); }
            }
            WorkspaceDefaults.Attach(backup, GlobalSettings());
            if (global && variablesChanged)
                SharedVariables.Attach(backup, SharedVariables.Merge(originalVariables, editedVariables));
            AttachWorkspaceProxy(backup, backupPath);
            if (global) MarkOtherContextsChanged();
            UpdateCustomColumns();
            if (Jobs.ItemsSource is System.Windows.Data.ListCollectionView view)
                ApplyGrouping(view);
            ApplyFilter();
            if (global)
            {
                RememberWindow.IsChecked = remember.IsChecked == true;
                OpenWebsiteOnDoubleClick.IsChecked = website.IsChecked == true;
                MinimizeToTray.IsChecked = tray.IsChecked == true;
                preferences.JobHotkeys = bindings;
                preferences.ShowAdvancedJobXml = showAdvancedXml.IsChecked == true;
                preferences.MaximizeVariableEditor = maximizeVariables.IsChecked == true;
                preferences.GlobalRunDownloadHooks = hooks.IsChecked == true;
                if (theme.SelectedItem is Appearance selectedTheme) SetTheme(selectedTheme);
                foreach (var editor in jobEditors.Values)
                {
                    editor.ShowAdvancedXml = preferences.ShowAdvancedJobXml;
                    editor.MaximizeVariablesOnOpen = preferences.MaximizeVariableEditor;
                }
            }
            else if (backupPath is not null)
                preferences.SetHookOverride(backupPath, inheritHooks!.IsChecked == true ? null : hooks.IsChecked == true);
            if (apiTokens is null)
                SavePreferences();
            else
            {
                var previousTokens = preferences.ApiTokens.GetValueOrDefault("GitHub");
                preferences.ApiTokens["GitHub"] = apiTokens;
                try { SavePreferences(reportFailure: true); }
                catch
                {
                    if (previousTokens is null)
                        preferences.ApiTokens.Remove("GitHub");
                    else
                        preferences.ApiTokens["GitHub"] = previousTokens;
                    throw;
                }
            }
            if (!global && changed)
            {
                SetDirty();
                RefreshJobs(Selected?.Xml);
            }
            else if (global && variablesChanged)
                RefreshJobs(Selected?.Xml);
            dialog.DialogResult = true;
        });
        editingSettings = true;
        try { dialog.ShowDialog(); }
        finally { editingSettings = false; UiOwner.TrimProfileSessions(); }
        if (imported)
            _ = Dispatcher.InvokeAsync(() => OpenSettings(global));
    }

    private static bool ReplaceSettingsSection(XElement root, XElement section)
    {
        var existing = root.Element(section.Name);
        if (XNode.DeepEquals(existing, section) || existing is null && !section.HasElements)
            return false;
        if (existing is null)
            root.Add(section);
        else
            existing.ReplaceWith(section);
        return true;
    }

    private static void AddCommandEditors(DockPanel panel, XElement? original, XElement snippets, Action<Window, string, string> run,
        Func<string, IEnumerable<string>> variableNames, DesktopPreferences preferences, bool global, Action savePreferences,
        out Func<XElement> read)
    {
        var fields = new[] { ("ExecutePreCommand", "Before download"), ("ExecuteCommand", "After download"),
            ("ExecuteBatchCommand", "After the update run"), ("ExecuteFailureCommand", "After a job fails") };
        var editors = fields.Select(field =>
        {
            var type = (string?)original?.Element(field.Item1 + "Type") ?? "Batch";
            var shell = new ComboBox { Width = 165, HorizontalAlignment = HorizontalAlignment.Left };
            ScriptLanguage.Configure(shell, type);
            var code = new TextBox { Text = (string?)original?.Element(field.Item1) ?? "",
                AcceptsReturn = true, AcceptsTab = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            var validate = new Button { Content = "Validate", ToolTip = "Validate C# (Ctrl+B)" };
            var execute = new Button { Content = "Run...", ToolTip = "Run script (Ctrl+R)" };
            var capture = new Button { Content = "Save as snippet" };
            var wrapKey = (global ? "Global:" : "Profile:") + field.Item1;
            var wrap = new CheckBox { Content = "Word wrap", IsChecked = preferences.WrapSettingsScripts?.GetValueOrDefault(wrapKey) == true,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            Window Owner() => Window.GetWindow(panel);
            string Language() => ScriptLanguage.Code(shell);
            bool validating = false;
            void RefreshButtons()
            {
                validate.IsEnabled = !validating && Language() == "CS" && !string.IsNullOrWhiteSpace(code.Text);
                execute.IsEnabled = !validating && !string.IsNullOrWhiteSpace(code.Text) && Language() is "Batch" or "PowerShell" or "CS" or "Python";
                capture.IsEnabled = execute.IsEnabled;
            }
            void RefreshWrap(bool persist)
            {
                var enabled = wrap.IsChecked == true;
                code.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
                code.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
                if (!persist) return;
                preferences.WrapSettingsScripts ??= new(StringComparer.Ordinal);
                preferences.WrapSettingsScripts[wrapKey] = enabled;
                savePreferences();
            }
            async void Validate()
            {
                if (!validate.IsEnabled) return;
                validating = true;
                RefreshButtons();
                try { await JobEditor.ValidateScriptAsync(Owner(), validate, Language(), code.Text); }
                finally { validating = false; RefreshButtons(); }
            }
            void Run() { if (execute.IsEnabled) run(Owner(), Language(), code.Text); }
            bool SaveSnippet(string name, string language, string text)
            {
                WriteSnippet(snippets, null, name, language, text);
                return true;
            }
            bool DeleteSnippet(string name, string language)
            {
                var entry = snippets.Elements("Snippet").FirstOrDefault(item =>
                    (string?)item.Attribute("Name") == name && (string?)item.Attribute("Type") == language);
                if (entry is null) return false;
                entry.Remove();
                return true;
            }
            var saveAsNew = JobEditor.ConfigureSharedScriptMenu(Owner, shell, code, Validate, Run, () => validate.IsEnabled,
                () => execute.IsEnabled, enabled => wrap.IsChecked = enabled, () => variableNames(field.Item1), () => snippets,
                SaveSnippet, DeleteSnippet, () => true, () => true);
            validate.Click += (_, _) => Validate();
            execute.Click += (_, _) => Run();
            capture.Click += (_, _) => saveAsNew();
            shell.SelectionChanged += (_, _) => RefreshButtons();
            code.TextChanged += (_, _) => RefreshButtons();
            wrap.Checked += (_, _) => RefreshWrap(true);
            wrap.Unchecked += (_, _) => RefreshWrap(true);
            RefreshWrap(false);
            RefreshButtons();
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(shell);
            row.Children.Add(validate);
            row.Children.Add(execute);
            row.Children.Add(capture);
            row.Children.Add(wrap);
            var pane = new DockPanel();
            DockPanel.SetDock(row, Dock.Top);
            pane.Children.Add(row);
            pane.Children.Add(code);
            return (field.Item1, Shell: shell, Code: code, Pane: pane);
        }).ToArray();
        var selector = new ComboBox { ItemsSource = fields.Select(field => field.Item2), Margin = new Thickness(0, 8, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(selector, "Command event");
        DockPanel.SetDock(selector, Dock.Top);
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        selector.SelectionChanged += (_, _) => host.Content =
            selector.SelectedIndex >= 0 ? editors[selector.SelectedIndex].Pane : null;
        selector.SelectedIndex = 0;
        panel.Children.Add(selector);
        panel.Children.Add(host);
        read = () =>
        {
            var result = new XElement(original ?? new XElement("GlobalHooks"));
            foreach (var (name, shell, code, _) in editors)
            {
                var oldText = (string?)original?.Element(name) ?? "";
                var oldType = (string?)original?.Element(name + "Type") ?? "Batch";
                if (oldText == code.Text && (shell.SelectedItem is null || Equals(shell.SelectedValue, oldType)))
                    continue;
                result.SetElementValue(name, code.Text.Length == 0 ? null : code.Text);
                result.SetElementValue(name + "Type", code.Text.Length == 0 ? null : shell.SelectedValue ?? oldType);
            }
            return result;
        };
    }

    private const string LegacyWiki = "https://github.com/canneverbe/Ketarin/wiki";

    private void OpenDocumentation(string relativePath, string fallback)
    {
        TryAction(() =>
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, relativePath);
            if (!System.IO.File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(fallback) { UseShellExecute = true })?.Dispose();
                return;
            }
            var info = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            info.ArgumentList.Add(path);
            Process.Start(info)?.Dispose();
        });
    }

    private void OpenTutorial(object sender, RoutedEventArgs e) =>
        OpenDocumentation("docs/index.md", LegacyWiki);

    private void ShowAbout(object sender, RoutedEventArgs e)
    {
        var assembly = typeof(MainWindow).Assembly;
        var version = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?
            .InformationalVersion.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "Unknown";
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Ketarin", FontSize = 24, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = "Independent rewrite · " + version, Margin = new Thickness(0, 4, 0, 16) });
        content.Children.Add(new TextBlock
        {
            Text = "Automated package downloads, update checks and installation.\n\nOriginal Ketarin: Canneverbe Limited and contributors.\nRewrite: Ketarin rewrite contributors.\nLicensed under GNU GPL version 2.",
            TextWrapping = TextWrapping.Wrap
        });
        var links = new WrapPanel { Margin = new Thickness(0, 16, 0, 8) };
        void Link(string label, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 5, 10, 5) };
            button.Click += (_, _) => action();
            links.Children.Add(button);
        }
        Link("Documentation", () => OpenDocumentation("docs/index.md", LegacyWiki));
        Link("Credits", () => OpenDocumentation("CREDITS.md", "https://github.com/canneverbe/Ketarin"));
        Link("License", () => OpenDocumentation("LICENSE", "https://github.com/canneverbe/Ketarin/blob/master/LICENSE"));
        Link("Original project", () => TryAction(() => Process.Start(new ProcessStartInfo("https://github.com/canneverbe/Ketarin") { UseShellExecute = true })?.Dispose()));
        content.Children.Add(links);
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80 };
        content.Children.Add(close);
        var dialog = new Window { Owner = UiOwner, Title = "About Ketarin", Content = content, Width = 470, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        close.Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
    }
}


