using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// Only this process keeps the outer job open between membership checks. The host
// cannot even run its entry point until assignment has been verified.
sealed partial class ContainedProcess {
    readonly bool outer;
    internal string Key="";
    // Only for a supervisor: what its creator hands over. The caller closes it.
    internal Supervisor.Bequest? Heir;
    internal int Attempts,Refusals,Drains;
    // Tests only: how many of the first terminations are refused, and what the
    // count of live processes is taken for.
    internal int Denials;
    internal Func<uint,uint> Tally=count=>count;
    // An accepted termination that met the created process.
    bool struck;
    // Any accepted termination.
    bool felled;
    // Two facts for the log, kept apart: every termination, and the one call that
    // creates the process. Each is put between two moments, taken on its own thread
    // before the call to Windows and behind it. The order is one count for this job,
    // the ticks are those of the monotonic clock. The moments stand around the
    // wrapping of a call and not around the call itself: a thread can be held up
    // between the two. So an order is a hint that two calls met, and no more.
    //
    // A record comes behind everything that decides. The counts and marks of a
    // termination stand before its record is written, and a created process is
    // owned by its handles before its record is. A record takes no memory: the
    // slots are there before the job has an owner, and only numbers go into them.
    // One that cannot be written, or finds no slot, leaves the record torn. A
    // torn record is evidence of nothing, and nothing that decides ever reads one.
    internal readonly record struct Moment(long Order,long Ticks);
    internal readonly record struct Blow(Moment Entered,Moment Returned,bool Accepted);
    // "Error" is the number Windows gave, read at once, or the one a test gave.
    internal readonly record struct Creation(Moment Before,Moment After,bool Done,int Error,bool Feigned);
    const int Slots=8;
    readonly long origin=Stopwatch.GetTimestamp();
    readonly Blow[] blows=new Blow[Slots];
    int noted;
    Creation made;
    bool tried,torn;
    long order;
    // Tests only: stands for a record that cannot be written, of a "blow" or of the "creation".
    internal Action<string>? Flaw;
    Moment Stamp() => new(Interlocked.Increment(ref order),Stopwatch.GetTimestamp());
    internal Creation? Made { get { lock (arbitration) return tried ? made : null; } }
    internal Blow[] Blows { get { lock (arbitration) return blows[..noted]; } }
    internal bool Torn { get { lock (arbitration) return torn; } }
    // Whether an accepted termination and the creation were under way at the same
    // time, by the four moments alone, and only when the record is whole. Asked
    // behind the creation: a termination that began before it was over holds the
    // lock or is through, so it is on record, and one that began later is not
    // counted, whenever this is read. It says that the two wrappings met. It does
    // not say that the calls met, or that one came of the other.
    internal bool Crossed {
        get {
            lock (arbitration) {
                if (torn || !tried) return false;
                for (int i=0;i<noted;i++)
                    if (blows[i].Accepted && blows[i].Entered.Order<made.After.Order && blows[i].Returned.Order>made.Before.Order) return true;
                return false;
            }
        }
    }
    // Inside the lock, and behind the counts and marks of the termination. Fails
    // into "torn" and into nothing else.
    void Jot(Moment entered,bool accepted) {
        try {
            Flaw?.Invoke("blow");
            var returned=Stamp();
            if (noted<Slots) blows[noted++]=new(entered,returned,accepted);
            else torn=true;
        } catch { torn=true; }
    }
    // Behind the handles of a process that was created. The same.
    void Wrote(Moment before,bool done,int error,bool feigned) {
        try {
            Flaw?.Invoke("creation");
            var after=Stamp();
            lock (arbitration) {
                made=new(before,after,done,error,feigned);
                tried=true;
            }
        } catch { torn=true; }
    }
    // Tests only: a creation that calls nothing and fails with this number.
    // "during" is what happens while it is under way.
    internal bool Feign(int error,Action? during=null) {
        Require(outer);
        var before=Stamp();
        during?.Invoke();
        Wrote(before,false,error,true);
        return false;
    }
    // Ends every process in the job, at once and without asking. Also called by
    // the door, on its own thread, so it relies on nothing the launch has done.
    internal bool Strike() {
        lock (arbitration) {
            Attempts++;
            // Read first. A process created behind the call was not met by it.
            bool met=process!=null;
            var entered=Stamp();
            try {
                if (Attempts>Denials && TerminateJobObject(job,Forced)) {
                    felled=true;
                    struck|=met;
                    Jot(entered,true);
                    return true;
                }
            } catch (ObjectDisposedException) { }
            Refusals++;
            Jot(entered,false);
            return false;
        }
    }
    bool Struck { get { lock (arbitration) return struck; } }
    internal bool Felled { get { lock (arbitration) return felled; } }
    // A count that cannot be read is not zero.
    uint Left() { try { return Tally(Active()); } catch (Rejected) { return uint.MaxValue; } }
    public bool TreeEmpty => outer && Active()==0;
    public bool HostExited => outer && Exited;
    public bool HostSucceeded => Ended==0;
    public bool Refused => Ended==5;
    public bool Crashed => Ended==Crash;
    internal uint? Ended => HostExited && GetExitCodeProcess(process!,out var code) ? code : null;
    public bool BothRemain => HostExited && Active()==2;
    public bool CrashOwned() => outer && !Exited && TerminateProcess(process!,Crash);
    public bool LiveTree(uint count) => outer && !Exited && Active()==count;

