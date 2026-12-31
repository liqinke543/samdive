using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Samdive.Link;

// A failed condition: the line it stands on, and no more. The log is public.
sealed class Missed(int line) : Exception { public int Line => line; }

// The real system calls, with a place in front of or behind each one. What
// belongs to a look is changed for the eyes only, not for a start.
sealed class Faulty : Kernel {
    internal Func<uint,uint> Count=x=>x;
    internal Func<bool,bool> Gone=x=>x;
    internal Func<bool> Inside=()=>true;
    internal Func<bool> Endable=()=>true;
    internal Action BeforeLook=()=>{ },BeforeResume=()=>{ },BeforeCreate=()=>{ },BeforeEnd=()=>{ },Made=()=>{ },AfterResume=()=>{ };
    internal string Missing=""; // the thread that cannot be made
    internal int Looks,Creates,Resumes,Ends;
    internal uint Number; // the process ID, for the case about it
    internal SafeFileHandle? Last;
    internal override SafeFileHandle Job(uint most) => Last=base.Job(most);
    internal override void Begin(string name,ThreadStart body) {
        if (name==Missing) throw new OutOfMemoryException();
        base.Begin(name,body);
    }
    internal override uint Active(SafeFileHandle job) {
        if (Thread.CurrentThread.Name!=Cage.Eyes) return base.Active(job);
        Interlocked.Increment(ref Looks);
        BeforeLook();
        return Count(base.Active(job));
    }
    internal override bool Exited(SafeProcessHandle process) => Gone(base.Exited(process));
    internal override bool Member(SafeProcessHandle process,SafeFileHandle job) => base.Member(process,job) && Inside();
    internal override bool Resume(SafeFileHandle thread) {
        Interlocked.Increment(ref Resumes);
        BeforeResume();
        bool done=base.Resume(thread);
        if (done) AfterResume(); // it runs, and the call is not back
        return done;
    }
    internal override bool End(SafeFileHandle job) { Interlocked.Increment(ref Ends); BeforeEnd(); return Endable() && base.End(job); }
    internal override (SafeProcessHandle Process,SafeFileHandle Thread) Create(SafeFileHandle job,string image,string arguments,string directory,string block,SafeFileHandle? given=null) {
        Interlocked.Increment(ref Creates);
        BeforeCreate();
        var made=base.Create(job,image,arguments,directory,block,given);
        Number=Cases.GetProcessId(made.Process);
        Made();
        return made;
    }
}

// One cage with its calls and its clock. The clock is the real one, or stands
// still and is set by hand.
sealed class Stage : IDisposable {
    internal readonly Faulty Calls=new();
    internal readonly Cage Cage;
    internal Action OnWatch=()=>{ }; // when the watch reads the clock, inside the lock
    readonly ManualResetEvent open=new(false),arrived=new(false);
    readonly bool still;
    long hand;
    int watches;
    internal long Now { get => Interlocked.Read(ref hand); set => Interlocked.Exchange(ref hand,value); }
    internal Stage(bool still=false,long from=1000,Action<Stage>? prepare=null) {
        this.still=still;
        hand=from;
        prepare?.Invoke(this);
        Cage=new Cage(Calls,Clock);
    }
    internal long Clock() {
        if (Thread.CurrentThread.Name==Cage.Guard) { Interlocked.Increment(ref watches); OnWatch(); }
        long now=still ? Now : Environment.TickCount64;
        if (Thread.CurrentThread.Name==Caller) Taken.Set();
        return now;
    }
    // Set when the thread of this name has read the clock.
    internal string Caller="";
    internal readonly ManualResetEvent Taken=new(false);
    // A call that does not come back until the case is over, or Free() is called.
    internal void Hang() { arrived.Set(); open.WaitOne(60000); }
    internal void Arrived(int milliseconds=10000,[CallerLineNumber] int line=0) => Cases.Check(arrived.WaitOne(milliseconds),line);
    internal void Free() => open.Set();
    internal void Start(string arguments) => Peer.Start(Cage,arguments);
    internal bool Refused<T>(string arguments,string? image=null) where T:Exception => Cases.Refused<T>(Cage,arguments,image);
    // On a thread of its own. The result is what the start threw, and null when it
    // came back well. It accepts nothing: the case has to say what it expects.
    internal Task<Exception?> Aside(string arguments) => Task.Factory.StartNew(()=>Cases.Outcome(Cage,arguments),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    internal Ending End(int milliseconds=15000,[CallerLineNumber] int line=0) {
        Cases.Until(()=>Cage.Ended.IsCompleted,milliseconds,line);
        return Cage.Ended.Result;
    }
    // The watch has come to its decision three times since this call. The third may
    // still be under way: two are over, and nothing has ended.
    internal void Watched([CallerLineNumber] int line=0) {
        int from=Volatile.Read(ref watches);
        Cases.Until(()=>Volatile.Read(ref watches)>=from+3 || Cage.Ended.IsCompleted,10000,line);
        Cases.Check(!Cage.Ended.IsCompleted,line);
    }
    // The eyes have come to the count of a look three times since this call. The third
    // may still be under way: one look at least began and was entered in between. Then
    // Watched().
    internal void Turns([CallerLineNumber] int line=0) {
        int from=Volatile.Read(ref Calls.Looks);
        Cases.Until(()=>Volatile.Read(ref Calls.Looks)>=from+3 || Cage.Ended.IsCompleted,10000,line);
        Watched(line);
    }
    // Both at one time of the clock: at least this long in real time, and the turns
    // of Turns() in it. Nothing has ended then, nor by one more turn of the watch.
    internal void Quiet(int milliseconds,[CallerLineNumber] int line=0) {
        var clock=Stopwatch.StartNew();
        long at=Now;
        Turns(line);
        while (clock.ElapsedMilliseconds<milliseconds) Thread.Sleep(5);
        Watched(line);
        Cases.Check(Now==at,line);
    }
    // The clock goes on in steps that no look is too slow for.
    internal void Reach(long until,[CallerLineNumber] int line=0) {
        while (Now<until) { Now=Math.Min(until,Now+1500); Turns(line); }
    }
    internal void Ended(int times,[CallerLineNumber] int line=0) => Cases.Until(()=>Volatile.Read(ref Calls.Ends)>=times,10000,line);
    // No order is waiting, and the hand has entered what came of the last one. Read
    // beside the lock, for the watch may be gone. Going through the lock once, by
    // Due, lets whoever is inside finish first.
    internal void Returned([CallerLineNumber] int line=0) {
        Cases.Until(()=>{
            if (Volatile.Read(ref Cage.State.Wanted)) return false;
            _=Cage.Due;
            return !Volatile.Read(ref Cage.State.Busy);
        },5000,line);
        _=Cage.Due;
    }
    internal bool Alive => !Kernel.Real.Exited(Cage.Process!);
    internal void Dies(int milliseconds=10000,[CallerLineNumber] int line=0) => Cases.Until(()=>!Alive,milliseconds,line);
    public void Dispose() {
        open.Set();
        OnWatch=()=>{ };
        Calls.Endable=()=>true;
        Calls.BeforeLook=Calls.BeforeResume=Calls.BeforeCreate=Calls.BeforeEnd=Calls.Made=Calls.AfterResume=()=>{ };
        // Its threads come to their end too, whatever became of the case.
        Cage.Stop(0);
        if (still) Now=long.MaxValue/2;
        try {
            Kernel.Real.End(Cage.Job);
            var clock=Stopwatch.StartNew();
            while (Kernel.Real.Active(Cage.Job)!=0 && clock.ElapsedMilliseconds<5000) Thread.Sleep(10);
        } catch (ObjectDisposedException) { }
        Cage.Job.Dispose();
    }
}

static class Cases {
    internal static void Check(bool ok,[CallerLineNumber] int line=0) { if (!ok) throw new Missed(line); }
    // The time is checked also when it is true at once.
    internal static void Until(Func<bool> done,int milliseconds,[CallerLineNumber] int line=0) {
        var clock=Stopwatch.StartNew();
        while (true) {
            bool now=done();
            Check(clock.ElapsedMilliseconds<milliseconds,line);
            if (now) return;
            Thread.Sleep(5);
        }
    }
    static void Cleared(Ending end,[CallerLineNumber] int line=0) => Check(end is {Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false,Fault:0},line);
    static void Swift(Action act,[CallerLineNumber] int line=0) {
        var clock=Stopwatch.StartNew();
        act();
        Check(clock.ElapsedMilliseconds<1000,line);
    }
    // What a start threw, and null when it came back well. A failed condition in one
    // of the hooks is not an answer and goes on up.
    internal static Exception? Outcome(Cage cage,string arguments,string? image=null) {
        try { Peer.Start(cage,arguments,image); return null; } catch (Exception error) when (error is not Missed) { return error; }
    }
    // This type and no other, not even one derived from it.
    internal static bool Is<T>(Exception? error) where T:Exception => error?.GetType()==typeof(T);
    // The start is refused with this type. Any other one goes on up and fails the case.
    internal static bool Refused<T>(Cage cage,string arguments,string? image=null) where T:Exception {
        try { Peer.Start(cage,arguments,image); return false; } catch (T error) when (Is<T>(error)) { return true; }
    }
    // A thread of a case. It never keeps the program from ending, and has a limit.
    static Thread Beside(Action act,string? name=null) => new(()=>act()) {IsBackground=true,Name=name};
    static void Back(Thread thread,[CallerLineNumber] int line=0) => Check(thread.Join(10000),line);
    static bool Blocked(Faulty calls) {
        try { _=new Cage(calls,()=>1); return false; } catch (InvalidOperationException error) when (Is<InvalidOperationException>(error)) { return true; }
    }
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(SafeProcessHandle process);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(SafeProcessHandle process);
    [DllImport("kernel32.dll")] internal static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll")] static extern bool GetHandleInformation(SafeFileHandle handle,out uint flags);
    static string Fresh() => Guid.NewGuid().ToString("N");

