"""Offline checks of the outer cage. Reads the sources, and runs State.cs, which
holds every decision of the cage, translated line by line, in Python: a table of
what can be known, and random runs in a small model of a process and its job. It
does not compile or execute C# or PowerShell, and proves nothing about Windows."""
from pathlib import Path
from itertools import product
import random,re
root=Path(__file__).resolve().parent.parent
NAMES=('Link/State.cs','Link/Cage.cs','Link/Kernel.cs','LinkTests/Cases.cs','LinkTests/Program.cs','LinkTests/cage.ps1','ci.ps1',
       'Link/Link.csproj','LinkTests/LinkTests.csproj','App/Samdive.csproj','build.ps1')
files={name:(root/name).read_text(encoding='utf8') for name in NAMES}
COUNT=50
def body(text,start,stop): return text.split(start,1)[1].split(stop,1)[0]
def bare(text): return re.sub(r'//.*','',text)
def ordered(text,*parts):
    at=-1
    for part in parts:
        at=text.find(part,at+1)
        assert at>=0,part

# State.cs, line by line. A form that is not known here is an error.
def expression(x):
    x=re.sub(r'\b(?:Launch|Step)\.(\w+)',r"'\1'",x)
    x=re.sub(r'Math\.(Max|Min)\(',lambda m:m[1].lower()+'(',x)
    x=re.sub(r"(?<!['\w])([A-Z]\w*)",r'self.\1',x)
    x=re.sub(r'!(?!=)',' not ',x).replace('&&',' and ').replace('||',' or ')
    x=re.sub(r'\btrue\b','True',re.sub(r'\bfalse\b','False',x))
    x=re.sub(r'^(\w+) \? (.+) : (.+)$',r'(\2) if \1 else (\3)',x)
    assert not re.search(r'[?{};]|=>',x),x
    return x
def statement(x):
    if x=='return;': return 'return'
    found=re.fullmatch(r'return (.+);',x)
    if found: return 'return '+expression(found[1])
    found=re.fullmatch(r'(?:(?:long|bool|Step) )?(\w+)=(?!=)(.+);',x)
    if found: return expression(found[1])+'='+expression(found[2])
    found=re.fullmatch(r'\w+\(.*\);',x)
    assert found,x
    return expression(x[:-1])
def translate(text):
    text=bare(text).split('sealed class State {',1)[1]
    out=['class State:']
    start={}
    for line in text.split('\n'):
        line=line.strip()
        if line in ('','}'): continue
        found=re.fullmatch(r'(?:internal )?const int (.+);',line)
        if found:
            for part in found[1].split(','): out.append(' '+part)
            continue
        found=re.fullmatch(r'bool (\w+) => (.+);',line)
        if found: out+=[' @property',f' def {found[1]}(self): return {expression(found[2])}']; continue
        found=re.fullmatch(r'internal (bool|uint|int|long|Launch|Step) ([\w,]+);',line)
        if found:
            for name in found[2].split(','): start[name]={'bool':False,'Launch':'Pending','Step':'Wait'}.get(found[1],0)
            continue
        found=re.fullmatch(r'(?:internal )?(?:void|bool|Step) (\w+)\((.*)\) \{',line)
        if found: out.append(f' def {found[1]}(self'+''.join(','+x.split()[-1] for x in found[2].split(',') if x)+'):'); continue
        found=re.fullmatch(r'if \((.+?)\) ((?:return|[A-Z]\w*[=(]).*)',line)
        out.append('  '+(f'if {expression(found[1])}: {statement(found[2])}' if found else statement(line)))
    space={}
    exec('\n'.join(out),space)
    def make(**known):
        state=space['State']()
        for name,value in dict(start,**known).items():
            assert name in start,name
            setattr(state,name,value)
        return state
    return make
def table(make):
    due,proof=50000,2000
    for known,gone,code,left,doubt,felled,lingers,launch,now in product((False,True),(False,True),(0,7),(0,1),(False,True),(False,True),(False,True),
            ('Pending','Released','Resumed','Aborted','Nothing'),(due-1,due,due+proof-1,due+proof)):
        state=make(Known=known,Out=gone,Code=code,Left=left,Doubt=doubt,Felled=felled,Lingers=lingers,Launch=launch,Called=1,Due=due)
        step,force=state.Decide(now),state.Fells(now)
        over=known and left==0 and (gone or launch=='Nothing')
        assert (step=='Unproven')==(now>=due+proof)
        assert (step=='Cleared')==(over and gone and code==0 and not doubt and not felled and launch=='Resumed' and now<due)
        assert step not in ('Cleared','Unclean') or over
        assert force==(not over and (now>=due or launch=='Aborted' or lingers))
        assert step!='Wait' or now<due or force
        state.Due=0
        assert state.Decide(now)=='Wait' and not state.Fells(now)

