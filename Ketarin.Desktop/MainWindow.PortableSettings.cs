using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Xml.Linq;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private XElement CapturePortableDesktopView()
    {
        CaptureColumnLayout();
        return new XElement("DesktopView",
            new XAttribute("GroupJobs", GroupJobs.IsChecked),
            new XAttribute("ShowLog", ActivityPanel.IsExpanded),
            new XAttribute("AutoScroll", AutoScrollLog.IsChecked),
            new XAttribute("AutoScrollJobs", AutoScrollJobs.IsChecked),
            new XAttribute("ShowStatusBar", ShowStatusBar.IsChecked),
            new XAttribute("RememberWindow", RememberWindow.IsChecked),
            new XAttribute("OpenWebsiteOnDoubleClick", OpenWebsiteOnDoubleClick.IsChecked),
            new XAttribute("MinimizeToTray", MinimizeToTray.IsChecked),
            new XAttribute("SortColumn", preferences.SortFor(backupPath).Column),
            new XAttribute("SortDescending", preferences.SortFor(backupPath).Descending),
            new XAttribute("Theme", currentTheme),
            new XElement("Hotkeys", preferences.JobHotkeys.Select(pair =>
                new XElement("Hotkey", new XAttribute("Action", pair.Key), pair.Value))),
            new XElement("Columns", preferences.Columns.Select(pair =>
                new XElement("Column", new XAttribute("Key", pair.Key), new XAttribute("Visible", pair.Value)))),
            new XElement("ColumnLayout", preferences.ColumnLayout.Select(pair =>
                new XElement("Column", new XAttribute("Key", pair.Key), new XAttribute("Index", pair.Value.Index),
                    new XAttribute("Width", pair.Value.Width), new XAttribute("Unit", pair.Value.Unit)))));
    }

    private void ApplyPortableDesktopView(XElement view)
    {
        var wasReady = preferencesReady;
        preferencesReady = false;
        try
        {
            bool Flag(string name, bool fallback) => bool.TryParse((string?)view.Attribute(name), out var value) ? value : fallback;
            GroupJobs.IsChecked = Flag("GroupJobs", GroupJobs.IsChecked);
            ActivityPanel.IsExpanded = Flag("ShowLog", ActivityPanel.IsExpanded);
            AutoScrollLog.IsChecked = Flag("AutoScroll", AutoScrollLog.IsChecked);
        AutoScrollJobs.IsChecked = Flag("AutoScrollJobs", AutoScrollJobs.IsChecked);
            ShowStatusBar.IsChecked = Flag("ShowStatusBar", ShowStatusBar.IsChecked);
            RememberWindow.IsChecked = Flag("RememberWindow", RememberWindow.IsChecked);
            OpenWebsiteOnDoubleClick.IsChecked = Flag("OpenWebsiteOnDoubleClick", OpenWebsiteOnDoubleClick.IsChecked);
            MinimizeToTray.IsChecked = Flag("MinimizeToTray", MinimizeToTray.IsChecked);
            if (Enum.TryParse<Appearance>((string?)view.Attribute("Theme"), out var theme) && Enum.IsDefined(theme))
            SetTheme(theme);
            var previousSort = preferences.SortFor(backupPath);
            var sort = (string?)view.Attribute("SortColumn");
            preferences.SetSort(backupPath, new(string.IsNullOrWhiteSpace(sort) ? previousSort.Column : sort, Flag("SortDescending", previousSort.Descending)));

            var hotkeySection = view.Element("Hotkeys");
            var candidates = hotkeySection is null ? new Dictionary<string, string>(preferences.JobHotkeys) : new();
            foreach (var entry in (hotkeySection ?? view).Elements("Hotkey"))
            {
                var action = (string?)entry.Attribute("Action");
                if (action is null || !JobActionsById.Any(item => item.Id == action))
                    continue;
                if (string.IsNullOrWhiteSpace(entry.Value))
                    candidates.Remove(action);
                else if (TryReadJobGesture(entry.Value, out _))
                    candidates[action] = entry.Value;
            }
            var hotkeys = new Dictionary<string, string>();
            var used = new HashSet<(Key Key, ModifierKeys Modifiers)>();
            foreach (var (id, _) in JobActionsById)
                if (candidates.TryGetValue(id, out var text) && TryReadJobGesture(text, out var gesture) && used.Add(gesture))
                    hotkeys.Add(id, text);
            preferences.JobHotkeys = hotkeys;
            if (view.Element("Columns") is { } columns)
            {
                preferences.Columns.Clear();
                foreach (var column in columns.Elements("Column"))
                    if ((string?)column.Attribute("Key") is { Length: > 0 } key
                        && bool.TryParse((string?)column.Attribute("Visible"), out var visible))
                        preferences.Columns[key] = visible;
            }
            if (view.Element("ColumnLayout") is { } layout)
            {
                preferences.ColumnLayout.Clear();
                foreach (var column in layout.Elements("Column"))
                {
                    if ((string?)column.Attribute("Key") is { Length: > 0 } key
                        && int.TryParse((string?)column.Attribute("Index"), out var index) && index >= 0
                        && double.TryParse((string?)column.Attribute("Width"), NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
                        && double.IsFinite(width) && width is >= 0 and <= 100000
                        && Enum.TryParse<DataGridLengthUnitType>((string?)column.Attribute("Unit"), out var unit) && Enum.IsDefined(unit))
                        preferences.ColumnLayout[key] = new(index, width, unit.ToString());
                }
            }
            UpdateColumnVisibility();
            RestoreColumnLayout();
            if (Jobs.ItemsSource is ListCollectionView rows)
                ApplyGrouping(rows);
        }
        finally
        {
            preferencesReady = wasReady;
        }
        SavePreferences();
    }
}
