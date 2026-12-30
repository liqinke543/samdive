"""Select from this run only. The signing job never downloads executable inputs."""
import io,json,os,subprocess,zipfile,sys,re
from pathlib import Path
from evidence import need,sha
from signing_map import signable

def choice(rows):
    def eligible(k):
        state,r=rows[k]
        if state!='success':return 'job-'+state
        if not (r.get('tree')==k and r.get('finished') is True and r.get('failures')==[] and
                r.get('approval')=='UNVERIFIED' and r.get('pins')=='matched' and r.get('lockVerified') is True and
                r.get('unpackedVersion')=='0.1.3.0' and r.get('gateStage')=='payload-checked-no-approval'
                and r.get('exits',{}).get('resourceGate')==2):return 'incomplete'
        if k=='control':return 'ready'
        m=r.get('testPackage',{})
        if not (m.get('variant')==k and m.get('purpose')=='unsigned-device-test-only' and
                re.fullmatch('[0-9a-f]{64}',m.get('sha256','')) and re.fullmatch('[0-9a-f]{64}',m.get('mainPRI',''))):
            return 'no-verified-package'
        try:signable(r)
        except (KeyError,TypeError,ValueError,AttributeError):return 'main-map-ineligible'
        return 'ready'
    reasons={k:eligible(k) for k in ('sdk','controls')}
    selected=next((k for k in reasons if reasons[k]=='ready'),'none')
    return dict(selected=selected,reasons=reasons,priority=['sdk','controls'],
                selectedMap=signable(rows[selected][1]) if selected!='none' else None,
                reference=rows[selected][1]['testPackage'] if selected!='none' else None)

def fetch():
    rid=os.environ['GITHUB_RUN_ID']
    head=os.environ['GITHUB_SHA']
    need(os.environ['GITHUB_RUN_ATTEMPT']=='1' and os.environ['GITHUB_REPOSITORY']=='liqinke543/samdive')
    api='repos/liqinke543/samdive/actions/'
    def get(url):return subprocess.check_output(['gh','api',api+url])
    jobs=json.loads(get('runs/'+rid+'/attempts/1/jobs?per_page=100'))['jobs']
    artifacts=json.loads(get('runs/'+rid+'/artifacts?per_page=100'))['artifacts']
    rows={}
    for k in ('control','sdk','controls'):
        name='diag5-'+k
        job,=[j for j in jobs if j['name']==name]
        need(job['head_sha']==head and str(job['run_id'])==rid and job['status']=='completed')
        state=job['conclusion']
        if state!='success':
            rows[k]=(state,{})
            continue
        item,=[a for a in artifacts if a['name']==name]
        need(not item['expired'] and item['workflow_run']['head_sha']==head and str(item['workflow_run']['id'])==rid)
        raw=get('artifacts/'+str(int(item['id']))+'/zip')
        need(item['digest']=='sha256:'+sha(raw))
        with zipfile.ZipFile(io.BytesIO(raw)) as z:
            need(z.namelist()==['report.json'])
            rows[k]=(state,json.loads(z.read('report.json').decode('utf-8-sig')))
    return choice(rows)

if __name__=='__main__':
    root=Path(sys.argv[1])
    result=fetch()
    result.update(head=os.environ['GITHUB_SHA'],run=os.environ['GITHUB_RUN_ID'],signed=False)
    (root/'selection.json').write_text(json.dumps(result))
    with open(os.environ['GITHUB_OUTPUT'],'a') as f:f.write('selected='+result['selected']+'\n')
