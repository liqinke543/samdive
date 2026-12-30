from run import *
from evidence import members,compiler,signers,stats,warnings,safe
import io,zipfile,xml.etree.ElementTree as ET
import shlex

src=(D.parent/'ci.ps1').read_text()
observed=instrument(src)
for line in src.splitlines():
    assert line in observed
for v in ['$stage="$run/package"','"$run/check"','"$run/Samdive.msix"','"$run/feed"','"$PSScriptRoot/$run/nuget"','"$PSScriptRoot/$run/locked"']:
    assert v in src
assert observed.count('$rc=$LASTEXITCODE')==1
try:instrument(src.replace('& $Tool @Arguments',''))
except ValueError:pass
else:raise AssertionError()
assert len(ET.parse(D/'capture.targets').findall('Target'))==2
assert 'PublishSamdiveResources' in (D.parent/'App/Samdive.csproj').read_text()
cmd='dotnet exec "C:/Program Files/csc.dll" /out:obj/Samdive.dll /target:winexe App.g.cs "more files/Desk.g.cs"'
assert list(compiler([cmd],shlex.split))==[('obj/Samdive.dll',['App.g.cs','more files/Desk.g.cs'])]
assert not list(compiler([cmd.replace('obj/Samdive','obj/Other')],shlex.split))
assert len(list(compiler([cmd,cmd],shlex.split)))==2
assert safe('C:/Users/test')=='redacted'
assert signers('Subject Name: CN=Microsoft Corporation\n SHA256 hash: '+'a'*64)['certificates']==['a'*64]
assert warnings('MakePri warning PRI123: conflict')['conflicts']==1
assert stats(ET.fromstring('<ResourceMap name="App"><ResourceMapSubtree name="Microsoft.UI.Xaml"><NamedResource name="Key"><Candidate><Qualifier name="Scale"/></Candidate></NamedResource></ResourceMapSubtree></ResourceMap>'))==[dict(name='App',entries=1,walked=1,top=['Microsoft.UI.Xaml'],xamlOrControls=1,qualifiers=['Scale'])]
def archive(name,data):
    b=io.BytesIO()
    with zipfile.ZipFile(b,'w') as z:z.writestr(name,data)
    return b.getvalue()
data=archive('x64.msix',archive('A.pri',b'fixture'))
with zipfile.ZipFile(io.BytesIO(data)) as z:
    row,=members(z,{'A.pri':(7,hashlib.sha256(b'fixture').hexdigest())})
    assert row['device'] and row['members']==('x64.msix','A.pri')
# Keep return codes separate. A resource exit 2 can never clear another failure.
class Memory(Job):
    def save(self):pass
m=Memory('control',D)
m.cmd('bad',[sys.executable,'-c','raise SystemExit(7)'],D)
m.cmd('missing',[sys.executable,'-c','raise SystemExit(2)'],D,expected=2)
m.cmd('ok',[sys.executable,'-c','pass'],D)
assert m.data['exits']==dict(bad=7,missing=2,ok=0) and m.data['failures']==['bad']
assert m.data['approval']=='UNVERIFIED'

from evidence import select_final,profile,delta
assert "[version]$PreviousVersion='0.1.2.0'\nAssert-PreviousVersion" in observed
def choose(lines):
    return select_final(list(compiler(lines,shlex.split,True)),D,(D/'obj/Samdive.dll').resolve(),[])
first=cmd.replace('obj/','temporary/').replace('App.g.cs','App.g.i.cs')
assert choose([first,cmd])==choose([cmd,first])==choose([cmd,cmd+' (TaskId:15)'])
for bad in ([first],[cmd,cmd+' /define:OTHER'],[cmd,cmd.replace('Desk.g.cs','Desk.g.i.cs')]):
    try:choose(bad)
    except ValueError:pass
    else:raise AssertionError('ambiguous or absent final Csc')
