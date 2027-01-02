"""Run the application updater transaction on temporary Windows installations."""
from pathlib import Path
import subprocess
import sys
import tempfile

with tempfile.TemporaryDirectory() as folder:
    for rc in (89, 90):
        installed = Path(folder) / f"rc{rc}.zip"
        # ReleaseUpgradeTests checks the pinned release SHA-256 before staging anything.
        subprocess.run(["curl.exe", "--fail", "--silent", "--show-error", "--location",
                        "--proto", "=https", "--retry", "3", "--max-time", "60",
                        f"https://github.com/Siddanthh/Ketarin-Rewrite/releases/download/v1.0.0-rc.{rc}/Ketarin-Windows-x64-1.0.0-rc.{rc}.zip",
                        "--output", str(installed)], check=True)
        subprocess.run(["dotnet", "run", "--project", "tests/app-updates", "-c", "Release",
                        "--", "--verify-upgrade", str(installed), sys.argv[1]], check=True)
