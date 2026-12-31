"""Offline checks of the supervisor. Reads the sources and runs models in Python.
It does not compile or execute C#, and proves nothing about Windows."""
from pathlib import Path
import itertools
import re
root=Path(__file__).resolve().parent
NAMES=('Supervisor.cs','Program.cs','ContainedProcess.cs','Lease.cs','Round.cs','Ledger.cs','Halt.cs','Attention.cs',
       'Suite.cs','SupervisorCases.cs','PauseCases.cs','RepairCases.cs','RaceCases.cs','KillCases.cs')
files={name:(root/name).read_text() for name in NAMES}
RUNNER='supervise.ps1'
files[RUNNER]=(root/RUNNER).read_text()
def body(text,start,stop):
    return text.split(start,1)[1].split(stop,1)[0]
def ordered(text,*parts):
    offsets=[text.index(part) for part in parts]
    assert offsets==sorted(offsets) and len(set(offsets))==len(offsets),parts
def waits(text):
    return re.findall(r'(?:Task\.Delay|Thread\.Sleep)\(((?:[^()]|\([^()]*\))*)\)',text)
def bare(text): return re.sub(r'//.*','',text)
def checks(f):
    code,main,job,lease,rounds,ledger,halt,touch=(f[name] for name in NAMES[:8])
    shipped=bare(code.split('    // Synthetic descendants')[0]+main+job+lease+halt+touch)
    # What an ordered stop and its confirmation needed is gone, everywhere.
    assert not re.search(r'StopLine|MemoryMapped|Enrollment|unsettled|Entrust|Purge|SettleBy|\bProof\b|Passing|OnStop|closed/|stopping/|/stop/|\bLatch\b|Mutex|EventWaitHandle|Local\\\\',shipped)
    assert not (root/'StopLine.cs').exists() and not (root/'Enrollment.cs').exists()
    # One path for the shipped entry and for every test.
    assert 'public static Task<int> Panel() => Panel(Environment.ProcessPath ?? "");' in code
    assert 'public static Task<int> Panel(string ownerImage) => Shipped(Ledger.Home,ownerImage);' in code
    assert 'Supervise(new Plan(home,"--panel-host",long.MaxValue) {Owner=ownerImage});' in code
    # Without an argument it is its own owner, as ever. With the one that is new it is the main application in
    # its fixed place, found from this program itself. Behind the check for an administrator, and nothing is taken in.
    ordered(main,'IsInRole(WindowsBuiltInRole.Administrator))\n            return 2;\n','if (args is [] or ["--owned"]) {\n            int result=(args.Length==0 ? Supervisor.Panel() : Supervisor.Panel(Owner(Environment.ProcessPath))).GetAwaiter().GetResult();',
            'if (args is not ["--panel-host",var grantPipe,var expiry]')
    assert main.count('"--owned"')==2 and main.count('Supervisor.Panel(')==2 and len(re.findall(r'\bOwner\(',main))==2 and main.count('Samdive.exe')==1
    assert 'System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(self)) is {Length:>0} home ? System.IO.Path.Combine(home,"Samdive.exe") : "";' in main
    run=body(code,'internal static async Task<int> Supervise(Plan plan) {','// The only place a run is settled')
    ordered(run,'patron=plan.Hold(plan.Owner);','if (patron==null) return Unstarted;','ledger.Take();','door.Listen();',
            'if (!await door.Resumed) {','if (!door.Stopped) return','return await Rested(ledger,door) ? 0 : Unknown;','opened=true;','if (!await Timely(ledger.Begin,door.Limit)) return',
            'using var tree=new ContainedProcess(until+2500,outer:true)','if (door.Own(tree)) {','await Connect(tree,plan.Mode,until,door,plan);',
            'await Bind(tree,until,door.Cut);','await Monitor(tree,door);','} catch (Exception error) { plan.Fault=error; }','long due=door.Finish();',
            'bool gone=await tree.Drain(due);','bool stopped=door.Stopped;','door.Seal();','int result=!gone ? Unknown : stopped ? 0 : tree.Crashed ? 6 : Unknown;',
            'if (result==0 && await Proven(tree,ledger,due)) return 0;','if (stopped) await Timely(ledger.Denounce,now+AnswerMs);','return result==6 ? 6 : Unknown;',
            'return opened ? Unknown : Unstarted;','await door.Shut();','ledger?.Dispose();','patron?.Dispose();')
    assert re.findall(r'\breturn ([^;]+);',run)==['Unstarted','await Alarm(ledger,door) ? Unknown : Unstarted','await Rested(ledger,door) ? 0 : Unknown',
        'await Alarm(ledger,door) ? Unknown : Unstarted','0','result==6 ? 6 : Unknown','opened ? Unknown : Unstarted']
    ordered(body(code,'static async Task<bool> Proven(','// Shared by the shipped launch'),'if (!tree.TreeEmpty) return false;','tree.Dispose();',
            'return tree.Cleared && tree.Drains==1 && tree.Refusals==0 && await Timely(()=>ledger.Settle(due),due);')
    ordered(body(code,'static async Task<bool> Rested(','internal static async Task<int> Supervise('),'return await Timely(ledger.Rest,door.Limit);','catch (TimeoutException) { return false; }')
    assert code.count('ledger.Rest')==1 and code.count('Rested(')==2
    # What a run leaves for the log: a type, a number and a place in the source.
    assert '"Evidence@"+missing.Site : error.GetType().Name+"@"+error.HResult.ToString("X8");' in code
    assert 'throw new Evidence(Path.GetFileName(file),line);' in code and '.Message' not in code and 'CallerArgumentExpression' not in code
    assert code.count('ledger.Settle(')==1 and code.count('new ContainedProcess(')==1 and 'const int Unknown=5, Unstarted=8;' in code
    # Ending a job: at once, counted, and proven only by a count of zero and the end of the host, in time.
    # What owner-cage-3 got wrong: a record stood in front of what decides. Now the marks and the count come first, and the record behind them.
    strike=body(code,'internal bool Strike() {','bool Struck {')
    ordered(strike,'lock (arbitration) {','Attempts++;','bool met=process!=null;','var entered=Stamp();',
            'if (Attempts>Denials && TerminateJobObject(job,Forced)) {','felled=true;','struck|=met;','Jot(entered,true);','return true;',
            '} catch (ObjectDisposedException) { }','Refusals++;','Jot(entered,false);','return false;')
    assert strike.count('Jot(')==2 and strike.count('Refusals++;')==1 and strike.count('felled=true;')==1 and not re.search(r'\bnew\b|\.Add\(|\$"|ToArray|List<|Wrote\(|\bFlaw\b',strike)
    ordered(body(code,'public async Task<bool> Drain(long until) {','// One line for the log'),'Drains++;','bool none=Left()==0;','if (none && (process==null || Exited)) {','return Environment.TickCount64<until;',
            'if (Environment.TickCount64>=until) return false;','if (!none && !Struck) {','if (tries++==3) return false;','if (!Strike())')
    assert 'uint Left() { try { return Tally(Active()); } catch (Rejected) { return uint.MaxValue; } }' in code
    assert 'if (!member && Felled) throw new Rejected(Failure.Unproven);' in job
    # The door. Always begins paused, moves forward only, and ends the job itself.
    assert 'Phase phase=Phase.Paused;' in halt and 'enum Phase { Paused, Running, Stopping, Sealed }' in halt
    assert re.findall(r'\bphase=(Phase\.\w+);',halt)==['Phase.Paused','Phase.Stopping','Phase.Sealed','Phase.Sealed','Phase.Running','Phase.Sealed']
    ordered(body(halt,'bool Begin(bool stop) {','void Leave() {'),'if (phase is not (Phase.Paused or Phase.Running)) return false;','phase=Phase.Stopping;',
            'asked=stop;','deadline=now+StopMs;','_=cut.CancelAsync();','if (stop || faulted) tree?.Strike();','resumed.TrySetResult(false);','return true;')
    assert len(re.findall(r'\bdeadline=[^=]',halt))==1 and halt.count('Strike()')==1 and len(re.findall(r'\basked=[^=]',halt))==1
    assert 'internal void Stop() { lock (gate) Begin(true); }' in halt and 'internal long Finish() { lock (gate) { Begin(false); return deadline; } }' in halt
    assert 'internal bool Release(Func<bool> thaw) { lock (gate) return Runs() && thaw(); }' in halt
    ordered(body(halt,'bool Runs() {','// The user stopped the host'),'if (!patron.Alive) Begin(true);','return phase==Phase.Running;')
    ordered(body(halt,'internal bool Own(ContainedProcess tree) {','// Zero until the end has begun'),'lock (gate) {','this.tree=tree;','return Runs();')
    assert 'internal bool Stopped { get { lock (gate) return asked; } }' in halt and 'internal void Seal() { lock (gate) phase=Phase.Sealed; }' in halt
    ordered(body(halt,'void Fail() {','async Task Serve() {'),'lock (gate) {','faulted=true;','Leave();','Begin(false);')
    ordered(body(halt,'async Task Serve() {','async Task Answer() {'),'await wait(pipe,life.Token)','talking=true;','await Answer()','finally { talking=false; }',
            'pipe.Disconnect();','catch (OperationCanceledException) when (life.IsCancellationRequested) { }','catch { Fail(); }')
    ordered(body(halt,'async Task Keep() {','internal async Task Shut() {'),'lock (gate) {','if (now>=rest) Leave();','if (!patron.Alive) Begin(true);')
    ordered(body(halt,'internal async Task Shut() {','pipe.Dispose();'),'Leave();','phase=Phase.Sealed;','while (talking && now<limit-AnswerMs)','life.Cancel();')
    for text in ('StopMs=5000;','PauseMs=600000;','OfferMs=2000;','AnswerMs=1000;','ShutMs=2000;'): assert text in halt,text
    ordered(body(halt,'string Resume(Offer held,bool settled,string mark,long until) {','async Task Keep() {'),'if (!settled) return "blocked";',
            'if (mark!=held.Mark || !Holds(held,until)) return "void";','phase=Phase.Running;','resumed.TrySetResult(true);')
    ordered(body(halt,'bool Heard() {','// Inside the lock, at the step'),'if (!patron.Alive) return false;','if (now>=rest) Leave();','return true;')
    assert 'Heard() && phase==Phase.Paused && !stuck && now<until && now<held.Until;' in halt
    judge=body(halt,'async Task<string?> Judge(','// Inside the lock. The only step')
    ordered(judge,'if (!Heard()) return null;','if (acting) { held=offer; offer=null; }','if (echo==null) return null;',
            'if (verb=="stop") return Begin(true) ? "accepted/"+echo+"/"+StopMs : Word()+"/"+echo;','if (phase!=Phase.Paused) return Word()+"/"+echo;',
            'held.Action!=verb || held.Challenge!=echo || held.Task!=part[2] ||','held.Mark!=part[3] || now>=held.Until)) return "void/"+echo;','lame=stuck;',
            'ledger.Clear(held!.Mark,step=>Commit(held!,until,step));','else seen=ledger.See();','lock (gate) stuck=true;','if (!Heard() || now>=until) return null;',
            'if (phase!=Phase.Paused || verb=="look")','if (task!=part[2]) return "void/"+echo;','return Resume(held!,settled,seen.Mark,until)')
    assert halt.count('ledger.')==2
    answer=body(halt,'async Task Answer() {','// The digits to echo')
    ordered(answer,'if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var id) || id!=patron.Id || !patron.Alive) return;','timeout.CancelAfter(AnswerMs);',
            'long until=now+AnswerMs;','await Judge(','until,timeout.Token).ConfigureAwait(false);','if (reply==null) return;','await channel.Send(reply)')
    echo=body(halt,'static string? Echo(string[] part) {','// Inside the lock. Asked again')
    ordered(echo,'Guid.TryParseExact(text,"N",out _);','["look" or "stop",var n] when Digits(n)=>n,','["ask","clear" or "resume",var task,var n] when Digits(task) && Digits(n)=>n,',
            '["clear" or "resume",var n,var task,_] when Digits(n) && Digits(task)=>n,','_=>null')
    # One resumed thread per process, always behind a lock that a stop takes.
    assert sum(text.count('ResumeThread(thread)') for text in f.values())==1 and job.count('Thaw')==3
    ordered(job,'if (leased) Require(Supervisor.Bound && Supervisor.Covers(process));','ResumeCalls++;','return ResumeThread(thread)==1;',
            'Require(release==null ? Supervisor.Release(leased,Thaw) : release(Thaw));')
    assert 'internal static bool Release(bool leased,Func<bool> thaw) => attention.Release(()=>(!leased || Leased) && thaw());' in lease
    assert 'internal bool Release(Func<bool> thaw) { lock (gate) return !stopped && thaw(); }' in touch
    ordered(body(touch,'internal bool Stop() {','// A suspended thread'),'lock (gate) {','if (stopped) return false;','Volatile.Write(ref stopped,true);','return true;')
    assert touch.count('ref stopped')==2 and 'internal bool Free => !Stopped && clock()>=Interlocked.Read(ref quiet);' in touch
    ordered(body(code,'static async Task Connect(','static async Task Bind('),'door?.Cut.ThrowIfCancellationRequested();','plan.Suspended?.Invoke(tree);',
            'return door.Release(()=>Environment.TickCount64<until && plan.Thaw(thaw));','CreateLinkedTokenSource(door?.Cut ?? default);','actual!=tree.Id) throw new WrongPeer();')
    # What owner-cage-2 got wrong: "a termination was accepted" and "the creation failed" are two facts, and neither says why.
    # Each is written down between two moments of one count, on the thread that makes the call. A failed creation is told as
    # an end only when those moments show an accepted termination under way during it, and then as "Coincided", cause open.
    assert 'internal readonly record struct Moment(long Order,long Ticks);' in code and 'Moment Stamp() => new(Interlocked.Increment(ref order),Stopwatch.GetTimestamp());' in code
    assert 'internal readonly record struct Blow(Moment Entered,Moment Returned,bool Accepted);' in code
    assert 'internal readonly record struct Creation(Moment Before,Moment After,bool Done,int Error,bool Feigned);' in code
    # Room for the records is there before the job has an owner. Where one is written, only numbers go into it.
    part=bare(body(code,'sealed partial class ContainedProcess {','static partial class Supervisor {'))
    for text in ('const int Slots=8;','readonly Blow[] blows=new Blow[Slots];','int noted;','Creation made;','bool tried,torn;','internal Action<string>? Flaw;'): assert part.count(text)==1,text
    assert code.count('Stamp()')==5 and job.count('Stamp()')==1 and not re.search(r'List<|sealed record|\.Add\(|\bMade=',part) and not re.search(r'List<|\.Add\(|\bMade=',job) and part.count('new Blow[')==1
    assert 'internal Creation? Made { get { lock (arbitration) return tried ? made : null; } }' in code and 'internal Blow[] Blows { get { lock (arbitration) return blows[..noted]; } }' in code
    assert 'internal bool Torn { get { lock (arbitration) return torn; } }' in code
    ordered(body(code,'internal bool Crossed {','// Inside the lock, and behind the counts'),'lock (arbitration) {','if (torn || !tried) return false;','for (int i=0;i<noted;i++)',
            'if (blows[i].Accepted && blows[i].Entered.Order<made.After.Order && blows[i].Returned.Order>made.Before.Order) return true;','return true;\n                return false;\n')
    crossing=bare(body(code,'internal bool Crossed {','// Inside the lock, and behind the counts'))
    assert len(re.findall(r'\breturn\b',crossing))==3 and not re.search(r'felled|struck|Refusals|Attempts|Drains|Cleared|process\b',crossing)
    jot=body(code,'void Jot(Moment entered,bool accepted) {','// Behind the handles of a process')
    ordered(jot,'try {','Flaw?.Invoke("blow");','var returned=Stamp();','if (noted<Slots) blows[noted++]=new(entered,returned,accepted);','else torn=true;','} catch { torn=true; }')
    wrote=body(code,'void Wrote(Moment before,bool done,int error,bool feigned) {','// Tests only: a creation that calls nothing')
    ordered(wrote,'try {','Flaw?.Invoke("creation");','var after=Stamp();','lock (arbitration) {','made=new(before,after,done,error,feigned);','tried=true;','} catch { torn=true; }')
    # Neither can fail into anything but "torn", and neither touches what decides.
    for text in (jot,wrote):
        assert text.count('try {')==1==text.count('catch { torn=true; }') and text.lstrip().startswith('try {') and text.rstrip().endswith('}')
        assert not re.search(r'\bthrow\b|\bnew [A-Z]|\$"|ToArray|List<|felled|struck|Refusals|Attempts|Drains|Cleared|process\b|\bjob\b|\breturn\b',bare(text))
    assert part.count('Jot(')==3 and part.count('Wrote(')==2 and job.count('Wrote(')==1 and len(re.findall(r'\btorn=',part))==4 and len(re.findall(r'\b(?:tried|noted)(?:=|\+\+)',part))==2
    # The hole in a record is read by "Crossed" and by the log, and by nothing that decides.
    assert len(re.findall(r'\btorn\b',part))==7 and len(re.findall(r'\bTorn\b',bare(code.split('    // Synthetic descendants')[0]+job)))==2
    ordered(body(code,'internal bool Feign(int error,Action? during=null) {','// Ends every process in the job'),'Require(outer);','var before=Stamp();','during?.Invoke();',
            'Wrote(before,false,error,true);','return false;')
    # A failure of a record is never one that a shipped run can be given: only a test sets it.
    assert len(re.findall(r'\bFlaw=',shipped))==1 and 'using var tree=new ContainedProcess(until+2500,outer:true) {Denials=plan.Denials,Flaw=plan.Flaw};' in code
    assert 'public Action<string>? Flaw;' in code and re.findall(r'Flaw\?\.Invoke\("(\w+)"\)',code+job)==['blow','creation']
    # Never called by what is shipped.
    assert len(re.findall(r'\bFeign\(',shipped))==1
    # A created process is owned by its two handles before anything else happens, and nothing is made behind the call to do so.
    ordered(job,'check();\n            // No console for anybody','Created created=default;','int native=-1;','var host=new SafeProcessHandle();','using var thread=new SafeFileHandle();',
            'bool Make() {','var before=Stamp();','bool done=CreateProcessW(exe,command,0,0,Heir!=null,Suspended|','if (done) {','Marshal.InitHandle(host,created.Process);','process=host;',
            'Marshal.InitHandle(thread,created.Thread);','} else native=Marshal.GetLastWin32Error();','Wrote(before,done,done ? 0 : native,false);','return done;',
            'if (!(create==null ? Make() : create(Make))) {','int error=native;','if (Made is {} known && !known.Done) error=known.Error;','if (process==null) host.Dispose();',
            'throw new LaunchFailure(error,Crossed);','if (process==null) {\n                host.Dispose();\n                throw new Rejected(Failure.Unproven);\n            }\n            Id=created.Pid;','bool member;')
    make=body(job,'bool Make() {','// Judged once, behind the call')
    assert not re.search(r'\bnew\b|\$"|\bthrow\b|\btry\b|Require\(|Check\(',bare(make)) and make.count('CreateProcessW(')==1
    between=body(make,'AppContext.BaseDirectory,ref startup,out created);','Wrote(')
    assert bare(between).split()==['if','(done)','{','Marshal.InitHandle(host,created.Process);','process=host;','Marshal.InitHandle(thread,created.Thread);','}','else','native=Marshal.GetLastWin32Error();']
    assert job.count('created.Process')==2 and job.count('created.Thread')==2 and job.count('new SafeProcessHandle(created.Process,true)')==1 and job.count('process=host;')==1
    assert job.index('new SafeProcessHandle(created.Process,true)')>job.index('internal static System.Diagnostics.Process Fork(') and re.findall(r'\bprocess=(?!=)(\w+)',job)==['host','new','null']
    assert 'Require(create==null || outer);' in job and job.count('CreateProcessW(exe,')==2 and job.count('new LaunchFailure(')==2
    assert 'throw new LaunchFailure(Marshal.GetLastWin32Error(),false);' in job and job.count('Marshal.GetLastWin32Error()')==2 and 'GetHRForLastWin32Error' not in job
    assert '[DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]\n    static extern bool CreateProcessW(' in job
    ordered(body(job,'sealed class LaunchFailure : Exception {','sealed class MembershipFailure'),'internal int Error { get; }','internal bool Crossed { get; }',
            'internal LaunchFailure(int error,bool crossed) {','Error=error;','Crossed=crossed;',
            'HResult=error<0 ? unchecked((int)0x80004005) : unchecked((int)(0x80070000u|((uint)error&0xFFFF)));')
    connect=body(code,'static async Task Connect(','static async Task Bind(')
    ordered(connect,'},create:door==null || plan==null ? null : make=>plan.Create(tree,make));',
            'catch (Rejected) when (door is {Cut.IsCancellationRequested:true}) { throw new OperationCanceledException(); }',
            'catch (LaunchFailure error) {','if (plan!=null) plan.Unmade=error;','if (door!=null && error.Crossed) throw new Coincided();','throw;','if (plan?.Running!=null)')
    # Where the failure is caught nothing is read that can still change, nothing is wrapped, and no number of Windows is asked about.
    assert not re.search(r'Felled|Cut\b|Cancel|\.Error\b|HResult|InnerException|\bwhen\b|Stopped|Deadline',bare(body(connect,'catch (LaunchFailure error) {','if (plan?.Running!=null)')))
    assert bare(code).count('LaunchFailure')==2 and 'public Func<ContainedProcess,Func<bool>,bool> Create=(_,create)=>create();' in code
    assert 'sealed class Coincided : OperationCanceledException { }' in code and code.count('new Coincided(')==1 and code.count('new OperationCanceledException(')==1
    assert 'public LaunchFailure? Unmade;' in code and len(re.findall(r'\bUnmade=',code))==1
    assert 'internal bool Felled { get { lock (arbitration) return felled; } }' in code
    # What a launch is told as decides nothing: not the result, not the proof, not the ledger.
    verdict=''.join(line for line in bare(body(run,'long due=door.Finish();','} catch (Exception error) {')).splitlines(True) if 'Note($"' not in line)
    assert not re.search(r'Unmade|Crossed|Coincided|Fault|Made\b|Blows|[Tt]orn|\bFlaw\b|\bnoted\b|\btried\b',verdict+body(code,'static async Task<bool> Proven(','// Shared by the shipped launch')+ledger+halt)
    # The second line of a run for the log: numbers and fixed words, next to the first, and never in the ledger.
    ordered(run,'void Report() {','Note($"run {plan.Mode} result={result} stopped={stopped} gone={gone} spare={due-now} {tree.Facts()} fault={Told(plan.Fault)}");',
            'try { Note($"made {plan.Mode} {tree.Calls()} kept={Told(plan.Unmade)}"); } catch { }','Report();','if (plan.Judged!=null) await plan.Judged(tree,result);')
    said=body(code,'internal string Calls() {','static partial class Supervisor {')
    ordered(said,'string call="call=none";','if (Made is {} known)',
            'call=$"call={(known.Feigned ? "feigned" : "real")} done={known.Done} error={known.Error} order={known.Before.Order}-{known.After.Order} us={Micro(known.Before)}-{Micro(known.After)}";',
            'var all=Blows;','return $"{call} crossed={Crossed} torn={Torn} blows={all.Length}"+',
            'string.Concat(all.Select(blow=>$" {blow.Entered.Order}-{blow.Returned.Order}@{Micro(blow.Entered)}-{Micro(blow.Returned)}{(blow.Accepted ? "+" : "-")}"));')
    assert 'long Micro(Moment moment) => (moment.Ticks-origin)*1000000/Stopwatch.Frequency;' in code and 'readonly long origin=Stopwatch.GetTimestamp();' in code
    # The same shape in the suite and in the runner, and what Calls() writes fits it.
    CALLS=r'call=(none|(real|feigned) done=(True|False) error=-?\d{1,10} order=\d{1,9}-\d{1,9} us=\d{1,12}-\d{1,12}) crossed=(True|False) torn=(True|False) blows=\d{1,3}( \d{1,9}-\d{1,9}@\d{1,12}-\d{1,12}[+-]){0,8}'
    head,tail=CALLS.split('blows=')
    assert 'const string calls=@"'+head+'"+\n        @"blows='+tail+'";' in f['Suite.cs']
    assert r'@"|made --[a-z-]{1,24} "+calls+@" kept=(none|LaunchFailure@[0-9A-F]{8}))\z");' in f['Suite.cs'] and r'@"\A(?:run --[a-z-]{1,24} result=' in f['Suite.cs']
    runner=f[RUNNER]
    native=CALLS.replace(r'\d','[0-9]').replace('(True|False)','"+Yes+"').replace('(','(?:')
    head,tail=native.split(' blows=')
    assert head.endswith('+"') and 'const string Calls="'+head[:-1]+'\n            " blows='+tail+'";' in runner
    assert 'Kept="(?:none|LaunchFailure@[0-9A-F]{8})";' in runner and 'Whole("  (?:here|child) made --[a-z-]{1,24} "+Calls+" kept="+Kept),' in runner
    # A round of the watch, and what the rounds come to: one shape each, the same in the suite and in the runner.
    assert r'@"\AWATCH \d{1,3} gap=\d{1,6} armed=(True|False) entered=(True|False) code=-?\d{1,3} (unjudged|"+' in f['Suite.cs']
    assert r'@"result=\d{1,3} fault=(none|Evidence@[A-Za-z]{1,32}\.cs:\d{1,5}|[A-Za-z0-9_`]{1,64}@[0-9A-F]{8}) "+' in f['Suite.cs']
    assert r'@"kept=(none|LaunchFailure@[0-9A-F]{8}) resumes=\d{1,9} "+calls+@")\z");' in f['Suite.cs']
    assert 'static readonly Regex watch=Whole("WATCH [0-9]{1,3} gap=[0-9]{1,6} armed="+Yes+" entered="+Yes+" code=-?[0-9]{1,3} (?:unjudged|"+\n            "result=[0-9]{1,3} fault="+Told+" kept="+Kept+" resumes=[0-9]{1,9} "+Calls+")");' in runner
    assert 'static readonly Regex sum=Whole("WATCH rounds=([0-9]{1,3}) of ([0-9]{1,3}) sure=([0-9]{1,3}) crossed=([0-9]{1,3}) unmade=([0-9]{1,3}) both=([0-9]{1,3}) (observed|unobserved) [0-9]{1,9} of [0-9]{1,9} ms");' in runner
    # A round is counted by its own line, and the sum has to be what the lines came to.
    assert r'turn=new Regex(@"\AWATCH ([0-9]{1,3}) gap=[0-9]{1,6} armed=(True|False) entered=(True|False) ",RegexOptions.CultureInvariant);' in runner
    assert 'const int Turns=24;' in runner and len(re.search(r'int\[\] gaps=\{([\d,]+)\};',f['KillCases.cs'])[1].split(','))*2==24
    ordered(body(runner,'bool Counts(string line) {','bool Fits('),'if (++Rounds>Turns) return false;','Match match=turn.Match(line);','if (!match.Success) { unknown++; return true; }','if (match.Groups[1].Value!=(Rounds-1).ToString()) return false;',
            'if (match.Groups[2].Value!="True" || match.Groups[3].Value!="True") return true;','met=line.Contains(" crossed=True "),failed=line.Contains(" done=False ");','sure++;','if (met) crossed++;','if (failed) unmade++;','if (met && failed) both++;')
    assert 'bool Fits(string told,int seen) { int number=int.Parse(told); return number>=seen && number<=seen+unknown; }' in runner
    assert ('bool Agrees(Match told) => told.Groups[1].Value==Rounds.ToString() && told.Groups[2].Value==Turns.ToString() &&\n            Fits(told.Groups[3].Value,sure) && Fits(told.Groups[4].Value,crossed) && '
            'Fits(told.Groups[5].Value,unmade) && Fits(told.Groups[6].Value,both) &&\n            Joint(told) && (int.Parse(told.Groups[6].Value)==0)==(told.Groups[7].Value=="unobserved");') in runner
    ordered(body(runner,'bool Joint(Match told) {','bool Watch(string line) {'),'int More(int at,int seen) => int.Parse(told.Groups[at].Value)-seen;',
            'int more=More(3,sure),met=More(4,crossed),failed=More(5,unmade),two=More(6,both);','return two>=0 && two<=Math.Min(met,failed) && met+failed-two<=more && more<=unknown;')
    assert 'Say($"WATCH rounds={rounds} of {2*gaps.Length} sure={sure} crossed={crossed} unmade={unmade} both={both} {(both!=0 ? "observed" : "unobserved")} {now-begun} of {WatchMs} ms");' in f['Suite.cs']
    assert 'const int longest=600,most=512*1024;' in runner
    # The runner on the watch. A failure is kept the moment it is read, wherever it stands. A line of the watch counts only behind
    # every case, a round only before the sum, and the sum once, over as many rounds as there were lines.
    story=body(runner,'public sealed class Story {','// At most so many bytes of a line')
    assert 'WATCH' not in body(story,'static readonly Regex[] facts={','};') and runner.count('"WATCH')==6 and story.count('Whole("WATCH')==2
    ordered(story,'bool passed,counted;','public int Failed,Foreign,Disordered,Rounds,Sums;','public bool Cut,WatchFailed;',
            'public bool Clean => passed && begun==cases.Length && ended==cases.Length && Failed==0 && Foreign==0 && Disordered==0 && !Cut && Watched;',
            'public bool Watched => Sums==1 && counted && !WatchFailed;','bool Watch(string line) {','if (ended!=cases.Length || passed) { Wrong(); return true; }',
            'if (line=="WATCH FAIL") { Print(line); return true; }','Match match=sum.Match(line);','if (match.Success) {',
            'if (++Sums!=1 || !Agrees(match)) { Wrong(); return true; }','counted=true;\n                Print(line);\n                return true;','match=watch.Match(line);',
            'if (!match.Success && line!="WATCH unknown") return false;','if (Sums!=0) { Wrong(); return true; }','if (!Counts(line)) { Wrong(); return true; }','if (match.Success) Quote(match);',
            'public void Take(string line) {','if (line=="WATCH FAIL") WatchFailed=true;','if (line.StartsWith("WATCH ",StringComparison.Ordinal) && Watch(line)) return;','if (passed) { Wrong(); return; }')
    assert len(re.findall(r'\bWatchFailed=',story))==1 and len(re.findall(r'\bcounted=',story))==1 and len(re.findall(r'\bSums(?:=(?!=)|\+\+|--)|(?:\+\+|--)Sums\b',story))==1
    assert len(re.findall(r'\bRounds(?:=(?!=)|\+\+|--)|(?:\+\+|--)Rounds\b',story))==1 and story.count('Watch(line)')==1 and re.findall(r'return (\w+);',body(story,'bool Watch(string line) {','public void Take('))==['true']*4+['false','true','true','true']
    assert "    if ($result.Story.WatchFailed) { 'the watch failed' }\n" in runner and "    if (!$result.Story.Watched) { 'the watch was not summed up once over its rounds' }\n" in runner
    # The runner as it reads, line by line, against what the suite can write.
    # What the unknown lines can add together, against every way they can really be: not sure, or sure with either kind or both.
    joint=lambda add,unknown:0<=add[3]<=min(add[1],add[2]) and add[1]+add[2]-add[3]<=add[0]<=unknown
    for unknown in range(4):
        real={tuple(map(sum,zip((0,0,0,0),*lines))) for lines in itertools.product(((0,0,0,0),(1,0,0,0),(1,1,0,0),(1,0,1,0),(1,1,1,1)),repeat=unknown)}
        assert real=={add for add in itertools.product(range(-1,6),repeat=4) if joint(add,unknown)}
    def reads(lines,cases=2):
        state=dict(ended=0,passed=False,counted=False,rounds=0,sums=0,failed=False,wrong=0,stray=0,unknown=0)
        seen=[0,0,0,0] # sure, crossed, unmade, both
        ROUND=re.compile(r'WATCH \d{1,3} gap=\d{1,6} armed=(True|False) entered=(True|False) code=-?\d{1,3} (unjudged|result=\d{1,3} fault=(none|[A-Za-z0-9_`]{1,64}@[0-9A-F]{8}) kept=(none|LaunchFailure@[0-9A-F]{8}) resumes=\d{1,9} '+CALLS+')')
        SUM=re.compile(r'WATCH rounds=(\d{1,3}) of (\d{1,3}) sure=(\d{1,3}) crossed=(\d{1,3}) unmade=(\d{1,3}) both=(\d{1,3}) (observed|unobserved) \d{1,9} of \d{1,9} ms')
        def watch(line):
            if state['ended']!=cases or state['passed']: state['wrong']+=1; return True
            if line=='WATCH FAIL': return True
            match=SUM.fullmatch(line)
            if match:
                state['sums']+=1
                told=[int(x) for x in match.groups()[2:6]]
                if state['sums']!=1 or match.group(1)!=str(state['rounds']) or match.group(2)!='24' or not all(a<=b<=a+state['unknown'] for a,b in zip(seen,told)) or not joint([b-a for a,b in zip(seen,told)],state['unknown']) or (told[3]==0)!=(match.group(7)=='unobserved'): state['wrong']+=1; return True
                state['counted']=True
                return True
            if not ROUND.fullmatch(line) and line!='WATCH unknown': return False
            if state['sums']!=0: state['wrong']+=1; return True
            state['rounds']+=1
            if state['rounds']>24: state['wrong']+=1; return True
            if line=='WATCH unknown': state['unknown']+=1; return True
            if line.split()[1]!=str(state['rounds']-1): state['wrong']+=1; return True
            if ' armed=True entered=True ' in line:
                met,unmade=' crossed=True ' in line,' done=False ' in line
                for i,more in enumerate((True,met,unmade,met and unmade)): seen[i]+=more
            return True
        for line in lines:
            if line=='WATCH FAIL': state['failed']=True
            if line.startswith('WATCH ') and watch(line): continue
            if state['passed']: state['wrong']+=1
            elif line=='CASE': state['ended']+=1
            elif line=='PASS': state['passed']=True
            else: state['stray']+=1
        return state['passed'] and state['ended']==cases and state['wrong']==0 and state['stray']==0 and state['sums']==1 and state['counted'] and not state['failed']
    sure='WATCH 0 gap=0 armed=True entered=True code=5 result=5 fault=Coincided@8013153B kept=LaunchFailure@80070005 resumes=0 call=real done=False error=5 order=1-4 us=10-90 crossed=True torn=False blows=1 2-3@20-30+'
    unsure='WATCH 1 gap=200 armed=False entered=True code=5 unjudged'
    sums=lambda n,s,c,u,b,most=24,word=None:f'WATCH rounds={n} of {most} sure={s} crossed={c} unmade={u} both={b} {word or ("observed" if b else "unobserved")} 900 of 12000 ms'
    total=lambda n:sums(n,1,1,1,1) if n else sums(0,0,0,0,0)
    at=lambda n,line:re.sub(r'^WATCH \d+',f'WATCH {n}',line)
    assert reads(['CASE','CASE',sure,unsure,'WATCH unknown',total(3),'PASS']) and reads(['CASE','CASE',total(0),'PASS'])
    # A line told as unknown leaves room for one, and no more. All 24 rounds, and what a line itself does not say.
    assert reads(['CASE','CASE',sure,'WATCH unknown',at(2,unsure),sums(3,2,2,2,2),'PASS']) and reads(['CASE','CASE',*(at(i,sure) for i in range(24)),sums(24,24,24,24,24),'PASS'])
    alone=sure.replace('crossed=True','crossed=False')
    assert reads(['CASE','CASE',alone,sums(1,1,0,1,0),'PASS']) and reads(['CASE','CASE',at(0,unsure),sums(1,0,0,0,0),'PASS'])
    for bad in ([sure,sure,sums(2,2,2,2,2)],[at(1,sure),total(1)],[sure,at(2,unsure),total(2)],[*(at(i,sure) for i in range(25)),sums(25,25,25,25,25)],[sure,sums(1,2,1,1,1)],[sure,sums(1,0,1,1,1)],[sure,sums(1,1,0,1,1)],
                [sure,sums(1,1,1,0,1)],[sure,sums(1,1,1,1,0)],[sure,sums(1,1,1,1,1,word='unobserved')],[sure,sums(1,1,1,1,1,most=25)],[alone,sums(1,1,0,1,1)],[sure,'WATCH unknown',sums(2,3,1,1,1)],[at(0,unsure),sums(1,1,0,0,0)],[sums(0,1,0,0,0)],
                ['WATCH unknown',sums(1,0,0,0,1)],['WATCH unknown',sums(1,0,1,1,1)],['WATCH unknown',sums(1,1,1,1,0)],['WATCH unknown',sums(1,1,1,0,1)],['WATCH unknown',sums(1,0,1,0,0)],[sure,'WATCH unknown',sums(2,2,1,1,2)]):
        assert not reads(['CASE','CASE',*bad,'PASS']),bad
    for bad in (['CASE','CASE',sure,total(1)],['CASE','CASE',sure,'PASS'],['CASE','CASE',sure,total(2),'PASS'],['CASE','CASE',sure,total(1),total(1),'PASS'],
                ['CASE','CASE',sure,total(1),sure,'PASS'],['CASE',sure,'CASE',total(1),'PASS'],[sure,'CASE','CASE',total(1),'PASS'],['CASE','CASE',sure,total(1),'WATCH FAIL','PASS'],
                ['CASE','WATCH FAIL','CASE',total(0),'PASS'],['CASE','CASE',sure,total(1),'PASS','WATCH FAIL'],['CASE','CASE',sure.replace('armed=True','armed=yes'),total(1),'PASS'],
                ['CASE','CASE',sure.replace(' torn=False',''),total(1),'PASS'],['CASE','CASE','WATCH unknown',total(0),'PASS'],['CASE','CASE',sure,total(1).replace(' sure=1',''),'PASS']):
        assert not reads(bad),bad
    def written(made,blows,torn=False):
        call='call=none' if made is None else 'call=%s done=%s error=%d order=%d-%d us=%d-%d'%made
        crossed=not torn and made is not None and any(ok and e<made[4] and r>made[3] for e,r,_,_,ok in blows)
        return '%s crossed=%s torn=%s blows=%d'%(call,crossed,torn,len(blows))+''.join(' %d-%d@%d-%d%s'%(e,r,x,y,'+' if ok else '-') for e,r,x,y,ok in blows)
    top=10**12-1
    for made in (None,('real',True,0,1,2,3,40),('real',False,5,2,5,0,top),('feigned',False,1359,10**9-1,10**9-1,top,top)):
        for count in (0,1,4,8):
            for torn in (False,True):
                line=written(made,[(3,4,top,top,i%2==0) for i in range(count)],torn)
                assert re.fullmatch(CALLS,line) and len('  child made --'+'a'*24+' '+line+' kept=LaunchFailure@80070005')<600,line
                assert len('WATCH 999 gap=999999 armed=False entered=False code=-99 result=5 fault='+'A'*64+'@80131500 kept=LaunchFailure@80070005 resumes=1 '+line)<600,line
    for bad in ('call=real done=True error=0 order=1-2 us=3-4 crossed=maybe torn=False blows=0','call=none crossed=False torn=False blows=1 1-2@3-4','call=none crossed=False torn=False blows=0 C:\\x',
                'call=real crossed=True torn=False blows=0','call=none crossed=False blows=0','call=none crossed=False torn=False blows=9'+' 1-2@3-4+'*9):
        assert not re.fullmatch(CALLS,bad),bad
    # The lease, and a host that says at any time that its user stopped it.
    watch=body(code,'static async Task Monitor(ContainedProcess tree,Door door) {','const int BeatMs=250;')
    ordered(watch,'CreateLinkedTokenSource(door.Cut);','timeout.CancelAfter(BeatMs+LeaseMs);','var hearing=link.Receive();','Task.Delay(BeatMs,door.Cut)',
            'timeout.CancelAfter(LeaseMs);','string word=await hearing;','if (word=="stop/"+tree.Key) {','door.Stop();','return;',
            'Check(challenge!="" && word=="alive/"+challenge && now-asked<LeaseMs && tree.Member);','tree.Renewals++;')
    host=body(lease,'static async Task<int> RunClient(','public static async Task<int> Await() {')
    ordered(host,'if (!Accept(role,grant,until,ref consumed)) {','ContainedProcess.InspectJob(parent,token);','await channel.Send("bound");','var hearing=link.Receive();',
            'if (await Task.WhenAny(hearing,halted.Task)==halted.Task) {','await link.Send("stop/"+key);','await Task.Delay(LeaseMs);',
            'string challenge=await hearing;','if (!Guid.TryParseExact(rest,"N",out _)) {','Check(now-Interlocked.Read(ref pulse)<LeaseMs);',
            'await link.Send("alive/"+challenge);','Interlocked.Exchange(ref validUntil,issued+LeaseMs);')
    ordered(body(lease,'public static void Halt() {','// The only way'),'if (attention.Stop()) halted.TrySetResult();')
    assert 'public static bool Bound => !attention.Stopped && Leased;' in lease and 'public static bool Ready => Bound && attention.Free;' in lease
    assert 'if (limits.Flags!=(KillOnClose|ActiveLimit) || limits.Active!=4) return JobCheck.Limits;' in lease
    # The four ways in the window, and the window itself, come to the same line.
    assert 'void FullStop() {\n        Supervisor.Halt();' in main and 'stop.Click+=(_,_)=>FullStop();' in main
    assert 'if (keys.Escape(Environment.TickCount64,e.IsRepeat)) FullStop();' in main and 'ModifierKeys.Shift)) FullStop();' in main
    assert '{ handled=true; FullStop(); }' in main and 'Closing+=(_,_)=>{ Supervisor.Halt(); closed=true;' in main and 'PreviewKeyDown+=OnKey;' in main
    ordered(body(main,'internal static int PanelHost(','sealed class PanelWindow'),'new Application().Run(panel);','Supervisor.Halt();','return Supervisor.Await()')
    assert 'samples.Add(child);' in main and 'void Interrupted(string text) {\n        Supervisor.Interrupt();' in main
    # Every wait of the shipped code, by argument.
    assert waits(code.split('    // Synthetic descendants')[0])==['30','10','10','BeatMs,door.Cut'] and waits(halt)==['50,life.Token','5']
    assert waits(lease.split('internal static bool Honorable(')[0])==['LeaseMs','2*LeaseMs'] and waits(ledger+touch)==[]
    # The ledger: appended to, never shortened, nothing in it means "go".
    assert not re.search(r'File\.Delete|File\.Move|File\.Write|SetLength|FileMode\.(?!OpenOrCreate|Open\b)|\.Delete\(|MoveFile|Truncate',ledger)
    assert len(re.findall(r'\benum\b',ledger))==1 and 'internal enum Reading { Settled, Open }' in ledger
    assert 'new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.WriteThrough);' in ledger
    assert 'public Action<FileStream> Sync=file=>file.Flush(true);' in ledger
    assert 'public Func<string,SafeFileHandle> Open=path=>CreateFileW(path,1,3,0,3,0x02000000,0);' in ledger
    assert 'internal const int Most=4*1024*1024, Room=1024;' in ledger
    whole=body(ledger,'static byte[] Whole(FileStream file) {','[DllImport')
    ordered(whole,'long size=file.Length;','if (size>Most) throw new IOException();','var bytes=new byte[(int)size];','file.ReadExactly(bytes);')
    judge=body(ledger,'static bool Settled(byte[] all) {','// Pins and checks')
    ordered(judge,'if (all.Length==0) return true;',"if (all[^1]!=(byte)'\\n') return false;","int start=all.AsSpan(0,all.Length-1).LastIndexOf((byte)'\\n')+1;",
            'byte[] before=all[..start];','var last=all.AsSpan(start);',
            'return last.SequenceEqual(Seal(before,"stopped")) || last.SequenceEqual(Seal(before,"unstarted")) ||','last.SequenceEqual(Seal(before,"cleared"));')
    assert '"seal "+kind+" "+before.Length+" "+Convert.ToHexString(SHA256.HashData(before))+"\\n");' in ledger
    take=body(ledger,'internal void Take() {','byte[]? Content() {')
    ordered(take,'if (used) throw new IOException();','used=true;','if (!Path.IsPathFullyQualified(place)) throw new IOException();','pin=disk.Open(place);',
            'if (pin.IsInvalid || !SamePath(disk.Final(pin),place) || !disk.Guarded(place)) throw new IOException();',
            'if (Directory.Exists(path) || File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;','file=disk.Hold(path);')
    assert 'try { if (file!=null) return disk.Load(file); }\n        catch (Exception error) when (Recoverable(error)) { }\n        doubtful=true;\n        return null;' in ledger
    assert 'all!=null && all.Length<=Most-Room && Settled(all) ? Reading.Settled : Reading.Open;' in ledger
    assert 'internal Reading Look() => See().Found;' in ledger
    ordered(body(ledger,'internal (Reading Found,string Mark) See() {','static string Mark('),'lock (turn) {','var all=Content();','if (Judge(all)==Reading.Open) alarmed=true;',
            'return (alarmed || doubtful ? Reading.Open : Reading.Settled,Mark(all));')
    assert 'all==null ? Unread : Convert.ToHexString(SHA256.HashData(all));' in ledger
    ordered(body(ledger,'void Put(byte[] line) {','// A seal that did not go through'),'file!.Seek(0,SeekOrigin.End);','disk.Write(file,line[..half]);','disk.Write(file,line[half..]);','disk.Sync(file);')
    ordered(body(ledger,'bool Doubt() {','// Counts only when'),'doubtful=true;','if (file!=null && file.Length<=Most) Put(','"\\nfail "+Guid.NewGuid().ToString("N")+"\\n"','return false;')
    # Latched: set to true only, and the alarm is taken back in one place.
    assert re.findall(r'\bdoubtful=(\w+)',ledger)==['true','true'] and re.findall(r'\balarmed=(\w+)',ledger)==['true','false'] and 'permit(()=>alarmed=false)' in ledger.split('internal bool Clear(')[1]
    append=body(ledger,'bool Append(byte[] before,byte[] line) {','// Before a launch.')
    ordered(append,'try { Put(line); }','{ return false; }',
            'var after=Content();','return after!=null && after.Length==before.Length+line.Length &&',
            'after.AsSpan(0,before.Length).SequenceEqual(before) && after.AsSpan(before.Length).SequenceEqual(line);')
    begin=body(ledger,'internal bool Begin() {','// The run could not be ended')
    ordered(begin,'var before=Content();','if (mine!=null || alarmed || doubtful || Judge(before)!=Reading.Settled) return false;','"open "+Guid.NewGuid().ToString("N")+"\\n"',
            'if (!Append(before!,line)) return false;','mine=before!.Concat(line).ToArray();','return true;')
    settle=body(ledger,'internal bool Settle(long until=long.MaxValue) {','// A stop during the pause.')
    ordered(settle,'lock (turn) {','var before=mine;','mine=null;','var now=Content();',
            'if (before==null || now==null || doubtful || !now.AsSpan().SequenceEqual(before) || Environment.TickCount64>=until) return false;',
            'return Append(before,Seal(before,"stopped")) && Environment.TickCount64<until || Doubt();')
    rest=body(ledger,'internal bool Rest() {','// The user has seen the alarm')
    ordered(rest,'lock (turn) {','var before=Content();','if (mine!=null || before==null || before.Length>Most-Room) return false;','bool settled=Settled(before);',
            'byte[] line=settled ? Seal(before,"unstarted") :','(before[^1]==(byte)\'\\n\' ? "" : "\\n")+"halt "+Guid.NewGuid().ToString("N")+"\\n");',
            'return (Append(before,line) || Doubt()) && settled && !alarmed && !doubtful;')
    clear=body(ledger,'internal bool Clear(string seen,Func<Action,bool>? permit=null) {','internal static Reading Peek(')
    ordered(clear,'lock (turn) {','if (mine!=null || doubtful) return false;','var before=Content();','if (before==null) return Doubt();',
            'if (Mark(before)!=seen || before.Length>Most-Room) return false;','if (!permit(()=>{ })) return false;','bool covered=Settled(before);','if (!covered) {','Seal(before.Concat(gap).ToArray(),"cleared")',
            'if (before.Length+line.Length>Most-Room) return false;',
            'if (!Append(before,line) || Judge(Content())!=Reading.Settled) return Doubt();','return permit(()=>alarmed=false) || !covered && Doubt();')
    assert re.findall(r'return ([^;]+);',clear)[:8]==['true','false','Doubt()','false','false','false','Doubt()','permit(()=>alarmed=false) || !covered && Doubt()']
    assert ledger.count('disk.Write(')==2 and ledger.count('Append(')==5 and ledger.count('Doubt()')==7

    assert 'internal bool Denounce() { lock (turn) return Doubt(); }' in ledger
    # The client admits its kernel parent and nobody else. No callback parameter.
    assert 'Task<int> Peer(string name,long cutoff,Func<Channel,Process,Task> exchange,bool fixture=false) {' in rounds
    assert 'if (!TrueParent(parent)) { Refused=Kin(parent); return 3; }' in rounds and 'sibling' not in rounds.split('static Refusal Kin(')[1]
    assert 'if (!Guid.TryParseExact(name,"N",out _)) { Refused=Refusal.Name; return 3; }' in rounds
    assert 'TrueParent(Process parent) => TrueParent(parent,Environment.ProcessPath);' in rounds
    ordered(rounds,'return Lineage(ParentId(),checked((uint)parent.Id),parent.StartTime.ToFileTimeUtc(),self.StartTime.ToFileTimeUtc(),',
            'parent.MainModule?.FileName,expectedPath) && !parent.HasExited;',
            'used==size && info.Parent>0 && info.Parent<=uint.MaxValue ? (uint)info.Parent : 0;',
            '!string.IsNullOrWhiteSpace(expectedPath) && Path.IsPathFullyQualified(expectedPath) &&',
            'recorded!=0 && recorded==candidate && candidateBorn<=selfBorn &&',
            'string.Equals(image,expectedPath,StringComparison.OrdinalIgnoreCase);')
    assert 'local.Parent==remote.Parent && local.Parent!=remote.Id' in rounds

    # The parent is the handle it handed over. No PID is opened, here or in any other shipped file.
    hold=body(halt,'internal static Patron? Hold(string image) {','public void Dispose() => handle.Dispose();')
    ordered(hold,'Environment.GetEnvironmentVariable(Given);','Environment.SetEnvironmentVariable(Given,null);','value>0 ? Adopt((nint)value,image) : null;',
            'if (!GetHandleInformation(value,out uint flags) || (flags&1)==0 || !SetHandleInformation(value,1,0)) return null;',
            'using var view=new SafeProcessHandle(value,false);','uint id=ContainedProcess.GetProcessId(view);',
            'if (id!=0 && GetProcessTimes(view,out long born,out _,out _,out _) &&',
            'GetProcessTimes(self.SafeHandle,out long mine,out _,out _,out _) &&','QueryFullProcessImageNameW(view,0,name,ref size) &&',
            'Round.Lineage(Round.ParentId(),id,born,mine,name.ToString(),image) && WaitForSingleObject(view,0)==258)',
            'return new Patron(new SafeProcessHandle(value,true),id);','catch { }\n            return null;')
    assert 'internal bool Alive => !handle.IsClosed && WaitForSingleObject(handle,0)==258;' in halt
    assert 'OpenProcess' not in halt+code+lease+main and 'GetProcessById' not in halt+code+main
    assert 'out copy,Watch,true,0))' in halt and 'const uint Watch=0x00101000;' in halt and halt.count('new Bequest(')==0
    # The suite: nothing is left out silently, and nothing overrides a failure.
    suite=f['Suite.cs']
    ids=re.findall(r'Of\("(\w+)","[a-z-]+"',suite)
    assert len(ids)==len(set(ids))
    gone='18 19 20 37 38 39 51 53 54 55 56 57 58 59 80 R6 R7 R18 R19 R21 R22 R23 R24 R25 R26 R27 R28'.split()
    assert set(ids)|set(gone)=={str(i) for i in range(1,84)}|{f'R{i}' for i in range(1,29)}|{f'S{i}' for i in range(1,21)} and not set(ids)&set(gone) and len(ids)==104
    assert re.findall(r'new\("(\w+)",(\d+),',suite)==[('base','30000'),('host','60000'),('stop','75000'),('state','45000'),('pause','60000')]
    ordered(body(suite,'public static async Task<int> Tests() {','\n}'),'count++;','Say($"BEGIN {item.Id} {item.Name}");','catch (Exception caught) { error=caught; }','failed.Add(item.Id);',
            'if (failed.Count!=0) {','return 1;','Say($"PASS {count} supervisor cases");','return 0;')
    # Its output goes to a public log: no message, no text of a child as it is.
    assert not re.search(r'\.Message\b|\.StackTrace\b|\{(?:folder|file|line)\}|\+(?:folder|file|line)\b|Console\.Error',bare(suite)) and suite.count('Console.')==2
    assert 'static string Told(string line) => shape.IsMatch(line) ? line : "unknown";' in suite and re.findall(r'Say\("  (?:here|child) "\+(\w+)',suite)==['Told']*3
    assert 'Check(now<end);' in suite and re.findall(r'failed\.(\w+)',suite)==['Add','Count','Count']
    cases=''.join(f[name] for name in NAMES[9:])+code
    for name in re.findall(r'Of\("\w+","[a-z-]+",([A-Z]\w+)\)',suite): assert re.search(r'static (?:async )?(?:Task|void)\w* '+name+r'\(',cases),name
    kill=f['KillCases.cs']
    # What was counted before the fifth design and still exists is still counted.
    # What the compiler refused once: a lone "_" of a lambda taken for a discard, and an import that was not there.
    assert 'Round.Peer(key,until,async (pipe,parent)=>{' in f['SupervisorCases.cs'].split('Task<int> Broker(')[1][:120]
    assert '[DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint id);' in f['SupervisorCases.cs']
    # What check10 showed: a request is two connections, and a run that fails for one reason must be clean otherwise.
    # What owner-cage-1 showed: where the end falls in a launch is not left to the scheduler. Each point is held until the end is through.
    cases60=f['SupervisorCases.cs']
    unheard=body(cases60,'static async Task StopUnheard(long end) {','// A request after')
    ordered(unheard,'foreach (string point in points) {','if (heard++<2) {','await lost.Task.WaitAsync(token);','injected=true;','throw new IOException("injected");','Check(result==5);','Broken(tree,point);','judged=true;',
            'Break(plan,point,tree=>{','Check(!tree.Felled && tree.Attempts==0);','lost.SetResult();','while (!tree.Felled)',
            'Check(await Run(plan)==5 && plan.Fault is OperationCanceledException && Launches==launched+1);','Check(injected && judged);','Kept(plan,point);',
            'Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);')
    # Every condition case 60 has on the mainline, as it is there, once, and on every pass of the loop.
    for text in ('string folder=Store();','int launched=Launches,heard=0;','var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+9000)) {',
                 'if (heard++<2) { await pipe.WaitForConnectionAsync(token); return; }','throw new IOException("injected");',
                 'Check(await Run(plan)==5 && plan.Fault is OperationCanceledException && Launches==launched+1);',
                 'Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);'): assert unheard.count(text)==1,text
    assert not re.search(r'\bcontinue\b|\bbreak\b|\breturn;|\bcatch\b|\btry\b|for \(|LaunchFailure',bare(unheard).replace('{ await pipe.WaitForConnectionAsync(token); return; }',''))
    ordered(body(cases60,'const int Staged=1359, StagedResult=unchecked((int)0x8007054F);','// The listener fails.'),'{"before","inside","behind","suspended"};','if (point=="suspended") { plan.Suspended=act; return; }',
            'if (point=="inside") return tree.Feign(Staged,()=>act(tree));','if (point!="behind") act(tree);','bool made=create();','if (point=="behind") { Check(made); act(tree); }','return made;',
            'Check(tree.TreeEmpty && tree.ResumeCalls==0 && tree.Drains==1 && tree.Refusals==0 && tree.Felled);','Check(tree.Attempts==1 || point is "before" or "behind" && tree.Attempts==2);',
            'if (point=="inside") Check(tree.Id==0 && !tree.HostExited);','if (point is "behind" or "suspended") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced);',
            # In front of the creation the host is really made. A creation that fails there is not taken for this.
            'if (point=="before") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==2);',
            'Check(known!=null && !tree.Torn && blows.Length==tree.Attempts && blows.All(blow=>blow.Accepted));','var made=known.GetValueOrDefault();','Check(made.Feigned==inside && made.Done==!inside && made.Error==(inside ? Staged : 0));',
            '"before"=>first.Returned.Order<made.Before.Order,','"inside"=>first.Entered.Order>made.Before.Order && first.Returned.Order<made.After.Order,','_=>first.Entered.Order>made.After.Order',
            'Check(tree.Crossed==inside);','static void Kept(Plan plan,string point) {',
            'Check((plan.Fault is Coincided)==inside && plan.Fault is {InnerException:null} && (plan.Unmade!=null)==inside);',
            'if (inside) Check(plan.Unmade is {Error:Staged,Crossed:true,HResult:StagedResult,InnerException:null});')
    assert (0x80070000|1359)==0x8007054F and sum(f[name].count('.Feign(') for name in NAMES)==4
    midway=body(kill,'static async Task Midway(long end) {','// S20. A record that cannot be written.')
    ordered(midway,'foreach (string point in points) {','Check(result==0);','Broken(tree,point);','judged=true;','Break(plan,point,tree=>{',
            '=="accepted/5000" && tree.Felled);','accepted=true;','==0 && judged && accepted);','Check(plan.Fault is OperationCanceledException && Launches==launched+1);',
            'Kept(plan,point);','Wellformed(before,State(folder),true);','Check(Peek(folder)==Ledger.Reading.Settled);',
            'foreach (string kind in new[]{"alone","refused","after","ahead"}) {','bool stop=kind!="alone",clean=kind is "after" or "ahead";','Denials=kind=="refused" ? 1 : 0,',
            'Check(tree.Attempts==0 && (tree.Made==null)==(kind!="ahead"));',
            '=="accepted/5000" && tree.Attempts==1 && tree.Refusals==(clean ? 0 : 1) && tree.Felled==clean);','if (kind=="after") Demand();',
            'bool made=tree.Feign(Staged,kind=="refused" ? (Action)Demand : null);','if (kind=="ahead") Demand();','tried=true;','return made;',
            'Check(result==(stop ? 0 : 5) && tree.TreeEmpty && tree.Id==0 && tree.Felled==clean);',
            'Check(tree.Attempts==(stop ? 1 : 0) && tree.Refusals==(clean ? 0 : tree.Attempts) && tree.Blows.Length==tree.Attempts);',
            'Check(!tree.Crossed && !tree.Torn && tree.Made is {Done:false,Error:Staged,Feigned:true});\n                    judged=true;','==(clean ? 0 : 5) && judged && tried);',
            'Check(plan.Fault is LaunchFailure && Launches==launched+1 && Peek(folder)==(clean ? Ledger.Reading.Settled : Ledger.Reading.Open));',
            'Check(ReferenceEquals(plan.Fault,plan.Unmade) && plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});')
    # S20, for what owner-cage-3 got wrong. A record that cannot be written: the refusal counts and the empty job is no clean end, half a
    # record is evidence of nothing, a process that was really created is held by its handle, and more terminations than slots are all counted.
    torn=body(kill,'static async Task Unwritten(long end) {','// Not a case: the watch.')
    ordered(torn,'Denials=1,','Flaw=kind=>{ if (kind=="blow") { flaws++; throw new OutOfMemoryException(); } },','bool made=tree.Feign(Staged,()=>{','Check(tree.Attempts==0 && !tree.Torn);',
            '=="accepted/5000" && tree.Attempts==1 && tree.Refusals==1 && !tree.Felled);','Check(result==0 && tree.TreeEmpty && tree.Id==0 && !tree.Felled);',
            'Check(tree.Attempts==1 && tree.Refusals==1 && tree.Torn && tree.Blows.Length==0 && !tree.Crossed);','Check(tree.Made is {Done:false,Error:Staged,Feigned:true});',
            '==5 && judged && tried && flaws==1);','Check(plan.Fault is LaunchFailure && ReferenceEquals(plan.Fault,plan.Unmade) && Launches==launched+1);',
            'Wellformed(before,State(folder),false,true);','Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);',
            'Flaw=kind=>{ if (kind=="blow") throw new OutOfMemoryException(); },','=="accepted/5000" && tree.Attempts==1 && tree.Refusals==0 && tree.Felled));',
            'Check(result==0 && tree.TreeEmpty && tree.Id==0 && tree.Felled && tree.Attempts==1 && tree.Refusals==0);',
            'Check(tree.Torn && tree.Blows.Length==0 && !tree.Crossed && tree.Made is {Done:false,Error:Staged,Feigned:true});','==0 && judged && tried);',
            'Wellformed(before,State(folder),true);','Check(Peek(folder)==Ledger.Reading.Settled);',
            'Flaw=_=>{ flaws++; throw new OutOfMemoryException(); },','Check(tree.LiveTree(1) && tree.Id!=0 && !tree.HostExited && tree.Made==null && tree.Torn && tree.Attempts==0);','held=true;',
            'Check(await Ask("stop")=="accepted/5000");','Check(result==0 && tree.TreeEmpty && tree.HostExited && tree.Total()==1 && tree.Ended==ContainedProcess.Forced);',
            'Check(tree.Attempts==1 && tree.Refusals==0 && tree.ResumeCalls==1 && tree.Felled);','Check(tree.Torn && tree.Made==null && tree.Blows.Length==0 && !tree.Crossed);',
            '==0 && judged && held && flaws==2);','Check(plan.Unmade==null && Launches==launched+1);',
            'using var tree=await Launch("--tree-stall",Math.Min(end,now+5000));','Check(tree.Made is {Done:true,Error:0,Feigned:false} && !tree.Torn && tree.Blows.Length==0);','tree.Denials=99;',
            'for (int i=1;i<=9;i++) Check(!tree.Strike() && tree.Attempts==i && tree.Refusals==i && tree.Torn==(i==9) && tree.Blows.Length==Math.Min(i,8));',
            'Check(tree.LiveTree(1) && !tree.Felled && tree.Blows.All(blow=>!blow.Accepted));','tree.Denials=0;',
            'Check(tree.Strike() && tree.Felled && tree.Attempts==10 && tree.Refusals==9 && tree.Blows.Length==8 && tree.Torn && !tree.Crossed);',
            'Check(await tree.Drain(now+2000) && tree.TreeEmpty && tree.Ended==ContainedProcess.Forced && tree.Attempts==10);')
    assert torn.count('Check(plan.Fault is LaunchFailure && ReferenceEquals(plan.Fault,plan.Unmade) && Launches==launched+1);')==2 and torn.count('judged=true;')==3
    assert torn.count('Check(plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});')==2 and torn.count('Wellformed(')==3
    assert not re.search(r'\bcontinue\b|\bbreak\b|\breturn;|\bcatch\b|\btry\b',bare(torn)) and 'Of("S20","records-fail",Unwritten)' in suite
    # The watch: real creations only, under a host that never stops anything itself, in a time of its own behind the groups. A round says
    # whether the listener was made to fail and whether the launch came to the creation. Only then is it judged, and then it is required.
    common=f['SupervisorCases.cs']
    assert '"--rogue-leftover" or "--rogue-deaf" or "--rogue-still" or "--rogue-mute" or' in common and 'if (round==3 && role is not ("--rogue-deaf" or "--rogue-still")) {' in common
    assert sum(bare(f[name]).count('"--rogue-still"') for name in NAMES)==3 and kill.count('"--rogue-still"')==1
    meet=body(kill,'static async Task<Seen> Meet(int round,long end) {','\n    }\n}')
    ordered(meet,'gap=gaps[round%gaps.Length];','bool injected=false,entered=false,crossed=false,unmade=false;','string? told=null;','var lost=new TaskCompletionSource();','var near=new ManualResetEventSlim();',
            'var plan=new Plan(()=>In(folder),"--rogue-still",Math.Min(end,now+LaunchMs)) {','if (heard++<2) {','await lost.Task.WaitAsync(token);','injected=true;',
            'throw new IOException("injected");','entered=true;','near.Set();','return make();',
            'told=$"result={result} fault={Told(plan.Fault)} kept={Told(plan.Unmade)} resumes={tree.ResumeCalls} {tree.Calls()}";','crossed=tree.Crossed;','unmade=tree.Made is {Done:false};',
            'try {\n                if (near.Wait(LaunchMs)) {','long until=Stopwatch.GetTimestamp()+gap*Stopwatch.Frequency/1000000;','while (Stopwatch.GetTimestamp()<until) Thread.SpinWait(20);',
            '}\n                lost.TrySetResult();\n            } catch { }','{IsBackground=true};','loose.Start();','int code=-1;','try { code=await Run(plan); }','catch { broken=true; }',
            'near.Set();\n        bool joined=loose.Join(JoinMs);','if (joined) near.Dispose();','bool sure=injected && entered,held=true;','if (sure) {',
            'try { held=!broken && code==5 && Launches==launched+1 && told!=null && Peek(folder)==Ledger.Reading.Open; }','catch { held=false; }',
            'return new($"WATCH {round} gap={gap} armed={injected} entered={entered} code={code} {told ?? "unjudged"}",','sure,held,joined,sure && crossed,sure && unmade);')
    assert not re.search(r'Feign|Denials|Tally|Suspended|Thaw|\bFlaw\b|\bCheck\(|using var|\.Join\(\)|\.Wait\(\)|rogue-plain',meet) and meet.count('injected=')==2 and meet.count('entered=')==3 and meet.count('entered=true;')==1 and meet.count('held=')==3
    assert meet.count('.Join(')==1 and meet.count('.Wait(')==1 and meet.count('Dispose()')==1
    assert 'static readonly int[] gaps={0,200,500,1000,1500,2000,3000,4000,6000,8000,12000,16000};' in kill
    assert 'sealed record Seen(string Line,bool Sure,bool Held,bool Joined,bool Crossed,bool Unmade);' in kill and 'const int LaunchMs=1000,JoinMs=1000;' in kill
    look=body(suite,'static async Task<bool> Lookout() {','public static async Task<int> Tests() {')
    ordered(look,'long begun=now,end=begun+WatchMs;','notes.Clear();','work=Task.Run(async()=>{','for (int turn=0;turn<2*gaps.Length && now<=end-RoundMs;turn++) {','var seen=await Meet(turn,end);',
            'lock (said) {','if (closed) return;','Say(roundShape.IsMatch(seen.Line) ? seen.Line : "WATCH unknown");','rounds++;','if (seen.Sure) sure++;',
            'if (seen.Crossed) crossed++;','if (seen.Unmade) unmade++;','if (seen.Crossed && seen.Unmade) both++;','try { frozen=notes.ToArray(); } catch { }','Check(seen.Held);','Check(seen.Joined);',
            'await work.WaitAsync(TimeSpan.FromMilliseconds(WatchMs));','Check(now<end);',
            'catch (Exception caught) { error=caught; }','lock (said) {\n            closed=true;\n            kept=frozen;','{(both!=0 ? "observed" : "unobserved")} {now-begun} of {WatchMs} ms");','if (error!=null) {','Say("WATCH FAIL");','if (work is {IsCompleted:true}) Explain(error);\n            else {\n                Blame(error);\n                foreach (string line in kept) Say("  here "+Told(line));\n            }',
            'if (work is {IsCompleted:true}) Sweep();','return error==null;')
    assert re.findall(r'\breturn ([^;]+);',look)==['error==null'] and re.findall(r'Check\(([^;]*)\);',look)==['seen.Held','seen.Joined','now<end'] and look.count('Sweep()')==1 and look.count('Say(')==4 and bare(look).count('notes')==2 and 'stores' not in look
    # A round is begun only while a whole one fits, at its worst: to the creation, the longest gap, the one end, the door, the thread.
    assert 'const int WatchMs=12000,RoundMs=LaunchMs+16+StopMs+ShutMs+JoinMs+84;' in suite and 'internal const int StopMs=5000;' in halt and 'const int ShutMs=2000;' in halt
    assert max(int(x) for x in re.search(r'gaps=\{([\d,]+)\}',kill).group(1).split(','))==16000 and 1000+16+5000+2000+1000+84==9100<12000
    # The other way a round can go, a pause that is not answered: two requests at their limit, and the door.
    assert 'using var budget=new CancellationTokenSource(2500);' in common and 2*2500+2000+1000<=9100
    ordered(body(suite,'public static async Task<int> Tests() {','\n}'),'Say($"GROUP {group.Name} {now-begun} of {group.Budget} ms");','Say($"TOTAL {now-all} ms");','Say($"LAG drains=','bool watched=await Lookout();',
            'if (failed.Count!=0) {','return 1;','if (!watched) return 1;','Say($"PASS {count} supervisor cases");','return 0;')
    # Five groups as they were, the watch behind them, and all of it inside the one limit of the runner.
    assert sum(int(budget) for _,budget in re.findall(r'new\("(\w+)",(\d+),',suite))+12000==282000<300000 and 300000-282000==18000 and '::Run($token,$Folder,$block,300000,' in runner
    # No case waits for a launch by polling its counter.
    assert not re.search(r'while \([^)]*\bLaunches\b',''.join(f[name] for name in NAMES[8:]))
    ordered(body(f['SupervisorCases.cs'],'static async Task Lying(long end) {','// What the observer'),'Check(result==0 && tree.TreeEmpty && tree.Ended==ContainedProcess.Forced && tree.Refusals==0 && !fired);','judged=true;','Check(fired && judged==(stage>1) &&')
    ordered(body(f['SupervisorCases.cs'],'static async Task Rechecked(long end) {','// For tests that then'),'Check(tree.TreeEmpty && tree.Ended==ContainedProcess.Forced);','judged=true;','Check(await Run(plan)==5 && judged);')
    race,common,again=f['RaceCases.cs'],f['SupervisorCases.cs'],f['RepairCases.cs']
    leftover=body(common,'static async Task Leftover(long end) {','\n    }')
    ordered(leftover,'foreach (int denials in new[]{0,1})','tree.Total()==2 && tree.Ended==ContainedProcess.Forced &&','tree.LiveTree(2) && tree.Total()==2;','Check(both);')
    assert 'tree.Renewals>=5 && tree.Total()==1 && (stall || tree.Ended==ContainedProcess.Forced)' in code and 'Total()==1' in f['PauseCases.cs']+again+common
    ordered(body(race,'static void Meanwhile(long until) {','// The shipped panel.'),'Check(!Stopping && Leased);','stopping.Start();',
            'Check(refused && Leased && late is {ResumeCalls:0,Id:>0});','Check(!Release(true,()=>throw new InvalidOperationException()) && Leased);',
            'Check(!Release(false,()=>throw new InvalidOperationException()));')
    ordered(body(race,'static int Arrivals(string events,string key)','// R16.'),'thread.Join();','x is {Status:DispatcherOperationStatus.Pending}',
            'if (waiting!=events.Length) Environment.Exit(7);','lane.Release(waiting);')
    assert 'await Ends("--race-"+pair,end,queued:2);' in race and suite.count(',queued:1)')==4
    # A check in a callback of a run that is expected to fail leaves a mark, set last and asked for outside.
    ordered(body(kill,'static async Task Spent(long end) {','// S16.'),'Check(tree.TreeEmpty && tree.Drains==0);\n                emptied=true;\n            },','Check(code==5 && judged && emptied);')
    ordered(body(kill,'static async Task Denied(long end) {','// S10.'),'Check(await Ask("stop")=="accepted/5000");\n                    accepted=true;','await Task.Delay(1000);',
            'Check(tree.LiveTree(1) && tree.Ended==null);\n                    judged=true;','Check(judged && accepted);')
    ordered(body(kill,'static async Task Retried(long end) {','// S11.'),'Check(await Ask("stop")=="accepted/5000");\n                accepted=true;','Check(judged && accepted);')
    ordered(body(f['PauseCases.cs'],'static async Task PausedAfterCrash(long end) {','// Forged content'),'await Until(()=>tree.Crashed,','crashed=true;','})==6 && crashed);')
    ordered(body(common,'internal uint Total() {','return counts.Total;'),'Require(outer);','Require(QueryCounts(')
    for text in ('Check(lane.WaitOne(0)==(i<queued));','Check(code==0 && judged && (lane!=null)==(queued!=0));',
                 'late=Volatile.Read(ref over) || stopped();','Check(word is "silence" or "eof" && warden.Tree.LiveTree(2));',
                 'Check(result==5 && tree.TreeEmpty && tree.ResumeCalls==0 && tree.Drains==1','Check(!await tree.Drain(start+300)',
                 'OnRecord(before,State(folder),alarm);'): assert text in kill,text
    for text in ('Check(result==0 && tree.TreeEmpty && tree.Total()==1 && tree.Ended==ContainedProcess.Forced);','Check(tree.Attempts==1 && tree.Refusals==0 && tree.ResumeCalls==1);',
                 'Check(result==5 && tree.LiveTree(1) && tree.Attempts==4 && tree.Refusals==4);','Check(now-asked>=5000 && now-heard<5000+StopSlack);',
                 'Check(told==ran && !late && !release(()=>throw new InvalidOperationException()));','Check(await Tell(warden,"resume")=="blocked"',
                 '=="void" && await Tell(next,"look")=="paused");'): assert text in kill,text
    return len(ids)
