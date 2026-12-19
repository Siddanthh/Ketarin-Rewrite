using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private async void CopyResolvedDownloadUrl(object sender, RoutedEventArgs e)
    {
        if (operation is not null || Selected is not { } row) return;
        await RunAsync(async token =>
        {
            var preview = Ketarin.ApplicationJob.Snapshot(row.Xml).Element("ApplicationJob")!;
            using var client = JobVariables.CreateClient(preview);
            var variables = new JobVariables(client, preview, forUpdate: true);
            var url = await variables.ResolveDownloadAsync(token);
            Clipboard.SetText(url.AbsoluteUri);
            return "Resolved download URL copied";
        });
    }

    private void ShowDownloadInformation(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var path = BackupFile.PreviousPath(row.Xml);
        var lines = new List<string>
        {
            $"Application: {row.Name}",
            $"Source: {row.Source}",
            $"Version: {row.Version}",
            $"Configured destination: {row.Target}",
            $"Saved file: {path ?? "(none recorded)"}",
            $"Saved file size: {row.SizeLabel}",
            $"Last updated: {row.LastUpdated?.ToString("g") ?? "(unknown)"}",
        };
        if (!string.IsNullOrWhiteSpace(path) && !File.Exists(path)) lines.Add("Saved file is missing.");
        if (!string.IsNullOrWhiteSpace(path) && JobDatabase.ReadDownloadState(row.Xml, path) is { } metadata)
        {
            try
            {
                using var json = JsonDocument.Parse(metadata);
                foreach (var (property, label) in new[] { ("FileHash", "Recorded SHA-256"), ("ETag", "Recorded ETag"), ("LastModified", "Remote modification date") })
                    if (json.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String)
                        lines.Add($"{label}: {value.GetString()}");
            }
            catch (JsonException) { lines.Add("Recorded download metadata could not be read."); }
        }

        var content = new TextBox { Text = string.Join(Environment.NewLine, lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 180 };
        var refresh = new Button { Content = "Resolve current source", IsEnabled = operation is null };
        var close = new Button { Content = "Close", IsCancel = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(refresh);
        actions.Children.Add(close);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(content);
        var dialog = new Window { Title = "Download information", Owner = UiOwner, Content = panel, Width = 620, Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        DialogLayout.RememberSize(dialog, "DownloadInformation");
        close.Click += (_, _) => dialog.Close();
        var cancellation = new CancellationTokenSource();
        bool resolving = false;
        dialog.Closed += (_, _) => { cancellation.Cancel(); if (!resolving) cancellation.Dispose(); };
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            resolving = true;
            try
            {
                // Use a detached copy: no commands, downloads or changes to the saved job.
                var preview = Ketarin.ApplicationJob.Snapshot(row.Xml).Element("ApplicationJob")!;
                var plan = await TargetPathPreview.PlanAsync(preview, backupPath, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                var remote = new List<string> { "", "Current source (live)", $"URL: {plan.Url}", $"Mirror: {plan.MirrorIndex + 1}", $"Destination: {plan.Output}" };
                if (plan.Metadata is { } info)
                {
                    if (info.Size is { } size) remote.Add($"Remote size: {JobRow.FormatSize(size)}");
                    if (info.EntityTag is { } tag) remote.Add($"Remote ETag: {tag}");
                    if (info.LastModified is { } modified) remote.Add($"Remote modified: {modified:g}");
                }
                content.Text = string.Join(Environment.NewLine, lines.Concat(remote));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (IsExpected(error))
            {
                if (!cancellation.IsCancellationRequested) content.Text = string.Join(Environment.NewLine, lines) + Environment.NewLine + "Live resolution failed: " + error.Message;
            }
            finally
            {
                resolving = false;
                if (cancellation.IsCancellationRequested) cancellation.Dispose();
                else refresh.IsEnabled = true;
            }
        };
        dialog.ShowDialog();
    }
}

