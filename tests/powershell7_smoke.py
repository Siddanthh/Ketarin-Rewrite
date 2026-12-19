"""Verify both script engines using isolated global settings and the same job format."""
import json
import os
import shutil
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
standard = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "PowerShell/7/pwsh.exe"
have_ps7 = standard.is_file() or bool(shutil.which("pwsh"))
namespace = "http://www.w3.org/2001/XMLSchema-instance"

with TemporaryDirectory(prefix="ketarin-ps-runtime-") as temp:
    folder = Path(temp)
    prefs = folder / "preferences.json"
    profile = folder / "profile.xml"
    package = folder / "package.bin"
    package.write_bytes(b"disposable")
    env = os.environ | {"KETARIN_UI_PREFERENCES": str(prefs),
                        "KETARIN_SHARED_VARIABLES": str(folder / "globals.xml")}
    for enabled, major in [(False, 5), (True, 7)]:
        if enabled and not have_ps7:
            print("SKIP PowerShell 7: an installed pwsh.exe is required")
            continue
        prefs.write_text(json.dumps({"UsePowerShell7": enabled}), encoding="utf-8")
        root = ET.fromstring("""<Jobs><ApplicationJob Guid="b4be9285-22b8-4ed7-8b60-23ed1090c899">
          <Name>PowerShell test</Name>
          <Variables><item><key><string>version</string></key><value><UrlVariable>
            <VariableType>Textual</VariableType><TextualContent>1.2.3</TextualContent>
          </UrlVariable></value></item></Variables>
          <SetupInstructions/></ApplicationJob></Jobs>""")
        job = root.find("ApplicationJob")
        ET.SubElement(job, "PreviousLocation").text = str(package)
        step = ET.SubElement(job.find("SetupInstructions"), "SetupInstruction",
                             {f"{{{namespace}}}type": "CustomSetupInstruction"})
        ET.SubElement(step, "Type").text = "PowerShell"
        ET.SubElement(step, "Code").text = f"""
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne {major}) {{ throw 'Incorrect PowerShell runtime' }}
if ($app -isnot [Ketarin.ApplicationJob] -or $app.Name -cne 'PowerShell test') {{ throw 'Job object unavailable' }}
if ($app.Variables.ReplaceAllInString(('{{' + 'version}}')) -cne '1.2.3') {{ throw 'Variable expansion failed' }}
$app.UserNotes = 'runtime-' + $PSVersionTable.PSVersion.Major
$app.Save()
Write-Output ('runtime-marker-' + $PSVersionTable.PSVersion.Major)
"""
        ET.ElementTree(root).write(profile)
        result = subprocess.run(["dotnet", str(dll), "setup", str(profile), "PowerShell test", str(package), "--execute"],
                                capture_output=True, text=True, errors="replace", timeout=60, env=env)
        assert result.returncode == 0, result
        assert f"runtime-marker-{major}" in result.stdout, result
        assert ET.parse(profile).findtext(".//UserNotes") == f"runtime-{major}"
        hooks = ET.SubElement(root, "GlobalHooks")
        ET.SubElement(hooks, "ExecuteBatchCommandType").text = "PowerShell"
        ET.SubElement(hooks, "ExecuteBatchCommand").text = f"""
if ($PSVersionTable.PSVersion.Major -ne {major}) {{ throw 'Incorrect global hook runtime' }}
Write-Output ('global-runtime-' + $PSVersionTable.PSVersion.Major)
"""
        root.remove(job)
        ET.ElementTree(root).write(profile)
        result = subprocess.run(["dotnet", str(dll), "update-profile", str(profile), "--run-hooks"],
                                capture_output=True, text=True, errors="replace", timeout=60, env=env)
        assert result.returncode == 0 and f"global-runtime-{major}" in result.stdout, result
        print(f"PASS: PowerShell {major} setup and global hook, object API and saved changes")
