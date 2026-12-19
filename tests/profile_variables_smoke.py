from pathlib import Path
import os, subprocess, tempfile, xml.etree.ElementTree as ET
dll=Path.cwd()/'Ketarin.Cli/bin/Release/net10.0/Ketarin.Cli.dll'
with tempfile.TemporaryDirectory(dir=Path.cwd()/'tests') as tmp:
 root=Path(tmp); env=os.environ.copy(); env['KETARIN_SHARED_VARIABLES']=str(root/'globals.xml')
 def item(parent,name,value):
  i=ET.SubElement(parent,'item'); ET.SubElement(ET.SubElement(i,'key'),'string').text=name
  v=ET.SubElement(ET.SubElement(i,'value'),'UrlVariable'); ET.SubElement(v,'VariableType').text='Textual'; ET.SubElement(v,'TextualContent').text=value
 g=ET.Element('GlobalVariables'); item(g,'scope','shared'); item(g,'globalonly','global-only'); ET.ElementTree(g).write(env['KETARIN_SHARED_VARIABLES'])
 def fixture(profile,job_override,customized,legacy):
  doc=ET.Element('Jobs',{'{urn:ketarin:rewrite}overrideGlobalSettings':str(customized).lower()})
  if legacy is not None: item(ET.SubElement(doc,'GlobalVariables'),'scope',legacy)
  if profile is not None: item(ET.SubElement(doc,'ProfileVariables'),'scope',profile)
  job=ET.SubElement(doc,'ApplicationJob',Guid='11111111-1111-1111-1111-111111111111'); ET.SubElement(job,'Name').text='Fixture'
  if job_override: item(ET.SubElement(job,'Variables'),'scope',job_override)
  path=root/'jobs.xml'; ET.ElementTree(doc).write(path)
  return path
 def test(path,name,expected):
  p=subprocess.run(['dotnet',str(dll),'variable',str(path),'Fixture',name],capture_output=True,text=True,env=env,timeout=20)
  assert p.returncode==0 and p.stdout.strip().endswith(expected),p
 for flag in [False,True]:
  test(fixture('profile',None,flag,'legacy'), 'scope','profile')
  test(fixture('profile','job',flag,'legacy'),'scope','job')
  test(fixture('profile',None,flag,'legacy'),'globalonly','global-only')
 test(fixture(None,None,False,'legacy'),'scope','shared')
 test(fixture(None,None,True,'legacy'),'scope','legacy')
 test(fixture(None,None,False,None),'scope','shared')
 print('Profile scope: precedence, isolation and legacy fallback passed.')
 # Categories override their profile only, including case-insensitive spelling and uncategorized.
 for category,expected in [('Python','category'),('PYTHON','category'),('Other','profile'),('','uncategorized')]:
  path=fixture('profile',None,False,'legacy')
  doc=ET.parse(path); job=doc.find('ApplicationJob'); ET.SubElement(job,'Category').text=category
  scopes=ET.SubElement(doc.getroot(),'CategoryVariables')
  item(ET.SubElement(scopes,'Category',Name='Python'),'scope','category')
  item(ET.SubElement(scopes,'Category',Name=''),'scope','uncategorized')
  doc.write(path); test(path,'scope',expected); test(path,'globalonly','global-only')
  item(ET.SubElement(job,'Variables'),'scope','job'); doc.write(path); test(path,'scope','job')
 print('Category scope: case-insensitive isolation, uncategorized, and job/profile/global precedence passed.')
 # Saved C# changes to an inherited category definition stay in that scope.
 path=fixture('profile',None,False,'legacy')
 doc=ET.parse(path); job=doc.find('ApplicationJob'); ET.SubElement(job,'Category').text='Python'
 item(ET.SubElement(ET.SubElement(doc.getroot(),'CategoryVariables'),'Category',Name='Python'),'scope','category')
 step=ET.SubElement(ET.SubElement(job,'SetupInstructions'),'SetupInstruction',{'{http://www.w3.org/2001/XMLSchema-instance}type':'CustomSetupInstruction'})
 ET.SubElement(step,'Type').text='CS'
 ET.SubElement(step,'Code').text='UrlVariable.GlobalVariables["scope"].TextualContent = "changed-category"; UrlVariable.GlobalVariables.Save();'
 package=root/'package.bin'; package.write_bytes(b'data')
 doc.write(path)
 p=subprocess.run(['dotnet',str(dll),'setup',str(path),'Fixture',str(package),'--execute'],capture_output=True,text=True,env=env,timeout=40)
 assert p.returncode==0,p
 saved=ET.parse(path); assert saved.findtext('CategoryVariables/Category/item/value/UrlVariable/TextualContent')=='changed-category'
 assert saved.findtext('ProfileVariables/item/value/UrlVariable/TextualContent')=='profile'
 assert ET.parse(env['KETARIN_SHARED_VARIABLES']).findtext('item/value/UrlVariable/TextualContent')=='shared'
 print('Category-scoped C# script saves remain isolated.')
