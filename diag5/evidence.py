import ctypes,hashlib,io,json,re,runpy,sys,zipfile
from pathlib import Path
import xml.etree.ElementTree as ET

def need(v):
    if not v:raise ValueError('missing or ambiguous evidence')

def sha(data):return hashlib.sha256(data).hexdigest()
def filehash(p):
    h=hashlib.sha256()
    with p.open('rb') as f:
        for block in iter(lambda:f.read(1048576),b''):h.update(block)
    return h.hexdigest()
def info(p):
    return dict(size=p.stat().st_size,sha256=filehash(p)) if p.is_file() else None

def safe(s):
    return s if re.fullmatch(r'[A-Za-z0-9._+-]{1,180}',s or '') else 'redacted'

def members(z,device,outer=()):
    for f in z.infolist():
        path=f.filename
        if not outer and path.lower().endswith(('.appx','.msix')):
            with zipfile.ZipFile(io.BytesIO(z.read(f))) as child:
                yield from members(child,device,(path,))
        name=path.split('/')[-1]
        if name in device:
            parts=outer+(path,)
            need(all(all(safe(t)==t and t not in ('.','..') for t in p.split('/')) for p in parts))
            data=z.read(f)
            yield dict(name=name,members=parts,size=len(data),sha256=sha(data),device=(len(data),sha(data))==device[name])

def signers(log):
    ids=sorted(set(re.findall(r'(?i)SHA256(?: hash| fingerprint)?\s*:\s*([A-F0-9]{64})\b',log)))
    names=[s for s in ('Microsoft Corporation','NuGet.org','Microsoft Open Source Code Signing') if re.search('(?im)^.*(?:Subject|CN=).*'+re.escape(s),log)]
    return dict(certificates=ids,identities=names)

def packages(j,run,layout):
    app=j.tree/'App'
    lock=(app/'packages.lock.json').read_bytes()
    groups=layout['load'](lock)['dependencies']
    out=j.data['nuget']={}
    j.data['appLockSha256']=sha(lock)
    catalog={}
    for group in groups.values():
        for id,item in group.items():
            if item['type']=='Project':continue
            key=id.lower()
            version=item['resolved'].lower()
            h=item.get('contentHash')
            need(safe(key)==key and safe(version)==version and (h is None or re.fullmatch('[A-Za-z0-9+/]{86}==',h)))
            catalog[key,version]=h
    def one(key,version,h):
        label=key+'@'+version
        row=out[label]=dict(version=version,contentHash=h)
        root=run/'nuget'/key/version
        name=key+'.'+version+'.nupkg'
        p=root/name
        row['package']=info(p)
        log=j.cmd('signature-'+key+'-'+version,['dotnet','nuget','verify',p,'--all','--verbosity','detailed']).decode(errors='replace')
        row['signature']=signers(log)
        row['signature']['exit']=j.data['exits']['signature-'+key+'-'+version]
        with zipfile.ZipFile(p) as archive:
            row['pri']=list(members(archive,layout['DEVICE']))
        for folder,kind in [(root,'official'),(run/'locked'/key/version,'locked')]:
            meta=json.loads((folder/'.nupkg.metadata').read_text(encoding='utf-8-sig'))
            row[kind]=bool(h and meta['contentHash']==h and info(folder/name)==row['package'] and
                           (kind!='official' or meta['source']==layout['OFFICIAL']))
        row['feed']=info(run/'feed'/name)==row['package']
        need(row['official'] and row['locked'] and row['feed'] and row['signature']['certificates'])
    for (key,v),h in sorted(catalog.items()):
        j.attempt('package-'+key+'-'+v,one,key,v,h)
    layout['locked']((app/'Samdive.csproj').read_bytes(),lock,layout['SDK'])
    j.data['lockVerified']=True

def argv(line):
    from ctypes import wintypes as w
    parser=ctypes.windll.shell32.CommandLineToArgvW
    parser.argtypes=[w.LPCWSTR,ctypes.POINTER(ctypes.c_int)]
    parser.restype=ctypes.POINTER(w.LPWSTR)
    free=ctypes.windll.kernel32.LocalFree
    free.argtypes=[ctypes.c_void_p]
    free.restype=ctypes.c_void_p
    n=ctypes.c_int()
    p=parser(line,ctypes.byref(n))
    need(p)
    try:return list(p[:n.value])
    finally:free(p)

