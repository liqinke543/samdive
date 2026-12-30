using Samdive;

// Synthetic counter-examples for one rule: an asynchronous operation is honoured only under
// the account generation it was issued in, and a resource is touched only on proof that it is
// this installation's own. Where the proof is missing nothing is deleted and nothing is given
// back across accounts. Every vault, round and frame below is a fake.
static class FifthReview {
    static void Check(bool ok,string what) { if(!ok) throw new Exception("fifth review: "+what); }
    const string A="synthetic-key-A-0001",B="synthetic-key-B-0002",C="synthetic-key-C-0003";
    static void Login(Action work,string what) {
        try { work(); } catch(ServiceError e) when(e.Code==Fault.Login) { return; }
        throw new Exception("fifth review: "+what);
    }
    public static async Task Run() {
        Lookalikes();
        Unproven();
        Accounts();
        await Closing();
        Console.WriteLine("lookalike entries left alone, unproven rollback keeps the new entry, no draft across accounts and frames after close passed");
    }

    sealed class Store:IVault {
        public bool Unresolved {get;set;}
        public readonly Dictionary<Secret,string> Items=new();
        public readonly List<Secret> Revealed=new(),Removed=new();
        public readonly List<string> Names=new();
        public string? Tag=new string('a',32),Pointer;
        // Each hook runs after the call it names and may flip the failure switches.
        public Action? Activated;
        public bool PointerDown,RecordDown,LoseRecord,FailRemove;
        public string? Owner=>Tag;
        public string? Claim()=>Tag;
        public IReadOnlyList<Secret> List()=>Items.Keys.Where(k=>k.Resource==Keyring.Resource).ToList();
        public string Reveal(Secret entry) { Revealed.Add(entry); return Items[entry]; }
        public void Add(Secret entry,string value)=>Items[entry]=value;
        public void Remove(Secret entry) { if(FailRemove) throw new IOException(); Removed.Add(entry); Items.Remove(entry); }
        public string? Active=>PointerDown?throw new IOException():Pointer;
        public void Activate(string? user) {
            if(PointerDown) throw new IOException();
            Pointer=user;
            Activated?.Invoke();
        }
        public IReadOnlyList<string> Enlisted=>RecordDown?throw new IOException():Names.ToList();
        public void Enlist(string user) { if(RecordDown) throw new IOException(); if(!LoseRecord && !Names.Contains(user)) Names.Add(user); }
        public void Delist(string user) { if(RecordDown) throw new IOException(); Names.Remove(user); }
        public Secret InUse=>Items.Keys.Single(k=>k.User==Pointer);
    }
    static (Store Vault,Keyring Ring,Secret Old) WithA() {
        var vault=new Store();
        var ring=new Keyring(vault);
        Check(ring.Save(A)==Keyring.Saved.Clean && ring.Take()==A && vault.Names.Count==1,"first save");
        vault.Revealed.Clear();
        return (vault,ring,vault.InUse);
    }

