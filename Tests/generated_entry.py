"""Conservative checks on trusted Csc input snapshots. No raw source in reports."""
import hashlib
import json
from pathlib import Path
import re

class Unknown(ValueError):
    pass

def need(ok, reason):
    if not ok:
        raise Unknown(reason)

# Maintain source offsets while removing comments and hiding literal contents.
TOKEN = re.compile(r'''//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*' ''', re.S | re.X)
DECL = re.compile(r'\bvoid\s+InitializeComponent\s*\(\s*\)')
START = re.compile(DECL.pattern + r'\s*\{')
LOAD = re.compile(r'\bLoadComponent\s*\(')
DIRECTIVE = re.compile(r'^[ \t]*#\s*(\w+)[^\n]*', re.M)
CLASS = re.compile(r'\bpartial\s+class\s+(App|Desk)\b[^;{}]*\{')
NS = re.compile(r'\bnamespace\s+Samdive\s*([;{])')

def blank(m):
    return re.sub(r'[^\n]', ' ', m[0])

def masks(source):
    code = TOKEN.sub(lambda m: blank(m) if m[0].startswith('/') else m[0], source)
    mask = TOKEN.sub(blank, source)
    need('/*' not in mask and '"' not in mask and '"""' not in source, 'unsupported lexer form')
    return code, mask

def end_of(mask, opening):
    depth = 0
    for i in range(opening, len(mask)):
        depth += (mask[i] == '{') - (mask[i] == '}')
        if depth == 0:
            return i
    raise Unknown('unclosed scope')

def unconditional(mask, start, end):
    depth = 0
    for directive in DIRECTIVE.finditer(mask):
        if directive.start() >= end:
            break
        kind = directive[1]
        if kind not in ('if','else','elif','endif'):
            continue
        need(directive.start() < start, 'conditional initialization')
        depth += (kind == 'if') - (kind == 'endif')
        need(depth >= 0, 'conditional nesting')
    need(depth == 0, 'guarded initialization')

def check_source(source, page, scoped=False):
    code, mask = masks(source)
    starts = list(START.finditer(mask))
    declarations = len(DECL.findall(mask))
    need(declarations != 0, 'no parameterless declaration')
    need(len(re.findall(r'\bvoid\s+InitializeComponent\b',mask)) == declarations,
         'other initialization signature')
    need(declarations == 1, 'multiple declarations')
    need(len(starts) == 1, 'no block body')
    start, = starts
    stop = end_of(mask, start.end()-1)
    begin = start.end()
    body = mask[begin:stop]
    if scoped:
        owners = [c for c in CLASS.finditer(mask) if c[1] == page and
                  c.end() <= start.start() < end_of(mask, c.end()-1)]
        need(len(owners) == 1, 'wrong partial class')
        owner, = owners
        spaces = [n for n in NS.finditer(mask) if n.end() < owner.start() and
                  (n[1] == ';' or end_of(mask,n.end()-1) > owner.start())]
        need(len(spaces) == 1, 'wrong namespace')
        space, = spaces
        before = mask[:space.start()]
        between = mask[space.end():owner.start()]
        need(before.count('{') == before.count('}') and between.count('{') == between.count('}')
             and not re.search(r'\bnamespace\b[^{};]*;',before), 'nested namespace or type')
        unconditional(mask,space.start(),space.end())
        prefix = mask[owner.end():start.start()]
        need(prefix.count('{') == prefix.count('}'), 'nested declaration')
        unconditional(mask, owner.start(), owner.end())
    calls = list(LOAD.finditer(body))
    need(len(calls) == 1, 'expected one LoadComponent')
    call, = calls
    args = re.match(r'\s*this\s*,\s*(\w+)\s*[,)]', body[call.end():])
    need(args, 'unexpected LoadComponent arguments')
    if scoped:
        need(re.search(r'(?:^|[^\w.])(?:global::)?(?:Microsoft\.UI\.Xaml\.)?Application\s*\.\s*$',body[:call.start()]),
             'unexpected load target')
    name = re.escape(args[1])
    assignment = re.compile(r'\b(?:var|(?:global::)?System\.Uri|Uri)\s+'+name+
                            r'\s*=\s*new\s+(?:global::)?(?:System\.)?Uri\s*\(')
    matches = list(assignment.finditer(body,0,call.start()))
    need(len(matches) == 1, 'URI binding count')
    match, = matches
    literal = code[begin+match.end():begin+call.start()]
    uri = re.match(r'\s*@?"([^"]+)"\s*\)\s*;', literal)
    need(uri and uri[1] == 'ms-appx:///' + page + '.xaml', 'unexpected LoadComponent URI')
    gap = body[match.end()+uri.end():call.start()]
    need(not re.search(r'\b'+name+r'\b',gap), 'URI reused before load')
    unconditional(mask,start.start(),begin+call.end()+args.end())


def inputs(manifest):
    rows = json.loads(manifest.read_text(encoding='utf-8-sig'))
    need(isinstance(rows,list) and rows, 'empty input inventory')
    seen = set()
    result = []
    for row in rows:
        need(isinstance(row,dict) and isinstance(row.get('path'),str) and
             isinstance(row.get('sha256'),str), 'input schema')
        path = Path(row['path'])
        need(path.is_absolute() and path.suffix.lower()=='.cs' and path not in seen, 'input path or duplicate')
        seen.add(path)
        data = path.read_bytes()
        need(hashlib.sha256(data).hexdigest()==row['sha256'].lower(), 'changed compiler input')
        result.append((path,data.decode('utf-8-sig')))
    return result

def select(rows, page, explicit=False):
    options = []
    count = 0
    for path, source in rows:
        filename = path.name.lower()
        named = filename in (page.lower()+'.g.cs',page.lower()+'.g.i.cs')
        if not explicit and not named and not re.search(r'\bpartial\s+class\s+'+page+r'\b',source):
            continue
        _, mask = masks(source)
        owners = [c for c in CLASS.finditer(mask) if c[1]==page]
        if not explicit and not named and not owners:
            continue
        count += 1
        n = len(DECL.findall(mask))
        blocks = len(START.findall(mask))
        gi = filename.endswith('.g.i.cs')
        print(page,'unit',count,'gi',int(gi),'owners',len(owners),'decl',n,'blocks',blocks,
              'initTokens',len(re.findall(r'\bInitializeComponent\b',mask)),
              'loads',len(LOAD.findall(mask)),'guards',len(re.findall(r'^\s*#\s*if\b',mask,re.M)))
        if n or blocks or LOAD.search(mask) or re.search(r'\bvoid\s+InitializeComponent\b',mask):
            options.append((source,gi))
    print(page,'units',count,'candidates',len(options))
    need(options,'no declaration or load in selected unit' if explicit else 'missing generated entry')
    need(len(options)==1,'multiple possible inputs')
    (source, gi), = options
    check_source(source,page,scoped=True)
    need(not (explicit and gi), 'design-time suffix requires Csc inventory')