print('Supervisor source checks passed,',checks(files),'cases listed')
S,P,J,L,R,A,H,T,U,C,_,_,V,K=NAMES
attacks=[
    (H,'if (stop || faulted) tree?.Strike();',''),
    (H,'if (stop || faulted) tree?.Strike();','if (faulted) tree?.Strike();'),
    (H,'{ lock (gate) return Runs() && thaw(); }','{ lock (gate) if (!Runs()) return false; return thaw(); }'),
    (H,'{ lock (gate) return Runs() && thaw(); }','{ lock (gate) return thaw(); }'),
    (H,'return phase==Phase.Running;','return phase!=Phase.Sealed;'),
    (H,'if (phase is not (Phase.Paused or Phase.Running)) return false;','if (phase==Phase.Sealed) return false;'),
    (H,'asked=stop;','asked=true;'),
    (H,'deadline=now+StopMs;','deadline=now+2*StopMs;'),
    (H,'StopMs=5000;','StopMs=8000;'),
    (H,'this.tree=tree;\n                return Runs();','return Runs();'),
    (H,'if (!patron.Alive) Begin(true);\n                    }','}'),
    (H,'catch { Fail(); }','catch { }'),
    (H,'if (acting) { held=offer; offer=null; }','if (acting) held=offer;'),
    (H,'if (!settled) return "blocked";',''),
    (H,'Phase phase=Phase.Paused;','Phase phase=Phase.Running;'),
    (H,'id!=patron.Id || !patron.Alive','!patron.Alive'),
    (S,'int result=!gone ? Unknown : stopped ? 0','int result=stopped ? 0'),
    (S,'if (result==0 && await Proven(tree,ledger,due)) return 0;','if (result==0) return 0;'),
    (S,'tree.Refusals==0 && await','await'),
    (S,'if (stopped) await Timely(ledger.Denounce,now+AnswerMs);',''),
    (S,'return Environment.TickCount64<until;','return true;'),
    (S,'if (none && (process==null || Exited)) {','if (none) {'),
    (S,'bool none=Left()==0;','bool none=true;'),
    (S,'if (!none && !Struck) {','if (none && !Struck) {'),
    (C,'if (heard++<2) {','if (heard++==0) {'),
    (S,'blows[i].Accepted && blows[i].Entered.Order<made.After.Order','blows[i].Entered.Order<made.After.Order'),
    (S,' && blows[i].Returned.Order>made.Before.Order',''),
    (S,'blows[i].Entered.Order<made.After.Order && ',''),
    (S,'for (int i=0;i<noted;i++)\n','if (felled) return true;\n                for (int i=0;i<noted;i++)\n'),
    (S,'if (torn || !tried) return false;','if (!tried) return false;'),
    (S,'if (torn || !tried) return false;','if (torn) return false;'),
    (S,'if (torn || !tried) return false;\n',''),
    (S,'            lock (arbitration) {\n                if (torn || !tried) return false;','            {\n                if (torn || !tried) return false;'),
    (S,'if (door!=null && error.Crossed) throw new Coincided();','if (door!=null && tree.Felled) throw new Coincided();'),
    (S,'if (door!=null && error.Crossed) throw new Coincided();','if (door is {Cut.IsCancellationRequested:true} && tree.Crossed) throw new Coincided();'),
    (S,'if (door!=null && error.Crossed) throw new Coincided();','if (door!=null && error.Error==5) throw new Coincided();'),
    (S,'if (door!=null && error.Crossed) throw new Coincided();','if (door!=null) throw new Coincided();'),
    (S,'catch (LaunchFailure error) {','catch (LaunchFailure error) when (door is {Cut.IsCancellationRequested:true} && tree.Felled) {'),
    (S,'if (plan!=null) plan.Unmade=error;',''),
    (S,'throw new Coincided();','throw new OperationCanceledException("Ended while being created",error) {HResult=error.HResult};'),
    (S,'sealed class Coincided : OperationCanceledException { }','sealed class Coincided : Exception { }'),
    (S,'felled=true;\n                    struck|=met;\n                    Jot(entered,true);','Jot(entered,true);\n                    felled=true;\n                    struck|=met;'),
    (S,'struck|=met;\n                    Jot(entered,true);','Jot(entered,true);\n                    struck|=met;'),
    (S,'Refusals++;\n            Jot(entered,false);','Jot(entered,false);\n            Refusals++;'),
    (S,'Refusals++;\n            Jot(entered,false);','try { Jot(entered,false); } finally { Refusals++; }'),
    (S,'felled=true;\n                    struck|=met;\n                    Jot(entered,true);','blows[noted++]=new(entered,Stamp(),true);\n                    felled=true;\n                    struck|=met;'),
    (S,'var returned=Stamp();\n            if (noted<Slots) blows[noted++]=new(entered,returned,accepted);','if (noted<Slots) blows[noted++]=new(entered,entered,accepted);'),
    (S,'                    Jot(entered,true);\n',''),
    (S,'            Jot(entered,false);\n',''),
    (S,'        try {\n            Flaw?.Invoke("blow");','        {\n            Flaw?.Invoke("blow");'),
    (S,'        try {\n            Flaw?.Invoke("creation");','        {\n            Flaw?.Invoke("creation");'),
    (S,'            else torn=true;\n        } catch { torn=true; }','        } catch { torn=true; }'),
    (S,'            else torn=true;\n        } catch { torn=true; }','            else torn=true;\n        } catch { }'),
    (S,'                tried=true;\n            }\n        } catch { torn=true; }','                tried=true;\n            }\n        } catch { throw; }'),
    (S,'if (noted<Slots) blows[noted++]=','blows[noted++%Slots]='),
    (S,'readonly Blow[] blows=new Blow[Slots];','readonly List<Blow> blows=new();'),
    (S,'internal readonly record struct Blow(','internal sealed record Blow('),
    (S,'internal readonly record struct Creation(','internal sealed record Creation('),
    (S,'const int Slots=8;','const int Slots=64;'),
    (S,'            Flaw?.Invoke("blow");\n',''),
    (S,'            Flaw?.Invoke("creation");\n',''),
    (S,'{Denials=plan.Denials,Flaw=plan.Flaw}','{Denials=plan.Denials}'),
    (S,'internal bool Torn { get { lock (arbitration) return torn; } }','internal bool Torn => false;'),
    (S,'int result=!gone ? Unknown : stopped ? 0','int result=!gone || tree.Torn ? Unknown : stopped ? 0'),
    (S,'return tree.Cleared && tree.Drains==1','return !tree.Torn && tree.Cleared && tree.Drains==1'),
    (S,'var entered=Stamp();\n            try {','try {'),
    (S,'new(Interlocked.Increment(ref order),Stopwatch.GetTimestamp())','new(order++,Stopwatch.GetTimestamp())'),
    (S,'during?.Invoke();\n        Wrote(before,false,error,true);','Wrote(before,false,error,true);\n        during?.Invoke();'),
    (S,'Wrote(before,false,error,true);','Wrote(before,false,Marshal.GetLastWin32Error(),true);'),
    (S,'make=>plan.Create(tree,make)','make=>make()'),
    (S,'try { Note($"made {plan.Mode} {tree.Calls()} kept={Told(plan.Unmade)}"); } catch { }',''),
    (S,'try { Note($"made {plan.Mode} {tree.Calls()} kept={Told(plan.Unmade)}"); } catch { }','Note($"made {plan.Mode} {tree.Calls()} kept={Told(plan.Unmade)}");'),
    (S,'crossed={Crossed} torn={Torn} blows=','crossed={Crossed} blows='),
    (S,'int result=!gone ? Unknown : stopped ? 0','int result=!gone || plan.Unmade!=null ? Unknown : stopped ? 0'),
    (S,'return tree.Cleared && tree.Drains==1','return !tree.Crossed && tree.Cleared && tree.Drains==1'),
    (J,'} else native=Marshal.GetLastWin32Error();','}'),
    (J,'Wrote(before,done,done ? 0 : native,false);','Wrote(Stamp(),done,done ? 0 : native,false);'),
    (J,'                Wrote(before,done,done ? 0 : native,false);\n',''),
    (J,'                if (done) {\n                    Marshal.InitHandle(host','                Wrote(before,done,0,false);\n                if (done) {\n                    Marshal.InitHandle(host'),
    (J,'bool done=CreateProcessW(exe,command,0,0,Heir!=null,Suspended|','Wrote(before,true,0,false);\n                bool done=CreateProcessW(exe,command,0,0,Heir!=null,Suspended|'),
    (J,'Marshal.InitHandle(host,created.Process);\n                    process=host;','process=new SafeProcessHandle(created.Process,true);'),
    (J,'var host=new SafeProcessHandle();','SafeProcessHandle? host=null;'),
    (J,'                    process=host;\n',''),
    (J,'                    Marshal.InitHandle(thread,created.Thread);\n',''),
    (J,'process=host;\n                    Marshal.InitHandle(thread,created.Thread);\n                } else','Marshal.InitHandle(thread,created.Thread);\n                } else'),
    (J,'using var thread=new SafeFileHandle();','var thread=new SafeFileHandle();'),
    (J,'            if (process==null) {\n                host.Dispose();\n                throw new Rejected(Failure.Unproven);\n            }\n','            process??=host;\n'),
    (J,'var before=Stamp();\n                bool done=CreateProcessW(','bool done=CreateProcessW('),
    (J,'throw new LaunchFailure(error,Crossed);','throw new LaunchFailure(error,Felled);'),
    (J,'int error=native;','int error=Marshal.GetLastWin32Error();'),
    (J,'if (!(create==null ? Make() : create(Make)))','if (!Make())'),
    (J,'Require(create==null || outer);',''),
    (J,'[DllImport(Kernel,SetLastError=true,','[DllImport(Kernel,'),
    (J,'HResult=error<0 ? unchecked((int)0x80004005) : unchecked((int)(0x80070000u|((uint)error&0xFFFF)));','HResult=Marshal.GetHRForLastWin32Error();'),
    (C,'plan.Fault is OperationCanceledException && Launches==launched+1','plan.Fault is OperationCanceledException or LaunchFailure && Launches==launched+1'),
    (C,'Check(await Run(plan)==5 && plan.Fault is OperationCanceledException && Launches==launched+1);','Check(await Run(plan)==5 && Launches==launched+1);'),
    (C,'Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);\n        }\n    }\n    // A request after','}\n    }\n    // A request after'),
    (C,'await lost.Task.WaitAsync(token);','while (Launches==launched) await Task.Delay(1,token);'),
    (C,'while (!tree.Felled) { Check(now<limit); Thread.Sleep(1); }',''),
    (C,'{"before","inside","behind","suspended"}','{"before","behind","suspended"}'),
    (C,'if (point=="inside") return tree.Feign(Staged,()=>act(tree));','if (point=="inside") { act(tree); return false; }'),
    (C,'if (point=="inside") return tree.Feign(Staged,()=>act(tree));','if (point=="inside") { act(tree); return tree.Feign(Staged); }'),
    (C,'Check(injected && judged);',''),
    (C,'            Kept(plan,point);\n            Check(Peek(folder)==Ledger.Reading.Open','            Check(Peek(folder)==Ledger.Reading.Open'),
    (C,'tree.Drains==1 && tree.Refusals==0 && tree.Felled);','tree.Drains==1);'),
    (C,'if (point=="before") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==2);',''),
    (C,'if (point=="before") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==2);','if (point=="before") Check(tree.Id!=0 || tree.Attempts==1);'),
    (C,'Check(made.Feigned==inside && made.Done==!inside && made.Error==(inside ? Staged : 0));',''),
    (C,'Check(known!=null && !tree.Torn && ','Check(known!=null && '),
    (C,'role is not ("--rogue-deaf" or "--rogue-still")','role!="--rogue-deaf"'),
    (C,'"--rogue-deaf" or "--rogue-still" or "--rogue-mute"','"--rogue-deaf" or "--rogue-mute"'),
    (C,'"before"=>first.Returned.Order<made.Before.Order,','"before"=>true,'),
    (C,'"inside"=>first.Entered.Order>made.Before.Order && first.Returned.Order<made.After.Order,','"inside"=>true,'),
    (C,'Check(tree.Crossed==inside);',''),
    (C,'(plan.Fault is Coincided)==inside && ',''),
    (C,' && (plan.Unmade!=null)==inside);',');'),
    (C,'if (inside) Check(plan.Unmade is {Error:Staged,Crossed:true,HResult:StagedResult,InnerException:null});',''),
    (K,'plan.Fault is LaunchFailure && ',''),
    (K,'plan.Fault is OperationCanceledException && ',''),
    (K,'Denials=kind=="refused" ? 1 : 0,',''),
    (K,'new[]{"alone","refused","after","ahead"}','new[]{"alone","refused"}'),
    (K,'if (kind=="after") Demand();',''),
    (K,'if (kind=="ahead") Demand();',''),
    (K,'kind=="refused" ? (Action)Demand : null','null'),
    (K,'Check(!tree.Crossed && !tree.Torn && tree.Made is {Done:false,Error:Staged,Feigned:true});',''),
    (K,'Check(ReferenceEquals(plan.Fault,plan.Unmade) && plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});',''),
    (K,'            Kept(plan,point);\n            Wellformed(','            Wellformed('),
    (K,'Wellformed(before,State(folder),true);\n            Check(Peek(folder)==Ledger.Reading.Settled);\n        }\n        // The controls.','}\n        // The controls.'),
    (K,'try { held=!broken && code==5 && Launches==launched+1 && told!=null && Peek(folder)==Ledger.Reading.Open; }','try { held=true; }'),
    (K,'held=!broken && code==5 && ','held=!broken && '),
    (K,' && Launches==launched+1 && told!=null && Peek(',' && told!=null && Peek('),
    (K,' && told!=null && Peek(folder)==Ledger.Reading.Open; }',' && told!=null; }'),
    (K,'catch { held=false; }','catch { }'),
    (K,'bool sure=injected && entered,held=true;','bool sure=true,held=true;'),
    (K,'bool sure=injected && entered,held=true;','bool sure=injected,held=true;'),
    (K,'bool sure=injected && entered,held=true;','bool sure=entered,held=true;'),
    (K,'bool sure=injected && entered,held=true;','bool sure=false,held=true;'),
    (K,'                entered=true;\n                near.Set();','                near.Set();'),
    (K,'                entered=true;\n                near.Set();\n                return make();','                near.Set();\n                bool done=make();\n                entered=true;\n                return done;'),
    (K,'                injected=true;\n',''),
    (K,'"--rogue-still",Math.Min(end,now+LaunchMs)','"--rogue-plain",Math.Min(end,now+LaunchMs)'),
    (K,'"--rogue-still",Math.Min(end,now+LaunchMs)','"--rogue-still",Math.Min(end,now+9000)'),
    (K,'bool joined=loose.Join(JoinMs);','loose.Join();\n        bool joined=true;'),
    (K,'if (joined) near.Dispose();','near.Dispose();'),
    (K,'if (near.Wait(LaunchMs)) {','if (near.Wait(10000)) {'),
    (K,'                }\n                lost.TrySetResult();\n            } catch { }','                    lost.TrySetResult();\n                }\n            } catch { }'),
    (K,'const int LaunchMs=1000,JoinMs=1000;','const int LaunchMs=1000,JoinMs=10000;'),
    (K,'const int LaunchMs=1000,JoinMs=1000;','const int LaunchMs=9000,JoinMs=1000;'),
    (K,'sure,held,joined,sure && crossed,sure && unmade);','sure,held,joined,crossed,unmade);'),
    (K,'catch { broken=true; }','catch { }'),
    (K,'                Denials=1,\n                Flaw=kind=>','                Flaw=kind=>'),
    (K,'Flaw=kind=>{ if (kind=="blow") { flaws++; throw new OutOfMemoryException(); } },','Flaw=kind=>{ if (kind=="blow") flaws++; },'),
    (K,'==5 && judged && tried && flaws==1);','==5 && judged && tried);'),
    (K,'==5 && judged && tried && flaws==1);','>=0 && judged && tried && flaws==1);'),
    (K,'Check(tree.Attempts==1 && tree.Refusals==1 && tree.Torn && tree.Blows.Length==0 && !tree.Crossed);',''),
    (K,'tree.Attempts==1 && tree.Refusals==1 && !tree.Felled);','tree.Attempts==1);'),
    (K,'            Wellformed(before,State(folder),false,true);\n            Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);\n',''),
    (K,'Flaw=kind=>{ if (kind=="blow") throw new OutOfMemoryException(); },',''),
    (K,'Check(tree.Torn && tree.Blows.Length==0 && !tree.Crossed && tree.Made is {Done:false,Error:Staged,Feigned:true});',''),
    (K,'Flaw=_=>{ flaws++; throw new OutOfMemoryException(); },','Flaw=_=>flaws++,'),
    (K,'Check(tree.LiveTree(1) && tree.Id!=0 && !tree.HostExited && tree.Made==null && tree.Torn && tree.Attempts==0);',''),
    (K,'Check(result==0 && tree.TreeEmpty && tree.HostExited && tree.Total()==1 && tree.Ended==ContainedProcess.Forced);','Check(result==0 && tree.TreeEmpty);'),
    (K,'Check(tree.Torn && tree.Made==null && tree.Blows.Length==0 && !tree.Crossed);',''),
    (K,'==0 && judged && held && flaws==2);','==0 && judged && flaws==2);'),
    (K,'for (int i=1;i<=9;i++) Check(','for (int i=1;i<=8;i++) Check('),
    (K,'tree.Refusals==9 && tree.Blows.Length==8 && tree.Torn && !tree.Crossed);','tree.Refusals==9);'),
    (K,'Check(await tree.Drain(now+2000) && tree.TreeEmpty && tree.Ended==ContainedProcess.Forced && tree.Attempts==10);',''),
    (U,'Check(seen.Held);','Check(seen.Held && seen.Crossed && seen.Unmade);'),
    (U,'                    Check(seen.Held);\n',''),
    (U,'                    Check(seen.Joined);\n',''),
    (K,'near.Set();\n                return make();','near.Set();\n                return tree.Feign(5);'),
    (K,'while (Stopwatch.GetTimestamp()<until) Thread.SpinWait(20);',''),
    (K,'var lost=new TaskCompletionSource();\n        var near','var lost=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);\n        var near'),
    (K,'var near=new ManualResetEventSlim();','using var near=new ManualResetEventSlim();'),
    (U,'            Of("S19","stop-around-creation",Midway),\n',''),
    (U,',\n            Of("S20","records-fail",Unwritten)',''),
    (U,'if (!watched) return 1;',''),
    (U,'bool watched=await Lookout();','bool watched=true;'),
    (U,'return error==null;','return error==null && both!=0;'),
    (U,'return error==null;','return true;'),
    (U,'{(both!=0 ? "observed" : "unobserved")}','observed'),
    (U,'const int WatchMs=12000,RoundMs=','const int WatchMs=120000,RoundMs='),
    (U,'RoundMs=LaunchMs+16+StopMs+ShutMs+JoinMs+84;','RoundMs=WatchMs/2;'),
    (U,'RoundMs=LaunchMs+16+StopMs+ShutMs+JoinMs+84;','RoundMs=LaunchMs+16+StopMs+ShutMs+84;'),
    (U,' && now<=end-RoundMs;turn++',';turn++'),
    (U,' && now<=end-RoundMs;turn++',' && now<begun+WatchMs/2;turn++'),
    (U,'Say(roundShape.IsMatch(seen.Line) ? seen.Line : "WATCH unknown");','Say(seen.Line);'),
    (U,'await work.WaitAsync(TimeSpan.FromMilliseconds(WatchMs));\n            Check(now<end);','await work;'),
    (U,'if (work is {IsCompleted:true}) Sweep();','Sweep();'),
    (U,'                        if (closed) return;\n',''),
    (U,'            closed=true;\n',''),
    (U,'                        if (seen.Sure) sure++;\n',''),
    (U,'armed=(True|False) entered=(True|False)','armed=.* entered=.*'),
    (U,' sure={sure} crossed=',' crossed='),
    (U,'if (work is {IsCompleted:true}) Explain(error);\n            else {','Explain(error);\n            if (error is TimeoutException) {'), # looks into folders that still change
    (U,'            kept=frozen;\n','            kept=notes.ToArray();\n'),
    (K,'Check(!tree.Crossed && !tree.Torn && tree.Made','Check(!tree.Crossed && tree.Made'),
    # The owner of the shipped way in: one place, from where this program stands.
    (P,'if (args is [] or ["--owned"]) {','if (args is [] or ["--owned",..]) {'),
    (P,'Supervisor.Panel(Owner(Environment.ProcessPath))','Supervisor.Panel(Owner(args[0]))'),
    (P,'args.Length==0 ? Supervisor.Panel() : ','false ? Supervisor.Panel() : '),
    (P,'home,"Samdive.exe") : "";','home,"Samdive.exe") : Environment.ProcessPath!;'),
    (P,'            return 2;\n        if (args is ["--observe"','            return args is ["--owned"] ? 0 : 2;\n        if (args is ["--observe"'),
    (U,'+calls+@" kept=(none|LaunchFailure@[0-9A-F]{8}))\\z");','+calls+@" kept=.*)\\z");'),
    (RUNNER,'[+-]){0,8}";','[+-]){0,80}";'),
    (RUNNER,'Kept="(?:none|LaunchFailure@[0-9A-F]{8})";','Kept=".*";'),
    (RUNNER,'            Whole("CRASH")\n','            Whole("WATCH .*"),\n            Whole("CRASH")\n'),
    (RUNNER,'            if (line=="WATCH FAIL") WatchFailed=true;\n',''),
    (RUNNER,' && !Cut && Watched;',' && !Cut;'),
    (RUNNER,'public bool Watched => Sums==1 && counted && !WatchFailed;','public bool Watched => Sums==1 && counted;'),
    (RUNNER,'public bool Watched => Sums==1 && counted && !WatchFailed;','public bool Watched => Sums>=1 && counted && !WatchFailed;'),
    (RUNNER,'public bool Watched => Sums==1 && counted && !WatchFailed;','public bool Watched => Sums==1 && !WatchFailed;'),
    (RUNNER,'if (++Sums!=1 || !Agrees(match)) { Wrong(); return true; }','if (++Sums!=1) { Wrong(); return true; }'),
    (RUNNER,'if (++Rounds>Turns) return false;','++Rounds;'),
    (RUNNER,'            if (match.Groups[1].Value!=(Rounds-1).ToString()) return false;\n',''),
    (RUNNER,'number>=seen && number<=seen+unknown','number>=seen'),
    (RUNNER,'Fits(told.Groups[6].Value,both) &&\n','\n'),
    (RUNNER,'Joint(told) && ',''),
    (RUNNER,'two>=0 && two<=Math.Min(met,failed)','two>=0 && two<=Math.Max(met,failed)'),
    (RUNNER,'met+failed-two<=more && ',''),
    (RUNNER,'(int.Parse(told.Groups[6].Value)==0)','(told.Groups[6].Value=="0")'),
    (RUNNER,'if (met && failed) both++;','if (met || failed) both++;'),
    (RUNNER,'            if (!Counts(line)) { Wrong(); return true; }\n','            Counts(line);\n'),
    (RUNNER,'if (ended!=cases.Length || passed) { Wrong(); return true; }','if (passed) { Wrong(); return true; }'),
    (RUNNER,'            if (Sums!=0) { Wrong(); return true; }\n',''),
    (RUNNER,'if (!match.Success && line!="WATCH unknown") return false;','if (!match.Success && line!="WATCH unknown") { Print(line); return true; }'),
    (RUNNER,"    if ($result.Story.WatchFailed) { 'the watch failed' }\n",''),
    (RUNNER,'" torn="+Yes+',''),
    (RUNNER,'sum=Whole("WATCH rounds=([0-9]{1,3}) of','sum=Whole("WATCH rounds=([0-9]{1,3})(?: .*)? of'),
    (C,'judged==(stage>1) && ',''),
    (C,'Check(tree.TreeEmpty && tree.Ended==ContainedProcess.Forced);',''),
    (S,'if (Environment.TickCount64>=until) return false;','if (Environment.TickCount64>=until) return true;'),
    (S,'return uint.MaxValue;','return 0;'),
    (S,'if (tries++==3) return false;',''),
    (S,'if (door.Own(tree)) {','{'),
    (S,'return door.Release(()=>Environment.TickCount64<until && plan.Thaw(thaw));','return thaw();'),
    (S,'word=="stop/"+tree.Key','word.StartsWith("stop/")'),
    (S,'word=="alive/"+challenge && ',''),
    (S,'if (!await door.Resumed)','if (false)'),
    (J,'if (leased) Require(Supervisor.Bound && Supervisor.Covers(process));',''),
    (J,'Supervisor.Release(leased,Thaw)','Thaw()'),
    (L,'(!leased || Leased) && thaw()','thaw()'),
    (L,'if (attention.Stop()) halted.TrySetResult();','attention.Stop();'),
    (L,'await link.Send("stop/"+key);',''),
    (T,'lock (gate) return !stopped && thaw();','return !stopped && thaw();'),
    (P,'Closing+=(_,_)=>{ Supervisor.Halt(); closed=true;','Closing+=(_,_)=>{ closed=true;'),
    (P,'stop.Click+=(_,_)=>FullStop();','stop.Click+=(_,_)=>Cancel("停止");'),
    (P,'e.IsRepeat)) FullStop();','e.IsRepeat)) Interrupted("Esc");'),
    (P,'{ handled=true; FullStop(); }','{ handled=true; }'),
    (P,'samples.Add(child);',''),
    (A,'lock (turn) return Doubt();','return true;'),
    (A,'if (mine!=null || alarmed || doubtful || Judge(before)!=Reading.Settled) return false;',''),
    (A,'doubtful=true;\n        return null;','return null;'),
    (A,'if (Mark(before)!=seen || before.Length>Most-Room) return false;',''),
    (U,'return 1;','return 0;'),
    (U,'failed.Add(item.Id);',''),
    (U,'            Of("S9","stop-denied",Denied),\n',''),
    (U,'new("stop",75000','new("stop",175000'),
    (S,'return await Rested(ledger,door) ? 0 : Unknown;','return 0;'),
    (S,'catch (TimeoutException) { return false; }','catch (TimeoutException) { return true; }'),
    (S,'error.GetType().Name+"@"+error.HResult.ToString("X8")','error.Message'),
    (A,'settled && !alarmed && !doubtful;','settled;'),
    (A,'(Append(before,line) || Doubt()) && settled','settled'),
    (A,' || last.SequenceEqual(Seal(before,"unstarted")) ||',' ||'),
    (U,'shape.IsMatch(line) ? line : "unknown"','line'),
    (U,'Say("  error "+Name(each.GetType().Name)','Say("  error "+each.Message'),
    (U,'                Say($"BEGIN {item.Id} {item.Name}");\n',''),
    (C,'tree.LiveTree(2) && tree.Total()==2;','true;'),
    (C,'result==0 && tree.TreeEmpty && tree.Total()==2 &&','tree.TreeEmpty &&'),
    (V,'Check(refused && Leased && late','Check(refused && late'),
    (V,'if (waiting!=events.Length) Environment.Exit(7);',''),
    (V,',end,queued:2)',',end)'),
    (K,'judged && emptied);','judged);'),
    (K,'                emptied=true;\n            },','            },'),
    (K,'Check(judged && accepted);','Check(judged);'),
    (V.replace('Race','Pause'),'==6 && crashed);','==6);'),
    (C,'async (pipe,parent)=>{','async (pipe,_)=>{'),
    (C,'static extern SafeProcessHandle OpenProcess(','static extern SafeProcessHandle Unused('),
    (C,'Require(outer);\n        Require(QueryCounts(','Require(outer && QueryCounts('),
    (K,'Check(lane.WaitOne(0)==(i<queued));',''),
    (K,'Check(now-asked>=5000 && now-heard<5000+StopSlack);','')]