    // Entries that only look like ours: same prefix, same length, but not recorded or not in form.
    static void Lookalikes() {
        var (vault,ring,old)=WithA();
        string tag=vault.Tag!;
        var fakes=new[]{
            new Secret(Keyring.Resource,tag+"."+new string('c',32)),            // right form, never recorded
            new Secret(Keyring.Resource,tag+"."+new string('z',32)),            // same length, not hex
            new Secret(Keyring.Resource,tag+"."+new string('C',32)),            // upper case
            new Secret(Keyring.Resource,tag+"-"+new string('c',32)),            // same length, wrong separator
            new Secret(Keyring.Resource,tag+"."+new string('c',31)),            // one short
        };
        foreach(var fake in fakes) vault.Items[fake]="foreign-value";
        // Recording a malformed name does not make it ours either.
        vault.Names.Add(fakes[1].User); vault.Names.Add(fakes[3].User);
        void Untouched(string what) {
            Check(fakes.All(f=>vault.Items.TryGetValue(f,out var v) && v=="foreign-value") && !vault.Revealed.Any(x=>Array.IndexOf(fakes,x)>=0) && !vault.Removed.Any(x=>Array.IndexOf(fakes,x)>=0),what);
        }
        Check(ring.Status()==Keyring.State.Stored && ring.Foreign==fakes.Length && ring.Take()==A,"lookalikes are foreign");
        // The pointer names a lookalike: not followed.
        foreach(var fake in fakes) {
            vault.Pointer=fake.User;
            Check(ring.Status()==Keyring.State.Ambiguous,"pointer to a lookalike is not trusted");
            Login(()=>ring.Take(),"lookalike not read through the pointer");
        }
        Untouched("no lookalike read through the pointer");
        // A save sweeps our older entry only; a removal removes ours only.
        vault.Pointer=old.User;
        Check(ring.Save(B)==Keyring.Saved.Clean && ring.Take()==B && !vault.Items.ContainsKey(old) && vault.Items.Count==fakes.Length+1,"save sweeps own entries only");
        Untouched("save left the lookalikes");
        Check(ring.Remove()==1 && ring.Status()==Keyring.State.Missing && vault.Items.Count==fakes.Length && ring.Foreign==fakes.Length,"removal removes own entries only");
        Untouched("removal left the lookalikes");
        Login(()=>ring.Take(),"nothing to read once ours is gone");
        Check(ring.Remove()==0,"nothing of ours left");
        Untouched("second removal left the lookalikes");
        // An owner tag that is not in form proves nothing: no entry is ours and nothing is written.
        var odd=new Store{Tag=new string('g',32)};
        var legacy=new Secret(Keyring.Resource,odd.Tag!);
        odd.Items[legacy]="foreign-value";
        var none=new Keyring(odd);
        Check(none.Status()==Keyring.State.Missing && none.Foreign==1 && none.Remove()==0,"malformed tag owns nothing");
        Login(()=>none.Save(A),"malformed tag cannot save");
        Check(odd.Items.Count==1 && odd.Names.Count==0 && odd.Removed.Count==0 && odd.Revealed.Count==0,"nothing touched under a malformed tag");
        // The entry an earlier version wrote under the bare tag: recognised, never read, removable.
        var earlier=new Store();
        var bare=new Secret(Keyring.Resource,earlier.Tag!);
        earlier.Items[bare]=A;
        var upgraded=new Keyring(earlier);
        Check(upgraded.Status()==Keyring.State.Ambiguous && upgraded.Foreign==0,"earlier entry recognised");
        Login(()=>upgraded.Take(),"earlier entry not read");
        Check(earlier.Revealed.Count==0 && upgraded.Remove()==1 && earlier.Items.Count==0,"earlier entry removable");
    }

