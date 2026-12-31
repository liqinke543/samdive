using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

sealed partial class ContainedProcess {
    internal NamedPipeServerStream? Link;
    internal bool Member => outer && !job.IsClosed && !Exited && process!=null &&
        IsProcessInJob(process,job,out var inside) && inside;
    // The process behind the handle held here, for whoever watches its window.
    internal Process SampleOwner() {
        Require(!Exited && Supervisor.Covers(process!));
        var view=Process.GetProcessById(checked((int)Id));
        try {
            Require(GetProcessId(view.SafeHandle)==Id && !Exited && Supervisor.Covers(view.SafeHandle));
            return view;
        } catch { view.Dispose(); throw; }
    }
    internal int Renewals;
    internal long EmptyToken => outer && process==null ? job.DangerousGetHandle().ToInt64() : throw new InvalidOperationException();
    internal long JobToken => Member ? job.DangerousGetHandle().ToInt64() : throw new InvalidOperationException();
    [DllImport("kernel32.dll")] static extern bool DuplicateHandle(SafeProcessHandle from,nint handle,
        SafeProcessHandle to,out SafeFileHandle copy,uint access,bool inherit,uint options);
    internal enum JobCheck { Covered, Parent, Handle, Limits, Outside, Child }
    internal static bool VerifyJob(Process parent,long token,SafeProcessHandle? child=null) =>
        InspectJob(parent,token,child)==JobCheck.Covered;
    internal static JobCheck InspectJob(Process parent,long token,SafeProcessHandle? child=null) {
        using var self=Process.GetCurrentProcess();
        if (!Round.TrueParent(parent)) return JobCheck.Parent;
        if (!DuplicateHandle(parent.SafeHandle,(nint)token,self.SafeHandle,
                out var query,4,false,0)) return JobCheck.Handle; // JOB_OBJECT_QUERY only
        using (query) {
            uint size=(uint)Marshal.SizeOf<Limits>();
            if (!QueryInformationJobObject(query,9,out var limits,size,out var used) || used!=size) return JobCheck.Handle;
            if (limits.Flags!=(KillOnClose|ActiveLimit) || limits.Active!=4) return JobCheck.Limits;
            if (!IsProcessInJob(self.SafeHandle,query,out var member)) return JobCheck.Handle;
            if (!member) return JobCheck.Outside;
            return child==null || (IsProcessInJob(child,query,out var covered) && covered) ? JobCheck.Covered : JobCheck.Child;
        }
    }
}