for name,old,new in attacks:
    assert old in files[name],(name,old)
    changed=dict(files); changed[name]=files[name].replace(old,new)
    try: checks(changed)
    except (AssertionError,ValueError,IndexError): continue
    raise AssertionError((name,old,new))
print('Supervisor source mutations rejected:',len(attacks))

# Every order of a stop against a launch, step by step. The launching thread
# owns the tree, creates a suspended process, puts it down, resumes it and later
# drains. The stop is one step, under the lock that "own" and "resume" take.
def stops(flaw=''):
    seen=0
    steps=('own','create','note','resume','end')
    for at in range(len(steps)+1):
        for refused in range(6):
            running,stopped,owned,noted=True,False,False,False
            alive=ran=struck=refusals=attempts=ending=0
            def strike():
                nonlocal attempts,refusals,struck,alive,ending
                attempts+=1
                if attempts<=refused: refusals+=1; return False
                struck|=noted or flaw=='blind-strike'
                ending|=alive # out of the count at once, ended a moment later
                alive=0
                return True
            def stop():
                nonlocal running,stopped
                running,stopped=False,True
                if owned and flaw!='no-strike': strike()
                assert refused or not alive # at once, not only when the launch comes back
            going=True
            for i,step in enumerate(steps):
                if i==at: stop()
                if step=='own': owned=True; going=running
                if step=='create' and going: alive=1
                if step=='note' and going: noted=True
                if step=='resume' and going:
                    if running or flaw=='resume-anyway': ran+=alive; assert not stopped or not alive
                    else: going=False
            if at==len(steps): stop()
            tries=0
            while alive and not struck and tries<3: tries+=1; strike()
            if not alive and flaw!='count-only': ending=0 # waited for, by its handle
            gone=alive==0 or flaw=='assume-gone'
            assert not gone or not ending,(at,refused)
            clean=gone and stopped and (not refusals or flaw=='forgive')
            assert gone==(not alive),(at,refused)
            assert stopped and (alive==0 or not clean),(at,refused)
            assert clean==(refusals==0),(at,refused)
            if refused==0: assert alive==0 and clean
            seen+=1
    return seen
