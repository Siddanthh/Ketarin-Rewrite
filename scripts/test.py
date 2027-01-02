"""Run release-build smoke tests in isolated per-test environments."""
import argparse
import os
from pathlib import Path
import subprocess
import sqlite3
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--publish-dir", type=Path, default=ROOT / "artifacts/publish")
parser.add_argument("--only", nargs="+", help="Run tests whose names contain any of these strings")
parser.add_argument("--include-desktop", action="store_true")
parser.add_argument("--include-ftps", action="store_true")
parser.add_argument("--temp-dir", type=Path, default=ROOT / "artifacts/test-temp", help="Writable parent for isolated fixtures")
parser.add_argument("--no-restore", action="store_true", help="Use already-restored C# test projects")
parser.add_argument("--timeout", type=int, default=480, help="Per-test timeout in seconds")
parser.add_argument("--log-dir", type=Path, default=ROOT / "artifacts/test-logs")
args = parser.parse_args()
if args.timeout <= 0:
    parser.error("--timeout must be positive")
log_dir = args.log_dir.resolve()
log_dir.mkdir(parents=True, exist_ok=True)
cases = []
for project in ("app-updates", "browser-core", "transfer-core", "regex-suggestion"):
    csproj = next((ROOT / "tests" / project).glob("*.csproj"))
    cases.append((project, ["dotnet", "run", "--project", str(csproj), "-c", "Release"] + (["--no-restore"] if args.no_restore else []), {}))
# Compare both supported installed releases with the exact ZIP built by Windows CI.
if (os.environ.get("GITHUB_ACTIONS") == "true" and sys.platform == "win32"
        and "<Version>1.0.0-rc.91</Version>" in (ROOT / "Directory.Build.props").read_text()):
    candidate = args.publish_dir.resolve().parent / "Ketarin-Windows-x64.zip"
    cases.append(("rc89-rc90-upgrade", [sys.executable, str(ROOT / "tests/verify_rc89_upgrade.py"), str(candidate)], {}))
transfer = next(command for name, command, _ in cases if name == "transfer-core")
cases.append(("shared-merge", transfer + ["--", "--shared-merge"], {}))
cases.append(("transfer-rollback", transfer, {"KETARIN_TEST_ROLLBACK": "1"}))
cases.append(("transfer-legacy-cleanup", transfer, {}))
for script in sorted((ROOT / "tests").glob("*_smoke.py")):
    if script.stem == "ftps_smoke" and not args.include_ftps:
        continue
    cases.append((script.stem, [sys.executable, "-S", str(script)], {}))
if args.include_desktop:
    csproj = next((ROOT / "tests/desktop-backup").glob("*.csproj"))
    command = ["dotnet", "run", "--project", str(csproj), "-c", "Release"] + (["--no-restore"] if args.no_restore else [])
    for fixture in ("UI_AUDIT", "FIND_PARITY", "FIND_REPLACE", "EDIT_SCROLL", "AUDIT_ORDER", "VARIABLE_REQUEST", "INSTALL_LOG", "DEPENDENCIES", "SETUP_EDITOR", "DIALOG_SIZES", "SETTINGS_SCRIPTS", "SNIPPET_PARITY", "SCRIPT_LABELS", "SHORTCUT", "SILENT_ARGUMENTS", "PERFORMANCE", "CHECKPOINTS", "SOAK", "LARGE_PROFILE", "JOB_TYPING", "GITHUB_SOURCES", "PROFILE_IMPORT", "PROFILE_NAVIGATION", "PROFILE_CACHE", "PRIORITIZATION", "RC38", "SETTINGS_INHERITANCE", "SETTINGS_RC51"):
        cases.append(("desktop-" + fixture.lower(), command, {"KETARIN_TEST_" + fixture: "1"}))
if args.only:
    cases = [case for case in cases if any(x.lower() in case[0].lower() for x in args.only)]
if not cases:
    parser.error("No matching tests.")
temp_parent = args.temp_dir.resolve()
temp_parent.mkdir(parents=True, exist_ok=True)
failures = []
for name, command, extra in cases:
    with tempfile.TemporaryDirectory(prefix="ketarin-test-", dir=temp_parent, ignore_cleanup_errors=True) as tmp:
        temp = Path(tmp)
        env = {k: v for k, v in os.environ.items() if not k.startswith("KETARIN_TEST_")}
        if "KETARIN_TEST_OPENSSL" in os.environ:
            env["KETARIN_TEST_OPENSSL"] = os.environ["KETARIN_TEST_OPENSSL"]
        env.update(KETARIN_SHARED_VARIABLES=str(temp / "globals.xml"),
                   KETARIN_UI_PREFERENCES=str(temp / "desktop.json"),
                   KETARIN_TEST_PUBLISH_DIR=str(args.publish_dir.resolve()),
                   TEMP=tmp, TMP=tmp,
                   DOTNET_CLI_TELEMETRY_OPTOUT="1",
                   **extra)
        if name == "transfer-legacy-cleanup":
            fixture = temp / "legacy.db"
            with sqlite3.connect(fixture) as db:
                db.executescript("CREATE TABLE jobs (id INTEGER); CREATE TABLE variables (id INTEGER);")
            db.close()
            env["KETARIN_TEST_LEGACY_CLEANUP_DB"] = str(fixture)
        print(f"RUN  {name}", flush=True)
        with (log_dir / (name + ".log")).open("wb") as log:
            try:
                result = subprocess.run(command, env=env, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, timeout=args.timeout)
                passed = result.returncode == 0
            except (subprocess.TimeoutExpired, OSError) as error:
                log.write(str(error).encode("utf-8"))
                passed = False
    if temp.exists():
        # Windows may retain a fixture handle after a child failed or timed out.
        # Do not abort the remaining suite or silently count this as a clean pass.
        passed = False
        with (log_dir / (name + ".log")).open("ab") as log:
            log.write(f"\nTemporary fixture could not be fully removed: {temp}\n".encode("utf-8"))
    print(f"{'PASS' if passed else 'FAIL'} {name}", flush=True)
    if passed and name in ("desktop-large_profile", "desktop-profile_cache", "desktop-soak"):
        metrics = (log_dir / (name + ".log")).read_text(encoding="utf-8", errors="replace")
        for line in metrics.splitlines():
            if line.startswith(("Profile open (", "Profile reopen (", "Large profile load and layout", "Filter and restore:", "Two sorts:",
                                "Resolve ", "Managed heap", "Completed 240 scheduled batches", "10000 status changes:", "20000 status changes:")):
                print(line, flush=True)
    if not passed:
        failures.append(name)
        print(f"--- {name}: failure log (last 8000 characters) ---", flush=True)
        details = (log_dir / (name + ".log")).read_text(encoding="utf-8", errors="replace")
        for line in details[-8000:].splitlines():
            print("  " + line, flush=True)
print(f"{len(cases) - len(failures)}/{len(cases)} passed", flush=True)
if failures:
    print("Failed: " + ", ".join(failures))
sys.exit(bool(failures))
