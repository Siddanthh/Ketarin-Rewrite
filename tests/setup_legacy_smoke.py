from contextlib import ExitStack
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from os import environ
from pathlib import Path
from shutil import copyfile
from subprocess import DEVNULL, PIPE, Popen, run
from tempfile import TemporaryDirectory
from threading import Thread
from time import monotonic, sleep
from uuid import uuid4
import xml.etree.ElementTree as ET

DLL = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
TYPE = "{http://www.w3.org/2001/XMLSchema-instance}type"


def cli(*args, expected_exit=0):
    result = run(["dotnet", DLL, *map(str, args)], capture_output=True, text=True, timeout=25)
    assert result.returncode == expected_exit, result
    return result.stdout + result.stderr


class Origin(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/late-setup":
            if not (self.server.folder / "copied.msi").is_file():
                self.send_response(404)
                self.end_headers()
                return
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b"setting\r\nfilename=late.msi\rnext")
            return
        if self.path == "/unavailable":
            self.send_response(404)
            self.end_headers()
            return
        self.server.downloads += 1
        if self.path == "/second":
            self.server.first_installed = (self.server.folder / "installed.bin").is_file()
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b"package")


with ExitStack() as cleanup:
    temp = cleanup.enter_context(TemporaryDirectory(prefix="ketarin setup ", dir=Path(__file__).resolve().parent))
    origin = cleanup.enter_context(ThreadingHTTPServer(("127.0.0.1", 0), Origin))
    origin.downloads = 0
    Thread(target=origin.serve_forever, daemon=True).start()
    cleanup.callback(origin.shutdown)
    folder = Path(temp)
    origin.folder = folder
    origin.first_installed = False
    package = folder / "sample installer.msi"
    package.write_bytes(b"fixture")
    command = folder / "setup step.cmd"
    command.write_text('@echo off\necho %~1 %KETARIN_FIXTURE% %KETARIN_SETUP_INHERITED%>batch.ok\n')
    environ["KETARIN_SETUP_INHERITED"] = "parent"
    xml = folder / "jobs.xml"

    root = ET.fromstring("""<Jobs><ApplicationJob><Name>Setup</Name>
      <SetupInstructions/></ApplicationJob></Jobs>""")
    job = root.find("ApplicationJob")
    ET.SubElement(job, "IgnoreFileInformation").text = "false"
    steps = job.find("SetupInstructions")

    def step(kind, **fields):
        entry = ET.SubElement(steps, "SetupInstruction", {TYPE: kind})
        for field, value in fields.items():
            ET.SubElement(entry, field).text = value
        return entry

    def save():
        ET.ElementTree(root).write(xml)

    msi = step("StartProcessInstruction", FileName="{file}", Parameters="/qn /norestart PROPERTY=VALUE")
    save()
    preview = cli("setup", xml, "Setup", package)
    assert f'msiexec.exe /i "{package}" /qn /norestart PROPERTY=VALUE' in preview, preview
    steps.remove(msi)
    close = step("CloseProcessInstruction", ProcessName="fixture.helper")
    save()
    assert "Close process fixture.helper (force close if needed)" in cli("setup", xml, "Setup", package)
    steps.remove(close)
    blank_copy = step("CopyFileInstruction", Source="", Target="unexpected.msi")
    save()
    assert "Copy source is empty." in cli("setup", xml, "Setup", package, expected_exit=1)
    steps.remove(blank_copy)
    step("CopyFileInstruction", Target="copied.msi")
    launch = step("StartProcessInstruction", FileName=command.name, Parameters='"two words"', WaitForExit="true")
    launch.append(ET.fromstring("""<EnvironmentVariables><item>
      <key><string>KETARIN_FIXTURE</string></key><value><string>inherited</string></value>
    </item><item>
      <key><string>KETARIN_SETUP_INHERITED</string></key><value><string /></value>
    </item></EnvironmentVariables>"""))
    variables = ET.SubElement(job, "Variables")
    variables.append(ET.fromstring(f"""<item><key><string>latefile</string></key><value><UrlVariable>
      <VariableType>RegularExpression</VariableType>
      <Url>http://127.0.0.1:{origin.server_port}/late-setup</Url>
      <Regex>setting\nfilename=([a-z.]+)\nnext</Regex>
    </UrlVariable></value></item>"""))
    step("CopyFileInstruction", Source="{file}", Target="{latefile}")
    step("CustomSetupInstruction", Type="PowerShell", Code="""
if ($app.Name -ne 'Setup') { throw 'Unexpected setup context' }
if ($app.Enabled -isnot [bool] -or !$app.Enabled -or $app.IgnoreFileInformation -isnot [bool] -or $app.IgnoreFileInformation) {
    throw 'Unexpected job flags'
}
if ($app.LastFileSize -isnot [long] -or $app.NumberOfRevisions -isnot [int] -or $app.DownloadSourceType -ne 'FixedUrl') {
    throw 'Unexpected property types or defaults'
}
if ((Get-Content -LiteralPath 'batch.ok').Trim() -ne 'two words inherited parent') { throw 'Batch file failed' }
Set-Content -LiteralPath 'setup.ok' -Value $app.Name
""")
    save()
    executed = cli("setup", xml, "Setup", package, "--execute")
    assert (folder / "copied.msi").read_bytes() == b"fixture"
    assert (folder / "late.msi").read_bytes() == b"fixture"
    assert (folder / "setup.ok").exists(), executed
    assert (folder / "setup.ok").read_text().strip() == "Setup"

    # A unique bare executable must resolve through PATH, while a child uses the package directory.
    steps.clear()
    helper = f"ketarin-fixture-{uuid4().hex}"
    path_dir = folder / "path-bin"
    path_dir.mkdir()
    executable = path_dir / (helper + ".exe")
    copyfile(Path(environ["SystemRoot"]) / "System32/cmd.exe", executable)
    (folder / executable.name).write_bytes(b"must not be chosen by PATH lookup")
    environ["PATH"] = str(path_dir) + ";" + environ["PATH"]
    environ["KETARIN_SETUP_ARGS"] = "from-environment"
    environ["KETARIN_SETUP_EXE"] = str(executable)
    variables.append(ET.fromstring(f"""<item><key><string>helper</string></key><value><UrlVariable>
      <VariableType>Textual</VariableType><TextualContent>{helper}</TextualContent>
    </UrlVariable></value></item>"""))
    step("StartProcessInstruction", FileName="{helper}.exe",
         Parameters="/d /c cd > working-directory.txt & echo {appname} %KETARIN_SETUP_ARGS%> expanded.txt")
    step("StartProcessInstruction", FileName="%KETARIN_SETUP_EXE%", Parameters="/d /c echo ok> environment-program.txt")
    save()
    cli("setup", xml, "Setup", package, "--execute")
    assert (folder / "working-directory.txt").read_text().strip().casefold() == str(folder).casefold()
    assert (folder / "expanded.txt").read_text().strip() == "Setup from-environment"
    assert (folder / "environment-program.txt").read_text().strip() == "ok"

    # The following step must run while the no-wait child is still waiting for its marker.
    steps.clear()
    wait_script = folder / "wait-for-next.cmd"
    wait_script.write_text('@echo off\n'
                           'powershell.exe -NoProfile -Command "$limit = (Get-Date).AddSeconds(8); '
                           'while (!(Test-Path next-step.bin) -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 50 }; '
                           'if (Test-Path next-step.bin) { Set-Content -LiteralPath child-observed.txt -Value ok }"\n')
    step("StartProcessInstruction", FileName=wait_script.name, WaitForExit="false")
    step("CopyFileInstruction", Target="next-step.bin")
    save()
    cli("setup", xml, "Setup", package, "--execute")
    until = monotonic() + 10
    while not (folder / "child-observed.txt").exists() and monotonic() < until:
        sleep(0.05)
    assert (folder / "child-observed.txt").read_text().strip() == "ok"

    steps.clear()
    step("StartProcessInstruction", FileName=str(executable), Parameters="/d /c exit /b 37")
    step("CopyFileInstruction", Target="must-not-run.bin")
    save()
    result = cli("setup", xml, "Setup", package, "--execute", expected_exit=1)
    assert "Process exited with code 37" in result and not (folder / "must-not-run.bin").exists()

    steps.clear()
    step("CloseProcessInstruction", ProcessName="{helper}.exe")
    step("CloseProcessInstruction", ProcessName=helper + "-absent")
    for shell in ("Batch", "PowerShell", "CS"):
        step("CustomSetupInstruction", Type=shell, Code="")
        step("CustomSetupInstruction", Type=shell, Code=" \t ")
    step("CopyFileInstruction", Target="after-noops.bin")
    save()
    with Popen([executable, "/d", "/c", "pause"], stdin=PIPE, stdout=DEVNULL, stderr=DEVNULL, cwd=folder) as child:
        try:
            assert child.poll() is None
            cli("setup", xml, "Setup", package, "--execute")
            child.wait(timeout=3)
        finally:
            if child.poll() is None:
                child.terminate()
    assert (folder / "after-noops.bin").read_bytes() == b"fixture"
    print("PASS: process PATH lookup, working directory, expansion, no-wait, failure, close-by-name and empty setup.")

    steps.clear()

    base = f"http://127.0.0.1:{origin.server_port}"
    ET.SubElement(job, "SourceType").text = "FixedUrl"
    download = ET.SubElement(job, "FixedDownloadUrl")
    download.text = f"{base}/package"
    ET.SubElement(job, "ExecutePreCommandType").text = "PowerShell"
    command = ET.SubElement(job, "ExecutePreCommand")
    command.text = 'Write-Output "fixture"; 2'
    save()
    output = folder / "package.bin"
    assert "skipped the transfer" in cli("download", xml, "Setup", output, "--run-hooks")
    assert not output.exists()
    command.text = 'exit 2'
    save()
    assert "skipped the transfer" in cli("download", xml, "Setup", output, "--run-hooks")
    assert not output.exists()

    hooks = ET.SubElement(root, "GlobalHooks")
    ET.SubElement(hooks, "ExecutePreCommandType").text = "PowerShell"
    global_pre = ET.SubElement(hooks, "ExecutePreCommand")
    global_pre.text = "exit 3"
    command.text = 'Write-Output "job hook ran"; exit 2'
    save()
    result = cli("download", xml, "Setup", output, "--run-hooks")
    assert "job hook ran" in result and "skipped the transfer" in result and not output.exists(), result

    job.remove(command)
    download.text = f"{base}/unavailable"
    ET.SubElement(job, "TargetPath").text = str(output)
    ET.SubElement(hooks, "ExecuteFailureCommandType").text = "PowerShell"
    ET.SubElement(hooks, "ExecuteFailureCommand").text = """
if (-not $apperror -or $apperror.ApplicationJob.Name -ne 'Setup') { throw 'Missing failure context' }
if ($apperror.RequestedUrl -notlike 'http://127.0.0.1:*/unavailable' -or !$apperror.Message.EndsWith('(' + $apperror.RequestedUrl + ')')) {
    throw 'Missing requested URL in the failure context'
}
Write-Output ('fixture reported ' + $apperror.Error.Message)
"""
    save()
    failed = cli("update-profile", xml, "--run-hooks", expected_exit=1)
    assert "fixture reported" in failed and "404" in failed, failed
    check_only = ET.SubElement(job, "CheckForUpdatesOnly")
    check_only.text = "true"
    save()
    failed_check = cli("update-profile", xml, "--run-hooks", expected_exit=1)
    assert "fixture reported" in failed_check and "Failure hook failed" not in failed_check, failed_check
    job.remove(check_only)

    failure_hook = hooks.find("ExecuteFailureCommand")
    failure_type = hooks.find("ExecuteFailureCommandType")
    for shell, command in (("PowerShell", "1"), ("PowerShell", "exit 1"), ("Batch", "exit /b 1")):
        failure_type.text = shell
        failure_hook.text = command
        save()
        suppressed = cli("update-profile", xml, "--run-hooks", expected_exit=1)
        assert "Failed:" in suppressed and "404" in suppressed, suppressed
        assert "suppressed the error list entry" in suppressed and "Failure hook failed" not in suppressed, suppressed
    for shell, command in (("PowerShell", "2"), ("PowerShell", "exit 254"), ("Batch", "exit /b 2")):
        failure_type.text = shell
        failure_hook.text = command
        save()
        original_error = cli("update-profile", xml, "--run-hooks", expected_exit=1)
        assert "Failed:" in original_error and "404" in original_error, original_error
        assert "suppressed the error list entry" not in original_error and "Failure hook failed" not in original_error, original_error
    failure_type.text = "PowerShell"
    failure_hook.text = "Write-Error 'fixture hook error'; 1"
    save()
    broken = cli("update-profile", xml, "--run-hooks", expected_exit=1)
    assert "fixture hook error" in broken and "Failure hook failed" in broken, broken
    assert "suppressed the error list entry" not in broken, broken

    root.remove(hooks)
    download.text = f"{base}/package"
    ET.SubElement(job, "CheckForUpdatesOnly").text = "true"
    steps.clear()
    step("CopyFileInstruction", Source="{file}", Target="installed.bin")
    save()
    cli("update-profile", xml)
    assert not output.exists(), "Ordinary updates must respect CheckForUpdatesOnly"
    second = ET.fromstring(ET.tostring(job))
    second.find("Name").text = "Second"
    second.find("FixedDownloadUrl").text = f"{base}/second"
    second.find("TargetPath").text = str(folder / "second.bin")
    second.find("./SetupInstructions/SetupInstruction/Target").text = "second-installed.bin"
    ET.SubElement(second, "Enabled").text = "false"
    root.append(second)
    save()
    cli("save-install-list", xml, "Fixture", "Setup", "Second")
    cli("setup-list", xml, "Fixture", "--execute", "--update-first")
    assert output.read_bytes() == (folder / "installed.bin").read_bytes() == b"package"
    assert (folder / "second-installed.bin").read_bytes() == b"package"
    assert origin.first_installed, "First job's setup must finish before the second package transfer"

    print("PASS: MSI preview, batch quoting and environment, typed PowerShell context, hook exit and failure handling, and updating check-only jobs for setup.")