xml='<NamedResource><Candidate type="String" index="1"><Qualifier name="Language" value="zh-CN"/><Value>hello</Value></Candidate></NamedResource>'
def sample(s):
    return profile(ET.fromstring(s),{'candidate':lambda node,_:'xml:'+hashlib.sha256(node.findtext('Value').encode()).hexdigest()},None)
before=sample(xml)
attr=delta(before,sample(xml.replace('index="1"','index="2"')))
assert attr['changed']==['attributes'] and attr['changedAttributes']==['index']
assert 'data' in delta(before,sample(xml.replace('hello','world')))['changed']
assert 'qualifiedData' in delta(before,sample(xml.replace('zh-CN','en-US')))['changed']
assert not delta(before,sample('<NamedResource/>'))['decodedComparable']
assert set(PATCH)=={'control','styles','pri','controls','sdk','single04'}
assert PATCH['sdk'] is None
assert 'AppxGeneratePriEnabled=true' in observed
from evidence import sdk_source
class Empty:
    data={}
    home=D
try:sdk_source(Empty())
except ValueError:pass
else:raise AssertionError('absent SDK index')

from evidence import framework_path,sources_ok,boundary
from publication import inventory
def reject(fn,*args):
    try:fn(*args)
    except ValueError:return
    raise AssertionError('incorrect acceptance')
assert not any(framework_path(p) for p in [('Controls',),('other','Controls'),('prefix','Microsoft.UI.Xaml','key'),('Microsoft.UI.Xaml',)])
assert framework_path(('Microsoft.UI.Xaml','key'))
msg=b'Files/App.xbf -> App.xbf, Files/Desk.xbf -> Desk.xbf\nUNVERIFIED untrusted inventory\n'
assert boundary(2,msg,'untrusted inventory') and not boundary(1,msg,'untrusted inventory')
assert not boundary(2,msg.splitlines()[1],'untrusted inventory')
assert not boundary(2,msg,'unreadable SDK evidence')
cert=['1'*64]
matches=['official']
n=dict(signature=dict(exit=0,certificates=cert),official=True,locked=True,feed=True,
       pri=[dict(name='a',size=1,sha256='b',device=True)])
d=dict(nuget=dict(official=n),framework=dict(a=dict(originalMatches=matches)))
sources_ok(d,{'a':(1,'b')})
cert.clear()
reject(sources_ok,d,{'a':(1,'b')})
cert.append('1'*64)
matches.clear()
reject(sources_ok,d,{'a':(1,'b')})
def test_inventory(extra,content=b"MZ"):
    b=io.BytesIO()
    with zipfile.ZipFile(b,'w') as z:
        for f in ('AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml','Samdive.exe','resources.pri',extra):
            if f:z.writestr(f,content if f==extra else b'MZ')
        z.writestr('UNVERIFIED.txt','UNVERIFIED 测试包，未经真机验证。')
    with zipfile.ZipFile(b) as z:inventory(z)
test_inventory(None)
for f in ('a.cs','a.CER','a.pdb','a.key','a.pfx','a.pem.dll','../a.dll','samdive.exe','nested.zip'):
    reject(test_inventory,f)
from select_tree import choice
from signing_map import FROZEN,APP,XAML,keyset
from publication import before_sign
def ready(k):
    digest=('a' if k=='control' else 'b')*64
    m=dict(file=dict(sha256=digest),maps=[dict(name=APP,entries=5,walked=5,top=['Files',XAML],xamlOrControls=3)],frameworkPaths='f'*64)
    ref=dict(maps=[dict(name=APP,entries=3,walked=3,top=[XAML],xamlOrControls=3)],frameworkPaths='f'*64)
    return ('success',dict(tree=k,finished=True,failures=[],approval='UNVERIFIED',pins='matched',lockVerified=True,
        unpackedVersion='0.1.3.0',gateStage='payload-checked-no-approval',decodedFrameworkKeys=['e'*64],frameworkInputs=dict(FROZEN),
        nativeGateStage='native-payload-checked-no-approval',maps={'framework-reference':ref,'native':m,'native-unpacked':m,'unpacked':m},
        exits={'resourceGate':2,'native-resourceGate':2,'native-boundary':2},
        testPackage=dict(variant=k,sha256='a'*64,mainPRI=digest,purpose='unsigned-device-test-only')))
