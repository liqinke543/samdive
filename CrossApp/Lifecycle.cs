using System.Diagnostics;
using System.IO;

namespace Samdive.CrossApp;

// Separate opt-in Windows integration tests. No UIA, desktop or model entry.
sealed class ConfirmationEof : Exception { internal const int Code=42; }

static class Lifecycle {
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Require(bool value) {
        if (!value) throw new InvalidOperationException("lifecycle assertion");
    }
    static void Noop() { }
    internal static Task<int> Peer(string name,long until,bool parent) =>
        Round.Peer(name,until,async (pipe,owner)=>{
            var command=await pipe.Receive();
            if (parent && command=="denied") {
                await NonMember(until,MembershipProbe.DeniedTermination);
                FixtureFault.Reset();
                await pipe.Send("retained");
                return;
            }
            if (parent) {
                Require(command is "parent" or "startup" or "running");
                var inner=new Round(until,9000);
                void Suspended(uint id) {
                    pipe.Send($"{id}/{inner.Cutoff}/startup/suspended").GetAwaiter().GetResult();
                    // The external witness must terminate this parent before resume.
                    Thread.Sleep(12000);
                    throw new TimeoutException();
                }
                await inner.Run<int>("--fixture-peer",Noop,async nested=>{
                    await nested.Send("hang");
                    Require(await nested.Receive()=="ready");
                    await pipe.Send($"{inner.Id}/{inner.Cutoff}/{command}/ready");
                    if (command=="running") {
                        Thread.Sleep(12000);
                        throw new TimeoutException();
                    }
                    Require(command=="parent" && await pipe.Receive()=="exit");
                    Environment.Exit(0);
                    return 1;
                },onSuspended:command=="startup" ? Suspended : null);
                throw new InvalidOperationException();
            }
            switch (command) {
                case "hang":
                case "done-hang":
                    await pipe.Send(command=="hang" ? "ready" : "done");
                    Thread.Sleep(15000);
                    throw new TimeoutException();
                case "ok":
                    await pipe.Send("done");
                    break;
                case "nonzero":
                    await pipe.Send("done");
                    throw new InvalidDataException();
                case "after-ack":
                case "missing":
                case "wrong":
                case "eof":
                case "generic":
                case "oversize":
                    try { await pipe.Send(new string('x',2049)); }
                    catch (SendLength error) when (error.Length==2049) {
                        await pipe.Send("send-limit:2049");
                        if (command=="after-ack") throw new InvalidDataException();
                        string received;
                        try { received=await pipe.Receive(); }
                        catch (EndOfStreamException) when (command=="missing") { throw new ConfirmationEof(); }
                        Require(received=="confirmed");
                        if (command=="eof") return;
                        await pipe.Send($"received:{received}:2049");
                        if (command=="generic") throw new InvalidDataException();
                        return;
                    }
                    break;
                case "early":
                    throw new InvalidDataException();
                case "raw":
                    await pipe.SendBadHeader();
                    Require(await pipe.Receive()=="length rejected");
                    break;
                default: throw new InvalidDataException();
            }
        },fixture:true);

    static async Task Launch(long end,bool membership) {
        var round=new Round(end);
        bool rejected=false;
        try {
            await round.Run<int>("--fixture-peer",Noop,
                _=>throw new Exception("unexpected launch"),failStart:!membership,failMembership:membership);
        } catch (LaunchFailure) when (!membership) { rejected=true; }
          catch (MembershipFailure) when (membership) { rejected=true; }
        var child=round.Child;
        Require(rejected && round.Id==0 && round.Cleared && child.ResumeCalls==0);
        if (membership)
            Require(child.Id!=0 && child.SuspendedProof && child.ExitCode==ContainedProcess.Forced && child.Aborts>0);
        else Require(child.Id==0 && child.ExitCode==null && child.Aborts==0);
    }

