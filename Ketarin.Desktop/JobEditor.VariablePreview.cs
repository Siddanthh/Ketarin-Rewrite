using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class JobEditor
{
    private XElement CreatePreviewJob(XElement job)
    {
        var workspace = new XDocument(new XElement("Jobs", job,
            WorkspaceDefaults.Section(editorWorkspace, "DownloadSettings"),
            new XElement("GlobalVariables", SharedVariables.ForWorkspace(editorWorkspace, VariableCategory))));
        WorkspaceProxy.Attach(workspace, editorWorkspace?.Document?.Annotation<WorkspaceProxy>()?.Proxy);
        return workspace.Root!.Element("ApplicationJob")!;
    }

    private void InitializeVariableUrlSuggestions()
    {
        InitializeSuggestions(VariableUrl, VariableUrlSuggestions, SavedVariableUrls, prefix => Task.FromResult(
            (editorWorkspace?.Elements("ApplicationJob").Elements("Variables").Elements("item") ?? [])
                .Concat(SharedVariables.ForWorkspace(editorWorkspace, VariableCategory))
                .Select(item => (string?)item.Element("value")?.Element("UrlVariable")?.Element("Url"))
                .OfType<string>().Concat(variableRows.Select(row => row.Url))
                .Where(url => url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(url, prefix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).Take(30).ToArray()));
    }

    private static void InitializeSuggestions(TextBox input, Popup popup, ListBox choices,
        Func<string, Task<string[]>> match, bool debounce = false)
    {
        var revision = 0;
        void Close()
        {
            revision++;
            popup.IsOpen = false;
        }

        async Task Suggest(bool selectFirst)
        {
            Close();
            var requested = revision;
            var prefix = input.Text;
            if (prefix.Length == 0 || TryVariablePrefix(input, out _, out _))
                return;
            if (debounce && !selectFirst)
                await Task.Delay(150);
            if (requested != revision)
                return;
            var matches = await match(prefix);
            if (requested != revision)
                return;
            choices.ItemsSource = matches;
            choices.SelectedIndex = selectFirst && matches.Length > 0 ? 0 : -1;
            popup.IsOpen = matches.Length > 0;
        }

        void Choose(string value)
        {
            input.SetCurrentValue(TextBox.TextProperty, value);
            input.CaretIndex = value.Length;
            Close();
        }

        input.TextChanged += async (_, _) =>
        {
            if (input.IsKeyboardFocused)
                await Suggest(selectFirst: false);
        };
        input.LostKeyboardFocus += (_, _) => Close();
        input.Unloaded += (_, _) => Close();
        input.PreviewKeyDown += async (sender, args) =>
        {
            if (TryVariablePrefix(input, out _, out _)) { Close(); return; }
            if (!popup.IsOpen)
            {
                if (args.Key == Key.Down)
                {
                    args.Handled = true;
                    await Suggest(selectFirst: true);
                }
                return;
            }
            switch (args.Key)
            {
                case Key.Up:
                case Key.Down:
                    var step = args.Key == Key.Up ? -1 : 1;
                    choices.SelectedIndex = Math.Clamp(choices.SelectedIndex + step, 0, choices.Items.Count - 1);
                    choices.ScrollIntoView(choices.SelectedItem);
                    break;
                case Key.Enter when choices.SelectedItem is string value:
                    Choose(value);
                    break;
                case Key.Escape:
                    Close();
                    break;
                default:
                    return;
            }
            args.Handled = true;
        };
        choices.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject target &&
                ItemsControl.ContainerFromElement(choices, target) is ListBoxItem { Content: string value })
            {
                Choose(value);
                args.Handled = true;
            }
        };
    }

    private void InitializeVariablePreview()
    {
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        // Only fetched GET pages are shared; pasted text belongs to its own variable.
        var cachedPages = new Dictionary<(string Url, bool Browser, int Delay, string Headers), string>();
        var recheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        Closed += (_, _) =>
        {
            recheck.Stop();
            cancellation.Cancel();
            cancellation.Dispose();
            cachedPages.Clear();
        };

        var page = new TextBox
        {
            Name = "VariablePage",
            IsReadOnly = true, AcceptsReturn = true,
            IsInactiveSelectionHighlightEnabled = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        // WPF can draw selection above the glyphs; a fully opaque brush hides them.
        page.SelectionOpacity = 0.55;
        page.SelectionBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x80, 0x80, 0x80));
        page.SelectionTextBrush = System.Windows.Media.Brushes.White;
        var status = new TextBlock { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var highlight = new VariableMatchHighlight(page);
        var matchRevision = 0;
        var selectionRevision = 0;
        void ResetMatch()
        {
            matchRevision++;
            highlight.Clear();
            VariableRegex.ClearValue(BorderBrushProperty);
        }
        page.Loaded += (_, _) =>
        {
            var layer = AdornerLayer.GetAdornerLayer(page);
            if (layer is not null && layer.GetAdorners(page)?.Contains(highlight) != true)
                layer.Add(highlight);
        };
        page.TextChanged += (_, _) => ResetMatch();
        var search = PreviewSearch;
        var toolbar = new WrapPanel();
        var layout = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        layout.Children.Add(toolbar);
        layout.Children.Add(status);
        layout.Children.Add(page);
        VariablePreviewHost.Content = layout;

        // Keep the loaded response while editing the selected variable.
        bool pageCurrent = false;
        bool busy = false;
        bool refreshingMatch = false;
        CancellationTokenSource? pageLoad = null;
        VariableRow? selected = null;
        Window? browserWindow = null;
        var browserItem = new MenuItem { Header = "Show in _browser preview", IsCheckable = true };
        void QueueMatch(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(VariableRow.Url) or nameof(VariableRow.PostData) or nameof(VariableRow.UseBrowser) or nameof(VariableRow.BrowserDelay))
            {
                selected!.PastedPreviewPage = null;
                pageCurrent = false;
                pageLoad?.Cancel();
                recheck.Stop();
                page.Clear();
                status.Text = "Load the source page or paste response text.";
                return;
            }
            if (args.PropertyName is nameof(VariableRow.Regex) or nameof(VariableRow.RightToLeft) or nameof(VariableRow.RegexMatchIndex)
                or nameof(VariableRow.Start) or nameof(VariableRow.End) or nameof(VariableRow.Type) or nameof(VariableRow.SelectorExpression) or nameof(VariableRow.JsonPathExpression) or nameof(VariableRow.SelectorAttribute))
            {
                ResetMatch();
                recheck.Stop();
                if (page.Text.Length > 0)
                    recheck.Start();
            }
        }
        void SelectionChanged()
        {
            var row = VariableList.SelectedItem as VariableRow;
            if (ReferenceEquals(selected, row))
                return;
            selectionRevision++;
            pageLoad?.Cancel();
            ResetMatch();
            if (selected is not null)
                selected.PropertyChanged -= QueueMatch;
            selected = row;
            if (selected is not null)
                selected.PropertyChanged += QueueMatch;
            recheck.Stop();
            pageCurrent = false;
            if (row?.PastedPreviewPage is { } previous && previous.Url == row.Url && previous.PostData == row.PostData)
            {
                pageCurrent = true;
                page.Text = previous.Text;
                status.Text = "Using pasted response text.";
                recheck.Start();
            }
            else
            {
                page.Clear();
                status.Text = row is null ? "" : "Load the source page or paste response text.";
            }
            layout.IsEnabled = row is not null;
            ScheduleAutoLoad();
        }
        void StepMatchNumber(int delta)
        {
            if (selected is not { } row) return;
            if (!JobVariables.TryRegexMatchIndex(row.RegexMatchIndex, out var index))
                row.RegexMatchIndex = "1";
            else
                row.RegexMatchIndex = Math.Clamp((long)index + delta, 1, int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        RegexMatchUp.Click += (_, _) => StepMatchNumber(1);
        RegexMatchDown.Click += (_, _) => StepMatchNumber(-1);
        layout.IsEnabled = false;
        VariableList.SelectionChanged += (_, _) => SelectionChanged();
        SelectionChanged();

        XElement PreviewJob()
        {
            UpdateFields();
            return CreatePreviewJob(new XElement(Job));
        }

        async Task Run(Func<VariableRow, Task> action, bool passiveMatch = false)
        {
            if (busy || passiveMatch && refreshingMatch || selected is not { } row)
                return;
            var startingSelection = selectionRevision;
            if (passiveMatch)
                refreshingMatch = true;
            else
            {
                busy = true;
                toolbar.IsEnabled = false;
                LoadVariablePage.IsEnabled = false;
                GoToPreviewMatch.IsEnabled = false;
            }
            try { await action(row); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException
                or ArgumentException or OperationCanceledException or TimeoutException or InvalidOperationException or System.Runtime.InteropServices.ExternalException
                or System.ComponentModel.Win32Exception)
            {
                if (ReferenceEquals(selected, row))
                    status.Text = error.Message;
            }
            finally
            {
                if (passiveMatch)
                    refreshingMatch = false;
                else
                {
                    busy = false;
                    toolbar.IsEnabled = true;
                    LoadVariablePage.IsEnabled = true;
                    GoToPreviewMatch.IsEnabled = true;
                }
                if (startingSelection != selectionRevision)
                    ScheduleAutoLoad();
            }
        }

        void SelectText(int start, int length, bool focus = true)
        {
            page.Select(start, length);
            page.ScrollToLine(page.GetLineIndexFromCharacterIndex(start));
            if (focus)
                page.Focus();
        }

        async Task Match(VariableRow row, bool copy, bool navigate = true, bool focus = true)
        {
            ResetMatch();
            if (page.Text.Length == 0 || row.Type == "Textual")
                return;
            var response = page.Text;
            JobVariables.VariableExtraction extraction;
            if (row.Type == "StartEnd")
            {
                if (row.Start.Length == 0 || row.End.Length == 0
                    || JobVariables.TryExtractBetween(row.Variable, response) is not { } delimited)
                {
                    var marker = row.Start.Length == 0 ? -1 : response.IndexOf(row.Start, StringComparison.Ordinal);
                    if (marker >= 0)
                        highlight.Mark(marker + row.Start.Length, 0, row.Start.Length, 0);
                    status.Text = row.Start.Length == 0 || row.End.Length == 0
                        ? "Set both start and end markers."
                        : "Could not find the delimiters.";
                    return;
                }
                extraction = delimited;
            }
            else if (row.Type is "CssSelector" or "JsonPath")
            {
                if (string.IsNullOrWhiteSpace(row.StructuredExpression)) { status.Text = "Enter a selector or JSONPath expression."; return; }
                try
                {
                    var definition = new XElement(row.Variable);
                    var type = row.Type;
                    var expression = row.StructuredExpression;
                    using var client = JobVariables.CreateClient(PreviewJob());
                    expression = await new JobVariables(client, PreviewJob(), _ => { }).ExpandAsync(expression, token, keepUnknown: true);
                    var value = await Task.Run(() => StructuredExtraction.Extract(type, definition, response, expression), token);
                    status.Text = value is null ? "No match." : $"Match ({value.Length:N0} characters)  {value[..Math.Min(value.Length, 120)]}";
                    if (value is not null)
                    {
                        var index = response.IndexOf(value, StringComparison.Ordinal);
                        if (index >= 0 && value.Length > 0) { highlight.Mark(index, value.Length, 0, 0); if (navigate) SelectText(index, value.Length, focus); }
                        if (copy && value.Length > 0) Clipboard.SetText(value);
                    }
                }
                catch (InvalidDataException error) { status.Text = error.Message; }
                return;
            }
            else if (row.Type == "RegularExpression")
            {
                var job = PreviewJob();
                var revision = matchRevision;
                var name = row.Name;
                var definition = new XElement(row.Variable);
                using var client = JobVariables.CreateClient(job);
                var variables = new JobVariables(client, job, _ => { });
                bool IsCurrent() => !token.IsCancellationRequested && revision == matchRevision;
                try
                {
                    var result = await Task.Run(() => variables.ExtractRegexAsync(name, definition, response, token, preview: true), token);
                    if (!IsCurrent())
                        return;
                    if (result is not { } regexMatch)
                    {
                        status.Text = "No match.";
                        return;
                    }
                    extraction = regexMatch;
                }
                catch (InvalidDataException error)
                {
                    if (IsCurrent())
                    {
                        if (error.InnerException is RegexParseException or RegexMatchTimeoutException)
                            VariableRegex.SetCurrentValue(BorderBrushProperty, System.Windows.Media.Brushes.OrangeRed);
                        status.Text = error.Message;
                    }
                    return;
                }
            }
            else
                return;
            var (start, length, prefix, suffix) = extraction;
            highlight.Mark(start, length, prefix, suffix);
            if (navigate && length > 0)
                SelectText(start, length, focus);
            if (copy && length > 0)
                Clipboard.SetText(response.Substring(start, length));
            status.Text = length == 0 ? "Match contains no extracted text."
                : $"Match ({length:N0} characters)  {response.Substring(start, Math.Min(length, 80))}";
        }
        recheck.Tick += async (_, _) =>
        {
            if (busy || refreshingMatch)
                return;
            recheck.Stop();
            await Run(row => Match(row, copy: false, navigate: false), passiveMatch: true);
        };

        async Task Load(VariableRow row, bool focus, bool allowCache = false)
        {
            if (string.IsNullOrWhiteSpace(row.Url))
            {
                status.Text = "Enter a source URL first.";
                return;
            }
            status.Text = "Loading page…";
            pageCurrent = false;
            var job = PreviewJob();
            var (url, postData) = (row.Url, row.PostData);
            using var client = JobVariables.CreateClient(job);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            pageLoad = request;
            LoadVariablePage.Content = "_Cancel";
            LoadVariablePage.IsEnabled = true;
            try
            {
                var variables = new JobVariables(client, job, _ => { });
                using var pageRequest = await variables.CreatePreviewRequestAsync(url, postData, request.Token);
                var window = browserWindow;
                var navigation = window is null
                    ? ((Uri Url, byte[]? Body)?)null
                    : await BrowserRequest(pageRequest, request.Token);
                var browser = JobVariables.UseBrowserForVariable(job, row.Variable, row.Name);
                var delay = browser ? row.BrowserDelay : 0;
                var cache = JobVariables.CacheFetchedPages && pageRequest.Method == HttpMethod.Get;
                var key = (pageRequest.RequestUri!.AbsoluteUri, browser, delay, client.DefaultRequestHeaders.ToString() + pageRequest.Headers.ToString());
                if (!JobVariables.CacheFetchedPages) cachedPages.Clear();
                string? response = null;
                var reused = cache && allowCache && cachedPages.TryGetValue(key, out response);
                if (!reused)
                {
                    cachedPages.Remove(key);
                    response = browser
                        ? await variables.ReadBrowserPageAsync(pageRequest, delay, request.Token)
                        : await variables.ReadPreviewPageAsync(pageRequest, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (cache && JobVariables.CacheFetchedPages)
                    {
                        // Bound the session cache; large pages remain available in the current view.
                        if (response.Length <= 2 * 1024 * 1024)
                        {
                            if (cachedPages.Count >= 12) cachedPages.Remove(cachedPages.Keys.First());
                            cachedPages[key] = response;
                        }
                    }
                }
                request.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(selected, row) || row.Url != url || row.PostData != postData)
                    return;
                row.PastedPreviewPage = null;
                pageCurrent = true;
                page.Text = response!;
                status.Text = $"Loaded {response!.Length:N0} characters{(reused ? " (cached)" : "")}.";
                if (window is not null && ReferenceEquals(window, browserWindow) && navigation is { } target)
                    NavigateBrowser(window, target);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(selected, row) && row.Url == url && row.PostData == postData)
                    status.Text = "Page load canceled.";
                return;
            }
            finally
            {
                pageLoad = null;
                LoadVariablePage.Content = "_Load";
                LoadVariablePage.IsEnabled = false;
            }
            if (row.Type == "RegularExpression" && row.Regex.Length > 0
                || row.Type == "StartEnd" && row.Start.Length > 0 || row.Type is "CssSelector" or "JsonPath" && row.StructuredExpression.Length > 0)
                await Match(row, copy: false, navigate: true, focus);
        }

        void ScheduleAutoLoad()
        {
            if (!VariableList.IsVisible || !VariableList.IsEnabled || selected is not { } row
                || row.Type == "Textual" || string.IsNullOrWhiteSpace(row.Url))
                return;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (token.IsCancellationRequested || busy || !ReferenceEquals(selected, row)
                    || !VariableList.IsVisible || !VariableList.IsEnabled)
                    return;
                if (pageCurrent)
                {
                    if (page.Text.Length > 0 && (row.Type == "RegularExpression" && row.Regex.Length > 0
                        || row.Type == "StartEnd" && row.Start.Length > 0 || row.Type is "CssSelector" or "JsonPath" && row.StructuredExpression.Length > 0))
                        await Run(current => Match(current, copy: false, focus: false), passiveMatch: true);
                    return;
                }
                await Run(row => Load(row, focus: false, allowCache: true));
            }, DispatcherPriority.Background);
        }
        EditorTabs.SelectionChanged += (_, args) =>
        {
            if (args.Source == EditorTabs)
                ScheduleAutoLoad();
        };
        Loaded += (_, _) => ScheduleAutoLoad();
        VariableList.IsVisibleChanged += (_, _) => ScheduleAutoLoad();
        VariableList.IsEnabledChanged += (_, _) => ScheduleAutoLoad();

        void FindMatch(int direction)
        {
            if (search.Text.Length == 0) return;
            var result = FindPreviewMatch(page.Text, search.Text, page.SelectionStart, page.SelectionLength, direction);
            if (result < 0) status.Text = "Text not found.";
            else SelectText(result, search.Text.Length);
        }

        navigatePreviewSearch = (direction, origin) =>
        {
            if (search.Text.Length == 0 ||
                !(ContextNavigation.IsInside(search, origin) || ContextNavigation.IsInside(page, origin) ||
                  search.IsKeyboardFocusWithin || page.IsKeyboardFocusWithin))
                return false;
            FindMatch(direction);
            return true;
        };
        void UseMarker(bool start)
        {
            if (selected is not { } row || page.SelectionLength == 0)
                return;
            if (start)
                row.Start = page.SelectedText;
            else
                row.End = page.SelectedText;
            row.Type = "StartEnd";
            status.Text = start ? "Start marker set." : "End marker set.";
        }

        Button AddButton(string label, RoutedEventHandler handler)
        {
            var button = new Button { Content = label };
            button.Click += handler;
            toolbar.Children.Add(button);
            return button;
        }

        LoadVariablePage.Click += async (_, _) =>
        {
            if (pageLoad is { } request)
                request.Cancel();
            else
                await Run(row => Load(row, focus: true));
        };
        FindInPreview.Click += (_, _) => FindMatch(1);
        GoToPreviewMatch.Click += async (_, _) => await Run(row => Match(row, copy: false));
        foreach (var marker in new[] { AddButton("Use as start", (_, _) => UseMarker(start: true)),
                     AddButton("Use as end", (_, _) => UseMarker(start: false)) })
        {
            marker.SetBinding(DataContextProperty, new System.Windows.Data.Binding("SelectedItem") { Source = VariableList });
            var style = new Style(typeof(Button), (Style)FindResource(typeof(Button)));
            style.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
            var startEnd = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(VariableRow.Type)), Value = "StartEnd" };
            startEnd.Setters.Add(new Setter(VisibilityProperty, Visibility.Visible));
            style.Triggers.Add(startEnd);
            marker.Style = style;
        }
        VariableUrl.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter)
                return;
            args.Handled = true;
            await Run(row => Load(row, focus: true));
        };
        search.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter)
                return;
            args.Handled = true;
            FindMatch(1);
        };
        VariableEditorBody.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None)
                return;
            if (args.Key == Key.F2 && selected is not null)
            {
                args.Handled = true;
                VariableName.Focus();
                VariableName.SelectAll();
            }
            else if (args.Key == Key.Enter && VariableList.Items.IsEmpty)
            {
                args.Handled = true;
                AddVariable(VariableList, args);
            }
        };
        var goToMatch = new RoutedCommand("GoToVariableMatch", typeof(JobEditor));
        VariableEditorBody.InputBindings.Add(new KeyBinding(goToMatch, Key.G, ModifierKeys.Control));
        VariableEditorBody.CommandBindings.Add(new CommandBinding(goToMatch, async (_, _) =>
            await Run(row => Match(row, copy: false))));
        page.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control)
                return;
            if (args.Key == Key.F)
            {
                args.Handled = true;
                search.Focus();
                search.SelectAll();
            }
        };

        var menu = new ContextMenu();
        void AddMenu(string label, RoutedEventHandler handler)
        {
            var item = new MenuItem { Header = label };
            item.Click += handler;
            menu.Items.Add(item);
        }

        AddMenu("_Copy", async (_, _) => await Run(_ =>
        {
            if (page.SelectionLength > 0)
                Clipboard.SetText(page.SelectedText);
            return Task.CompletedTask;
        }));
        AddMenu("_Paste", async (_, _) => await Run(row =>
        {
            if (Clipboard.ContainsText())
            {
                page.Text = Clipboard.GetText();
                row.PastedPreviewPage = (row.Url, row.PostData, page.Text);
                pageCurrent = true;
                status.Text = "Using pasted response text.";
                recheck.Start();
            }
            return Task.CompletedTask;
        }));
        var generateRegex = new MenuItem { Header = "Create _regular expression from selection" };
        generateRegex.Click += async (_, _) => await Run(async row =>
        {
            if (page.SelectionLength == 0)
                return;
            var expression = RegexSuggestion.Create(page.Text, page.SelectionStart, page.SelectionLength);
            VariableRegex.Focus();
            VariableRegex.SelectAll();
            VariableRegex.SelectedText = expression;
            row.Regex = expression;
            row.RightToLeft = false;
            row.Type = "RegularExpression";
            await Match(row, copy: false);
        });
        menu.Items.Add(generateRegex);
        AddMenu("Copy _match", async (_, _) => await Run(row => Match(row, copy: true, navigate: false)));
        AddMenu("_Go to match", async (_, _) => await Run(row => Match(row, copy: false)));
        menu.Items.Add(new Separator());
        static async Task<(Uri Url, byte[]? Body)> BrowserRequest(HttpRequestMessage request, CancellationToken navigationToken) =>
            (request.RequestUri!, request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(navigationToken));

        static void NavigateBrowser(Window window, (Uri Url, byte[]? Body) request)
        {
            try
            {
                if (window.Content is Microsoft.Web.WebView2.Wpf.WebView2 view)
                {
                    if (request.Body is not null) throw new InvalidOperationException("WebView2 preview currently supports GET only.");
                    view.CoreWebView2.Navigate(request.Url.AbsoluteUri);
                }
                else ((WebBrowser)window.Content).Navigate(request.Url, null, request.Body,
                    request.Body is null ? null : "Content-Type: application/x-www-form-urlencoded\r\n");
            }
            catch
            {
                window.Close();
                throw;
            }
        }

        browserItem.Click += async (_, _) =>
        {
            if (browserWindow is { } existing)
            {
                existing.Close();
                return;
            }
            browserItem.IsChecked = false;
            await Run(async row =>
            {
                var job = PreviewJob();
                using var client = JobVariables.CreateClient(job);
                var (url, postData) = (row.Url, row.PostData);
                using var request = await new JobVariables(client, job, _ => { }).CreatePreviewRequestAsync(url, postData, token);
                var navigation = await BrowserRequest(request, token);
                if (token.IsCancellationRequested || !ReferenceEquals(row, selected) || row.Url != url || row.PostData != postData)
                    return;
                if (JobVariables.UseBrowserForVariable(job, row.Variable, row.Name))
                {
                    var webView = new Microsoft.Web.WebView2.Wpf.WebView2();
                    var modernWindow = new Window { Title = "WebView2 preview", Owner = VariableWindow, Content = webView,
                        Width = 900, Height = 620, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
                    DialogLayout.RememberSize(modernWindow, "WebView2Preview");
                    modernWindow.Closed += (_, _) => { webView.Dispose(); browserWindow = null; browserItem.IsChecked = false; };
                    browserWindow = modernWindow;
                    modernWindow.Show();
                    try
                    {
                        await BrowserPageService.InitializeAsync(webView);
                        NavigateBrowser(modernWindow, navigation);
                        browserItem.IsChecked = true;
                    }
                    catch { modernWindow.Close(); throw; }
                    return;
                }
                var browser = new WebBrowser();
                var window = new Window { Title = "Browser preview", Owner = VariableWindow, Content = browser,
                    Width = 900, Height = 620, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
                DialogLayout.RememberSize(window, "BrowserPreview");
                browser.Navigating += (_, args) =>
                {
                    if (args.Uri is { } uri && (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https")))
                        args.Cancel = true;
                };
                window.Closed += (_, _) =>
                {
                    browser.Dispose();
                    browserWindow = null;
                    browserItem.IsChecked = false;
                };
                browserWindow = window;
                window.Show();
                browserItem.IsChecked = true;
                NavigateBrowser(window, navigation);
                if (ReferenceEquals(window, browserWindow))
                    window.Activate();
            });
        };
        menu.Items.Add(browserItem);
        var wrap = new MenuItem { Header = "_Wrap lines", IsCheckable = true };
        wrap.Checked += (_, _) => SetWrap(true);
        wrap.Unchecked += (_, _) => SetWrap(false);
        menu.Items.Add(wrap);
        applyPreviewWrap = enabled => { wrap.IsChecked = enabled; SetWrap(enabled); };
        menu.Opened += (_, _) => generateRegex.IsEnabled = selected is not null && page.SelectionLength > 0;
        page.ContextMenu = menu;

        void SetWrap(bool enabled)
        {
            page.TextWrapping = enabled ? TextWrapping.Wrap : TextWrapping.NoWrap;
            page.HorizontalScrollBarVisibility = enabled ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (viewPreferences is { } settings && settings.WrapVariablePreview != enabled)
            {
                settings.WrapVariablePreview = enabled;
                saveViewPreferences?.Invoke();
            }
        }
    }

    private void EditVariablePostData(object sender, RoutedEventArgs e)
    {
        if (VariableList.SelectedItem is not VariableRow row)
            return;
        var fields = new ObservableCollection<PostField>(JobVariables.ParsePostFields(row.PostData)
            .Select(field => new PostField { Name = field.Name, Value = field.Value }));
        var grid = new DataGrid
        {
            Name = "PostFieldsGrid", ItemsSource = fields, AutoGenerateColumns = false,
            CanUserAddRows = true, CanUserDeleteRows = true,
            Margin = new Thickness(0, 0, 0, 8),
        };
        foreach (var column in new[] { nameof(PostField.Name), nameof(PostField.Value) })
            grid.Columns.Add(new DataGridTextColumn { Header = column, Binding = new System.Windows.Data.Binding(column),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Apply", IsDefault = true };
        actions.Children.Add(save);
        actions.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        layout.Children.Add(grid);
        var dialog = new Window
        {
            Title = "POST data", Owner = VariableWindow, Width = 475, Height = 320, Content = layout,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        DialogLayout.RememberSize(dialog, "PostData");
        save.Click += (_, _) =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            row.PostData = string.Join('&', fields.Select(field =>
                $"{System.Web.HttpUtility.UrlEncode(field.Name)}={System.Web.HttpUtility.UrlEncode(field.Value)}"));
            dialog.DialogResult = true;
        };
        dialog.ShowDialog();
    }

    private sealed class PostField
    {
        public PostField() { }
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }
}






