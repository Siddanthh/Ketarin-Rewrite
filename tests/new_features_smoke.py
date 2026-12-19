from pathlib import Path
from tempfile import TemporaryDirectory
from subprocess import run
from http.server import ThreadingHTTPServer, BaseHTTPRequestHandler
from threading import Thread
import xml.etree.ElementTree as ET
import zipfile, os, hashlib

DLL = Path(__file__).resolve().parents[1] / 'Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll'
XSI = '{http://www.w3.org/2001/XMLSchema-instance}type'

def cli(*args, expect=0):
    p = run(['dotnet', str(DLL), *map(str,args)], capture_output=True, text=True, timeout=45)
    assert p.returncode == expect, p
    return p.stdout

def variable(job, name, kind, url, expr, attr=None):
    vs = job.find('Variables')
    if vs is None: vs = ET.SubElement(job, 'Variables')
    item = ET.SubElement(vs, 'item')
    ET.SubElement(ET.SubElement(item, 'key'), 'string').text = name
    v = ET.SubElement(ET.SubElement(item, 'value'), 'UrlVariable')
    for n,val in [('VariableType',kind),('Url',url),('SelectorExpression',expr)]: ET.SubElement(v,n).text = val
    if attr: ET.SubElement(v,'SelectorAttribute').text = attr

