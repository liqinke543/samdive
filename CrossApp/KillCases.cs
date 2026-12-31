using System.Diagnostics;
using System.IO;

namespace Samdive.CrossApp;

// Cases S1 to S18, for the fifth design: a stop ends the whole job at once and
// asks nobody. Either the job is then read empty before one absolute end, or
// the run stands as an alarm and blocks.
static partial class Supervisor {
    // The result comes no earlier than a deadline that had to be waited out, and
    // within this of it. A deadline moved by 500 milliseconds falls outside.
    const int StopSlack=400;
    // One stopped run: a single termination, nothing left, one record.
    // "queued": so many events were waiting in the window before the first was handled.
    static async Task Ends(string role,long end,Func<ContainedProcess,Task>? launched=null,Process? stand=null,int queued=0) {
        string folder=Store();
        byte[] before=State(folder);
        bool judged=false;
        Semaphore? lane=null;
        var plan=new Plan(()=>In(folder),role,Math.Min(end,now+9000)) {
            Suspended=tree=>{ if (queued!=0) lane=new Semaphore(0,8,Lane(tree.Key)); },
            Launched=launched,
            Judged=(tree,result)=>{
                Check(result==0 && tree.TreeEmpty && tree.Total()==1 && tree.Ended==ContainedProcess.Forced);
                Check(tree.Attempts==1 && tree.Refusals==0 && tree.ResumeCalls==1);
                judged=true;
                return Task.CompletedTask;
            }
        };
        int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"),stand);
        Check(code==0 && judged && (lane!=null)==(queued!=0));
        using (lane) for (int i=0;lane!=null && i<=queued;i++) Check(lane.WaitOne(0)==(i<queued));
        Wellformed(before,State(folder),true);
        Check(Peek(folder)==Ledger.Reading.Settled);
    }
    // S1. The stop of the main application.
    static Task ByParent(long end) => Ends("--tree-halt",end,async _=>Check(await Ask("stop")=="accepted/5000"));
    // S6. The main application is gone.
    static async Task ByAbsence(long end) {
        using var helper=Spawn("--tree-unit");
        await Ends("--tree-halt",end,_=>{ helper.Kill(); helper.WaitForExit(); return Task.CompletedTask; },helper);
    }
    // S7. Hosts that do not listen, do not answer the handshake, or stand still.
    // Nobody waits for them.
    static async Task Deaf(long end) {
        foreach (string host in new[]{"--rogue-deaf","--rogue-mute","--tree-stall"}) {
            string folder=Store();
            bool bound=host!="--rogue-mute";
            using var warden=await Ward(folder,host,Math.Min(end,now+9000),bound ? "run" : "early",bound);
            long asked=now;
            Check(await Stop(warden)=="accepted/5000");
            await Cleared(warden,folder,end);
            Check(now-asked<2000);
        }
    }
    // S8. The launching thread is busy with a step of its own when the stop
    // comes. The job is empty before that step is done.
    static async Task Busy(long end) {
        string folder=Store();
        bool empty=false,held=false;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
            Running=async tree=>{
                Check(tree.LiveTree(1) && await Ask("stop")=="accepted/5000");
                await Until(()=>tree.TreeEmpty,now+1500);
                Check(tree.Attempts==1 && tree.Drains==0);
                empty=true;
                await Task.Delay(300);
                held=true;
            }
        };
        Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==0 && empty && held);
        Check(Peek(folder)==Ledger.Reading.Settled);
    }
    // Where a run is expected to end with something other than 0, a check that
    // fails in a callback, or in the host, looks like that very end. So each one
    // leaves a mark once it has passed, and the mark is asked for afterwards.

    // A stop that fails: the alarm is on record, in words as well, the next
    // supervisor is blocked, and only a clear and a new request go on from there.
    static async Task Fails(Plan plan,string folder,byte[] before,long end) {
        int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"));
        Check(code==5);
        Wellformed(before,State(folder),false,true);
        Check(Peek(folder)==Ledger.Reading.Open);
        await Rests(folder,Ledger.Reading.Open,end);
        using var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+9000));
        Check(await Tell(warden,"resume")=="blocked" && await Tell(warden,"clear")=="cleared" && await Tell(warden,"look")=="paused");
        await Goes(warden,folder,end);
    }
    // S9. Every termination is refused, for a stop of either side.
    static async Task Denied(long end) {
        foreach (string host in new[]{"--tree-halt","--tree-selfstop"}) {
            string folder=Store();
            byte[] before=State(folder);
            bool judged=false,accepted=host!="--tree-halt";
            var plan=new Plan(()=>In(folder),host,Math.Min(end,now+9000)) {
                Denials=99,
                Launched=accepted ? null : async _=>{
                    Check(await Ask("stop")=="accepted/5000");
                    accepted=true;
                },
                Judged=async (tree,result)=>{
                    Check(result==5 && tree.LiveTree(1) && tree.Attempts==4 && tree.Refusals==4);
                    // A host whose own checks failed would be gone by then.
                    await Task.Delay(1000);
                    Check(tree.LiveTree(1) && tree.Ended==null);
                    judged=true;
                }
            };
            await Fails(plan,folder,before,end);
            Check(judged && accepted);
        }
    }
    // S10. Refused once, and empty in the end. That is no clean stop either.
    static async Task Retried(long end) {
        string folder=Store();
        byte[] before=State(folder);
        bool judged=false,accepted=false;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
            Denials=1,
            Launched=async _=>{
                Check(await Ask("stop")=="accepted/5000");
                accepted=true;
            },
            Judged=(tree,_)=>{
                Check(tree.TreeEmpty && tree.Attempts==2 && tree.Refusals==1);
                judged=true;
                return Task.CompletedTask;
            }
        };
        await Fails(plan,folder,before,end);
        Check(judged && accepted);
    }
    // S11. The count never reads zero. The one deadline runs from the first stop,
    // and a second stop two seconds later does not move it.
    static async Task Uncounted(long end) {
        string folder=Store();
        byte[] before=State(folder);
        bool judged=false;
        long asked=0,heard=0;
        Task<string>? again=null;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+12000)) {
            Tally=count=>Math.Max(count,1u),
            Launched=async _=>{
                asked=now;
                Check(await Ask("stop")=="accepted/5000");
                heard=now;
                again=Task.Run(async()=>{
                    await Task.Delay(2000);
                    string word=await Ask("stop"),digits=Guid.NewGuid().ToString("N");
                    // Nor does a malformed one, which gets no answer.
                    foreach (string bad in new[]{"halt/"+digits,"stop/again"})
                        Check(await Knock(Address("Stop"),bad,(uint)Environment.ProcessId)=="eof");
                    return word;
                });
            },
            Judged=(tree,result)=>{
                // The stop began after "asked" and before "heard".
                Check(now-asked>=5000 && now-heard<5000+StopSlack);
                Check(result==5 && tree.Attempts==1 && tree.Refusals==0);
                judged=true;
                return Task.CompletedTask;
            }
        };
        await Fails(plan,folder,before,end);
        Check(judged && again!=null && await again=="stopping");
    }
    // A door on its own, opened by this process.
    static async Task Opened(string folder,long rest,Func<Door,Task> script) {
        using var ledger=new Ledger(In(folder),new Ledger.Disk());
        ledger.Take();
        using var patron=Self();
        var door=new Door(patron,ledger,rest,(pipe,token)=>pipe.WaitForConnectionAsync(token));
        door.Listen();
        try { await script(door); }
        finally { await door.Shut(); }
    }
    // S12. A stop and the release of a thread at the same moment, many times: in
    // the door and in the host. The thread runs before the stop is registered or
    // not at all, and never after it.
    static async Task Crossing(long end) {
        static void Collide(Action stop,Func<bool> stopped,Func<Func<bool>,bool> release) {
            using var start=new Barrier(2);
            bool over=false,late=false,ran=false;
            var other=new Thread(()=>{ start.SignalAndWait(); stop(); Volatile.Write(ref over,true); });
            other.Start();
            start.SignalAndWait();
            bool told=release(()=>{
                Thread.SpinWait(200);
                // Neither over nor registered, not even behind the thread.
                late=Volatile.Read(ref over) || stopped();
                return ran=true;
            });
            other.Join();
            Check(told==ran && !late && !release(()=>throw new InvalidOperationException()));
        }
        for (int i=0;i<200;i++) {
            var state=new Attention(()=>0);
            Collide(()=>state.Stop(),()=>state.Stopped,state.Release);
        }
        for (int i=0;i<10;i++)
            await Opened(Store(),Math.Min(end,now+6000),async door=>{
                Check(!door.Release(()=>true) && await Ask("resume")=="resumed" && door.Deadline==0);
                Collide(door.Stop,()=>door.Stopped,door.Release);
                Check(door.Stopped && door.Deadline>now);
            });
    }
    // S13. Behind a stop there is no way on. The stopped supervisor resumes
    // nothing, the next one is paused, an old frame is void, and only a new
    // request of the user starts a run.
    static async Task Fresh(long end) {
        string folder=Store(),old;
        using (var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+9000))) {
            old=await Order(Knob(warden),"resume",warden.Tree.Id);
            Check(await Show(Knob(warden),old,warden.Tree.Id)=="resumed");
            Check(await warden.Hear()=="armed" && await warden.Hear()=="launched");
            Check(await Stop(warden)=="accepted/5000");
            await Cleared(warden,folder,end);
        }
        byte[] stopped=State(folder);
        using var next=await Resting(folder,"--tree-halt",Math.Min(end,now+9000));
        Check(await Tell(next,"look")=="paused");
        await Task.Delay(300);
        Check(await Show(Knob(next),old,next.Tree.Id)=="void" && await Tell(next,"look")=="paused");
        Check(next.Tree.LiveTree(1) && Same(State(folder),stopped));
        await Goes(next,folder,end);
    }
    // S14. The supervisor dies between the end of the job and the record of it.
    // Everything is gone, and it still blocks: nobody has said so.
    static async Task Unsealed(long end) {
        string folder=Store();
        using (var warden=await Ward(folder,"--tree-halt",Math.Min(end,now+9000),"hold")) {
            Check(await Stop(warden)=="accepted/5000" && await warden.Hear()=="judged/0");
            Check(warden.Tree.LiveTree(1) && Peek(folder)==Ledger.Reading.Open);
            Check(warden.Tree.CrashOwned());
            await Until(()=>warden.Tree.Crashed && warden.Tree.TreeEmpty,Math.Min(end,now+2400));
            Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0);
        }
        Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
        await Rests(folder,Ledger.Reading.Open,end);
    }
    // S15. The launch comes back only when the five seconds of the stop are over.
    // It gets no time of its own to clear up, and empty by then is too late.
    static async Task Spent(long end) {
        string folder=Store();
        byte[] before=State(folder);
        long heard=0;
        bool judged=false,emptied=false;
        var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
            Suspended=tree=>{
                Check(Ask("stop").GetAwaiter().GetResult()=="accepted/5000");
                heard=now;
                Thread.Sleep(StopMs+50);
                Check(tree.TreeEmpty && tree.Drains==0);
                emptied=true;
            },
            Judged=(tree,result)=>{
                Check(result==5 && tree.TreeEmpty && tree.ResumeCalls==0 && tree.Drains==1 && tree.Attempts==1 && tree.Refusals==0);
                Check(heard!=0 && now-heard<StopMs+50+StopSlack);
                judged=true;
                return Task.CompletedTask;
            }
        };
        int code=await Scene(plan,async()=>Check(await Ask("resume")=="resumed"));
        Check(code==5 && judged && emptied);
        Wellformed(before,State(folder),false,true);
        await Rests(folder,Ledger.Reading.Open,end);
    }
    // S16. The one call that lets the host run hangs, and the lock with it. This
    // supervisor can do nothing any more. It must not say that it stopped, and
    // whoever created it ends it from outside, with all it started. This test
    // stands in for the main application there, which does not exist yet.
    static async Task Stuck(long end) {
        string folder=Store();
        using (var warden=await Ward(folder,"--tree-halt",Math.Min(end,now+12000),"stuck",launched:false)) {
            Check(await warden.Hear()=="thawing" && warden.Tree.LiveTree(2));
            string word="silence";
            try { word=await Stop(warden); }
            catch (Exception error) when (error is OperationCanceledException or TimeoutException) { }
            Check(word is "silence" or "eof" && warden.Tree.LiveTree(2));
            Check(warden.Tree.Strike());
            await Until(()=>warden.Tree.HostExited && warden.Tree.TreeEmpty,Math.Min(end,now+2400));
        }
        Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
        await Rests(folder,Ledger.Reading.Open,end);
    }
    // S17. A count that cannot be read is not zero, though the job is empty.
    static async Task Unreadable(long end) {
        using var tree=await Launch("--tree-stall",Math.Min(end,now+5000));
        tree.Tally=_=>throw new Rejected(Failure.Unproven);
        long start=now;
        Check(!await tree.Drain(start+300) && now-start is >=300 and <700);
        Check(tree.TreeEmpty && tree.Attempts==1 && tree.Refusals==0);
        tree.Tally=count=>count;
        Check(await tree.Drain(now+2000) && tree.Attempts==1);
    }
    // S18. A stop during the pause goes on record, each time, and changes nothing
    // else: what was settled stays settled, an alarm stays an alarm until it is
    // cleared, and a record that fails is an alarm of its own.
    static async Task PausedStop(long end) {
        foreach (bool alarm in new[]{false,true}) {
            string folder=alarm ? Alarmed() : Store();
            var found=alarm ? Ledger.Reading.Open : Ledger.Reading.Settled;
            byte[] before=State(folder);
            using (var warden=await Resting(folder,"--tree-halt",Math.Min(end,now+6000))) {
                Check(await Tell(warden,"look")==(alarm ? "blocked" : "paused"));
                Check(await Stop(warden)=="accepted/5000");
                await Left(warden,alarm ? 5 : 0,end);
            }
            OnRecord(before,State(folder),alarm);
            Check(Peek(folder)==found && Reopen(folder)==found);
            await Rests(folder,found,end);
            if (alarm) {
                using var again=new Ledger(In(folder),new Ledger.Disk());
                again.Take();
                Check(Wipe(again) && again.Look()==Ledger.Reading.Settled);
            }
        }
        foreach (Cut cut in cuts) {
            if (cut is Cut.Hold or Cut.Load) continue;
            string folder=Store();
            byte[] before=State(folder);
            bool fired=false;
            int launched=Launches;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000));
            Break(plan.Disk,cut,false,()=>fired=true);
            Check(await Scene(plan,async()=>Check(await Ask("stop")=="accepted/5000"))==5 && fired && Launches==launched);
            byte[] after=State(folder);
            // Where not a byte could be written, nothing blocks the next start
            // either. Nothing ran, and it is paused like every other.
            if (cut==Cut.Blank) {
                Check(Same(after,before) && Peek(folder)==Ledger.Reading.Settled);
                continue;
            }
            Check(Same(after[..before.Length],before) && Peek(folder)==Ledger.Reading.Open);
            Failed(after);
        }
    }
}
