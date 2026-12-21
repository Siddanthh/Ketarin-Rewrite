using System.IO;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private void SaveLog(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Text file (*.txt)|*.txt", FileName = "ketarin-log.txt" };
        if (picker.ShowDialog(UiOwner) == true)
            TryAction(() => File.WriteAllText(picker.FileName, Log.Text));
    }

    private sealed record OperationError(string Application, string Message);

    private readonly List<OperationError> operationErrors = [];

    private void RecordOperationError(XElement? job, string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => RecordOperationError(job, message));
            return;
        }
        operationErrors.Add(new((string?)job?.Element("Name") ?? "", message));
    }

    private void ShowOperationErrors(object sender, RoutedEventArgs e)
        => OpenErrors(ActiveProfileRow?.Name, operationErrors);

    private void ShowProfileErrors(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Profile profile })
            OpenErrors(profile.Name, dashboardWorkers.TryGetValue(profile.Path, out var session) ? session.operationErrors : string.Equals(profile.Path, backupPath, StringComparison.OrdinalIgnoreCase)
                ? operationErrors : profileActivity.GetValueOrDefault(profile.Path)?.Errors ?? []);
    }

    private void OpenErrors(string? profile, IReadOnlyList<OperationError> errors)
    {
        var panel = new DockPanel { Margin = new Thickness(12) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var copy = new Button { Content = "Copy all", IsEnabled = errors.Count > 0 };
        var close = new Button { Content = "Close", IsDefault = true };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        var snapshot = errors.ToArray();
        copy.Click += (_, _) => TryAction(() => Clipboard.SetText(string.Join(Environment.NewLine,
            snapshot.Select(error => $"{error.Application}\t{error.Message}"))));
        DataGrid? errorTable = null;
        if (snapshot.Length == 0)
            panel.Children.Add(new TextBlock { Text = "No errors from the last operation." });
        else
        {
            var table = new DataGrid { ItemsSource = snapshot, AutoGenerateColumns = false, IsReadOnly = true,
                CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
            table.Columns.Add(new DataGridTextColumn { Header = "Application", Width = new(150),
                Binding = new Binding(nameof(OperationError.Application)) });
            table.Columns.Add(new DataGridTextColumn { Header = "Error", Width = new(1, DataGridLengthUnitType.Star),
                Binding = new Binding(nameof(OperationError.Message)),
                ElementStyle = new Style(typeof(TextBlock))
                {
                    Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap) },
                } });
            panel.Children.Add(table);
            errorTable = table;
        }
        var dialog = new Window
        {
            Owner = UiOwner, Title = profile is null ? "Last operation errors" : $"{profile} — Last operation errors",
            Content = panel, Width = 640, Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            MinWidth = 360, MinHeight = 220, Background = Background, Foreground = Foreground,
        };
        DialogLayout.RememberSize(dialog, "OperationErrors");
        ContextNavigation.Attach(dialog, (direction, _) =>
        {
            if (errorTable is not null) ContextNavigation.StepSelection(errorTable, direction);
        });
        close.Click += (_, _) => dialog.Close();
        dialog.InputBindings.Add(new KeyBinding(ApplicationCommands.Close, Key.Escape, ModifierKeys.None));
        dialog.CommandBindings.Add(new CommandBinding(ApplicationCommands.Close, (_, _) => dialog.Close()));
        dialog.Show();
    }

    private void SetActivityLogHeight(double height)
    {
        var windowHeight = UiOwner.ActualHeight > 0 ? UiOwner.ActualHeight : UiOwner.Height;
        Log.Height = Math.Clamp(double.IsFinite(height) ? height : 140, 72, Math.Max(72, windowHeight - 240));
    }

    private void ResizeActivityLog(object sender, DragDeltaEventArgs e) =>
        SetActivityLogHeight(Log.Height - e.VerticalChange);

    private void FinishActivityLogResize(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled)
            SetActivityLogHeight(preferences.ActivityLogHeight);
        else
            RememberActivityLogHeight();
    }

    private void ResizeActivityLogWithKeyboard(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down))
            return;
        SetActivityLogHeight(Log.Height + (e.Key == Key.Up ? 16 : -16));
        RememberActivityLogHeight();
        e.Handled = true;
    }

    private void RememberActivityLogHeight()
    {
        preferences.ActivityLogHeight = Log.Height;
        SavePreferences();
    }

    private void WriteLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => WriteLog(message));
            return;
        }

        Log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        if (AutoScrollLog.IsChecked)
            Log.ScrollToEnd();
    }

    private void CopyLog(object sender, RoutedEventArgs e)
    {
        if (Log.Text.Length > 0)
            TryAction(() => Clipboard.SetText(Log.Text));
    }

    private void ClearLog(object sender, RoutedEventArgs e) => Log.Clear();
}