# One run: a process with a job, eyes, a hand and a start, each of which can be
# held up for any time, stops from anywhere, and a watch that comes when it likes.
def play(make,seed):
    dice=random.Random(seed)
    now=dice.choice((1,1000,50000))
    state=make(Round=now)
    triggers=[]           # moments at which the end has to begin at the latest
    began=now             # of the look under way or last
    phase=0               # of the start: 0 not called ... 5 over
    called=0
    since=now             # when the start was last heard of
    final=None            # what was told outside when the end became final
    world=None            # None, 'frozen', 'running' or an exit code
    others=0
    look=None             # what the look under way has seen
    held=dice.random()<.15 and dice.randrange(3) # eyes, hand or start never come back
    hand=False
    blocked=False
    due=0
    late=False
    failed=False          # one look or the start was refused or took too long
    closed=None
    quick=dice.random()<.5
    def fell():
        nonlocal world,others
        if world in ('frozen','running'): world=92
        others=0
    for turn in range(dice.choice((30,60,120))):
        now+=dice.choice((0,0,1,10,10,100,100,250) if quick else (0,1,10,100,249,250,900,1999,2000,7999,8000,10000))
        act=dice.choice(('stop','old','look','look','look','see','see','see','start','start','start','start','start','judge','judge','judge','hand','hand','leave','leave','block'))
        # Everything that calls in counts first what fell due before.
        calls,was=False,state.Closed
        at=dice.choice((now,dice.randint(began if act=='see' else since,now))) # its own time, before it got the lock
        overdue=[began+2000] if now>=began+2000 else []
        if phase in (1,2,3,4) and now>=called+10000: overdue.append(called+10000)
        if act in ('stop','old') and dice.random()<.3:
            at=now if act=='stop' else now-dice.choice((1,500,7999,8000,9999,10000,30000))
            good=state.Closed and state.Result=='Cleared'
            answer=state.Stop(at,now)
            calls=True
            if closed is None: triggers.append(at); assert answer
            elif good and at+8000<=closed: late=True
            assert state.Disputed==late and answer==(not late)
        elif act=='look' and look is None:
            state.Look(now); calls=True
            began=now
            if world is None: look=(False,0,0)
            elif isinstance(world,int): look=(True,world,others)
            else: look=(False,0,others+1)
        elif act=='see' and look is not None and held!=0:
            if dice.random()<.04: state.Blind(at,now,5); triggers.append(at); failed=True
            else:
                state.See(at,now,*look)
                if look[0]: triggers.append(at)
            calls=True
            look=None
        elif act=='start':
            if phase==0 and dice.random()<.4:
                fine=closed is None and not state.Due and not blocked and now<began+2000
                before=state.Due
                got=state.Enter(at,now,blocked); calls=True
                assert got==fine
                if got: called=max(1,at); phase=1
                else:
                    phase=5
                    if blocked: triggers.append(at)
            elif phase in (1,2) and held!=2:
                got=state.Allowed(now,blocked); calls=True
                if got and phase==1:
                    if dice.random()<.05: state.Abort(at,now,False); triggers.append(at); phase=5
                    else: world='frozen'; phase=2
                elif got: phase=3
                else: state.Abort(at,now,world is not None); triggers.append(at); assert state.Wanted or world is None; phase=6 if world is not None else 5
            elif phase==3 and held!=2:
                fine=closed is None and not state.Due and not blocked and now<called+10000 and now<began+2000
                got=state.Release(now,blocked); calls=True
                assert got==fine and (not got or state.Ran)
                if got: phase=4
                else: state.Abort(at,now,True); triggers.append(at); phase=6; assert state.Wanted
            elif phase==4 and held!=2:
                if world=='frozen': world='running'; due=state.Due; continue # the call to the system has worked, and is not back
                got=state.Arrive(now); calls=True
                assert got==(closed is None and now<called+10000 and not state.Expired)
                if got: phase=5
                else: state.Abort(at,now,True); triggers.append(at); phase=6; assert state.Wanted
            since=now
        elif act=='hand':
            if hand:
                if held!=1: hand=False; fell(); state.Return(0)
            elif state.Take(): hand=True
        elif act=='leave' and world=='running' and dice.random()<.4:
            world=dice.choice((0,0,0,7)); others=dice.choice((0,0,0,1))
        elif act=='block' and dice.random()<.05: blocked=True
        elif act=='judge':
            assert state.Judge(now)==state.Closed
            old=state.Known and state.Left==0 and (state.Out or state.Launch=='Nothing')
            calls=True
            if closed is None and state.Due and not old and (now>=state.Due or state.Lingers or state.Launch=='Aborted'):
                # By force, and not later because something else is not known.
                assert state.Wanted or state.Busy or (not state.Closed and now-state.Struck<250)
            if closed is None and state.Closed:
                closed=now
                assert state.ClosedAt==now
                if state.Result!='Unproven': assert old and now<state.Due+2000 and (world is None or isinstance(world,int)) and others==0
                assert state.Result!='Unclean' or phase!=4 or now>=state.Due # an early exit is not a bad one
                if state.Result=='Cleared': assert world==0 and phase==5 and now<state.Due and not state.Felled and not failed and not overdue and state.Ran
                if state.Result=='Unproven': assert state.Wanted or state.Busy or old
        # What fell due by itself, whoever calls in first behind it.
        if calls and not was: triggers+=overdue; failed|=bool(overdue)
        if triggers and closed is None and not state.Closed: assert state.Due and state.Due<=max(1,min(triggers)+8000),(state.Due,triggers)
        if state.Due:
            assert was or state.Due>=max(1,min(triggers)+8000)
            assert not due or state.Due<=due
            if closed is not None and closed!=now: assert state.Due==due
        due=state.Due
        # Once it is final, nothing that comes in changes what is told outside.
        told=(state.Result,state.ClosedAt,state.Due,state.Launch,state.Ran,state.Felled,state.Doubt,state.Known,state.Out,state.Code,state.Left)
        if state.Closed:
            assert final in (None,told),(final,told)
            final=told
        if state.Launch in ('Released','Resumed'): assert state.Ran
    # Whatever is held up: once begun, it comes to an end, and by force.
    if closed is None:
        state.Judge(began+2000 if not state.Due else now)
        if state.Due and not state.Closed: state.Judge(max(now,state.Due+2000))
        assert state.Closed or now<began+2000
        gone=state.Known and state.Left==0 and (state.Out or state.Launch=='Nothing')
        if state.Closed: assert gone or state.Wanted or state.Busy
    return state.Result

seen={}
def decisions(text,rounds):
    make=translate(text)
    table(make)
    ends=set()
    for seed in range(rounds): ends.add(play(make,seed))
    assert {'Cleared','Unclean','Unproven'}<=ends
    # The watch breaks: unproven, and still by force.
    state=make(Known=True,Left=1,Launch='Resumed',Called=1,Round=1)
    state.Break()
    assert state.Closed and state.Result=='Unproven' and state.Wanted and state.Felled and state.Take() and state.Busy and not state.Take()
    # Gone before the call that let it run is back: neither good nor bad yet.
    state=make(Round=1000)
    assert state.Enter(1000,1000,False) and state.Allowed(1000,False) and state.Release(1000,False)
    state.See(1000,1000,True,0,0)
    assert not state.Judge(1000) and state.Arrive(1000) and state.Judge(1000) and state.Result=='Cleared'
    # A start that took too long, with every look in time: from the limit itself.
    for by in ('Arrive','Judge'):
        state=make(Round=1000)
        assert state.Enter(1000,1000,False) and state.Release(1000,False)
        state.Round=11400
        assert not getattr(state,by)(11500) and state.Due==19000 and state.Doubt and not state.Arrive(11500)
        state.Abort(11500,11500,True)
        assert state.Wanted and state.Felled and state.Due==19000
    # Back behind the end, with no limit run out: no start that went well.
    state=make(Known=True,Left=1,Round=19000)
    assert state.Enter(19000,19000,False) and state.Release(19000,False)
    state.Break()
    assert state.Take() and not state.Arrive(20000) and state.Launch=='Released' and not state.Expired
    state.Abort(20000,20000,True)
    assert state.Wanted and state.Result=='Unproven' and state.Launch=='Released'
    # A start that waited for the lock: its limit counts from the call too.
    state=make(Known=True,Left=1,Round=10500)
    assert state.Enter(1000,1200,False) and state.Release(1200,False)
    state.Tick(10999); assert state.Due==0
    state.Tick(11000); assert state.Expired and state.Due==19000
    # Called, and let in later: counted from the call.
    for at,due,result in ((1000,9000,'Unclean'),(1200,9200,'Cleared')):
        state=make(Known=True,Left=1,Launch='Resumed',Called=500,Round=1000)
        assert state.Stop(at,1200) and state.Due==due
        for now in range(2100,9101,1000):
            state.Look(now); state.See(now,now,now==9100,0,int(now!=9100)); state.Judge(now)
        assert state.Closed and state.Result==result
    # Behind a good end: to the millisecond.
    state=make(Closed=True,Result='Cleared',ClosedAt=20000,Due=28000,Called=1)
    assert state.Stop(12001,20001) and not state.Disputed and not state.Stop(12000,20001) and state.Disputed and state.Due==28000
    # What is left is told from what goes a moment later by the beginning of a look.
    state=make(Launch='Resumed',Called=1,Round=1000)
    state.See(1000,1000,True,0,1); state.Look(1249); state.See(1300,1300,True,0,1)
    assert not state.Lingers and not state.Fells(1300)
    state.Look(1300); state.See(1301,1301,True,0,1)
    assert state.Lingers and state.Fells(1301)
