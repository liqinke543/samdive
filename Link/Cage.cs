using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Samdive.Link;

// Evidence about processes, and about nothing else. Whether a request that was
// sent to the supervisor arrived, was answered or took effect is not known here
// and must be judged on its own. Cleared does not settle it.
//
// Cleared:  it ran, went by itself with code 0, and nothing of it was left, all
//           seen before the deadline and without one failed look.
// Unclean:  everything is gone, but not like that. Unsafe.
// Unproven: nobody knows whether everything is gone. Unsafe, the handles are
//           kept, and no other cage starts anything in this process.
public enum Verdict { Cleared, Unclean, Unproven }
// "Ran" is true from just before its first instruction could have run. "Code" is
// null when no exit was seen. "Felled" says that the end was ordered by force.
// "Fault" is the first number that was entered before the end was final: of a look
// or an order to end the job that failed, or 1460 for a limit that ran out. It is
// a hint and not a list: a start that failed throws and enters no number, and what
// fails behind the end is not in it. So 0 does not say that nothing failed.
public sealed record Ending(Verdict Verdict,bool Ran,uint? Code,bool Felled,int Fault);

// The outer job of the main application around one supervisor, and the watch
// that ends it when the supervisor does not come to its end.
//
// The end begins with the first Stop(). It also begins without one: when the
// process is seen to have exited, when it was not let run, when its start takes
// longer than LaunchMs, when a look at the system fails, and when a look does not
// come back within LookMs. The earliest of these moments sets the one absolute
// deadline, StopMs later. It never moves to a later time. What is still there at
// the deadline is ended by force. ProofMs more serve to find out what became of
// it, and can no longer make the end a good one. A watch that comes too late even
// for that says Unproven at once, and still orders the end by force.
//
// Not covered: a main application that is frozen as a whole. Its threads stand
// still, these too, and only the supervisor could notice. The clock goes on, so
// afterwards nothing that was seen late passes for cleared.
//
// Gone means both: the count of the job is zero, and the handle that the creation
// returned says the process has exited. The count alone is too early. Windows
// takes a process out of it a moment before the process has exited.
//
// Three threads, made before anything else, so that none is missing later:
//   eyes   reads the system and enters what it saw
//   watch  compares that with the clock and decides. Makes no system call that
//          touches the job or the process
//   hand   ends the job when it is told to, one attempt at a time
// None of them is a thread of the pool or of the interface. What they share is in
// State, behind one lock. Whoever has the lock only reads and writes memory and
// reads the clock: no call that touches a process, a job or an event, no second
// lock, no waiting. Whoever wants it can have to wait that long, and so reads the
// time of what happened before asking for it.
public sealed class Cage {
    // The supervisor, and the four that its own job allows.
    internal const uint Most=5;
    // How long a start waits for the watch to stand.
    const int StandMs=2000;
    const int IdleMs=100,BusyMs=10;
    internal const string Eyes="Cage eyes",Guard="Cage watch",Fist="Cage hand";

    readonly Kernel kernel;
    readonly Func<long> clock;
    readonly SafeFileHandle job;
    readonly object gate=new();
    readonly State state=new();
    readonly AutoResetEvent wake=new(false),ask=new(false);
    readonly ManualResetEvent standing=new(false);
    readonly TaskCompletionSource<Ending> ended=new(TaskCreationOptions.RunContinuationsAsynchronously);
    SafeProcessHandle? process;
    Ending? ending;
    bool over;
    internal Cage? Next; // in the chain of the kernel

    public Cage() : this(Kernel.Real,()=>Environment.TickCount64) { }
    internal Cage(Kernel kernel,Func<long> clock) {
        this.kernel=kernel;
        this.clock=clock;
        if (kernel.Blocked) throw new InvalidOperationException("An earlier end is unproven");
        state.Round=clock();
        job=kernel.Job(Most);
        try {
            kernel.Begin(Eyes,Look);
            kernel.Begin(Fist,Strike);
            kernel.Begin(Guard,Watch);
        } catch {
            Volatile.Write(ref over,true);
            ask.Set();
            job.Dispose();
            throw;
        }
    }
    public Task<Ending> Ended => ended.Task;
    // A stop came in behind a good end that should have been before it. Whoever
    // settles the run must take it for unknown.
    public bool Disputed { get { lock (gate) return state.Disputed; } }
    internal State State => state; // for the cases, inside the lock only
    internal long Due { get { lock (gate) return state.Due; } }
    internal SafeFileHandle Job => job;
    internal SafeProcessHandle? Process => Volatile.Read(ref process);

    // Any thread, any number of times. Marks the moment and returns, also while
    // Start() hangs. The moment is that of the call.
    //
    // True says only that no good end was called into question. It does not say
    // that anything has stopped: that is said by Ended. False, or Disputed at any
    // time, also behind Ended: the whole run is unknown, for good. If it had been
    // settled already, the block has to be written down again.
    public bool Stop() => Stop(clock());
    // For a stop that took time to get here. "at" is Environment.TickCount64 as
    // read where the user asked for it, in whatever process. The time it took
    // counts. A moment that has not come yet is taken for now.
    public bool Stop(long at) {
        bool counted;
        lock (gate) counted=state.Stop(at,clock());
        wake.Set();
        return counted;
    }

