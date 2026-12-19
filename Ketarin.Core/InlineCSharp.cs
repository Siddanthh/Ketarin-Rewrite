using System.Diagnostics;
using System.Xml.Linq;

internal static class InlineCSharp
{
    private static readonly object SavedChangesGate = new();

    internal static async Task<ProcessStartInfo> PrepareAsync(
        string directory, string code, XElement job, string? output, string workingDirectory, CancellationToken token,
        bool compileOnly = false, bool workspaceOnly = false)
    {
        var project = Path.Combine(directory, "Hook.csproj");
        var projectXml = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("AssemblyName", "Ketarin.InlineHook"),
                new XElement("OutputType", "Exe"),
                new XElement("TargetFramework", "net10.0-windows"),
                new XElement("UseWindowsForms", "true"),
                new XElement("SkipResolvePackageAssets", "true"),
                new XElement("GenerateDependencyFile", "false"),
                new XElement("GenerateRuntimeConfigurationFiles", "false"),
                new XElement("UseAppHost", "false"),
                new XElement("Nullable", "enable")),
            new XElement("ItemGroup",
                // The #line mapping below must refer to a real file for deterministic/debug-source embedding.
                // It is only the user-script body, not a standalone C# compilation unit.
                new XElement("Compile", new XAttribute("Remove", "Ketarin-script.cs")),
                new XElement("Reference", new XAttribute("Include", "Ketarin.Core"),
                    new XElement("HintPath", typeof(InlineCSharp).Assembly.Location))));
        await File.WriteAllTextAsync(project, projectXml.ToString(), token);
        await File.WriteAllTextAsync(Path.Combine(directory, "Ketarin-script.cs"), code, token);

        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Text;
            using System.Windows.Forms;
            using System.Xml.Linq;

            namespace Ketarin;

            internal static class UserHook
            {
                [STAThread]
                private static void Main()
                {
                    try
                    {
                        Directory.SetCurrentDirectory(Environment.GetEnvironmentVariable("KETARIN_WORKING_DIRECTORY")!);
                        var workspace = XDocument.Load(Environment.GetEnvironmentVariable("KETARIN_JOB_XML")!);
                        var app = new ApplicationJob(workspace.Root!.Element("ApplicationJob")!,
                            Environment.GetEnvironmentVariable("KETARIN_FILE"),
                            Environment.GetEnvironmentVariable("KETARIN_STARTUP_DIRECTORY")!);
                        UrlVariable.SetScriptJob(app);
                        Snippet.SetScriptWorkspace(workspace.Root!);
                        ApplicationJob.TemplateValuePrompt = PromptTemplateValue;
                        ApplicationJob.TemplateRefreshPrompt = ConfirmTemplateRefresh;
                        Execute(null, Environment.GetEnvironmentVariable("KETARIN_WORKSPACE_HOOK") == "1" ? null! : app);
                    }
                    catch (Exception error)
                    {
                        Console.Error.WriteLine(error);
                        Environment.ExitCode = 1;
                    }
                }

                private static void Execute(IWin32Window? owner, ApplicationJob app)
                {
            #line 1 "Ketarin-script.cs"
            {{code}}
            #line default
                }

                private static void Abort(string message) => throw new ApplicationException(message);

                private static string? PromptTemplateValue(object? owner, JobTemplate.ValueRequest request)
                {
                    if (!Environment.UserInteractive)
                        return request.DefaultValue ?? (request.Options.Length > 0 ? request.Options[0] : null);
                    var window = owner as IWin32Window;
                    using var form = new Form { Text = $"Template value for {request.Name}", Width = 440, Height = 145,
                        StartPosition = window is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                        MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = window is null };
                    var input = new ComboBox { Left = 14, Top = 14, Width = 385,
                        DropDownStyle = request.AllowCustomValue ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList };
                    input.Items.AddRange(request.Options);
                    if (request.AllowCustomValue)
                        input.Text = request.DefaultValue ?? "";
                    else
                        input.SelectedIndex = Math.Max(0, Array.IndexOf(request.Options, request.DefaultValue));
                    var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 236, Top = 52 };
                    var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 322, Top = 52 };
                    form.Controls.AddRange([input, ok, cancel]);
                    form.AcceptButton = ok;
                    form.CancelButton = cancel;
                    return form.ShowDialog(window) == DialogResult.OK ? input.Text : null;
                }

                private static bool? ConfirmTemplateRefresh(object? owner, int count) => !Environment.UserInteractive ? false :
                    MessageBox.Show(owner as IWin32Window, $"Refresh {count} existing job(s) from this template?",
                        "Ketarin templates", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch
                    {
                        DialogResult.Yes => true,
                        DialogResult.No => false,
                        _ => null,
                    };
            }

            """;
        await File.WriteAllTextAsync(Path.Combine(directory, "Program.cs"), source, token);
        var jobPath = Path.Combine(directory, "job.xml");
        var context = Ketarin.ApplicationJob.Snapshot(job, workspaceOnly);
        await File.WriteAllTextAsync(jobPath, context.ToString(), token);

        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrWhiteSpace(host) || !File.Exists(host))
            host = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!File.Exists(host))
            throw new InvalidDataException("Inline C# needs the .NET 10 SDK.");

        var binaries = Path.Combine(directory, "compiled");
        var build = new ProcessStartInfo(host) { WorkingDirectory = directory };
        foreach (var argument in new[] { "build", project, "--no-restore", "--nologo", "--verbosity", "quiet", "--output", binaries })
            build.ArgumentList.Add(argument);
        build.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        if (compileOnly)
            return build;

        if (await GetBuildErrorAsync(build, token) is { } error)
            throw new InvalidDataException($"Could not compile inline C#.{Environment.NewLine}{error}");

        var runtimeConfig = Path.Combine(directory, "Hook.runtimeconfig.json");
        await File.WriteAllTextAsync(runtimeConfig, """
            {"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.WindowsDesktop.App","version":"10.0.0"}}}
            """, token);
        var info = new ProcessStartInfo(host) { WorkingDirectory = directory };
        foreach (var argument in new[] { "exec", "--runtimeconfig", runtimeConfig, Path.Combine(binaries, "Ketarin.InlineHook.dll") })
            info.ArgumentList.Add(argument);
        info.Environment["KETARIN_JOB_XML"] = jobPath;
        info.Environment["KETARIN_SCRIPT_RESULT"] = Path.Combine(directory, "result.xml");
        info.Environment["KETARIN_FILE"] = output;
        info.Environment["KETARIN_WORKING_DIRECTORY"] = workingDirectory;
        info.Environment["KETARIN_WORKSPACE_HOOK"] = workspaceOnly ? "1" : "0";
        info.Environment["KETARIN_STARTUP_DIRECTORY"] =
            Environment.GetEnvironmentVariable("KETARIN_STARTUP_DIRECTORY") ?? AppContext.BaseDirectory;
        return info;
    }

    internal static async Task<string?> ValidateAsync(string code, CancellationToken token)
    {
        var directory = Directory.CreateTempSubdirectory("ketarin-validate-").FullName;
        try
        {
            var info = await PrepareAsync(directory, code, new XElement("ApplicationJob"), null, directory,
                token, compileOnly: true);
            return await GetBuildErrorAsync(info, token);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<string?> GetBuildErrorAsync(ProcessStartInfo info, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var process = Process.Start(info) ?? throw new IOException("Could not start the C# compiler.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        var text = ((await output) + Environment.NewLine + (await errors)).Trim();
        return process.ExitCode == 0 ? null : text;
    }

    internal static void ApplySavedJob(string directory, XElement job, Action<string> log, bool workspaceOnly)
    {
        lock (SavedChangesGate)
            ApplyChanges(directory, job, log, workspaceOnly);
    }

    private static void ApplyChanges(string directory, XElement job, Action<string> log, bool workspaceOnly)
    {
        var path = Path.Combine(directory, "result.xml");
        var workspace = job.Document;
        var globalsPath = path + ".globals";
        if (workspace is not null && File.Exists(globalsPath))
        {
            var snapshot = XElement.Load(Path.Combine(directory, "job.xml"));
            var original = snapshot.Element("GlobalVariables")!;
            var updated = XElement.Load(globalsPath);
            SharedVariables.ApplyScriptChanges(workspace, original, updated, workspaceOnly ? null : SharedVariables.CategoryName(snapshot.Element("ApplicationJob")!));
            log("Applied shared global variable changes saved by C# hook.");
        }
        if (workspace is not null)
        {
            if (Ketarin.Snippet.Apply(path, workspace))
                log("Applied workspace snippet changes saved by C# hook.");
            ScriptJobImports.Apply(path, workspace, log);
        }
        if (workspaceOnly || ScriptJobImports.ClearsWorkspace(path))
            return;
        if (File.Exists(path + ".delete"))
        {
            if (workspace is not null)
            {
                InstallLists.RemoveJobReferences(workspace, [job]);
                job.Remove();
                log("Removed the job as requested by its C# hook.");
            }
            return;
        }
        if (!File.Exists(path))
            return;
        using var stream = File.OpenRead(path);
        var result = BackupFile.ReadXml(stream).Root!.Elements("ApplicationJob").Single();
        if (BackupFile.IsSharingDisabled(job))
            result.SetElementValue("CanBeShared", false);
        if (BackupFile.IsSharingDisabled(result))
            result.SetElementValue("ShareApplication", false);
        foreach (var attribute in new[] { ChangeIndicator.NameAttribute, ChangeIndicator.ValueAttribute })
            job.SetAttributeValue(attribute, (string?)result.Attribute(attribute));
        string[] mutableFields = ["Name", "Category", "TargetPath", "PreviousLocation", "FixedDownloadUrl", "WebsiteUrl",
            "UserAgent", "HttpReferer", "UserNotes", "VariableChangeIndicator", "HashVariable",
            "CheckForUpdatesOnly", "DeletePreviousFile", "IgnoreFileInformation", "ExclusiveDownload", "Enabled",
            "Variables", "ExecuteCommand", "ExecuteCommandType", "ExecutePreCommand", "ExecutePreCommandType",
            "NumberOfRevisions", "HashType", "SetupInstructions", "CanBeShared", "ShareApplication",
            "LastFileSize", "LastFileDate", "LastUpdated", "DownloadDate", "SourceTemplate", "SourceType", "DateAdded",
            "CachedPadFileVersion"];
        foreach (var field in mutableFields)
        {
            var value = result.Element(field);
            if (XNode.DeepEquals(value, job.Element(field)))
                continue;
            job.Element(field)?.Remove();
            if (value is not null)
                job.Add(new XElement(value));
            if (field == "PreviousLocation")
                job.Element("PreviousRelativeLocation")?.Remove();
        }
        log("Applied job changes saved by C# hook.");
    }
}