    // For the log of a test run: how long the count had read zero when the created
    // process was gone as well, and the same over all drains of this process.
    long lag;
    internal static int Emptied,Later;
    internal static long Longest;
    // Reads the job empty and sees the created process end before "until", or
    // it is not gone. The count alone is too early: Windows takes a process out
    // of it when it is told to end, a moment before it has ended. Terminates only
    // what is still counted and was not hit by a stop already, and up to three
    // times when that is refused. An accepted termination is not repeated, and
    // closing the job proves nothing.
    public async Task<bool> Drain(long until) {
        Drains++;
        if (!outer) return false;
        long zero=0;
        for (int tries=0;;) {
            bool none=Left()==0;
            if (none && zero==0) zero=Environment.TickCount64;
            if (none && (process==null || Exited)) {
                lag=Environment.TickCount64-zero;
                Emptied++;
                if (lag>0) Later++;
                Longest=Math.Max(Longest,lag);
                // Gone, but too late, is too late.
                return Environment.TickCount64<until;
            }
            if (Environment.TickCount64>=until) return false;
            if (!none && !Struck) {
                if (tries++==3) return false;
                if (!Strike()) await Task.Delay(30).ConfigureAwait(false);
            } else await Task.Delay(10).ConfigureAwait(false);
        }
    }
    // One line for the log of a test run.
    internal string Facts() {
        string left="closed",host="none";
        try { left=Active().ToString(); } catch { }
        try { if (process!=null) host=Ended is uint code ? code.ToString() : "alive"; } catch { }
        return $"attempts={Attempts} refusals={Refusals} drains={Drains} resumes={ResumeCalls} renewals={Renewals} left={left} lag={lag} host={host} cleared={Cleared}";
    }
    long Micro(Moment moment) => (moment.Ticks-origin)*1000000/Stopwatch.Frequency;
    // A second line: the creation and the terminations on record, each with its
    // two orders and its two times in microseconds of this job. Fixed words and
    // numbers.
    internal string Calls() {
        string call="call=none";
        if (Made is {} known)
            call=$"call={(known.Feigned ? "feigned" : "real")} done={known.Done} error={known.Error} order={known.Before.Order}-{known.After.Order} us={Micro(known.Before)}-{Micro(known.After)}";
        var all=Blows;
        return $"{call} crossed={Crossed} torn={Torn} blows={all.Length}"+
            string.Concat(all.Select(blow=>$" {blow.Entered.Order}-{blow.Returned.Order}@{Micro(blow.Entered)}-{Micro(blow.Returned)}{(blow.Accepted ? "+" : "-")}"));
    }
}

