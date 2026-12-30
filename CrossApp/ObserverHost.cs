using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// A fresh process per sample. No authorization until the process is contained.
// The inherited pipes are the only request channel. No window in the command line.
sealed class ObserverHost {
    internal record Request(int Parent,long Panel,uint Input,int Pid,long Handle,long Born,
        long Birth,long Control,long Version,Role Role,int[]? Previous);
    internal record Result(int[] Id,string Value);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateJobObjectW(nint attributes,string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
    [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Limits limits,uint size,out uint used);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
    [DllImport("kernel32.dll")] static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool inside);
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(nint pipe,out uint id);

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64 only.
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint Min,Max;
        public uint Active;
        public nuint Affinity;
        public uint Priority,Category;
        public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    const uint KillOnClose=0x2000, OneProcess=8;
    SafeFileHandle? job;
    int revoked, busy, failed;
    public bool Cleared => Volatile.Read(ref busy)==0 && Volatile.Read(ref failed)==0;
    public void Revoke() {
        Interlocked.Exchange(ref revoked,1);
        Interlocked.Exchange(ref job,null)?.Dispose();
    }
    static void Require(bool value) {
        if (!value) throw new Rejected(Failure.Unproven);
    }
    static SafeFileHandle Container() {
        uint size=(uint)Marshal.SizeOf<Limits>();
        Require(IntPtr.Size==8 && size==144);
        var handle=CreateJobObjectW(0,null);
        try {
            Limits limit=new(){Flags=KillOnClose|OneProcess,Active=1};
            Require(!handle.IsInvalid && SetInformationJobObject(handle,9,ref limit,size));
            Require(QueryInformationJobObject(handle,9,out var actual,size,out var used) &&
                    used==size && actual.Flags==limit.Flags && actual.Active==1);
            return handle;
        } catch { handle.Dispose(); throw; }
    }
    public Result Read(Request request,Action check) {
        Require(Volatile.Read(ref failed)==0 && Interlocked.Exchange(ref busy,1)==0);
        Process? child=null;
        SafeFileHandle? container=null;
        try {
            void Live() {
                check();
                Require(Volatile.Read(ref revoked)==0);
            }
            Live();
            var path=Environment.ProcessPath!;
            Require(string.Equals(Path.GetFileName(path),"CrossApp.exe",StringComparison.OrdinalIgnoreCase));
            container=Container();
            Volatile.Write(ref job,container);
            Live();
            child=Process.Start(new ProcessStartInfo(path,"--observe") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            }) ?? throw new Rejected(Failure.Unproven);
            Require(AssignProcessToJobObject(container,child.SafeHandle) &&
                    IsProcessInJob(child.SafeHandle,container,out var inside) && inside);
            using var deadline=new System.Threading.Timer(_=>Revoke(),null,4000,Timeout.Infinite);
            Live();
            var stdin=child.StandardInput;
            stdin.AutoFlush=true;
            stdin.WriteLine(JsonSerializer.Serialize(request));
            // Each UIA boundary is acknowledged separately. A late reply cannot
            // authorize another property read after revocation or timeout.
            for (int messages=0;messages<64;messages++) {
                Live();
                var line=child.StandardOutput.ReadLine();
                Live();
                if (line=="?") { stdin.WriteLine("+"); continue; }
                Require(line!=null && line.Length<=1024 && line.StartsWith('!'));
                var result=JsonSerializer.Deserialize<Result>(line![1..])!;
                Require(result.Id.Length is >0 and <=64 && result.Value.Length<=9 &&
                        child.WaitForExit(750) && child.ExitCode==0);
                Live();
                return result;
            }
            throw new Rejected(Failure.Unproven);
        } finally {
            Interlocked.Exchange(ref job,null)?.Dispose();
            container?.Dispose();
            if (child!=null) {
                try {
                    if (!child.HasExited) child.Kill();
                    if (!child.WaitForExit(750)) Interlocked.Exchange(ref failed,1);
                } catch { Interlocked.Exchange(ref failed,1); }
                child.Dispose();
            }
            Volatile.Write(ref busy,0);
            if (!Cleared) throw new Rejected(Failure.Unproven);
        }
    }

    static bool SameImage(Process owner) =>
        string.Equals(owner.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
    internal static int Child() {
        try {
            Require(Console.IsInputRedirected && Console.IsOutputRedirected);
            Require(GetNamedPipeServerProcessId(GetStdHandle(-10),out var server));
            using var parent=Process.GetProcessById(checked((int)server));
            Require(SameImage(parent));
            var request=JsonSerializer.Deserialize<Request>(Console.ReadLine()!)!;
            Require(request.Parent==parent.Id && request.Role is Role.Orders or Role.Draft &&
                    request.Pid!=parent.Id && request.Pid!=Environment.ProcessId);
            using var owner=Process.GetProcessById(request.Pid);
            Require(SameImage(owner));
            var pin=new WindowsDesk.Pin(owner,(nint)request.Handle,request.Born,request.Birth,
                                        request.Control,request.Version);
            void Live() {
                Console.WriteLine("?");
                Require(Console.ReadLine()=="+" && !parent.HasExited);
                pin.Verify();
                WindowsDesk.CheckForeground((nint)request.Panel,request.Input);
            }
            var answer=Observe(pin,request,new CallFence(Live));
            Live();
            Console.WriteLine("!"+JsonSerializer.Serialize(answer));
            return 0;
        } catch { return 3; }
    }
    static Result Observe(WindowsDesk.Pin pin,Request request,CallFence fence) {
        var root=fence.Invoke(()=>AutomationElement.FromHandle(pin.Handle));
        var rootInfo=fence.Invoke(()=>root.Current);
        Require(fence.Invoke(()=>rootInfo.ProcessId)==pin.Owner.Id &&
                fence.Invoke(()=>rootInfo.NativeWindowHandle)==request.Handle);
        var automationId=fence.Invoke(()=>AutomationElement.AutomationIdProperty);
        var condition=fence.Invoke(()=>new PropertyCondition(automationId,
                                                            $"{request.Role}-{pin.ControlId}"));
        var fields=fence.Invoke(()=>root.FindAll(TreeScope.Descendants,condition));
        Require(fence.Invoke(()=>fields.Count)==1);
        var edit=fence.Invoke(()=>fields[0]);
        var editInfo=fence.Invoke(()=>edit.Current);
        var password=fence.Invoke(()=>AutomationElement.IsPasswordProperty);
        var editType=fence.Invoke(()=>ControlType.Edit);
        Require(fence.Invoke(()=>editInfo.ProcessId)==pin.Owner.Id &&
                fence.Invoke(()=>editInfo.ControlType)==editType &&
                fence.Invoke(()=>editInfo.IsEnabled) && !fence.Invoke(()=>editInfo.IsOffscreen) &&
                fence.Invoke(()=>edit.GetCurrentPropertyValue(password,true)) is false);
        var id=fence.Invoke(()=>edit.GetRuntimeId());
        Require(id.Length is >0 and <=64 && (request.Previous==null || id.SequenceEqual(request.Previous)));
        var type=fence.Invoke(()=>ValuePattern.Pattern);
        var pattern=fence.Invoke(()=>(ValuePattern)edit.GetCurrentPattern(type));
        var info=fence.Invoke(()=>pattern.Current);
        Require(fence.Invoke(()=>info.IsReadOnly)==(request.Role==Role.Orders));
        var value=fence.Invoke(()=>info.Value);
        Require(value.Length<=9);
        return new(id,value);
    }
}
