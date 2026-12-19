import os
import subprocess
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Thread
import xml.etree.ElementTree as ET

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
namespace = "http://www.w3.org/2001/XMLSchema-instance"


def invoke(*args, expected_exit=0):
    result = subprocess.run(["dotnet", str(dll), *map(str, args)], capture_output=True, text=True, timeout=35,
                            env=os.environ | {"KETARIN_SHARED_VARIABLES": str(globals_file)})
    assert result.returncode == expected_exit, result
    return result.stdout + result.stderr


with TemporaryDirectory(dir=Path(__file__).resolve().parent) as temp:
    folder = Path(temp)
    globals_file = folder / "globals.xml"
    backup = folder / "jobs.xml"
    package = folder / "sample.bin"
    package.write_bytes(b"123456789")

    root = ET.fromstring("""<Jobs><GlobalVariables><item><key><string>base</string></key>
      <value><UrlVariable><VariableType>Textual</VariableType><TextualContent>https://example.test</TextualContent></UrlVariable></value>
      </item></GlobalVariables><ApplicationJob Guid="a75cb41c-3d13-4963-9443-67635647402a">
      <Name>Script job</Name><HashType>Crc</HashType><HashVariable>{crc}</HashVariable>
      <FixedDownloadUrl>{base}/{label}</FixedDownloadUrl>
      <Variables><item><key><string>crc</string></key><value><UrlVariable>
        <VariableType>Textual</VariableType><TextualContent>CBF43926</TextualContent>
      </UrlVariable></value></item></Variables>
    </ApplicationJob></Jobs>""")
    job = root.find("ApplicationJob")
    ET.SubElement(job, "PreviousLocation").text = str(package)
    steps = ET.SubElement(job, "SetupInstructions")
    step = ET.SubElement(steps, "SetupInstruction", {f"{{{namespace}}}type": "CustomSetupInstruction"})
    ET.SubElement(step, "Type").text = "CS"
    code = ET.SubElement(step, "Code")
    code.text = """
var item = new UrlVariable("label", app.Variables) { VariableType = UrlVariable.Type.Textual };
app.Variables.Add("label", item);
item.TextualContent = "configured";
if (!UrlVariable.IsVariableUsedInString("label", "{label:toupper}") ||
    UrlVariable.Replace("{label:toupper}/{other}", "label", "configured", app) != "CONFIGURED/{other}" ||
    item.ReplaceInString("value={label}") != "value=configured" ||
    item.GetExpandedTextualContent(DateTime.MinValue) != "configured")
    throw new InvalidOperationException("Legacy variable helper failed");
var clone = (UrlVariable)item.Clone();
clone.TextualContent = "copy";
if (item.TextualContent != "configured" || clone.ToString() != "label" || item.CreateRegex() != null)
    throw new InvalidOperationException("Legacy variable clone or regex guard failed");
clone.VariableType = UrlVariable.Type.RegularExpression;
clone.Regex = "version";
if (clone.CreateRegex()?.IsMatch("VERSION") != true)
    throw new InvalidOperationException("Legacy regex flags failed");
clone.Regex = "[";
if (clone.CreateRegex() != null)
    throw new InvalidOperationException("Invalid regex should return null");
if (app.Variables.ReplaceAllInString("{label} {missing}") != "configured {missing}")
    throw new InvalidOperationException("Variable expansion failed");
if (!app.GetXmlWithoutGlobalVariables().Contains("https://example.test/{label}"))
    throw new InvalidOperationException("Global variable export failed");
app.ExecuteCommandType = ScriptType.PowerShell;
app.HashType = HashType.Crc;
app.NumberOfRevisions = 3;
var ownerless = new ApplicationJob.UrlVariableCollection();
var configured = new ApplicationJob.UrlVariableCollection(app);
configured.Add("label", (UrlVariable)item.Clone());
if (ownerless.Parent != null || configured.Parent != app || configured.ContainsKey("crc") ||
    configured.ReplaceAllInString("{base}/{label}") != "https://example.test/configured")
    throw new InvalidOperationException("Detached collection borrowed local variables or lost profile globals");
var second = new ApplicationJob { Name = "Second job" };
configured.Parent = second;
if (configured.ReplaceAllInString("{appname}/{label}") != "Second job/configured" || !app.Variables.ContainsKey("crc"))
    throw new InvalidOperationException("Collection owner did not change independently");
app.Variables = configured;
app.Variables = null!;
if (app.Variables != configured || configured.Parent != app || configured["label"].Parent != configured ||
    System.Linq.Enumerable.Count(app.Xml.Element("Variables")!.Elements("item")) != 1)
    throw new InvalidOperationException("ApplicationJob did not adopt the replacement collection");
var detachedGlobals = new UrlVariable.GlobalUrlVariableCollection();
detachedGlobals.Add("demo", new UrlVariable { Name = "demo", CachedContent = "local" });
if (detachedGlobals.ReplaceAllInString("{demo}/{base}") != "local/{base}" ||
    UrlVariable.GlobalVariables.ContainsKey("demo"))
    throw new InvalidOperationException("Detached globals borrowed the workspace scope");
UrlVariable.GlobalVariables.Remove("base");
UrlVariable.GlobalVariables.Add("unsaved", new UrlVariable { Name = "unsaved", CachedContent = "draft" });
UrlVariable.ReloadGlobalVariables();
if (app.Variables.ReplaceAllInString("{base}/{unsaved}") != "https://example.test/{unsaved}" ||
    UrlVariable.GlobalVariables.ContainsKey("unsaved"))
    throw new InvalidOperationException("Reload did not restore the initial global variables");
UrlVariable.GlobalVariables.Add("fixture", new UrlVariable { Name = "fixture", CachedContent = "shared" });
if (app.Variables.ReplaceAllInString("{fixture}") != "shared")
    throw new InvalidOperationException("Global lookup failed");
UrlVariable.GlobalVariables.Save();
UrlVariable.GlobalVariables["fixture"].CachedContent = "unsaved-value";
UrlVariable.GlobalVariables.Remove("base");
UrlVariable.ReloadGlobalVariables();
if (UrlVariable.GlobalVariables["fixture"].CachedContent != "shared" ||
    app.Variables.ReplaceAllInString("{base}/{fixture}") != "https://example.test/shared" ||
    UrlVariable.GlobalVariables["fixture"].Parent != UrlVariable.GlobalVariables)
    throw new InvalidOperationException("Reload did not restore the staged global values and ownership");
var snippet = new Snippet { Name = "Fixture snippet", Type = ScriptType.Batch, Text = "first" };
snippet.Save();
var replacement = new Snippet { Name = snippet.Name, Type = snippet.Type, Text = "second" };
replacement.Save();
if (replacement.Guid != snippet.Guid || snippet.Guid == Guid.Empty)
    throw new InvalidOperationException("Snippet identity was not reused");
app.UserNotes = "saved";
app.ShareApplication = true;
if (app.ShareApplication)
    throw new InvalidOperationException("An ownership-locked job accepted sharing");
app.CanBeShared = true;
app.ShareApplication = true;
app.Save();
app.UserNotes = "unsaved";
"""
    ET.SubElement(job, "CanBeShared").text = "false"
    ET.ElementTree(root).write(backup)

    assert "matches the expected checksum" in invoke("check", backup, "Script job")
    setup = ("setup", backup, "Script job", package, "--execute")

    # Compiler diagnostics must refer to the user's script and its own line numbers,
    # even when CI enables deterministic builds and embedded source files.
    valid_code = code.text
    code.text = "// first line\nKetarinMissingFixtureSymbol();"
    ET.ElementTree(root).write(backup)
    invalid_before = backup.read_bytes()
    diagnostic = invoke(*setup, expected_exit=1)
    assert "Ketarin-script.cs(2," in diagnostic and "CS0103" in diagnostic, diagnostic
    assert "CS1504" not in diagnostic
    assert backup.read_bytes() == invalid_before
    code.text = valid_code
    ET.ElementTree(root).write(backup)

    invoke(*setup)
    saved = ET.parse(backup)
    assert saved.findtext(".//UserNotes") == "saved"
    assert saved.findtext(".//CanBeShared") == "false" and saved.findtext(".//ShareApplication") == "false"
    assert saved.findtext(".//ExecuteCommandType") == "PowerShell"
    assert saved.findtext(".//NumberOfRevisions") == "3"
    assert [field.text for field in saved.findall(".//ApplicationJob/Variables/item/key/string")] == ["label"]
    assert saved.findtext(".//ApplicationJob/Variables/item/value/UrlVariable/TextualContent") == "configured"
    assert saved.findtext("Snippets/Snippet") == "second"

    globals_before = globals_file.read_bytes()
    assert b"shared" in globals_before
    another_profile = folder / "another-profile.xml"
    another_profile.write_text("<Jobs><ApplicationJob><Name>Other profile</Name></ApplicationJob></Jobs>")
    assert invoke("variable", another_profile, "Other profile", "fixture").strip().endswith("shared")
    code.text = """
UrlVariable.GlobalVariables.Remove("fixture");
UrlVariable.GlobalVariables.Save();
new Snippet { Name = "Fixture snippet", Type = ScriptType.Batch, Text = "rolled back" }.Save();
app.Delete();
throw new InvalidOperationException("script failed");
"""
    ET.ElementTree(root).write(backup)
    before = backup.read_bytes()
    assert "script failed" in invoke(*setup, expected_exit=1)
    assert backup.read_bytes() == before
    assert globals_file.read_bytes() == globals_before

    code.text = "app.Install(null);"
    ET.ElementTree(root).write(backup)
    assert "cannot run its own setup recursively" in invoke(*setup, expected_exit=1)

    code.text = """
UrlVariable.GlobalVariables.Remove("fixture");
UrlVariable.GlobalVariables.Save();
app.Delete();
"""
    ET.SubElement(ET.SubElement(ET.SubElement(root, "InstallLists"), "List", Name="Script list"), "Job").text = job.attrib["Guid"]
    ET.SubElement(root, "ApplicationJob")
    ET.ElementTree(root).write(backup)
    invoke(*setup)
    after_delete = ET.parse(backup)
    assert len(after_delete.findall("ApplicationJob")) == 1
    preserved_list = after_delete.find("InstallLists/List")
    assert preserved_list is not None and preserved_list.get("Name") == "Script list"
    assert not preserved_list.findall("Job")
    assert not ET.parse(globals_file).findall("item")
    assert package.read_bytes() == b"123456789"

    cancellation_profile = folder / "inline-cancellation.xml"
    cancellation_root = ET.fromstring("""<Jobs><GlobalHooks/><ApplicationJob><Name>Inline cancel</Name><Enabled>false</Enabled>
      <SetupInstructions><SetupInstruction/><SetupInstruction/></SetupInstructions>
      </ApplicationJob></Jobs>""")
    cancellation_job = cancellation_root.find("ApplicationJob")
    ET.SubElement(cancellation_job, "PreviousLocation").text = str(package)
    first, next_step = cancellation_job.findall("SetupInstructions/SetupInstruction")
    completion = cancellation_root.find("GlobalHooks")
    ET.SubElement(completion, "ExecuteBatchCommandType").text = "CS"
    ET.SubElement(completion, "ExecuteBatchCommand").text = """
var target = ApplicationJob.LoadFromXml(File.ReadAllText("inline-cancellation.xml"))[0];
using var worker = new System.ComponentModel.BackgroundWorker { WorkerSupportsCancellation = true };
var signal = System.Threading.Tasks.Task.Run(() =>
{
    if (!System.Threading.SpinWait.SpinUntil(() => File.Exists("first-setup-started"), TimeSpan.FromSeconds(6)))
        throw new InvalidOperationException("First setup step did not start");
    worker.CancelAsync();
    File.WriteAllText("first-setup-release", "");
});
target.Install(worker);
signal.GetAwaiter().GetResult();
"""
    first.set(f"{{{namespace}}}type", "CustomSetupInstruction")
    ET.SubElement(first, "Type").text = "PowerShell"
    ET.SubElement(first, "Code").text = """
Set-Content first-setup-started ok
$limit = (Get-Date).AddSeconds(8)
while (!(Test-Path first-setup-release) -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 50 }
if (!(Test-Path first-setup-release)) { throw 'Cancellation was not signaled' }
"""
    next_step.set(f"{{{namespace}}}type", "CopyFileInstruction")
    ET.SubElement(next_step, "Target").text = "canceled-inline-copy.bin"
    ET.ElementTree(cancellation_root).write(cancellation_profile)
    invoke("update-profile", cancellation_profile, "--run-hooks")
    assert (folder / "first-setup-release").exists() and not (folder / "canceled-inline-copy.bin").exists()

    class Origin(BaseHTTPRequestHandler):
        reads = []

        def do_HEAD(self):
            self.send_response(200)
            self.send_header("Content-Length", "13")
            self.send_header("Content-Disposition", 'attachment; filename="test package.bin"')
            self.send_header("Last-Modified", "Thu, 12 Mar 2026 08:00:00 GMT")
            self.end_headers()

        def do_GET(self):
            self.reads.append(self.path)
            self.do_HEAD()
            self.wfile.write(b"setup payload")

    with ThreadingHTTPServer(("127.0.0.1", 0), Origin) as origin:
        Thread(target=origin.serve_forever, daemon=True).start()
        try:
            steps.remove(step)
            copy = ET.SubElement(steps, "SetupInstruction", {f"{{{namespace}}}type": "CopyFileInstruction"})
            ET.SubElement(copy, "Source").text = "{file}"
            ET.SubElement(copy, "Target").text = "copied.bin"
            job.find("FixedDownloadUrl").text = f"http://127.0.0.1:{origin.server_port}/package"
            job.remove(job.find("HashType"))
            ET.SubElement(job, "SourceType").text = "FixedUrl"
            ET.SubElement(job, "ExecuteCommandType").text = "CS"
            another_job = ET.fromstring(ET.tostring(job))
            another_job.set("Guid", "70cd64eb-7605-4b2c-bce7-aa4fa7c8a032")
            another_job.find("SetupInstructions/SetupInstruction/Target").text = "another-copied.bin"
            ET.ElementTree(another_job).write(folder / "another-job.xml", encoding="utf-16")
            ET.SubElement(job, "ExecuteCommand").text = """
app.Install(null);
var path = Path.Combine(Path.GetDirectoryName(app.CurrentLocation)!, "another-job.xml");
var other = ApplicationJob.LoadOneFromXml(File.ReadAllText(path))!;
other.Install(null);
"""
            ET.ElementTree(root).write(backup)
            invoke("download", backup, "Script job", folder / "download.bin", "--run-hooks")
            assert (folder / "copied.bin").read_bytes() == b"setup payload"
            assert (folder / "another-copied.bin").read_bytes() == b"123456789"

            steps.remove(copy)
            steps.append(step)
            global_hooks = ET.SubElement(root, "GlobalHooks")
            ET.SubElement(global_hooks, "ExecuteCommand").text = "echo GLOBAL-POST-MARKER"
            job.find("ExecuteCommandType").text = "Batch"
            job.find("ExecuteCommand").text = "echo LOCAL-POST-MARKER"
            code.text = r"""
#pragma warning disable SYSLIB0014
var remote = new UrlVariable("remote", app.Variables)
{
    VariableType = UrlVariable.Type.RegularExpression, Url = app.FixedDownloadUrl, Regex = "(payload)"
};
app.Variables.Add("remote", remote);
if (app.Variables.HasVariableBeenDownloaded("remote") || app.Variables.ReplaceAllInString("{remote}") != "payload" ||
    !app.Variables.HasVariableBeenDownloaded("remote"))
    throw new InvalidOperationException("Variable download was not tracked");
app.Variables.ResetDownloadCount();
if (app.Variables.HasVariableBeenDownloaded("remote"))
    throw new InvalidOperationException("Variable download count did not reset");
using var response = System.Net.WebRequest.Create(app.FixedDownloadUrl).GetResponse();
if (ApplicationJob.GetLastModified(response).Year != 2026)
    throw new InvalidOperationException("Response date extraction failed");
app.TargetPath = @"packages\{f:yyyy}\";
if (!app.GetTargetFile(response, "fallback.bin").EndsWith(@"packages\2026\test package.bin"))
    throw new InvalidOperationException("Response filename or date expansion failed");
app.TargetPath = @"packages\{url:filename}";
if (!app.GetTargetFile(response, "fallback.bin").EndsWith(@"packages\test package.bin"))
    throw new InvalidOperationException("Response-based url:filename failed");
if (!app.RequiresDownload(response, app.CurrentLocation))
    throw new InvalidOperationException("Size difference was missed");
var matching = Path.Combine(Path.GetDirectoryName(app.CurrentLocation)!, "download.bin");
var checksumVariable = app.HashVariable;
var checksumType = app.HashType;
app.HashType = HashType.Sha256;
app.HashVariable = "{checksum_fixture}";
var checksum = new UrlVariable("checksum_fixture", app.Variables)
{
    VariableType = UrlVariable.Type.Textual, TextualContent = "not-a-digest"
};
app.Variables.Add("checksum_fixture", checksum);
if (!app.RequiresDownload(response, matching))
    throw new InvalidOperationException("A malformed checksum should report a difference");
checksum.TextualContent = "";
if (app.RequiresDownload(response, matching))
    throw new InvalidOperationException("A blank checksum should let matching metadata decide");
app.HashVariable = checksumVariable;
app.HashType = checksumType;
var version = new UrlVariable("version", app.Variables) { VariableType = UrlVariable.Type.Textual, TextualContent = "1.0" };
app.Variables.Add("version", version);
app.VariableChangeIndicator = "version";
if (app.RequiresDownload(response, matching))
    throw new InvalidOperationException("First indicator comparison should use metadata");
version.TextualContent = "2.0";
if (!app.RequiresDownload(null, null) || app.RequiresDownload(null, null)
    || ApplicationJob.GetLastModified(null) != DateTime.MaxValue)
    throw new InvalidOperationException("Indicator change should be reported once");
app.ExecutePostUpdateCommands();
"""
            ET.ElementTree(root).write(backup)
            output = invoke(*setup)
            assert output.index("GLOBAL-POST-MARKER") < output.index("LOCAL-POST-MARKER"), output
            saved = ET.parse(backup).find("ApplicationJob")
            assert saved.attrib["{urn:ketarin:rewrite}changeIndicatorValue"] == "2.0", saved.attrib

            (folder / "jobs-to-import.xml").write_text(
                '<Jobs><ApplicationJob Guid="a75cb41c-3d13-4963-9443-67635647402a">'
                '<Name>Duplicate</Name></ApplicationJob><ApplicationJob><Name>From file</Name></ApplicationJob></Jobs>')
            (folder / "fixture.pad.xml").write_text(
                '<XML_DIZ_INFO><Program_Name>Example PAD</Program_Name><Program_Version>1.2</Program_Version>'
                '<Primary_Download_URL>https://example.test/sample.bin</Primary_Download_URL></XML_DIZ_INFO>')
            code.text = r"""
var folder = Path.GetDirectoryName(app.CurrentLocation)!;
var emptyFile = Path.Combine(folder, "empty-hook-package.bin");
File.WriteAllBytes(emptyFile, Array.Empty<byte>());
var emptyJob = new ApplicationJob { PreviousLocation = emptyFile };
if (!app.FileExists || emptyJob.FileExists)
    throw new InvalidOperationException("FileExists should require a nonempty package");
var created = new ApplicationJob { Name = "Created by script", SourceTemplate = "<prototype />" };
created.Save();
created.Category = "Fixture";
created.PreviousLocation = app.CurrentLocation;
var copy = new CopyFileInstruction { Application = created, Target = "typed-setup.bin" };
if (copy.Source != "{file}" || new CustomSetupInstruction().Name != "Custom script")
    throw new InvalidOperationException("Legacy setup defaults failed");
created.SetupInstructions.Add((CopyFileInstruction)copy.Clone());
var command = new StartProcessInstruction { FileName = "fixture.exe", WaitForExit = false };
command.EnvironmentVariables["STALE_KEY"] = "old";
var overrides = new Dictionary<string, string> { ["FIXTURE_KEY"] = "fixture-value" };
command.EnvironmentVariables = overrides;
if (command.ToString() != "fixture.exe" || !ReferenceEquals(command.EnvironmentVariables, overrides))
    throw new InvalidOperationException("Legacy process environment or description failed");
var commandClone = (StartProcessInstruction)command.Clone();
commandClone.EnvironmentVariables["FIXTURE_KEY"] = "clone-value";
if (command.EnvironmentVariables["FIXTURE_KEY"] != "fixture-value")
    throw new InvalidOperationException("Process instruction clone shared its environment");
command.Parameters = "--quiet";
if (command.ToString() != "Start \"fixture.exe\" with following parameters: --quiet" ||
    copy.ToString() != "Copy \"{file}\" to \"typed-setup.bin\"" ||
    new CloseProcessInstruction { ProcessName = "fixture" }.ToString() != "Close fixture" ||
    new CustomSetupInstruction { Code = "first\nsecond" }.ToString() != "first")
    throw new InvalidOperationException("Legacy setup step description failed");
created.SetupInstructions.Add(command);
created.Save();
var imported = ApplicationJob.ImportFromXml(Path.Combine(folder, "jobs-to-import.xml"));
var pad = ApplicationJob.ImportFromPad(Path.Combine(folder, "fixture.pad.xml"));
pad.Save();
var table = new System.Data.DataTable();
table.Columns.Add("JobGuid", typeof(Guid));
table.Columns.Add("ApplicationName", typeof(string));
table.Columns.Add("IsEnabled", typeof(bool));
table.Columns.Add("PreviousLocation", typeof(string));
table.Rows.Add(Guid.Parse("149f5da4-606c-45e9-b323-87ff2325be99"), "From data reader", false, app.CurrentLocation);
using var reader = table.CreateDataReader();
reader.Read();
var hydrated = new ApplicationJob();
hydrated.Hydrate(reader);
if (hydrated.Enabled || hydrated.CurrentLocation != app.CurrentLocation)
    throw new InvalidOperationException("Legacy row hydration failed");
hydrated.Save();
var template = ApplicationJob.GetXml(new[] { created, imported[1] }, true, Encoding.UTF8);
if (template.Contains("Guid=") || ApplicationJob.LoadFromXml(template).Length != 2)
    throw new InvalidOperationException("Template export failed");
if (!pad.MatchesSearchCriteria(["example", "invarname:version"], new())
    || created.MatchesSearchCriteria(["inurl:example"], new()))
    throw new InvalidOperationException("Scripted search failed");
ApplicationJob.ImportFromXmlString("<ApplicationJob><Name>Unsaved import</Name></ApplicationJob>", false);
"""
            ET.ElementTree(root).write(backup)
            original = backup.read_bytes()
            code.text += 'throw new InvalidOperationException("abort staged import");'
            ET.ElementTree(root).write(backup)
            failing = backup.read_bytes()
            assert "abort staged import" in invoke(*setup, expected_exit=1)
            assert backup.read_bytes() == failing
            backup.write_bytes(original)
            invoke(*setup)
            imported = {item.findtext("Name"): item for item in ET.parse(backup).findall("ApplicationJob")}
            assert {"Script job", "Created by script", "From file", "Example PAD", "From data reader"} <= imported.keys(), imported
            assert imported["From data reader"].findtext("Enabled") == "false"
            assert {"Duplicate", "Unsaved import"}.isdisjoint(imported), imported
            assert imported["Created by script"].findtext("Category") == "Fixture"
            assert imported["Created by script"].findtext("SourceTemplate") == "<prototype />"
            instructions = imported["Created by script"].findall("SetupInstructions/SetupInstruction")
            assert instructions[0].findtext("Target") == "typed-setup.bin"
            assert instructions[1].findtext("Parameters") == "--quiet"
            assert [(entry.findtext("key/string"), entry.findtext("value/string"))
                    for entry in instructions[1].findall("EnvironmentVariables/item")] == [("FIXTURE_KEY", "fixture-value")]
            code.text = r"""
var copy = new CopyFileInstruction { Application = app, Target = "run-typed-step.bin" };
copy.Execute();
"""
            ET.ElementTree(root).write(backup)
            invoke(*setup)
            assert (folder / "run-typed-step.bin").read_bytes() == b"123456789"

            code.text = r'''
var firstId = Guid.Parse("8d61db94-e973-4578-8833-3dec28b21f77");
var secondId = Guid.Parse("a8f7ced7-3888-4dad-b7c1-78bdd4d390c3");
var firstTemplate = $"""<ApplicationJob Guid="{firstId}"><Name>One <placeholder name="channel"><option>Stable</option><option>Nightly</option></placeholder></Name><FixedDownloadUrl>https://example.test/one</FixedDownloadUrl></ApplicationJob>""";
var secondTemplate = $"""<ApplicationJob Guid="{secondId}"><Name>Two <placeholder name="channel" options="Stable|Nightly" /></Name><FixedDownloadUrl>https://example.test/two</FixedDownloadUrl></ApplicationJob>""";
int prompts = 0;
ApplicationJob.TemplateValuePrompt = (_, request) => {
    if (request.Options.Length != 2 || request.Options[1] != "Nightly" || request.AllowCustomValue)
        throw new InvalidOperationException("Options were lost");
    prompts++;
    return "Nightly";
};
var imported = ApplicationJob.ImportFromTemplateOrXml(owner, "<Jobs>" + firstTemplate + secondTemplate + "</Jobs>", [], true)!;
if (prompts != 1 || imported.Name != "One Nightly" || imported.Guid == firstId) throw new InvalidOperationException("Import failed");
var unchanged = XDocument.Parse(firstTemplate);
if (JobTemplate.CanRefresh(imported.Xml, unchanged)) throw new InvalidOperationException("Same template offered a refresh");
app.SourceTemplate = imported.SourceTemplate;
var originalId = app.Guid;
app.TargetPath = @"local\target.bin";
ApplicationJob.TemplateRefreshPrompt = (_, count) => count == 1;
var replacement = firstTemplate.Replace("/one", "/one-v2");
var unrelated = secondTemplate.Replace("name=\"channel\" options=\"Stable|Nightly\"", "name=\"unrelated\"");
var replacementBundle = "<Jobs>" + unrelated + replacement + "</Jobs>";
if (ApplicationJob.ImportFromTemplateOrXml(owner, replacementBundle, [app], true) != null
    || app.Guid != originalId || app.FixedDownloadUrl != "https://example.test/one-v2"
    || app.Name != "One Nightly" || app.TargetPath != @"local\target.bin"
    || JobTemplate.CanRefresh(app.Xml, XDocument.Parse(replacementBundle))
    || System.Linq.Enumerable.Count(XDocument.Parse(app.SourceTemplate).Root!.Elements("ApplicationJob")) != 1)
    throw new InvalidOperationException("Template refresh failed");
var next = replacement.Replace("/one-v2", "/one-v3");
var duplicate = XDocument.Parse("<Jobs>" + next + next + "</Jobs>");
if (JobTemplate.CanRefresh(app.Xml, duplicate))
    throw new InvalidOperationException("A duplicate prototype GUID offered a refresh");
try
{
    JobTemplate.Refresh(app.Xml, duplicate);
    throw new InvalidOperationException("The duplicate prototype GUID was accepted");
}
catch (InvalidDataException) { }
if (app.FixedDownloadUrl != "https://example.test/one-v2")
    throw new InvalidOperationException("Rejecting a duplicate prototype changed the job");
ApplicationJob.TemplateValuePrompt = (_, request) => {
    if (!request.AllowCustomValue || !Array.Exists(request.Options, item => item == "Existing category"))
        throw new InvalidOperationException("Category options were lost");
    return "New category";
};
var categorized = ApplicationJob.ImportFromTemplateOrXml(owner,
    "<ApplicationJob><Name>Categorized</Name><Category><placeholder name='category' options='{categories}' /></Category></ApplicationJob>",
    [], true)!;
if (categorized.Category != "New category") throw new InvalidOperationException("Custom category was rejected");
'''
            ET.SubElement(job, "Category").text = "Existing category"
            ET.ElementTree(root).write(backup)
            invoke(*setup)
            template_jobs = ET.parse(backup).findall("ApplicationJob")
            assert template_jobs[0].findtext("FixedDownloadUrl") == "https://example.test/one-v2"
            assert len([job for job in template_jobs if job.find("SourceTemplate") is not None]) == 4

            batch = ET.Element("Jobs")
            complete = ET.SubElement(batch, "GlobalHooks")
            ET.SubElement(complete, "ExecuteBatchCommandType").text = "PowerShell"
            ET.SubElement(complete, "ExecuteBatchCommand").text = "Write-Output 'completed after clearing jobs'"
            for name in ("clear-on-update", "pending-after-clear"):
                entry = ET.SubElement(batch, "ApplicationJob")
                ET.SubElement(entry, "Name").text = name
                ET.SubElement(entry, "FixedDownloadUrl").text = f"http://127.0.0.1:{origin.server_port}/{name}"
                ET.SubElement(entry, "TargetPath").text = str(folder / (name + ".bin"))
                if name == "clear-on-update":
                    ET.SubElement(entry, "ExecutePreCommandType").text = "CS"
                    ET.SubElement(entry, "ExecutePreCommand").text = "ApplicationJob.DeleteAll();"
            ET.ElementTree(batch).write(backup)
            result = invoke("update-profile", backup, "--run-hooks")
            assert "Skipped (job removed by script)" in result
            assert result.count("completed after clearing jobs") == 1
            assert "/pending-after-clear" not in Origin.reads
            assert not ET.parse(backup).findall("ApplicationJob")
            assert not (folder / "clear-on-update.bin").exists()
        finally:
            origin.shutdown()

    print("PASS: C# saves, rollback, setup, response APIs, post-update commands, job imports and template refresh.")

    cleared = folder / "clear-fixture.db"
    other_workspace = folder / "other-fixture.db"
    other_xml = folder / "other-fixture.xml"
    other_xml.write_text("<Jobs><ApplicationJob><Name>Other profile</Name></ApplicationJob></Jobs>")
    invoke("convert", other_xml, other_workspace)
    other_before = other_workspace.read_bytes()
    shared_before = globals_file.read_bytes()

    def clear_fixture(destination, script):
        source = folder / (destination.stem + ".xml")
        code.text = script
        sample_id = job.attrib["Guid"]
        other_job = ET.Element("ApplicationJob", {"Guid": "50282f57-c712-4430-8a22-e009497ce9e6"})
        ET.SubElement(other_job, "Name").text = "Another job"
        document = ET.Element("Jobs")
        document.extend([job, other_job])
        group = ET.SubElement(ET.SubElement(document, "InstallLists"), "List", {"Name": "Fixture install list"})
        ET.SubElement(group, "Job").text = sample_id
        ET.ElementTree(document).write(source)
        invoke("convert", source, destination)

    clear_fixture(cleared, """
new ApplicationJob { Name = "Discarded" }.Save();
ApplicationJob.DeleteAll();
new ApplicationJob { Name = "Replacement" }.Save();
""")
    failed = folder / "failed-clear.db"
    clear_fixture(failed, 'ApplicationJob.DeleteAll(); throw new InvalidOperationException("abort clear");')
    before = failed.read_bytes()
    assert "abort clear" in invoke("setup", failed, "Script job", package, "--execute", expected_exit=1)
    assert failed.read_bytes() == before
    invoke("setup", cleared, "Script job", package, "--execute")
    remaining = folder / "remaining.xml"
    invoke("convert", cleared, remaining)
    result = ET.parse(remaining)
    assert [entry.findtext("Name") for entry in result.findall("ApplicationJob")] == ["Replacement"]
    assert not result.findall("InstallLists/List")
    assert other_workspace.read_bytes() == other_before and globals_file.read_bytes() == shared_before
    assert package.read_bytes() == b"123456789"
    print("PASS: staged workspace deletion, rollback and isolation from sibling profiles, globals and downloads.")
