from collections import Counter
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
from xml.etree.ElementTree import Element, SubElement, ElementTree, parse

requests = Counter()
probes = Counter()

class Handler(BaseHTTPRequestHandler):
    def do_HEAD(self):
        probes[self.path] += 1
        self.send_response(200)
        self.send_header("ETag", '"v1"')
        self.send_header("Content-Length", "10")
        self.end_headers()

    def do_GET(self):
        requests[self.path] += 1
        if self.headers.get("If-None-Match") == '"v1"':
            self.send_response(304)
            self.end_headers()
            return

        self.send_response(200)
        self.send_header("ETag", '"v1"')
        self.end_headers()
        self.wfile.write(b"downloaded")

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    directory = Path(scratch)
    backup = directory / "jobs.xml"
    root = Element("Jobs")
    (directory / "existing.exe").write_bytes(b"unrelated")

    def job(name, url, **fields):
        node = SubElement(root, "ApplicationJob")
        values = dict(Name=name, SourceType="FixedUrl", Category="Smoke",
                      FixedDownloadUrl=f"http://127.0.0.1:{server.server_port}{url}")
        for key, value in (values | fields).items():
            SubElement(node, key).text = value

    job("Good", "/good.exe")
    job("Conflict one", "/first/Collision.exe")
    job("Conflict two", "/second/collision.exe")
    job("Existing", "/existing.exe")
    job("Disabled", "/disabled.exe", Enabled="false")
    job("Check-only", "/check.exe", CheckForUpdatesOnly="true")
    job("Reserved", "/AUX.txt")
    job("Traversal", "/..%2Fescape.exe")
    job("Other category", "/other.exe", Category="Other")
    ElementTree(root).write(backup)

    args = ["dotnet", str(dll), "download-all", str(backup), str(directory), "--category", "smoke"]
    for expected in ("Downloaded to", "HTTP 304"):
        result = run(args, capture_output=True, text=True, timeout=20)
        assert result.returncode == 1, result
        assert expected in result.stdout, result.stdout
        assert "Completed 1, failed 5, skipped 2." in result.stdout, result.stdout
        assert result.stdout.count("Output path conflicts") == 2
        assert "could not be verified as belonging" in result.stdout
        assert (directory / "existing.exe").read_bytes() == b"unrelated"
        assert (directory / "good.exe").read_bytes() == b"downloaded"

    assert requests == {"/good.exe": 2}
    disabled = next(entry for entry in root if entry.findtext("Name") == "Disabled")
    single = Element("Jobs")
    disabled.set("Guid", "26117641-f8bf-4fd1-8a44-c4b0b2d4b977")
    single.append(disabled)
    SubElement(disabled, "TargetPath").text = str(directory / "disabled.exe")
    ElementTree(single).write(backup)
    silent = ["dotnet", str(dll), f"/database={backup}", "/silent"]
    skipped = run(silent, capture_output=True, text=True, timeout=20)
    assert skipped.returncode == 0 and "Skipped (disabled)" in skipped.stdout, skipped
    assert not (directory / "disabled.exe").exists()
    requested = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert requested.returncode == 0 and "Downloaded update" in requested.stdout, requested
    assert (directory / "disabled.exe").read_bytes() == b"downloaded"
    repeated = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert repeated.returncode == 0 and "HTTP 304" in repeated.stdout, repeated
    assert requests["/disabled.exe"] == 2 and probes["/disabled.exe"] == 0, (requests, probes)
    assert (directory / "disabled.exe").read_bytes() == b"downloaded"

    # A local edit (even with the same file length) is damage, not a loss of
    # ownership. Check should detect it and Update should repair the bytes.
    edited_path = directory / "disabled.exe"
    edited_path.write_bytes(b"LOCAL EDIT")
    checked = run(["dotnet", str(dll), "check", str(backup), "Disabled"], capture_output=True, text=True, timeout=20)
    assert checked.returncode == 0 and "Update available" in checked.stdout, checked
    repaired = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert repaired.returncode == 0 and "modified locally" in repaired.stdout, repaired
    assert edited_path.read_bytes() == b"downloaded"
    assert requests["/disabled.exe"] == 3
    # Opting out of saved integrity comparisons keeps an unchanged remote file
    # even after a same-size edit; enabling it again repairs the file.
    edited_path.write_bytes(b"LOCAL EDIT")
    settings = parse(backup)
    flags = SubElement(settings.getroot(), "DownloadSettings")
    SubElement(flags, "VerifyDownloadIntegrity").text = "false"
    settings.write(backup)
    unchecked = run(["dotnet", str(dll), "check", str(backup), "Disabled"], capture_output=True, text=True, timeout=20)
    assert unchecked.returncode == 0 and "No change" in unchecked.stdout, unchecked
    skipped_edit = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert skipped_edit.returncode == 0 and "HTTP 304" in skipped_edit.stdout, skipped_edit
    assert edited_path.read_bytes() == b"LOCAL EDIT"
    settings = parse(backup)
    settings.getroot().find("DownloadSettings/VerifyDownloadIntegrity").text = "true"
    settings.write(backup)
    repaired = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert repaired.returncode == 0 and edited_path.read_bytes() == b"downloaded", repaired
    assert requests["/disabled.exe"] == 5

    # Metadata identifies the job, not just the path or source URL.
    other = parse(backup)
    other.find("ApplicationJob").set("Guid", "ecb0ef5e-20c0-4caf-8ed9-a21cd210fc30")
    SubElement(other.getroot().find("DownloadSettings"), "ProtectUnrecognizedOutputs").text = "false"
    other.write(backup)
    edited_path.write_bytes(b"LOCAL EDIT")
    rejected = run([*silent, "/appname=Disabled"], capture_output=True, text=True, timeout=20)
    assert "could not be verified as belonging" in rejected.stdout, rejected
    assert edited_path.read_bytes() == b"LOCAL EDIT"
    assert requests["/disabled.exe"] == 5
    root = Element("Jobs")
    flags = SubElement(root, "DownloadSettings")
    SubElement(flags, "ProtectUnrecognizedOutputs").text = "false"
    unknown = directory / "unknown.exe"
    unknown.write_bytes(b"unrecognized")
    job("Unknown", "/unknown.exe", TargetPath=str(unknown))
    ElementTree(root).write(backup)
    allowed = run(["dotnet", str(dll), "update-profile", str(backup)], capture_output=True, text=True, timeout=20)
    assert allowed.returncode == 0 and unknown.read_bytes() == b"downloaded", allowed
    assert "overwrite protection is disabled" in allowed.stdout, allowed
    root = Element("Jobs")
    flags = SubElement(root, "DownloadSettings")
    SubElement(flags, "ProtectUnrecognizedOutputs").text = "false"
    target = directory / "fixed-collision.exe"
    job("Fixed conflict one", "/fixed-a.exe", TargetPath=str(target))
    job("Fixed conflict two", "/fixed-b.exe", TargetPath=str(target))
    ElementTree(root).write(backup)
    rejected = run(["dotnet", str(dll), "update-profile", str(backup)], capture_output=True, text=True, timeout=20)
    assert rejected.returncode == 1 and rejected.stdout.count("Output path conflicts") == 1, rejected
    assert requests["/fixed-a.exe"] == 1 and requests["/fixed-b.exe"] == 0
    assert target.read_bytes() == b"downloaded"

    # A later job's dynamic destination must protect a previous file even when
    # the earlier download completed before the later URL was resolved.
    root = Element("Jobs")
    old = directory / "later-target.exe"
    old.write_bytes(b"previous package")
    disposable = directory / "disposable.exe"
    disposable.write_bytes(b"obsolete package")
    job("Earlier", "/new.exe", TargetPath=str(directory / "new.exe"),
        PreviousLocation=str(old), DeletePreviousFile="true")
    job("Later", "/later-target.exe", TargetPath=str(directory / "{url:basefile}.exe"))
    job("Cleanup", "/fresh.exe", TargetPath=str(directory / "fresh.exe"),
        PreviousLocation=str(disposable), DeletePreviousFile="true")
    ElementTree(root).write(backup)
    retained = run(["dotnet", str(dll), "update-profile", str(backup)], capture_output=True, text=True, timeout=20)
    assert retained.returncode == 1, retained
    assert old.read_bytes() == b"previous package" and not disposable.exists(), retained.stdout
    assert "Kept previous file because the workspace or another job uses its path" in retained.stdout, retained.stdout
    assert "Earlier: Downloaded update" in retained.stdout and "Cleanup: Downloaded update" in retained.stdout, retained.stdout
    print("PASS: batch category filter, disabled and check-only skips, duplicate paths, unsafe names, existing-file protection, and repeat download.")
    server.shutdown()


