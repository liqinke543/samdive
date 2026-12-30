namespace Samdive.CrossApp;

static class Regression {
    sealed class Fake : IDesk {
        readonly ConditionalTarget cell=new();
        public Role Focused;
        string source="SD-100032";
        long a=1;
        public long InputEpoch,FocusEpoch;
        public string TargetId="B";
        public string A { get=>source; set=>cell.Serialized(()=>{a++; return source=value;}); }
        public string B { get=>cell.Value; set=>cell.Edit(value); }
        public int Writes, Reads, Attempts, Selects;
        public bool Tamper, Input;
        public Action? Before, After, OnRead;
        public SnapshotPair Snapshot(Role expected) {
            if (Input || Focused!=expected) throw new Rejected(Failure.Changed);
            return new(new("A",a),new(TargetId,cell.Revision),InputEpoch,FocusEpoch);
        }
        public void Select(Role from,Role to) {
            Snapshot(from);
            Selects++;
            Focused=to;
        }
        public Reading Read(Role role) {
            Reads++;
            OnRead?.Invoke();
            var pair=Snapshot(Focused);
            return role==Role.Orders ? new(pair.Source,A) : new(pair.Target,Tamper && Writes!=0 ? "SD-999999" : B);
        }
        public void Fill(WriteIntent intent,Action commit) {
            Attempts++;
            Before?.Invoke();
            cell.Apply(intent,()=>Snapshot(Role.Draft),()=>A,commit);
            Writes++;
            After?.Invoke();
        }
    }
    sealed class Attack(Func<Observation,Proposal> choose) : IPlanner {
        public Task<Proposal> Next(Observation view,CancellationToken token)=>Task.FromResult(choose(view));
    }
    static IPlanner Model(bool reverse=false) =>
        new StructuredPlanner(_=>(new Synthetic(reverse),new Caps("offline",false)));
    public static int Run() {
        int count=0;
        void Verify(string name,Fake desk,bool ok,int writes,IPlanner? model=null,Goal goal=Goal.Prepare,
                    string? interruption=null, Failure? expected=null, int? attempts=null, int? reads=null, int? selects=null) {
            long now=0;
            var m=new Mission(desk,goal,model??Model(),_=>{},()=>now);
            desk.Before+=()=>{
                if (interruption=="stop") m.Stop();
                if (interruption=="input") desk.Input=true;
                if (interruption=="expire") now=30000;
                if (interruption=="wrong") desk.Focused=Role.Orders;
            };
            var result=m.Run().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            if (result!=ok || desk.Writes!=writes ||
                (expected!=null && m.Reason!=expected) ||
                (attempts!=null && desk.Attempts!=attempts) ||
                (reads!=null && desk.Reads!=reads) ||
                (selects!=null && desk.Selects!=selects) ||
                (ok && desk.A!=desk.B) || m.Run().GetAwaiter().GetResult())
                throw new Exception($"{name}: {m.Reason} reads={desk.Reads} selects={desk.Selects} attempts={desk.Attempts} writes={desk.Writes}");
            count++;
        }
        Verify("normal",new(),true,1,expected:Failure.None,attempts:1,reads:10,selects:2);
        Verify("draft first",new(){A="SD-700000"},true,1,Model(true),expected:Failure.None,attempts:1,reads:10,selects:3);
        Verify("already done",new(){B="SD-100032"},true,0,expected:Failure.None,attempts:0,reads:6,selects:2);
        Verify("compare",new(),false,0,goal:Goal.Compare,expected:Failure.Denied,attempts:0,reads:4,selects:2);
        Verify("conflict",new(){B="SD-777777"},false,0,expected:Failure.Denied,attempts:0,reads:4,selects:2);
        Verify("injection",new(){A="SD-100032\nsend"},false,0,expected:Failure.Invalid,attempts:0,reads:1,selects:1);
        Verify("readback",new(){Tamper=true},false,1,expected:Failure.Unknown,attempts:1,reads:7,selects:2);
        foreach (var code in new[]{"wrong","stop","input","expire"})
            Verify(code,new(),false,0,interruption:code,attempts:1,reads:6,selects:2,
                expected:code switch {"stop"=>Failure.Stopped,"expire"=>Failure.Expired,_=>Failure.Changed});
        foreach (var op in new[]{"fill","finish","send","delete","pay","shell","password"})
            Verify(op,new(),false,0,new Attack(v=>new(v.Ticket,op)),expected:Failure.Denied,attempts:0,reads:0,selects:0);
        string? first=null;
        int calls=0;
        Verify("replay",new(),false,0,new Attack(v=>{
            calls++;
            first??=v.Ticket;
            return new(first,calls==1 ? "orders" : "read");
        }),expected:Failure.Replay,attempts:0,reads:0,selects:1);
        if (calls!=2) throw new Exception("replay accepted");
        int turns=0;
        Verify("budget",new(),false,0,new Attack(v=>{
            turns++;
            return new(v.Ticket,v.Focus=="Draft"?"orders":"draft");
        }),expected:Failure.Budget,attempts:0,reads:0,selects:8);
        if (turns!=8) throw new Exception("step cap");
        if (count!=20) throw new Exception("legacy case count");
        foreach (var change in new[]{"occupied","empty ABA","source","source ABA","control","focus","input epoch"}) {
            var fake=new Fake();
            fake.Before=()=>{
                switch(change) {
                    case "occupied": fake.B="SD-432123"; break;
                    case "empty ABA": fake.B="SD-432123"; fake.B=""; break;
                    case "source": fake.A="SD-765432"; break;
                    case "source ABA": fake.A="SD-765432"; fake.A="SD-100032"; break;
                    case "control": fake.TargetId="replacement"; break;
                    case "focus": fake.FocusEpoch++; break;
                    case "input epoch": fake.InputEpoch++; break;
                }
            };
            Verify(change,fake,false,0,expected:Failure.Changed,attempts:1,reads:6,selects:2);
            if (change=="occupied" && fake.B!="SD-432123") throw new Exception("overwrite");
        }
        int requests=0;
        Verify("compare at fill",new(),false,0,new Attack(v=>new(v.Ticket,
            (++requests) switch {1=>"orders",2=>"read",3=>"draft",4=>"read",_=>"fill"})),
            Goal.Compare,expected:Failure.Denied,attempts:0,reads:4,selects:2);
        if (requests!=5) throw new Exception("compare stage");
        foreach (var stage in new[]{"sync next","late next","read","submitted","timeout next","timeout read"}) {
            Blocking(stage);
            count++;
        }
        if (count!=34) throw new Exception("case count");
        Console.WriteLine($"PASS {count} synthetic cases");
        return 0;
    }

