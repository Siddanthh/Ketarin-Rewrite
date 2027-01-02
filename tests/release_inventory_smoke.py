"""Check the release inventory against restored dependencies and the clean source export."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
PUBLISH = Path(os.environ.get("KETARIN_TEST_PUBLISH_DIR", ROOT / "artifacts/publish"))
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
assert (ROOT / "CHANGELOG.md").read_text(encoding="utf-8").splitlines()[2] == f"## {VERSION}"

# Explicitly reviewed versions: changing a dependency requires reviewing its notices.
inventory = {
    "Newtonsoft.Json/13.0.4": {"LICENSE.md": "Newtonsoft.Json-LICENSE.md"},
    "Microsoft.Web.WebView2/1.0.4370.26": {
        "LICENSE.txt": "WebView2-LICENSE.txt", "NOTICE.txt": "WebView2-NOTICE.txt"
    },
}
required = {"LICENSE", "README.md", "CREDITS.md", "CHANGELOG.md", "SECURITY.md",
            "THIRD-PARTY-NOTICES.md", "docs/build.md"}
assets = set()
projects = ("Ketarin.Desktop", "Ketarin.Cli", "Ketarin.Updater")
for project in projects:
    manifest = json.loads((PUBLISH / f"{project}.deps.json").read_text(encoding="utf-8"))
    libraries = manifest["libraries"]
    assert f"{project}/{VERSION}" in libraries
    expected = {
        "Ketarin.Desktop": set(inventory),
        "Ketarin.Cli": {"Newtonsoft.Json/13.0.4"},
        "Ketarin.Updater": set(),  # Framework-only helper, no additional notices.
    }[project]
    actual = {key for key, value in libraries.items() if value["type"] == "package"}
    assert actual == expected, (project, actual, expected)
    for target in manifest["targets"].values():
        for value in target.values():
            assets.update(PurePosixPath(p).name for p in value.get("runtime", {}))
            assets.update(value.get("runtimeTargets", {}))
    restored = json.loads((ROOT / project / "obj/project.assets.json").read_text(encoding="utf-8"))
    for dependency in actual:
        path = restored["libraries"][dependency]["path"]
        directory = next((Path(p) / path for p in restored["packageFolders"]
                          if (Path(p) / path).is_dir()), None)
        assert directory is not None, dependency
        for original, copy in inventory[dependency].items():
            # Ignore only platform newline differences when Git checks out notices.
            assert (ROOT / "licenses" / copy).read_text(encoding="utf-8-sig") == (
                directory / original).read_text(encoding="utf-8-sig"), copy
            required.add("licenses/" + copy)

with ZipFile(PUBLISH.parent / "Ketarin-Windows-x64.zip") as package:
    names = set(package.namelist())
    assert package.testzip() is None
    assert required | assets <= names, (required | assets) - names
    for name in required:
        assert package.read(name) == (ROOT / name).read_bytes(), name
    binaries = {name for name in names if name.lower().endswith((".exe", ".dll"))}
    assert binaries == assets | {f"{project}.exe" for project in projects}, binaries
    for project in projects:
        assert {f"{project}.dll", f"{project}.deps.json", f"{project}.runtimeconfig.json"} <= names
        for suffix in (".deps.json", ".runtimeconfig.json"):
            name = project + suffix
            assert package.read(name) == (PUBLISH / name).read_bytes(), name

    # Reconstruct the exact ownership manifest independently from archived bytes.
    owned = (ROOT / "Ketarin.Core/PackageFiles.txt").read_text(encoding="utf-8").splitlines()
    assert owned == sorted(set(owned))
    assert len({name.casefold() for name in package.namelist()}) == len(package.infolist())
    files = {entry.filename for entry in package.infolist() if not entry.is_dir()}
    assert files == set(owned) | {"Ketarin.package"}, files ^ (set(owned) | {"Ketarin.package"})
    for entry in package.infolist():
        if entry.is_dir():
            assert not entry.file_size and any(name.startswith(entry.filename) for name in owned)
    lines = [f"Ketarin Windows x64 {VERSION}"]
    for name in owned:
        with package.open(name) as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        lines.append(f"{digest}  {name}")
    assert package.read("Ketarin.package") == ("\n".join(lines) + "\n").encode("ascii")
    print("PASS: dependency inventory, exact notices, release version and runtime assets.")

with tempfile.TemporaryDirectory(prefix="ketarin-source-audit-") as tmp:
    source = Path(tmp) / "source.zip"
    subprocess.run([sys.executable, "-S", str(ROOT / "scripts/export-source.py"), str(source)], check=True)
    with ZipFile(source) as package:
        assert package.testzip() is None
        names = set(package.namelist())
        assert required <= names, required - names
        assert {"Ketarin.sln", "Directory.Build.props", "global.json", "Ketarin.Core/Ketarin.Core.csproj",
                "Ketarin.Desktop/Ketarin.Desktop.csproj", "Ketarin.Cli/Ketarin.Cli.csproj",
                "Ketarin.Updater/Ketarin.Updater.csproj", "Ketarin.Updater/Program.cs",
                "Ketarin.Core/PackageFiles.txt"} <= names
        for name in names:
            path = PurePosixPath(name)
            assert not path.is_absolute() and ".." not in path.parts
            assert not set(part.lower() for part in path.parts) & {
                "bin", "obj", "database", ".packages", ".appdata", "artifacts", "__pycache__",
                "webview2", "tools", ".git"
            }, name
            assert path.suffix.lower() not in {".exe", ".dll", ".pdb", ".db", ".bak", ".nupkg", ".log", ".zip"}, name
            assert package.read(name) == (ROOT / name).read_bytes(), name
        print(f"PASS: clean source archive ({len(names)} files), complete notices and no generated binaries.")
