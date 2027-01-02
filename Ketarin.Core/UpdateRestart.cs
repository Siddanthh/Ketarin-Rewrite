using System.IO.Pipes;
using System.Text;

namespace Ketarin;

internal enum StartupOutcome { Ready, LaunchFailed, Exited, TimedOutClosed, StillRunning }

internal sealed partial class UpdatePackage
{
    internal const string ReadyVariable = "KETARIN_UPDATE_READY";
    internal const string PipePrefix = "Ketarin-Ready-";

    internal static async Task SignalReadyAsync(string nonce, string? receipt, Action<string> retained)
    {
        if (nonce.Length != 64 || !nonce.All(char.IsAsciiHexDigit)) return;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipePrefix + nonce, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(3000).ConfigureAwait(false);
            using var helper = StageCleanup.Server(pipe);
            var image = helper.MainModule!.FileName!;
            var folder = StageCleanup.Root(image);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
            var answer = new byte[1];
            if (await pipe.ReadAsync(answer, timeout.Token).ConfigureAwait(false) != 1 || answer[0] != 1) return;
            try
            {
                using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await helper.WaitForExitAsync(exit.Token).ConfigureAwait(false);
                StageCleanup.Reclaim(image, nonce, receipt ?? "", helper.ExitCode == 0);
            }
            catch (Exception) { retained(folder); }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException or UnauthorizedAccessException) { }
    }

    internal T WithVerifiedDesktop<T>(string root, Func<string, T> launch)
    {
        var held = new Stack<FileStream>();
        try
        {
            foreach (var (name, expected) in hashes)
            {
                var file = PackageFileGuard.OpenWindows(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)), false);
                held.Push(file);
                if (Digest(file) != expected) throw new InvalidDataException("Installed package changed before restart.");
            }
            return launch(Path.Combine(root, "Ketarin.Desktop.exe"));
        }
        finally { foreach (var file in held) file.Dispose(); }
    }

    internal bool FinishRestart(string root, UpdatePackage next, Stage backup, StartupOutcome outcome, Action restartOld)
    {
        if (outcome == StartupOutcome.StillRunning)
            throw new IOException($"Close the unconfirmed desktop and retry recovery. Keep {backup.Root}.");
        if (outcome == StartupOutcome.Ready)
        {
            using var marker = OpenPending(root, false);
            var expected = Encoding.ASCII.GetBytes(Path.GetFileName(backup.Root));
            var actual = new byte[expected.Length];
            marker.ReadExactly(actual);
            if (marker.Length != expected.Length || !actual.SequenceEqual(expected) ||
                (OperatingSystem.IsWindows() && PackageFileGuard.Inspect(marker.SafeFileHandle) != backup.MarkerIdentity))
                throw new InvalidDataException($"Pending update changed. Keep {backup.Root}.");
            ClearPending(root, marker);
            backup.Dispose();
            return true;
        }
        if (!RecoverCore(root, next)) throw new IOException($"Missing recovery marker. Keep {backup.Root}.");
        backup.Dispose();
        VerifyInstalled(root);
        restartOld();
        return false;
    }
}
