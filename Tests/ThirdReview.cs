using Samdive;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

// Synthetic regressions for the third independent review. No service, device, credential
// store or desktop is touched; every transport, vault and RPC peer below is a fake.
static class ThirdReview {
    static void Check(bool ok,string what) { if(!ok) throw new Exception("third review: "+what); }
    static Dispatch Direct()=>new(a=>{a();return true;},()=>true,()=>{});
    static Session Ready(string draft="x") {
        var s=new Session{Draft=draft};
        s.Checked(s.Begin(Phase.Checking),new("deepseek-flash",false));
        return s;
    }
    static async Task<(Session.Stamp At,Caps Caps)> Sent(Session s,bool handoff) {
        Check(s.Submit(false,true)!=null,"submit");
        var at=s.Mark(); var caps=s.Capabilities!;
        if(handoff) await s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
        return (at,caps);
    }
    public static async Task Run(string[] args) {
        await Late();
        await Refusals();
        await Deadline();
        await Credentials();
        await Terminals();
        Images(args);
        Console.WriteLine("request/session/draft stamps, kept drafts, credential references, terminal settlement and gate pre-load checks passed");
    }

    // A result of an earlier round may settle that round and refresh the history. It may never
    // change the note, state, capability or draft of whatever the user is doing now.
    static async Task Late() {
        var results=new Exception?[]{new ServiceError(Fault.Login,true),new ServiceError(Fault.Rate,true),null,new Interrupted(),
            new LateCompletion(),new ServiceError(Fault.Offline),new OperationCanceledException(),new IOException()};
        foreach(var late in results) foreach(int next in new[]{0,1,2,3}) {
            var s=Ready("old");
            var (at,caps)=await Sent(s,true);
            s.Halt(Phase.Paused); s.Halt(Phase.Ready);
            Check(s.Draft=="" && s.Outcome(at.Epoch)==Session.Result.Unknown,"handed-off round is unknown");
            s.Draft="new draft";
            Action? flush=null; int posts=0; Task<int>? queued=null;
            switch(next) {
                case 0: s.Begin(Phase.Listening); break;
                case 1: s.Begin(Phase.Checking); break;
                case 2:
                    Check(s.Submit(false,true)!=null,"new round");
                    queued=s.Transport(a=>{flush=a;return true;},()=>true).Start(()=>Task.FromResult(++posts),default);
                    break;
            }
            var now=s.Mark(); var state=s.State; long epoch=s.Epoch; long last=s.Last;
            var verdict=s.Resolve(at,late,caps);
            Check(!verdict.Current && verdict.Note=="","late result must not produce a note");
            Check(s.Draft=="new draft" && s.Current(now) && s.State==state && s.Epoch==epoch && s.Last==last,"new operation untouched");
            var expected=late switch {
                ServiceError {Rejected:true}=>Session.Result.Rejected, null or LateCompletion=>Session.Result.Completed,
                Interrupted=>Session.Result.Interrupted, _=>Session.Result.Unknown
            };
            Check(s.Outcome(at.Epoch)==expected,"old round settled by its own identity");
            Check(s.Ledger.Contains($"第 {at.Epoch} 轮"),"history refreshed");
            bool login=late is ServiceError {Code:Fault.Login};
            Check(next==1 || (s.Capabilities==null)==login,"only a refused capability is withdrawn");
            Check(next==1 || !login || s.Ledger.Contains("能力已失效"),"withdrawal is announced");
            if(queued!=null) {
                flush!();
                if(login) {
                    try { await queued; throw new Exception("refused capability reused"); } catch(OperationCanceledException) {}
                    s.Halt(Phase.Paused);
                    Check(posts==0 && s.Outcome(epoch)==Session.Result.Unsent && s.Draft=="new draft","no POST with a refused version");
                } else Check(await queued==1,"valid new round proceeds once");
            }
        }
        // An old 401 for key A arrives after the user checked again with key B.
        var one=Ready("a");
        var (old,capsA)=await Sent(one,true);
        one.Halt(Phase.Paused); one.Halt(Phase.Ready);
        var capsB=new Caps("deepseek-flash",false,new CredentialProof("synthetic-key-B"));
        one.Checked(one.Begin(Phase.Checking),capsB);
        Check(!one.Resolve(old,new ServiceError(Fault.Login,true),capsA).Current,"stale");
        Check(ReferenceEquals(one.Capabilities,capsB) && !one.Ledger.Contains("能力已失效"),"newer capability survives an old refusal");
        // The same refused version cannot be reused silently, even after a stop.
        var two=Ready("b");
        var (refused,capsR)=await Sent(two,true);
        two.Halt(Phase.Stopped); two.Draft="next";
        two.Resolve(refused,new ServiceError(Fault.Login,true),capsR);
        Check(two.Capabilities==null && two.Submit(false,true)==null && two.Draft=="next","refused version needs a new check");
        // Draft version and conversation are part of the identity.
        var three=Ready("c");
        var mark=three.Mark();
        three.Draft="edited";
        Check(!three.Current(mark) && !three.Resolve(mark,new ServiceError(Fault.Offline)).Current && three.State==Phase.Ready && three.Draft=="edited","draft version");
        var before=three.Mark();
        three.Switch(Service.Compatible); three.Switch(Service.Codex);
        Check(!three.Current(before) && before.Conversation!=three.Conversation,"conversation");
        // Only the text that was handed off is ever withdrawn.
        var four=Ready("sent");
        var (running,_)=await Sent(four,true);
        four.Draft="typed later";
        four.Halt(Phase.Paused);
        Check(four.Draft=="typed later" && four.Outcome(running.Epoch)==Session.Result.Unknown,"halt keeps a newer draft");
        var five=Ready("sent");
        await Sent(five,true);
        five.Draft="newer";
        five.Complete(five.Epoch,false,0);
        Check(five.Draft=="newer" && five.Transcript.Length>0,"completion keeps a newer draft");
    }

