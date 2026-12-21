#nullable enable
using System.Xml.Linq;

internal static class ConversionTests
{
    private static XElement Job(string url, params XElement[] fields) => new("ApplicationJob", new XElement("Name", "Synthetic fixture"),
        new XElement("SourceType", "FixedUrl"), new XElement("FixedDownloadUrl", url), fields);
    private static XElement Variable(string name, string type, params XElement[] fields) => new("item", new XElement("key", new XElement("string", name)),
        new XElement("value", new XElement("UrlVariable", new XElement("VariableType", type), fields)));
    private static XElement Source(string url, string type, params XElement[] fields)
    {
        var job = Job(url, fields);
        var changes = JobConversion.Find(job).ToArray();
        Require(changes.Length == 1 && changes[0].IsSource && changes[0].After.Name == type, "Expected source " + type + " for " + url);
        changes[0].Apply();
        Require((string?)job.Element("SourceType") == type && (string?)job.Element("FixedDownloadUrl") == url, "Original source was not preserved.");
        Require(!JobConversion.Find(job).Any(), "Applied source should not be proposed twice.");
        return job.Element(type)!;
    }
    private static void Require(bool result, string reason) { if (!result) throw new Exception(reason); }
    private static XElement Step(string script, string lang = "Batch") => new("SetupInstruction", new XAttribute(SetupPlan.InstructionType, "CustomSetupInstruction"),
        new XElement("Type", lang), new XElement("Code", script));
    private static XElement Setup(string script, string kind)
    {
        var job = Job("https://example.test/file.zip", new XElement("SetupInstructions", Step(script)));
        var change = JobConversion.Find(job).Single();
        Require(!change.IsSource && (string?)change.After.Attribute(SetupPlan.InstructionType) == kind + "Instruction", script);
        change.Apply();
        Require(!JobConversion.Find(job).Any(), "Converted step should not recur.");
        return change.After;
    }
    public static async Task Run()
    {
        var release = Source("https://github.com/example/project/releases/download/v1.2/app.zip", "GitHubRelease");
        Require((string?)release.Element("Tag") == "v1.2", "Pinned release changed.");
        Source("https://github.com/example/project/releases/latest/download/app.zip", "GitHubRelease");
        Source("https://raw.githubusercontent.com/example/project/main/src/app.py", "GitHubRawFile");
        Source("https://github.com/example/project/archive/refs/heads/main.zip", "GitHubArchive");
        Source("https://nightly.link/example/project/workflows/build.yml/main/win-x64.zip", "GitHubArtifact");
        Source("https://gitlab.com/example/project/-/releases/v1/downloads/app.zip", "GitLabRelease");
        Source("https://codeberg.org/example/project/releases/download/v1/app.zip", "ForgejoRelease");
        Source("https://sourceforge.net/projects/example/files/windows/app.zip/download", "SourceForgeRelease");
        var vars = new XElement("Variables",
            Variable("version", "RegularExpression", new XElement("Url", "https://github.com/example/project/releases/latest"), new XElement("Regex", @"Release v([\d.]+)")),
            Variable("url", "Textual", new XElement("TextualContent", "https://github.com/example/project/releases/download/v{version}/app-{version}-x64.zip")));
        var converted = Source("{url}", "GitHubRelease", new XElement(vars));
        Require((string?)converted.Element("Asset") == "app-*-x64.zip", "Asset pattern mismatch.");
        Require(!JobConversion.Find(Job("{url}", new XElement(vars), new XElement("TargetPath", @"D:\{version}\file.zip"))).Any(), "Custom version dependency changed.");
        var net = new XElement("Variables", Variable("version", "RegularExpression", new XElement("Url", "https://dotnet.microsoft.com/en-us/download/dotnet/10.0"), new XElement("Regex", @"Runtime ([\d.]+)")));
        Source("https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/{version}/windowsdesktop-runtime-{version}-win-x64.exe", "DotNetRelease", net);
        Require(!JobConversion.Find(Job("https://github.com/example/project/releases/latest/download/app.zip / https://example.test/mirror.zip")).Any(), "Mirror fallback was discarded.");
        Require(!JobConversion.Find(Job("https://example.test/file.zip")).Any(), "Unknown source converted.");
        var extract = Setup("""7z e -y -r -o"D:\Some Folder" "{file}" "plugin.dll" """, "ExtractArchive");
        Require((string?)extract.Element("Destination") == @"D:\Some Folder", "Quoted archive destination was misread.");
        Require((string?)extract.Element("Flatten") == "true", "Flatten flag lost.");
        Setup("""7z x -y -o"D:\Some Folder" "{file}" """, "ExtractArchive");
        var bins = Setup("""7z x -o"C:\bins" {file} -aoa""", "ExtractArchive");
        Require((string?)bins.Element("Destination") == @"C:\bins" && (string?)bins.Element("Flatten") == "false"
            && (string?)bins.Element("Overwrite") == "true" && (string?)bins.Element("Include") == "", "Explicit overwrite conversion lost its settings.");
        var plugins = Setup("""7z x -o"%appdata%\VapourSynth\plugins64" {file} -aoa""", "ExtractArchive");
        Require((string?)plugins.Element("Destination") == @"%appdata%\VapourSynth\plugins64", "AppData destination was not preserved.");
        Setup("""7za e -aoa -o"%LOCALAPPDATA%\Example Folder" "{file}" """, "ExtractArchive");
        var disabled = Step("""7z x -o"C:\bins" {file} -aoa""");
        disabled.Add(new XElement("Enabled", false), new XElement("Description", "Extract later"));
        var convertedDisabled = JobConversion.Find(Job("https://example.test/file.zip", new XElement("SetupInstructions", disabled))).Single();
        Require(!SetupPlan.IsEnabled(convertedDisabled.After) && (string?)convertedDisabled.After.Element("Description") == "Extract later",
            "Conversion lost the disabled flag or instruction description.");
        foreach (var rejected in new[] {
            """7z x -o"%USERPROFILE%\out" {file} -aoa""",
            """7z x -o%APPDATA%\out {file} -aoa""",
            """7z x -o"%APPDATA%\%TEMP%" {file} -aoa""",
            """7z x -o"C:\bins" "%APPDATA%\archive.7z" -aoa""",
            """7z x -o"C:\bins" {file} -aos""",
            """7z x -o"%APPDATA%\out" {file} -aoa && echo bad""" })
            Require(SetupScriptConversion.Convert(Step(rejected)) is null, "Unsafe or ambiguous command converted: " + rejected);
        Setup("""copy /y "{file}" "D:\Apps\app.exe" """, "CopyFile");
        Setup("""move /y "{file}" "D:\Apps\app.exe" """, "MovePath");
        Require((string?)Setup("""del /q "D:\Apps\obsolete.exe" """, "DeletePath").Element("SourceKind") == "File", "Delete type guard absent.");
        Require((string?)Setup("""rd /s /q "D:\Apps\old" """, "DeletePath").Element("SourceKind") == "Directory", "Delete type guard absent.");
        Setup("""reg import "D:\Apps\settings.reg" /reg:64""", "Registry");
        Setup("""reg add "HKCU\Software\Fixture" /v Example /t REG_DWORD /d 1 /f""", "Registry");
        Setup("""schtasks /change /tn "\Folder\Task" /disable""", "ScheduledTask");
        Setup("sc stop Example", "WindowsService"); Setup("sc config Example start= disabled", "WindowsService");
        foreach (var script in new[] { "7z x -y -psecret -oD:\\out {file}", "copy /y {file} D:\\out.exe && echo Done", "del /q %TEMP%\\file.exe", "copy /y {file} D:\\dir", "7z.exe.bat x -y -oD:\\out {file}", "7z x -y -oD:\\out {file} plugin.dll" })
            Require(!JobConversion.Find(Job("https://example.test/app", new XElement("SetupInstructions", Step(script)))).Any(), "Unsafe/ambiguous command converted: " + script);
        var py = Job("https://example.test/app", new XElement("ExecuteCommandType", "Python"),
            new XElement("ExecuteCommand", "import os\nprint('PYTHON-FIXTURE:' + os.environ['KETARIN_JOB_NAME'])\nprint(r'{appname}')"));
        var logs = new List<string>();
        await ScriptHook.Read(py, false)!.RunAsync(py, null, null, CancellationToken.None, logs.Add);
        Require(logs.Contains("PYTHON-FIXTURE:Synthetic fixture") && logs.Contains("Synthetic fixture"), "Python hook did not receive variables or log output: " + string.Join("\n", logs));
        Console.WriteLine("PASS: source conversion, setup conversion, unsafe command rejection, Python hook expansion and output.");
    }
}