def checks(f,rounds=20000):
    law,raw,kernel,cases,program,runner,driver,link,tests,app,package=(f[name] for name in NAMES)
    if law not in seen: decisions(law,rounds); seen[law]=True
    cage=bare(raw)
    calls=bare(kernel)
    state=bare(law)
    for text,name,value in ((state,'StopMs',8000),(state,'ProofMs',2000),(state,'LaunchMs',10000),(state,'LookMs',2000),(state,'LingerMs',250),(state,'AgainMs',250),
                            (state,'TimedOut',1460),(cage,'Most',5),(cage,'StandMs',2000)): assert re.findall(r'\b'+name+r'=(\d+)[,;]',text)==[str(value)],name
    assert not re.search(r'\b(?:clock|Thread|lock|kernel|DllImport|await|Wait\()|TickCount',state)
    # Known by the handle of its creation only. No number, no name, no other way in.
    assert not re.search(r'OpenProcess|GetProcessById|GetProcessesByName|GetProcessId|\bPid\b(?!,Tid)|DuplicateHandle|OpenJobObject|Snapshot|\.Id\b',state+cage+calls)
    assert calls.count('CreateProcessW(')==2 and calls.count('created.Process')==1 and 'created.Pid' not in calls
    assert re.findall(r'Volatile\.Write\(ref process,(\w+)\)',cage)==['made'] and len(re.findall(r'\bprocess=',cage))==0
    # State is touched inside the lock only, with a time read there, and no system
    # call and no wait stands inside it.
    inside=re.findall(r'lock \(gate\) (?!\{)([^\n]*)',cage)+[cage[m.end():].split('\n'+m[1]+'}',1)[0]
            for m in re.finditer(r'\n( +)lock \(gate\) \{',cage)]
    locked=''.join(inside)+body(cage,'void Settle() {','\n    }')
    outside=cage
    for part in inside+[body(cage,'void Settle() {','\n    }')]: outside=outside.replace(part,'',1)
    assert not re.search(r'\bstate\.(?!Round=clock\(\);)',outside),re.search(r'.*\bstate\..*',outside)
    assert not re.search(r'kernel\.(?!Blocked|Keep)|Wait|\.Set\(|Sleep|Join|Dispose|await',locked) and 'if (closed) Settle();' in locked
    # The time of what happens outside is read there, and nowhere else outside.
    assert re.findall(r'[^\n]*\bclock\(\)[^\n]*',outside)==['        state.Round=clock();','    public bool Stop() => Stop(clock());','        long entered=clock();','            long failed=clock();',
        '                    if (gone) known=clock();','                    if (known==0) known=clock();'],re.findall(r'[^\n]*\bclock\(\)[^\n]*',outside)
    assert cage.count('state.Round=clock();')==1 and '()=>Environment.TickCount64' in cage
    # A stop: one entry, then a sign to the watch.
    ordered(body(cage,'public bool Stop(long at) {','\n    }'),'lock (gate) counted=state.Stop(at,clock());','wake.Set();','return counted;')
    # A start: the watch first, asked at every step, the permission just before the
    # call, and what came of it entered behind it.
    start=body(cage,'public void Start(','void Go() {')
    ordered(start,'long entered=clock();','if (!state.Enter(entered,clock(),kernel.Blocked)) throw','if (!standing.WaitOne(StandMs)) throw','Go();','kernel.Create(','Volatile.Write(ref process,made);\n','Go();',
            '!kernel.Member(made,job) || kernel.Active(job)!=1) throw','if (!state.Release(clock(),kernel.Blocked)) throw','if (!kernel.Resume(thread)) throw','if (!state.Arrive(clock())) throw',
            '} catch {','long failed=clock();','state.Abort(failed,clock(),made!=null);','ask.Set();','wake.Set();','kernel.Kill(made);','throw;')
    assert re.search(r'state\.Release\([^\n]*\n\s*if \(!kernel\.Resume\(thread\)\)',start) and start.count('Go();')==2
    assert re.search(r'Volatile\.Write\(ref process,made\);\s*Go\(\);',start)
    assert 'void Go() { lock (gate) if (!state.Allowed(clock(),kernel.Blocked)) throw' in cage and cage.count('kernel.Resume(')==1 and cage.count('kernel.Create(')==1
    # A look: its beginning, the process before the count, and one of two entries.
    look=body(cage,'void Look() {','void Watch() {')
    ordered(look,'state.Look(clock());','kernel.Exited(target)','if (gone) known=clock();','kernel.Code(target!)','kernel.Active(job)','state.See(known,clock(),gone,code,left);','catch (Exception error) {','if (known==0) known=clock();','state.Blind(known,clock(),Number(error));')
    # The watch: only the hand ends the job. A watch that fails says so and orders it.
    ordered(body(cage,'void Watch() {','int Pace'),'while (!Judge()) wake.WaitOne(Pace);','} catch {','state.Break();','Settle();','Finish();')
    ordered(body(cage,'bool Judge() {','\n    }'),'closed=state.Judge(clock());','wanted=state.Wanted;','empty=state.Known && state.Left==0;','if (closed) Settle();','if (wanted) ask.Set();','if (empty) standing.Set();')
    assert cage.count('standing.Set()')==1 and cage.count('kernel.End(')==1
    ordered(body(cage,'void Strike() {','bool Taken()'),'ask.WaitOne();','ref over) && ending?.Verdict!=Verdict.Unproven) return;','while (Taken()) {','kernel.End(job)','state.Return(fault);')
    # All threads are there before anything can need them, and none is left if one is missing.
    ordered(body(cage,'internal Cage(Kernel kernel,','public Task<Ending>'),'if (kernel.Blocked) throw','kernel.Job(Most);','kernel.Begin(Eyes,Look);','kernel.Begin(Fist,Strike);','kernel.Begin(Guard,Watch);',
            '} catch {','ref over,true','ask.Set();','job.Dispose();','throw;')
    assert 'new Thread' not in cage and 'Task.Run' not in cage and 'ThreadPool' not in cage and calls.count('new Thread(')==1==calls.count('IsBackground=true')
    # Unproven keeps the handles in the step that says so, and there is no way out of the chain.
    ordered(body(cage,'void Settle() {','\n    }'),'ending=new Ending(','if (ending.Verdict==Verdict.Unproven) kernel.Keep(this);')
    ordered(body(cage,'void Finish() {','\n    }'),'ref over,true','ask.Set();','if (ending!.Verdict!=Verdict.Unproven) {','process?.Dispose();','job.Dispose();','ended.TrySetResult(ending);')
    assert 'internal bool Blocked => Volatile.Read(ref held)!=null;' in calls and not re.search(r'\bheld=|\block\b',calls.replace('held=false',''))
    assert 'do cage.Next=Volatile.Read(ref held); while (Interlocked.CompareExchange(ref held,cage,cage.Next)!=cage.Next);' in calls and 'Next=' not in cage
    # The system calls.
    assert 'const uint KillOnClose=0x2000,ActiveLimit=8;' in calls and 'CreateJobObjectW(0,0)' in calls
    ordered(body(calls,'SafeFileHandle Job(uint most) {','internal static Limits Read('),'SetInformationJobObject(','Read(job)','found.Flags!=limits.Flags || found.Active!=most')
    assert ',0,0,false,\n                Suspended|Detached|Unicode|Extended,' in calls and 'const uint JobList=0x0002000D;' in calls
    ordered(calls,'WaitForSingleObject(process,0) switch {','0=>true,','258=>false,','_=>throw')
    assert calls.count('Require(Query')==2 and 'ResumeThread(thread)==1;' in calls
    # The evidence says nothing about a request. The words have to stay.
    assert 'must be judged on its own. Cleared does not settle it.' in raw and 'enum Verdict { Cleared, Unclean, Unproven }' in cage
    # The cases: each once, numbered in order, and in each what makes it one.
    listed=re.findall(r'Of\("(\w+)","([a-z0-9-]+)"',cases)
    assert [x for x,_ in listed]==[str(i) for i in range(1,COUNT+1)] and len({y for _,y in listed})==COUNT
    def case(name): return cases.split('"'+name+'",()=>{',1)[1].split('\n        })',1)[0]
    for name,parts in {
        'one-deadline':('s.Reach(8999);','s.Now=9000;'),'stop-from-its-source':('s.Cage.Stop(14000);','Due==22000','t.End()'),'zero-is-not-gone':('Count=_=>0','s.Alive'),
        'late-handle':('s.Calls.Gone=',),'seen-too-late':('if (gone && left==0) s.Now=9000;',),'one-failed-look':('Fault:5',),
        'no-look-at-all':('BeforeLook=()=>throw','Blocked(s.Calls)'),'end-refused':('Endable=()=>false','s.Ended(2);'),
        'end-hangs':('BeforeEnd=s.Hang;','s.Arrived();','s.Returned(); // and that has been entered\n            Thread.Sleep(100);\n            Check(s.Cage.Ended.Result==end && s.Calls.Ends==1','Holds(s.Cage)','Blocked(s.Calls)'),'look-hangs':('BeforeLook=s.Hang;','s.Arrived();','s.Dies(5000);'),
        'resume-hangs':('BeforeResume=s.Hang;','s.Arrived(5000);'),'start-stuck-unasked':('BeforeResume=s.Hang;','Due==1000+State.LaunchMs+State.StopMs'),
        'created-after-the-verdict':('BeforeCreate=s.Hang;','Resumes==0','s.Now=10999;','s.Returned();','s.Ended(ends+1);'),'created-after-the-deadline':('BeforeCreate=s.Hang;','s.Now=9500;'),
        'stopped-while-created':('Made=()=>s.Cage.Stop();',),'no-watch-no-start':('BeforeLook=x.Hang','Count=_=>1','{ Interlocked.Increment(ref faults); throw new InvalidOperationException(); }','Check(Refused<InvalidOperationException>(cage,"--wait") && calls.Creates==0);','Check(Volatile.Read(ref faults)>0 && cage.Due!=0);'),
        'five-and-no-more':('Active(s.Cage.Job)==5','Code:3'),'owner-gone':('lived.WaitOne(0)','Endable=()=>false'),
        'frozen-supervisor':('NtSuspendProcess','up.WaitOne'),'frozen-owner':('NtSuspendProcess','State.StopMs+State.ProofMs+500','NtResumeProcess'),'busy-pool':('==room','queued=Math.Max(400,room+200)','i<queued;'),
        'watch-misses-the-proof-time':('s.Reach(8999);','s.Now=11000;','s.Ended(1);','s.Dies();'),'stop-from-long-ago':('s.Cage.Stop(10000);','s.Ended(1);','s.Dies();'),
        'look-hangs-unasked':('BeforeLook=s.Hang;','s.Arrived();','Due==1000+State.LookMs+State.StopMs','s.Dies();'),'look-comes-back-late':('BeforeLook=s.Hang;','s.Free();','Fault:1460'),
        'created-behind-the-limit':('s.Now=1000+State.LaunchMs;','Resumes==0','Cleared(t.End());'),'resumed-behind-the-limit':('BeforeResume=','Ran:true'),
        'stop-around-the-permission':('Inside=()=>s.Cage.Stop();','BeforeResume=()=>t.Cage.Stop();'),'stop-behind-the-verdict':('!s.Cage.Stop(12000) && s.Cage.Disputed','good==t.Cage.Disputed','Check(asked && called);','!answer && u.Cage.Disputed','before=v.Cage.Stop(1000); said.Set();','said.WaitOne(10000)','before && !v.Cage.Disputed','Check(Volatile.Read(ref hit));','Kernel.Real.Active(t.Cage.Job)==0','catch (TimeoutException error) when (Is<TimeoutException>(error))','closed=t.Cage.State.Closed && !t.Cage.State.Expired;','Check(late==null || (closed && counted && !good));','last is {Verdict:Verdict.Unproven,Ran:true} && t.Cage.Due==9000','reached && t.Calls.Resumes==1','finally { inside.Set(); }'),
        'made-before-the-block':('member.WaitOne(15000)','there.WaitOne(15000)','finally { on.Set(); }','Is<InvalidOperationException>(atThird) && Is<InvalidOperationException>(atFourth) && freed==2','Check(Refused<InvalidOperationException>(second,"--wait"));','Creates==3','Resumes==1'),'waiting-for-the-lock':('s.Taken.WaitOne(10000)','s.Now=1200;','s.Now=9100;','t.Caller=Cage.Eyes;','finally { on.Set(); }','finally { off.Set(); }','!Volatile.Read(ref stuck)','&& there)','!Volatile.Read(ref held)'),
        'failed-later-in-the-look':('Due==10500','s.Reach(10499);','s.Now=10500;','t.Cage.Due==9000'),
        'resumed-behind-the-verdict':('AfterResume=s.Hang;','s.Cage.Stop(10000);','OnWatch=()=>throw','Check(Is<TimeoutException>(start.Result) &&'),'watch-breaks':('OnWatch=()=>throw','s.Dies();'),'no-thread':('Last!.IsClosed',)}.items():
        for part in parts: assert part in case(name),(name,part)
    assert 'Stop()' not in case('look-hangs-unasked')+case('start-stuck-unasked')
    # Sleeps stand where time itself is the case, and nowhere as a guess.
    assert re.findall(r'Thread\.Sleep\((.*?)\);',cases.split('static readonly (string Id',1)[1])==['100','delay','State.StopMs+State.ProofMs+500']
    # What was one limit for all stays one, what had to hold at once is asked at once, and nothing is given longer.
    for name,part in (('made-before-the-block','            Until(()=>second.Ended.IsCompleted && third.Ended.IsCompleted && fourth.Ended.IsCompleted,15000);\n'),
                      ('created-after-the-verdict','            Until(()=>!s.Alive && Kernel.Real.Active(s.Cage.Job)==0,5000);\n'),
                      ('five-and-no-more','s.End(25000-(int)clock.ElapsedMilliseconds)'),('five-and-no-more','ready.WaitOne(25000)'),('one-failed-look','Until(()=>Volatile.Read(ref failures)>20,5000);'),
                      ('end-hangs','s.Dies(5000);'),('look-hangs','s.Dies(5000);'),('owner-gone','s.End() is'),('frozen-owner','up.WaitOne(15000)'),('busy-pool','==room,10000);'),
                      *((name,'s.Arrived(5000);') for name in ('resume-hangs','start-stuck-unasked','created-after-the-verdict','created-after-the-deadline'))):
        assert case(name).count(part)==1,(name,part)
    assert case('made-before-the-block').count('Until(')==1 and case('made-before-the-block').count('.IsCompleted')==3
    assert not re.search(r'foreach[^\n]*(\{\s*)?Until\(',cases) and '.Join()' not in cases and not re.search(r'\n *\w+\.WaitOne\(',cases)
    # At one time of the clock, turns and real time, as long as the first version watched it.
    quiet=body(cases,'internal void Quiet(','\n    }')
    ordered(quiet,'var clock=Stopwatch.StartNew();','long at=Now;','Turns(line);','while (clock.ElapsedMilliseconds<milliseconds) Thread.Sleep(5);','Watched(line);','Cases.Check(Now==at,line);')
    ordered(body(cases,'internal void Watched(','\n    }'),'>=from+3 ||','Cases.Check(!Cage.Ended.IsCompleted,line);')
    ordered(body(cases,'internal void Turns(','\n    }'),'>=from+3 ||','Watched(line);')
    for name,part in (('stop-then-exit','s.Start("--until "+go);\n            s.Quiet(300);\n            Check(s.Cage.Due==0);'),('one-deadline','s.Reach(8999);\n            s.Quiet(300);\n            Check(s.Alive'),
                      ('stop-from-its-source','s.Reach(21999);\n            s.Quiet(200);\n            Check(s.Alive'),('zero-is-not-gone','s.Reach(8999);\n            s.Quiet(400);\n            Check(s.Alive'),
                      ('late-handle','s.Reach(8999);\n            s.Quiet(300);\n            Volatile.Write(ref told,true);'),('number-is-not-the-process','            s.Quiet(50);\n            Volatile.Write(ref told,true);'),
                      ('no-look-at-all','s.Now=10999;\n            s.Quiet(100);\n            s.Now=11000;'),('start-stuck-unasked','s.Reach(1000+State.LaunchMs-1);\n            s.Quiet(300);\n            Check(s.Cage.Due==0);'),
                      ('created-after-the-deadline','s.Now=9500;\n            s.Ended(1);\n            s.Quiet(200);\n            Check(!s.Cage.Ended.IsCompleted && !start.IsCompleted);\n            s.Free();'),
                      ('frozen-supervisor','s.Reach(8999);\n            s.Quiet(300);\n            Check(s.Alive')): assert case(name).count(part)==1,(name,part)
    # Each barrier with its number, then and when the call is over.
    for name,what in (('resume-hangs','Resumes'),('start-stuck-unasked','Resumes'),('created-after-the-verdict','Creates'),('created-after-the-deadline','Creates')):
        ordered(case(name),'s.Arrived(5000);\n            Check(Volatile.Read(ref s.Calls.'+what+')==1);','s.Free();','Until(()=>start.IsCompleted,10000);','(start.Result)','s.Calls.'+what+'==1')
    # Barriers have limits of their own. All of them together have what the first version had.
    for name,limit in (('no-look-at-all',17100),('end-refused',17000),('end-refused-once',16900),('end-hangs',17000),('look-hangs',17000),('resume-hangs',16700),('created-after-the-verdict',17000)):
        ordered(case(name),'var clock=Stopwatch.StartNew();','s.Now=9000;',f's.End({limit}-(int)clock.ElapsedMilliseconds)')
        assert case(name).count('s.End(')==1,name
    # A refusal is of one type, named where it is expected. Only Outcome takes any, and gives it back.
    assert 'catch (T error) when (Is<T>(error)) { return true; }' in cases and '=> error?.GetType()==typeof(T);' in cases
    assert cases.count('catch (Exception error)')==2 and 'when (error is not Missed) { return error; }' in cases and not re.search(r'catch *\{|Refused\(',cases)
    for name,types in (('stopped-before-start',['InvalidOperationException']),('stopped-while-created',['InvalidOperationException']),('stop-and-start-race',['InvalidOperationException']),('not-contained',['InvalidOperationException']),
                       ('no-such-program',['System.ComponentModel.Win32Exception','InvalidOperationException']),('no-watch-no-start',['InvalidOperationException']*3),('created-behind-the-limit',['InvalidOperationException']),
                       ('resumed-behind-the-limit',['TimeoutException']),('stop-around-the-permission',['InvalidOperationException'])): assert re.findall(r'Refused<([\w.]+)>',case(name))==types,name
    for name,part in (('resume-hangs','(Is<TimeoutException>(start.Result) || Is<InvalidOperationException>(start.Result))'),('start-stuck-unasked','(Is<TimeoutException>(start.Result) || Is<InvalidOperationException>(start.Result))'),
                      ('created-after-the-verdict','Is<InvalidOperationException>(start.Result)'),('created-after-the-deadline','Is<InvalidOperationException>(start.Result)'),('waiting-for-the-lock','start.Result==null')): assert part in case(name),name
    until=body(cases,'internal static void Until(','\n    }')
    ordered(until,'bool now=done();','Check(clock.ElapsedMilliseconds<milliseconds,line);','if (now) return;')
    assert 'return failed==0 ? 0 : 1;' in cases and '$"PASS {all.Length} cage cases"' in cases and 'if (result!="OK") failed++;' in cases
    assert '.Message' not in cases+runner and 'Skip' not in cases
    ordered(body(program,'case ["--many"','case ["--nest"'),'if (!Lives(out var one)) return','Signal(full).Set();','i<2;','if (!Refused()) return 25;','others[i].Kill();','if (!Lives(out _)) return 27;')
    assert body(program,'static bool Refused() {','\n    }').strip().split('\n')[-1].strip()=='return made.WaitForExit(2000) && !signal.WaitOne(0);' and program.count('catch (System.ComponentModel.Win32Exception)')==2==program.count('catch')
    assert 'clock.ElapsedMilliseconds<15000' in body(program,'static bool Lives(','\n    }') and program.count('inner.Ended.Wait(20000)')==2==program.count('.Ended.Wait(')
    ordered(body(program,'case ["--owner"','case ["--frozen"'),'if (!Signal(ready).WaitOne(20000)) return 6;','.Kill();')
    ordered(body(program,'case ["--frozen"','case ["--late"'),'using var alive=Signal(lives);','Peer.Start(inner,','TickCount64<due+State.ProofMs','Kernel.Real.Code(inner.Process!)!=0','==Verdict.Unproven ? 0 : 34;')
    # The runner: every gate once, all fixed at the exit, and one end that throws.
    assert f'$cases.Count -ne {COUNT} -or' in runner and '$limit=180000\n' in runner and '$most=65536\n' in runner and '[A-Za-z0-9_`]' in runner
    for gate in ("    if ($Result.Late -or $Result.Milliseconds -gt $Limit) { '","    if ($Result.Code -ne 0) { '","    if ($Result.Left -ne 0) { '","    if ($Result.Unread) { '",
                 "    if ($Result.OutputCut -or $Result.ErrorCut) { '","    if ($Result.ErrorBytes -ne 0) { '","$lines.Count -ne $Cases.Count+2","$lines[-1] -cne ''",
                 "$lines[-2] -cne \"PASS $($Cases.Count) cage cases\"","($passed -join '|') -cne ($Cases -join '|')","$wrong+='launcher stopped'","elseif ($line -cne '') { $withheld++ }",
                 "if ($withheld -ne 0) { $wrong+='unexpected output' }","$wrong+=@(Get-Wrong $result $limit $cases)"): assert runner.count(gate)==1,gate
    ordered(runner,'var clock=Stopwatch.StartNew();','if (pause>0) Thread.Sleep(pause);','CreateProcessW(file,','long rest=limit-clock.ElapsedMilliseconds;','rest<=0 ? 258u : WaitForSingleObject(process,(uint)rest);','result.Left=Active(job);',
            'result.Milliseconds=clock.ElapsedMilliseconds;','result.Late=wait!=0 || result.Milliseconds>limit;','TerminateJobObject(job,91)','var rests=Stopwatch.StartNew();','bool ended=first.Join(5000);','result.Unread=!(second.Join((int)Math.Max(0,5000-rests.ElapsedMilliseconds)) && ended);')
    assert runner.count('result.Left=')==runner.count('result.Late=')==runner.count('result.Milliseconds=')==1 and 'if (total>most) cut(0); else lock (kept) kept.Write(chunk,0,count);' in runner
    assert 'ReadToEnd' not in runner and runner.count("GetProcessesByName('LinkTests')")==1
    ordered(runner,"if ((Get-Left) -ne 0) { throw 'LinkTests process present' }",'$good=',"'--test'",'while (($named=Get-Left) -ne 0 -and $rest.ElapsedMilliseconds -lt 2000)',"if ($named -ne 0) { $wrong+='left processes by name' }")
    ordered(runner,"$good.Milliseconds=1001","Assert-Refused 'one millisecond too many'","Assert-Refused 'a late end' ([CageRun]::Run($Folder,'--late'","'--eight',$block,12000,$most,0)","'--eight',$block,12000,$most,8000)",'$slow.Code -ne [uint32]::MaxValue',"Assert-Refused 'a slow creation'","'--leave'","Assert-Refused 'a short remainder'","'--spill'",
            '!$spill.OutputCut -or !$spill.ErrorCut',"Assert-Refused 'too much on both streams'","'--test'")
    assert 'if ($found -cnotcontains $Reason) { throw' in runner
    assert runner.rstrip().endswith("if ($wrong.Count -ne 0) { throw 'Cage cases did not pass' }") and runner.count("'--test'")==1
    # In the run: once, behind the others, and a failure ends it. Never in the package.
    assert driver.count('LinkTests/cage.ps1')==1 and driver.count('$cageOK = $')==2
    ordered(driver,'CrossApp/supervise.ps1"','$cageOK = $false','$cage.Count -ne 1','LinkTests/cage.ps1"','$cageOK = $true','} catch { Write-Output "Cage cases FAILED" }',
            'Write-Output "Cage cageOK=$cageOK"',"throw 'CrossApp suite failure'","throw 'Supervisor suite failure'","if (!$cageOK) { throw 'Cage suite failure' }","'pack'")
    assert "-or $project -eq 'LinkTests/LinkTests.csproj') {" in driver and "'CrossApp','Link','LinkTests') {" in driver
    ordered(driver,'Assert-Payload $stage\n',"'^(Samdive\\.Link|LinkTests|CrossApp|Tests)\\.'",'Assert-Unshipped $stage\n','Assert-Payload "$run/check"\n','Assert-Unshipped "$run/check"\n')
    assert 'Link.csproj' not in app and 'Samdive.Link' not in app and 'LinkTests' not in package and 'Link.csproj' not in package
    assert '<OutputType>WinExe</OutputType>' in tests and 'PackageReference' not in link+tests and 'Include="../Link/Link.csproj"' in tests

