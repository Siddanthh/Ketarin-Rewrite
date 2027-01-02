"""Stage matching versioned binary and source ZIPs with SHA-256 checksums."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]


def prepare(output):
    version = ET.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
    if not version or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", version):
        raise ValueError("Invalid release version.")
    if (ROOT / "CHANGELOG.md").read_text(encoding="utf-8").splitlines()[2] != f"## {version}":
        raise ValueError("Changelog does not match the release version.")
    binary = output / "Ketarin-Windows-x64.zip"
    release = output / "release"
    if release.exists():
        raise FileExistsError(f"Release directory already exists: {release}")
    with ZipFile(binary) as archive:
        if archive.testzip() is not None:
            raise ValueError("Binary ZIP is corrupt.")
        for project in ("Ketarin.Cli", "Ketarin.Desktop", "Ketarin.Updater"):
            manifest = json.loads(archive.read(f"{project}.deps.json"))
            if f"{project}/{version}" not in manifest["libraries"]:
                raise ValueError(f"Binary ZIP version does not match source: {project}")
    with tempfile.TemporaryDirectory(prefix="release-", dir=output) as temp:
        stage = Path(temp) / "release"
        stage.mkdir()
        packaged = stage / f"Ketarin-Windows-x64-{version}.zip"
        source = stage / f"Ketarin-Source-{version}.zip"
        shutil.copyfile(binary, packaged)
        subprocess.run([sys.executable, "-S", str(ROOT / "scripts/export-source.py"), str(source)], check=True)
        with ZipFile(source) as archive:
            if archive.testzip() is not None:
                raise ValueError("Source ZIP is corrupt.")
        lines = []
        for path in sorted((packaged, source)):
            with path.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            lines.append(f"{digest}  {path.name}\n")
        (stage / "SHA256SUMS.txt").write_text("".join(lines), encoding="ascii", newline="\n")
        stage.rename(release)
    print(f"Prepared release files in {release}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, default=ROOT / "artifacts")
    args = parser.parse_args()
    prepare(args.output_dir.resolve())