print('Stop model:',stops(),'positions passed')
for flaw in ('blind-strike','resume-anyway','assume-gone','no-strike','forgive','count-only'):
    try: stops(flaw)
    except AssertionError: continue
    raise AssertionError(flaw)

# A runnable model of the ledger on real temporary files and of the door. It
# mirrors Ledger.cs and Halt.cs step for step. It checks the algorithm and the
# expectations written into the C# cases, not the C# code, not Windows sharing
# rules and not what survives power loss.
import hashlib,os,tempfile
MOST,ROOM=4*1024*1024,1024
class Died(Exception): pass
class Disk:
    def load(self,path): return open(path,'rb').read()
    def write(self,path,data):
        with open(path,'ab',buffering=0) as file: file.write(data)
    def sync(self,path):
        with open(path,'ab') as file: os.fsync(file.fileno())
def seal(before,kind,flaw=''):
    return b'seal %s %d %s\n'%(kind,0 if flaw=='no-length' else len(before),hashlib.sha256(b'' if flaw=='no-digest' else before).hexdigest().upper().encode())
class Model:
    def __init__(self,path,disk=None,flaw=''):
        self.path,self.disk,self.flaw,self.mine=path,disk or Disk(),flaw,None
        self.alarmed=self.doubtful=False
        open(path,'ab').close()
    def content(self):
        try:
            if os.path.getsize(self.path)<=MOST or self.flaw=='no-limit': return self.disk.load(self.path)
        except OSError:
            if self.flaw=='unreadable-open': return b''
        self.doubtful=self.flaw!='no-latch'
        return None
    def settled(self,data):
        if not data: return True
        if data[-1:]!=b'\n': return self.flaw=='torn-open'
        start=data[:-1].rfind(b'\n')+1
        if self.flaw=='any-seal': return data[start:].startswith(b'seal ')
        return data[start:] in (seal(data[:start],b'stopped',self.flaw),seal(data[:start],b'unstarted',self.flaw),seal(data[:start],b'cleared',self.flaw))
    def judge(self,data): return data is not None and (len(data)<=MOST-ROOM or self.flaw=='no-limit') and self.settled(data)
    def see(self):
        data=self.content()
        if not self.judge(data): self.alarmed=self.flaw not in ('no-latch','misread')
        return self.judge(data) and not self.alarmed and not self.doubtful,data
    def look(self): return self.see()[0]
    def put(self,line):
        half=len(line)//2
        self.disk.write(self.path,line[:half]); self.disk.write(self.path,line[half:]); self.disk.sync(self.path)
    def doubt(self):
        self.doubtful=self.flaw!='no-latch'
        try:
            if self.flaw!='no-record' and os.path.getsize(self.path)<=MOST: self.put(b'\nfail '+os.urandom(16).hex().encode()+b'\n')
        except OSError: pass
        return False
    def append(self,before,line):
        try: self.put(line)
        except OSError: return False
        return self.flaw=='no-readback' or self.content()==before+line
    def begin(self):
        before=self.content()
        if self.mine is not None or ((self.alarmed or self.doubtful or not self.judge(before)) and self.flaw!='begin-blocked'): return False
        line=b'open '+os.urandom(16).hex().encode()+b'\n'
        if not self.append(before,line) and self.flaw!='begin-blind': return False
        self.mine=before+line
        return True
    def settle(self):
        before,self.mine=self.mine,None
        if before is None or (self.content()!=before and self.flaw!='settle-foreign'): return False
        return self.append(before,seal(before,b'stopped',self.flaw)) or self.flaw=='settle-blind' or self.doubt()
    def rest(self):
        before=self.content()
        if self.mine is not None or before is None or len(before)>MOST-ROOM: return False
        settled=self.settled(before)
        line=seal(before,b'unstarted',self.flaw) if settled or self.flaw=='rest-clears' else \
             (b'' if before[-1:]==b'\n' or self.flaw=='rest-no-gap' else b'\n')+b'halt '+os.urandom(16).hex().encode()+b'\n'
        done=self.flaw=='rest-silent' or self.append(before,line) or self.doubt()
        return (done or self.flaw=='rest-blind') and settled and (not self.alarmed and not self.doubtful or self.flaw in ('rest-forgets','rest-blind'))
    def wipe(self): return self.clear(self.see()[1])
    def clear(self,seen):
        if self.mine is not None or self.doubtful: return False
        before=self.content()
        if before is None: return self.doubt()
        if (before!=seen and self.flaw!='clear-unseen') or (len(before)>MOST-ROOM and self.flaw!='no-limit'): return False
        if not self.settled(before):
            if self.flaw=='clear-truncates': open(self.path,'wb').close(); return True
            gap=b'' if before[-1:]==b'\n' or self.flaw=='no-gap' else b'\n'
            line=gap+seal(before+gap,b'cleared',self.flaw)
            if len(before)+len(line)>MOST-ROOM and self.flaw!='no-limit': return False
            if not (self.append(before,line) and self.judge(self.content())) and self.flaw!='clear-blind': return self.doubt()
        self.alarmed=False
        return True