rows={k:ready(k) for k in ('control','controls','sdk')}
assert choice(rows)['selected']=='sdk'
rows['sdk'][1]['decodedFrameworkKeys']=[]
assert choice(rows)['selected']=='controls'
rows['sdk']=('failure',{})
assert choice(rows)['selected']=='controls'
rows['controls']=('failure',{})
assert choice(rows)['selected']=='none'

from copy import deepcopy
from evidence import keys
for k in ('controls','sdk'):
    row=ready(k)
    pair={'controls':('failure',{}),'sdk':('failure',{}),k:row}
    decision=choice(pair)
    assert decision['selected']==k
    before_sign(row[1],decision)
    for defect in ('pages','decode','deep','walk','duplicate','missing','count','path','frozen','reference'):
        broken=deepcopy(row)
        r=broken[1]
        m=r['maps']['native-unpacked' if k=='sdk' else 'unpacked']
        a=m['maps'][0]
        if defect=='pages':a.update(entries=2,walked=2,xamlOrControls=0,top=['Files'])
        if defect=='decode':r['decodedFrameworkKeys']=[]
        if defect=='deep':a['top']=['Files','Container']
        if defect=='walk':a['walked']=4
        if defect=='duplicate':m['maps'].append(a)
        if defect=='missing':del r['maps']['framework-reference']
        if defect=='count':a.update(entries=6,walked=6)
        if defect=='path':m['frameworkPaths']='0'*64
        if defect=='frozen':r['frameworkInputs']={}
        if defect=='reference':r['maps']['framework-reference']['maps'][0]['entries']=0
        assert choice(dict(pair,**{k:broken}))['selected']=='none'
        try:before_sign(r,decision)
        except (ValueError,KeyError):pass
        else:raise AssertionError(defect)
    changed=deepcopy(row[1])
    changed['maps']['native-unpacked' if k=='sdk' else 'unpacked']['maps'][0]['qualifiers']=['Language']
    reject(before_sign,changed,decision)
xml='<ResourceMap name="Samdive.Windows.Test"><ResourceMapSubtree name="Microsoft.UI.Xaml"><NamedResource name="A"/></ResourceMapSubtree></ResourceMap>'
deep=xml.replace('<ResourceMapSubtree','<ResourceMapSubtree name="Other"><ResourceMapSubtree').replace('</ResourceMap>','</ResourceMapSubtree></ResourceMap>')
assert stats(ET.fromstring(deep))[0]['xamlOrControls']==0
assert keyset(ET.fromstring(xml),keys,set())!=keyset(ET.fromstring(deep),keys,set())
from evidence import path_delta
assert PATCH['single04']=='04-controls-pri.patch'
assert 'ProjectPriFullPath' in (D/'capture.targets').read_text()
assert 'ProjectPriFileName=resources.pri' in observed
delta_paths=path_delta(ET.fromstring(deep),ET.fromstring(xml))
assert delta_paths==dict(extra=['Other/Microsoft.UI.Xaml/A'],missing=['Files/App.xbf','Files/Desk.xbf','Microsoft.UI.Xaml/A'])
assert choice({'single04':ready('single04'),'controls':('failure',{}),'sdk':('failure',{})})['selected']=='none'

from publication import XML_RUNTIME
import struct
pe=bytearray(512)
pe[:2]=b'MZ'
struct.pack_into('<I',pe,60,128)
pe[128:132]=b'PE\0\0'
struct.pack_into('<HHH',pe,148,240,0x2000,0x20b)
struct.pack_into('<I',pe,260,16)
struct.pack_into('<II',pe,376,4096,72)
for name in XML_RUNTIME:
    test_inventory(name,pe)
    reject(test_inventory,name)