    static readonly (string Id,string Name,Action Body)[] all=[
        Of("1","rules",Rules),
        Of("2","limits",Bounds),
        Of("3","exit-zero",()=>{
            using var s=new Stage();
            s.Start("--exit 0");
            Cleared(s.End());
            Check(s.Calls.Resumes==1 && s.Calls.Ends==0 && s.Cage.Job.IsClosed && s.Cage.Process!.IsClosed && !s.Calls.Blocked);
        }),
        Of("4","stop-then-exit",()=>{
            using var s=new Stage(still:true);
            string go=Fresh();
            using var signal=Program.Signal(go);
            s.Start("--until "+go);
            s.Quiet(300);
            Check(s.Cage.Due==0);
            s.Cage.Stop();
            Check(s.Cage.Due==9000);
            s.Reach(8999);
            signal.Set();
            Cleared(s.End());
            Check(s.Calls.Ends==0);
        }),
        Of("5","exit-code",()=>{
            using var s=new Stage();
            s.Start("--exit 7");
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:true,Code:7,Felled:false});
        }),
        Of("6","child-left",()=>{
            using var s=new Stage();
            s.Start("--orphan");
            Check(s.End() is {Verdict:Verdict.Unclean,Code:0,Felled:true} && s.Calls.Ends>=1);
        }),
        Of("7","eight-seconds",()=>{
            using var s=new Stage();
            s.Start("--wait");
            var clock=Stopwatch.StartNew();
            s.Cage.Stop();
            var end=s.End();
            Check(end is {Verdict:Verdict.Unclean,Ran:true,Code:Kernel.Forced,Felled:true});
            Check(clock.ElapsedMilliseconds is >=7900 and <10000);
        }),
        Of("8","one-deadline",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Cage.Stop();
            for (int i=1;i<=7;i++) { s.Reach(1000+i*1000); s.Cage.Stop(); s.Cage.Stop(s.Now); Check(s.Cage.Due==9000); }
            s.Reach(8999);
            s.Quiet(300);
            Check(s.Alive && s.Calls.Ends==0);
            s.Now=9000;
            Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true} && s.Cage.Due==9000);
        }),
        Of("9","stop-from-its-source",()=>{
            using var s=new Stage(still:true,from:20000);
            s.Start("--wait");
            s.Cage.Stop(15000);
            s.Cage.Stop(14000); // asked for before the other, and came in behind it
            Check(s.Cage.Due==22000);
            s.Cage.Stop(16000);
            Check(s.Cage.Due==22000);
            s.Reach(21999);
            s.Quiet(200);
            Check(s.Alive && s.Calls.Ends==0);
            s.Now=22000;
            Check(s.End().Verdict==Verdict.Unclean);
            // One that comes from the future counts from now.
            using var t=new Stage(still:true);
            t.Cage.Stop(long.MaxValue);
            Check(t.Cage.Due==9000);
            Check(t.End() is {Verdict:Verdict.Unclean,Ran:false});
        }),
        Of("10","zero-is-not-gone",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.Count=_=>0; // the count alone says that all is over
            s.Cage.Stop();
            s.Reach(8999);
            s.Quiet(400);
            Check(s.Alive && s.Calls.Ends==0);
            s.Now=9000;
            // Not even now does the watch take it for gone, and it ends the job.
            Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true});
        }),
        Of("11","late-handle",()=>{
            using var s=new Stage(still:true);
            bool told=false;
            s.Calls.Gone=x=>x && Volatile.Read(ref told);
            s.Start("--exit 0");
            Until(()=>!s.Alive && Kernel.Real.Active(s.Cage.Job)==0,10000);
            s.Cage.Stop();
            s.Reach(8999);
            s.Quiet(300);
            Volatile.Write(ref told,true);
            Cleared(s.End());
        }),
        // Shows that the open handle keeps the number from being given again, and
        // that others ending well change nothing. Not a number really given twice.
        Of("12","number-is-not-the-process",()=>{
            using var s=new Stage(still:true);
            bool told=false;
            s.Calls.Gone=x=>x && Volatile.Read(ref told);
            s.Start("--exit 7");
            s.Dies();
            for (int i=0;i<20;i++) {
                using var other=new Stage();
                other.Start("--exit 0");
                Check(other.Calls.Number!=0 && other.Calls.Number!=s.Calls.Number);
                Cleared(other.End());
            }
            s.Quiet(50);
            Volatile.Write(ref told,true);
            Check(s.End() is {Verdict:Verdict.Unclean,Code:7});
        }),
        Of("13","seen-too-late",()=>{
            // One look finds the good end in time. Its answer comes at the deadline.
            using var s=new Stage(still:true);
            string go=Fresh();
            using var signal=Program.Signal(go);
            bool gone=false;
            s.Start("--until "+go);
            s.Cage.Stop();
            s.Reach(8999);
            s.Calls.Gone=x=>gone=x;
            s.Calls.Count=left=>{ if (gone && left==0) s.Now=9000; return left; };
            signal.Set();
            Check(s.End() is {Verdict:Verdict.Unclean,Code:0,Ran:true} && s.Cage.Due==9000);
        }),
        Of("14","one-failed-look",()=>{
            using var s=new Stage(still:true);
            string go=Fresh();
            using var signal=Program.Signal(go);
            s.Start("--until "+go);
            int failures=0;
            s.Calls.BeforeLook=()=>{ if (Interlocked.Increment(ref failures)==1) throw new System.ComponentModel.Win32Exception(5); };
            // Nobody called Stop. The failed look begins the end.
            Until(()=>s.Cage.Due==9000,5000);
            Until(()=>Volatile.Read(ref failures)>20,5000);
            s.Turns();
            signal.Set();
            Check(s.End() is {Verdict:Verdict.Unclean,Code:0,Felled:false,Fault:5});
        }),
        Of("15","no-look-at-all",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.BeforeLook=()=>throw new InvalidOperationException();
            Until(()=>s.Cage.Due==9000,5000);
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Ended(1);
            s.Now=10999;
            s.Quiet(100);
            s.Now=11000;
            Check(s.End(17100-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unproven,Code:null,Felled:true});
            Check(s.Calls.Holds(s.Cage) && !s.Cage.Job.IsClosed && !s.Cage.Process!.IsClosed);
            Check(Blocked(s.Calls)); // no other cage while this one is open
        }),
        Of("16","end-refused",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.Endable=()=>false;
            s.Cage.Stop();
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Ended(1);
            s.Now=9250;
            s.Ended(2);
            s.Now=11000;
            Check(s.End(17000-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unproven,Felled:true} && s.Calls.Ends>=2 && s.Alive);
        }),
        Of("17","end-refused-once",()=>{
            using var s=new Stage(still:true);
            int asked=0;
            s.Start("--wait");
            s.Calls.Endable=()=>Interlocked.Increment(ref asked)>1;
            s.Cage.Stop();
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Ended(1);
            s.Turns();
            Check(s.Alive);
            s.Now=9250;
            Check(s.End(16900-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true} && s.Calls.Ends>=2);
        }),
        Of("18","end-hangs",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.BeforeEnd=s.Hang;
            s.Cage.Stop();
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Arrived(); // it was given, and does not come back
            s.Now=10999;
            s.Turns();
            s.Now=11000;
            var end=s.End(17000-(int)clock.ElapsedMilliseconds);
            Check(end is {Verdict:Verdict.Unproven,Felled:true} && s.Calls.Ends==1 && s.Alive);
            Check(s.Calls.Holds(s.Cage) && !s.Cage.Job.IsClosed && !s.Cage.Process!.IsClosed && Blocked(s.Calls));
            // It comes back later. What was said stands, and so does the block.
            s.Free();
            s.Dies(5000);
            s.Returned(); // and that has been entered
            Thread.Sleep(100);
            Check(s.Cage.Ended.Result==end && s.Calls.Ends==1 && s.Calls.Holds(s.Cage) && Blocked(s.Calls));
        }),
        Of("19","look-hangs",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.BeforeLook=s.Hang;
            s.Arrived();
            Swift(()=>s.Cage.Stop());
            Check(s.Cage.Due==9000);
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Dies(5000);
            s.Now=11000;
            Check(s.End(17000-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unproven,Felled:true,Fault:1460} && s.Calls.Ends>=1);
        }),
        Of("20","resume-hangs",()=>{
            using var s=new Stage(still:true);
            s.Calls.BeforeResume=s.Hang;
            var start=s.Aside("--wait");
            s.Arrived(5000);
            Check(Volatile.Read(ref s.Calls.Resumes)==1);
            Swift(()=>s.Cage.Stop());
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            // The process is gone and seen gone: that is known, though the call hangs.
            Check(s.End(16700-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unclean,Ran:true,Code:Kernel.Forced,Felled:true} && !start.IsCompleted);
            // Back behind the end, it is not told as a start that went well.
            s.Free();
            Until(()=>start.IsCompleted,10000);
            // Whether the call works on a process that is gone is up to Windows.
            Check((Is<TimeoutException>(start.Result) || Is<InvalidOperationException>(start.Result)) && s.Calls.Resumes==1 && s.Calls.Creates==1);
        }),
        Of("21","start-stuck-unasked",()=>{
            // Nobody calls Stop. The end begins when the start has had its time.
            using var s=new Stage(still:true);
            s.Calls.BeforeResume=s.Hang;
            var start=s.Aside("--wait");
            s.Arrived(5000);
            Check(Volatile.Read(ref s.Calls.Resumes)==1);
            s.Reach(1000+State.LaunchMs-1);
            s.Quiet(300);
            Check(s.Cage.Due==0);
            s.Now=1000+State.LaunchMs;
            Until(()=>s.Cage.Due!=0,5000);
            Check(s.Cage.Due==1000+State.LaunchMs+State.StopMs);
            s.Now=s.Cage.Due;
            Check(s.End().Verdict==Verdict.Unclean && !start.IsCompleted);
            s.Free();
            Until(()=>start.IsCompleted,10000);
            // Whether the call works on a process that is gone is up to Windows.
            Check((Is<TimeoutException>(start.Result) || Is<InvalidOperationException>(start.Result)) && s.Calls.Resumes==1 && s.Calls.Creates==1);
        }),
        Of("22","created-after-the-verdict",()=>{
            using var s=new Stage(still:true);
            s.Calls.BeforeCreate=s.Hang;
            var start=s.Aside("--wait");
            s.Arrived(5000);
            Check(Volatile.Read(ref s.Calls.Creates)==1);
            Swift(()=>s.Cage.Stop());
            var clock=Stopwatch.StartNew(); // one limit for all of it
            s.Now=9000;
            s.Ended(1); // there is nothing to end yet
            s.Now=10999;
            s.Turns();
            s.Now=11000;
            Check(s.End(17000-(int)clock.ElapsedMilliseconds) is {Verdict:Verdict.Unproven,Ran:false,Code:null} && s.Cage.Process==null);
            s.Returned();
            int ends=s.Calls.Ends;
            s.Free();
            Until(()=>start.IsCompleted,10000);
            // It came too late, was never let run, and is gone.
            Check(Is<InvalidOperationException>(start.Result) && s.Calls.Creates==1 && s.Calls.Resumes==0 && s.Cage.Process!=null);
            Until(()=>!s.Alive && Kernel.Real.Active(s.Cage.Job)==0,5000);
            s.Ended(ends+1);
            Check(s.Cage.Ended.Result.Verdict==Verdict.Unproven);
        }),
        Of("23","created-after-the-deadline",()=>{
            using var s=new Stage(still:true);
            s.Calls.BeforeCreate=s.Hang;
            var start=s.Aside("--wait");
            s.Arrived(5000);
            Check(Volatile.Read(ref s.Calls.Creates)==1);
            s.Cage.Stop();
            s.Now=9500;
            s.Ended(1);
            s.Quiet(200);
            s.Returned(); // an order still under way would make the creation fail
            Check(!s.Cage.Ended.IsCompleted && !start.IsCompleted);
            s.Free();
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:Kernel.Forced} && s.Calls.Resumes==0);
            Until(()=>start.IsCompleted,10000);
            Check(Is<InvalidOperationException>(start.Result) && s.Calls.Creates==1 && s.Calls.Resumes==0);
        }),
        Of("24","stopped-before-start",()=>{
            using var s=new Stage();
            s.Cage.Stop();
            Check(s.Refused<InvalidOperationException>("--wait"));
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:null} && s.Calls.Creates==0);
        }),
        Of("25","stopped-while-created",()=>{
            using var s=new Stage();
            s.Calls.Made=()=>s.Cage.Stop();
            Check(s.Refused<InvalidOperationException>("--wait"));
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:Kernel.Forced} && s.Calls.Creates==1 && s.Calls.Resumes==0);
        }),
        Of("26","stop-and-start-race",()=>{
            for (int i=0;i<30;i++) {
                using var s=new Stage();
                int delay=i%15*2;
                var stop=Beside(()=>{ Thread.Sleep(delay); s.Cage.Stop(); });
                stop.Start();
                bool refused=s.Refused<InvalidOperationException>("--exit 0");
                Back(stop);
                var end=s.End();
                if (refused) Check(end is {Verdict:Verdict.Unclean,Ran:false} && s.Calls.Resumes==0);
                else Cleared(end);
                Check(s.Cage.Job.IsClosed);
            }
        }),
        // The check is made to say no. The process is in the job all the same: this
        // shows what follows from the answer, not a process that got out.
        Of("27","not-contained",()=>{
            using var s=new Stage();
            s.Calls.Inside=()=>false;
            s.Calls.Endable=()=>false; // so only its own handle can have ended it
            Check(s.Refused<InvalidOperationException>("--wait"));
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:Kernel.Forced} && s.Calls.Resumes==0);
        }),
        Of("28","no-such-program",()=>{
            using var s=new Stage();
            Check(s.Refused<System.ComponentModel.Win32Exception>("--wait",Path.Combine(AppContext.BaseDirectory,"absent.exe")));
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:null} && !s.Calls.Blocked);
            Check(s.Refused<InvalidOperationException>("--exit 0")); // used up
        }),
        Of("29","no-watch-no-start",()=>{
            // No look comes back, and later a job that is not seen empty.
            using var s=new Stage(prepare:x=>x.Calls.BeforeLook=x.Hang);
            Check(s.Refused<InvalidOperationException>("--wait") && s.Calls.Creates==0);
            s.Free();
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false});
            using var t=new Stage(prepare:x=>x.Calls.Count=_=>1);
            Check(t.Refused<InvalidOperationException>("--wait") && t.Calls.Creates==0);
            t.Calls.Count=x=>x;
            Check(t.End() is {Verdict:Verdict.Unclean,Ran:false});
            // And one of which every look fails.
            var calls=new Faulty();
            int faults=0;
            calls.BeforeLook=()=>{ Interlocked.Increment(ref faults); throw new InvalidOperationException(); };
            var cage=new Cage(calls,()=>Environment.TickCount64);
            Check(Refused<InvalidOperationException>(cage,"--wait") && calls.Creates==0);
            Check(Volatile.Read(ref faults)>0 && cage.Due!=0);
            calls.BeforeLook=()=>{ };
            Until(()=>cage.Ended.IsCompleted,15000);
            Check(cage.Ended.Result is {Verdict:Verdict.Unclean,Ran:false});
        }),
        Of("30","five-and-no-more",()=>{
            using var s=new Stage();
            string full=Fresh(),go=Fresh();
            using var ready=Program.Signal(full);
            using var signal=Program.Signal(go);
            s.Start("--many "+full+" "+go);
            var clock=Stopwatch.StartNew(); // one limit for all of it
            Check(ready.WaitOne(25000));
            Check(Kernel.Real.Active(s.Cage.Job)==5 && s.Cage.Due==0);
            signal.Set();
            var end=s.End(25000-(int)clock.ElapsedMilliseconds);
            // A start that failed with another number than that of a full cage: 10000
            // and that number stand in place of the line.
            Check(end.Code is not (>=10000 and <100000),(int)(end.Code ?? 0));
            Check(end is {Verdict:Verdict.Unclean,Code:3,Felled:true});
        }),
        Of("31","cage-in-a-cage",()=>{
            using var s=new Stage();
            s.Start("--nest");
            Cleared(s.End(25000));
        }),
        Of("32","owner-gone",()=>{
            // The owner of the inner cage is killed. Closing the job is all that
            // can end its child: the outer cage is not able to.
            using var s=new Stage();
            string ready=Fresh();
            using var lived=Program.Signal(ready);
            s.Calls.Endable=()=>false;
            s.Start("--owner "+ready);
            Check(s.End() is {Verdict:Verdict.Unclean,Code:uint.MaxValue} && lived.WaitOne(0));
        }),
        Of("33","frozen-supervisor",()=>{
            using var s=new Stage(still:true);
            string ready=Fresh(),go=Fresh();
            using var up=Program.Signal(ready);
            using var signal=Program.Signal(go);
            s.Start("--until "+ready+" "+go);
            Check(up.WaitOne(15000));
            Check(NtSuspendProcess(s.Cage.Process!)==0);
            s.Cage.Stop();
            signal.Set(); // told to go, and cannot
            s.Reach(8999);
            s.Quiet(300);
            Check(s.Alive && s.Calls.Ends==0);
            s.Now=9000;
            Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true});
        }),
        Of("34","frozen-owner",()=>{
            using var s=new Stage();
            string ready=Fresh(),go=Fresh();
            using var up=Program.Signal(ready);
            using var signal=Program.Signal(go);
            s.Start("--frozen "+ready+" "+go);
            Check(up.WaitOne(15000));
            Check(NtSuspendProcess(s.Cage.Process!)==0);
            signal.Set();
            Thread.Sleep(State.StopMs+State.ProofMs+500); // on the real clock, behind both limits
            Check(NtResumeProcess(s.Cage.Process!)==0);
            Cleared(s.End()); // it says so itself, by its code
        }),
        Of("35","busy-pool",()=>{
            ThreadPool.GetMinThreads(out int least,out int ports);
            ThreadPool.GetMaxThreads(out int most,out int morePorts);
            int room=Math.Max(least,Environment.ProcessorCount);
            var open=new ManualResetEventSlim(); // not disposed: the last of them still look at it
            int busy=0,queued=Math.Max(400,room+200);
            try {
                Check(ThreadPool.SetMaxThreads(room,morePorts));
                for (int i=0;i<queued;i++) ThreadPool.UnsafeQueueUserWorkItem(_=>{ Interlocked.Increment(ref busy); open.Wait(); },null);
                Until(()=>Volatile.Read(ref busy)==room,10000);
                using var s=new Stage(still:true);
                s.Start("--wait");
                s.Cage.Stop();
                s.Now=9000;
                Check(s.End().Verdict==Verdict.Unclean && Volatile.Read(ref busy)==room);
            } finally { open.Set(); ThreadPool.SetMaxThreads(most,morePorts); }
        }),
        Of("36","as-shipped",()=>{
            // The public entry alone: the real calls and the real clock.
            var cage=new Cage();
            Peer.Start(cage,"--exit 0");
            Until(()=>cage.Ended.IsCompleted,15000);
            Cleared(cage.Ended.Result);
            Check(!Kernel.Real.Blocked && cage.Stop() && !cage.Disputed);
        }),
        Of("37","watch-misses-the-proof-time",()=>{
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Cage.Stop();
            s.Reach(8999);
            Check(s.Calls.Ends==0);
            s.Now=11000; // no look and no decision between the two
            Check(s.End() is {Verdict:Verdict.Unproven,Felled:true} && s.Cage.Due==9000);
            s.Ended(1);
            s.Dies();
            Check(s.Calls.Holds(s.Cage) && Blocked(s.Calls));
        }),
        Of("38","stop-from-long-ago",()=>{
            using var s=new Stage(still:true,from:20000);
            s.Start("--wait");
            s.Cage.Stop(10000);
            Check(s.Cage.Due==18000 && s.End() is {Verdict:Verdict.Unproven,Felled:true});
            s.Ended(1);
            s.Dies();
            Check(s.Calls.Holds(s.Cage) && Blocked(s.Calls));
        }),
        Of("39","look-hangs-unasked",()=>{
            // Nobody calls Stop, and no look ever comes back.
            using var s=new Stage(still:true);
            s.Start("--wait");
            s.Calls.BeforeLook=s.Hang;
            s.Arrived();
            s.Now=1000+State.LookMs-1;
            s.Watched();
            Check(s.Cage.Due==0);
            s.Now=1000+State.LookMs+700; // found later, and counted from when it was due
            Until(()=>s.Cage.Due!=0,5000);
            Check(s.Cage.Due==1000+State.LookMs+State.StopMs);
            s.Now=s.Cage.Due;
            s.Dies();
            s.Now=s.Cage.Due+State.ProofMs;
            Check(s.End() is {Verdict:Verdict.Unproven,Felled:true,Fault:1460});
        }),
        Of("40","look-comes-back-late",()=>{
            using var s=new Stage(still:true);
            string go=Fresh();
            using var signal=Program.Signal(go);
            s.Start("--until "+go);
            s.Calls.BeforeLook=s.Hang;
            s.Arrived();
            s.Now=3500;
            s.Free(); // the look is entered by the eyes, overdue whoever comes first
            signal.Set();
            Check(s.End() is {Verdict:Verdict.Unclean,Code:0,Felled:false,Fault:1460} && s.Cage.Due==11000);
        }),
        Of("41","created-behind-the-limit",()=>{
            // Back at the limit exactly, and asked on before the watch can come.
            using var s=new Stage(still:true);
            s.Calls.Made=()=>{ s.Reach(1000+State.LaunchMs-1); s.Now=1000+State.LaunchMs; };
            Check(s.Refused<InvalidOperationException>("--wait"));
            Check(s.Cage.Due==1000+State.LaunchMs+State.StopMs);
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:Kernel.Forced} && s.Calls.Resumes==0);
            // One before it is in time.
            using var t=new Stage(still:true);
            t.Calls.Made=()=>t.Reach(1000+State.LaunchMs-1);
            t.Start("--exit 0");
            Cleared(t.End());
        }),
        Of("42","resumed-behind-the-limit",()=>{
            using var s=new Stage(still:true);
            s.Calls.BeforeResume=()=>{ s.Reach(1000+State.LaunchMs-1); s.Now=1000+State.LaunchMs; };
            Check(s.Refused<TimeoutException>("--wait"));
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:true,Code:Kernel.Forced,Felled:true} && s.Calls.Resumes==1);
            Check(s.Cage.Due==1000+State.LaunchMs+State.StopMs);
        }),
        Of("43","stop-around-the-permission",()=>{
            // Before it: nothing runs.
            using var s=new Stage(still:true);
            s.Calls.Inside=()=>s.Cage.Stop();
            Check(s.Refused<InvalidOperationException>("--wait") && s.Calls.Resumes==0);
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:false,Code:Kernel.Forced});
            // Behind it, with the call on its way: it runs, and is cleared up.
            using var t=new Stage(still:true);
            t.Calls.BeforeResume=()=>t.Cage.Stop();
            t.Start("--wait");
            Check(t.Calls.Resumes==1 && t.Cage.Due==9000);
            t.Reach(8999);
            Check(t.Alive && t.Calls.Ends==0);
            t.Now=9000;
            Check(t.End() is {Verdict:Verdict.Unclean,Ran:true,Code:Kernel.Forced,Felled:true});
        }),
        Of("44","stop-behind-the-verdict",()=>{
            using var s=new Stage(still:true,from:20000);
            s.Start("--exit 0");
            var end=s.End();
            Cleared(end);
            long due=s.Cage.Due;
            Check(s.Cage.Stop() && !s.Cage.Disputed); // the same good end, had it come before
            Check(s.Cage.Stop(12001) && !s.Cage.Disputed);
            Check(!s.Cage.Stop(12000) && s.Cage.Disputed);
            Check(s.Cage.Due==due && s.Cage.Ended.Result==end && !s.Cage.Stop());
            // Called while the watch holds the lock and has all it needs for the good
            // end: so it comes in behind it.
            using var u=new Stage(still:true,from:20000);
            using var calling=new ManualResetEvent(false);
            bool answer=true,asked=false,called=false;
            var behind=Beside(()=>{ calling.Set(); answer=u.Cage.Stop(1000); });
            u.OnWatch=()=>{
                if (asked || u.Cage?.State is not {Known:true,Out:true,Left:0,Launch:Launch.Resumed}) return;
                asked=true;
                behind.Start();
                called=calling.WaitOne(10000);
            };
            u.Start("--exit 0");
            Cleared(u.End());
            Check(asked && called);
            Back(behind);
            Check(!answer && u.Cage.Disputed && u.Cage.Due==28000);
            // Called by the eyes, which have the good end and have not entered it: so it
            // comes in before. Shown to them only when the start is back.
            using var v=new Stage(still:true,from:20000);
            using var said=new ManualResetEvent(false);
            bool up=false,gone=false,before=false;
            v.Calls.Gone=x=>gone=x && Volatile.Read(ref up);
            v.Calls.Count=left=>{ if (gone && left==0) { before=v.Cage.Stop(1000); said.Set(); } return left; };
            v.Start("--exit 0");
            Volatile.Write(ref up,true);
            // The watch can be done before the call is back with the eyes.
            Check(v.End().Verdict==Verdict.Unproven && said.WaitOne(10000));
            Check(before && !v.Cage.Disputed && v.Cage.Due==9000);
            // And as it comes. Never a good end with an earlier deadline.
            for (int i=0;i<10;i++) {
                using var t=new Stage(still:true,from:20000);
                using var inside=new ManualResetEvent(false);
                bool counted=false,reached=false,hit=false,closed=false;
                TimeoutException? late=null;
                t.OnWatch=()=>{ if (t.Cage?.Process!=null && Kernel.Real.Active(t.Cage.Job)==0) { Volatile.Write(ref hit,true); inside.Set(); } };
                var stop=Beside(()=>{ reached=inside.WaitOne(20000); if (reached) counted=t.Cage.Stop(1000); });
                stop.Start();
                Ending last;
                try {
                    // The stop can end it before the call that let it run is back. That is
                    // the one way for this start to fail: too late, the end being final and
                    // the time for the start not over. Whatever else it throws goes on up.
                    try { t.Start("--exit 0"); }
                    catch (TimeoutException error) when (Is<TimeoutException>(error)) {
                        late=error;
                        closed=t.Cage.State.Closed && !t.Cage.State.Expired;
                    }
                    last=t.End();
                    Check(Volatile.Read(ref hit)); // by the watch, and not only below
                } finally { inside.Set(); }
                Back(stop);
                bool good=last.Verdict==Verdict.Cleared;
                Check(late==null || (closed && counted && !good));
                Check(good || (last is {Verdict:Verdict.Unproven,Ran:true} && t.Cage.Due==9000));
                Check(reached && t.Calls.Resumes==1 && good==!counted && good==t.Cage.Disputed && (t.Cage.Due==9000)==!good);
            }
        }),
        Of("45","made-before-the-block",()=>{
            using var s=new Stage(still:true);
            var second=new Cage(s.Calls,()=>1000);
            var third=new Cage(s.Calls,()=>1000);
            var fourth=new Cage(s.Calls,()=>1000);
            s.Start("--wait");
            using var there=new ManualResetEvent(false);
            using var member=new ManualResetEvent(false);
            using var on=new ManualResetEvent(false);
            int freed=0;
            Exception? atThird=null,atFourth=null;
            // The fourth is a member already, and only the permission is missing.
            s.Calls.Inside=()=>{ member.Set(); if (on.WaitOne(20000)) Interlocked.Increment(ref freed); return true; };
            var last=Beside(()=>atFourth=Outcome(fourth,"--wait"));
            var late=Beside(()=>atThird=Outcome(third,"--wait"));
            try {
                last.Start();
                Check(member.WaitOne(15000));
                // The third is created, and past its first check.
                s.Calls.Made=()=>{ there.Set(); if (on.WaitOne(20000)) Interlocked.Increment(ref freed); };
                late.Start();
                Check(there.WaitOne(15000));
                s.Cage.Stop();
                s.Now=11000;
                Check(s.End().Verdict==Verdict.Unproven);
            } finally { on.Set(); }
            Back(late);
            Back(last);
            Check(Is<InvalidOperationException>(atThird) && Is<InvalidOperationException>(atFourth) && freed==2);
            Check(Refused<InvalidOperationException>(second,"--wait"));
            Check(s.Calls.Creates==3 && s.Calls.Resumes==1);
            // One limit for all of them together, and then each by itself.
            Until(()=>second.Ended.IsCompleted && third.Ended.IsCompleted && fourth.Ended.IsCompleted,15000);
            foreach (var cage in new[]{second,third,fourth}) Check(cage.Ended.Result is {Verdict:Verdict.Unclean,Ran:false});
        }),
        Of("46","watch-breaks",()=>{
            using var s=new Stage();
            s.Start("--wait");
            s.OnWatch=()=>throw new InvalidOperationException();
            Check(s.End() is {Verdict:Verdict.Unproven,Felled:true});
            s.Ended(1);
            s.Dies();
            Check(s.Calls.Holds(s.Cage) && Blocked(s.Calls));
        }),
        Of("47","no-thread",()=>{
            foreach (string name in new[]{Cage.Eyes,Cage.Fist,Cage.Guard}) {
                var calls=new Faulty {Missing=name};
                bool refused=false;
                try { _=new Cage(calls,()=>Environment.TickCount64); } catch (OutOfMemoryException) { refused=true; }
                Check(refused && calls.Last!.IsClosed && !calls.Blocked);
            }
        }),
        Of("48","waiting-for-the-lock",()=>{
            // Called at 1000, and let in at 1200: it counts from 1000.
            using var s=new Stage(still:true);
            using var inside=new ManualResetEvent(false);
            using var on=new ManualResetEvent(false);
            bool told=false,stuck=false;
            s.Calls.Gone=x=>x && Volatile.Read(ref told);
            s.Start("--exit 0");
            s.Dies();
            s.Caller="Case stop";
            var stop=Beside(()=>s.Cage.Stop(),s.Caller);
            try {
                s.OnWatch=()=>{ inside.Set(); if (!on.WaitOne(20000)) Volatile.Write(ref stuck,true); }; // the watch has the lock
                Check(inside.WaitOne(10000));
                stop.Start();
                Check(s.Taken.WaitOne(10000) && !stop.Join(50));
                s.Now=1200;
            } finally { on.Set(); }
            Back(stop);
            Check(s.Cage.Due==9000 && !Volatile.Read(ref stuck));
            s.Reach(8999);
            // The good end is seen at 9100: too late, and in time for 1200.
            s.Now=9100;
            Volatile.Write(ref told,true);
            Check(s.End() is {Verdict:Verdict.Unclean,Code:0} && s.Cage.Due==9000);
            // The same for an exit that the eyes have read and cannot enter yet.
            using var t=new Stage(still:true);
            using var within=new ManualResetEvent(false);
            using var off=new ManualResetEvent(false);
            bool once=false,there=false,held=false;
            t.Calls.Gone=x=>{
                if (x && !once) {
                    once=true;
                    t.OnWatch=()=>{ within.Set(); if (!off.WaitOne(20000)) Volatile.Write(ref held,true); };
                    there=within.WaitOne(10000);
                    t.Caller=Cage.Eyes;
                }
                return x;
            };
            Task<Exception?> start;
            try {
                start=t.Aside("--exit 0"); // it can need the lock too
                Check(t.Taken.WaitOne(15000) && there);
                t.Now=1200;
            } finally { off.Set(); }
            Cleared(t.End());
            Until(()=>start.IsCompleted,10000);
            Check(start.Result==null && t.Cage.Due==9000 && !Volatile.Read(ref held));
        }),
        Of("49","resumed-behind-the-verdict",()=>{
            // It runs, and the call comes back when the end is final already. Once by
            // a stop from long ago, once by a watch that broke. No limit of the start
            // has run out.
            for (int i=0;i<2;i++) {
                using var s=new Stage(still:true,from:20000);
                s.Calls.AfterResume=s.Hang;
                var start=s.Aside("--wait");
                s.Arrived();
                if (i==0) s.Cage.Stop(10000);
                else s.OnWatch=()=>throw new InvalidOperationException();
                var end=s.End();
                Check(end is {Verdict:Verdict.Unproven,Ran:true,Felled:true} && !start.IsCompleted);
                s.Ended(1);
                s.Dies();
                long due=s.Cage.Due;
                s.OnWatch=()=>{ };
                s.Free();
                Until(()=>start.IsCompleted,10000);
                Check(Is<TimeoutException>(start.Result) && s.Calls.Resumes==1);
                s.Ended(2); // cleared up once more, whatever the first order did
                Check(s.Cage.Ended.Result==end && s.Cage.Due==due && s.Calls.Holds(s.Cage));
            }
        }),
        Of("50","failed-later-in-the-look",()=>{
            // It lives at 1000, and the count fails at 2500: that is when it failed.
            using var s=new Stage(still:true);
            s.Start("--wait");
            int failures=0;
            s.Calls.BeforeLook=()=>{
                if (Interlocked.Increment(ref failures)!=1) return;
                s.Now=2500;
                throw new System.ComponentModel.Win32Exception(5);
            };
            Until(()=>s.Cage.Due!=0,5000);
            Check(s.Cage.Due==10500);
            s.Reach(10499);
            Check(s.Alive && s.Calls.Ends==0);
            s.Now=10500;
            Check(s.End() is {Verdict:Verdict.Unclean,Ran:true,Code:Kernel.Forced,Felled:true,Fault:5} && s.Cage.Due==10500);
            // It is seen to have gone at 1000, and the same count fails: from 1000.
            using var t=new Stage(still:true);
            string go=Fresh();
            using var signal=Program.Signal(go);
            t.Start("--until "+go);
            bool gone=false,failed=false;
            t.Calls.Gone=x=>gone=x;
            t.Calls.BeforeLook=()=>{
                if (!gone || failed) return;
                failed=true;
                t.Now=2500;
                throw new System.ComponentModel.Win32Exception(5);
            };
            signal.Set();
            Check(t.End() is {Verdict:Verdict.Unclean,Ran:true,Code:0,Felled:false,Fault:5} && t.Cage.Due==9000);
        })
    ];
    static (string,string,Action) Of(string id,string name,Action body) => (id,name,body);

    // Every combination of what can be known, at every edge of time.
    static void Rules() {
        const long due=50000;
        int cleared=0,total=0;
        foreach (bool known in new[]{false,true}) foreach (bool gone in new[]{false,true}) foreach (uint code in new uint[]{0,7})
        foreach (uint left in new uint[]{0,1}) foreach (bool doubt in new[]{false,true}) foreach (bool felled in new[]{false,true})
        foreach (bool lingers in new[]{false,true}) foreach (var launch in Enum.GetValues<Launch>())
        foreach (long now in new[]{due-1,due,due+State.ProofMs-1,due+State.ProofMs}) {
            var state=new State {Known=known,Out=gone,Code=code,Left=left,Doubt=doubt,Felled=felled,Lingers=lingers,Launch=launch,Called=1,Due=due};
            var step=state.Decide(now);
            bool force=state.Fells(now);
            total++;
            bool over=known && left==0 && (gone || launch==Launch.Nothing);
            Check((step==Step.Unproven)==(now>=due+State.ProofMs));
            bool good=over && gone && code==0 && !doubt && !felled && launch==Launch.Resumed && now<due;
            Check((step==Step.Cleared)==good);
            if (good) cleared++;
            if (step is Step.Cleared or Step.Unclean) Check(over);
            // By force whenever it is not known to be gone at the deadline or
            // behind it, whatever is said about the end.
            Check(force==(!over && (now>=due || launch==Launch.Aborted || lingers)));
            if (step==Step.Wait) Check(now<due || force);
            state.Due=0;
            Check(state.Decide(now)==Step.Wait && !state.Fells(now));
        }
        Check(total==2560 && cleared==2);
        // What is left behind has less than LingerMs, to the millisecond.
        var last=new State {Known=true,Left=1,Round=1000,Called=500,Launch=Launch.Resumed};
        last.See(1000,1000,true,0,1);
        last.Look(1000+State.LingerMs-1);
        last.See(1249,1249,true,0,1);
        Check(!last.Lingers && !last.Fells(1249));
        last.Look(1000+State.LingerMs);
        last.See(1250,1250,true,0,1);
        Check(last.Lingers && last.Fells(1250));
        Orders();
        Reads();
        Check(State.StopMs==8000 && State.ProofMs==2000 && State.LaunchMs==10000 && State.LookMs==2000 && State.LingerMs==250 && Cage.Most==5);
    }
    // One look and one decision at this time. True when the end is final.
    static bool Turn(State state,long now,bool gone=false,uint code=0,uint left=1) {
        state.Look(now);
        state.See(now,now,gone,code,left);
        return state.Judge(now);
    }
    // Let run at 1000, with nothing wrong.
    static State Running() {
        var state=new State {Round=1000};
        Check(!Turn(state,1000,left:0));
        Check(state.Enter(1000,1000,false) && state.Allowed(1000,false) && state.Release(1000,false) && state.Arrive(1000));
        return state;
    }
    // Stopped at 1000 and looked at every 100, so that no look is overdue. The first
    // order comes at 9000 and is taken up.
    static State Ordered() {
        var state=Running();
        Check(state.Stop(1000,1000));
        for (long now=1100;now<9000;now+=100) Check(!Turn(state,now) && !state.Wanted && !state.Felled && state.Due==9000);
        Check(!Turn(state,8999) && !state.Wanted && !state.Felled);
        Check(!Turn(state,9000) && state.Wanted && state.Felled && !state.Doubt && state.Fault==0);
        Check(state.Take() && !state.Take());
        return state;
    }
    // An order that was refused is given again when AgainMs have gone, and whatever
    // moments the watch gets to see. Without a thread, a wait or a clock.
    static void Orders() {
        // To the millisecond, and the second one works.
        var state=Ordered();
        state.Return(5);
        foreach (long now in new long[]{9100,9200,9249}) Check(!Turn(state,now) && !state.Wanted && !state.Busy);
        Check(!Turn(state,9250) && state.Wanted && state.Take());
        state.Return(0);
        Check(Turn(state,9300,true,Kernel.Forced,0) && !state.Wanted && state.ClosedAt==9300);
        Check(state is {Result:Step.Unclean,Felled:true,Doubt:false,Fault:5,Due:9000});
        // 9250 is never seen, and no order works. The last one comes with the verdict.
        state=Ordered();
        state.Return(5);
        var given=new List<long>();
        for (long now=9100;now<=11000;now+=100) {
            Check(Turn(state,now)==(now==11000));
            if (!state.Take()) continue;
            given.Add(now);
            state.Return(5);
        }
        Check(given.SequenceEqual(new long[]{9300,9600,9900,10200,10500,10800,11000}));
        Check(state is {Result:Step.Unproven,ClosedAt:11000,Felled:true,Doubt:false,Fault:5,Due:9000});
        Check(Turn(state,11100) && !state.Wanted);
        // One that does not come back is the only one.
        state=Ordered();
        for (long now=9100;now<=11000;now+=100) Check(Turn(state,now)==(now==11000) && !state.Wanted && state.Busy);
        Check(state is {Result:Step.Unproven,ClosedAt:11000});
    }
    // Looks that follow each other in time begin nothing, however long it goes on.
    static void Reads() {
        var state=Running();
        for (long now=1100;now<=21000;now+=100) Check(!Turn(state,now) && state is {Due:0,Doubt:false,Felled:false,Wanted:false,Fault:0,Expired:false});
        Check(state.Stop(21000,21000));
        for (long now=21100;now<29000;now+=100) Check(!Turn(state,now) && state is {Due:29000,Doubt:false,Felled:false,Wanted:false,Fault:0});
        Check(Turn(state,28999,true,0,0) && state is {Result:Step.Cleared,ClosedAt:28999,Doubt:false,Felled:false,Wanted:false,Fault:0});
        // One short of LookMs is in time, and LookMs is not.
        state=Running();
        Check(!Turn(state,1000+State.LookMs-1) && state is {Due:0,Doubt:false,Fault:0});
        Check(!Turn(state,2999+State.LookMs) && state is {Due:4999+State.StopMs,Doubt:true,Fault:1460});
    }
    static void Bounds() {
        using var s=new Stage();
        var limits=Kernel.Read(s.Cage.Job);
        // Ends with its last handle, five at most, and no way out.
        Check(limits.Flags==(0x2000|8) && limits.Active==5);
        Check(GetHandleInformation(s.Cage.Job,out uint flags) && (flags&1)==0);
        s.Cage.Stop();
        Check(s.End() is {Verdict:Verdict.Unclean,Ran:false});
    }

    internal static int Run() {
        int failed=0;
        foreach (var (id,name,body) in all) {
            var clock=Stopwatch.StartNew();
            string result="OK";
            try { body(); }
            catch (Missed miss) { result="FAIL line="+miss.Line; }
            catch (Exception error) { result="FAIL type="+error.GetType().Name+" hr="+error.HResult.ToString("X8"); }
            if (result!="OK") failed++;
            Console.WriteLine($"CASE {id} {name} {result} ms={clock.ElapsedMilliseconds}");
        }
        Console.WriteLine(failed==0 ? $"PASS {all.Length} cage cases" : $"FAILED {failed} of {all.Length} cage cases");
        return failed==0 ? 0 : 1;
    }
}