    // Failures around the record and the switch. The new entry is deleted only on proof that
    // the pointer does not name it.
    static void Unproven() {
        // The switch took effect, then both the read-back and the rollback fail.
        var (vault,ring,old)=WithA();
        vault.Activated=()=>vault.PointerDown=true;
        Login(()=>ring.Save(B),"unconfirmed switch reported");
        vault.PointerDown=false; vault.Activated=null;
        var fresh=vault.InUse;
        Check(ring.Doubt && fresh!=old && vault.Items[fresh]==B && vault.Items[old]==A && vault.Removed.Count==0 && vault.Names.Count==2,"new entry kept when the rollback is unproven");
        Check(ring.Status()==Keyring.State.Ambiguous,"state in doubt");
        Login(()=>ring.Take(),"nothing read while in doubt");
        Check(vault.Revealed.Count==0,"no read while in doubt");
        // Saving again resolves it and clears both earlier entries.
        Check(ring.Save(C)==Keyring.Saved.Clean && !ring.Doubt && ring.Take()==C && vault.Items.Count==1 && vault.Names.Count==1,"next save resolves the doubt");
        // Or the user removes everything of ours.
        (vault,ring,old)=WithA();
        vault.Activated=()=>vault.PointerDown=true;
        Login(()=>ring.Save(B),"unconfirmed switch reported again");
        vault.PointerDown=false; vault.Activated=null;
        Check(ring.Remove()==2 && !ring.Doubt && vault.Items.Count==0 && vault.Pointer==null && vault.Names.Count==0 && ring.Status()==Keyring.State.Missing,"removal resolves the doubt");
        // While the pointer stays unreadable a removal deletes nothing.
        (vault,ring,old)=WithA();
        vault.Activated=()=>vault.PointerDown=true;
        Login(()=>ring.Save(B),"unconfirmed switch reported a third time");
        vault.Activated=null;
        Login(()=>ring.Remove(),"removal refused while the pointer is down");
        Check(vault.Items.Count==2 && vault.Removed.Count==0 && ring.Doubt,"nothing deleted without a cleared pointer");
        // The rollback is proven by reading the pointer back: then the new entry and its record go.
        (vault,ring,old)=WithA();
        int switches=0;
        vault.Activated=()=>{ if(++switches==1) vault.Pointer="elsewhere"; };
        Login(()=>ring.Save(B),"lost switch reported");
        vault.Activated=null;
        Check(!ring.Doubt && vault.Pointer==old.User && vault.Items.Count==1 && vault.Names.Single()==old.User && ring.Take()==A,"proven rollback withdraws the new entry");
        // The record cannot be written, or is silently lost: nothing is added at all.
        foreach(bool silent in new[]{false,true}) {
            (vault,ring,old)=WithA();
            if(silent) vault.LoseRecord=true; else vault.RecordDown=true;
            Login(()=>ring.Save(B),"unrecorded entry refused");
            vault.LoseRecord=vault.RecordDown=false;
            Check(!ring.Doubt && vault.Items.Count==1 && vault.Names.Single()==old.User && vault.Pointer==old.User && ring.Take()==A,"no entry without a record");
        }
        // The withdrawal itself fails: the entry stays recorded, is never read, and goes with the next save.
        (vault,ring,old)=WithA();
        vault.Activated=()=>{ vault.Pointer=old.User; vault.FailRemove=true; };
        Login(()=>ring.Save(B),"lost switch with a failed withdrawal");
        vault.Activated=null; vault.FailRemove=false;
        Check(!ring.Doubt && vault.Items.Count==2 && vault.Names.Count==2 && ring.Take()==A && vault.Revealed.All(x=>x==old),"unwithdrawn entry stays recorded and unread");
        Check(ring.Save(C)==Keyring.Saved.Clean && vault.Items.Count==1 && vault.Names.Count==1 && ring.Take()==C,"cleared by the next save");
    }

