using Samdive;

// Each snapshot is a durable store image, without the originating Keyring's memory.
static class SixthReview {
    const string A="synthetic-key-A",B="synthetic-key-B",C="synthetic-key-C";
    static void Check(bool ok,string point) { if(!ok) throw new Exception("restart: "+point); }
    static void Refused(Action work) {
        try { work(); } catch(ServiceError e) when(e.Code==Fault.Login) { return; }
        throw new Exception("restart: expected refusal");
    }
    sealed class Store:IVault {
        public readonly string Tag=new string('a',32);
        public Dictionary<Secret,string> Items=new();
        public HashSet<string> Names=new();
        public string? Pointer;
        public bool Dirty,FailPointer,FailDelete,FailRead,FailOwner,IgnoreSet,IgnoreClear,FailClearRead;
        public int Reads,Adds;
        public Action<string,Store>? Observe;
        public Store Snapshot()=>new(){Dirty=Dirty,Pointer=Pointer,Items=new(Items),Names=new(Names)};
        void Cut(string point)=>Observe?.Invoke(point,Snapshot());
        public bool Unresolved {
            get=>FailRead?throw new IOException():Dirty;
            set {
                if(value?IgnoreSet:IgnoreClear) return;
                Dirty=value;
                if(!value && FailClearRead) FailRead=true;
                Cut(value?"mark":"commit");
            }
        }
        public string? Owner=>FailOwner?throw new IOException():Tag;
        public string? Claim()=>throw new Exception("unexpected claim");
        public string? Active=>FailPointer?throw new IOException():Pointer;
        public void Activate(string? name) {
            if(FailPointer) throw new IOException();
            Pointer=name; Cut("activate");
        }
        public IReadOnlyList<Secret> List()=>Items.Keys.ToArray();
        public IReadOnlyList<string> Enlisted=>Names.ToArray();
        public void Enlist(string user) {
            if(Names.Count>=16) throw new IOException();
            Names.Add(user); Cut("enlist");
        }
        public void Delist(string user) { Names.Remove(user); Cut("delist"); }
        public void Add(Secret entry,string value) { Adds++; Items.Add(entry,value); Cut("add"); }
        public void Remove(Secret entry) {
            if(FailDelete) throw new IOException();
            Items.Remove(entry); Cut("delete");
        }
        public string Reveal(Secret entry) { Reads++; return Items[entry]; }
        public Secret Foreign=>new(Keyring.Resource,Tag+"."+new string('f',32));
    }
    static Store Initial() {
        var store=new Store();
        store.Items.Add(store.Foreign,"foreign");
        new Keyring(store).Save(A);
        return store;
    }
    // The old restart lost the in-memory doubt bit. Reproduce its pointer-only
    // decision against a separate synthetic snapshot; no production fallback.
    static string LegacyRestart(Store snapshot) {
        var entry=snapshot.List().Single(x=>x.Resource==Keyring.Resource &&
            x.User==snapshot.Active && Keyring.Slot(x.User,snapshot.Owner) && snapshot.Enlisted.Contains(x.User));
        return snapshot.Reveal(entry);
    }
    static void Blocked(Store store) {
        var restarted=new Keyring(store);
        int before=store.Reads;
        Check(restarted.Doubt && restarted.Status() is Keyring.State.Ambiguous or Keyring.State.Unavailable,"restart closed");
        Refused(()=>restarted.Take());
        Check(store.Reads==before && !restarted.CanDeliver(),"zero reveals");
    }
    static void Cuts(bool remove) {
        var store=Initial();
        var snapshots=new List<(string Point,Store Copy)>();
        store.Observe=(point,copy)=>snapshots.Add((point,copy));
        var ring=new Keyring(store);
        if(remove) ring.Remove(); else ring.Save(B);
        Check(string.Join(",",snapshots.Select(x=>x.Point))==(remove?
            "mark,activate,delete,delist,commit":"mark,enlist,add,activate,delete,delist,commit"),"all cut points");
        foreach(var (point,copy) in snapshots) {
            Check(copy.Items[copy.Foreign]=="foreign","foreign intact");
            var restarted=new Keyring(copy);
            if(point=="commit") {
                Check(remove?restarted.Status()==Keyring.State.Missing:restarted.Take()==B,"committed restart");
                continue;
            }
            Blocked(copy);
            var alternative=copy.Snapshot();
            restarted.Remove();
            Check(!copy.Dirty && copy.Items.Count==1 && copy.Items.ContainsKey(copy.Foreign) && copy.Names.Count==0,"explicit remove");
            new Keyring(alternative).Save(C);
            Check(new Keyring(alternative).Take()==C && alternative.Items.Count==2 && alternative.Items.ContainsKey(copy.Foreign),"explicit replacement");
        }
    }
    public static async Task Run() {
        Cuts(false); Cuts(true);
        var store=Initial();
        var ring=new Keyring(store);
        store.Observe=(point,_)=>{ if(point=="activate") store.FailPointer=true; };
        Refused(()=>ring.Save(B));
        store.Observe=null; store.FailPointer=false;
        Check(store.Items[new(Keyring.Resource,store.Pointer!)]==B,"switch persisted before failed rollback");
        Check(LegacyRestart(store.Snapshot())==B,"old restart would read B");
        Blocked(store);
        store.FailPointer=true; Refused(()=>new Keyring(store).Save(C)); store.FailPointer=false;
        Blocked(store);
        Check(new Keyring(store).Remove()==2,"recover both entries");
        foreach(bool beforeClear in new[]{true,false}) {
            store=Initial();
            store.FailPointer=beforeClear; store.FailDelete=!beforeClear;
            Refused(()=>new Keyring(store).Remove());
            store.FailPointer=store.FailDelete=false;
            Check((store.Pointer!=null)==beforeClear,"pointer clear failure versus deletion failure");
            if(beforeClear) Check(LegacyRestart(store.Snapshot())==A,"old restart would still read A");
            Blocked(store);
            Check(new Keyring(store).Remove()==1 && store.Items.ContainsKey(store.Foreign),"remove retry");
        }
        store=Initial(); store.IgnoreSet=true;
        Refused(()=>new Keyring(store).Remove());
        Refused(()=>new Keyring(store).Save(B));
        Check(store.Adds==1 && store.Pointer!=null && store.Items.Count==2,"unconfirmed mark makes no changes");
        store=Initial(); store.FailRead=true;
        Blocked(store); Refused(()=>new Keyring(store).Save(B));
        Check(store.Adds==1,"journal read failure");
        store=Initial(); store.FailOwner=true;
        Check(new Keyring(store).Status()==Keyring.State.Unavailable,"owner access error is not absence");
        Refused(()=>new Keyring(store).Remove()); store.FailOwner=false;
        Blocked(store);
        foreach(bool lostRead in new[]{false,true}) {
            store=Initial(); store.IgnoreClear=!lostRead; store.FailClearRead=lostRead;
            Refused(()=>new Keyring(store).Save(B));
            store.FailRead=store.FailClearRead=store.IgnoreClear=false;
            Blocked(store);
            new Keyring(store).Save(C);
            Check(new Keyring(store).Take()==C,"commit recovery");
        }
        foreach(bool empty in new[]{true,false}) {
            store=Initial();
            for(int i=0;i<15;i++) {
                string slot=store.Tag+"."+i.ToString("x32");
                store.Names.Add(slot);
                if(!empty) store.Items[new(Keyring.Resource,slot)]=A;
            }
            Check(store.Names.Count==16,"full registry");
            if(!empty) {
                Refused(()=>new Keyring(store).Save(B));
                Check(store.Adds==1 && new Keyring(store).Take()==A,"no seventeenth registration");
                Check(new Keyring(store).Remove()==16,"explicit cleanup at limit");
            }
            new Keyring(store).Save(C);
            Check(store.Names.Count==1 && new Keyring(store).Take()==C && store.Items[store.Foreign]=="foreign","empty slot reuse");
        }
        store=Initial(); ring=new Keyring(store);
        var session=new Session(); session.Switch(Service.DeepSeek);
        session.Checked(session.Begin(Phase.Checking),new("deepseek-flash",false,new CredentialProof(A)));
        session.Draft="synthetic";
        var request=session.Submit(false,true)!;
        Action? flush=null;
        request=session.Bind(request,a=>{flush=a;return true;},ring.CanDeliver);
        var wire=new Wire();
        using var http=new HttpClient(wire);
        var provider=new DeepSeek(ring.Take(),http,request.Delivery!,request,session.Capabilities);
        var work=provider.Run(session.Capabilities!,request,_=>{},default);
        store.FailPointer=true;
        Refused(()=>new Keyring(store).Remove());
        store.FailPointer=false;
        flush!();
        try { await work; throw new Exception("stale handoff"); } catch(OperationCanceledException) {}
        session.Halt(Phase.Ready);
        Check(wire.Calls==0 && session.Outcome(session.Last)==Session.Result.Unsent,"DeepSeek handoff revoked before POST");
        Blocked(store);
        Console.WriteLine("credential restart, interruption, recovery, capacity and DeepSeek handoff passed");
    }
    sealed class Wire:HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            Calls++; throw new Exception("unexpected transmission");
        }
    }
}
