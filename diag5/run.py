"""One job per tree. Only report.json crosses the runner boundary."""
import hashlib,json,os,re,subprocess,sys,runpy
from pathlib import Path
from evidence import collect
D=Path(__file__).resolve().parent
BASE='328118778dada2ad168fcf15d572f95a39892a6b'
PARENT='a9ac69f3038964509d3ba53a3f6ec68b65a38977'
PATCH={'control':None,'styles':'02-desk-styles.patch','pri':'03-sdk-pri.patch','controls':'04-controls-pri.patch'}
def need(ok):
    if not ok: raise ValueError('unverified')

def verify(where,pin):
    for line in (D/pin).read_text().splitlines():
        h,f=line.split('  ')
        need(hashlib.sha256((where/f).read_bytes()).hexdigest()==h)

class Job:
    def __init__(self,key,home):
        self.home=home
        self.tree=home/'src'
        self.key=key
        self.data=dict(tree=key,approval='UNVERIFIED',exits={},failures=[])
        self.save()
    def save(self):
        (self.home/'report.json').write_text(json.dumps(self.data,ensure_ascii=True,indent=1),encoding='ascii')
    def fail(self,label):
        self.data['failures'].append(label)
        self.save()
    def attempt(self,label,fn,*args):
        try:return fn(*args)
        except Exception as e:self.fail(label+'-'+type(e).__name__)
    def cmd(self,label,args,root=None,expected=0,critical=False):
        try:
            r=subprocess.run(args,cwd=root or self.tree,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
            code=r.returncode
        except OSError:
            code='not-started'
        self.data['exits'][label]=code
        self.save()
        if code!=expected:
            self.fail(label)
            if critical:raise RuntimeError(label)
        return r.stdout if code!='not-started' else b''
    def prepare(self):
        def git(label,*args):
            return self.cmd(label,['git',*args],D.parent,critical=True).decode().strip()
        need(git('parent','show','-s','--format=%P','HEAD')==PARENT)
        need(git('diag3','rev-parse','HEAD^^')==BASE)
        need(git('baseDiff','diff','--name-only',BASE,PARENT)=='.github/workflows/windows.yml')
        verify(D,'pins.sha256')
        self.tree.mkdir()
        # Extract blobs, independent of checkout autocrlf. No workflow or wrappers in test roots.
        for i,f in enumerate(git('files','ls-tree','-r','--name-only',BASE).splitlines()):
            if f=='.github/workflows/windows.yml':continue
            dest=self.tree/f
            dest.parent.mkdir(exist_ok=True,parents=True)
            dest.write_bytes(self.cmd('blob'+str(i),['git','show',BASE+':'+f],D.parent,critical=True))
        def apply(file):
            for op in ['check','apply']:
                self.cmd(op+'-'+file,['git','-c','core.autocrlf=false','apply',*(['--check'] if op=='check' else []),D/file],critical=True)
        apply('01-startup-log.patch')
        verify(self.tree,'control.sha256')
        if PATCH[self.key]:apply(PATCH[self.key])
        verify(self.tree,self.key+'.sha256')
        if self.key=='controls':verify(self.tree,'04-only.sha256')
        verify(self.tree,'sdk-pri-gate-preimage.sha256')
        apply('sdk-pri-gate.patch')
        verify(self.tree,'sdk-pri-gate.sha256')
        verify(self.tree,self.key+'.sha256')
        self.data['pins']='matched'
        self.save()
    def tests(self,windows=True):
        py=[sys.executable,'-B']
        for name in ['audit','mutate','restart_model','pri_layout_tests','controls_map_tests']:
            args=['-c',"import pathlib,runpy;runpy.run_path('Tests/mutate.py',init_globals={'str':pathlib.PurePath.as_posix})"] if name=='mutate' else ['Tests/'+name+'.py']
            self.cmd(name,py+args)
        self.cmd('cli',[sys.executable,'-I','-B','Tests/pri_cli_tests.py',self.home/'fixtures'])
        if windows:
            for name in ['Build','Package']:
                self.cmd(name,['pwsh','-NoProfile','-File','Tests/'+name+'.Tests.ps1'])
    def build(self):
        # Same script directory. Only add instrumentation around commands in a private copy.
        src=instrument((self.tree/'ci.ps1').read_text())
        (self.tree/'ci-observed.ps1').write_text(src)
        os.environ.update(D5Root=str(self.home),D5Targets=str(D/'capture.targets'),DOTNET_CLI_UI_LANGUAGE='en-US',VSLANG='1033')
        log=self.cmd('ci.ps1',['pwsh','-NoProfile','-File','ci-observed.ps1'])
        if not (self.tree/'build/unsigned.sha256').is_file():
            self.fail('ci-unsigned-checksum-incomplete')
        self.data['ciErrors']=sorted(set(re.findall(r'\b(?:CS|MSB|NU|PRI|APPX)\d{3,6}\b',log.decode(errors='ignore'))))
        if (self.home/'codes').exists():
            rows=(self.home/'codes').read_text().splitlines()
            need(all(re.fullmatch(r'[a-zA-Z0-9_.-]+ [0-9-]+',x) for x in rows))
            self.data['commands']=rows
        if (self.home/'line').exists():
            self.data['ciFailureLine']=int((self.home/'line').read_text())
        self.save()

def instrument(src):
    def change(a,b):
        nonlocal src
        need(src.count(a)==1)
        src=src.replace(a,b)
    change('    & $Tool @Arguments',r'''    $label=[IO.Path]::GetFileName($Tool)
    if ($Tool -eq 'dotnet') {
        $label=if ($Arguments[0] -like '*.dll') {'tests-'+$Arguments[1]} else {'dotnet-'+$Arguments[0]}
        if ($Arguments[0] -in 'restore','publish','build') {
            $label+='-'+[IO.Path]::GetFileNameWithoutExtension($Arguments[1])
            if ($Arguments -contains '--locked-mode') { $label+='-locked' }
        }
        if ($Arguments[0] -eq 'nuget') { $label='verify-'+[IO.Path]::GetFileName($Arguments[2]) }
        if ($Arguments[0] -eq 'publish' -and $Arguments[1] -eq 'App/Samdive.csproj') {
            $Arguments+=@("-p:CustomAfterMicrosoftCommonTargets=$env:D5Targets",'-fl',"-flp:logfile=$env:D5Root\app.log;verbosity=diagnostic;encoding=UTF-8")
        }
    }
    if ($Tool -eq 'MakeAppx.exe') { $label+='-'+$Arguments[0] }
    if ($label -like 'tests-*' -and $label -notlike 'tests---gate-*') { $label='tests-suite' }
    & $Tool @Arguments
    $rc=$LASTEXITCODE
    Add-Content "$env:D5Root/codes" "$label $rc"''')
    change('$run="build/run-', '''trap { Set-Content "$env:D5Root/line" $_.InvocationInfo.ScriptLineNumber; break }
$run="build/run-''')
    change('$stage="$run/package"', '''Set-Content "$env:D5Root/sdk" $sdkBin
$stage="$run/package"''')
    return src

if __name__=='__main__':
    j=Job(sys.argv[1],Path(sys.argv[2]).resolve())
    j.attempt('prepare',j.prepare)
    if j.data.get('pins')=='matched':
        j.attempt('tests',j.tests)
        j.attempt('compile',j.build)
        j.attempt('evidence',collect,j)
    j.data['finished']=True
    j.save()
    sys.exit(int(bool(j.data['failures'])))
