"""Extract the release ZIP into a fresh writable path and smoke-test its public executables."""
import json
import os
from pathlib import Path
import sqlite3
from contextlib import closing
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
publish = Path(os.environ.get("KETARIN_TEST_PUBLISH_DIR", ROOT / "artifacts/publish"))
archive = publish.parent / "Ketarin-Windows-x64.zip"
with tempfile.TemporaryDirectory(prefix="ketarin-clean-") as scratch:
    folder = Path(scratch)
    install = folder / "Fresh Ketarin"
    install.mkdir()
    with ZipFile(archive) as package:
        assert package.testzip() is None
        for item in package.namelist():
            path = Path(item)
            assert not path.is_absolute() and ".." not in path.parts
            assert not any(part.casefold() in ("database", "webview2", "tools") for part in path.parts)
            assert path.suffix.casefold() not in (".db", ".bak")
        package.extractall(install)
    preferences = folder / "preferences.json"
    globals_file = folder / "globals.xml"
    env = os.environ | {"KETARIN_UI_PREFERENCES": str(preferences), "KETARIN_SHARED_VARIABLES": str(globals_file)}
    def run(exe, *args, code=0):
        result = subprocess.run([str(install / exe), *map(str, args)], env=env, cwd=folder,
                                capture_output=True, text=True, timeout=25)
        assert result.returncode == code, result
        return result.stdout
    legacy = folder / "Old database.db"
    with closing(sqlite3.connect(legacy)) as db:
        db.executescript("""
          CREATE TABLE jobs (JobGuid TEXT, ApplicationName TEXT, FixedDownloadUrl TEXT, IsEnabled INTEGER);
          CREATE TABLE variables (JobGuid TEXT, VariableName TEXT, VariableType INTEGER, TextualContent TEXT);
          INSERT INTO jobs VALUES('9a7089ef-b9cb-424f-8689-17440798b2cc','Offline fixture','https://example.invalid/archive.zip',0);
          INSERT INTO variables VALUES('9a7089ef-b9cb-424f-8689-17440798b2cc','version',2,'1.2.3');
        """)
        db.commit()
    original = legacy.read_bytes()
    db_folder = install / "Database"
    db_folder.mkdir()
    profile = db_folder / "jobs.db"
    output = folder / "export.xml"
    assert "Migrated 1 job(s)" in run("Ketarin.Cli.exe", "import-legacy", legacy, profile)
    run("Ketarin.Desktop.exe", f"/database={profile}", "-export", output)
    job = ET.parse(output).find("ApplicationJob")
    assert job.findtext("Name") == "Offline fixture"
    assert job.findtext("Variables/item/value/UrlVariable/TextualContent") == "1.2.3"
    assert legacy.read_bytes() == original
    current = profile.read_bytes()
    run("Ketarin.Cli.exe", "import-legacy", legacy, profile, code=1)
    assert profile.read_bytes() == current
    run("Ketarin.Cli.exe", "import-legacy", legacy, legacy, code=1)
    run("Ketarin.Cli.exe", "convert", profile, output, code=1)
    run("Ketarin.Cli.exe", "import-legacy", legacy, folder / "bad.ext", code=1)
    assert not (folder / "bad.ext").exists()
    assert legacy.read_bytes() == original

    if os.environ.get("KETARIN_CLEAN_GUI") == "1":
        # Launch only our extracted copy, against a disabled local fixture.
        # Use a fresh preferences file and a startup database next to the EXE;
        # never let the test fall back to the user's profiles.
        import ctypes
        from ctypes import wintypes
        user = ctypes.WinDLL("user32", use_last_error=True)
        callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        user.GetWindowThreadProcessId.argtypes = (wintypes.HWND, ctypes.POINTER(wintypes.DWORD))
        user.GetWindowTextW.argtypes = (wintypes.HWND, wintypes.LPWSTR, ctypes.c_int)
        user.PostMessageW.argtypes = (wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)
        user.EnumWindows.argtypes = (callback_type, wintypes.LPARAM)
        for iteration in range(2):
            startup = subprocess.STARTUPINFO()
            startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = subprocess.SW_HIDE
            process = subprocess.Popen([str(install / "Ketarin.Desktop.exe")], env=env, cwd=folder, startupinfo=startup)
            try:
                def window():
                    windows = []
                    @callback_type
                    def visit(hwnd, _):
                        pid = wintypes.DWORD()
                        user.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
                        if pid.value == process.pid:
                            title = ctypes.create_unicode_buffer(256)
                            user.GetWindowTextW(hwnd, title, len(title))
                            if title.value == "Ketarin":
                                windows.append(hwnd)
                        return True
                    user.EnumWindows(visit, 0)
                    return next(iter(windows), None)
                deadline = time.monotonic() + 20
                hwnd = None
                while time.monotonic() < deadline and process.poll() is None:
                    hwnd = window()
                    if hwnd:
                        break
                    time.sleep(0.1)
                assert hwnd, "Packaged desktop window did not initialize."
                assert user.PostMessageW(hwnd, 0x0010, 0, 0), "Could not close the fixture window."
                assert process.wait(timeout=20) == 0
                saved = json.loads(preferences.read_text(encoding="utf-8"))
                assert str(profile) in saved["Profiles"]
                assert profile.read_bytes() == current
            finally:
                if process.poll() is None:
                    process.kill()
                    process.wait(timeout=10)
        print("PASS: fresh packaged desktop starts, closes and restores the migrated profile on relaunch.")
    print("PASS: release ZIP extraction, isolated migration, both packaged executables and refusal to overwrite existing database.")
