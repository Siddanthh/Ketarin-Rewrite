from collections import Counter
import gzip
import hashlib
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from threading import Thread
from time import sleep
import xml.etree.ElementTree as ET

payload = b"artifact bytes"
modified = "Wed, 21 Oct 2015 07:28:00 GMT"
job_id = "9a7089ef-b9cb-424f-8689-17440798b2cc"
hits = Counter()

class Origin(BaseHTTPRequestHandler):
    def do_GET(self):
        hits[self.path] += 1
        if self.path == "/header-timeout" and hits[self.path] == 1:
            sleep(1.6)
            return
        if self.path in ("/artifact", "/page") and hits[self.path] == 1:
            self.send_response(503)
            self.send_header("Retry-After", "0")
            self.end_headers()
            return
        if self.path == "/artifact":
            assert self.headers["Referer"] == "https://example.test/releases"
            assert self.headers["User-Agent"] == "KetarinFixture/1.0"
            if self.headers.get("If-Modified-Since") == modified:
                self.send_response(304)
                self.end_headers()
                return
        body = gzip.compress(b"Version: 1.10") if self.path == "/page" else payload
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        if self.path == "/page":
            assert "gzip" in self.headers["Accept-Encoding"]
            self.send_header("Content-Encoding", "gzip")
        self.send_header("Last-Modified", modified)
        self.end_headers()
        if self.path == "/interrupted" and hits[self.path] == 1:
            self.wfile.write(body[:1])
            return
        if self.path == "/slow":
            self.wfile.write(body[:1])
            self.wfile.flush()
            sleep(2.2)
            body = body[1:]
        self.wfile.write(body)

with ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    backup, output = Path(scratch) / "backup.xml", Path(scratch) / "artifact.bin"
    base = f"http://127.0.0.1:{server.server_port}"
    document = ET.fromstring(f"""<Jobs>
      <ApplicationJob Guid="{job_id}"><Name>Shared Name</Name><Category>Bins</Category>
        <SourceType>FixedUrl</SourceType><FixedDownloadUrl>{base}/artifact</FixedDownloadUrl>
        <UserAgent>{{agent}}</UserAgent>
        <HttpReferer>{{referer}}</HttpReferer><HashType>Sha256</HashType>
        <HashVariable>{{sum}}</HashVariable><Variables>
          <item><key><string>referer</string></key><value><UrlVariable><VariableType>Textual</VariableType>
            <TextualContent>https://example.test/{{refererpath}}</TextualContent>
          </UrlVariable></value></item>
          <item><key><string>refererpath</string></key><value><UrlVariable><VariableType>Textual</VariableType>
            <TextualContent>releases</TextualContent>
          </UrlVariable></value></item>
          <item><key><string>agent</string></key><value><UrlVariable><VariableType>Textual</VariableType>
            <TextualContent>KetarinFixture/1.0</TextualContent>
          </UrlVariable></value></item>
          <item><key><string>sum</string></key><value><UrlVariable><VariableType>Textual</VariableType>
            <TextualContent>{hashlib.sha256(payload).hexdigest()}</TextualContent>
          </UrlVariable></value></item>
          <item><key><string>version</string></key><value><UrlVariable><VariableType>RegularExpression</VariableType>
            <Url>{base}/page</Url><Regex>Version: ([0-9.]+)</Regex>
          </UrlVariable></value></item>
        </Variables>
      </ApplicationJob>
      <ApplicationJob><Name>Shared Name</Name><Category>Other</Category><SourceType>FixedUrl</SourceType></ApplicationJob>
      <ApplicationJob><Name>Disabled</Name><Enabled>false</Enabled></ApplicationJob>
      <ApplicationJob><Name>Slow</Name><SourceType>FixedUrl</SourceType>
        <FixedDownloadUrl>{base}/slow</FixedDownloadUrl></ApplicationJob>
      </Jobs>""")
    cli_project = Path(__file__).resolve().parents[1] / "Ketarin.Cli"
    dll = cli_project / "bin" / "Release" / "net10.0" / "Ketarin.Cli.dll"
    def cli(command, *args, expected_exit=0, env=None):
        result = subprocess.run(["dotnet", dll, command, str(backup), *map(str, args)],
                                capture_output=True, text=True, timeout=10, env=env)
        assert result.returncode == expected_exit, result
        return result.stdout + result.stderr

    ET.ElementTree(document).write(backup)
    listing = cli("list", "--category", "bins")
    assert job_id in listing and "1 job(s)" in listing
    assert "disabled" in cli("download", "Disabled", output, expected_exit=1)
    resolved = cli("variable", job_id, "version")
    assert resolved.strip().endswith("1.10") and "Retrying variable page request" in resolved
    downloaded = cli("download", job_id, output)
    assert "Retrying download" in downloaded and "Verified SHA256" in downloaded and output.read_bytes() == payload
    assert "HTTP 304" in cli("download", job_id, output)
    next(node for node in document.findall(".//TextualContent") if node.text == hashlib.sha256(payload).hexdigest()).text = "0" * 64
    ET.ElementTree(document).write(backup)
    assert "checksum mismatch" in cli("download", job_id, output, expected_exit=1)
    assert output.read_bytes() == payload and not list(Path(scratch).glob("*.tmp*"))
    assert "Received" in cli("download", "Slow", Path(scratch) / "slow.bin")
    slow = document.findall("ApplicationJob")[-1]
    ET.SubElement(slow, "HttpReferer").text = "https://example.test/{missing}"
    ET.SubElement(slow, "UserAgent").text = "{missing}"
    ET.ElementTree(document).write(backup)
    assert "Omitted the HTTP Referer" in cli("download", "Slow", Path(scratch) / "slow-fallback.bin")
    retry_job = ET.SubElement(document, "ApplicationJob")
    ET.SubElement(retry_job, "Name").text = "Interrupted"
    ET.SubElement(retry_job, "FixedDownloadUrl").text = f"{base}/interrupted"
    ET.SubElement(retry_job, "ExecutePreCommand").text = "echo hook>>retry-hook.txt"
    ET.ElementTree(document).write(backup)
    retried = Path(scratch) / "retried.bin"
    assert "Retrying the transfer" in cli("download", "Interrupted", retried, "--run-hooks")
    assert retried.read_bytes() == payload
    assert (Path(scratch) / "retry-hook.txt").read_text().splitlines() == ["hook"]
    assert hits == {"/page": 2, "/artifact": 4, "/slow": 2, "/interrupted": 2}
    retry_job.find("FixedDownloadUrl").text = f"{base}/header-timeout"
    ET.ElementTree(document).write(backup)
    output_after_timeout = Path(scratch) / "header-timeout.bin"
    timed = cli("download", "Interrupted", output_after_timeout, env={**os.environ, "KETARIN_HTTP_TIMEOUT_SECONDS": "1"})
    assert "Response timed out. Retrying download request" in timed
    assert output_after_timeout.read_bytes() == payload and hits["/header-timeout"] == 2
    legacy_import = Path(scratch) / "legacy import.xml"
    legacy_import.write_text(f'<Jobs><ApplicationJob Guid="{{{job_id}}}"><Name>Replaced</Name></ApplicationJob></Jobs>')
    log = Path(scratch) / "legacy.log"
    globals_ = ET.SubElement(document, "GlobalVariables")
    item = ET.SubElement(globals_, "item")
    ET.SubElement(ET.SubElement(item, "key"), "string").text = "logfile"
    ET.SubElement(ET.SubElement(ET.SubElement(item, "value"), "UrlVariable"), "TextualContent").text = str(log)
    lists = ET.SubElement(document, "InstallLists")
    ET.SubElement(ET.SubElement(lists, "List", Name="Fixture"), "Job").text = job_id
    ET.ElementTree(document).write(backup)
    def legacy(*args):
        return subprocess.run(["dotnet", dll, *map(str, args)], capture_output=True, text=True, timeout=10, check=True)
    legacy(f"/database:{backup}", "-import", legacy_import, "/log={logfile}")
    imported = ET.parse(backup)
    assert imported.findtext("ApplicationJob/Name") == "Replaced"
    assert imported.findtext("InstallLists/List/Job") == job_id
    assert "Imported 1 job(s)" in log.read_text()
    exported = Path(scratch) / "job export.xml"
    legacy("--database", backup, "/update", f"/appguid={job_id}", f"/export={exported}")
    assert not exported.exists()
    legacy("--database", backup, "/export", exported)
    assert ET.parse(exported).getroot().find("GlobalVariables") is None
    assert ET.parse(exported).findtext("ApplicationJob/Name") == "Replaced"
    quoted_export = Path(scratch) / "quoted export.xml"
    legacy(f"/database='{backup}'", "/export:" + '"' + str(quoted_export) + '"', "/export", exported)
    assert ET.parse(quoted_export).findtext("ApplicationJob/Name") == "Replaced"
    rejected = subprocess.run(["dotnet", dll, f"/database={backup}", "/silent", "/unknown-switch"],
                              capture_output=True, text=True, timeout=10)
    assert rejected.returncode != 0 and "Unknown legacy command-line argument" in rejected.stderr, rejected
    print("PASS: filtered list, GUID, variable inspection, disabled jobs, gzip, Referer, User-Agent, retry, checksum, Last-Modified, progress")
    server.shutdown()
