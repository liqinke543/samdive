"""Offline check of trusted build outputs. No device access or SDK invocation."""
from pathlib import Path
import hashlib
import re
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

def check_source(source, page):
    # Read the generated InitializeComponent body, never the authored XAML.
    starts = list(re.finditer(r'\bvoid\s+InitializeComponent\s*\(\s*\)\s*\{', source))
    require(len(starts) == 1, 'ambiguous generated initialization')
    body = source[starts[0].end():]
    depth = 1
    for i, ch in enumerate(body):
        depth += (ch == '{') - (ch == '}')
        if depth == 0:
            body = body[:i]
            break
    require(depth == 0 and body.count('LoadComponent(') == 1, 'unexpected generated body')
    match = re.search(r'\b(?:var|[\w.:]+)\s+(\w+)\s*=\s*new\s+[\w.:]*Uri\(\s*@?"([^"]+)"\s*\)\s*;',body)
    require(match and match[2] == 'ms-appx:///' + page + '.xaml', 'unexpected LoadComponent URI')
    require(re.search(r'\bLoadComponent\(\s*this\s*,\s*'+re.escape(match[1])+r'\s*[,)]',body[match.end():]), 'URI not used by LoadComponent')

def digest(file):
    require(file.is_file() and file.stat().st_size > 0, 'missing or empty output')
    return hashlib.sha256(file.read_bytes()).digest()

def verify(app, desk, dump, publish, payload):
    for file, page in ((app,'App'),(desk,'Desk')):
        check_source(file.read_text(encoding='utf-8-sig'),page)
        print('ms-appx:///' + page + '.xaml')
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
        raise SystemExit('usage: startup_resources.py App.g.cs Desk.g.cs detailed-dump.xml publish-root package-root')
    try:
        verify(*map(Path, sys.argv[1:]))
    except ValueError as error:
        print('UNVERIFIED', error if type(error) is ValueError else 'encoding')
        sys.exit(2)
    except (ET.ParseError,OSError):
        sys.exit('UNVERIFIED unreadable evidence')
