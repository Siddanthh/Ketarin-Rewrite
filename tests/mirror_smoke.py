from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from collections import Counter
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Thread
import hashlib, subprocess, xml.etree.ElementTree as ET
DLL=Path(__file__).resolve().parents[1]/'Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll'
hits=Counter()
class Origin(BaseHTTPRequestHandler):
    def send(self, body):
        hits[self.path]+=1
        if self.path=='/denied': self.send_response(403); self.end_headers(); return
        if self.path=='/absent': self.send_response(404); self.end_headers(); return
        payload=b'bad' if self.path=='/corrupt' else b'package'
        self.send_response(200); self.send_header('Content-Length',str(len(payload))); self.send_header('Content-Type','application/octet-stream'); self.end_headers()
        if body: self.wfile.write(payload)
    def do_GET(self): self.send(True)
    def do_HEAD(self): self.send(False)
with ThreadingHTTPServer(('127.0.0.1',0),Origin) as server, TemporaryDirectory() as tmp:
    Thread(target=server.serve_forever,daemon=True).start(); base=f'http://127.0.0.1:{server.server_port}'
    folder=Path(tmp); db=folder/'jobs.xml'; output=folder/'saved.bin'
    root=ET.fromstring('<Jobs><DownloadSettings><RetryCount>0</RetryCount></DownloadSettings><ApplicationJob Guid="9a7089ef-b9cb-424f-8689-17440798b2cc"><Name>Mirror</Name><FixedDownloadUrl/><TargetPath/><HashType>Sha256</HashType><HashVariable>{hash}</HashVariable><Variables/></ApplicationJob></Jobs>')
    job=root.find('ApplicationJob'); job.find('TargetPath').text=str(output)
    def variable(name,value):
        item=ET.SubElement(job.find('Variables'),'item'); ET.SubElement(ET.SubElement(item,'key'),'string').text=name
        v=ET.SubElement(ET.SubElement(item,'value'),'UrlVariable'); ET.SubElement(v,'VariableType').text='Textual'; ET.SubElement(v,'TextualContent').text=value
    variable('hash',hashlib.sha256(b'package').hexdigest()); variable('primary',base+'/denied'); variable('mirror',base+'/valid')
    def run(command,*args,expected=0):
        p=subprocess.run(['dotnet',str(DLL),command,str(db),*args],capture_output=True,text=True,timeout=20)
        assert p.returncode==expected,p
        return p.stdout+p.stderr
    def configure(text):
        job.find('FixedDownloadUrl').text=text; ET.ElementTree(root).write(db)
    configure('{primary} / {mirror}'); log=run('update-profile'); assert 'Trying mirror' in log and output.read_bytes()==b'package',log
    output2=folder/'explicit.bin'; configure(base+'/corrupt / '+base+'/valid'); log=run('download','Mirror',str(output2)); assert 'Trying mirror' in log and output2.read_bytes()==b'package',log
    configure('{missing} / '+base+'/valid'); assert 'Trying mirror' in run('preview-target','Mirror')
    configure(base+'/valid / '+base+'/absent'); output3=folder/'lazy.bin'; before=hits['/absent']; run('download','Mirror',str(output3)); assert hits['/absent']==before
    configure(base+'/absent / '+base+'/denied'); run('download','Mirror',str(output3),expected=1); assert output3.read_bytes()==b'package'
    print('PASS: lazy mirror resolution, 403 fallback, checksum fallback, missing source, all-failed preservation')
    server.shutdown()