    static Session Ready(string draft) {
        var s=new Session{Draft=draft};
        s.Checked(s.Begin(Phase.Checking),new("deepseek-flash",false));
        return s;
    }
    // A handed-off round closed while its result is unknown.
    static (Session S,Session.Stamp At,Caps Caps) Lost(Phase next) {
        var s=Ready("text for account A");
        s.Submit(false,true);
        var at=s.Mark(); var caps=s.Capabilities!;
        Check(s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default).IsCompletedSuccessfully,"handed off");
        if(next==Phase.Failed) s.Resolve(at,new TimeoutException(),caps);
        s.Halt(next);
        Check(s.Draft=="" && s.RemoteUnknown,"unknown round withdrew its text");
        return (s,at,caps);
    }
    // Round sent under account A, stopped waiting, account changed to B, then A's refusal arrives.
    static void Accounts() {
        var refusal=new ServiceError(Fault.Protocol,true);
        foreach(var next in new[]{Phase.Paused,Phase.Failed}) foreach(bool resumed in new[]{false,true}) {
            var (s,at,caps)=Lost(next);
            if(resumed) s.Halt(Phase.Ready);
            long before=s.Account;
            s.Rekey();
            Check(s.Account==before+1 && s.Capabilities==null && !s.Current(at),"a new key is a new account generation");
            var now=s.Mark();
            var verdict=s.Resolve(at,refusal,caps);
            Check(!verdict.Current && verdict.Note=="" && s.Draft=="" && s.Current(now),"text of account A is not returned under account B");
            Check(s.Outcome(at.Epoch)==Session.Result.Rejected && !s.RemoteUnknown,"the old round is still settled in the history");
        }
        // The same with account B already checked: its capability and its own draft are untouched.
        {
            var (s,at,caps)=Lost(Phase.Paused);
            s.Halt(Phase.Ready); s.Rekey();
            var second=new Caps("deepseek-flash",false);
            s.Checked(s.Begin(Phase.Checking),second);
            var verdict=s.Resolve(at,new ServiceError(Fault.Login,true),caps);
            Check(verdict.Note=="" && s.Draft=="" && ReferenceEquals(s.Capabilities,second),"late refusal of A leaves B's capability and draft alone");
        }
        // Any other late terminal after the change: history only, no note.
        foreach(var terminal in new Exception?[]{null,new Interrupted(),new LateCompletion()}) {
            var (s,at,caps)=Lost(Phase.Failed);
            s.Rekey();
            Check(s.Resolve(at,terminal,caps).Note=="" && s.Draft=="" && !s.RemoteUnknown,"no note across accounts");
        }
        // A change of service is a change of account as well, there and back.
        {
            var (s,at,caps)=Lost(Phase.Paused);
            var origin=s.Target; long before=s.Account;
            s.Switch(origin==Service.DeepSeek?Service.Compatible:Service.DeepSeek);
            s.Switch(origin);
            Check(s.Account==before+2 && !s.Current(at),"service change advances the account generation");
            Check(s.Resolve(at,refusal,caps).Note=="" && s.Draft=="","nothing returns after a service change");
        }
        // A stamp issued before the change is not current afterwards, even if nothing else moved.
        {
            var s=Ready("x");
            var at=s.Mark();
            s.Rekey();
            Check(!s.Current(at) && s.Current(s.Mark()),"stamps carry the account generation");
        }
        // Unchanged account: the untouched draft still returns (the rule is not simply 'never').
        {
            var (s,at,caps)=Lost(Phase.Failed);
            var verdict=s.Resolve(at,refusal,caps);
            Check(verdict.Note.StartsWith("上一轮结果已更新") && s.Draft=="text for account A","same account still gets its text back");
        }
        // The correction note needs the round to be the newest thing: any later halt silences it.
        {
            var (s,at,caps)=Lost(Phase.Failed);
            s.Halt(Phase.Ready);
            long probing=s.Begin(Phase.Checking);
            s.Halt(Phase.Ready);
            Check(s.Resolve(at,null,caps).Note=="" && s.Epoch>probing,"no correction note once something newer happened");
        }
    }

    static async Task<FrameLease> Capture(byte[] data,Task gate) {
        using var owned=new FrameLease(data);
        await gate;
        return owned.Pass();
    }
    // The window closes: frames in flight, frames that arrive later, and a failed hand-over.
    static async Task Closing() {
        FrameLease.Sweep();
        try {
            byte[] waiting=[1,2,3],flying=[4,5,6],late=[7,8,9],later=[1,1,1];
            var orphan=await Capture(waiting,Task.CompletedTask);
            var gate=new TaskCompletionSource();
            var capture=Capture(flying,gate.Task);
            Check(FrameLease.Outstanding==2,"two frames leased before the close");
            Check(FrameLease.Sweep(true)==2 && FrameLease.Outstanding==0 && waiting.All(x=>x==0) && flying.All(x=>x==0),"closing clears every leased frame");
            // The capture that was in flight ends after the close: it cannot hand anything over.
            gate.SetResult();
            try { await capture; throw new Exception("fifth review: frame handed over after the close"); } catch(ObjectDisposedException) {}
            // A frame that only arrives after the close is cleared on arrival and owned by nobody.
            using(var arrived=new FrameLease(late)) {
                Check(late.All(x=>x==0) && FrameLease.Outstanding==0 && !arrived.Transfer(),"frame after the close is cleared at once");
                try { arrived.Pass(); throw new Exception("fifth review: late frame passed on"); } catch(ObjectDisposedException) {}
            }
            try { await Capture(later,Task.CompletedTask); throw new Exception("fifth review: capture after the close"); } catch(ObjectDisposedException) {}
            Check(later.All(x=>x==0) && FrameLease.Outstanding==0 && FrameLease.Sweep(true)==0,"nothing leased after the close");
            // The session takes a frame only from a lease that still holds it.
            var s=new Session{Draft="x"};
            s.Checked(s.Begin(Phase.Checking),new("test",true));
            long id=s.Begin(Phase.Capturing);
            if(orphan.Transfer()) s.Preview(id,42,orphan.Bytes);
            Check(s.Window==0 && s.State==Phase.Capturing,"a swept frame never reaches the session");
            orphan.Dispose();
        } finally { FrameLease.Reopen(); }
        // Open again (test isolation only): ownership works as before.
        byte[] again=[2,2,2];
        using(var lease=new FrameLease(again)) Check(FrameLease.Outstanding==1 && again.SequenceEqual(new byte[]{2,2,2}),"leases work after reopening");
        Check(FrameLease.Outstanding==0 && again.All(x=>x==0),"released and cleared");
    }
}
