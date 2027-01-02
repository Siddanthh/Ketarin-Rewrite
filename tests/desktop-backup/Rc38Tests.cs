using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml.Linq;
using Ketarin.Desktop;

internal static class Rc38Tests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    internal static void Run(string folder)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var editorType = typeof(JobEditor);
        foreach (var (channel, tag, index) in new[] { ("", "", 0), ("", "p20250902", 3), ("Prerelease", "", 1), ("Any", "", 2) })
        {
            var source = new XElement("GitHubRelease", new XElement("Repository", "https://github.com/xiph/rav1e"),
                new XElement("Tag", tag), new XElement("Asset", "rav1e.exe"), channel.Length == 0 ? null : new XElement("Channel", channel));
            var job = new XElement("ApplicationJob", new XElement("Name", "rav1e"), new XElement("SourceType", "GitHubRelease"), source);
            var editor = (JobEditor)Activator.CreateInstance(editorType, Instance, null, [job, false, null], null)!;
            try
            {
                var picker = (ComboBox)editor.FindName("GitHubChannel");
                if (picker.SelectedIndex != index) throw new Exception("Wrong release channel on load.");
                if (index == 0)
                {
                    editor.ShowActivated = false;
                    editor.ShowInTaskbar = false;
                    editor.WindowStartupLocation = WindowStartupLocation.Manual;
                    editor.Left = -20000;
                    editor.Top = -20000;
                    editor.Show();
                    editor.UpdateLayout();
                    var assetBox = (ComboBox)editor.FindName("GitHubAsset");
                    assetBox.ApplyTemplate();
                    var input = (TextBox)assetBox.Template.FindName("PART_EditableTextBox", assetBox);
                    input.UpdateLayout();
                    input.SelectAll();
                    var rect = input.GetRectFromCharacterIndex(3);
                    if (rect.IsEmpty) throw new Exception("Asset filename textbox was not laid out.");
                    editorType.GetMethod("PlaceAssetCaret", Static)!.Invoke(null, [input, new Point(rect.X, rect.Y + rect.Height / 2)]);
                    if (input.SelectionLength != 0 || Math.Abs(input.CaretIndex - 3) > 1 || input.Text != "rav1e.exe")
                        throw new Exception("Asset caret positioning did not preserve the existing filename.");
                    assetBox.ItemsSource = new[] { "rav1e.exe", "rav1e-ch.exe" };
                    assetBox.Text = "rav1e.exe";
                    input.Select(3, 1);
                    input.SelectedText = "2";
                    if (input.Text != "rav2e.exe" || input.SelectionLength > 1 || assetBox.IsDropDownOpen)
                        throw new Exception($"Asset text edit was not preserved: [{input.Text}] {input.SelectionStart}/{input.SelectionLength} popup={assetBox.IsDropDownOpen}.");
                    input.Select(3, 1);
                    input.SelectedText = "";
                    if (input.Text != "rave.exe" || input.SelectionLength != 0 || assetBox.IsDropDownOpen)
                        throw new Exception("Asset deletion was not preserved.");
                    assetBox.Text = "rav1e.exe";
                    input.Select(2, 3);
                    editorType.GetMethod("FilterAssetNames", Instance)!.Invoke(editor, [assetBox, "rav", input]);
                    if (input.SelectionStart != 2 || input.SelectionLength != 3 || input.Text != "rav1e.exe")
                        throw new Exception("Asset filter reset the selection.");
                    Console.WriteLine("PASS: asset caret, editing, deletion and filtering preserve text selection.");
                    assetBox.Text = "rav*.exe";
                    assetBox.IsDropDownOpen = true;
                    editor.UpdateLayout();
                    bool StepAsset(int direction) => (bool)editorType.GetMethod("StepAssetPreview", Instance)!.Invoke(editor, [assetBox, direction])!;
                    bool CommitAsset() => (bool)editorType.GetMethod("CommitAssetPreview", Instance)!.Invoke(editor, [assetBox])!;
                    if (!StepAsset(1) || !StepAsset(1) || StepAsset(1) || assetBox.Text != "rav*.exe")
                        throw new Exception("Cycling assets changed the saved pattern or crossed the popup boundary.");
                    if (!StepAsset(-1) || !CommitAsset() || assetBox.Text != "rav1e.exe" || assetBox.IsDropDownOpen)
                        throw new Exception("Explicit asset commit did not select the previewed candidate.");
                    assetBox.Text = "rav*.exe";
                    assetBox.IsDropDownOpen = true;
                    if (!StepAsset(-1)) throw new Exception("Could not preview last asset.");
                    assetBox.IsDropDownOpen = false;
                    if (CommitAsset() || assetBox.Text != "rav*.exe") throw new Exception($"Closing the dropdown committed an asset preview: {assetBox.Text} (open={assetBox.IsDropDownOpen}).");
                    Console.WriteLine("PASS: asset cycling previews filtered entries, stops at boundaries and commits only explicitly.");
                }
                editorType.GetMethod("SaveDownloadSource", Instance)!.Invoke(editor, null);
                var saved = (XElement)editorType.GetProperty("Job", Instance)!.GetValue(editor)!;
                if ((string?)saved.Element("GitHubRelease")?.Element("Tag") != tag ||
                    ((string?)saved.Element("GitHubRelease")?.Element("Channel") ?? "") != channel)
                    throw new Exception("Release channel/tag did not round-trip.");
            }
            finally { editor.Close(); }
        }
        Console.WriteLine("PASS: GitHub channel editor round-trips stable, tag, prerelease and any.");
        var instructionType = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
        var setupJob = new XElement("ApplicationJob", new XElement("Name", "multi setup"),
            new XElement("SetupInstructions", Enumerable.Range(0, 4).Select(i => new XElement("SetupInstruction",
                new XAttribute(instructionType, "CopyFileInstruction"), new XElement("Description", $"step {i}"),
                new XElement("Source", "{file}"), new XElement("Target", Path.Combine(folder, $"copy{i}.txt")),
                i == 2 ? new XElement("Enabled", false) : null))));
        var setupMappings = XElement.Parse("""<DriveMappings><Map From="Q" To="R" /></DriveMappings>""");
        _ = new XDocument(new XElement("Jobs", setupJob, setupMappings));
        var setupEditor = (JobEditor)Activator.CreateInstance(editorType, Instance, null, [setupJob, false, null], null)!;
        try
        {
            var tabs = (TabControl)setupEditor.FindName("EditorTabs");
            var name = (TextBox)setupEditor.FindName("JobName");
            name.Text = "unsaved edit";
            bool NavigateTab(int direction) => (bool)editorType.GetMethod("NavigateEditorTabFromInput", Instance)!.Invoke(setupEditor, [direction])!;
            tabs.SelectedIndex = 0;
            if (NavigateTab(-1) || !NavigateTab(1) || tabs.SelectedIndex != 1 || !NavigateTab(-1)
                || tabs.SelectedIndex != 0 || name.Text != "unsaved edit")
                throw new Exception("Editor back/forward did not preserve the selected job and draft.");
            tabs.SelectedIndex = tabs.Items.Count - 2;
            ((TabItem)tabs.Items[tabs.Items.Count - 1]).Visibility = Visibility.Collapsed;
            if (NavigateTab(1) || tabs.SelectedIndex != tabs.Items.Count - 2)
                throw new Exception("Editor navigation did not skip the hidden advanced tab or stop at the last visible tab.");
            Console.WriteLine("PASS: mouse/browser editor tab navigation preserves draft, skips hidden tabs and stops at boundaries.");
            var list = (ListBox)setupEditor.FindName("SetupList");
            if (list.SelectionMode != SelectionMode.Extended) throw new Exception("Setup list does not support Ctrl/Shift selection.");
            list.SelectedItems.Add(list.Items[2]);
            list.SelectedItems.Add(list.Items[0]);
            editorType.GetMethod("SelectSetupRowForContext", Instance)!.Invoke(setupEditor, [2]);
            var indices = (int[])editorType.GetMethod("SelectedSetupIndices", Instance)!.Invoke(setupEditor, null)!;
            if (!indices.SequenceEqual(new[] { 0, 2 })) throw new Exception("Right click lost the selected steps or changed their order.");
            editorType.GetMethod("SetupMenuOpened", Instance)!.Invoke(setupEditor, [list.ContextMenu, new RoutedEventArgs()]);
            var run = list.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "Run"));
            if (!run.IsEnabled || !Equals(run.Header, "Run selected steps...") ||
                list.ContextMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, "Selection") && item.IsEnabled))
                throw new Exception("Multi-step context menu state is incorrect.");
            var preview = (XElement)editorType.GetMethod("CreateSetupPreviewJob", Instance)!.Invoke(setupEditor, null)!;
            var mapPath = Assembly.Load("Ketarin.Core").GetType("DriveMappings")!.GetMethod("Apply", Static)!;
            const string saved = @"Q:\Old packages\工具.exe";
            if (!Equals(mapPath.Invoke(null, [preview, saved]), mapPath.Invoke(null, [setupJob, saved])) ||
                ReferenceEquals(preview.Parent!.Element("DriveMappings"), setupMappings) ||
                !ReferenceEquals(setupJob.Parent!.Element("DriveMappings"), setupMappings))
                throw new Exception("Selected setup did not preserve an independent copy of workspace drive mappings.");
            editorType.GetMethod("SelectSetupPreviewSteps", Static)!.Invoke(null, [preview, indices]);
            var selected = preview.Element("SetupInstructions")!.Elements().ToArray();
            if (!selected.Select(step => (string?)step.Element("Description")).SequenceEqual(new[] { "step 0", "step 2" })
                || selected.Any(step => step.Element("Enabled") is not null) ||
                setupJob.Element("SetupInstructions")!.Elements().Count() != 4 ||
                (bool?)setupJob.Element("SetupInstructions")!.Elements().ElementAt(2).Element("Enabled") != false)
                throw new Exception("Selected setup preview modified the original or included unselected instructions.");
            editorType.GetMethod("SelectSetupRowForContext", Instance)!.Invoke(setupEditor, [1]);
            if (list.SelectedItems.Count != 1 || list.SelectedIndex != 1) throw new Exception("Right click an unselected setup row did not select it alone.");
            Console.WriteLine("PASS: multi-step setup selection, context click, ordered preview, manual disabled step and no original changes.");
        }
        finally { setupEditor.Close(); }

        var variableJob = XElement.Parse("""
            <ApplicationJob><Name>context</Name><Variables>
            <item><key><string>one</string></key><value><UrlVariable><VariableType>Textual</VariableType><TextualContent>A</TextualContent></UrlVariable></value></item>
            <item><key><string>two</string></key><value><UrlVariable><VariableType>Textual</VariableType><TextualContent>B</TextualContent></UrlVariable></value></item>
            </Variables></ApplicationJob>
            """);
        var variableEditor = (JobEditor)Activator.CreateInstance(editorType, Instance, null, [variableJob, false, null], null)!;
        try
        {
            variableEditor.ShowActivated = false;
            variableEditor.ShowInTaskbar = false;
            variableEditor.WindowStartupLocation = WindowStartupLocation.Manual;
            variableEditor.Left = -20000;
            variableEditor.Top = -20000;
            variableEditor.Show();
            var tabs = (TabControl)variableEditor.FindName("EditorTabs");
            tabs.SelectedItem = variableEditor.FindName("VariablesTab");
            variableEditor.UpdateLayout();
            var list = (ListBox)variableEditor.FindName("VariableList");
            var name = (TextBox)variableEditor.FindName("VariableName");
            list.SelectedIndex = 0;
            name.Text = "renamed";
            bool Navigate(int direction) => (bool)editorType.GetMethod("TryNavigateVariables", Instance)!.Invoke(variableEditor, [direction, list, false])!;
            if (!Navigate(1) || list.SelectedIndex != 1 || !Navigate(1) || list.SelectedIndex != 1 ||
                !Navigate(-1) || list.SelectedIndex != 0 || name.Text != "renamed")
                throw new Exception("Contextual variable selection lost draft edits or crossed boundaries.");
            int Match(string text, string query, int start, int length, int direction) =>
                (int)editorType.GetMethod("FindPreviewMatch", Static)!.Invoke(null, [text, query, start, length, direction])!;
            if (Match("abc ABC abc", "abc", 4, 3, -1) != 0 || Match("abc ABC abc", "abc", 0, 3, -1) != 8 ||
                Match("abc ABC abc", "abc", 8, 3, 1) != 0 || Match("abc ABC abc", "abc", 0, 3, 1) != 4 ||
                Match("abc", "no", 0, 0, -1) != -1)
                throw new Exception("Bidirectional preview Find did not navigate matches correctly.");
            Console.WriteLine("PASS: variable navigation preserves renamed drafts; Find moves both directions and wraps.");
        }
        finally { variableEditor.Close(); }
        var navigation = editorType.Assembly.GetType("Ketarin.Desktop.ContextNavigation")!;
        var settingsTabs = new TabControl();
        settingsTabs.Items.Add(new TabItem { Header = "General" });
        settingsTabs.Items.Add(new TabItem { Header = "Hidden", Visibility = Visibility.Collapsed });
        settingsTabs.Items.Add(new TabItem { Header = "Advanced" });
        settingsTabs.SelectedIndex = 0;
        bool StepSettings(int direction) => (bool)navigation.GetMethod("StepTab", Static)!.Invoke(null, [settingsTabs, direction])!;
        if (!StepSettings(1) || settingsTabs.SelectedIndex != 2 || StepSettings(1) || !StepSettings(-1) || settingsTabs.SelectedIndex != 0)
            throw new Exception("Settings tab navigation did not skip hidden tabs or stop at boundaries.");
        var errors = new DataGrid { ItemsSource = new[] { "first", "second", "third" }, CanUserAddRows = false };
        bool StepError(int direction) => (bool)navigation.GetMethod("StepSelection", Static)!.Invoke(null, [errors, direction])!;
        if (!StepError(1) || errors.SelectedIndex != 0 || !StepError(1) || errors.SelectedIndex != 1 ||
            !StepError(-1) || errors.SelectedIndex != 0 || StepError(-1))
            throw new Exception("Error table navigation did not select the previous/next error.");
        Console.WriteLine("PASS: Settings and operation-error selection move through visible tabs and error rows.");
        var path = Path.Combine(folder, "rc38.xml");
        var file = Path.Combine(folder, "exists.txt");
        File.WriteAllText(file, "fixture");
        new XDocument(new XElement("Jobs", Enumerable.Range(0, 120).Select(i =>
            new XElement("ApplicationJob", new XAttribute("Guid", Guid.NewGuid()),
                new XElement("Name", $"App {i:D3}"), new XElement("Category", "Group"),
                new XElement("PreviousLocation", i < 3 ? file : Path.Combine(folder, "missing.txt")))))).Save(path);
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual };
        var type = typeof(MainWindow);
        object? Call(string name, params object?[] args) => type.GetMethod(name, Instance)!.Invoke(window, args);
        void Drain()
        {
            window.UpdateLayout();
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        try
        {
            window.Show();
            Call("LoadBackup", path);
            Drain();
            if (!(bool)Call("NavigateProfileHistory", -1)! || ((FrameworkElement)window.FindName("Dashboard")).Visibility != Visibility.Visible)
                throw new Exception("Back navigation did not return to Profiles.");
            if (!(bool)Call("NavigateProfileHistory", 1)! || ((FrameworkElement)window.FindName("JobsView")).Visibility != Visibility.Visible)
                throw new Exception("Forward navigation did not reopen the profile.");
            Call("BackToDashboard", window, new RoutedEventArgs());
            if (!(bool)Call("NavigateProfileHistory", 1)!)
                throw new Exception("Profiles button did not preserve forward navigation.");
            Drain();
            Console.WriteLine("PASS: profile back, forward and Profiles button history.");
            var child = new Window { Owner = window, ShowActivated = false, ShowInTaskbar = false, Width = 150, Height = 100,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
            child.Show();
            try
            {
                if ((bool)Call("NavigateProfileFromInput", -1)! ||
                    ((FrameworkElement)window.FindName("JobsView")).Visibility != Visibility.Visible)
                    throw new Exception("Mouse/keyboard navigation was not blocked by a child window.");
            }
            finally { child.Close(); }
            Drain();
            if (!(bool)Call("NavigateProfileFromInput", -1)! || !(bool)Call("NavigateProfileFromInput", 1)!)
                throw new Exception("Profile input navigation did not resume after the child closed.");
            Console.WriteLine("PASS: profile input navigation is blocked by visible child windows and resumes after close.");
            var profileType = type.GetNestedType("Profile", BindingFlags.NonPublic)!;
            var template = ((ItemsControl)window.FindName("ProfileCards")).ItemTemplate;
            Border ProfileCard(bool hasErrors, bool hasRun)
            {
                var profile = Activator.CreateInstance(profileType, ["fixture.xml", null])!;
                if (hasRun) profileType.GetMethod("Report")!.Invoke(profile, [2, 8, "Checking - 2/8"]);
                profileType.GetMethod("SetErrors")!.Invoke(profile, [hasErrors]);
                var card = (Border)template.LoadContent();
                card.DataContext = profile;
                card.Measure(new Size(900, 80));
                card.Arrange(new Rect(0, 0, 900, 80));
                card.UpdateLayout();
                return card;
            }
            FrameworkElement ProgressPanel(Border card) => ((Grid)card.Child).Children.OfType<StackPanel>()
                .Single(panel => Grid.GetColumn(panel) == 1);
            var withErrors = ProfileCard(true, true);
            var noErrors = ProfileCard(false, true);
            var idle = ProfileCard(false, false);
            if (Math.Abs(ProgressPanel(withErrors).TranslatePoint(new Point(), withErrors).X
                - ProgressPanel(noErrors).TranslatePoint(new Point(), noErrors).X) > .5
                || ProgressPanel(idle).Visibility != Visibility.Collapsed)
                throw new Exception("Profile progress alignment or idle visibility is incorrect.");
            Console.WriteLine("PASS: profile progress alignment is fixed regardless of errors; idle progress is hidden.");
            var grid = (DataGrid)window.FindName("Jobs");
            var view = (ListCollectionView)grid.ItemsSource;
            var rows = grid.Items.Cast<object>().ToArray();
            var rowType = rows[0].GetType();
            var bulkEdit = (MenuItem)type.GetField("BulkEditAction", Instance)!.GetValue(window)!;
            void CheckBulkVisibility(Visibility expected)
            {
                Call("UpdateDownloadedFileMenu", grid, new RoutedEventArgs());
                if (bulkEdit.Visibility != expected) throw new Exception("Bulk edit visibility does not match selected job count.");
            }
            grid.UnselectAll();
            CheckBulkVisibility(Visibility.Collapsed);
            grid.SelectedItems.Add(rows[0]);
            CheckBulkVisibility(Visibility.Collapsed);
            grid.SelectedItems.Add(rows[1]);
            CheckBulkVisibility(Visibility.Visible);
            grid.UnselectAll();
            CheckBulkVisibility(Visibility.Collapsed);
            var commands = grid.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Commands"));
            if (!commands.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(new object[]
                { "Run before-download commands", "Run after-download commands", "Run setup instructions (except first)" }))
                throw new Exception("Commands menu order is incorrect.");
            Console.WriteLine("PASS: Bulk edit only appears with multiple selections; Commands has no duplicate Install action.");
            Array AsRows(IEnumerable<object> values)
            {
                var list = values.ToArray();
                var result = Array.CreateInstance(rowType, list.Length);
                for (int i = 0; i < list.Length; i++) result.SetValue(list[i], i);
                return result;
            }
            var candidates = (Array)type.GetMethod("OpenFileCandidates", Static)!.Invoke(null, [AsRows(rows.Take(8))])!;
            if (candidates.Length != 1) throw new Exception("Open File did not skip missing files or deduplicate paths.");
            rowType.GetMethod("ReportTransfer")!.Invoke(rows[0], [50]);
            rowType.GetMethod("ReportTransfer")!.Invoke(rows[1], [50]);
            rowType.GetMethod("ReportTransfer")!.Invoke(rows[2], [50]);
            if (((Array)type.GetMethod("OpenFileCandidates", Static)!.Invoke(null, [AsRows(rows.Take(8))])!).Length != 0)
                throw new Exception("Open File included active downloads.");
            Console.WriteLine("PASS: Open File deduplicates paths and skips missing/downloading jobs.");

            var report = rowType.GetMethod("Report")!;
            report.Invoke(rows[30], ["Downloaded update", null]);
            var before = rowType.GetProperty("Result")!.GetValue(rows[30]);
            Call("ReportMissingInstructions", rows[30], null);
            if (!Equals(before, rowType.GetProperty("Result")!.GetValue(rows[30])))
                throw new Exception("Install result overwrote download status.");
            Console.WriteLine("PASS: install-only missing instructions retain download result.");

            var selected = rows[55];
            grid.ScrollIntoView(selected);
            grid.SelectedItem = selected;
            Drain();
            var scroll = (ScrollViewer)type.GetMethod("FindJobScrollViewer", Static)!.Invoke(null, [grid])!;
            var offset = scroll.VerticalOffset;
            if (offset <= 0) throw new Exception("Deletion fixture did not scroll down.");
            ((XElement)rowType.GetProperty("Xml")!.GetValue(selected)!).Remove();
            Call("RemoveJobRows", AsRows([selected]));
            Drain();
            if (!ReferenceEquals(grid.ItemsSource, view) || view.Count != 119 || !ReferenceEquals(grid.SelectedItem, rows[56])
                || Math.Abs(scroll.VerticalOffset - offset) > 1)
                throw new Exception($"Deletion reset the list, selection or viewport (before: {offset}, after: {scroll.VerticalOffset}).");
            Console.WriteLine("PASS: deletion retains list instance, selection and viewport.");
            ((MenuItem)window.FindName("MinimizeToTray")).IsChecked = false;
            Call("EditJobFor", rows[56]);
            Drain();
            var pendingEditor = Application.Current.Windows.OfType<JobEditor>().Single(item => item.Owner == window);
            window.WindowState = WindowState.Minimized;
            Drain();
            pendingEditor.Close();
            Drain();
            if (window.WindowState != WindowState.Minimized)
                throw new Exception("Closing an editor restored an intentionally minimized owner.");
            Console.WriteLine("PASS: closing a modeless job editor respects a minimized owner.");
        }
        finally { window.Close(); }
    }
}














