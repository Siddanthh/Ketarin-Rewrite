using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed class TrayIndicator : IDisposable
{
    private readonly ManualResetEventSlim exit = new();
    private readonly ManualResetEventSlim ready = new();
    private readonly Thread thread;
    private readonly object sync = new();
    private NotifyIconData? registered;
    private long lastNotification;
    private static readonly TimeSpan NotificationLifetime = TimeSpan.FromSeconds(2);

    internal TrayIndicator()
    {
        thread = new Thread(Show) { IsBackground = true, Name = "Ketarin tray indicator" };
        thread.Start();
        ready.Wait();
    }

    private void Show()
    {
        if (!OperatingSystem.IsWindows())
        {
            ready.Set();
            return;
        }

        var window = CreateWindowEx(0, "STATIC", "Ketarin", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (window == IntPtr.Zero)
        {
            ready.Set();
            return;
        }

        // This source is also linked into Desktop: use the icon of the containing assembly.
        // ExtractIconEx returns an owned small icon suitable for the notification area.
        var icon = IntPtr.Zero;
        var assemblyPath = typeof(TrayIndicator).Assembly.Location;
        if (assemblyPath.Length == 0)
            assemblyPath = Environment.ProcessPath ?? "";
        if (assemblyPath.Length != 0)
            ExtractIconEx(assemblyPath, 0, IntPtr.Zero, out icon, 1);

        var data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            Window = window,
            Id = 1,
            Flags = 0x2 | 0x4,
            Icon = icon != IntPtr.Zero ? icon : LoadIcon(IntPtr.Zero, new IntPtr(32512)),
            Tip = "Ketarin is checking for updates",
        };

        try
        {
            if (Shell_NotifyIcon(0, ref data))
            {
                lock (sync)
                    registered = data;
                ready.Set();
                exit.Wait();
                // Keep the icon registered long enough for the shell to show the final result.
                if (lastNotification != 0 && NotificationLifetime - Stopwatch.GetElapsedTime(lastNotification) is { Ticks: > 0 } remaining)
                    Thread.Sleep(remaining);
                lock (sync)
                {
                    registered = null;
                    Shell_NotifyIcon(2, ref data);
                }
            }
        }
        finally
        {
            ready.Set();
            if (icon != IntPtr.Zero) DestroyIcon(icon);
            DestroyWindow(window);
        }
    }

    internal void Report(string message, bool failed)
    {
        lock (sync)
        {
            if (registered is not { } data)
                return;
            data.Flags = 0x10;
            data.InfoTitle = "Ketarin";
            data.Info = message.Length <= 255 ? message : message[..255];
            data.InfoFlags = failed ? 0x3u : 0x1u;
            data.TimeoutOrVersion = (uint)NotificationLifetime.TotalMilliseconds;
            if (Shell_NotifyIcon(1, ref data))
                lastNotification = Stopwatch.GetTimestamp();
        }
    }

    public void Dispose()
    {
        exit.Set();
        thread.Join();
        ready.Dispose();
        exit.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint extendedStyle, string windowClass, string name,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW", ExactSpelling = true)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr largeIcons, out IntPtr smallIcon, uint icons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
}
