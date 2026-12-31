using System.IO;

namespace Samdive.CrossApp;

// Cases for the rules of the fourth design: every supervisor starts paused,
// nothing on disk can start a run, alarms only grow, a full stop and an
// interruption are different things, and every wait has one absolute end.
static partial class Supervisor {
    // One supervisor that nobody asks to resume. It answers, stays where it is,
    // launches nothing and changes nothing until it is told to leave. That, and
    // nothing else, then goes on record.
    static async Task Rests(string folder,Ledger.Reading found,long end) {
        string word=found==Ledger.Reading.Open ? "blocked" : "paused";
        byte[] before=State(folder);
        int launched=Launches;
        bool passed=false;
        var resting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run=Supervise(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)) {
            Hold=_=>Self(),
            Paused=()=>{ resting.TrySetResult(); return Task.CompletedTask; },
            Committed=()=>{ passed=true; return Task.CompletedTask; }
        });
        await Task.WhenAny(run,resting.Task);
        Check(!run.IsCompleted && await Ask("look")==word);
        await Task.Delay(40);
        Check(!run.IsCompleted && await Ask("look")==word && Same(State(folder),before));
        Check(await Ask("stop")=="accepted/"+StopMs);
        Check(await run==(found==Ledger.Reading.Open ? 5 : 0));
        Check(!passed && Launches==launched);
        OnRecord(before,State(folder),found==Ledger.Reading.Open);
    }
    // Started by the real parent, in a process of its own.
    static async Task<Script> Resting(string folder,string host,long until) {
        var script=await Script.Start("--tree-warden",until);
        try {
            await script.Say(folder+"|"+host+"|run");
            return script;
        } catch { script.Dispose(); throw; }
    }
    static async Task Left(Script warden,int code,long end) {
        Check(await warden.Hear()=="result/"+code);
        await Until(()=>warden.Tree.Ended==(uint)code && warden.Tree.TreeEmpty,Math.Min(end,now+3000));
        Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0);
    }

    // First start ever, a start after clean runs, and a start after the file was
    // lost: paused. The shipped entry too. Without a request the pause ends by
    // itself, at its limit, and nothing was launched.
    static async Task PausedFirst(long end) {
        await Rests(Store(seeded:false),Ledger.Reading.Settled,end);
        string folder=Store();
        await Rests(folder,Ledger.Reading.Settled,end);
        Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==0);
        await Rests(folder,Ledger.Reading.Settled,end);
        using (var shipped=await Resting(folder,"shipped",Math.Min(end,now+8000))) {
            Check(await Tell(shipped,"look")=="paused");
            await Task.Delay(500);
            Check(await Tell(shipped,"look")=="paused" && shipped.Tree.LiveTree(1));
            Check(await Stop(shipped)=="accepted/"+StopMs);
            await Left(shipped,0,end);
        }
        int launched=Launches;
        byte[] kept=State(folder);
        long start=now;
        Check(await Supervise(new Plan(()=>In(folder),"--rogue-plain",now+400) {Hold=_=>Self()})==8);
        // Nobody stopped anything, so there is nothing to put on record.
        Check(now-start is >=400 and <900 && Launches==launched && Same(State(folder),kept));
        // Nobody could ever resume a supervisor without a parent it knows.
        Check(await Supervise(new Plan(()=>In(folder),"--rogue-plain",now+400) {Hold=_=>null})==8 && Launches==launched);
        File.Delete(StateFile(folder));
        await Rests(folder,Ledger.Reading.Settled,end);
    }
    // Interrupted at every point of both lines a run writes. Whatever was left
    // behind, the restarted supervisor is paused.
    static async Task PausedAfterCut(long end) {
        foreach (bool fatal in new[]{true,false})
            foreach (Cut cut in cuts) {
                if (fatal && cut==Cut.Lied) continue;
                string folder=ArmFault(cut,fatal);
                await Rests(folder,Peek(folder),end);
                if (cut==Cut.Hold) continue;
                folder=ClearFault(cut,fatal);
                await Rests(folder,Peek(folder),end);
            }
    }
    // A supervisor killed while running, and a host that crashed: the next one
    // is paused and blocked. Clearing keeps it paused. Only then does a request
    // of the user start the run.
    static async Task PausedAfterCrash(long end) {
        string folder=Store();
        using (var warden=await Ward(folder,"--tree-tether",Math.Min(end,now+9000))) {
            Check(warden.Tree.CrashOwned());
            await Until(()=>warden.Tree.Crashed && warden.Tree.TreeEmpty,Math.Min(end,now+2400));
        }
        await Rests(folder,Ledger.Reading.Open,end);
        string other=Store();
        bool crashed=false;
        Check(await Run(new Plan(()=>In(other),"--tree-tether",Math.Min(end,now+6000)) {
            Launched=async tree=>{
                Check(tree.CrashOwned());
                await Until(()=>tree.Crashed,Math.Min(end,now+2400));
                crashed=true;
            }
        })==6 && crashed);
        await Rests(other,Ledger.Reading.Open,end);

        byte[] alarm=State(folder);
        using (var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+9000))) {
            Check(await Tell(warden,"resume")=="blocked");
            Check(await Tell(warden,"clear")=="cleared" && Peek(folder)==Ledger.Reading.Settled);
            byte[] cleared=State(folder);
            Check(cleared.Length>alarm.Length && Same(cleared[..alarm.Length],alarm));
            await Task.Delay(300);
            Check(await Tell(warden,"look")=="paused" && warden.Tree.LiveTree(1) && Same(State(folder),cleared));
            Check(await Tell(warden,"resume")=="resumed");
            Check(await warden.Hear()=="armed" && await warden.Hear()=="launched" && Peek(folder)==Ledger.Reading.Open);
            Check(await Stop(warden)=="accepted/"+StopMs);
            await Cleared(warden,folder,end);
        }
        await Rests(folder,Ledger.Reading.Settled,end);
    }
    // Forged content, among it everything an earlier design read as permission,
    // and older copies put back. None of it starts anything.
    static async Task PausedForged(long end) {
        byte[] r3=Text("SAMDIVE-SUPERVISOR-1 cleared 0 "+Guid.NewGuid().ToString("N"));
        r3=Text(System.Text.Encoding.ASCII.GetString(r3)+" "+
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(r3))+"\n");
        foreach (byte[] bytes in new[]{r3,Text("released\n"),Text("resumed\n"),Text("running\n"),new byte[]{1}}) {
            string planted=Store(seeded:false);
            File.WriteAllBytes(StateFile(planted),bytes);
            await Rests(planted,Ledger.Reading.Open,end);
        }
        {
            // The earlier design's own files, both in place.
            string planted=Store(seeded:false);
            foreach (string name in new[]{"supervisor.state","supervisor.witness"})
                File.WriteAllBytes(Path.Combine(In(planted),name),r3);
            await Rests(planted,Ledger.Reading.Settled,end);
        }
        string folder=Store();
        byte[] old=State(folder);
        Check(await Run(new Plan(()=>In(folder),"--rogue-receipt",Math.Min(end,now+6000)))==5);
        byte[] alarm=State(folder);
        // The alarm is rolled away completely. That loses the alarm, not the pause.
        foreach (byte[] back in new[]{old,Array.Empty<byte>()}) {
            File.WriteAllBytes(StateFile(folder),back);
            await Rests(folder,Ledger.Reading.Settled,end);
        }
        // A seal taken from another history does not cover this one.
        int cut=Array.IndexOf(old,(byte)'\n')+1;
        File.WriteAllBytes(StateFile(folder),alarm.Concat(old[cut..]).ToArray());
        await Rests(folder,Ledger.Reading.Open,end);
    }
    // The same image, not the parent: unheard. Then the parent, heard once.
    static async Task ResumeOnce(long end) {
        string folder=Store();
        using var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+9000));
        Check(await Tell(warden,"look")=="paused");
        string door=Door.Name("Stop",warden.Tree.Id,warden.Tree.Born);
        foreach (string verb in new[]{"resume","clear"})
            using (var forger=await Script.Start("--tree-forger",Math.Min(end,now+5000))) {
                await forger.Say(door+"|"+verb+"/"+Guid.NewGuid().ToString("N"));
                Check(await forger.Hear()=="reply/eof");
            }
        // Malformed requests of the parent do nothing either.
        foreach (string bad in new[]{"resume","resume/now","resume/"+Guid.NewGuid().ToString("N")+"/again","run/"+Guid.NewGuid().ToString("N")})
            Check(await Knock(door,bad,warden.Tree.Id)=="eof");
        Check(await Tell(warden,"look")=="paused" && warden.Tree.LiveTree(1));
        Check(await Tell(warden,"resume")=="resumed" && await Tell(warden,"resume")=="running");
        Check(await warden.Hear()=="armed" && await warden.Hear()=="launched");
        Check(await Tell(warden,"clear")=="running" && Peek(folder)==Ledger.Reading.Open);
        Check(await Stop(warden)=="accepted/"+StopMs);
        await Cleared(warden,folder,end);
    }
    // After the verdict a request to resume comes too late for this process.
    static async Task ResumeLate(long end) {
        string folder=Store();
        using var warden=await Ward(folder,"--rogue-plain",Math.Min(end,now+9000),"hold");
        Check(await warden.Hear()=="judged/0");
        Check(await Tell(warden,"resume")=="late" && await Tell(warden,"clear")=="late" && Peek(folder)==Ledger.Reading.Open);
        await warden.Say("go");
        await Cleared(warden,folder,end);
        await Rests(folder,Ledger.Reading.Settled,end);
    }
    // As the user does it: what is shown is what is cleared.
    static bool Wipe(Ledger ledger) => ledger.Clear(ledger.See().Mark);
    // Clearing counts only when it is read back. It adds, and never removes.
    static async Task ClearProven(long end) {
        byte[] broken=State(Store()).Concat(Text("open 12")).ToArray(); // half a line, as a power cut leaves it
        foreach (Cut cut in cuts) {
            if (cut==Cut.Hold) continue;
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),broken);
            var disk=new Ledger.Disk();
            bool fired=false;
            Break(disk,cut,false,()=>fired=true);
            using (var paused=new Ledger(In(folder),disk)) {
                paused.Take();
                Check(!Wipe(paused) && fired);
                // Nor does this instance ever find it settled afterwards.
                Check(paused.Look()==Ledger.Reading.Open && !Wipe(paused) && !paused.Begin());
            }
            byte[] after=State(folder);
            Check(after.Length>=broken.Length && Same(after[..broken.Length],broken));
            // Not one of these was reported as cleared, and none reads as cleared,
            // not even where the whole seal is in the file.
            Check(Peek(folder)==Ledger.Reading.Open);
            using var again=new Ledger(In(folder),new Ledger.Disk());
            again.Take();
            Check(Wipe(again) && again.Look()==Ledger.Reading.Settled);
            Check(Same(State(folder)[..broken.Length],broken));
            byte[] once=State(folder);
            Check(Wipe(again) && Same(State(folder),once));
        }
        {
            // Not in the middle of a run.
            string folder=Store();
            using var run=new Ledger(In(folder),new Ledger.Disk());
            run.Take();
            Check(run.Begin() && !Wipe(run) && run.Look()==Ledger.Reading.Open);
        }
        {
            // Through the door: the write lies, the answer is "blocked", and so is the run.
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),broken);
            bool fired=false;
            int launched=Launches;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)) {
                Hold=_=>Self(),
                Paused=async()=>{
                    Check(await Ask("clear")=="blocked" && await Ask("resume")=="blocked");
                    Check(await Ask("stop")=="accepted/"+StopMs);
                }
            };
            Break(plan.Disk,Cut.Lied,false,()=>fired=true);
            Check(await Supervise(plan)==5 && plan.Fault==null && fired && Launches==launched);
            // The failure is on record, behind everything that was there, and
            // behind it the stop of the pause.
            byte[] after=Unhalted(State(folder));
            string added=System.Text.Encoding.ASCII.GetString(after[broken.Length..]);
            Failed(after);
            Check(Same(after[..broken.Length],broken) && added.Length==39 && added.StartsWith("\nfail ",StringComparison.Ordinal) && Peek(folder)==Ledger.Reading.Open);
        }
    }
    // More than the limit is never read, and blocks.
    static async Task Oversize(long end) {
        foreach (int size in new[]{Ledger.Most-Ledger.Room+1,Ledger.Most+1}) {
            // A seal that covers everything before it. Only the size is wrong.
            byte[] body=new byte[size-86];
            Array.Fill(body,(byte)'x');
            body[^1]=(byte)'\n';
            byte[] whole=body.Concat(Text("seal cleared "+body.Length+" "+
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))+"\n")).ToArray();
            Check(whole.Length==size);
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),whole);
            await Rests(folder,Ledger.Reading.Open,end);
            using var held=new Ledger(In(folder),new Ledger.Disk());
            held.Take();
            Check(!held.Begin() && !Wipe(held) && new FileInfo(StateFile(folder)).Length==size);
        }
    }

    // The two states on their own, on a clock of the test.
    static void Apart() {
        long tick=1000;
        var state=new Attention(()=>tick);
        Check(state.Free && !state.Interrupted && !state.Stopped);
        state.Touch();
        Check(!state.Free && state.Interrupted && !state.Stopped);
        tick+=Attention.QuietMs-1;
        Check(!state.Free && state.Interrupted);
        state.Touch(); // input again: the waiting starts over
        tick+=Attention.QuietMs-1;
        Check(!state.Free && state.Interrupted && !state.Stopped);
        tick++;
        Check(state.Free && !state.Interrupted && !state.Stopped);
        // A stop in the middle of an interruption is a stop, and stays one.
        state.Touch();
        Check(state.Stop() && !state.Stop());
        Check(state.Stopped && !state.Interrupted && !state.Free);
        tick+=10L*Attention.QuietMs;
        Check(state.Stopped && !state.Free);
        state.Touch();
        tick+=10L*Attention.QuietMs;
        Check(state.Stopped && !state.Interrupted && !state.Free);
    }
    // Esc once is input like any other. Twice, in time, by two presses, stops.
    static void Presses() {
        var keys=new StopKeys();
        Check(!keys.Escape(1000,false) && keys.Escape(1000+StopKeys.GapMs,false));
        // The second press was used up.
        Check(!keys.Escape(1100+StopKeys.GapMs,false));
        keys=new StopKeys();
        Check(!keys.Escape(1000,false) && !keys.Escape(1001+StopKeys.GapMs,false) && keys.Escape(1002+StopKeys.GapMs,false));
        keys=new StopKeys();
        Check(!keys.Escape(1000,false) && !keys.Escape(1100,true) && !keys.Escape(1200,true) && keys.Escape(1300,false));
        keys=new StopKeys();
        Check(!keys.Escape(1000,false));
        keys.Other();
        Check(!keys.Escape(1100,false) && keys.Escape(1200,false));
        keys=new StopKeys();
        Check(!keys.Escape(0,false) && keys.Escape(1,false));
    }
    // A real host is interrupted, waits, and goes on in the same run. The
    // supervisor never takes it for a stop.
    static async Task HostInterrupted(long end) {
        string folder=Store();
        bool judged=false;
        long start=now;
        Check(await Run(new Plan(()=>In(folder),"--tree-interrupt",Math.Min(end,now+9000)) {
            Judged=(tree,result)=>{
                Check(result==0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==1 && tree.Renewals>=8);
                judged=true;
                return Task.CompletedTask;
            }
        })==0 && judged && now-start>=Attention.QuietMs);
        Check(Peek(folder)==Ledger.Reading.Settled);
    }
    // The user stops a real host in its own window, with input before and after.
    // The supervisor takes it over, the run ends, and the next one is paused.
    static async Task HostStopped(long end) {
        string folder=Store();
        bool judged=false;
        long start=now;
        Check(await Run(new Plan(()=>In(folder),"--tree-selfstop",Math.Min(end,now+9000)) {
            Judged=(tree,result)=>{
                Check(result==0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==1);
                judged=true;
                return Task.CompletedTask;
            }
        })==0 && judged && now-start<4000);
        await Rests(folder,Ledger.Reading.Settled,end);
    }
    // The application that owns the supervisor is gone. While paused the
    // supervisor leaves. While running that is a stop like any other.
    static async Task Orphaned(long end) {
        foreach (bool running in new[]{false,true}) {
            string folder=Store();
            byte[] before=State(folder);
            using var broker=await Script.Start("--tree-broker",Math.Min(end,now+12000));
            await broker.Say(folder+"|"+(running ? "run" : "pause"));
            Check(await broker.Hear()=="ready" && broker.Tree.LiveTree(running ? 3u : 2u));
            Check(Peek(folder)==(running ? Ledger.Reading.Open : Ledger.Reading.Settled));
            long killed=now;
            Check(broker.Tree.CrashOwned());
            await Until(()=>broker.Tree.Crashed && broker.Tree.TreeEmpty,Math.Min(end,killed+3000));
            Check(broker.Tree.Attempts==0 && broker.Tree.Aborts==0 && Peek(folder)==Ledger.Reading.Settled);
            if (!running) OnRecord(before,State(folder),false);
            await Rests(folder,Ledger.Reading.Settled,end);
        }
    }
    // The handle of the parent is open at the verdict and closed only at the end.
    static async Task ParentHeld(long end) {
        string folder=Store();
        Patron? kept=null;
        bool judged=false;
        var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)) {
            Judged=(_,_)=>{
                Check(kept is {Held:true,Alive:true});
                judged=true;
                return Task.CompletedTask;
            },
            Paused=async()=>Check(await Ask("resume")=="resumed"),
            Hold=_=>kept=Self()
        };
        Check(await Supervise(plan)==0 && judged && kept is {Held:false});
    }
    // An absolute limit that has passed is passed.
    static async Task DrainLimit(long end) {
        using var tree=await Launch("--tree-stall",Math.Min(end,now+5000));
        long start=now;
        Check(!await tree.Drain(start) && now-start<200 && tree.Attempts==0 && tree.LiveTree(1));
        tree.Denials=99;
        Check(!await tree.Drain(start+45) && now-start<400 && tree.LiveTree(1));
        tree.Denials=0;
        Check(await tree.Drain(now+2000) && tree.TreeEmpty);
        // Empty is not enough once the time is over.
        int spent=tree.Attempts;
        Check(!await tree.Drain(now) && tree.TreeEmpty && tree.Attempts==spent);
    }
}