    static async Task NonMember(long end,MembershipProbe probe) {
        var round=new Round(end);
        bool confirmed=false;
        try {
            await round.Run<int>("--fixture-peer",Noop,
                _=>throw new Exception("resumed nonmember"),probe:probe);
            throw new Exception("unexpected launch");
        } catch (MembershipFailure) { confirmed=true; }
          catch (Rejected failure) when (failure.Why==Failure.Unproven) { }
        var child=round.Child;
        Require(child.DirectAttempt && child.SuspendedProof && child.ResumeCalls==0 && child.Aborts==0);
        bool valid=probe==MembershipProbe.NonMember;
        Require(confirmed==valid && round.Cleared==valid && child.DirectConfirmed==valid &&
                (valid ? child.ExitCode==ContainedProcess.Forced : child.ExitCode==null));
        if (valid) Require(child.Supervision==null);
        else {
            var watch=child.Supervision ?? throw new InvalidOperationException();
            if (probe==MembershipProbe.DeniedTermination) {
                Require(!await watch.Completion.WaitAsync(TimeSpan.FromSeconds(3)));
                Require(watch.Attempts==3 && !watch.Accepted && ContainedProcess.Outstanding && watch.RetainedExit);
                return;
            }
            Require(await watch.Completion.WaitAsync(TimeSpan.FromSeconds(3)));
            Require(!round.Cleared && !ContainedProcess.Outstanding);
            if (probe==MembershipProbe.DelayedTermination)
                Require(watch.Attempts==2 && watch.Accepted);
        }
    }

    static async Task DelayedCallback(bool deadlineFirst) {
        long now=90;
        using var signals=new RoundSignals(100,()=>Volatile.Read(ref now));
        using var entered=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        var delivered=new TaskCompletionSource<CancellationStamp?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=signals.Token.Register(()=>{
            entered.Set();
            delivered.TrySetResult(release.Wait(3000) ? signals.First : null);
        });
        var expected=deadlineFirst ? new CancellationStamp(AbortSource.Deadline,100)
                                   : new CancellationStamp(AbortSource.Stop,90);
        try {
            Require(!signals.Deadline() && signals.First==null);
            Volatile.Write(ref now,expected.Tick);
            Require(deadlineFirst ? signals.Deadline() : signals.Stop());
            Require(entered.Wait(2000) && signals.First==expected);
            Volatile.Write(ref now,110);
            Require(!(deadlineFirst ? signals.Stop() : signals.Deadline()));
        } finally { release.Set(); }
        var observed=await delivered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Require(observed==expected && signals.First==expected);
    }

    static void InvalidOrder(long descendant) {
        try { ContainedProcess.RequireExitOrder("fixture",100,descendant); }
        catch (ExitOrderFailure error) {
            Require(error.Message.Contains($"parent FILETIME=100, descendant FILETIME={descendant}"));
            return;
        }
        throw new InvalidOperationException();
    }

