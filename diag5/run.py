"""One job per tree. Only the selected rebuild may be signed."""
import hashlib,json,os,re,subprocess,sys,runpy
from pathlib import Path
from evidence import collect,trial
D=Path(__file__).resolve().parent
BASE='328118778dada2ad168fcf15d572f95a39892a6b'
PARENT='06aad7df083208657c8dee78b1f2228756a83952'
DIAG4='a9ac69f3038964509d3ba53a3f6ec68b65a38977'
PATCH={'sdk':None,'control':None,'styles':'02-desk-styles.patch','pri':'03-sdk-pri.patch','single04':'04-controls-pri.patch','controls':'04-controls-pri.patch'}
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
        self.data=dict(tree=key,approval='UNVERIFIED',exits={},failures=[],failureDetails=[])
        self.save()
    def save(self):
        (self.home/'report.json').write_text(json.dumps(self.data,ensure_ascii=True,indent=1),encoding='ascii')
    def fail(self,label,exc=None):
        stage=self.data.get('nativeGateStage',label) if label.startswith('testPackage-') else label
        code=self.data['exits'].get(label)
        kind=type(exc).__name__ if exc else ('CommandExit' if code is not None else 'CheckFailure')
        path=None
        for prefix in ('missing-or-different-','payload-'):
            if label.startswith(prefix):path=label[len(prefix):]
        if label.startswith(('testPackage','dump-','resourceGate','reference-','manual-target','pageMap','gate-before','frameworkInventory')):
            path='resources.pri'
        if label.startswith(('no-unpacked-version','native-pack','native-unpack')):path='AppxManifest.xml'
        reason=self.data.get('nativeMapError') if stage=='map-and-pages' else None
        if reason in ('Files/App.xbf','Files/Desk.xbf'):path=reason
        line=None
        if exc:
            import traceback
            for frame in traceback.extract_tb(exc.__traceback__):
                if Path(frame.filename).name in ('run.py','evidence.py','signing_map.py','startup_resources.py') and frame.name not in ('need','require','attempt'):
                    line=Path(frame.filename).name+':'+str(frame.lineno)
        self.data['failureDetails'].append(dict(label=label,stage=stage,type=kind,path=path,
            reason=reason or label,exit=code,location=line))
        self.data['failures'].append(label)
        self.save()
    def attempt(self,label,fn,*args):
        try:return fn(*args)
        except Exception as e:self.fail(label+'-'+type(e).__name__,e)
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
        need(git('diag3','rev-parse','HEAD^^^')==BASE)
        need(git('baseDiff','diff','--name-only',BASE,DIAG4)=='.github/workflows/windows.yml')
        need(git('diag4','rev-parse','HEAD^^')==DIAG4)
        diff=git('diag5Diff','diff','--name-only',DIAG4,PARENT).splitlines()
        need(all(f=='.github/workflows/windows.yml' or f.startswith('diag5/') for f in diff))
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
        verify(self.tree,{'sdk':'control','single04':'controls'}.get(self.key,self.key)+'.sha256')
        if self.key in ('single04','controls'):verify(self.tree,'04-only.sha256')
        verify(self.tree,'sdk-pri-gate-preimage.sha256')
        apply('sdk-pri-gate.patch')
        verify(self.tree,'sdk-pri-gate.sha256')
        verify(self.tree,{'sdk':'control','single04':'controls'}.get(self.key,self.key)+'.sha256')
        if self.key=='controls':
            apply('05-three.patch')
            verify(self.tree,'05-three.sha256')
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
        os.environ.update(D5Variant=self.key,D5Root=str(self.home),D5Targets=str(D/'capture.targets'),DOTNET_CLI_UI_LANGUAGE='en-US',VSLANG='1033')
        log=self.cmd('ci.ps1',['pwsh','-NoProfile','-File','ci-observed.ps1'])
        if not (self.tree/'build/unsigned.sha256').is_file():
            self.fail('ci-unsigned-checksum-incomplete')
        self.data['ciErrors']=sorted(set(re.findall(r'\b(?:CS|MSB|NU|PRI|APPX)\d{3,6}\b',log.decode(errors='ignore'))))
        text=log.decode(errors='ignore')
        for level in ('warning','error'):
            self.data[level+'Codes']=sorted(set(re.findall(r'(?i)\b'+level+r'\s+((?:CS|MSB|NU|PRI|APPX)\d{3,6})\b',text)))
        self.data['missingSdkIndexError']='No pre-overwrite SDK application index.' in text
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
    change('Assert-PreviousVersion $PreviousVersion',"[version]$PreviousVersion='0.1.2.0'\nAssert-PreviousVersion $PreviousVersion")
    change('    & $Tool @Arguments',r'''    $label=[IO.Path]::GetFileName($Tool)
    if ($Tool -eq 'dotnet') {
        $label=if ($Arguments[0] -like '*.dll') {'tests-'+$Arguments[1]} else {'dotnet-'+$Arguments[0]}
        if ($Arguments[0] -in 'restore','publish','build') {
            $label+='-'+[IO.Path]::GetFileNameWithoutExtension($Arguments[1])
            if ($Arguments -contains '--locked-mode') { $label+='-locked' }
        }
        if ($Arguments[0] -eq 'nuget') { $label='verify-'+[IO.Path]::GetFileName($Arguments[2]) }
        if ($Arguments[0] -eq 'publish' -and $Arguments[1] -eq 'App/Samdive.csproj') {
            if ($env:D5Variant -eq 'sdk') {
                $Arguments+=@('-p:AppxGeneratePriEnabled=true','-p:ProjectPriFileName=resources.pri','-p:PriIndexName=Samdive.Windows.Test','-p:ProjectPriIndexName=Samdive.Windows.Test','-p:AppxPackageSigningEnabled=false')
            }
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
    pack="Invoke-Checked MakeAppx.exe @('pack','/d',$stage,'/p',\"$run/Samdive.msix\")"
    change(pack, """if ($env:D5Variant -in 'controls','sdk') {
    Set-Content -LiteralPath "$stage/UNVERIFIED.txt" -Encoding utf8NoBOM -Value 'UNVERIFIED 测试包，未经真机验证。'
}
"""+pack)
    return src

if __name__=='__main__':
    j=Job(sys.argv[1],Path(sys.argv[2]).resolve())
    j.attempt('prepare',j.prepare)
    if j.data.get('pins')=='matched':
        j.attempt('tests',j.tests)
        j.attempt('compile',j.build)
        j.attempt('evidence',collect,j)
        if j.key in ('controls','sdk'):
            j.attempt('testPackage',trial,j)
    j.data['finished']=True
    j.save()
    sys.exit(int(bool(j.data['failures'])))
