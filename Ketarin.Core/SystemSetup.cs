using System.Diagnostics;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;

internal static class SystemSetup
{
    internal static string[] Match(bool task, string pattern, IEnumerable<string> names)
    {
        SetupActions.ValidateAction(pattern, "Start", task ? SetupActions.TaskActions : SetupActions.ServiceActions, true);
        var parts = pattern.TrimStart('\\').Split('\\');
        bool Matches(string name)
        {
            var fields = name.TrimStart('\\').Split('\\');
            if (task && !pattern.Contains('\\'))
                return FileSystemName.MatchesSimpleExpression(pattern, fields[^1], true);
            return fields.Length == parts.Length && parts.Select((part, i) =>
                FileSystemName.MatchesSimpleExpression(part, fields[i], true)).All(match => match);
        }
        return names.Where(Matches).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<string[]> PreviewAsync(bool task, string pattern, CancellationToken token)
    {
        SetupActions.ValidateAction(pattern, "Start", task ? SetupActions.TaskActions : SetupActions.ServiceActions, true);
        token.ThrowIfCancellationRequested();
        // The script only reads names. No user input is sent to the shell.
        var query = task ? "Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName }"
            : "Get-Service | ForEach-Object { $_.Name }";
        var script = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); " +
            "ConvertTo-Json -Compress -InputObject @(" + query + ")";
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Could not list Windows items.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await SetupActions.WaitForToolAsync(process, timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Listing Windows items timed out."); }
        await errors;
        var json = await output;
        if (process.ExitCode != 0) throw new IOException("Could not list Windows items. Check permissions and Windows PowerShell availability.");
        try { return Match(task, pattern, JsonSerializer.Deserialize<string[]>(json) ?? []); }
        catch (JsonException e) { throw new InvalidDataException("Could not read the Windows item list.", e); }
    }

    internal static async Task RunAsync(bool task, string name, string action, bool wildcards,
        CancellationToken token, Action<string> log)
    {
        string[] names = wildcards ? await PreviewAsync(task, name, token) : [name];
        if (names.Length == 0) throw new InvalidDataException($"No matches for {name}.");
        if (wildcards) log($"Matched {names.Length} for {name}: {string.Join(", ", names)}");
        await ApplyAsync(task, names, action, token, (target, operation) => task
            ? SetupActions.ScheduledTaskAsync(target, operation, token, log)
            : SetupActions.ServiceAsync(target, operation, token, log));
    }

    internal static async Task ApplyAsync(bool task, string[] names, string action, CancellationToken token,
        Func<string, string, Task> apply)
    {
        // Validate the complete snapshot before making the first change.
        foreach (var name in names)
            SetupActions.ValidateAction(name, action, task ? SetupActions.TaskActions : SetupActions.ServiceActions);
        string[] operations = action switch
        {
            "Stop and disable" => ["Stop", task ? "Disable" : "Disabled"],
            "Enable and start" => ["Enable", "Start"],
            "Manual and start" or "Automatic and start" or "Automatic (delayed) and start" =>
                [action[..^" and start".Length], "Start"],
            _ => [action]
        };
        foreach (var name in names)
        foreach (var operation in operations)
        {
            token.ThrowIfCancellationRequested();
            await apply(name, operation);
        }
    }
}
