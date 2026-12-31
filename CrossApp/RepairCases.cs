using System.Diagnostics;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// Cases R1 to R15, for the three rules of the first rework (R16, R17 and R20 are
// in RaceCases.cs, and the ones that went with the ordered stop in Retired):
//  A. a request is good once, and a failure is never forgotten;
//  B. a stop is final, and one absolute end holds for everything after it;
//  C. the parent is known by the handle it handed over, never by its PID.
static partial class Supervisor {
    // Half a line behind a settled run, as a power cut leaves it.
    static string Alarmed() {
        string folder=Store();
        using (var file=new FileStream(StateFile(folder),FileMode.Append)) file.Write(Text("open 12"));
        Check(Peek(folder)==Ledger.Reading.Open);
        return folder;
    }
    static string Knob(Script warden) => Door.Name("Stop",warden.Tree.Id,warden.Tree.Born);
    static Task<string> Order(string verb) => Order(Address("Stop"),verb,(uint)Environment.ProcessId);
    static Task<string> Show(string frame) => Show(Address("Stop"),frame,(uint)Environment.ProcessId);
    // A supervisor in this process that only this script talks to. What goes
    // wrong in the script is not lost in the supervisor.
    static async Task<int> Scene(Plan plan,Func<Task> script,Process? stand=null) {
        Exception? broken=null;
        plan.Hold=_=>stand==null ? Self() : Stand(stand);
        plan.Paused=async()=>{
            try { await script(); }
            catch (Exception error) { broken=error; throw; }
        };
        int code=await Supervise(plan);
        if (broken!=null) throw new InvalidOperationException("The scene did not hold",broken);
        Unspoiled(plan,code);
        return code;
    }
    static async Task Goes(Script warden,string folder,long end) {
        Check(await Tell(warden,"resume")=="resumed");
        Check(await warden.Hear()=="armed" && await warden.Hear()=="launched" && Peek(folder)==Ledger.Reading.Open);
        Check(await Stop(warden)=="accepted/5000");
        await Cleared(warden,folder,end);
    }