    static bool SenderProof(bool ack,bool receipt,bool eof,uint? failure) =>
        ack && receipt && eof && failure==null;
    static async Task Protocol(long end,string scenario) {
        var round=new Round(end,5000);
        bool ready=false,done=false,eof=false,badLength=false,ack=false;
        bool sender=scenario is "oversize" or "early" or "after-ack" or "missing" or "wrong" or "eof" or "generic";
        bool receipt=false;
        long stopAt=0;
        Expiry? expired=null;
        uint? nonzero=null;
        try {
            await round.Run<int>("--fixture-peer",Noop,async pipe=>{
                await pipe.Send(scenario is "timeout" or "stop" ? "hang" : scenario);
                string first;
                try {
                    first=await pipe.Receive();
                    if (sender) {
                        Require(first=="send-limit:2049");
                        ack=true;
                        if (scenario is "missing" or "after-ack") { pipe.CloseFixture(); return 0; }
                        await pipe.Send(scenario=="wrong" ? "invalid" : "confirmed");
                        Require(await pipe.Receive()=="received:confirmed:2049");
                        receipt=true;
                        await pipe.Receive();
                        throw new InvalidDataException();
                    }
                }
                catch (FrameLength ex) when (scenario=="raw" && ex.Length==2049) {
                    badLength=true;
                    await pipe.Send("length rejected");
                    return 0;
                }
                catch (EndOfStreamException) when (scenario=="oversize") {
                    eof=true;
                    return 0;
                }
                catch (EndOfStreamException) when (scenario is "early" or "wrong" or "eof" or "generic") {
                    eof=true;
                    return 0;
                }
                if (scenario is "timeout" or "stop") {
                    Require(first=="ready");
                    ready=true;
                    if (scenario=="stop") { stopAt=Environment.TickCount64; round.Stop(); }
                    await pipe.Receive();
                    throw new InvalidDataException();
                }
                Require(first=="done");
                done=true;
                return 0;
            });
        } catch (RoundExpired error) { expired=error.Phase; }
          catch (PeerFailure error) { nonzero=error.Code; }
        var child=round.Child;
        Require(round.Id!=0 && round.Cleared && child.ResumeCalls==1);
        Expiry? expected=scenario switch {
            "timeout"=>Expiry.Exchange, "stop"=>Expiry.Stop, "done-hang"=>Expiry.Exit, _=>null
        };
        uint? failure=scenario is "nonzero" or "after-ack" or "wrong" or "generic" ? 3u : null;
        if (scenario=="early") failure=3;
        if (scenario=="missing") failure=ConfirmationEof.Code;
        Require((nonzero==42)==(scenario=="missing"));
        Require(expired==expected && nonzero==failure);
        if (sender) {
            Require(ack==(scenario!="early") && receipt==(scenario is "oversize" or "generic"));
            Require(SenderProof(ack,receipt,eof,nonzero)==(scenario=="oversize"));
        }
        if (expected!=null) {
            Require(child.Trigger is {Live:true,Accepted:true} && child.Aborts==1);
            var trigger=child.Trigger!;
            Require(round.First==new CancellationStamp(trigger.Source,trigger.Registered));
            if (expected==Expiry.Stop)
                Require(stopAt>0 && trigger.Source==AbortSource.Stop && trigger.Registered>=stopAt &&
                        trigger.Registered<round.Cutoff && trigger.Invoked>=trigger.Registered &&
                        trigger.Invoked<round.Cutoff && trigger.Returned>=trigger.Invoked && trigger.Returned<round.Cutoff);
            else
                Require(trigger.Source==AbortSource.Deadline && trigger.Registered>=round.Cutoff &&
                        trigger.Invoked>=trigger.Registered && trigger.Invoked>=round.Cutoff &&
                        trigger.Returned>=trigger.Invoked && trigger.Returned<round.Cutoff+750);
        } else Require(child.Trigger==null);
        Require(child.ExitCode==(expected!=null ? ContainedProcess.Forced : (failure ?? 0u)));
        Require((child.Aborts>0)==(expected!=null));
        Require(ready==(scenario is "timeout" or "stop") && eof==(sender && scenario is not ("missing" or "after-ack")) &&
                done==(scenario is "done-hang" or "nonzero" or "ok") && badLength==(scenario=="raw"));
        // Exercise the actual assertion stack after all real protocol checks.
        // nonzero uses the actual peer. ok models an unexpected exit 3 without
        // changing the child's verdict or starting another process.
        if (scenario is "nonzero" or "ok") {
            string id=Guid.NewGuid().ToString("N");
            using var injected=scenario=="ok" ? new FixtureFault(id) : null;
            if (injected!=null) {
                FixtureFault.Publish(id,new InvalidDataException());
                injected.Collect();
                Require(!injected.Remember(new PeerFailure(3)));
            }
            string packet;
            try { Require(false); throw new Exception("diagnostic assertion did not fire"); }
            catch (InvalidOperationException final) { packet=FixtureFault.PacketFor(final); }
            try {
                Require(packet.StartsWith("X8|System.InvalidOperationException|",StringComparison.Ordinal) &&
                        packet.EndsWith("|Lifecycle.Require|Protocol.MoveNext\r\nP|PeerFailure|InvalidDataException",StringComparison.Ordinal));
            } catch {
                FixtureFault.ReportProbe(scenario,packet);
                throw;
            }
        }
    }

    // Block the real callback before it enters Abort. Keep the exchange open
    // so token cancellation cannot dispose the registration before it runs.
    static async Task CrossCutoff(long end,bool stopFirst) {
        var round=new Round(end,3500);
        var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release=new ManualResetEventSlim();
        int timedOut=0;
        void Barrier() {
            entered.TrySetResult(true);
            if (!release.Wait(5000)) Interlocked.Exchange(ref timedOut,1);
        }
        bool rejected=false,expired=false,crossed=false;
        try {
            await round.Run<int>("--fixture-peer",Noop,async pipe=>{
                await pipe.Send("hang");
                Require(await pipe.Receive()=="ready");
                try {
                    if (stopFirst) round.Stop();
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    while (Environment.TickCount64<round.Cutoff+100) await Task.Delay(5);
                    if (!stopFirst) round.Stop();
                    crossed=true;
                } finally { release.Set(); }
                return 0;
            },beforeAbort:Barrier);
        } catch (Rejected failure) when (failure.Why==Failure.Unproven) { rejected=true; }
          catch (RoundExpired error) when (error.Phase==Expiry.Exit) { expired=true; }
        var child=round.Child;
        Require(crossed && timedOut==0 && round.Cleared && child.ResumeCalls==1 && child.Aborts==1 &&
                child.ExitCode==ContainedProcess.Forced && child.Trigger is {Live:true,Accepted:true});
        var trigger=child.Trigger!;
        Require(round.First==new CancellationStamp(trigger.Source,trigger.Registered));
        Require(trigger.Invoked>=round.Cutoff+100 && trigger.Returned>=trigger.Invoked &&
                trigger.Returned<round.Cutoff+750 && trigger.Invoked>=trigger.Registered);
        if (stopFirst)
            Require(trigger.Source==AbortSource.Stop && trigger.Registered<round.Cutoff && rejected && !expired);
        else
            Require(trigger.Source==AbortSource.Deadline && trigger.Registered>=round.Cutoff && expired && !rejected);
    }

