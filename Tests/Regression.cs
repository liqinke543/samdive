using Samdive;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
static class Regression {
    static void Check(bool condition) { if(!condition) throw new Exception("regression"); }
    static Session Ready() {
        var s=new Session{Draft="x"};
        s.Checked(s.Begin(Phase.Checking),new("test",true));
        return s;
    }
    static Session Pending(bool revoke=false) {
        var s=Ready();
        byte[] data=[3];
        s.Preview(s.Begin(Phase.Capturing),12,data);
        s.Grant(s.Epoch,s.Frame);
        Check(s.Submit(false,true,true)!.Image!.Length==1 && s.InFlightImage);
        if(revoke) s.RevokeTrial();
        s.Append(s.Epoch,"{\"action\":\"pilot.trends\"}");
        s.Complete(s.Epoch,true,100);
        Check(s.Consumed && data[0]==0 && !s.InFlightImage);
        return s;
    }
    public static async Task Run(string[] args) {
        foreach(var action in new Action<Session>[] {
            s=>s.Halt(Phase.Paused),s=>s.Halt(Phase.Stopped),s=>s.Halt(Phase.Ready),s=>s.Switch(Service.DeepSeek)
        }) {
            var elapsed=new List<double>();
            for(int i=0;i<100;i++) {
                var s=Ready(); s.Submit(false,true);
                Action? resume=null; int writes=0;
                var dispatch=s.Transport(a=>{resume=a;return true;},()=>true);
                var blocked=dispatch.Start(()=>Task.FromResult(++writes),default);
                var before=Stopwatch.GetTimestamp();
                action(s);
                elapsed.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                resume!();
                try { await blocked; throw new Exception(); } catch(OperationCanceledException) {}
                Check(writes==0 && !s.Trial);
            }
            elapsed.Sort(); Check(elapsed[94]<=100);
            Console.WriteLine($"dispatcher state fence P95 {elapsed[94]} ms");
        }
        var live=Ready(); live.Submit(false,true);
        var transport=live.Transport(a=>{a();return true;},()=>true);
        var pending=new TaskCompletionSource<int>();
        var sending=transport.Start(()=>pending.Task,default);
        long id=live.Epoch;
        live.Halt(Phase.Stopped);
        Check(!sending.IsCompleted && live.Draft=="" && live.RemoteUnknown);
        live.Switch(Service.DeepSeek); Check(!live.RemoteUnknown);
        live.Confirm(id); live.Switch(Service.Codex); Check(!live.RemoteUnknown);
        pending.SetResult(1); Check(await sending==1);
        Check(Pending(true).State==Phase.Ready);
        var shot=new Snapshot(4,1,123,"tabs.1","rectangle",6,7);
        foreach(var altered in new[]{shot with{Input=2},shot with{RuntimeId="new"},shot with{Layout="moved"},shot with{Epoch=5}}) {
            int calls=0;
            Check(!await new Attempt(shot,100).Execute(()=>altered,()=>101,()=>++calls>0,default,TimeSpan.FromSeconds(1)));
            Check(calls==0);
        }
        using var held=new ManualResetEventSlim();
        using var started=new ManualResetEventSlim();
        using var finished=new ManualResetEventSlim();
        using var cancel=new CancellationTokenSource();
        int selects=0;
        var attempt=new Attempt(shot,100);
        var blockedInspect=attempt.Execute(()=>{started.Set();held.Wait();finished.Set();return shot;},()=>101,()=>++selects>0,cancel.Token,TimeSpan.FromSeconds(10));
        Check(started.Wait(3000)); cancel.Cancel();
        Check(!await blockedInspect.WaitAsync(TimeSpan.FromSeconds(1)));
        held.Set(); Check(finished.Wait(3000));
        Check(!await attempt.Execute(()=>shot,()=>101,()=>++selects>0,default,TimeSpan.FromSeconds(1)) && selects==0);
        var once=new Attempt(shot,100);
        Check(await once.Execute(()=>shot,()=>101,()=>++selects==1,default,TimeSpan.FromSeconds(2)));
        Check(!await once.Execute(()=>shot,()=>102,()=>++selects==1,default,TimeSpan.FromSeconds(2)) && selects==1);
        try {new Stdio(); throw new Exception();} catch(ServiceError e) when(e.Code==Fault.Isolation) {}
        string wire="""
        {"method":"item/agentMessage/delta","params":{"delta":"中"}}
        {"method":"turn/completed","params":{"turn":{"status":"completed"}}}
        {"id":1,"result":{}}
        {"id":1,"result":{}}
        {"method":"turn/completed","params":{"turn":{"status":"interrupted"}}}
        {"id":2,"result":{}}
        """;
        using var rpc=new Stdio(new(wire),new());
        await rpc.Call("turn/start",new{},default);
        Check((await rpc.Next(default)).GetProperty("params").GetProperty("delta").GetString()=="中");
        Check((await rpc.Next(default)).GetProperty("method").GetString()=="turn/completed");
        await rpc.Call("turn/interrupt",new{},default);
        Check((await rpc.Next(default)).GetProperty("params").GetProperty("turn").GetProperty("status").GetString()=="interrupted");
        using var noReply=new Stdio(new(""),new());
        try { await noReply.Call("turn/start",new{},default); throw new Exception(); }
        catch(ServiceError e) when(e.Code==Fault.Offline) {}
        using var aborted=new CancellationTokenSource();
        aborted.Cancel();
        using var sink=new StringWriter();
        using var beforeStart=new Stdio(new(""),sink);
        try { await beforeStart.Call("turn/start",new{},aborted.Token); throw new Exception(); }
        catch(OperationCanceledException) {}
        Check(sink.ToString()=="");
        // Cancel between payload construction and the transport entry.
        var fake=new FakeHttp();
        var provider=new DeepSeek(()=>"SENSITIVE-TEST-987",new HttpClient(fake));
        var run=Ready(); run.Submit(false,true);
        Action? flush=null;
        var gate=run.Transport(a=>{flush=a;return true;},()=>true);
        var request=provider.Run(new("deepseek-flash",false),new("x",null){Delivery=gate},_=>{},default);
        run.Switch(Service.Compatible); flush!();
        try { await request; throw new Exception(); } catch(OperationCanceledException) {}
        Check(fake.Requests==0);
        // A late copy cannot restore a preview after cancellation.
        var media=Ready();
        long capture=media.Begin(Phase.Capturing);
        media.Halt(Phase.Stopped);
        byte[] lateFrame=[42];
        media.Preview(capture,99,lateFrame);
        Check(lateFrame[0]==0 && media.Window==0 && !media.Armed);
        if(args.Length==1) {
            using var pe=new PEReader(File.OpenRead(args[0]));
            Check(pe.PEHeaders.CoffHeader.Machine==Machine.Amd64);
            var lib=NativeLibrary.Load(args[0]);
            Check(NativeLibrary.GetExport(lib,"redeem")!=0 && Marshal.SizeOf<Ticket>()==48);
            int offset=0;
            foreach(var field in typeof(Ticket).GetFields()) {Check(Marshal.OffsetOf<Ticket>(field.Name)==offset);offset+=8;}
            var published=System.Reflection.Assembly.LoadFile(Path.Combine(Path.GetDirectoryName(args[0])!,"Core.dll"));
            var normal=NativeLibrary.Load("SamdiveGate",published,DllImportSearchPath.AssemblyDirectory);
            Check(normal==lib);
            NativeLibrary.SetDllImportResolver(typeof(Session).Assembly,(name,_,_)=>name=="SamdiveGate"?lib:0);
            // The managed gate now verifies the file itself before mapping it; bind it to this DLL.
            Gate.Use(args[0],Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(args[0]))));
            var deny=Pending(); Check(!deny.Decide(deny.Epoch,false,true,101));
            var late=Pending(); Check(!late.Decide(late.Epoch,true,true,30100));
            var ok=Pending(); Check(ok.Decide(ok.Epoch,true,true,30099) && !ok.Decide(ok.Epoch,true,true,30099));
            Console.WriteLine("PE, default assembly-directory load and managed native assertions passed");
        } else if(args.Length==0) Console.WriteLine("SKIP PE and managed DLL checks: missing published DLL argument");
        else throw new Exception("unexpected arguments");
        Console.WriteLine("managed dispatch, cancellation, frame and RPC checks passed");
    }
}