CUTS=['load','blank','torn','written','synced','lied']
def broken(disk,cut,fatal,fired):
    def fail():
        fired.append(cut); return Died() if fatal else OSError('injected')
    def stop(*_): raise fail()
    write,sync,count,syncs=disk.write,disk.sync,[0],[0]
    def written(path,data):
        count[0]+=1
        if count[0]<=2 and (cut=='blank' or (cut=='torn' and count[0]==2)): raise fail()
        if cut=='lied' and count[0]<=2: fired.append(cut); return
        write(path,data)
    def synced(path):
        syncs[0]+=1
        if cut=='written' and syncs[0]==1: raise fail()
        sync(path)
        if cut=='synced' and syncs[0]==1: raise fail()
    if cut=='load': disk.load=stop
    disk.write,disk.sync=written,synced
    return disk
def ledger_cases(flaw=''):
    runs=0
    with tempfile.TemporaryDirectory() as base:
        number=itertools.count()
        def read(path): return open(path,'rb').read()
        def store(data=None):
            path=os.path.join(base,str(next(number)))
            if data is None:
                first=Model(path,flaw=flaw); assert first.look() and first.begin() and first.settle() and Model(path,flaw=flaw).look()
            else: open(path,'wb').write(data)
            return path
        for fatal in (True,False):
            for cut in CUTS:
                if fatal and cut=='lied': continue
                path=store(); before=read(path); fired=[]; died=began=False       # ArmFault
                try: began=Model(path,broken(Disk(),cut,fatal,fired),flaw).begin()
                except Died: died=True
                recorded=cut in ('torn','written','synced')
                assert fired and died==fatal and not began,cut
                assert read(path).startswith(before) and (read(path)!=before)==recorded
                assert Model(path,flaw=flaw).look()==(not recorded),cut
                path=store(); run=Model(path,flaw=flaw); assert run.begin()       # ClearFault
                fired=[]; died=False; done=False; run.disk=broken(run.disk,cut,fatal,fired)
                try: done=run.settle()
                except Died: died=True
                assert fired and died==fatal and not done,cut
                assert Model(path,flaw=flaw).look()==(fatal and cut in ('written','synced')),cut
                half=read(store())+b'open 12'; path=store(half); fired=[]; died=False  # ClearProven
                one=Model(path,broken(Disk(),cut,fatal,fired),flaw)
                try: done=one.wipe()
                except Died: died=True
                assert fired and died==fatal and not done and read(path).startswith(half),cut
                if not fatal: one.disk=Disk(); assert not one.look() and not one.wipe() and not one.begin(),cut
                assert Model(path,flaw=flaw).look()==(fatal and cut in ('written','synced')),cut
                again=Model(path,flaw=flaw); assert again.wipe() and again.look() and read(path).startswith(half)
                once=read(path); assert again.wipe() and read(path)==once
                runs+=3
        # A stop during the pause (Rest): on record each time, and never the end of an alarm.
        for alarm in (b'',b'open 12',b'open 1\n'):
            path=store(read(store())+alarm); one=Model(path,flaw=flaw)
            for _ in range(2):
                before=read(path); clean=not alarm
                assert one.look()==clean and one.rest()==clean
                added=read(path)[len(before):]; last=added.strip(b'\n')
                assert read(path).startswith(before) and added[-1:]==b'\n' and last.count(b'\n')==0
                assert last==seal(before,b'unstarted')[:-1] if clean else last[:5]==b'halt ' and len(last)==37 and (before+added)[-39:-38]==b'\n'
                assert Model(path,flaw=flaw).look()==clean
            assert Model(path,flaw=flaw).wipe() and Model(path,flaw=flaw).look()
            runs+=1
        for cut in CUTS[1:]:
            path=store(); before=read(path); fired=[]; one=Model(path,broken(Disk(),cut,False,fired),flaw)
            assert not one.rest() and fired and not one.look() and read(path).startswith(before),cut
            assert Model(path,flaw=flaw).look()==(read(path)==before),cut
            runs+=1
        path=store(); one=Model(path,flaw=flaw); load=one.disk.load; one.disk.load=lambda where: load(where)+b'x'
        assert not one.look(); one.disk.load=load; assert not one.rest() and Model(path,flaw=flaw).look()
        good=read(store()); flip=bytearray(good); flip[-2]^=1; edit=bytearray(good); edit[5]=ord('1' if edit[5]==ord('0') else '0')
        alarm=good+b'open 1\n'
        for data in (b'open 1\n',good[:-9],good[:-1],bytes(flip),bytes(edit),good+b'\n',good+good,good[10:],alarm,bytes(64),b'\n',b'released\n',
                     b'seal stopped 0 '+b'0'*64+b'\n',alarm+good[good.index(b'\n')+1:],b'SAMDIVE-SUPERVISOR-1 cleared 0 x\n'):
            path=store(data); one=Model(path,flaw=flaw); assert not one.look() and not one.begin() and read(path)==data,data
            runs+=1
        for data in (b'',good): assert Model(store(data),flaw=flaw).look()
        run=Model(store(),flaw=flaw); assert run.begin() and not run.begin() and not run.wipe() and run.settle() and not run.settle()
        run=Model(store(),flaw=flaw); assert run.begin(); open(run.path,'ab').write(b'x'); foreign=read(run.path); assert not run.settle() and read(run.path)==foreign
        for size in (MOST-ROOM+1,MOST+1):
            body=b'x'*(size-87)+b'\n'; path=store(body+seal(body,b'cleared')); assert os.path.getsize(path)==size
            one=Model(path,flaw=flaw); assert not one.look() and not one.begin() and not one.wipe() and os.path.getsize(path)==size
        # The last size that runs, the last alarm that can be cleared, one byte more.
        body=b'x'*(MOST-ROOM-87)+b'\n'; run=Model(store(body+seal(body,b'cleared')),flaw=flaw)
        assert os.path.getsize(run.path)==MOST-ROOM and run.look() and run.begin() and run.settle() and not Model(run.path,flaw=flaw).look()
        for over in (0,1):
            body=b'x'*(MOST-ROOM-87+over)+b'\n'; one=Model(store(body),flaw=flaw)
            assert one.wipe()==(over==0) and Model(one.path,flaw=flaw).look()==(over==0) and (read(one.path)==body)==(over==1)
        # One bad read. An error is final, wrong content stands until it is cleared for what is really there.
        for error in (True,False):
            path=store(); one=Model(path,flaw=flaw); good=read(path); load=one.disk.load; bad=[1]
            def once(where):
                if bad.pop() if bad else False:
                    if error: raise OSError('injected')
                    return good+b'open 12'
                return load(where)
            one.disk.load=once
            found,shown=one.see(); assert not found and not one.look() and not one.begin() and not one.clear(shown)
            assert one.wipe()==(not error) and one.look()==(not error) and read(path)==good
        # A clear that fails, on a disk that then refuses the record too: this instance stays blocked.
        path=store(b'open 1\n'); one=Model(path,flaw=flaw); sync=one.disk.sync
        def dead(*_): raise OSError('injected')
        def last(where): one.disk.write=dead; dead()
        one.disk.sync=last
        assert not one.wipe() and not one.look() and not one.wipe() and not one.begin()
    return runs
