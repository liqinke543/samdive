namespace Samdive.Link;

// Pending:  nothing was let run yet
// Released: the one permission to run was given, and the call has not come back
enum Launch { Pending, Released, Resumed, Aborted, Nothing }
enum Step { Wait, Cleared, Unclean, Unproven }

// All that a cage knows, and all that it decides. No thread, no clock, no call to
// the system: the cage calls in here inside its one lock, with the time it has
// read inside that lock. So every line here is before or behind every other, and
// the end is decided in the same step in which it becomes final.
//
// Each method that takes "now" first counts what fell due before. A limit is a
// moment, not the moment at which somebody looked. What happened outside the lock
// comes with "at", its own time, read there: waiting for the lock moves nothing.
// Behind the end nothing that comes in changes what is told outside.
//
// One statement to a line: audit_cage.py runs this file, translated.
sealed class State {
    internal const int StopMs=8000,ProofMs=2000;
    // The most a start may take, from its call to the return of the last step.
    internal const int LaunchMs=10000;
    // The most from the beginning of one look at the system to that of the next.
    internal const int LookMs=2000;
    // Between the exit of the process and a count of zero. Longer, and something
    // was left behind.
    internal const int LingerMs=250;
    internal const int AgainMs=250;
    const int TimedOut=1460;

    // The last look.
    internal bool Known,Out;
    internal uint Code,Left;
    internal long Round; // when the look began that is under way or came last
    internal long Since; // when the process was first seen gone with others left
    internal bool Lingers;
    // Never taken back.
    internal bool Doubt,Felled,Ran,Expired,Closed,Disputed;
    internal int Fault;  // of the first failure
    internal long Due;   // zero until the end has begun, then never later than it was
    internal long Called;
    internal Launch Launch;
    internal Step Result;
    internal long ClosedAt;
    // The order to end the job: given and not yet taken up, and under way.
    internal bool Wanted,Busy;
    internal long Struck;

    bool Starting => Called!=0 && (Launch==Launch.Pending || Launch==Launch.Released);
    bool Gone => Known && Left==0 && (Out || Launch==Launch.Nothing);

    // The earliest moment holds, in whatever order they come in.
    internal void Latch(long at) {
        long until=Math.Max(1,at+StopMs);
        if (Due==0 || until<Due) Due=until;
        if (Called==0) Launch=Launch.Nothing;
    }
    internal void Fail(long at,int fault) {
        Doubt=true;
        if (Fault==0) Fault=fault;
        Latch(at);
    }
    internal void Tick(long now) {
        if (Closed) return;
        if (now>=Round+LookMs) Fail(Round+LookMs,TimedOut);
        if (Starting && now>=Called+LaunchMs) Expired=true;
        if (Expired) Fail(Called+LaunchMs,TimedOut);
    }
    // False when the end was called good before this came in, and would not have
    // been with it. The verdict and the deadline stay as they are. The caller has
    // to take the whole run for unknown. True says no more than that this is not so.
    internal bool Stop(long at,long now) {
        Tick(now);
        long moment=Math.Min(at,now);
        if (Closed && Result==Step.Cleared && moment+StopMs<=ClosedAt) Disputed=true;
        if (Closed) return !Disputed;
        Latch(moment);
        return true;
    }

    // The steps of a start.
    internal bool Enter(long at,long now,bool blocked) {
        Tick(now);
        if (Called!=0 || Closed) return false;
        if (blocked) Latch(at);
        if (Due!=0) return false;
        Called=Math.Max(1,at);
        return true;
    }
    internal bool Allowed(long now,bool blocked) {
        Tick(now);
        return !Closed && Due==0 && !blocked;
    }
    // The permission. A stop is before it, and nothing runs, or behind it, and
    // then the call to the system may still be on its way and is cleared up after.
    internal bool Release(long now,bool blocked) {
        if (!Allowed(now,blocked)) return false;
        Launch=Launch.Released;
        Ran=true;
        return true;
    }
    // The call is back. Too late when the end is final, or the time is over.
    internal bool Arrive(long now) {
        Tick(now);
        if (Closed || Expired) return false;
        Launch=Launch.Resumed;
        return true;
    }
    // Whatever was made is ended by force, also behind the end.
    internal void Abort(long at,long now,bool made) {
        Tick(now);
        if (made) Wanted=true;
        if (Closed) return;
        Launch=made ? Launch.Aborted : Launch.Nothing;
        if (made) Felled=true;
        Latch(at);
    }

    // The steps of a look.
    internal void Look(long now) {
        Tick(now);
        Round=now;
    }
    internal void See(long at,long now,bool gone,uint code,uint left) {
        Tick(now);
        if (Closed) return;
        Known=true;
        Out=gone;
        Code=code;
        Left=left;
        if (gone) Latch(at);
        if (gone && left!=0 && Since==0) Since=at;
        if (gone && left!=0 && Round-Since>=LingerMs) Lingers=true;
    }
    internal void Blind(long at,long now,int fault) {
        Tick(now);
        if (Closed) return;
        Known=false;
        Fail(at,fault);
    }

    // What becomes of the end, and whether to end the job by force. Two answers
    // to two questions: neither waits for the other.
    internal Step Decide(long now) {
        if (Due==0) return Step.Wait;
        if (now>=Due+ProofMs) return Step.Unproven;
        if (!Gone) return Step.Wait;
        if (now>=Due) return Step.Unclean;
        if (Starting) return Step.Wait;
        if (Launch==Launch.Resumed && Code==0 && !Doubt && !Felled) return Step.Cleared;
        return Step.Unclean;
    }
    internal bool Fells(long now) {
        if (Due==0 || Gone) return false;
        return now>=Due || Launch==Launch.Aborted || Lingers;
    }
    // True when the end is final.
    internal bool Judge(long now) {
        Tick(now);
        if (Closed) return true;
        Step step=Decide(now);
        bool again=step==Step.Unproven || Struck==0 || now-Struck>=AgainMs;
        if (Fells(now) && !Wanted && !Busy && again) Order(now);
        if (step!=Step.Wait) Close(step,now);
        return Closed;
    }
    // The watch itself has failed. Nobody will look again.
    internal void Break() {
        if (Closed) return;
        if (!Gone && !Wanted && !Busy) Order(1);
        Close(Step.Unproven,1);
    }
    void Order(long now) {
        Felled=true;
        Wanted=true;
        Struck=now;
    }
    void Close(Step step,long now) {
        Result=step;
        ClosedAt=now;
        Closed=true;
    }
    // The hand takes up an order, and comes back from it.
    internal bool Take() {
        if (!Wanted) return false;
        Wanted=false;
        Busy=true;
        return true;
    }
    internal void Return(int fault) {
        Busy=false;
        if (Fault==0) Fault=fault;
    }
}
