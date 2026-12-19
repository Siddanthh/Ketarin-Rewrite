import os
from hashlib import sha256
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from functools import partial
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
import xml.etree.ElementTree as ET


dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with TemporaryDirectory(prefix="ketarin completion ") as scratch:
    folder = Path(scratch).resolve()
    workspace = folder / "workspace.xml"
    globals_file = folder / "shared.xml"
    appdata = folder / "appdata"
    appdata.mkdir()
    workspace.write_text("""<Jobs>
      <GlobalVariables><item><key><string>scope_probe</string></key><value><UrlVariable>
        <VariableType>Textual</VariableType><TextualContent>workspace-value</TextualContent>
      </UrlVariable></value></item></GlobalVariables>
      <GlobalHooks><ExecuteBatchCommandType>CS</ExecuteBatchCommandType><ExecuteBatchCommand><![CDATA[
        if (app is not null || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KETARIN_JOB_NAME")))
            throw new InvalidOperationException("Completion hooks must have no current job.");
        var globals = UrlVariable.GlobalVariables;
        if (globals["scope_probe"].TextualContent != "workspace-value")
            throw new InvalidOperationException("Expected the workspace variable.");
        globals["scope_probe"].TextualContent = "updated-by-completion";
        globals.Save();
        Console.WriteLine("completed in workspace context");
      ]]></ExecuteBatchCommand></GlobalHooks>
      <ApplicationJob><Name>Keep me</Name><Category>Fixture</Category></ApplicationJob>
    </Jobs>""")
    result = run(
        ["dotnet", str(dll), "update-profile", str(workspace), "--category", "Unmatched", "--run-hooks"],
        capture_output=True, text=True, timeout=45,
        env={**os.environ, "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "MSBUILDNOINPROCNODE": "1",
             "APPDATA": str(appdata), "KETARIN_SHARED_VARIABLES": str(globals_file)},
    )
    assert result.returncode == 0, result
    assert result.stdout.count("completed in workspace context") == 1, result
    assert ET.parse(workspace).findtext("ApplicationJob/Name") == "Keep me"
    assert ET.parse(globals_file).findtext(".//TextualContent") == "updated-by-completion"
    print("PASS: a C# completion hook on an empty batch runs once, sees workspace globals, and saves changes without modifying the job.")

    job_result = folder / "saved.bin"
    source = folder / "source.bin"
    source.write_bytes(b"isolated test download")
    visits = []
    class Origin(SimpleHTTPRequestHandler):
        def do_GET(self):
            visits.append(self.path)
            super().do_GET()

    (folder / "live.txt").write_text("release=v42")
    server = ThreadingHTTPServer(("127.0.0.1", 0), partial(Origin, directory=folder))
    Thread(target=server.serve_forever, daemon=True).start()
    jobs = ET.parse(workspace)
    job = jobs.find("ApplicationJob")
    job.set("Guid", "fb7ab4bd-901f-486c-917d-874ab184019a")
    ET.SubElement(job, "FixedDownloadUrl").text = f"http://127.0.0.1:{server.server_port}/source.bin"
    ET.SubElement(job, "TargetPath").text = str(job_result)
    variables = ET.SubElement(job, "Variables")
    for name in ("label", "Label", "remove-me"):
        item = ET.SubElement(variables, "item")
        ET.SubElement(ET.SubElement(item, "key"), "string").text = name
        definition = ET.SubElement(ET.SubElement(item, "value"), "UrlVariable", {"fixture": name})
        ET.SubElement(definition, "VariableType").text = "Textual"
        ET.SubElement(definition, "TextualContent").text = name
        if name in ("label", "Label"):
            ET.SubElement(definition, "CachedContent").text = name + "-cache"
    ET.SubElement(job, "ExecuteCommandType").text = "PowerShell"
    probe = ET.SubElement(variables, "item")
    ET.SubElement(ET.SubElement(probe, "key"), "string").text = "probe"
    probe_definition = ET.SubElement(ET.SubElement(probe, "value"), "UrlVariable")
    ET.SubElement(probe_definition, "VariableType").text = "RegularExpression"
    ET.SubElement(probe_definition, "Regex").text = "{label}({scope_probe})"
    ET.SubElement(probe_definition, "RegexRightToLeft").text = "True"
    ET.SubElement(probe_definition, "Url").text = "https://example.test/{label}"
    ET.SubElement(probe_definition, "TextualContent").text = "{label}:{scope_probe}"
    live = ET.SubElement(variables, "item")
    ET.SubElement(ET.SubElement(live, "key"), "string").text = "live"
    live_definition = ET.SubElement(ET.SubElement(live, "value"), "UrlVariable")
    ET.SubElement(live_definition, "VariableType").text = "RegularExpression"
    ET.SubElement(live_definition, "Url").text = f"http://127.0.0.1:{server.server_port}/live.txt"
    ET.SubElement(live_definition, "Regex").text = "release=(v[0-9]+)"
    ET.SubElement(live_definition, "CachedContent").text = "v1"
    command = ET.SubElement(job, "ExecuteCommand")
    command.text = """
        if ($app -isnot [Ketarin.ApplicationJob] -or $app.Guid -isnot [guid]) { throw 'unexpected CLR job type' }
        if ($app.ToString() -cne 'Keep me' -or !$app.FileExists -or $app.TargetIsFolder) {
            throw 'unexpected job display name or computed paths'
        }
        $probe = $app.Variables['probe']
        if ($probe -isnot [Ketarin.UrlVariable] -or $probe.VariableType -ne [Ketarin.UrlVariable+Type]::RegularExpression) {
            throw 'loaded variable does not expose the legacy type and enum'
        }
        if ($probe.IsEmpty -or $probe.ToString() -cne 'probe' -or $probe.RegexRightToLeft -isnot [bool] -or !$probe.RegexRightToLeft) {
            throw 'unexpected variable members'
        }
        if (!$app.Variables.ContainsKey('Label') -or $app.Variables.ContainsKey('LABEL') -or !$probe.Parent.ContainsKey('label')) {
            throw 'unexpected variable lookup'
        }
        $found = $null
        if (!$app.Variables.TryGetValue('probe', [ref]$found) -or $found.ToString() -cne 'probe' -or
            $app.Variables.TryGetValue('PROBE', [ref]$found) -or $null -ne $found) { throw 'unexpected TryGetValue result' }
        $expandedUrl = $probe.ExpandedUrl
        $expandedText = $probe.GetExpandedTextualContent([datetime]::MinValue)
        if ($expandedUrl -cne 'https://example.test/label' -or $expandedText -cne 'label:updated-by-completion') {
            throw "unexpected stored variable expansion: '$expandedUrl', '$expandedText'"
        }
        $regex = $probe.CreateRegex()
        $match = $regex.Match('LABELupdated-by-completion LABELUPDATED-BY-COMPLETION')
        if (!$regex.RightToLeft -or !$match.Success -or $match.Groups[1].Value -cne 'UPDATED-BY-COMPLETION') {
            throw 'unexpected matching options'
        }
        $clone = $probe.Clone()
        $clone.Regex = '['
        if ($null -ne $clone.CreateRegex() -or $probe.Regex -eq '[') { throw 'unexpected clone or invalid regex handling' }
        $app.Variables.Remove('probe')
        $app.Variables['label'].TextualContent = 'saved'
        $placeholderText = '{' + 'label' + '}/{' + 'scope_probe' + '}/{' + 'unknown' + '}'
        if ($app.Variables.ReplaceAllInString($placeholderText) -cne 'saved/updated-by-completion/{unknown}') {
            throw 'collection expansion did not see the edits or preserve unknown values'
        }
        $live = '{' + 'live' + '}'
        $formatted = '{' + 'label:toupper' + '}'
        $unknown = '{' + 'unknown' + '}'
        if (![Ketarin.UrlVariable]::IsVariableUsedInString('label', $formatted) -or
            [Ketarin.UrlVariable]::IsVariableUsedInString('Label', $formatted) -or
            [Ketarin.UrlVariable]::Replace($formatted + '/' + $unknown, 'label', 'mixed') -cne ('MIXED/' + $unknown) -or
            [Ketarin.UrlVariable]::Replace($live, 'live', $null, $app) -cne '') {
            throw 'legacy static placeholder methods did not preserve case, formatting, or unrelated values'
        }
        $other = [Ketarin.ApplicationJob]::new()
        $other.Name = 'Detached job'
        $other.PreviousLocation = Join-Path (Split-Path $app.CurrentLocation) 'detached.bin'
        $collection = [Ketarin.ApplicationJob+UrlVariableCollection]::new()
        if ($null -ne $collection.Parent -or $other.Variables -isnot [Ketarin.ApplicationJob+UrlVariableCollection]) {
            throw 'job variables do not expose the legacy collection type'
        }
        $ownerExpression = ('{' + 'appname' + '}/{' + 'file' + '}')
        $owner = [Ketarin.UrlVariable]::new('owner', $other.Variables)
        $owner.VariableType = 'Textual'; $owner.TextualContent = $ownerExpression
        $collection.Add('owner', $owner)
        $other.Variables = $collection
        $other.Variables = $null
        if (![object]::ReferenceEquals($collection.Parent, $other) -or
            ![object]::ReferenceEquals($other.Variables, $collection) -or
            ![object]::ReferenceEquals($owner.Parent, $collection)) { throw 'variable collection owner did not rebind' }
        $explicitCollection = [Ketarin.ApplicationJob+UrlVariableCollection]::new($other)
        if ($explicitCollection.ReplaceAllInString(('{' + 'appname' + '}')) -cne 'Detached job') {
            throw 'constructed collection did not use its parent'
        }
        $expectedOwner = 'Detached job/' + $other.PreviousLocation
        $responseName = '{' + 'url:filename' + '}'
        $activeResponseName = $app.Variables.ReplaceAllInString($responseName)
        $activeCache = $app.Variables['live'].CachedContent
        if ($other.Variables.ReplaceAllInString($ownerExpression) -cne $expectedOwner -or
            $owner.ReplaceInString(('{' + 'owner' + '}')) -cne $expectedOwner) {
            throw 'detached job expansion inherited the active job context'
        }
        if ($app.Variables.ReplaceAllInString($responseName) -cne $activeResponseName -or
            $app.Variables['live'].CachedContent -cne $activeCache) { throw 'detached job changed the active response or cache' }
        $date = [datetime]::new(2024, 1, 2)
        $dateField = '{' + 'f:yyyy' + '}'
        if ($app.Variables.ReplaceAllInString($live + '/' + $dateField, $date, 'sample.zip', $true, $false) -cne 'v1/2024') {
            throw 'unexpected cache-only or date expansion'
        }
        $first = '{' + 'label' + '}'
        if ($app.Variables['live'].ReplaceInString($first + '/' + $live, $date, $true) -cne ($first + '/v1')) {
            throw 'single variable cache replacement changed an unrelated placeholder'
        }
        if ($app.Variables.HasVariableBeenDownloaded('live')) { throw 'cached replacement counted as a fetch' }
        $shared = '{' + 'scope_probe' + '}'
        if ($app.Variables.ReplaceAllInString($shared, $date, '', $true, $true) -cne $shared) { throw 'shared values were not skipped' }
        if ($app.Variables.ReplaceAllInString($live) -cne 'v42' -or $app.Variables['live'].CachedContent -cne 'v42') {
            throw 'live extraction did not update the cache'
        }
        if (!$app.Variables.HasVariableBeenDownloaded('live') -or $app.Variables.HasVariableBeenDownloaded('LIVE')) {
            throw 'live fetch did not record the case-sensitive download state'
        }
        $sharedLive = $app.Variables['live'].Clone()
        $sharedLive.Parent = $globalvars
        $sharedLive.SetFetchState($false)
        $globalvars.Add('live', $sharedLive)
        if ($globalvars.ReplaceAllInString($live) -cne 'v42' -or !$globalvars.HasVariableBeenDownloaded('live')) {
            throw 'shared collection did not track its own fetch'
        }
        $app.Variables.ResetDownloadCount()
        if ($app.Variables.HasVariableBeenDownloaded('live') -or !$globalvars.HasVariableBeenDownloaded('live') -or
            $app.Variables['live'].CachedContent -cne 'v42') {
            throw 'reset did not clear only the fetch state'
        }
        $globalvars.Remove('live')
        $clone = $app.Variables['live'].Clone()
        $clone.Regex = 'release=v([0-9]+)'
        if ($clone.ReplaceInString($live) -cne '42' -or $clone.CachedContent -cne '42' -or
            $app.Variables['live'].CachedContent -cne 'v42' -or $app.Variables.HasVariableBeenDownloaded('live')) {
            throw 'cloned variable replacement affected the original variable'
        }
        $app.Variables['label'].CachedContent = 'saved cache'
        $app.UserNotes = 'saved notes'
        $app.Variables.Remove('remove-me')
        $added = New-Object Ketarin.UrlVariable -ArgumentList 'added', $app.Variables
        if ($added.Name -cne 'added' -or !$added.IsEmpty -or $added.VariableType -ne [Ketarin.UrlVariable+Type]::StartEnd) {
            throw 'new variable did not have the legacy defaults'
        }
        $added.VariableType = [Ketarin.UrlVariable+Type]::Textual
        $added.TextualContent = 'added value'
        $app.Variables.Add('added', $added)
        if ($added.IsEmpty -or $added.ReplaceInString(('{' + 'added' + '}')) -cne 'added value') {
            throw 'constructed variable did not support expansion'
        }
        $priorTarget = $app.TargetPath
        $priorUrl = $app.FixedDownloadUrl
        $app.TargetPath += [IO.Path]::DirectorySeparatorChar
        $app.FixedDownloadUrl = 'https://example.test/' + $shared
        $app.WebsiteUrl = $app.FixedDownloadUrl
        $raw = [xml]$app.GetXml()
        $expanded = [xml]$app.GetXmlWithoutGlobalVariables()
        if (!$app.TargetIsFolder -or $raw.SelectSingleNode('/Jobs/ApplicationJob/TargetPath').InnerText -cne $app.TargetPath -or
            $raw.SelectSingleNode('/Jobs/ApplicationJob/FixedDownloadUrl').InnerText -cne $app.FixedDownloadUrl -or
            $raw.SelectSingleNode('/Jobs/ApplicationJob/Variables/item[key/string="added"]/value/UrlVariable/TextualContent').InnerText -cne 'added value' -or
            $expanded.SelectSingleNode('/Jobs/ApplicationJob/FixedDownloadUrl').InnerText -cne 'https://example.test/updated-by-completion' -or
            $app.ExpandedWebsiteUrl -cne 'https://example.test/updated-by-completion') {
            throw 'job export did not reflect current edits or expand shared values'
        }
        $app.TargetPath = $priorTarget
        $app.FixedDownloadUrl = $priorUrl
        $nested = [Ketarin.UrlVariable]::new('nested', $app.Variables)
        $nested.VariableType = [Ketarin.UrlVariable+Type]::Textual
        $nested.TextualContent = @'
        $recursive = $false
        try { $null = $app.Variables.ReplaceAllInString(('{' + 'nested:ps' + '}')) }
        catch { $recursive = $_.Exception.Message -like '*Variable scripts cannot run in this expansion context*' }
        if (!$recursive) { throw 'recursive variable script was not refused' }
        $globalvars['nested-leak'] = [pscustomobject]@{ VariableType = 'Textual'; TextualContent = 'unexpected' }
        $globalvars.Save()
        Write-Output 'nested output'
'@
        $app.Variables.Add('nested', $nested)
        $nestedExpression = '{' + 'nested:ps' + '}'
        if ($app.Variables.ReplaceAllInString($nestedExpression) -cne 'nested output') { throw 'nested output was not returned' }
        $cachedRefused = $false
        try { $null = $app.Variables.ReplaceAllInString($nestedExpression, $date, '', $true, $false) }
        catch { $cachedRefused = $_.Exception.Message -like '*Cached variable expansion cannot execute scripts*' }
        if (!$cachedRefused) { throw 'cache-only lookup did not reject nested PowerShell' }
        $app.Variables.Remove('nested')
        $app.Save()
        $app.Variables['label'].TextualContent = 'unsaved'
        $globalvars['scope_probe'].TextualContent = 'from-job'
        $globalvars.Save()
    """
    jobs.find("GlobalHooks/ExecuteBatchCommandType").text = "PowerShell"
    jobs.find("GlobalHooks/ExecuteBatchCommand").text = """
        if ($null -ne $app -or $globalvars['scope_probe'].TextualContent -cne 'from-job') { throw 'unexpected completion context' }
        $globalvars.Remove('scope_probe')
        $globals = [Ketarin.UrlVariable]::GlobalVariables
        $entry = [Ketarin.UrlVariable]::new('ps_scope', $globals)
        $entry.VariableType = [Ketarin.UrlVariable+Type]::Textual
        $entry.TextualContent = 'from-completion'
        $globals.Add('ps_scope', $entry)
        $globalvars.Save()
        $globalvars['ps_scope'].TextualContent = 'unsaved'
    """
    jobs.write(workspace)
    environment = {**os.environ, "APPDATA": str(appdata), "KETARIN_SHARED_VARIABLES": str(globals_file),
                   "KETARIN_ALLOW_VARIABLE_SCRIPTS": "1"}
    result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                 capture_output=True, text=True, timeout=45, env=environment)
    assert result.returncode == 0, result
    assert job_result.read_bytes() == source.read_bytes()
    assert visits.count("/live.txt") == 3, visits
    after = ET.parse(workspace)
    saved = {
        item.findtext("key/string"): item.find("value/UrlVariable")
        for item in after.findall("ApplicationJob/Variables/item")
    }
    assert {name: field.findtext("TextualContent") for name, field in saved.items()} == {
        "label": "saved", "Label": "Label", "added": "added value", "live": None
    }, result
    assert saved["label"].attrib["fixture"] == "label"
    assert saved["label"].findtext("CachedContent") == "saved cache"
    assert saved["Label"].findtext("CachedContent") == "Label-cache"
    assert saved["live"].findtext("CachedContent") == "v42"
    assert after.findtext("ApplicationJob/UserNotes") == "saved notes"
    assert not after.findall("GlobalVariables/item")
    globals_before = globals_file.read_bytes()
    globals_saved = ET.parse(globals_file)
    assert [item.text for item in globals_saved.findall("item/key/string")] == ["ps_scope"], result
    assert globals_saved.findtext("item/value/UrlVariable/TextualContent") == "from-completion", result

    after.find("GlobalHooks/ExecuteBatchCommand").text = ""
    after.find("ApplicationJob/ExecuteCommand").text = """
        $app.Variables.Clear()
        $app.Save()
        $globalvars.Clear()
        $globalvars.Save()
        [void][Ketarin.ApplicationJob]::ImportFromXmlString('<ApplicationJob><Name>Rolled back</Name></ApplicationJob>', $true)
        $app.Delete()
        throw 'rollback probe'
    """
    source.write_bytes(b"changed test download to force another update")
    after.write(workspace)
    result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                 capture_output=True, text=True, timeout=45, env=environment)
    assert "rollback probe" in result.stdout + result.stderr, result
    assert globals_file.read_bytes() == globals_before
    assert len(ET.parse(workspace).findall("ApplicationJob/Variables/item")) == 4
    assert not any(item.findtext("Name") == "Rolled back" for item in ET.parse(workspace).findall("ApplicationJob"))
    print("PASS: PowerShell job and completion hooks save variable edits, additions and removals, and discard unsaved and failed changes.")

    deletion = ET.parse(workspace)
    doomed = deletion.find("ApplicationJob")
    doomed.remove(doomed.find("ExecuteCommand"))
    doomed.remove(doomed.find("ExecuteCommandType"))
    ET.SubElement(doomed, "ExecutePreCommandType").text = "PowerShell"
    ET.SubElement(doomed, "ExecutePreCommand").text = "$app.Delete()"
    sibling_id = "321eb445-5c23-4791-9853-15b91d177330"
    sibling = ET.SubElement(deletion.getroot(), "ApplicationJob", Guid=sibling_id)
    ET.SubElement(sibling, "Name").text = "Unrelated job"
    ET.SubElement(sibling, "Enabled").text = "false"
    install_list = ET.SubElement(ET.SubElement(deletion.getroot(), "InstallLists"), "List", Name="Fixture")
    ET.SubElement(install_list, "Job").text = doomed.attrib["Guid"]
    ET.SubElement(install_list, "Job").text = sibling_id
    deletion.write(workspace)
    previous_payload = job_result.read_bytes()
    source.write_bytes(b"new source fixture that must not be committed after the pre-download delete")
    result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                 capture_output=True, text=True, timeout=45, env=environment)
    server.shutdown()
    server.server_close()
    assert result.returncode == 0 and "Skipped (job removed by script)" in result.stdout, result
    remaining = ET.parse(workspace)
    assert [item.findtext("Name") for item in remaining.findall("ApplicationJob")] == ["Unrelated job"]
    assert [item.text for item in remaining.findall("InstallLists/List/Job")] == [sibling_id]
    assert job_result.read_bytes() == previous_payload
    print("PASS: PowerShell job XML export and staged deletion preserve unrelated jobs and files.")

    from_file = folder / "import.xml"
    from_file.write_text("<ApplicationJob><Name>From file</Name></ApplicationJob>")
    hook = remaining.find("GlobalHooks/ExecuteBatchCommand")
    hook.text = """
        if ($null -ne $app) { throw 'completion hook unexpectedly has an active job' }
        $preview = [Ketarin.ApplicationJob]::LoadOneFromXml('<ApplicationJob><Name>Preview</Name></ApplicationJob>')
        if ($preview.Name -cne 'Preview' -or [Ketarin.ApplicationJob]::LoadOneFromXml('<Jobs/>')) {
            throw 'unexpected static load result'
        }
        $file = [Ketarin.ApplicationJob]::ImportFromXml($env:KETARIN_TEST_IMPORT)
        if ($file.Length -ne 1 -or $file[0].Guid -eq [guid]::Empty) { throw 'file import did not stage a job' }
        $pending = [Ketarin.ApplicationJob]::ImportFromXmlString('<Jobs><ApplicationJob><Name>Pending</Name></ApplicationJob></Jobs>', $false)
        if ($pending.Length -ne 1 -or $pending[0].Guid -ne [guid]::Empty) { throw 'inspection unexpectedly saved a job' }
        $pending[0].Name = 'Staged'
        $pending[0].Save()
        $pending[0].Name = 'Updated staged'
        $pending[0].Save()
        $duplicate = '<ApplicationJob Guid="321eb445-5c23-4791-9853-15b91d177330"><Name>Duplicate</Name></ApplicationJob>'
        [void][Ketarin.ApplicationJob]::ImportFromXmlString($duplicate, $true)
        [void][Ketarin.ApplicationJob]::ImportFromXmlString('<ApplicationJob><Name>Unsaved</Name></ApplicationJob>', $false)
        $new = [Ketarin.ApplicationJob]::new()
        $new.Name = 'Constructed job'
        $value = [Ketarin.UrlVariable]::new('label', $new.Variables)
        $value.VariableType = 'Textual'
        $value.TextualContent = 'saved with job'
        $new.Variables.Add('label', $value)
        $new.Save()
    """
    remaining.write(workspace)
    environment["KETARIN_TEST_IMPORT"] = str(from_file)
    result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                 capture_output=True, text=True, timeout=45, env=environment)
    assert result.returncode == 0 and "Added 3 job(s) saved by PowerShell hook" in result.stdout, result
    imported = ET.parse(workspace).findall("ApplicationJob")
    assert [item.findtext("Name") for item in imported] == ["Unrelated job", "From file", "Updated staged", "Constructed job"]
    assert len({item.attrib.get("Guid") for item in imported}) == 4
    assert imported[-1].findtext(".//TextualContent") == "saved with job"
    print("PASS: PowerShell static job load and imports work from completion hooks and commit only staged definitions.")

    pad = folder / "partial.pad"
    pad.write_text("<XML_DIZ_INFO><Program_Name>Partial PAD</Program_Name></XML_DIZ_INFO>")
    full_pad = folder / "full.pad"
    full_pad.write_text("<XML_DIZ_INFO><Program_Name>Full PAD</Program_Name><Program_Version>2.7</Program_Version>"
                        "<Primary_Download_URL>https://example.test/package.bin</Primary_Download_URL></XML_DIZ_INFO>")
    saved = folder / "saved.bin"
    saved.write_bytes(b"test package")
    operations = ET.parse(workspace)
    global_hooks = operations.find("GlobalHooks")
    for profile_job in operations.findall("ApplicationJob"):
        enabled = profile_job.find("Enabled")
        if enabled is None:
            enabled = ET.SubElement(profile_job, "Enabled")
        enabled.text = "false"
    ET.SubElement(global_hooks, "ExecuteCommandType").text = "PowerShell"
    ET.SubElement(global_hooks, "ExecuteCommand").text = "Add-Content -LiteralPath $env:KETARIN_TEST_ORDER -Value global"
    global_hooks.find("ExecuteBatchCommand").text = r"""
        $ErrorActionPreference = 'Stop'
        $pad = [Ketarin.ApplicationJob]::ImportFromPad($env:KETARIN_TEST_PAD)
        if ($pad.Name -cne 'Partial PAD') { throw 'PAD import lost the name' }
        $fullPad = [Ketarin.ApplicationJob]::ImportFromPad($env:KETARIN_TEST_FULL_PAD)
        if ($fullPad.Name -cne 'Full PAD' -or $fullPad.FixedDownloadUrl -cne 'https://example.test/package.bin') { throw 'full PAD import failed' }
        $ordinary = [Ketarin.ApplicationJob]::ImportFromTemplateOrXml($null, $env:KETARIN_TEST_IMPORT, @())
        if ($ordinary.Name -cne 'From file') { throw 'ordinary import failed' }
        $rejected = $false
        try { [void][Ketarin.ApplicationJob]::ImportFromTemplateOrXml($null, '<ApplicationJob><Name><placeholder/></Name></ApplicationJob>', @(), $true) }
        catch { $rejected = $_ -match 'placeholder has no name' }
        if (-not $rejected) { throw 'malformed template did not report its error' }
        $template = @'
<ApplicationJob Guid="682fc40f-30e5-41d0-a58d-957da1c51739">
  <Name>Linked <placeholder name="leaf" variable="lookup" regex="[a-z]+"/> <placeholder name="leaf"/></Name>
  <Variables><item><key><string>lookup</string></key><value><UrlVariable>
    <VariableType>Textual</VariableType><TextualContent>42value</TextualContent>
  </UrlVariable></value></item></Variables>
</ApplicationJob>
'@
        $linked = [Ketarin.ApplicationJob]::ImportFromTemplateOrXml($null, $template, @(), $true)
        if ($linked.Name -cne 'Linked value value' -or $linked.SourceTemplate -notmatch 'value="value"') {
            throw 'template substitution failed'
        }
        $job = [Ketarin.ApplicationJob]::ImportFromXmlString(@'
<ApplicationJob xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><Name>Operations fixture</Name><ExecuteCommandType>PowerShell</ExecuteCommandType>
  <LastFileDate xsi:nil="true"/><DownloadDate>2025-01-02T03:04:05Z</DownloadDate>
  <ExecuteCommand>Add-Content -LiteralPath $env:KETARIN_TEST_ORDER -Value local
try { $app.ExecutePostUpdateCommands(); throw 'recursion was accepted' }
catch { if ($_ -notmatch 'recursively') { throw } }
$app.UserNotes = 'Saved by the nested hook'; $app.ExecutePreCommandType = 'PowerShell'
if ($app.HashType -isnot [Ketarin.HashType] -or $app.HashType -ne 'None') { throw 'incorrect default hash type' }
$app.HashType = [Ketarin.HashType]::Sha256
if ($null -ne $app.LastFileDate -or $app.DownloadDate -isnot [DateTime] -or $app.LastFileSize -isnot [long]) {
    throw 'legacy metadata types were not available inside a nested hook'
}
$app.LastFileDate = [DateTime]::new(2024, 4, 2, 13, 42, 10, [DateTimeKind]::Utc).AddTicks(1234567)
$app.LastUpdated = [DateTime]::new(2024, 4, 3)
$app.LastFileSize = 5000000000L
$app.DownloadDate = $null
$app.Save()</ExecuteCommand>
</ApplicationJob>
'@, $false)[0]
        $job.PreviousLocation = $env:KETARIN_TEST_PACKAGE
        $job.TargetPath = (Split-Path -Parent $env:KETARIN_TEST_PACKAGE) + '\'
        $step = [Ketarin.CopyFileInstruction]::new()
        $step.Source = 'saved.bin'; $step.Target = 'installed.bin'
        $job.SetupInstructions.Add($step)
        $job.Install($null)
        $step.Source = 'missing-source.bin'
        $rejected = $false
        try { $job.Install($null) } catch { $rejected = $_ -match 'missing-source.bin' }
        if (-not $rejected) { throw 'failed setup did not surface an error' }
        $step.Source = 'saved.bin'
        $job.PreviousLocation = $env:KETARIN_TEST_PACKAGE + '.missing'
        $rejected = $false
        try { $job.Install($null) } catch { $rejected = $_ -match 'package is missing' }
        if (-not $rejected) { throw 'missing setup package did not surface an error' }
        $job.PreviousLocation = $env:KETARIN_TEST_PACKAGE
        $job.ExecutePostUpdateCommands()
        if ($job.UserNotes -cne 'Saved by the nested hook' -or $job.ExecutePreCommandType -ne [Ketarin.ScriptType]::PowerShell -or
            $job.HashType -ne [Ketarin.HashType]::Sha256) {
            throw 'nested hook lost its saved changes'
        }
        if ([Ketarin.ApplicationJob]::LoadOneFromXml($job.GetXml()).HashType -ne [Ketarin.HashType]::Sha256) {
            throw 'export lost the hash algorithm'
        }
        $exported = [Ketarin.ApplicationJob]::LoadOneFromXml($job.GetXml())
        if ($exported.LastFileDate.ToString('o') -cne '2024-04-02T13:42:10.1234567Z' -or
            $exported.LastUpdated.ToString('o') -cne '2024-04-03T00:00:00.0000000' -or
            $null -ne $exported.DownloadDate -or $exported.LastFileSize -ne 5000000000L) {
            throw 'saved metadata lost its nulls, timezone, precision or 64-bit size'
        }
        $checksum = [Ketarin.UrlVariable]::new('checksum', $job.Variables)
        $checksum.VariableType = 'Textual'
        $checksum.TextualContent = $env:KETARIN_TEST_PACKAGE_SHA256
        $job.Variables.Add('checksum', $checksum)
        $job.HashVariable = 'checksum'
        $response = [Net.WebRequest]::Create($env:KETARIN_TEST_RESPONSE).GetResponse()
        try {
            if ([Ketarin.ApplicationJob]::GetLastModified($response) -ne $response.LastModified -or
                [Ketarin.ApplicationJob]::GetLastModified($null) -ne [DateTime]::MaxValue) { throw 'unexpected last-modified timestamp' }
            if ($job.GetTargetFile($response, 'fallback.bin') -cne $env:KETARIN_TEST_PACKAGE) { throw 'redirected filename was lost' }
            if ($job.RequiresDownload($response, $env:KETARIN_TEST_PACKAGE)) { throw 'unchanged package required download' }
            if (-not $job.RequiresDownload($response, $env:KETARIN_TEST_PACKAGE + '.missing')) { throw 'missing package did not require download' }
            if (-not $job.RequiresDownload($response, $env:KETARIN_TEST_ORDER)) { throw 'different package did not require download' }
        } finally { $response.Dispose() }
        $job.Variables.Add('cached', [Ketarin.UrlVariable]::new('cached', $job.Variables))
        $job.Variables['cached'].CachedContent = 'needle'
        $job.Variables['cached'].Url = 'http://127.0.0.1:1/must-not-fetch'
        if (-not $job.MatchesSearchCriteria(@('needle'), @{ Test = '{cached}' })) { throw 'cached search missed its value' }
        $export = [Ketarin.ApplicationJob]::GetXml([Ketarin.ApplicationJob[]]@($pad, $job), $true, [Text.Encoding]::Unicode)
        if ($export -notmatch 'encoding="utf-16"' -or $export -notmatch 'CopyFileInstruction' -or $export -match '<PreviousLocation>') {
            throw 'template export did not preserve setup or encoding'
        }
        $job.Save()
    """
    operations.write(workspace)

    class Redirect(SimpleHTTPRequestHandler):
        def do_GET(self):
            if self.path == "/redirect":
                self.send_response(302)
                self.send_header("Location", "/saved.bin")
                self.end_headers()
            else:
                super().do_GET()

    with ThreadingHTTPServer(("127.0.0.1", 0), partial(Redirect, directory=str(folder))) as http:
        Thread(target=http.serve_forever, daemon=True).start()
        environment.update(KETARIN_TEST_PAD=str(pad), KETARIN_TEST_FULL_PAD=str(full_pad), KETARIN_TEST_PACKAGE=str(saved),
                           KETARIN_TEST_PACKAGE_SHA256=sha256(saved.read_bytes()).hexdigest(),
                           KETARIN_TEST_ORDER=str(folder / "order.txt"),
                           KETARIN_TEST_RESPONSE=f"http://127.0.0.1:{http.server_port}/redirect")
        try:
            result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                         capture_output=True, text=True, timeout=45, env=environment)
        finally:
            http.shutdown()
    assert result.returncode == 0 and "failed with exit code" not in result.stdout, result
    assert (folder / "installed.bin").read_bytes() == saved.read_bytes()
    order = (folder / "order.txt").read_text().splitlines()
    assert order == ["global", "local"], (order, result)
    output = ET.parse(workspace)
    assert output.find(".//SetupInstruction/Target").text == "installed.bin"
    assert output.find(".//UserNotes[.='Saved by the nested hook']") is not None
    assert output.find(".//HashType[.='Sha256']") is not None
    saved_metadata = output.find("ApplicationJob[Name='Operations fixture']")
    assert saved_metadata.findtext("LastFileDate") == "2024-04-02T13:42:10.1234567Z"
    assert saved_metadata.find("LastFileDate").attrib == {}
    assert saved_metadata.findtext("LastFileSize") == "5000000000"
    assert saved_metadata.find("DownloadDate") is None
    assert any(job.findtext("Name") == "Linked value value" for job in output.findall("ApplicationJob"))
    print("PASS: PowerShell template and PAD imports, metadata, cached search, export, setup and nested post-update hooks.")

    linked = next(job for job in output.findall("ApplicationJob") if job.findtext("Name") == "Linked value value")
    for job in output.findall("ApplicationJob"):
        enabled = job.find("Enabled")
        if enabled is None:
            enabled = ET.SubElement(job, "Enabled")
        enabled.text = "false"
    environment["KETARIN_TEST_LINKED_JOB"] = ET.tostring(linked, encoding="unicode")
    environment["KETARIN_TEST_PLACEHOLDER_EDIT"] = linked.findtext("SourceTemplate").replace('value="value"', 'value="different"')
    environment["KETARIN_TEST_REVISED_TEMPLATE"] = linked.findtext("SourceTemplate").replace("Linked ", "Refreshed ", 1)
    output.find("GlobalHooks/ExecuteBatchCommand").text = r"""
        $ErrorActionPreference = 'Stop'
        $request = @{ Operation = 'ImportFromTemplateOrXml'; Text = '<ApplicationJob><Name>Prefix<placeholder name="value" value="default"/></Name></ApplicationJob>' }
        $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields {
            param($prompt)
            if ($prompt.Prompt -ne 'Value' -or $prompt.ValueRequest.DefaultValue -cne 'default') { throw 'expected the value prompt' }
            return $null
        }
        if ($null -ne $reply.Text) { throw 'Cancel imported an application' }
        $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields { return '' }
        if (([xml]$reply.Text).Jobs.ApplicationJob.Name -cne 'Prefix') { throw 'an empty answer was confused with Cancel' }
        $request.Jobs = @($env:KETARIN_TEST_LINKED_JOB)
        $request.Text = $env:KETARIN_TEST_PLACEHOLDER_EDIT
        $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields { throw 'placeholder-only edits should not prompt to refresh' }
        if (([xml]$reply.Text).Jobs.ApplicationJob.Name -cne 'Linked value value') { throw 'placeholder-only import lost the space between values' }
        $request.Text = $env:KETARIN_TEST_REVISED_TEMPLATE
        $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields {
            param($prompt)
            if ($prompt.Prompt -ne 'Refresh' -or $prompt.Count -ne 1) { throw 'expected a linked refresh prompt' }
            return $null
        }
        if ($null -ne $reply.Text -or [IO.File]::Exists($jobResult + '.refresh')) { throw 'Cancel staged a linked refresh' }
        $reply = Invoke-KetarinOperation $request $globalvars $writeVariables $ketarinVariableFields { return 'Yes' }
        if ($null -ne $reply.Text -or -not [IO.File]::Exists($jobResult + '.refresh')) { throw 'Yes did not stage a linked refresh' }
    """
    output.write(workspace)
    result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                 capture_output=True, text=True, timeout=45, env=environment)
    assert result.returncode == 0, result
    reopened = ET.parse(workspace)
    assert len(reopened.findall("ApplicationJob")) == len(output.findall("ApplicationJob"))
    refreshed = next(job for job in reopened.findall("ApplicationJob") if job.get("Guid") == linked.get("Guid"))
    assert refreshed.findtext("Name") == "Refreshed value value", (ET.tostring(refreshed, encoding="unicode"), result)
    print("PASS: PowerShell template prompts distinguish Cancel from an empty answer and apply accepted linked refreshes.")

    if os.environ.get("KETARIN_TEST_LIVE_TEMPLATE_PROMPT") == "1":
        live_profile = folder / "live-template-prompt.xml"
        live_jobs = ET.Element("Jobs")
        live_hooks = ET.SubElement(live_jobs, "GlobalHooks")
        ET.SubElement(live_hooks, "ExecuteBatchCommandType").text = "PowerShell"
        ET.SubElement(live_hooks, "ExecuteBatchCommand").text = r"""
            $ErrorActionPreference = 'Stop'
            if (-not [Environment]::UserInteractive) { throw 'No interactive Windows desktop' }
            Add-Type -AssemblyName System.Windows.Forms
            $script:promptActions = [Collections.Generic.Queue[string]]::new()
            $script:promptActions.Enqueue('Cancel')
            $script:promptActions.Enqueue('OK')
            $timer = [Windows.Forms.Timer]::new()
            $timer.Interval = 100
            $timer.Add_Tick({
                foreach ($window in [Windows.Forms.Application]::OpenForms) {
                    if ($window.Text -ne 'Template value for Ketarin live test' -or !$window.Visible) { continue }
                    $action = $script:promptActions.Dequeue()
                    if ($action -eq 'OK') {
                        $inputBox = $window.Controls | Where-Object { $_ -is [Windows.Forms.ComboBox] }
                        $inputBox.Text = ''
                        $window.AcceptButton.PerformClick()
                    } else {
                        $window.CancelButton.PerformClick()
                    }
                    break
                }
            })
            $template = '<ApplicationJob><Name>Live prefix<placeholder name="Ketarin live test" value="default"/></Name></ApplicationJob>'
            try {
                $timer.Start()
                if ($null -ne [Ketarin.ApplicationJob]::ImportFromTemplateOrXml($null, $template, @(), $true)) {
                    throw 'Cancel returned a job from the live dialog'
                }
                $accepted = [Ketarin.ApplicationJob]::ImportFromTemplateOrXml($null, $template, @(), $true)
                if ($accepted.Name -cne 'Live prefix' -or $script:promptActions.Count -ne 0) {
                    throw 'The live dialog did not submit a blank answer'
                }
                Write-Output 'LIVE-TEMPLATE-PROMPT-PASSED'
            } finally { $timer.Dispose() }
        """
        ET.ElementTree(live_jobs).write(live_profile)
        result = run(["dotnet", str(dll), "update-profile", str(live_profile), "--run-hooks"],
                     capture_output=True, text=True, timeout=45, env=environment)
        assert result.returncode == 0 and "LIVE-TEMPLATE-PROMPT-PASSED" in result.stdout, result
        assert [job.findtext("Name") for job in ET.parse(live_profile).findall("ApplicationJob")] == ["Live prefix"]
        print("PASS: native PowerShell template prompt Cancel and empty submission.")

    shell_profile = ET.Element("Jobs")
    hook_job = ET.SubElement(shell_profile, "ApplicationJob", Guid="9621fa37-4030-48c2-ad43-c583ba48505a")
    ET.SubElement(hook_job, "Name").text = "Hook shell switch"
    ET.SubElement(hook_job, "TargetPath").text = str(folder / "hook-shell-target.bin")
    ET.SubElement(hook_job, "ExecuteCommandType").text = "PowerShell"
    ET.SubElement(hook_job, "ExecuteCommand").text = r"""
        $ErrorActionPreference = 'Stop'
        if ($app.ExecutePreCommandType -isnot [Ketarin.ScriptType] -or $app.ExecutePreCommandType -ne 'Batch' -or
            $app.ExecuteCommandType -isnot [Ketarin.ScriptType] -or $app.ExecuteCommandType -ne 'PowerShell') {
            throw 'incorrect legacy hook types'
        }
        $app.ExecutePreCommandType = 'PowerShell'
        $app.ExecutePreCommand = '[IO.File]::AppendAllText($env:KETARIN_TEST_SHELL_ORDER, "pre" + [Environment]::NewLine)'
        $app.ExecuteCommandType = [Ketarin.ScriptType]::Batch
        $app.ExecuteCommand = 'echo post>>"%KETARIN_TEST_SHELL_ORDER%"'
        $app.Save()
        $app.ExecutePreCommandType = 'CS'
        $app.ExecuteCommandType = 'CS'
    """
    shell_order = folder / "shell-order.txt"
    environment["KETARIN_TEST_SHELL_ORDER"] = str(shell_order)
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(Redirect, directory=str(folder))) as http:
        Thread(target=http.serve_forever, daemon=True).start()
        ET.SubElement(hook_job, "FixedDownloadUrl").text = f"http://127.0.0.1:{http.server_port}/saved.bin"
        ET.ElementTree(shell_profile).write(workspace)
        args = ["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"]
        try:
            result = run(args, capture_output=True, text=True, timeout=45, env=environment)
            assert result.returncode == 0, result
            persisted = ET.parse(workspace).find("ApplicationJob")
            assert persisted.findtext("ExecutePreCommandType") == "PowerShell", result
            assert persisted.findtext("ExecuteCommandType") == "Batch", result
            assert not shell_order.exists()
            saved.write_bytes(b"a longer replacement package")
            result = run(args, capture_output=True, text=True, timeout=45, env=environment)
            assert result.returncode == 0 and shell_order.read_text().splitlines() == ["pre", "post"], result
        finally:
            http.shutdown()
    print("PASS: PowerShell saves both hook shell types and the next run dispatches each command with its saved shell.")

    api_profile = ET.Element("Jobs")
    api_profile.append(ET.fromstring("""<GlobalVariables><item><key><string>batch_reload_fixture</string></key>
        <value><UrlVariable><VariableType>Textual</VariableType><TextualContent>before reload</TextualContent></UrlVariable></value>
        </item></GlobalVariables>"""))
    hooks = ET.SubElement(api_profile, "GlobalHooks")
    ET.SubElement(hooks, "ExecuteBatchCommandType").text = "PowerShell"
    script = ET.SubElement(hooks, "ExecuteBatchCommand")
    retained_id = "269ef7ba-51e6-4088-972f-6dddbccfbde6"
    removed_id = "89c7bb7b-0aae-40d2-960b-2dde64014a61"
    for guid, name in ((retained_id, "Retained"), (removed_id, "Delete via loaded job")):
        entry = ET.SubElement(api_profile, "ApplicationJob", Guid=guid)
        ET.SubElement(entry, "Name").text = name
        ET.SubElement(entry, "Enabled").text = "false"
    members = ET.SubElement(ET.SubElement(api_profile, "InstallLists"), "List", Name="Test")
    for guid in (retained_id, removed_id):
        ET.SubElement(members, "Job").text = guid
    environment.update(KETARIN_TEST_SAVED_PATH=str(saved), KETARIN_TEST_CANCEL_DIR=str(folder))
    script.text = r"""
        $ErrorActionPreference = 'Stop'
        $response = [Net.WebRequest]::Create($env:KETARIN_TEST_PAD_URL).GetResponse()
        try {
            $pad = [Ketarin.ApplicationJob]::ImportFromPad($response)
            if ($pad.Name -cne 'Full PAD') { throw 'HTTP PAD did not import' }
            $pad.Name = 'Editable HTTP PAD'
            $pad.Save()
            if ($pad.Guid -eq [guid]::Empty) { throw 'HTTP PAD was not saveable' }
            $pad.Delete()
        } finally { $response.Dispose() }

        $row = [Data.DataTable]::new()
        foreach ($name in @('JobGuid', 'ApplicationName', 'LastFileDate', 'LastFileSize', 'HashType', 'CanBeShared')) {
            [void]$row.Columns.Add($name, [string])
        }
        [void]$row.Rows.Add('6b1150e0-77ea-49fd-a04b-8f840957d372', 'Hydrated', [DBNull]::Value, '5000000000', '4', '0')
        $job = [Ketarin.ApplicationJob]::new()
        $reader = $row.CreateDataReader()
        try { [void]$reader.Read(); $job.Hydrate($reader) } finally { $reader.Dispose() }
        if ($job.Name -cne 'Hydrated' -or $null -ne $job.LastFileDate -or $job.LastFileSize -ne 5000000000L -or
            $job.HashType -ne [Ketarin.HashType]::Sha256 -or $job.CanBeShared) { throw 'legacy row mapping failed' }
        $variableTable = [Data.DataTable]::new()
        foreach ($name in @('VariableName', 'Url', 'RegularExpression', 'CachedContent', 'RegexRightToLeft', 'PostData')) {
            [void]$variableTable.Columns.Add($name, [string])
        }
        [void]$variableTable.Rows.Add('hydrated_version', 'https://example.test/release', 'version=(.*)', [DBNull]::Value, '1', 'page=2')
        $variable = [Ketarin.UrlVariable]::new('hydrated_version', $job.Variables)
        $reader = $variableTable.CreateDataReader()
        try { [void]$reader.Read(); $variable.Hydrate($reader) } finally { $reader.Dispose() }
        if ($variable.VariableType -ne [Ketarin.UrlVariable+Type]::RegularExpression -or $variable.Regex -cne 'version=(.*)' -or
            $null -ne $variable.CachedContent -or !$variable.RegexRightToLeft -or $variable.PostData -cne 'page=2' -or
            ![object]::ReferenceEquals($variable.Parent, $job.Variables)) {
            throw "legacy variable hydration failed: $($variable.VariableType) '$($variable.Regex)' null cache=$($null -eq $variable.CachedContent) RTL=$($variable.RegexRightToLeft) POST='$($variable.PostData)' owner=$([object]::ReferenceEquals($variable.Parent, $job.Variables))"
        }
        $job.Variables.Add($variable.Name, $variable)
        $job.ShareApplication = $true
        if ($job.ShareApplication) { throw 'ownership allowed sharing' }
        $job.Enabled = $false
        $job.DownloadSourceType = [Ketarin.ApplicationJob+SourceType]::GitHubRelease
        $job.SourceTemplateCdata = ([xml]'<doc/>').CreateCDataSection('<Name><placeholder name="channel" value="stable" /></Name>')
        $job.Save()
        $clone = [Ketarin.ApplicationJob]::LoadOneFromXml($job.GetXml())
        if ($clone.DownloadSourceType -ne [Ketarin.ApplicationJob+SourceType]::GitHubRelease -or
            $clone.SourceTemplateCdata.Data -cne $job.SourceTemplateCdata.Data) { throw 'template or source type lost' }

        if ($globalvars -isnot [Ketarin.UrlVariable+GlobalUrlVariableCollection] -or $null -ne $globalvars.Parent) {
            throw 'global variables do not expose their legacy collection type'
        }
        $privateGlobals = [Ketarin.UrlVariable+GlobalUrlVariableCollection]::new()
        $privateVar = [Ketarin.UrlVariable]::new('isolated', $privateGlobals)
        $privateVar.VariableType = 'Textual'; $privateVar.TextualContent = 'standalone'
        $privateGlobals.Add('isolated', $privateVar)
        if ($privateGlobals.ReplaceAllInString('{isolated}/{batch_reload_fixture}') -cne 'standalone/{batch_reload_fixture}') {
            throw 'constructed global collection expanded another collection'
        }
        $globalvars['batch_reload_fixture'].TextualContent = 'unsaved override'
        [Ketarin.UrlVariable]::ReloadGlobalVariables()
        if ($globalvars['batch_reload_fixture'].TextualContent -cne 'before reload') { throw 'global reload kept an unsaved change' }
        $globalvars['batch_reload_fixture'].TextualContent = 'staged global'
        $globalvars.Save()
        $globalvars['batch_reload_fixture'].TextualContent = 'unsaved again'
        [Ketarin.UrlVariable]::ReloadGlobalVariables()
        if ($globalvars['batch_reload_fixture'].TextualContent -cne 'staged global' -or
            ![object]::ReferenceEquals($globalvars['batch_reload_fixture'].Parent, $globalvars)) { throw 'reload ignored the staged snapshot' }

        $removed = [Ketarin.ApplicationJob]::LoadOneFromXml('<ApplicationJob Guid="89c7bb7b-0aae-40d2-960b-2dde64014a61" Name="Delete via loaded job"/>')
        $removed.Delete()

        $failedJob = [Ketarin.ApplicationJob]::LoadOneFromXml(@'
<ApplicationJob><Name>Failed nested hook</Name><LastFileSize>42</LastFileSize><ExecuteCommandType>PowerShell</ExecuteCommandType>
<ExecuteCommand><![CDATA[
    $app.LastFileSize = 123
    $step = [Ketarin.CopyFileInstruction]::new()
    $step.Source = 'saved.bin'; $step.Target = 'bad.bin'
    $app.SetupInstructions.Add($step)
    $app.Save()
    throw 'nested rollback'
]]></ExecuteCommand></ApplicationJob>
'@)
        try { $failedJob.ExecutePostUpdateCommands(); throw 'nested failure was accepted' }
        catch { if ($_ -notmatch 'exit code') { throw } }
        if ($failedJob.LastFileSize -ne 42 -or $failedJob.SetupInstructions.Count -ne 0) {
            throw 'a failed nested hook committed metadata or setup changes'
        }

        Add-Type -TypeDefinition @'
using System.ComponentModel;
using System.IO;
using System.Threading;
public static class KetarinCancellationFixture {
    public static void Watch(BackgroundWorker worker, string folder) {
        new Thread(() => {
            for (int i = 0; i < 400 && !File.Exists(Path.Combine(folder, "cancel-started")); i++) Thread.Sleep(25);
            worker.CancelAsync();
            File.WriteAllText(Path.Combine(folder, "cancel-observed"), "1");
        }) { IsBackground = true }.Start();
    }
}
'@
        $installer = [Ketarin.ApplicationJob]::LoadOneFromXml(@'
<ApplicationJob xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><Name>Cancel test</Name><SetupInstructions>
  <SetupInstruction xsi:type="CustomSetupInstruction"><Type>PowerShell</Type><Code><![CDATA[
    [IO.File]::WriteAllText((Join-Path $env:KETARIN_TEST_CANCEL_DIR 'cancel-started'), '1')
    for ($i=0; $i -lt 200 -and -not [IO.File]::Exists((Join-Path $env:KETARIN_TEST_CANCEL_DIR 'cancel-observed')); $i++) { Start-Sleep -Milliseconds 50 }
  ]]></Code></SetupInstruction>
  <SetupInstruction xsi:type="CopyFileInstruction"><Source>saved.bin</Source><Target>cancel-must-not-copy.bin</Target></SetupInstruction>
</SetupInstructions></ApplicationJob>
'@)
        $installer.PreviousLocation = $env:KETARIN_TEST_SAVED_PATH
        $worker = [ComponentModel.BackgroundWorker]::new()
        $worker.WorkerSupportsCancellation = $true
        [KetarinCancellationFixture]::Watch($worker, $env:KETARIN_TEST_CANCEL_DIR)
        $installer.Install($worker)
        if (-not $worker.CancellationPending -or [IO.File]::Exists((Join-Path $env:KETARIN_TEST_CANCEL_DIR 'cancel-must-not-copy.bin'))) {
            throw 'installer ignored cancellation between steps'
        }
    """
    ET.ElementTree(api_profile).write(workspace)
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(Redirect, directory=str(folder))) as http:
        Thread(target=http.serve_forever, daemon=True).start()
        environment["KETARIN_TEST_PAD_URL"] = f"http://127.0.0.1:{http.server_port}/{full_pad.name}"
        try:
            result = run(args, capture_output=True, text=True, timeout=45, env=environment)
            assert result.returncode == 0, result
        finally:
            http.shutdown()
    assert (folder / "cancel-observed").exists()
    after_api = ET.parse(workspace)
    assert [j.findtext("Name") for j in after_api.findall("ApplicationJob")] == ["Retained", "Hydrated"]
    assert [j.text for j in after_api.findall("InstallLists/List/Job")] == [retained_id]
    assert after_api.findtext("ApplicationJob[Name='Hydrated']/SourceType") == "GitHubRelease"
    assert "stable" in after_api.findtext("ApplicationJob[Name='Hydrated']/SourceTemplate")
    assert after_api.findtext("ApplicationJob[Name='Hydrated']/Variables/item/value/UrlVariable/Regex") == "version=(.*)"
    sibling_profile = folder / "sibling.xml"
    sibling_profile.write_bytes(workspace.read_bytes())
    before_clear = sibling_profile.read_bytes()
    for should_fail in (True, False):
        phase = after_api.find("GlobalHooks/ExecuteBatchCommand")
        phase.text = "[Ketarin.ApplicationJob]::DeleteAll()" + ("\nthrow 'rollback'" if should_fail else "")
        after_api.write(workspace)
        result = run(args, capture_output=True, text=True, timeout=45, env=environment)
        cleared = ET.parse(workspace)
        assert (result.returncode != 0) == should_fail, result
        assert len(cleared.findall("ApplicationJob")) == (2 if should_fail else 0)
        assert bool(cleared.findall("InstallLists/List/Job")) == should_fail
        assert sibling_profile.read_bytes() == before_clear and saved.exists()
    print("PASS: setup cancellation, HTTP PAD, typed source, CDATA, hydration, sharing lock, global reload and staged deletion.")

    class RetryOrigin(Redirect):
        fail_transfer = True

        def do_GET(self):
            if self.fail_transfer:
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Length", str(retry_source.stat().st_size))
                self.end_headers()
                self.wfile.write(b"truncated")
            else:
                super().do_GET()

    retry_source = folder / "retry-source.bin"
    retry_source.write_bytes(b"verified retry contents")
    retry_target = folder / "changed-target.bin"
    original_target = folder / "original-target.bin"
    environment.update(KETARIN_TEST_RETRY_TARGET=str(retry_target),
                       KETARIN_TEST_RETRY_SHA256=sha256(retry_source.read_bytes()).hexdigest())
    with ThreadingHTTPServer(("127.0.0.1", 0), partial(RetryOrigin, directory=str(folder))) as http:
        Thread(target=http.serve_forever, daemon=True).start()
        profile = ET.fromstring("""<Jobs><DownloadSettings><RetryCount>0</RetryCount></DownloadSettings>
            <ApplicationJob Guid="2aa444fd-8925-4e53-8afa-729a4f14e4bb"><Name>Retry hook</Name>
            <ExecutePreCommandType>PowerShell</ExecutePreCommandType></ApplicationJob></Jobs>""")
        retry_job = profile.find("ApplicationJob")
        ET.SubElement(retry_job, "FixedDownloadUrl").text = f"http://127.0.0.1:{http.server_port}/{retry_source.name}"
        ET.SubElement(retry_job, "TargetPath").text = str(original_target)
        ET.SubElement(retry_job, "ExecutePreCommand").text = """
            $app.TargetPath = $env:KETARIN_TEST_RETRY_TARGET
            $app.HashType = [Ketarin.HashType]::Sha256
            $app.HashVariable = 'retry_digest'
            $value = [Ketarin.UrlVariable]::new('retry_digest', $app.Variables)
            $value.VariableType = 'Textual'
            $value.TextualContent = $env:KETARIN_TEST_RETRY_SHA256
            $app.Variables['retry_digest'] = $value
            $app.Save()
        """
        ET.ElementTree(profile).write(workspace)
        try:
            failed = run(args, capture_output=True, text=True, timeout=45, env=environment)
            assert failed.returncode != 0 and not retry_target.exists() and not original_target.exists(), failed
            partial = ET.parse(workspace).find("ApplicationJob")
            assert partial.findtext("TargetPath") == str(retry_target) and partial.findtext("HashType") == "Sha256", failed
            RetryOrigin.fail_transfer = False
            retried = run(args, capture_output=True, text=True, timeout=45, env=environment)
            assert retried.returncode == 0 and retry_target.read_bytes() == retry_source.read_bytes(), retried
            completed = ET.parse(workspace).find("ApplicationJob")
            assert completed.findtext("PreviousLocation") == str(retry_target) and completed.findtext("HashVariable") == "retry_digest"
        finally:
            http.shutdown()
    print("PASS: pre-download hook destination and checksum survive failure, retry and profile reload.")

    def variable(name, value):
        entry = ET.Element("item")
        ET.SubElement(ET.SubElement(entry, "key"), "string").text = name
        definition = ET.SubElement(ET.SubElement(entry, "value"), "UrlVariable")
        ET.SubElement(definition, "VariableType").text = "Textual"
        ET.SubElement(definition, "TextualContent").text = value
        return entry

    shared = ET.Element("GlobalVariables")
    shared.append(variable("scope", "shared"))
    ET.ElementTree(shared).write(globals_file)
    profile = ET.Element("Jobs", {"{urn:ketarin:rewrite}overrideGlobalSettings": "true"})
    ET.SubElement(profile, "GlobalVariables").append(variable("scope", "profile"))
    hooks = ET.SubElement(profile, "GlobalHooks")
    language = ET.SubElement(hooks, "ExecuteBatchCommandType")
    code = ET.SubElement(hooks, "ExecuteBatchCommand")
    for shell, expected, source in (
        ("PowerShell", "edited-profile", """
            if ($globalvars['scope'].TextualContent -cne 'profile') { throw 'profile override missing' }
            $globalvars['scope'].TextualContent = 'edited-profile'
            $globalvars.Save()
        """),
        ("CS", None, """
            if (UrlVariable.GlobalVariables["scope"].TextualContent != "edited-profile")
                throw new InvalidOperationException("profile override did not persist");
            UrlVariable.GlobalVariables.Remove("scope");
            UrlVariable.GlobalVariables.Save();
            UrlVariable.ReloadGlobalVariables();
            if (UrlVariable.GlobalVariables.ContainsKey("scope"))
                throw new InvalidOperationException("The reload should restore the staged removal");
        """),
        ("PowerShell", None, """
            if ($globalvars['scope'].TextualContent -cne 'shared') { throw 'the shared fallback did not reappear' }
        """),
        ("PowerShell", None, """
            if ($globalvars['scope'].TextualContent -cne 'another-override') { throw 'profile override missing' }
            $globalvars.Remove('scope')
            $globalvars.Save()
            [Ketarin.UrlVariable]::ReloadGlobalVariables()
            if ($globalvars.ContainsKey('scope')) { throw 'the reload should restore the staged removal' }
        """),
        ("CS", None, """
            if (UrlVariable.GlobalVariables["scope"].TextualContent != "shared")
                throw new InvalidOperationException("the shared fallback did not reappear");
        """),
    ):
        if "another-override" in source:
            profile.find("GlobalVariables").append(variable("scope", "another-override"))
        language.text, code.text = shell, source
        ET.ElementTree(profile).write(workspace)
        result = run(["dotnet", str(dll), "update-profile", str(workspace), "--run-hooks"],
                     capture_output=True, text=True, timeout=45, env=environment)
        assert result.returncode == 0, result
        reopened = ET.parse(workspace).getroot()
        assert ET.parse(globals_file).findtext(".//TextualContent") == "shared"
        value = reopened.findtext("GlobalVariables/item/value/UrlVariable/TextualContent")
        assert value == expected, result
        profile = reopened
        language = profile.find("GlobalHooks/ExecuteBatchCommandType")
        code = profile.find("GlobalHooks/ExecuteBatchCommand")
    print("PASS: both hook hosts reload staged override removal and see the shared fallback in the next hook.")