print('Ledger model:',ledger_cases(),'interrupted or damaged files passed on real files')
flaws=['unreadable-open','torn-open','any-seal','no-digest','no-limit','no-readback','begin-blocked','begin-blind','settle-foreign','settle-blind',
       'clear-truncates','no-gap','clear-blind','no-latch','misread','no-record','clear-unseen',
       'rest-clears','rest-no-gap','rest-silent','rest-blind','rest-forgets']
for flaw in flaws:
    try: ledger_cases(flaw)
    except (AssertionError,TypeError): continue
    raise AssertionError(flaw)
print('Ledger model flaws rejected:',len(flaws))

# The door, for every order of these events. A request is an offer and the frame
# made from it. "present" sends the newest frame ever made, "again" the one
# before it, so refused, cleared-over and replaced frames all come back. Between
# "present" and "thaw" the host exists and is suspended.
def door_cases(flaw=''):
    checked=0
    kinds=('ask','present','again','clear','stop','orphan','thaw','verdict')
    for blocked in (False,True):
        for events in itertools.product(kinds,repeat=6):
            phase,alarm,offer,made='paused',blocked,None,[]
            deadline=launches=ran=0
            # What must hold, derived from the events alone.
            live,clean,go,ended,want_run,want_end=None,not blocked,False,0,0,0
            for tick,event in enumerate(events,1):
                if event in ('present','again'):
                    which=len(made)-(1 if event=='present' else 2)
                    if live is not None and which==live and clean and not go and not ended: go=True
                    if which>=0: live=None
                if event=='ask': live=len(made) if not go and not ended else live
                if event=='clear' and not go and not ended: clean,live=True,None
                if event=='thaw' and go and not ended and not want_run: want_run=1
                if event in ('stop','orphan') and not ended: ended=want_end=tick
                if event=='verdict' and go and not ended: ended=tick
                # The machine.
                if event=='ask':
                    if phase=='paused': offer=len(made); made.append(offer)
                    else: made.append(-1)
                if event in ('present','again'):
                    which=len(made)-(1 if event=='present' else 2)
                    if which>=0:
                        held=offer
                        offer=None
                        if phase=='paused' and (made[which]==held or flaw=='echo-only') and held!=-1 and (held is not None or flaw=='echo-only') and \
                           (not alarm or flaw=='resume-blocked'): phase='running'; launches+=1
                if event=='clear' and phase=='paused':
                    alarm=False
                    if flaw!='clear-keeps-offer': offer=None
                    if flaw=='clear-resumes': phase='running'; launches+=1
                if (event=='stop' or event=='orphan' and flaw!='orphan-runs') and \
                   (phase in ('paused','running') or (flaw=='deadline-moves' and phase=='stopping')):
                    phase='stopping'; deadline=tick
                if event=='thaw' and launches and not ran and (phase=='running' or flaw=='thaw-after-stop' and phase=='stopping'): ran=1
                if event=='verdict' and phase=='running': phase='sealed'
            assert launches==int(go) and ran==want_run and deadline==want_end,(blocked,events)
            checked+=1
    return checked