static partial class Supervisor {
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
    // 0: stopped and seen empty, or stopped while paused, and on record. 5: an unresolved run stands in
    // the ledger. 6: the host crashed, everything is gone, the run stands in the
    // ledger. 8: nothing launched and nothing recorded. After every one of them
    // the next supervisor is paused.
    const int Unknown=5, Unstarted=8;
    // Where a condition did not hold: the bare name of the source file and the
    // line. The cloud check prints that line of the source. No value and no path.
    sealed class Evidence(string file,int line) : InvalidOperationException("Supervisor evidence missing") {
        public string Site => file+":"+line;
    }
    static void Check(bool ok,[CallerFilePath] string file="",[CallerLineNumber] int line=0) {
        if (!ok) throw new Evidence(Path.GetFileName(file),line);
    }
    static async Task Until(Func<bool> confirm,long until,[CallerFilePath] string file="",[CallerLineNumber] int line=0) {
        while (!confirm()) {
            Check(Environment.TickCount64<until,file,line);
            await Task.Delay(10).ConfigureAwait(false);
        }
        Check(Environment.TickCount64<until,file,line);
    }
    // What the last runs in this process came to. Only a test prints it.
    static readonly System.Collections.Concurrent.ConcurrentQueue<string> notes=new();
    static void Note(string line) {
        notes.Enqueue(line);
        while (notes.Count>24) notes.TryDequeue(out _);
    }
    // Never the message: it can carry a path or data.
    static string Told(Exception? error) => error==null ? "none" :
        error is Evidence missing ? "Evidence@"+missing.Site : error.GetType().Name+"@"+error.HResult.ToString("X8");
    // A creation that failed while an accepted termination was under way. The two
    // met. Which came of which is not known, and this does not say. What the
    // creation itself reported stays in Plan.Unmade.
    sealed class Coincided : OperationCanceledException { }
    sealed class BadReceipt : IOException { }
    sealed class WrongPeer : IOException { }
    internal static int Launches;

