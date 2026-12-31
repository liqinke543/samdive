using System.Diagnostics;
using System.IO;

namespace Samdive.CrossApp;

// Cases S1 to S20, for the fifth design: a stop ends the whole job at once and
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
    // S19. A stop around the call that creates the host. Wherever it falls, it is
    // one clean stop, and what the launch reports is the stop. Only where the stop
    // fell into the creation is that told as "Coincided", with the failure kept
    // apart. A creation that fails anywhere else stays a failure, with its number.
    static async Task Midway(long end) {
        foreach (string point in points) {
            string folder=Store();
            byte[] before=State(folder);
            int launched=Launches;
            bool judged=false,accepted=false;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
                Judged=(tree,result)=>{
                    Check(result==0);
                    Broken(tree,point);
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Break(plan,point,tree=>{
                Check(!tree.Felled && tree.Attempts==0);
                Check(Ask("stop").GetAwaiter().GetResult()=="accepted/5000" && tree.Felled);
                accepted=true;
            });
            Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==0 && judged && accepted);
            Check(plan.Fault is OperationCanceledException && Launches==launched+1);
            Kept(plan,point);
            Wellformed(before,State(folder),true);
            Check(Peek(folder)==Ledger.Reading.Settled);
        }
        // The controls. A creation that fails by itself: with no termination at all,
        // with one that is refused while it is under way, behind an accepted one that
        // is over, and in front of an accepted one. None of them is told as an end.
        // The stop that was accepted is still a clean stop: nothing ran.
        foreach (string kind in new[]{"alone","refused","after","ahead"}) {
            bool stop=kind!="alone",clean=kind is "after" or "ahead";
            string folder=Store();
            int launched=Launches;
            bool judged=false,tried=false;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
                Denials=kind=="refused" ? 1 : 0,
                Create=(tree,make)=>{
                    void Demand() {
                        Check(tree.Attempts==0 && (tree.Made==null)==(kind!="ahead"));
                        Check(Ask("stop").GetAwaiter().GetResult()=="accepted/5000" && tree.Attempts==1 && tree.Refusals==(clean ? 0 : 1) && tree.Felled==clean);
                    }
                    if (kind=="after") Demand();
                    bool made=tree.Feign(Staged,kind=="refused" ? (Action)Demand : null);
                    if (kind=="ahead") Demand();
                    tried=true;
                    return made;
                },
                Judged=(tree,result)=>{
                    // Before the proof. A stop that was refused fails there, and ends as 5.
                    Check(result==(stop ? 0 : 5) && tree.TreeEmpty && tree.Id==0 && tree.Felled==clean);
                    Check(tree.Attempts==(stop ? 1 : 0) && tree.Refusals==(clean ? 0 : tree.Attempts) && tree.Blows.Length==tree.Attempts);
                    Check(!tree.Crossed && !tree.Torn && tree.Made is {Done:false,Error:Staged,Feigned:true});
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==(clean ? 0 : 5) && judged && tried);
            Check(plan.Fault is LaunchFailure && Launches==launched+1 && Peek(folder)==(clean ? Ledger.Reading.Settled : Ledger.Reading.Open));
            Check(ReferenceEquals(plan.Fault,plan.Unmade) && plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});
        }
    }
    // S20. A record that cannot be written. It is for the log, and comes behind
    // everything that decides: the count of a refusal stands, a created process
    // is owned and is ended and waited for by its handle, and a record with a
    // hole in it is evidence of nothing.
    static async Task Unwritten(long end) {
        {
            // A stop that is refused while the creation is under way, and the record
            // of that termination fails. The refusal counts all the same, so the
            // empty job is not a clean end.
            string folder=Store();
            byte[] before=State(folder);
            int launched=Launches,flaws=0;
            bool judged=false,tried=false;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
                Denials=1,
                Flaw=kind=>{ if (kind=="blow") { flaws++; throw new OutOfMemoryException(); } },
                Create=(tree,make)=>{
                    bool made=tree.Feign(Staged,()=>{
                        Check(tree.Attempts==0 && !tree.Torn);
                        Check(Ask("stop").GetAwaiter().GetResult()=="accepted/5000" && tree.Attempts==1 && tree.Refusals==1 && !tree.Felled);
                    });
                    tried=true;
                    return made;
                },
                Judged=(tree,result)=>{
                    // Before the proof, which is where the refusal counts.
                    Check(result==0 && tree.TreeEmpty && tree.Id==0 && !tree.Felled);
                    Check(tree.Attempts==1 && tree.Refusals==1 && tree.Torn && tree.Blows.Length==0 && !tree.Crossed);
                    Check(tree.Made is {Done:false,Error:Staged,Feigned:true});
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==5 && judged && tried && flaws==1);
            Check(plan.Fault is LaunchFailure && ReferenceEquals(plan.Fault,plan.Unmade) && Launches==launched+1);
            Check(plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});
            Wellformed(before,State(folder),false,true);
            Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
        }
        {
            // An accepted stop inside the creation, and the record of it fails. What
            // is left is half a record. The stop is clean, by the counts and marks,
            // and the failed creation stays a failure: nothing says that the two met.
            string folder=Store();
            byte[] before=State(folder);
            int launched=Launches;
            bool judged=false,tried=false;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
                Flaw=kind=>{ if (kind=="blow") throw new OutOfMemoryException(); },
                Create=(tree,make)=>{
                    bool made=tree.Feign(Staged,()=>
                        Check(Ask("stop").GetAwaiter().GetResult()=="accepted/5000" && tree.Attempts==1 && tree.Refusals==0 && tree.Felled));
                    tried=true;
                    return made;
                },
                Judged=(tree,result)=>{
                    Check(result==0 && tree.TreeEmpty && tree.Id==0 && tree.Felled && tree.Attempts==1 && tree.Refusals==0);
                    Check(tree.Torn && tree.Blows.Length==0 && !tree.Crossed && tree.Made is {Done:false,Error:Staged,Feigned:true});
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==0 && judged && tried);
            Check(plan.Fault is LaunchFailure && ReferenceEquals(plan.Fault,plan.Unmade) && Launches==launched+1);
            Check(plan.Unmade is {Error:Staged,Crossed:false,HResult:StagedResult,InnerException:null});
            Wellformed(before,State(folder),true);
            Check(Peek(folder)==Ledger.Reading.Settled);
        }
        {
            // A real creation that succeeds, and no record can be written at all. The
            // process is there and is held: it is seen alive, it is ended by the stop,
            // and its end and its exit code are read from its own handle. Nothing is
            // taken from the count alone.
            string folder=Store();
            byte[] before=State(folder);
            int launched=Launches,flaws=0;
            bool judged=false,held=false;
            var plan=new Plan(()=>In(folder),"--tree-halt",Math.Min(end,now+9000)) {
                Flaw=_=>{ flaws++; throw new OutOfMemoryException(); },
                Launched=async tree=>{
                    Check(tree.LiveTree(1) && tree.Id!=0 && !tree.HostExited && tree.Made==null && tree.Torn && tree.Attempts==0);
                    held=true;
                    Check(await Ask("stop")=="accepted/5000");
                },
                Judged=(tree,result)=>{
                    Check(result==0 && tree.TreeEmpty && tree.HostExited && tree.Total()==1 && tree.Ended==ContainedProcess.Forced);
                    Check(tree.Attempts==1 && tree.Refusals==0 && tree.ResumeCalls==1 && tree.Felled);
                    Check(tree.Torn && tree.Made==null && tree.Blows.Length==0 && !tree.Crossed);
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Check(await Scene(plan,async()=>Check(await Ask("resume")=="resumed"))==0 && judged && held && flaws==2);
            Check(plan.Unmade==null && Launches==launched+1);
            Wellformed(before,State(folder),true);
            Check(Peek(folder)==Ledger.Reading.Settled);
        }
        {
            // More terminations than there is room for. The ninth is counted like
            // the others and is on no record, and the record is torn from there on.
            // The one that is accepted behind them ends the job as ever.
            using var tree=await Launch("--tree-stall",Math.Min(end,now+5000));
            Check(tree.Made is {Done:true,Error:0,Feigned:false} && !tree.Torn && tree.Blows.Length==0);
            tree.Denials=99;
            for (int i=1;i<=9;i++) Check(!tree.Strike() && tree.Attempts==i && tree.Refusals==i && tree.Torn==(i==9) && tree.Blows.Length==Math.Min(i,8));
            Check(tree.LiveTree(1) && !tree.Felled && tree.Blows.All(blow=>!blow.Accepted));
            tree.Denials=0;
            Check(tree.Strike() && tree.Felled && tree.Attempts==10 && tree.Refusals==9 && tree.Blows.Length==8 && tree.Torn && !tree.Crossed);
            Check(await tree.Drain(now+2000) && tree.TreeEmpty && tree.Ended==ContainedProcess.Forced && tree.Attempts==10);
        }
    }
    // Not a case: the watch. Real creations with the end let loose around them. The
    // listener fails so many microseconds behind the moment the launching thread is
    // about to call Windows, on a thread of its own, and the door ends the job there
    // and then. Each round says what the two calls did, by the moments taken around
    // them, and what Windows said to the creation. Whether a creation fails when an
    // accepted termination falls into it is what is looked for. It is not required:
    // not seeing it is said and fails nothing.
    //
    // The host is one that never stops anything itself. A round says whether the
    // listener was really made to fail ("armed") and whether the launch really came
    // to the creation ("entered"). Only a round where both are so is judged, and
    // for it the following is required: it is launched once, ends as 5, and stands
    // open. Any other round was not looked at, and fails nothing.
    static readonly int[] gaps={0,200,500,1000,1500,2000,3000,4000,6000,8000,12000,16000};
    // How long a round has to come to its creation, and how long its own thread
    // is waited for behind it. Past the first the listener fails all the same.
    const int LaunchMs=1000,JoinMs=1000;
    sealed record Seen(string Line,bool Sure,bool Held,bool Joined,bool Crossed,bool Unmade);
    static async Task<Seen> Meet(int round,long end) {
        string folder=Store();
        int launched=Launches,heard=0,gap=gaps[round%gaps.Length];
        bool injected=false,entered=false,crossed=false,unmade=false;
        string? told=null;
        var lost=new TaskCompletionSource();
        var near=new ManualResetEventSlim();
        var plan=new Plan(()=>In(folder),"--rogue-still",Math.Min(end,now+LaunchMs)) {
            Listen=async(pipe,token)=>{
                if (heard++<2) { await pipe.WaitForConnectionAsync(token); return; }
                await lost.Task.WaitAsync(token);
                injected=true;
                throw new IOException("injected");
            },
            Create=(tree,make)=>{
                entered=true;
                near.Set();
                return make();
            }
        };
        plan.Judged=(tree,result)=>{
            told=$"result={result} fault={Told(plan.Fault)} kept={Told(plan.Unmade)} resumes={tree.ResumeCalls} {tree.Calls()}";
            crossed=tree.Crossed;
            unmade=tree.Made is {Done:false};
            return Task.CompletedTask;
        };
        var loose=new Thread(()=>{
            try {
                if (near.Wait(LaunchMs)) {
                    long until=Stopwatch.GetTimestamp()+gap*Stopwatch.Frequency/1000000;
                    while (Stopwatch.GetTimestamp()<until) Thread.SpinWait(20);
                }
                lost.TrySetResult();
            } catch { }
        }) {IsBackground=true};
        loose.Start();
        int code=-1;
        bool broken=false;
        try { code=await Run(plan); }
        catch { broken=true; }
        // The thread is waited for, for so long. Only when it is gone is what it
        // waits on given up.
        near.Set();
        bool joined=loose.Join(JoinMs);
        if (joined) near.Dispose();
        bool sure=injected && entered,held=true;
        if (sure) {
            try { held=!broken && code==5 && Launches==launched+1 && told!=null && Peek(folder)==Ledger.Reading.Open; }
            catch { held=false; }
        }
        return new($"WATCH {round} gap={gap} armed={injected} entered={entered} code={code} {told ?? "unjudged"}",
                   sure,held,joined,sure && crossed,sure && unmade);
    }
}
