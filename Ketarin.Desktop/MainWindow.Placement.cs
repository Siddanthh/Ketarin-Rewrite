using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Ketarin.Desktop;

public partial class MainWindow
{
    private void RestoreWindowPlacement(object? sender, EventArgs e)
    {
        var saved = preferences.Placement;
        if (!preferences.RememberWindow || saved is null
            || (long)saved.Right - saved.Left is < 320 or > 32768
            || (long)saved.Bottom - saved.Top is < 200 or > 32768)
            return;
        var rectangle = new NativeRect(saved.Left, saved.Top, saved.Right, saved.Bottom);
        // A removed monitor should not leave the window outside the current desktop.
        var visibleCorner = new NativeRect(saved.Left, saved.Top, saved.Left + 80, saved.Top + 48);
        if (MonitorFromRect(in visibleCorner, 0) == IntPtr.Zero)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var placement = new NativeWindowPlacement
        {
            Length = Marshal.SizeOf<NativeWindowPlacement>(),
            ShowCommand = saved.Maximized ? 3 : 1,
            NormalPosition = rectangle,
        };
        SetWindowPlacement(new WindowInteropHelper(UiOwner).Handle, in placement);
    }

    private void CaptureWindowPlacement()
    {
        if (!preferences.RememberWindow)
            return;
        var native = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
        var handle = new WindowInteropHelper(UiOwner).Handle;
        if (handle == IntPtr.Zero || !GetWindowPlacement(handle, ref native))
            return;
        var rectangle = native.NormalPosition;
        preferences.Placement = new WindowPlacement(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom,
            WindowState == WindowState.Maximized || WindowState == WindowState.Minimized && lastVisibleState == WindowState.Maximized);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCommand;
        public int MinX, MinY, MaxX, MaxY;
        public NativeRect NormalPosition;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr handle, ref NativeWindowPlacement placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr handle, in NativeWindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(in NativeRect rectangle, uint flags);
}