    // Everything that differs between the shipped entry and a test run is data
    // in this object. Supervise() has no branch that asks which of the two it is.
    // The six callbacks only observe, at fixed points. Hold, Disk, Listen, Create
    // and Thaw are the lowest-level process, file and pipe calls, which a test may
    // wrap. No value here stands for "resumed": tests knock as well.
    internal sealed class Plan(Func<string> site,string mode,long end) {
        public Func<string> Site=>site;
        public string Mode=>mode;
        public long End=>end;
        public Func<Task>? Paused;
        public Func<Task>? Committed;
        public Action<ContainedProcess>? Suspended;
        public Func<ContainedProcess,Task>? Running;
        public Func<ContainedProcess,Task>? Launched;
        public Func<ContainedProcess,int,Task>? Judged;
        // The two ways a stop can fail, for the tree of this run.
        public int Denials;
        public Func<uint,uint>? Tally;
        public Exception? Fault;
        // A creation that failed, as it failed, whatever the run is then told as.
        public LaunchFailure? Unmade;
        // Tests only: a record that cannot be written (ContainedProcess.Flaw).
        public Action<string>? Flaw;
        // The only image whose process, as the creator of this process, is heard at the door.
        public string Owner=Environment.ProcessPath ?? "";
        public Func<string,Patron?> Hold=Patron.Hold;
        public Ledger.Disk Disk=new();
        public Func<ContainedProcess,Func<bool>,bool> Create=(_,create)=>create();
        public Func<Func<bool>,bool> Thaw=thaw=>thaw();
        public Func<NamedPipeServerStream,CancellationToken,Task> Listen=(pipe,token)=>pipe.WaitForConnectionAsync(token);
    }
    public static Task<int> Panel() => Panel(Environment.ProcessPath ?? "");
    // For a caller that starts the supervisor from another image, such as the main application.
    public static Task<int> Panel(string ownerImage) => Shipped(Ledger.Home,ownerImage);
    // The shipped run. A test passes its own directory here and nothing else.
    internal static Task<int> Shipped(Func<string> home,string ownerImage) =>
        Supervise(new Plan(home,"--panel-host",long.MaxValue) {Owner=ownerImage});
    // The most the supervisor waits for one operation on the ledger.
    const int LedgerMs=5000;
    // On a thread of its own, so that a disk that does not answer holds up
    // nothing. Past the limit the result no longer counts.
    static Task<T> Timely<T>(Func<T> work,long limit) {
        long left=Math.Min(LedgerMs,limit-now);
        if (left<=0) throw new TimeoutException();
        return Task.Run(work).WaitAsync(TimeSpan.FromMilliseconds(left));
    }
    // Whether the ledger blocks. An unknown answer does.
    static async Task<bool> Alarm(Ledger ledger,Door door) {
        try { return await Timely(ledger.Look,door.Limit)==Ledger.Reading.Open; }
        catch (TimeoutException) { return true; }
    }
    // Whether a stop during the pause is on record and nothing blocks. One end
    // holds for it as for any other stop.
    static async Task<bool> Rested(Ledger ledger,Door door) {
        try { return await Timely(ledger.Rest,door.Limit); }
        catch (TimeoutException) { return false; }
    }
    internal static async Task<int> Supervise(Plan plan) {
        bool opened=false;
        Patron? patron=null;
        Ledger? ledger=null;
        Door? door=null;
        try {
            // Held by handle from here to the very end. Without a parent nobody
            // could resume or stop this run.
            patron=plan.Hold(plan.Owner);
            if (patron==null) return Unstarted;
            ledger=new Ledger(plan.Site(),plan.Disk);
            ledger.Take();
            door=new Door(patron,ledger,Math.Min(plan.End,now+PauseMs),plan.Listen);
            door.Listen();
            if (plan.Paused!=null) await plan.Paused();
            // Paused. Nothing below happens unless the user asks to go on.
            if (!await door.Resumed) {
                if (!door.Stopped) return await Alarm(ledger,door) ? Unknown : Unstarted;
                // Nothing was started, and the stop goes on record all the same.
                return await Rested(ledger,door) ? 0 : Unknown;
            }
            opened=true;
            // A stop does not cut this short. It leaves an open line, which the
            // end below closes or not.
            if (!await Timely(ledger.Begin,door.Limit)) return await Alarm(ledger,door) ? Unknown : Unstarted;
            if (plan.Committed!=null) await plan.Committed();
            long until=Math.Min(plan.End,now+10000);
            using var tree=new ContainedProcess(until+2500,outer:true) {Denials=plan.Denials,Flaw=plan.Flaw};
            if (plan.Tally!=null) tree.Tally=plan.Tally;
            try {
                if (door.Own(tree)) {
                    await Connect(tree,plan.Mode,until,door,plan);
                    await Bind(tree,until,door.Cut);
                    if (plan.Launched!=null) await plan.Launched(tree);
                    await Monitor(tree,door);
                }
            } catch (Exception error) { plan.Fault=error; }
            // The run is over, for whatever reason, and this is the one end of
            // everything that is left to do.
            long due=door.Finish();
            bool gone=await tree.Drain(due);
            bool stopped=door.Stopped;
            door.Seal();
            int result=!gone ? Unknown : stopped ? 0 : tree.Crashed ? 6 : Unknown;
            void Report() {
                Note($"run {plan.Mode} result={result} stopped={stopped} gone={gone} spare={due-now} {tree.Facts()} fault={Told(plan.Fault)}");
                // For the log only. Whatever goes wrong with it, the run goes on.
                try { Note($"made {plan.Mode} {tree.Calls()} kept={Told(plan.Unmade)}"); } catch { }
            }
            Report();
            if (plan.Judged!=null) await plan.Judged(tree,result);
            if (result==0 && await Proven(tree,ledger,due)) return 0;
            // The same line again, behind a proof that failed. "cleared" says which half.
            if (result==0) Report();
            // The open line stands and blocks. A stop that failed says so in a
            // line of its own as well. Nothing depends on that second line.
            if (stopped) await Timely(ledger.Denounce,now+AnswerMs);
            return result==6 ? 6 : Unknown;
        } catch (Exception error) {
            plan.Fault=error;
            return opened ? Unknown : Unstarted;
        } finally {
            if (door!=null) await door.Shut();
            ledger?.Dispose();
            patron?.Dispose();
        }
    }
    // The only place a run is settled, and the last thing that happens: nothing
    // is left, nothing was refused, and the line that says so is read back. A
    // line that comes too late is no line.
    static async Task<bool> Proven(ContainedProcess tree,Ledger ledger,long due) {
        if (!tree.TreeEmpty) return false;
        tree.Dispose();
        return tree.Cleared && tree.Drains==1 && tree.Refusals==0 && await Timely(()=>ledger.Settle(due),due);
    }
    // Shared by the shipped launch and by test scripts that then speak for the
    // supervisor and have no door.
    static async Task Connect(ContainedProcess tree,string mode,long until,Door? door=null,Plan? plan=null) {
        var key=Guid.NewGuid().ToString("N");
        var pipe=new NamedPipeServerStream(key,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        tree.Link=pipe;
        tree.Key=key;
        Interlocked.Increment(ref Launches);
        try {
            tree.Start(mode,key,until,()=>{
                door?.Cut.ThrowIfCancellationRequested();
                Check(Environment.TickCount64<until);
            },release:door==null || plan==null ? null : thaw=>{
                plan.Suspended?.Invoke(tree);
                return door.Release(()=>Environment.TickCount64<until && plan.Thaw(thaw));
            },create:door==null || plan==null ? null : make=>plan.Create(tree,make));
        } catch (Rejected) when (door is {Cut.IsCancellationRequested:true}) { throw new OperationCanceledException(); }
          // The failure is kept as it is, in a place of its own. The run is told as
          // ended only when the moments taken around the two calls show an accepted
          // termination under way during the creation, and then as "Coincided": the
          // cause is open. A creation that began behind a termination that was over,
          // or was over before one began, or met one that was refused, stays a failure.
          // Nothing is read here that could still change.
          catch (LaunchFailure error) {
            if (plan!=null) plan.Unmade=error;
            if (door!=null && error.Crossed) throw new Coincided();
            throw;
        }
        if (plan?.Running!=null) await plan.Running(tree);
        long left=until-Environment.TickCount64;
        Check(left is >0 and <=30000);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(door?.Cut ?? default);
        timeout.CancelAfter((int)left);
        await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var actual) || actual!=tree.Id) throw new WrongPeer();
        Check(tree.Member);
    }
    static async Task Bind(ContainedProcess tree,long until,CancellationToken cut=default) {
        long left=until-Environment.TickCount64;
        Check(left is >0 and <=30000);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cut);
        timeout.CancelAfter((int)left);
        var channel=new Channel(tree.Link!,until,timeout.Token);
        await channel.Send("--panel-host");
        await channel.Send(tree.JobToken.ToString());
        if (await channel.Receive()!="bound") throw new BadReceipt();
    }
    // Keeps the lease of the host alive until something ends it: a stop, which
    // cuts every wait here, silence, or a wrong word. The host may say at any
    // time that its user stopped it, so there is always somebody listening.
    static async Task Monitor(ContainedProcess tree,Door door) {
        for (long sequence=1;;sequence++) {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(door.Cut);
            var link=new Channel(tree.Link!,now+BeatMs+LeaseMs,timeout.Token);
            timeout.CancelAfter(BeatMs+LeaseMs);
            var hearing=link.Receive();
            if (sequence>1) await Task.WhenAny(hearing,Task.Delay(BeatMs,door.Cut));
            string challenge="";
            long asked=now;
            if (!hearing.IsCompleted) {
                challenge=tree.Key+"/"+sequence+"/"+Guid.NewGuid().ToString("N");
                timeout.CancelAfter(LeaseMs);
                var sending=link.Send(challenge);
                if (await Task.WhenAny(hearing,sending)==sending) await sending;
            }
            string word=await hearing;
            if (word=="stop/"+tree.Key) {
                door.Stop();
                return;
            }
            Check(challenge!="" && word=="alive/"+challenge && now-asked<LeaseMs && tree.Member);
            tree.Renewals++;
        }
    }
    const int BeatMs=250;

    // Synthetic descendants deliberately have NO inner Job or parent-death
    // callback. The outer job is inherited automatically (no breakaway).
    static Process Spawn(params string[] arguments) => Spawn(false,arguments);
    // "heir": a supervisor, which is handed its creator and nothing else.
    static Process Spawn(bool heir,params string[] arguments) {
        using var given=heir ? new Bequest() : null;
        return ContainedProcess.Fork(given,arguments);
    }
    static async Task Branch(string role,long until) {
        var key=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream(key,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var child=Spawn(role,key,until.ToString());
        long left=until-Environment.TickCount64;
        Check(left is >0 and <=30000);
        using var timeout=new CancellationTokenSource((int)left);
        await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
        Check(GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var actual) && actual==checked((uint)child.Id));
        var channel=new Channel(pipe,until,timeout.Token);
        await channel.Send(role);
        Check(await channel.Receive()=="bound");
    }
    internal static async Task<int> Fixture(string role,string key,long until) {
        ContainedProcess? nested=null;
        try {
            int status=await Round.Peer(key,until,async (channel,parent)=>{
                string grant=await channel.Receive();
                // The supervisor offers the panel grant followed by its job token.
                // Any other caller offers the fixture's own role and nothing else.
                if (grant=="--panel-host" && role is "--tree-host" or "--tree-guardian") await channel.Receive();
                else Check(grant==role);
                Check(!parent.HasExited);
                if (role=="--tree-guardian") {
                    nested=await Launch("--tree-host",until);
                    Check(nested.LiveTree(3));
                } else if (role=="--tree-host") await Branch("--tree-child",until);
                else if (role=="--tree-child") await Branch("--tree-leaf",until);
                else Check(role=="--tree-leaf");
                // Acknowledge bottom-up. No ancestor can report a ready tree
                // while a descendant is still launching or awaiting a grant.
                await channel.Send("bound");
            });
            if (status!=0) return Unknown;
            await Task.Delay(25000);
        } finally { nested?.Dispose(); }
        return Unknown;
    }
    static async Task Case(bool guardian,bool denied,long end) {
        long until=Math.Min(end,Environment.TickCount64+6000);
        string folder=Store();
        long deadline=0;
        bool killed=false,inspected=false;
        async Task Kill(ContainedProcess tree) {
            // The open line is already what a restart would read.
            Check(Peek(folder)==Ledger.Reading.Open);
            await Until(()=>tree.LiveTree(guardian ? 4u : 3u),until);
            Check(tree.CrashOwned());
            deadline=Math.Min(end,now+2400);
            await Until(()=>tree.Crashed,deadline);
            if (guardian) {
                await Until(()=>tree.TreeEmpty,deadline);
                Check(tree.Drains==0 && tree.Attempts==0);
            } else Check(tree.BothRemain);
            killed=true;
        }
        async Task Inspect(ContainedProcess tree,int result) {
            Check(tree.Drains==1 && tree.Attempts==(guardian ? 0 : denied ? 3 : 1));
            Check(tree.Refusals==(denied ? 3 : 0));
            Check(result==(denied ? 5 : 6) && tree.TreeEmpty==!denied);
            if (denied) Check(tree.BothRemain && await tree.Drain(now+2000));
            Check(tree.Aborts==0 && tree.TreeEmpty && Environment.TickCount64<deadline);
            inspected=true;
        }
        int before=Launches;
        var plan=new Plan(()=>In(folder),guardian ? "--tree-guardian" : "--tree-host",until) {
            Launched=Kill,Judged=Inspect,Denials=denied ? 3 : 0
        };
        Check(await Run(plan)==(denied ? 5 : 6) && killed && inspected);
        Check(Launches==before+1 && Peek(folder)==Ledger.Reading.Open);
        // A second run is refused from the file alone and starts nothing.
        Check(await Run(new Plan(()=>In(folder),"--rogue-plain",until))==5);
        Check(Launches==before+1 && Peek(folder)==Ledger.Reading.Open);
    }
    static async Task LeaseCase(bool stall,long end) {
        string folder=Store();
        bool inspected=false;
        Task Inspect(ContainedProcess tree,int result) {
            Check(tree.TreeEmpty && tree.HostExited && tree.Attempts==1);
            Check(result==(stall ? 5 : 0));
            Check(tree.Renewals>=5 && tree.Total()==1 && (stall || tree.Ended==ContainedProcess.Forced));
            if (!stall) Check(tree.Renewals>=11);
            inspected=true;
            return Task.CompletedTask;
        }
        var plan=new Plan(()=>In(folder),stall ? "--tree-stall" : "--tree-clean",Math.Min(end,now+6000)) {Judged=Inspect};
        long start=now;
        Check(await Run(plan)==(stall ? 5 : 0) && inspected && now-start<12000);
        Check(Reopen(folder)==(stall ? Ledger.Reading.Open : Ledger.Reading.Settled));
    }
    static async Task FakeServer(long end) {
        // Real GUID and same image, but this server is a sibling of no child:
        // the caller itself cannot be its own kernel parent.
        string key=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream(key,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var timeout=new CancellationTokenSource(2500);
        bool entered=false;
        var connected=pipe.WaitForConnectionAsync(timeout.Token);
        var peer=Round.Peer(key,Math.Min(end,now+2000),(_,_)=>{ entered=true; return Task.CompletedTask; });
        await connected;
        Check(await peer==3 && !entered && Round.Refused==Refusal.Stranger);
    }
}
