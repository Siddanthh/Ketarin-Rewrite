"""Local TLS FTP fixture; no changes to the Windows certificate store."""
import os, ssl, subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
from socket import create_server
from socketserver import BaseRequestHandler, ThreadingTCPServer
from threading import Thread
import xml.etree.ElementTree as ET

DLL = Path(__file__).resolve().parents[1] / 'Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll'
OPENSSL = Path(os.environ.get('KETARIN_TEST_OPENSSL', r'C:\Program Files\Git\usr\bin\openssl.exe'))
class Handler(BaseRequestHandler):
    def handle(self):
        sock = self.request
        sock.settimeout(5)
        data = None
        try:
            if self.server.implicit:
                sock = self.server.tls.wrap_socket(sock, server_side=True)
            reader = sock.makefile('rb')
            def reply(message): sock.sendall(message.encode() + b'\r\n')
            reply('220 fixture')
            while line := reader.readline():
                cmd, _, value = line.decode().strip().partition(' ')
                if cmd == 'AUTH':
                    reply('234 Ready for TLS')
                    reader.close()
                    sock = self.server.tls.wrap_socket(sock, server_side=True)
                    reader = sock.makefile('rb')
                elif cmd == 'USER':
                    assert isinstance(sock, ssl.SSLSocket) and value == 'fixture'
                    reply('331 Password required')
                elif cmd == 'PASS':
                    assert value == 'sample:password'
                    reply('230 Logged in')
                elif cmd == 'PBSZ': reply('200 PBSZ OK')
                elif cmd == 'PROT':
                    assert value == 'P'
                    reply('200 Protected')
                elif cmd == 'PWD': reply('257 "/"')
                elif cmd == 'TYPE': reply('200 Binary')
                elif cmd == 'SIZE': reply('213 7')
                elif cmd == 'MDTM': reply('213 20251018110000')
                elif cmd == 'EPSV':
                    if data: data.close()
                    data = create_server(('127.0.0.1', 0)); data.settimeout(5)
                    reply(f'229 Entering Extended Passive Mode (|||{data.getsockname()[1]}|)')
                elif cmd == 'RETR':
                    reply('150 Transfer')
                    conn, _ = data.accept(); conn.settimeout(5)
                    with self.server.tls.wrap_socket(conn, server_side=True) as secure:
                        secure.sendall(b'fixture')
                        try: secure.unwrap().close()
                        except OSError: pass
                    reply('226 Complete')
                elif cmd == 'QUIT': reply('221 Bye'); break
                else: reply('502 Unsupported')
        except (OSError, ssl.SSLError): pass
        finally:
            if data: data.close()
            sock.close()

with TemporaryDirectory() as scratch:
    p = Path(scratch); cert = p/'cert.pem'; key = p/'key.pem'
    result = subprocess.run([str(OPENSSL), 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1', '-subj', '/CN=localhost', '-addext', 'subjectAltName=DNS:localhost,IP:127.0.0.1', '-keyout', str(key), '-out', str(cert)], capture_output=True, text=True)
    assert result.returncode == 0, result.stderr
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); tls.load_cert_chain(cert,key)
    for scheme in ('ftps','ftpes'):
        with ThreadingTCPServer(('127.0.0.1',0),Handler) as server:
            server.tls=tls; server.implicit=scheme=='ftps'
            Thread(target=server.serve_forever,daemon=True).start()
            workspace = p/'jobs.xml'; output = p/(scheme+'.bin')
            root = ET.fromstring('<Jobs><DownloadSettings><RetryCount>0</RetryCount></DownloadSettings><ApplicationJob><Name>Fixture</Name><FixedDownloadUrl/><TargetPath/></ApplicationJob></Jobs>')
            root.find('.//FixedDownloadUrl').text=f'{scheme}://fixture:sample%3Apassword@127.0.0.1:{server.server_address[1]}/fixture.bin'
            root.find('.//TargetPath').text=str(output)
            ET.ElementTree(root).write(workspace)
            cmd=['dotnet',str(DLL),'update-profile',str(workspace)]
            result=subprocess.run(cmd,capture_output=True,text=True,timeout=20)
            assert result.returncode != 0 and not output.exists(),result
            # Explicitly trust only the fixture certificate for this process; do not change machine trust.
            env={**os.environ,'CURL_CA_BUNDLE':str(cert)}
            result=subprocess.run(cmd,capture_output=True,text=True,timeout=20,env=env)
            assert result.returncode==0 and output.read_bytes()==b'fixture',result
            print('PASS:',scheme,'untrusted certificate rejected, trusted TLS transfer succeeded')
            server.shutdown()


