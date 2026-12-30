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

def members(z,device,outer=(),assets=None):
    for f in z.infolist():
        path=f.filename
        if not outer and path.lower().endswith(('.appx','.msix')):
            with zipfile.ZipFile(io.BytesIO(z.read(f))) as child:
                yield from members(child,device,(path,),assets)
        name=path.split('/')[-1]
        if assets is not None and name.lower().endswith(('.mui','.json','.html')):
            from publication import ASSETS
            rel='/'.join(path.split('/')[-(2 if name.lower().endswith('.mui') else 1):])
            if name=='map.html':rel='/'.join(path.split('/')[-3:])
            if rel in ASSETS:assets.setdefault(rel,[]).append(sha(z.read(f)))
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
            row['pri']=list(members(archive,layout['DEVICE'],assets=row.setdefault('payloadMembers',{})))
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

def compiler(lines,split,detail=False):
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
        if args and re.fullmatch(r'\(TaskId:\d+\)',args[-1],re.I):args=args[:-1]
        yield (dest[0],sources,args) if detail else (dest[0],sources)

def select_final(commands,base,expected,rows):
    distinct={}
    for out,sources,args in commands:
        path=(base/out).resolve()
        signature=sha(json.dumps(args).encode())
        rows.append(dict(final=path==expected,outputId=sha(str(path).encode()),
            argumentId=signature,sourceCount=len(sources),
            gi=sum(x.lower().endswith('.g.i.cs') for x in sources),
            g=sum(x.lower().endswith('.g.cs') for x in sources)))
        if path==expected:
            distinct[tuple(args)]=(path,sources)
    need(len(distinct)==1)
    return next(iter(distinct.values()))

def csc(j,log,stage):
    commands=list(compiler(log.splitlines(),argv,True))
    j.data['appCscCount']=len(commands)
    base=j.tree/'App'
    pathsFile=j.home/'final-output.txt'
    paths=pathsFile.read_text(encoding='utf-8-sig').splitlines()
    need(len(paths)==1 and Path(paths[0]).is_absolute())
    expected=Path(paths[0]).resolve(strict=True)
    need(expected.name.lower()=='samdive.dll')
    rows=j.data['cscCandidates']=[]
    assembly,paths=select_final(commands,base,expected,rows)
    need(filehash(assembly)==filehash(stage/'Samdive.dll'))
    inputs=[]
    for path in paths:
        p=(base/path).resolve(strict=True)
        inputs.append(dict(path=str(p),sha256=filehash(p)))
    (j.home/'inputs.json').write_text(json.dumps(inputs),encoding='utf8')
    j.data['csc']=dict(count=len(inputs),assembly=filehash(assembly),sourcesDigest=sha(''.join(sorted(x['sha256'] for x in inputs)).encode()))
    from contextlib import redirect_stdout
    stream=io.StringIO()
    try:
        with redirect_stdout(stream):
            runpy.run_path(str(j.tree/'Tests/startup_resources.py'))['sources']('--inputs',j.home/'inputs.json')
    finally:
        j.data['entryStats']=[line for line in stream.getvalue().splitlines()
            if re.fullmatch(r'(App|Desk) (unit[s]? [0-9]+ (?:[A-Za-z]+ [0-9]+ *)+|UNVERIFIED)',line)]

    j.data['csc']['bothEntries']=True

def keys(root,prefix=()):
    for e in root:
        p=prefix+(e.get('name',''),)
        if e.tag=='ResourceMapSubtree':yield from keys(e,p)
        if e.tag=='NamedResource':yield p,e

def framework_path(path):
    return len(path)>1 and path[0]=='Microsoft.UI.Xaml'

