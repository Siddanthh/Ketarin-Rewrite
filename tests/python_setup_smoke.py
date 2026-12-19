"""Python setup and converted file operation safety (temporary synthetic jobs only)."""
from pathlib import Path
import os, subprocess, tempfile, xml.etree.ElementTree as ET
dll=Path(__file__).resolve().parents[1]/'Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll'
xsi='{http://www.w3.org/2001/XMLSchema-instance}type'
with tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parent) as tmp:
 root=Path(tmp); env=os.environ.copy(); env['KETARIN_SHARED_VARIABLES']=str(root/'globals.xml')
 package=root/'fixture.bin'; package.write_bytes(b'payload')
 path=root/'jobs.xml'; doc=ET.Element('Jobs')
 job=ET.SubElement(doc,'ApplicationJob',Guid='11111111-1111-1111-1111-111111111111')
 ET.SubElement(job,'Name').text='Python fixture'; ET.SubElement(job,'PreviousLocation').text=str(package)
 setup=ET.SubElement(job,'SetupInstructions'); step=ET.SubElement(setup,'SetupInstruction',{xsi:'CustomSetupInstruction'})
 ET.SubElement(step,'Type').text='Python'
 code=ET.SubElement(step,'Code'); code.text='from pathlib import Path\nimport os\np = Path(os.environ["KETARIN_FILE"])\nassert p == Path(r"{file}")\np.with_name("installed.bin").write_bytes(p.read_bytes())\nprint("Python setup succeeded")'
 def invoke(expected=0):
  ET.ElementTree(doc).write(path,encoding='utf-8')
  p=subprocess.run(['dotnet',str(dll),'setup',str(path),'Python fixture',str(package),'--execute'],capture_output=True,text=True,env=env,timeout=40)
  assert p.returncode==expected,p
  return p
 p=invoke(); assert (root/'installed.bin').read_bytes()==b'payload'; assert 'Python setup succeeded' in p.stdout
 code.text='raise SystemExit(7)'; p=invoke(1); assert 'exit code 7' in p.stdout+p.stderr
 setup.remove(step)
 step=ET.SubElement(setup,'SetupInstruction',{xsi:'DeletePathInstruction'})
 ET.SubElement(step,'Source').text=str(package)
 ET.SubElement(step,'SourceKind').text='Directory'
 p=invoke(1); assert package.exists(),p
 print('PASS: Python setup, output, variable expansion, nonzero exit, converted file type guard.')
