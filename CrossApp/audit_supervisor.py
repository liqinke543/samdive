"""Offline checks of the supervisor. Reads the sources and runs models in Python.
It does not compile or execute C#, and proves nothing about Windows."""
from pathlib import Path
import re
root=Path(__file__).resolve().parent
NAMES=('Supervisor.cs','Program.cs','ContainedProcess.cs','Lease.cs','Round.cs','Ledger.cs','Halt.cs','Attention.cs',
       'Suite.cs','SupervisorCases.cs','PauseCases.cs','RepairCases.cs','RaceCases.cs','KillCases.cs')
files={name:(root/name).read_text() for name in NAMES}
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
    ordered(body(code,'internal bool Strike() {','bool Struck {'),'lock (arbitration) {','Attempts++;','bool met=process!=null;',
            'if (Attempts>Denials && TerminateJobObject(job,Forced)) {','felled=true;','struck|=met;','return true;','Refusals++;','return false;')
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
    assert set(ids)|set(gone)=={str(i) for i in range(1,84)}|{f'R{i}' for i in range(1,29)}|{f'S{i}' for i in range(1,19)} and not set(ids)&set(gone) and len(ids)==102
    assert re.findall(r'new\("(\w+)",(\d+),',suite)==[('base','30000'),('host','60000'),('stop','75000'),('state','45000'),('pause','60000')]
    ordered(body(suite,'public static async Task<int> Tests() {','\n}'),'count++;','Say($"BEGIN {item.Id} {item.Name}");','catch (Exception caught) { error=caught; }','failed.Add(item.Id);',
            'if (failed.Count!=0) {','return 1;','Say($"PASS {count} supervisor cases");','return 0;')
    # Its output goes to a public log: no message, no text of a child as it is.
    assert not re.search(r'\.Message\b|\.StackTrace\b|\{(?:folder|file|line)\}|\+(?:folder|file|line)\b|Console\.Error',bare(suite)) and suite.count('Console.')==2
    assert 'static string Told(string line) => shape.IsMatch(line) ? line : "unknown";' in suite and re.findall(r'Say\("  (?:here|child) "\+(\w+)',suite)==['Told']*2
    assert 'Check(now<end);' in suite and re.findall(r'failed\.(\w+)',suite)==['Add','Count','Count']
    cases=''.join(f[name] for name in NAMES[9:])+code
    for name in re.findall(r'Of\("\w+","[a-z-]+",([A-Z]\w+)\)',suite): assert re.search(r'static (?:async )?(?:Task|void)\w* '+name+r'\(',cases),name
    kill=f['KillCases.cs']
    # What was counted before the fifth design and still exists is still counted.
    # What the compiler refused once: a lone "_" of a lambda taken for a discard, and an import that was not there.
    assert 'Round.Peer(key,until,async (pipe,parent)=>{' in f['SupervisorCases.cs'].split('Task<int> Broker(')[1][:120]
    assert '[DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint id);' in f['SupervisorCases.cs']
    # What check10 showed: a request is two connections, and a run that fails for one reason must be clean otherwise.
    ordered(body(f['SupervisorCases.cs'],'static async Task StopUnheard(long end) {','// A request after'),'if (heard++<2) {','while (Launches==launched)','throw new IOException("injected");',
            'Check(await Run(plan)==5 && plan.Fault is OperationCanceledException && Launches==launched+1);')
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
import hashlib,os,tempfile,itertools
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
