"""Last pre-upload check. Unknown payload types require review."""
from pathlib import Path
import json,re,sys,zipfile
from evidence import need,filehash

def inventory(z):
    seen=set()
    special={'AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml',
             'Microsoft.UI.Xaml/Assets/map.html','UNVERIFIED.txt'}
    for f in z.infolist():
        name=f.filename
        need(name.casefold() not in seen and not f.flag_bits&1 and
             (f.external_attr>>16)&0o170000 in (0,0o100000))
        seen.add(name.casefold())
        need(all(part not in ('','.','..') and not part.endswith((' ','.')) for part in name.split('/')))
        need(name in special or re.fullmatch(r'[a-zA-Z0-9_./+-]+\.(dll|exe|png|xbf|winmd|pri|deps\.json|runtimeconfig\.json)',name,re.I))
        need(not re.search(r'(?i)\.(cs|cpp|pdb|xml|ps1|cmd|pem|pfx|snk|cer|crt|key|der|p12|pvk|h|sln|csproj)(?:\.|/|$)',name) or name in special)
        with z.open(f) as stream:
            head=stream.read(4096)
            need(b'-----BEGIN ' not in head)
            if name.lower().endswith(('.dll','.exe','.winmd')):need(head.startswith(b'MZ'))
            if name.lower().endswith('.png'):need(head.startswith(b'\x89PNG\r\n\x1a\n'))
    need({'appxmanifest.xml','appxblockmap.xml','[content_types].xml','samdive.exe','resources.pri'}<=seen)
    need(z.read('UNVERIFIED.txt').strip()=='UNVERIFIED 测试包，未经真机验证。'.encode('utf-8'))
    need(z.testzip() is None)

def before_sign(report,selection):
    from signing_map import signable
    need(report['tree']==selection['selected'])
    need(signable(report)==selection['selectedMap'])

if __name__=='__main__':
    home=Path(sys.argv[1])
    kind=sys.argv[2]
    report=json.loads((home/'report.json').read_text(encoding='utf-8-sig'))
    need(kind in ('controls','sdk') and report['tree']==kind and report['finished'] and report['failures']==[])
    before_sign(report,json.loads((home/'selection.json').read_text(encoding='utf-8-sig')))
    path=home/'Preview5.msix'
    need(not path.is_symlink() and path.stat().st_size==report['testPackage']['size'])
    with zipfile.ZipFile(path) as z:inventory(z)
    need(filehash(path)==report['testPackage']['sha256'])
