using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// One non-inheritable job and process handle per invocation. No launch fallback.
// Nothing is inherited, except by a supervisor, which gets exactly one handle:
// that of the process creating it (see Supervisor.Patron).
sealed partial class ContainedProcess : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        public long ProcessTime,JobTime;
        public uint Flags;
        public nuint Min,Max;
        public uint Active;
        public nuint Affinity;
        public uint Priority,Category;
        public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Accounting {
        public long User,Kernel,PeriodUser,PeriodKernel;
        public uint Faults,Total,Active,Terminated;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StartupEx {
        public uint Size;
        public nint Reserved,Desktop,Title;
        public uint X,Y,Width,Height,Cols,Rows,Fill,Flags;
        public ushort Show,ReservedSize;
        public nint ReservedBytes,Input,Output,Error,Attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Created { public nint Process,Thread; public uint Pid,Tid; }
    const string Kernel="kernel32.dll";
    [DllImport(Kernel)] static extern SafeFileHandle CreateJobObjectW(nint attributes,nint name);
    [DllImport(Kernel)] static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
    [DllImport(Kernel)] static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Limits limits,uint size,out uint used);
    [DllImport(Kernel,EntryPoint="QueryInformationJobObject")] static extern bool QueryCounts(SafeFileHandle job,int kind,out Accounting counts,uint size,out uint used);
    [DllImport(Kernel)] static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool inside);
    [DllImport(Kernel)] static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
    [DllImport(Kernel)] static extern bool UpdateProcThreadAttribute(nint list,uint flags,nuint attribute,nint value,nuint size,nint old,nint returned);
    [DllImport(Kernel)] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);
    [DllImport(Kernel)] static extern uint SuspendThread(SafeFileHandle thread);
    [DllImport(Kernel)] static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport(Kernel)] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint id);
    [DllImport(Kernel)] static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exited,out long kernel,out long user);
    [DllImport(Kernel)] internal static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport(Kernel)] static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport(Kernel)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport(Kernel)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Kernel)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    const uint KillOnClose=0x2000, ActiveLimit=8, Suspended=4, Extended=0x80000, DetachedProcess=0x00000008;
    const uint JobList=0x0002000D, HandleList=0x00020002;
    readonly SafeFileHandle job;
    readonly long end;
    readonly bool witnessEnabled;
    int aborts;
    internal interface IExitEvidence {
        Task<bool> Completion {get;}
        int Attempts {get;}
        bool Accepted {get;}
        bool RetainedExit {get;}
    }
    internal static bool Outstanding => ExitWatch.Outstanding;
    public IExitEvidence? Supervision {get;private set;}
    bool deferFirst,denyAll;
    public bool DirectAttempt {get;private set;}
    public bool DirectConfirmed {get;private set;}
    public AbortEvidence? Trigger {get;private set;}
    readonly object arbitration=new();
    public int Aborts => Volatile.Read(ref aborts);
    public uint? ExitCode {get;private set;}
    public int ResumeCalls {get;private set;}
    public bool SuspendedProof {get;private set;}
    public const uint Forced=91, Crash=73;
    public bool Witnessed {get;private set;}
    SafeProcessHandle? process;
    public uint Id { get; private set; }
    public bool Cleared { get; private set; }
    public bool Exited => process!=null && WaitForSingleObject(process,0)==0;
    static void Require(bool ok) { if (!ok) throw new Rejected(Failure.Unproven); }
    public ContainedProcess(long end,bool parentFixture=false,bool outer=false) {
        this.outer=outer;
        witnessEnabled=parentFixture;
        this.end=end;
        Require(IntPtr.Size==8 && Marshal.SizeOf<Limits>()==144 && Marshal.SizeOf<StartupEx>()==112);
        job=CreateJobObjectW(0,0);
        try {
            Limits limits=new(){Flags=KillOnClose|ActiveLimit,Active=outer ? 4u : parentFixture ? 2u : 1u};
            uint size=(uint)Marshal.SizeOf<Limits>();
            Require(!job.IsInvalid && SetInformationJobObject(job,9,ref limits,size));
            Require(QueryInformationJobObject(job,9,out var actual,size,out var used) &&
                    used==size && actual.Flags==limits.Flags && actual.Active==limits.Active);
        } catch { job.Dispose(); throw; }
    }
    public void Start(string mode,string pipe,long cutoff,Action check,bool failStart=false,bool failMembership=false,Action<uint>? onSuspended=null,MembershipProbe probe=MembershipProbe.None,Func<Func<bool>,bool>? release=null,Func<Func<bool>,bool>? create=null) {
        bool isSample=mode is "--orders" or "--draft" or "--tree-unit";
        Require(outer || Heir==null);
        // Of the processes inside a host only the test unit may wrap the release.
        Require(release==null || outer || mode=="--tree-unit");
        Require(create==null || outer);
        bool leased=isSample || mode=="--observe";
        Require(!ExitWatch.Outstanding && process==null && !job.IsClosed && Guid.TryParseExact(pipe,"N",out _) &&
                (outer ? mode is "--panel-host" or "--tree-host" or "--tree-guardian" or "--tree-server" or "--tree-client" || Supervisor.Honorable(mode) || Supervisor.Scripted(mode) || Supervisor.Raced(mode) : isSample || mode is "--observe" or "--fixture-peer" or "--fixture-parent"));
        Require(mode=="--fixture-peer" || (!failStart && !failMembership && onSuspended==null && probe==MembershipProbe.None));
        string exe=Path.Combine(AppContext.BaseDirectory,"CrossApp.exe");
        Require(string.Equals(exe,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase));
        if (failStart && mode=="--fixture-peer") exe+="|invalid";
        var command=isSample ? new StringBuilder($"\"{exe}\" {mode}") : new StringBuilder($"\"{exe}\" {mode} {pipe} {cutoff}");
        nuint bytes=0;
        int slots=Heir==null ? 1 : 2;
        InitializeProcThreadAttributeList(0,slots,0,ref bytes);
        Require(bytes>0 && bytes<=65536);
        // No inherited environment, profiler settings, application hooks or PATH.
        // WPF looks for its fonts under "windir" and fails without it.
        string block=Surroundings(Heir);
        nint attributes=Marshal.AllocHGlobal((int)bytes);
        nint slot=Marshal.AllocHGlobal(IntPtr.Size);
        nint left=Marshal.AllocHGlobal(IntPtr.Size);
        nint environment=Marshal.StringToHGlobalUni(block);
        bool initialized=false;
        try {
            initialized=InitializeProcThreadAttributeList(attributes,slots,0,ref bytes);
            Require(initialized);
            Marshal.WriteIntPtr(slot,job.DangerousGetHandle());
            Require(UpdateProcThreadAttribute(attributes,0,JobList,slot,(nuint)IntPtr.Size,0,0));
            if (Heir!=null) {
                Marshal.WriteIntPtr(left,Heir.Value);
                Require(UpdateProcThreadAttribute(attributes,0,HandleList,left,(nuint)IntPtr.Size,0,0));
            }
            StartupEx startup=new(){Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attributes};
            check();
            // No console for anybody, the observer and the samples included: a
            // console brings a host process of its own into the job, which is
            // counted and limited there. They all speak through named pipes.
            Created created=default;
            // What Windows said to a creation that failed, read at once.
            int native=-1;
            // Made before the call, so that nothing has to be made behind it: the
            // two handles of a created process are owned at once, before anything
            // else happens, and by what ends and waits for this process ever after.
            var host=new SafeProcessHandle();
            using var thread=new SafeFileHandle();
            bool Make() {
                var before=Stamp();
                bool done=CreateProcessW(exe,command,0,0,Heir!=null,Suspended|Extended|DetachedProcess|0x400,environment,
                                         AppContext.BaseDirectory,ref startup,out created);
                if (done) {
                    Marshal.InitHandle(host,created.Process);
                    process=host;
                    Marshal.InitHandle(thread,created.Thread);
                } else native=Marshal.GetLastWin32Error();
                // Only now the record, which may fail and changes nothing above.
                Wrote(before,done,done ? 0 : native,false);
                return done;
            }
            // Judged once, behind the call, from what was written down around it.
            if (!(create==null ? Make() : create(Make))) {
                int error=native;
                if (Made is {} known && !known.Done) error=known.Error;
                if (process==null) host.Dispose();
                throw new LaunchFailure(error,Crossed);
            }
            // A wrapper that says "created" and created nothing.
            if (process==null) {
                host.Dispose();
                throw new Rejected(Failure.Unproven);
            }
            Id=created.Pid;
            bool member;
            try { member=IsProcessInJob(process,job,out var inside) && inside && Active()==1; }
            catch (Rejected) { member=false; }
            if (probe!=MembershipProbe.None && member) {
                Require(!failMembership);
                denyAll=probe==MembershipProbe.DeniedTermination;
                deferFirst=denyAll || probe==MembershipProbe.DelayedTermination;
                member=false; // Simulate negative membership without escaping the real job.
            }
            // Ended by a stop before it could be looked at. The count of the job
            // says the rest (see Drain).
            if (!member && Felled) throw new Rejected(Failure.Unproven);
            if (!member || failMembership) {
                if (mode=="--observe") Supervisor.Invalidate();
                if (member && failMembership) {
                    // Probe the previous kernel suspend count. Never resume this thread.
                    SuspendedProof=SuspendThread(thread)==1 && !Exited;
                    throw new MembershipFailure();
                }
                // If membership itself is unproven, closing the job alone may
                // not terminate this still-suspended process. Use its owned handle.
                DirectAttempt=true;
                if (probe!=MembershipProbe.None) SuspendedProof=SuspendThread(thread)==1 && !Exited;
                // Only the creation handle proves the identity and exit of a nonmember.
                // Only the contained fixture can defer the initial call.
                bool terminated=!deferFirst && TerminateProcess(process,Forced);
                long remaining=end-Environment.TickCount64;
                bool signaled=terminated && remaining>0 && WaitForSingleObject(process,(uint)remaining)==0 && probe!=MembershipProbe.RejectWait;
                bool exitVerified=signaled && GetExitCodeProcess(process,out var actualCode) && actualCode==Forced && probe!=MembershipProbe.RejectCode;
                DirectConfirmed=terminated && probe!=MembershipProbe.RejectResult &&
                    signaled && exitVerified && Environment.TickCount64<end;
                Require(DirectConfirmed);
                ExitCode=Forced;
                throw new MembershipFailure();
            }
            if (onSuspended!=null) {
                Require(SuspendThread(thread)==1 && !Exited);
                onSuspended(Id);
                throw new Rejected(Failure.Unproven);
            }
            check();
            // A process started inside a host is seen in the supervisor's job
            // before it runs. The stop then reaches it whatever it does.
            if (leased) Require(Supervisor.Bound && Supervisor.Covers(process));
            check();
            bool Thaw() {
                ResumeCalls++;
                return ResumeThread(thread)==1;
            }
            // The one time this thread is resumed. Decided under the lock that a
            // stop is registered under: the door's for a host, the host's own
            // for everything else.
            Require(release==null ? Supervisor.Release(leased,Thaw) : release(Thaw));
        } finally {
            GC.KeepAlive(job);
            GC.KeepAlive(Heir);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(environment);
            Marshal.FreeHGlobal(slot);
            Marshal.FreeHGlobal(left);
            Marshal.FreeHGlobal(attributes);
        }
    }
    static string Surroundings(Supervisor.Bequest? heir) {
        string root=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string runtime=Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),"../../.."));
        Require(Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(runtime));
        return $"DOTNET_CLI_TELEMETRY_OPTOUT=1\0DOTNET_EnableDiagnostics=0\0DOTNET_ROOT_X64={runtime}\0{(heir==null ? "" : $"{Supervisor.Patron.Given}={heir.Value}\0")}SystemRoot={root}\0windir={root}\0\0";
    }
    // Tests only: a process outside any job of its own, so that it stays in the
    // one its creator is in. No console, the same few variables, and nothing
    // inherited but the handle in "heir".
    internal static System.Diagnostics.Process Fork(Supervisor.Bequest? heir,params string[] arguments) {
        string exe=Path.Combine(AppContext.BaseDirectory,"CrossApp.exe");
        Require(string.Equals(exe,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) &&
                arguments.All(x=>x.Length>0 && !x.Any(c=>c is ' ' or '"' or '\\')));
        var command=new StringBuilder($"\"{exe}\"");
        foreach (string argument in arguments) command.Append(' ').Append(argument);
        nuint bytes=0;
        InitializeProcThreadAttributeList(0,1,0,ref bytes);
        Require(bytes>0 && bytes<=65536);
        nint attributes=Marshal.AllocHGlobal((int)bytes);
        nint left=Marshal.AllocHGlobal(IntPtr.Size);
        nint environment=Marshal.StringToHGlobalUni(Surroundings(heir));
        bool initialized=false;
        try {
            initialized=InitializeProcThreadAttributeList(attributes,1,0,ref bytes);
            Require(initialized);
            if (heir!=null) {
                Marshal.WriteIntPtr(left,heir.Value);
                Require(UpdateProcThreadAttribute(attributes,0,HandleList,left,(nuint)IntPtr.Size,0,0));
            }
            StartupEx startup=new(){Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attributes};
            if (!CreateProcessW(exe,command,0,0,heir!=null,Extended|DetachedProcess|0x400,environment,
                                AppContext.BaseDirectory,ref startup,out var created)) throw new LaunchFailure(Marshal.GetLastWin32Error(),false);
            // Held until the other handle is open, so the number means this process.
            using var process=new SafeProcessHandle(created.Process,true);
            using var thread=new SafeFileHandle(created.Thread,true);
            var view=System.Diagnostics.Process.GetProcessById(checked((int)created.Pid));
            try {
                Require(GetProcessId(view.SafeHandle)==created.Pid);
                return view;
            } catch { view.Dispose(); throw; }
        } finally {
            GC.KeepAlive(heir);
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(environment);
            Marshal.FreeHGlobal(left);
            Marshal.FreeHGlobal(attributes);
        }
    }
    uint Active() {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Require(QueryCounts(job,1,out var counts,size,out var used) && used==size);
        return counts.Active;
    }
    // Registered only on this round's token and drained before this job closes.
    public void Abort(AbortSource source,long cutoff,long? registered=null) {
        lock(arbitration) {
            if (Trigger!=null) return;
            long registration=registered ?? Environment.TickCount64;
            if (source==AbortSource.Deadline && registration<cutoff) source=AbortSource.Early;
            Interlocked.Increment(ref aborts);
            bool live=process!=null && WaitForSingleObject(process,0)==258;
            // Bracket the native call. Preemption between the first sample and
            // kernel entry cannot turn a late stop into a timely one.
            long invoked=Environment.TickCount64;
            bool accepted=TerminateJobObject(job,Forced);
            long returned=Environment.TickCount64;
            Trigger=new(source,registration,invoked,returned,live,accepted);
        }
    }
    // Called by the outer supervisor while the job is still open. Hold the
    // grandchild handle across the crash and refuse any cleanup-assisted pass.
    public async Task Witness(Channel pipe,string stage,long cutoff) {
        Require(witnessEnabled && process!=null && !Exited && Aborts==0);
        var evidence=(await pipe.Receive()).Split('/');
        bool crash=stage!="parent";
        Require(evidence.Length==4 && evidence[2]==stage &&
                evidence[3]==(stage=="startup" ? "suspended" : "ready"));
        uint id=uint.Parse(evidence[0]);
        // Complete the witness before either job's timeout can initiate cleanup.
        long until=Math.Min(Math.Min(cutoff,long.Parse(evidence[1]))-250,Environment.TickCount64+2500);
        Require(id>0 && id!=Id && id!=Environment.ProcessId && Environment.TickCount64<until);
        using var handle=OpenProcess(0x00101000,false,id); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        Require(!handle.IsInvalid);
        Require(GetProcessId(handle)==id && IsProcessInJob(handle,job,out var inside) && inside);
        Require(Active()==2 && !Exited && WaitForSingleObject(handle,0)==258);
        Require(GetProcessTimes(process!,out long parentBirth,out _,out _,out _) &&
                GetProcessTimes(handle,out long childBirth,out _,out _,out _) && childBirth>=parentBirth);
        if (crash) Require(TerminateProcess(process!,Crash));
        else await pipe.Send("exit");
        while ((!Exited || WaitForSingleObject(handle,0)!=0 || Active()!=0) &&
               Environment.TickCount64<until && Aborts==0) await Task.Delay(10);
        Require(Environment.TickCount64<until && Exited && GetExitCodeProcess(process!,out var code) &&
                code==(crash ? Crash : 0u) && WaitForSingleObject(handle,0)==0 &&
                GetExitCodeProcess(handle,out var descendant) && descendant!=259 && Active()==0 && Aborts==0);
        bool gotParent=GetProcessTimes(process!,out _,out long parentExit,out _,out _);
        bool gotChild=GetProcessTimes(handle,out _,out long childExit,out _,out _);
        if (!gotParent || !gotChild)
            throw new ExitOrderFailure(stage,gotParent ? parentExit : null,gotChild ? childExit : null);
        RequireExitOrder(stage,parentExit,childExit);
        Require(Aborts==0);
        Witnessed=true;
    }
    internal static void RequireExitOrder(string stage,long parentExit,long childExit) {
        if (!(parentExit>0 && parentExit<childExit))
            throw new ExitOrderFailure(stage,parentExit,childExit);
    }
    public void VerifyExit(long cutoff,CancellationToken token) {
        while (!Exited) {
            token.ThrowIfCancellationRequested();
            if (Environment.TickCount64>=cutoff) throw new TimeoutException();
            WaitForSingleObject(process!,10);
        }
        Require(GetExitCodeProcess(process!,out var code));
        if (code!=0) throw new PeerFailure(code);
    }
    public void Dispose() {
        if (job.IsClosed || Supervision!=null) return;
        Link?.Dispose();
        try {
            // Unconfirmed membership must never use job accounting as exit evidence.
            if (DirectAttempt) {
                Cleared=DirectConfirmed && Exited && ExitCode==Forced && Environment.TickCount64<end;
                return;
            }
            if (outer && Drains!=0) {
                // Do not issue a fourth termination attempt or convert a failed
                // drain into success by waiting for kill-on-close.
                Cleared=(process==null || Exited) && Active()==0 && Refusals==0;
                return;
            }
            if (process!=null && !Exited) Abort(AbortSource.Cleanup,end);
            do {
                if ((process==null || Exited) && Active()==0) {
                    if (process!=null) {
                        Require(GetExitCodeProcess(process,out var code));
                        ExitCode=code;
                    }
                    Cleared=Environment.TickCount64<end;
                    break;
                }
                Thread.Sleep(5);
            } while (Environment.TickCount64<end);
        } finally {
            if (DirectAttempt && !Cleared && process!=null) {
                // Transfer both handles before returning. Closing the job here
                // could hide a failed direct termination in the synthetic case.
                var watch=new ExitWatch(process,job,deferFirst,denyAll);
                Supervision=watch;
                process=null;
                watch.Start();
            } else {
                process?.Dispose();
                job.Dispose();
            }
        }
    }

    // No PID lookup or arbitrary target. The only operation available to the
    // watcher is bounded termination of the suspended child we just created.
    sealed class ExitWatch(SafeProcessHandle owned,SafeFileHandle container,bool injectDenied,bool denyAll) : IExitEvidence {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<ExitWatch,byte> retained=new();
        internal static bool Outstanding => !retained.IsEmpty;
        readonly TaskCompletionSource<bool> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> Completion => completion.Task;
        public int Attempts {get;private set;}
        public bool Accepted {get;private set;}
        public bool RetainedExit => denyAll && retained.ContainsKey(this) && !owned.IsClosed &&
            WaitForSingleObject(owned,1000)==0 && GetExitCodeProcess(owned,out var code) && code!=259;
        internal void Start() {
            retained.TryAdd(this,0);
            try { new Thread(Supervise){IsBackground=false,Name="Sample exit supervisor"}.Start(); }
            catch { container.Dispose(); completion.TrySetResult(false); }
        }
        void Supervise() {
            bool verified=false;
            try {
                long until=Environment.TickCount64+2000;
                while (Attempts<3 && Environment.TickCount64<until) {
                    uint state=WaitForSingleObject(owned,0);
                    if (state!=258) break;
                    Attempts++;
                    if (!denyAll && !(injectDenied && Attempts==1)) Accepted|=TerminateProcess(owned,Forced);
                    if (WaitForSingleObject(owned,250)==0) break;
                }
                verified=WaitForSingleObject(owned,0)==0 &&
                         GetExitCodeProcess(owned,out var code) && code==Forced;
            } catch { verified=false; }
            finally {
                container.Dispose();
                if (verified) {
                    owned.Dispose();
                    retained.TryRemove(this,out _);
                }
                // Unknown exit retains the owned handle and fences new starts.
                completion.TrySetResult(verified);
            }
        }
    }
}

// "Error" is the number Windows gave to the creation, read at once behind the
// call, or the one a test gave. -1: no failed call is on record. "Crossed": an
// accepted termination was under way during the call (see ContainedProcess.Crossed).
sealed class LaunchFailure : Exception {
    internal int Error { get; }
    internal bool Crossed { get; }
    internal LaunchFailure(int error,bool crossed) {
        Error=error;
        Crossed=crossed;
        HResult=error<0 ? unchecked((int)0x80004005) : unchecked((int)(0x80070000u|((uint)error&0xFFFF)));
    }
}
sealed class MembershipFailure : Exception { }
sealed class PeerFailure(uint code) : Exception { public uint Code => code; }

enum MembershipProbe { None, NonMember, RejectResult, RejectWait, RejectCode, DelayedTermination, DeniedTermination }
enum AbortSource { Stop, Deadline, Early, Cleanup }
sealed record AbortEvidence(AbortSource Source,long Registered,long Invoked,long Returned,bool Live,bool Accepted);

sealed class ExitOrderFailure(string stage,long? parent,long? child) : Exception(
    $"Insufficient exit-order evidence ({stage}): parent FILETIME={parent?.ToString() ?? "unavailable"}, descendant FILETIME={child?.ToString() ?? "unavailable"}");