def compiler(lines,split):
    # Only actual Csc tool invocation, never a list of generated files from obj.
    for line in lines:
        if not re.search(r'(?i)[\\/]csc\.(?:dll|exe)"?\s',line) or 'samdive.dll' not in line.lower():continue
        tokens=split(line.strip())
        at=[i for i,x in enumerate(tokens) if x.lower().replace('\\','/').split('/')[-1] in ('csc.dll','csc.exe')]
        if len(at)!=1:continue
        args=tokens[at[0]+1:]
        dest=[x[5:] for x in args if x.lower().startswith(('/out:','-out:'))]
        if len(dest)!=1 or dest[0].lower().replace('\\','/').split('/')[-1]!='samdive.dll':continue
        need(not any(a.startswith('@') for a in args))
        sources=[x for x in args if x.lower().endswith('.cs') and not x.startswith(('/','-'))]
        need(sources and any(a.lower() in ('/target:winexe','-target:winexe') for a in args))
        yield dest[0],sources

def csc(j,log,stage):
    commands=list(compiler(log.splitlines(),argv))
    j.data['appCscCount']=len(commands)
    need(len(commands)==1)
    output,paths=commands[0]
    base=j.tree/'App'
    assembly=(base/output).resolve(strict=True)
    need(filehash(assembly)==filehash(stage/'Samdive.dll'))
    inputs=[]
    for path in paths:
        p=(base/path).resolve(strict=True)
        inputs.append(dict(path=str(p),sha256=filehash(p)))
    (j.home/'inputs.json').write_text(json.dumps(inputs),encoding='utf8')
    j.data['csc']=dict(count=len(inputs),assembly=filehash(assembly),sourcesDigest=sha(''.join(sorted(x['sha256'] for x in inputs)).encode()))
    runpy.run_path(str(j.tree/'Tests/startup_resources.py'))['sources']('--inputs',j.home/'inputs.json')
    j.data['csc']['bothEntries']=True

def keys(root,prefix=()):
    for e in root:
        p=prefix+(e.get('name',''),)
        if e.tag=='ResourceMapSubtree':yield from keys(e,p)
        if e.tag=='NamedResource':yield p,e

def stats(root):
    for e in root.iter():e.tag=e.tag.split('}')[-1]
    rows=[]
    for m in root.iter('ResourceMap'):
        paths=list(keys(m))
        rows.append(dict(name=safe(m.get('name')),top=[safe(e.get('name')) for e in m.findall('ResourceMapSubtree')],
            entries=len(list(m.iter('NamedResource'))),walked=len(paths),
            xamlOrControls=sum(bool(re.search(r'microsoft\.ui\.xaml|controls','/'.join((m.get('name',''),)+p),re.I)) for p,_ in paths),
            qualifiers=sorted({safe(q.get('name') or q.get('qualifierName')) for q in m.iter('Qualifier')})))
    need(rows)
    return rows

def dump(j,name,path):
    row=j.data.setdefault('maps',{}).setdefault(name,dict(file=info(path)))
    need(row['file'])
    xml=j.home/(name+'.xml')
    tool=Path((j.home/'sdk').read_text().strip())/'MakePri.exe'
    j.cmd('dump-'+name,[tool,'dump','/if',path,'/of',xml,'/dt','detailed'],critical=True)
    root=ET.parse(xml).getroot()
    row['maps']=stats(root)
    return root

def compare(j,src,dst,payload):
    gate=runpy.run_path(str(j.tree/'Tests/controls_map.py'))
    rows=j.data['exploratoryKeys']=[]
    need(src is not None and dst is not None)
    maps=list(src.iter('ResourceMap'))
    need(len(maps)==1)
    target=gate['resource'](dst,gate['APP'])
    matched=set()
    for path,node in keys(maps[0]):
        row=dict(keyHash=sha(json.dumps(path).encode()),status='unsupported-or-missing')
        rows.append(row)
        try:
            need(gate['lookup'](maps[0],list(path)) is node)
            peer=gate['lookup'](target,list(path))
            def fingerprint(e):
                cs=e.findall('Candidate')
                need(cs and len(cs)==len(list(e.iter('Candidate'))))
                values=sorted(gate['candidate'](c,payload) for c in cs)
                need(len(values)==len(set(values)))
                return sha(json.dumps(values).encode())
            row.update(source=fingerprint(node),target=fingerprint(peer))
            row['status']='equal' if row['source']==row['target'] else 'different'
            matched.add(peer)
        except (OSError,ValueError):pass
    pages={gate['lookup'](target,['Files',p+'.xbf']) for p in ('App','Desk')}
    j.data['extraKeys']=sorted(sha(json.dumps(path).encode()) for path,node in keys(target) if node not in matched|pages)
    j.data['mapping']='UNVERIFIED-no-independent-reference'
    need(rows and len(rows)==len(list(maps[0].iter('NamedResource'))))

