from collections import Counter
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
from xml.etree.ElementTree import Element, SubElement, ElementTree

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
    root = Element("Jobs")
    target = directory / "fixed-collision.exe"
    job("Fixed conflict one", "/fixed-a.exe", TargetPath=str(target))
    job("Fixed conflict two", "/fixed-b.exe", TargetPath=str(target))
    ElementTree(root).write(backup)
    rejected = run(["dotnet", str(dll), "update-profile", str(backup)], capture_output=True, text=True, timeout=20)
    assert rejected.returncode == 1 and rejected.stdout.count("Output path conflicts") == 2, rejected
    assert all(counter[name] == 0 for counter in (requests, probes) for name in ("/fixed-a.exe", "/fixed-b.exe"))
    assert not target.exists()
    print("PASS: batch category filter, disabled and check-only skips, duplicate paths, unsafe names, existing-file protection, and repeat download.")
    server.shutdown()