def stats(root):
    for e in root.iter():e.tag=e.tag.split('}')[-1]
    rows=[]
    for m in root.iter('ResourceMap'):
        paths=list(keys(m))
        rows.append(dict(name=safe(m.get('name')),top=[safe(e.get('name')) for e in m.findall('ResourceMapSubtree')],
            entries=len(list(m.iter('NamedResource'))),walked=len(paths),
            xamlOrControls=sum(framework_path(p) for p,_ in paths),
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

def profile(node,gate,payload):
    cs=node.findall('Candidate')
    result=dict(count=len(cs),nested=len(list(node.iter('Candidate')))-len(cs))
    def digest(value):return sha(json.dumps(value,sort_keys=True).encode())
    def component(c):
        value=[x for x in c if x.tag in ('Value','Base64Value')]
        q=[x for x in c.iter('Qualifier')]
        try:
            data=gate['candidate'](c,payload).split(':')[1]
        except (ValueError,OSError) as exc:
            data='unsupported-'+type(exc).__name__
        return dict(kind=safe(c.get('type')),data=data,
            valueHash=digest([(v.tag,v.text,v.attrib) for v in value]),
            valueLengths=[len(v.text or '') for v in value],
            attributes={safe(k):digest(v) for k,v in c.attrib.items()},
            children=[safe(x.tag) for x in c],
            qualifiers=digest([(x.attrib,x.text) for x in q]),
            languages=[safe(x.get('value')) for x in q if x.get('name')=='Language'])
    values=[component(c) for c in cs]
    result['kinds']=sorted({v['kind'] for v in values})
    result['unsupported']=sum(v['data'].startswith('unsupported') for v in values)
    result['attributeNames']=sorted({k for v in values for k in v['attributes']})
    result['children']=sorted({k for v in values for k in v['children']})
    for field in ['data','valueHash','attributes','qualifiers','languages','valueLengths']:
        result[field]=digest(sorted(digest(v[field]) for v in values))
    result['byAttribute']={k:digest(sorted(v['attributes'].get(k,'') for v in values)) for k in result['attributeNames']}
    result['qualifiedData']=digest(sorted(digest([v['kind'],v['qualifiers'],v['data']]) for v in values))
    return result

def delta(a,b):
    fields=['count','nested','kinds','data','valueHash','attributes','qualifiers','languages','children','qualifiedData','valueLengths']
    return dict(changed=[k for k in fields if a[k]!=b[k]],
        changedAttributes=sorted(k for k in set(a['byAttribute'])|set(b['byAttribute']) if a['byAttribute'].get(k)!=b['byAttribute'].get(k)),
        decodedComparable=bool(a['count'] and b['count'] and not any(x['unsupported'] or x['nested'] for x in (a,b))))

def compare(j,src,dst,payload):
    gate=runpy.run_path(str(j.tree/'Tests/controls_map.py'))
    rows=j.data['exploratoryKeys']=[]
    need(src is not None and dst is not None)
    maps=list(src.iter('ResourceMap'))
    need(len(maps)==1)
    target=gate['resource'](dst,gate['APP'])
    matched=set()
    decoded=[]
    for path,node in keys(maps[0]):
        row=dict(keyHash=sha(json.dumps(path).encode()),status='unsupported-or-missing')
        rows.append(row)
        try:
            row['phase']='source-lookup'
            row['sourceProfile']=profile(node,gate,payload)
            need(gate['lookup'](maps[0],list(path)) is node)
            row['phase']='target-lookup'
            peer=gate['lookup'](target,list(path))
            row['targetProfile']=profile(peer,gate,payload)
            row['delta']=delta(row['sourceProfile'],row['targetProfile'])
            row['phase']='candidate'
            def fingerprint(e):
                cs=e.findall('Candidate')
                need(cs and len(cs)==len(list(e.iter('Candidate'))))
                values=sorted(gate['candidate'](c,payload) for c in cs)
                need(len(values)==len(set(values)))
                return sha(json.dumps(values).encode())
            row.update(source=fingerprint(node),target=fingerprint(peer))
            row['status']='equal' if row['source']==row['target'] else 'different'
            row['phase']='compared'
            matched.add(peer)
            if maps[0].get('name')=='Microsoft.UI.Xaml' and framework_path(path):
                decoded.append(row['keyHash'])
        except (OSError,ValueError):pass
    j.data['decodedFrameworkKeys']=sorted(decoded)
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
    if j.key in ('controls','single04'):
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
    j.data['gateInputs']={p.name:p.is_file() for p in (j.home/'inputs.json',j.home/'unpacked.xml',j.home/'NO_APPROVAL')}
    gateLog=j.cmd('resourceGate',[sys.executable,'-B','Tests/startup_resources.py','--inputs',j.home/'inputs.json',j.home/'unpacked.xml',stage,payload,
        '--sdk-evidence',j.home/'NO_APPROVAL','NONE',run/'feed',run/'nuget',unsigned,digest,j.home/'NO_REFERENCE'],expected=2)

    lines=gateLog.decode(errors='replace').splitlines()
    atApproval=('Files/App.xbf -> App.xbf, Files/Desk.xbf -> Desk.xbf' in lines and
                lines[-1:] == ['UNVERIFIED unreadable SDK evidence'] and not (j.home/'NO_APPROVAL').exists())
    j.data['gateStage']='payload-checked-no-approval' if atApproval else 'earlier-or-unknown'
    if not atApproval:j.fail('gate-before-approval-or-unknown')
    if not payload.exists():j.fail('no-unpacked-version');return
    for label,base in [('publish',stage),('unpacked',payload)]:
        root=ET.parse(base/'AppxManifest.xml').getroot()
        identity,=[x for x in root if x.tag.split('}')[-1]=='Identity']
        need(identity.get('Name')=='Samdive.Windows.Test' and identity.get('Version')=='0.1.3.0')
        j.data[label+'Version']='0.1.3.0'

# This path never converts the release gate into a pass.
def sdk_source(j):
    records=j.data['sdkTrial']={}
    ids=[]
    meta=j.home/'project-pri.txt'
    if meta.exists():
        line,=meta.read_text(encoding='utf-8-sig').splitlines()
        raw,name,published=line.split('|')
        relative='unset'
        if raw:
            try:relative='/'.join(safe(x) for x in Path(raw).resolve().relative_to(j.tree.resolve()).parts)
            except ValueError:relative='external/'+safe(name)
        records.update(projectPriFullPath=relative,fileName=safe(name),inPublish=published=='true',
                       projectExists=(j.home/'sdk-project.pri').is_file())
        need(published in ('true','false') and records['inPublish']==(j.home/'sdk-published.pri').is_file())
    for name in ['sdk-project','sdk-published','sdk-alias','before','sdk-bin','sdk-obj']:
        path=j.home/(name+'.pri')
        records[name]=info(path)
        if path.exists():
            ids.append(path)
            if name!='before':j.attempt('inspect-'+name,dump,j,name,path)
    flags=j.home/'sdk-flags.txt'
    if flags.exists():
        records['requestedFlags']=[safe(x) for x in flags.read_text(encoding='utf-8-sig').strip().split('|')]
    log=j.home/'app.log'
    if log.exists():
        text=log.read_text(encoding='utf-8-sig',errors='replace')
        records['targetNames']=sorted(set(re.findall(r'(?im)\bTarget "([A-Za-z_][A-Za-z0-9_]*(?:Pri|ResourceIndex)[A-Za-z0-9_]*)[:"]',text)))
    need(ids and len({filehash(p) for p in ids})==1)
    records['source']=ids[0].stem
    return ids[0]

def frozen(stage,unpacked,layout):
    wanted={name:value[1] for name,value in layout['DEVICE'].items()}
    layout['compare'](layout['inventory'](stage),layout['inventory'](unpacked),wanted)
    for name,(size,digest) in layout['DEVICE'].items():
        for folder in (stage,unpacked):
            need(info(folder/name)==dict(size=size,sha256=digest))

def sources_ok(data,device):
    need(data['nuget'] and device)
    for row in data['nuget'].values():
        sig=row['signature']
        need(sig['exit']==0 and row['official'] and row['locked'] and row['feed'])
        need(sig['certificates'] and all(re.fullmatch('[a-fA-F0-9]{64}',v) for v in sig['certificates']))
    for name,(size,digest) in device.items():
        matches=data['framework'][name]['originalMatches']
        need(matches and all(any(m['name']==name and m['device'] and m['size']==size and
             m['sha256']==digest for m in data['nuget'][k]['pri']) for k in matches))

def boundary(code,log,last):
    lines=log.decode(errors='replace').splitlines()
    return code==2 and lines[-2:]==['Files/App.xbf -> App.xbf, Files/Desk.xbf -> Desk.xbf','UNVERIFIED '+last]

def individual_counts(j,tool,folder,frozen):
    import subprocess
    # Optional diagnostics have their own exit records and cannot satisfy a gate.
    counts=j.data['frameworkCounts']={}
    for i,name in enumerate(frozen):
        row=counts[name]=dict(exit='not-started',entries=None)
        try:
            out=j.home/('individual-'+str(i)+'.xml')
            row['exit']=subprocess.run([tool,'dump','/if',folder/name,'/of',out,'/dt','detailed'],
                stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=60).returncode
            if row['exit']==0:
                row['maps']=stats(ET.parse(out).getroot())
                row['entries']=sum(m['entries'] for m in row['maps'])
        except Exception as exc:row['error']=type(exc).__name__

def path_delta(native,reference_root):
    from signing_map import PAGES
    def paths(root):
        return {p for m in root.iter('ResourceMap') for p,node in keys(m)}
    def show(items):
        return ['/'.join(safe(part) for part in p) for p in sorted(items)]
    expected=paths(reference_root)|PAGES
    actual=paths(native)
    return dict(extra=show(actual-expected),missing=show(expected-actual))

def reference(j,layout,payload):
    # Build a clean framework-only graph. Never take its count from the app.
    import shutil
    from signing_map import FROZEN,APP,keyset
    tool=Path((j.home/'sdk').read_text().strip())/'MakePri.exe'
    folder=j.home/'reference-input'
    folder.mkdir()
    need(set(layout['DEVICE'])==set(FROZEN))
    for name,h in FROZEN.items():
        shutil.copyfile(payload/name,folder/name)
        need(filehash(folder/name)==h==layout['DEVICE'][name][1])
    j.data['frameworkInputs']=dict(FROZEN)
    individual_counts(j,tool,folder,FROZEN)
    config=j.home/'reference.xml'
    out=j.home/'reference.pri'
    j.cmd('reference-config',[tool,'createconfig','/cf',config,'/dq','zh-CN'],critical=True)
    j.cmd('reference-merge',[tool,'new','/pr',folder,'/cf',config,'/in',APP,'/of',out],critical=True)
    root=dump(j,'framework-reference',out)
    j.data['mergedEntries']=sum(m['entries'] for m in j.data['maps']['framework-reference']['maps'])
    j.data['maps']['framework-reference']['frameworkPaths']=keyset(root,keys,set())
    return root

def trial(j):
    import shutil
    if j.key=='sdk':
        j.data['nativeGateStage']='unverified'
    sdk=sdk_source(j) if j.key=='sdk' else None
    run,=(j.tree/'build').glob('run-*')
    stage=run/'package'
    payload=run/'check'
    package=run/'Samdive.msix'
    layout=runpy.run_path(str(j.tree/'Tests/pri_layout.py'))
    need(j.data['exits']['ci.ps1']==0 and j.data['pins']=='matched' and j.data['lockVerified'])
    for task in ('audit','mutate','restart_model','pri_layout_tests','controls_map_tests','cli','Build','Package'):
        need(j.data['exits'][task]==0)
    need(j.data['unsignedSha256']==filehash(package)==(j.tree/'build/unsigned.sha256').read_text().strip().lower())
    need(j.data['unpackedVersion']==j.data['publishVersion']=='0.1.3.0')
    sources_ok(j.data,layout['DEVICE'])
    frozen(stage,payload,layout)
    gate=runpy.run_path(str(j.tree/'Tests/startup_resources.py'))
    reference_root=reference(j,layout,payload)
    if sdk:
        # Preserve both the original package and its independent hand-built PRI evidence.
        alternate=j.home/'sdk-stage'
        shutil.copytree(stage,alternate)
        shutil.copyfile(sdk,alternate/'resources.pri')
        stage=alternate
        root=dump(j,'native',stage/'resources.pri')
        j.data['sdkPathDelta']=path_delta(root,reference_root)
        j.data['nativeGateStage']='map-and-pages'
        try:gate['check_dump'](root)
        except ValueError as exc:
            reason=str(exc)
            allowed=['PRI identity','resource URI','file candidate','non-root file candidate','Files/App.xbf','Files/Desk.xbf']
            j.data['nativeMapError']=reason if reason in allowed else 'unknown'
            raise
        j.data['nativeGateStage']='framework-count'
        app,=[r for r in j.data['maps']['native']['maps'] if r['name']=='Samdive.Windows.Test']
        need(app['xamlOrControls']>0 and app['walked']==app['entries'])
        tool=Path((j.home/'sdk').read_text().strip())/'MakeAppx.exe'
        j.data['nativeGateStage']='pack'
        package=j.home/'native.msix'
        payload=j.home/'sdk-check'
        j.cmd('native-pack',[tool,'pack','/d',stage,'/p',package],critical=True)
        j.cmd('native-unpack',[tool,'unpack','/p',package,'/d',payload],critical=True)
        need(filehash(payload/'resources.pri')==filehash(sdk))
        j.data['nativeGateStage']='unpacked-graph'
        gate_digests=[filehash(p/'SamdiveGate.dll') for p in (run,stage,payload)]
        j.data['sdkGateDll']=dict(compiled=gate_digests[0],stage=gate_digests[1],unpacked=gate_digests[2])
        need(len(set(gate_digests))==1)
        actual=dump(j,'native-unpacked',payload/'resources.pri')
        gate['check_dump'](actual)
        lib=dump(j,'native-library',payload/layout['SPLIT'][0])
        compare(j,lib,actual,payload)
        need(j.data['decodedFrameworkKeys'])
        need(j.data['maps']['native']['maps']==j.data['maps']['native-unpacked']['maps'])
        frozen(stage,payload,layout)
        args=[sys.executable,'-B','Tests/startup_resources.py','--inputs',j.home/'inputs.json',
            j.home/'native-unpacked.xml',stage,payload,'--sdk-evidence',j.home/'NO_APPROVAL','NONE',run/'feed',
            run/'nuget',package,filehash(package),j.home/'NO_REFERENCE']
        need(not (j.home/'NO_APPROVAL').exists())
        log=j.cmd('native-resourceGate',args,expected=2)
        need(boundary(j.data['exits']['native-resourceGate'],log,'unreadable SDK evidence'))
        # A second, deliberately rejected pin distinguishes a generic read error.
        negative=j.home/'invalid-inventory.json'
        negative.write_bytes(b'{}')
        args[args.index('--sdk-evidence')+1]=negative
        log=j.cmd('native-boundary',args,expected=2)
        need(boundary(j.data['exits']['native-boundary'],log,'untrusted inventory'))
        j.data['nativeGateStage']='native-payload-checked-no-approval'
    from signing_map import keyset,PAGES,signable
    label='native-unpacked' if sdk else 'unpacked'
    if not sdk:
        actual=ET.parse(j.home/'unpacked.xml').getroot()
        gate['check_dump'](actual)
        need(j.data['comparisonRoot']=='unpacked')
    j.data['maps'][label]['frameworkPaths']=keyset(actual,keys,PAGES)
    for f in stage.rglob('*'):
        if f.is_file():need(filehash(f)==filehash(payload/f.relative_to(stage)))
    need(not (payload/'AppxSignature.p7x').exists())
    identity,=[e for e in ET.parse(payload/'AppxManifest.xml').getroot() if e.tag.split('}')[-1]=='Identity']
    need([identity.get(k) for k in ('Name','Publisher','Version','ProcessorArchitecture')]==
         ['Samdive.Windows.Test','CN=Samdive Test','0.1.3.0','x64'])
    need(not j.data['failures'])
    signable(dict(j.data,testPackage=dict(mainPRI=filehash(payload/'resources.pri'))))
    out=j.home/'Preview5.msix'
    shutil.copyfile(package,out)
    need(filehash(out)==filehash(package))
    j.data['testPackage']=dict(**info(out),mainPRI=filehash(payload/'resources.pri'),variant=j.key,
        purpose='unsigned-device-test-only')
