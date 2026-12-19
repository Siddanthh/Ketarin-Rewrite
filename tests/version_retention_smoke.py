from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
import xml.etree.ElementTree as ET


DLL = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"


class Origin(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/version":
            body = str(self.server.version).encode()
        elif self.path.startswith("/package"):
            if self.server.fail:
                self.send_error(404)
                return
            body = f"package-{self.server.version}".encode()
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("ETag", f'"{self.server.version}"')
        self.end_headers()
        self.wfile.write(body)

    def do_HEAD(self):
        if self.server.fail:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(len(f"package-{self.server.version}".encode())))
        self.send_header("ETag", f'"{self.server.version}"')
        self.end_headers()


def cli(*args, expect=0):
    result = run(["dotnet", str(DLL), *map(str, args)], capture_output=True, text=True, timeout=30)
    assert result.returncode == expect, result
    return result.stdout


with TemporaryDirectory(dir=Path(__file__).resolve().parent) as scratch, ThreadingHTTPServer(("127.0.0.1", 0), Origin) as server:
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        root = Path(scratch)
        server.version = 1
        server.fail = False
        base = f"http://127.0.0.1:{server.server_port}"
        for mode in ("fixed", "versioned"):
            folder = root / mode
            folder.mkdir()
            xml = folder / "jobs.xml"
            job = ET.fromstring(rf"""
            <Jobs xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                <DownloadSettings><RetryCount>0</RetryCount></DownloadSettings>
                <ApplicationJob Guid="4e5c45d9-0a30-4b05-9078-45bd4c1e55bc">
                    <Name>Fixture</Name><SourceType>FixedUrl</SourceType>
                    <FixedDownloadUrl>{base}/package-{{version}}.bin</FixedDownloadUrl>
                    <TargetPath>{folder / ('package.bin' if mode == 'fixed' else 'package-{version}.bin')}</TargetPath>
                    <DeletePreviousFile>true</DeletePreviousFile>
                    <VersionRetention>Count</VersionRetention><VersionRetentionCount>2</VersionRetentionCount>
                    <Variables><item><key><string>version</string></key><value><UrlVariable>
                      <VariableType>RegularExpression</VariableType><Url>{base}/version</Url><Regex>(\d+)</Regex>
                    </UrlVariable></value></item></Variables>
                    <SetupInstructions><SetupInstruction xsi:type="CopyFileInstruction">
                      <Source>{{file}}</Source><Target>{folder / 'installed-{version}.bin'}</Target>
                    </SetupInstruction></SetupInstructions>
                </ApplicationJob>
            </Jobs>""")
            ET.ElementTree(job).write(xml)
            def entries():
                return ET.parse(xml).findall("./ApplicationJob/DownloadedVersions/File")
            def update(version):
                server.version = version
                cli("update-profile", xml)
            update(1)
            saved = ET.parse(xml)
            first = saved.find("./ApplicationJob/DownloadedVersions/File")
            assert first.get("version") == "1", ET.tostring(saved.getroot())
            first.set("pinned", "true")
            first.set("retained", "true")
            saved.write(xml)
            update(2)
            update(3)
            removed_path = next(Path(entry.get("path")) for entry in entries() if entry.get("version") == "2")
            update(4)
            kept = {entry.get("version"): Path(entry.get("path")) for entry in entries()}
            assert set(kept) == {"1", "3", "4"}, kept
            assert all(path.read_bytes() == f"package-{version}".encode() for version, path in kept.items()), kept
            assert all(path.suffix == ".bin" for path in kept.values()), kept
            assert len(set(kept.values())) == 3, kept
            assert not removed_path.exists(), removed_path
            current_path = ET.parse(xml).findtext("./ApplicationJob/PreviousLocation")
            server.version = 9
            cli("setup", xml, "Fixture", kept["1"], "--execute")
            assert (folder / "installed-1.bin").read_bytes() == b"package-1"
            assert ET.parse(xml).findtext("./ApplicationJob/PreviousLocation") == current_path
            assert ET.parse(xml).find("./ApplicationJob/Variables/item/value/UrlVariable/CachedContent").text == "4"
            server.fail = True
            # A failed update must not remove any existing version or change its contents.
            cli("update-profile", xml, expect=1)
            assert all(path.read_bytes() == f"package-{version}".encode() for version, path in kept.items())
            server.fail = False
            saved = ET.parse(xml)
            saved.find("./ApplicationJob/VersionRetention").text = "All"
            saved.write(xml)
            update(5)
            update(6)
            assert {entry.get("version") for entry in entries()} == {"1", "3", "4", "5", "6"}
            print(f"PASS: {mode}: pinned v1, latest two versions, old version installation with frozen variables, failure preservation, and keep all")
    finally:
        server.shutdown()