print('Door model:',door_cases(),'event orders passed')
flaws=['echo-only','clear-keeps-offer','resume-blocked','clear-resumes','orphan-runs','deadline-moves','thaw-after-stop']
for flaw in flaws:
    try: door_cases(flaw)
    except AssertionError: continue
    raise AssertionError(flaw)
print('Door model flaws rejected:',len(flaws))

# One clear, step by step, with the offer running out (or a stop, or the end of
# the parent) in front of any of its steps. The block ends only when the commit
# itself still finds everything in place, and a seal that was written for nothing
# is taken back.
def clears(flaw=''):
    checked=0
    for sealed in (False,True):
        steps=['enter','read','permit']+([] if sealed else ['write','verify'])+['commit','answer']
        for lost in range(len(steps)+1):
            alarmed,settled,failed,wrote,on=True,sealed,False,False,True
            for at,step in enumerate(steps):
                good=at<lost
                if not on: break
                if step in ('enter','permit') and not good and not (step=='permit' and flaw=='no-permit'): on=False
                if step=='write': settled=wrote=True
                if step=='commit':
                    if good or flaw=='entry-only' or flaw=='sealed-unchecked' and sealed: alarmed=False
                    elif wrote and flaw!='no-takeback': settled,failed=False,True
            late=lost<=steps.index('commit')
            assert alarmed==late,(sealed,lost)
            # What the next supervisor reads: never "settled" by a clear that did not count.
            assert not (wrote and late and settled) and (wrote or not failed),(sealed,lost)
            assert not (wrote and lost<=steps.index('permit')),(sealed,lost)
            checked+=1
    return checked