checks(files)
S,C,K,T,P,R,D='Link/State.cs','Link/Cage.cs','Link/Kernel.cs','LinkTests/Cases.cs','LinkTests/Program.cs','LinkTests/cage.ps1','ci.ps1'
# The constants are named above, so each of these is told by what it does.
LAW=[
    ('(Out || Launch==Launch.Nothing)','true'),                 # the count alone
    ('Known && Left==0 && (','Known && ('),                     # the handle alone
    ('=> Known && ','=> '),
    ('if (now>=Due) return Step.Unclean;\n',''),                # late evidence
    ('if (now>=Due) return Step.Unclean;','if (now>Due) return Step.Unclean;'),
    (' && Code==0',''),(' && !Doubt && ',' && '),(' && !Felled) return',') return'),
    ('if (now>=Due+ProofMs) return Step.Unproven;\n',''),
    ('if (Starting) return Step.Wait;\n',''),
    ('return now>=Due || Launch','return now>Due || Launch'),   # found by the review
    ('return now>=Due || Launch==Launch.Aborted','return now>=Due && now<Due+ProofMs || Launch==Launch.Aborted'), # none behind the proof time
    ('step==Step.Unproven || Struck==0','Struck==0'),
    ('&& !Wanted && !Busy && again','&& again && step!=Step.Unproven'),
    ('if (!Gone && !Wanted && !Busy) Order(1);\n',''),
    ('Due==0 || until<Due) Due','Due==0) Due'),('Due==0 || until<Due) Due','Due==0 || until!=Due) Due'),
    ('Math.Min(at,now)','now'),
    ('Launch.Released);','Launch.Pending);'),
    ('now>=Called+LaunchMs) Expired','now>=Called+LaunchMs+10000) Expired'), # found by the review
    ('Fail(Called+LaunchMs,TimedOut)','Fail(now,TimedOut)'),    # the moment somebody looked
    ('Fail(Round+LookMs,TimedOut)','Fail(now,TimedOut)'),
    ('if (now>=Round+LookMs) Fail(Round+LookMs,TimedOut);\n',''),
    ('        Tick(now);\n        return !Closed','        return !Closed'),
    ('        Tick(now);\n        if (Closed || Expired) return false;','        if (Closed || Expired) return false;'),
    ('if (Closed || Expired) return false;\n',''),('if (Closed || Expired) return','if (Expired) return'),('if (Closed || Expired) return','if (Closed) return'),
    ('return !Closed && Due==0 && !blocked;','return !Closed && Due==0;'),
    ('return !Closed && Due==0 && !blocked;','return !Closed && !blocked;'),
    ('if (!Allowed(now,blocked)) return false;\n',''),
    ('if (blocked) Latch(at);\n',''),('Called=Math.Max(1,at)','Called=Math.Max(1,now)'),
    ('if (Closed && Result==Step.Cleared && moment+StopMs<=ClosedAt) Disputed=true;\n',''),
    ('moment+StopMs<=ClosedAt','moment+StopMs<ClosedAt'),
    ('if (Closed) return !Disputed;\n',''),
    ('        Doubt=true;\n',''),
    ('if (gone) Latch(at);\n',''),('if (gone) Latch(at);','if (gone) Latch(now);'),('Fail(at,fault)','Fail(now,fault)'),
    ('if (made) Felled=true;\n        Latch(at);','if (made) Felled=true;\n        Latch(now);'),
    ('if (made) Wanted=true;\n        if (Closed) return;','if (Closed) return;\n        if (made) Wanted=true;'),('if (made) Wanted=true;\n        if (Closed) return;','if (made) Wanted=true;'),
    ('if (made) Wanted=true;\n',''),
    ('Round-Since>=LingerMs','now-Since>=LingerMs'),
]
MUTATIONS=[(S,a,b) for a,b in LAW]+[
    (S,'StopMs=8000','StopMs=9000'),(S,'ProofMs=2000','ProofMs=5000'),(S,'LaunchMs=10000','LaunchMs=20000'),(S,'LookMs=2000','LookMs=20000'),(C,'Most=5','Most=6'),
    (C,'if (!standing.WaitOne(StandMs)) throw new InvalidOperationException("No watch");\n',''),
    (C,'empty=state.Known && state.Left==0;','empty=state.Known;'),
    (C,'            // Before anything else that could hang.\n            Go();\n',''),
    (C,'            lock (gate) if (!state.Release(clock(),kernel.Blocked)) throw new InvalidOperationException("Stopped");\n','            Go();\n'),
    (C,'            lock (gate) if (!state.Arrive(clock())) throw new TimeoutException();\n',''),
    (C,'if (wanted) ask.Set();','if (wanted) kernel.End(job);'),
    (C,'                state.Break();\n',''),
    (C,'            closed=state.Judge(clock());\n','            closed=state.Judge(clock()); kernel.Active(job);\n'),
    (C,'            closed=state.Judge(clock());\n            wanted=state.Wanted;\n            empty=state.Known && state.Left==0;\n            if (closed) Settle();\n        }\n',
       '            closed=state.Judge(clock());\n            wanted=state.Wanted;\n            empty=state.Known && state.Left==0;\n        }\n        if (closed) Settle();\n'),
    (C,'kernel.Keep(this)','job.Dispose()'),
    (C,'if (made!=null) try { kernel.Kill(made); } catch { }\n',''),
    (C,'lock (gate) counted=state.Stop','counted=state.Stop'),
    (C,'Stop() => Stop(clock())','Stop() => Stop(long.MaxValue)'),(C,'                    if (gone) known=clock();\n                    uint','                    uint'),(C,'if (gone) known=clock();','known=clock();'),
    (C,'state.Abort(failed,clock()','state.Abort(clock(),clock()'),(C,'state.Enter(entered,clock()','state.Enter(clock(),clock()'),
    (C,'                lock (gate) state.Look(clock());\n',''),
    (C,'            job.Dispose();\n            throw;','            throw;'),
    (K,'const uint KillOnClose=0x2000','const uint KillOnClose=0'),(K,'258=>false,\n        _=>throw new Win32Exception()','_=>false'),
    (K,'0,0,false,\n','0,0,true,\n'),(K,'Suspended|Detached','Detached'),(K,'ResumeThread(thread)==1','ResumeThread(thread)<=1'),
    (K,'Volatile.Read(ref held)!=null','false'),
    (K,'new SafeProcessHandle(created.Process,true)','new SafeProcessHandle(OpenProcess(created.Pid),true)'),
    (T,'Of("10","zero-is-not-gone"','Of("10","zero-is-gone"'),(T,'return failed==0 ? 0 : 1;','return 0;'),
    (T,'            s.Calls.BeforeLook=s.Hang;\n            s.Arrived();\n            Swift(','            Swift('), # found by the review
    (T,'            Check(clock.ElapsedMilliseconds<milliseconds,line);\n            if (now) return;','            if (now) return;\n            Check(clock.ElapsedMilliseconds<milliseconds,line);'),
    (P,'                    if (!Refused()) return 25;\n',''),(P,'                if (!Signal(ready).WaitOne(20000)) return 6;\n',''),(P,'TickCount64<due+State.ProofMs','TickCount64<0'),
    (T,'            Until(()=>second.Ended.IsCompleted && third.Ended.IsCompleted && fourth.Ended.IsCompleted,15000);\n            foreach (var cage in new[]{second,third,fourth}) Check(',
       '            foreach (var cage in new[]{second,third,fourth}) Until(()=>cage.Ended.IsCompleted,15000);\n            foreach (var cage in new[]{second,third,fourth}) Check('), # found by the review
    (T,'            Until(()=>second.Ended.IsCompleted && third.Ended.IsCompleted && fourth.Ended.IsCompleted,15000);\n',
       '            Until(()=>second.Ended.IsCompleted,15000);\n            Until(()=>third.Ended.IsCompleted,15000);\n            Until(()=>fourth.Ended.IsCompleted,15000);\n'),
    (T,'fourth.Ended.IsCompleted,15000','fourth.Ended.IsCompleted,30000'),(T,'!s.Alive && Kernel.Real.Active(s.Cage.Job)==0,5000','Kernel.Real.Active(s.Cage.Job)==0,5000'),
    # The first version is the least: how long is watched, how often, which type, what limit.
    *((T,f's.Quiet({ms});','s.Turns();') for ms in (400,200,100,50)),*((T,a+'s.Quiet(%d);'%ms,a+'s.Quiet(%d);'%(ms//2)) for a,ms in (('s.Start("--until "+go);\n            ',300),('s.Reach(8999);\n            ',300),('s.Reach(8999);\n            ',400),
        ('s.Reach(21999);\n            ',200),('s.Now=10999;\n            ',100),('s.Reach(1000+State.LaunchMs-1);\n            ',300),('s.Ended(1);\n            ',200))),
    (T,'            s.Quiet(300);\n            Volatile.Write(ref told,true);','            Volatile.Write(ref told,true);'),(T,'            s.Quiet(300);\n            Check(s.Alive && s.Calls.Ends==0);\n            s.Now=9000;\n            Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true});','            s.Now=9000;'),
    (T,'while (clock.ElapsedMilliseconds<milliseconds) Thread.Sleep(5);',''),(T,'        Turns(line);\n        while','        while'),(T,'            Check(!s.Cage.Ended.IsCompleted && !start.IsCompleted);\n            s.Free();','            s.Free();'),
    (T,'            s.Returned(); // and that has been entered\n',''),(T,'            Thread.Sleep(100);\n',''),
    (T,'Check(Volatile.Read(ref s.Calls.Resumes)==1);','Check(Volatile.Read(ref s.Calls.Resumes)>=1);'),(T,'Check(Volatile.Read(ref s.Calls.Creates)==1);','Check(Volatile.Read(ref s.Calls.Creates)>=1);'),
    (T,' && s.Calls.Resumes==1 && s.Calls.Creates==1);',');'),(T,' && s.Calls.Creates==1 && s.Calls.Resumes==0 && s.Cage.Process!=null',' && s.Calls.Resumes==0 && s.Cage.Process!=null'),
    (T,'(start.Result) && s.Calls.Creates==1 && s.Calls.Resumes==0);','(start.Result) && s.Calls.Resumes==0);'),
    (T,'Refused<InvalidOperationException>(cage,','Refused<Exception>(cage,'),(T,'catch (T error) when (Is<T>(error)) { return true; }','catch (Exception) { return true; }'),(T,'error?.GetType()==typeof(T)','error is T'),
    (T,'Volatile.Read(ref faults)>0 && ',''),(T,'catch (TimeoutException error) when (Is<TimeoutException>(error))','catch (Exception error)'),(T,'closed && counted && !good','counted'),(T,'Math.Max(400,room+200)','room+200'),
    *((T,f's.End({ms}-(int)clock.ElapsedMilliseconds)','s.End()') for ms in (17100,17000,16900,16700)),
    (P,'made.WaitForExit(2000) && !signal.WaitOne(0)','made.WaitForExit(15000) && !signal.WaitOne(0)'),(P,'made.WaitForExit(2000) && !signal.WaitOne(0)','made.WaitForExit(2000)'),
    (P,'if (!inner.Ended.Wait(20000)) return 31;','if (!inner.Ended.Wait(30000)) return 31;'),
    (R,"    if ((Get-Left) -ne 0) { throw 'LinkTests process present' }\n",''),(R,"    if ($named -ne 0) { $wrong+='left processes by name' }\n",''),(R,'-lt 2000','-lt 5000'),
    (R,'Math.Max(0,5000-rests.ElapsedMilliseconds)','5000'),(T,'before=v.Cage.Stop(1000); said.Set();','said.Set(); before=v.Cage.Stop(1000);'),
    (R,' -or $Result.Milliseconds -gt $Limit',''),(R,'long rest=limit-clock.ElapsedMilliseconds;','long rest=limit;'),(R,' || result.Milliseconds>limit',''),
    (R,"    if ($Result.Code -ne 0) { 'exit code' }\n",''),(R,"    if ($Result.Left -ne 0) { 'left processes behind' }\n",''),
    (R,'            result.Left=Active(job);\n','            Thread.Sleep(2000); result.Left=Active(job); result.Left=0;\n'),
    (R,"elseif ($line -cne '') { $withheld++ }",''),(R,'if (total>most) cut(0); else lock','lock'),
    (R,"if ($wrong.Count -ne 0) { throw 'Cage cases did not pass' }",''),(R,' -or $lines[-2] -cne "PASS $($Cases.Count) cage cases"',''),
    (R,"    Assert-Refused 'a short remainder' $short 30000 'left processes behind'\n",''),
    (D,"if (!$cageOK) { throw 'Cage suite failure' }\n",''),(D,'$cageOK = $false','$cageOK = $true'),(D,'Assert-Unshipped "$run/check"\n',''),
    (D," -or $project -eq 'LinkTests/LinkTests.csproj'",''),
]
missed=[]
for name,old,new in MUTATIONS:
    assert files[name].count(old)>=1,(name,old)
    try: checks(dict(files,**{name:files[name].replace(old,new,1)}))
    except (AssertionError,IndexError): continue
    missed.append((name,old,new))
if missed: raise SystemExit('Not caught: '+'\n'.join(map(repr,missed)))
print(f'Cage audit passed: 2560 states, 20000 random runs of the model, {len(MUTATIONS)} mutations caught, {COUNT} cases listed')
