using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ketarin.Desktop;

internal static class DialogLayout
{
    private static readonly ConditionalWeakTable<Window, object> Fitted = new();

    // Owned windows are sized in DIPs; screen working areas and HWND bounds are in physical pixels.
    // Fit only once on open, leaving subsequent user resizing/monitor movement alone.
    internal static void FitOwnedWindow(object sender, RoutedEventArgs e)
    {
        if (sender is not Window { Owner: not null, WindowState: WindowState.Normal } window ||
            !ReferenceEquals(sender, e.OriginalSource) || Fitted.TryGetValue(window, out _))
            return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        Fitted.Add(window, new object());
        var monitor = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        ConstrainDimensions(window, monitor.Width / dpi.DpiScaleX, monitor.Height / dpi.DpiScaleY);
        window.UpdateLayout();
        if (!GetWindowRect(handle, out var bounds)) return;
        var width = Math.Min(bounds.Right - bounds.Left, monitor.Width);
        var height = Math.Min(bounds.Bottom - bounds.Top, monitor.Height);
        if (width <= 0 || height <= 0) return;
        var left = Math.Clamp(bounds.Left, monitor.Left, monitor.Right - width);
        var top = Math.Clamp(bounds.Top, monitor.Top, monitor.Bottom - height);
        if (left != bounds.Left || top != bounds.Top || width != bounds.Right - bounds.Left || height != bounds.Bottom - bounds.Top)
            SetWindowPos(handle, IntPtr.Zero, left, top, width, height, 0x0014); // no activation or z-order change
    }

    internal static void ConstrainDimensions(Window window, double maxWidth, double maxHeight)
    {
        // A minimum designed for a standard monitor cannot force a window beyond the work area.
        maxWidth = Math.Max(1, maxWidth - 8);
        maxHeight = Math.Max(1, maxHeight - 8);
        if (window.MinWidth > maxWidth) window.MinWidth = maxWidth;
        if (window.MinHeight > maxHeight) window.MinHeight = maxHeight;
        if (window.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight)
            window.MaxWidth = Math.Min(window.MaxWidth, maxWidth);
        else if (window.Width > maxWidth || double.IsNaN(window.Width) && window.ActualWidth > maxWidth)
            window.Width = maxWidth;
        if (window.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight)
            window.MaxHeight = Math.Min(window.MaxHeight, maxHeight);
        else if (window.Height > maxHeight || double.IsNaN(window.Height) && window.ActualHeight > maxHeight)
            window.Height = maxHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);

    // Size-to-content forms must stay within the owner's monitor, including at high DPI.
    internal static double AvailableHeight(Window owner)
    {
        var handle = new WindowInteropHelper(owner).Handle;
        var height = handle == IntPtr.Zero ? SystemParameters.WorkArea.Height :
            System.Windows.Forms.Screen.FromHandle(handle).WorkingArea.Height / VisualTreeHelper.GetDpi(owner).DpiScaleY;
        return Math.Max(200, height - 32);
    }

    internal static DockPanel ScrollableForm(StackPanel fields, Panel actions)
    {
        var layout = new DockPanel { Margin = fields.Margin };
        fields.Margin = new Thickness(0);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        layout.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return layout;
    }
}