    sealed class Stalled(int mode,Action reading):Stream {
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush() {}
        public override int Read(byte[] buffer,int offset,int count)=>throw new IOException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default) {
            reading();
            if(mode==0) throw new IOException();
            await Task.Delay(Timeout.Infinite,token);
            return 0;
        }
    }
    // mode 0 body read throws, 1 body stalls, 2 body stalls and the caller cancels, 3 plain body
    sealed class Body(int mode,Action reading):HttpContent {
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>
            mode==3?stream.WriteAsync("refused"u8.ToArray()).AsTask():throw new IOException();
        protected override bool TryComputeLength(out long length) { length=0; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync()=>
            Task.FromResult<Stream>(mode==3?new MemoryStream("refused"u8.ToArray()):new Stalled(mode,reading));
    }
    sealed class Refusing(int status,int mode,Action reading):HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token) {
            Calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status){Content=new Body(mode,reading)});
        }
    }
    static async Task<(Session S,Session.Stamp At,Exception? Error,int Calls)> Post(int status,int mode) {
        using var stop=new CancellationTokenSource();
        var handler=new Refusing(status,mode,()=>{if(mode==2) stop.Cancel();});
        using var http=new HttpClient(handler);
        var api=new DeepSeek(()=>"synthetic-key",http);
        var s=Ready("keep me");
        Check(s.Submit(false,true)!=null,"submit");
        var at=s.Mark();
        var request=new Request("keep me",null){Delivery=s.Transport(a=>{a();return true;},()=>true)};
        Exception? error=null;
        try { await api.Run(new("deepseek-flash",false),request,_=>{},stop.Token); } catch(Exception e) { error=e; }
        // A second handoff through the same gate is impossible: nothing is retried.
        try { await request.Delivery!.Start(()=>Task.FromResult(true),default); throw new Exception("retried"); }
        catch(OperationCanceledException) {}
        return (s,at,error,handler.Calls);
    }
    static async Task Refusals() {
        // A definite 400/422 stays a refusal when its body breaks, stalls or is cancelled.
        foreach(int status in new[]{400,422}) foreach(int mode in new[]{0,1,2}) {
            var (s,at,error,calls)=await Post(status,mode);
            Check(error is ServiceError {Rejected:true,Code:Fault.Protocol} && calls==1,$"{status} body failure {mode} stays a refusal");
            var verdict=s.Resolve(at,error,s.Capabilities);
            Check(verdict.Current && verdict.Note.Length>0,"current refusal is shown");
            s.Halt(Phase.Failed);
            Check(s.Draft=="keep me" && s.Outcome(at.Epoch)==Session.Result.Rejected && !s.RemoteUnknown &&
                s.Closing(at.Epoch,false).Contains("草稿已保留"),"refused draft is kept");
        }
        foreach(var (status,fault) in new[]{(401,Fault.Login),(402,Fault.Forbidden),(403,Fault.Forbidden),(413,Fault.Context),(429,Fault.Rate)}) {
            var (s,at,error,calls)=await Post(status,3);
            Check(error is ServiceError {Rejected:true} refusal && refusal.Code==fault && calls==1,$"{status} refusal");
            s.Resolve(at,error,s.Capabilities); s.Halt(Phase.Paused);
            Check(s.Draft=="keep me" && s.Outcome(at.Epoch)==Session.Result.Rejected,"refused draft survives a pause");
        }
        // An explicit stop still clears everything, and a refusal is not reported as kept.
        var (stopped,mark,refusedError,_)=await Post(422,0);
        stopped.Resolve(mark,refusedError,stopped.Capabilities); stopped.Halt(Phase.Stopped);
        Check(stopped.Draft=="" && !stopped.Closing(mark.Epoch,true).Contains("保留"),"stop clears the draft");
        // A server failure after handoff is still unknown: no false promise that the draft is safe.
        var (unknown,point,failure,_)=await Post(503,3);
        Check(failure is ServiceError {Rejected:false,Code:Fault.Offline},"503 is not a refusal");
        unknown.Resolve(point,failure,unknown.Capabilities); unknown.Halt(Phase.Failed);
        Check(unknown.RemoteUnknown && unknown.Draft=="","unknown after handoff");
        // The transport refusing synchronously proves nothing was handed off.
        var sync=Ready("local");
        Check(sync.Submit(false,true)!=null,"submit");
        long round=sync.Epoch;
        try { await sync.Transport(a=>{a();return true;},()=>true).Start<int>(()=>throw new InvalidOperationException(),default); throw new Exception("accepted"); }
        catch(InvalidOperationException) {}
        sync.Halt(Phase.Failed);
        Check(sync.Outcome(round)==Session.Result.Unsent && sync.Draft=="local","synchronous refusal is unsent");
    }

    // The interface stops waiting at its deadline even when the transport ignores cancellation,
    // and the late remote result is still settled without touching the next draft.
    static async Task Deadline() {
        var s=Ready("q");
        var (at,caps)=await Sent(s,true);
        var transport=new TaskCompletionSource();
        using var deadline=new CancellationTokenSource();
        var waiting=Patience.Wait(transport.Task,deadline.Token);
        Check(!waiting.IsCompleted,"still waiting");
        deadline.Cancel();
        Check(!await waiting.WaitAsync(TimeSpan.FromSeconds(3)),"interface released");
        var verdict=s.Resolve(at,new TimeoutException(),caps);
        Check(verdict.Current && verdict.Note=="连接超时。","timeout note");
        s.Halt(Phase.Failed);
        Check(s.RemoteUnknown && s.Draft=="","unknown until the transport reports");
        s.Halt(Phase.Ready); s.Draft="next";
        var now=s.Mark();
        transport.SetResult();
        Check(await Patience.Wait(transport.Task,default),"owner sees the end");
        Check(!s.Resolve(at,null,caps).Current && s.Outcome(at.Epoch)==Session.Result.Completed && !s.RemoteUnknown &&
            s.Draft=="next" && s.Current(now),"late completion settles the old round only");
    }

    sealed class FakeVault:IVault {
        public bool Unresolved {get;set;}
        public readonly Dictionary<Secret,string> Items=new();
        public string? Tag;
        public bool Claimable=true,Broken;
        public int Reveals,Removals,ForeignTouches;
        public string? Pointer;
        public string? Active=>Broken?throw new IOException():Pointer;
        public void Activate(string? user)=>Pointer=user;
        public readonly List<string> Names=new();
        public IReadOnlyList<string> Enlisted=>Broken?throw new IOException():Names;
        public void Enlist(string user) { if(!Names.Contains(user)) Names.Add(user); }
        public void Delist(string user)=>Names.Remove(user);
        // Strict: an entry is this installation's own only by exact name, the bare tag or a recorded one.
        bool Other(Secret entry)=>entry.User!=Tag && !Names.Contains(entry.User);
        public string? Owner=>Broken?throw new IOException():Tag;
        public string? Claim()=>Claimable?(Tag??=new string('a',32)):null;
        public IReadOnlyList<Secret> List()=>Broken?throw new IOException():Items.Keys.Where(k=>k.Resource==Keyring.Resource).ToList();
        public string Reveal(Secret entry) { Reveals++; if(Other(entry)) ForeignTouches++; return Items[entry]; }
        public void Add(Secret entry,string value) { if(Other(entry)) ForeignTouches++; Items[entry]=value; }
        public void Remove(Secret entry) { Removals++; if(Other(entry)) ForeignTouches++; Items.Remove(entry); }
    }
    sealed class Wire:HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token) {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(message.Method==HttpMethod.Get?
                """{"data":[{"id":"deepseek-flash"}]}""":
                "data: {\"model\":\"deepseek-flash\",\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")});
        }
    }
    static void Login(Action work,string what) {
        try { work(); } catch(ServiceError e) when(e.Code==Fault.Login) { return; }
        throw new Exception("third review: "+what);
    }
    static async Task Credentials() {
        const string A="synthetic-key-A-0001",B="synthetic-key-B-0002";
        var vault=new FakeVault();
        var ring=new Keyring(vault);
        Check(ring.Status()==Keyring.State.Missing && ring.Remove()==0,"empty");
        Login(()=>ring.Take(),"empty store has no key");
        // A same-named entry of unknown origin is never read, replaced or deleted.
        var foreign=new Secret(Keyring.Resource,"api");
        vault.Items[foreign]="foreign-value";
        Check(ring.Status()==Keyring.State.Missing && ring.Foreign==1,"foreign entry is not ours");
        Login(()=>ring.Take(),"foreign entry must not be used");
        Check(ring.Remove()==0 && vault.Items[foreign]=="foreign-value" && vault.Reveals==0 && vault.Removals==0,"foreign entry untouched");
        foreach(var bad in new[]{""," ","short","has space 123456","密钥密钥密钥密钥密钥",new string('k',513)}) {
            long revision=ring.Revision;
            try { ring.Save(bad); throw new Exception("third review: malformed key saved"); } catch(ArgumentException) {}
            Check(vault.Items.Count==1 && ring.Revision==revision,"malformed key changes nothing");
        }
        ring.Save(A);
        Check(ring.Status()==Keyring.State.Stored && ring.Foreign==1 && ring.Take()==A && vault.Items.Count==2,"saved");
        long saved=ring.Revision;
        ring.Save(B);
        Check(ring.Take()==B && vault.Items.Count==2 && ring.Revision>saved && vault.Items[foreign]=="foreign-value","replaced");
        Check(ring.Remove()==1 && ring.Status()==Keyring.State.Missing && vault.Items.Count==1 && vault.ForeignTouches==0,"removed own entry only");
        Login(()=>ring.Take(),"removed key");
        // Ownership that cannot be confirmed is refused, never guessed.
        var orphan=new FakeVault{Claimable=false};
        Login(()=>new Keyring(orphan).Save(A),"no confirmed owner");
        Check(orphan.Items.Count==0,"nothing stored without an owner");
        var moved=new FakeVault();
        var first=new Keyring(moved);
        first.Save(A);
        moved.Tag=new string('b',32); // a different installation
        Check(first.Status()==Keyring.State.Missing && first.Foreign==1 && moved.Reveals==0,"other installation's entry is foreign");
        Login(()=>first.Take(),"other installation's key");
        var broken=new FakeVault{Broken=true};
        Check(new Keyring(broken).Status()==Keyring.State.Unavailable,"unavailable");
        Login(()=>new Keyring(broken).Take(),"unavailable take");
        Login(()=>new Keyring(broken).Save(A),"unavailable save");
        Login(()=>new Keyring(broken).Remove(),"unavailable remove");

        // Version binding through the production adapter: probe with A, then the stored key changes.
        var wire=new Wire();
        using var http=new HttpClient(wire);
        var store=new FakeVault();
        var keys=new Keyring(store);
        keys.Save(A);
        var s=new Session(); s.Switch(Service.DeepSeek); s.Draft="x";
        long probing=s.Begin(Phase.Checking);
        var caps=await new DeepSeek(keys.Take(),http,s.Transport(a=>{a();return true;},()=>true),null,null).Probe(default);
        s.Checked(probing,caps);
        int calls=wire.Calls;
        Check(calls==1 && caps.Version!.Matches(A) && !caps.Version.Matches(B),"capability bound to the checked key");
        // Replaced while the send is still queued: zero POST, unsent, draft kept.
        var request=s.Submit(false,true)!;
        long version=keys.Revision; Action? flush=null;
        request=s.Bind(request,a=>{flush=a;return true;},()=>keys.Revision==version);
        var run=new DeepSeek(keys.Take(),http,request.Delivery!,request,caps).Run(caps,request,_=>{},default);
        keys.Save(B); flush!();
        try { await run; throw new Exception("third review: sent after replacement"); } catch(OperationCanceledException) {}
        s.Halt(Phase.Paused);
        Check(wire.Calls==calls && s.Outcome(s.Last)==Session.Result.Unsent && s.Draft=="x","replacement while queued");
        // The new key without a new check is refused before any POST and withdraws the capability.
        s.Halt(Phase.Ready);
        request=s.Submit(false,true)!;
        var at=s.Mark();
        request=s.Bind(request,a=>{a();return true;},()=>true);
        Exception? error=null;
        try { await new DeepSeek(keys.Take(),http,request.Delivery!,request,caps).Run(caps,request,_=>{},default); } catch(Exception e) { error=e; }
        Check(error is ServiceError {Code:Fault.Login,Rejected:false} && wire.Calls==calls,"changed key needs a new check");
        Check(s.Resolve(at,error,caps).Current && s.Capabilities==null,"capability withdrawn");
        s.Halt(Phase.Failed);
        Check(s.Outcome(at.Epoch)==Session.Result.Unsent && s.Draft=="x","nothing sent, draft kept");
        // After a new check with B exactly one POST is made.
        s.Halt(Phase.Ready);
        probing=s.Begin(Phase.Checking);
        caps=await new DeepSeek(keys.Take(),http,s.Transport(a=>{a();return true;},()=>true),null,null).Probe(default);
        s.Checked(probing,caps);
        request=s.Submit(false,true)!;
        request=s.Bind(request,a=>{a();return true;},()=>true);
        string output="";
        await new DeepSeek(keys.Take(),http,request.Delivery!,request,caps).Run(caps,request,x=>output+=x,default);
        Check(output=="ok" && wire.Calls==calls+2,"one probe and one POST with the checked key");
        // Removed after the check: no key, no POST.
        keys.Remove();
        Login(()=>keys.Take(),"removed after check");
        Check(wire.Calls==calls+2 && store.ForeignTouches==0,"no request without a stored key");
    }

    // The terminal notification settles a Codex turn. The interrupt reply is only an acknowledgement.
    static async Task Terminals() {
        var approved=new Deployment("identity","1","v2","account",true,true,false,false,false,false,false,false,false,true);
        const string prefix="""
        {"id":1,"result":{}}
        {"id":2,"result":{"account":{"id":"account"}}}
        {"id":3,"result":{"status":"ready"}}
        {"id":4,"result":{"data":[{"model":"m","inputModalities":["text"]}]}}
        {"id":5,"result":{"model":"m","approvalPolicy":"never","sandbox":{"type":"readOnly","networkAccess":false,"access":{"type":"restricted","includePlatformDefaults":false,"readableRoots":[]}},"thread":{"id":"t","ephemeral":true}}}
        {"method":"item/agentMessage/delta","params":{"threadId":"t","turnId":"a","delta":"ok"}}
        """;
        const string started="""{"id":6,"result":{"turn":{"id":"a"}}}""";
        static string Terminal(string turn,string status)=>
            "{\"method\":\"turn/completed\",\"params\":{\"threadId\":\"t\",\"turn\":{\"id\":\""+turn+"\",\"status\":\""+status+"\"}}}";
        var policy=new Isolation(approved,()=>approved);
        var caps=new Caps("m",false,Account:"account");
        // (wire after the prefix, expected outcome, whether an interrupt may be written)
        var cases=new (string Wire,string Expect,bool Interrupt)[] {
            (started+"\n"+Terminal("a","interrupted"),"interrupted",true),   // terminal, reply never arrives
            (started+"\n"+Terminal("a","completed"),"completed",true),
            (started+"\n"+Terminal("a","failed"),"failed",true),
            (started+"\n"+Terminal("b","interrupted"),"unknown",true),       // another turn proves nothing
            (started+"\n{\"id\":7,\"result\":{}}\n"+Terminal("a","interrupted"),"interrupted",true), // reply first
            (Terminal("a","completed")+"\n"+started,"completed",false),      // already final before the cancel
            (Terminal("a","interrupted")+"\n"+started,"interrupted",false),
        };
        foreach(var (wire,expect,interrupt) in cases) {
            using var cancel=new CancellationTokenSource();
            var sink=new StringWriter();
            var codex=new Codex(()=>new Stdio(new(prefix+"\n"+wire),sink),policy);
            string seen="unknown", text="";
            try {
                await codex.Run(caps,new("x",null){Delivery=Direct()},part=>{text+=part;cancel.Cancel();},cancel.Token);
                seen="returned";
            } catch(Interrupted) {seen="interrupted";}
            catch(LateCompletion) {seen="completed";}
            catch(ServiceError e) when(e.Rejected && e.Code==Fault.Model) {seen="failed";}
            catch(OperationCanceledException) {seen="unknown";}
            Check(seen==expect && text=="ok",$"terminal {expect}: {seen}");
            string written=sink.ToString();
            Check(written.Contains("turn/interrupt")==interrupt && !written.Contains("data:image"),"interrupt written only when needed");
            // Through the session: the round is settled, nothing else moves.
            var s=Ready("old");
            var (at,used)=await Sent(s,true);
            s.Halt(Phase.Paused); s.Halt(Phase.Ready); s.Draft="new";
            Exception? result=seen switch {"interrupted"=>new Interrupted(),"completed"=>new LateCompletion(),
                "failed"=>new ServiceError(Fault.Model,true),_=>new OperationCanceledException()};
            Check(!s.Resolve(at,result,null).Current && s.Draft=="new" && used!=null,"late terminal");
            Check((s.Outcome(at.Epoch)==Session.Result.Unknown)==(expect=="unknown"),"terminal settles the turn");
        }
    }

    static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    static Session Approval() {
        var s=new Session{Draft="x"};
        s.Checked(s.Begin(Phase.Checking),new("test",true));
        s.Preview(s.Begin(Phase.Capturing),12,[3]);
        s.Grant(s.Epoch,s.Frame);
        Check(s.Submit(false,true,true)!=null,"submit");
        s.Append(s.Epoch,"{\"action\":\"pilot.trends\"}");
        s.Complete(s.Epoch,true,100);
        Check(s.State==Phase.Approval,"approval pending");
        return s;
    }
    // Decision taken before a gate DLL may be mapped.
    static void Images(string[] args) {
        byte[] noise=[1,2,3,4,5,6,7,8];
        Check(!Gate.Acceptable(new MemoryStream(noise),Digest(noise)),"not a PE image");
        Check(!Gate.Acceptable(new MemoryStream(Array.Empty<byte>()),Digest(Array.Empty<byte>())),"empty");
        Check(!Gate.Acceptable(new MemoryStream(noise),""),"no recorded digest");
        if(args.Length==0) {
            // No verified DLL next to this test program: approval must fail closed, nothing is loaded.
            var closed=Approval();
            Check(!closed.Decide(closed.Epoch,true,true,30099) && Gate.Loaded==null,"gate fails closed");
            Console.WriteLine("SKIP real-DLL pre-load checks: missing published DLL argument");
            return;
        }
        byte[] dll=File.ReadAllBytes(args[0]);
        Check(Gate.Acceptable(new MemoryStream(dll),Digest(dll)),"published DLL accepted");
        Check(Gate.Acceptable(new MemoryStream(dll),Digest(dll).ToLowerInvariant()),"digest case");
        Check(!Gate.Acceptable(new MemoryStream(dll),new string('0',64)),"other digest");
        int pe=BitConverter.ToInt32(dll,0x3c);
        var x86=(byte[])dll.Clone();
        x86[pe+4]=0x4c; x86[pe+5]=0x01;
        Check(!Gate.Acceptable(new MemoryStream(x86),Digest(x86)),"wrong machine");
        var program=(byte[])dll.Clone();
        program[pe+23]&=0xDF;
        Check(!Gate.Acceptable(new MemoryStream(program),Digest(program)),"not a DLL");
        var grown=dll.Concat(new byte[4194304]).ToArray();
        Check(!Gate.Acceptable(new MemoryStream(grown),Digest(grown)),"oversized");
        Console.WriteLine("gate pre-load digest, machine, DLL flag and size checks passed");
    }
}

