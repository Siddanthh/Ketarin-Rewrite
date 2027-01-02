using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ketarin;

internal sealed record HelperRequest(UpdateHandoff Parent, string Nonce, string? Proxy, string Receipt = "", bool RecoveryOnly = false)
{
    internal static string? ProxyAddress(string? address, bool authenticated)
    {
        if (authenticated)
            throw new InvalidOperationException("An authenticated proxy is configured. Use View release to install manually.");
        if (address == null) return null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.Host.Length == 0 || url.UserInfo.Length != 0 || url.AbsolutePath != "/" ||
            url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidDataException("Invalid updater proxy address.");
        return url.AbsoluteUri;
    }

    internal void ConfigureProxy()
    {
        if (Nonce.Length != 64 || !Nonce.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        if (ProxyAddress(Proxy, false) is { } address) HttpClient.DefaultProxy = new WebProxy(address);
    }

    internal string Ready => "READY " + Nonce;
    internal string Consent => "INSTALL " + Nonce;
    internal string Accepted => "ACCEPTED " + Nonce;
    internal string Closed => "CLOSED " + Nonce;

    internal async Task<bool> AcceptAsync(TextReader input, TextWriter output, CancellationToken token)
    {
        if (await input.ReadLineAsync(token).ConfigureAwait(false) != Consent) return false;
        await output.WriteLineAsync(Accepted.AsMemory(), token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
        using var close = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        return await input.ReadLineAsync(close.Token).ConfigureAwait(false) == Closed;
    }

    internal bool Matches(string? reply) => reply == Ready;

    internal static ProcessStartInfo StartInfo(UpdatePackage.Stage stage)
    {
        var start = new ProcessStartInfo(Path.Combine(stage.Root, "Ketarin.Updater.exe"))
        {
            WorkingDirectory = stage.Root, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new System.Text.UTF8Encoding(false)
        };
        foreach (var key in start.Environment.Keys.ToArray())
            if (key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("COR_", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        return start;
    }
}

internal sealed class PendingHelper : IDisposable
{
    private readonly Process process;
    private readonly HelperRequest request;

    private PendingHelper(Process process, HelperRequest request) =>
        (this.process, this.request) = (process, request);

    internal static async Task<PendingHelper> PrepareAsync(UpdatePackage.Stage stage, string installed,
        ApplicationRelease selected, bool candidates, string? proxy, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var parent = Process.GetCurrentProcess();
        var handoff = new UpdateHandoff(parent.Id, parent.StartTime.ToUniversalTime().Ticks,
            "v" + installed.TrimStart('v'), selected.Tag, candidates);
        var start = HelperRequest.StartInfo(stage);
        handoff.Validate(parent.Id, parent.StartTime.ToUniversalTime().Ticks, Environment.ProcessPath!, start.FileName);
        var request = new HelperRequest(handoff, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            HelperRequest.ProxyAddress(proxy, false));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var pins = new Stack<FileStream>();
        Process? child = null;
        try
        {
            stage.PinHelper(pins);
            request = request with { RecoveryOnly = stage.RecoveryOnly, Receipt = StageCleanup.Receipt(stage.Root, request.Nonce, pins.Reverse(), stage.OriginalDirectory) };
            deadline.Token.ThrowIfCancellationRequested();
            child = Process.Start(start) ?? throw new IOException("Updater did not start.");
            if (!string.Equals(child.MainModule?.FileName, start.FileName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected updater process.");
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), deadline.Token)
                .ConfigureAwait(false);
            if (!request.Matches(await child.StandardOutput.ReadLineAsync(deadline.Token).ConfigureAwait(false)) ||
                child.HasExited) throw new IOException("Update verification failed. Use View release to install manually.");
            return new PendingHelper(child, request);
        }
        catch
        {
            if (child != null)
            {
                try
                {
                    child.StandardInput.Close();
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await child.WaitForExitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException) { }
                finally { child.Dispose(); }
            }
            throw;
        }
        finally { foreach (var file in pins) file.Dispose(); }
    }

    private bool acknowledged;

    // WPF Closing is synchronous. Bound the pipe exchange independently of any
    // user prompts and never pump dispatcher events while awaiting the reply.
    internal bool Acknowledge()
    {
        try
        {
            var exchange = Task.Run(async () =>
            {
                await process.StandardInput.WriteLineAsync(request.Consent).ConfigureAwait(false);
                return await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) == request.Accepted;
            });
            acknowledged = exchange.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult() && !process.HasExited;
            return acknowledged;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException)
        {
            return false;
        }
    }

    internal void ConfirmShutdown()
    {
        if (!acknowledged) throw new InvalidOperationException("Missing update acknowledgement.");
        process.StandardInput.WriteLine(request.Closed);
    }

    public void Dispose()
    {
        process.StandardInput.Close();
        process.Dispose();
    }
}