static partial class Supervisor {
    const int LeaseMs=2200;
    static long now=>Environment.TickCount64;
    static long pulse,validUntil,jobToken;
    static int invalid,started,renewals;
    static readonly Attention attention=new(()=>Environment.TickCount64);
    static readonly TaskCompletionSource halted=new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Process? owner;
    static readonly TaskCompletionSource<bool> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Task<int>? service;
    public static void Pulse() {
        long tick=now;
        long prior=Interlocked.Exchange(ref pulse,tick);
        if (prior!=0 && tick-prior>=LeaseMs) Invalidate();
    }
    public static bool Covers(SafeProcessHandle child) {
        try {
            if (Leased && owner!=null && ContainedProcess.VerifyJob(owner,jobToken,child) && Leased) return true;
        } catch { }
        Invalidate();
        return false;
    }
    public static void Invalidate()=>Interlocked.Exchange(ref invalid,1);
    // New work is granted only while bound, and never again after a full stop.
    public static bool Bound => !attention.Stopped && Leased;
    // Reading the screen and acting need more: no recent input by the user.
    // Checks before each action attach here (see Halt.cs).
    public static bool Ready => Bound && attention.Free;
    public static bool Stopping => attention.Stopped;
    // The user touched the mouse or keyboard. The run goes on being supervised.
    public static void Interrupt() => attention.Touch();
    // Full stop, by the user in the panel. Final. Nothing new starts here from
    // now on, and the supervisor is told, which ends this process and all it
    // started. Nothing here tidies up first.
    public static void Halt() {
        if (attention.Stop()) halted.TrySetResult();
    }
    // The only way in which a process created in here comes to run its first
    // instruction, unless a door decides it (see Door.Release). Under the lock of
    // the stop, so either the stop is first and the thread never runs, or the
    // thread is first and ends with the job. "leased": it belongs to a host.
    internal static bool Release(bool leased,Func<bool> thaw) => attention.Release(()=>(!leased || Leased) && thaw());
    static bool Leased {
        get {
            try {
                return Volatile.Read(ref invalid)==0 &&
                    now<Interlocked.Read(ref validUntil) && now-Interlocked.Read(ref pulse)<LeaseMs &&
                    owner is { HasExited:false };
            } catch { return false; }
        }
    }
    static bool Accept(string role,string grant,long until,ref int consumed) =>
        role=="--panel-host" && grant==role && now<until && Interlocked.CompareExchange(ref consumed,1,0)==0;
    public static async Task<bool> Admit(string role,string key,long until) {
        if (!Guid.TryParseExact(key,"N",out _) || until<=now || until-now>30000 ||
            Interlocked.CompareExchange(ref started,1,0)!=0) return false;
        service=RunClient(role,key,until);
        try { return await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1,until-now))); }
        catch { Invalidate(); return false; }
    }
    static async Task<int> RunClient(string role,string key,long until) {
        try {
            return await Round.Peer(key,until,async (channel,parent)=>{
                string grant=await channel.Receive();
                int consumed=0;
                long token=long.Parse(await channel.Receive());
                if (!Accept(role,grant,until,ref consumed)) {
                    await channel.Send("wrong-role");
                    throw new InvalidDataException();
                }
                var verdict=ContainedProcess.InspectJob(parent,token);
                if (verdict!=ContainedProcess.JobCheck.Covered) {
                    if (verdict==ContainedProcess.JobCheck.Outside) await channel.Send("wrong-job");
                    if (verdict==ContainedProcess.JobCheck.Limits) await channel.Send("wrong-limits");
                    throw new InvalidDataException();
                }
                owner=parent;
                jobToken=token;
                Pulse();
                await channel.Send("bound");
                long sequence=0;
                while (true) {
                    using var timeout=new CancellationTokenSource(LeaseMs);
                    var link=channel.Renew(now+LeaseMs,timeout.Token);
                    var hearing=link.Receive();
                    // Said once, by the one place that writes to this pipe. What
                    // is still being heard then no longer matters.
                    if (await Task.WhenAny(hearing,halted.Task)==halted.Task) {
                        await link.Send("stop/"+key);
                        await Task.Delay(LeaseMs);
                        throw new InvalidDataException();
                    }
                    string challenge=await hearing;
                    Check(sequence==0 || now<Interlocked.Read(ref validUntil));
                    string head=key+"/"+(++sequence)+"/";
                    Check(!parent.HasExited && Volatile.Read(ref invalid)==0);
                    string rest=challenge.StartsWith(head,StringComparison.Ordinal) ? challenge[head.Length..] : "";
                    if (!Guid.TryParseExact(rest,"N",out _)) {
                        Invalidate();
                        await link.Send("invalid-challenge");
                        throw new InvalidDataException();
                    }
                    Check(now-Interlocked.Read(ref pulse)<LeaseMs);
                    long issued=now;
                    await link.Send("alive/"+challenge);
                    Check((sequence==1 || now<Interlocked.Read(ref validUntil)) && now-issued<LeaseMs);
                    Interlocked.Exchange(ref validUntil,issued+LeaseMs);
                    Interlocked.Increment(ref renewals);
                    ready.TrySetResult(true);
                }
            });
        } finally { Invalidate(); ready.TrySetResult(false); }
    }
    // After a full stop: be there until the supervisor has ended this process.
    // Coming back from here means that it did not, and is never a clean end.
    public static async Task<int> Await() {
        if (service!=null) await Task.WhenAny(service,Task.Delay(2*LeaseMs));
        return Unknown;
    }
    internal static bool Honorable(string mode) => mode is "--tree-stall" or "--tree-clean" or "--tree-zero" or
        "--tree-timeout" or "--tree-bad" or "--tree-other" or "--tree-halt" or "--tree-tether" or "--tree-corrupt" or
        "--tree-drop" or "--tree-interrupt" or "--tree-selfstop";
    // An honest headless host: the shipped Admit, Pulse and Halt, no window.
    internal static async Task<int> LeaseFixture(string role,string key,long until) {
        if (!await Admit("--panel-host",key,until)) return Unknown;
        if (role=="--tree-bad") return 7;
        Check(!await Admit("--panel-host",key,until));
        if (role=="--tree-zero") Environment.Exit(0);
        if (role=="--tree-stall") { Thread.Sleep(25000); return Unknown; }
        if (role is "--tree-drop" or "--tree-corrupt") {
            // Stays bound for as long as the other side keeps the lease alive,
            // and attests that exactly five renewals came first.
            long stop=now+8000;
            while (Bound && now<stop) { Pulse(); await Task.Delay(60); }
            Check(!Bound && renewals==5);
            return Unknown;
        }
        if (role=="--tree-tether") {
            // The same, for any number of renewals. The other side counts them.
            long stop=now+8000;
            while (Bound && now<stop) { Pulse(); await Task.Delay(60); }
            return Bound ? 7 : Unknown;
        }
        if (role=="--tree-interrupt") {
            // Input while running: nothing new may start, but the run stays bound,
            // and after the quiet period the same run may go on.
            Check(Ready);
            Interrupt();
            long touched=now;
            while (now<touched+Attention.QuietMs-200) {
                Check(Bound && !Ready && !Stopping);
                Pulse();
                await Task.Delay(50);
            }
            while (!Ready && now<touched+Attention.QuietMs+1000) { Pulse(); await Task.Delay(50); }
            if (!Ready || !Bound || Stopping) return 7;
            Halt();
            return await Await();
        }
        if (role=="--tree-selfstop") {
            // A full stop in the panel, with input before and after it.
            Interrupt();
            Halt();
            Interrupt();
            Check(Stopping && !Bound && !Ready);
            return await Await();
        }
        if (role=="--tree-clean") {
            long stop=now+5000;
            while (Volatile.Read(ref renewals)<11 && now<stop) { Check(Bound); Pulse(); await Task.Delay(50); }
            Check(renewals>=11 && Bound);
            Halt();
            return await Await();
        }
        if (role=="--tree-halt") {
            // Never stops by itself, and answers for as long as it is there.
            while (Leased) { Pulse(); await Task.Delay(50); }
            return Unknown;
        }
        Thread.Sleep(25000);
        return Unknown;
    }
}