    // Once. Not on the interface thread: the system may take its time, or never
    // return. Throws when the process was not let run, or too late. The cage then
    // ends by itself, and Ended says how. A return says that the process was let run
    // and that the end was not final then. It is no permission to go on: a stop may
    // have come in meanwhile. "heir" is the one handle the process inherits: its
    // number has to be among the variables.
    public void Start(string image,string arguments,string directory,IEnumerable<string> variables,Heir? heir=null) {
        long entered=clock();
        lock (gate) if (!state.Enter(entered,clock(),kernel.Blocked)) throw new InvalidOperationException("Stopped, used or blocked");
        SafeProcessHandle? made=null;
        SafeFileHandle? thread=null;
        try {
            string block=string.Join('\0',variables)+"\0\0";
            // Nothing is created before the watch has seen the empty job.
            if (!standing.WaitOne(StandMs)) throw new InvalidOperationException("No watch");
            Go();
            (made,thread)=kernel.Create(job,image,arguments,directory,block,heir?.Given);
            Volatile.Write(ref process,made);
            // Before anything else that could hang.
            Go();
            if (!kernel.Member(made,job) || kernel.Active(job)!=1) throw new InvalidOperationException("Not contained");
            lock (gate) if (!state.Release(clock(),kernel.Blocked)) throw new InvalidOperationException("Stopped");
            if (!kernel.Resume(thread)) throw new InvalidOperationException("Not resumed");
            lock (gate) if (!state.Arrive(clock())) throw new TimeoutException();
        } catch {
            long failed=clock();
            // Said first, so that the watch and the hand go on even if the call
            // below hangs.
            lock (gate) state.Abort(failed,clock(),made!=null);
            ask.Set();
            wake.Set();
            // By its own handle too: it may not be in the job.
            if (made!=null) try { kernel.Kill(made); } catch { }
            throw;
        } finally { thread?.Dispose(); }
    }
    void Go() { lock (gate) if (!state.Allowed(clock(),kernel.Blocked)) throw new InvalidOperationException("Stopped"); }

    void Look() {
        while (!Volatile.Read(ref over)) {
            // A round that ends in neither of the two entries is found overdue.
            try {
                lock (gate) state.Look(clock());
                long known=0; // when the exit was read, or else when the look failed
                try {
                    var target=Volatile.Read(ref process);
                    bool gone=target!=null && kernel.Exited(target);
                    if (gone) known=clock();
                    uint code=gone ? kernel.Code(target!) : 0;
                    uint left=kernel.Active(job);
                    lock (gate) state.See(known,clock(),gone,code,left);
                } catch (Exception error) {
                    if (known==0) known=clock();
                    lock (gate) state.Blind(known,clock(),Number(error));
                }
                wake.Set();
            } catch { }
            Thread.Sleep(Pace);
        }
    }
    void Watch() {
        try {
            while (!Judge()) wake.WaitOne(Pace);
        } catch {
            lock (gate) {
                state.Break();
                Settle();
            }
        }
        Finish();
    }
    int Pace => Due==0 ? IdleMs : BusyMs;
    bool Judge() {
        bool closed,wanted,empty;
        lock (gate) {
            closed=state.Judge(clock());
            wanted=state.Wanted;
            empty=state.Known && state.Left==0;
            if (closed) Settle();
        }
        if (wanted) ask.Set();
        if (empty) standing.Set();
        return closed;
    }
    // Inside the lock, in the step that made the end final.
    void Settle() {
        ending=new Ending(state.Result switch {
            Step.Cleared=>Verdict.Cleared,
            Step.Unclean=>Verdict.Unclean,
            _=>Verdict.Unproven
        },state.Ran,state.Known && state.Out ? state.Code : null,state.Felled,state.Fault);
        // Kept until this process ends, which closes the job.
        if (ending.Verdict==Verdict.Unproven) kernel.Keep(this);
    }
    void Finish() {
        Volatile.Write(ref over,true);
        ask.Set();
        if (ending!.Verdict!=Verdict.Unproven) {
            process?.Dispose();
            job.Dispose();
        }
        ended.TrySetResult(ending);
    }
    // Goes on behind an unproven end: something may still be created late.
    void Strike() {
        while (true) {
            ask.WaitOne();
            if (Volatile.Read(ref over) && ending?.Verdict!=Verdict.Unproven) return;
            while (Taken()) {
                int fault=0;
                try { if (!kernel.End(job)) fault=Marshal.GetLastPInvokeError(); }
                catch (Exception error) { fault=Number(error); }
                lock (gate) state.Return(fault);
            }
        }
    }
    bool Taken() { lock (gate) return state.Take(); }
    static int Number(Exception error) => error is Win32Exception native ? native.NativeErrorCode : error.HResult;
}
