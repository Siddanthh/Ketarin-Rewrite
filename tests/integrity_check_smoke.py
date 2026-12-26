from hashlib import sha256
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
from xml.etree.ElementTree import Element, SubElement, ElementTree, parse

DLL = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"
PACKAGE = b"package!"
EDITED = b"modified"
class Origin(BaseHTTPRequestHandler):
    def response(self):
        self.send_response(200)
        self.send_header("Content-Length", str(len(PACKAGE)))
        self.end_headers()
    def do_HEAD(self): self.response()
    def do_GET(self):
        self.response()
        self.wfile.write(PACKAGE)

def cli(*args):
    result = run(["dotnet", str(DLL), *map(str, args)], capture_output=True, text=True, timeout=25)
    assert result.returncode == 0, result
    return result.stdout

def variable(job, name, content):
    variables = job.find("Variables")
    if variables is None: variables = SubElement(job, "Variables")
    item = SubElement(variables, "item")
    SubElement(SubElement(item, "key"), "string").text = name
    definition = SubElement(SubElement(item, "value"), "UrlVariable")
    SubElement(definition, "VariableType").text = "Textual"
    SubElement(definition, "TextualContent").text = content

with TemporaryDirectory() as scratch, ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server:
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        folder = Path(scratch)
        for indicator in (False, True):
            job_path = folder / f"job-{indicator}.xml"
            output = folder / f"package-{indicator}.bin"
            root = Element("Jobs")
            settings = SubElement(root, "DownloadSettings")
            SubElement(settings, "VerifyDownloadIntegrity").text = "true"
            job = SubElement(root, "ApplicationJob", Guid="3bbcc6b8-14ce-490e-8b0e-5f1d4ffb0bce")
            for name, value in dict(Name="Fixture", SourceType="FixedUrl",
                FixedDownloadUrl=f"http://127.0.0.1:{server.server_port}/package.bin",
                TargetPath=str(output)).items():
                SubElement(job, name).text = value
            if indicator:
                SubElement(job, "VariableChangeIndicator").text = "version"
                variable(job, "version", "1")
            ElementTree(root).write(job_path)
            cli("update-profile", job_path)
            assert output.read_bytes() == PACKAGE
            assert "No change" in cli("check", job_path, "Fixture")
            output.write_bytes(EDITED)
            result = cli("check", job_path, "Fixture")
            assert "modified locally" in result and "Update available" in result, result
            parsed = parse(job_path)
            parsed.find("./DownloadSettings/VerifyDownloadIntegrity").text = "false"
            parsed.write(job_path)
            assert "No change" in cli("check", job_path, "Fixture")
            parsed = parse(job_path)
            parsed.find("./DownloadSettings/VerifyDownloadIntegrity").text = "true"
            parsed.write(job_path)
            cli("update-profile", job_path)
            assert output.read_bytes() == PACKAGE
            if indicator:
                parsed = parse(job_path)
                job = parsed.find("ApplicationJob")
                SubElement(job, "HashType").text = "Sha256"
                SubElement(job, "HashVariable").text = "checksum"
                variable(job, "checksum", sha256(EDITED).hexdigest())
                parsed.write(job_path)
                result = cli("check", job_path, "Fixture")
                assert "checksum differs" in result, result
            print(f"PASS: no ETag, indicator={indicator}, local SHA-256 mismatch, opt-out, repair and explicit checksum")
    finally:
        server.shutdown()
