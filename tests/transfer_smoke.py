from contextlib import ExitStack
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from socket import create_server
from socketserver import StreamRequestHandler, ThreadingTCPServer
from subprocess import run
from tempfile import TemporaryDirectory
from threading import Thread
import xml.etree.ElementTree as ET


DLL = Path(__file__).resolve().parents[1] / "Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll"


class FtpHandler(StreamRequestHandler):
    def handle(self):
        self.reply("220 Ketarin fixture")
        with ExitStack() as cleanup:
            while line := self.rfile.readline():
                command, _, value = line.decode("utf-8").strip().partition(" ")
                if command == "USER":
                    assert value == "fixture"
                    self.reply("331 Password required")
                elif command == "PASS":
                    assert value == "sample:password"
                    self.reply("230 Logged in")
                elif command == "PWD":
                    self.reply('257 "/"')
                elif command == "TYPE":
                    self.reply("200 Binary transfer")
                elif command == "MDTM":
                    self.reply(f"213 {self.server.modified}")
                elif command == "SIZE":
                    self.reply(f"213 {len(self.server.payload)}")
                elif command == "EPSV":
                    data = cleanup.enter_context(create_server(("127.0.0.1", 0)))
                    data.settimeout(4)
                    self.reply(f"229 Entering Extended Passive Mode (|||{data.getsockname()[1]}|)")
                elif command == "LIST":
                    self.reply("150 Starting listing")
                    connection, _ = data.accept()
                    with connection:
                        connection.sendall(b"-rw-r--r-- 1 fixture fixture 10 Oct 18 11:00 test package.bin\r\n")
                    self.reply("226 Listing complete")
                elif command == "RETR":
                    assert value == "test package.bin"
                    self.server.transfers += 1
                    self.reply("150 Starting transfer")
                    connection, _ = data.accept()
                    with connection:
                        connection.sendall(self.server.payload)
                    self.reply("226 Transfer complete")
                elif command == "QUIT":
                    self.reply("221 Goodbye")
                    return
                else:
                    self.reply("502 Unsupported")

    def reply(self, message):
        self.wfile.write(message.encode() + b"\r\n")


class RedirectHandler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(302)
        self.send_header("Location", self.server.target)
        self.end_headers()

    def do_HEAD(self):
        self.send_response(307)
        self.send_header("Location", self.server.target)
        self.end_headers()


def cli(*args, expected_exit=0):
    result = run(["dotnet", DLL, *map(str, args)], capture_output=True, text=True, timeout=25)
    assert result.returncode == expected_exit, result
    return result.stdout + result.stderr


