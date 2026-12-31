"""Last pre-upload check. Unknown payload types require review."""
from pathlib import Path
import hashlib,json,re,sys,zipfile
from collections import Counter
import shutil,os
def need(ok):
    if not ok:raise ValueError("Package check failed")
def filehash(p):
    with p.open("rb") as f:
        h=hashlib.sha256()
        for part in iter(lambda:f.read(1<<20),b""):h.update(part)
        return h.hexdigest()


# Xml is a namespace component in these runtime assemblies, not a file suffix.
XML_RUNTIME=frozenset(prefix+stem+'.dll' for prefix in ('','Pilot/') for stem in (
    'System.Xml','System.Xml.Linq','System.Xml.ReaderWriter','System.Xml.Serialization',
    'System.Xml.XDocument','System.Xml.XmlDocument','System.Xml.XmlSerializer',
    'System.Xml.XPath','System.Xml.XPath.XDocument','System.Private.Xml','System.Private.Xml.Linq',
    'System.Runtime.Serialization.Xml','System.Security.Cryptography.Xml'))

def managed_header(head):
    # Check PE DLL flag and the CLI directory in PE32/PE32+ optional headers.
    def number(offset,size):return int.from_bytes(head[offset:offset+size],'little')
    pe=number(60,4)
    need(head.startswith(b'MZ') and pe>=64 and head[pe:pe+4]==b'PE\0\0' and number(pe+22,2)&0x2000)
    opt=pe+24
    magic=number(opt,2)
    need(magic in (0x10b,0x20b))
    directories=opt+(96 if magic==0x10b else 112)
    cli=directories+14*8
    need(cli+8<=min(len(head),opt+number(pe+20,2)) and number(directories-4,4)>=15)
    need(number(cli,4)>0 and number(cli+4,4)>=72)

SPECIAL={'AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml',
         'Microsoft.UI.Xaml/Assets/map.html','UNVERIFIED.txt'}
REQUIRED={'AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml',
          'Samdive.exe','resources.pri','UNVERIFIED.txt'}

LANGUAGES="""af-ZA am-ET ar-SA as-IN az-Latn-AZ bg-BG bn-IN bs-Latn-BA ca-ES ca-Es-VALENCIA cs-CZ cy-GB da-DK de-DE el-GR en-GB en-us es-ES es-MX et-EE eu-ES fa-IR fi-FI fil-PH fr-CA fr-FR ga-IE gd-gb gl-ES gu-IN he-IL hi-IN hr-HR hu-HU hy-AM id-ID is-IS it-IT ja-JP ka-GE kk-KZ km-KH kn-IN ko-KR kok-IN lb-LU lo-LA lt-LT lv-LV mi-NZ mk-MK ml-IN mr-IN ms-MY mt-MT nb-NO ne-NP nl-NL nn-NO or-IN pa-IN pl-PL pt-BR pt-PT quz-PE ro-RO ru-RU sk-SK sl-SI sq-AL sr-Cyrl-BA sr-Cyrl-RS sr-Latn-RS sv-SE ta-IN te-IN th-TH tr-TR tt-RU ug-CN uk-UA ur-PK uz-Latn-UZ vi-VN zh-CN zh-TW""".split()
MUI=frozenset(lang+'/'+dll for lang in LANGUAGES for dll in
    ('Microsoft.UI.Xaml.Phone.dll.mui','Microsoft.ui.xaml.dll.mui'))
WORKLOADS=frozenset('workloads'+suffix+'.json' for suffix in ('','.365','.j32','.lnl','.qnn','.stx'))
ASSETS=MUI|WORKLOADS|{'Microsoft.UI.Xaml/Assets/map.html'}

def display(name):
    if (not name or name.startswith(('/','\\')) or ':' in name or '\\' in name or
            '..' in name.split('/') or any(ord(c)<32 for c in name)):
        return '[unsafe-path]'
    return name

def canonical(name):
    return '[Content_Types].xml' if name=='%5BContent_Types%5D.xml' else name

def name_rule(name):
    if display(name)!=name or any(t in ('','.','..') or t.endswith((' ','.')) for t in name.split('/')):
        return 'unsafe-path'
    if name in SPECIAL or name in ASSETS:return None
    if not re.fullmatch(r'[a-zA-Z0-9_./+-]+\.(dll|exe|png|xbf|winmd|pri|deps\.json|runtimeconfig\.json)',name,re.I|re.ASCII):
        return 'unlisted-name-or-type'
    if re.search(r'(?i)\.(cs|cpp|pdb|xml|ps1|cmd|pem|pfx|snk|cer|crt|key|der|p12|pvk|h|sln|csproj)(?:\.|/|$)',name) and name not in XML_RUNTIME:
        return 'forbidden-component'

