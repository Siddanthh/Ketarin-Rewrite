using System.Windows;
using System.Windows.Controls;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private sealed class InstallProgress(TextBlock status, JobProgressCell progress, InstallLogView details, Action<string> log)
    {
        private int completed;
        private JobRow? activeJob;
        private readonly Dictionary<JobRow, System.Diagnostics.Stopwatch> installTimers = new();
        public void Start(string action, JobRow row, int? percent = null)
        {
            if (!status.Dispatcher.CheckAccess())
            {
                status.Dispatcher.Invoke(() => Start(action, row, percent));
                return;
            }
            status.Text = $"{action} {completed + 1} of {progress.Maximum:0}: {row.Name}";
            activeJob = row;
            if (action == "Installing" && !installTimers.ContainsKey(row)) installTimers[row] = System.Diagnostics.Stopwatch.StartNew();
            details.UpdateJob(row, row.Name, action);
            ReportTransfer(percent);
        }

        private void ReportTransfer(int? percent)
        {
            progress.Indeterminate = percent is null;
            progress.Value = completed + (percent ?? 0) / 100.0;
            progress.Label = $"{completed} / {progress.Maximum:0} jobs"
                + (percent is > 0 ? $" - {percent}%" : "");
        }

        public void Advance()
        {
            activeJob = null;
            completed++;
            ReportTransfer(0);
        }

        public void WriteLog(string message) => status.Dispatcher.Invoke(() =>
        {
            log(message);
            details.AddActivity(message);
        });

        public void WriteJobLog(JobRow row, string message) => status.Dispatcher.Invoke(() =>
        {
            log(message);
            details.AddJobActivity(row, message);
        });

        private string WithDuration(JobRow row, string result)
        {
            if (!installTimers.Remove(row, out var timer)) return result;
            var elapsed = timer.Elapsed;
            return result + $" ({(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s)";
        }
        public void Finish(JobRow row, string result) => status.Dispatcher.Invoke(() => details.UpdateJob(row, row.Name, WithDuration(row, result)));

        public void CancelActive() => status.Dispatcher.Invoke(() =>
        {
            if (activeJob is { } row) details.UpdateJob(row, row.Name, WithDuration(row, "Canceled"));
        });

        public Action<string> BeginStep(JobRow row, string summary)
        {
            var append = status.Dispatcher.Invoke(() => details.BeginStep(row, summary));
            return message => status.Dispatcher.Invoke(() =>
            {
                log(message);
                append(message);
            });
        }

        public void WriteFailure(JobRow row, string message) => status.Dispatcher.Invoke(() =>
        {
            log(message);
            details.AddFailure(row, row.Name, message);
            details.UpdateJob(row, row.Name, WithDuration(row, "Setup failed: " + message));
        });
    }

    private async Task<string> ShowInstallProgressAsync(int total, CancellationToken token,
        Func<CancellationToken, InstallProgress, Task<string>> work)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var status = new TextBlock { Text = "Preparing installation", TextWrapping = TextWrapping.Wrap };
        var progress = new JobProgressCell { Height = 16, Active = true, Maximum = total, Label = $"0 / {total} jobs", Margin = new Thickness(0, 10, 0, 10) };
        var details = new InstallLogView { Margin = new Thickness(0, 0, 0, 10) };
        var close = new Button { Content = "Cancel", MinWidth = 76, HorizontalAlignment = HorizontalAlignment.Right,
            IsCancel = true };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(status);
        panel.Children.Add(progress);
        var events = new StackPanel { Visibility = preferences.InstallEventsVisible ? Visibility.Visible : Visibility.Collapsed };
        events.Children.Add(new TextBlock { Text = "Events:", Margin = new Thickness(0,0,0,4) });
        var border = new Border { BorderThickness = new Thickness(1), Child = details, Margin = new Thickness(0,0,0,8) };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        events.Children.Add(border);
        var toggle = new Button { Content = preferences.InstallEventsVisible ? "Hide" : "Show", HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 65 };
        toggle.Click += (_, _) =>
        {
            preferences.InstallEventsVisible = !preferences.InstallEventsVisible;
            events.Visibility = preferences.InstallEventsVisible ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = preferences.InstallEventsVisible ? "Hide" : "Show";
            SavePreferences();
        };
        var buttons = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Left);
        buttons.Children.Add(toggle);
        buttons.Children.Add(close);
        panel.Children.Add(events);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Installing applications", Owner = UiOwner, Content = panel, Width = 490,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var finished = false;
        close.Click += (_, args) =>
        {
            args.Handled = true;
            dialog.Close();
        };
        dialog.Closing += (_, args) =>
        {
            if (finished)
                return;
            args.Cancel = true;
            status.Text = "Canceling installation";
            close.IsEnabled = false;
            if (operation is not null)
                CancelCurrentOperation();
            else
                cancellation.Cancel();
        };

        var installer = Dispatcher.InvokeAsync(InstallAsync);
        dialog.ShowDialog();
        var result = await installer.Task;
        return await result;

        async Task<string> InstallAsync()
        {
            var display = new InstallProgress(status, progress, details, WriteLog);
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                return status.Text = await work(cancellation.Token, display);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                display.CancelActive();
                status.Text = "Installation canceled.";
                return "Canceled";
            }
            catch
            {
                status.Text = "Installation stopped. See the profile log for details.";
                throw;
            }
            finally
            {
                finished = true;
                progress.Indeterminate = false;
                close.IsEnabled = true;
                close.Content = "Close";
                close.IsDefault = true;
                close.Focus();
            }
        }
    }
}