// Runs in a clean child process whose directory holds this test program, Core.dll and at most
// one SamdiveGate.dll. Nothing preloads or redirects the DLL, so this is the production lookup.
static class GateProbe {
    static Session Pending() {
        var s=new Session{Draft="x"};
        s.Checked(s.Begin(Phase.Checking),new("test",true));
        s.Preview(s.Begin(Phase.Capturing),12,[3]);
        s.Grant(s.Epoch,s.Frame);
        s.Submit(false,true,true);
        s.Append(s.Epoch,"{\"action\":\"pilot.trends\"}");
        s.Complete(s.Epoch,true,100);
        return s;
    }
    static string[] Mapped() {
        using var self=Process.GetCurrentProcess();
        return self.Modules.Cast<ProcessModule>().Where(m=>string.Equals(m.ModuleName,"SamdiveGate.dll",StringComparison.OrdinalIgnoreCase))
            .Select(m=>m.FileName ?? "").ToArray();
    }
    public static int Run(string mode) {
        string expected=Path.Combine(AppContext.BaseDirectory,"SamdiveGate.dll");
        if(Mapped().Length!=0) { Console.WriteLine("FAIL gate was mapped before first use"); return 1; }
        var deny=Pending(); var late=Pending(); var ok=Pending();
        bool denied=!deny.Decide(deny.Epoch,false,true,101);
        bool expired=!late.Decide(late.Epoch,true,true,30100);
        bool allowed=ok.Decide(ok.Epoch,true,true,30099);
        bool replayed=ok.Decide(ok.Epoch,true,true,30099);
        var mapped=Mapped();
        if(mode=="--gate-default") {
            bool pass=denied && expired && allowed && !replayed && mapped.Length==1 &&
                string.Equals(Path.GetFullPath(mapped[0]),Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Gate.Loaded,expected,StringComparison.OrdinalIgnoreCase);
            Console.WriteLine(pass?"default application-directory gate load verified: "+mapped[0]:"FAIL default gate load");
            return pass?0:1;
        }
        if(mode=="--gate-refused") {
            bool pass=denied && expired && !allowed && !replayed && mapped.Length==0 && Gate.Loaded==null;
            Console.WriteLine(pass?"missing or altered gate refused before load":"FAIL unverified gate was used");
            return pass?0:1;
        }
        Console.WriteLine("FAIL unknown mode");
        return 1;
    }
}