print('Clear against its deadline:',clears(),'positions passed')
for flaw in ('entry-only','sealed-unchecked','no-takeback','no-permit'):
    try: clears(flaw)
    except AssertionError: continue
    raise AssertionError(flaw)

# A failed creation against the terminations of its job, for every order of the
# moments. The creation is one span from B to A. Each termination is one span
# from E to R, and two of them never overlap, as one lock holds them. "told"
# mirrors ContainedProcess.Crossed. What must hold is said without it: an end
# only when an accepted termination was neither over before the creation began
# nor begun after it was over. The named orders are those of cases 60 and S19.
# A record with a hole in it says nothing, whatever is left of it (S20).
def creations(flaw=''):
    seen=0
    def told(at,blows,torn=False):
        return (not torn or flaw=='torn') and any((ok or flaw=='refused') and (e<at['A'] or flaw in ('behind','felled')) and (r>at['B'] or flaw in ('before','felled')) for e,r,ok in blows)
    for count in range(4):
        marks=['B','A']+[x+str(i) for i in range(count) for x in 'ER']
        for order in itertools.permutations(marks):
            at={mark:i for i,mark in enumerate(order)}
            if at['B']>at['A'] or any(at['E%d'%i]>at['R%d'%i] for i in range(count)) or any(at['R%d'%i]>at['E%d'%(i+1)] for i in range(count-1)): continue
            for accepted in itertools.product((False,True),repeat=count):
                blows=[(at['E%d'%i],at['R%d'%i],accepted[i]) for i in range(count)]
                apart=all(not ok or r<at['B'] or e>at['A'] for e,r,ok in blows)
                assert told(at,blows)==(not apart),(order,accepted)
                # Torn: the whole record, and any part of it that is left.
                for kept in range(count+1): assert not told(at,blows[:kept],True) and not told(at,blows[kept:],True),(order,accepted)
                seen+=1
    named={'alone':('BA',[]),'before':('ERBA',[True]),'inside':('BERA',[True]),'behind':('BAER',[True]),'refused':('BERA',[False]),
           'after':('ERBA',[True]),'ahead':('BAER',[True]),'before-twice':('ERBAER',[True,True]),'refused-then-met':('BERAER',[False,True])}
    for name,(order,accepted) in named.items():
        at,blows,e={},[],None
        for i,mark in enumerate(order):
            if mark in 'BA': at[mark]=i
            elif mark=='E': e=i
            else: blows.append((e,i,accepted[len(blows)]))
        assert told(at,blows)==(name=='inside'),name
    return seen
print('Creation against terminations:',creations(),'orders passed')
for flaw in ('felled','refused','before','behind','torn'):
    try: creations(flaw)
    except AssertionError: continue
    raise AssertionError(flaw)
