using System.Windows;
using Forms = System.Windows.Forms;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private Forms.NotifyIcon? trayIcon;
    private System.Drawing.Icon? trayImage;
    private WindowState lastVisibleState = WindowState.Normal;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized)
        {
            lastVisibleState = WindowState;
            return;
        }
        if (MinimizeToTray?.IsChecked != true)
            return;

        TryAction(() =>
        {
            if (trayIcon is null)
            {
                var resource = new Uri("/Ketarin.Desktop;component/ketarin.ico", UriKind.Relative);
                using var stream = Application.GetResourceStream(resource)!.Stream;
                using var icon = new System.Drawing.Icon(stream);
                trayImage = (System.Drawing.Icon)icon.Clone();
                trayIcon = new Forms.NotifyIcon { Icon = trayImage, Text = "Ketarin" };
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Show", null, (_, _) => Dispatcher.InvokeAsync(RestoreFromTray));
                menu.Items.Add("Exit", null, (_, _) => Dispatcher.InvokeAsync(() =>
                {
                    RestoreFromTray();
                    Close();
                }));
                trayIcon.ContextMenuStrip = menu;
                trayIcon.MouseDoubleClick += (_, click) =>
                {
                    if (click.Button == Forms.MouseButtons.Left)
                        Dispatcher.InvokeAsync(ToggleWindowFromTray);
                };
            }
            UpdateTrayActivity();
            trayIcon.Visible = true;
            Hide();
        });
    }

    private void UpdateTrayActivity()
    {
        if (trayIcon is not null)
            trayIcon.Text = HasRunningProfiles ? "Ketarin (Working)" : "Ketarin (Idle)";
    }

    private void NotifyTrayBatch(string? profile, string state, int errors)
    {
        if (trayIcon is not { Visible: true } icon)
            return;
        var message = $"{profile ?? "Ketarin"}: {state}.";
        if (errors > 0)
            message += $" {errors} errors.";
        icon.ShowBalloonTip(5000, "Ketarin", message, errors > 0 ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        var state = lastVisibleState;
        Show();
        WindowState = state;
        Activate();
    }

    private void ToggleWindowFromTray()
    {
        if (IsVisible)
            WindowState = WindowState.Minimized;
        else
            RestoreFromTray();
    }

    protected override void OnClosed(EventArgs e)
    {
        trayIcon?.ContextMenuStrip?.Dispose();
        trayIcon?.Dispose();
        trayImage?.Dispose();
        base.OnClosed(e);
    }
}
