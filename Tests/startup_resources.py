"""Offline check of trusted build outputs. No device access or SDK invocation."""
from pathlib import Path
import hashlib
import runpy
import sys
import xml.etree.ElementTree as ET

def require(condition, reason):
    if not condition:
        raise ValueError(reason)

def check_dump(root):
    # Accept both qualified resource URIs and the nested Files subtree form.
    for node in root.iter():
        node.tag = node.tag.split('}')[-1]
    maps = [m for m in root.iter('ResourceMap') if m.get('name') == 'Samdive.Windows.Test']
    require(len(maps) == 1, 'PRI identity')
    for page in ('App', 'Desk'):
        name = page + '.xbf'
        entries = maps[0].findall("./ResourceMapSubtree[@name='Files']/NamedResource[@name='%s']" % name)
        require(len(entries) == 1, 'Files/' + name)
        entry = entries[0]
        if 'uri' in entry.attrib:
            require(entry.get('uri').lower() == ('ms-resource://Samdive.Windows.Test/Files/' + name).lower(), 'resource URI')
        candidates = entry.findall('Candidate')
        require(len(candidates) == 1 and candidates[0].get('type','').lower() == 'path', 'file candidate')
        values = candidates[0].findall('Value')
        require(len(values) == 1 and (values[0].text or '').strip() == name, 'non-root file candidate')

entry = runpy.run_path(str(Path(__file__).with_name('generated_entry.py')))
check_source = entry['check_source']

def sources(app, desk):
    inventory = app == '--inputs'
    rows = entry['inputs'](desk) if inventory else None
    ok = True
    for file,page in ((app,'App'),(desk,'Desk')):
        try:
            units = rows if inventory else [(file,file.read_text(encoding='utf-8-sig'))]
            entry['select'](units,page,explicit=not inventory)
            print('ms-appx:///' + page + '.xaml')
        except entry['Unknown'] as exc:
            print('UNVERIFIED',page,exc)
            ok = False
        except (UnicodeError,OSError):
            print('UNVERIFIED',page,'unreadable source')
            ok = False
    require(ok,'generated input check')

def digest(file):
    require(file.is_file() and file.stat().st_size > 0, 'missing or empty output')
    return hashlib.sha256(file.read_bytes()).digest()

def verify(app, desk, dump, publish, payload):
    sources(app,desk)
    check_dump(ET.parse(dump).getroot())
    for name in ('App.xbf','Desk.xbf','resources.pri','Microsoft.UI.Xaml.dll','Samdive.dll'):
        require(digest(publish/name) == digest(payload/name), 'published file mismatch: '+name)
    print('Files/App.xbf -> App.xbf, Files/Desk.xbf -> Desk.xbf')
    framework = [p.relative_to(publish) for p in publish.rglob('*') if p.is_file()
                 and p.name.lower() == 'microsoft.ui.xaml.pri']
    require(framework, 'no standalone Microsoft.UI.Xaml.pri evidenced; investigate SDK layout')
    for rel in framework:
        require(digest(publish/rel) == digest(payload/rel), 'framework PRI mismatch')
    print('matching Microsoft.UI.Xaml.pri files:', len(framework), 'root:',any(len(p.parts)==1 for p in framework))

if __name__ == '__main__':
    if len(sys.argv) != 6:
        raise SystemExit('usage: startup_resources.py (App.g.cs Desk.g.cs | --inputs final-csc.json) detailed-dump.xml publish-root package-root')
    try:
        verify('--inputs' if sys.argv[1]=='--inputs' else Path(sys.argv[1]),*map(Path,sys.argv[2:]))
    except ValueError as error:
        print('UNVERIFIED', error if type(error) in (ValueError,entry['Unknown']) else 'invalid input encoding or inventory')
        sys.exit(2)
    except (ET.ParseError,OSError):
        sys.exit('UNVERIFIED unreadable evidence')
