using System.Diagnostics;
using System.Xml.Linq;

internal sealed record ScriptHook(string Phase, string Shell, string Text)
{
    private const string SetupChain = "KETARIN_SETUP_CHAIN";
    private static readonly AsyncLocal<(string Setup, string Post)?> ParentChains = new();
    internal static string GetSetupChain() => ParentChains.Value?.Setup ?? Environment.GetEnvironmentVariable(SetupChain) ?? "";
    internal static string GetPostCommandChain() => ParentChains.Value?.Post
        ?? Environment.GetEnvironmentVariable(Ketarin.ApplicationJob.PostCommandChain) ?? "";

    internal static async Task<T> InheritChainsAsync<T>(string setup, string post, Func<Task<T>> action)
    {
        var previous = ParentChains.Value;
        ParentChains.Value = (setup, post);
        try { return await action(); }
        finally { ParentChains.Value = previous; }
    }

    public static ScriptHook? Read(XElement job, bool before)
    {
        var element = before ? "ExecutePreCommand" : "ExecuteCommand";
        var text = (string?)job.Element(element);
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var shell = (string?)job.Element(element + "Type") ?? "Batch";
        if (shell is not ("Batch" or "PowerShell" or "CS" or "Python"))
            throw new InvalidDataException($"Unsupported script type '{shell}' in {element}.");
        return new(before ? "Pre-download" : "Post-download", shell, text);
    }

    internal static ScriptHook? ReadGlobal(XElement job, bool before) =>
        ReadGlobal(job, before ? "ExecutePreCommand" : "ExecuteCommand",
            before ? "Global pre-download" : "Global post-download");

    internal static ScriptHook? ReadGlobal(XElement job, string name, string phase) => ReadWorkspace(job.Parent, name, phase);

    internal static ScriptHook? ReadWorkspace(XElement? root, string name, string phase)
    {
        var settings = WorkspaceDefaults.Section(root, "GlobalHooks");
        var text = (string?)settings?.Element(name);
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var shell = (string?)settings?.Element(name + "Type") ?? "Batch";
        if (shell is not ("Batch" or "PowerShell" or "CS" or "Python"))
            throw new InvalidDataException($"Unsupported global hook script type '{shell}'.");
        return new(phase, shell, text);
    }

