using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Samdive.Link;

// The third suite: the main application's own record of runs that are not settled
// (Pending.cs), on real files in a folder of this run. The cages and what lives in them
// are real. The supervisor is not: Theirs answers in its place, out of memory. So this
// shows what the record does with an answer. It does not show that the real supervisor
// and the record go together. Run by pending.ps1, without administrator rights.

// The real calls, with a place in front of each and behind a reading.
sealed class Bench : Shelf {
    internal Action<string> Before=_=>{ };
    internal Func<byte[],byte[]> Read=all=>all;
    internal int Writes; // everything that was about to change the file
    internal FileStream? Own; // the one that has the file
    int torn,tearing;
    Func<int,int> takes=whole=>whole;
    // From now on: in front of the so-manieth call of this name.
    internal void At(string name,int turn,Action act) {
        int seen=0;
        Before=called=>{ if (called==name && Interlocked.Increment(ref seen)==turn) act(); };
    }
    // From now on: of the so-manieth write the disk takes that many bytes, and then it fails.
    internal void Tear(int turn,Func<int,int> bytes) { torn=0; tearing=turn; takes=bytes; }
    internal override void Begin(ThreadStart body) { Before("begin"); base.Begin(body); }
    internal override FileStream Hold(string path) { Before("hold"); return Own=base.Hold(path); }
    internal override byte[] Load(FileStream file) { Before("load"); return Read(base.Load(file)); }
    internal override void Write(FileStream file,byte[] part) {
        Interlocked.Increment(ref Writes);
        Before("write");
        if (Interlocked.Increment(ref torn)!=tearing) { base.Write(file,part); return; }
        base.Write(file,part[..takes(part.Length)]);
        throw new IOException();
    }
    internal override void Sync(FileStream file) { Before("sync"); base.Sync(file); }
}
// A run: a process that lives in a cage until it is told to go, and goes well then. Its
// signal is there for as long as anybody has it open, and so for as long as it lives.
sealed class Life : IDisposable {
    readonly string name;
    readonly EventWaitHandle go;
    internal readonly Cage Cage=new();
    internal readonly Guid Run=Guid.NewGuid();
    internal volatile bool Trusted=true;
    // With a name from outside it is waited for until the process has the signal open.
    internal Life(string? given=null) {
        name=given ?? Guid.NewGuid().ToString("N");
        go=Program.Signal(name);
        if (given==null) { Peer.Start(Cage,"--until "+name); return; }
        using var there=Program.Signal(name+".in");
        Peer.Start(Cage,"--pend live "+name+".in "+name);
        Cases.Check(there.WaitOne(15000));
    }
    // Whether nobody has that signal open any more, on the whole machine: neither the process
    // that died nor the one it had in its cage. The second one said that it had it.
    internal static bool Gone(string name) {
        using var again=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\LinkTests."+name,out bool fresh);
        return fresh;
    }
    internal void End([CallerLineNumber] int line=0) {
        Cage.Stop();
        go.Set();
        Cases.Check(Cage.Ended.Wait(15000) && Cage.Ended.Result.Verdict==Verdict.Cleared && !Cage.Disputed,line);
    }
    // A stop that should have been before the good end, and is heard of only now.
    internal void Dispute([CallerLineNumber] int line=0) => Cases.Check(!Cage.Stop(0) && Cage.Disputed,line);
    public void Dispose() {
        Cage.Stop();
        go.Set();
        Cage.Ended.Wait(15000);
        go.Dispose();
    }
}
// In the place of the supervisor and its ledger. It judges an offer as Halt.cs does: used up
// by being shown, whatever else is wrong with it, then the challenge, the task, the version
// and the time, and last whether its ledger is still the one that was offered. Its clock
// stands still unless a case moves it.
sealed class Theirs {
    internal const int GoodMs=2000;
    internal bool Alarm;
    internal int Shown;
    internal long Now;
    internal string Version=Some();
    readonly string subject=Guid.NewGuid().ToString("N");
    Offer? held;
    long until;
    // One that has made this very offer and still waits for it: shown there, it is good.
    internal static Theirs Holding(Offer offer) => new() {Alarm=true,Version=offer.Mark,held=offer,until=GoodMs};
    static string Some() => Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray()));
    internal Word Look => Alarm ? Word.Blocked : Word.Paused;
    internal void Change(bool alarm) { Alarm=alarm; Version=Some(); }
    internal Offer Ask(Act act=Act.Clear) {
        until=Now+GoodMs;
        return held=new(act,subject,Alarm,Guid.NewGuid().ToString("N"),Version);
    }
    internal Task<Reply> Present(Offer offer) {
        Shown++;
        var good=held;
        held=null;
        var word=Word.Cleared;
        if (good==null || good.Act!=Act.Clear || offer.Act!=good.Act || offer.Challenge!=good.Challenge || offer.Task!=good.Task || offer.Mark!=good.Mark || Now>=until) word=Word.Void;
        else if (Version!=good.Mark) word=Word.Blocked;
        else if (Alarm) Change(false);
        return Task.FromResult(new Reply(word));
    }
}
// Another one of this program. Whatever becomes of the case, it does not stay.
sealed class Child : Process {
    internal static int Stayed; // could not be ended. The case fails for it, see Run()
    protected override void Dispose(bool disposing) {
        if (disposing) try {
            if (!HasExited) { Kill(true); if (!WaitForExit(5000)) Interlocked.Increment(ref Stayed); }
        } catch (InvalidOperationException) { } // it was never started
        base.Dispose(disposing);
    }
}

