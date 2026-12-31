using System.Diagnostics;
using System.Text.Json;
using System.Windows.Automation;

namespace Samdive.CrossApp;

// A fresh process per sample. No authorization until the process is contained.
// The local PID-checked pipes are the only request channel. No window in the command line.
sealed class ObserverHost {
    internal record Request(int Parent,long Panel,uint Input,int Pid,long Handle,long Born,
        long Birth,long Control,long Version,Role Role,int[]? Previous);
    internal record Result(int[] Id,string Value);

    readonly object gate=new();
    Round? current;
    bool revoked;
    int busy,failed;
    public bool Cleared => Volatile.Read(ref busy)==0 && Volatile.Read(ref failed)==0;
    public void Revoke() {
        lock(gate) {
            revoked=true;
            current?.Stop();
        }
    }
    static void Require(bool value) {
        if (!value) throw new Rejected(Failure.Unproven);
    }
    public Result Read(Request request,Action check,long missionEnd) {
        Require(Supervisor.Ready && Volatile.Read(ref failed)==0 && Interlocked.Exchange(ref busy,1)==0);
        var round=new Round(missionEnd);
        try {
            lock(gate) {
                Require(!revoked);
                current=round;
            }
            void Guard() { Require(Supervisor.Ready); check(); }
            return round.Run<Result>("--observe",Guard,async pipe=>{
                Guard();
                await pipe.Send(JsonSerializer.Serialize(request));
                for (int messages=0;messages<64;messages++) {
                    Guard();
                    var line=await pipe.Receive();
                    Guard();
                    if (line=="?") { await pipe.Send("+"); continue; }
                    Require(line.StartsWith('!'));
                    var result=JsonSerializer.Deserialize<Result>(line[1..])!;
                    Require(result.Id.Length is >0 and <=64 && result.Value.Length<=9);
                    return result;
                }
                throw new Rejected(Failure.Unproven);
            }).GetAwaiter().GetResult();
        } finally {
            lock(gate) current=null;
            if (!round.Cleared) { Supervisor.Invalidate(); Interlocked.Exchange(ref failed,1); }
            Volatile.Write(ref busy,0);
            if (!Cleared) throw new Rejected(Failure.Unproven);
        }
    }
    internal static Task<int> Child(string name,long cutoff) =>
        Round.Peer(name,cutoff,async (pipe,parent)=>{
            var request=JsonSerializer.Deserialize<Request>(await pipe.Receive())!;
            Require(request.Parent==parent.Id && request.Role is Role.Orders or Role.Draft &&
                    request.Pid!=parent.Id && request.Pid!=Environment.ProcessId);
            using var owner=Process.GetProcessById(request.Pid);
            Require(string.Equals(owner.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase));
            var pin=new WindowsDesk.Pin(owner,(nint)request.Handle,request.Born,request.Birth,
                                        request.Control,request.Version);
            void Live() {
                pipe.Send("?").GetAwaiter().GetResult();
                Require(pipe.Receive().GetAwaiter().GetResult()=="+" && !parent.HasExited);
                pin.Verify();
                WindowsDesk.CheckForeground((nint)request.Panel,request.Input);
            }
            var answer=Observe(pin,request,new CallFence(Live));
            Live();
            await pipe.Send("!"+JsonSerializer.Serialize(answer));
        });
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
