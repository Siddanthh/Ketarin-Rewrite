using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ketarin;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 0 || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);
            using var inputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var line = await input.ReadLineAsync(inputTimeout.Token);
            if (line == null || line.Length > 4096) return 2;
            var message = JsonSerializer.Deserialize<HelperRequest>(line, new JsonSerializerOptions
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                AllowDuplicateProperties = false,
                RespectRequiredConstructorParameters = true,
                RespectNullableAnnotations = true
            }) ?? throw new InvalidDataException();
            var request = message.Parent;
            using var parent = Process.GetProcessById(StageCleanup.ParentId());
            _ = parent.Handle;
            var helper = Environment.ProcessPath!;
            var root = request.Validate(parent.Id, parent.StartTime.ToUniversalTime().Ticks,
                parent.MainModule!.FileName!, helper);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            message.ConfigureProxy();
            using var client = ReleaseDownloads.Client();
            var folder = Path.GetDirectoryName(helper)!;
            using var installed = PackageFileGuard.OpenWindows(Path.Combine(folder, "installed.zip"), false);
            using var proposed = PackageFileGuard.OpenWindows(Path.Combine(folder, "proposed.zip"), false);
            var old = UpdatePackage.Verify(installed, request.InstalledTag[1..],
                await ReleaseDownloads.Checksum(client, request.InstalledTag, timeout.Token));
            old.VerifyInstalled(folder);
            var hash = await ReleaseDownloads.Checksum(client, request.TargetTag, timeout.Token);
            var next = UpdatePackage.Verify(proposed, request.TargetTag[1..], hash);
            using var stage = await UpdatePackage.StageAsync(proposed, request.TargetTag[1..], hash, timeout.Token);
            if (old.RecoveryRequired(root, next) != message.RecoveryOnly) return 4;
            Console.WriteLine(message.Ready);
            using var consent = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            if (!await message.AcceptAsync(input, Console.Out, consent.Token)) return 3;
            return Apply(parent, root, old, next, stage, message.RecoveryOnly, () => DesktopRestart.Start(next, root, message.Nonce, message.Receipt));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Update stopped ({e.GetType().Name}).");
            return 1;
        }
    }

    private static int Apply(Process parent, string root, UpdatePackage old, UpdatePackage next,
        UpdatePackage.Stage stage, bool recoveryOnly, Func<StartupOutcome> restartAndConfirm)
    {
        UpdateHandoff.AwaitExit(parent.WaitForExit);
        if (old.RecoveryRequired(root, next) != recoveryOnly) return 4;
        if (recoveryOnly)
        {
            if (!old.Recover(root, next)) return 4;
            DesktopRestart.Original(old, root);
            return 4;
        }
        UpdatePackage.Stage backup;
        try { backup = old.Replace(root, next, stage, default); }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Failed preflight or successful in-process rollback. Original()
            // pins and re-hashes the entire old package before any launch.
            DesktopRestart.Original(old, root);
            return 1;
        }
        return old.FinishRestart(root, next, backup, restartAndConfirm(), () => DesktopRestart.Original(old, root)) ? 0 : 1;
    }
}
