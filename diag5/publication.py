"""Last pre-upload check. Unknown payload types require review."""
from pathlib import Path
import hashlib,json,re,sys,zipfile
from collections import Counter
from evidence import need,filehash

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

def before_sign(report,selection):
    from signing_map import signable
    need(report['tree']==selection['selected'])
    need(signable(report)==selection['selectedMap'])

def publish_check(home,kind):
    output=home/'report.json'
    report=json.loads(output.read_text(encoding='utf-8-sig'))
    stage='eligibility'
    issues=[]
    try:
        need(kind in ('controls','sdk') and report['tree']==kind and report['finished'] and report['failures']==[])
        stage='rebuilt-map'
        before_sign(report,json.loads((home/'selection.json').read_text(encoding='utf-8-sig')))
        path=home/'Preview5.msix'
        stage='package-size'
        need(not path.is_symlink() and path.stat().st_size==report['testPackage']['size'])
        stage='inventory'
        if kind=='sdk':unpacked=home/'sdk-check'
        else:
            run,=(home/'src'/'build').glob('run-*')
            unpacked=run/'check'
        with zipfile.ZipFile(path) as z:
            report['inventoryTypes']=dict(Counter(Path(n).suffix.lower() if re.fullmatch(
                r'\.[a-zA-Z0-9]{1,16}',Path(n).suffix) else 'other' for n in z.namelist()))
            inventory(z,issues,unpacked,report)
        output.write_text(json.dumps(report,ensure_ascii=True,indent=1),encoding='ascii')
        stage='package-hash'
        need(filehash(path)==report['testPackage']['sha256'])
    except Exception as exc:
        if not issues:issues.append(dict(label=stage,stage=stage,type=type(exc).__name__,
            path='resources.pri' if stage=='rebuilt-map' else 'Preview5.msix',reason=stage))
        report['failures'].append(stage)
        report.setdefault('failureDetails',[]).extend(issues)
        output.write_text(json.dumps(report,ensure_ascii=True,indent=1),encoding='ascii')
        for row in issues:print('REJECT',json.dumps(row,ensure_ascii=True))
        return 1
    return 0

if __name__=='__main__':
    sys.exit(publish_check(Path(sys.argv[1]),sys.argv[2]))
