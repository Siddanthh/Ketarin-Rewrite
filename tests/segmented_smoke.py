from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Thread
from subprocess import run
from xml.sax.saxutils import escape
import re
import socket

data = bytes(range(256)) * (9 * 4096)
chunk = 1024 * 1024
ranges = []
resumed = {}

class LocalServer(ThreadingHTTPServer):
    request_queue_size = 32

class Origin(BaseHTTPRequestHandler):
    def do_HEAD(self):
        self.send_response(200)
        self.end_headers()

    def do_GET(self):
        truncate = False
        if self.path == "/setup.xml":
            body = self.server.manifest
            self.send_response(200)
        else:
            match = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", ""))
            if match and self.path in ("/ranges", "/resume", "/changed", "/no-retry"):
                start, end = map(int, match.groups())
                row = (start, end, self.headers.get("If-Range"))
                if self.path == "/ranges":
                    ranges.append(row)
                elif end == chunk - 1:
                    resumed.setdefault(self.path, []).append(row)
                    truncate = start == 0
                body = data[start:end + 1]
                if self.path == "/changed" and 0 < start < chunk:
                    body = b"Z" * len(body)
                self.send_response(206)
                self.send_header("Content-Range", f"bytes {start}-{end}/{len(data)}")
            else:
                self.send_response(200)
                body = data
            tag = '"changed"' if match and self.path == "/changed" and 0 < start < chunk else '"file"'
            self.send_header("ETag", tag)
            self.send_header("Accept-Ranges", "bytes")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body[:chunk // 2] if truncate else body)
            if truncate:
                self.connection.shutdown(socket.SHUT_WR)
        except ConnectionError:
            pass

dll = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
with LocalServer(("127.0.0.1", 0), Origin) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        root = Path(scratch)
        jobs = root / "jobs.xml"
        url = f"http://127.0.0.1:{server.server_port}"

        def invoke(*args):
            result = run(["dotnet", str(dll), *map(str, args)], capture_output=True, text=True, timeout=15)
            assert result.returncode == 0, result
            return result.stdout

        for route, marker in [("ranges", "Completed segment bytes"), ("fallback", "Continuing with one stream"),
                              ("resume", "Segment interrupted. Retrying bytes"),
                              ("changed", "Continuing with one stream"), ("no-retry", "Continuing with one stream")]:
            output = root / (route + ".bin")
            retries = 0 if route == "no-retry" else 1
            jobs.write_text(f"""<Jobs>
                <DownloadSettings><SegmentCount>9</SegmentCount><RetryCount>{retries}</RetryCount></DownloadSettings>
                <ApplicationJob><Name>Fixture</Name><SourceType>FixedUrl</SourceType>
                <FixedDownloadUrl>{url}/{route}</FixedDownloadUrl><TargetPath>{escape(str(output))}</TargetPath>
                </ApplicationJob></Jobs>""")
            result = invoke(f"/database={jobs}", "/silent", "/notify")
            assert marker in result and output.read_bytes() == data, result
            if route == "resume":
                assert "Continuing with one stream" not in result, result
        assert sorted(ranges) == [(index * chunk, (index + 1) * chunk - 1, '"file"') for index in range(9)], ranges
        for route in ("/resume", "/changed"):
            assert resumed[route] == [(0, chunk - 1, '"file"'), (chunk // 2, chunk - 1, '"file"')], resumed
        assert resumed["/no-retry"] == [(0, chunk - 1, '"file"')], resumed
        assert not list(root.glob("*.tmp*"))
        source = root / "ranges.bin"
        dest = root / "installed.bin"
        server.manifest = f"""<Jobs xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
            <ApplicationJob><Name>Remote</Name><PreviousLocation>{escape(str(source))}</PreviousLocation>
            <SetupInstructions><SetupInstruction xsi:type="CopyFileInstruction"><Source>{{file}}</Source>
            <Target>{escape(str(dest))}</Target></SetupInstruction></SetupInstructions></ApplicationJob></Jobs>""".encode()
        invoke(f"/install={url}/setup.xml", "/exit")
        assert dest.read_bytes() == data
        print("PASS: segmented ranges, partial segment retry with the original ETag, guarded single-stream fallback, and installer manifest.")
    finally:
        server.shutdown()
