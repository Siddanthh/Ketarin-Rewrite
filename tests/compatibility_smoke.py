import os
from time import monotonic, sleep
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
from xml.etree.ElementTree import SubElement, parse

class Origin(BaseHTTPRequestHandler):
    variable_cache_gets = 0
    template_requests = []
    protected_requests = []
    pad_version = "4.2"

    def xml_body(self):
        if self.path == "/plain.xml":
            return b"<data>ordinary XML package</data>"
        if self.path == "/large.xml":
            return b"<data>" + b"x" * 550_000 + b"</data>"
        if self.path not in ("/download.pad", "/streamed.pad", "/loop.pad"):
            return None
        target = "loop.pad" if self.path == "/loop.pad" else "file"
        return ("<XML_DIZ_INFO><Program_Name>PAD package</Program_Name>"
                f"<Program_Version>{self.pad_version}</Program_Version>"
                f"<Primary_Download_URL>http://127.0.0.1:{self.server.server_port}/{target}</Primary_Download_URL>"
                "</XML_DIZ_INFO>").encode()

    def do_HEAD(self):
        if self.path == "/Setup%20Kit.zip?download=1":
            self.send_response(302)
            self.send_header("Location", "/stream/")
            self.end_headers()
            return
        if self.path in ("/stream/", "/attachment", "/reserved"):
            self.send_response(200)
            self.send_header("Content-Length", "8")
            if self.path == "/attachment":
                self.send_header("Content-Disposition", 'attachment; filename="../release/Setup:Kit.zip"')
            if self.path == "/reserved":
                self.send_header("Content-Disposition", 'attachment; filename="../NUL.zip"')
            self.end_headers()
            return
        body = self.xml_body()
        if body is None:
            self.send_error(501)
            return
        self.send_response(200)
        self.send_header("Content-Type", "application/xml")
        if self.path not in ("/streamed.pad", "/large.xml"):
            self.send_header("Content-Length", str(len(body)))
        self.end_headers()

    def do_GET(self):
        if self.path == "/variable-cache":
            type(self).variable_cache_gets += 1
        if self.path == "/protected.zip":
            referer = self.headers.get("Referer")
            byte_range = self.headers.get("Range")
            self.protected_requests.append((referer, byte_range))
            if byte_range:
                self.send_error(501)
                return
            if referer not in [f"http://127.0.0.1:{self.server.server_port}/{path}" for path in ("first-source", "explicit")]:
                self.send_error(403)
                return
        if self.path in ("/Setup%20Kit.zip?download=1", "/stream/", "/attachment", "/reserved"):
            self.do_HEAD()
            if self.path != "/Setup%20Kit.zip?download=1":
                self.wfile.write(b"artifact")
            return
        if (body := self.xml_body()) is not None:
            self.do_HEAD()
            self.wfile.write(body)
            return
        if self.path.startswith("/template/"):
            self.template_requests.append(self.path)
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b"Current release: 2.3")
            return
        self.send_response(200)
        self.send_header("Content-Length", "8")
        self.end_headers()
        self.wfile.write(b"artifact")
    def do_POST(self):
        assert self.headers["Content-Type"] == "application/x-www-form-urlencoded"
        assert self.rfile.read(int(self.headers["Content-Length"])) == b"query=Foo+Bar&key=%2B&key=&=blank"
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b"Version: 1.10")

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server, TemporaryDirectory(prefix="ketarin test ", dir=Path(__file__).resolve().parent) as temp:
    Thread(target=server.serve_forever, daemon=True).start()
    folder = Path(temp)
    backup = folder / "jobs.xml"
    url = f"http://127.0.0.1:{server.server_port}"
    backup.write_text(f"""<Jobs><ApplicationJob><Name>Hook job</Name><Category>Test</Category>
    <SourceType>FixedUrl</SourceType><FixedDownloadUrl>{url}/file</FixedDownloadUrl>
    <ExecutePreCommand>echo %KETARIN_JOB_NAME% &gt; pre.txt</ExecutePreCommand>
    <ExecuteCommandType>PowerShell</ExecuteCommandType>
    <ExecuteCommand>if ((Get-Content -LiteralPath $env:KETARIN_FILE) -ne 'artifact') {{ exit 5 }}
    $empty = Join-Path ([System.IO.Path]::GetDirectoryName($env:KETARIN_FILE)) 'empty-powershell-test.bin'
    [System.IO.File]::WriteAllBytes($empty, [byte[]]@())
    $probe = [Ketarin.ApplicationJob]::new()
    $probe.PreviousLocation = $empty
    if (!$app.FileExists -or $probe.FileExists) {{ throw 'FileExists must require a nonempty package' }}
    Set-Content -LiteralPath (Join-Path ([System.IO.Path]::GetDirectoryName($env:KETARIN_FILE)) post.txt) -Value $env:KETARIN_JOB_NAME -ErrorAction Stop
    $app.UserNotes = 'saved by PowerShell'
    $app.Save()
    $app.Category = 'unsaved'
    [Console]::Error.WriteLine('hook stderr')</ExecuteCommand>
    <Variables>
      <item><key><string>query</string></key><value><UrlVariable><TextualContent>Foo Bar</TextualContent></UrlVariable></value></item>
      <item><key><string>version</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
      <Url>{url}/lookup</Url><PostData>ignored&amp;query={{query}}&amp;%u006Bey=%2b&amp;key=&amp;=blank&amp;invalid</PostData><Regex>Version: ([0-9.]+)</Regex></UrlVariable></value></item>
      <item><key><string>invalid_post</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
      <Url>{url}/variable-cache</Url><PostData>invalid&amp;ignored</PostData><Regex>(artifact)</Regex></UrlVariable></value></item>
      <item><key><string>shared_get</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
      <Url>{url}/variable-cache</Url><Regex>(artifact)</Regex></UrlVariable></value></item>
      <item><key><string>combined_get</string></key><value><UrlVariable>
      <TextualContent>{{invalid_post}}|{{shared_get}}</TextualContent></UrlVariable></value></item>
      <item><key><string>missing</string></key><value><UrlVariable><VariableType>StartEnd</VariableType>
      <Url>{url}/file</Url><StartText>Not present</StartText><EndText>end</EndText><CachedContent>old value</CachedContent></UrlVariable></value></item>
      <item><key><string>optional</string></key><value><UrlVariable><TextualContent>prefix {{missing:upper}} suffix</TextualContent></UrlVariable></value></item>
      <item><key><string>asset</string></key><value><UrlVariable><TextualContent>{{query:replace: :_}}</TextualContent></UrlVariable></value></item>
    </Variables></ApplicationJob>
    <ApplicationJob><Name>Disabled</Name><Category>Test</Category><Enabled>false</Enabled></ApplicationJob>
    <ApplicationJob><Name>Invalid</Name><Category>Test</Category><SourceType>FileHippo</SourceType></ApplicationJob>
    </Jobs>""")
    def cli(*args, code=0):
        result = run(["dotnet", str(dll), *map(str, args)], capture_output=True, text=True, timeout=15, env={**os.environ, "PSExecutionPolicyPreference": "RemoteSigned"})
        assert result.returncode == code, result
        return result.stdout + result.stderr
    assert cli("version-max", "1.9", "1.10", "1.2").strip() == "1.10"
    assert cli("variable", backup, "Hook job", "version").strip().endswith("1.10")
    assert cli("variable", backup, "Hook job", "combined_get").strip().endswith("artifact|artifact")
    assert Origin.variable_cache_gets == 1
    assert cli("variable", backup, "Hook job", "optional").strip().endswith("prefix {missing:upper} suffix")
    missing = next(item for item in parse(backup).findall(".//item") if item.findtext("key/string") == "missing")
    assert missing.findtext("value/UrlVariable/CachedContent") == "old value"
    assert cli("variable", backup, "Hook job", "asset").strip().endswith("Foo_Bar")
    regex_job = folder / "regex-optional.xml"
    regex_job.write_text(f"""<Jobs><ApplicationJob><Name>Regex fixture</Name>
    <FixedDownloadUrl>{url}/file?missing={{missing_regex}}</FixedDownloadUrl>
    <Variables>
      <item><key><string>missing_regex</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
      <Url>{url}/file</Url><Regex>(absent)</Regex><CachedContent>previous match</CachedContent></UrlVariable></value></item>
      <item><key><string>later_group</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
      <Url>{url}/file</Url><Regex>(absent)|(artifact)</Regex></UrlVariable></value></item>
    </Variables></ApplicationJob></Jobs>""")
    assert cli("variable", regex_job, "Regex fixture", "later_group").splitlines()[-1] == "artifact"
    assert cli("variable", regex_job, "Regex fixture", "missing_regex").splitlines()[-1] == ""
    cli("download", regex_job, "Regex fixture", folder / "regex.bin")
    assert parse(regex_job).findtext(".//CachedContent") == "previous match"
    helpers = parse(backup)
    definitions = helpers.find("ApplicationJob/Variables")
    for name, content in {"blank": "", "legacy_helpers":
            r"{blank:ifempty:query\:toupper}|{query:regexreplace:[:bad}|{query:formatfilesize}",
            "regex_tokens": "{query:regexreplace:(foo):$1-$0-$&}",
            "legacy_function_arguments": "{query::toupper}|{query:unknown}|{query:split}|"
                "{query:replace:Foo:New:extra}|{query:regex:(Foo):1:extra}|{query:regexreplace}",
            "quantifiers": r"{query:regex:\w{3\}}|{query:regex:\w{3}}|{property:Name:toupper}",
            "timestamps": "{time-2}|{time}|{time+3}", "yyyy": "overridden",
            "encode_input": "& /+!", "decode_input": "%u0041+%2b",
            "encoded": "{encode_input:urlencode}|{decode_input:urldecode}",
            "date_property": "{yyyy}|{property:Enabled}",
            "ignored_arguments": "{query:toupper:ignored}|{query:urlencode:ignored}|{query:formatfilesize:ignored}"}.items():
        item = SubElement(definitions, "item")
        SubElement(SubElement(item, "key"), "string").text = name
        variable = SubElement(SubElement(item, "value"), "UrlVariable")
        SubElement(variable, "TextualContent").text = content
    helpers.write(backup)
    assert cli("variable", backup, "Hook job", "legacy_helpers").strip().endswith("FOO BAR||0 Bytes")
    assert cli("variable", backup, "Hook job", "regex_tokens").strip().endswith("Foo-Foo-$& Bar")
    assert cli("variable", backup, "Hook job", "legacy_function_arguments").strip().endswith(
        "FOO BAR|Foo Bar|Foo Bar|New Bar|Foo|")
    assert cli("variable", backup, "Hook job", "quantifiers").strip().endswith("Foo|Foo|HOOK JOB")
    earlier, now, later = map(int, cli("variable", backup, "Hook job", "timestamps").strip().splitlines()[-1].split("|"))
    assert now - earlier == 7200 and later - now == 10800
    assert cli("variable", backup, "Hook job", "date_property").strip().endswith("overridden|True")
    assert cli("variable", backup, "Hook job", "encoded").strip().endswith("%26+%2f%2b!|A +")
    assert cli("variable", backup, "Hook job", "ignored_arguments").strip().endswith("FOO BAR|Foo+Bar|0 Bytes")
    redirected = folder / "redirected.xml"
    package_folder = folder / "packages"
    package_folder.mkdir()
    redirected.write_text(f"""<Jobs><ApplicationJob>
      <Name>Redirected</Name><FixedDownloadUrl>{url}/Setup%20Kit.zip?download=1</FixedDownloadUrl>
      <TargetPath>{package_folder}</TargetPath>
    </ApplicationJob></Jobs>""")
    output = package_folder / "Setup Kit.zip"
    assert cli("preview-target", redirected, "Redirected").strip().endswith(str(output))
    cli("update-profile", redirected)
    assert output.read_bytes() == b"artifact"
    assert "No change" in cli("check", redirected, "Redirected")
    attachments = parse(redirected)
    attachments.find("ApplicationJob/FixedDownloadUrl").text = f"{url}/attachment"
    attachments.write(redirected)
    assert cli("preview-target", redirected, "Redirected").strip().endswith(str(package_folder / "Setup_Kit.zip"))
    cli("update-profile", redirected)
    assert (package_folder / "Setup_Kit.zip").read_bytes() == b"artifact"
    attachments.find("ApplicationJob/FixedDownloadUrl").text = f"{url}/reserved"
    attachments.write(redirected)
    assert "safe filename" in cli("preview-target", redirected, "Redirected", code=1)
    protected = folder / "protected.xml"
    protected.write_text(f"""<Jobs><ApplicationJob><Name>Protected</Name>
      <FixedDownloadUrl>{url}/protected.zip</FixedDownloadUrl><TargetPath>{package_folder}{os.sep}</TargetPath>
      <Variables>
        <item><key><string>first</string></key><value><UrlVariable><Url>{url}/first-source</Url></UrlVariable></value></item>
        <item><key><string>second</string></key><value><UrlVariable><Url>{url}/second-source</Url></UrlVariable></value></item>
        <item><key><string>folderMode</string></key><value><UrlVariable><TextualContent>{{property:TargetIsFolder}}</TextualContent></UrlVariable></value></item>
      </Variables></ApplicationJob></Jobs>""")
    assert cli("preview-target", protected, "Protected").strip().endswith(str(package_folder / "protected.zip"))
    assert server.RequestHandlerClass.protected_requests == [(f"{url}/first-source", "bytes=0-0"), (f"{url}/first-source", None)]
    assert cli("variable", protected, "Protected", "folderMode").strip().endswith("True")
    cli("update-profile", protected)
    assert (package_folder / "protected.zip").read_bytes() == b"artifact"
    assert "No change" in cli("check", protected, "Protected")
    explicit = parse(protected)
    SubElement(explicit.find("ApplicationJob"), "HttpReferer").text = f"{url}/explicit"
    explicit.write(protected)
    assert "No change" in cli("check", protected, "Protected")
    assert server.RequestHandlerClass.protected_requests[-1] == (f"{url}/explicit", None)
    pad_job = folder / "old-pad.xml"
    pad_source = folder / "partial-pad.xml"
    for label, fields, expected_name, expected_url in [
        ("name", "<Program_Name>Partial</Program_Name>", "Partial", ""),
        ("url", f"<Primary_Download_URL>{url}/file</Primary_Download_URL>", "", f"{url}/file"),
    ]:
        pad_source.write_text(f"<XML_DIZ_INFO>{fields}<Program_Version>7.2</Program_Version></XML_DIZ_INFO>")
        destination = folder / f"pad-{label}.xml"
        cli("import-pad", pad_source, destination)
        imported = parse(destination).find("ApplicationJob")
        assert imported.findtext("Name") == expected_name and imported.findtext("FixedDownloadUrl") == expected_url
        assert imported.findtext("CachedPadFileVersion") == "7.2"
    pad_source.write_text("<data>Not a PAD description</data>")
    assert "or a URL template" in cli("import-pad", pad_source, folder / "invalid-pad.xml", code=1)

    filename_job = folder / "filename-hook.xml"
    output = folder / "renamed.bin"
    filename_job.write_text(f"""<Jobs><ApplicationJob><Name>Filename hooks</Name>
        <FixedDownloadUrl>{url}/attachment</FixedDownloadUrl><TargetPath>{output}</TargetPath>
        <ExecutePreCommand>echo {{url:filename}}&gt; received-name.txt</ExecutePreCommand>
        <ExecuteCommandType>PowerShell</ExecuteCommandType><ExecuteCommand>
        $name = $app.Variables.ReplaceAllInString(('{{' + 'url:filename' + '}}'))
        if ($name -cne 'Setup_Kit.zip' -or '{{url:basefile}}' -cne 'Setup_Kit' -or '{{url:ext}}' -cne 'zip') {{
            throw "unexpected response filename '$name'"
        }}
        </ExecuteCommand></ApplicationJob></Jobs>""")
    cli("update-profile", filename_job, "--run-hooks")
    assert output.read_bytes() == b"artifact"
    assert (folder / "received-name.txt").read_text().strip() == "Setup_Kit.zip"
    redirected_hook = folder / "redirect-filename-hook.xml"
    renamed_redirect = folder / "local-redirect.bin"
    redirected_hook.write_text(filename_job.read_text().replace(f"{url}/attachment", f"{url}/Setup%20Kit.zip?download=1")
                               .replace(str(output), str(renamed_redirect)).replace("Setup_Kit", "Setup Kit"))
    cli("update-profile", redirected_hook, "--run-hooks")
    assert renamed_redirect.read_bytes() == b"artifact"
    assert (folder / "received-name.txt").read_text().strip() == "Setup Kit.zip"
    pad_job.write_text('<Jobs><ApplicationJob><Name>Old PAD job</Name><CachedPadFileVersion>7.2</CachedPadFileVersion>'
                       f'<FixedDownloadUrl>{url}/file-{{version}}</FixedDownloadUrl></ApplicationJob></Jobs>')
    assert cli("variable", pad_job, "Old PAD job", "version").strip() == "7.2"
    assert "/file-7.2" in cli("resolve", pad_job, "Old PAD job")
    def write_pad_source(route, options=""):
        pad_job.write_text(f"<Jobs><ApplicationJob><Name>PAD download</Name><FixedDownloadUrl>{url}/{route}</FixedDownloadUrl>"
                           f"<TargetPath>{folder / 'app-{version}.bin'}</TargetPath>{options}</ApplicationJob></Jobs>")
    write_pad_source("download.pad")
    assert "Resolved a PAD download" in cli("update-profile", pad_job)
    assert (folder / "app-4.2.bin").read_bytes() == b"artifact"
    assert cli("variable", pad_job, "PAD download", "version").strip().endswith("4.2")
    assert "No change found in file metadata" in cli("check", pad_job, "PAD download")
    write_pad_source("download.pad")
    assert "Resolved a PAD download" in cli("download", pad_job, "PAD download", folder / "manual.bin")
    assert (folder / "manual.bin").read_bytes() == b"artifact"
    write_pad_source("streamed.pad")
    cli("download", pad_job, "PAD download", folder / "streamed.bin")
    assert (folder / "streamed.bin").read_bytes() == b"artifact"
    write_pad_source("large.xml")
    cli("download", pad_job, "PAD download", folder / "large.xml")
    assert (folder / "large.xml").read_bytes() == b"<data>" + b"x" * 550_000 + b"</data>"
    write_pad_source("streamed.pad", "<CheckForUpdatesOnly>true</CheckForUpdatesOnly>"
                     "<VariableChangeIndicator>{version}</VariableChangeIndicator>")
    assert "baseline" in cli("check", pad_job, "PAD download")
    Origin.pad_version = "4.3"
    assert "'version' changed" in cli("check", pad_job, "PAD download")
    assert parse(pad_job).findtext("ApplicationJob/CachedPadFileVersion") == "4.3"
    assert "No change found in 'version'" in cli("check", pad_job, "PAD download")
    write_pad_source("streamed.pad", "<VariableChangeIndicator>{version}</VariableChangeIndicator>")
    cli("download", pad_job, "PAD download", folder / "indicator.bin")
    assert (folder / "indicator.bin").read_bytes() == b"artifact"
    assert parse(pad_job).findtext("ApplicationJob/CachedPadFileVersion") == "4.3"
    write_pad_source("plain.xml")
    cli("download", pad_job, "PAD download", folder / "data.xml")
    assert (folder / "data.xml").read_bytes() == b"<data>ordinary XML package</data>"
    write_pad_source("loop.pad")
    assert "download loop" in cli("update-profile", pad_job, code=1)
    assert "Resolved 1, failed 1, skipped 1." in cli("resolve-all", backup, "--category", "Test", code=1)
    assert "--run-hooks" in cli("download", backup, "Hook job", folder / "default.bin")
    assert not (folder / "pre.txt").exists()
    output = cli("download", backup, "Hook job", folder / "opted in.bin", "--run-hooks")
    assert "Pre-download hook exit code: 0" in output and "Post-download hook exit code: 0" in output
    assert "hook stderr" in output
    assert (folder / 'post.txt').exists(), output
    assert (folder / "pre.txt").read_text().strip() == "Hook job"
    assert (folder / "post.txt").read_text().strip() == "Hook job"
    saved = parse(backup).find("ApplicationJob")
    assert saved.findtext("UserNotes") == "saved by PowerShell"
    assert saved.findtext("Category") == "Test"
    rejected = parse(backup)
    rejected.find("ApplicationJob/ExecuteCommand").text = "$app.UserNotes = 'discard me'; $app.Save(); throw 'fixture failure'"
    rejected.write(backup)
    cli("download", backup, "Hook job", folder / "bad-hook.bin", "--run-hooks", code=1)
    assert parse(backup).findtext("ApplicationJob/UserNotes") == "saved by PowerShell"
    backup.write_text(backup.read_text().replace("echo %KETARIN_JOB_NAME% &gt; pre.txt", "exit /b 7"))
    assert "exit code 7" in cli("download", backup, "Hook job", folder / "failed.bin", "--run-hooks", code=1)
    assert not (folder / "failed.bin").exists()
    background = folder / "background.xml"
    output = folder / "background.bin"
    scratch = folder / "script temp"
    scratch.mkdir()
    background.write_text(f"""<Jobs><ApplicationJob><Name>Background job</Name>
      <FixedDownloadUrl>{url}/file</FixedDownloadUrl><ExecutePreCommand><![CDATA[
@echo off
:wait_for_download
if exist "%KETARIN_FILE%" goto write_marker
ping -n 2 127.0.0.1 >nul
goto wait_for_download
:write_marker
echo done>background.ok
&]]></ExecutePreCommand></ApplicationJob></Jobs>""")
    result = run(["dotnet", str(dll), "download", str(background), "Background job", str(output), "--run-hooks"],
                 capture_output=True, text=True, timeout=15,
                 env={**os.environ, "TMP": str(scratch), "TEMP": str(scratch)})
    assert result.returncode == 0 and "hook started in the background" in result.stdout, result
    assert output.read_bytes() == b"artifact"
    deadline = monotonic() + 6
    while monotonic() < deadline and (not (folder / "background.ok").exists() or any(scratch.iterdir())):
        sleep(0.1)
    assert (folder / "background.ok").read_text().strip() == "done"
    assert not list(scratch.iterdir()), list(scratch.iterdir())
    completion = folder / "completion.xml"
    completion.write_text(f"""<Jobs>
    <GlobalVariables><item><key><string>completion_marker</string></key><value><UrlVariable>
        <TextualContent>workspace-global</TextualContent>
    </UrlVariable></value></item></GlobalVariables>
    <GlobalHooks><ExecuteBatchCommandType>PowerShell</ExecuteBatchCommandType><ExecuteBatchCommand><![CDATA[
    if ($null -ne $app -or $env:KETARIN_JOB_NAME) {{ throw "Completion incorrectly received a job." }}
    if ($globalvars['completion_marker'].TextualContent -ne 'workspace-global') {{ throw "Completion lost workspace globals." }}
    Write-Output 'workspace completion confirmed'
    ]]></ExecuteBatchCommand></GlobalHooks>
    <ApplicationJob><Name>Completion job</Name><FixedDownloadUrl>{url}/file</FixedDownloadUrl>
    <TargetPath>{folder / 'completion.bin'}</TargetPath></ApplicationJob></Jobs>""")
    assert "workspace completion confirmed" in cli("update-profile", completion, "--run-hooks")
    empty_batch = cli("update-profile", completion, "--category", "No matching category", "--run-hooks")
    assert empty_batch.count("workspace completion confirmed") == 1 and "Completed 0" in empty_batch
    empty_workspace = parse(completion)
    empty_workspace.getroot().remove(empty_workspace.find("ApplicationJob"))
    empty_workspace.write(completion)
    assert cli("update-profile", completion, "--run-hooks").count("workspace completion confirmed") == 1
    template = folder / "template.xml"
    template.write_text(f"""<Jobs><ApplicationJob>
    <Name>Build <placeholder name="version" variable="release" /></Name>
    <Category><placeholder name="channel" value="stable" /></Category>
    <UserNotes><placeholder name="fallback" variable="unknown" value="manual default" /></UserNotes>
    <Variables><item><key><string>release</string></key><value><UrlVariable>
    <VariableType>RegularExpression</VariableType><Url>{url}/template/<placeholder name="channel" /></Url>
    <Regex>Current release: ([0-9.]+)</Regex>
    </UrlVariable></value></item></Variables></ApplicationJob></Jobs>""")
    filled = folder / "filled.xml"
    cli("fill-template", template, filled, "channel=nightly")
    job = parse(filled).find("ApplicationJob")
    assert job.findtext("Name") == "Build 2.3"
    assert job.findtext("Category") == "nightly" and job.findtext("UserNotes") == "manual default"
    assert Origin.template_requests == ["/template/nightly"]
    cli("fill-template", template, folder / "override.xml", "version=9.0")
    assert parse(folder / "override.xml").findtext("ApplicationJob/Name") == "Build 9.0"
    assert Origin.template_requests == ["/template/nightly"]
    assert "<placeholder" in template.read_text()
    regex_template = folder / "regex-template.xml"
    regex_template.write_text("""<Jobs><ApplicationJob>
      <Name><placeholder name="version" regex="v([0-9.]+)" /></Name>
      <Category><placeholder name="channel" regex="^STABLE$" /></Category>
      <UserNotes><placeholder name="notes" regex="[" /></UserNotes>
    </ApplicationJob></Jobs>""")
    regex_filled = folder / "regex-filled.xml"
    cli("fill-template", regex_template, regex_filled, "version=build v1.2 release", "channel=stable", "notes=unchanged")
    regex_job = parse(regex_filled).find("ApplicationJob")
    assert regex_job.findtext("Name") == "v1.2"
    assert regex_job.findtext("Category") == "stable"
    assert regex_job.findtext("UserNotes") == "unchanged"
    indicator = folder / "indicator.xml"
    indicator.write_text("""<Jobs><ApplicationJob><Name>Indicator without URL</Name>
    <VariableChangeIndicator>version</VariableChangeIndicator>
    <Variables><item><key><string>version</string></key><value><UrlVariable>
    <TextualContent>first</TextualContent></UrlVariable></value></item></Variables>
    </ApplicationJob></Jobs>""")
    assert "as the baseline" in cli("update-profile", indicator)
    indicator.write_text(indicator.read_text().replace(">first<", ">second<"))
    assert "Update available" in cli("update-profile", indicator)
    assert "No change" in cli("update-profile", indicator)
    print("PASS: automatic template values, dependent fields, manual fallback and explicit override")
    print("PASS: functions, POST, max version, mixed batch, hook opt-in, CMD, PowerShell, hook context, stderr, and pre-hook failure")
    server.shutdown()