static class Pended {
    static void Check(bool ok,[CallerLineNumber] int line=0) => Cases.Check(ok,line);
    static T Got<T>(Task<T> task,[CallerLineNumber] int line=0) {
        Check(task.Wait(12000),line);
        return task.Result;
    }
    static string Fresh() => Guid.NewGuid().ToString("N");
    static byte[] Text(string text) => Encoding.ASCII.GetBytes(text);
    static bool Same(byte[] left,byte[] right) => left.AsSpan().SequenceEqual(right);
    // The lines, made here once more and not by the code under test.
    static string Hex(byte[] all) => Convert.ToHexString(SHA256.HashData(all));
    static byte[] Began(string run) => Text("run "+run+"\n");
    static byte[] Closed(byte[] before,string kind) => [..before,..Text(kind+" "+before.Length+" "+Hex(before)+"\n")];
    static byte[] Finished(byte[] begun,string run,string request) => Closed(Closed(begun,"ready done "+run+" "+request),"done "+run+" "+request);
    static string Bound(Offer offer) => Hex(Text(offer.Task+"/"+offer.Challenge+"/"+offer.Mark));
    // What a clearing leaves that got no further than its preparation, and one that is over.
    static byte[] Meant(byte[] before,Offer offer) {
        byte[] gap=before.Length==0 || before[^1]==(byte)'\n' ? [] : [(byte)'!',(byte)'\n'];
        return Closed([..before,..gap],"ready cleared "+Bound(offer)+" "+offer.Mark);
    }
    static byte[] Wiped(byte[] before,Offer offer) => Closed(Meant(before,offer),"cleared "+Bound(offer));
    static byte[] Whole() { string run=Fresh(); return Finished(Began(run),run,Fresh()); }
    static byte[] Open() => [..Whole(),..Began(Fresh())];
    // One long line that means nothing, and a settled record of exactly this length.
    static byte[] Filler(int length) {
        byte[] much=new byte[length];
        Array.Fill(much,(byte)'x');
        much[^1]=(byte)'\n';
        return much;
    }
    static byte[] Long(int length) {
        byte[] all=Wiped(Filler(length-Cleared),new Theirs().Ask());
        Check(all.Length==length && Pending.Settled(all));
        return all;
    }
    // The bytes of the two lines behind a long record: of a clearing, and of a run. And what goes
    // behind half a line first.
    const int Prepared=217,Cleared=Prepared+146,Ended=150+144,Gap=2;
    // Whether a whole mark that completes came to the file behind "before".
    static bool Marked(string folder,byte[] before) => System.Text.RegularExpressions.Regex.IsMatch(Encoding.ASCII.GetString(On(folder)[before.Length..]),
        "\n(?:done [0-9a-f]{32} [0-9a-f]{32}|cleared [0-9A-F]{64}) [0-9]{1,7} [0-9A-F]{64}\n");
    // A folder of its own for each record. What is in it stays there.
    static string Folder(byte[]? all=null) {
        string folder=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"Scratch",Fresh())).FullName;
        if (all!=null) File.WriteAllBytes(Path.Combine(folder,Pending.Name),all);
        return folder;
    }
    static byte[] On(string folder) {
        using var view=new FileStream(Path.Combine(folder,Pending.Name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        var all=new byte[view.Length];
        view.ReadExactly(all);
        return all;
    }
    static Pending Taken(string folder,out Bench bench,Func<long>? clock=null,[CallerLineNumber] int line=0) {
        var made=new Pending(folder,bench=new Bench(),clock ?? (()=>Environment.TickCount64));
        Check(made.Blocked && Got(made.Take(),line)==Noted.Done,line);
        return made;
    }
    static void Leave(Pending pending,[CallerLineNumber] int line=0) {
        pending.Dispose();
        Check(pending.Released.Wait(5000) && pending.Blocked,line);
    }
    // What the next one finds, with nothing in its way.
    static bool Alarmed(string folder,[CallerLineNumber] int line=0) {
        byte[] before=On(folder);
        var next=Taken(folder,out var bench,null,line);
        var seen=Got(next.See(),line);
        Check(next.Blocked==(seen.Open || seen.Full) && seen.Mark==Convert.ToHexString(SHA256.HashData(before)) && bench.Writes==0,line);
        Leave(next,line);
        Check(Same(On(folder),before),line);
        return seen.Open;
    }
    static Task<Noted> Enter(Pending pending,Life life,Word theirs=Word.Paused) => pending.Register(life.Run,theirs,life.Cage,()=>life.Trusted);
    // First refused, with nothing written. Then the one way back, and a whole run behind it.
    static void Recovers(string folder,Theirs? theirs=null,[CallerLineNumber] int line=0) {
        theirs??=new Theirs();
        int shown=theirs.Shown;
        using var life=new Life();
        byte[] before=On(folder);
        var pending=Taken(folder,out var bench,null,line);
        var seen=Got(pending.See(),line);
        // Refused by this record alone, whatever is said about the supervisor.
        Check(!seen.Open || Got(Enter(pending,life),line)==Noted.Refused,line);
        Check(Got(Enter(pending,life,theirs.Look),line)==Noted.Refused && bench.Writes==0 && Same(On(folder),before),line);
        Check(Got(pending.Clear(seen.Mark,theirs.Ask(),theirs.Present,()=>true),line)==Noted.Done && theirs.Shown==shown+1 && !theirs.Alarm && !pending.Blocked,line);
        Check(Got(Enter(pending,life,theirs.Look),line)==Noted.Done && pending.Blocked,line);
        life.End(line);
        Check(Got(pending.Settle(life.Run),line)==Noted.Done && !pending.Blocked,line);
        Leave(pending,line);
        Check(!Alarmed(folder,line),line);
    }
    // Nothing but a preparation was left. It blocks whoever comes next, and the old offer does
    // not help, though the one who made it still waits for it: nobody is asked, nothing written.
    static void Stuck(string folder,Offer old,Life life,[CallerLineNumber] int line=0) {
        byte[] before=On(folder);
        var pending=Taken(folder,out var bench,null,line);
        var seen=Got(pending.See(),line);
        Check(life.Trusted && life.Cage.Due==0 && seen.Open && pending.Blocked && Got(Enter(pending,life),line)==Noted.Refused && bench.Writes==0 && Same(On(folder),before),line);
        var theirs=Theirs.Holding(old);
        Check(Got(pending.Clear(seen.Mark,old,theirs.Present,()=>true),line)==Noted.Refused && theirs.Shown==0 && pending.Blocked && bench.Writes==0 && Same(On(folder),before),line);
        // It would have been good there. So it was refused here.
        Check(theirs.Present(old).Result.Word==Word.Cleared,line);
        Leave(pending,line);
        Check(Alarmed(folder,line),line);
    }
    // Every other step is refused at once and touches nothing.
    static void Shut(Pending pending,Bench bench,Life life,[CallerLineNumber] int line=0) {
        int writes=bench.Writes;
        var theirs=new Theirs();
        Check(pending.Blocked && Got(pending.See(),line) is {Open:true,Mark:null},line);
        foreach (var asked in new[]{Enter(pending,life),pending.Settle(life.Run),pending.Take(),pending.Clear(new('A',64),theirs.Ask(),theirs.Present,()=>true)}) Check(asked.IsCompleted && asked.Result==Noted.Refused,line);
        Check(bench.Writes==writes && theirs.Shown==0,line);
    }
    // One and the same step on records of their own: "ready" brings it to that point, "act"
    // is the step, and "cuts" says at which call, what is done there and what is left then.
    // "clear" is an alarm here, "theirs" one that only the supervisor has.
    static readonly string[] kinds=["register","settle","clear","theirs"];
    static byte[] Start(string kind) => kind=="clear" ? Open() : Whole();
    static (Pending Pending,Bench Bench,string Folder,Life Life) Ready(string kind,Func<long>? clock=null) {
        var life=new Life();
        string folder=Folder(Start(kind));
        var pending=Taken(folder,out var bench,clock);
        if (kind=="settle") {
            Check(Got(Enter(pending,life))==Noted.Done);
            life.End();
        }
        return (pending,bench,folder,life);
    }
    static Task<Noted> Does(string kind,Pending pending,string folder,Life life,Theirs? theirs=null) {
        if (kind=="register") return Enter(pending,life);
        if (kind=="settle") return pending.Settle(life.Run);
        theirs??=new Theirs {Alarm=true};
        return pending.Clear(Hex(On(folder)),theirs.Ask(),theirs.Present,()=>life.Trusted);
    }
    static int Limit(string kind) => kind is "clear" or "theirs" ? Pending.ClearMs : Pending.DiskMs;
    // The reading that comes last, behind the mark that completes. In front of that mark is
    // the one before it. A registration has one line only.
    static int Back(string kind) => kind switch { "register"=>2,"settle"=>3,_=>4 };
    // Whether the record blocks when a step got as far as this call and not through it.
    static bool Left(string kind,string name,int turn) {
        bool none=name=="begin" || name is "load" or "write" && turn==1;
        bool whole=kind!="register" && (name=="sync" && turn==2 || name=="load" && turn==Back(kind));
        return !whole && !(none && kind!="settle" && kind!="clear");
    }

    static readonly (string Id,string Name,Action Body)[] all=[
        Of("1","registered-and-settled",()=>{
            string folder=Folder();
            byte[] known=[];
            var pending=Taken(folder,out var bench);
            Check(!pending.Blocked && Got(pending.See()) is {Open:false,Full:false,Mark:not null});
            for (int i=0;i<2;i++) {
                using var life=new Life();
                string run=life.Run.ToString("N");
                Check(Got(Enter(pending,life))==Noted.Done);
                byte[] begun=[..known,..Began(run)];
                Check(Same(On(folder),begun) && pending.Blocked && Got(pending.See()).Open);
                // It lives, so it cannot be settled. That spoils nothing.
                Check(Got(pending.Settle(life.Run))==Noted.Refused && Same(On(folder),begun));
                life.End();
                Check(pending.Blocked && Got(pending.Settle(life.Run))==Noted.Done && !pending.Blocked);
                // Two lines, and the number of this request in both. It is the only thing not known here.
                string request=Encoding.ASCII.GetString(On(folder),begun.Length+44,32);
                known=Finished(begun,run,request);
                Check(Same(On(folder),known) && Got(pending.See()) is {Open:false});
            }
            Leave(pending);
            Check(!Alarmed(folder));
        }),
        Of("2","step-throws",()=>{
            // One call of each step does not go through, and everything behind it does.
            foreach (string kind in kinds)
            foreach (var (name,turn) in Steps(kind)) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life) {
                    byte[] before=On(folder);
                    int writes=bench.Writes;
                    bench.At(name,turn,()=>throw new IOException());
                    var said=Got(Does(kind,pending,folder,life));
                    // Nothing was written yet when the first reading failed.
                    bool first=name=="load" && turn==1;
                    Check(said==(first ? Noted.Refused : Noted.Unknown) && (bench.Writes==writes)==(name=="begin" || first));
                    Cases.Until(()=>pending.Idle,5000);
                    bench.Before=_=>{ };
                    Shut(pending,bench,life);
                    Leave(pending);
                    // Without a single byte it is what it was. With a whole mark it is settled, though nobody was told. All else blocks.
                    bool none=first || name=="begin" || name=="write" && turn==1;
                    Check(Alarmed(folder)==Left(kind,name,turn) && Same(On(folder),before)==none);
                }
            }
        }),
        Of("3","read-back-differs",()=>{
            // Every reading behind something that was written. Behind the whole mark the disk has it, and only the answer is lost.
            foreach (string kind in kinds)
            foreach (int turn in Enumerable.Range(2,Back(kind)-1))
            foreach (Func<byte[],byte[]> other in new Func<byte[],byte[]>[]{x=>[..x,(byte)'\n'],x=>x[..^1],x=>[..x[..^2],(byte)(x[^2]^1),x[^1]]}) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life) {
                    int reads=0;
                    bench.Read=x=>++reads==turn ? other(x) : x;
                    Check(Got(Does(kind,pending,folder,life))==Noted.Unknown && reads==turn && pending.Blocked);
                    Leave(pending);
                    Check(Alarmed(folder)==(kind=="register" || turn!=Back(kind)));
                }
            }
        }),
        Of("4","disk-does-not-answer",()=>{
            // All at the same time, since each takes the whole limit. Then the disk comes
            // back, and what it brings is too late.
            using var free=new ManualResetEvent(false);
            var lives=new List<Life>();
            var held=new List<(string Kind,string Name,int Turn,Pending Pending,Bench Bench,string Folder,Life Life,Task<Noted> Task,long At)>();
            foreach (string kind in kinds)
            foreach (var (name,turn) in Steps(kind).Where(x=>x.Name!="begin")) {
                var (pending,bench,folder,life)=Ready(kind);
                lives.Add(life);
                using var there=new ManualResetEvent(false);
                bench.At(name,turn,()=>{ there.Set(); free.WaitOne(60000); });
                long at=Environment.TickCount64; // before the call, whose limit begins inside it
                held.Add((kind,name,turn,pending,bench,folder,life,Does(kind,pending,folder,life),at));
                Check(there.WaitOne(5000)); // it hangs there, and not anywhere else
            }
            string last=Folder();
            var mute=new Bench();
            using var first=new ManualResetEvent(false);
            using var second=new ManualResetEvent(false);
            using var third=new ManualResetEvent(false);
            mute.At("hold",1,()=>{ first.Set(); free.WaitOne(60000); });
            var taking=new Pending(last,mute,()=>Environment.TickCount64);
            var taken=taking.Take();
            Check(first.WaitOne(5000));
            // A look, and a run that is called into question behind its good end.
            string place=Folder(Whole());
            var looking=Taken(place,out var eye);
            eye.At("load",1,()=>{ second.Set(); free.WaitOne(60000); });
            var looked=looking.See();
            Check(second.WaitOne(5000));
            var (again,slow,spot,run)=Ready("settle");
            lives.Add(run);
            Check(Got(again.Settle(run.Run))==Noted.Done && !again.Blocked);
            slow.At("write",1,()=>{ third.Set(); free.WaitOne(60000); });
            var denounced=again.Denounce();
            Check(again.Blocked && third.WaitOne(5000));
            try {
                foreach (var one in held) {
                    int limit=Limit(one.Kind);
                    Check(Got(one.Task)==Noted.Unknown && Environment.TickCount64-one.At>=limit-50);
                    Shut(one.Pending,one.Bench,one.Life);
                    one.Pending.Dispose(); // holds nobody up, and the file is not let go yet
                    Check(!one.Pending.Released.IsCompleted);
                }
                Check(Got(taken)==Noted.Unknown && taking.Blocked);
                taking.Dispose();
                Check(Got(looked) is {Open:true,Mark:null} && looking.Blocked);
                Check(Got(denounced)==Noted.Unknown && again.Blocked);
            } finally { free.Set(); }
            // The look was all that was late there. The block is written all the same, and nobody is told otherwise.
            Leave(looking);
            Leave(again);
            Check(!Alarmed(place) && Alarmed(spot) && denounced.Result==Noted.Unknown);
            Check(taking.Released.Wait(5000) && !Alarmed(last));
            foreach (var one in held) {
                Check(one.Pending.Released.Wait(5000) && one.Task.Result==Noted.Unknown);
                // Nothing begins any more behind the limit, and the last part of a mark is asked about
                // for itself. The one part that the disk had already taken in still gets there.
                bool none=one.Name=="load" && one.Turn==1 && one.Kind is not ("settle" or "clear");
                bool whole=one.Kind!="register" && (one.Name=="write" && one.Turn==4 || one.Name=="sync" && one.Turn==2 || one.Name=="load" && one.Turn==Back(one.Kind));
                Check(Alarmed(one.Folder)==!(none || whole));
            }
            foreach (var life in lives) life.Dispose();
        }),
        Of("5","held-by-another",()=>{
            string folder=Folder(Whole());
            byte[] before=On(folder);
            using var life=new Life();
            string name=Fresh();
            using (var ready=Program.Signal(name))
            using (var go=Program.Signal(name+".go"))
            using (var other=Part("hold",folder,name)) {
                Check(ready.WaitOne(15000));
                var bench=new Bench();
                var pending=new Pending(folder,bench,()=>Environment.TickCount64);
                Check(Got(pending.Take())==Noted.Refused);
                Shut(pending,bench,life);
                Leave(pending);
                go.Set();
                Check(other.WaitForExit(10000) && other.ExitCode==0 && Same(On(folder),before));
            }
            // The refused one does not come back to life. A new one gets it. While it has it, nobody else does, nor is the file replaced.
            var mine=Taken(folder,out _);
            string place=Path.Combine(folder,Pending.Name),copy=place+".copy";
            File.WriteAllBytes(copy,before);
            Check(Got(new Pending(folder).Take())==Noted.Refused && Stays(()=>File.Delete(place)) && Stays(()=>File.Move(place,place+".old")) && Stays(()=>File.Move(copy,place,true)) &&
                Stays(()=>new FileStream(place,FileMode.Open,FileAccess.Write,FileShare.ReadWrite).Dispose()));
            Check(Got(Enter(mine,life))==Noted.Done);
            Leave(mine);
        }),
        Of("6","killed-at-each-step",()=>{
            // The process dies in front of the call, and all that it had started with it. "Open" is
            // what the next one finds. Only a whole mark that completes is settled, and that is so
            // from its last part on, also when nobody was given the answer.
            foreach (var (kind,name,turn,open) in new[]{
                ("register","write",1,false),("register","write",2,true),("register","sync",1,true),("register","load",2,true),("register","end",1,true),
                // The preparation, then the mark.
                ("settle","write",1,true),("settle","write",2,true),("settle","sync",1,true),("settle","load",2,true),
                ("settle","write",3,true),("settle","write",4,true),("settle","sync",2,false),("settle","load",3,false),("settle","end",1,false),
                // "present": the supervisor has not been asked yet. "between": theirs is cleared, and this one is not.
                ("clear","write",1,true),("clear","write",2,true),("clear","sync",1,true),("clear","load",2,true),("clear","present",1,true),("clear","between",1,true),("clear","load",3,true),
                ("clear","write",3,true),("clear","write",4,true),("clear","sync",2,false),("clear","load",4,false),("clear","end",1,false),
                // The same without an alarm here. Before the first byte theirs is still there to block.
                ("theirs","write",1,false),("theirs","write",2,true),("theirs","sync",1,true),("theirs","load",2,true),("theirs","present",1,true),("theirs","between",1,true),("theirs","load",3,true),
                ("theirs","write",3,true),("theirs","write",4,true),("theirs","sync",2,false),("theirs","load",4,false),("theirs","end",1,false)}) {
                string folder=Folder(Start(kind)),lives=Fresh();
                using var child=Part("die",folder,kind,name,turn.ToString(),lives);
                Check(child.WaitForExit(20000) && child.ExitCode==-1);
                Cases.Until(()=>Life.Gone(lives),5000);
                Check(Alarmed(folder)==open);
                if (name is "present" or "between" || open && name=="end") Recovers(folder,new Theirs {Alarm=name=="present"});
            }
            // That signal does tell: as long as such a process lives it is there, though nobody else has it open.
            string known=Fresh();
            using (var there=Program.Signal(known+".in"))
            using (var alone=Part("live",known+".in",known)) {
                Check(there.WaitOne(15000) && !Life.Gone(known) && !alone.HasExited);
                using (var go=Program.Signal(known)) go.Set();
                Check(alone.WaitForExit(10000) && alone.ExitCode==0);
            }
            Cases.Until(()=>Life.Gone(known),5000);
        }),
        Of("7","two-at-once",()=>{
            // In one process, and in two. One gets the record, and registers. The others get nothing.
            string folder=Folder();
            using var life=new Life();
            var many=Enumerable.Range(0,8).Select(_=>new Pending(folder)).ToArray();
            var said=new Noted[many.Length];
            using (var gate=new Barrier(many.Length)) {
                var threads=many.Select((one,i)=>new Thread(()=>{
                    gate.SignalAndWait();
                    said[i]=one.Take().Result;
                    if (said[i]==Noted.Done) said[i]=Enter(one,life).Result;
                }) {IsBackground=true}).ToArray();
                foreach (var thread in threads) thread.Start();
                foreach (var thread in threads) Check(thread.Join(15000));
            }
            Check(said.Count(x=>x==Noted.Done)==1 && said.Count(x=>x==Noted.Refused)==7 && Same(On(folder),Began(life.Run.ToString("N"))));
            foreach (var one in many) Leave(one);
            string shared=Folder(),name=Fresh();
            using var go=Program.Signal(name+".go");
            using var end=Program.Signal(name+".end");
            using var first=Program.Signal(name+".1");
            using var second=Program.Signal(name+".2");
            using var one1=Part("race",shared,name,"1");
            using var one2=Part("race",shared,name,"2");
            Check(first.WaitOne(20000) && second.WaitOne(20000));
            go.Set();
            // The one without it goes by itself. The other one stays until it is told.
            Cases.Until(()=>one1.HasExited || one2.HasExited,15000);
            end.Set();
            Check(one1.WaitForExit(15000) && one2.WaitForExit(15000));
            Check(one1.ExitCode+one2.ExitCode==1 && one1.ExitCode*one2.ExitCode==0 && On(shared).Length==37 && Alarmed(shared));
        }),
        Of("8","two-steps-at-once",()=>{
            // While one step is under way every other one is refused, and so is the same one again.
            foreach (string kind in kinds)
            foreach (int turn in kind=="register" ? new[]{1} : [1,2]) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life)
                using (var there=new ManualResetEvent(false))
                using (var free=new ManualResetEvent(false)) {
                    bench.At("sync",turn,()=>{ there.Set(); free.WaitOne(4000); });
                    var step=Does(kind,pending,folder,life);
                    Check(there.WaitOne(5000) && !step.IsCompleted);
                    Shut(pending,bench,life);
                    free.Set();
                    // It was not disturbed.
                    Check(Got(step)==Noted.Done && pending.Blocked==(kind=="register"));
                    Leave(pending);
                    Check(Alarmed(folder)==(kind=="register"));
                }
            }
        }),
        Of("9","only-this-record",()=>{
            Recovers(Folder(Open()));
            Recovers(Folder(Began(Fresh())));
        }),
        Of("10","only-the-supervisor",()=>{
            Recovers(Folder(Whole()),new Theirs {Alarm=true});
            // The same through a real Knock, and through one whose line fails: then theirs is unknown, and nothing is written here but the preparation.
            using var self=Process.GetCurrentProcess();
            using var life=new Life();
            foreach (byte[] start in new[]{Open(),Whole()})
            foreach (bool fails in new[]{false,true}) {
                string folder=Folder(start);
                byte[] before=On(folder);
                var pending=Taken(folder,out var bench);
                var offer=new Theirs().Ask();
                var wire=new Staged((uint)self.Id,text=>{ var good=Knock.Frame("cleared/"+text.Split('/')[1]); return fails ? good[..^1] : good; });
                var knock=new Knock(self.SafeHandle,wire,()=>Environment.TickCount64);
                Check(Got(pending.Clear(Got(pending.See()).Mark,offer,knock.Present,()=>true))==(fails ? Noted.Unknown : Noted.Done));
                Check(knock.Unsure==fails && wire.Writes==1 && pending.Blocked==fails && bench.Writes==(fails ? 2 : 4) && Same(On(folder),fails ? Meant(before,offer) : Wiped(before,offer)));
                Leave(pending);
                Check(Alarmed(folder)==fails);
                if (fails) Stuck(folder,offer,life);
            }
        }),
        Of("11","damaged",()=>{
            byte[] good=Whole();
            foreach (byte[] bad in new byte[][]{[..good[..^2],(byte)(good[^2]^1),good[^1]],Text("something else\n"),[..good,0,0,0,0],[..good,(byte)'\n'],new byte[64],[0xEF,0xBB,0xBF,..good],
                Finished([..Text("something else\n"),..Began(new('a',32))],new('a',32),new('c',32))}) Recovers(Folder(bad));
        }),
        Of("12","cut-short",()=>{
            byte[] open=Open(),half=Whole();
            Recovers(Folder(open[..^20]));
            Recovers(Folder(half[..^1]));
            Recovers(Folder(half[..50]));
        }),
        Of("13","full",()=>{
            // Settled, and still no other run may begin. A clearing goes through and makes no room: there is no way back in here.
            string folder=Folder(Long(Pending.Brim));
            var pending=Taken(folder,out var quiet);
            var theirs=new Theirs {Alarm=true};
            using (var life=new Life()) {
                byte[] before=On(folder);
                Check(pending.Blocked && Got(pending.See()) is {Open:false,Full:true} && Got(Enter(pending,life))==Noted.Refused && quiet.Writes==0 && Same(On(folder),before));
                var offer=theirs.Ask();
                Check(Got(pending.Clear(Hex(before),offer,theirs.Present,()=>true))==Noted.Done && !theirs.Alarm && Same(On(folder),Wiped(before,offer)));
                before=On(folder);
                int writes=quiet.Writes;
                Check(pending.Blocked && Got(pending.See()) is {Open:false,Full:true} && Got(Enter(pending,life))==Noted.Refused && quiet.Writes==writes && Same(On(folder),before));
            }
            Leave(pending);
            Check(!Alarmed(folder));
            // A line that ends exactly at the limit, and the run ends as well. One byte longer, and it does not begin.
            foreach (int more in new[]{0,1}) {
                string edge=Folder(Long(Pending.Brim-37+more));
                byte[] before=On(edge);
                using var life=new Life();
                var one=Taken(edge,out var bench);
                Check(one.Blocked==(more==1) && Got(one.See()).Full==(more==1));
                Check(Got(Enter(one,life))==(more==0 ? Noted.Done : Noted.Refused) && (bench.Writes==0)==(more==1) && On(edge).Length==(more==0 ? Pending.Brim : before.Length));
                life.End();
                Check(Got(one.Settle(life.Run))==(more==0 ? Noted.Done : Noted.Refused) && one.Blocked && Same(On(edge),before)==(more==1));
                Leave(one);
                Check(!Alarmed(edge));
            }
            // Longer than is ever read: nobody can tell, and it has no name to be cleared by. It stays as it is.
            string over=Folder(new byte[Pending.Most+1]);
            var none=new Pending(over);
            Check(Got(none.Take())==Noted.Refused && Got(none.See()) is {Open:true,Mark:null} && none.Blocked);
            Leave(none);
            Check(On(over).Length==Pending.Most+1);
            // The disk is full: from the second part on of either line nothing is taken any more. Later there is room again.
            foreach (int fits in new[]{1,3}) {
                var (last,shelf,place,run)=Ready("settle");
                using (run) {
                    int writes=0;
                    shelf.Before=name=>{ if (name=="write" && ++writes>fits) throw new IOException(); };
                    Check(Got(Does("settle",last,place,run))==Noted.Unknown);
                    Leave(last);
                    Check(writes==fits+1 && Alarmed(place)); // half a line, and nothing is tried behind it
                    Recovers(place);
                }
            }
        }),
        Of("14","called-into-question",()=>{
            // While a step is under way, at its last reading: it does not become final.
            // The other two have no run of this object to denounce.
            foreach (string kind in new[]{"register","settle"}) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life) {
                    Task<Noted>? denounced=null;
                    bool at=false;
                    bench.At("load",2,()=>{ denounced=pending.Denounce(); at=pending.Blocked; });
                    Check(Got(Does(kind,pending,folder,life))==Noted.Unknown && at && Got(denounced!)==Noted.Done);
                    Cases.Until(()=>pending.Idle,5000);
                    Shut(pending,bench,life);
                    Leave(pending);
                    Check(Alarmed(folder) && Encoding.ASCII.GetString(On(folder)).Contains("\nfail "));
                }
            }
            // Behind a good end. It is known at once, before the disk has answered, and written once.
            var (again,slow,place,run)=Ready("settle");
            using (run)
            using (var free=new ManualResetEvent(false)) {
                Check(Got(again.Settle(run.Run))==Noted.Done && !again.Blocked);
                slow.At("write",1,()=>free.WaitOne(4000));
                var said=again.Denounce();
                Check(again.Blocked && !said.IsCompleted && ReferenceEquals(said,again.Denounce()));
                Check(Got(Enter(again,run))==Noted.Refused);
                free.Set();
                Check(Got(said)==Noted.Done);
                int writes=slow.Writes;
                Check(Got(again.Denounce())==Noted.Done && slow.Writes==writes);
                Leave(again);
                Check(Alarmed(place));
                Recovers(place);
            }
            // Nothing can be read any more, so nobody knows whether the line stands. It is written, and blocks.
            var (blind,dark,spot,last)=Ready("settle");
            using (last) {
                Check(Got(blind.Settle(last.Run))==Noted.Done);
                dark.Before=name=>{ if (name=="load") throw new IOException(); };
                Check(Got(blind.Denounce())==Noted.Unknown && blind.Blocked);
                Leave(blind);
                Check(Alarmed(spot));
            }
            // Nothing can be written any more. This one blocks for good, and says that it does not know. The next one finds the
            // run settled: that is why the caller may not simply go on with another one then.
            var (weak,dead,site,late)=Ready("settle");
            using (late) {
                Check(Got(weak.Settle(late.Run))==Noted.Done);
                byte[] stood=On(site);
                dead.Before=name=>{ if (name=="write") throw new IOException(); };
                Check(Got(weak.Denounce())==Noted.Unknown && weak.Blocked);
                dead.Before=_=>{ };
                Shut(weak,dead,late);
                Leave(weak);
                Check(Same(On(site),stood) && !Alarmed(site));
            }
            // Without a run of its own nothing is written. It blocks all the same.
            string untouched=Folder(Whole());
            byte[] before=On(untouched);
            var idle=Taken(untouched,out var still);
            Check(Got(idle.Denounce())==Noted.Refused && idle.Blocked && still.Writes==0);
            Leave(idle);
            Check(Same(On(untouched),before));
        }),
        Of("15","evidence-goes-away",()=>{
            // Before anything is written, and while the first reading is under way: refused, and it stays open. Behind the
            // preparation: that one stays, and the mark does not come.
            foreach (int turn in new[]{0,1,2})
            foreach (string what in new[]{"disputed","untrusted"}) {
                var (pending,bench,folder,life)=Ready("settle");
                using (life) {
                    byte[] before=On(folder);
                    bool written=turn==2;
                    void Go() { if (what=="disputed") life.Dispute(); else life.Trusted=false; }
                    if (turn>0) bench.At("load",turn,Go); else Go();
                    Check(Got(pending.Settle(life.Run))==(written ? Noted.Unknown : Noted.Refused) && pending.Blocked && Same(On(folder),before)==!written);
                    Leave(pending);
                    Check(Alarmed(folder) && !Marked(folder,before));
                }
            }
            // The same for the old processes: at the first reading, behind the preparation, behind the word of the supervisor, and
            // behind the mark. The last one is on the disk, and only the answer is lost.
            foreach (int turn in new[]{1,2,3,4}) {
                var (pending,bench,folder,life)=Ready("clear");
                using (life) {
                    byte[] before=On(folder);
                    var theirs=new Theirs {Alarm=true};
                    var offer=theirs.Ask();
                    bench.At("load",turn,()=>life.Trusted=false);
                    Check(Got(pending.Clear(Hex(before),offer,theirs.Present,()=>life.Trusted))==(turn==1 ? Noted.Refused : Noted.Unknown) && theirs.Shown==(turn<3 ? 0 : 1) && bench.Writes==(turn switch { 1=>0,4=>4,_=>2 }) && pending.Blocked);
                    Leave(pending);
                    Check(Alarmed(folder)==(turn!=4) && Same(On(folder),turn switch { 1=>before,4=>Wiped(before,offer),_=>Meant(before,offer) }));
                    life.Trusted=true;
                    if (turn is 2 or 3) Stuck(folder,offer,life);
                }
            }
            // A run whose end is not a good one.
            string bad=Folder();
            var one=Taken(bad,out var shelf);
            using (var life=new Life()) {
                Check(Got(Enter(one,life))==Noted.Done);
                Check(Kernel.Real.Kill(life.Cage.Process!));
                Check(life.Cage.Ended.Wait(15000) && life.Cage.Ended.Result.Verdict==Verdict.Unclean);
                int writes=shelf.Writes;
                Check(Got(one.Settle(life.Run))==Noted.Refused && shelf.Writes==writes && one.Blocked);
                // Nor is it cleared by the object that has it.
                var theirs=new Theirs();
                Check(Got(one.Clear(Got(one.See()).Mark,theirs.Ask(),theirs.Present,()=>true))==Noted.Refused && theirs.Shown==0);
            }
            Leave(one);
            Recovers(bad);
        }),
        Of("16","limit-to-the-millisecond",()=>{
            // By a clock that is set by hand while a reading is under way: the one in front of the mark that completes, and the
            // last one. The hand is not moved before the call has come back, and with it the wait for the limit has begun.
            foreach (string kind in kinds)
            foreach (int turn in kind=="register" ? new[]{2} : [Back(kind)-1,Back(kind)])
            foreach (int early in new[]{1,0}) {
                long hand=1000;
                bool came=false;
                var (pending,bench,folder,life)=Ready(kind,()=>Interlocked.Read(ref hand));
                using (life)
                using (var back=new ManualResetEvent(false)) {
                    byte[] before=On(folder);
                    bench.At("load",turn,()=>{ came=back.WaitOne(4000); Interlocked.Exchange(ref hand,1000+Limit(kind)-early); });
                    var step=Does(kind,pending,folder,life);
                    back.Set();
                    var said=Got(step);
                    Check(came); // if not, this machine was too slow to set up the case, and it says nothing about the record
                    Check(said==(early==1 ? Noted.Done : Noted.Unknown));
                    Check(pending.Blocked==(early==0 || kind=="register"));
                    Leave(pending);
                    // Too late for the mark: there is none. Behind it: it stands, and the answer was too late.
                    bool whole=kind!="register" && (early==1 || turn==Back(kind));
                    Check(Alarmed(folder)==!whole && Marked(folder,before)==whole);
                }
            }
            // The time is over before the first byte: then there is none.
            foreach (string kind in kinds) {
                long hand=1000;
                bool came=false;
                var (none,quiet,place,other)=Ready(kind,()=>Interlocked.Read(ref hand));
                using (other)
                using (var back=new ManualResetEvent(false)) {
                    byte[] before=On(place);
                    var theirs=new Theirs();
                    quiet.At("load",1,()=>{ came=back.WaitOne(4000); Interlocked.Exchange(ref hand,1000+Pending.ClearMs); });
                    var step=Does(kind,none,place,other,theirs);
                    back.Set();
                    var said=Got(step);
                    Check(came); // as above
                    Check(said==Noted.Refused && Same(On(place),before) && theirs.Shown==0);
                    Leave(none);
                }
            }
        }),
        Of("17","shown-again",()=>{
            string folder=Folder();
            var pending=Taken(folder,out var bench);
            using var life=new Life();
            using var next=new Life();
            Check(Got(Enter(pending,life))==Noted.Done);
            int writes=bench.Writes;
            // The same run again, and a second one beside it.
            Check(Got(Enter(pending,life))==Noted.Refused && Got(Enter(pending,next))==Noted.Refused);
            life.End();
            // The good end of one run is not that of another.
            Check(Got(pending.Settle(next.Run))==Noted.Refused && Got(pending.Settle(Guid.Empty))==Noted.Refused && bench.Writes==writes);
            Check(Got(pending.Settle(life.Run))==Noted.Done);
            writes=bench.Writes;
            // Settled once. Its number is used up, also with another cage, and so is its cage with another number.
            Check(Got(pending.Settle(life.Run))==Noted.Refused && Got(pending.Register(life.Run,Word.Paused,next.Cage,()=>true))==Noted.Refused);
            Check(Got(pending.Register(Guid.NewGuid(),Word.Paused,life.Cage,()=>true))==Noted.Refused && bench.Writes==writes);
            Leave(pending);
            // The next object knows the number as well, also from half a line that was broken since.
            string half=Folder([..Whole(),..Began(next.Run.ToString("N"))[..^1]]);
            Recovers(half);
            var other=Taken(half,out var none);
            Check(Got(Enter(other,next))==Noted.Refused && none.Writes==0 && !other.Blocked);
            Leave(other);
            var later=Taken(folder,out var shelf);
            Check(Got(later.Register(life.Run,Word.Paused,next.Cage,()=>true))==Noted.Refused && shelf.Writes==0 && !later.Blocked);
            Leave(later);
            // An old click: on another content, and with an offer that was shown before.
            string alarm=Folder(Open());
            var third=Taken(alarm,out var last);
            var theirs=new Theirs {Alarm=true};
            string mark=Got(third.See()).Mark!;
            var offer=theirs.Ask();
            Check(Got(third.Clear(mark,offer,theirs.Present,()=>true))==Noted.Done);
            writes=last.Writes;
            byte[] clean=On(alarm);
            Check(Got(third.Clear(mark,offer,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==1 && last.Writes==writes);
            // On the content of now it is refused here as well. Nothing was given up, so nothing blocks that did not before.
            Check(Got(third.Clear(Got(third.See()).Mark,offer,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==1 && last.Writes==writes && Same(On(alarm),clean) && !third.Blocked);
            // One that was shown behind the back of this record comes as far as the supervisor. That one says no, and what was settled here blocks again.
            offer=theirs.Ask();
            Check(theirs.Present(offer).Result.Word==Word.Cleared);
            Check(Got(third.Clear(Got(third.See()).Mark,offer,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==3 && last.Writes==writes+2 && Same(On(alarm),Meant(clean,offer)) && third.Blocked);
            Leave(third);
            using var fresh=new Life();
            Stuck(alarm,offer,fresh);
            Recovers(alarm,theirs);
        }),
        Of("18","not-allowed-at-all",()=>{
            // Refused before the disk or the supervisor hears of it.
            using var life=new Life();
            string folder=Folder(Open());
            byte[] before=On(folder);
            var pending=Taken(folder,out var bench);
            string mark=Got(pending.See()).Mark!;
            var theirs=new Theirs();
            int calls=0;
            bench.Before=_=>calls++;
            foreach (string? seen in new[]{null,"",mark[1..],mark+"0",mark.ToLowerInvariant(),new string('g',64),mark[1..]+" "}) Check(Got(pending.Clear(seen,theirs.Ask(),theirs.Present,()=>true))==Noted.Refused);
            foreach (int odd in new[]{1,-1,2,int.MaxValue}) Check(Got(pending.Clear(mark,theirs.Ask((Act)odd),theirs.Present,()=>true))==Noted.Refused);
            foreach (string odd in new[]{"","unread\n",mark.ToLowerInvariant(),mark+"\n"}) Check(Got(pending.Clear(mark,new Offer(Act.Clear,Fresh(),true,Fresh(),odd),theirs.Present,()=>true))==Noted.Refused);
            Check(calls==0 && theirs.Shown==0);
            // It is a name, and not this one. That takes a reading.
            foreach (string seen in new[]{new string('0',64)}) Check(Got(pending.Clear(seen,theirs.Ask(),theirs.Present,()=>true))==Noted.Refused && theirs.Shown==0);
            Leave(pending);
            Check(Same(On(folder),before));
            string clean=Folder();
            var other=Taken(clean,out var shelf);
            shelf.Before=_=>calls++;
            calls=0;
            Check(Got(other.Register(Guid.Empty,Word.Paused,life.Cage,()=>true))==Noted.Refused);
            foreach (var word in Enum.GetValues<Word>().Append((Word)(-1)).Append((Word)99)) if (word!=Word.Paused) Check(Got(Enter(other,life,word))==Noted.Refused);
            Check(calls==0 && Got(other.Take())==Noted.Refused && calls==0);
            // A cage in which nothing lives, or whose end has begun, and requests that are in doubt.
            using (var empty=new Stage()) {
                Check(Got(other.Register(Guid.NewGuid(),Word.Paused,empty.Cage,()=>true))==Noted.Refused);
                empty.Cage.Stop();
            }
            Check(Got(other.Register(life.Run,Word.Paused,life.Cage,()=>false))==Noted.Refused && Got(other.Register(life.Run,Word.Paused,life.Cage,()=>throw new InvalidOperationException()))==Noted.Refused);
            life.Cage.Stop();
            Check(Got(Enter(other,life))==Noted.Refused && shelf.Writes==0 && !other.Blocked && On(clean).Length==0);
            Leave(other);
            // Places that are none. Nothing is made there.
            foreach (string place in new[]{"","Scratch",@"\Scratch","C:Scratch"}) try { _=new Pending(place); Check(false); } catch (ArgumentException) { }
            string gone=Path.Combine(Folder(),"none");
            Check(Got(new Pending(gone).Take())==Noted.Refused && !Directory.Exists(gone));
            string taken=Folder();
            Directory.CreateDirectory(Path.Combine(taken,Pending.Name));
            Check(Got(new Pending(taken).Take())==Noted.Refused && Directory.Exists(Path.Combine(taken,Pending.Name)));
            // Nothing before the file is held.
            string early=Folder();
            var first=new Pending(early);
            Check(first.Blocked && Got(first.See()) is {Open:true,Mark:null} && Got(Enter(first,life))==Noted.Refused && !File.Exists(Path.Combine(early,Pending.Name)));
            Leave(first);
            Check(Got(first.Take())==Noted.Refused && !File.Exists(Path.Combine(early,Pending.Name)));
        }),
        Of("19","nobody-can-tell",()=>{
            // What the supervisor says to a clearing. One word counts. Without an answer this object is done with.
            using var life=new Life();
            foreach (var word in Enum.GetValues<Word>()) {
                string folder=Folder(Open());
                byte[] before=On(folder);
                var pending=Taken(folder,out var bench);
                var offer=new Theirs().Ask();
                byte[]? then=null;
                var said=Got(pending.Clear(Got(pending.See()).Mark,offer,_=>{ then=On(folder); return Task.FromResult(new Reply(word)); },()=>true));
                Check(said==(word==Word.Cleared ? Noted.Done : word is Word.Unknown or Word.Dropped ? Noted.Unknown : Noted.Refused));
                // Nothing but the preparation was written here before that word, and nothing at all behind any other.
                Check(Same(then!,Meant(before,offer)) && pending.Blocked==(word!=Word.Cleared) && bench.Writes==(word==Word.Cleared ? 4 : 2) && Same(On(folder),word==Word.Cleared ? Wiped(before,offer) : then!));
                Leave(pending);
                Check(Alarmed(folder)==(word!=Word.Cleared));
                if (word!=Word.Cleared) Stuck(folder,offer,life);
            }
            // It throws, at once or later, or never answers. The old processes: not gone, or nobody knows.
            var asked=new List<(Pending Pending,Bench Bench,string Folder,byte[] Before,Offer Offer,Task<Noted> Task,Noted Said)>();
            foreach (var (present,gone,said) in new (Func<Offer,Task<Reply>>,Func<bool>,Noted)[]{
                (_=>throw new InvalidOperationException(),()=>true,Noted.Unknown),(_=>Task.FromException<Reply>(new IOException()),()=>true,Noted.Unknown),(_=>new TaskCompletionSource<Reply>().Task,()=>true,Noted.Unknown),
                (_=>null!,()=>true,Noted.Unknown),(new Theirs().Present,()=>false,Noted.Refused),(new Theirs().Present,()=>throw new InvalidOperationException(),Noted.Refused)}) {
                string folder=Folder(Open());
                var pending=Taken(folder,out var bench);
                var offer=new Theirs().Ask();
                asked.Add((pending,bench,folder,On(folder),offer,pending.Clear(Got(pending.See()).Mark,offer,present,gone),said));
            }
            foreach (var one in asked) {
                // Not even the preparation, if nobody can say that the old processes are gone.
                bool none=one.Said==Noted.Refused;
                Check(Got(one.Task)==one.Said && one.Pending.Blocked && one.Bench.Writes==(none ? 0 : 2) && Same(On(one.Folder),none ? one.Before : Meant(one.Before,one.Offer)));
                Leave(one.Pending);
                Check(Alarmed(one.Folder));
            }
            // A reading that fails once is not forgotten, however the next one turns out.
            string once=Folder();
            var last=Taken(once,out var shelf);
            shelf.At("load",1,()=>throw new IOException());
            Check(Got(last.See()) is {Open:true,Mark:null});
            Shut(last,shelf,life);
            Leave(last);
        }),
        Of("20","let-go-in-the-middle",()=>{
            // Dispose holds nobody up, and nobody is told that what was under way went well. The file is let go behind it.
            foreach (string kind in kinds)
            foreach (int turn in kind=="register" ? new[]{1} : [1,2]) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life)
                using (var there=new ManualResetEvent(false))
                using (var free=new ManualResetEvent(false)) {
                    byte[] before=On(folder);
                    bench.At("sync",turn,()=>{ there.Set(); free.WaitOne(4000); });
                    var step=Does(kind,pending,folder,life);
                    Check(there.WaitOne(5000));
                    var clock=Stopwatch.StartNew();
                    pending.Dispose();
                    pending.Dispose();
                    Check(clock.ElapsedMilliseconds<1000 && !pending.Released.IsCompleted && Got(new Pending(folder).Take())==Noted.Refused);
                    free.Set();
                    Check(Got(step)==Noted.Unknown && pending.Released.Wait(5000) && Got(pending.Denounce())==Noted.Refused);
                    // Behind the preparation the mark does not come any more. In the second turn it was there already.
                    Check(Alarmed(folder)==(turn==1) && Marked(folder,before)==(turn==2));
                }
            }
        }),
        Of("21","read-to-the-letter",()=>{
            // Every beginning of a good record, and every byte of it changed.
            var offer=new Theirs().Ask();
            byte[] one=Whole(),open=[..one,..Began(Fresh())],two=Wiped(open,offer),three=[..two,..Began(new('7',32))],good=Finished(three,new('7',32),Fresh());
            var ends=new[]{0,one.Length,two.Length,good.Length};
            for (int at=0;at<=good.Length;at++) Check(Pending.Settled(good[..at])==ends.Contains(at));
            for (int at=0;at<good.Length;at++) {
                byte[] bad=[..good];
                bad[at]^=1;
                Check(!Pending.Settled(bad));
            }
            string run=new('a',32),other=new('b',32),request=new('c',32),third=new('d',32);
            byte[] first=Began(run),begun=Closed(first,"ready done "+run+" "+request);
            string length=" "+begun.Length+" ",seal=Encoding.ASCII.GetString(Closed(begun,"done "+run+" "+request)[begun.Length..]);
            Check(Pending.Settled([..begun,..Text(seal)]) && !Pending.Settled(begun));
            foreach (string bad in new[]{seal.Replace(length," 0"+begun.Length+" "),seal.Replace(length," +"+begun.Length+" "),seal.ToLowerInvariant(),seal[..^1],seal[..^1]+"\r\n",seal+"\n",seal+"fail "+run+"\n",seal+seal,seal.Replace(run,other),
                seal.Replace(request,third),seal.Replace(" "+request,""),seal.Replace("done "+run,"done"),seal.Replace("done","stopped"),"\n"+seal,""}) Check(bad!=seal && !Pending.Settled([..begun,..Text(bad)]));
            // The preparation has to be there, to the letter, for this very mark and directly in front of it.
            byte[] Behind(byte[] before,string ready,string mark) => Closed(Closed(before,ready),mark);
            string mine="done "+run+" "+request,theirs="cleared "+new string('A',64),shown=" "+new string('B',64);
            Check(Pending.Settled(Behind(first,"ready "+mine,mine)) && Pending.Settled(Behind(first,"ready "+theirs+shown,theirs)) && Pending.Settled(Behind(first,"ready "+theirs+" unread",theirs)) && Pending.Settled(Behind([],"ready "+theirs+shown,theirs)));
            foreach (var (ready,mark) in new[]{("ready "+mine,"done "+run+" "+third),("ready done "+other+" "+request,"done "+other+" "+request),("ready done "+run+" "+request.ToUpperInvariant(),"done "+run+" "+request.ToUpperInvariant()),
                ("ready done "+run,"done "+run),("ready  "+mine,mine),("Ready "+mine,mine),("ready "+mine+" ",mine),("ready "+mine,theirs),("ready "+theirs+shown,mine),("ready "+theirs,theirs),("ready "+theirs+" read",theirs),
                ("ready "+theirs+shown,theirs+shown),("ready "+theirs+shown,"cleared "+new string('C',64)),("ready "+theirs.ToLowerInvariant()+shown,theirs.ToLowerInvariant()),("ready "+theirs+shown.ToLowerInvariant(),theirs)}) Check(!Pending.Settled(Behind(first,ready,mark)));
            foreach (byte[] bad in new byte[][]{Closed(first,"done "+run),Closed(first,mine),Closed(first,theirs),Closed(first,"cleared"),Closed([..begun,..Began(other)],mine),Closed(Closed(begun,"ready "+theirs+shown),mine),
                Closed(Closed(first,"ready "+mine)[..^1],mine),Behind([],"ready "+mine,mine),Closed(Behind(first,"ready "+mine,mine),mine)}) Check(!Pending.Settled(bad));
            // A run behind something that is open is no run that can be done. Only the user ends that.
            foreach (byte[] before in new byte[][]{Text("x\n"),first,begun,Text("run "+new string('A',32)+"\n")}) {
                byte[] on=[..before,..Began(other)];
                Check(!Pending.Settled(Finished(on,other,request)) && Pending.Settled(Wiped(on,offer)));
            }
            // The lines of the supervisor's ledger mean nothing here.
            byte[] foreign=Text("open "+run+"\n");
            Check(!Pending.Settled(foreign) && !Pending.Settled(Closed(foreign,"seal stopped")) && !Pending.Settled(Closed(foreign,"seal cleared")));
        }),
        Of("22","theirs-cleared-and-nobody-told",()=>{
            // Nothing was wrong here, and the only alarm was theirs. It is cleared, and the answer is lost; or nothing was sent;
            // or a new alarm has come up since. Both records look well, and the next object blocks all the same.
            using var life=new Life();
            foreach (string how in new[]{"lost","unsent","again"}) {
                string folder=Folder(Whole());
                byte[] before=On(folder);
                var theirs=new Theirs {Alarm=true};
                var pending=Taken(folder,out var bench);
                var offer=theirs.Ask();
                var said=Got(pending.Clear(Got(pending.See()).Mark,offer,async shown=>{
                    if (how!="unsent") Check((await theirs.Present(shown)).Word==Word.Cleared);
                    return new Reply(how=="unsent" ? Word.Unsent : Word.Unknown);
                },()=>true));
                Check(said==(how=="unsent" ? Noted.Refused : Noted.Unknown) && theirs.Alarm==(how=="unsent") && pending.Blocked && bench.Writes==2);
                Leave(pending);
                Check(Same(On(folder),Meant(before,offer)));
                Stuck(folder,offer,life);
                if (how=="again") theirs.Change(true);
                Recovers(folder,theirs);
            }
        }),
        Of("23","last-look-fails",()=>{
            // The preparation stands. In front of the first part of the mark, or of the last one, something does not hold any more.
            foreach (string kind in new[]{"settle","clear","theirs"})
            foreach (string what in new[]{"untrusted","disputed","late","denounced","let-go"})
            foreach (int part in new[]{1,2}) {
                if (what=="disputed" && kind!="settle") continue; // there is no cage in a clearing
                long hand=1000;
                var (pending,bench,folder,life)=Ready(kind,()=>Interlocked.Read(ref hand));
                using (life) {
                    byte[] before=On(folder);
                    int writes=bench.Writes;
                    Action go=what switch {
                        "untrusted"=>()=>life.Trusted=false,
                        "disputed"=>()=>life.Dispute(),
                        "late"=>()=>Interlocked.Exchange(ref hand,1000+Limit(kind)),
                        "denounced"=>()=>pending.Denounce(),
                        _=>pending.Dispose
                    };
                    if (part==1) bench.At("load",Back(kind)-1,go); else bench.At("write",3,go);
                    Check(Got(Does(kind,pending,folder,life))==Noted.Unknown && pending.Blocked);
                    Leave(pending);
                    // A run that was called into question has one line more, in two parts.
                    Check(bench.Writes-writes==1+part+(what=="denounced" && kind=="settle" ? 2 : 0));
                    Check(!Marked(folder,before) && Alarmed(folder));
                    if (what=="untrusted") Recovers(folder);
                }
            }
        }),
        Of("24","behind-the-last-look",()=>{
            // The gap that is left: everything held at the last question, and is lost before the last part is written. This
            // object does not know. For the next one the disk decides.
            foreach (string kind in new[]{"settle","clear","theirs"})
            foreach (string what in new[]{"untrusted","let-go"})
            foreach (bool torn in new[]{false,true}) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life) {
                    byte[] before=On(folder);
                    bench.At("write",4,()=>{
                        if (what=="untrusted") life.Trusted=false; else pending.Dispose();
                        if (torn) throw new IOException();
                    });
                    Check(Got(Does(kind,pending,folder,life))==Noted.Unknown && pending.Blocked);
                    Leave(pending);
                    Check(Marked(folder,before)==!torn && Alarmed(folder)==torn);
                    if (torn) Recovers(folder);
                }
            }
        }),
        Of("25","registered-in-doubt",()=>{
            // Its line is written, and while it is read back the run is no longer what it was. The line stays, and is not settled.
            foreach (string what in new[]{"stopped","over","untrusted","let-go"}) {
                var (pending,bench,folder,life)=Ready("register");
                using (life) {
                    byte[] before=On(folder);
                    bench.At("load",2,()=>{
                        if (what=="stopped") life.Cage.Stop();
                        if (what=="over") life.End();
                        if (what=="untrusted") life.Trusted=false;
                        if (what=="let-go") pending.Dispose();
                    });
                    Check(Got(Enter(pending,life))==Noted.Unknown && pending.Blocked);
                    Leave(pending);
                    Check(Same(On(folder),[..before,..Began(life.Run.ToString("N"))]) && Alarmed(folder));
                    Recovers(folder);
                }
            }
        }),
        Of("26","room-that-is-left",()=>{
            // Registered as late as it may be. While it is open no clearing gets at the room behind it, and it can be settled.
            foreach (bool ends in new[]{true,false}) {
                using var life=new Life();
                string folder=Folder(Long(Pending.Brim-37));
                var pending=Taken(folder,out var bench);
                Check(Got(Enter(pending,life))==Noted.Done && On(folder).Length==Pending.Brim && Got(pending.See()) is {Open:true,Full:true});
                var theirs=new Theirs();
                for (int i=0;i<20;i++) Check(Got(pending.Clear(Got(pending.See()).Mark,theirs.Ask(),theirs.Present,()=>true))==Noted.Refused);
                Check(theirs.Shown==0 && bench.Writes==2 && On(folder).Length==Pending.Brim);
                if (ends) {
                    life.End();
                    Check(Got(pending.Settle(life.Run))==Noted.Done && On(folder).Length==Pending.Brim+Ended && pending.Blocked && Got(pending.See()) is {Open:false,Full:true});
                    Leave(pending);
                    Check(!Alarmed(folder));
                    continue;
                }
                Leave(pending);
                // Nobody has settled it. Clearings that come to nothing use up the room, and then none is begun any more.
                var next=Taken(folder,out var shelf);
                int tries=0;
                for (;tries<20;tries++) {
                    byte[] before=On(folder);
                    var offer=theirs.Ask();
                    Check(Got(next.Clear(Hex(before),offer,_=>Task.FromResult(new Reply(Word.Void)),()=>true))==Noted.Refused && next.Blocked);
                    if (Same(On(folder),before)) break;
                    Check(Same(On(folder),Meant(before,offer)));
                }
                Check(tries==8 && On(folder).Length==Pending.Brim+tries*Prepared && On(folder).Length+Cleared>Pending.Most);
                byte[] rest=On(folder);
                int writes=shelf.Writes;
                Check(Got(next.Clear(Hex(rest),theirs.Ask(),theirs.Present,()=>true))==Noted.Refused && theirs.Shown==0 && Got(next.See()) is {Open:true,Full:true,Mark:not null});
                Check(Got(Enter(next,life))==Noted.Refused && shelf.Writes==writes && Same(On(folder),rest));
                Leave(next);
                Check(Alarmed(folder));
            }
            // The same behind half a line, which takes two bytes more, once.
            {
                string folder=Folder(Filler(Pending.Brim+1)[..^1]);
                var one=Taken(folder,out var bench);
                int tries=0;
                for (;tries<20;tries++) {
                    byte[] before=On(folder);
                    var offer=new Theirs().Ask();
                    Check(Got(one.Clear(Hex(before),offer,_=>Task.FromResult(new Reply(Word.Void)),()=>true))==Noted.Refused && one.Blocked);
                    if (Same(On(folder),before)) break;
                    Check(Same(On(folder),Meant(before,offer)));
                }
                Check(tries==8 && On(folder).Length==Pending.Brim+Gap+tries*Prepared);
                Leave(one);
                Check(Alarmed(folder));
            }
            // A clearing whose last byte is the last one allowed, and one byte more: then not even theirs is asked.
            foreach (int gap in new[]{0,Gap})
            foreach (int more in new[]{0,1}) {
                byte[] start=Filler(Pending.Most-Cleared+more+1-gap);
                string folder=Folder(gap==0 ? start[1..] : start[..^1]);
                byte[] before=On(folder);
                var one=Taken(folder,out var bench);
                var theirs=new Theirs {Alarm=true};
                var offer=theirs.Ask();
                Check(Got(one.Clear(Hex(before),offer,theirs.Present,()=>true))==(more==0 ? Noted.Done : Noted.Refused) && theirs.Alarm==(more==1) && theirs.Shown==1-more && one.Blocked);
                Check(more==0 ? On(folder).Length==Pending.Most && Same(On(folder),Wiped(before,offer)) : bench.Writes==0 && Same(On(folder),before));
                Check(Got(one.See()).Full);
                Leave(one);
                Check(Alarmed(folder)==(more==1));
            }
        }),
        Of("27","what-the-supervisor-asks-for",()=>{
            // Its own four questions, together with the record: the version, the time, the task and whether the offer was shown.
            using var life=new Life();
            foreach (string how in new[]{"in-time","late","version","task","mark","shown"}) {
                string folder=Folder(Open());
                byte[] before=On(folder);
                var theirs=new Theirs {Alarm=true};
                var offer=theirs.Ask();
                if (how=="in-time") theirs.Now=Theirs.GoodMs-1;
                if (how=="late") theirs.Now=Theirs.GoodMs;
                if (how=="version") theirs.Change(true);
                if (how=="task") offer=new Offer(offer.Act,Fresh(),offer.Blocked,offer.Challenge,offer.Mark);
                if (how=="mark") offer=new Offer(offer.Act,offer.Task,offer.Blocked,offer.Challenge,new string('0',64));
                if (how=="shown") Check(theirs.Present(offer).Result.Word==Word.Cleared && !theirs.Alarm);
                bool good=how=="in-time",alarm=theirs.Alarm;
                string version=theirs.Version;
                var pending=Taken(folder,out var bench);
                Check(Got(pending.Clear(Hex(before),offer,theirs.Present,()=>true))==(good ? Noted.Done : Noted.Refused) && pending.Blocked==!good && bench.Writes==(good ? 4 : 2));
                Check(theirs.Alarm==(alarm && !good) && (theirs.Version==version)==!good && Same(On(folder),good ? Wiped(before,offer) : Meant(before,offer)));
                Leave(pending);
                Check(Alarmed(folder)==!good);
                if (good) continue;
                Stuck(folder,offer,life);
                Recovers(folder,theirs);
            }
        }),
        Of("28","one-byte-and-no-more",()=>{
            // Records that lack nothing but their last end of line, one for each kind of line. The first two would be settled with it.
            string run=Fresh();
            var old=new Theirs().Ask();
            byte[] begun=Began(run),done=Finished(begun,run,Fresh());
            var whole=new byte[][]{done,Wiped(done,old),Closed(begun,"ready done "+run+" "+Fresh()),Meant(done,old),[..done,..Text("!\nfail "+Fresh()+"\n")],[..done,..Began(Fresh())]};
            Check(whole.Select(Pending.Settled).SequenceEqual([true,true,false,false,false,false]));
            // Behind each, and behind half of its last line and one byte of it: every first part of all that is ever written.
            foreach (byte[] all in whole) {
                int last=all.AsSpan(0,all.Length-1).LastIndexOf((byte)'\n')+1;
                foreach (int cut in new[]{all.Length-1,(last+all.Length)/2,last+1}) {
                    byte[] tail=all[..cut],clearing=Wiped(tail,new Theirs().Ask())[cut..];
                    Check(!Pending.Settled(tail) && Pending.Settled([..tail,..clearing]));
                    foreach (byte[] line in new[]{clearing[..^1],Text("!\nfail "+Fresh()+"\n"),Began(Fresh())})
                        for (int at=1;at<=line.Length;at++) Check(!Pending.Settled([..tail,..line[..at]]));
                }
            }
            // The same by the record itself, on a disk that takes so much of one write and then fails. Each write of a clearing.
            foreach (byte[] all in whole)
            foreach (var (turn,takes) in new (int,Func<int,int>)[]{(1,_=>1),(1,x=>x/2),(2,_=>1),(2,x=>x-1),(3,_=>1),(3,x=>x/2),(4,_=>1),(4,x=>x-1)}) {
                byte[] tail=all[..^1];
                string folder=Folder(tail);
                var pending=Taken(folder,out var bench);
                var theirs=new Theirs {Alarm=true};
                var offer=theirs.Ask();
                bench.Tear(turn,takes);
                Check(Got(pending.Clear(Hex(tail),offer,theirs.Present,()=>true))==Noted.Unknown && pending.Blocked && bench.Writes==turn && theirs.Shown==(turn<3 ? 0 : 1));
                Leave(pending);
                byte[] now=On(folder);
                Check(now.Length>tail.Length && Same(now,Wiped(tail,offer)[..now.Length]) && Alarmed(folder));
                // The last one lacks nothing but its own end of line. It is broken in turn, and the way back is the same.
                if (turn is 1 or 4) Recovers(folder,theirs);
            }
            // A registration and the end of a run, whose record ends with a whole line.
            foreach (string kind in new[]{"register","settle"})
            foreach (int turn in kind=="register" ? new[]{1,2} : [1,2,3,4])
            foreach (Func<int,int> takes in new Func<int,int>[]{_=>1,x=>x-1}) {
                var (pending,bench,folder,life)=Ready(kind);
                using (life) {
                    int length=On(folder).Length;
                    bench.Tear(turn,takes);
                    Check(Got(Does(kind,pending,folder,life))==Noted.Unknown && pending.Blocked);
                    Leave(pending);
                    Check(On(folder).Length>length && Alarmed(folder));
                }
            }
            // A run is called into question, and the disk has lost the end of the good mark since. Nobody reads it first.
            foreach (bool cleared in new[]{false,true})
            foreach (var (turn,takes) in new (int,Func<int,int>)[]{(0,x=>x),(1,_=>1),(1,x=>x/2),(2,_=>1),(2,x=>x-1)}) {
                var (pending,bench,folder,life)=Ready("settle");
                using (life) {
                    Check(Got(pending.Settle(life.Run))==Noted.Done);
                    if (cleared) Check(Got(Does("clear",pending,folder,life))==Noted.Done);
                    byte[] stood=On(folder);
                    bench.Own!.SetLength(stood.Length-1);
                    Check(Pending.Settled(stood) && !Pending.Settled(On(folder)));
                    bench.Tear(turn,takes);
                    Check(Got(pending.Denounce())==(turn==0 ? Noted.Done : Noted.Unknown) && pending.Blocked);
                    Leave(pending);
                    Check(Same(On(folder)[..stood.Length],[..stood[..^1],(byte)'!']) && Alarmed(folder));
                }
            }
        }),
        Of("29","an-offer-is-good-once",()=>{
            using var life=new Life();
            foreach (byte[] start in new[]{Whole(),Open()}) {
                // It was never sent. The one who made it still waits for it, and it is used up here all the same.
                string folder=Folder(start);
                var theirs=new Theirs {Alarm=true};
                var pending=Taken(folder,out var bench);
                var offer=theirs.Ask();
                Check(Got(pending.Clear(Hex(start),offer,_=>Task.FromResult(new Reply(Word.Unsent)),()=>true))==Noted.Refused && pending.Blocked && bench.Writes==2);
                byte[] stands=On(folder);
                Check(Same(stands,Meant(start,offer)));
                // At once, with a new look at the record. And one that is another object and says the same.
                foreach (var same in new[]{offer,new Offer(offer.Act,offer.Task,offer.Blocked,offer.Challenge,offer.Mark)})
                    Check(Got(pending.Clear(Got(pending.See()).Mark,same,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==0 && theirs.Alarm && pending.Blocked && bench.Writes==2 && Same(On(folder),stands));
                Leave(pending);
                // The next object, and the same supervisor.
                var next=Taken(folder,out var shelf);
                Check(Got(next.Clear(Got(next.See()).Mark,offer,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==0 && theirs.Alarm && next.Blocked && shelf.Writes==0 && Same(On(folder),stands));
                Leave(next);
                Stuck(folder,offer,life);
                Recovers(folder,theirs);
                // Known from the record alone: this offer has never been here before.
                offer=theirs.Ask();
                string written=Folder(Meant(start,offer));
                Stuck(written,offer,life);
                // Known without the record: it took one byte of the preparation, or none, and the number is not there.
                foreach (int bytes in new[]{0,1}) {
                    string bare=Folder(start);
                    var first=Taken(bare,out var disk);
                    offer=theirs.Ask();
                    disk.Tear(1,_=>bytes);
                    Check(Got(first.Clear(Hex(start),offer,theirs.Present,()=>true))==Noted.Unknown);
                    Leave(first);
                    byte[] left=On(bare);
                    int shown=theirs.Shown;
                    var second=Taken(bare,out var quiet);
                    Check(left.Length==start.Length+bytes && Got(second.Clear(Hex(left),offer,theirs.Present,()=>true))==Noted.Refused && theirs.Shown==shown && quiet.Writes==0 && Same(On(bare),left));
                    // A new one from the same supervisor does it.
                    Check(Got(second.Clear(Hex(left),theirs.Ask(),theirs.Present,()=>true))==Noted.Done && theirs.Shown==shown+1 && !second.Blocked);
                    Leave(second);
                    Check(!Alarmed(bare));
                }
            }
        })
    ];
    static (string,string,Action) Of(string id,string name,Action body) => (id,name,body);
    // The calls of each step, in turn.
    static (string Name,int Turn)[] Steps(string kind) => kind switch {
        "register"=>[("begin",1),("load",1),("write",1),("write",2),("sync",1),("load",2)],
        "settle"=>[("begin",1),("load",1),("write",1),("write",2),("sync",1),("load",2),("write",3),("write",4),("sync",2),("load",3)],
        _=>[("begin",1),("load",1),("write",1),("write",2),("sync",1),("load",2),("load",3),("write",3),("write",4),("sync",2),("load",4)]
    };
    // Refused by Windows, one way or the other.
    static bool Stays(Action act) {
        try { act(); return false; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    // This program once more, in one of the parts below.
    static Child Part(string how,string folder,params string[] rest) {
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
        foreach (string one in (string[])["--pend",how,folder,..rest]) start.ArgumentList.Add(one);
        var child=new Child {StartInfo=start};
        Check(child.Start());
        return child;
    }
    internal static int Part(string[] order) {
        switch (order) {
            // Has the record until it is told to let it go.
            case ["hold",var folder,var name]: {
                var pending=Taken(folder,out _);
                Program.Signal(name).Set();
                bool told=Program.Signal(name+".go").WaitOne(30000);
                Leave(pending);
                return told ? 0 : 70;
            }
            // Lives in a cage until it is told to go. It has the signal open before it says so.
            case ["live",var ready,var name]: {
                using var go=Program.Signal(name);
                Program.Signal(ready).Set();
                return go.WaitOne(40000) ? 0 : 9;
            }
            // 0: it has registered. 1: it did not get the record.
            case ["race",var folder,var name,var number]: {
                using var life=new Life();
                var pending=new Pending(folder);
                Program.Signal(name+"."+number).Set();
                if (!Program.Signal(name+".go").WaitOne(30000)) return 71;
                var said=Got(pending.Take());
                if (said==Noted.Refused) return 1;
                if (said!=Noted.Done || Got(Enter(pending,life))!=Noted.Done) return 72;
                return Program.Signal(name+".end").WaitOne(30000) ? 0 : 73;
            }
            // Dies in front of the call it is told, in the middle of one step.
            case ["die",var folder,var kind,var name,var turn,var lives]: {
                using var life=new Life(lives);
                var pending=Taken(folder,out var bench);
                if (kind=="settle") {
                    if (Got(Enter(pending,life))!=Noted.Done) return 74;
                    life.End();
                }
                bench.At(name,int.Parse(turn),Die);
                var theirs=new Theirs {Alarm=true};
                var said=Got(kind is "clear" or "theirs" ? pending.Clear(Hex(On(folder)),theirs.Ask(),offer=>{
                    if (name=="present") Die();
                    var reply=theirs.Present(offer);
                    if (name=="between") Die();
                    return reply;
                },()=>true) : Does(kind,pending,folder,life));
                if (said==Noted.Done && name=="end") Die();
                return 75;
            }
            default: return 8;
        }
    }
    static void Die() {
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
    }

    internal static int Run() {
        int failed=0;
        foreach (var (id,name,body) in all) {
            var clock=Stopwatch.StartNew();
            string result="OK";
            try { body(); }
            catch (Missed miss) { result="FAIL line="+miss.Line; }
            catch (Exception error) { result="FAIL type="+error.GetType().Name+" hr="+error.HResult.ToString("X8"); }
            if (Interlocked.Exchange(ref Child.Stayed,0)!=0 && result=="OK") result="FAIL type=Child hr=00000000";
            if (result!="OK") failed++;
            Console.WriteLine($"CASE {id} {name} {result} ms={clock.ElapsedMilliseconds}");
        }
        Console.WriteLine(failed==0 ? $"PASS {all.Length} pending cases" : $"FAILED {failed} of {all.Length} pending cases");
        return failed==0 ? 0 : 1;
    }
}