    // R1. A slow disk while "resume" is decided. What ran out meanwhile has run
    // out: the pause, the request, the parent, the answer itself.
    static async Task SlowRead(long end) {
        foreach (string gone in new[]{"pause","request","parent","answer"}) {
            string folder=Store();
            byte[] before=State(folder);
            int launched=Launches,delay=0;
            long rest=now+(gone=="pause" ? 1500 : 6000);
            using var helper=gone=="parent" ? Spawn("--tree-unit") : null;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,rest));
            var load=plan.Disk.Load;
            plan.Disk.Load=file=>{
                if (delay>0) {
                    Thread.Sleep(delay);
                    if (helper!=null) { helper.Kill(); helper.WaitForExit(); }
                    delay=0;
                }
                return load(file);
            };
            int code=await Scene(plan,async()=>{
                if (gone=="pause") await Task.Delay((int)Math.Max(1L,rest-600-now));
                string frame=await Order("resume");
                if (gone=="request") await Task.Delay(1500);
                delay=gone switch { "parent"=>50, "answer"=>1600, _=>800 };
                Check(await Show(frame)==gone switch { "pause"=>"late", "request"=>"void", _=>"eof" });
                if (gone is "pause" or "parent") return;
                // The disk does not hold up a stop, and an unknown outcome blocks.
                Check(await Ask("look")==(gone=="answer" ? "blocked" : "paused"));
                if (gone=="answer") Check(await Ask("resume")=="blocked");
                long asked=now;
                Check(await Ask("stop")=="accepted/5000" && now-asked<500);
            },helper);
            Check(code==(gone=="pause" ? 8 : 0) && Launches==launched);
            if (gone=="pause") Check(Same(State(folder),before));
            else OnRecord(before,State(folder),false);
        }
    }
    // The requests come from this process, the life that counts is the helper's.
    static Patron Stand(Process helper) =>
        new(new SafeProcessHandle(helper.SafeHandle.DangerousGetHandle(),false),(uint)Environment.ProcessId);
    // R2. The stop comes first: before the host is created, and between its
    // creation and its first instruction. The thread never runs, and what is left
    // behind is nothing, so the run is closed.
    static async Task StopBefore(long end) {
        foreach (string point in new[]{"created","suspended","orphaned"}) {
            string folder=Store();
            int launched=Launches;
            long asked=0;
            ContainedProcess? kept=null;
            using var helper=point=="orphaned" ? Spawn("--tree-unit") : null;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+6000));
            async Task Halt() {
                asked=now;
                Check(await Ask("stop")=="accepted/5000" && await Ask("resume")=="stopping");
            }
            if (point=="created") plan.Committed=Halt;
            else plan.Suspended=tree=>{
                Check(tree.LiveTree(1) && tree.ResumeCalls==0);
                if (helper==null) Halt().GetAwaiter().GetResult();
                else { asked=now; helper.Kill(); helper.WaitForExit(); }
                kept=tree;
            };
            int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"),helper);
            Check(code==0 && asked!=0 && now-asked<2500 && Peek(folder)==Ledger.Reading.Settled);
            if (point=="created") Check(Launches==launched);
            else Check(Launches==launched+1 && kept is {ResumeCalls:0,Drains:1,Attempts:1,Refusals:0,Cleared:true});
        }
    }
    // R3. The stop arrives while the thread is being resumed. It waits for that
    // one call, and then finds a running host and ends it.
    static async Task StopDuring(long end) {
        string folder=Store();
        Task<string>? asked=null;
        bool early=true,judged=false;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
            Thaw=thaw=>{
                asked=Task.Run(()=>Ask("stop"));
                Thread.Sleep(300);
                early=asked.IsCompleted;
                return thaw();
            },
            Judged=(tree,result)=>{
                Check(result==0 && tree.ResumeCalls==1 && tree.Renewals==0 && tree.Attempts==1 && tree.TreeEmpty);
                judged=true;
                return Task.CompletedTask;
            }
        };
        int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"));
        Check(code==0 && judged && !early && asked!=null && await asked=="accepted/5000");
        Check(Peek(folder)==Ledger.Reading.Settled);
    }
    // R4. The stop comes right behind the resumed thread, before the handshake.
    // No grant ever reaches the host, and nothing resumes again.
    static async Task StopAfter(long end) {
        string folder=Store();
        bool judged=false;
        long asked=0;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
            Running=async tree=>{
                Check(tree.ResumeCalls==1);
                asked=now;
                Check(await Ask("stop")=="accepted/5000" && await Ask("resume")=="stopping");
            },
            Judged=(tree,result)=>{
                Check(result==0 && tree.ResumeCalls==1 && tree.Renewals==0 && tree.Attempts==1 && tree.TreeEmpty);
                judged=true;
                return Task.CompletedTask;
            }
        };
        int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"));
        Check(code==0 && judged && now-asked<5000 && Peek(folder)==Ledger.Reading.Settled);
    }
    // R5. The door never opens. Nobody could stop a run, so there is none.
    static async Task Unopened(long end) {
        foreach (bool alarm in new[]{false,true}) {
            string folder=alarm ? Alarmed() : Store();
            byte[] before=State(folder);
            int launched=Launches;
            bool passed=false;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)) {
                Hold=_=>Self(),
                Listen=(_,_)=>Task.FromException(new IOException("injected")),
                Committed=()=>{ passed=true; return Task.CompletedTask; }
            };
            long start=now;
            Check(await Supervise(plan)==(alarm ? 5 : 8) && now-start<1500);
            Check(!passed && Launches==launched && Same(State(folder),before));
        }
    }
    // R8. Refused because of the alarm, then the alarm is cleared, then the very
    // same frame again: nothing. Neither does one that was made before the clear
    // and never sent. Only a new request starts the run.
    static async Task ReplayRefused(long end) {
        string folder=Alarmed();
        using var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+9000));
        string door=Knob(warden);
        uint id=warden.Tree.Id;
        string refused=await Order(door,"resume",id);
        Check(await Show(door,refused,id)=="blocked" && await Show(door,refused,id)=="void");
        string unsent=await Order(door,"resume",id);
        Check(await Tell(warden,"clear")=="cleared" && Peek(folder)==Ledger.Reading.Settled);
        foreach (string old in new[]{refused,unsent}) Check(await Show(door,old,id)=="void");
        await Task.Delay(200);
        Check(await Tell(warden,"look")=="paused" && warden.Tree.LiveTree(1) && Peek(folder)==Ledger.Reading.Settled);
        await Goes(warden,folder,end);
    }
    // R9. A frame made for one supervisor means nothing to the next one, though
    // parent, task and ledger are the same. Both have this process as real parent.
    static async Task ReplayRestart(long end) {
        string folder=Store();
        string old;
        byte[] before=State(folder);
        using (var first=await Resting(folder,"--tree-halt",Math.Min(end,now+6000))) {
            old=await Order(Knob(first),"resume",first.Tree.Id);
            Check(await Stop(first)=="accepted/5000");
            await Left(first,0,end);
        }
        // The stop went on record. Put back, so that the ledger is the same as well
        // and only the challenge tells the two apart.
        OnRecord(before,State(folder),false);
        File.WriteAllBytes(StateFile(folder),before);
        using var second=await Resting(folder,"--tree-halt",Math.Min(end,now+9000));
        // Also when the second one has an offer of its own for the same task.
        await Order(Knob(second),"resume",second.Tree.Id);
        Check(await Show(Knob(second),old,second.Tree.Id)=="void");
        Check(await Tell(second,"look")=="paused" && second.Tree.LiveTree(1));
        await Goes(second,folder,end);
    }
    // R10. Everything a request is bound to, one at a time. A wrong frame uses the
    // offer up as well. A stranger can neither use it nor use it up.
    static async Task Mismatched(long end) {
        string folder=Store();
        using var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+14000));
        string door=Knob(warden),other=Guid.NewGuid().ToString("N");
        uint id=warden.Tree.Id;
        foreach (int part in new[]{0,1,2,3}) {
            string right=await Order(door,"resume",id);
            string[] wrong=right.Split('/');
            wrong[part]=part switch { 0=>"clear", 3=>new string('0',64), _=>other };
            Check(await Show(door,string.Join("/",wrong),id)=="void" && await Show(door,right,id)=="void");
        }
        Check(await Order(door,"resume",id,other)=="void");
        string late=await Order(door,"resume",id);
        await Task.Delay(2100);
        Check(await Show(door,late,id)=="void");
        // Replaced by a newer one.
        string older=await Order(door,"resume",id);
        await Order(door,"resume",id);
        Check(await Show(door,older,id)=="void");
        Check(await Tell(warden,"look")=="paused" && warden.Tree.LiveTree(1));
        using (var forger=await Script.Start("--tree-forger",Math.Min(end,now+5000))) {
            string stolen=await Order(door,"resume",id);
            await forger.Say(door+"|"+stolen);
            Check(await forger.Hear()=="reply/eof");
            Check(await Tell(warden,"look")=="paused" && await Show(door,stolen,id)=="resumed");
        }
        Check(await warden.Hear()=="armed" && await warden.Hear()=="launched");
        Check(await Stop(warden)=="accepted/5000");
        await Cleared(warden,folder,end);
    }
    // R11. Each step of a clear fails once, and the disk is sound again right
    // after. The answer is "blocked", and so is every new request in this
    // supervisor. The file reads as blocked too, unless the disk also refused
    // the line that says so ("dead").
    static async Task ClearFails(long end) {
        foreach (string step in new[]{"blank","torn","seal","sync","readback","proof","dead"}) {
            string folder=Alarmed();
            byte[] alarm=State(folder);
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000));
            var load=plan.Disk.Load;
            var write=plan.Disk.Write;
            var sync=plan.Disk.Sync;
            int writes=0,reads=0;
            bool fired=false;
            void Fail() { fired=true; throw new IOException("injected"); }
            plan.Disk.Write=(file,bytes)=>{
                writes++;
                if (step=="blank" && writes==1 || step=="torn" && writes==2 || step=="dead" && writes>2) Fail();
                write(file,bytes);
            };
            plan.Disk.Sync=file=>{
                if (step=="seal" && !fired) Fail();
                sync(file);
                if (step is "sync" or "dead" && !fired) Fail();
            };
            plan.Disk.Load=file=>{
                // The first read after the seal, and the one after that.
                if (writes==2 && !fired && ++reads==(step=="readback" ? 1 : step=="proof" ? 2 : 0)) Fail();
                return load(file);
            };
            int launched=Launches;
            int code=await Scene(plan,async()=>{
                Check(await Ask("clear")=="blocked" && fired);
                Check(await Ask("look")=="blocked" && await Ask("resume")=="blocked");
                Check(await Ask("clear")=="blocked" && await Ask("resume")=="blocked");
                Check(await Ask("stop")=="accepted/5000");
            });
            Check(code==5 && Launches==launched);
            byte[] after=State(folder);
            Check(Same(after[..alarm.Length],alarm));
            if (step!="dead") Failed(Unhalted(after));
            Check(Peek(folder)==(step=="dead" ? Ledger.Reading.Settled : Ledger.Reading.Open));
        }
    }
    // R12. One bad read, good ones ever after. An error blocks this supervisor for
    // good. Content that read as an alarm blocks it until that is cleared, and a
    // clear made for what was read then does not cover what stands there now.
    static async Task Misread(long end) {
        foreach (bool error in new[]{true,false}) {
            string folder=Store();
            byte[] before=State(folder);
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000));
            var load=plan.Disk.Load;
            bool once=false;
            plan.Disk.Load=file=>{
                if (!once) return load(file);
                once=false;
                return error ? throw new IOException("injected") : before.Concat(Text("open 12")).ToArray();
            };
            int launched=Launches;
            int code=await Scene(plan,async()=>{
                once=true;
                Check(await Ask("look")=="blocked" && !once);
                Check(await Ask("look")=="blocked" && await Ask("resume")=="blocked");
                if (error) {
                    Check(await Ask("clear")=="blocked" && await Ask("resume")=="blocked");
                    Check(await Ask("stop")=="accepted/5000");
                    return;
                }
                once=true;
                string shown=await Order("clear");
                Check(await Show(shown)=="blocked" && await Ask("resume")=="blocked" && Launches==launched);
                Check(await Ask("clear")=="cleared" && await Ask("look")=="paused" && Same(State(folder),before));
                Check(await Ask("resume")=="resumed");
            });
            Check(code==(error ? 5 : 0) && Launches==launched+(error ? 0 : 1));
            // The file itself was sound all along, and stays so.
            if (error) OnRecord(before,State(folder),false);
        }
    }
    // R13. This process really is the creator, with the right image, PID and
    // times. Unless it hands its handle over, it is not believed, and neither is
    // a handle to anybody else.
    static async Task ParentByHandle(long end) {
        string image=Environment.ProcessPath!;
        string folder=Store();
        byte[] before=State(folder);
        foreach (string host in new[]{"shipped","--rogue-plain"})
            using (var bare=await Script.Start("--tree-warden",Math.Min(end,now+5000),will:()=>null)) {
                await bare.Say(folder+"|"+host+"|run");
                await Left(bare,8,end);
            }
        using (var other=await Script.Start("--tree-other",Math.Min(end,now+6000)))
        using (var misled=await Script.Start("--tree-warden",Math.Min(end,now+5000),will:()=>other.Tree.Mistaken())) {
            await misled.Say(folder+"|--rogue-plain|run");
            await Left(misled,8,end);
        }
        // Control: with the handle, the same order opens the door.
        using (var known=await Resting(folder,"--rogue-plain",Math.Min(end,now+5000))) {
            Check(await Tell(known,"look")=="paused" && await Stop(known)=="accepted/5000");
            await Left(known,0,end);
        }
        OnRecord(before,State(folder),false);
        // Handed over, but not the creator. Then a handle that was not handed over.
        using (var self=new Bequest()) Check(Patron.Adopt(self.Value,image)==null && Patron.Adopt(self.Value,image)==null);
        using var mine=Process.GetCurrentProcess();
        Check(Patron.Adopt(mine.SafeHandle.DangerousGetHandle(),image)==null && !mine.SafeHandle.IsClosed);
        Check(Patron.Adopt((nint)0x7ffffff0,image)==null);
    }
    // R14. The times themselves, as numbers. Every other case takes them from the
    // constants and would follow a change.
    static void Numbers() {
        Check(StopMs==5000 && PauseMs==600000 && OfferMs==2000 && ShutMs==2000 && AnswerMs==1000 && LedgerMs==5000 && LeaseMs==2200);
        Check(BeatMs==250 && Ledger.Most==4194304 && Ledger.Room==1024);
        var keys=new StopKeys();
        Check(!keys.Escape(1000,false) && keys.Escape(1600,false));
        keys=new StopKeys();
        Check(!keys.Escape(1000,false) && !keys.Escape(1601,false));
        long tick=1000;
        var state=new Attention(()=>tick);
        state.Touch();
        tick=3999;
        Check(!state.Free && state.Interrupted);
        tick=4000;
        Check(state.Free && !state.Interrupted);
        state.Stop();
        tick=9000;
        Check(!state.Stop() && state.Stopped && !state.Free);
    }
    // R15. The last size that still runs, and the last alarm that can be cleared.
    static void LastRoom() {
        const int line=86, most=4193280; // a seal over seven digits of bytes, and 4 MiB less 1024
        byte[] Body(int size) {
            byte[] body=new byte[size];
            Array.Fill(body,(byte)'x');
            body[^1]=(byte)'\n';
            return body;
        }
        {
            byte[] body=Body(most-line);
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),body.Concat(Text("seal cleared "+body.Length+" "+
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))+"\n")).ToArray());
            using (var run=new Ledger(In(folder),new Ledger.Disk())) {
                run.Take();
                Check(new FileInfo(StateFile(folder)).Length==most && run.Look()==Ledger.Reading.Settled && run.Begin() && run.Settle());
            }
            // Proven, and now too long for another one.
            Check(Reopen(folder)==Ledger.Reading.Open);
        }
        foreach (int over in new[]{0,1}) {
            byte[] body=Body(most-line+over);
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),body);
            using (var paused=new Ledger(In(folder),new Ledger.Disk())) {
                paused.Take();
                Check(Wipe(paused)==(over==0));
            }
            Check(new FileInfo(StateFile(folder)).Length==(over==0 ? most : body.Length));
            Check(Reopen(folder)==(over==0 ? Ledger.Reading.Settled : Ledger.Reading.Open));
        }
        // Without a line break at the end the seal needs one byte more.
        foreach (int over in new[]{0,1}) {
            byte[] body=Body(most-line-1+over);
            body[^1]=(byte)'x';
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),body);
            using (var paused=new Ledger(In(folder),new Ledger.Disk())) {
                paused.Take();
                Check(Wipe(paused)==(over==0));
            }
            Check(new FileInfo(StateFile(folder)).Length==(over==0 ? most : body.Length));
            Check(Reopen(folder)==(over==0 ? Ledger.Reading.Settled : Ledger.Reading.Open));
        }
    }
}
