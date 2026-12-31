using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// The door through which the main application reaches this supervisor, and the
// only place where its state lives:
//
//   Paused -> Running -> Stopping -> Sealed
//
// A stop ends the job of the run at once, on the thread that hears it. It asks
// nobody and waits for nothing that is under way.
//
// It exists in memory only, moves forward only, and always begins at Paused.
// One process serves one run, so whatever goes wrong, the next supervisor is
// paused again. The only step to Running is a "resume" from the held parent,
// which sends it when its user asks to go on with this task.
//
// Interface left open, not implemented here: automatic safety checks before
// each action and the approval of one single action. They belong on the host
// side at ObserverHost.Read and at the action itself, next to
// Supervisor.Ready. They must be able to refuse, and must not reach this file.
static partial class Supervisor {
    // From the stop to the proof that nothing is left. One absolute end.
    internal const int StopMs=5000;
    // How long a paused supervisor waits for its user before it leaves.
    internal const int PauseMs=600000;
    // How long a request may take from the offer to its effect.
    internal const int OfferMs=2000;
    // The most one connection may take, the disk included.
    const int AnswerMs=1000;
    const int ShutMs=2000;
    const uint Watch=0x00101000; // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll")] static extern bool GetHandleInformation(nint handle,out uint flags);
    [DllImport("kernel32.dll")] static extern bool SetHandleInformation(nint handle,uint mask,uint flags);
    [DllImport("kernel32.dll")] static extern bool DuplicateHandle(SafeProcessHandle from,nint handle,
        SafeProcessHandle to,out SafeFileHandle copy,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder name,ref uint size);

