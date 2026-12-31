using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("LinkTests")]

namespace Samdive.Link;

// The system calls of a cage, one method each. Tests override single methods to
// make a call fail, lie or never return. Nothing here decides anything.
//
// Every process is known by the handle its creation returned. No method takes a
// process ID, and none opens a process.
internal class Kernel {
    internal static readonly Kernel Real=new();
    // Cages whose end could not be proven, a chain that only grows. They keep their
    // handles. While there is one, no cage is made, and none that was made before
    // starts anything. No lock: this is read and written inside the lock of a cage.
    Cage? held;
    internal void Keep(Cage cage) {
        if (Holds(cage)) return;
        do cage.Next=Volatile.Read(ref held); while (Interlocked.CompareExchange(ref held,cage,cage.Next)!=cage.Next);
    }
    internal bool Blocked => Volatile.Read(ref held)!=null;
    internal bool Holds(Cage cage) {
        for (var one=Volatile.Read(ref held); one!=null; one=one.Next) if (one==cage) return true;
        return false;
    }

    internal virtual void Begin(string name,ThreadStart body) => new Thread(body) {IsBackground=true,Name=name}.Start();

    [StructLayout(LayoutKind.Sequential)]
    internal struct Limits {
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

    const string Library="kernel32.dll";
    [DllImport(Library,SetLastError=true)] static extern SafeFileHandle CreateJobObjectW(nint attributes,nint name);
    [DllImport(Library,SetLastError=true)] static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
    [DllImport(Library,SetLastError=true,EntryPoint="QueryInformationJobObject")]
    static extern bool QueryLimits(SafeFileHandle job,int kind,out Limits limits,uint size,out uint used);
    [DllImport(Library,SetLastError=true,EntryPoint="QueryInformationJobObject")]
    static extern bool QueryCounts(SafeFileHandle job,int kind,out Accounting counts,uint size,out uint used);
    [DllImport(Library,SetLastError=true)] static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool inside);
    [DllImport(Library,SetLastError=true)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport(Library,SetLastError=true)] static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport(Library,SetLastError=true)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Library,SetLastError=true)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    [DllImport(Library,SetLastError=true)] static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport(Library,SetLastError=true)] static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
    [DllImport(Library,SetLastError=true)] static extern bool UpdateProcThreadAttribute(nint list,uint flags,nuint attribute,nint value,nuint size,nint old,nint returned);
    [DllImport(Library)] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Library,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);

    const uint KillOnClose=0x2000,ActiveLimit=8;
    const uint Suspended=4,Detached=8,Unicode=0x400,Extended=0x80000;
    const uint JobList=0x0002000D,HandleList=0x00020002;
    // The exit code of everything a cage ends.
    internal const uint Forced=92;

    static void Require(bool ok) { if (!ok) throw new Win32Exception(); }

    // Not inheritable, without a name, and it ends its processes with its last
    // handle. Read back before it is used.
    internal virtual SafeFileHandle Job(uint most) {
        if (IntPtr.Size!=8 || Marshal.SizeOf<Limits>()!=144 || Marshal.SizeOf<StartupEx>()!=112 || Marshal.SizeOf<Accounting>()!=48)
            throw new PlatformNotSupportedException();
        var job=CreateJobObjectW(0,0);
        try {
            Require(!job.IsInvalid);
            var limits=new Limits {Flags=KillOnClose|ActiveLimit,Active=most};
            Require(SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<Limits>()));
            var found=Read(job);
            if (found.Flags!=limits.Flags || found.Active!=most) throw new InvalidOperationException("Limits not in force");
            return job;
        } catch { job.Dispose(); throw; }
    }
    internal static Limits Read(SafeFileHandle job) {
        uint size=(uint)Marshal.SizeOf<Limits>();
        Require(QueryLimits(job,9,out var limits,size,out uint used));
        return used==size ? limits : throw new InvalidOperationException("Limits not read");
    }
    // Created inside the job and suspended. Inherits the one handle that is given,
    // by the list, or none, and gets the given variables only.
    internal virtual (SafeProcessHandle Process,SafeFileHandle Thread) Create(SafeFileHandle job,string image,string arguments,string directory,string block,SafeFileHandle? given=null) {
        int kinds=given==null ? 1 : 2;
        nuint bytes=0;
        InitializeProcThreadAttributeList(0,kinds,0,ref bytes);
        if (bytes is 0 or >65536) throw new InvalidOperationException("Attribute size");
        nint attributes=Marshal.AllocHGlobal((int)bytes);
        nint slot=Marshal.AllocHGlobal(2*IntPtr.Size);
        nint environment=Marshal.StringToHGlobalUni(block);
        bool ready=false,held=false,lent=false;
        try {
            job.DangerousAddRef(ref held);
            given?.DangerousAddRef(ref lent);
            ready=InitializeProcThreadAttributeList(attributes,kinds,0,ref bytes);
            Require(ready);
            Marshal.WriteIntPtr(slot,job.DangerousGetHandle());
            Require(UpdateProcThreadAttribute(attributes,0,JobList,slot,(nuint)IntPtr.Size,0,0));
            if (given!=null) {
                Marshal.WriteIntPtr(slot,IntPtr.Size,given.DangerousGetHandle());
                Require(UpdateProcThreadAttribute(attributes,0,HandleList,slot+IntPtr.Size,(nuint)IntPtr.Size,0,0));
            }
            var startup=new StartupEx {Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attributes};
            Require(CreateProcessW(image,new StringBuilder("\""+image+"\" "+arguments),0,0,given!=null,
                Suspended|Detached|Unicode|Extended,environment,directory,ref startup,out var created));
            return (new SafeProcessHandle(created.Process,true),new SafeFileHandle(created.Thread,true));
        } finally {
            if (ready) DeleteProcThreadAttributeList(attributes);
            if (lent) given!.DangerousRelease();
            if (held) job.DangerousRelease();
            Marshal.FreeHGlobal(environment);
            Marshal.FreeHGlobal(slot);
            Marshal.FreeHGlobal(attributes);
        }
    }
    internal virtual bool Member(SafeProcessHandle process,SafeFileHandle job) {
        Require(IsProcessInJob(process,job,out bool inside));
        return inside;
    }
    // True when the one suspension of a new process was lifted by this call.
    internal virtual bool Resume(SafeFileHandle thread) => ResumeThread(thread)==1;
    // The three reads throw when the system gives no answer. No answer is never
    // taken for zero, for gone, or for still there.
    internal virtual uint Active(SafeFileHandle job) {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Require(QueryCounts(job,1,out var counts,size,out uint used));
        return used==size ? counts.Active : throw new InvalidOperationException("Count not read");
    }
    internal virtual bool Exited(SafeProcessHandle process) => WaitForSingleObject(process,0) switch {
        0=>true,
        258=>false,
        _=>throw new Win32Exception()
    };
    internal virtual uint Code(SafeProcessHandle process) {
        Require(GetExitCodeProcess(process,out uint code));
        return code;
    }
    internal virtual bool End(SafeFileHandle job) => TerminateJobObject(job,Forced);
    internal virtual bool Kill(SafeProcessHandle process) => TerminateProcess(process,Forced);
}
