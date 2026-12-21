using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Ketarin.Desktop;

internal static class ContextNavigation
{
    internal static bool IsAvailable(Window window) =>
        window.IsEnabled && !window.OwnedWindows.Cast<Window>().Any(child => child.IsVisible);

    internal static bool StepTab(TabControl tabs, int direction)
    {
        if (!tabs.IsEnabled) return false;
        for (var index = tabs.SelectedIndex + direction; index >= 0 && index < tabs.Items.Count; index += direction)
        {
            if (tabs.Items[index] is not TabItem { Visibility: Visibility.Visible, IsEnabled: true }) continue;
            tabs.SelectedIndex = index;
            return true;
        }
        return false;
    }

    internal static bool IsInside(FrameworkElement element, DependencyObject? origin)
    {
        for (var node = origin; node is not null;)
        {
            if (ReferenceEquals(element, node)) return true;
            node = node switch
            {
                Visual or Visual3D => VisualTreeHelper.GetParent(node),
                FrameworkContentElement content => content.Parent ?? ContentOperations.GetParent(content),
                ContentElement content => ContentOperations.GetParent(content),
                _ => null
            };
        }
        return false;
    }

    internal static void Attach(Window window, Action<int, DependencyObject?> navigate)
    {
        window.PreviewMouseDown += (_, e) =>
        {
            var direction = e.ChangedButton switch { MouseButton.XButton1 => -1, MouseButton.XButton2 => 1, _ => 0 };
            if (direction == 0) return;
            e.Handled = true;
            if (IsAvailable(window)) navigate(direction, e.OriginalSource as DependencyObject);
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.BrowserBack or Key.BrowserForward)) return;
            e.Handled = true;
            if (IsAvailable(window)) navigate(e.Key == Key.BrowserBack ? -1 : 1, e.OriginalSource as DependencyObject);
        };
    }

    internal static bool StepSelection(System.Windows.Controls.Primitives.Selector list, int direction)
    {
        if (!list.IsEnabled || list.Items.Count == 0) return false;
        var index = list.SelectedIndex < 0 ? (direction > 0 ? 0 : list.Items.Count - 1) : list.SelectedIndex + direction;
        if (index < 0 || index >= list.Items.Count) return false;
        list.SelectedIndex = index;
        if (list is ListBox box) box.ScrollIntoView(box.SelectedItem);
        if (list is DataGrid grid) grid.ScrollIntoView(grid.SelectedItem);
        return true;
    }
}


