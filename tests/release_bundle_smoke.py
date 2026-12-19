"""Verify the release bundle names, SHA-256 manifest and overwrite protection."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
PUBLISH = Path(os.environ.get("KETARIN_TEST_PUBLISH_DIR", ROOT / "artifacts/publish"))
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
NAMES = {f"Ketarin-Windows-x64-{VERSION}.zip", f"Ketarin-Source-{VERSION}.zip"}

with tempfile.TemporaryDirectory(prefix="ketarin-release-") as tmp:
    output = Path(tmp)
    canonical = output / "Ketarin-Windows-x64.zip"
    shutil.copyfile(PUBLISH.parent / canonical.name, canonical)
    command = [sys.executable, "-S", str(ROOT / "scripts/prepare-release.py"), "--output-dir", str(output)]
    subprocess.run(command, check=True)
    release = output / "release"
    assert {p.name for p in release.iterdir()} == NAMES | {"SHA256SUMS.txt"}
    manifest = (release / "SHA256SUMS.txt").read_text(encoding="ascii")
    entries = dict(line.split("  ")[::-1] for line in manifest.splitlines())
    assert set(entries) == NAMES and len(manifest.splitlines()) == 2
    for name, digest in entries.items():
        with (release / name).open("rb") as stream:
            assert hashlib.file_digest(stream, "sha256").hexdigest() == digest
        with ZipFile(release / name) as archive:
            assert archive.testzip() is None
    assert (release / f"Ketarin-Windows-x64-{VERSION}.zip").read_bytes() == canonical.read_bytes()
    assert subprocess.run(command, capture_output=True).returncode != 0
    assert (release / "SHA256SUMS.txt").read_text(encoding="ascii") == manifest

    # Stale or mismatched builds must never receive a new release label.
    stale = output / "stale"
    stale.mkdir()
    with ZipFile(stale / canonical.name, "w") as archive:
        archive.writestr("Ketarin.Cli.deps.json", '{"libraries":{"Ketarin.Cli/0.0.0":{}}}')
    assert subprocess.run(command[:-1] + [str(stale)], capture_output=True).returncode != 0
    assert not (stale / "release").exists()
print("PASS: versioned release bundle, exact SHA-256, no overwrite or mislabeled ZIP.")