    static async Task PersistentDenial(long end) {
        // Keep the intentional permanent start fence inside a disposable host.
        var outer=new Round(end,6000);
        await outer.Run<int>("--fixture-parent",Noop,async pipe=>{
            await pipe.Send("denied");
            Require(await pipe.Receive()=="retained");
            return 0;
        });
        Require(outer.Cleared && outer.Child.Aborts==0 && outer.Child.ExitCode==0);
    }

    static async Task Parent(long end,string stage) {
        bool crash=stage!="parent";
        var outer=new Round(end,11000);
        uint exit=0;
        try {
            await outer.Run<int>("--fixture-parent",Noop,async pipe=>{
                await pipe.Send(stage);
                await outer.Child.Witness(pipe,stage,outer.Cutoff);
                return 0;
            });
        } catch (PeerFailure error) { exit=error.Code; }
        Require(outer.Child.Witnessed && outer.Child.Aborts==0 && outer.Cleared &&
                exit==(crash ? ContainedProcess.Crash : 0u) && outer.Child.ExitCode==exit);
    }

    public static async Task<int> Run() {
        Require(string.Equals(Path.GetFileName(Environment.ProcessPath),"CrossApp.exe",StringComparison.OrdinalIgnoreCase));
        long end=Environment.TickCount64+45000;
        Require(FixtureFault.Label(typeof(InvalidOperationException).FullName)=="InvalidOperationException");
        Require(FixtureFault.Label(typeof(OperationCanceledException).FullName)=="OperationCanceledException");
        int count=0;
        foreach (bool inject in new[]{false,true}) { await Launch(end,inject); FixtureFault.Reset(); count++; }
        foreach (var scenario in new[]{"timeout","stop","oversize","nonzero","ok","raw","done-hang"}) {
            await Protocol(end,scenario);
            FixtureFault.Reset(); count++;
        }
        foreach (var stage in new[]{"parent","startup","running"}) { await Parent(end,stage); FixtureFault.Reset(); count++; }
        Require(count==12 && Environment.TickCount64<end);
        foreach (var probe in new[]{MembershipProbe.NonMember,MembershipProbe.RejectResult,
                                     MembershipProbe.RejectWait,MembershipProbe.RejectCode}) {
            await NonMember(end,probe);
            FixtureFault.Reset(); count++;
        }
        await Protocol(end,"early");
        FixtureFault.Reset(); count++;
        Require(count==17 && Environment.TickCount64<end);
        foreach (var scenario in new[]{"missing","wrong","eof","generic"}) {
            await Protocol(end,scenario);
            FixtureFault.Reset(); count++;
        }
        await NonMember(end,MembershipProbe.DelayedTermination);
        FixtureFault.Reset(); count++;
        foreach (bool first in new[]{true,false}) { await DelayedCallback(first); FixtureFault.Reset(); count++; }
        foreach (long descendant in new[]{100L,99L}) { InvalidOrder(descendant); FixtureFault.Reset(); count++; }
        Require(count==26 && Environment.TickCount64<end && !ContainedProcess.Outstanding);
        await Protocol(end,"after-ack");
        FixtureFault.Reset(); count++;
        foreach (bool first in new[]{true,false}) { await CrossCutoff(end,first); FixtureFault.Reset(); count++; }
        await PersistentDenial(end);
        FixtureFault.Reset(); count++;
        Require(count==30 && Environment.TickCount64<end && !ContainedProcess.Outstanding);
        Console.WriteLine($"PASS {count} lifecycle cases");
        return 0;
    }
}
