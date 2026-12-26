from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Barrier, Event, Lock, Thread
from time import sleep
from xml.etree.ElementTree import Element, SubElement, ElementTree


class Origin(BaseHTTPRequestHandler):
    cookie_jobs = {"/download-before-check", "/download-after-check"}
    lock = Lock()
    active = set()
    events = []
    recoverable_checks = 0
    recoverable_downloads = 0
    planning = Barrier(2, timeout=5)
    checking = Barrier(2, timeout=5)
    pipeline_third = Event()

    def do_HEAD(self):
        if self.path == "/redirect-start":
            self.send_response(302)
            self.send_header("Location", f"http://localhost:{self.server.server_port}/redirect-end")
            self.end_headers()
            return
        if self.path == "/redirect-end":
            sleep(2.2)
        if self.path == "/pipeline-slow" and not self.pipeline_third.wait(5):
            self.send_error(500, "Other update did not proceed during resolution")
            return
        if self.path in {"/plan-first", "/plan-second"}:
            self.planning.wait()
        if self.path in {"/check-first", "/check-second"}:
            self.checking.wait()
        if self.path == "/check-in-middle":
            Origin.recoverable_checks += 1
            if Origin.recoverable_checks == 1:
                self.send_response(500)
                self.end_headers()
                return
        self.send_response(200)
        if self.path in self.cookie_jobs:
            self.send_header("Set-Cookie", f"fixture={self.path[1:]}; Path=/")
        self.send_header("Content-Length", "4")
        self.end_headers()

    def do_GET(self):
        if self.path == "/redirect-start":
            self.send_response(302)
            self.send_header("Location", f"http://localhost:{self.server.server_port}/redirect-end")
            self.end_headers()
            return
        if self.path == "/redirect-end":
            sleep(2.2)
        if self.path in self.cookie_jobs and self.headers.get("Cookie") != f"fixture={self.path[1:]}":
            self.send_response(403)
            self.end_headers()
            return
        if self.path == "/pipeline-third":
            self.pipeline_third.set()
        with self.lock:
            self.events.append(("start", self.path, set(self.active)))
            self.active.add(self.path)
        try:
            if self.path == "/download-after-check":
                Origin.recoverable_downloads += 1
                if Origin.recoverable_downloads == 1:
                    self.send_response(500)
                    self.end_headers()
                    return
            if self.path == "/unavailable":
                self.send_response(503)
                self.end_headers()
                return
            if self.path == "/missing":
                self.send_response(404)
                self.end_headers()
                return
            sleep(1.5 if self.path == "/three" else 0.3)
            with self.lock:
                self.active.remove(self.path)
                self.events.append(("end", self.path, set(self.active)))
            self.send_response(200)
            self.send_header("Content-Length", "4")
            self.end_headers()
            self.wfile.write(b"pass")
        finally:
            with self.lock:
                self.active.discard(self.path)


dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        root = Path(scratch)
        xml = root / "jobs.xml"
        document = Element("Jobs")
        settings = SubElement(document, "DownloadSettings")
        SubElement(settings, "ThreadCount").text = "2"
        SubElement(settings, "RetryCount").text = "0"

        def job(name, exclusive=False):
            entry = SubElement(document, "ApplicationJob")
            fields = {
                "Name": name,
                "SourceType": "FixedUrl",
                "FixedDownloadUrl": f"http://127.0.0.1:{server.server_port}/{name}",
                "ExclusiveDownload": str(exclusive).lower(),
            }
            for key, value in fields.items():
                SubElement(entry, key).text = value
            return entry

        for path in ["one", "two", "exclusive", "three", "four", "unavailable", "missing"]:
            job(path, exclusive=path == "exclusive")
        ElementTree(document).write(xml)
        result = run(["dotnet", str(dll), "download-all", str(xml), str(root / "output")],
                     capture_output=True, text=True, timeout=15)
        assert result.returncode == 1 and "Completed 5, failed 2" in result.stdout, result
        starts = [(path, active) for event, path, active in Origin.events if event == "start"]
        assert any(path in {"/one", "/two"} and active for path, active in starts), starts
        assert any(path in {"/three", "/four"} and active for path, active in starts), starts
        assert ("/exclusive", set()) in starts and all("/exclusive" not in active for _, active in starts), starts
        assert len([path for path, _ in starts if path == "/unavailable"]) == 2, starts
        assert len([path for path, _ in starts if path == "/missing"]) == 1, starts
        assert ('/unavailable', {'/three'}) in starts, starts
        unavailable_starts = [index for index, (path, _) in enumerate(starts) if path == "/unavailable"]
        last_normal_end = max(index for index, (event, path, _) in enumerate(Origin.events)
                              if event == "end" and path in {"/one", "/two", "/exclusive", "/three", "/four"})
        second_unavailable_event = [index for index, (event, path, _) in enumerate(Origin.events)
                                    if event == "start" and path == "/unavailable"][1]
        assert second_unavailable_event > last_normal_end, Origin.events
        assert "Temporary failure; retrying after the remaining jobs" in result.stdout, result.stdout
        for name in ["one", "two", "exclusive", "three", "four"]:
            assert (root / "output" / name).read_bytes() == b"pass"
        document = Element("Jobs")
        first = job("download-before-check")
        SubElement(first, "TargetPath").text = str(root / "before.bin")
        check = job("check-in-middle")
        SubElement(check, "CheckForUpdatesOnly").text = "true"
        last = job("download-after-check")
        SubElement(last, "TargetPath").text = str(root / "after.bin")
        ElementTree(document).write(xml)
        ordered = run(["dotnet", str(dll), "update-profile", str(xml)],
                      capture_output=True, text=True, timeout=15, check=True).stdout
        assert "Retrying job preparation for check-in-middle after HTTP 500" in ordered
        assert "Retrying download for download-after-check after HTTP 500" in ordered
        assert ordered.count("The server denied the download. Checking metadata before retrying.") == 2, ordered
        assert Origin.recoverable_downloads == 2
        assert ordered.index("download-before-check: Downloaded update") < ordered.index("check-in-middle: Update status unknown")
        assert ordered.index("check-in-middle: Update status unknown") < ordered.index("download-after-check: Downloaded update")
        document = Element("Jobs")
        SubElement(SubElement(document, "DownloadSettings"), "ThreadCount").text = "2"
        for name in ("plan-first", "plan-second", "check-first", "check-second"):
            entry = job(name)
            SubElement(entry, "TargetPath").text = str(root / "{url:basefile}.bin")
            if name.startswith("check-"):
                SubElement(entry, "CheckForUpdatesOnly").text = "true"
        ElementTree(document).write(xml)
        concurrent = run(["dotnet", str(dll), "update-profile", str(xml)],
                         capture_output=True, text=True, timeout=15, check=True).stdout
        assert "Checked 2 check-only job(s)" in concurrent, concurrent
        assert (root / "plan-first.bin").exists() and (root / "plan-second.bin").exists()
        # A slow destination lookup occupies only one slot: first and third must
        # download before the slow lookup is allowed to finish.
        document = Element("Jobs")
        SubElement(SubElement(document, "DownloadSettings"), "ThreadCount").text = "2"
        for name in ("pipeline-first", "pipeline-slow", "pipeline-third"):
            entry = job(name)
            target = str(root / ("{url:basefile}.bin" if name == "pipeline-slow" else name + ".bin"))
            SubElement(entry, "TargetPath").text = target
        ElementTree(document).write(xml)
        pipelined = run(["dotnet", str(dll), "update-profile", str(xml)],
                        capture_output=True, text=True, timeout=15, check=True).stdout
        assert "Completed 3, failed 0" in pipelined, pipelined
        assert pipelined.index("pipeline-first: Downloaded update") < pipelined.index("pipeline-slow: Downloaded update"), pipelined
        assert (root / "pipeline-third.bin").read_bytes() == b"pass"
        document = Element("Jobs")
        SubElement(job("redirect-start"), "CheckForUpdatesOnly").text = "true"
        ElementTree(document).write(xml)
        timing = run(["dotnet", str(dll), "check", str(xml), "redirect-start"],
                     capture_output=True, text=True, timeout=10, check=True).stdout
        assert "Hops: 127.0.0.1 " in timing and ", localhost " in timing, timing
        document = Element("Jobs")
        SubElement(job("redirect-start"), "TargetPath").text = str(root / "redirect.bin")
        ElementTree(document).write(xml)
        download_timing = run(["dotnet", str(dll), "update-profile", str(xml)],
                              capture_output=True, text=True, timeout=10, check=True).stdout
        assert "download GET" in download_timing and "Hops: 127.0.0.1 " in download_timing and ", localhost " in download_timing
        assert (root / "redirect.bin").read_bytes() == b"pass"
        print("PASS: concurrent metadata, transfers and check-only jobs, exclusive barriers, deferred transient retries, permanent failures, ordered results, and redirect timings.")
    finally:
        server.shutdown()

