using System.Windows;
using System.Windows.Input;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    // null represents the Profiles dashboard; paths remain valid after session eviction.
    private readonly List<string?> profileHistory = [];
    private int profileHistoryIndex = -1;
    private bool navigatingProfileHistory;

    private void RecordProfileNavigation(string? path)
    {
        if (navigatingProfileHistory) return;
        if (profileHistoryIndex >= 0 && StringComparer.OrdinalIgnoreCase.Equals(profileHistory[profileHistoryIndex], path))
            return;
        if (profileHistoryIndex + 1 < profileHistory.Count)
            profileHistory.RemoveRange(profileHistoryIndex + 1, profileHistory.Count - profileHistoryIndex - 1);
        profileHistory.Add(path);
        profileHistoryIndex = profileHistory.Count - 1;
    }

    private bool BackToPreviousDashboard() =>
        profileHistoryIndex > 0 && profileHistory[profileHistoryIndex - 1] is null && NavigateProfileHistory(-1);

    private bool NavigateProfileHistory(int direction)
    {
        for (var next = profileHistoryIndex + direction; next >= 0 && next < profileHistory.Count; next += direction)
        {
            var path = profileHistory[next];
            if (path is not null && !profilePaths.Contains(path)) continue;
            navigatingProfileHistory = true;
            try
            {
                if (path is null)
                    ShowDashboard();
                else
                {
                    if (!profileRows.TryGetValue(path, out var profile))
                        profile = new Profile(path, preferences.Runs.GetValueOrDefault(path));
                    OpenProfile(profile);
                    if (VisibleSession.JobsView.Visibility != Visibility.Visible
                        || !StringComparer.OrdinalIgnoreCase.Equals(VisibleSession.backupPath, path))
                        return false;
                }
                profileHistoryIndex = next;
                return true;
            }
            finally { navigatingProfileHistory = false; }
        }
        return false;
    }

    private bool CanNavigateProfileFromInput()
    {
        var shell = UiOwner;
        // Profile sessions are hidden windows; only real visible child dialogs
        // and editors count as open UI. An editor can be modeless/minimized.
        return shell.IsEnabled && !shell.HasProfileEditors && !shell.editingSettings
            && !(Application.Current?.Windows.Cast<Window>().Any(window => window is not MainWindow && window.IsVisible) ?? false);
    }

    private bool NavigateProfileFromInput(int direction) =>
        CanNavigateProfileFromInput() && UiOwner.NavigateProfileHistory(direction);

    private void ProfileNavigationMouseDown(object sender, MouseButtonEventArgs e)
    {
        var direction = e.ChangedButton switch { MouseButton.XButton1 => -1, MouseButton.XButton2 => 1, _ => 0 };
        if (direction == 0) return;
        e.Handled = true;
        NavigateProfileFromInput(direction);
    }
}


