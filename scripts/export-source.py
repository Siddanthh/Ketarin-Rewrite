"""Export a clean, allowlisted source ZIP without build artifacts or user state."""
import argparse
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
EXCLUDE = {"bin", "obj", "__pycache__"}
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("destination", type=Path)
args = parser.parse_args()
files = [ROOT / name for name in (".gitignore", ".gitattributes", "Ketarin.sln", "NuGet.Config", "README.md", "LICENSE", "THIRD-PARTY-NOTICES.md", "Directory.Build.props", "global.json", "CREDITS.md", "CHANGELOG.md", "CONTRIBUTING.md", "SECURITY.md")]
def include(folder, extensions):
    for path in folder.rglob("*"):
        if path.is_file() and path.suffix.lower() in extensions and not EXCLUDE.intersection(path.relative_to(folder).parts):
            files.append(path)
files.append(ROOT / "Ketarin.Core/PackageFiles.txt")
for project in ("Ketarin.Core", "Ketarin.Cli", "Ketarin.Desktop", "Ketarin.Updater"):
    include(ROOT / project, {".cs", ".csproj", ".xaml", ".svg", ".ico"})
for test in ("app-updates", "browser-core", "desktop-backup", "regex-suggestion", "transfer-core"):
    include(ROOT / "tests" / test, {".cs", ".csproj"})
files.extend((ROOT / "tests").glob("*_smoke.py"))
include(ROOT / "scripts", {".ps1", ".py"})
include(ROOT / "docs", {".md", ".png"})
include(ROOT / "licenses", {".md", ".txt"})
include(ROOT / ".github", {".yml", ".yaml", ".md"})
with ZipFile(args.destination, "x", ZIP_DEFLATED, compresslevel=9) as archive:
    for path in sorted(set(files)):
        archive.write(path, path.relative_to(ROOT).as_posix())
print(f"Exported {len(set(files))} source files to {args.destination}")