for name in ('Bad.Xml.dll','System.Xml.xml','other/System.Xml.dll','System.Xml.key.dll','System.Xml.pdb.dll'):
    reject(test_inventory,name,pe)

from publication import display,name_rule
assert display('C:/Users/example/secrets.pfx')=='[unsafe-path]'
assert display('../private.pem')=='[unsafe-path]'
assert display('Pilot/System.Xml.dll')=='Pilot/System.Xml.dll'
bad_names=['readme.cs','nested/app.pdb','source.cpp','test.key','cert.cer','test.pfx','mystery.xyz',
           'fake.xml.dll','private.pem','danger.ps1','foo.csproj','cert.crt','unknown.json']
buf=io.BytesIO()
with zipfile.ZipFile(buf,'w') as z:
    for name in bad_names:z.writestr(name,b'bad')
with zipfile.ZipFile(buf) as z:
    errors=[]
    reject(inventory,z,errors)
    assert set(bad_names)<={r['path'] for r in errors}
    assert all({'stage','label','reason','path','type'}<=set(r) for r in errors)
m=Memory('sdk',D)
m.cmd('bad',[sys.executable,'-c','raise SystemExit(7)'],D)
assert m.data['failureDetails'][0]['type']=='CommandExit'
m.data.update(nativeGateStage='map-and-pages',nativeMapError='Files/App.xbf')
m.attempt('testPackage',lambda:need(False))
assert m.data['failureDetails'][-1]['path']=='Files/App.xbf'
assert m.data['failureDetails'][-1]['type']=='ValueError'
from publication import canonical
assert canonical('%5BContent_Types%5D.xml')=='[Content_Types].xml'
for n in ['bad%2epfx.dll','a%2fb.exe','a%5Cb.dll','x%2520.dll','x%2e%2e/file.png']:
    assert name_rule(canonical(n))
for n in ['AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml','Assets/Square44.png','Assets/Square150.png',
          'Assets/StoreLogo.png','WindowsAppRuntime.png','Microsoft.UI.Xaml/Assets/NoiseAsset_256x256_PNG.png',
          'Microsoft.UI.Xaml/Assets/map.html','Microsoft.ui.xaml.dll','Microsoft.UI.Xaml.Controls.dll',
          'Microsoft.WindowsAppRuntime.dll','Bootstrap.dll','Bootstrap.Net.dll','MRM.dll',
          'Microsoft.Windows.ApplicationModel.Resources.dll','coreclr.dll','Pilot/coreclr.dll','Samdive.exe',
          'Samdive.dll','SamdiveGate.dll','App.xbf','Desk.xbf','resources.pri',*FROZEN]:
    assert not name_rule(n)
from publication import ASSETS,MUI,WORKLOADS
assert len(MUI)==172 and len(WORKLOADS)==6 and len(ASSETS)==179
for name in ASSETS:assert name_rule(name) is None
for name in ('misc/Microsoft.ui.xaml.dll.mui','zh-CN/Other.dll.mui','folder/zh-CN/Microsoft.ui.xaml.dll.mui',
             'workloads.new.json','x/workloads.365.json','workloads.j32.json.dll.pfx','map.html',
             'Microsoft.UI.Xaml/Assets/other.html','AppxSignature.p7x','AppxMetadata/CodeIntegrity.cat'):
    reject(test_inventory,name)
assets={}
with zipfile.ZipFile(io.BytesIO(archive('x64.msix',archive('zh-CN/Microsoft.ui.xaml.dll.mui',b'MZ')))) as z:
    assert not list(members(z,{},assets=assets))
    assert assets=={'zh-CN/Microsoft.ui.xaml.dll.mui':[hashlib.sha256(b'MZ').hexdigest()]}

