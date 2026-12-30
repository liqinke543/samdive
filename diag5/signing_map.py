"""One predicate for observed and rebuilt packages. No branch can borrow a map."""
import json,re,hashlib

APP='Samdive.Windows.Test'
XAML='Microsoft.UI.Xaml'
PAGES={('Files','App.xbf'),('Files','Desk.xbf')}
FROZEN={
    'Microsoft.UI.Xaml.Controls.pri':'70b313c42920a82e31abb988a4fdb3c5d9df55a17ac3d6f0c6e8c1994a66d46e',
    'Microsoft.UI.pri':'41249d80516b70abb9d358f45b757aaa0bda48b2d3f203bb7153c3c306dac145',
    'Microsoft.WindowsAppRuntime.pri':'5fb5d93875efaf28a5321483aa977598b72ea0f887c895fa30460f881ba9603e'}

def need(ok):
    if not ok:raise ValueError('ineligible main PRI')

def keyset(root,walk,pages):
    m,=root.iter('ResourceMap')
    need(m.get('name')==APP)
    paths=[p for p,_ in walk(m)]
    need(len(paths)==len(set(paths))==len(list(m.iter('NamedResource'))))
    need(all(all(t not in ('','.','..') and '/' not in t and '\\' not in t for t in p)
             and not p[-1].lower().endswith('.pri') for p in paths))
    need(set(paths)&PAGES==pages)
    other=sorted(set(paths)-pages)
    return hashlib.sha256(json.dumps(other).encode()).hexdigest()

def signable(report):
    kind=report['tree']
    need(kind in ('controls','sdk'))
    label='native-unpacked' if kind=='sdk' else 'unpacked'
    maps=report['maps']
    main=maps[label]
    ref=maps['framework-reference']
    need(report['frameworkInputs']==FROZEN)
    a,=main['maps']
    b,=ref['maps']
    for m in (a,b):
        need(m['name']==APP and type(m['entries']) is int and m['walked']==m['entries'])
        need(m['top'].count(XAML)==1 and 0<m['xamlOrControls']<=m['entries'])
    need(a['entries']-2==b['entries']>0 and a['top'].count('Files')==1)
    need(a['xamlOrControls']==b['xamlOrControls'])
    need(main['frameworkPaths']==ref['frameworkPaths'] and re.fullmatch('[a-f0-9]{64}',main['frameworkPaths']))
    decoded=report['decodedFrameworkKeys']
    need(isinstance(decoded,list) and 0<len(decoded)==len(set(decoded))<=a['xamlOrControls'])
    need(all(re.fullmatch('[0-9a-f]{64}',h) for h in decoded))
    need(main['file']['sha256']==report['testPackage']['mainPRI'])
    if kind=='sdk':
        need(maps['native']['maps']==main['maps'] and maps['native']['file']==main['file'])
        need(report['nativeGateStage']=='native-payload-checked-no-approval')
        need(report['exits']['native-resourceGate']==report['exits']['native-boundary']==2)
    return dict(application=a,reference=b,paths=main['frameworkPaths'],decoded=sorted(decoded),
                mainPRI=main['file']['sha256'])