class Origin(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == '/page':
            data = b'<html><main><div class="other">wrong</div><div id="release"><a class="download selected" href="/test?a=1&amp;b=2"><span>v2.5</span></a><a href="no">No</a></div></main></html>'
        elif self.path == '/json': data = b'{"assets":[{"name":"x86","url":"wrong"},{"name":"x64","url":"https://example.com/file"}]}'
        elif self.path == '/checksums':
            self.server.checksum_requests=getattr(self.server,'checksum_requests',0)+1
            digest='0'*64 if getattr(self.server,'bad_digest',False) else hashlib.sha256(b'version-2').hexdigest()
            data=(digest+' *package-2\n'+'a'*64+' *unrelated-file.zip\n').encode()
        elif self.path == '/version': data = str(self.server.version).encode()
        elif self.path.startswith('/package'): data = ('version-' + str(self.server.version)).encode()
        else: self.send_error(404); return
        self.send_response(200); self.send_header('Content-Length',str(len(data))); self.send_header('ETag',f'"{self.server.version}"'); self.end_headers(); self.wfile.write(data)
    def do_HEAD(self):
        if self.path == '/missing': self.send_error(404); return
        self.send_response(200); self.send_header('Content-Length',str(len('version-'+str(self.server.version)))); self.send_header('ETag',f'"{self.server.version}"'); self.end_headers()

with TemporaryDirectory(dir=Path(__file__).resolve().parent) as tmp, ThreadingHTTPServer(('127.0.0.1',0),Origin) as server:
    os.environ['TEMP']=os.environ['TMP']=tmp
    root=Path(tmp); xml=root/'jobs.xml'; server.version=1
    Thread(target=server.serve_forever,daemon=True).start()
    base=f'http://127.0.0.1:{server.server_port}'
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='11111111-1111-1111-1111-111111111111')
    for n,val in [('Name','Fixture'),('SourceType','FixedUrl'),('FixedDownloadUrl',base+'/package-{version}'),('TargetPath',str(root/'pkg-{version}.bin')),('VersionRetention','All')]: ET.SubElement(job,n).text=val
    variable(job,'link','CssSelector',base+'/page','main > #release a.download[href]:first-child','href')
    variable(job,'label','CssSelector',base+'/page','#release a.download > span')
    variable(job,'json','JsonPath',base+'/json',"$.assets[?(@.name == 'x64')].url")
    variable(job,'json_filter','JsonPath',base+'/json',''); ET.SubElement(job.findall('Variables/item/value/UrlVariable')[-1],'JsonPathExpression').text="$.assets[?(@.name =~ /x64/)].url"
    variable(job,'bad_json','JsonPath',base+'/page','$.tag_name')
    variable(job,'version','RegularExpression',base+'/version',''); ET.SubElement(job.findall('Variables/item/value/UrlVariable')[-1],'Regex').text=r'(\d+)'
    ET.ElementTree(doc).write(xml)
    assert '/test?a=1&b=2' in cli('variable',xml,'Fixture','link')
    assert 'v2.5' in cli('variable',xml,'Fixture','label')
    assert 'https://example.com/file' in cli('variable',xml,'Fixture','json')
    assert 'https://example.com/file' in cli('variable',xml,'Fixture','json_filter')
    bad = run(['dotnet',str(DLL),'variable',str(xml),'Fixture','bad_json'],capture_output=True,text=True,timeout=30)
    assert bad.returncode != 0 and 'did not return valid JSON' in bad.stderr, bad
    cli('update-profile',xml); server.version=2; cli('update-profile',xml)
    saved=ET.parse(xml); j=saved.find('ApplicationJob'); assert j.findtext('DownloadedVersion')=='2'; assert j.findtext('PriorDownloadVersion')=='1'
    assert j.findtext('PriorDownloadFile').endswith('pkg-1.bin')
    assert cli('variable',xml,'Fixture','previousversion').strip().endswith('1')
    assert cli('variable',xml,'Fixture','downloadedversion').strip().endswith('2')
    # historical setup freezes version variables to the selected download
    steps=ET.SubElement(j,'SetupInstructions'); step=ET.SubElement(steps,'SetupInstruction',{XSI:'CopyFileInstruction'}); ET.SubElement(step,'Source').text='{file}'; ET.SubElement(step,'Target').text=str(root/'installed-{downloadedversion}-{previousversion}.bin')
    saved.write(xml); cli('setup',xml,'Fixture',root/'pkg-2.bin','--execute'); assert (root/'installed-2-1.bin').read_bytes()==b'version-2'
    # ZIP with a nonstandard extension, pattern matching and flattening
    archive=root/'package.weird'
    with zipfile.ZipFile(archive,'w') as z:
        z.writestr('Win64/plugin.dll','hello'); z.writestr('Win64/readme.txt','no'); z.writestr('Win32/other.dll','no')
    saved=ET.parse(xml); j=saved.find('ApplicationJob'); j.remove(j.find('SetupInstructions')); steps=ET.SubElement(j,'SetupInstructions'); step=ET.SubElement(steps,'SetupInstruction',{XSI:'ExtractArchiveInstruction'})
    for n,val in [('Archive','{file}'),('Destination',str(root/'extracted')),('Include','Win64/*'),('Exclude','*.txt'),('Flatten','true')]: ET.SubElement(step,n).text=val
    saved.write(xml); cli('setup',xml,'Fixture',archive,'--execute'); assert (root/'extracted/plugin.dll').read_text()=='hello'; assert len(list((root/'extracted').iterdir()))==1
    # 7z archive with an arbitrary extension; test installed external extractor if available.
    import shutil
    if tool := shutil.which('7z.exe'):
        another = root/'compressed.custom'; source = root/'source-for-7z.dll'; source.write_text('7z payload')
        result = run([tool,'a','-t7z',str(another),str(source)],capture_output=True,text=True); assert result.returncode==0,result
        step.find('Destination').text=str(root/'extracted7z'); step.find('Include').text='*.dll'; saved.write(xml)
        cli('setup',xml,'Fixture',another,'--execute'); assert (root/'extracted7z/source-for-7z.dll').read_text()=='7z payload'
    # dependencies reorder the list and reject a single dependent job
    doc=ET.Element('Jobs'); package=root/'payload.bin'; package.write_text('payload')
    for name,guid,priority,dep,source,target in [('B','22222222-2222-2222-2222-222222222222','-10','11111111-1111-1111-1111-111111111111',root/'a.bin',root/'b.bin'),('A','11111111-1111-1111-1111-111111111111','10',None,package,root/'a.bin')]:
        job=ET.SubElement(doc,'ApplicationJob',Guid=guid); ET.SubElement(job,'Name').text=name; ET.SubElement(job,'PreviousLocation').text=str(package); ET.SubElement(job,'InstallOrder').text=priority
        if dep: ET.SubElement(ET.SubElement(job,'InstallDependencies'),'Job').text=dep
        step=ET.SubElement(ET.SubElement(job,'SetupInstructions'),'SetupInstruction',{XSI:'CopyFileInstruction'}); ET.SubElement(step,'Source').text=str(source); ET.SubElement(step,'Target').text=str(target)
    ET.ElementTree(doc).write(xml); cli('save-install-list',xml,'test','B','A'); cli('setup-list',xml,'test','--execute'); assert (root/'b.bin').read_text()=='payload'
    cli('setup',xml,'B',package,'--execute',expect=1)
    # File instructions only act on explicitly created fixtures under this temporary root.
    fixture=(root/'file-actions').resolve(); assert fixture.is_relative_to(root.resolve()); fixture.mkdir()
    source=fixture/'language'; source.mkdir(); (source/'English.ini').write_text('keep'); (source/'French.ini').write_text('remove')
    (source/'README.txt').write_text('move'); nested=source/'nested'; nested.mkdir(); (nested/'German.ini').write_text('remove')
    destination=fixture/'moved'; exact=fixture/'empty-folder'; exact.mkdir()
    assert all(path.resolve().is_relative_to(fixture) for path in [source,destination,exact,nested])
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='33333333-3333-3333-3333-333333333333'); ET.SubElement(job,'Name').text='File operations'
    steps=ET.SubElement(job,'SetupInstructions')
    def add_instruction(kind, **fields):
        step=ET.SubElement(steps,'SetupInstruction',{XSI:kind+'Instruction'})
        for name,value in fields.items(): ET.SubElement(step,name).text=str(value)
        return step
    add_instruction('DeletePath',Source=source,Include='*.ini',Exclude='English.ini',Recursive='true')
    add_instruction('MovePath',Source=source,Target=destination,Include='*.txt')
    add_instruction('DeletePath',Source=exact)
    ET.ElementTree(doc).write(xml)
    cli('setup',xml,'File operations',package)
    assert (source/'French.ini').exists() and exact.exists()
    cli('setup',xml,'File operations',package,'--execute')
    assert (source/'English.ini').exists() and not (source/'French.ini').exists() and not (nested/'German.ini').exists()
    assert (destination/'README.txt').read_text()=='move' and not (source/'README.txt').exists() and not exact.exists()
    # Only preview task/service actions, never change the host's services or tasks.
    steps.clear(); add_instruction('ScheduledTask',TaskName=r'\KetarinTest\NoSuchTask',Action='Disable')
    add_instruction('WindowsService',ServiceName='KetarinTestNoSuchService',Action='Restart')
    ET.ElementTree(doc).write(xml)
    preview=cli('setup',xml,'File operations',package); assert 'Disable scheduled task' in preview and 'Restart Windows service' in preview
    assert 'unsupported setup instruction' not in cli('audit',xml)
    # Real final HTTP failures, persistence, and reset on successful update.
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='44444444-4444-4444-4444-444444444444')
    for name,value in [('Name','Health fixture'),('FixedDownloadUrl',base+'/missing'),('TargetPath',str(root/'health.bin'))]: ET.SubElement(job,name).text=value
    ET.ElementTree(doc).write(xml)
    for n in range(1,4):
        cli('update-profile',xml,expect=1)
        health=ET.parse(xml).find('ApplicationJob/JobHealth'); assert health is not None and health.get('failures')==str(n) and health.get('status')=='404', ET.tostring(health)
    audit=cli('audit',xml); assert '3 consecutive failed' in audit and 'possible dead or outdated URL' in audit, audit
    saved=ET.parse(xml); saved.find('ApplicationJob/FixedDownloadUrl').text=base+'/package-2'; saved.write(xml)
    cli('update-profile',xml)
    assert ET.parse(xml).find('ApplicationJob/JobHealth').get('failures')=='0'
    assert 'possible dead or outdated URL' not in cli('audit',xml)
    # Registry actions are previewed without changing the system registry.
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='55555555-5555-5555-5555-555555555555')
    ET.SubElement(job,'Name').text='Registry fixture'; steps=ET.SubElement(job,'SetupInstructions')
    add_instruction('Registry',Action='Set value',Hive='HKEY_CURRENT_USER',RegistryKey=r'Software\KetarinTestFixture',ValueName='Example',ValueType='DWORD',ValueData='0x1',RegistryView='64-bit')
    ET.ElementTree(doc).write(xml)
    assert 'Set value:' in cli('setup',xml,'Registry fixture',package)
    assert 'unsupported setup instruction' not in cli('audit',xml)
    # Generic checksums match the original server filename, not a renamed local destination.
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='66666666-6666-6666-6666-666666666666')
    destination=root/'renamed-file.bin'
    for name,value in [('Name','Checksum fixture'),('FixedDownloadUrl',base+'/package-2'),('TargetPath',str(destination)),
                       ('VerifyChecksumUrl','true'),('ChecksumUrl',base+'/checksums')]: ET.SubElement(job,name).text=value
    ET.ElementTree(doc).write(xml)
    cli('update-profile',xml); assert destination.read_bytes()==b'version-2'
    assert 'matches the expected checksum' in cli('check',xml,'Checksum fixture')
    server.bad_digest=True
    assert 'checksum differs' in cli('check',xml,'Checksum fixture')
    assert 'checksum mismatch' in cli('update-profile',xml,expect=1).lower()
    assert destination.read_bytes()==b'version-2'
    server.bad_digest=False
    saved=ET.parse(xml); saved.find('ApplicationJob/VerifyChecksumUrl').text='false'; saved.write(xml)
    old_count=server.checksum_requests; cli('check',xml,'Checksum fixture')
    assert server.checksum_requests==old_count
    # Public MEGA link parsing, without transmitting real links or requiring a downloaded component.
    doc=ET.Element('Jobs'); job=ET.SubElement(doc,'ApplicationJob',Guid='77777777-7777-7777-7777-777777777777')
    for name,value in [('Name','Mega fixture'),('FixedDownloadUrl','https://mega.nz/file/Fake1234#fakekey'),('TargetPath',str(root/'mega.bin'))]: ET.SubElement(job,name).text=value
    ET.ElementTree(doc).write(xml)
    assert 'https://mega.nz/file/Fake1234' in cli('resolve',xml,'Mega fixture')
    job.find('FixedDownloadUrl').text='https://mega.nz/folder/Fake1234#fakekey'; ET.ElementTree(doc).write(xml)
    cli('resolve',xml,'Mega fixture',expect=1)
    server.shutdown()
print('PASS: registry preview, generic checksum verification, mismatch preservation, opt-in disabled behavior, MEGA link parsing')
print('PASS: file actions, task/service previews, health counts, dead URL detection and recovery')
print('PASS: JSONPath filters, CSS selectors and attribute decoding, previous/downloaded version tracking and retained setup snapshot, renamed ZIP extraction, dependency ordering and missing prerequisite protection')