from sign_checks import differences,verify,ROOT,summary
base_files={'AppxBlockMap.xml':'aaa','[Content_Types].xml':'bbb','Samdive.dll':'ccc'}
sig_files={'AppxSignature.p7x':'sig','AppxMetadata/CodeIntegrity.cat':'cat'}
for extra in ({},sig_files,*({k:v} for k,v in sig_files.items())):
    assert not differences(base_files,{**base_files,**extra})
for other in ('AppxMetadata/Other.cat','AppxMetadata/codeintegrity.cat','dir/AppxSignature.p7x','extra.dll'):
    assert differences(base_files,{**base_files,**sig_files,other:'x'})==[dict(path=other,reason='added')]
diff=summary(dict(before=base_files,after={'AppxBlockMap.xml':'wrong','[Content_Types].xml':'wrong','X':'extra'}))
assert not diff['ok'] and {i['path']:i['reason'] for i in diff['differences']}=={
    'AppxBlockMap.xml':'changed','[Content_Types].xml':'changed','Samdive.dll':'missing','X':'added','AppxSignature.p7x':'missing'}
assert differences(sig_files,{})
assert verify(0,'','Valid','')
for root in ('0x800B0109','CERT_E_UNTRUSTEDROOT',ROOT,'WinVerifyTrust returned error: 0x800B0109\n'+ROOT):
    assert verify(1,'File: <package>\nSignTool Error: '+root+'\nNumber of errors: 1','NotTrusted',ROOT)
for reason in ('','0x80096010','0x800B0100','0x800B0101','0x800B0110','unknown',ROOT+'\nNumber of errors: 2',
               'CERT_E_UNTRUSTEDROOT\nSignTool Error: invalid digest','0x800B0109 plus 0x80096010'):
    assert not verify(1,reason,'Valid','')
for status in ('NotSigned','HashMismatch','NotSupportedFileFormat','Incompatible'):
    assert not verify(1,ROOT,status,ROOT)
assert not verify(2,ROOT,'Valid','') and not verify(1,ROOT,'UnknownError','expired')
assert 'Users' not in summary(dict(code=1,text='C:/Users/example',status='Valid',message=''))['text']

# Compare all four legal additions separately from the mandatory signature.
for extra in ({},sig_files,*({k:v} for k,v in sig_files.items())):
    checked=summary(dict(before=base_files,after={**base_files,**extra}))
    assert checked['ok']==('AppxSignature.p7x' in extra)
    if not checked['ok']:assert checked['differences']==[dict(path='AppxSignature.p7x',reason='missing')]
assert not summary(dict(before=base_files,after={**base_files,'appxsignature.p7x':'fake'}))['ok']

# Three successful forms, then the eight rejection categories from review.
header='File: <package>\r\nIndex  Algorithm  Timestamp\r\n========================================\r\n'
error='SignTool Error: '+ROOT.replace('root certificate','root\r\n\tcertificate')
count='\r\nNumber of errors: 1'
ok_samples=[error+count,header+error+count,header+'0  sha256  None\r\n'+error+count]
bad_samples=[error+'\n'+error,'SignTool Error: 0x80096010','SignTool Error: No signature found.',
             error+'\nNumber of errors: 2','SignTool Warning: warning\n'+error,
             '0x800B0100\n'+error,'SignTool Error: 0x800B0101','']
for status,message in [('Valid',''),('UnknownError',ROOT),('NotTrusted',ROOT)]:
    for text in ok_samples:
        assert verify(1,text,status,message)
        assert not verify(2,text,status,message)
    for text in bad_samples+[ROOT,header+'0 sha256 0x800B0101\n'+error,error+count+count,header+'unknown\n'+error]:
        assert not verify(1,text,status,message)
    for text in bad_samples:assert not verify(1,header+text,status,message)
assert not verify(1,ok_samples[1],'HashMismatch',ROOT)
assert not verify(1,ok_samples[1],'UnknownError','Expired')