with ExitStack() as cleanup:
    folder = Path(cleanup.enter_context(TemporaryDirectory()))
    origin = cleanup.enter_context(ThreadingTCPServer(("127.0.0.1", 0), FtpHandler))
    origin.payload = b"package-v1"
    origin.modified = "20251018110000"
    origin.transfers = 0
    Thread(target=origin.serve_forever, daemon=True).start()
    cleanup.callback(origin.shutdown)
    redirect = cleanup.enter_context(ThreadingHTTPServer(("127.0.0.1", 0), RedirectHandler))
    redirect.target = f"ftp://fixture:sample%3Apassword@127.0.0.1:{origin.server_address[1]}/test%20package.bin"
    Thread(target=redirect.serve_forever, daemon=True).start()
    cleanup.callback(redirect.shutdown)
    workspace = folder / "jobs.xml"
    output = folder / "test package.bin"
    root = ET.fromstring("""<Jobs><DownloadSettings><RetryCount>0</RetryCount></DownloadSettings>
      <ApplicationJob Guid="9b171df5-906c-465c-9fdf-9e03a5dd0a81"><Name>Fixture</Name>
        <SourceType>FixedUrl</SourceType><FixedDownloadUrl/><TargetPath/>
      </ApplicationJob></Jobs>""")
    job = root.find("ApplicationJob")
    url = job.find("FixedDownloadUrl")
    url.text = f"ftp://fixture:sample%3Apassword@127.0.0.1:{origin.server_address[1]}/test%20package.bin"
    job.find("TargetPath").text = str(folder) + "\\"
    ET.ElementTree(root).write(workspace)
    assert str(output) in cli("preview-target", workspace, "Fixture")
    assert origin.transfers == 0
    cli("update-profile", workspace)
    assert output.read_bytes() == b"package-v1" and origin.transfers == 1
    assert "No change found in file metadata" in cli("check", workspace, "Fixture")
    assert "remote size and modification time are unchanged" in cli("update-profile", workspace)
    assert origin.transfers == 1
    origin.payload = b"package-v2"
    origin.modified = "20251018120000"
    assert "Remote file is newer" in cli("check", workspace, "Fixture")
    cli("update-profile", workspace)
    assert output.read_bytes() == b"package-v2" and origin.transfers == 2

    # .NET follows HTTP redirects only to HTTP(S); Ketarin must hand an HTTP(S)-to-FTP
    # redirect to the file-transfer transport without exposing HTTP headers to FTP.
    output.unlink()
    url.text = f"http://127.0.0.1:{redirect.server_address[1]}/download"
    ET.ElementTree(root).write(workspace)
    cli("update-profile", workspace)
    assert output.read_bytes() == b"package-v2" and origin.transfers == 3

    url.text = redirect.target
    variable = ET.SubElement(ET.SubElement(ET.SubElement(ET.SubElement(job, "Variables"), "item"), "value"), "UrlVariable")
    item = job.find("Variables/item")
    ET.SubElement(ET.SubElement(item, "key"), "string").text = "listing"
    ET.SubElement(variable, "VariableType").text = "RegularExpression"
    ET.SubElement(variable, "Url").text = url.text.rsplit("/", 1)[0] + "/"
    ET.SubElement(variable, "Regex").text = "(test package\\.bin)"
    ET.ElementTree(root).write(workspace)
    assert "test package.bin" in cli("variable", workspace, "Fixture", "listing")
    url.text = "sf://fixture@sourceforge.net/projects/example/files/releases/test%20package.bin/download"
    ET.ElementTree(root).write(workspace)
    assert "scp://fixture@frs.sourceforge.net/home/pfs/project/e/ex/example/releases/test%20package.bin" in cli(
        "resolve", workspace, "Fixture"
    )
    url.text = "scp://fixture:sample@127.0.0.1/file.bin"
    ET.ElementTree(root).write(workspace)
    assert "scp://fixture:sample@127.0.0.1/file.bin" in cli("resolve", workspace, "Fixture")
    url.text = "sftp://fixture@127.0.0.1/file.bin"
    ET.ElementTree(root).write(workspace)
    assert url.text in cli("resolve", workspace, "Fixture")
    url.text = "scp://fixture@127.0.0.1/file%2A.bin"
    ET.ElementTree(root).write(workspace)
    assert "literal remote file path" in cli("resolve", workspace, "Fixture", expected_exit=1)

    if (Path("C:/Windows/System32/OpenSSH/scp.exe")).exists():
        with create_server(("127.0.0.1", 0)) as endpoint:
            def close_connection():
                connection, _ = endpoint.accept()
                connection.close()

            worker = Thread(target=close_connection, daemon=True)
            worker.start()
            url.text = f"scp://fixture@127.0.0.1:{endpoint.getsockname()[1]}/test%20package.bin"
            ET.ElementTree(root).write(workspace)
            missing = folder / "failed.bin"
            assert "SCP transfer failed" in cli("download", workspace, "Fixture", missing, expected_exit=1)
            assert not missing.exists()
            worker.join(3)

    print("PASS: FTP preview, authenticated transfer, HTTP-to-FTP redirect, metadata and repeated updates, plus SCP routing and errors.")



