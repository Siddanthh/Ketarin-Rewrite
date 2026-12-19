using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Xml;

namespace Ketarin.Desktop;

internal sealed class SetupManifestDialog : Window
{
    internal SetupManifestDialog(string source, bool autoClose)
    {
        Title = "Ketarin setup";
        Width = 620;
        Height = 430;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var log = new TextBox { IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        var status = new TextBlock { Text = "Preparing setup…", Margin = new Thickness(0, 0, 0, 8) };
        var progress = new JobProgressCell { Height = 16, Active = true, Margin = new Thickness(0, 0, 0, 8) };
        progress.ReportStage("Preparing setup...");
        var action = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var panel = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(status, Dock.Top);
        DockPanel.SetDock(progress, Dock.Top);
        DockPanel.SetDock(action, Dock.Bottom);
        panel.Children.Add(status);
        panel.Children.Add(progress);
        panel.Children.Add(action);
        panel.Children.Add(log);
        Content = panel;

        var cancellation = new CancellationTokenSource();
        var finished = false;
        var exitCode = 0;
        action.Click += (_, _) => Close();
        Closing += (_, args) =>
        {
            if (finished)
                return;
            args.Cancel = true;
            status.Text = "Canceling…";
            action.IsEnabled = false;
            cancellation.Cancel();
        };
        Closed += (_, _) => Application.Current.Shutdown(exitCode);
        Loaded += async (_, _) =>
        {
            void Write(string line)
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(() => Write(line));
                    return;
                }
                log.AppendText(line + Environment.NewLine);
                log.ScrollToEnd();
            }
            try
            {
                var remote = SetupManifest.RemoteUri(source);
                var document = remote is null ? BackupFile.Open(source) : await SetupManifest.ReadAsync(remote, cancellation.Token);
                status.Text = "Running setup…";
                progress.ReportStage("Running setup...");
                await SetupManifest.RunAsync(document, remote is null ? source : null, Write, cancellation.Token);
                status.Text = "Setup complete";
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                exitCode = 130;
                status.Text = "Setup canceled";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or XmlException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                exitCode = 1;
                status.Text = "Setup failed";
                Write(error.Message);
            }
            finally
            {
                finished = true;
                cancellation.Dispose();
                action.Content = "Close";
                action.IsEnabled = true;
                progress.Indeterminate = false;
                progress.Label = status.Text;
                if (exitCode == 0)
                    progress.Value = progress.Maximum;
                if (autoClose)
                    Close();
            }
        };
    }
}

