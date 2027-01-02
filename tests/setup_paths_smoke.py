"""Start Process must use the selected package's folder for explicit relative paths."""
from os import environ, name
from pathlib import Path
from shutil import copyfile
from subprocess import run
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with TemporaryDirectory(prefix="setup path ") as temp:
    root = Path(temp)
    old = root / "retained ü"
    tools = old / "工具 folder"
    tools.mkdir(parents=True)
    package = old / "older package.bin"
    package.write_bytes(b"old")
    latest = root / "latest.bin"
    latest.write_bytes(b"new")
    program = tools / "setup tool.exe"
    if name == "nt":
        copyfile(Path(environ["SystemRoot"]) / "System32/cmd.exe", program)
        arguments = '/d /c type "{file}" > "installed-{version}.bin"'
    else:
        copyfile("/bin/sh", program)
        program.chmod(0o700)
        arguments = '-c "cat \\"{file}\\" > installed-{version}.bin"'

    doc = ET.fromstring("""<Jobs xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <ApplicationJob><Name>Fixture</Name><DownloadedVersion>2</DownloadedVersion>
      <SetupInstructions><SetupInstruction xsi:type="StartProcessInstruction">
      <FileName/><Parameters/></SetupInstruction></SetupInstructions></ApplicationJob></Jobs>""")
    job = doc.find("ApplicationJob")
    ET.SubElement(job, "PreviousLocation").text = str(latest)
    history = ET.SubElement(job, "DownloadedVersions")
    ET.SubElement(history, "File", path=str(package), version="1")
    ET.SubElement(history, "File", path=str(latest), version="2")
    step = job.find("SetupInstructions/SetupInstruction")
    step.find("Parameters").text = arguments
    xml = root / "profile.xml"
    def setup(file, arguments, path, *options):
        step.find("FileName").text = file
        step.find("Parameters").text = arguments
        ET.ElementTree(doc).write(xml)
        result = run(["dotnet", dll, "setup", xml, "Fixture", path, *options],
                     cwd=root, timeout=20, capture_output=True, encoding="utf-8", errors="replace")
        assert result.returncode == 0, result
        return result.stdout

    # Preview only. The sample MSI is inert.
    msi = root / "quoted installer.msi"
    msi.write_bytes(b"preview")
    preview = setup('"{file}"', "/quiet", msi)
    assert 'msiexec.exe /i "' in preview and 'quoted installer.msi" /quiet' in preview, preview
    setup(str(program.relative_to(old)), arguments, package, "--execute")
    assert (old / "installed-1.bin").read_bytes() == b"old"
    assert ET.parse(xml).findtext("ApplicationJob/PreviousLocation") == str(latest)

    # Legacy XML serializers accept both numeric and textual booleans.
    wait = ET.SubElement(step, "WaitForExit")
    for value, expected in (("0", "do not wait"), (" 0 ", "do not wait"), ("1", "wait"),
                            ("False", "do not wait"), ("true", "wait"), ("invalid", "wait")):
        wait.text = value
        preview = setup(str(program.relative_to(old)), "", package)
        assert f"({expected})" in preview, (value, preview)
