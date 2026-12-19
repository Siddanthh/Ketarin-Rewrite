"""Check the release inventory against restored dependencies and the clean source export."""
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
for project in ("Ketarin.Desktop", "Ketarin.Cli"):
    manifest = json.loads((PUBLISH / f"{project}.deps.json").read_text(encoding="utf-8"))
    libraries = manifest["libraries"]
    assert f"{project}/{VERSION}" in libraries
    expected = set(inventory) if project == "Ketarin.Desktop" else {"Newtonsoft.Json/13.0.4"}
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
    assert binaries == assets | {"Ketarin.Desktop.exe", "Ketarin.Cli.exe"}, binaries
    print("PASS: dependency inventory, exact notices, release version and runtime assets.")

with tempfile.TemporaryDirectory(prefix="ketarin-source-audit-") as tmp:
    source = Path(tmp) / "source.zip"
    subprocess.run([sys.executable, "-S", str(ROOT / "scripts/export-source.py"), str(source)], check=True)
    with ZipFile(source) as package:
        assert package.testzip() is None
        names = set(package.namelist())
        assert required <= names, required - names
        assert {"Ketarin.sln", "Directory.Build.props", "global.json", "Ketarin.Core/Ketarin.Core.csproj",
                "Ketarin.Desktop/Ketarin.Desktop.csproj", "Ketarin.Cli/Ketarin.Cli.csproj"} <= names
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
