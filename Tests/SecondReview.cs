using Samdive;
using System.Net;
using System.Text.Json;

static class SecondReview {
    static void Check(bool ok) { if(!ok) throw new Exception("second review"); }
    static Dispatch Direct()=>new(a=>{a();return true;},()=>true,()=>{});
    static async Task Reject(Fault code,Func<Task> run) {
        try { await run(); } catch(ServiceError e) when(e.Code==code) { return; }
        throw new Exception("unexpected acceptance");
    }
    sealed class Reply : HttpMessageHandler {
        public string Body="";
        public int Calls;
        public Action? During;
        public Counted? Content;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken ct) {
            Calls++;
            During?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=Content=new Counted(Body)});
        }
    }
    sealed class Counted(string data):StringContent(data) {
        public int Releases;
        protected override void Dispose(bool disposing) {if(disposing) Releases++;base.Dispose(disposing);}
    }
    public static async Task Run() {
        var s=new Session{Draft="x"};
        s.Checked(s.Begin(Phase.Checking),new("m",false));
        foreach(var outcome in new[]{Session.Result.Interrupted,Session.Result.Rejected,Session.Result.Completed}) {
            s.Draft="x"; Check(s.Submit(false,true)!=null);
            await s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
            long id=s.Epoch;
            s.Settle(id,outcome); s.Confirm(id); s.Halt(Phase.Failed);
            Check(s.Outcome(id)==outcome && !s.RemoteUnknown);
            s.Halt(Phase.Ready);
        }
        for(int i=0;i<40;i++) {
            s.Draft="x"; s.Submit(false,true);
            await s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
            s.Halt(Phase.Ready); Check(s.RemoteUnknown && s.Draft=="");
        }
        var prior=s.Last;
        s.Draft="new"; s.Submit(false,true); s.Complete(s.Epoch,false,0);
        Check(!s.RemoteUnknown && s.Warning.Contains(prior.ToString()));
        s.Switch(Service.DeepSeek); s.Confirm(prior); Check(!s.RemoteUnknown && s.Warning=="");
        foreach(bool probe in new[]{true,false}) {
            using var cts=new CancellationTokenSource();
            var reply=new Reply();
            using var blocked=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim();
            reply.During=()=>{blocked.Set();resume.Wait();};
            using var client=new HttpClient(reply);
            var gate=new Dispatch(a=>{_=Task.Run(a);return true;},()=>true,()=>{});
            var req=new Request("x",null){Delivery=gate};
            var caps=new Caps("deepseek-flash",false,new CredentialProof("fake"));
            var p=new DeepSeek("fake",client,gate,probe?null:req,probe?null:caps);
            Task operation=probe?p.Probe(cts.Token):p.Run(caps,req,_=>{},cts.Token);
            Check(blocked.Wait(3000)); cts.Cancel(); Check(!operation.IsCompleted); resume.Set();
            try { await operation; throw new Exception(); } catch(OperationCanceledException) {}
            Check(reply.Calls==1 && reply.Content!.Releases==1);
        }
        var handler=new Reply();
        using var http=new HttpClient(handler);
        var api=new DeepSeek(()=>"fake",http);
        const string model="""{"id":"deepseek-flash"}""";
        foreach(var list in new[]{"","{}",model+","+model}) {
            handler.Body="{\"data\":["+list+"]}";
            await Reject(Fault.Model,()=>api.Probe(default));
        }
        handler.Body="{\"data\":["+model+"]}";
        var checkedCaps=await api.Probe(default);
        int initial=handler.Calls;
        foreach(var replacement in new[]{"different",""}) {
            var gate=Direct();
            var req=new Request("x",null){Delivery=gate};
            var changed=new DeepSeek(replacement,http,gate,req,checkedCaps);
            await Reject(Fault.Login,()=>changed.Run(checkedCaps,req,_=>{},default));
        }
        Check(handler.Calls==initial);
        const string good="data: {\"model\":\"deepseek-flash\",\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n";
        foreach(var data in new[]{"data: {}\n",good.Replace("flash","other"),good+good.Replace("flash","other")}) {
            handler.Body=data;
            await Reject(Fault.Model,()=>api.Run(checkedCaps,new("x",null),_=>{},default));
            Check(handler.Content!.Releases==1);
        }
        using(var readStop=new CancellationTokenSource()) {
            handler.Body=good+good;
            int deltas=0;
            try {
                await api.Run(checkedCaps,new("x",null),_=>{deltas++;readStop.Cancel();},readStop.Token);
                throw new Exception("read cancellation ignored");
            } catch(OperationCanceledException) {}
            Check(deltas==1 && handler.Content!.Releases==1);
        }
        foreach(int point in Enumerable.Range(0,4)) {
            byte[] bytes=[1,2,3];
            try {
                using var lease=new FrameLease(bytes);
                for(int i=0;i<4;i++) if(i==point) throw new OperationCanceledException();
            } catch(OperationCanceledException) {}
            Check(bytes.All(x=>x==0));
        }
        await Actions();
        await Protocol();
        Console.WriteLine("settlement, late response, credential, model, isolation and action cases passed");
    }
    static async Task Actions() {
        var original=new Snapshot(3,4,5,"control","layout",6,7);
        int calls=0;
        foreach(var replacement in new[]{original with{Birth=8},original with{Frame=8},original with{Input=9},original with{RuntimeId="new"}}) {
            int checks=0;
            var a=new Attempt(original,100);
            Check(!await a.Execute(()=>++checks==1?original:replacement,()=>101,()=>++calls>0,default,TimeSpan.FromSeconds(3)));
            Check(calls==0 && !a.Submitted);
        }
        var revoked=new Attempt(original,100);
        Check(!await revoked.Execute(()=>original,()=>{revoked.Revoke();return 101;},()=>++calls>0,default,TimeSpan.FromSeconds(3)));
        Check(calls==0);
        using var started=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        using var ended=new ManualResetEventSlim();
        using var stop=new CancellationTokenSource();
        var hung=new Attempt(original,100);
        var run=hung.Execute(()=>original,()=>101,()=>{calls++;started.Set();release.Wait();ended.Set();return true;},stop.Token,TimeSpan.FromSeconds(10));
        Check(started.Wait(3000));stop.Cancel();
        Check(!await run.WaitAsync(TimeSpan.FromSeconds(1)) && hung.Submitted);
        Check(!await hung.Execute(()=>original,()=>101,()=>++calls>0,default,TimeSpan.FromSeconds(1)));
        release.Set();Check(ended.Wait(3000) && calls==1);
    }
    static async Task Protocol() {
        var approved=new Deployment("identity","1","v2","account",true,true,false,false,false,false,false,false,false,true);
        foreach(var bad in new[]{approved with{Version="2"},approved with{Tools=true},approved with{Account=""},approved with{RestrictedRead=false},approved with{Mcp=true}}) {
            int spawned=0;
            var blocked=new Codex(()=>{spawned++;return new FakeRpc();},new Isolation(approved,()=>bad));
            await Reject(Fault.Isolation,()=>blocked.Probe(default));
            Check(spawned==0);
        }
        const string prefix="""
        {"id":1,"result":{}}
        {"id":2,"result":{"account":{"id":"account"}}}
        {"id":3,"result":{"status":"ready"}}
        {"id":4,"result":{"data":[{"model":"m","inputModalities":["text"]}]}}
        {"id":5,"result":{"model":"m","approvalPolicy":"never","sandbox":{"type":"readOnly","networkAccess":false,"access":{"type":"restricted","includePlatformDefaults":false,"readableRoots":[]}},"thread":{"id":"t","ephemeral":true}}}
        {"method":"error","params":{"threadId":"t","turnId":"other"}}
        {"method":"item/agentMessage/delta","params":{"threadId":"t","turnId":"a","delta":"ok"}}
        """;
        const string started="""{"id":6,"result":{"turn":{"id":"a"}}}""";
        const string completed="""{"method":"turn/completed","params":{"threadId":"t","turn":{"id":"a","status":"completed"}}}""";
        var policy=new Isolation(approved,()=>approved);
        var caps=new Caps("m",false,Account:"account");
        Deployment observed=approved;
        var drift=new Isolation(approved,()=>observed);
        var output=new StringWriter();
        var guarded=new Codex(()=>new Stdio(new(prefix+"\n"+started),output),drift);
        var changedGate=new Dispatch(a=>{observed=approved with{Hooks=true};a();return true;},()=>true,()=>{});
        await Reject(Fault.Isolation,()=>guarded.Run(caps,new("x",null){Delivery=changedGate},_=>{},default));
        Check(!output.ToString().Contains("turn/start"));
        foreach(int mode in new[]{0,1,2,3}) {
            using var cancel=new CancellationTokenSource();
            string wire=prefix+"\n"+(mode==0?completed+"\n"+started:started);
            if(mode==1) wire+="\n"+completed.Replace("completed\"}}","interrupted\"}}")+"\n{\"id\":7,\"result\":{}}";
            var sink=new StringWriter();
            var codex=new Codex(()=>new Stdio(new(wire),sink),policy);
            var gate=mode==3?new Dispatch(a=>{cancel.Cancel();a();return true;},()=>true,()=>{}):Direct();
            string result="";
            try {
                await codex.Run(caps,new("x",null){Delivery=gate},part=>{result+=part;if(mode>0) cancel.Cancel();},cancel.Token);
                Check(mode==0 && result=="ok");
            } catch(Interrupted) {Check(mode==1);}
            catch(OperationCanceledException) {Check(mode==2 || mode==3);}
            Check(!sink.ToString().Contains("data:image"));
            if(mode==3) Check(!sink.ToString().Contains("turn/start"));
        }
    }
}
