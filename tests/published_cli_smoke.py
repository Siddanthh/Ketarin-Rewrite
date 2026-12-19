"""Smoke test legacy switches through both executables in a published Windows distribution."""
import os
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET

root = Path(os.environ.get('KETARIN_TEST_PUBLISH_DIR', Path(__file__).resolve().parents[1] / 'artifacts' / 'publish'))
with TemporaryDirectory() as scratch:
    folder = Path(scratch)
    env = {**os.environ, 'KETARIN_UI_PREFERENCES': str(folder / 'preferences.json')}
    for exe in ('Ketarin.Desktop.exe', 'Ketarin.Cli.exe'):
        db = folder / (exe + '.xml')
        imported = folder / 'import.xml'
        imported.write_text('<Jobs><ApplicationJob Guid="9a7089ef-b9cb-424f-8689-17440798b2cc"><Name>Fixture</Name><Enabled>false</Enabled></ApplicationJob></Jobs>')
        def run(*args, code=0):
            result = subprocess.run([str(root / exe), *map(str,args)], capture_output=True, text=True, timeout=25, env=env)
            assert result.returncode == code, result
            return result.stdout + result.stderr
        run('-database', db, '-import', imported, '-clear')
        target = folder / (exe + '.export.xml')
        assert 'Exported 1 job(s)' in run(f'/database={db}', '-export', target)
        assert ET.parse(target).findtext('ApplicationJob/Name') == 'Fixture'
        saved = folder / 'saved.bin'
        saved.write_bytes(b'fixture')
        run(f'/database={db}', '/update', '/appguid=9a7089ef-b9cb-424f-8689-17440798b2cc', f'/PreviousLocation={saved}')
        assert ET.parse(db).findtext('ApplicationJob/PreviousLocation') == str(saved)
        log = folder / (exe + '.log')
        assert 'Completed' in run(f'/database={db}', '/silent', '/appname=NoSuchJob', f'/log={log}')
        assert 'Completed' in log.read_text()
        assert 'Unknown legacy command-line argument' in run(f'/database={db}', '/silent', '/unknown-switch', code=1)
        print('PASS:', exe, 'import, export, previous location, silent filter, log, invalid option')

# Exercise the actual silent update path, not just empty-filter selection.
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread
class Origin(BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header('Content-Length', '7')
        self.end_headers()
        self.wfile.write(b'fixture')
    def do_HEAD(self):
        self.send_response(200)
        self.send_header('Content-Length', '7')
        self.end_headers()
with ThreadingHTTPServer(('127.0.0.1', 0), Origin) as server, TemporaryDirectory() as scratch:
    Thread(target=server.serve_forever, daemon=True).start()
    folder = Path(scratch)
    output = folder / 'fixture.bin'
    db = folder / 'jobs.xml'
    source = f'http://127.0.0.1:{server.server_port}/fixture.bin'
    doc = ET.Element('Jobs')
    for name, category in [('Fixture', 'Bins'), ('Excluded', 'Other')]:
        job = ET.SubElement(doc, 'ApplicationJob')
        for key, value in [('Name', name), ('Category', category), ('FixedDownloadUrl', source), ('TargetPath', str(output if name=='Fixture' else folder/'excluded.bin')), ('Enabled', 'true')]:
            ET.SubElement(job, key).text = value
    ET.ElementTree(doc).write(db)
    result = subprocess.run([str(root / 'Ketarin.Cli.exe'), f'/database={db}', '-silent', '-category=bins', '-appname=Fix*'], capture_output=True, text=True, timeout=25, env=env)
    assert result.returncode == 0, result
    assert output.read_bytes() == b'fixture' and not (folder/'excluded.bin').exists(), result
    print('PASS: packaged CLI silent download with case-insensitive category and wildcard name filters')
    server.shutdown()