    // What a process that creates a supervisor hands over: a real handle to
    // itself that can wait and query and nothing else. It goes into the new
    // process through the list of inherited handles, and its number through the
    // environment. "of" stands for another process, in tests of the refusal.
    internal sealed class Bequest : IDisposable {
        readonly SafeFileHandle copy;
        internal Bequest(SafeProcessHandle? of=null) {
            using var self=Process.GetCurrentProcess();
            if (!DuplicateHandle(self.SafeHandle,(of ?? self.SafeHandle).DangerousGetHandle(),self.SafeHandle,out copy,Watch,true,0))
                throw new InvalidOperationException("No handle to hand over");
        }
        internal nint Value => copy.DangerousGetHandle();
        public void Dispose() => copy.Dispose();
    }
    // The process that created this one, by the handle it handed over at that
    // moment. No PID is ever turned into a handle here. The object behind an
    // inherited handle existed when this process was created and has been held
    // ever since, so the PID the kernel recorded then can belong to no other
    // process. A creator that handed nothing over is not known, and without a
    // known creator there is no run.
    internal sealed class Patron : IDisposable {
        internal const string Given="SAMDIVE_PATRON";
        readonly SafeProcessHandle handle;
        internal uint Id { get; }
        internal Patron(SafeProcessHandle handle,uint id) { this.handle=handle; Id=id; }
        internal bool Held => !handle.IsClosed;
        internal bool Alive => !handle.IsClosed && WaitForSingleObject(handle,0)==258;
        internal static Patron? Hold(string image) {
            string? text=Environment.GetEnvironmentVariable(Given);
            Environment.SetEnvironmentVariable(Given,null); // for this process only, once
            return long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out long value) && value>0 ? Adopt((nint)value,image) : null;
        }
        // Closes nothing it refuses.
        internal static Patron? Adopt(nint value,string image) {
            try {
                // Handles opened here are never inheritable, so the mark tells that this one was handed over.
                if (!GetHandleInformation(value,out uint flags) || (flags&1)==0 || !SetHandleInformation(value,1,0)) return null;
                using var view=new SafeProcessHandle(value,false);
                using var self=Process.GetCurrentProcess();
                uint id=ContainedProcess.GetProcessId(view);
                var name=new StringBuilder(1024);
                uint size=1024;
                if (id!=0 && GetProcessTimes(view,out long born,out _,out _,out _) &&
                    GetProcessTimes(self.SafeHandle,out long mine,out _,out _,out _) &&
                    QueryFullProcessImageNameW(view,0,name,ref size) &&
                    Round.Lineage(Round.ParentId(),id,born,mine,name.ToString(),image) && WaitForSingleObject(view,0)==258)
                    return new Patron(new SafeProcessHandle(value,true),id);
            } catch { }
            return null;
        }
        public void Dispose() => handle.Dispose();
    }
    internal static string Address(string service) {
        using var self=Process.GetCurrentProcess();
        Check(GetProcessTimes(self.SafeHandle,out long born,out _,out _,out _));
        return Door.Name(service,checked((uint)self.Id),born);
    }

    // One pipe instance named after this process. The name only says where to
    // knock. Any program of the same user can connect, so every connection is
    // judged by who made it: only the held parent is heard. Everyone else is
    // disconnected without an answer and without any effect.
    //
    // One frame in, one frame out. <n> are 32 hex digits, echoed in the answer:
    //   look/<n>                       paused, blocked, running, stopping or late
    //   stop/<n>                       accepted/<n>/<milliseconds>, once: the job was
    //                                  told to end, and will be seen empty within
    //                                  that time or stand as an alarm. While paused
    //                                  there is no job, and only the record is made
    //   ask/<clear or resume>/<task>/<n>
    //                                  offer/<n>/<state>/<challenge>/<mark>/<milliseconds>
    //   clear/<challenge>/<task>/<mark>
    //                                  cleared, blocked or void. Still paused.
    //   resume/<challenge>/<task>/<mark>
    //                                  resumed, blocked or void
    // The supervisor makes the challenge. It is good for one frame, for this
    // supervisor, this action, this task and exactly this content of the ledger
    // ("mark" is its SHA-256), and for OfferMs. A frame that presents one uses it
    // up, whatever the answer. A new offer replaces the old one, a clear leaves
    // none, and another supervisor never knew it. So a request that was refused,
    // or lost its answer, cannot be sent again: the user has to ask again.
    // The first task asked for is the only one this supervisor serves.
    // Out of turn, every verb is answered with the state and changes nothing.
    internal sealed class Door {
        enum Phase { Paused, Running, Stopping, Sealed }
        sealed record Offer(string Action,string Challenge,string Task,string Mark,long Until);
        readonly NamedPipeServerStream pipe;
        readonly Patron patron;
        readonly Ledger ledger;
        readonly long rest;
        readonly Func<NamedPipeServerStream,CancellationToken,Task> wait;
        readonly CancellationTokenSource life=new(), cut=new();
        readonly TaskCompletionSource<bool> resumed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly object gate=new();
        Task serving=Task.CompletedTask,keeping=Task.CompletedTask;
        Phase phase=Phase.Paused;
        long deadline;
        bool asked;   // the end was a stop, and not a failure
        bool faulted;
        volatile bool talking;
        ContainedProcess? tree;
        bool stuck; // the ledger did not answer in time. Blocked from then on.
        Offer? offer;
        string? task;
        internal static string Name(string service,uint id,long born) => "Samdive."+service+"."+id+"."+born;
        // The caller keeps the patron and the ledger, and closes them after the door.
        internal Door(Patron patron,Ledger ledger,long rest,Func<NamedPipeServerStream,CancellationToken,Task> wait) {
            this.patron=patron;
            this.ledger=ledger;
            this.rest=rest;
            this.wait=wait;
            pipe=new NamedPipeServerStream(Address("Stop"),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        }
        // Before the host is created: from here on a stop ends it. False when a
        // stop, or the end of the listener, came first. Then nothing is created.
        internal bool Own(ContainedProcess tree) {
            lock (gate) {
                this.tree=tree;
                return Runs();
            }
        }
        // Zero until the end has begun. Never moves once set.
        internal long Deadline { get { lock (gate) return deadline; } }
        internal long Limit => Deadline is >0 and var due ? due : long.MaxValue;
        // The end was asked for: by the main application, by the user in the
        // panel, or by the main application being gone.
        internal bool Stopped { get { lock (gate) return asked; } }
        // Cancelled when the end begins, so that nothing goes on being waited for.
        internal CancellationToken Cut => cut.Token;
        // True once the user asked to go on. False when that can no longer happen.
        internal Task<bool> Resumed => resumed.Task;
        internal void Listen() {
            serving=Serve();
            keeping=Keep();
        }
        // The one place where a suspended host starts to run, decided under the
        // same lock as every stop. Either the stop is first and the thread never
        // runs, or the thread is first and the stop ends a running host.
        internal bool Release(Func<bool> thaw) { lock (gate) return Runs() && thaw(); }
        // Inside the lock.
        bool Runs() {
            if (!patron.Alive) Begin(true);
            return phase==Phase.Running;
        }
        // The user stopped the host in its own window.
        internal void Stop() { lock (gate) Begin(true); }
        // The run is over for any other reason. The time to clear up starts
        // here, unless a stop has set it already. Returns its end.
        internal long Finish() { lock (gate) { Begin(false); return deadline; } }
        // Inside the lock. The one place where an end begins and its deadline is
        // set, once. A stop kills the job here and now, whatever the launching
        // thread is doing. An end without a stop leaves that to Drain, which
        // first looks whether anything is left.
        bool Begin(bool stop) {
            if (phase is not (Phase.Paused or Phase.Running)) return false;
            phase=Phase.Stopping;
            asked=stop;
            deadline=now+StopMs;
            _=cut.CancelAsync(); // marked at once, observed elsewhere
            if (stop || faulted) tree?.Strike();
            resumed.TrySetResult(false);
            return true;
        }
        // Inside the lock. A pause that can no longer end in a run.
        void Leave() {
            if (phase!=Phase.Paused) return;
            phase=Phase.Sealed;
            resumed.TrySetResult(false);
        }
        // Everything is judged. From here on every request is answered "late" and
        // has no effect.
        internal void Seal() { lock (gate) phase=Phase.Sealed; }
        // Nobody could stop this run any more, so it ends, and not as a stop.
        void Fail() {
            lock (gate) {
                faulted=true;
                Leave();
                Begin(false);
            }
        }
        async Task Serve() {
            try {
                while (true) {
                    await wait(pipe,life.Token).ConfigureAwait(false);
                    // One caller that hangs up or sends rubbish does not close the door.
                    talking=true;
                    try { await Answer().ConfigureAwait(false); }
                    catch (Exception error) when (!life.IsCancellationRequested &&
                        error is IOException or TimeoutException or OperationCanceledException) { }
                    finally { talking=false; }
                    pipe.Disconnect();
                }
            } catch (OperationCanceledException) when (life.IsCancellationRequested) { }
              // A listener that stops for any other reason can no longer hear a stop.
              catch { Fail(); }
        }
        async Task Answer() {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var id) || id!=patron.Id || !patron.Alive) return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(AnswerMs);
            long until=now+AnswerMs;
            var channel=new Channel(pipe,until,timeout.Token);
            string? reply=await Judge((await channel.Receive().ConfigureAwait(false)).Split('/'),until,timeout.Token).ConfigureAwait(false);
            if (reply==null) return;
            await channel.Send(reply).ConfigureAwait(false);
            // Let the requester read the answer before the instance is recycled.
            try { await pipe.ReadAsync(new byte[1].AsMemory(),timeout.Token).ConfigureAwait(false); }
            catch (IOException) { }
        }
        // The digits to echo, or null for a frame that is no request.
        static string? Echo(string[] part) {
            static bool Digits(string text) => Guid.TryParseExact(text,"N",out _);
            return part switch {
                ["look" or "stop",var n] when Digits(n)=>n,
                ["ask","clear" or "resume",var task,var n] when Digits(task) && Digits(n)=>n,
                ["clear" or "resume",var n,var task,_] when Digits(n) && Digits(task)=>n,
                _=>null
            };
        }
        // Inside the lock. Asked again at every acceptance.
        bool Heard() {
            if (!patron.Alive) return false;
            if (now>=rest) Leave();
            return true;
        }
        // Inside the lock, at the step that takes effect and not before it: what
        // every request must still satisfy. The parent lives, the pause is not
        // over, nobody has stopped, the disk is known, the offer is still good.
        bool Holds(Offer held,long until) =>
            Heard() && phase==Phase.Paused && !stuck && now<until && now<held.Until;
        // The step that ends a block. Called by the ledger, which holds its own
        // lock then. Nothing here takes that one inside this one.
        bool Commit(Offer held,long until,Action step) {
            lock (gate) {
                if (!Holds(held,until)) return false;
                step();
                return true;
            }
        }
        // Inside the lock.
        string Word(bool settled=false) => phase switch {
            Phase.Paused=>settled ? "paused" : "blocked",
            Phase.Running=>"running",
            Phase.Stopping=>"stopping",
            _=>"late"
        };
        // The disk is used between the two locks and never inside one, so a slow
        // disk holds up neither a stop nor the clock. Everything that may have
        // changed meanwhile is asked again afterwards.
        async Task<string?> Judge(string[] part,long until,CancellationToken token) {
            string verb=part[0];
            string? echo=Echo(part);
            bool acting=verb is "clear" or "resume",lame;
            Offer? held=null;
            lock (gate) {
                if (!Heard()) return null;
                // Used up by being presented, before anything else is judged.
                if (acting) { held=offer; offer=null; }
                if (echo==null) return null;
                if (verb=="stop") return Begin(true) ? "accepted/"+echo+"/"+StopMs : Word()+"/"+echo;
                if (phase!=Phase.Paused) return Word()+"/"+echo;
                if (acting && (held==null || held.Action!=verb || held.Challenge!=echo || held.Task!=part[2] ||
                    held.Mark!=part[3] || now>=held.Until)) return "void/"+echo;
                lame=stuck;
            }
            bool done=false;
            (Ledger.Reading Found,string Mark) seen=(Ledger.Reading.Open,Ledger.Unread);
            if (!lame) {
                try {
                    await Task.Run(()=>{
                        if (verb=="clear") done=ledger.Clear(held!.Mark,step=>Commit(held!,until,step));
                        else seen=ledger.See();
                    }).WaitAsync(token).ConfigureAwait(false);
                } catch (OperationCanceledException) {
                    // Nobody knows how it ended. It can no longer be committed.
                    lock (gate) stuck=true;
                    throw;
                }
            }
            lock (gate) {
                // Past "until" nobody is listening any more, so nothing may start.
                if (!Heard() || now>=until) return null;
                bool settled=seen.Found==Ledger.Reading.Settled;
                if (phase!=Phase.Paused || verb=="look") return Word(settled)+"/"+echo;
                if (verb=="clear") return (done ? "cleared/" : now>=held!.Until ? "void/" : "blocked/")+echo;
                if (verb=="ask") {
                    task??=part[2];
                    if (task!=part[2]) return "void/"+echo;
                    offer=new Offer(part[1],Guid.NewGuid().ToString("N"),task,seen.Mark,now+OfferMs);
                    return "offer/"+echo+"/"+Word(settled)+"/"+offer.Challenge+"/"+offer.Mark+"/"+OfferMs;
                }
                return Resume(held!,settled,seen.Mark,until)+"/"+echo;
            }
        }
        // Inside the lock. The only step from paused to running.
        string Resume(Offer held,bool settled,string mark,long until) {
            if (!settled) return "blocked";
            if (mark!=held.Mark || !Holds(held,until)) return "void";
            phase=Phase.Running;
            resumed.TrySetResult(true);
            return "resumed";
        }
        // Watches the parent and the end of the pause. A parent that is gone can
        // no longer stop anything, so its end is a stop.
        async Task Keep() {
            try {
                while (true) {
                    lock (gate) {
                        if (now>=rest) Leave();
                        if (!patron.Alive) Begin(true);
                    }
                    await Task.Delay(50,life.Token).ConfigureAwait(false);
                }
            } catch (OperationCanceledException) { }
        }
        internal async Task Shut() {
            long limit=now+ShutMs;
            lock (gate) {
                Leave();
                phase=Phase.Sealed;
                // Behind an end that ran out, no second end of its own.
                if (deadline!=0) limit=Math.Min(limit,deadline+ShutMs);
            }
            try {
                // An answer that is on its way still goes out. A stop is over so
                // quickly that its own "accepted" may be the one.
                while (talking && now<limit-AnswerMs) await Task.Delay(5).ConfigureAwait(false);
                life.Cancel();
                await Task.WhenAll(serving,keeping).WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1L,limit-now))).ConfigureAwait(false);
            } catch (TimeoutException) { }
            pipe.Dispose();
        }
    }
}