    public async Task<int> RunAsync(XElement job, string? output, Uri? url, CancellationToken cancellationToken, Action<string> log,
        bool alreadyExpanded = false, bool downloadControl = false, string? workingDirectory = null, Action<string>? outputLine = null,
        string? errorMessage = null, bool applyScriptChanges = true, string? responseFileName = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        applyScriptChanges &= Environment.GetEnvironmentVariable("KETARIN_SCRIPT_PREVIEW") != "1";
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var batch = Shell == "Batch";
        var python = Shell == "Python";
        var usePowerShell7 = Shell == "PowerShell" && PowerShellRuntime.Use7;
        var workspaceOnly = Phase == "Batch completion";
        var failureControl = Phase == "Update failure" && Shell != "CS";
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var temp = Path.GetFullPath(Path.Combine(tempRoot, $"ketarin-{Guid.NewGuid():N}"));
        if (!string.Equals(Path.GetDirectoryName(temp), tempRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid script temporary directory.");
        Directory.CreateDirectory(temp);
        var script = Path.Combine(temp, batch ? "hook.cmd" : python ? "hook.py" : "hook.ps1");
        var cleanupAfterExit = true;
        try
        {
            var text = Text;
            if (!alreadyExpanded && Shell != "CS")
            {
                var context = workspaceOnly ? Ketarin.ApplicationJob.Snapshot(job, workspaceOnly: true).Element("ApplicationJob")! : job;
                using var client = JobVariables.CreateClient(context);
                var variables = new JobVariables(client, context, log, forUpdate: downloadControl);
                variables.SetSetupFile(output ?? "");
                variables.SetScriptUrl(url);
                if (responseFileName is not null)
                    variables.SetResponseFileName(responseFileName);
                text = await variables.ExpandAsync(text, cancellationToken, keepUnknown: true);
            }
            var folder = workingDirectory ?? (output is null ? AppContext.BaseDirectory : Path.GetDirectoryName(output)!);
            var executeBackground = batch && text.TrimEnd().EndsWith('&');
            if (executeBackground)
                text = text.TrimEnd().TrimEnd('&');
            ProcessStartInfo info;
            if (Shell == "CS")
            {
                info = await InlineCSharp.PrepareAsync(temp, text, job, output, folder, cancellationToken,
                    workspaceOnly: workspaceOnly);
            }
            else
            {
                await File.WriteAllTextAsync(script, text + Environment.NewLine,
                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: !batch), cancellationToken);
                info = new ProcessStartInfo
                {
                    FileName = python ? "" : batch ? Path.Combine(windows, "cmd.exe")
                        : usePowerShell7 ? PowerShellRuntime.Required7() : PowerShellRuntime.WindowsPowerShell,
                    WorkingDirectory = folder,
                };
                if (batch)
                {
                    var launchScript = script;
                    if (executeBackground)
                    {
                        launchScript = Path.Combine(temp, "background.cmd");
                        await File.WriteAllTextAsync(launchScript, """
                            @echo off
                            "%KETARIN_BACKGROUND_CMD%" /d /s /c ""%~dp0hook.cmd"" >nul 2>&1
                            del /q "%~dp0hook.cmd" "%~f0" & rd "%~dp0."
                            """, cancellationToken);
                        info.Environment["KETARIN_BACKGROUND_CMD"] = info.FileName;
                    }
                    foreach (var argument in new[] { "/d", "/c", launchScript })
                        info.ArgumentList.Add(argument);
                }
                else if (python)
                {
                    var interpreter = PythonExecutable.Find();
                    info.FileName = interpreter.Executable;
                    if (interpreter.Launcher) info.ArgumentList.Add("-3");
                    info.ArgumentList.Add("-u");
                    info.ArgumentList.Add(script);
                    info.Environment["PYTHONUTF8"] = "1";
                }
                else
                {
                    info.Environment["KETARIN_PS7_REQUIRED"] = usePowerShell7 ? "1" : "0";
                    await PowerShellHookContext.AttachAsync(info, job, temp, script, downloadControl,
                        cancellationToken, workspaceOnly, failureControl);
                }
            }
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            if (python || usePowerShell7)
            {
                info.StandardOutputEncoding = System.Text.Encoding.UTF8;
                info.StandardErrorEncoding = System.Text.Encoding.UTF8;
            }
            info.Environment["KETARIN_FILE"] = output;
            info.Environment["KETARIN_JOB_NAME"] = workspaceOnly ? "" : (string?)job.Element("Name") ?? "";
            info.Environment["KETARIN_URL"] = url?.AbsoluteUri ?? "";
            info.Environment["KETARIN_ERROR"] = errorMessage;
            if (!applyScriptChanges)
                info.Environment["KETARIN_SCRIPT_PREVIEW"] = "1";
            var identity = Ketarin.ApplicationJob.SetupIdentity(job);
            var setupChain = GetSetupChain() + (Phase == "Setup" ? "," + identity : "");
            var postChain = GetPostCommandChain() + (Phase is "Post-download" or "Global post-download" ? "," + identity : "");
            info.Environment[SetupChain] = setupChain;
            info.Environment[Ketarin.ApplicationJob.PostCommandChain] = postChain;

            await using var expansion = Shell == "PowerShell"
                ? new PowerShellVariableExpansion(job, workspaceOnly, output, url, log, cancellationToken,
                    allowVariableScripts: Phase != "Variable" && applyScriptChanges, responseFileName,
                    temp, folder, setupChain, postChain, applyScriptChanges) : null;
            if (expansion is not null)
                info.Environment["KETARIN_VARIABLE_PIPE"] = expansion.PipeName;
            log($"Running {Phase.ToLowerInvariant()} {(Shell == "PowerShell" ? usePowerShell7 ? "PowerShell 7" : "PowerShell 5.1" : Shell)} hook in {folder}");
            using var process = Process.Start(info) ?? throw new IOException("Could not start the script process.");
            if (executeBackground)
            {
                cleanupAfterExit = false;
                log($"{Phase} hook started in the background.");
                return 0;
            }
            try
            {
                var stdout = PumpAsync(process.StandardOutput, outputLine ?? log);
                var stderr = PumpAsync(process.StandardError, line => log($"stderr: {line}"));
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdout, stderr).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
                throw;
            }

            log($"{Phase} hook exit code: {process.ExitCode}");
            if (process.ExitCode != 0 && !(downloadControl && process.ExitCode is 2 or 3)
                && !(failureControl && (batch || process.ExitCode == 1)))
                throw new InvalidDataException($"{Phase} hook failed with exit code {process.ExitCode}.");
            cancellationToken.ThrowIfCancellationRequested();
            if (Shell == "CS" && applyScriptChanges)
                InlineCSharp.ApplySavedJob(temp, job, log, workspaceOnly);
            if (Shell == "PowerShell" && applyScriptChanges)
                PowerShellHookContext.ApplySavedChanges(temp, job, log, workspaceOnly);
            return process.ExitCode;
        }
        finally
        {

            if (cleanupAfterExit)
                CleanupTemporaryDirectory(temp, log);
        }
    }

    // A helper or scanner can briefly keep the script directory open after the
    // command has exited. Cleanup failure must not mask its real result.
    internal static void CleanupTemporaryDirectory(string temp, Action<string> log)
    {
        try
        {
            if (!Directory.Exists(temp)) return;
            if (File.GetAttributes(temp).HasFlag(FileAttributes.ReparsePoint))
            {
                log($"Could not clean up script temporary directory (reparse point): {temp}");
                return;
            }
            Directory.Delete(temp, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"Could not clean up script temporary directory: {temp}. {error.Message}");
        }
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> log)
    {
        while (await reader.ReadLineAsync() is { } line)
            log(line);
    }
}
