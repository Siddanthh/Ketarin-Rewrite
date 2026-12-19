using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;

internal static class MegaTransfer
{
    internal static string ToolDirectory => Path.Combine(AppContext.BaseDirectory, "Tools", "Megatools");
    internal static string Executable => Path.Combine(ToolDirectory, "megatools.exe");
    internal static string? FindExecutable()
    {
        if (File.Exists(Executable)) return Executable;
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(directory)) continue;
            try
            {
                var path = Path.Combine(directory, "megatools.exe");
                if (File.Exists(path)) return Path.GetFullPath(path);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ListingSupport = new(StringComparer.OrdinalIgnoreCase);

    internal static async Task<bool> SupportsListingAsync(string executable, TimeSpan timeout, CancellationToken token)
    {
        if (ListingSupport.TryGetValue(executable, out var supports)) return supports;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var start = StartExecutable(executable);
        start.ArgumentList.Add("dl"); start.ArgumentList.Add("--help");
        using var process = Process.Start(start) ?? throw new IOException("Could not start Megatools.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            var help = await output + await error;
            if (process.ExitCode != 0) throw new InvalidDataException("Could not determine Megatools capabilities.");
            supports = System.Text.RegularExpressions.Regex.IsMatch(help, @"(?m)^\s*--list(?:[\s=]|$)");
            if (supports) ListingSupport[executable] = true;
            return supports;
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Megatools help command timed out.", ex); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    internal const string OfficialDownload = "https://xff.cz/megatools/builds/builds/megatools-1.12.3.20261204-win64.zip";
    internal const string LatestVersionUrl = "https://xff.cz/megatools/builds/LATEST";

    internal static Uri OfficialBuildUri(string? latest)
    {
        var name = latest?.Trim();
        if (name is not null && System.Text.RegularExpressions.Regex.IsMatch(name, @"^megatools-[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{8}$")
            && Version.TryParse(name["megatools-".Length..], out var version)
            && version >= new Version(1, 12, 3, 20261204))
            return new Uri("https://xff.cz/megatools/builds/builds/" + name + "-win64.zip");
        return new Uri(OfficialDownload);
    }

    internal static bool IsMega(Uri url) => url.Scheme == "https" &&
        url.IdnHost.ToLowerInvariant() is "mega.nz" or "www.mega.nz" or "mega.co.nz" or "www.mega.co.nz" or "mega.app" or "www.mega.app";

    internal static Uri Validate(Uri url)
    {
        if (!IsMega(url) || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
            !(url.AbsolutePath.StartsWith("/file/", StringComparison.Ordinal) && url.Fragment.Length > 1 ||
              url.AbsolutePath == "/" && url.Fragment.StartsWith("#!", StringComparison.Ordinal)))
            throw new InvalidDataException("MEGA jobs require a public single-file HTTPS link, including its decryption key. Folder links are not supported.");
        return url;
    }

    private static ProcessStartInfo StartInfo(Uri url, params string[] args)
    {
        Validate(url);
        var executable = FindExecutable() ?? throw new InvalidDataException("Megatools is not installed. Use Preferences > Global settings > Plugins or install megatools.exe on PATH.");
        var start = StartExecutable(executable);
        foreach (var arg in new[] { "dl", "--ignore-config-file", "--no-ask-password" }.Concat(args).Append(url.AbsoluteUri))
            start.ArgumentList.Add(arg);
        return start;
    }

    private static ProcessStartInfo StartExecutable(string executable) => new(executable)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(executable)!
    };

    internal static async Task<string> FileNameAsync(Uri url, TimeSpan timeout, CancellationToken token, Func<Task<string?>>? filenameHint = null)
    {
        Validate(url);
        var executable = FindExecutable() ?? throw new InvalidDataException("Megatools is not installed. Use Preferences > Global settings > Plugins or install it on PATH.");
        if (!await SupportsListingAsync(executable, timeout, token))
        {
            var nameHint = filenameHint is null ? null : await filenameHint();
            if (nameHint is not null && BatchDownload.IsSafeFileName(nameHint)) return nameHint;
            throw new InvalidDataException("This Megatools version cannot list filenames. Select Save to file and enter a filename, or update Megatools to a version with --list support.");
        }
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(timeout);
        using var process = Process.Start(StartInfo(url, "--list")) ?? throw new IOException("Could not start Megatools.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(idle.Token);
        var error = process.StandardError.ReadToEndAsync(idle.Token);
        try
        {
            await process.WaitForExitAsync(idle.Token);
            var text = await output; _ = await error;
            if (process.ExitCode != 0) throw new HttpRequestException($"Megatools could not list the public file (exit {process.ExitCode}). Check access and transfer quota.");
            var rows = text.Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (rows.Length != 1) throw new InvalidDataException("Megatools did not return exactly one file.");
            var split = rows[0].IndexOf(' ');
            if (split < 0 || !Uri.TryCreate(rows[0][..split], UriKind.Absolute, out var listed) || !IsMega(listed))
                throw new InvalidDataException("Invalid Megatools file listing. Use a current Megatools build.");
            var name = rows[0][(split + 1)..].Trim();
            if (!BatchDownload.IsSafeFileName(name) || name.Contains('/') || name.Contains('\\'))
                throw new InvalidDataException("MEGA returned an unsafe filename.");
            return name;
        }
        catch (OperationCanceledException errorCancellation) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Megatools file listing timed out.", errorCancellation); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    internal static async Task DownloadAsync(Uri url, string output, TimeSpan timeout, CancellationToken token, Action<TransferStatus>? progress)
    {
        using var process = Process.Start(StartInfo(url, "--path", "-")) ?? throw new IOException("Could not start Megatools.");
        process.StandardInput.Close();
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stderr = process.StandardError.ReadToEndAsync(idle.Token);
        try
        {
            await using var file = File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[64 * 1024];
            long received = 0;
            progress?.Invoke(new(TransferPhase.Downloading, 0) { Restarted = true });
            var input = process.StandardOutput.BaseStream;
            while (true)
            {
                idle.CancelAfter(timeout);
                var count = await input.ReadAsync(buffer, idle.Token);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0) break;
                await BandwidthLimiter.WaitAsync(count, token);
                await file.WriteAsync(buffer.AsMemory(0,count), token);
                received += count; progress?.Invoke(new(TransferPhase.Downloading, received));
            }
            idle.CancelAfter(timeout);
            await process.WaitForExitAsync(idle.Token);
            _ = await stderr;
            if (process.ExitCode != 0) throw new HttpRequestException($"Megatools download failed (exit {process.ExitCode}). Check file availability and transfer quota.");
        }
        catch (OperationCanceledException errorCancellation) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Megatools download stopped responding.", errorCancellation); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
