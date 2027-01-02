using System.Diagnostics;
using System.IO.Enumeration;

internal static class SetupActions
{
    internal static readonly string[] TaskActions = ["Enable", "Disable", "Start", "Stop", "Stop and disable", "Enable and start"];
    internal static readonly string[] ServiceActions = ["Start", "Stop", "Restart", "Automatic", "Automatic (delayed)", "Manual", "Disabled",
        "Stop and disable", "Manual and start", "Automatic and start", "Automatic (delayed) and start"];

    // With an empty include list, operate on the exact path; otherwise only matching files inside the folder.
    internal static Task FileActionAsync(string source, string? target, string include, string exclude,
        bool recursive, bool overwrite, CancellationToken token, Action<string> log, string sourceKind = "")
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        EnsureNotRoot(source);
        EnsureNoLinks(source);
        if (target is not null)
        {
            target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            EnsureNotRoot(target);
            EnsureNoLinks(target);
            if (SameOrChild(source, target) || SameOrChild(target, source))
                throw new InvalidDataException("Source and destination must not overlap.");
        }
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            log("Source not found: " + source);
            return Task.CompletedTask;
        }
        if (sourceKind == "File" && !File.Exists(source) || sourceKind == "Directory" && !Directory.Exists(source))
            throw new InvalidDataException("The source is not the expected " + sourceKind.ToLowerInvariant() + ": " + source);
        if (sourceKind == "File" && target is not null && Directory.Exists(target))
            throw new InvalidDataException("The destination is a directory, not the expected file: " + target);
        if (string.IsNullOrWhiteSpace(include))
        {
            if (!string.IsNullOrWhiteSpace(exclude))
                throw new InvalidDataException("Use include patterns (such as *) when specifying exclusions.");
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(source))
            {
                // Validate every descendant before deleting or moving a directory; do not follow junctions.
                if (target is not null || recursive)
                    foreach (var _ in SafeFiles(source, true, token)) { }
                if (target is null) Directory.Delete(source, recursive);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    Directory.Move(source, target);
                }
            }
            else if (target is null) File.Delete(source);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target, overwrite);
            }
            log(target is null ? "Deleted " + source : $"Moved {source} -> {target}");
            return Task.CompletedTask;
        }
        if (!Directory.Exists(source))
            throw new InvalidDataException("Pattern-based operations require a source folder.");
        var selected = SafeFiles(source, recursive, token)
            .Where(file => Matches(Path.GetRelativePath(source, file), include) && !Matches(Path.GetRelativePath(source, file), exclude)).ToArray();
        var operations = selected.Select(file => (Source: file, Target: target is null ? null : Path.Combine(target, Path.GetRelativePath(source, file)))).ToArray();
        foreach (var item in operations)
        {
            token.ThrowIfCancellationRequested();
            if (item.Target is null) continue;
            EnsureNoLinks(item.Target);
            if (Directory.Exists(item.Target) || !overwrite && File.Exists(item.Target))
                throw new IOException("Move destination already exists: " + item.Target);
        }
        foreach (var item in operations)
        {
            token.ThrowIfCancellationRequested();
            EnsureNoLinks(item.Source);
            if (item.Target is null) File.Delete(item.Source);
            else
            {
                EnsureNoLinks(item.Target);
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                File.Move(item.Source, item.Target, overwrite);
            }
            log(item.Target is null ? "Deleted " + item.Source : $"Moved {item.Source} -> {item.Target}");
        }
        log($"{operations.Length} file(s) matched.");
        return Task.CompletedTask;
    }

    private static bool Matches(string relative, string patterns) => patterns.Split([';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Any(pattern => FileSystemName.MatchesSimpleExpression(pattern.Replace('\\', '/'), relative.Replace('\\', '/'), ignoreCase: true)
            || FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(relative), ignoreCase: true));

    private static IEnumerable<string> SafeFiles(string folder, bool recursive, CancellationToken token)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            token.ThrowIfCancellationRequested();
            var flags = File.GetAttributes(path);
            if (flags.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("File operation refuses symbolic links or junctions: " + path);
            if (flags.HasFlag(FileAttributes.Directory))
            {
                if (recursive) foreach (var file in SafeFiles(path, true, token)) yield return file;
            }
            else yield return path;
        }
    }

    private static bool SameOrChild(string parent, string candidate) => string.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase)
        || candidate.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void EnsureNotRoot(string path)
    {
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("File operations cannot target a drive or share root.");
    }

    private static void EnsureNoLinks(string path) => SetupPathSafety.EnsureNoLinks(path, "File operation refuses symbolic links or junctions: ");

    internal static void ValidateAction(string name, string action, string[] allowed, bool wildcards = false)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || name.IndexOfAny(['[', ']']) >= 0
            || name.StartsWith('-') || name.StartsWith('/') || name.StartsWith(@"\\")
            || (allowed == ServiceActions && name.Contains('\\')))
            throw new InvalidDataException("Enter a valid local task or service name.");
        if (!wildcards && name.IndexOfAny(['*', '?']) >= 0)
            throw new InvalidDataException("Enable Use wildcards to enter a pattern.");
        if (wildcards && !name.Any(char.IsLetterOrDigit))
            throw new InvalidDataException("Include a letter or digit to narrow the pattern.");
        if (!allowed.Contains(action, StringComparer.Ordinal))
            throw new InvalidDataException("Unsupported action: " + action);
    }

    internal static Task ScheduledTaskAsync(string name, string action, CancellationToken token, Action<string> log)
    {
        ValidateAction(name, action, TaskActions);
        string[] args = action switch
        {
            "Start" => ["/Run", "/TN", name],
            "Stop" => ["/End", "/TN", name],
            "Enable" => ["/Change", "/TN", name, "/ENABLE"],
            "Disable" => ["/Change", "/TN", name, "/DISABLE"],
            _ => throw new InvalidDataException("Expected a single task action."),
        };
        return RunAsync(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args, token, log);
    }

    internal static Task ServiceAsync(string name, string action, CancellationToken token, Action<string> log)
    {
        ValidateAction(name, action, ServiceActions);
        // sc.exe handles startup types (including delayed automatic); service transitions use a
        // fixed PowerShell command and a bounded wait, with a literal value rather than a script input.
        if (action is "Automatic" or "Automatic (delayed)" or "Manual" or "Disabled")
        {
            var mode = action switch { "Automatic" => "auto", "Automatic (delayed)" => "delayed-auto", "Manual" => "demand", _ => "disabled" };
            return RunAsync(Path.Combine(Environment.SystemDirectory, "sc.exe"), ["config", name, "start=", mode], token, log);
        }
        if (action is not ("Start" or "Stop" or "Restart")) throw new InvalidDataException("Expected a single service action.");
        var literal = "'" + name.Replace("'", "''") + "'";
        var command = "$ErrorActionPreference='Stop'; $svc=Get-Service -Name " + literal + "; " + (action switch
        {
            "Start" => "Start-Service -InputObject $svc; $svc.WaitForStatus('Running',[TimeSpan]::FromSeconds(60))",
            "Stop" => "Stop-Service -InputObject $svc; $svc.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(60))",
            _ => "if ($svc.Status -ne 'Stopped') {Stop-Service -InputObject $svc; $svc.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(60))}; Start-Service -InputObject $svc; $svc.WaitForStatus('Running',[TimeSpan]::FromSeconds(60))"
        });
        if (action == "Start") command = "$ErrorActionPreference='Stop'; $svc=Get-Service -Name " + literal + "; if ($svc.Status -ne 'Running') {Start-Service -InputObject $svc; $svc.WaitForStatus('Running',[TimeSpan]::FromSeconds(60))}";
        if (action == "Stop") command = "$ErrorActionPreference='Stop'; $svc=Get-Service -Name " + literal + "; if ($svc.Status -ne 'Stopped') {Stop-Service -InputObject $svc; $svc.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(60))}";
        return RunAsync(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command))], token, log);
    }

    // Only for setup-owned helpers. Kill is asynchronous and the caller may need
    // to remove the helper's temporary files as soon as cancellation propagates.
    internal static async Task WaitForToolAsync(Process process, CancellationToken token)
    {
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync();
            throw;
        }
    }

    internal static async Task RunAsync(string executable, string[] args, CancellationToken token, Action<string> log)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start " + executable);
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await WaitForToolAsync(process, token);
        var stdout = await output; var stderr = await error;
        if (!string.IsNullOrWhiteSpace(stdout)) log(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr)) log(stderr.Trim());
        if (process.ExitCode != 0) throw new InvalidDataException($"{Path.GetFileName(executable)} failed (exit {process.ExitCode}). Check the name and administrator permissions.");
    }
}