def warnings(log):
    lines=[l for l in log.splitlines() if re.search(r'(?i)\bPRI\d+|makepri|conflict|duplicate|collision|warning',l)]
    return dict(codes=sorted(set(re.findall(r'\bPRI\d+\b','\n'.join(lines)))),
        makePriLines=sum('makepri' in l.lower() for l in lines),
        warningLines=sum(bool(re.search('warning',l,re.I)) for l in lines),
        conflicts=sum(bool(re.search('conflict|duplicate|collision',l,re.I)) for l in lines),
        priMessages=[dict(hash=sha(l.strip().encode()),conflict=bool(re.search('conflict|duplicate|collision',l,re.I)))
                     for l in lines if re.search(r'(?i)PRI\d+|makepri.*(?:warning|conflict|error)',l)])

def collect(j):
    runs=list((j.tree/'build').glob('run-*'))
    need(len(runs)==1)
    run=runs[0]
    stage=run/'package'
    payload=run/'check'
    layout=runpy.run_path(str(j.tree/'Tests/pri_layout.py'))
    log=j.home/'app.log'
    if log.exists():
        text=log.read_text(encoding='utf-8-sig',errors='replace')
        j.data['mergeDiagnostics']=warnings(text)
        j.attempt('finalCsc',csc,j,text,stage)
    else:j.fail('no-publish-log')
    snap=j.home/'snapshot.txt'
    flags=snap.read_text(encoding='utf-8-sig').splitlines() if snap.exists() else []
    if flags==['true']:j.attempt('before',dump,j,'before',j.home/'before.pri')
    elif flags==['false']:j.data['before']='absent'
    else:j.fail('snapshot-not-observed')
    main=stage/'resources.pri'
    after=j.attempt('stage',dump,j,'stage',main)
    j.data['overwriteCompleted']=bool(main.exists() and info(main)==info(j.home/'after.pri'))
    if not j.data['overwriteCompleted']:j.fail('manual-target-incomplete')
    if after is not None:
        j.attempt('pageMap',runpy.run_path(str(j.tree/'Tests/startup_resources.py'))['check_dump'],after)
    dst=j.attempt('unpacked',dump,j,'unpacked',payload/'resources.pri')
    if j.key=='controls':
        where=payload if dst is not None else stage
        j.data['comparisonRoot']='unpacked' if where==payload else 'stage'
        src=j.attempt('library',dump,j,'library',where/layout['SPLIT'][0])
        j.attempt('keyComparison',compare,j,src,dst if where==payload else after,where)
    j.attempt('nuget',packages,j,run,layout)
    for name,pin in layout['DEVICE'].items():
        row=j.data.setdefault('framework',{}).setdefault(name,{})
        for label,path in [('publish',stage/name),('unpacked',payload/name)]:
            row[label]=info(path)
            row[label+'Device']=row[label]==dict(size=pin[0],sha256=pin[1])
        row['originalMatches']=[key for key,pkg in j.data.get('nuget',{}).items() for member in pkg.get('pri',[]) if member['name']==name and member['device']]
        if not (row['publishDevice'] and row['unpackedDevice'] and row['originalMatches']):j.fail('missing-or-different-'+name)
    for name in ('App.xbf','Desk.xbf','resources.pri','Microsoft.UI.Xaml.dll','Samdive.dll'):
        if not info(stage/name) or info(stage/name)!=info(payload/name):j.fail('payload-'+name)
    j.attempt('frameworkInventory',lambda:layout['compare'](layout['inventory'](stage),layout['inventory'](payload),{k:v[1] for k,v in layout['DEVICE'].items()}))
    unsigned=run/'Samdive.msix'
    digest=filehash(unsigned) if unsigned.exists() else 'absent'
    j.data['unsignedSha256']=digest
    checksum=j.tree/'build/unsigned.sha256'
    if not checksum.exists() or checksum.read_text().strip().lower()!=digest:j.fail('unsigned-digest')
    j.save()
    j.cmd('resourceGate',[sys.executable,'-B','Tests/startup_resources.py','--inputs',j.home/'inputs.json',j.home/'unpacked.xml',stage,payload,
        '--sdk-evidence',j.home/'NO_APPROVAL','NONE',run/'feed',run/'nuget',unsigned,digest,j.home/'NO_REFERENCE'],expected=2)