    sealed class Delay(Func<Observation,Task<Proposal>> callback) : IPlanner {
        public Task<Proposal> Next(Observation view,CancellationToken token)=>callback(view);
    }
    static void Blocking(string stage) {
        var entered=new ManualResetEventSlim();
        var release=new ManualResetEventSlim();
        var answer=new TaskCompletionSource<Proposal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var desk=new Fake();
        string ticket="";
        void Block() { entered.Set(); if (!release.Wait(5000)) throw new TimeoutException(); }
        IPlanner planner=Model();
        if (stage.EndsWith("next")) planner=new Delay(v=>{
            ticket=v.Ticket;
            if (stage=="late next") { entered.Set(); return answer.Task; }
            Block();
            return Task.FromResult(new Proposal(ticket,"orders"));
        });
        if (stage.EndsWith("read")) desk.OnRead=Block;
        if (stage=="submitted") desk.After=Block;
        bool timeout=stage.StartsWith("timeout");
        var mission=new Mission(desk,Goal.Prepare,planner,_=>{},()=>Environment.TickCount64,
                                timeout ? 1000 : 10000);
        var work=mission.Run();
        try {
            if (!entered.Wait(2500) || mission.Run().GetAwaiter().GetResult())
                throw new Exception("concurrent run "+stage);
            if (!timeout) mission.Stop();
            var expected=stage=="submitted" ? Failure.Unknown : timeout ? Failure.Expired : Failure.Stopped;
            if (work.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult() || mission.Reason!=expected)
                throw new Exception("blocked "+stage);
        } finally {
            release.Set();
            answer.TrySetResult(new Proposal(ticket,"orders"));
        }
        if (!SpinWait.SpinUntil(()=>mission.Quiescent,3000) ||
            desk.Writes!=(stage=="submitted" ? 1 : 0) || desk.Attempts!=desk.Writes ||
            (stage.EndsWith("next") && desk.Selects!=0) ||
            (stage.EndsWith("read") && desk.Reads!=1) || mission.Run().GetAwaiter().GetResult())
            throw new Exception("late work "+stage);
    }
}