def inventory(z,issues=None,unpacked=None,report=None):
    if issues is None:issues=[]
    def reject(name,reason,kind='InventoryError'):
        issues.append(dict(label='inventory',stage='inventory',type=kind,path=display(name),reason=reason))
    seen=set()
    for f in z.infolist():
        name=canonical(f.filename)
        if name.casefold() in seen:reject(name,'duplicate')
        seen.add(name.casefold())
        if f.flag_bits&1 or (f.external_attr>>16)&0o170000 not in (0,0o100000):
            reject(name,'encrypted-or-not-regular')
            continue
        why=name_rule(name)
        if why:
            reject(f.filename,why)
            continue
        try:
            with z.open(f) as stream:
                head=stream.read(4096)
                if name in XML_RUNTIME:managed_header(head)
                if b'-----BEGIN ' in head:reject(name,'pem')
                if name.lower().endswith(('.dll','.exe','.winmd','.mui')) and not head.startswith(b'MZ'):reject(name,'binary-header')
                if name.lower().endswith('.png') and not head.startswith(b'\x89PNG\r\n\x1a\n'):reject(name,'png-header')
                if name=='UNVERIFIED.txt' and (f.file_size>4096 or head.strip()!='UNVERIFIED 测试包，未经真机验证。'.encode('utf-8')):
                    reject(name,'test-label')
                h=hashlib.sha256(head)
                for block in iter(lambda:stream.read(1<<20),b''):h.update(block)
                if name in ASSETS:
                    need(unpacked is not None and f.file_size>0)
                    actual=(unpacked/name).resolve(strict=True)
                    need(unpacked.resolve() in actual.parents and filehash(actual)==h.hexdigest())
                    if name in WORKLOADS:need(isinstance(json.loads(actual.read_bytes()),(dict,list)))
                    if report is not None:
                        matches=[key for key,row in report['nuget'].items()
                                 if row.get('payloadMembers',{}).get(name) and h.hexdigest() in row['payloadMembers'][name]]
                        report.setdefault('assetEvidence',{})[name]=dict(sha256=h.hexdigest(),
                            originalMatches=matches,basis='verified-package' if matches else 'exact-path-and-unpack')
        except Exception as exc:reject(f.filename,'managed-header' if name in XML_RUNTIME else 'read-crc-or-unpacked-match',type(exc).__name__)
    for name in sorted(REQUIRED-{canonical(n) for n in z.namelist()}):reject(name,'missing')
    need(not issues)
    need(z.testzip() is None)

def prepare(home):
    # All build and assertion lines remain intact. Add only a label and runner metadata.
    source=Path('ci.ps1').read_text(encoding='utf-8-sig')
    gate="Invoke-Checked python @('-I','-B','-X','utf8','Tests/audit.py','--package-pri',$run,$sdkBin,$env:NUGET_PACKAGES)"
    for file in ('ci.ps1','build.ps1'):
        need(Path(file).read_text().splitlines().count(gate)==1)
    pack="Invoke-Checked MakeAppx.exe @('pack','/d',$stage,'/p',\"$run/Samdive.msix\")"
    need(source.splitlines().count(pack)==1)
    hook="""Set-Content -LiteralPath "$stage/UNVERIFIED.txt" -Encoding utf8NoBOM -Value 'UNVERIFIED 测试包，未经真机验证。'
Set-Content -LiteralPath "$env:RUNNER_TEMP/test014/sdk" -Encoding utf8NoBOM -Value $sdkBin
"""
    with Path('ci-test014.ps1').open('x',encoding='utf8') as out:out.write(source.replace(pack,hook+pack))

def inspect(home):
    run,=Path('build').glob('run-*')
    src=run/'Samdive.msix'
    digest=filehash(src)
    need(digest==Path('build/unsigned.sha256').read_text(encoding='ascii').lower().strip())
    issues=[]
    try:
        with zipfile.ZipFile(src) as z:inventory(z,issues,run/'check')
    except Exception as exc:
        failure=dict(tree='mainline',finished=False,failures=['unsigned-inventory'],
                     failureDetails=issues or [dict(stage='inventory',type=type(exc).__name__)])
        (home/'report.json').write_text(json.dumps(failure),encoding='ascii')
        raise
    finally:
        for issue in issues:print('REJECT',json.dumps(issue))
    target=home/'candidate.msix'
    shutil.copyfile(src,target)
    need(filehash(target)==digest)
    pri=filehash(run/'check/resources.pri')
    meta=dict(mainPRI=pri,sha256=digest,size=src.stat().st_size)
    record=dict(tree='mainline',testPackage=meta,finished=True,failures=[],failureDetails=[])
    selection=dict(selected='mainline',signed=False,head=os.environ['GITHUB_SHA'],
                   run=os.environ['GITHUB_RUN_ID'],reference=meta,version='0.1.4.0')
    for name,value in [('report',record),('selection',selection)]:
        (home/(name+'.json')).write_text(json.dumps(value),encoding='ascii')

if __name__=='__main__':
    {'prepare':prepare,'inspect':inspect}[sys.argv[1]](Path(sys.argv[2]))
