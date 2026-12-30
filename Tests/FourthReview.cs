using Samdive;
using System.Net;

// Synthetic counter-examples for the fourth independent review: an unsaved key must not fall
// back to the old account, a failed save must not lose the old key, a refusal must keep the
// draft whatever its body does, and a frame buffer always has exactly one owner.
// Every vault, transport and frame below is a fake. Nothing real is read, sent or captured.
static class FourthReview {
    static void Check(bool ok,string what) { if(!ok) throw new Exception("fourth review: "+what); }
    const string A="synthetic-key-A-0001",B="synthetic-key-B-0002",C="synthetic-key-C-0003";
    static void Login(Action work,string what) {
        try { work(); } catch(ServiceError e) when(e.Code==Fault.Login) { return; }
        throw new Exception("fourth review: "+what);
    }
    public static async Task Run() {
        Saves();
        await Unsaved();
        await RefusalFirst();
        LateRefusal();
        await Frames();
        Console.WriteLine("old key kept on failed saves, unsaved key gate, refusal before body, late refusal recovery and frame ownership passed");
    }

    // Fake credential locker with one failure switch per step of a save.
    sealed class Store:IVault {
        public bool Unresolved {get;set;}
        public readonly Dictionary<Secret,string> Items=new();
        public readonly List<Secret> Revealed=new();
        public readonly HashSet<Secret> Stuck=new();
        public string? Tag,Pointer;
        public bool FailAdd,FailActivate,LoseActivate,FailAllRemoves;
        public int FailListAt=-1,Lists,Adds;
        public string? Owner=>Tag;
        public string? Claim()=>Tag??=new string('a',32);
        public IReadOnlyList<Secret> List() {
            if(Lists++==FailListAt) throw new IOException();
            return Items.Keys.Where(k=>k.Resource==Keyring.Resource).ToList();
        }
        public string Reveal(Secret entry) { Revealed.Add(entry); return Items[entry]; }
        public void Add(Secret entry,string value) { Adds++; if(FailAdd) throw new IOException(); Items[entry]=value; }
        public void Remove(Secret entry) { if(FailAllRemoves || Stuck.Contains(entry)) throw new IOException(); Items.Remove(entry); }
        public string? Active=>Pointer;
        public readonly List<string> Names=new();
        public IReadOnlyList<string> Enlisted=>Names;
        public void Enlist(string user) { if(!Names.Contains(user)) Names.Add(user); }
        public void Delist(string user)=>Names.Remove(user);
        public void Activate(string? user) {
            if(FailActivate) throw new IOException();
            if(!LoseActivate) Pointer=user;
        }
        public Secret InUse=>Items.Keys.Single(k=>k.User==Pointer);
    }
    static (Store Vault,Keyring Ring,Secret Old) WithA() {
        var vault=new Store();
        var ring=new Keyring(vault);
        Check(ring.Save(A)==Keyring.Saved.Clean && ring.Take()==A,"first save");
        vault.Revealed.Clear();
        return (vault,ring,vault.InUse);
    }
    // After a failed save the old key must still be the one in use and nothing else was read.
    static void Kept(Store vault,Keyring ring,Secret old,string what) {
        vault.FailAdd=vault.FailActivate=vault.LoseActivate=vault.FailAllRemoves=false; vault.FailListAt=-1;
        Check(vault.Pointer==old.User && vault.Items[old]==A,what+": old entry and pointer untouched");
        Check(ring.Status()==Keyring.State.Stored && ring.Take()==A,what+": old key still usable");
        Check(vault.Revealed.All(x=>x==old),what+": only the old entry was read");
    }
    static void Saves() {
        // Writing the new entry fails.
        var (vault,ring,old)=WithA();
        vault.FailAdd=true;
        Login(()=>ring.Save(B),"add failure reported");
        Kept(vault,ring,old,"add failure");
        Check(vault.Items.Count==1,"nothing new stored");
        // The write succeeds but cannot be confirmed: the new entry is withdrawn, not the old one.
        (vault,ring,old)=WithA();
        vault.FailListAt=vault.Lists+1;
        Login(()=>ring.Save(B),"confirm failure reported");
        Kept(vault,ring,old,"confirm failure");
        Check(vault.Items.Count==1 && vault.Adds==2,"unconfirmed entry withdrawn");
        // Confirmation fails and the withdrawal fails too: an orphan remains but is never read,
        // and the next good save clears it.
        (vault,ring,old)=WithA();
        vault.FailListAt=vault.Lists+1; vault.FailAllRemoves=true;
        Login(()=>ring.Save(B),"confirm and rollback failure reported");
        Kept(vault,ring,old,"orphan");
        Check(vault.Items.Count==2,"orphan present");
        Check(ring.Save(C)==Keyring.Saved.Clean && ring.Take()==C && vault.Items.Count==1 && !vault.Items.ContainsValue(B),"orphan cleared by the next save");
        // The pointer switch throws, or silently does not take effect.
        foreach(bool silent in new[]{false,true}) {
            (vault,ring,old)=WithA();
            if(silent) vault.LoseActivate=true; else vault.FailActivate=true;
            Login(()=>ring.Save(B),"switch failure reported");
            Kept(vault,ring,old,"switch failure");
            Check(vault.Items.Count==1,"new entry withdrawn after a failed switch");
        }
        // Switched, but the old entry cannot be removed: the save succeeded and says so precisely.
        (vault,ring,old)=WithA();
        vault.Stuck.Add(old);
        Check(ring.Save(B)==Keyring.Saved.Leftover && ring.Leftover && ring.Take()==B,"saved with a leftover");
        Check(ring.Status()==Keyring.State.Stored && !vault.Revealed.Contains(old) && vault.Items[old]==A,"leftover is never read");
        vault.Stuck.Clear();
        Check(ring.Save(C)==Keyring.Saved.Clean && !ring.Leftover && vault.Items.Count==1 && ring.Take()==C,"leftover cleared later");
        // A first save that fails leaves nothing behind.
        var empty=new Store{FailAdd=true};
        var fresh=new Keyring(empty);
        Login(()=>fresh.Save(A),"first save failure");
        Check(empty.Items.Count==0 && empty.Pointer==null && fresh.Status()==Keyring.State.Missing,"clean after a failed first save");
        // Two owned entries and no pointer: never read. Removal is still allowed because both
        // carry this installation's marker; a same-named foreign entry is not touched.
        var twin=new Store{Tag=new string('a',32)};
        var foreign=new Secret(Keyring.Resource,"api");
        var one=new Secret(Keyring.Resource,twin.Tag+"."+new string('1',32));
        var two=new Secret(Keyring.Resource,twin.Tag+"."+new string('2',32));
        twin.Items[foreign]="foreign-value"; twin.Items[one]=A; twin.Items[two]=B;
        twin.Enlist(one.User); twin.Enlist(two.User);
        var doubt=new Keyring(twin);
        Check(doubt.Status()==Keyring.State.Ambiguous && doubt.Foreign==1,"duplicate ownership is ambiguous");
        Login(()=>doubt.Take(),"ambiguous entries are not used");
        Check(twin.Revealed.Count==0,"ambiguous entries are not read");
        Check(doubt.Remove()==2 && twin.Items.Count==1 && twin.Items[foreign]=="foreign-value" && doubt.Status()==Keyring.State.Missing,"owned duplicates removed, foreign kept");
        twin.Items[one]=A; twin.Items[two]=B; twin.Enlist(one.User); twin.Enlist(two.User);
        Check(doubt.Save(C)==Keyring.Saved.Clean && doubt.Take()==C && twin.Items.Count==2 && twin.Revealed.All(x=>x==twin.InUse),"a save resolves the ambiguity without reading the duplicates");
        // Outside changes: the entry in use disappears, or its pointer is redirected to a foreign name.
        (vault,ring,old)=WithA();
        vault.Items.Remove(old);
        Check(ring.Status()==Keyring.State.Missing,"deleted elsewhere");
        Login(()=>ring.Take(),"deleted entry is not used");
        (vault,ring,old)=WithA();
        vault.Items[foreign]="foreign-value"; vault.Pointer="api";
        Check(ring.Status()==Keyring.State.Ambiguous,"redirected pointer is not trusted");
        Login(()=>ring.Take(),"foreign pointer is not followed");
        Check(vault.Revealed.Count==0,"no read through a foreign pointer");
        // A removal that cannot finish stops all reading and is reported.
        (vault,ring,old)=WithA();
        vault.Stuck.Add(old);
        Login(()=>ring.Remove(),"partial removal reported");
        Check(vault.Pointer==null,"pointer cleared before removal");
        Login(()=>ring.Take(),"nothing is read after a partial removal");
        Check(vault.Revealed.Count==0,"no read after a partial removal");
    }

