using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Net;
using System.Net.Http;

namespace Ketarin.Desktop;

internal static class BrowserPageService
{
    private static readonly SemaphoreSlim VerificationGate = new(1);
    private static CoreWebView2Environment? environment;
    private static Task<CoreWebView2Environment>? environmentTask;

    internal static async Task InitializeAsync(WebView2 view, bool allowDownloads = false)
    {
        try
        {
            environmentTask ??= CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(AppContext.BaseDirectory, "WebView2"));
            environment = await environmentTask;
            await view.EnsureCoreWebView2Async(environment);
        }
        catch { environmentTask = null; throw; }
        var core = view.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        // A package/variable retrieval browser has no need for device permissions or
        // launching installed applications through external URL schemes.
        core.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
        };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        if (!allowDownloads) core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || target.Scheme is not ("https" or "http"))
                e.Cancel = true;
        };
    }

    internal static Task<(string? EntityTag, DateTimeOffset? Modified)> DownloadAsync(Uri uri, string destination, CancellationToken token, Action<TransferStatus>? statusProgress) =>
        Application.Current.Dispatcher.InvokeAsync(() => DownloadVisibleAsync(uri, destination, token, statusProgress)).Task.Unwrap();

    private static async Task<(string? EntityTag, DateTimeOffset? Modified)> DownloadVisibleAsync(Uri uri, string destination, CancellationToken token, Action<TransferStatus>? statusProgress)
    {
        using var view = new WebView2();
        var window = new Window { Title = "Browser download", Width = 900, Height = 620, Content = view, ShowInTaskbar = false, ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CoreWebView2DownloadOperation? operation = null;
        var headers = new Dictionary<string, (string? Tag, DateTimeOffset? Date)>(StringComparer.Ordinal);
        var closed = false;
        window.Closed += (_, _) => { closed = true; done.TrySetCanceled(); };
        try
        {
            token.ThrowIfCancellationRequested();
            window.Show();
            await InitializeAsync(view, allowDownloads: true);
            view.CoreWebView2.WebResourceResponseReceived += (_, e) =>
            {
                if (e.Response.StatusCode != 200) return;
                var h = e.Response.Headers;
                var tag = h.Contains("ETag") ? h.GetHeader("ETag") : null;
                DateTimeOffset? date = h.Contains("Last-Modified") && DateTimeOffset.TryParse(h.GetHeader("Last-Modified"), out var modified) ? modified : null;
                headers[e.Request.Uri] = (tag, date);
            };
            var expectedDownload = uri.AbsoluteUri;
            view.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (e.IsRedirected) expectedDownload = e.Uri;
            };
            view.CoreWebView2.DownloadStarting += (_, e) =>
            {
                using var deferral = e.GetDeferral();
                if (operation is not null || !string.Equals(e.DownloadOperation.Uri, expectedDownload, StringComparison.Ordinal))
                { e.Cancel = true; return; }
                e.ResultFilePath = destination;
                e.Handled = true;
                operation = e.DownloadOperation;
                void ReportBytes(bool restarted = false) => statusProgress?.Invoke(new(TransferPhase.Downloading, operation.BytesReceived,
                    operation.TotalBytesToReceive is > 0 and <= long.MaxValue ? (long?)operation.TotalBytesToReceive : null) { Restarted = restarted });
                operation.BytesReceivedChanged += (_, _) => ReportBytes();
                ReportBytes(restarted: true);
                void ReportState()
                {
                    if (operation.State == CoreWebView2DownloadState.Completed) done.TrySetResult(true);
                    if (operation.State == CoreWebView2DownloadState.Interrupted)
                        done.TrySetException(new IOException($"Browser download interrupted ({operation.InterruptReason})."));
                }
                operation.StateChanged += (_, _) => ReportState();
                ReportState();
            };
            view.CoreWebView2.NavigationCompleted += (_, e) =>
            {
                if (operation is null && e.HttpStatusCode >= 400)
                    done.TrySetException(new IOException($"Browser download failed (HTTP {e.HttpStatusCode}): {DownloadRequest.SafeDisplayUrl(uri)}. Verify access in browser preview and retry."));
            };
            view.CoreWebView2.Navigate(uri.AbsoluteUri);
            await done.Task.WaitAsync(token);
            return operation is not null && headers.TryGetValue(operation.Uri, out var metadata) ? metadata : (null, null);
        }
        finally
        {
            // Cancellation can race with the runtime disposing its native download object.
            // Cleanup must not replace the real transfer error or cancellation result.
            try
            {
                if (!closed && operation?.State == CoreWebView2DownloadState.InProgress) operation.Cancel();
            }
            catch (InvalidOperationException) { }
            finally { if (!closed) window.Close(); }
        }
    }

    private sealed class MetadataContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    internal static async Task<HttpResponseMessage> ProbeAsync(Uri uri, TimeSpan timeout, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        try { return await Application.Current.Dispatcher.InvokeAsync(() => ProbeOnUiAsync(uri, deadline.Token)).Task.Unwrap(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException($"Browser metadata timed out: {DownloadRequest.SafeDisplayUrl(uri)}"); }
    }

    private static async Task<HttpResponseMessage> ProbeOnUiAsync(Uri uri, CancellationToken token)
    {
        using var view = new WebView2();
        var window = new Window { Content = view, Width = 800, Height = 600, ShowInTaskbar = false,
            ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            token.ThrowIfCancellationRequested();
            window.Show();
            await InitializeAsync(view);
            var core = view.CoreWebView2;
            var expected = uri.AbsoluteUri;
            var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationStarting += (_, e) => expected = e.Uri;
            core.WebResourceResponseReceived += (_, e) =>
            {
                if (completion.Task.IsCompleted || !string.Equals(e.Request.Uri, expected, StringComparison.Ordinal)) return;
                var status = e.Response.StatusCode;
                if (status is >= 300 and < 400) return;
                var response = new HttpResponseMessage((HttpStatusCode)status)
                { Content = new MetadataContent(), RequestMessage = new HttpRequestMessage(HttpMethod.Get, e.Request.Uri) };
                foreach (var header in e.Response.Headers)
                {
                    if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                        response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                if (!e.Response.Headers.Contains("Content-Length")) response.Content.Headers.ContentLength = null;
                if (!completion.TrySetResult(response)) response.Dispose();
            };
            core.NavigateWithWebResourceRequest(environment!.CreateWebResourceRequest(uri.AbsoluteUri, "GET", null, "Range: bytes=0-0\r\n"));
            return await completion.Task.WaitAsync(token);
        }
        finally { window.Close(); }
    }

    internal static async Task<string> ReadAsync(Uri uri, int delay, TimeSpan maxTime, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(maxTime);
        try
        {
            return await Application.Current.Dispatcher.InvokeAsync(() => RenderAsync(uri, delay, timeout.Token)).Task.Unwrap();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"Browser page timed out: {DownloadRequest.SafeDisplayUrl(uri)}");
        }
    }

    private static async Task<string> RenderAsync(Uri uri, int delay, CancellationToken token)
    {
        using var view = new WebView2();
        var window = new Window { Content = view, Width = 800, Height = 600, ShowInTaskbar = false,
            ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            token.ThrowIfCancellationRequested();
            window.Show();
            await InitializeAsync(view);
            token.ThrowIfCancellationRequested();
            var core = view.CoreWebView2;
            var completed = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            CoreWebView2NavigationCompletedEventArgs? latestNavigation = null;
            core.NavigationStarting += (_, _) => latestNavigation = null;
            core.NavigationCompleted += (_, e) => { latestNavigation = e; completed.TrySetResult(e); };
            core.Navigate(uri.AbsoluteUri);
            var result = await completed.Task.WaitAsync(token);
            if (result.HttpStatusCode == 403)
            {
                // Do not extract from access-denied pages. A visible, user-confirmed
                // session is required before accepting a subsequent successful page.
                core.Stop();
                await VerificationGate.WaitAsync(token);
                try
                {
                    var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    
                    var layout = new DockPanel();
                    var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                    var skip = new Button { Content = "Skip job", Margin = new Thickness(8) };
                    var resume = new Button { Content = "Continue", Margin = new Thickness(8) };
                    var reload = new Button { Content = "Reload", Margin = new Thickness(8) };
                    var status = new TextBlock { Text = "Verify access in the browser, then click Continue.", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
                    buttons.Children.Add(skip);
                    buttons.Children.Add(reload);
                    buttons.Children.Add(resume);
                    DockPanel.SetDock(buttons, Dock.Bottom);
                    DockPanel.SetDock(status, Dock.Bottom);
                    layout.Children.Add(buttons);
                    layout.Children.Add(status);
                    window.Content = null;
                    layout.Children.Add(view);
                    window.Content = layout;
                    window.Title = "Browser verification � " + uri.Host;
                    window.Left = Math.Max(0, (SystemParameters.WorkArea.Width - window.Width) / 2);
                    window.Top = Math.Max(0, (SystemParameters.WorkArea.Height - window.Height) / 2);
                    window.ShowInTaskbar = true;
                    window.Activate();
                    reload.Click += (_, _) => { latestNavigation = null; core.Navigate(uri.AbsoluteUri); };
                    window.Closed += (_, _) => decision.TrySetResult(false);
                    skip.Click += (_, _) => decision.TrySetResult(false);
                    resume.Click += (_, _) =>
                    {
                        if (latestNavigation is not { IsSuccess: true } latest || latest.HttpStatusCode >= 400)
                        {
                            status.Text = "The page has not loaded successfully. Verify access before continuing.";
                            return;
                        }
                        decision.TrySetResult(true);
                    };
                    if (!await decision.Task.WaitAsync(token))
                        throw new IOException($"Browser verification skipped: {DownloadRequest.SafeDisplayUrl(uri)}");
                    result = latestNavigation!;
                }
                finally { VerificationGate.Release(); }
            }
            if (!result.IsSuccess || result.HttpStatusCode >= 400)
                throw new IOException($"Browser navigation failed (HTTP {result.HttpStatusCode}, {result.WebErrorStatus}): {DownloadRequest.SafeDisplayUrl(uri)}");
            await Task.Delay(TimeSpan.FromSeconds(delay), token);
            var json = await core.ExecuteScriptAsync("document.documentElement.outerHTML").WaitAsync(token);
            return JsonSerializer.Deserialize<string>(json) ?? throw new IOException($"Browser returned no HTML: {DownloadRequest.SafeDisplayUrl(uri)}");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            throw new InvalidOperationException("Microsoft Edge WebView2 Runtime is not installed. Install it or use standard HTTP retrieval.");
        }
        finally { window.Close(); }
    }
}


