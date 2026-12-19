using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;

internal sealed class FileTransferHandler(HttpMessageHandler inner, int timeout) : DelegatingHandler(inner)
{
    private static readonly HttpRequestOptionsKey<int> RedirectCount = new("Ketarin.RedirectCount");
    internal static bool Supports(Uri uri) => uri.Scheme is "ftp" or "ftps" or "ftpes" or "scp" or "sftp";

    private static bool IsSsh(Uri uri) => uri.Scheme is "scp" or "sftp";
    private static bool IsFtp(Uri uri) => uri.Scheme is "ftp" or "ftps" or "ftpes";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request URI is missing.");
        if (!Supports(uri))
        { 
            if (request.RequestUri?.Scheme is "https" or "httpsx")
            {
                request.Version = HttpVersion.Version20;
                request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            }
            var response = await base.SendAsync(request, token);
            if ((response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect
                    or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                && response.Headers.Location is { } location)
            {
                var target = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (target.Scheme is "http" or "https" || IsFtp(target))
                {
                    var count = request.Options.TryGetValue(RedirectCount, out var previous) ? previous + 1 : 1;
                    if (count > 20)
                    {
                        response.Dispose();
                        throw new HttpRequestException("The server returned too many redirects.", null, HttpStatusCode.Redirect);
                    }
                    var method = response.StatusCode == HttpStatusCode.RedirectMethod && request.Method != HttpMethod.Head
                        ? HttpMethod.Get : request.Method;
                    if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect && request.Method == HttpMethod.Post)
                        method = HttpMethod.Get;
                    HttpRedirectTiming.Redirect(target);
                    response.Dispose();
                    var redirected = new HttpRequestMessage(method, target);
                    redirected.Options.Set(RedirectCount, count);
                    redirected.Version = request.Version;
                    redirected.VersionPolicy = request.VersionPolicy;
                    if (method == request.Method && request.Content is not null)
                        redirected.Content = request.Content;
                    if (!IsFtp(target))
                    {
                        var origin = request.RequestUri!;
                        var sameOrigin = origin.Scheme == target.Scheme && origin.IdnHost == target.IdnHost && origin.Port == target.Port;
                        foreach (var header in request.Headers)
                            if (!header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                                && !header.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
                                && !header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
                                && !header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)
                                && (sameOrigin || !header.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase)))
                                redirected.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                    return await SendAsync(redirected, token);
                }
            }
            return response;
        }
        TransferUri.Parse(uri, allowDirectory: request.Method == HttpMethod.Get);
        if (request.Method == HttpMethod.Get && IsSsh(uri) && uri.AbsolutePath.EndsWith('/'))
            return await ListSshAsync(request, uri, token);
        if (request.Method == HttpMethod.Head)
            return IsSsh(uri) ? await ProbeScpAsync(request, uri, token) : await ProbeFtpAsync(request, uri, token);
        if (request.Method != HttpMethod.Get || request.Headers.Range is not null)
            return new HttpResponseMessage(HttpStatusCode.NotImplemented) { RequestMessage = request };

        var path = Path.Combine(Path.GetTempPath(), $"ketarin-transfer-{Guid.NewGuid():N}.part");
        var handedOff = false;
        try
        {
            var scp = IsSsh(uri);
            var process = scp ? ScpCommand(uri, path, timeout) : CurlCommand("--remote-time", "--output", path);
            await RunAsync(process, scp ? null : FtpConfig(uri), scp, token);
            if (!File.Exists(path))
                throw new HttpRequestException("The transfer completed without producing a file.");

            var modified = File.GetLastWriteTimeUtc(path);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            var content = new StreamContent(stream);
            content.Headers.ContentLength = stream.Length;
            if (modified.Year >= 1980)
                content.Headers.LastModified = modified;
            handedOff = true;
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content };
        }
        finally
        {
            if (!handedOff)
                File.Delete(path);
        }
    }

    private async Task<HttpResponseMessage> ProbeFtpAsync(HttpRequestMessage request, Uri uri, CancellationToken token)
    {
        var metadata = await RunAsync(CurlCommand("--head"), FtpConfig(uri), scp: false, token);
        long? size = null;
        DateTimeOffset? modified = null;
        foreach (var line in metadata.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon < 0)
                continue;
            var value = line[(colon + 1)..].Trim();
            if (line[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(value, CultureInfo.InvariantCulture, out var length) && length >= 0)
                size = length;
            if (line[..colon].Equals("Last-Modified", StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                modified = date;
        }
        return MetadataResponse(request, size, modified);
    }

    private async Task<HttpResponseMessage> ListSshAsync(HttpRequestMessage request, Uri uri, CancellationToken token)
    {
        var info = SshSubsystemCommand(uri);
        using var process = Start(info, scp: true);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            var listing = await SftpMetadata.ListAsync(process.StandardInput.BaseStream, process.StandardOutput.BaseStream,
                Uri.UnescapeDataString(uri.AbsolutePath), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new HttpRequestException($"SFTP listing failed. {(await stderr).Trim()}");
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(listing) };
        }
        catch (EndOfStreamException error)
        { throw new HttpRequestException("SFTP directory listing ended early.", error); }
        finally { await StopProcessAsync(process); }
    }

    private ProcessStartInfo SshSubsystemCommand(Uri uri)
    {
        var info = Command(Path.Combine(OpenSsh, "ssh.exe"), ["-T", "-o", "StrictHostKeyChecking=yes", "-o", $"ConnectTimeout={timeout}",
            "-p", SshPort(uri), .. SshAuthOptions(uri), "-s", "--", SshDestination(uri, bracketIpv6: false), "sftp"]);
        ConfigureSshAuth(info, uri);
        return info;
    }

    private async Task<HttpResponseMessage> ProbeScpAsync(HttpRequestMessage request, Uri uri, CancellationToken token)
    {
        var info = SshSubsystemCommand(uri);
        using var process = Start(info, scp: true);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            var (size, modified) = await SftpMetadata.ReadAsync(process.StandardInput.BaseStream,
                process.StandardOutput.BaseStream, Uri.UnescapeDataString(uri.AbsolutePath), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
                throw new HttpRequestException($"SCP metadata request failed. {(await stderr).Trim()}");
            return MetadataResponse(request, size, modified);
        }
        catch (EndOfStreamException error)
        {
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            throw new HttpRequestException($"SCP metadata request ended early. {(await stderr).Trim()}", error);
        }
        finally
        {
            await StopProcessAsync(process);
        }
    }

    private static HttpResponseMessage MetadataResponse(HttpRequestMessage request, long? size, DateTimeOffset? modified)
    {
        var content = new MetadataContent();
        content.Headers.LastModified = modified;
        content.Headers.ContentLength = size;
        return new HttpResponseMessage(size.HasValue || modified.HasValue ? HttpStatusCode.OK : HttpStatusCode.NotImplemented)
            { RequestMessage = request, Content = content };
    }

    private static string FtpConfig(Uri uri)
    {
        var explicitTls = uri.Scheme == "ftpes";
        var target = explicitTls ? new UriBuilder(uri) { Scheme = "ftp", Port = uri.IsDefaultPort ? 21 : uri.Port }.Uri : uri;
        return (explicitTls ? "ssl-reqd\n" : "") + "url = \"" + target.AbsoluteUri.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\n";
    }

    private ProcessStartInfo CurlCommand(params string[] options) => CurlCommand(timeout, options);
    private static ProcessStartInfo CurlCommand(int timeout, params string[] options) =>
        Command(CurlExecutable(),
            ["--disable", "--silent", "--show-error", "--globoff", "--proto", "=ftp,ftps",
                "--connect-timeout", timeout.ToString(CultureInfo.InvariantCulture), "--speed-limit", "1", "--speed-time", timeout.ToString(CultureInfo.InvariantCulture), "--config", "-", .. options]);

    private static string CurlExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("KETARIN_CURL_PATH");
        if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(Environment.SystemDirectory, "curl.exe");
        if (!Path.IsPathFullyQualified(configured) || !File.Exists(configured))
            throw new InvalidDataException("KETARIN_CURL_PATH must point to an existing curl executable.");
        return configured;
    }

    internal static ProcessStartInfo ScpCommand(Uri uri, string path, int timeout)
    {
        var source = SshDestination(uri, bracketIpv6: true) + ":" + Uri.UnescapeDataString(uri.AbsolutePath);
        var info = Command(Path.Combine(OpenSsh, "scp.exe"), ["-p", "-S", Path.Combine(OpenSsh, "ssh.exe"),
            "-o", "StrictHostKeyChecking=yes", "-o", $"ConnectTimeout={timeout}",
            "-P", SshPort(uri), .. SshAuthOptions(uri), "--", source, path]);
        ConfigureSshAuth(info, uri);
        return info;
    }

    private static string[] SshAuthOptions(Uri uri) => uri.UserInfo.Contains(':')
        ? ["-o", "BatchMode=no", "-o", "PreferredAuthentications=password", "-o", "NumberOfPasswordPrompts=1"]
        : ["-o", "BatchMode=yes"];

    private static void ConfigureSshAuth(ProcessStartInfo info, Uri uri)
    {
        if (uri.UserInfo.Split(':', 2) is not [_, var password]) return;
        var helper = Path.Combine(AppContext.BaseDirectory, "Ketarin.Cli.exe");
        if (!File.Exists(helper)) throw new InvalidDataException("Password authentication requires Ketarin.Cli.exe next to Ketarin.");
        info.Environment["SSH_ASKPASS"] = helper;
        info.Environment["SSH_ASKPASS_REQUIRE"] = "force";
        info.Environment["DISPLAY"] = "ketarin";
        info.Environment["KETARIN_SSH_ASKPASS_PASSWORD"] = Uri.UnescapeDataString(password);
    }

    private static string OpenSsh => Path.Combine(Environment.SystemDirectory, "OpenSSH");
    private static string SshPort(Uri uri) => (uri.Port < 0 ? 22 : uri.Port).ToString(CultureInfo.InvariantCulture);

    private static string SshDestination(Uri uri, bool bracketIpv6)
    {
        var user = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[0]);
        var host = uri.IdnHost;
        if (bracketIpv6 && uri.HostNameType == UriHostNameType.IPv6)
            host = $"[{host.Trim('[', ']')}]";
        return (user.Length == 0 ? "" : user + "@") + host;
    }

    private static ProcessStartInfo Command(string exe, string[] args)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        return info;
    }

    private static async Task<string> RunAsync(ProcessStartInfo info, string? config, bool scp, CancellationToken token, Func<Task>? monitor = null)
    {
        token.ThrowIfCancellationRequested();
        using var process = Start(info, scp);
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            try
            {
                if (config is not null)
                    await process.StandardInput.WriteAsync(config.AsMemory(), token);
                process.StandardInput.Close();
            }
            catch (IOException) when (process.HasExited) { }
            if (monitor is not null)
            {
                while (!process.HasExited)
                {
                    await monitor();
                    await Task.Delay(200, token);
                }
            }
            await process.WaitForExitAsync(token);
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode == 0)
                return await stdout;
            if (scp)
                throw new HttpRequestException($"SCP transfer failed ({process.ExitCode}). {(await stderr).Trim()}");
            var connectionError = process.ExitCode is 5 or 6 or 7 or 18 or 28 or 52 or 55 or 56;
            throw new HttpRequestException(connectionError ? HttpRequestError.ConnectionError : HttpRequestError.Unknown, $"FTP transfer failed (curl exit code {process.ExitCode}).");
        }
        finally { await StopProcessAsync(process); }
    }

    internal static async Task<DateTimeOffset?> DownloadToAsync(Uri uri, string path, TimeSpan idleTimeout, long? expectedSize,
        CancellationToken token, Action<int?>? percent, Action<TransferStatus>? progress)
    {
        TransferUri.Parse(uri);
        var seconds = (int)Math.Ceiling(idleTimeout.TotalSeconds);
        var ssh = IsSsh(uri);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(idleTimeout);
        var last = -1L;
        void Report()
        {
            long size = 0;
            try { if (File.Exists(path)) size = new FileInfo(path).Length; }
            catch (IOException) { return; }
            if (size == last) return;
            var started = last < 0;
            last = size;
            idle.CancelAfter(idleTimeout);
            progress?.Invoke(new(TransferPhase.Downloading, size, expectedSize) { Restarted = started });
            percent?.Invoke(expectedSize is > 0 ? (int)Math.Clamp(size * 100d / expectedSize.Value, 0, 100) : null);
        }
        try
        {
            var info = ssh ? ScpCommand(uri, path, seconds) : CurlCommand(seconds, "--remote-time", "--output", path);
            await RunAsync(info, ssh ? null : FtpConfig(uri), ssh, idle.Token, () => { Report(); return Task.CompletedTask; });
            if (!File.Exists(path)) throw new HttpRequestException("The transfer completed without producing a file.");
            Report();
            return File.GetLastWriteTimeUtc(path);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new TimeoutException("The file transfer stalled or did not start within the configured timeout.", error); }
    }

    private static Process Start(ProcessStartInfo info, bool scp)
    {
        if (!File.Exists(info.FileName))
            throw new InvalidDataException(scp ? "Install the Windows OpenSSH Client to use SCP links."
                : "Windows curl.exe is required for FTP downloads.");
        return Process.Start(info) ?? throw new IOException("Could not start the file transfer.");
    }

    private static async Task StopProcessAsync(Process process)
    {
        if (process.HasExited)
            return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        await process.WaitForExitAsync(CancellationToken.None);
    }

    private sealed class MetadataContent : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
    }
}