    sealed class Wire:HttpMessageHandler {
        public int Calls;
        public readonly List<string> Keys=new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token) {
            Calls++; Keys.Add(message.Headers.Authorization?.Parameter ?? "");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(message.Method==HttpMethod.Get?
                """{"data":[{"id":"deepseek-flash"}]}""":
                "data: {\"model\":\"deepseek-flash\",\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")});
        }
    }
    static async Task<Caps> Probed(Session s,Keyring ring,HttpClient http) {
        if(!s.Editable) s.Halt(Phase.Ready);
        long id=s.Begin(Phase.Checking);
        var caps=await new DeepSeek(ring.Take(),http,s.Transport(a=>{a();return true;},()=>true),null,null).Probe(default);
        s.Checked(id,caps);
        return caps;
    }
    // The submit path of the workbench: gate on the unsaved key, read the stored key inside the
    // round, send through the bound request. Returns the error, if any.
    static async Task<Exception?> Send(Session s,Keyring ring,HttpClient http,Caps caps) {
        if(!s.Editable) s.Halt(Phase.Ready);
        if(ring.Pending) return new ServiceError(Fault.Login);
        var request=s.Submit(false,true)!;
        var at=s.Mark();
        request=s.Bind(request,a=>{a();return true;},()=>true);
        Exception? error=null;
        try { await new DeepSeek(ring.Take(),http,request.Delivery!,request,caps).Run(caps,request,_=>{},default); }
        catch(Exception e) { error=e; }
        s.Resolve(at,error,caps);
        s.Halt(Phase.Ready);
        return error;
    }
    static async Task Unsaved() {
        var wire=new Wire();
        using var http=new HttpClient(wire);
        var vault=new Store();
        var ring=new Keyring(vault);
        ring.Save(A);
        var s=new Session(); s.Switch(Service.DeepSeek); s.Draft="x";
        var caps=await Probed(s,ring,http);
        Check(wire.Calls==1 && !ring.Pending,"checked with A");
        // B is typed and not saved. Neither A nor B may be read or sent.
        ring.Typed();
        int reads=vault.Revealed.Count;
        Login(()=>ring.Take(),"unsaved key blocks the stored key");
        Check(await Send(s,ring,http,caps) is ServiceError {Code:Fault.Login},"send refused while a key is unsaved");
        Check(wire.Calls==1 && vault.Revealed.Count==reads && s.Draft=="x" && s.Last==-1,"no read, no request, no round, draft kept");
        // A save that fails, or a malformed key, does not release the gate and keeps A stored.
        try { ring.Save("short"); throw new Exception("fourth review: malformed key saved"); } catch(ArgumentException) {}
        vault.FailAdd=true;
        Login(()=>ring.Save(B),"failed save");
        vault.FailAdd=false;
        Check(ring.Pending && vault.Items[vault.InUse]==A && wire.Calls==1,"failed saves keep the gate and the old key");
        Login(()=>ring.Take(),"still blocked after a failed save");
        // Explicit discard: the user chose to continue with A. Exactly one request, under A.
        ring.Discard();
        Check(await Send(s,ring,http,caps)==null && wire.Calls==2 && wire.Keys[1]==A,"discard continues with the checked key");
        // Explicit save: B is stored, but nothing is sent under B until it has been checked.
        s.Draft="y";
        ring.Typed();
        Check(ring.Save(B)==Keyring.Saved.Clean && !ring.Pending,"save releases the gate");
        Check(await Send(s,ring,http,caps) is ServiceError {Code:Fault.Login,Rejected:false} && wire.Calls==2 && s.Capabilities==null && s.Draft=="y","saved key needs a new check");
        caps=await Probed(s,ring,http);
        Check(await Send(s,ring,http,caps)==null && wire.Calls==4 && wire.Keys[2]==B && wire.Keys[3]==B,"after the check everything goes out under B");
        Check(!wire.Keys.Skip(2).Contains(A),"A is never used after B was saved");
    }

    // Body that reports when it is read and then waits until the test lets it go.
    sealed class Held(Action reading,Task release):Stream {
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
            await release.WaitAsync(token);
            return 0;
        }
    }
    sealed class Slow(Action reading,Task release):HttpContent {
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>throw new IOException();
        protected override bool TryComputeLength(out long length) { length=0; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync()=>Task.FromResult<Stream>(new Held(reading,release));
    }
    sealed class Refusing(int status,Action reading,Task release):HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token) {
            Calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status){Content=new Slow(reading,release)});
        }
    }
    static Session Ready(string draft) {
        var s=new Session{Draft=draft};
        s.Checked(s.Begin(Phase.Checking),new("deepseek-flash",false));
        return s;
    }
    // 400/422 arrived, the body hangs, and the interface times out, pauses or stops meanwhile.
    static async Task RefusalFirst() {
        foreach(int status in new[]{400,422}) foreach(var next in new[]{Phase.Failed,Phase.Paused,Phase.Stopped}) foreach(bool release in new[]{true,false}) {
            var reading=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var body=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler=new Refusing(status,()=>reading.TrySetResult(),body.Task);
            using var http=new HttpClient(handler);
            var s=Ready("keep me");
            var caps=s.Capabilities!;
            var request=s.Submit(false,true)!;
            var at=s.Mark();
            request=s.Bind(request,a=>{a();return true;},()=>true);
            var run=new DeepSeek(()=>"synthetic-key",http).Run(caps,request,_=>{},default);
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(request.Refused && !run.IsCompleted,"refusal recorded while the body is still pending");
            // The interface gives up first.
            if(next==Phase.Failed) Check(s.Resolve(at,new TimeoutException(),caps).Current,"deadline is current");
            s.Halt(next);
            Check(s.Outcome(at.Epoch)==Session.Result.Rejected && !s.RemoteUnknown,"halt sees the refusal, not an unknown result");
            Check(s.Draft==(next==Phase.Stopped?"":"keep me"),"draft kept unless the user stopped");
            if(next==Phase.Paused) { s.Halt(Phase.Ready); s.Draft="newer text"; }
            string draft=s.Draft; var now=s.Mark();
            // Then the body ends, or never does and the bounded read gives up by itself.
            if(release) body.SetResult();
            Exception? error=null;
            try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch(Exception e) { error=e; }
            Check(error is ServiceError {Rejected:true,Code:Fault.Protocol} && handler.Calls==1,"late refusal, no retry");
            var verdict=s.Resolve(at,error,caps);
            Check(!verdict.Current && verdict.Note=="" && s.Draft==draft && s.Current(now),"late arrival changes nothing");
            try { await request.Delivery!.Start(()=>Task.FromResult(true),default); throw new Exception("fourth review: resent"); }
            catch(OperationCanceledException) {}
        }
    }
    // The other order: the interface closed the round as unknown, the refusal arrives afterwards.
    // A handed-off round whose result is unknown when the interface closes it.
    static (Session S,Session.Stamp At,Caps Caps) Lost(Phase next) {
        var s=Ready("keep me");
        s.Submit(false,true);
        var at=s.Mark(); var caps=s.Capabilities!;
        var sent=s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
        Check(sent.IsCompletedSuccessfully,"handed off");
        if(next==Phase.Failed) s.Resolve(at,new TimeoutException(),caps);
        s.Halt(next);
        Check(s.Draft=="" && (next==Phase.Stopped || s.RemoteUnknown),"unknown round withdrew its text");
        return (s,at,caps);
    }
    static void LateRefusal() {
        var refusal=new ServiceError(Fault.Protocol,true);
        // Nothing happened since: the text returns and the warning of that round is corrected.
        var (s,at,caps)=Lost(Phase.Failed);
        var verdict=s.Resolve(at,refusal,caps);
        Check(!verdict.Current && verdict.Note.StartsWith("上一轮结果已更新") && s.Draft=="keep me" && s.State==Phase.Failed &&
            s.Outcome(at.Epoch)==Session.Result.Rejected && !s.RemoteUnknown,"late refusal returns the untouched draft");
        Check(s.Resolve(at,refusal,caps).Note=="" && s.Draft=="keep me","a repeated receipt is silent");
        // Resumed in between: the text still returns, but the note of the newer state stays.
        (s,at,caps)=Lost(Phase.Paused);
        s.Halt(Phase.Ready);
        verdict=s.Resolve(at,refusal,caps);
        Check(verdict.Note=="" && s.Draft=="keep me" && s.State==Phase.Ready,"returned after resume without touching the note");
        // The user already wrote something new: it is never overwritten.
        (s,at,caps)=Lost(Phase.Paused);
        s.Halt(Phase.Ready); s.Draft="new text";
        verdict=s.Resolve(at,refusal,caps);
        Check(verdict.Note=="" && s.Draft=="new text" && s.Outcome(at.Epoch)==Session.Result.Rejected,"new draft wins");
        // The user typed and deleted again: the draft was touched, so it stays empty.
        (s,at,caps)=Lost(Phase.Paused);
        s.Halt(Phase.Ready); s.Draft="x"; s.Draft="";
        s.Resolve(at,refusal,caps);
        Check(s.Draft=="","a touched draft is left alone");
        // An explicit stop cleared the conversation: nothing comes back.
        (s,at,caps)=Lost(Phase.Stopped);
        verdict=s.Resolve(at,refusal,caps);
        Check(verdict.Note=="" && s.Draft=="" && s.Transcript=="","stop stays cleared");
        // A new operation is running: its identity is not disturbed.
        (s,at,caps)=Lost(Phase.Paused);
        s.Halt(Phase.Ready);
        long probing=s.Begin(Phase.Checking);
        var now=s.Mark();
        s.Resolve(at,refusal,caps);
        Check(s.Draft=="" && s.Current(now) && s.State==Phase.Checking && s.Epoch==probing,"running operation undisturbed");
        // Any other terminal ends the wait without returning text, and a later refusal cannot.
        foreach(var terminal in new Exception?[]{null,new Interrupted(),new LateCompletion()}) {
            (s,at,caps)=Lost(Phase.Failed);
            verdict=s.Resolve(at,terminal,caps);
            Check(verdict.Note.StartsWith("上一轮结果已更新") && s.Draft=="" && !s.RemoteUnknown,"late terminal corrects the warning only");
            s.Resolve(at,refusal,caps);
            Check(s.Draft=="" && s.Outcome(at.Epoch)!=Session.Result.Rejected,"settled round is final");
        }
        // Still unknown: nothing changes at all.
        (s,at,caps)=Lost(Phase.Failed);
        verdict=s.Resolve(at,new IOException(),caps);
        Check(verdict.Note=="" && s.Draft=="" && s.RemoteUnknown,"unknown stays unknown");
        // A new round discards the withdrawn text for good.
        (s,at,caps)=Lost(Phase.Paused);
        s.Halt(Phase.Ready); s.Draft="second"; s.Submit(false,true); s.Halt(Phase.Paused); s.Halt(Phase.Ready); s.Draft="";
        s.Resolve(at,refusal,caps);
        Check(s.Draft=="","withdrawn text does not outlive the next round");
    }

    // Same shape as the capture path: fill under a lease, hand the lease over, consumer owns it.
    static async Task<FrameLease> Capture(byte[] data,Task gate,CancellationToken token) {
        using var owned=new FrameLease(data);
        await gate;
        token.ThrowIfCancellationRequested();
        return owned.Pass();
    }
    static async Task Frames() {
        Check(FrameLease.Sweep()>=0 && FrameLease.Outstanding==0,"clean start");
        // Handed over: one owner before, one owner after, bytes intact until the owner lets go.
        byte[] a=[1,2,3];
        var lease=await Capture(a,Task.CompletedTask,default);
        Check(FrameLease.Outstanding==1 && a.SequenceEqual(new byte[]{1,2,3}) && ReferenceEquals(lease.Bytes,a),"single owner after hand-over");
        lease.Dispose(); lease.Dispose();
        Check(FrameLease.Outstanding==0 && a.All(x=>x==0),"consumer failure clears the frame");
        // Cancelled or failed before the hand-over.
        foreach(bool cancel in new[]{true,false}) {
            byte[] b=[4,5,6];
            using var stop=new CancellationTokenSource();
            var gate=new TaskCompletionSource();
            var pending=Capture(b,gate.Task,stop.Token);
            Check(FrameLease.Outstanding==1,"leased while capturing");
            if(cancel) { stop.Cancel(); gate.SetResult(); } else gate.SetException(new IOException());
            try { await pending; throw new Exception("fourth review: capture survived"); } catch(Exception e) when(e is OperationCanceledException or IOException) {}
            Check(FrameLease.Outstanding==0 && b.All(x=>x==0),"failed capture clears the frame");
        }
        // The consumer never runs (window closed while the result was in flight).
        byte[] c=[7,8,9];
        var orphan=await Capture(c,Task.CompletedTask,default);
        byte[] d=[1,1,1];
        var capturing=new TaskCompletionSource();
        var unfinished=Capture(d,capturing.Task,default);
        Check(FrameLease.Sweep()==2 && FrameLease.Outstanding==0 && c.All(x=>x==0) && d.All(x=>x==0),"close clears frames nobody received");
        Check(!orphan.Transfer(),"a swept lease cannot be transferred");
        orphan.Dispose();
        capturing.SetResult();
        try { await unfinished; throw new Exception("fourth review: swept capture handed over"); } catch(ObjectDisposedException) {}
        Check(FrameLease.Outstanding==0,"nothing leaks after a sweep");
        // Transferred to the session: no longer leased, cleared by the session's own halt.
        byte[] shared=[5,5,5];
        var s=new Session{Draft="x"};
        s.Checked(s.Begin(Phase.Checking),new("test",true));
        long id=s.Begin(Phase.Capturing);
        using(var held=await Capture(shared,Task.CompletedTask,default)) {
            s.Preview(id,42,held.Bytes);
            Check(held.Transfer() && !held.Transfer(),"transferred once");
        }
        Check(FrameLease.Outstanding==0 && FrameLease.Sweep()==0 && shared.SequenceEqual(new byte[]{5,5,5}) && s.Window==42,"the session owns the frame");
        s.Halt(Phase.Paused);
        Check(shared.All(x=>x==0) && s.Window==0,"halt clears the session's frame");
        // A result that arrives after the halt is cleared by the session and by its lease alike.
        byte[] f=[6,6,6];
        s.Halt(Phase.Ready);
        long stale=s.Begin(Phase.Capturing);
        s.Halt(Phase.Ready);
        using(var late=await Capture(f,Task.CompletedTask,default)) {
            s.Preview(stale,42,late.Bytes);
            Check(f.All(x=>x==0) && s.Window==0,"late frame rejected and cleared");
        }
        Check(FrameLease.Outstanding==0,"no lease left");
    }
}
