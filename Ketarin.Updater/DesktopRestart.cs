using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ketarin;

internal static class DesktopRestart
{
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    private static Process Launch(UpdatePackage package, string root, string? nonce, string? receipt = null) =>
        package.WithVerifiedDesktop(root, image =>
        {
            var start = new ProcessStartInfo(image) { WorkingDirectory = root, UseShellExecute = false };
            start.Environment[UpdatePackage.ReadyVariable] = nonce;
            start.Environment[StageCleanup.Variable] = receipt;
            return Process.Start(start) ?? throw new IOException("Desktop launch failed.");
        });

    internal static void Original(UpdatePackage package, string root) => Launch(package, root, null).Dispose();

    internal static StartupOutcome Start(UpdatePackage package, string root, string nonce, string receipt)
    {
        Process? child = null;
        try
        {
            return Attempt();
        }
        finally { child?.Dispose(); }

        StartupOutcome Attempt()
        {
            try
            {
                using var pipe = new NamedPipeServerStream(UpdatePackage.PipePrefix + nonce, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                child = Launch(package, root, nonce, receipt);
                var image = Path.Combine(root, "Ketarin.Desktop.exe");
                if (!string.Equals(child.MainModule?.FileName, image, StringComparison.OrdinalIgnoreCase))
                    return StartupOutcome.StillRunning;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                child.EnableRaisingEvents = true;
                child.Exited += (_, _) => { try { timeout.Cancel(); } catch (ObjectDisposedException) { } };
                if (child.HasExited) return StartupOutcome.Exited;
                pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
                var signal = new byte[1];
                if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) && pid == child.Id &&
                    pipe.ReadAsync(signal.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult() == 1 &&
                    signal[0] == 1 && !child.HasExited)
                {
                    pipe.WriteByte(1);
                    return StartupOutcome.Ready;
                }
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                if (child == null) return StartupOutcome.LaunchFailed;
            }

            if (child == null) return StartupOutcome.LaunchFailed;
            {
                if (child.HasExited) return StartupOutcome.Exited;
                child.CloseMainWindow();
                return child.WaitForExit(10000) ? StartupOutcome.TimedOutClosed : StartupOutcome.StillRunning;
            }
        }
    }
}
