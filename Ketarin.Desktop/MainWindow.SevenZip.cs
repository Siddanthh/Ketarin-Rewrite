using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private void AddSevenZipSettings(StackPanel panel, Window dialog, Button apply, Button close, StackPanel other)
    {
        panel.Children.Add(new TextBlock { Text = "7-Zip", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,12,0,8) });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "Optional archive extractor. Ketarin uses 7-Zip from PATH or its normal installation when available. Download a portable copy only if needed.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,8) });
        var download = new Button { Content = "Download and install", HorizontalAlignment = HorizontalAlignment.Left };
        var progress = new JobProgressCell { Active = true, Height = 16, Visibility = Visibility.Collapsed, Margin = new Thickness(0,8,0,4) };
        var cancel = new Button { Content = "Cancel download", HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        panel.Children.Add(download); panel.Children.Add(progress); panel.Children.Add(cancel);
        CancellationTokenSource? pending = null;
        void Refresh()
        {
            var executable = SevenZipTool.FindExecutable();
            var portable = string.Equals(executable, SevenZipTool.PortableExecutable, StringComparison.OrdinalIgnoreCase);
            status.Text = executable is null ? "7-Zip is not installed." : (portable ? "Using Ketarin's portable 7-Zip:" : "Using existing 7-Zip:") + Environment.NewLine + executable;
            download.Content = portable ? "Update portable 7-Zip" : "Download and install";
            download.IsEnabled = (executable is null || portable) && !HasRunningProfiles;
        }
        download.Click += async (_, _) =>
        {
            if (MessageBox.Show(dialog, "Download the official 7-Zip x64 MSI and extract its command-line files to Ketarin's Tools folder? The system installation will not be modified.", "7-Zip", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            pending = cancellation;
            other.IsEnabled = apply.IsEnabled = close.IsEnabled = download.IsEnabled = false;
            progress.Visibility = cancel.Visibility = Visibility.Visible;
            progress.ReportStage("Fetching...");
            try
            {
                await SevenZipTool.DownloadAsync(new Progress<string>(value =>
                {
                    status.Text = value;
                    if (value.StartsWith("Extracting", StringComparison.Ordinal)) progress.ReportStage("Extracting...");
                }), cancellation.Token, new Progress<TransferStatus>(transfer =>
                {
                    if (transfer.Phase == TransferPhase.Downloading)
                        progress.ReportDownload(transfer.Received, transfer.Total);
                    else if (transfer.Phase == TransferPhase.Verifying)
                        progress.ReportStage("Verifying...", verifying: true);
                }));
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (IsExpected(error)) { MessageBox.Show(dialog, error.Message, "7-Zip", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally
            {
                pending = null;
                other.IsEnabled = apply.IsEnabled = close.IsEnabled = true;
                progress.Visibility = cancel.Visibility = Visibility.Collapsed;
                Refresh();
            }
        };
        cancel.Click += (_, _) => pending?.Cancel();
        dialog.Closing += (_, args) => { if (pending is not null) { args.Cancel = true; pending.Cancel(); } };
        Refresh();
    }
}
