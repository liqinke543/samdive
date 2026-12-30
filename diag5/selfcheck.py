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
